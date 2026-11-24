using System.Collections.ObjectModel;
using System.Globalization;
using Z180.Core.Machine;

namespace Z180.Studio;

/// <summary>One editable register (16 or 8 bit) in the registers card.</summary>
public sealed class RegisterItem(string name, int bits) : ObservableObject
{
    private string _text = "";
    private bool _changed;

    public string Name { get; } = name;
    public int Bits { get; } = bits;
    public int Value { get; private set; }

    public string Text
    {
        get => _text;
        set => Set(ref _text, value);
    }

    /// <summary>Value differs from the previous stop.</summary>
    public bool Changed
    {
        get => _changed;
        private set => Set(ref _changed, value);
    }

    public void Show(int value, bool markChange)
    {
        Changed = markChange && value != Value;
        Value = value;
        Text = Bits == 16 ? value.ToString("X4") : value.ToString("X2");
    }

    public bool TryParse(out int value)
    {
        bool ok = int.TryParse(Text.Trim().TrimEnd('h', 'H'), NumberStyles.HexNumber, null, out value)
                  && value >= 0 && value < (1 << Bits);
        return ok;
    }
}

/// <summary>One flag bit (S Z Y H X P N C), clickable while stopped.</summary>
public sealed class FlagItem(string name, int mask) : ObservableObject
{
    private bool _on;
    public string Name { get; } = name;
    public int Mask { get; } = mask;
    public bool On { get => _on; set => Set(ref _on, value); }
}

/// <summary>16 bytes of memory as an editable hex line.</summary>
public sealed class MemoryRow : ObservableObject
{
    private string _hex = "";
    private string _ascii = "";

    public ushort Address { get; init; }
    public string AddressText => Address.ToString("X4");
    public string Hex { get => _hex; set => Set(ref _hex, value); }
    public string Ascii { get => _ascii; set => Set(ref _ascii, value); }

    public void Show(byte[] data)
    {
        Hex = string.Join(" ", data.Select(b => b.ToString("X2")));
        Ascii = new string(data.Select(b => b is >= 0x20 and < 0x7F ? (char)b : '.').ToArray());
    }

    public byte[]? Parse()
    {
        var parts = Hex.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var bytes = new List<byte>();
        foreach (string p in parts)
        {
            if (!byte.TryParse(p, NumberStyles.HexNumber, null, out byte b)) return null;
            bytes.Add(b);
        }
        return bytes.ToArray();
    }
}

/// <summary>One line of the disassembly pane.</summary>
public sealed record DisasmLine(ushort Address, string Label, string Bytes, string Text, string Source, bool IsPc, bool IsBreakpoint)
{
    public string AddressText => Address.ToString("X4");
}

// ---- I/O card -------------------------------------------------------------------------------

public sealed class BitItem : ObservableObject
{
    private bool _on, _isOutput, _input = true;
    public int Index { get; init; }
    public string Label => Index.ToString();
    /// <summary>Level on the pin (LED shown).</summary>
    public bool On { get => _on; set => Set(ref _on, value); }
    /// <summary>The PIO drives this pin.</summary>
    public bool IsOutput { get => _isOutput; set => Set(ref _isOutput, value); }
    /// <summary>Virtual switch for an input pin (true = high).</summary>
    public bool Input { get => _input; set => Set(ref _input, value); }
}

public sealed class PioPortView : ObservableObject
{
    private string _mode = "";
    private string _value = "";

    public PioPortView(string name)
    {
        Name = name;
        for (int i = 7; i >= 0; i--) Bits.Add(new BitItem { Index = i });
    }

    public string Name { get; }
    public ObservableCollection<BitItem> Bits { get; } = new();
    public string Mode { get => _mode; set => Set(ref _mode, value); }
    public string Value { get => _value; set => Set(ref _value, value); }

    /// <summary>Input switch levels as a byte.</summary>
    public byte InputLevels => (byte)Bits.Where(b => b.Input).Aggregate(0, (acc, b) => acc | 1 << b.Index);

    public void Show(Z80Pio.Port p)
    {
        Mode = p.Mode switch
        {
            0 => "mode 0 output",
            1 => "mode 1 input",
            2 => "mode 2 bidirectional",
            _ => $"mode 3 bit I/O (inputs {p.IoMask:X2})",
        } + (p.InterruptEnabled ? $", int vector {p.Vector:X2}" : "");
        byte driven = p.DrivenMask;
        byte levels = p.PinLevels;
        Value = $"{levels:X2}";
        foreach (var b in Bits)
        {
            b.IsOutput = (driven & 1 << b.Index) != 0;
            b.On = (levels & 1 << b.Index) != 0;
        }
    }
}

public sealed class CtcChannelView : ObservableObject
{
    private string _text = "";
    public int Index { get; init; }
    public string Name => $"CTC {Index}  {0x88 + Index:X2}h";
    public string Text { get => _text; set => Set(ref _text, value); }

    public void Show(Z80Ctc.Channel c, double phiHz)
    {
        if (!c.Running && !c.WaitingForTrigger && c.ZeroCounts == 0)
        {
            Text = c.WaitingForConstant ? "waiting for time constant" : "stopped";
            return;
        }
        string mode = c.CounterMode ? "counter" : $"timer /{c.Prescaler}";
        string tc = $"TC {(c.TimeConstant == 0 ? 256 : c.TimeConstant)}";
        string rate = "";
        if (!c.CounterMode)
        {
            double period = c.Prescaler * (c.TimeConstant == 0 ? 256 : c.TimeConstant) / phiHz;
            rate = period >= 1e-3 ? $" = {period * 1e3:F3} ms" : $" = {period * 1e6:F1} us";
        }
        string state = c.WaitingForTrigger ? "  waiting for trigger" : $"  count {c.Counter,3}";
        Text = $"{mode}, {tc}{rate}{state}, {c.ZeroCounts} zero counts{(c.InterruptEnabled ? ", int" : "")}";
    }
}

public sealed class IoViewModel : ObservableObject
{
    private string _boardInfo = "";

    public IoViewModel()
    {
        for (int i = 7; i >= 0; i--) Leds.Add(new BitItem { Index = i, IsOutput = true });
        for (int i = 0; i < 4; i++) Ctc.Add(new CtcChannelView { Index = i });
    }

    public ObservableCollection<BitItem> Leds { get; } = new();
    public PioPortView PioA { get; } = new("PIO A  68h");
    public PioPortView PioB { get; } = new("PIO B  69h");
    public ObservableCollection<CtcChannelView> Ctc { get; } = new();

    public string BoardInfo { get => _boardInfo; set => Set(ref _boardInfo, value); }

    private bool _ledsKnown = true;

    /// <summary>
    /// False on the real board: port 0Dh is a write-only latch, so the IDE cannot read the LEDs;
    /// the toolbar strip is then dimmed and dark.
    /// </summary>
    public bool LedsKnown
    {
        get => _ledsKnown;
        set
        {
            if (!Set(ref _ledsKnown, value)) return;
            if (!value) foreach (var l in Leds) l.On = false;
            OnPropertyChanged(nameof(LedsOpacity));
            OnPropertyChanged(nameof(LedsToolTip));
        }
    }

    public double LedsOpacity => _ledsKnown ? 1.0 : 0.4;

    public string LedsToolTip => _ledsKnown
        ? "SC126 LEDs, port 0Dh (bit 7 left) - simulator"
        : "SC126 LEDs, port 0Dh: not readable on the real board (write-only latch) - see the LEDs on the board";

    public void Show(Sc126Board board)
    {
        byte leds = board.Leds;
        if (_ledsKnown) foreach (var l in Leds) l.On = (leds & 1 << l.Index) != 0;
        PioA.Show(board.Pio.A);
        PioB.Show(board.Pio.B);
        foreach (var c in Ctc) c.Show(board.Ctc.Channels[c.Index], board.Chip.PhiHz);
        var chip = board.Chip;
        BoardInfo = $"phi {chip.PhiHz / 1e6:F3} MHz   CBAR {chip.Cbar:X2}  CBR {chip.Cbr:X2}  BBR {chip.Bbr:X2}   ITC {chip.Cpu.Itc:X2}   LEDs {leds:X2}";
    }
}
