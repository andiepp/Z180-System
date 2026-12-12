/*
 * Z180 Studio - aZ80 VDP library (see vdp.h). Sends ANSI escape sequences to the console.
 */
#include "scm.h"
#include "vdp.h"

static void put(uint8_t b)
{
    scm_put_raw(b);
}

void vdp_putc(char c)
{
    put((uint8_t)c);
}

void vdp_print(const char *s)
{
    while (*s) put((uint8_t)*s++);
}

void vdp_number(uint16_t n)
{
    char digits[5];
    uint8_t i = 0;
    do {
        digits[i++] = (char)('0' + n % 10);
        n /= 10;
    } while (n);
    while (i) put((uint8_t)digits[--i]);
}

/* ESC [ */
static void csi(void)
{
    put(0x1B);
    put('[');
}

static void sep(void)
{
    put(';');
}

/* ESC [ a ; b ; c ; d final  (count = number of parameters) */
static void seq(uint8_t count, uint16_t a, uint16_t b, uint16_t c, uint16_t d, char final)
{
    csi();
    vdp_number(a);
    if (count > 1) { sep(); vdp_number(b); }
    if (count > 2) { sep(); vdp_number(c); }
    if (count > 3) { sep(); vdp_number(d); }
    put((uint8_t)final);
}

/* ---- text ----------------------------------------------------------------------------------- */

void vdp_clear(void)            { seq(1, 2, 0, 0, 0, 'J'); }
void vdp_goto(uint8_t column, uint8_t row) { seq(2, row + 1, column + 1, 0, 0, 'H'); }
void vdp_clear_line(void)       { csi(); put('K'); }
void vdp_color(uint8_t fg)      { seq(3, 38, 5, fg, 0, 'm'); }
void vdp_background(uint8_t bg) { seq(3, 48, 5, bg, 0, 'm'); }
void vdp_normal(void)           { seq(1, 0, 0, 0, 0, 'm'); }
void vdp_reverse(void)          { seq(1, 7, 0, 0, 0, 'm'); }
void vdp_blink(void)            { seq(1, 5, 0, 0, 0, 'm'); }
void vdp_scroll(uint8_t lines)  { seq(1, lines, 0, 0, 0, 'S'); }
void vdp_screen_color(uint8_t color) { seq(3, 49, 5, color, 0, 'm'); }
void vdp_reset(void)            { csi(); put('c'); }

void vdp_cursor(uint8_t shape)
{
    csi();
    vdp_number(shape);
    put(' ');
    put('q');
}

void vdp_columns(uint8_t columns)
{
    csi();
    put('=');
    vdp_number(columns == 40 ? 40 : 80);
    put('h');
}

void vdp_palette(uint8_t index, uint8_t r, uint8_t g, uint8_t b)
{
    csi();
    vdp_number(50); sep();
    vdp_number(index); sep();
    vdp_number(r); sep();
    vdp_number(g); sep();
    vdp_number(b);
    put('m');
}

/* ---- graphics ------------------------------------------------------------------------------- */

void vdp_gfx_clear(void)                               { seq(1, 99, 0, 0, 0, 'g'); }
void vdp_move(int16_t x, int16_t y)                    { seq(3, 1, (uint16_t)x, (uint16_t)y, 0, 'g'); }
void vdp_move_rel(int16_t dx, int16_t dy)              { seq(3, 2, (uint16_t)dx, (uint16_t)dy, 0, 'g'); }
void vdp_plot(int16_t x, int16_t y, uint8_t color)     { seq(4, 4, (uint16_t)x, (uint16_t)y, color, 'g'); }
void vdp_line_to(int16_t x, int16_t y, uint8_t color)  { seq(4, 6, (uint16_t)x, (uint16_t)y, color, 'g'); }
void vdp_line_rel(int16_t dx, int16_t dy, uint8_t color) { seq(4, 7, (uint16_t)dx, (uint16_t)dy, color, 'g'); }
void vdp_rect(int16_t w, int16_t h, uint8_t color)     { seq(4, 10, (uint16_t)w, (uint16_t)h, color, 'g'); }
void vdp_fill_rect(int16_t w, int16_t h, uint8_t color) { seq(4, 11, (uint16_t)w, (uint16_t)h, color, 'g'); }
void vdp_circle(int16_t r, uint8_t color)              { seq(3, 20, (uint16_t)r, color, 0, 'g'); }
void vdp_fill_circle(int16_t r, uint8_t color)         { seq(3, 21, (uint16_t)r, color, 0, 'g'); }

void vdp_box(int16_t x, int16_t y, int16_t w, int16_t h, uint8_t color)
{
    vdp_move(x, y);
    vdp_line_to(x + w - 1, y, color);
    vdp_line_to(x + w - 1, y + h - 1, color);
    vdp_line_to(x, y + h - 1, color);
    vdp_line_to(x, y, color);
}

/* ---- sprites -------------------------------------------------------------------------------- */

void vdp_sprite_show(uint8_t n, uint8_t on)            { seq(3, 80, n, on ? 1 : 0, 0, 'm'); }
void vdp_sprite_move(uint8_t n, int16_t x, int16_t y)  { seq(4, 81, n, (uint16_t)x, (uint16_t)y, 'm'); }
void vdp_sprite_speed(uint8_t n, int8_t dx, int8_t dy) { seq(4, 82, n, (uint8_t)dx, (uint8_t)dy, 'm'); }

void vdp_sprite_size(uint8_t n, uint8_t w, uint8_t h, uint8_t flags)
{
    seq(4, 83, n, w, h, ';');               /* five numbers: the fifth by hand */
    vdp_number(flags);
    put('m');
}

/* the image bytes, binary; a colour outside 0..255 (VDP_CLEAR = 65535) means clear */
static void image(const uint8_t *p, uint16_t count)
{
    while (count--) put(*p++);
}

void vdp_sprite_bits(uint8_t n, uint8_t w, uint8_t h, const uint8_t *bits, uint8_t fg, int16_t bg)
{
    seq(4, 84, n, fg, (uint16_t)bg, 'm');
    image(bits, (uint16_t)((w + 7) >> 3) * h);
}

void vdp_sprite_pixels(uint8_t n, uint8_t w, uint8_t h, const uint8_t *pixels, int16_t clear)
{
    seq(3, 85, n, (uint16_t)clear, 0, 'm');
    image(pixels, (uint16_t)w * h);
}

/* ---- sound ---------------------------------------------------------------------------------- */

void vdp_tone(uint16_t hz, uint16_t ms)
{
    if (hz) seq(2, hz, ms, 0, 0, 'N');
    else seq(1, 0, 0, 0, 0, 'N');
}

void vdp_beep(void)
{
    put(0x07);
}

/* ---- mouse, cursor, keys -------------------------------------------------------------------- */

void vdp_pointer(uint8_t type)
{
    csi();
    put('?');
    vdp_number(type == VDP_POINTER_POINT ? 1032 : type == VDP_POINTER_CROSS ? 1033 : 1030);
    put('h');
}

/* Next console byte, or -1 after about a second without one. */
/* Keys typed while a program waits for an answer: vdp_key hands them out afterwards. */
static uint8_t pending[8], pending_n;

static int16_t read_byte(void)
{
    uint16_t n;
    for (n = 0; n < 20000; n++)
        if (scm_kbhit()) return (uint8_t)scm_getc();
    return -1;
}

/* The answer ESC [ v0 ; v1 ; ... R : up to 3 numbers. Returns how many arrived, 0 on a timeout. */
static uint8_t read_answer(uint16_t *v, uint8_t count)
{
    int16_t c;
    uint8_t i = 0;
    for (;;) {
        c = read_byte();
        if (c < 0) return 0;
        if (c == 0x1B) break;
        if (pending_n < sizeof(pending)) pending[pending_n++] = (uint8_t)c;    /* a key typed before the answer */
    }
    if (read_byte() != '[') return 0;
    v[0] = v[1] = v[2] = 0;
    for (;;) {
        c = read_byte();
        if (c < 0) return 0;
        if (c >= '0' && c <= '9') { if (i < count) v[i] = v[i] * 10 + (uint16_t)(c - '0'); }
        else if (c == ';') i++;
        else if (c == 'R') return i + 1;
        else if (c != '-') return 0;
    }
}

uint8_t vdp_get_mouse(int16_t *x, int16_t *y, uint8_t *buttons)
{
    uint16_t v[3];
    seq(1, 9, 0, 0, 0, 'n');
    if (read_answer(v, 3) != 3) return 0;
    *y = (int16_t)v[0];                 /* the card sends y first */
    *x = (int16_t)v[1];
    *buttons = (uint8_t)v[2];
    return 1;
}

uint8_t vdp_get_cursor(uint8_t *column, uint8_t *row)
{
    uint16_t v[3];
    seq(1, 6, 0, 0, 0, 'n');
    if (read_answer(v, 2) != 2) return 0;
    *row = (uint8_t)v[0];               /* row first, both 0-based */
    *column = (uint8_t)v[1];
    return 1;
}

uint8_t vdp_version(void)
{
    uint16_t v[3];
    csi(); put('s');
    seq(2, 1, 1, 0, 0, 'H');
    seq(1, 2, 0, 0, 0, 'd');
    seq(1, 6, 0, 0, 0, 'n');
    csi(); put('u');
    if (read_answer(v, 2) != 2) return 0;
    return v[0] == 1 ? 10 : 9;
}

uint8_t vdp_key(void)
{
    int16_t c;
    uint8_t i;
    if (pending_n) {
        c = pending[0];
        pending_n--;
        for (i = 0; i < pending_n; i++) pending[i] = pending[i + 1];
        return (uint8_t)c;
    }
    if (!scm_kbhit()) return 0;
    c = (uint8_t)scm_getc();
    if (c != 0x1B) return (uint8_t)c;
    /* ESC [ A..D, H from the cursor keys; a lone ESC is the Esc key */
    c = read_byte();
    if (c != '[') return 0x1B;
    c = read_byte();
    switch (c) {
    case 'A': return VDP_KEY_UP;
    case 'B': return VDP_KEY_DOWN;
    case 'C': return VDP_KEY_RIGHT;
    case 'D': return VDP_KEY_LEFT;
    case 'H': return VDP_KEY_HOME;
    }
    return 0;
}
