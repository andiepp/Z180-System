namespace Z180.Core.Machine;

/// <summary>
/// Z80 PIO (SC717 card): ports A and B in mode 0 (output), 1 (input), 2 (bidirectional, port A)
/// or 3 (bit mode with I/O mask), interrupt control word with mask, AND/OR and active level,
/// vectored interrupts in the daisy chain. External pins are set with <see cref="SetInputs"/>.
/// </summary>
public sealed class Z80Pio
{
    public sealed class Port
    {
        internal Port(int index) => Index = index;

        public int Index { get; }
        public int Mode = 1;
        public byte Output;
        /// <summary>Levels on the external pins (inputs driven from outside).</summary>
        public byte Pins = 0xFF;
        /// <summary>Mode 3: 1 = input bit.</summary>
        public byte IoMask = 0xFF;
        public byte Vector;
        public bool InterruptEnabled;
        public bool AndMode, ActiveHigh;
        /// <summary>Interrupt mask: 0 = bit monitored.</summary>
        public byte InterruptMask = 0xFF;
        internal bool ExpectIoMask, ExpectInterruptMask;
        internal bool LastCondition;
        public readonly InterruptSource Interrupt = new();

        /// <summary>Bits driven by the PIO (outputs); 1 bits of <see cref="DrivenMask"/> show <see cref="Output"/>.</summary>
        public byte DrivenMask => Mode switch { 0 => 0xFF, 3 => (byte)~IoMask, _ => 0 };

        /// <summary>What a meter on the port pins would show.</summary>
        public byte PinLevels => (byte)((Output & DrivenMask) | (Pins & ~DrivenMask));
    }

    public Z80Pio()
    {
        A = new Port(0);
        B = new Port(1);
        A.Interrupt.Vector = () => A.Vector;
        B.Interrupt.Vector = () => B.Vector;
        Reset();
    }

    public Port A { get; }
    public Port B { get; }

    /// <summary>The program wrote a port's data or changed its mode (outputs may have changed).</summary>
    public event Action<int>? OutputsChanged;

    public IEnumerable<InterruptSource> InterruptSources => new[] { A.Interrupt, B.Interrupt };

    public void Reset()
    {
        foreach (var p in new[] { A, B })
        {
            p.Mode = 1;
            p.Output = 0;
            p.IoMask = 0xFF;
            p.InterruptEnabled = false;
            p.InterruptMask = 0xFF;
            p.ExpectIoMask = p.ExpectInterruptMask = false;
            p.LastCondition = false;
            p.Interrupt.Reset();
        }
    }

    private Port Get(int index) => index == 0 ? A : B;

    /// <summary>Register 0 = A data, 1 = B data, 2 = A control, 3 = B control (SC717 address order).</summary>
    public byte Read(int reg)
    {
        var p = Get(reg & 1);
        if ((reg & 2) != 0) return 0xFF;   // control registers are write only
        return p.Mode switch
        {
            0 => p.Output,
            3 => (byte)((p.Pins & p.IoMask) | (p.Output & ~p.IoMask)),
            _ => p.Pins,
        };
    }

    public void Write(int reg, byte v)
    {
        var p = Get(reg & 1);
        if ((reg & 2) == 0)
        {
            p.Output = v;
            OutputsChanged?.Invoke(p.Index);
            return;
        }
        if (p.ExpectIoMask)
        {
            p.ExpectIoMask = false;
            p.IoMask = v;
            OutputsChanged?.Invoke(p.Index);
            Evaluate(p);
            return;
        }
        if (p.ExpectInterruptMask)
        {
            p.ExpectInterruptMask = false;
            p.InterruptMask = v;
            Evaluate(p);
            return;
        }
        if ((v & 0x01) == 0)
        {
            p.Vector = v;
        }
        else if ((v & 0x0F) == 0x0F)
        {
            p.Mode = v >> 6;
            if (p.Mode == 3) p.ExpectIoMask = true;
            OutputsChanged?.Invoke(p.Index);
        }
        else if ((v & 0x0F) == 0x07)
        {
            p.InterruptEnabled = (v & 0x80) != 0;
            p.AndMode = (v & 0x40) != 0;
            p.ActiveHigh = (v & 0x20) != 0;
            if ((v & 0x10) != 0) p.ExpectInterruptMask = true;
            p.Interrupt.Pending = false;
            p.LastCondition = false;
            Evaluate(p);
        }
        else if ((v & 0x0F) == 0x03)
        {
            p.InterruptEnabled = (v & 0x80) != 0;
            Evaluate(p);
        }
    }

    /// <summary>Sets the external input pin levels of port 0 (A) or 1 (B).</summary>
    public void SetInputs(int port, byte levels)
    {
        var p = Get(port);
        p.Pins = levels;
        Evaluate(p);
    }

    /// <summary>Strobe pulse on ASTB/BSTB: in modes 1 and 2 it latches the input and interrupts.</summary>
    public void Strobe(int port)
    {
        var p = Get(port);
        if ((p.Mode == 1 || p.Mode == 2) && p.InterruptEnabled) p.Interrupt.Pending = true;
    }

    /// <summary>Mode 3 interrupt logic: interrupt when the monitored-bit condition becomes true.</summary>
    private void Evaluate(Port p)
    {
        if (p.Mode != 3 || p.ExpectIoMask || p.ExpectInterruptMask) return;
        byte monitored = (byte)(~p.InterruptMask & p.IoMask);
        if (monitored == 0) { p.LastCondition = false; return; }
        byte active = (byte)((p.ActiveHigh ? p.Pins : ~p.Pins) & monitored);
        bool condition = p.AndMode ? active == monitored : active != 0;
        if (condition && !p.LastCondition && p.InterruptEnabled) p.Interrupt.Pending = true;
        p.LastCondition = condition;
    }
}
