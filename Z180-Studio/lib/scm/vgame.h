/*
 * Z180 Studio - the small games of game.h on the aZ80 VDP (HDMI video card with USB keyboard and mouse).
 *
 * The same functions as game.h; a game for the Display card runs on the VDP with
 *   #include "scm.h"
 *   #include "vgfx.h"
 *   #include "vgame.h"
 *
 * Input, read from the console (the card sends its keyboard and the answers to the mouse question there):
 *   mouse buttons   held: left = A, right = B, middle or both = both (the card is asked with ESC[9n in
 *                   every picture; it answers with the buttons held at that moment)
 *   keys            a key press is a short tap (the card sends no repeat and no release):
 *                   a or Left = A, d or Right = B, Space or Up = both; Q leaves the game
 *   mouse x         the paddle: game_paddle 0..255 over the width of the screen (game_paddled once the
 *                   mouse has moved); moving it left and right turns the dial (game_dial, game_dialed)
 *   aZ80            the buttons and joystick of the Digital I/O card as in game.h
 * In Z180 Studio's VDP mode the mouse over the picture and the keys (click the picture first) are the
 * card's; they go to the target over the serial line like the card's.
 *
 * Every byte goes over the serial line as text: a picture can send about 230 bytes in 40 ms at 57600 baud.
 */
#ifndef VGAME_H
#define VGAME_H

#include <stdint.h>

#define GAME_A     1
#define GAME_B     2
#define GAME_BOTH  3

#ifndef GAME_MS
#define GAME_MS    40
#endif

#ifndef GAME_WORK
#define GAME_WORK  3
#endif

/* pictures a key press counts as held */
#ifndef GAME_TAP
#define GAME_TAP   5
#endif

/* mouse pixels per dial step */
#ifndef GAME_DIAL_PIXELS
#define GAME_DIAL_PIXELS 6
#endif

static uint8_t game_held;        /* buttons held now */
static uint8_t game_pressed;     /* buttons pressed since the last picture */
static uint8_t game_quit;        /* Q was typed */
static uint16_t game_seed = 1;

static uint8_t game_tap, game_taps, game_mouse_buttons;

static uint8_t game_paddle = 128;  /* paddle 0..255: the mouse x */
static uint8_t game_paddled;     /* the mouse has moved */
static int8_t game_dial;         /* dial steps in the last picture */
static uint8_t game_dialed;      /* the mouse has moved */
static uint8_t game_extras = 1;  /* the card has sound */

static uint8_t game_esc;         /* 1: ESC received, 2: ESC [ received */
static uint8_t game_esc_age;     /* pictures since an ESC */
static uint16_t game_num[3];
static uint8_t game_nums;
static uint8_t game_asked;       /* pictures since the mouse was asked, 0 = not asked */
static int16_t game_mouse_x = -1, game_dial_x;

static void game_led(uint8_t state)
{
    (void)state;                   /* the card has no LED */
}

static void game_sound(uint8_t note, uint16_t ms)
{
    gfx_sound(note, ms);
}

static void game_key(uint8_t now)
{
    game_tap = now;
    game_taps = GAME_TAP;
    game_pressed |= now;
}

/* the answer to ESC[9n: y, x (0..639), buttons */
static void game_mouse(int16_t x, uint8_t buttons)
{
    if (game_mouse_x >= 0 && x != game_mouse_x) {
        if (!game_dialed) game_dial_x = game_mouse_x;
        game_paddled = game_dialed = 1;
    }
    game_mouse_x = x;
    if (x > 639) x = 639;
    game_paddle = (uint8_t)(((uint16_t)x * 2) / 5);
    game_mouse_buttons = buttons & 7;
}

#ifndef __AZ80__
/* the Z180's serial port receives nothing after an overrun until the flag is cleared (see game.h) */
static void game_serial_errors(void)
{
    if (z180_in(0x04) & 0x70) z180_out(0x00, z180_in(0x00) & 0xF7);
    if (z180_in(0x05) & 0x70) z180_out(0x01, z180_in(0x01) & 0xF7);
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
        if (game_esc == 1) {
            if (c == '[') {
                game_esc = 2;
                game_nums = 0;
                game_num[0] = game_num[1] = game_num[2] = 0;
                continue;
            }
            game_esc = 0;                       /* a lone ESC: ignored, the byte counts as a key */
        } else if (game_esc == 2) {
            if (c >= '0' && c <= '9') {
                if (game_nums < 3) game_num[game_nums] = game_num[game_nums] * 10 + (c - '0');
                continue;
            }
            if (c == ';') {
                game_nums++;
                continue;
            }
            if (c == '-') continue;
            game_esc = 0;
            if (c == 'R') {
                if (game_nums == 2) game_mouse((int16_t)game_num[1], (uint8_t)game_num[2]);
                game_asked = 0;
            }
            else if (c == 'D') game_key(GAME_A);        /* cursor keys */
            else if (c == 'C') game_key(GAME_B);
            else if (c == 'A') game_key(GAME_BOTH);
            continue;
        }
        if (c == 27) {
            game_esc = 1;
            game_esc_age = 0;
        }
        else if (c == 'q' || c == 'Q') game_quit = 1;
        else if (c == ' ') game_key(GAME_BOTH);
        else if (c == 'a' || c == 'A') game_key(GAME_A);
        else if (c == 'd' || c == 'D') game_key(GAME_B);
    }
    now = 0;
    c = game_mouse_buttons;
    if (c & 1) now |= GAME_A;
    if (c & 2) now |= GAME_B;
    if (c & 4) now |= GAME_BOTH;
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
#endif
    vgfx_start();
#ifndef __AZ80__
    game_last = game_clock();
#endif
    game_held = game_pressed = game_quit = game_taps = game_mouse_buttons = 0;
    game_paddled = game_dialed = game_esc = game_asked = 0;
    game_dial = 0;
    game_mouse_x = -1;
}

#ifdef __AZ80__
/* About 2 ms, reading the input all the time. The aZ80's serial port holds one byte: an answer of the
   card (14 bytes in 2.4 ms) is only received whole while the program polls (scm_kbhit takes in the whole
   burst); scm_delay would lose it. 43 rounds of about 170 clocks at 3.6864 MHz. */
static void game_listen(void)
{
    static uint8_t k;

    for (k = 0; k < 43; k++)
        if (scm_kbhit()) game_poll();
}
#else
#define game_listen() scm_delay(1)
#endif

static void game_end(void)
{
    uint8_t n;

    /* the answer to the last ESC[9n must not reach SCM's command line: wait for it (up to about half a second) */
    for (n = 0; game_asked && n < 250; n++) {
        game_listen();
        game_poll();
    }
    vgfx_end();
    LEDS = 0;
}

/* Waits until the picture has lasted GAME_MS, asks for the mouse and reads the input. */
static void game_frame(void)
{
#ifdef __AZ80__
    static uint8_t spent, i;
#else
    static uint16_t now;
#endif
    static int16_t steps;

    if (game_asked == 0 || ++game_asked > 12) {
        /* ESC[9n: the card answers ESC[y;x;buttonsR (about 2 to 20 ms later) */
        scm_put_raw(0x1B);
        scm_put_raw('[');
        scm_put_raw('9');
        scm_put_raw('n');
        gfx_count += 4;
        game_asked = 1;
    }
    /* A lone ESC does not quit: on the aZ80 a cursor key (ESC [ D) that arrives while the program draws
       loses its last two bytes, and only the ESC remains. */
    if (game_esc && ++game_esc_age > 2) game_esc = 0;
    game_pressed = 0;
    if (game_taps) game_taps--;
#ifdef __AZ80__
    spent = GAME_WORK + (uint8_t)((gfx_count * 3) >> 4);   /* 0.174 ms per byte */
    if (gfx_count > 400) spent = GAME_MS;
    gfx_count = 0;
    game_poll();
    for (i = spent; i < GAME_MS; i += 2) game_listen();
    /* the answer must arrive while the program listens, not while it draws: up to 60 ms more
       (no answer, no VDP: the next question after 12 pictures) */
    for (i = 0; game_asked == 1 && i < 30; i++) game_listen();
#else
    gfx_count = 0;
    do {
        game_poll();
        now = game_clock();
    } while ((uint16_t)(game_last - now) < (uint16_t)(GAME_MS * 921UL));
    game_last = now;
#endif
    game_dial = 0;
    if (game_dialed) {
        steps = (game_mouse_x - game_dial_x) / GAME_DIAL_PIXELS;
        if (steps > 127) steps = 127;
        if (steps < -127) steps = -127;
        game_dial = (int8_t)steps;
        game_dial_x += steps * GAME_DIAL_PIXELS;
    }
}

/* Waits some pictures. */
static void game_wait(uint8_t frames)
{
    while (frames--) game_frame();
}

/* A number in the given number of characters (leading blanks) at x, y (the text layer: 8 pixels per
   character; a number that does not fit shows its last digits). */
static void game_digits(int16_t x, int16_t y, uint16_t n, uint8_t digits, uint16_t fg, uint16_t bg)
{
    static char text[6];
    uint8_t i = digits;

    text[i] = 0;
    do {
        text[--i] = '0' + n % 10;
        n /= 10;
    } while (n && i);
    while (i) text[--i] = ' ';
    gfx_text(x, y, text, fg, bg, 1);
}

/* A number with 5 digits (leading blanks) at x, y. */
#define game_number(x, y, n, fg, bg) game_digits(x, y, n, 5, fg, bg)

/* Text in the middle of the screen (every size is one character of the text layer). */
static void game_centre(int16_t y, const char *text, uint16_t fg, uint16_t bg, uint8_t size)
{
    uint8_t n = 0;

    while (text[n]) n++;
    if (n > 40) n = 40;
    gfx_text((int16_t)((40 - n) / 2) * 8, y, text, fg, bg, size);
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
    while (game_held && !game_quit) game_frame();       /* the press itself is not a move of the game */
    return !game_quit;
}

/* A line of the title screen in the middle; a line longer than the screen goes on in the next row. */
static uint8_t game_title_line(int16_t y, const char *text)
{
    static char part[41];
    uint8_t n = 0, cut, i;

    while (text[n]) n++;
    if (n <= 40) {
        game_centre(y, text, GFX_WHITE, GFX_WHITE, 1);
        return 1;
    }
    for (cut = n / 2; cut && text[cut] != ' '; cut--) ;      /* the space nearest the middle */
    for (i = n / 2; i < n && i - n / 2 < n / 2 - cut; i++)
        if (text[i] == ' ') {
            cut = i;
            break;
        }
    for (i = 0; i < cut && i < 40; i++) part[i] = text[i];
    part[i] = 0;
    game_centre(y, part, GFX_WHITE, GFX_WHITE, 1);
    game_centre(y + 8, text + cut + 1, GFX_WHITE, GFX_WHITE, 1);
    return 2;
}

/* Title screen; 0 = the player wants to leave. The name is spaced out in a frame. */
static uint8_t game_title(const char *name, const char *line1, const char *line2)
{
    static char spaced[40];
    uint8_t i = 0, n = 0;
    int16_t y;

    while (name[n] && 2 * n < 38) {
        if (n) spaced[i++] = ' ';
        spaced[i++] = name[n++];
    }
    spaced[i] = 0;
    gfx_clear(GFX_BLACK);
    gfx_fill_rect(8, 40, 304, 48, GFX_NAVY);
    gfx_rect(8, 40, 304, 48, GFX_YELLOW);
    gfx_rect(11, 43, 298, 42, GFX_ORANGE);
    game_centre(60, spaced, GFX_YELLOW, GFX_YELLOW, 1);
    y = 112 + 8 * game_title_line(112, line1);
    game_title_line(y + 8, line2);
    game_centre(184, "Press a key or a mouse button", GFX_CYAN, GFX_CYAN, 1);
    game_centre(224, "Q = quit", GFX_GREY, GFX_GREY, 1);
    return game_button();
}

#endif
