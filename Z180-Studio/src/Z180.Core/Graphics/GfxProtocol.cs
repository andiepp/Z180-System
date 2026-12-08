namespace Z180.Core.Graphics;

/// <summary>
/// Z180 graphics frames, sent by programs on a serial device (the console = serial A for the IDE's
/// display, serial B for the WiFi bridge and the CYD display):
///
///   08h  LEN  CMD  parameters...      LEN = 1 + number of parameter bytes (1..255)
///
/// The structure is the one of the 2024 demos (08h was their "graphics app id"); 16-bit values are
/// little endian, colours RGB565 (as TFT_eSPI). The screen is 320 x 240, origin top left.
/// </summary>
public static class GfxProtocol
{
    public const byte Escape = 0x08;
    public const int Width = 320, Height = 240;

    public const byte Ship = 0x01;          // x(1)                     legacy 2024 demo: ship at x, y = 200
    public const byte Clear = 0x10;         // c
    public const byte Pixel = 0x11;         // x y c
    public const byte Line = 0x12;          // x0 y0 x1 y1 c
    public const byte Rect = 0x13;          // x y w h c
    public const byte FillRect = 0x14;      // x y w h c
    public const byte Circle = 0x15;        // x y r c
    public const byte FillCircle = 0x16;    // x y r c
    public const byte Triangle = 0x17;      // x0 y0 x1 y1 x2 y2 c
    public const byte FillTriangle = 0x18;  // x0 y0 x1 y1 x2 y2 c
    public const byte Text = 0x19;          // x y fg bg size(1) chars...   (fg == bg: transparent)
    public const byte Bitmap = 0x1A;        // x y w(1) h(1) fg bg rows...  1 bit per pixel, MSB left, rows padded to bytes
    public const byte Mouse = 0x1B;         // mask(1)                      inputs wanted: 1 the next click, 2 buttons, 4 paddle, 8 dial; 0 off
    public const byte Show = 0x1C;          //                              the picture is complete: show it now
    public const byte Led = 0x1D;           // state(1)                     0 off, 1 on, 2 blinks slowly, 3 blinks fast
    public const byte Sound = 0x1E;         // note(1) ms                   MIDI note 21..108 as a square wave (ms 0: until the next), note 0: silence

    public const byte MouseOff = 0, MouseClick = 1, MouseButtons = 2, MousePaddle = 4, MouseDial = 8;

    /// <summary>
    /// Button mode, console input: this byte + the buttons held down (bit 0 = A left, bit 1 = B right), sent on
    /// every change and repeated while a button is held (a lost byte does no harm).
    /// </summary>
    public const byte ButtonEvent = 0x1C;

    /// <summary>
    /// A click as console input: <see cref="ClickEvent"/>, x as 3 and y as 2 hex digits. One mouse request
    /// of the program is answered with one click.
    /// </summary>
    public const byte ClickEvent = 0x1D;

    public static byte[] Click(int x, int y) =>
        System.Text.Encoding.ASCII.GetBytes($"{(char)ClickEvent}{Math.Clamp(x, 0, Width - 1):X3}{Math.Clamp(y, 0, Height - 1):X2}");

    /// <summary>
    /// The paddle as console input (MOUSE mask 4): this byte + the value 0..255 as 2 hex digits, on a change and
    /// repeated every 0.5 s.
    /// </summary>
    public const byte PaddleEvent = 0x0E;

    /// <summary>
    /// The dial as console input (MOUSE mask 8): this byte + its position modulo 256 as 2 hex digits (absolute,
    /// so a lost message loses no step), on a change and repeated every 0.5 s.
    /// </summary>
    public const byte DialEvent = 0x0F;

    public static byte[] Paddle(int value) =>
        System.Text.Encoding.ASCII.GetBytes($"{(char)PaddleEvent}{Math.Clamp(value, 0, 255):X2}");

    public static byte[] Dial(int position) =>
        System.Text.Encoding.ASCII.GetBytes($"{(char)DialEvent}{position & 0xFF:X2}");

    /// <summary>Frequency of a MIDI note in Hz.</summary>
    public static double NoteHz(int note) => 440.0 * Math.Pow(2, (note - 69) / 12.0);

    /// <summary>Parameter bytes of the fixed-size commands, -1 for variable ones, null if unknown.</summary>
    public static int? ParameterBytes(byte command) => command switch
    {
        Ship => 1,
        Clear => 2,
        Pixel => 6,
        Line => 10,
        Rect => 10,
        FillRect => 10,
        Circle => 8,
        FillCircle => 8,
        Triangle => 14,
        FillTriangle => 14,
        Text => -1,
        Bitmap => -1,
        Mouse => 1,
        Show => 0,
        Led => 1,
        Sound => 3,
        _ => null,
    };

    /// <summary>Is LEN plausible for this command? (08h is also Backspace: "08 20 08" must stay text.)</summary>
    public static bool IsValid(byte command, int len)
    {
        int? p = ParameterBytes(command);
        if (p == null) return false;
        if (p >= 0) return len == p + 1;
        if (command == Text) return len >= 10;
        return len >= 12;   // bitmap: CMD + 10 header bytes + at least one byte of bits
    }

    public static string Name(byte command) => command switch
    {
        Ship => "SHIP", Clear => "CLEAR", Pixel => "PIXEL", Line => "LINE", Rect => "RECT", FillRect => "FILLRECT",
        Circle => "CIRCLE", FillCircle => "FILLCIRCLE", Triangle => "TRIANGLE", FillTriangle => "FILLTRIANGLE",
        Text => "TEXT", Bitmap => "BITMAP", Mouse => "MOUSE", Show => "SHOW", Led => "LED", Sound => "SOUND",
        _ => $"{command:X2}h",
    };

    /// <summary>RGB565 from 8-bit components.</summary>
    public static ushort Rgb(int r, int g, int b) => (ushort)((r & 0xF8) << 8 | (g & 0xFC) << 3 | b >> 3);

    // ---- frame builders (tests, tools) ------------------------------------------------------

    public static byte[] Frame(byte command, params int[] words16)
    {
        var data = new List<byte> { Escape, 0, command };
        foreach (int w in words16) { data.Add((byte)w); data.Add((byte)(w >> 8)); }
        data[1] = (byte)(data.Count - 2);
        return data.ToArray();
    }

    public static byte[] TextFrame(int x, int y, ushort fg, ushort bg, int size, string text)
    {
        var data = new List<byte> { Escape, 0, Text, (byte)x, (byte)(x >> 8), (byte)y, (byte)(y >> 8),
                                    (byte)fg, (byte)(fg >> 8), (byte)bg, (byte)(bg >> 8), (byte)size };
        data.AddRange(System.Text.Encoding.Latin1.GetBytes(text));
        data[1] = (byte)(data.Count - 2);
        return data.ToArray();
    }
}

/// <summary>
/// Splits a serial byte stream into graphics frames and ordinary text. A frame starts with 08h
/// followed by a LEN and a command byte that fit together; anything else (e.g. SCM's backspace
/// echo 08 20 08) is passed on as text.
/// </summary>
public sealed class GfxDecoder
{
    private readonly List<byte> _pending = new();   // 08h, LEN, CMD... of a frame being received
    private readonly List<byte> _text = new();

    /// <summary>A complete frame: command and parameters (without 08h and LEN).</summary>
    public event Action<byte[]>? Frame;

    public long Frames { get; private set; }

    /// <summary>Feeds bytes; returns the text bytes (frames removed).</summary>
    public byte[] Feed(ReadOnlySpan<byte> data)
    {
        _text.Clear();
        foreach (byte b in data) Push(b);
        return _text.ToArray();
    }

    /// <summary>
    /// An unfinished frame start after a quiet moment was text after all (e.g. a backspace the user
    /// typed): returns those bytes as text. Call when no data came for <see cref="PatienceMs(bool)"/>.
    /// </summary>
    public byte[] Flush()
    {
        if (_pending.Count == 0) return Array.Empty<byte>();
        var bytes = _pending.ToArray();
        _pending.Clear();
        return bytes;
    }

    public bool HasPending => _pending.Count > 0;

    /// <summary>
    /// How long to wait for the rest before <see cref="Flush"/>. When length and command fit it is a frame. A single
    /// 08h may be a typed backspace, but not in a running picture: the driver of a USB adapter delivers a long
    /// burst in lumps, up to 0.7 s late (4 KB at 57600 baud), and a lump may end anywhere in a frame.
    /// </summary>
    public double PatienceMs(bool drawing) => drawing || _pending.Count > 2 ? 3000 : 150;

    private void Push(byte b)
    {
        if (_pending.Count == 0)
        {
            if (b == GfxProtocol.Escape) _pending.Add(b);
            else _text.Add(b);
            return;
        }
        _pending.Add(b);
        if (_pending.Count == 3 && !GfxProtocol.IsValid(_pending[2], _pending[1]))
        {
            // not a frame: 08h was text (backspace); the following bytes are looked at again
            var rest = _pending.Skip(1).ToArray();
            _pending.Clear();
            _text.Add(GfxProtocol.Escape);
            foreach (byte r in rest) Push(r);
            return;
        }
        if (_pending.Count >= 3 && _pending.Count == _pending[1] + 2)
        {
            var frame = _pending.Skip(2).ToArray();
            _pending.Clear();
            Frames++;
            Frame?.Invoke(frame);
        }
    }
}
