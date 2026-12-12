/*
 * Z180 Studio - gfx.h on the aZ80 VDP (see vgfx.h). Sends ANSI escape sequences to the console.
 */
#include "scm.h"
#include "vgfx.h"

uint16_t gfx_count;
uint8_t vgfx_fixed;

static int16_t cur_x, cur_y;          /* the card's graphics cursor */
static uint8_t text_fg, text_bg;      /* text colours last sent */
static uint8_t used[30][5];           /* text cells with something in them: a bit per column */
static const uint8_t bit[8] = { 0x80, 0x40, 0x20, 0x10, 0x08, 0x04, 0x02, 0x01 };

/* The card's palette 0..247 (r, g, b); 248..255 cycle and are not used. */
static const uint8_t palette[248 * 3] = {
    0,0,0, 255,0,0, 0,255,0, 255,255,0, 0,0,255, 255,0,255, 0,255,255, 255,255,255,   /* 0 */
    0,0,0, 255,0,0, 0,255,0, 255,255,0, 0,0,255, 255,0,255, 0,255,255, 255,255,255,   /* 8 */
    255,255,255, 239,239,239, 222,223,222, 206,207,206, 189,190,189, 173,174,173, 156,158,156, 140,142,140,   /* 16 */
    123,125,123, 107,109,107, 90,93,90, 74,77,74, 66,69,66, 49,52,49, 33,36,33, 16,20,16,   /* 24 */
    0,4,0, 189,166,140, 181,162,140, 173,154,132, 165,146,123, 156,138,115, 148,130,107, 140,121,99,   /* 32 */
    132,113,90, 123,105,82, 115,97,74, 107,89,66, 99,81,57, 90,73,49, 82,65,41, 74,60,33,   /* 40 */
    66,48,24, 189,121,74, 181,113,66, 173,109,66, 165,105,57, 156,97,57, 140,93,49, 132,85,49,   /* 48 */
    123,81,41, 115,77,41, 107,69,33, 90,65,33, 82,60,24, 74,52,24, 57,44,16, 49,40,16,   /* 56 */
    41,32,8, 255,235,222, 255,227,214, 255,219,198, 255,211,189, 255,207,181, 255,199,165, 255,190,156,   /* 64 */
    255,186,148, 255,178,132, 247,170,123, 239,162,115, 231,154,107, 222,146,99, 214,138,90, 206,130,82,   /* 72 */
    206,125,74, 255,239,222, 255,223,189, 255,203,148, 255,186,115, 255,170,82, 255,150,49, 255,134,24,   /* 80 */
    255,117,0, 247,109,0, 231,101,0, 222,93,0, 206,85,0, 189,77,0, 181,69,0, 165,60,0,   /* 88 */
    148,52,0, 255,255,239, 255,255,206, 255,255,173, 255,255,140, 255,255,107, 255,255,74, 255,255,41,   /* 96 */
    255,255,8, 255,255,0, 206,207,0, 173,174,0, 140,142,0, 107,109,0, 74,77,0, 41,44,0,   /* 104 */
    8,12,0, 255,255,115, 239,219,82, 214,186,66, 198,154,41, 173,121,24, 156,89,16, 132,65,0,   /* 112 */
    115,40,0, 255,223,222, 255,190,189, 255,158,156, 255,125,123, 255,93,90, 255,60,57, 255,28,24,   /* 120 */
    255,0,0, 239,0,0, 222,0,0, 206,0,0, 189,0,0, 173,0,0, 156,0,0, 140,0,0,   /* 128 */
    123,0,0, 107,0,0, 90,0,0, 74,0,0, 57,0,0, 41,0,0, 24,0,0, 8,0,0,   /* 136 */
    255,182,181, 247,162,165, 231,142,140, 222,121,123, 206,105,107, 189,89,90, 181,77,74, 165,60,57,   /* 144 */
    140,44,0, 132,36,0, 123,32,0, 115,24,0, 107,16,0, 99,8,0, 90,4,0, 82,0,0,   /* 152 */
    115,255,74, 115,243,74, 107,227,66, 99,211,66, 90,195,57, 82,178,49, 74,162,49, 66,146,41,   /* 160 */
    57,130,41, 49,113,33, 41,97,24, 33,81,24, 24,65,16, 16,48,8, 8,32,8, 0,12,0,   /* 168 */
    222,255,173, 198,231,148, 173,203,132, 148,174,107, 123,146,90, 99,117,66, 74,89,49, 49,60,24,   /* 176 */
    0,255,0, 0,223,0, 0,190,0, 0,158,0, 0,125,0, 0,93,0, 0,60,0, 0,28,0,   /* 184 */
    255,109,255, 255,0,255, 222,0,222, 189,0,189, 156,0,156, 123,0,123, 90,0,90, 57,0,57,   /* 192 */
    239,235,247, 198,199,231, 156,158,206, 115,117,189, 82,85,165, 66,65,132, 41,44,90, 24,24,49,   /* 200 */
    214,243,255, 189,235,255, 173,227,255, 148,223,255, 132,215,255, 107,207,255, 82,203,255, 57,190,255,   /* 208 */
    49,158,222, 41,142,189, 33,117,156, 24,93,123, 0,190,189, 0,125,123, 0,93,90, 0,60,57,   /* 216 */
    231,231,255, 198,199,255, 173,174,255, 140,142,255, 115,113,255, 82,81,255, 49,48,255, 24,24,255,   /* 224 */
    0,0,255, 0,0,231, 0,0,206, 0,0,181, 0,0,156, 0,0,132, 0,0,107, 0,0,82,   /* 232 */
    0,0,74, 0,0,57, 0,0,49, 0,0,33, 0,0,24, 0,0,8, 0,0,0, 0,255,255,   /* 240 */
};

static void put(uint8_t b)
{
    gfx_count++;
    scm_put_raw(b);
}

static const uint16_t tens[4] = { 10000, 1000, 100, 10 };

/* decimal, without division (the Z80 divides slowly) */
static void num(uint16_t n)
{
    uint8_t i, d, started = 0;

    for (i = 0; i < 4; i++) {
        d = 0;
        while (n >= tens[i]) {
            n -= tens[i];
            d++;
        }
        if (d || started) {
            put((uint8_t)('0' + d));
            started = 1;
        }
    }
    put((uint8_t)('0' + n));
}

static void csi(void)
{
    put(0x1B);
    put('[');
}

static void more(uint16_t n)
{
    put(';');
    num(n);
}

/* ESC [ cmd ; a ; b g  and  ESC [ cmd ; a ; b ; c g */
static void g2(uint8_t cmd, uint16_t a, uint16_t b)
{
    csi();
    num(cmd);
    more(a);
    more(b);
    put('g');
}

static void g3(uint8_t cmd, uint16_t a, uint16_t b, uint8_t c)
{
    csi();
    num(cmd);
    more(a);
    more(b);
    more(c);
    put('g');
}

static void move(int16_t x, int16_t y)
{
    if (x == cur_x && y == cur_y) return;
    g2(1, (uint16_t)x, (uint16_t)y);
    cur_x = x;
    cur_y = y;
}

/* ---- colours ---------------------------------------------------------------------------------- */

#define CACHE 24
static uint16_t cache_rgb[CACHE];
static uint8_t cache_idx[CACHE], cache_n, cache_next;

/* squares of 0..63 */
static const uint16_t square[64] = {
    0, 1, 4, 9, 16, 25, 36, 49, 64, 81, 100, 121, 144, 169, 196, 225,
    256, 289, 324, 361, 400, 441, 484, 529, 576, 625, 676, 729, 784, 841, 900, 961,
    1024, 1089, 1156, 1225, 1296, 1369, 1444, 1521, 1600, 1681, 1764, 1849, 1936, 2025, 2116, 2209,
    2304, 2401, 2500, 2601, 2704, 2809, 2916, 3025, 3136, 3249, 3364, 3481, 3600, 3721, 3844, 3969,
};

/* the square of the difference, in steps of 4 */
static uint16_t diff2(uint8_t a, uint8_t b)
{
    return square[(uint8_t)(a > b ? a - b : b - a) >> 2];
}

uint8_t vgfx_colour(uint16_t color)
{
    static uint8_t i, best, r, g, b, slot;
    static uint16_t d, best_d;
    static const uint8_t *p;

    for (i = 0; i < cache_n; i++)
        if (cache_rgb[i] == color) return cache_idx[i];
    r = (uint8_t)((color >> 8) & 0xF8);
    r |= r >> 5;
    g = (uint8_t)((color >> 3) & 0xFC);
    g |= g >> 6;
    b = (uint8_t)((color << 3) & 0xF8);
    b |= b >> 5;
    best = 0;
    best_d = 0xFFFF;
    p = palette;
    for (i = 0; i < 248; i++, p += 3) {
        /* squared differences, weighted 2:4:3 like the eye (at most 35721) */
        d = (diff2(p[0], r) << 1) + (diff2(p[1], g) << 2) + diff2(p[2], b) * 3;
        if (d < best_d) {
            best_d = d;
            best = i;
            if (!d) break;
        }
    }
    if (cache_n < CACHE) slot = cache_n++;
    else {
        slot = cache_next;
        if (++cache_next == CACHE) cache_next = 0;
    }
    cache_rgb[slot] = color;
    cache_idx[slot] = best;
    return best;
}

/* ---- text layer --------------------------------------------------------------------------------- */

static void text_goto(uint8_t col, uint8_t row)
{
    csi();
    num(row + 1);
    more(col + 1);
    put('H');
}

static void text_colours(uint8_t fg, uint8_t bg)
{
    if (fg != text_fg) {
        csi();
        num(38);
        more(5);
        more(fg);
        put('m');
        text_fg = fg;
    }
    if (bg != text_bg) {
        csi();
        num(48);
        more(5);
        more(bg);
        put('m');
        text_bg = bg;
    }
}

static void clear_used(void)
{
    uint8_t *u = &used[0][0];
    uint8_t n = sizeof used;

    while (n--) *u++ = 0;
}

/* Clears the text cells whose middle lies in the rectangle (a filled rectangle covers them). */
static void text_clear(int16_t x, int16_t y, int16_t w, int16_t h)
{
    static int16_t c0, c1, r0, r1;
    static uint8_t r, c, first, last, *u;

    c0 = x <= 4 ? 0 : (x + 3) >> 3;
    c1 = x + w - 5;
    r0 = y <= 4 ? 0 : (y + 3) >> 3;
    r1 = y + h - 5;
    if (c1 < 0 || r1 < 0) return;
    c1 >>= 3;
    r1 >>= 3;
    if (c1 > 39) c1 = 39;
    if (r1 > 29) r1 = 29;
    for (r = (uint8_t)r0; (int16_t)r <= r1; r++) {
        u = used[r];
        if (!(u[0] | u[1] | u[2] | u[3] | u[4])) continue;
        first = 255;
        last = 0;
        for (c = (uint8_t)c0; (int16_t)c <= c1; c++)
            if (u[c >> 3] & bit[c & 7]) {
                if (first == 255) first = c;
                last = c;
                u[c >> 3] &= (uint8_t)~bit[c & 7];
            }
        if (first == 255) continue;
        if (r == 29 && last == 39) last = 38;      /* the last cell would scroll the screen */
        text_goto(first, r);
        text_colours(text_fg, 0);
        for (c = first; c <= last; c++) put(' ');
    }
}

void gfx_text(int16_t x, int16_t y, const char *text, uint16_t fg, uint16_t bg, uint8_t size)
{
    static uint8_t col, row, end, f, b, ch;

    (void)size;
    if (x < 0 || y < -4 || y > 235 || !*text) return;
    col = (uint8_t)((x + 4) >> 3);
    row = (uint8_t)((y + 4) >> 3);
    end = row == 29 ? 39 : 40;                     /* the last cell would scroll the screen */
    if (col >= end) return;
    f = vgfx_colour(fg);
    b = fg == bg ? 0 : vgfx_colour(bg);
    text_goto(col, row);
    text_colours(f, b);
    while (*text && col < end) {
        ch = (uint8_t)*text++;
        if (ch < 32 || ch > 126) ch = ' ';
        put(ch);
        if (ch != ' ' || b) used[row][col >> 3] |= bit[col & 7];
        else used[row][col >> 3] &= (uint8_t)~bit[col & 7];
        col++;
    }
}

/* ---- graphics ------------------------------------------------------------------------------------- */

void gfx_device(uint8_t device)
{
    (void)device;
}

void gfx_clear(uint16_t color)
{
    uint8_t c = vgfx_colour(color);

    csi(); num(49); more(5); more(c); put('m');       /* the colour of ESC[99g */
    csi(); num(99); put('g');
    csi(); num(0); put('m');                          /* text background 0: transparent */
    csi(); num(2); put('J');
    text_bg = 0;
    cur_x = cur_y = 0;
    clear_used();
}

void gfx_pixel(int16_t x, int16_t y, uint16_t color)
{
    g3(4, (uint16_t)x, (uint16_t)y, vgfx_colour(color));
}

void gfx_line(int16_t x0, int16_t y0, int16_t x1, int16_t y1, uint16_t color)
{
    uint8_t c = vgfx_colour(color);

    move(x0, y0);
    g3(6, (uint16_t)x1, (uint16_t)y1, c);
    cur_x = x1;
    cur_y = y1;
}

/* a horizontal line from x0 to x1 */
static void hline(int16_t x0, int16_t x1, int16_t y, uint8_t c)
{
    int16_t t;

    if (x0 > x1) {
        t = x0;
        x0 = x1;
        x1 = t;
    }
    if (x0 == x1) {
        g3(4, (uint16_t)x0, (uint16_t)y, c);
        return;
    }
    move(x0, y);
    g3(6, (uint16_t)x1, (uint16_t)y, c);
    cur_x = x1;
}

/* ESC[10/11;w;h;cg: 1.9.9 makes it cursor + w wide, 1.9.10 w wide; the cursor moves by the numbers sent */
static void box(uint8_t cmd, int16_t x, int16_t y, int16_t w, int16_t h, uint16_t color)
{
    uint16_t pw, ph;
    uint8_t c;

    if (w <= 0 || h <= 0) return;
    c = vgfx_colour(color);
    move(x, y);
    pw = vgfx_fixed ? (uint16_t)w : (uint16_t)(w - x);
    ph = vgfx_fixed ? (uint16_t)h : (uint16_t)(h - y);
    g3(cmd, pw, ph, c);
    cur_x = (int16_t)((uint16_t)x + pw);
    cur_y = (int16_t)((uint16_t)y + ph);
}

void gfx_rect(int16_t x, int16_t y, int16_t w, int16_t h, uint16_t color)
{
    box(10, x, y, w, h, color);
}

void gfx_fill_rect(int16_t x, int16_t y, int16_t w, int16_t h, uint16_t color)
{
    box(11, x, y, w, h, color);
    text_clear(x, y, w, h);
}

void gfx_circle(int16_t x, int16_t y, int16_t r, uint16_t color)
{
    uint8_t c = vgfx_colour(color);

    move(x, y);
    csi(); num(20); more((uint16_t)r); more(c); put('g');
}

void gfx_fill_circle(int16_t x, int16_t y, int16_t r, uint16_t color)
{
    uint8_t c = vgfx_colour(color);

    move(x, y);
    csi(); num(21); more((uint16_t)r); more(c); put('g');
}

void gfx_triangle(int16_t x0, int16_t y0, int16_t x1, int16_t y1, int16_t x2, int16_t y2, uint16_t color)
{
    gfx_line(x0, y0, x1, y1, color);
    gfx_line(x1, y1, x2, y2, color);
    gfx_line(x2, y2, x0, y0, color);
}

/* a vertical line from y0 to y1 */
static void vline(int16_t x, int16_t y0, int16_t y1, uint8_t c)
{
    int16_t t;

    if (y0 > y1) {
        t = y0;
        y0 = y1;
        y1 = t;
    }
    if (y0 == y1) {
        g3(4, (uint16_t)x, (uint16_t)y0, c);
        return;
    }
    move(x, y0);
    g3(6, (uint16_t)x, (uint16_t)y1, c);
    cur_y = y1;
}

static uint8_t fill_c, fill_columns;

static void span(int16_t a, int16_t b, int16_t y)
{
    if (fill_columns) vline(y, a, b, fill_c);
    else hline(a, b, y, fill_c);
}

/* Adafruit_GFX fillTriangle: lines across the smaller extent (a line is one sequence on the card) */
void gfx_fill_triangle(int16_t x0, int16_t y0, int16_t x1, int16_t y1, int16_t x2, int16_t y2, uint16_t color)
{
    int16_t a, b, y, last, t, lo, hi;
    int16_t dx01, dy01, dx02, dy02, dx12, dy12;
    int32_t sa = 0, sb = 0;

    fill_c = vgfx_colour(color);
    lo = hi = x0;
    if (x1 < lo) lo = x1; else if (x1 > hi) hi = x1;
    if (x2 < lo) lo = x2; else if (x2 > hi) hi = x2;
    a = hi - lo;
    lo = hi = y0;
    if (y1 < lo) lo = y1; else if (y1 > hi) hi = y1;
    if (y2 < lo) lo = y2; else if (y2 > hi) hi = y2;
    fill_columns = a < hi - lo;
#define SWAP(p, q) { t = p; p = q; q = t; }
    if (fill_columns) { SWAP(x0, y0); SWAP(x1, y1); SWAP(x2, y2); }
    if (y0 > y1) { SWAP(y0, y1); SWAP(x0, x1); }
    if (y1 > y2) { SWAP(y2, y1); SWAP(x2, x1); }
    if (y0 > y1) { SWAP(y0, y1); SWAP(x0, x1); }
#undef SWAP
    if (y0 == y2) {
        a = b = x0;
        if (x1 < a) a = x1; else if (x1 > b) b = x1;
        if (x2 < a) a = x2; else if (x2 > b) b = x2;
        span(a, b, y0);
        return;
    }
    dx01 = x1 - x0; dy01 = y1 - y0;
    dx02 = x2 - x0; dy02 = y2 - y0;
    dx12 = x2 - x1; dy12 = y2 - y1;
    last = y1 == y2 ? y1 : y1 - 1;
    for (y = y0; y <= last; y++) {
        a = x0 + (int16_t)(sa / dy01);
        b = x0 + (int16_t)(sb / dy02);
        sa += dx01;
        sb += dx02;
        span(a, b, y);
    }
    sa = (int32_t)dx12 * (y - y1);
    sb = (int32_t)dx02 * (y - y0);
    for (; y <= y2; y++) {
        a = x1 + (int16_t)(sa / dy12);
        b = x0 + (int16_t)(sb / dy02);
        sa += dx12;
        sb += dx02;
        span(a, b, y);
    }
}

/* a horizontal run in colour c, with relative commands where the cursor allows (shorter) */
static void run(int16_t x0, int16_t x1, int16_t y, uint8_t c)
{
    if (cur_y == y && cur_x <= x0) {
        if (cur_x < x0) g2(2, (uint16_t)(x0 - cur_x), 0);
    } else g2(1, (uint16_t)x0, (uint16_t)y);
    g3(7, (uint16_t)(x1 - x0), 0, c);
    cur_x = x1;
    cur_y = y;
}

/* Row by row: the background as one line, then the runs of the foreground. No row stays empty for long,
   so a bitmap drawn again at about the same place does not flicker (see vgfx_uncover). */
void gfx_bitmap(int16_t x, int16_t y, uint8_t w, uint8_t h, const uint8_t *bits, uint16_t fg, uint16_t bg)
{
    static uint8_t stride, row, i, start, on, f, b, opaque;
    static int16_t yy;

    opaque = fg != bg;
    f = vgfx_colour(fg);
    b = opaque ? vgfx_colour(bg) : 0;
    if (opaque) text_clear(x, y, w, h);
    stride = (uint8_t)((w + 7) >> 3);
    for (row = 0; row < h; row++, bits += stride) {
        yy = y + row;
        if (opaque) {
            move(x, yy);
            g3(7, (uint16_t)(w - 1), 0, b);
            cur_x = x + w - 1;
        }
        start = 255;
        for (i = 0; i <= w; i++) {
            on = i < w && (bits[i >> 3] & bit[i & 7]);
            if (on) {
                if (start == 255) start = i;
            } else if (start != 255) {
                run(x + start, x + i - 1, yy, f);
                start = 255;
            }
        }
    }
}

void vgfx_uncover(int16_t ox, int16_t oy, int16_t nx, int16_t ny, int16_t w, int16_t h, uint16_t color)
{
    int16_t top, bottom;

    if (ox >= nx + w || nx >= ox + w || oy >= ny + h || ny >= oy + h) {
        gfx_fill_rect(ox, oy, w, h, color);             /* apart: all of it */
        return;
    }
    if (oy < ny) gfx_fill_rect(ox, oy, w, ny - oy, color);              /* the rows above */
    else if (oy > ny) gfx_fill_rect(ox, ny + h, w, oy - ny, color);     /* the rows below */
    top = oy > ny ? oy : ny;
    bottom = oy < ny ? oy + h : ny + h;
    if (ox < nx) gfx_fill_rect(ox, top, nx - ox, bottom - top, color);             /* left */
    else if (ox > nx) gfx_fill_rect(nx + w, top, ox - nx, bottom - top, color);    /* right */
}

/* ---- sprites (1.9.10) ------------------------------------------------------------------------------ */

static uint8_t shown[8];              /* the sprites shown: a bit each */

static void signed_num(int16_t n)
{
    if (n < 0) {
        put('-');
        n = -n;
    }
    num((uint16_t)n);
}

/* ESC [ 80 ; n ; on m */
static void show(uint8_t n, uint8_t on)
{
    csi(); num(80); more(n); more(on); put('m');
    if (on) shown[n >> 3] |= bit[n & 7];
    else shown[n >> 3] &= (uint8_t)~bit[n & 7];
}

void vgfx_sprite(uint8_t n, uint8_t w, uint8_t h, const uint8_t *bits, uint16_t color)
{
    static uint16_t count;
    static uint8_t c;

    c = vgfx_colour(color);
    show(n, 0);
    csi(); num(82); more(n); more(0); more(0); put('m');               /* it stays where it is put */
    csi(); num(83); more(n); more(w); more(h); more(1); put('m');      /* size, wide pixels */
    csi(); num(84); more(n); more(c); put(';'); signed_num(-1); put('m');   /* clear bits stay clear */
    count = (uint16_t)((w + 7) >> 3) * h;
    while (count--) put(*bits++);                                       /* binary, counted by the card */
}

void vgfx_sprite_at(uint8_t n, int16_t x, int16_t y)
{
    csi(); num(81); more(n); put(';'); signed_num(x); put(';'); signed_num(y); put('m');
    if (!(shown[n >> 3] & bit[n & 7])) show(n, 1);
}

void vgfx_sprite_hide(uint8_t n)
{
    if (shown[n >> 3] & bit[n & 7]) show(n, 0);
}

/* ---- the rest of gfx.h ---------------------------------------------------------------------------- */

void gfx_inputs(uint8_t mask)
{
    (void)mask;
}

void gfx_led(uint8_t state)
{
    (void)state;
}

void gfx_show(void)
{
}

/* MIDI notes 108..119 (C8..B8) in Hz; lower octaves by halving */
static const uint16_t octave[12] = { 4186, 4435, 4699, 4978, 5274, 5588, 5920, 6272, 6645, 7040, 7459, 7902 };

void gfx_sound(uint8_t note, uint16_t ms)
{
    uint8_t o = note / 12;

    csi();
    if (note && o <= 9) {
        num(octave[note % 12] >> (9 - o));
        more(ms);
    } else num(0);
    put('N');
}

/* ---- start and end -------------------------------------------------------------------------------- */

/* next console byte, or -1 after about a second */
static int16_t read_byte(void)
{
    uint16_t n;

    for (n = 0; n < 20000; n++)
        if (scm_kbhit()) return (uint8_t)scm_getc();
    return -1;
}

void vgfx_start(void)
{
    int16_t c;
    uint8_t row = 0;

    csi(); put('='); num(40); put('h');            /* reset the card, 40 columns */
    csi(); put('?'); num(25); put('l');            /* no text cursor */
    text_fg = 7;
    text_bg = 0;
    cur_x = cur_y = 0;
    clear_used();
    for (row = 0; row < 8; row++) shown[row] = 0;  /* the reset hides all sprites */
    row = 0;
    /* firmware test: ESC[2d goes to row 2 on 1.9.9 (counted from 0), to row 1 on 1.9.10 */
    vgfx_fixed = 0;
    csi(); num(1); more(1); put('H');
    csi(); num(2); put('d');
    csi(); num(6); put('n');
    for (;;) {
        c = read_byte();
        if (c < 0) break;
        if (c != 0x1B) continue;                   /* a key typed meanwhile */
        if (read_byte() != '[') break;
        while ((c = read_byte()) >= '0' && c <= '9') row = (uint8_t)(row * 10 + (c - '0'));
        while (c >= 0 && c != 'R') c = read_byte();
        vgfx_fixed = row == 1;
        break;
    }
    csi(); num(1); more(1); put('H');
}

void vgfx_end(void)
{
    csi(); num(0); put('N');                       /* tone off */
    csi(); put('='); num(80); put('h');            /* reset the card, 80 columns, cursor on */
}
