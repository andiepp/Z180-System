/*
 * Z180 Studio - small games on the 320 x 240 display (SC126 and aZ80).
 *
 * Two buttons, a steady picture rate, random numbers, numbers as text, title screen. Everything is in
 * this header: #include "scm.h", "gfx.h" and "game.h" in the one C file of the game.
 *
 *   game_start();
 *   while (game_title("MY GAME", "Hold a button to rise", "")) {
 *       ...
 *       while (alive) {
 *           if (game_held) ...           buttons held: GAME_A, GAME_B or both
 *           ... move and draw ...
 *           game_frame();                shows the picture, waits for the next one
 *       }
 *   }
 *   game_end();
 *
 * Buttons: A = left mouse button on the display, Left key, joystick left; B = the right ones; both =
 * Space or Up key, joystick up or fire. The keys need the console or the display window in front.
 * In another terminal: a = A, d = B, space = both (for a short time). Q or Esc leaves the game.
 *
 * Paddle and dial (Z180 Studio 1.9, the HHB-Z180 handheld), optional: before the include
 *   #define GAME_INPUTS (GFX_IN_BUTTONS | GFX_IN_PADDLE)       or  | GFX_IN_DIAL
 * game_paddle is then the paddle 0..255 (HHB poti, Studio slider) once game_paddled is set, game_dial the
 * steps of the dial in the last picture (HHB encoder, Studio mouse wheel) once game_dialed is set. A display
 * without them never reports: play with the buttons as before. game_led and game_sound drive the display's
 * LED and sound, but only on a display that has reported a paddle or a dial (game_extras).
 */
#ifndef GAME_H
#define GAME_H

#include <stdint.h>

#define GAME_A     1
#define GAME_B     2
#define GAME_BOTH  3

/* Inputs asked for in game_start (gfx.h: GFX_IN_...) */
#ifndef GAME_INPUTS
#define GAME_INPUTS  GFX_IN_BUTTONS
#endif

/* Time of a picture in ms: 25 pictures per second. A picture can send about 400 bytes on the SC126 and
   200 on the aZ80 (57600 baud); more take longer. */
#ifndef GAME_MS
#define GAME_MS    40
#endif

/* aZ80 (no timer): the time of the program's own work in a picture in ms, without sending the frames. */
#ifndef GAME_WORK
#define GAME_WORK  3
#endif

static uint8_t game_held;        /* buttons held now */
static uint8_t game_pressed;     /* buttons pressed since the last picture */
static uint8_t game_quit;        /* Q or Esc was typed */
static uint16_t game_seed = 1;

static uint8_t game_pad, game_tap, game_taps;

static uint8_t game_paddle = 128;  /* paddle 0..255 */
static uint8_t game_paddled;     /* the display has reported a paddle */
static int8_t game_dial;         /* dial steps in the last picture */
static uint8_t game_dialed;      /* the display has reported a dial */
static uint8_t game_extras;      /* the display knows paddle, dial, LED and sound */
static uint8_t game_dial_pos, game_dial_last;
static uint8_t game_in_kind, game_in_digits, game_in_value;    /* GFX_PADDLE / GFX_DIAL message being read */

/* One character of a paddle or dial message (2 hex digits); 0 = not part of one. */
static uint8_t game_message(uint8_t c)
{
    static uint8_t d;

    if (game_in_kind) {
        if (c >= '0' && c <= '9') d = c - '0';
        else if (c >= 'A' && c <= 'F') d = c - 'A' + 10;
        else {
            game_in_kind = 0;                   /* broken (a lost byte): c is an ordinary character */
            return 0;
        }
        game_in_value = (uint8_t)(game_in_value << 4 | d);
        if (++game_in_digits < 2) return 1;
        if (game_in_kind == GFX_PADDLE) {
            game_paddle = game_in_value;
            game_paddled = 1;
        } else {
            if (!game_dialed) game_dial_last = game_in_value;
            game_dial_pos = game_in_value;
            game_dialed = 1;
        }
        game_extras = 1;
        game_in_kind = 0;
        return 1;
    }
    if (c == GFX_PADDLE || c == GFX_DIAL) {
        game_in_kind = c;
        game_in_digits = game_in_value = 0;
        return 1;
    }
    return 0;
}

/* The display's LED and sound (gfx.h), only on a display that knows them. */
static void game_led(uint8_t state)
{
    if (game_extras) gfx_led(state);
}

static void game_sound(uint8_t note, uint16_t ms)
{
    if (game_extras) gfx_sound(note, ms);
}

#ifndef __AZ80__
/* After an overrun (more than its 4 bytes arrived between two reads) the Z180's serial port receives nothing
   until the error flag is cleared - and SCM never clears it: the game would never read input again. The
   lost bytes do no harm (paddle and dial are repeated, the buttons are sent at every change). */
static void game_serial_errors(void)
{
    if (z180_in(0x04) & 0x70) z180_out(0x00, z180_in(0x00) & 0xF7);   /* STAT0 OVRN PE FE: CNTLA0 EFR = 0 */
    if (z180_in(0x05) & 0x70) z180_out(0x01, z180_in(0x01) & 0xF7);   /* the same for serial B */
}
#endif

/* Reads everything that has arrived. Called by game_frame; call it in long calculations as well. */
static void game_poll(void)
{
    static uint8_t c, now;

    game_seed++;
#ifndef __AZ80__
    game_serial_errors();
#endif
    while (scm_kbhit()) {
        c = (uint8_t)scm_getc();
        if (game_message(c)) continue;
        if ((c & 0xFC) == GFX_BUTTONS) game_pad = c & 3;
        else if (c == 'q' || c == 'Q' || c == 27) game_quit = 1;
        else {
            now = 0;
            if (c == ' ') now = GAME_BOTH;
            else if (c == 'a') now = GAME_A;
            else if (c == 'd') now = GAME_B;
            if (now) {
                game_tap = now;
                game_taps = 5;
                game_pressed |= now;
            }
        }
    }
    now = game_pad;
    if (game_taps) now |= game_tap;
#ifdef __AZ80__
    c = BUTTONS;
    if (c & 0x04) now |= GAME_A;                /* left */
    if (c & 0x08) now |= GAME_B;                /* right */
    if (c & 0x71) now |= GAME_BOTH;             /* up, fire */
#endif
    game_pressed |= now & ~game_held;
    game_held = now;
}

static uint16_t game_random(void)
{
    game_seed ^= game_seed << 7;
    game_seed ^= game_seed >> 9;
    game_seed ^= game_seed << 8;
    if (!game_seed) game_seed = 0xACE1;
    return game_seed;
}

/* 0 .. n - 1, n up to 255 */
static uint8_t game_dice(uint8_t n)
{
    return (uint8_t)((game_random() >> 4) % n);
}

#ifndef __AZ80__
/* Timer 1 of the Z180 counts down at 18.432 MHz / 20; SCM uses timer 0 only. */
static uint16_t game_last;

static uint16_t game_clock(void)
{
    uint8_t low = z180_in(0x14);

    return (uint16_t)z180_in(0x15) << 8 | low;
}
#endif

static void game_start(void)
{
#ifndef __AZ80__
    z180_out(0x10, z180_in(0x10) & 0xFD);       /* stop timer 1, load FFFFh, start */
    z180_out(0x14, 0xFF);
    z180_out(0x15, 0xFF);
    z180_out(0x16, 0xFF);
    z180_out(0x17, 0xFF);
    z180_out(0x10, z180_in(0x10) | 0x02);
    game_last = game_clock();
#endif
    gfx_device(GFX_CONSOLE);
    game_held = game_pressed = game_quit = game_pad = game_taps = 0;
    game_paddled = game_dialed = game_extras = game_in_kind = 0;
    game_dial = 0;
    gfx_inputs(GAME_INPUTS);
}

static void game_end(void)
{
    if (game_extras) gfx_sound(0, 0);
    gfx_inputs(0);
    gfx_clear(GFX_BLACK);
    gfx_show();
    LEDS = 0;
}

/* Shows the picture, waits until it has lasted GAME_MS and reads the buttons. */
static void game_frame(void)
{
#ifdef __AZ80__
    static uint8_t spent, i;
#else
    static uint16_t now;
#endif

    gfx_show();
    game_pressed = 0;
    if (game_taps) game_taps--;
#ifdef __AZ80__
    spent = GAME_WORK + (uint8_t)((gfx_count * 3) >> 4);   /* 0.174 ms per byte */
    if (gfx_count > 400) spent = GAME_MS;
    gfx_count = 0;
    game_poll();
    for (i = spent; i < GAME_MS; i += 2) {
        scm_delay(1);                           /* takes 2 ms on the aZ80 */
        game_poll();
    }
#else
    gfx_count = 0;
    do {
        game_poll();
        now = game_clock();
    } while ((uint16_t)(game_last - now) < (uint16_t)(GAME_MS * 921UL));
    game_last = now;
#endif
    game_dial = (int8_t)(game_dial_pos - game_dial_last);
    game_dial_last = game_dial_pos;
}

/* Waits some pictures. */
static void game_wait(uint8_t frames)
{
    while (frames--) game_frame();
}

/* A number with 5 digits (leading blanks) at x, y. */
static void game_number(int16_t x, int16_t y, uint16_t n, uint16_t fg, uint16_t bg)
{
    static char text[6];
    uint8_t i = 5;

    do {
        text[--i] = '0' + n % 10;
        n /= 10;
    } while (n);
    while (i) text[--i] = ' ';
    gfx_text(x, y, text, fg, bg, 1);
}

/* Text in the middle of the display. */
static void game_centre(int16_t y, const char *text, uint16_t fg, uint16_t bg, uint8_t size)
{
    uint8_t n = 0;

    while (text[n]) n++;
    gfx_text(160 - n * size * 3, y, text, fg, bg, size);
}

#ifdef GAME_SINE
/* Sine of a in 256ths of a circle, times 127 (#define GAME_SINE before the include). */
static const uint8_t game_quarter[65] = {
    0, 3, 6, 9, 12, 16, 19, 22, 25, 28, 31, 34, 37, 40, 43, 46, 49, 51, 54, 57, 60, 63, 65, 68, 71, 73, 76, 78, 81, 83, 85, 88,
    90, 92, 94, 96, 98, 100, 102, 104, 106, 107, 109, 111, 112, 113, 115, 116, 117, 118, 120, 121, 122, 122, 123, 124, 125, 125,
    126, 126, 126, 127, 127, 127, 127,
};

static int8_t game_sin(uint8_t a)
{
    uint8_t q = a & 63;

    switch (a >> 6) {
        case 0: return (int8_t)game_quarter[q];
        case 1: return (int8_t)game_quarter[64 - q];
        case 2: return -(int8_t)game_quarter[q];
    }
    return -(int8_t)game_quarter[64 - q];
}

#define game_cos(a) game_sin((uint8_t)((a) + 64))
#endif

/* Waits until a button is pressed; 0 = the player wants to leave. */
static uint8_t game_button(void)
{
    while (game_held && !game_quit) game_frame();       /* the buttons of the last game */
    do game_frame(); while (!game_pressed && !game_quit);
    return !game_quit;
}

/* Title screen; 0 = the player wants to leave. */
static uint8_t game_title(const char *name, const char *line1, const char *line2)
{
    gfx_clear(GFX_BLACK);
    game_centre(60, name, GFX_YELLOW, GFX_BLACK, 4);
    game_centre(125, line1, GFX_WHITE, GFX_BLACK, 1);
    game_centre(140, line2, GFX_WHITE, GFX_BLACK, 1);
    game_centre(185, "Press a button", GFX_CYAN, GFX_BLACK, 2);
    game_centre(222, "Q = quit", GFX_GREY, GFX_BLACK, 1);
    return game_button();
}

#endif
