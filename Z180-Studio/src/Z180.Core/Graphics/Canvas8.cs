namespace Z180.Core.Graphics;

/// <summary>
/// An 8-bit (palette index) canvas that draws exactly like Adafruit_GFX's GFXcanvas8, the frame buffers of the
/// aZ80 VDP: same line, rectangle, circle and masked-bitmap algorithms, same clipping, 16-bit coordinates.
/// </summary>
public sealed class Canvas8
{
    public Canvas8(int width, int height)
    {
        Width = width;
        Height = height;
        Buffer = new byte[width * height];
    }

    public int Width { get; }
    public int Height { get; }

    /// <summary>Palette indices, row by row.</summary>
    public byte[] Buffer { get; }

    public byte this[int x, int y] => x >= 0 && y >= 0 && x < Width && y < Height ? Buffer[x + y * Width] : (byte)0;

    public void FillScreen(int color) => Array.Fill(Buffer, (byte)color);

    public void DrawPixel(int x, int y, int color)
    {
        short sx = (short)x, sy = (short)y;
        if (sx < 0 || sy < 0 || sx >= Width || sy >= Height) return;
        Buffer[sx + sy * Width] = (byte)color;
    }

    public void DrawFastVLine(int x, int y, int h, int color)
    {
        short sx = (short)x, sy = (short)y, sh = (short)h;
        if (sh < 0)
        {
            sh = (short)-sh;
            sy = (short)(sy - (sh - 1));
            if (sy < 0) { sh = (short)(sh + sy); sy = 0; }
        }
        if (sx < 0 || sx >= Width || sy >= Height || sy + sh - 1 < 0) return;
        if (sy < 0) { sh = (short)(sh + sy); sy = 0; }
        if (sy + sh > Height) sh = (short)(Height - sy);
        for (int i = 0, p = sy * Width + sx; i < sh; i++, p += Width) Buffer[p] = (byte)color;
    }

    public void DrawFastHLine(int x, int y, int w, int color)
    {
        short sx = (short)x, sy = (short)y, sw = (short)w;
        if (sw < 0)
        {
            sw = (short)-sw;
            sx = (short)(sx - (sw - 1));
            if (sx < 0) { sw = (short)(sw + sx); sx = 0; }
        }
        if (sy < 0 || sy >= Height || sx >= Width || sx + sw - 1 < 0) return;
        if (sx < 0) { sw = (short)(sw + sx); sx = 0; }
        if (sx + sw >= Width) sw = (short)(Width - sx);
        Array.Fill(Buffer, (byte)color, sy * Width + sx, Math.Max(0, (int)sw));
    }

    /// <summary>drawLine: vertical and horizontal lines as fast lines, all others with writeLine (Bresenham).</summary>
    public void DrawLine(int x0, int y0, int x1, int y1, int color)
    {
        short a0 = (short)x0, b0 = (short)y0, a1 = (short)x1, b1 = (short)y1;
        if (a0 == a1)
        {
            if (b0 > b1) (b0, b1) = (b1, b0);
            DrawFastVLine(a0, b0, (short)(b1 - b0 + 1), color);
        }
        else if (b0 == b1)
        {
            if (a0 > a1) (a0, a1) = (a1, a0);
            DrawFastHLine(a0, b0, (short)(a1 - a0 + 1), color);
        }
        else WriteLine(a0, b0, a1, b1, color);
    }

    private void WriteLine(short x0, short y0, short x1, short y1, int color)
    {
        bool steep = Math.Abs(y1 - y0) > Math.Abs(x1 - x0);
        if (steep) { (x0, y0) = (y0, x0); (x1, y1) = (y1, x1); }
        if (x0 > x1) { (x0, x1) = (x1, x0); (y0, y1) = (y1, y0); }
        short dx = (short)(x1 - x0), dy = (short)Math.Abs(y1 - y0);
        short err = (short)(dx / 2);
        short ystep = (short)(y0 < y1 ? 1 : -1);
        for (int x = x0; x <= x1; x++)
        {
            if (steep) DrawPixel(y0, x, color);
            else DrawPixel(x, y0, color);
            err = (short)(err - dy);
            if (err < 0)
            {
                y0 = (short)(y0 + ystep);
                err = (short)(err + dx);
            }
        }
    }

    public void DrawRect(int x, int y, int w, int h, int color)
    {
        short sx = (short)x, sy = (short)y, sw = (short)w, sh = (short)h;
        DrawFastHLine(sx, sy, sw, color);
        DrawFastHLine(sx, (short)(sy + sh - 1), sw, color);
        DrawFastVLine(sx, sy, sh, color);
        DrawFastVLine((short)(sx + sw - 1), sy, sh, color);
    }

    public void FillRect(int x, int y, int w, int h, int color)
    {
        short sx = (short)x, sy = (short)y, sw = (short)w, sh = (short)h;
        for (int i = sx; i < sx + sw; i++) DrawFastVLine(i, sy, sh, color);
    }

    public void DrawCircle(int cx, int cy, int radius, int color)
    {
        short x0 = (short)cx, y0 = (short)cy, r = (short)radius;
        short f = (short)(1 - r), ddFx = 1, ddFy = (short)(-2 * r), x = 0, y = r;
        DrawPixel(x0, y0 + r, color);
        DrawPixel(x0, y0 - r, color);
        DrawPixel(x0 + r, y0, color);
        DrawPixel(x0 - r, y0, color);
        while (x < y)
        {
            if (f >= 0)
            {
                y--;
                ddFy = (short)(ddFy + 2);
                f = (short)(f + ddFy);
            }
            x++;
            ddFx = (short)(ddFx + 2);
            f = (short)(f + ddFx);
            DrawPixel(x0 + x, y0 + y, color);
            DrawPixel(x0 - x, y0 + y, color);
            DrawPixel(x0 + x, y0 - y, color);
            DrawPixel(x0 - x, y0 - y, color);
            DrawPixel(x0 + y, y0 + x, color);
            DrawPixel(x0 - y, y0 + x, color);
            DrawPixel(x0 + y, y0 - x, color);
            DrawPixel(x0 - y, y0 - x, color);
        }
    }

    public void FillCircle(int cx, int cy, int radius, int color)
    {
        short x0 = (short)cx, y0 = (short)cy, r = (short)radius;
        DrawFastVLine(x0, (short)(y0 - r), (short)(2 * r + 1), color);
        FillCircleHelper(x0, y0, r, 3, 0, color);
    }

    private void FillCircleHelper(short x0, short y0, short r, int corners, short delta, int color)
    {
        short f = (short)(1 - r), ddFx = 1, ddFy = (short)(-2 * r), x = 0, y = r, px = x, py = y;
        delta++;
        while (x < y)
        {
            if (f >= 0)
            {
                y--;
                ddFy = (short)(ddFy + 2);
                f = (short)(f + ddFy);
            }
            x++;
            ddFx = (short)(ddFx + 2);
            f = (short)(f + ddFx);
            if (x < y + 1)
            {
                if ((corners & 1) != 0) DrawFastVLine((short)(x0 + x), (short)(y0 - y), (short)(2 * y + delta), color);
                if ((corners & 2) != 0) DrawFastVLine((short)(x0 - x), (short)(y0 - y), (short)(2 * y + delta), color);
            }
            if (y != py)
            {
                if ((corners & 1) != 0) DrawFastVLine((short)(x0 + py), (short)(y0 - px), (short)(2 * px + delta), color);
                if ((corners & 2) != 0) DrawFastVLine((short)(x0 - py), (short)(y0 - px), (short)(2 * px + delta), color);
                py = y;
            }
            px = x;
        }
    }

    /// <summary>drawGrayscaleBitmap with a 1-bit mask (rows padded to bytes, MSB left, 1 = opaque).</summary>
    public void DrawMaskedBitmap(int x, int y, byte[] bitmap, byte[] mask, int w, int h)
    {
        int bw = (w + 7) / 8;
        byte b = 0;
        for (int j = 0; j < h; j++, y++)
            for (int i = 0; i < w; i++)
            {
                if ((i & 7) != 0) b <<= 1;
                else b = mask[j * bw + i / 8];
                if ((b & 0x80) != 0) DrawPixel(x + i, y, bitmap[j * w + i]);
            }
    }
}
