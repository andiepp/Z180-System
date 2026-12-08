namespace Z180.Core.Graphics;

/// <summary>
/// The emulated 320 x 240 RGB565 display: executes graphics frames the way TFT_eSPI draws them on the
/// CYD (same circle and triangle algorithms, same 5x7 font in a 6x8 cell).
/// </summary>
public sealed class GfxDisplay
{
    public const int Width = GfxProtocol.Width, Height = GfxProtocol.Height;

    private readonly object _lock = new();

    /// <summary>Pixels, row by row, RGB565.</summary>
    public ushort[] Pixels { get; } = new ushort[Width * Height];

    /// <summary>Incremented on every change (the UI redraws when it differs).</summary>
    public int Version { get; private set; }

    public long FramesExecuted { get; private set; }
    public string LastCommand { get; private set; } = "";

    public object Sync => _lock;

    public void Reset()
    {
        lock (_lock)
        {
            Array.Clear(Pixels);
            _synced = false;
            Version++;
        }
    }

    /// <summary>Executes one frame (command byte and parameters). Returns false for a malformed frame.</summary>
    public bool Execute(byte[] f)
    {
        if (f.Length == 0) return false;
        (int Note, int Ms)? sound = null;
        try { return ExecuteLocked(f, ref sound); }
        finally { if (sound is { } s) Sound?.Invoke(s.Note, s.Ms); }
    }

    /// <summary>SOUND frame: MIDI note (0 = silence) and duration in ms (0 = until the next SOUND).</summary>
    public event Action<int, int>? Sound;

    /// <summary>LED frame: 0 off, 1 on, 2 blinks slowly, 3 blinks fast; off when the inputs are switched off.</summary>
    public int LedState { get; private set; }

    private bool ExecuteLocked(byte[] f, ref (int Note, int Ms)? sound)
    {
        int W(int i) => i + 1 < f.Length ? (short)(f[i] | f[i + 1] << 8) : 0;
        ushort C(int i) => (ushort)W(i);
        lock (_lock)
        {
            if (f[0] == GfxProtocol.Sound)
            {
                if (f.Length < 4) return false;
                sound = (f[1], f[2] | f[3] << 8);
                return true;
            }
            switch (f[0])
            {
                case GfxProtocol.Ship: DrawShip(f[1]); break;
                case GfxProtocol.Clear: Array.Fill(Pixels, C(1)); break;
                case GfxProtocol.Pixel: SetPixel(W(1), W(3), C(5)); break;
                case GfxProtocol.Line: DrawLine(W(1), W(3), W(5), W(7), C(9)); break;
                case GfxProtocol.Rect: DrawRect(W(1), W(3), W(5), W(7), C(9)); break;
                case GfxProtocol.FillRect: FillRect(W(1), W(3), W(5), W(7), C(9)); break;
                case GfxProtocol.Circle: DrawCircle(W(1), W(3), W(5), C(7)); break;
                case GfxProtocol.FillCircle: FillCircle(W(1), W(3), W(5), C(7)); break;
                case GfxProtocol.Triangle:
                    DrawLine(W(1), W(3), W(5), W(7), C(13));
                    DrawLine(W(5), W(7), W(9), W(11), C(13));
                    DrawLine(W(9), W(11), W(1), W(3), C(13));
                    break;
                case GfxProtocol.FillTriangle: FillTriangle(W(1), W(3), W(5), W(7), W(9), W(11), C(13)); break;
                case GfxProtocol.Text:
                    if (f.Length < 10) return false;
                    DrawText(W(1), W(3), C(5), C(7), Math.Max(1, (int)f[9]), f.AsSpan(10));
                    break;
                case GfxProtocol.Bitmap:
                    if (f.Length < 12) return false;
                    DrawBitmap(W(1), W(3), f[5], f[6], C(7), C(9), f.AsSpan(11));
                    break;
                case GfxProtocol.Mouse:             // draws nothing
                    _mouseMode = f.Length > 1 ? f[1] : (byte)0;
                    if (_mouseMode == GfxProtocol.MouseOff) LedState = 0;
                    return true;
                case GfxProtocol.Led:               // draws nothing
                    LedState = f.Length > 1 ? f[1] & 3 : 0;
                    return true;

                case GfxProtocol.Show:
                    Array.Copy(Pixels, _shown, Pixels.Length);
                    _synced = true;
                    _lastShow = Environment.TickCount64;
                    Pictures++;
                    break;
                default:
                    return false;
            }
            FramesExecuted++;
            LastCommand = GfxProtocol.Name(f[0]);
            Version++;
        }
        return true;
    }

    // ---- complete pictures (SHOW) ----------------------------------------------------------

    /// <summary>A program that shows complete pictures stopped doing so this long ago: show what it draws.</summary>
    private const int StaleMs = 400;

    private readonly ushort[] _shown = new ushort[Width * Height];
    private bool _synced;
    private long _lastShow;

    /// <summary>A pixel of the picture on the screen (the last complete one).</summary>
    public ushort GetShownPixel(int x, int y)
    {
        lock (_lock) return (uint)x < Width && (uint)y < Height ? (_synced ? _shown : Pixels)[y * Width + x] : (ushort)0;
    }

    /// <summary>SHOW frames executed.</summary>
    public long Pictures { get; private set; }

    /// <summary>Call regularly: without a SHOW for a while the display shows every frame at once again.</summary>
    public void CheckStale()
    {
        lock (_lock)
        {
            if (!_synced || Environment.TickCount64 - _lastShow < StaleMs) return;
            _synced = false;
            Version++;
        }
    }

    // ---- mouse -----------------------------------------------------------------------------

    private byte _mouseMode;

    // The MOUSE parameter is a set of bits (1 click, 2 buttons, 4 paddle, 8 dial); 0, 1 and 2 keep the meaning
    // they had before paddle and dial came.

    /// <summary>The program waits for a click on the display (MOUSE frame, bit 1).</summary>
    public bool MouseRequested { get { lock (_lock) return (_mouseMode & GfxProtocol.MouseClick) != 0; } }

    /// <summary>The program wants the state of the two buttons (MOUSE frame, bit 2).</summary>
    public bool ButtonMode { get { lock (_lock) return (_mouseMode & GfxProtocol.MouseButtons) != 0; } }

    /// <summary>The program wants the paddle (MOUSE frame, bit 4).</summary>
    public bool PaddleMode { get { lock (_lock) return (_mouseMode & GfxProtocol.MousePaddle) != 0; } }

    /// <summary>The program wants the dial (MOUSE frame, bit 8).</summary>
    public bool DialMode { get { lock (_lock) return (_mouseMode & GfxProtocol.MouseDial) != 0; } }

    /// <summary>The program is gone: no request, no inputs, LED off.</summary>
    public void ClearMouse() { lock (_lock) { _mouseMode = GfxProtocol.MouseOff; LedState = 0; } }

    /// <summary>Takes the program's request for a click, or says there is none (the other inputs stay).</summary>
    public bool TakeMouseRequest()
    {
        lock (_lock)
        {
            if ((_mouseMode & GfxProtocol.MouseClick) == 0) return false;
            _mouseMode &= unchecked((byte)~GfxProtocol.MouseClick);
            return true;
        }
    }

    public ushort GetPixel(int x, int y) => (uint)x < Width && (uint)y < Height ? Pixels[y * Width + x] : (ushort)0;

    private void SetPixel(int x, int y, ushort c)
    {
        if ((uint)x < Width && (uint)y < Height) Pixels[y * Width + x] = c;
    }

    private void HLine(int x, int y, int w, ushort c)
    {
        if ((uint)y >= Height || w <= 0) return;
        int x0 = Math.Max(0, x), x1 = Math.Min(Width, x + w);
        for (int i = x0; i < x1; i++) Pixels[y * Width + i] = c;
    }

    private void VLine(int x, int y, int h, ushort c)
    {
        for (int i = 0; i < h; i++) SetPixel(x, y + i, c);
    }

    private void DrawLine(int x0, int y0, int x1, int y1, ushort c)
    {
        int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
        int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
        int err = dx + dy;
        while (true)
        {
            SetPixel(x0, y0, c);
            if (x0 == x1 && y0 == y1) break;
            int e2 = 2 * err;
            if (e2 >= dy) { err += dy; x0 += sx; }
            if (e2 <= dx) { err += dx; y0 += sy; }
        }
    }

    private void DrawRect(int x, int y, int w, int h, ushort c)
    {
        if (w <= 0 || h <= 0) return;
        HLine(x, y, w, c);
        HLine(x, y + h - 1, w, c);
        VLine(x, y, h, c);
        VLine(x + w - 1, y, h, c);
    }

    private void FillRect(int x, int y, int w, int h, ushort c)
    {
        for (int i = 0; i < h; i++) HLine(x, y + i, w, c);
    }

    // midpoint circle as Adafruit GFX / TFT_eSPI
    private void DrawCircle(int x0, int y0, int r, ushort c)
    {
        if (r < 0) return;
        int f = 1 - r, ddx = 1, ddy = -2 * r, x = 0, y = r;
        SetPixel(x0, y0 + r, c); SetPixel(x0, y0 - r, c); SetPixel(x0 + r, y0, c); SetPixel(x0 - r, y0, c);
        while (x < y)
        {
            if (f >= 0) { y--; ddy += 2; f += ddy; }
            x++; ddx += 2; f += ddx;
            SetPixel(x0 + x, y0 + y, c); SetPixel(x0 - x, y0 + y, c);
            SetPixel(x0 + x, y0 - y, c); SetPixel(x0 - x, y0 - y, c);
            SetPixel(x0 + y, y0 + x, c); SetPixel(x0 - y, y0 + x, c);
            SetPixel(x0 + y, y0 - x, c); SetPixel(x0 - y, y0 - x, c);
        }
    }

    private void FillCircle(int x0, int y0, int r, ushort c)
    {
        if (r < 0) return;
        for (int dy = -r; dy <= r; dy++)
        {
            int dx = (int)Math.Floor(Math.Sqrt(r * r - dy * dy) + 0.5);
            HLine(x0 - dx, y0 + dy, 2 * dx + 1, c);
        }
    }

    private void FillTriangle(int x0, int y0, int x1, int y1, int x2, int y2, ushort c)
    {
        // sort by y
        if (y0 > y1) { (x0, x1) = (x1, x0); (y0, y1) = (y1, y0); }
        if (y1 > y2) { (x1, x2) = (x2, x1); (y1, y2) = (y2, y1); }
        if (y0 > y1) { (x0, x1) = (x1, x0); (y0, y1) = (y1, y0); }
        if (y0 == y2)
        {
            int a = Math.Min(x0, Math.Min(x1, x2)), b = Math.Max(x0, Math.Max(x1, x2));
            HLine(a, y0, b - a + 1, c);
            return;
        }
        for (int y = y0; y <= y2; y++)
        {
            double xa = x0 + (double)(x2 - x0) * (y - y0) / (y2 - y0);
            double xb = y < y1
                ? (y1 == y0 ? x1 : x0 + (double)(x1 - x0) * (y - y0) / (y1 - y0))
                : (y2 == y1 ? x1 : x1 + (double)(x2 - x1) * (y - y1) / (y2 - y1));
            int a = (int)Math.Round(Math.Min(xa, xb)), b = (int)Math.Round(Math.Max(xa, xb));
            HLine(a, y, b - a + 1, c);
        }
    }

    private void DrawText(int x, int y, ushort fg, ushort bg, int size, ReadOnlySpan<byte> text)
    {
        bool opaque = fg != bg;
        foreach (byte ch in text)
        {
            for (int col = 0; col < 6; col++)
            {
                int bits = col < 5 ? GlcdFont.Data[ch * 5 + col] : 0;
                for (int row = 0; row < 8; row++)
                {
                    bool on = (bits >> row & 1) != 0;
                    if (!on && !opaque) continue;
                    ushort c = on ? fg : bg;
                    if (size == 1) SetPixel(x + col, y + row, c);
                    else FillRect(x + col * size, y + row * size, size, size, c);
                }
            }
            x += 6 * size;
        }
    }

    private void DrawBitmap(int x, int y, int w, int h, ushort fg, ushort bg, ReadOnlySpan<byte> bits)
    {
        bool opaque = fg != bg;
        int stride = (w + 7) / 8;
        for (int row = 0; row < h; row++)
            for (int col = 0; col < w; col++)
            {
                int i = row * stride + col / 8;
                if (i >= bits.Length) return;
                bool on = (bits[i] & 0x80 >> (col & 7)) != 0;
                if (on) SetPixel(x + col, y + row, fg);
                else if (opaque) SetPixel(x + col, y + row, bg);
            }
    }

    /// <summary>2024 demo: the player's ship at x (one byte), y = 200, on a cleared line.</summary>
    private void DrawShip(int x)
    {
        FillRect(0, 184, Width, 40, 0);
        ushort body = GfxProtocol.Rgb(80, 200, 255), flame = GfxProtocol.Rgb(255, 160, 40);
        FillTriangle(x + 16, 186, x + 4, 214, x + 28, 214, body);
        FillRect(x + 12, 214, 8, 4, flame);
    }

    /// <summary>Copies the screen as 32-bit BGRA (for the UI).</summary>
    public void CopyBgra(int[] target)
    {
        lock (_lock)
        {
            ushort[] source = _synced ? _shown : Pixels;
            for (int i = 0; i < source.Length; i++)
            {
                ushort p = source[i];
                int r = (p >> 11) & 0x1F, g = (p >> 5) & 0x3F, b = p & 0x1F;
                target[i] = unchecked((int)0xFF000000) | (r << 3 | r >> 2) << 16 | (g << 2 | g >> 4) << 8 | (b << 3 | b >> 2);
            }
        }
    }
}
