/* Z180 Studio example (aZ80 VDP): Spiral, a game with two buttons on the aZ80 VDP.
   Your marker circles the middle: the left button turns it one way, the right button the other.
   Walls with a gap close in; be at the gap when a wall arrives. Started from SCM with  g 8000

   Left = left mouse button, a or Left key, joystick left;  right = right mouse button, d or Right key,
   joystick right;  both = Space or Up key. A key counts for a moment (the VDP sends no key release):
   hold a mouse button to hold. */
#include "scm.h"
#include "vgfx.h"
#define GAME_WORK 8
#define GAME_SINE
#include "vgame.h"

#define C_BACK   GFX_RGB(10, 8, 24)
#define C_CORE   GFX_RGB(80, 50, 140)
#define C_YOU    GFX_RGB(255, 220, 60)

#define TOP      14                   /* below the text line */
#define CX       160
#define CY       128
#define CORE     22                   /* the middle */
#define YOU      34                   /* distance of your marker */
#define HIT      40                   /* a wall at this distance touches your marker */
#define SIDES    6
#ifdef __AZ80__
#define WALLS    1                    /* half the line speed: one wall at a time */
#else
#define WALLS    2
#endif

static const uint16_t tints[4] = { GFX_RGB(240, 80, 120), GFX_RGB(80, 200, 240), GFX_RGB(120, 230, 100), GFX_RGB(250, 160, 60) };

static int16_t wall_r[WALLS];         /* distance of the corners, in 1/16 pixel, 0 = no wall */
static uint8_t wall_gap[WALLS];       /* the side without wall */
static uint8_t wall_turn[WALLS];      /* turn of the wall, 256ths */
static int16_t drawn_r[WALLS];        /* as drawn, in pixels */
static uint8_t drawn_turn[WALLS], drawn_gap[WALLS];
static uint8_t you, drawn_you;        /* your angle, 256ths */
static uint8_t shrink, spin, crashed, tint, near_core;
static uint16_t score, best;

static int16_t corner_x(uint8_t a, int16_t r) { return CX + ((r * game_sin(a)) >> 7); }
static int16_t corner_y(uint8_t a, int16_t r) { return CY - ((r * game_cos(a)) >> 7); }

/* the corners of the walls as drawn: the wall is erased with them */
static int16_t cx[WALLS][SIDES], cy[WALLS][SIDES];

/* the wall: five sides of a hexagon */
static void hexagon(uint8_t i, uint16_t c)
{
    static uint8_t s, t;

    for (s = 0; s < SIDES; s++) {
        if (s == drawn_gap[i]) continue;
        t = s + 1 == SIDES ? 0 : s + 1;
        gfx_line(cx[i][s], cy[i][s], cx[i][t], cy[i][t], c);
    }
}

static void corners(uint8_t i, int16_t r, uint8_t turn)
{
    static uint8_t s, a;

    for (s = 0; s < SIDES; s++) {
        a = turn + (uint8_t)((s * 256u) / SIDES);
        cx[i][s] = corner_x(a, r);
        cy[i][s] = corner_y(a, r);
    }
}

static void draw_you(uint16_t c)
{
    gfx_fill_circle(corner_x(drawn_you, YOU), corner_y(drawn_you, YOU), 3, c);
}

/* the side of a wall that your marker is on */
static uint8_t side_of(uint8_t angle, uint8_t turn)
{
    return (uint8_t)(((uint16_t)(uint8_t)(angle - turn) * SIDES) >> 8);
}

static void status(void)
{
    game_number(48, 3, score, GFX_YELLOW, GFX_BLACK);
    LEDS = (uint8_t)score;
}

static void new_wall(uint8_t i)
{
    wall_r[i] = 150 * 16;
    wall_gap[i] = game_dice(SIDES);
    wall_turn[i] = game_random() >> 8;
    drawn_r[i] = 0;
}

static void play(void)
{
    uint8_t i, j, r;

    score = 0;
    crashed = 0;
    shrink = 20;
    spin = 0;
    tint = 0;
    you = 0;
    drawn_you = 0;
    gfx_clear(C_BACK);
    gfx_fill_rect(0, 0, 320, TOP, GFX_BLACK);
    gfx_text(0, 3, "SCORE", GFX_WHITE, GFX_BLACK, 1);
    gfx_text(240, 3, "BEST", GFX_WHITE, GFX_BLACK, 1);
    game_number(280, 3, best, GFX_YELLOW, GFX_BLACK);
    gfx_fill_circle(CX, CY, CORE, C_CORE);
    status();
    for (i = 0; i < WALLS; i++) wall_r[i] = 0;
    new_wall(0);
    while (!crashed && !game_quit) {
        game_frame();
        if (game_held == GAME_A) you -= 6;
        else if (game_held == GAME_B) you += 6;
        near_core = 0;
        for (i = 0; i < WALLS; i++) {
            if (!wall_r[i]) continue;
            /* erase it where it was, draw it where it is now */
            if (drawn_r[i]) hexagon(i, C_BACK);
            wall_r[i] -= shrink;
            if ((wall_r[i] >> 4) < CORE + 26) near_core = 1;
            wall_turn[i] += spin;
            r = (uint8_t)(wall_r[i] >> 4);
            if (r < HIT && drawn_r[i] >= HIT) {               /* it reaches your marker */
                if (side_of(you, wall_turn[i]) != wall_gap[i]) crashed = 1;
                else {
                    score++;
                    status();
                    if (!(score % 4)) {
                        if (shrink < 40) shrink += 3;
                        if (score >= 8 && spin < 2) spin++;
                        tint = (tint + 1) & 3;
                    }
                }
            }
            if (r <= CORE + 2) {
                wall_r[i] = 0;
                drawn_r[i] = 0;
                continue;
            }
            drawn_r[i] = r;
            drawn_turn[i] = wall_turn[i];
            drawn_gap[i] = wall_gap[i];
            corners(i, r, wall_turn[i]);
            hexagon(i, tints[tint]);
        }
        /* the next wall when the last one is far enough in */
        j = 0xFF;
        for (i = 0; i < WALLS; i++) {
            if (!wall_r[i]) { if (j == 0xFF) j = i; continue; }
            /* time for a half turn of your marker against the turn of the walls, and a little more */
            if ((wall_r[i] >> 4) > 150 - (int16_t)(128 / (6 - spin) + 10) * shrink / 16) j = 0xFE;
        }
        if (j < WALLS) new_wall(j);
        if (near_core) gfx_fill_circle(CX, CY, CORE, C_CORE);
        /* your marker: drawn again when it moved or a wall passed it */
        if (drawn_you != you) {
            draw_you(C_BACK);
            drawn_you = you;
            draw_you(C_YOU);
        } else if (near_core) {
            draw_you(C_YOU);
        }
    }
    if (game_quit) return;
    for (r = 4; r < 20; r += 4) {
        gfx_fill_circle(corner_x(you, YOU), corner_y(you, YOU), r, r & 4 ? GFX_WHITE : GFX_RED);
        game_wait(2);
    }
    if (score > best) best = score;
    game_number(280, 3, best, GFX_YELLOW, GFX_BLACK);
    game_centre(200, "GAME OVER", GFX_RED, C_BACK, 3);
    game_wait(20);
    game_button();
}

int main(void)
{
    game_start();
    while (game_title("SPIRAL", "Left and right button turn your marker", "Be at the gap when a wall arrives"))
        play();
    game_end();
    return 0;
}
