/* Z180 Studio example (SC126 and aZ80): the aZ80 VDP HDMI card - text, graphics, sprites, sound, mouse.
   Switch the Display card to VDP mode (button VDP), or connect the card to the console.
   Keys on the card's keyboard (Z180 Studio: click the display, then type):
   1 text, 2 graphics, 3 sprites, 4 mouse, Q quit. Started from SCM with  g 8000 */
#include "scm.h"
#include "vdp.h"

static uint16_t seed = 12345;

static uint16_t rnd(uint16_t range)
{
    seed = seed * 25173 + 13849;
    return (seed >> 4) % range;
}

/* SCM's delay runs twice as long on the aZ80 */
static void wait_ms(uint16_t ms)
{
#ifdef __AZ80__
    scm_delay(ms / 2);
#else
    scm_delay(ms);
#endif
}

static void title(const char *text)
{
    vdp_columns(80);                     /* resets text, graphics, palette and sprites */
    vdp_cursor(0);
    vdp_color(VDP_WHITE);
    vdp_background(VDP_BLUE);
    vdp_print("  ");
    vdp_print(text);
    vdp_clear_line();
    vdp_goto(0, 29);
    vdp_print("  1 text   2 graphics   3 sprites   4 mouse   Q quit");
    vdp_clear_line();
    vdp_normal();
}

static void page_text(void)
{
    uint8_t i;
    title("aZ80 VDP - text: 80 x 30 characters, 256 colours");
    vdp_goto(2, 2);
    vdp_color(VDP_YELLOW);
    vdp_print("Colours 0..7 as text and as background:");
    for (i = 0; i < 8; i++) {
        vdp_goto(4 + i * 9, 4);
        vdp_color(i);
        if (i == 0) vdp_background(20);  /* black on grey */
        vdp_print("Colour ");
        vdp_number(i);
        vdp_goto(4 + i * 9, 5);
        vdp_color(i == 7 ? 0 : 7);
        vdp_background(i ? i : 20);
        vdp_print(" back ");
        vdp_normal();
    }
    vdp_goto(2, 8);
    vdp_color(VDP_CYAN);
    vdp_print("Greys and ramps (16..255):");
    for (i = 0; i < 240; i++) {
        vdp_goto(4 + (i % 60), 9 + i / 60);
        vdp_background(16 + i);
        vdp_putc(' ');
    }
    vdp_normal();
    vdp_goto(2, 14);
    vdp_color(VDP_WHITE);
    vdp_reverse();
    vdp_print(" reverse ");
    vdp_normal();
    vdp_print("   ");
    vdp_blink();
    vdp_print("blinking");
    vdp_normal();
    vdp_goto(2, 16);
    vdp_color(VDP_GREEN);
    vdp_print("Characters 128..255 of the card's font:");
    vdp_color(VDP_WHITE);
    for (i = 0; i < 128; i++) {
        vdp_goto(4 + (i % 64), 18 + i / 64);
        vdp_putc((char)(128 + i));
    }
    vdp_goto(2, 22);
    vdp_color(VDP_MAGENTA);
    vdp_print("Colours 248..255 cycle on their own: ");
    for (i = 0; i < 32; i++) {
        vdp_background(248 + (i & 7));
        vdp_putc(' ');
    }
    vdp_normal();
}

static void page_graphics(void)
{
    int16_t i, y;
    title("aZ80 VDP - graphics: 320 x 240 pixels under the text");
    /* rainbow lines in the lower half */
    for (i = 120; i < 232; i += 2) {
        vdp_move(0, i);
        vdp_line_to(319, i, (uint8_t)(i - 104));
    }
    /* circles */
    vdp_move(60, 60);
    vdp_fill_circle(36, VDP_RED);
    vdp_circle(42, VDP_YELLOW);
    vdp_move(160, 60);
    vdp_fill_circle(30, 250);            /* a cycling colour */
    vdp_circle(36, VDP_WHITE);
    /* a fan of lines */
    for (i = 0; i <= 60; i += 6) {
        vdp_move(220, 100);
        vdp_line_to(220 + i, 20, (uint8_t)(200 + i / 6));
        vdp_move(220, 100);
        vdp_line_to(310, 100 - i, (uint8_t)(200 + i / 6));
    }
    vdp_box(212, 14, 104, 92, VDP_CYAN);
    /* a zigzag from relative lines (negative steps work too) */
    vdp_move(16, 114);
    for (i = 0; i < 12; i++) {
        y = i & 1 ? 8 : -8;
        vdp_line_rel(16, y, VDP_GREEN);
    }
    vdp_goto(2, 2);
    vdp_color(VDP_WHITE);
    vdp_print("vdp_circle, vdp_fill_circle, vdp_line_to, vdp_box");
}

/* firmware 1.9.10: own sprite images - a ball (1 bit a pixel, wide) and a gem (1 byte a pixel) */
static const uint8_t ball[32] = {
    0x01, 0x80, 0x0F, 0xF0, 0x1F, 0xF8, 0x3F, 0xFC, 0x7F, 0xFE, 0x7F, 0xFE, 0x7F, 0xFE, 0xFF, 0xFF, 0xFF, 0xFF, 0x7F, 0xFE, 0x7F, 0xFE, 0x7F, 0xFE, 0x3F, 0xFC, 0x1F, 0xF8, 0x0F, 0xF0, 0x01, 0x80
};
static uint8_t gem[12 * 12];

static void page_sprites(void)
{
    uint8_t n, x, y, own = vdp_version() == 10;
    title(own ? "aZ80 VDP 1.9.10 - sprites with own images: 16 of 63 move on their own"
              : "aZ80 VDP - sprites: 16 of 63 move on their own (60 frames/s)");
    vdp_move(160, 120);
    vdp_fill_circle(60, 196);
    for (y = 0; y < 12; y++)                          /* a diamond, colours from the palette's ramp */
        for (x = 0; x < 12; x++)
            gem[y * 12 + x] = (uint8_t)((x > 5 ? x - 6 : 5 - x) + (y > 5 ? y - 6 : 5 - y) < 6 ? 216 + x / 2 : 0);
    for (n = 0; n < 16; n++) {
        if (own && n < 8) {
            vdp_sprite_size(n, 16, 16, VDP_SPRITE_WIDE);      /* x now in graphics pixels */
            vdp_sprite_bits(n, 16, 16, ball, (uint8_t)(1 + n % 6), VDP_CLEAR);
            vdp_sprite_move(n, (int16_t)(20 + rnd(280)), (int16_t)(20 + rnd(200)));
            vdp_sprite_speed(n, (int8_t)(n & 1 ? -1 : 1), (int8_t)(1 + rnd(2)) * (n & 2 ? -1 : 1));
        } else {
            if (own) {
                vdp_sprite_size(n, 12, 12, 0);
                vdp_sprite_pixels(n, 12, 12, gem, 0);
            }
            vdp_sprite_move(n, (int16_t)(40 + rnd(560)), (int16_t)(20 + rnd(200)));
            vdp_sprite_speed(n, (int8_t)(1 + rnd(3)) * (n & 1 ? -1 : 1), (int8_t)(1 + rnd(2)) * (n & 2 ? -1 : 1));
        }
        vdp_sprite_show(n, 1);
    }
    vdp_goto(2, 2);
    vdp_color(VDP_WHITE);
    vdp_print("vdp_sprite_move, vdp_sprite_speed, vdp_sprite_show");
    if (own) {
        vdp_goto(2, 3);
        vdp_print("vdp_sprite_size, vdp_sprite_bits, vdp_sprite_pixels");
    }
}

/* Returns the key that ends the page. */
static uint8_t page_mouse(void)
{
    int16_t x, y, lx = -1, ly = -1;
    uint8_t b, key;
    title("aZ80 VDP - mouse: left button draws, right button clears");
    vdp_pointer(VDP_POINTER_CROSS);
    vdp_goto(2, 2);
    vdp_print("Mouse x   y   buttons");
    while (!(key = vdp_key())) {
        if (!vdp_get_mouse(&x, &y, &b)) {
            vdp_goto(2, 3);
            vdp_print("no answer from the VDP");
            continue;
        }
        vdp_goto(8, 3);
        vdp_number((uint16_t)x);
        vdp_print("  ");
        vdp_goto(12, 3);
        vdp_number((uint16_t)y);
        vdp_print("  ");
        vdp_goto(16, 3);
        vdp_number(b);
        if (b & 1) {
            if (lx >= 0) {
                vdp_move(lx, ly);
                vdp_line_to(x / 2, y, VDP_YELLOW);   /* graphics pixels are two screen pixels wide */
            }
            lx = x / 2;
            ly = y;
        } else lx = -1;
        if (b & 2) vdp_gfx_clear();
        wait_ms(20);
    }
    vdp_pointer(VDP_POINTER_OFF);
    return key;
}

int main(void)
{
    uint8_t key = '1';

    for (;;) {
        if (key == 'q' || key == 'Q') break;
        if (key >= '1' && key <= '4') {
            vdp_tone(440 + (key - '1') * 110, 80);
            if (key == '4') {
                key = page_mouse();
                continue;
            }
            if (key == '1') page_text();
            if (key == '2') page_graphics();
            if (key == '3') page_sprites();
        }
        while (!(key = vdp_key()))
            ;
    }
    vdp_reset();
    vdp_print("aZ80 VDP demo ended.\r\n");
    return 0;
}
