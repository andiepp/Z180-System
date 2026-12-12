/* Z180 Studio example (aZ80 VDP): Ice Rider, a game with one button on the aZ80 VDP.
   The rider slides down the slope, to the left or to the right; a press changes the direction. Ride
   between the trees and through the flags. Started from SCM with  g 8000

   Any button: a mouse button (hold it to hold), Space, a, d or an arrow key (a short press), joystick. */
#include "scm.h"
#include "vgfx.h"
#define GAME_WORK 5
#include "vgame.h"

#define C_SNOW   GFX_RGB(225, 235, 245)
#define C_TRAIL  GFX_RGB(150, 175, 205)
#define C_TREE   GFX_RGB(30, 120, 60)
#define C_TRUNK  GFX_RGB(110, 70, 40)
#define C_FLAG   GFX_RGB(230, 40, 40)
#define C_RIDER  GFX_RGB(30, 60, 200)

#define TOP      14                   /* below the text line */
#define ROWS     11                   /* rows of the slope: 20 pixels each */
#define ROW_H    20
#define TREES    44
#define RW       8                    /* the rider */
#define RH       10

static const uint8_t rider[] = { 0x18, 0x18, 0x3C, 0x7E, 0xBD, 0x3C, 0x24, 0x24, 0x42, 0xFF };

static int16_t way[ROWS + 1];         /* middle of the free way in each row */
static uint8_t room;                  /* half its width */
static int16_t tree_x[TREES];
static uint8_t tree_y[TREES], trees;
static int16_t flag_x;                /* the gate in the middle of the slope */
static uint8_t flag_y, flag_open, flag_counted;

static int16_t x, y, old_x, old_y;    /* x in 1/16 pixel */
static int8_t dir;                    /* +1 right, -1 left */
static uint8_t speed, side, crashed, slopes;
static uint16_t score, best;
static uint8_t sprite;                /* firmware 1.9.10: the trees are sprites 0.., the rider sprite 62 */
static uint8_t tree_sprites;          /* tree sprites shown */
static uint8_t crown[2 * 15];         /* 15 x 15, as gfx_fill_triangle draws it */
#define RIDER    62

/* ---- the slope ------------------------------------------------------------------------------- */

/* Tree i. As a sprite the crown costs about 16 bytes, as a filled triangle about 300 (one line per row). */
static void tree(uint8_t i)
{
    static int16_t tx;
    static uint8_t ty;

    tx = tree_x[i];
    ty = tree_y[i];
    if (sprite) vgfx_sprite_at(i, tx - 7, ty);
    else gfx_fill_triangle(tx, ty, tx - 7, ty + 14, tx + 7, ty + 14, C_TREE);
    gfx_fill_rect(tx - 1, ty + 14, 3, 4, C_TRUNK);
}

static void hide_trees(void)
{
    while (tree_sprites > 0) vgfx_sprite_hide(--tree_sprites);
}

/* A way the rider can take: in each row at most 'side' pixels away from the row before. */
static void make_slope(void)
{
    uint8_t r, i, n;
    int16_t w, tx;

    room = slopes > 9 ? 22 : 40 - slopes * 2;
    way[0] = x >> 4;
    for (r = 1; r <= ROWS; r++) {
        w = way[r - 1] + (int16_t)game_dice(2 * side + 1) - side;
        if (w < room + 12) w = room + 12;
        if (w > 308 - room) w = 308 - room;
        way[r] = w;
    }
    trees = 0;
    for (r = 1; r < ROWS && trees < TREES - 4; r++) {
        n = 2 + game_dice(slopes > 5 ? 3 : 2);
        for (i = 0; i < n; i++) {
            tx = 8 + game_dice(152) * 2;
            /* not on the way: it is as wide as the row before and after */
            if (tx > way[r] - room - 10 && tx < way[r] + room + 10) continue;
            if (tx > way[r + 1] - room - 10 && tx < way[r + 1] + room + 10) continue;
            tree_x[trees] = tx;
            tree_y[trees++] = TOP + r * ROW_H;
        }
    }
    r = ROWS / 2;
    flag_x = way[r];
    flag_y = TOP + r * ROW_H + 4;
    flag_counted = 0;
}

static void draw_slope(void)
{
    uint8_t i;

    if (sprite) {
        vgfx_sprite_hide(RIDER);
        while (tree_sprites > trees) vgfx_sprite_hide(--tree_sprites);
        tree_sprites = trees;
    }
    gfx_fill_rect(0, TOP, 320, 240 - TOP, C_SNOW);
    for (i = 0; i < trees; i++) tree(i);
    flag_open = room - 6;
    gfx_fill_rect(flag_x - flag_open - 2, flag_y, 2, 12, C_FLAG);
    gfx_fill_rect(flag_x - flag_open - 2, flag_y, 6, 4, C_FLAG);
    gfx_fill_rect(flag_x + flag_open, flag_y, 2, 12, C_FLAG);
    gfx_fill_rect(flag_x + flag_open - 4, flag_y, 6, 4, C_FLAG);
}

static void status(void)
{
    game_number(48, 3, score, GFX_YELLOW, GFX_BLACK);
    game_digits(144, 3, slopes + 1, 3, GFX_YELLOW, GFX_BLACK);
    LEDS = (uint8_t)score;
}

/* ---- the ride ---------------------------------------------------------------------------------- */

static void hit_test(void)
{
    static uint8_t i;
    static int16_t px, tx;

    px = x >> 4;
    if (px < 1 || px + RW > 319) { crashed = 1; return; }
    for (i = 0; i < trees; i++) {
        tx = tree_x[i];
        if (px + RW - 2 < tx - 5 || px + 2 > tx + 5) continue;
        if (y + RH - 1 < tree_y[i] + 4 || y > tree_y[i] + 17) continue;
        crashed = 1;
        return;
    }
    if (!flag_counted && y > flag_y) {
        flag_counted = 1;
        if (px + RW / 2 > flag_x - flag_open && px + RW / 2 < flag_x + flag_open) {
            score += 5;
            status();
        }
    }
}

/* The rider at x, y. As a sprite only its place goes over the line (about 15 bytes); as a bitmap every
   row of it (about 500 bytes, 90 ms at 57600 baud). */
static void rider_at(void)
{
    if (sprite) vgfx_sprite_at(RIDER, x >> 4, y);
    else gfx_bitmap(x >> 4, y, RW, RH, rider, C_RIDER, C_SNOW);
}

static void ride(void)
{
    old_x = x >> 4;
    old_y = y;
    if (game_pressed) dir = -dir;
    x += dir * (int16_t)speed * 16;   /* as fast sideways as down */
    y += speed;
    if (!sprite) vgfx_uncover(old_x, old_y, x >> 4, y, RW, RH, C_SNOW);     /* the VDP: no flicker */
    gfx_line(old_x + RW / 2, old_y, (x >> 4) + RW / 2, y, C_TRAIL);
    rider_at();
}

static void play(void)
{
    uint8_t r;

    score = 0;
    slopes = 0;
    crashed = 0;
    gfx_fill_rect(0, 0, 320, TOP, GFX_BLACK);
    gfx_text(0, 3, "SCORE", GFX_WHITE, GFX_BLACK, 1);
    gfx_text(96, 3, "SLOPE", GFX_WHITE, GFX_BLACK, 1);
    gfx_text(240, 3, "BEST", GFX_WHITE, GFX_BLACK, 1);
    game_number(280, 3, best, GFX_YELLOW, GFX_BLACK);
    x = 156 * 16;
    dir = 1;
    while (!crashed && !game_quit) {
        speed = slopes < 8 ? 2 + slopes / 2 : 6;
        side = 12;                    /* the way moves at most that many pixels per row */
        make_slope();
        draw_slope();
        status();
        y = TOP;
        for (r = 0; r < 20 && !game_quit; r++) {
            rider_at();
            game_frame();
        }
        while (y < 240 - RH - speed && !crashed && !game_quit) {
            game_frame();
            ride();
            hit_test();
        }
        if (!crashed) {
            score += 10;
            slopes++;
        }
    }
    if (sprite) vgfx_sprite_hide(RIDER);
    if (game_quit) {
        hide_trees();
        return;
    }
    for (r = 4; r < 16; r += 4) {
        gfx_fill_circle((x >> 4) + RW / 2, y + RH / 2, r, r & 4 ? C_FLAG : C_TRAIL);
        game_wait(2);
    }
    if (score > best) best = score;
    game_number(280, 3, best, GFX_YELLOW, GFX_BLACK);
    game_centre(100, "CRASHED", GFX_RED, C_SNOW, 3);
    game_wait(20);
    game_button();
    hide_trees();
}

/* The crown as gfx_fill_triangle(tx, ty, tx - 7, ty + 14, tx + 7, ty + 14) fills it: row r from tx - r/2 to tx + r/2. */
static void make_crown(void)
{
    static const uint8_t bits[8] = { 0x80, 0x40, 0x20, 0x10, 0x08, 0x04, 0x02, 0x01 };  /* not 0x80 >> n: z88dk */
    static uint8_t r, c;

    for (r = 0; r < 15; r++)
        for (c = 7 - r / 2; c <= 7 + r / 2; c++) crown[2 * r + (c >> 3)] |= bits[c & 7];
}

int main(void)
{
    uint8_t i;

    game_start();
    if (vgfx_fixed) {
        sprite = 1;
        make_crown();
        for (i = 0; i < TREES; i++) vgfx_sprite(i, 15, 15, crown, C_TREE);
        vgfx_sprite(RIDER, RW, RH, rider, C_RIDER);
    }
    while (game_title("ICE RIDER", "A press changes the direction", "Ride between the trees, through the red flags"))
        play();
    game_end();
    return 0;
}
