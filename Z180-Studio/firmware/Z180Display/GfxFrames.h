// Z180 graphics frames -> TFT_eSPI. Same protocol and checks as Z180 Studio (Z180.Core/Graphics).
#pragma once
#include <TFT_eSPI.h>

class GfxFrames
{
public:
    explicit GfxFrames(TFT_eSPI &tft) : _tft(tft) {}

    /// Feeds one byte from input channel 0 or 1 (each channel has its own frame parser).
    void feed(int channel, uint8_t b)
    {
        Parser &p = _parser[channel & 1];
        if (p.count == 0)
        {
            if (b == 0x08) p.buf[p.count++] = b;   // a frame may start; everything else is text
            return;
        }
        p.buf[p.count++] = b;
        if (p.count == 3 && !valid(p.buf[2], p.buf[1]))
        {
            // 08h was text (e.g. a backspace): look at the following bytes again
            uint8_t rest[2] = { p.buf[1], p.buf[2] };
            p.count = 0;
            feed(channel, rest[0]);
            feed(channel, rest[1]);
            return;
        }
        if (p.count >= 3 && p.count == p.buf[1] + 2)
        {
            execute(p.buf + 2, p.count - 2);
            p.count = 0;
        }
    }

    uint32_t framesExecuted = 0;

private:
    struct Parser
    {
        uint8_t buf[260];
        int count = 0;
    };

    TFT_eSPI &_tft;
    Parser _parser[2];

    static int parameterBytes(uint8_t cmd)
    {
        switch (cmd)
        {
            case 0x01: return 1;    // SHIP (2024 demo)
            case 0x10: return 2;    // CLEAR
            case 0x11: return 6;    // PIXEL
            case 0x12: case 0x13: case 0x14: return 10;   // LINE RECT FILLRECT
            case 0x15: case 0x16: return 8;               // CIRCLE FILLCIRCLE
            case 0x17: case 0x18: return 14;              // TRIANGLE FILLTRIANGLE
            case 0x19: case 0x1A: return -1;              // TEXT BITMAP
            case 0x1B: return 1;                          // MOUSE (Z180 Studio only: nothing to do here)
            case 0x1C: return 0;                          // SHOW (the CYD draws at once)
            case 0x1D: return 1;                          // LED (Studio 1.9: the CYD has none)
            case 0x1E: return 3;                          // SOUND (Studio 1.9: the CYD has none)
            default: return -2;
        }
    }

    static bool valid(uint8_t cmd, int len)
    {
        int p = parameterBytes(cmd);
        if (p == -2) return false;
        if (p >= 0) return len == p + 1;
        return cmd == 0x19 ? len >= 10 : len >= 12;
    }

    static int16_t w(const uint8_t *f, int i) { return (int16_t)(f[i] | f[i + 1] << 8); }

    void execute(const uint8_t *f, int n)
    {
        switch (f[0])
        {
            case 0x01: ship(f[1]); break;
            case 0x10: _tft.fillScreen((uint16_t)w(f, 1)); break;
            case 0x11: _tft.drawPixel(w(f, 1), w(f, 3), (uint16_t)w(f, 5)); break;
            case 0x12: _tft.drawLine(w(f, 1), w(f, 3), w(f, 5), w(f, 7), (uint16_t)w(f, 9)); break;
            case 0x13: _tft.drawRect(w(f, 1), w(f, 3), w(f, 5), w(f, 7), (uint16_t)w(f, 9)); break;
            case 0x14: _tft.fillRect(w(f, 1), w(f, 3), w(f, 5), w(f, 7), (uint16_t)w(f, 9)); break;
            case 0x15: _tft.drawCircle(w(f, 1), w(f, 3), w(f, 5), (uint16_t)w(f, 7)); break;
            case 0x16: _tft.fillCircle(w(f, 1), w(f, 3), w(f, 5), (uint16_t)w(f, 7)); break;
            case 0x17: _tft.drawTriangle(w(f, 1), w(f, 3), w(f, 5), w(f, 7), w(f, 9), w(f, 11), (uint16_t)w(f, 13)); break;
            case 0x18: _tft.fillTriangle(w(f, 1), w(f, 3), w(f, 5), w(f, 7), w(f, 9), w(f, 11), (uint16_t)w(f, 13)); break;
            case 0x19:
            {
                uint16_t fg = (uint16_t)w(f, 5), bg = (uint16_t)w(f, 7);
                _tft.setTextFont(1);
                _tft.setTextSize(f[9] ? f[9] : 1);
                if (fg == bg) _tft.setTextColor(fg); else _tft.setTextColor(fg, bg);
                int16_t x = w(f, 1), y = w(f, 3);
                for (int i = 10; i < n; i++)
                {
                    _tft.drawChar(x, y, f[i], fg, fg == bg ? fg : bg, f[9] ? f[9] : 1);
                    x += 6 * (f[9] ? f[9] : 1);
                }
                break;
            }
            case 0x1A:
            {
                uint16_t fg = (uint16_t)w(f, 7), bg = (uint16_t)w(f, 9);
                if (fg == bg) _tft.drawBitmap(w(f, 1), w(f, 3), f + 11, f[5], f[6], fg);
                else _tft.drawBitmap(w(f, 1), w(f, 3), f + 11, f[5], f[6], fg, bg);
                break;
            }
        }
        framesExecuted++;
    }

    // 2024 demo: the player's ship at x, y = 200
    void ship(int x)
    {
        _tft.fillRect(0, 184, 320, 40, TFT_BLACK);
        uint16_t body = _tft.color565(80, 200, 255), flame = _tft.color565(255, 160, 40);
        _tft.fillTriangle(x + 16, 186, x + 4, 214, x + 28, 214, body);
        _tft.fillRect(x + 12, 214, 8, 4, flame);
    }
};
