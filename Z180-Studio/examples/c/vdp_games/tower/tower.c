/* Z180 Studio example (aZ80 VDP): Tower, a game with one button on the aZ80 VDP.
   A block swings from side to side; a press drops it on the tower. What overhangs falls off and the
   next block is only as wide as the rest. Three exact hits in a row make it wider again.
   Started from SCM with  g 8000

   Any button: a mouse button (hold it to hold), Space, a, d or an arrow key (a short press), joystick. */
#include "scm.h"
#include "vgfx.h"
#define GAME_WORK 6
#include "vgame.h"

#define TOP      14                   /* below the text line */
#define ROW      14                   /* height of a block */
#define ROWS     9                    /* blocks of the tower that are visible */
#define GROUND   226                  /* y below the lowest visible block */
#define START_W  96
#define EXACT    2                    /* pixels that still count as exact */

static const uint16_t colours[12] = {
    GFX_RGB(255, 80, 80), GFX_RGB(255, 140, 60), GFX_RGB(255, 200, 60), GFX_RGB(220, 230, 60),
    GFX_RGB(130, 220, 80), GFX_RGB(60, 210, 120), GFX_RGB(60, 210, 200), GFX_RGB(60, 170, 240),
    GFX_RGB(90, 120, 255), GFX_RGB(150, 100, 255), GFX_RGB(210, 90, 240), GFX_RGB(255, 90, 170),
};

/* the sky from the ground up into space */
static const uint16_t skies[6] = {
    GFX_RGB(70, 110, 170), GFX_RGB(50, 80, 150), GFX_RGB(40, 50, 120), GFX_RGB(30, 30, 90), GFX_RGB(16, 16, 60), GFX_RGB(8, 8, 32),
};

static int16_t left[ROWS], wide[ROWS];/* visible blocks, 0 = the lowest */
static uint8_t tint[ROWS];
static uint8_t rows;                  /* how many of them are used */

static int16_t x, w, speed, at;       /* the swinging block: at = x in 1/16 pixel */
static int16_t fall_x, fall_y, fall_w, fall_v;     /* the piece that falls, fall_w = 0: none */
static uint8_t fall_tint;
static uint8_t next_tint, exact, over;
static uint16_t height, best, sky;

static int16_t row_y(uint8_t r)
{
    return GROUND - ROW - r * ROW;
}

static void block(int16_t bx, int16_t y, int16_t bw, uint8_t t)
{
    gfx_fill_rect(bx, y, bw, ROW - 1, colours[t]);
}

/* The tower, shifted down by some pixels (0 .. ROW). */
static void draw_tower(int16_t down)
{
    uint8_t r;
    int16_t y, h;

    gfx_fill_rect(0, TOP, 320, GROUND - TOP, sky);
    for (r = 0; r < rows; r++) {
        y = row_y(r) + down;
        if (y >= GROUND) continue;
        h = GROUND - y;
        if (h > ROW - 1) h = ROW - 1;
        gfx_fill_rect(left[r], y, wide[r], h, colours[tint[r]]);
    }
}

static void status(void)
{
    game_number(44, 3, height, GFX_YELLOW, GFX_BLACK);
    LEDS = (uint8_t)height;
}

static void choose_sky(void)
{
    uint8_t i = (uint8_t)(height / 8);

    sky = skies[i > 5 ? 5 : i];
}

/* Puts back what is behind the falling piece: the sky and the parts of the tower. */
static void erase_piece(void)
{
    uint8_t r;
    int16_t top = fall_y, bottom = fall_y + ROW - 1, a, b, y, h;

    if (top >= GROUND) return;
    if (bottom > GROUND) bottom = GROUND;
    gfx_fill_rect(fall_x, top, fall_w, bottom - top, sky);
    for (r = 0; r < rows; r++) {
        y = row_y(r);
        if (y >= bottom || y + ROW - 1 <= top) continue;
        a = left[r] > fall_x ? left[r] : fall_x;
        b = left[r] + wide[r];
        if (b > fall_x + fall_w) b = fall_x + fall_w;
        if (b <= a) continue;
        h = y + ROW - 1 < bottom ? y + ROW - 1 : bottom;
        if (y < top) y = top;
        gfx_fill_rect(a, y, b - a, h - y, colours[tint[r]]);
    }
}

/* Moves the piece that was cut off. */
static void move_piece(void)
{
    if (!fall_w) return;
    erase_piece();
    fall_v++;
    fall_y += fall_v;
    if (fall_y >= GROUND) { fall_w = 0; return; }
    gfx_fill_rect(fall_x, fall_y, fall_w, fall_y + ROW - 1 > GROUND ? GROUND - fall_y : ROW - 1, colours[fall_tint]);
}

static void drop_piece(int16_t px, int16_t y, int16_t pw)
{
    if (fall_w) erase_piece();
    fall_x = px;
    fall_y = y;
    fall_w = pw;
    fall_v = 0;
    fall_tint = next_tint;
}

/* The tower is too high for the display: the lowest block leaves it. */
static void scroll(void)
{
    uint8_t r;
    int16_t d;

    choose_sky();
    fall_w = 0;
    for (d = 2; d <= ROW; d += 2) {
        draw_tower(d);
        game_frame();
    }
    for (r = 1; r < rows; r++) {
        left[r - 1] = left[r];
        wide[r - 1] = wide[r];
        tint[r - 1] = tint[r];
    }
    rows--;
}

/* The block has been dropped: cuts it. */
static void land(void)
{
    uint8_t r = rows - 1;
    int16_t y = row_y(rows), d;

    d = x - left[r];
    if (d >= -EXACT && d <= EXACT) {
        gfx_fill_rect(x, y, w, ROW - 1, sky);
        x = left[r];
        if (++exact == 3) {
            exact = 0;
            if (w < START_W) {
                w += 12;
                x -= 6;
                if (x < 0) x = 0;
            }
            game_centre(24, "WIDER", GFX_YELLOW, sky, 2);
        } else {
            game_centre(24, "EXACT", GFX_WHITE, sky, 2);
        }
        block(x, y, w, next_tint);
    } else {
        exact = 0;
        if (d >= w || d <= -w) {      /* beside the tower */
            over = 1;
            gfx_fill_rect(x, y, w, ROW - 1, sky);
            drop_piece(x, y, w);
            return;
        }
        if (d > 0) {
            w -= d;
            drop_piece(x + w, y, d);
        } else {
            w += d;
            drop_piece(x, y, -d);
            gfx_fill_rect(x, y, -d, ROW - 1, sky);
            x -= d;
        }
    }
    left[rows] = x;
    wide[rows] = w;
    tint[rows] = next_tint;
    rows++;
    height++;
    status();
    if (++next_tint == 12) next_tint = 0;
    speed = 40 + (int16_t)(height > 40 ? 40 : height) * 2;
}

/* A block swings until the button is pressed. */
static void swing(void)
{
    int16_t y = row_y(rows), old, v;

    v = game_dice(2) ? speed : -speed;
    at = v > 0 ? 8 * 16 : (312 - w) * 16;
    x = at >> 4;
    for (;;) {
        block(x, y, w, next_tint);
        game_frame();
        if (game_quit || game_pressed) break;
        move_piece();
        at += v;
        if (at < 8 * 16) { at = 8 * 16; v = speed; }
        if (at > (312 - w) * 16) { at = (312 - w) * 16; v = -speed; }
        old = x;
        x = at >> 4;
        /* only the strip that becomes free */
        if (x > old) gfx_fill_rect(old, y, x - old, ROW - 1, sky);
        else if (x < old) gfx_fill_rect(x + w, y, old - x, ROW - 1, sky);
    }
}

static void play(void)
{
    uint8_t i;

    height = 0;
    exact = 0;
    over = 0;
    fall_w = 0;
    next_tint = game_dice(12);
    w = START_W;
    speed = 40;
    rows = 1;
    left[0] = 112;
    wide[0] = START_W;
    tint[0] = next_tint;
    if (++next_tint == 12) next_tint = 0;
    choose_sky();
    gfx_fill_rect(0, 0, 320, TOP, GFX_BLACK);
    gfx_text(2, 3, "HEIGHT", GFX_WHITE, GFX_BLACK, 1);
    gfx_text(240, 3, "BEST", GFX_WHITE, GFX_BLACK, 1);
    game_number(280, 3, best, GFX_YELLOW, GFX_BLACK);
    gfx_fill_rect(0, GROUND, 320, 240 - GROUND, GFX_RGB(60, 90, 50));
    draw_tower(0);
    status();
    while (!over) {
        if (rows == ROWS) scroll();
        swing();
        if (game_quit) return;
        land();
        for (i = 0; i < 6; i++) {     /* a moment to look */
            move_piece();
            game_frame();
        }
        if (!over) gfx_fill_rect(125, 24, 70, 16, sky);
    }
    while (fall_w) {
        move_piece();
        game_frame();
    }
    if (height > best) best = height;
    game_number(280, 3, best, GFX_YELLOW, GFX_BLACK);
    game_centre(40, "GAME OVER", GFX_WHITE, sky, 3);
    game_wait(20);
    game_button();
}

int main(void)
{
    game_start();
    while (game_title("TOWER", "Press a button to drop the block", "Three exact hits make it wider"))
        play();
    game_end();
    return 0;
}
