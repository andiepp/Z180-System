/*
 * Z180 Studio - graphics on a 320 x 240 display for programs on the SC126.
 *
 * The functions send graphics frames (08h LEN CMD parameters) to a serial device:
 *   GFX_CONSOLE   SCM's current console - where Z180 Studio is connected (serial A over USB,
 *                 serial B over WiFi, the simulator): its Display card shows them
 *   GFX_SERIAL_A  serial A (device 1)
 *   GFX_SERIAL_B  serial B (device 2): ESP32-C3 WiFi bridge, CYD display
 * Colours are RGB565 as on the CYD (TFT_eSPI). Text uses the 5x7 font in a 6x8 cell
 * (size 1..), fg == bg draws transparent text.
 *
 * Using it: #include "gfx.h" - Z180 Studio then adds gfx.c to the build.
 */
#ifndef GFX_H
#define GFX_H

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

/* Selects the output device (default GFX_CONSOLE). */
void gfx_device(uint8_t device);

void gfx_clear(uint16_t color);
void gfx_pixel(int16_t x, int16_t y, uint16_t color);
void gfx_line(int16_t x0, int16_t y0, int16_t x1, int16_t y1, uint16_t color);
void gfx_rect(int16_t x, int16_t y, int16_t w, int16_t h, uint16_t color);
void gfx_fill_rect(int16_t x, int16_t y, int16_t w, int16_t h, uint16_t color);
void gfx_circle(int16_t x, int16_t y, int16_t r, uint16_t color);
void gfx_fill_circle(int16_t x, int16_t y, int16_t r, uint16_t color);
void gfx_triangle(int16_t x0, int16_t y0, int16_t x1, int16_t y1, int16_t x2, int16_t y2, uint16_t color);
void gfx_fill_triangle(int16_t x0, int16_t y0, int16_t x1, int16_t y1, int16_t x2, int16_t y2, uint16_t color);
void gfx_text(int16_t x, int16_t y, const char *text, uint16_t fg, uint16_t bg, uint8_t size);
/* 1 bit per pixel, MSB = left pixel, each row padded to whole bytes; w * h / 8 <= 244 bytes */
void gfx_bitmap(int16_t x, int16_t y, uint8_t w, uint8_t h, const uint8_t *bits, uint16_t fg, uint16_t bg);

/* Mouse: after gfx_mouse(1) the next click on Z180 Studio's Display card arrives as console input:
   the character GFX_CLICK, then the position (read it with gfx_get_click at once). One call reports
   one click; gfx_mouse(0) takes the request back, for example before the program ends. */
#define GFX_CLICK  0x1D

void gfx_mouse(uint8_t on);
void gfx_get_click(int16_t *x, int16_t *y);

/* Button mode: after gfx_buttons(1) the console input contains the state of two buttons whenever it
   changes: GFX_BUTTONS + 1 (A) + 2 (B). A = left mouse button or left arrow key, B = right, the space
   key is both. A held button is repeated every 100 ms. gfx_buttons(0) ends it. See game.h. */
#define GFX_BUTTONS  0x1C

void gfx_buttons(uint8_t on);

/* The picture is complete. From the first gfx_show on Z180 Studio shows only complete pictures (no
   flicker); without gfx_show for 0.4 s it shows everything at once again. */
void gfx_show(void);

/* Bytes sent so far, for programs that need a steady picture rate. */
extern uint16_t gfx_count;

#endif
