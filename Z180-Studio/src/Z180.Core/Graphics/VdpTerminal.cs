using System.Text;

namespace Z180.Core.Graphics;

/// <summary>
/// Emulation of the aZ80 VDP (HDMI video card with a Raspberry Pi Pico 2, firmware "aZ80 VDP 1.9.9" or the
/// corrected 1.9.10): a terminal on the serial console that understands ANSI escape sequences, with a 320 x 240
/// graphics layer, 80 or 40 x 30 characters of text, 63 sprites, tones and a mouse.
///
/// The code follows the firmware's ansi_esc.ino, display.ino, gfx.ino and sprite.ino statement by statement.
/// With <see cref="VdpFirmware.V1_9_9"/> the quirks of 1.9.9 are included (unsigned cursor, rectangle width,
/// palette colour format), so that a program looks the same here and on the card; only where the firmware would
/// write outside its buffers does the emulation skip the write. <see cref="VdpFirmware.V1_9_10"/> follows the
/// corrected firmware (CHANGES-1.9.10.txt of the firmware). The screen is 640 x 240 pixels (shown with doubled lines, 4:3): the graphics layer is doubled in width,
/// text and sprites use the 640 pixels.
/// </summary>
public enum VdpFirmware
{
    /// <summary>aZ80 VDP 1.9.9, quirks included.</summary>
    V1_9_9,
    /// <summary>aZ80 VDP 1.9.10: cursor, ESC[d/G, rectangle, palette, ESC 7/8 and 40 column fixes, negative numbers.</summary>
    V1_9_10,
}

public sealed class VdpTerminal
{
    /// <summary>"1.9.9", "1.9.10".</summary>
    public static string VersionText(VdpFirmware firmware) => firmware == VdpFirmware.V1_9_10 ? "1.9.10" : "1.9.9";

    public static VdpFirmware ParseVersion(string? text) => text?.Trim() == "1.9.10" ? VdpFirmware.V1_9_10 : VdpFirmware.V1_9_9;
    public const int ScreenWidth = 640, ScreenHeight = 240, GfxWidth = 320, GfxHeight = 240;
    public const int TextBufSize = 80 * 30, MaxSprites = 63;
    public const double FramesPerSecond = 60;

    public const int CursorOff = 0, CursorBlockBlink = 1, CursorBlockSteady = 2, CursorLineBlink = 3,
        CursorLineSteady = 4, CursorBarBlink = 5, CursorBarSteady = 6;
    public const int MouseOff = 0, MouseText = 1, MousePoint = 2, MouseCross = 3, MouseSprite = 4;
    private const byte AttrBlink = 1, AttrReverse = 2;

    private readonly object _lock = new();
    private readonly Random _random;

    // text buffer (always 80 x 30 cells; 40 column mode indexes it with 40 per row)
    private readonly byte[] _textBuf = new byte[TextBufSize], _textFg = new byte[TextBufSize],
        _textBg = new byte[TextBufSize], _textAttr = new byte[TextBufSize];
    private int _textSx = 80;
    private const int TextSy = 30;

    private byte _screenMode = 1, _screenBgColor, _fgColor = 7, _bgColor, _currentAttr, _cycleSpeed = 2, _cycleCount;
    private uint _cursorX, _cursorY, _savedX, _savedY, _cursorMode;
    private uint _mousePointer, _mouseButtons, _mouseX, _mouseY;

    private readonly Canvas8 _gfx = new(GfxWidth, GfxHeight);
    private ushort _gfxCurX, _gfxCurY;

    private readonly Canvas8 _screen = new(ScreenWidth, ScreenHeight);
    private readonly uint[] _palette = new uint[256];

    private sealed class Sprite
    {
        public short X, Y;
        public sbyte Vx, Vy;
        public byte W = 16, H = 16;
        public bool Enabled, Wide;    // 1.9.10: Wide = pixels 2 wide, x in graphics pixels
        public readonly byte[] Data = new byte[576];
        public readonly byte[] Mask = new byte[72];
    }

    private readonly Sprite[] _sprites = Enumerable.Range(0, MaxSprites).Select(_ => new Sprite()).ToArray();

    // 1.9.10: the sprite image being received after ESC[84 or ESC[85 (sprite.ino). The firmware ends an image
    // after a pause of 500 ms; the emulation has no clock here and always waits for all bytes.
    private int _imageSprite, _imageFg, _imageBg, _imageCount, _imageExpected;
    private bool _image8Bit;

    // escape sequence state
    private const int EscReady = 0, EscEscReceived = 1, EscParameterReady = 2, MaxEscParams = 5;
    private int _escState;
    private readonly int[] _escParams = new int[MaxEscParams];
    private readonly bool[] _escNegative = new bool[MaxEscParams];   // 1.9.10: '-' before a number
    private int _escParamCount;
    private bool _paramQ, _paramE, _paramP, _paramR, _paramSp;
    private char _escC1;
    private readonly StringBuilder _osString = new();

    // collected while feeding, raised after the lock is released
    private readonly List<byte> _reply = new();
    private readonly List<(int Hz, int Ms)> _tones = new();

    public VdpTerminal(int seed = 2350, VdpFirmware firmware = VdpFirmware.V1_9_9)
    {
        _random = new Random(seed);
        _firmware = firmware;
        Reset();
    }

    private VdpFirmware _firmware;

    /// <summary>The firmware whose behaviour is emulated; can change at any time (takes effect with the next byte).</summary>
    public VdpFirmware Firmware
    {
        get { lock (_lock) return _firmware; }
        set { lock (_lock) _firmware = value; }
    }

    /// <summary>"aZ80 VDP 1.9.9" or "aZ80 VDP 1.9.10".</summary>
    public string FirmwareName => "aZ80 VDP " + VersionText(Firmware);

    private bool Fixed => _firmware >= VdpFirmware.V1_9_10;

    /// <summary>Bytes the VDP sends to the computer (answers to ESC[5n, 6n, 9n).</summary>
    public event Action<byte[]>? Reply;

    /// <summary>A tone on the beeper: frequency in Hz (0 = off) and duration in ms (0 = until the next).</summary>
    public event Action<int, int>? Tone;

    /// <summary>An OS command string (ESC ] text ;) - the firmware does nothing with it yet.</summary>
    public string LastOsCommand { get; private set; } = "";

    public long BytesReceived { get; private set; }
    public long SequencesExecuted { get; private set; }
    public string LastSequence { get; private set; } = "";

    // ---- state for tests and the UI ----------------------------------------------------------

    public int Columns => _textSx;
    public int Rows => TextSy;
    public int ScreenMode => _screenMode;
    public (int X, int Y) Cursor { get { lock (_lock) return ((int)_cursorX, (int)_cursorY); } }
    public (int X, int Y) GfxCursor { get { lock (_lock) return (_gfxCurX, _gfxCurY); } }
    public int CursorMode => (int)_cursorMode;
    public int MousePointer => (int)_mousePointer;
    public int ForegroundColor => _fgColor;
    public int BackgroundColor => _bgColor;
    public int ScreenBackgroundColor => _screenBgColor;

    public char CharAt(int column, int row)
    {
        lock (_lock)
        {
            int i = column + row * _textSx;
            return i >= 0 && i < TextBufSize ? (char)_textBuf[i] : '\0';
        }
    }

    public (byte Fg, byte Bg, byte Attr) CellAt(int column, int row)
    {
        lock (_lock)
        {
            int i = column + row * _textSx;
            return (_textFg[i], _textBg[i], _textAttr[i]);
        }
    }

    /// <summary>A text row (characters below 32 as spaces).</summary>
    public string RowText(int row)
    {
        lock (_lock)
        {
            var sb = new StringBuilder(_textSx);
            for (int x = 0; x < _textSx; x++)
            {
                byte c = _textBuf[x + row * _textSx];
                sb.Append(c < 32 ? ' ' : (char)c);
            }
            return sb.ToString().TrimEnd();
        }
    }

    public byte GfxPixel(int x, int y) { lock (_lock) return _gfx[x, y]; }

    public uint PaletteColor(int index) { lock (_lock) return _palette[index & 0xFF]; }

    public (int X, int Y, int Vx, int Vy, bool Enabled) SpriteState(int n)
    {
        lock (_lock)
        {
            var s = _sprites[n];
            return (s.X, s.Y, s.Vx, s.Vy, s.Enabled);
        }
    }

    // ---- input from the computer --------------------------------------------------------------

    /// <summary>
    /// Feeds the console bytes of the computer (serial_update). Returns the bytes outside escape sequences, for a
    /// plain console log.
    /// </summary>
    public byte[] Feed(ReadOnlySpan<byte> data)
    {
        var text = new List<byte>(data.Length);
        byte[]? reply = null;
        (int, int)[]? tones = null;
        lock (_lock)
        {
            foreach (byte b in data)
            {
                bool plain = _escState == EscReady && b != 0x1B && _imageCount >= _imageExpected;
                HandleNewCharacter(b);
                if (plain) text.Add(b);
            }
            BytesReceived += data.Length;
            if (_reply.Count > 0) { reply = _reply.ToArray(); _reply.Clear(); }
            if (_tones.Count > 0) { tones = _tones.ToArray(); _tones.Clear(); }
        }
        if (reply != null) Reply?.Invoke(reply);
        if (tones != null) foreach (var (hz, ms) in tones) Tone?.Invoke(hz, ms);
        return text.ToArray();
    }

    // ---- mouse (USB mouse of the card) --------------------------------------------------------

    /// <summary>Mouse position in screen pixels (0..639, 0..239) and HID buttons (bit 0 left, 1 right, 2 middle).</summary>
    public void SetMouse(int x, int y, int buttons)
    {
        lock (_lock)
        {
            _mouseX = (uint)Math.Clamp(x, 0, ScreenWidth - 1);
            _mouseY = (uint)Math.Clamp(y, 0, ScreenHeight - 1);
            _mouseButtons = (uint)buttons;
        }
    }

    // ---- reset (display_reset) ----------------------------------------------------------------

    public void Reset()
    {
        lock (_lock) DisplayReset();
    }

    private void DisplayReset()
    {
        TbClear();
        Array.Copy(VdpTables.Palette, _palette, 256);
        _screenBgColor = 0;
        _fgColor = 7;
        _bgColor = 0;
        _currentAttr = 0;
        _cycleSpeed = 2;
        _cycleCount = 0;
        _cursorX = 0;
        _cursorY = 0;
        _cursorMode = CursorBlockBlink;
        _mousePointer = MouseOff;
        if (_screenMode == 0) _textSx = 40;
        if (_screenMode == 1) _textSx = 80;
        SpriteSetup();
        _gfx.FillScreen(_screenBgColor);
        _gfxCurX = 0;
        _gfxCurY = 0;
    }

    private void SpriteSetup()
    {
        for (int i = 0; i < MaxSprites; i++)
        {
            var s = _sprites[i];
            s.X = 0;
            s.Y = 0;
            s.W = 16;
            s.H = 16;
            s.Enabled = false;
            s.Wide = false;
            Array.Fill(s.Data, (byte)(45 + i * 2));
            Array.Fill(s.Mask, (byte)0xFF);
            Array.Copy(VdpTables.Logo, s.Data, 256);
            Array.Copy(VdpTables.LogoMask, s.Mask, 32);
            s.X = (short)(10 + _random.Next(ScreenWidth - 20));
            s.Y = (short)(10 + _random.Next(ScreenHeight - 20));
            s.Vx = (sbyte)(2 - _random.Next(5));
            s.Vy = (sbyte)(2 - _random.Next(5));
        }
    }

    // ---- text buffer helpers (display.ino) ----------------------------------------------------

    private void ClearCell(int i)
    {
        _textBuf[i] = 32;
        _textFg[i] = _fgColor;
        _textBg[i] = _bgColor;
        _textAttr[i] = 0;
    }

    private void TbClear()
    {
        for (int i = 0; i < TextBufSize; i++) ClearCell(i);
    }

    // the firmware passes the cursor as uint8_t
    private void TbClearFrom(byte x, byte y)
    {
        int end = Fixed ? _textSx * TextSy : TextBufSize;
        for (int i = _textSx * y + x; i < end; i++) ClearCell(i);
    }

    private void TbClearTo(byte x, byte y)
    {
        for (int i = 0; i < _textSx * y + x && i < TextBufSize; i++) ClearCell(i);
    }

    private void TbClearLine(byte y)
    {
        for (int i = _textSx * y; i < _textSx * y + _textSx && i < TextBufSize; i++) ClearCell(i);
    }

    private void TbClearLineFrom(byte x, byte y)
    {
        for (int i = _textSx * y + x; i < _textSx * y + _textSx && i < TextBufSize; i++) ClearCell(i);
    }

    private void TbClearLineTo(byte x, byte y)
    {
        for (int i = _textSx * y; i < _textSx * y + x && i < TextBufSize; i++) ClearCell(i);
    }

    private void TbScroll()
    {
        // 1.9.9 scrolls all 80 x 30 cells, also in 40 column mode; 1.9.10 the 40 x 30 on screen
        int end = Fixed ? _textSx * TextSy : TextBufSize;
        for (int i = _textSx; i < end; i++)
        {
            _textBuf[i - _textSx] = _textBuf[i];
            _textFg[i - _textSx] = _textFg[i];
            _textBg[i - _textSx] = _textBg[i];
            _textAttr[i - _textSx] = _textAttr[i];
        }
        for (int i = end - _textSx; i < end; i++) ClearCell(i);
    }

    // ---- escape sequences (ansi_esc.ino) ------------------------------------------------------

    private void ResetEscapeSequence()
    {
        ClearEscapeParameters();
        _escState = EscReady;
        _osString.Clear();
        _escC1 = '\0';
        _paramQ = _paramE = _paramP = _paramR = _paramSp = false;
    }

    private void ClearEscapeParameters()
    {
        Array.Clear(_escParams);
        Array.Clear(_escNegative);
        _escParamCount = 0;
    }

    private void HandleNewCharacter(byte b)
    {
        if (SpriteImageByte(b)) return;
        char chr = (char)b;
        if (_escState != EscReady)
        {
            switch (_escState)
            {
                case EscEscReceived:
                    if (chr == '[')
                    {
                        _escC1 = chr;
                        _escState = EscParameterReady;
                        ClearEscapeParameters();
                    }
                    else if (chr == '(')
                    {
                        _escC1 = chr;
                        _escState = EscParameterReady;
                        ClearEscapeParameters();
                        _paramP = true;
                    }
                    else if (chr == ']')
                    {
                        _escC1 = chr;
                        _escState = EscParameterReady;
                        ClearEscapeParameters();
                        _paramR = true;
                    }
                    else if (Fixed && chr == '7')
                    {
                        // 1.9.10: ESC 7 saves the cursor
                        _savedX = _cursorX;
                        _savedY = _cursorY;
                        ResetEscapeSequence();
                    }
                    else if (Fixed && chr == '8')
                    {
                        // 1.9.10: ESC 8 restores it
                        _cursorX = _savedX;
                        _cursorY = _savedY;
                        ResetEscapeSequence();
                    }
                    else ResetEscapeSequence();   // unrecognised character after ESC: dropped
                    break;

                case EscParameterReady:
                    if (!_paramR)
                    {
                        if (chr >= '0' && chr <= '9')
                        {
                            if (_paramP) SequenceReceived(chr);
                            else if (_escParamCount < MaxEscParams)
                                _escParams[_escParamCount] = unchecked(_escParams[_escParamCount] * 10 + (chr - '0'));
                        }
                        else if (chr == '-' && Fixed) { if (_escParamCount < MaxEscParams) _escNegative[_escParamCount] = true; }
                        else if (chr == ';') { if (_escParamCount < MaxEscParams) _escParamCount++; }
                        else if (chr == '?') _paramQ = true;
                        else if (chr == '=') _paramE = true;
                        else if (chr == ' ') _paramSp = true;
                        else if (chr >= 0x40 && chr < 0x7E) SequenceReceived(chr);
                        // anything else: ignored, the sequence goes on
                    }
                    else
                    {
                        if (chr == ';' || chr < 0x20)
                        {
                            LastOsCommand = _osString.ToString();   // filesystem_cmd_sequence_received: no command yet
                            ResetEscapeSequence();
                        }
                        else if (chr >= 0x20 && chr < 0x7E && _osString.Length < 127) _osString.Append(chr);
                    }
                    break;
            }
            return;
        }

        switch (b)
        {
            case 0x0C:   // form feed: clear screen
                TbClear();
                _cursorX = 0;
                _cursorY = 0;
                break;
            case 0x0D:
                _cursorX = 0;
                break;
            case 0x0A:
                _cursorY += 1;
                if (_cursorY > TextSy - 1)
                {
                    TbScroll();
                    _cursorY = TextSy - 1;
                }
                break;
            case 0x08:
                if (_cursorX > 0)
                {
                    _cursorX -= 1;
                    uint i = unchecked(_cursorX + _cursorY * (uint)_textSx);
                    if (i < TextBufSize) _textBuf[i] = 32;
                }
                break;
            case 0x07:
                _tones.Add((800, 150));   // beeper_update: BEEPER_TONE, BEEPER_DURATION
                break;
            case 0x1B:
                _escState = EscEscReceived;
                break;
            default:
                {
                    // the firmware writes even when the cursor is outside the screen; outside its buffer we skip it
                    uint i = unchecked(_cursorX + _cursorY * (uint)_textSx);
                    if (i < TextBufSize)
                    {
                        _textBuf[i] = b;
                        _textFg[i] = _fgColor;
                        _textBg[i] = _bgColor;
                        _textAttr[i] = _currentAttr;
                    }
                    _cursorX += 1;
                    if (_cursorX > _textSx - 1)
                    {
                        _cursorX = 0;
                        _cursorY += 1;
                        if (_cursorY > TextSy - 1)
                        {
                            TbScroll();
                            _cursorY = TextSy - 1;
                        }
                    }
                    break;
                }
        }
    }

    private string Describe(char final)
    {
        var sb = new StringBuilder("ESC");
        sb.Append(_escC1);
        if (_paramQ) sb.Append('?');
        if (_paramE) sb.Append('=');
        int n = Math.Min(_escParamCount, MaxEscParams - 1);
        for (int i = 0; i <= n; i++) { if (i > 0) sb.Append(';'); sb.Append(_escParams[i]); }
        if (_paramSp) sb.Append(' ');
        sb.Append(final);
        return sb.ToString();
    }

    private void SequenceReceived(char final)
    {
        if (Fixed)
            for (int i = 0; i < MaxEscParams; i++)
                if (_escNegative[i]) _escParams[i] = -_escParams[i];
        SequencesExecuted++;
        LastSequence = Describe(final);
        int[] p = _escParams;
        int n, m;
        if (_escC1 == '[')
        {
            switch (final)
            {
                case 'H':
                case 'f':
                    n = p[0];
                    m = p[1];
                    if (Fixed)
                    {
                        // 1.9.10: missing or 0 = 1, clamped to the screen
                        n = Math.Clamp(n, 1, TextSy);
                        m = Math.Clamp(m, 1, _textSx);
                    }
                    _cursorX = unchecked((uint)(m - 1));
                    _cursorY = unchecked((uint)(n - 1));
                    break;

                case 'E':
                    n = p[0];
                    if (n == 0) n = 1;
                    _cursorX = 0;
                    _cursorY = unchecked(_cursorY + (uint)n);
                    if (_cursorY > TextSy - 1) _cursorY = TextSy - 1;
                    break;

                case 'F':
                    n = p[0];
                    if (n == 0) n = 1;
                    _cursorX = 0;
                    _cursorY = Up(_cursorY, n);   // 1.9.9 unsigned: "cursory < 0" never holds
                    break;

                case 'd':
                    n = p[0];
                    if (Fixed) _cursorY = (uint)(Math.Clamp(n, 1, TextSy) - 1);   // 1.9.10: 1-based
                    else
                    {
                        if (n == 0) n = 1;
                        _cursorY = unchecked((uint)n);
                    }
                    break;

                case 'G':
                    n = p[0];
                    if (Fixed) _cursorX = (uint)(Math.Clamp(n, 1, _textSx) - 1);   // 1.9.10: 1-based
                    else
                    {
                        if (n == 0) n = 1;
                        _cursorX = unchecked((uint)n);
                    }
                    break;

                case 'h':
                    if (_paramQ)
                    {
                        if (p[0] == 25 || p[0] == 50) _cursorMode = CursorBlockBlink;
                        else if (p[0] == 12) _cursorMode = CursorBlockBlink;
                        else if (p[0] == 1030) _mousePointer = MouseOff;
                        else if (p[0] == 1031) _mousePointer = MouseText;
                        else if (p[0] == 1032) _mousePointer = MousePoint;
                        else if (p[0] == 1033) _mousePointer = MouseCross;
                        else if (p[0] == 1034) _mousePointer = MouseSprite;
                    }
                    if (_paramE)
                    {
                        if (p[0] == 0 || p[0] == 1 || p[0] == 40)
                        {
                            _screenMode = 0;
                            DisplayReset();
                            ResetEscapeSequence();
                        }
                        if (p[0] == 2 || p[0] == 3 || p[0] == 80)
                        {
                            _screenMode = 1;
                            DisplayReset();
                            ResetEscapeSequence();
                        }
                    }
                    break;

                case 'l':
                    if (_paramQ)
                    {
                        if (p[0] == 25 || p[0] == 50) _cursorMode = CursorOff;
                        else if (p[0] == 12) _cursorMode = CursorBlockSteady;
                        else if (p[0] == 1030) _mousePointer = MouseOff;
                    }
                    break;

                case 'm':
                    if (p[0] == 0) { _currentAttr = 0; _bgColor = 0; }
                    if (p[0] == 5) _currentAttr |= AttrBlink;
                    if (p[0] == 7) _currentAttr |= AttrReverse;
                    if (p[0] >= 30 && p[0] <= 37) _fgColor = (byte)(p[0] - 30);
                    if (p[0] >= 40 && p[0] <= 47) _bgColor = (byte)(p[0] - 40);
                    if (p[0] == 38 && p[1] == 5 && p[2] >= 0 && p[2] <= 255) _fgColor = (byte)p[2];
                    if (p[0] == 48 && p[1] == 5 && p[2] >= 0 && p[2] <= 255) _bgColor = (byte)p[2];
                    if (p[0] == 49 && p[1] == 5 && p[2] >= 0 && p[2] <= 255) _screenBgColor = (byte)p[2];
                    if (p[0] == 50 && p[1] >= 0 && p[1] <= 255)
                    {
                        if (p[2] >= 0 && p[2] <= 255 && p[3] >= 0 && p[3] <= 255 && p[4] >= 0 && p[4] <= 255)
                        {
                            // 1.9.9 builds RGB565 and stores it where the palette holds RGB888; 1.9.10 stores RGB888
                            uint rgb = Fixed
                                ? (uint)(p[2] << 16 | p[3] << 8 | p[4])
                                : (uint)(((p[2] & 0xF8) << 8) | ((p[3] & 0xFC) << 3) | (p[4] >> 3)) & 0xFFFF;
                            _palette[p[1]] = rgb;
                        }
                    }
                    // sprites: 1.9.9 checks n <= 63 although it has 63 (0..62) - number 63 is skipped here
                    if (p[0] == 80 && p[1] >= 0 && p[1] <= MaxSprites && p[1] < MaxSprites)
                        _sprites[p[1]].Enabled = p[2] == 1;
                    if (p[0] == 81 && p[1] >= 0 && p[1] <= MaxSprites && p[1] < MaxSprites)
                    {
                        _sprites[p[1]].X = (short)(_sprites[p[1]].Wide ? p[2] * 2 : p[2]);
                        _sprites[p[1]].Y = (short)p[3];
                    }
                    if (p[0] == 82 && p[1] >= 0 && p[1] <= MaxSprites && p[1] < MaxSprites)
                    {
                        _sprites[p[1]].Vx = (sbyte)(_sprites[p[1]].Wide ? p[2] * 2 : p[2]);
                        _sprites[p[1]].Vy = (sbyte)p[3];
                    }
                    // 1.9.10: sprite size and flags, sprite images
                    if (Fixed && p[0] == 83 && p[1] >= 0 && p[1] < MaxSprites
                        && p[2] >= 1 && p[2] <= 24 && p[3] >= 1 && p[3] <= 24)
                    {
                        _sprites[p[1]].W = (byte)p[2];
                        _sprites[p[1]].H = (byte)p[3];
                        _sprites[p[1]].Wide = (p[4] & 1) != 0;
                    }
                    if (Fixed && (p[0] == 84 || p[0] == 85) && p[1] >= 0 && p[1] < MaxSprites)
                    {
                        var s = _sprites[p[1]];
                        _imageSprite = p[1];
                        _image8Bit = p[0] == 85;
                        _imageFg = p[2];
                        _imageBg = p[3];
                        _imageCount = 0;
                        _imageExpected = _image8Bit ? s.W * s.H : (s.W + 7) / 8 * s.H;
                    }
                    break;

                case 'N':
                    if (p[0] > 0) _tones.Add((p[0], p[1]));
                    else _tones.Add((0, 0));
                    break;

                case 'g':
                    if (p[0] > 0) GfxDraw((byte)p[0], (ushort)p[1], (ushort)p[2], (byte)p[3]);
                    break;

                case 's':
                    _savedX = _cursorX;
                    _savedY = _cursorY;
                    break;

                case 'u':
                    _cursorX = _savedX;
                    _cursorY = _savedY;
                    break;

                case 'J':
                    switch (p[0])
                    {
                        case 0: TbClearFrom((byte)_cursorX, (byte)_cursorY); break;
                        case 1: TbClearTo((byte)_cursorX, (byte)_cursorY); break;
                        case 2:
                        case 3:
                            TbClear();
                            _cursorX = 0;
                            _cursorY = 0;
                            break;
                    }
                    break;

                case 'K':
                    switch (p[0])
                    {
                        case 0: TbClearLineFrom((byte)_cursorX, (byte)_cursorY); break;
                        case 1: TbClearLineTo((byte)_cursorX, (byte)_cursorY); break;
                        case 2: TbClearLine((byte)_cursorY); break;
                    }
                    break;

                case 'A':
                    n = p[0];
                    if (n == 0) n = 1;
                    _cursorY = Up(_cursorY, n);   // 1.9.9 unsigned: no stop at the top
                    break;

                case 'B':
                    n = p[0];
                    if (n == 0) n = 1;
                    _cursorY = unchecked(_cursorY + (uint)n);
                    if (_cursorY > TextSy - 1) _cursorY = TextSy - 1;
                    break;

                case 'C':
                    n = p[0];
                    if (n == 0) n = 1;
                    _cursorX = unchecked(_cursorX + (uint)n);
                    if (_cursorX > _textSx - 1) _cursorX = (uint)_textSx - 1;
                    break;

                case 'D':
                    n = p[0];
                    if (n == 0) n = 1;
                    _cursorX = Up(_cursorX, n);   // 1.9.9 unsigned: no stop at the left edge
                    break;

                case 'S':
                    n = p[0];
                    if (n == 0) n = 1;
                    // more scrolls than buffer rows change nothing more
                    for (int i = 0; i < n && i <= TextBufSize / _textSx; i++) TbScroll();
                    break;

                case 'q':
                    if (_paramSp)
                    {
                        _paramSp = false;
                        _cursorMode = unchecked((uint)p[0]);
                    }
                    break;

                case 'n':
                    if (p[0] == 5) Send("\e[0n");
                    if (p[0] == 6) Send($"\e[{D3((int)_cursorY)};{D3((int)_cursorX)}R");
                    if (p[0] == 9) Send($"\e[{D3((int)_mouseY)};{D3((int)_mouseX)};{D3((int)_mouseButtons)}R");
                    break;

                case 'c':
                    DisplayReset();
                    ResetEscapeSequence();
                    break;
            }
        }
        ResetEscapeSequence();
    }

    /// <summary>Cursor minus n: 1.9.9 wraps around (unsigned), 1.9.10 stops at 0.</summary>
    private uint Up(uint v, int n) => Fixed ? (uint)Math.Max(0L, v - (long)n) : unchecked(v - (uint)n);

    /// <summary>printf "%03d".</summary>
    private static string D3(int v) => v < 0 ? "-" + (-(long)v).ToString("00", System.Globalization.CultureInfo.InvariantCulture)
                                             : v.ToString("000", System.Globalization.CultureInfo.InvariantCulture);

    private void Send(string s) => _reply.AddRange(Encoding.Latin1.GetBytes(s));

    // ---- graphics layer (gfx.ino) -------------------------------------------------------------

    private void GfxDraw(byte cmd, ushort x, ushort y, byte col)
    {
        switch (cmd)
        {
            case 1:
                _gfxCurX = x;
                _gfxCurY = y;
                break;
            case 2:
                _gfxCurX = (ushort)(_gfxCurX + x);
                _gfxCurY = (ushort)(_gfxCurY + y);
                break;
            case 4:
                _gfx.DrawPixel((short)x, (short)y, col);
                break;
            case 6:
                _gfx.DrawLine((short)_gfxCurX, (short)_gfxCurY, (short)x, (short)y, col);
                _gfxCurX = x;
                _gfxCurY = y;
                break;
            case 7:
                _gfx.DrawLine((short)_gfxCurX, (short)_gfxCurY, (short)(_gfxCurX + x), (short)(_gfxCurY + y), col);
                _gfxCurX = (ushort)(_gfxCurX + x);
                _gfxCurY = (ushort)(_gfxCurY + y);
                break;
            case 10:
                // 1.9.9 passes cursor + size as width and height, 1.9.10 the size
                if (Fixed) _gfx.DrawRect((short)_gfxCurX, (short)_gfxCurY, (short)x, (short)y, col);
                else _gfx.DrawRect((short)_gfxCurX, (short)_gfxCurY, (short)(_gfxCurX + x), (short)(_gfxCurY + y), col);
                _gfxCurX = (ushort)(_gfxCurX + x);
                _gfxCurY = (ushort)(_gfxCurY + y);
                break;
            case 11:
                if (Fixed) _gfx.FillRect((short)_gfxCurX, (short)_gfxCurY, (short)x, (short)y, col);
                else _gfx.FillRect((short)_gfxCurX, (short)_gfxCurY, (short)(_gfxCurX + x), (short)(_gfxCurY + y), col);
                _gfxCurX = (ushort)(_gfxCurX + x);
                _gfxCurY = (ushort)(_gfxCurY + y);
                break;
            case 20:
                _gfx.DrawCircle((short)_gfxCurX, (short)_gfxCurY, (short)x, (byte)y);   // radius x, colour y
                break;
            case 21:
                _gfx.FillCircle((short)_gfxCurX, (short)_gfxCurY, (short)x, (byte)y);
                break;
            case 99:
                _gfx.FillScreen(_screenBgColor);
                _gfxCurX = 0;
                _gfxCurY = 0;
                break;
        }
    }

    // ---- sprite images (1.9.10, sprite.ino) ------------------------------------------------------

    private static void SpritePixel(Sprite s, int x, int y, bool on, byte c)
    {
        int m = y * ((s.W + 7) / 8) + x / 8;
        byte bit = (byte)(0x80 >> (x & 7));
        s.Data[y * s.W + x] = c;
        if (on) s.Mask[m] |= bit; else s.Mask[m] &= (byte)~bit;
    }

    /// <summary>True when the byte belonged to an image (ESC[84: 1 bit a pixel, ESC[85: 1 byte a pixel).</summary>
    private bool SpriteImageByte(byte d)
    {
        if (_imageCount >= _imageExpected) return false;
        var s = _sprites[_imageSprite];
        if (_image8Bit)
        {
            int i = _imageCount;
            SpritePixel(s, i % s.W, i / s.W, d != _imageFg, d);
        }
        else
        {
            int row = (s.W + 7) / 8, y = _imageCount / row, x0 = _imageCount % row * 8;
            for (int k = 0; k < 8 && x0 + k < s.W; k++)
            {
                bool set = (d & 0x80 >> k) != 0, opaque = set || _imageBg is >= 0 and <= 255;
                SpritePixel(s, x0 + k, y, opaque, (byte)(set ? _imageFg : opaque ? _imageBg : 0));
            }
        }
        _imageCount++;
        return true;
    }

    // ---- frames (loop: sprite_update, display_update) -----------------------------------------

    /// <summary>
    /// One frame of the card's main loop without the picture: sprites move by their velocity, the last 8 palette
    /// entries cycle every third frame.
    /// </summary>
    public void Step()
    {
        lock (_lock)
        {
            foreach (var s in _sprites)
            {
                s.X = (short)(s.X + s.Vx);
                if (s.X <= 0 || s.X >= ScreenWidth) s.Vx = (sbyte)-s.Vx;
                s.Y = (short)(s.Y + s.Vy);
                if (s.Y <= 0 || s.Y >= ScreenHeight) s.Vy = (sbyte)-s.Vy;
            }
            if (_cycleCount > _cycleSpeed)
            {
                uint last = _palette[255];
                for (int i = 255; i > 248; i--) _palette[i] = _palette[i - 1];
                _palette[248] = last;
                _cycleCount = 0;
            }
            _cycleCount++;
        }
    }

    /// <summary>
    /// Draws the screen (display_update: graphics layer, text, text cursor, sprites, mouse pointer) into
    /// <paramref name="bgra"/>: 640 x 480 pixels, every line twice as on the HDMI picture. <paramref name="millis"/>
    /// is the card's clock for blinking (500 ms).
    /// </summary>
    public void Render(int[] bgra, long millis)
    {
        lock (_lock)
        {
            DrawScreen(millis);
            byte[] px = _screen.Buffer;
            for (int y = 0; y < ScreenHeight; y++)
            {
                int src = y * ScreenWidth, dst = 2 * y * ScreenWidth;
                for (int x = 0; x < ScreenWidth; x++)
                    bgra[dst + x] = unchecked((int)(0xFF000000u | (_palette[px[src + x]] & 0xFFFFFF)));
                Array.Copy(bgra, dst, bgra, dst + ScreenWidth, ScreenWidth);
            }
        }
    }

    /// <summary>The screen as palette indices, 640 x 240 (tests).</summary>
    public byte[] RenderIndices(long millis)
    {
        lock (_lock)
        {
            DrawScreen(millis);
            return (byte[])_screen.Buffer.Clone();
        }
    }

    private void DrawScreen(long millis)
    {
        bool blinkPhase = (millis / 500 & 1) != 0;
        // layer 0: graphics, doubled in width
        byte[] g = _gfx.Buffer, d = _screen.Buffer;
        for (int i = 0, j = 0; i < g.Length; i++, j += 2)
        {
            d[j] = g[i];
            d[j + 1] = g[i];
        }
        // layer 1: text
        int csw = _screenMode == 0 ? 16 : 8;
        for (int yp = 0; yp < TextSy; yp++)
            for (int xp = 0; xp < _textSx; xp++)
            {
                int i = xp + yp * _textSx;
                DrawChar(xp * csw, yp * 8, _textBuf[i], _textFg[i], _textBg[i], _textAttr[i], blinkPhase);
            }
        // text cursor
        if (_cursorMode > CursorOff)
        {
            uint ci = unchecked(_cursorX + _cursorY * (uint)_textSx);
            byte fg = ci < TextBufSize ? _textFg[ci] : _fgColor;
            int cx = unchecked((int)(_cursorX * (uint)csw)), cy = unchecked((int)(_cursorY * 8u));
            // 1.9.9 draws the blinking line and bar cursor from cursory*csw, 1.9.10 from cursory*8
            int cyw = Fixed ? cy : unchecked((int)(_cursorY * (uint)csw));
            if (blinkPhase)
            {
                if (_cursorMode == CursorBlockBlink) _screen.FillRect(cx, cy, csw, 8, fg);
                if (_cursorMode == CursorLineBlink) _screen.DrawLine(cx, cyw + 8, cx + csw, cy + 8, fg);
                if (_cursorMode == CursorBarBlink) _screen.DrawLine(cx, cyw, cx, cy + 8, fg);
            }
            if (_cursorMode == CursorBlockSteady) _screen.FillRect(cx, cy, csw, 8, fg);
            if (_cursorMode == CursorLineSteady) _screen.DrawLine(cx, cy + 8, cx + csw, cy + 8, fg);
            if (_cursorMode == CursorBarSteady) _screen.DrawLine(cx, cy, cx, cy + 8, fg);
        }
        // layer 2: sprites
        foreach (var s in _sprites)
        {
            if (!s.Enabled) continue;
            if (!s.Wide) _screen.DrawMaskedBitmap(s.X, s.Y, s.Data, s.Mask, s.W, s.H);
            else
                for (int y = 0; y < s.H; y++)
                    for (int x = 0; x < s.W; x++)
                        if ((s.Mask[y * ((s.W + 7) / 8) + x / 8] & 0x80 >> (x & 7)) != 0)
                            _screen.DrawFastHLine(s.X + 2 * x, s.Y + y, 2, s.Data[y * s.W + x]);
        }
        // layer 4: mouse pointer
        if (_mousePointer == MousePoint) _screen.DrawPixel((int)_mouseX, (int)_mouseY, 255);
        if (_mousePointer == MouseCross)
        {
            _screen.DrawLine((int)_mouseX, (int)_mouseY - 4, (int)_mouseX, (int)_mouseY + 4, 255);
            _screen.DrawLine((int)_mouseX - 4, (int)_mouseY, (int)_mouseX + 4, (int)_mouseY, 255);
        }
    }

    private void DrawChar(int x0, int y0, byte c, byte fg, byte bg, byte attr, bool blinkPhase)
    {
        bool blinkOn = (attr & AttrBlink) == 0 || blinkPhase;
        int scale = _screenMode == 0 ? 2 : 1;
        if (c <= 31 || !blinkOn) return;
        for (int j = 0; j < 8; j++)
        {
            byte bits = VdpTables.Font[(c - 32) * 8 + j];
            if ((attr & AttrReverse) != 0) bits = (byte)~bits;
            for (int i = 0; i < 8; i++)
            {
                bool on = (bits & 1 << (7 - i)) != 0;
                if (bg == 0)
                {
                    // colour 0 as background: transparent
                    if (on)
                    {
                        _screen.DrawPixel(x0 + i * scale, y0 + j, fg);
                        if (scale > 1) _screen.DrawPixel(x0 + i * scale + 1, y0 + j, fg);
                    }
                }
                else
                {
                    _screen.DrawPixel(x0 + i * scale, y0 + j, on ? fg : bg);
                    if (scale > 1) _screen.DrawPixel(x0 + i * scale + 1, y0 + j, on ? fg : bg);
                }
            }
        }
    }
}
