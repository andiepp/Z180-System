using System.Collections.Concurrent;
using System.Diagnostics;
using Z180.Core.Build;
using Z180.Core.Cpu;
using Z180.Core.Machine;

namespace Z180.Core.Debugging;

/// <summary>
/// The simulator (SC126 or aZ80) as a debug target. One background thread runs the board (in real time or
/// as fast as possible); with no program stopped, SCM keeps running so the console works.
/// All board access from other threads goes through <see cref="Sync"/>.
/// </summary>
public sealed class SimulatorSession : IDebugTarget
{
    private sealed class Job
    {
        public Func<bool>? Until;               // checked after each instruction
        public Action? Before;                  // before each instruction
        public StopReason UntilReason = StopReason.Step;
        public bool Throttle = true;
        public double MaxSeconds = double.MaxValue;   // board time
        public TaskCompletionSource<StopReason> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly BlockingCollection<Job> _queue = new();
    private readonly HashSet<ushort> _breakpoints = new();
    private readonly Thread _thread;
    private volatile bool _pause;
    private volatile bool _disposed;
    private Job? _current;

    /// <summary>The SC126 with the given SCM ROM image.</summary>
    public SimulatorSession(string scmRomHex) : this(WithRom(new Sc126Board(), scmRomHex))
    {
    }

    public SimulatorSession(ISimMachine machine)
    {
        Machine = machine;
        machine.ConsoleOutput += OnMachineOutput;
        _thread = new Thread(Loop) { IsBackground = true, Name = "Z180 simulator" };
        _thread.Start();
    }

    private static ISimMachine WithRom(ISimMachine machine, string romHex)
    {
        machine.LoadRom(romHex);
        return machine;
    }

    private void OnMachineOutput(byte b) => _consoleBuffer.Add(b);

    /// <summary>Replaces the simulated computer (SC126 / aZ80) and resets it to the monitor prompt.</summary>
    public async Task SwitchMachineAsync(ISimMachine machine)
    {
        await StopCurrentAsync();
        lock (Sync)
        {
            Machine.ConsoleOutput -= OnMachineOutput;
            Machine = machine;
            machine.ConsoleOutput += OnMachineOutput;
            _consoleBuffer.Clear();
        }
        await ResetAsync();
    }

    public string Name => $"Simulator ({Machine.Profile.ShortName})";
    public SourceMap? Map { get; set; }
    /// <summary>The simulated computer; change it only with <see cref="SwitchMachineAsync"/>.</summary>
    public ISimMachine Machine { get; private set; }

    /// <summary>The SC126 when that is the simulated system.</summary>
    public Sc126Board? Board => Machine as Sc126Board;
    public object Sync { get; } = new();

    /// <summary>Run at the board's speed (true) or as fast as possible.</summary>
    public bool RealTime { get; set; } = true;

    /// <summary>Stop when the CPU traps (debugger); false lets SCM restart as on the real board.</summary>
    public bool StopOnTrap { get; set; } = true;

    public TargetState State { get; private set; } = TargetState.Stopped;
    public StopReason LastStop { get; private set; } = StopReason.Reset;

    public event Action<byte[]>? ConsoleOutput;
    public event Action<TargetState, StopReason>? StateChanged;

    // console bytes are collected per slice and raised in one event
    private readonly List<byte> _consoleBuffer = new();

    // ---- breakpoints ----------------------------------------------------------------------

    public IReadOnlyCollection<ushort> Breakpoints
    {
        get { lock (_breakpoints) return _breakpoints.ToArray(); }
    }

    public void SetBreakpoint(ushort address, bool on)
    {
        lock (_breakpoints)
        {
            if (on) _breakpoints.Add(address); else _breakpoints.Remove(address);
        }
    }

    public void ClearBreakpoints()
    {
        lock (_breakpoints) _breakpoints.Clear();
    }

    private bool IsBreakpoint(ushort pc)
    {
        lock (_breakpoints) return _breakpoints.Count > 0 && _breakpoints.Contains(pc);
    }

    // ---- program control ------------------------------------------------------------------

    /// <summary>Power on / reset: SCM boots to its prompt (fast), then keeps running.</summary>
    public async Task ResetAsync()
    {
        await StopCurrentAsync();
        lock (Sync)
        {
            Machine.Reset();
            _recentOutput = "";
        }
        await RunAsync(new Job
        {
            Until = PromptShown,
            UntilReason = StopReason.Reset,
            Throttle = false,
            MaxSeconds = 5,
        });
        FreeRun();
    }

    private string _recentOutput = "";

    private bool PromptShown() => _recentOutput.EndsWith("\r\n*", StringComparison.Ordinal) || _recentOutput == "*";

    public async Task LoadAsync(BuildResult build)
    {
        await StopCurrentAsync();
        lock (Sync)
            foreach (var seg in build.Image)
                for (int i = 0; i < seg.Data.Length; i++)
                    Machine.Poke((ushort)(seg.Address + i), seg.Data[i]);
        FreeRun();
    }

    public async Task StartAsync(BuildResult build, bool stopAtEntry)
    {
        await ResetAsync();
        await LoadAsync(build);
        await StopCurrentAsync();
        ushort entry = build.EntryPoint;
        lock (Sync) Machine.ConsoleReceive(System.Text.Encoding.ASCII.GetBytes($"G {entry:X4}\r"));
        if (stopAtEntry)
        {
            var cpu = Machine.Cpu;
            await RunAsync(new Job { Until = () => cpu.PC == entry, UntilReason = StopReason.Entry });
        }
        else
        {
            FreeRun();
        }
    }

    public Task<StopReason> ContinueAsync()
    {
        var job = new Job();
        Enqueue(job);
        return job.Done.Task;
    }

    public void Pause() => _pause = true;

    public Task<StopReason> StepInstructionAsync() =>
        RunAsync(new Job { Until = () => true, Throttle = false });

    public Task<StopReason> StepOverInstructionAsync()
    {
        Instruction ins;
        ushort sp;
        lock (Sync)
        {
            ins = Disassembler.Decode(Machine.Peek, Machine.Cpu.PC);
            sp = Machine.Cpu.SP;
        }
        if (!ins.IsCall) return StepInstructionAsync();
        ushort next = (ushort)(ins.Address + ins.Length);
        var cpu = Machine.Cpu;
        return RunAsync(new Job { Until = () => cpu.PC == next && cpu.SP >= sp });
    }

    public Task<StopReason> StepOutAsync()
    {
        var cpu = Machine.Cpu;
        ushort sp0 = cpu.SP;
        bool isReturn = false;
        return RunAsync(new Job
        {
            Before = () => isReturn = IsReturn(Machine.Peek(cpu.PC), Machine.Peek((ushort)(cpu.PC + 1))),
            Until = () => isReturn && cpu.SP > sp0,
        });
    }

    private static bool IsReturn(byte op, byte op2) =>
        op == 0xC9 || (op & 0xC7) == 0xC0 || (op == 0xED && (op2 == 0x4D || op2 == 0x45));

    /// <summary>
    /// Source-level step: runs until the CPU reaches the start of a different source line.
    /// Over: deeper calls run through (the stack must not be below where the step started).
    /// </summary>
    public Task<StopReason> StepLineAsync(SourceMap map, bool over)
    {
        var cpu = Machine.Cpu;
        SourceLocation? start;
        ushort sp0;
        lock (Sync)
        {
            start = map.Locate(cpu.PC);
            sp0 = cpu.SP;
        }
        return RunAsync(new Job
        {
            Until = () =>
            {
                ushort pc = cpu.PC;
                if (!map.IsLineStart(pc)) return false;
                if (over && cpu.SP < sp0) return false;
                var loc = map.Locate(pc);
                return loc != null && (loc != start || cpu.SP > sp0);
            },
            Throttle = false,
            MaxSeconds = 10,
        });
    }

    public Task<StopReason> RunToAsync(ushort address)
    {
        var cpu = Machine.Cpu;
        return RunAsync(new Job { Until = () => cpu.PC == address, UntilReason = StopReason.Breakpoint });
    }

    // ---- state ----------------------------------------------------------------------------

    public CpuRegisters ReadRegisters()
    {
        lock (Sync) return CpuRegisters.From(Machine.Cpu);
    }

    public void WriteRegisters(CpuRegisters registers)
    {
        lock (Sync) registers.ApplyTo(Machine.Cpu);
    }

    public byte[] ReadMemory(ushort address, int count)
    {
        var data = new byte[count];
        lock (Sync)
            for (int i = 0; i < count; i++) data[i] = Machine.Peek((ushort)(address + i));
        return data;
    }

    public void WriteMemory(ushort address, ReadOnlySpan<byte> data)
    {
        lock (Sync)
            for (int i = 0; i < data.Length; i++) Machine.Poke((ushort)(address + i), data[i]);
    }

    public void SendConsole(ReadOnlySpan<byte> data)
    {
        lock (Sync) Machine.ConsoleReceive(data);
    }

    /// <summary>Runs <paramref name="action"/> with the board locked (for the I/O pane and tests).</summary>
    public T WithMachine<T>(Func<ISimMachine, T> action)
    {
        lock (Sync) return action(Machine);
    }

    public void WithMachine(Action<ISimMachine> action)
    {
        lock (Sync) action(Machine);
    }

    // ---- run loop -------------------------------------------------------------------------

    /// <summary>No program under control: keep the board running (SCM, or a program started without debugging).</summary>
    private void FreeRun() => Enqueue(new Job());

    private Task<StopReason> RunAsync(Job job)
    {
        Enqueue(job);
        return job.Done.Task;
    }

    private void Enqueue(Job job)
    {
        if (_current != null) _pause = true;   // a new command ends the running one
        _queue.Add(job);
    }

    private async Task StopCurrentAsync()
    {
        var current = _current;
        if (current == null) return;
        _pause = true;
        await current.Done.Task;
    }

    private void Loop()
    {
        while (!_disposed)
        {
            Job job;
            try { job = _queue.Take(); }
            catch (InvalidOperationException) { return; }
            if (_queue.Count > 0)
            {
                // superseded before it started
                job.Done.TrySetResult(StopReason.Pause);
                continue;
            }
            _pause = false;
            _current = job;
            StopReason reason;
            try
            {
                reason = Execute(job);
            }
            catch (Exception)
            {
                reason = StopReason.Pause;
            }
            _current = null;
            State = TargetState.Stopped;
            LastStop = reason;
            FlushConsole();
            StateChanged?.Invoke(State, reason);
            job.Done.TrySetResult(reason);
        }
    }

    private StopReason Execute(Job job)
    {
        var cpu = Machine.Cpu;
        State = TargetState.Running;
        LastStop = StopReason.None;
        StateChanged?.Invoke(State, StopReason.None);

        var wall = Stopwatch.StartNew();
        double boardStart, endTime;
        lock (Sync)
        {
            boardStart = Machine.Seconds;
            endTime = job.MaxSeconds == double.MaxValue ? double.MaxValue : boardStart + job.MaxSeconds;
        }
        bool first = true;
        byte lastTrap = (byte)(cpu.Itc & Z180Cpu.ItcTrap);

        while (true)
        {
            lock (Sync)
            {
                double sliceEnd = Machine.Seconds + 0.002;
                while (Machine.Seconds < sliceEnd)
                {
                    if (!first && IsBreakpoint(cpu.PC) && !cpu.Halted)   // the instruction at a breakpoint we stopped on runs
                        return StopReason.Breakpoint;
                    first = false;
                    job.Before?.Invoke();
                    Machine.Step();
                    byte trap = (byte)(cpu.Itc & Z180Cpu.ItcTrap);
                    if (trap != 0 && lastTrap == 0 && StopOnTrap) return StopReason.Trap;
                    lastTrap = trap;
                    if (job.Until != null && job.Until()) return job.UntilReason;
                    if (_pause) return StopReason.Pause;
                    if (Machine.Seconds > endTime) return StopReason.Timeout;
                }
            }
            FlushConsole();
            if (_pause) return StopReason.Pause;
            if (job.Throttle && RealTime)
            {
                double ahead;
                lock (Sync) ahead = Machine.Seconds - boardStart - wall.Elapsed.TotalSeconds;
                if (ahead > 0.002) Thread.Sleep(TimeSpan.FromSeconds(ahead));
                else if (ahead < -0.2)
                {
                    // cannot keep up (debugger, slow PC): don't try to catch up
                    wall.Restart();
                    lock (Sync) boardStart = Machine.Seconds;
                }
            }
        }
    }

    private void FlushConsole()
    {
        byte[] data;
        lock (Sync)
        {
            if (_consoleBuffer.Count == 0) return;
            data = _consoleBuffer.ToArray();
            _consoleBuffer.Clear();
            string text = System.Text.Encoding.Latin1.GetString(data);
            _recentOutput = (_recentOutput + text) is var s && s.Length > 64 ? s[^64..] : s;
        }
        ConsoleOutput?.Invoke(data);
    }

    public void Dispose()
    {
        _disposed = true;
        _pause = true;
        _queue.CompleteAdding();
    }
}
