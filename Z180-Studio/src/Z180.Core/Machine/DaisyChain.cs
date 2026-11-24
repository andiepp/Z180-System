namespace Z180.Core.Machine;

/// <summary>One interrupt source of a Z80 peripheral (a CTC channel, a PIO port).</summary>
public sealed class InterruptSource
{
    /// <summary>Interrupt pending (IP).</summary>
    public bool Pending;

    /// <summary>Interrupt under service (IUS): set by the acknowledge, cleared by RETI.</summary>
    public bool InService;

    /// <summary>Vector put on the data bus when this source is acknowledged.</summary>
    public Func<byte> Vector = () => 0xFF;

    public void Reset() => Pending = InService = false;
}

/// <summary>
/// The Z80 interrupt daisy chain on INT0: sources in priority order. A source may interrupt only
/// while no source ahead of it is in service; the acknowledge serves the first pending one and RETI
/// ends the first one in service (Z80 peripherals decode the RETI opcode themselves).
/// </summary>
public sealed class DaisyChain
{
    private readonly List<InterruptSource> _sources = new();

    public void Add(IEnumerable<InterruptSource> sources) => _sources.AddRange(sources);

    public bool Request
    {
        get
        {
            foreach (var s in _sources)
            {
                if (s.InService) return false;
                if (s.Pending) return true;
            }
            return false;
        }
    }

    public byte Acknowledge()
    {
        foreach (var s in _sources)
        {
            if (s.InService) break;
            if (s.Pending)
            {
                s.Pending = false;
                s.InService = true;
                return s.Vector();
            }
        }
        return 0xFF;
    }

    public void Reti()
    {
        foreach (var s in _sources)
        {
            if (s.InService)
            {
                s.InService = false;
                return;
            }
        }
    }
}
