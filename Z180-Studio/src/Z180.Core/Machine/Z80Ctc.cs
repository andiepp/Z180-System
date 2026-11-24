namespace Z180.Core.Machine;

/// <summary>
/// Z80 CTC (SC718 card): four channels in timer mode (phi / 16 or 256) or counter mode
/// (CLK/TRG edges), ZC/TO outputs, vectored interrupts in the daisy chain.
/// </summary>
public sealed class Z80Ctc
{
    public sealed class Channel
    {
        internal Channel(int index) => Index = index;

        public int Index { get; }
        public byte Control;
        public byte TimeConstant;
        public byte Counter;
        public bool Running;
        public bool WaitingForConstant;
        public bool WaitingForTrigger;
        internal int Prescale;
        public readonly InterruptSource Interrupt = new();

        public bool InterruptEnabled => (Control & 0x80) != 0;
        public bool CounterMode => (Control & 0x40) != 0;
        public int Prescaler => (Control & 0x20) != 0 ? 256 : 16;

        /// <summary>Zero count / timeout pulses since reset.</summary>
        public long ZeroCounts;
    }

    private byte _vectorBase;

    public Z80Ctc()
    {
        Channels = new Channel[4];
        for (int i = 0; i < 4; i++)
        {
            var ch = new Channel(i);
            ch.Interrupt.Vector = () => (byte)(_vectorBase | ch.Index << 1);
            Channels[i] = ch;
        }
        Reset();
    }

    public Channel[] Channels { get; }

    /// <summary>ZC/TO of channels 0..2 drives CLK/TRG of the next channel (a common SC718 jumper setting).</summary>
    public bool ChainZcToNextChannel { get; set; }

    /// <summary>A channel reached zero (ZC/TO pulse).</summary>
    public event Action<int>? ZeroCount;

    public IEnumerable<InterruptSource> InterruptSources => Channels.Select(c => c.Interrupt);

    public void Reset()
    {
        _vectorBase = 0;
        foreach (var ch in Channels)
        {
            ch.Control = 0x03;
            ch.Running = ch.WaitingForConstant = ch.WaitingForTrigger = false;
            ch.Counter = 0;
            ch.Prescale = 0;
            ch.Interrupt.Reset();
        }
    }

    public byte Read(int channel) => Channels[channel & 3].Counter;

    public void Write(int channel, byte v)
    {
        var ch = Channels[channel & 3];
        if (ch.WaitingForConstant)
        {
            ch.WaitingForConstant = false;
            ch.TimeConstant = v;
            if (!ch.Running && !ch.WaitingForTrigger)
            {
                ch.Counter = v;
                ch.Prescale = 0;
                if (!ch.CounterMode && (ch.Control & 0x08) != 0) ch.WaitingForTrigger = true;
                else ch.Running = true;
            }
            return;
        }
        if ((v & 0x01) == 0)
        {
            if ((channel & 3) == 0) _vectorBase = (byte)(v & 0xF8);
            return;
        }
        ch.Control = v;
        if ((v & 0x80) == 0) ch.Interrupt.Pending = false;
        if ((v & 0x02) != 0)
        {
            ch.Running = false;
            ch.WaitingForTrigger = false;
        }
        if ((v & 0x04) != 0) ch.WaitingForConstant = true;
    }

    /// <summary>Timer clock: advances all timer-mode channels by <paramref name="states"/> phi states.</summary>
    public void Tick(long states)
    {
        foreach (var ch in Channels)
        {
            if (!ch.Running || ch.CounterMode) continue;
            ch.Prescale += (int)states;
            int p = ch.Prescaler;
            while (ch.Prescale >= p)
            {
                ch.Prescale -= p;
                Decrement(ch);
            }
        }
    }

    /// <summary>An active edge on the channel's CLK/TRG input.</summary>
    public void Trigger(int channel)
    {
        var ch = Channels[channel & 3];
        if (ch.WaitingForTrigger)
        {
            ch.WaitingForTrigger = false;
            ch.Running = true;
            return;
        }
        if (ch.Running && ch.CounterMode) Decrement(ch);
    }

    private void Decrement(Channel ch)
    {
        ch.Counter--;
        if (ch.Counter != 0) return;
        ch.Counter = ch.TimeConstant;
        ch.ZeroCounts++;
        if (ch.InterruptEnabled) ch.Interrupt.Pending = true;
        ZeroCount?.Invoke(ch.Index);
        if (ChainZcToNextChannel && ch.Index < 3) Trigger(ch.Index + 1);
    }
}
