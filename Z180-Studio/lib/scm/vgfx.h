/*
 * Z180 Studio - the graphics of gfx.h on the aZ80 VDP (HDMI video card, firmware 1.9.9 or 1.9.10).
 *
 * The same functions and colours as gfx.h, so that a program for the 320 x 240 Display card runs on the VDP
 * with  #include "vgfx.h"  instead of "gfx.h" (vgame.h instead of game.h for the games). The functions send
 * the VDP's ANSI escape sequences instead of graphics frames:
 *   - colours (RGB565) become the nearest of the card's 256 palette colours;
 *   - lines, rectangles, circles are the card's graphics commands; filled triangles and bitmaps are drawn
 *     as horizontal lines (more bytes: keep them small);
 *   - text goes to the card's text layer, 40 x 30 characters of 8 x 8 pixels over the graphics: x and y
 *     are rounded to the character grid, every size is size 1; a filled rectangle clears the text under it;
 *   - the card shows every command at once (no gfx_show needed, no double buffer).
 * vgfx_start() prepares the card (40 columns, cursor off) and finds out the firmware: 1.9.9 draws
 * rectangles cursor + size large, vgfx sends sizes that come out right on both.
 *
 * Using it: #include "vgfx.h" - Z180 Studio then adds vgfx.c to the build. Not together with gfx.h.
 */
#ifndef VGFX_H
#define VGFX_H

#include <stdint.h>

#define GFX_CONSOLE   0
#define GFX_SERIAL_A  1
#define GFX_SERIAL_B  2

#define GFX_WIDTH   320
#define GFX_HEIGHT  240

#define GFX_RGB(r, g, b) ((uint16_t)((((r) & 0xF8) << 8) | (((g) & 0xFC) << 3) | ((b) >> 3)))

#define GFX_BLACK     0x0000
#define GFX_WHITE     0xFFFF
#define GFX_RED       0xF800
#define GFX_GREEN     0x07E0
#define GFX_BLUE      0x001F
#define GFX_YELLOW    0xFFE0
#define GFX_CYAN      0x07FF
#define GFX_MAGENTA   0xF81F
#define GFX_ORANGE    0xFD20
#define GFX_GREY      0x8410
#define GFX_DARKGREY  0x39E7
#define GFX_NAVY      0x000F

/* gfx.h's input requests: the VDP has its own keyboard and mouse (vgame.h reads them) */
#define GFX_IN_CLICK    1
#define GFX_IN_BUTTONS  2
#define GFX_IN_PADDLE   4
#define GFX_IN_DIAL     8

#define GFX_LED_OFF   0
#define GFX_LED_ON    1
#define GFX_LED_SLOW  2
#define GFX_LED_FAST  3

/* 40 columns, cursor off, firmware test (about 1 s without a card). */
void vgfx_start(void);
/* Back to 80 columns and the normal terminal. */
void vgfx_end(void);
/* 1 = firmware 1.9.10 found, 0 = 1.9.9 (or no answer). */
extern uint8_t vgfx_fixed;

/* The palette index vgfx uses for an RGB565 colour. */
uint8_t vgfx_colour(uint16_t color);

/* A sprite moved from ox, oy to nx, ny (both w x h): fills what the old place leaves uncovered. Drawn
   again with gfx_bitmap (which paints its own background) it does not flicker, as it would after
   clearing all of the old place. */
void vgfx_uncover(int16_t ox, int16_t oy, int16_t nx, int16_t ny, int16_t w, int16_t h, uint16_t color);

/* Sprites with own images: firmware 1.9.10 only (vgfx_fixed = 1). The card draws them over the graphics,
   and moving one is a single short command (about 15 bytes) instead of a bitmap's hundreds of bytes.
   n 0..62 (a higher number is drawn over a lower one), w x h 1..24, bits as for gfx_bitmap: set bits
   in color, the rest clear. Every pixel is 2 screen pixels wide, like the graphics. vgfx_sprite loads
   the image (about (w+7)/8*h + 40 bytes) and hides the sprite; vgfx_sprite_at shows it with its upper
   left corner at x, y (graphics pixels, partly off the screen is fine). */
void vgfx_sprite(uint8_t n, uint8_t w, uint8_t h, const uint8_t *bits, uint16_t color);
void vgfx_sprite_at(uint8_t n, int16_t x, int16_t y);
void vgfx_sprite_hide(uint8_t n);

void gfx_device(uint8_t device);         /* the console only: ignored */
void gfx_clear(uint16_t color);          /* graphics and text */
void gfx_pixel(int16_t x, int16_t y, uint16_t color);
void gfx_line(int16_t x0, int16_t y0, int16_t x1, int16_t y1, uint16_t color);
void gfx_rect(int16_t x, int16_t y, int16_t w, int16_t h, uint16_t color);
void gfx_fill_rect(int16_t x, int16_t y, int16_t w, int16_t h, uint16_t color);
void gfx_circle(int16_t x, int16_t y, int16_t r, uint16_t color);
void gfx_fill_circle(int16_t x, int16_t y, int16_t r, uint16_t color);
void gfx_triangle(int16_t x0, int16_t y0, int16_t x1, int16_t y1, int16_t x2, int16_t y2, uint16_t color);
void gfx_fill_triangle(int16_t x0, int16_t y0, int16_t x1, int16_t y1, int16_t x2, int16_t y2, uint16_t color);
/* text layer: column (x + 4) / 8, row (y + 4) / 8; fg == bg: transparent background */
void gfx_text(int16_t x, int16_t y, const char *text, uint16_t fg, uint16_t bg, uint8_t size);
/* 1 bit per pixel, MSB = left pixel, rows padded to whole bytes; drawn as lines */
void gfx_bitmap(int16_t x, int16_t y, uint8_t w, uint8_t h, const uint8_t *bits, uint16_t fg, uint16_t bg);

void gfx_inputs(uint8_t mask);           /* ignored */
void gfx_led(uint8_t state);             /* ignored: the card has no LED */
/* MIDI note (69 = 440 Hz) on the card's beeper for ms milliseconds; note 0 = silence */
void gfx_sound(uint8_t note, uint16_t ms);
void gfx_show(void);                     /* nothing to do: the card shows every command at once */

/* Bytes sent so far, for programs that need a steady picture rate. */
extern uint16_t gfx_count;

#endif
