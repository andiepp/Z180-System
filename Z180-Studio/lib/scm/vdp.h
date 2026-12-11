/*
 * Z180 Studio - the aZ80 VDP (HDMI video card with a Raspberry Pi Pico 2, firmware "aZ80 VDP" 1.9.9 or 1.9.10).
 *
 * The card is a terminal on the console (57600 baud on the aZ80) that understands ANSI escape sequences.
 * Its picture has three layers:
 *   graphics  320 x 240 pixels, 256 palette colours        (vdp_gfx_..., vdp_move, vdp_line_..., ...)
 *   text      80 x 30 or 40 x 30 characters, 8 x 8 font    (vdp_print, vdp_goto, vdp_color, ...)
 *   sprites   63 sprites of 16 x 16 pixels that move on their own (vdp_sprite_...); 1.9.10: own images
 * Text and sprites use a 640 x 240 grid: a text column is 8 (80 columns) or 16 pixels (40 columns) wide, a
 * sprite x runs from 0 to 639. Text with background colour 0 is transparent over the graphics.
 * Z180 Studio shows the same picture on its Display card in VDP mode.
 *
 * Colours are palette indices 0..255: 0 black, 1 red, 2 green, 3 yellow, 4 blue, 5 magenta, 6 cyan, 7 white,
 * 16..31 greys, more ramps above; 248..255 cycle (the card rotates them about 20 times a second).
 *
 * Numbers are sent as decimal digits without sign; negative coordinates and speeds still work because the card
 * keeps them in 16-bit (8-bit for speeds) variables: vdp.c sends the unsigned value, which works on 1.9.9 and on
 * 1.9.10 (1.9.10 also understands a minus sign).
 *
 * Using it: #include "vdp.h" - Z180 Studio then adds vdp.c to the build.
 */
#ifndef VDP_H
#define VDP_H

#include <stdint.h>

#define VDP_WIDTH    320      /* graphics layer */
#define VDP_HEIGHT   240
#define VDP_SCREEN_WIDTH 640  /* text, sprites, mouse */

#define VDP_BLACK    0
#define VDP_RED      1
#define VDP_GREEN    2
#define VDP_YELLOW   3
#define VDP_BLUE     4
#define VDP_MAGENTA  5
#define VDP_CYAN     6
#define VDP_WHITE    7

/* ---- text ----------------------------------------------------------------------------------- */

void vdp_putc(char c);                     /* any byte, unchanged */
void vdp_print(const char *s);
void vdp_number(uint16_t n);               /* decimal */
void vdp_clear(void);                      /* text cleared, cursor top left (ESC[2J) */
void vdp_goto(uint8_t column, uint8_t row);/* 0-based (ESC[row+1;column+1H) */
void vdp_clear_line(void);                 /* from the cursor to the end of the line (ESC[K) */
void vdp_color(uint8_t fg);                /* text colour (ESC[38;5;n m) */
void vdp_background(uint8_t bg);           /* text background, 0 = transparent (ESC[48;5;n m) */
void vdp_normal(void);                     /* attributes off, background 0 (ESC[0m) - the text colour stays */
void vdp_reverse(void);                    /* ESC[7m */
void vdp_blink(void);                      /* ESC[5m */
void vdp_scroll(uint8_t lines);            /* ESC[nS */

/* Text cursor: 0 off, 1 blinking block, 2 block, 3 blinking underline, 4 underline, 5 blinking bar, 6 bar. */
void vdp_cursor(uint8_t shape);

/* 40 or 80 columns. Resets the card: text, graphics, palette and sprites. */
void vdp_columns(uint8_t columns);

/* Resets the card (ESC[c): text, graphics, palette, sprites, colours. */
void vdp_reset(void);

/* Palette entry: r, g, b 0..255 (ESC[50;i;r;g;b m).
   Note: VDP 1.9.9 stores the colour in RGB565 where the palette holds RGB888, so the card shows a different
   colour (red 0 / green = r and g bits / blue = g and b bits). The emulation does the same. 1.9.10 shows r, g, b. */
void vdp_palette(uint8_t index, uint8_t r, uint8_t g, uint8_t b);

/* Colour that vdp_gfx_clear fills the graphics layer with (ESC[49;5;n m), default 0. */
void vdp_screen_color(uint8_t color);

/* ---- graphics layer, 320 x 240 ------------------------------------------------------------- */

void vdp_gfx_clear(void);                               /* fill with the screen colour, cursor to 0,0 (ESC[99g) */
void vdp_move(int16_t x, int16_t y);                    /* graphics cursor (ESC[1;x;yg) */
void vdp_move_rel(int16_t dx, int16_t dy);              /* ESC[2;dx;dyg */
void vdp_plot(int16_t x, int16_t y, uint8_t color);     /* one pixel, cursor unchanged (ESC[4;x;y;cg) */
void vdp_line_to(int16_t x, int16_t y, uint8_t color);  /* line from the cursor, cursor moves (ESC[6;x;y;cg) */
void vdp_line_rel(int16_t dx, int16_t dy, uint8_t color);  /* ESC[7;dx;dy;cg */
void vdp_circle(int16_t r, uint8_t color);              /* around the cursor (ESC[20;r;cg) */
void vdp_fill_circle(int16_t r, uint8_t color);         /* ESC[21;r;cg */

/* Rectangles at the cursor; the cursor moves by w, h (ESC[10;w;h;cg, ESC[11;w;h;cg).
   Note: VDP 1.9.9 draws them cursor + w wide and cursor + h high (gfx.ino passes the far corner as the size);
   with the cursor at 0,0 that is w x h. The emulation does the same. 1.9.10 draws w x h.
   vdp_box draws an exact outline on both. */
void vdp_rect(int16_t w, int16_t h, uint8_t color);
void vdp_fill_rect(int16_t w, int16_t h, uint8_t color);

/* An exact rectangle outline from four lines, on every firmware; the cursor ends at x, y. */
void vdp_box(int16_t x, int16_t y, int16_t w, int16_t h, uint8_t color);

/* ---- sprites: 0..62, 16 x 16 (1.9.10: 1..24 x 1..24), positions in the 640 x 240 grid --------- */

/* After a reset every sprite shows the card's small logo at a random place with a random speed, hidden. */
void vdp_sprite_show(uint8_t n, uint8_t on);                 /* ESC[80;n;1m / ESC[80;n;0m */
void vdp_sprite_move(uint8_t n, int16_t x, int16_t y);       /* ESC[81;n;x;ym */
/* Pixels per frame (60 frames per second), -128..127; a sprite bounces off the edges of the screen. */
void vdp_sprite_speed(uint8_t n, int8_t dx, int8_t dy);      /* ESC[82;n;dx;dym */

/* Own sprite images: firmware 1.9.10 only (vdp_version() == 10). 1.9.9 ignores the commands and would
   show the image bytes as text. Size 1..24 x 1..24; VDP_SPRITE_WIDE draws every pixel 2 screen pixels
   wide, as the graphics, and vdp_sprite_move/vdp_sprite_speed then count x in graphics pixels (0..319).
   Set the size first, then load the image with the same w and h. */
#define VDP_SPRITE_WIDE 1
#define VDP_CLEAR      -1    /* bg of vdp_sprite_bits / clear colour of vdp_sprite_pixels: none */
void vdp_sprite_size(uint8_t n, uint8_t w, uint8_t h, uint8_t flags);       /* ESC[83;n;w;h;fm */
/* 1 bit a pixel, rows from the top, (w + 7) / 8 bytes a row, bit 7 = left: set bits fg, the others bg
   or clear (bg = VDP_CLEAR); the gfx_bitmap format. */
void vdp_sprite_bits(uint8_t n, uint8_t w, uint8_t h, const uint8_t *bits, uint8_t fg, int16_t bg);  /* ESC[84;n;fg;bgm */
/* 1 byte a pixel: w * h palette colours, rows from the top; pixels of colour clear are clear. */
void vdp_sprite_pixels(uint8_t n, uint8_t w, uint8_t h, const uint8_t *pixels, int16_t clear);      /* ESC[85;n;tm */

/* ---- sound ---------------------------------------------------------------------------------- */

void vdp_tone(uint16_t hz, uint16_t ms);   /* square wave on the beeper; ms 0 = until the next; hz 0 = off (ESC[hz;msN) */
void vdp_beep(void);                       /* BEL: 800 Hz, 150 ms */

/* ---- mouse and questions -------------------------------------------------------------------- */

/* Mouse pointer drawn by the card: 0 off, 2 a point, 3 a cross (ESC[?1030h, ESC[?1032h, ESC[?1033h). */
#define VDP_POINTER_OFF    0
#define VDP_POINTER_POINT  2
#define VDP_POINTER_CROSS  3
void vdp_pointer(uint8_t type);

/* Asks the card for the mouse (ESC[9n): x 0..639, y 0..239, buttons bit 0 left, 1 right, 2 middle.
   Returns 0 when no answer came (no VDP on the console). Keys typed meanwhile are lost. */
uint8_t vdp_get_mouse(int16_t *x, int16_t *y, uint8_t *buttons);

/* Asks for the text cursor (ESC[6n): column and row, 0-based. Returns 0 without an answer. */
uint8_t vdp_get_cursor(uint8_t *column, uint8_t *row);

/* The firmware: 10 = 1.9.10 (sprite images, fixes), 9 = 1.9.9, 0 = no answer. 1.9.9 counts ESC[2d from 0,
   1.9.10 from 1, so the cursor answers row 2 or row 1; the text cursor is put back (ESC[s, ESC[u). */
uint8_t vdp_version(void);

/* Keys of the card's keyboard: letters and digits as ASCII, Enter = 0Dh, Backspace = 08h, Del = 7Fh;
   the cursor keys and Home arrive as ESC [ A/B/C/D/H. vdp_key returns them as single codes: */
#define VDP_KEY_UP     0x80
#define VDP_KEY_DOWN   0x81
#define VDP_KEY_RIGHT  0x82
#define VDP_KEY_LEFT   0x83
#define VDP_KEY_HOME   0x84
/* A key if one was pressed, else 0 (does not wait). */
uint8_t vdp_key(void);

#endif
