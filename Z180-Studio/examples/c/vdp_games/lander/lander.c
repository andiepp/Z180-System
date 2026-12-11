/* Z180 Studio example (aZ80 VDP): Lander, a game with two buttons on the aZ80 VDP.
   The left engine pushes the ship up and to the right, the right one up and to the left, both push it
   straight up. Land softly on a green pad before the fuel is used up. Started from SCM with  g 8000

   Left = left mouse button, a or Left key, joystick left;  right = right mouse button, d or Right key,
   joystick right;  both = Space or Up key. A key counts for a moment (the VDP sends no key release):
   hold a mouse button to hold.

   The mouse moved left and right is the paddle: once it has moved it is the throttle of the main
   engine and the buttons push sideways; the engine sounds on the card's beeper. */
#include "scm.h"
#include "vgfx.h"
#define GAME_WORK 4
#define GAME_INPUTS (GFX_IN_BUTTONS | GFX_IN_PADDLE)
#include "vgame.h"

#define C_SKY    GFX_RGB(0, 0, 24)
#define C_ROCK   GFX_RGB(0x80, 0x60, 0x40)
#define C_SNOW   GFX_RGB(0xC8, 0xA8, 0x80)
#define C_PAD    GFX_RGB(0x20, 0xE0, 0x40)
#define C_FLAME  GFX_RGB(255, 160, 32)

#define POINTS   41                   /* height of the ground every 8 pixels */
#define SHIP_W   16
#define SHIP_H   14
#define FLAME_H  6                    /* flame of an engine (buttons) */
#define FLAME_MAX 10                  /* longest flame (full throttle) */
#define JET_W    4                    /* side jets (paddle mode) */
#define TOP      14                   /* below the text line */
#define ONE      64                   /* positions and speeds in 1/64 pixel */

/* limits for a soft landing, per picture */
#define SAFE_DOWN  52
#define SAFE_SIDE  28

#define GRAVITY  2
#define THRUST   3                    /* one engine, upwards */
#define PUSH     2                    /* one engine, sideways */

static const uint8_t ship[] = {       /* 16 x 14 */
    0x03, 0xC0, 0x07, 0xE0, 0x0F, 0xF0, 0x0C, 0x30, 0x1C, 0x38, 0x1F, 0xF8, 0x1F, 0xF8,
    0x3F, 0xFC, 0x3F, 0xFC, 0x1F, 0xF8, 0x3E, 0x7C, 0x66, 0x66, 0xC6, 0x63, 0xE0, 0x07,
};

static uint8_t ground[POINTS];        /* y of the surface */
static uint8_t pad_at[2], pad_wide[2];/* first point and width in points; pad 1 is the narrow one */

static int16_t x, y, vx, vy;          /* upper left corner of the ship */
static int16_t sx, sy;                /* the same in pixels */
static uint16_t fuel, score, best;
static uint8_t ships, level, landed;
static uint8_t paddle_first, use_paddle;   /* the paddle is the throttle once it has been moved */
static void paddle_check(void);
static uint8_t flame_l, flame_r, jets;  /* flame lengths under the left / right engine, side jets (GAME_A / B) */
static uint16_t thrust_acc;
static uint8_t fuel_acc, engine_note, led;

#define STARS 10
static int16_t star_x[STARS];
static uint8_t star_y[STARS], star;

/* ---- ground ---------------------------------------------------------------------------- */

static void make_ground(void)
{
    uint8_t i, h, step;
    int16_t v;

    step = 6 + level * 2;
    if (step > 22) step = 22;
    h = 190;
    for (i = 0; i < POINTS; i++) {
        v = (int16_t)h + game_dice(step) - (step >> 1);
        if (v > 226) v = 226;
        if (v < 150) v = 150;
        h = (uint8_t)v;
        ground[i] = h;
    }
    pad_wide[0] = level > 4 ? 3 : 4;
    pad_wide[1] = level > 2 ? 2 : 3;
    pad_at[0] = 2 + game_dice(13);
    pad_at[1] = 22 + game_dice(13);
    for (step = 0; step < 2; step++) {
        h = ground[pad_at[step]];
        for (i = 0; i <= pad_wide[step]; i++) ground[pad_at[step] + i] = h;
    }
}

static void draw_ground(void)
{
    uint8_t i, a, b;
    int16_t px = 0;

    for (i = 0; i < POINTS - 1; i++) {
        a = ground[i];
        b = ground[i + 1];
        gfx_fill_rect(px, a > b ? a : b, 8, 240 - (a > b ? a : b), C_ROCK);
        if (a > b) gfx_fill_triangle(px, a, px + 7, a, px + 7, b, C_ROCK);
        else if (b > a) gfx_fill_triangle(px, a, px, b, px + 7, b, C_ROCK);
        gfx_line(px, a, px + 7, b, C_SNOW);
        px += 8;
    }
    for (i = 0; i < 2; i++) {
        px = pad_at[i] << 3;
        a = ground[pad_at[i]];
        gfx_fill_rect(px, a, pad_wide[i] << 3, 3, C_PAD);
        gfx_text(px + (pad_wide[i] << 2) - 6, a + 5, i ? "x2" : "x1", C_PAD, C_ROCK, 1);
    }
}

/* Highest ground (smallest y) below the ship. */
static uint8_t ground_below(void)
{
    static uint8_t i, n, top, a, b, v;

    i = (uint8_t)(sx >> 3);
    n = (uint8_t)(sx & 7);
    a = ground[i];
    b = ground[i + 1];
    top = a > b ? a - (uint8_t)(((uint16_t)(a - b) * n) >> 3) : a + (uint8_t)(((uint16_t)(b - a) * n) >> 3);
    if (b < top) top = b;
    if (ground[i + 2] < top && n) top = ground[i + 2];
    if (!n) return top;
    a = ground[i + 2];                /* the right edge is in the next segment */
    if (i + 3 < POINTS) {
        b = ground[i + 3];
        v = a > b ? a - (uint8_t)(((uint16_t)(a - b) * n) >> 3) : a + (uint8_t)(((uint16_t)(b - a) * n) >> 3);
        if (v < top) top = v;
    }
    return top;
}

/* Number of the pad below both feet + 1, 0 = none. */
static uint8_t pad_below(void)
{
    uint8_t i;
    int16_t left;

    for (i = 0; i < 2; i++) {
        left = pad_at[i] << 3;
        if (sx >= left - 2 && sx + SHIP_W <= left + (pad_wide[i] << 3) + 2) return i + 1;
    }
    return 0;
}

/* ---- status line --------------------------------------------------------------------------- */

static uint16_t shown_fuel;
static uint8_t shown_speed;

static void status(void)
{
    gfx_fill_rect(0, 0, 320, TOP - 2, GFX_BLACK);
    gfx_text(0, 2, "FUEL", GFX_WHITE, GFX_BLACK, 1);
    gfx_rect(35, 1, 102, 9, GFX_GREY);
    gfx_text(144, 2, "SPEED", GFX_WHITE, GFX_BLACK, 1);
    gfx_text(192, 2, "SCORE", GFX_WHITE, GFX_BLACK, 1);
    game_digits(232, 2, score, 4, GFX_YELLOW, GFX_BLACK);
    gfx_text(272, 2, "SHIP", GFX_WHITE, GFX_BLACK, 1);
    game_digits(312, 2, ships, 1, GFX_YELLOW, GFX_BLACK);
    shown_fuel = 0xFFFF;
    shown_speed = 0xFF;
}

static void update_status(void)
{
    uint8_t safe;
    uint16_t f;

    f = fuel >> 2;                    /* 400 = 100 pixels */
    if (f != shown_fuel) {
        gfx_fill_rect(36, 2, f, 7, f > 25 ? GFX_GREEN : GFX_ORANGE);
        gfx_fill_rect(36 + f, 2, 100 - f, 7, GFX_BLACK);
        shown_fuel = f;
    }
    safe = vy <= SAFE_DOWN && vx <= SAFE_SIDE && vx >= -SAFE_SIDE;
    if (safe != shown_speed) {
        gfx_fill_circle(187, 5, 3, safe ? GFX_GREEN : GFX_RED);
        shown_speed = safe;
    }
}

/* ---- paddle: throttle, engine sound, LED ------------------------------------------------------------- */

/* The engines of one picture: the paddle is the main engine (0 .. about 6/64 pixel per picture upwards,
   gravity is 2), the buttons push sideways. Sets the flames: both grow with the throttle, a side jet
   shows a button. */
static void throttle(void)
{
    uint8_t engines = 0, note = 0;

    flame_l = flame_r = 0;
    if (fuel) {
        thrust_acc += (uint16_t)game_paddle * 3;           /* paddle * 3 / 128 per picture, the rest kept */
        vy -= (int16_t)(thrust_acc >> 7);
        thrust_acc &= 127;
        fuel_acc += game_paddle >> 1;                      /* full throttle: 2 per picture, as both buttons */
        while (fuel_acc >= 64 && fuel) { fuel_acc -= 64; fuel--; }
        if (game_paddle >= 24) {
            flame_l = flame_r = 2 + (uint8_t)(((uint16_t)game_paddle * (FLAME_MAX - 1)) >> 8);
            note = 28 + (game_paddle >> 3);
        }
        if (game_held & GAME_A && fuel) { vx += PUSH; fuel--; engines |= GAME_A; }
        if (game_held & GAME_B && fuel) { vx -= PUSH; fuel--; engines |= GAME_B; }
    }
    jets = engines;
    if (note != engine_note) { engine_note = note; game_sound(note, 0); }
}

static void set_led(uint8_t state)
{
    if (state != led) { led = state; game_led(state); }
}

static void quiet(void)
{
    if (engine_note) { engine_note = 0; game_sound(0, 0); }
}

/* ---- flight -------------------------------------------------------------------------------------- */

/* the ship and the flames l, r, j as they are on the screen */
/* the VDP: the ship was at ox, oy and is now at sx, sy; only what it leaves uncovered is cleared (no flicker) */
static void erase_ship(int16_t ox, int16_t oy, uint8_t l, uint8_t r, uint8_t j)
{
    vgfx_uncover(ox, oy, sx, sy, SHIP_W, SHIP_H, C_SKY);
    if (l) gfx_fill_rect(ox + 2, oy + SHIP_H, 5, l, C_SKY);
    if (r) gfx_fill_rect(ox + 9, oy + SHIP_H, 5, r, C_SKY);
    if (j & GAME_A) gfx_fill_rect(ox - JET_W, oy + 5, JET_W, 5, C_SKY);
    if (j & GAME_B) gfx_fill_rect(ox + SHIP_W, oy + 5, JET_W, 5, C_SKY);
}

static void draw_ship(void)
{
    gfx_bitmap(sx, sy, SHIP_W, SHIP_H, ship, GFX_WHITE, C_SKY);
    if (flame_l) gfx_fill_triangle(sx + 2, sy + SHIP_H, sx + 6, sy + SHIP_H, sx + 4, sy + SHIP_H + flame_l - 1, C_FLAME);
    if (flame_r) gfx_fill_triangle(sx + 9, sy + SHIP_H, sx + 13, sy + SHIP_H, sx + 11, sy + SHIP_H + flame_r - 1, C_FLAME);
    /* side jets: A pushes to the right, so its jet points left */
    if (jets & GAME_A) gfx_fill_triangle(sx - 1, sy + 5, sx - 1, sy + 9, sx - JET_W, sy + 7, C_FLAME);
    if (jets & GAME_B) gfx_fill_triangle(sx + SHIP_W, sy + 5, sx + SHIP_W, sy + 9, sx + SHIP_W + JET_W - 1, sy + 7, C_FLAME);
}

static void no_flames(void)
{
    flame_l = flame_r = jets = 0;
}

/* One flight; landed = pad + 1, 0 = crash. */
static void fly(void)
{
    uint8_t engines, g, i, fl, fr, jt, touched;
    int16_t ox, oy;

    x = (int16_t)(20 + game_dice(250)) * ONE;
    y = (TOP + 4) * ONE;
    vx = (int16_t)game_dice(65) - 32;
    vy = 0;
    sx = x >> 6;
    sy = y >> 6;
    no_flames();
    landed = 0;
    thrust_acc = fuel_acc = 0;
    for (;;) {
        fl = flame_l; fr = flame_r; jt = jets;       /* the flames on the screen, erased below */
        paddle_check();
        if (use_paddle) throttle();
        else {
            engines = game_held;
            if (!fuel) engines = 0;
            if (engines & GAME_A) { vx += PUSH; vy -= THRUST; fuel--; }
            if (engines & GAME_B && fuel) { vx -= PUSH; vy -= THRUST; fuel--; }
            flame_l = engines & GAME_A ? FLAME_H : 0;
            flame_r = engines & GAME_B ? FLAME_H : 0;
            jets = 0;
        }
        set_led(fuel > 100 ? GFX_LED_ON : GFX_LED_FAST);
        vy += GRAVITY;
        if (vy < -128) vy = -128;
        x += vx;
        y += vy;
        if (x < JET_W * ONE) { x = JET_W * ONE; vx = -vx >> 1; }       /* the side jets stay on the screen */
        if (x > (320 - SHIP_W - JET_W) * ONE) { x = (320 - SHIP_W - JET_W) * ONE; vx = -vx >> 1; }
        if (y < TOP * ONE) { y = TOP * ONE; if (vy < 0) vy = 0; }

        ox = sx;
        oy = sy;
        sx = x >> 6;
        sy = y >> 6;
        g = ground_below();
        touched = sy + SHIP_H >= g;
        if (touched) sy = g - SHIP_H;
        erase_ship(ox, oy, fl, fr, jt);
        if (touched) {                /* touched the ground */
            no_flames();
            quiet();
            i = pad_below();
            if (i && vy <= SAFE_DOWN && vx <= SAFE_SIDE && vx >= -SAFE_SIDE) landed = i;
            draw_ship();
            update_status();
            return;
        }
        if (sy + SHIP_H + FLAME_MAX >= g) flame_l = flame_r = 0;   /* no flames into the ground */
        if (star < STARS) gfx_pixel(star_x[star], star_y[star], GFX_WHITE);
        if (++star >= STARS) star = 0;
        draw_ship();
        update_status();
        LEDS = (uint8_t)(fuel >> 1);
        game_frame();
        if (game_quit) { quiet(); return; }
    }
}

static void explode(void)
{
    uint8_t r;

    for (r = 4; r < 24; r += 4) {
        gfx_fill_circle(sx + 8, sy + 8, r, r & 4 ? GFX_YELLOW : GFX_RED);
        game_sound(52 - r, 80);
        game_wait(2);
    }
}

/* A display with a paddle reports it from the start (Studio's slider stands in the middle): the
   paddle becomes the throttle only when the player moves it, until then the buttons are the engines. */
static void paddle_check(void)
{
    int16_t d;

    if (!game_paddled || use_paddle) return;
    if (paddle_first == 0xFF) { paddle_first = game_paddle >> 1; return; }
    d = (int16_t)(game_paddle >> 1) - paddle_first;
    if (d > 6 || d < -6) use_paddle = 1;
}

static void play(void)
{
    uint8_t i;
    uint16_t points;

    score = 0;
    ships = 3;
    level = 1;
    while (ships && !game_quit) {
        fuel = 400;
        gfx_clear(C_SKY);
        for (i = 0; i < STARS; i++) {
            star_x[i] = (int16_t)game_dice(160) << 1;
            star_y[i] = 20 + game_dice(120);
            gfx_pixel(star_x[i], star_y[i], GFX_WHITE);
        }
        make_ground();
        draw_ground();
        status();
        game_frame();
        fly();
        if (game_quit) break;
        if (landed) {
            points = (landed == 2 ? 100 : 50) + (fuel >> 2);
            score += points;
            if (level < 200) level++;
            game_centre(60, "LANDED", GFX_GREEN, C_SKY, 3);
            set_led(GFX_LED_SLOW);
            game_sound(76, 150);
        } else {
            explode();
            ships--;
            game_centre(60, "CRASHED", GFX_RED, C_SKY, 3);
            set_led(GFX_LED_OFF);
        }
        if (score > best) best = score;
        status();
        update_status();
        game_wait(40);
    }
    set_led(GFX_LED_OFF);
    if (game_quit) return;
    game_centre(95, "SCORE", GFX_WHITE, C_SKY, 2);
    game_number(140, 115, score, GFX_YELLOW, C_SKY);
    game_centre(130, "BEST", GFX_WHITE, C_SKY, 1);
    game_number(140, 141, best, GFX_YELLOW, C_SKY);
    game_button();
}

int main(void)
{
    game_start();
    paddle_first = 0xFF;
    while (game_title("LANDER", "Buttons: engines. Paddle: throttle, buttons steer", "Land on a green pad while the light is green"))
        play();
    game_end();
    return 0;
}
