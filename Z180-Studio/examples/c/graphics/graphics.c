/* Z180 Studio example (SC126 and aZ80): graphics on the 320 x 240 display.
   GFX_CONSOLE draws in Z180 Studio's Display card (simulator, board over USB or WiFi),
   GFX_SERIAL_B on the CYD display behind the WiFi bridge. Started from SCM with  g 8000 */
#include <stdio.h>
#include "scm.h"
#include "gfx.h"

static const uint8_t z180_logo[] = {   /* 16 x 8 pixels */
    0xFF, 0xFF, 0x80, 0x01, 0xBD, 0xED, 0x85, 0x2D,
    0x89, 0x2D, 0x91, 0x2D, 0xBD, 0xED, 0xFF, 0xFF,
};

static void scene(void)
{
    int16_t i;

    gfx_clear(GFX_NAVY);
    gfx_text(10, 8, "Z180 Studio graphics", GFX_YELLOW, GFX_NAVY, 2);
    gfx_line(10, 28, 310, 28, GFX_GREY);

    gfx_fill_rect(20, 40, 80, 50, GFX_RED);
    gfx_rect(16, 36, 88, 58, GFX_WHITE);
    gfx_fill_circle(160, 65, 25, GFX_GREEN);
    gfx_circle(160, 65, 30, GFX_CYAN);
    gfx_fill_triangle(230, 90, 270, 40, 310, 90, GFX_ORANGE);
    gfx_triangle(226, 94, 270, 34, 314, 94, GFX_WHITE);

    for (i = 0; i <= 300; i += 20)
        gfx_line(160, 220, 10 + i, 110, GFX_RGB(i * 4 / 5, 100, 255 - i * 4 / 5));

    gfx_bitmap(10, 226, 16, 8, z180_logo, GFX_WHITE, GFX_NAVY);
    gfx_text(32, 226, "SC126  Z8S180  18.432 MHz", GFX_WHITE, GFX_WHITE, 1);
}

static void bounce(uint8_t frames)
{
    int16_t x = 40, y = 150, dx = 6, dy = 4;

    while (frames--) {
        gfx_fill_circle(x, y, 6, GFX_NAVY);
        x += dx;
        y += dy;
        if (x < 10 || x > 310) dx = -dx;
        if (y < 120 || y > 210) dy = -dy;
        gfx_fill_circle(x, y, 6, GFX_YELLOW);
        LEDS = (uint8_t)x;
        scm_delay(20);
    }
    LEDS = 0;
}

int main(void)
{
    printf("Drawing on the display...\n");
    gfx_device(GFX_CONSOLE);
    scene();
    bounce(60);
    printf("Done.\n");
    return 0;
}
