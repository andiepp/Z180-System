/* Z180 Studio example (aZ80 VDP): Signal Box, a game with two buttons on the aZ80 VDP.
   Trains come from the left. Set the points so that each train reaches the station of its colour:
   the left button switches the first points, the right button the second ones. Started from SCM with  g 8000

   Left = left mouse button, a or Left key, joystick left;  right = right mouse button, d or Right key,
   joystick right;  both = Space or Up key. A key counts for a moment (the VDP sends no key release):
   hold a mouse button to hold. */
#include "scm.h"
#include "vgfx.h"
#define GAME_WORK 6
#include "vgame.h"

#define C_GROUND GFX_RGB(24, 40, 28)
#define C_TRACK  GFX_RGB(150, 150, 150)
#define C_DEAD   GFX_RGB(60, 70, 62)
#define C_SET    GFX_RGB(250, 250, 250)

#define TOP      14                   /* below the text line */
#define TRAINS   4
#define TW       16                   /* a train */
#define TH       8

/* The tracks: from the entry (0, 128) to points 1 at x = 90. Branch 0 goes up to station 0 (y 56);
   branch 1 goes on to points 2 at x = 170, which leads to station 1 (y 128) or down to station 2 (y 200). */
#define Y0       56
#define Y1       128
#define Y2       200
#define P1       90
#define P2       170
#define END      300

static const uint16_t colours[3] = { GFX_RGB(240, 70, 70), GFX_RGB(250, 210, 60), GFX_RGB(70, 160, 250) };

static int16_t train_d[TRAINS];       /* distance along x from the entry, in 1/16 pixel; < 0 = not there */
static uint8_t train_c[TRAINS];       /* colour = its station */
static uint8_t train_way[TRAINS];     /* 0 before points 1, 1 to station 0, 2 before points 2, 3 to station 1, 4 to station 2 */
static int16_t train_x[TRAINS], train_y[TRAINS];   /* as drawn, -1 = not drawn */
static uint8_t points1, points2;      /* 0: up, 1: on;  points 2: 0 straight on, 1 down */
static uint8_t lives, speed, gap, next_in;
static uint16_t score, best;

/* ---- tracks --------------------------------------------------------------------------------------- */

/* y of the track at x for a train on way w */
static int16_t track_y(int16_t x, uint8_t w)
{
    if (x <= P1 || !w) return Y1;
    if (w == 1) return x >= P1 + 40 ? Y0 : Y1 - (int16_t)(x - P1) * (Y1 - Y0) / 40;
    if (w != 4 || x <= P2) return Y1;
    return x >= P2 + 40 ? Y2 : Y1 + (int16_t)(x - P2) * (Y2 - Y1) / 40;
}

static void draw_tracks(void)
{
    gfx_line(0, Y1, P1, Y1, C_TRACK);
    gfx_line(P1, Y1, P1 + 40, Y0, points1 ? C_DEAD : C_SET);
    gfx_line(P1 + 40, Y0, END, Y0, C_TRACK);
    gfx_line(P1, Y1, P2, Y1, points1 ? C_SET : C_DEAD);
    gfx_line(P2, Y1, END, Y1, points2 ? C_DEAD : C_SET);
    gfx_line(P2, Y1, P2 + 40, Y2, points2 ? C_SET : C_DEAD);
    gfx_line(P2 + 40, Y2, END, Y2, C_TRACK);
}

static void station(uint8_t s, int16_t y)
{
    gfx_fill_rect(END, y - 14, 18, 28, colours[s]);
    gfx_fill_rect(END + 3, y - 10, 12, 20, C_GROUND);
}

static void draw_points(void)
{
    /* lamps beside the points: A and B */
    gfx_fill_circle(P1, Y1 + 16, 6, points1 ? GFX_GREEN : GFX_ORANGE);
    gfx_text(P1 - 2, Y1 + 13, "A", GFX_BLACK, GFX_BLACK, 1);
    gfx_fill_circle(P2, Y1 - 16, 6, points2 ? GFX_ORANGE : GFX_GREEN);
    gfx_text(P2 - 2, Y1 - 19, "B", GFX_BLACK, GFX_BLACK, 1);
    draw_tracks();
}

static void status(void)
{
    game_number(48, 3, score, GFX_YELLOW, GFX_BLACK);
    game_digits(144, 3, lives, 2, GFX_YELLOW, GFX_BLACK);
    LEDS = (uint8_t)score;
}

/* ---- trains ------------------------------------------------------------------------------------ */

static void erase_train(uint8_t i)
{
    if (train_x[i] < 0) return;
    gfx_fill_rect(train_x[i], train_y[i] - TH / 2, TW, TH, C_GROUND);
    /* the track below it; at the points all of them */
    if (train_x[i] < P1 + 40 && train_x[i] + TW > P1 || train_x[i] < P2 + 40 && train_x[i] + TW > P2) draw_tracks();
    else gfx_line(train_x[i], track_y(train_x[i], train_way[i]), train_x[i] + TW, track_y(train_x[i] + TW, train_way[i]), C_TRACK);
}

static void finish(uint8_t i)
{
    uint8_t s = train_way[i] == 1 ? 0 : train_way[i] == 4 ? 2 : 1;

    erase_train(i);
    train_d[i] = -1;
    train_x[i] = -1;
    if (s == train_c[i]) {
        score++;
        if (speed < 40 && !(score % 5)) speed += 2;
        if (gap > 70 && !(score % 4)) gap -= 6;
    } else {
        lives--;
        station(s, s == 0 ? Y0 : s == 1 ? Y1 : Y2);
        gfx_fill_rect(END + 3, (s == 0 ? Y0 : s == 1 ? Y1 : Y2) - 10, 12, 20, GFX_RED);
        game_wait(10);
        station(s, s == 0 ? Y0 : s == 1 ? Y1 : Y2);
    }
    status();
}

static void move_trains(void)
{
    static uint8_t i;
    static int16_t x, y;

    for (i = 0; i < TRAINS; i++) {
        if (train_d[i] < 0) continue;
        train_d[i] += speed;
        x = train_d[i] >> 4;
        /* the points decide when the train reaches them */
        if (!train_way[i] && x + TW / 2 >= P1) train_way[i] = points1 ? 2 : 1;
        if (train_way[i] == 2 && x + TW / 2 >= P2) train_way[i] = points2 ? 4 : 3;
        if (x >= END - TW) {
            finish(i);
            continue;
        }
        y = track_y(x + TW / 2, train_way[i]);
        if (x == train_x[i] && y == train_y[i]) continue;
        erase_train(i);
        train_x[i] = x;
        train_y[i] = y;
        gfx_fill_rect(x, y - TH / 2, TW, TH, colours[train_c[i]]);
    }
}

static void new_train(void)
{
    uint8_t i;

    for (i = 0; i < TRAINS; i++) {
        if (train_d[i] >= 0) continue;
        train_d[i] = 0;
        train_c[i] = game_dice(3);
        train_way[i] = 0;
        train_x[i] = -1;
        return;
    }
}

static void play(void)
{
    uint8_t i;

    score = 0;
    lives = 3;
    speed = 14;
    gap = 130;
    next_in = 1;
    points1 = points2 = 0;
    for (i = 0; i < TRAINS; i++) { train_d[i] = -1; train_x[i] = -1; }
    gfx_clear(C_GROUND);
    gfx_fill_rect(0, 0, 320, TOP, GFX_BLACK);
    gfx_text(0, 3, "SCORE", GFX_WHITE, GFX_BLACK, 1);
    gfx_text(96, 3, "LIVES", GFX_WHITE, GFX_BLACK, 1);
    gfx_text(240, 3, "BEST", GFX_WHITE, GFX_BLACK, 1);
    game_number(280, 3, best, GFX_YELLOW, GFX_BLACK);
    station(0, Y0);
    station(1, Y1);
    station(2, Y2);
    draw_points();
    status();
    while (lives && !game_quit) {
        game_frame();
        if (game_pressed & GAME_A) { points1 ^= 1; draw_points(); }
        if (game_pressed & GAME_B) { points2 ^= 1; draw_points(); }
        move_trains();
        /* a new train when the last one has gone far enough */
        if (--next_in == 0) {
            new_train();
            next_in = (uint8_t)((uint16_t)gap * 16 / speed);
        }
    }
    if (game_quit) return;
    if (score > best) best = score;
    game_number(280, 3, best, GFX_YELLOW, GFX_BLACK);
    game_centre(170, "GAME OVER", GFX_RED, C_GROUND, 3);
    game_wait(20);
    game_button();
}

int main(void)
{
    game_start();
    while (game_title("SIGNAL BOX", "Left button: points A, right button: points B", "Each train to the station of its colour"))
        play();
    game_end();
    return 0;
}
