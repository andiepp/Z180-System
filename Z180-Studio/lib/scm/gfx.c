/* Z180 Studio - graphics frames for the 320 x 240 display (see gfx.h) */
#include "gfx.h"
#include "scm.h"

static uint8_t gfx_dev = GFX_CONSOLE;

void gfx_device(uint8_t device)
{
    gfx_dev = device;
}

uint16_t gfx_count;

static void put(uint8_t b)
{
    gfx_count++;
    if (gfx_dev == GFX_CONSOLE) scm_put_raw(b);      /* the current console */
    else scm_putc_dev(gfx_dev, (char)b);             /* SCM API 11h: device 1..6 */
}

static void word(int16_t w)
{
    put((uint8_t)w);
    put((uint8_t)((uint16_t)w >> 8));
}

static void head(uint8_t cmd, uint8_t parameter_bytes)
{
    put(0x08);
    put(parameter_bytes + 1);
    put(cmd);
}

void gfx_clear(uint16_t color)
{
    head(0x10, 2);
    word(color);
}

void gfx_pixel(int16_t x, int16_t y, uint16_t color)
{
    head(0x11, 6);
    word(x); word(y); word(color);
}

static void four(uint8_t cmd, int16_t a, int16_t b, int16_t c, int16_t d, uint16_t color)
{
    head(cmd, 10);
    word(a); word(b); word(c); word(d); word(color);
}

void gfx_line(int16_t x0, int16_t y0, int16_t x1, int16_t y1, uint16_t color) { four(0x12, x0, y0, x1, y1, color); }
void gfx_rect(int16_t x, int16_t y, int16_t w, int16_t h, uint16_t color) { four(0x13, x, y, w, h, color); }
void gfx_fill_rect(int16_t x, int16_t y, int16_t w, int16_t h, uint16_t color) { four(0x14, x, y, w, h, color); }

static void circle(uint8_t cmd, int16_t x, int16_t y, int16_t r, uint16_t color)
{
    head(cmd, 8);
    word(x); word(y); word(r); word(color);
}

void gfx_circle(int16_t x, int16_t y, int16_t r, uint16_t color) { circle(0x15, x, y, r, color); }
void gfx_fill_circle(int16_t x, int16_t y, int16_t r, uint16_t color) { circle(0x16, x, y, r, color); }

static void triangle(uint8_t cmd, int16_t x0, int16_t y0, int16_t x1, int16_t y1, int16_t x2, int16_t y2, uint16_t color)
{
    head(cmd, 14);
    word(x0); word(y0); word(x1); word(y1); word(x2); word(y2); word(color);
}

void gfx_triangle(int16_t x0, int16_t y0, int16_t x1, int16_t y1, int16_t x2, int16_t y2, uint16_t color)
{
    triangle(0x17, x0, y0, x1, y1, x2, y2, color);
}

void gfx_fill_triangle(int16_t x0, int16_t y0, int16_t x1, int16_t y1, int16_t x2, int16_t y2, uint16_t color)
{
    triangle(0x18, x0, y0, x1, y1, x2, y2, color);
}

void gfx_text(int16_t x, int16_t y, const char *text, uint16_t fg, uint16_t bg, uint8_t size)
{
    uint8_t n = 0;
    const char *p = text;
    while (*p && n < 240) { p++; n++; }
    head(0x19, 9 + n);
    word(x); word(y); word(fg); word(bg); put(size);
    while (n--) put((uint8_t)*text++);
}

void gfx_bitmap(int16_t x, int16_t y, uint8_t w, uint8_t h, const uint8_t *bits, uint16_t fg, uint16_t bg)
{
    uint8_t n = (uint8_t)(((w + 7) >> 3) * h);
    head(0x1A, 10 + n);
    word(x); word(y); put(w); put(h); word(fg); word(bg);
    while (n--) put(*bits++);
}

void gfx_mouse(uint8_t on)
{
    head(0x1B, 1);
    put(on);
}

void gfx_buttons(uint8_t on)
{
    gfx_mouse(on ? 2 : 0);
}

void gfx_inputs(uint8_t mask)
{
    gfx_mouse(mask);
}

void gfx_led(uint8_t state)
{
    head(0x1D, 1);
    put(state);
}

void gfx_sound(uint8_t note, uint16_t ms)
{
    head(0x1E, 3);
    put(note);
    word((int16_t)ms);
}

void gfx_show(void)
{
    head(0x1C, 0);
}

/* The 5 characters after GFX_CLICK: x (3 hex digits), y (2 hex digits). */
void gfx_get_click(int16_t *x, int16_t *y)
{
    uint8_t i, c;
    int16_t v = 0;

    for (i = 0; i < 5; i++) {
        if (i == 3) {
            *x = v;
            v = 0;
        }
        c = (uint8_t)scm_getc() - '0';
        if (c > 9) c -= 7;
        v = (v << 4) + (c & 15);
    }
    *y = v;
}
