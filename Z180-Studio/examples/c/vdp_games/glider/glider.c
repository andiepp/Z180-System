/* Z180 Studio example (aZ80 VDP): Cave Glider, a game with one button on the aZ80 VDP.
   Hold a button to rise, let it go to sink. Fly through the gaps between the rocks; crystals count
   three points. Started from SCM with  g 8000

   Any button: a mouse button (hold it to hold), Space, a, d or an arrow key (a short press), joystick. */
#include "scm.h"
#include "vgfx.h"
#define GAME_WORK 2
#include "vgame.h"

#define C_CAVE    GFX_RGB(8, 12, 32)
#define C_ROCK    GFX_RGB(0x70, 0x50, 0x38)
#define C_CRYSTAL GFX_RGB(64, 224, 255)
#define C_GLIDER  GFX_RGB(255, 208, 64)

#define TOP      12                   /* below the text line */
#define CEILING  20
#define FLOOR    228
#define GX       56                   /* left edge of the glider */
#define GW       24
#define GH       12
#define ONE      16                   /* height and speed in 1/16 pixel */
#define WIDTH    24                   /* of a rock */

#ifdef __AZ80__
#define ROCKS    2
#define SPACING  172
#define TAPER    0                    /* half the line speed: plain rocks */
#else
#define ROCKS    3
#define SPACING  140
#define TAPER    6                    /* narrower tips */
#endif
#define TIP      12                   /* height of a tip */

static const uint8_t glider[] = {     /* 24 x 12 */
    0x00, 0x7E, 0x00, 0x03, 0xFF, 0xC0, 0x1F, 0xFF, 0xF8, 0xFF, 0xFF, 0xFF, 0x7C, 0x3C, 0x3E, 0x20, 0x24, 0x04,
    0x00, 0x24, 0x00, 0x00, 0x66, 0x00, 0x00, 0x7F, 0x80, 0x03, 0xFF, 0xE0, 0x01, 0xFF, 0x80, 0x00, 0x7C, 0x00,
};

/* the crystal: the two triangles of move_crystal, 9 x 11 */
static const uint8_t crystal[] = {
    0x08, 0x00, 0x1C, 0x00, 0x3E, 0x00, 0x3E, 0x00, 0x7F, 0x00, 0xFF, 0x80,
    0x7F, 0x00, 0x3E, 0x00, 0x3E, 0x00, 0x1C, 0x00, 0x08, 0x00,
};

static uint8_t sprite;                /* firmware 1.9.10: the glider and the crystal are sprites */
#define S_GLIDER  62
#define S_CRYSTAL 61

static int16_t rock_x[ROCKS];
static uint8_t rock_top[ROCKS], rock_bottom[ROCKS];      /* the gap: top <= y < bottom */
static uint8_t rock_passed[ROCKS];

static int16_t crystal_x;             /* -20 = none */
static uint8_t crystal_y;

static int16_t height, climb;
static uint8_t gy, old_gy, speed, crashed;
static uint16_t score, best;

/* ---- rocks -------------------------------------------------------------------------------- */

static void new_rock(uint8_t i, int16_t at)
{
    uint8_t gap, room;

    gap = score > 18 ? 64 : 100 - (uint8_t)score * 2;
    room = FLOOR - CEILING - 2 * TIP - 12 - gap;
    rock_x[i] = at;
    rock_top[i] = CEILING + TIP + 6 + game_dice(room);
    rock_bottom[i] = rock_top[i] + gap;
    rock_passed[i] = 0;
}

/* The two strips of a layer (a rectangle of a rock) that change when it moves from x + speed to x. */
static void strips(int16_t at, uint8_t w, uint8_t y, uint8_t h)
{
    if (at < 320) gfx_fill_rect(at, y, speed, h, C_ROCK);
    if (at + w < 320) gfx_fill_rect(at + w, y, speed, h, C_CAVE);
}

static void move_rock(uint8_t i)
{
    static int16_t at;
    static uint8_t a, b;

    at = rock_x[i] - speed;
    rock_x[i] = at;
    if (at >= 320) return;
    a = rock_top[i];
    b = rock_bottom[i];
#if TAPER
    strips(at, WIDTH, CEILING, a - TIP - CEILING);
    strips(at + TAPER, WIDTH - 2 * TAPER, a - TIP, TIP);
    strips(at + TAPER, WIDTH - 2 * TAPER, b, TIP);
    strips(at, WIDTH, b + TIP, FLOOR - b - TIP);
#else
    strips(at, WIDTH, CEILING, a - CEILING);
    strips(at, WIDTH, b, FLOOR - b);
#endif
}

static void move_crystal(void)
{
    if (crystal_x <= -20) return;
    if (!sprite && crystal_x < 320 + 5) gfx_fill_rect(crystal_x - 5, crystal_y - 5, 11, 11, C_CAVE);
    crystal_x -= speed;
    if (crystal_x > -5 && crystal_x < 320 + 5) {
        if (sprite) vgfx_sprite_at(S_CRYSTAL, crystal_x - 4, crystal_y - 5);     /* 15 bytes instead of 200 */
        else {
            gfx_fill_triangle(crystal_x - 4, crystal_y, crystal_x, crystal_y - 5, crystal_x + 4, crystal_y, C_CRYSTAL);
            gfx_fill_triangle(crystal_x - 4, crystal_y, crystal_x, crystal_y + 5, crystal_x + 4, crystal_y, C_CRYSTAL);
        }
    } else if (sprite) vgfx_sprite_hide(S_CRYSTAL);
}

/* ---- play ------------------------------------------------------------------------------------ */

static void show_score(void)
{
    game_number(48, 2, score, GFX_YELLOW, GFX_BLACK);
    LEDS = (uint8_t)score;
}

static void hit_test(void)
{
    static uint8_t i;
    static int16_t at;

    if (gy < CEILING || gy + GH > FLOOR) crashed = 1;
    for (i = 0; i < ROCKS; i++) {
        at = rock_x[i];
        if (at < GX + GW - 3 && at + WIDTH > GX + 3 && (gy + 2 < rock_top[i] || gy + GH - 2 > rock_bottom[i])) crashed = 1;
        if (!rock_passed[i] && at + WIDTH < GX) {
            rock_passed[i] = 1;
            score++;
            speed = 3 + (uint8_t)(score >> 4);
            if (speed > 6) speed = 6;
            show_score();
        }
    }
    if (crystal_x < GX + GW + 3 && crystal_x > GX - 3 && crystal_y + 5 > gy && crystal_y < gy + GH + 5) {
        if (sprite) vgfx_sprite_hide(S_CRYSTAL);
        else gfx_fill_rect(crystal_x - 5, crystal_y - 5, 11, 11, C_CAVE);
        crystal_x = -20;
        score += 3;
        show_score();
    }
}

static void play(void)
{
    uint8_t i, j;
    int16_t last_x;

    score = 0;
    speed = 3;
    crashed = 0;
    gfx_clear(C_CAVE);
    gfx_fill_rect(0, 0, 320, TOP, GFX_BLACK);
    gfx_fill_rect(0, TOP, 320, CEILING - TOP, C_ROCK);
    gfx_fill_rect(0, FLOOR, 320, 240 - FLOOR, C_ROCK);
    gfx_text(0, 2, "SCORE", GFX_WHITE, GFX_BLACK, 1);
    gfx_text(240, 2, "BEST", GFX_WHITE, GFX_BLACK, 1);
    game_number(280, 2, best, GFX_YELLOW, GFX_BLACK);
    show_score();
    for (i = 0; i < ROCKS; i++) new_rock(i, 330 + i * SPACING);
    crystal_x = -20;
    height = 110 * ONE;
    climb = 0;
    gy = 110;
    while (!crashed && !game_quit) {
        if (game_held) climb -= 6; else climb += 5;
        if (climb > 56) climb = 56;
        if (climb < -56) climb = -56;
        height += climb;
        old_gy = gy;
        gy = (uint8_t)(height >> 4);

        for (i = 0; i < ROCKS; i++) move_rock(i);
        move_crystal();
        for (i = 0; i < ROCKS; i++) {
            if (rock_x[i] > -WIDTH - 8) continue;
            last_x = 0;
            for (j = 0; j < ROCKS; j++) if (rock_x[j] > last_x) last_x = rock_x[j];
            last_x += SPACING;
            new_rock(i, last_x < 325 ? 325 : last_x);
            if (crystal_x <= -20) {                     /* between the last two rocks */
                crystal_x = last_x + SPACING / 2 + WIDTH / 2;
                crystal_y = 70 + game_dice(110);
            }
        }
        hit_test();
        if (sprite) vgfx_sprite_at(S_GLIDER, GX, gy);    /* 15 bytes instead of about 500 */
        else {
            vgfx_uncover(GX, old_gy, GX, gy, GW, GH, C_CAVE);   /* the VDP: no flicker */
            gfx_bitmap(GX, gy, GW, GH, glider, C_GLIDER, C_CAVE);
        }
        game_frame();
    }
    if (sprite) {
        vgfx_sprite_hide(S_GLIDER);
        vgfx_sprite_hide(S_CRYSTAL);
    }
    if (game_quit) return;
    for (i = 4; i < 24; i += 4) {
        gfx_fill_circle(GX + 12, gy + 6, i, i & 4 ? GFX_YELLOW : GFX_RED);
        game_wait(2);
    }
    if (score > best) best = score;
    game_centre(90, "CRASHED", GFX_RED, C_CAVE, 3);
    gfx_text(130, 125, "SCORE", GFX_WHITE, C_CAVE, 1);
    game_number(166, 125, score, GFX_YELLOW, C_CAVE);
    gfx_text(130, 138, "BEST", GFX_WHITE, C_CAVE, 1);
    game_number(166, 138, best, GFX_YELLOW, C_CAVE);
    game_wait(20);
    game_button();
}

int main(void)
{
    game_start();
    if (vgfx_fixed) {
        sprite = 1;
        vgfx_sprite(S_GLIDER, GW, GH, glider, C_GLIDER);
        vgfx_sprite(S_CRYSTAL, 9, 11, crystal, C_CRYSTAL);
    }
    while (game_title("CAVE GLIDER", "Hold a button to rise, let it go to sink", "Crystals count three points"))
        play();
    game_end();
    return 0;
}
