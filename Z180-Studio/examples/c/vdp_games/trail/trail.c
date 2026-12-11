/* Z180 Studio example (aZ80 VDP): Light Trail, a game with two buttons on the aZ80 VDP.
   Your light runs on and leaves a wall behind it. Do not hit a wall; make the other one hit it.
   One player: the left button turns left, the right one turns right, against the computer.
   Two players: one button each, a press turns to the right. Started from SCM with  g 8000

   Left = left mouse button, a or Left key, joystick left;  right = right mouse button, d or Right key,
   joystick right;  both = Space or Up key. A key counts for a moment (the VDP sends no key release):
   hold a mouse button to hold.
   Memory: the field is at C000h-D293h, outside the program. */
#include "scm.h"
#include "vgfx.h"
static unsigned char work = 2;        /* aZ80: ms for the program itself, more in a picture with a step */
#define GAME_WORK work
#include "vgame.h"

#define C_FIELD  GFX_RGB(6, 8, 16)
#define C_EDGE   GFX_RGB(60, 70, 110)
#define C_LEFT   GFX_RGB(255, 170, 40)
#define C_RIGHT  GFX_RGB(60, 190, 255)

#ifdef __AZ80__
#define CPU      "Z80"
#else
#define CPU      "Z180"
#endif

#define CELL     4                    /* pixels */
#define COLUMNS  80
#define LINES    56
#define TOP      14                   /* below the text line */
#define WIDTH    82                   /* with the edge */
#define CELLS    (WIDTH * (LINES + 2))

__at(0xC000) uint8_t cells[CELLS];    /* 0 = free */

/* directions: up, right, down, left */
static const int8_t step[4] = { -WIDTH, 1, WIDTH, -1 };
static const int8_t step_x[4] = { 0, 1, 0, -1 };
static const int8_t step_y[4] = { -1, 0, 1, 0 };

typedef struct {
    uint8_t *at;                      /* place in cells */
    uint8_t x, y;                     /* 0 .. COLUMNS - 1, 0 .. LINES - 1 */
    uint8_t dir, turn, turn2;         /* turn: 0 none, 1 right, 3 left; turn2 is the one after it */
    uint8_t crashed;
} light_t;

static light_t light[2];
static uint8_t two_players, rate, phase;
static uint8_t wins[2], lives, sight;
static uint16_t score, best;

/* ---- field -------------------------------------------------------------------------------- */

static void mark(uint8_t i)
{
    light_t *l = &light[i];

    int16_t x = (int16_t)l->x * CELL, y = TOP + (int16_t)l->y * CELL;
    uint8_t w = CELL - 1, h = CELL - 1;

    /* 3 pixels wide, joined to the cell before: parallel trails stay apart */
    *l->at = i + 1;
    if (l->dir & 1) w++; else h++;
    if (l->dir == 1) x--;
    if (l->dir == 2) y--;
    gfx_fill_rect(x, y, w, h, i ? C_RIGHT : C_LEFT);
}

static void place(uint8_t i, uint8_t x, uint8_t y, uint8_t dir)
{
    light_t *l = &light[i];

    l->x = x;
    l->y = y;
    l->at = cells + (uint16_t)(y + 1) * WIDTH + x + 1;
    l->dir = dir;
    l->turn = l->turn2 = 0;
    l->crashed = 0;
    mark(i);
}

static void clear_field(void)
{
    uint16_t i;
    uint8_t *c = cells;

    for (i = 0; i < CELLS; i++) *c++ = 0;
    for (i = 0; i < WIDTH; i++) {
        cells[i] = 3;
        cells[CELLS - 1 - i] = 3;
    }
    for (i = 0; i < CELLS; i += WIDTH) {
        cells[i] = 3;
        cells[i + WIDTH - 1] = 3;
    }
    gfx_fill_rect(0, TOP, 320, LINES * CELL, C_FIELD);
    gfx_rect(0, TOP, 320, LINES * CELL, C_EDGE);
    gfx_fill_rect(0, TOP + LINES * CELL, 320, 240 - TOP - LINES * CELL, GFX_BLACK);
}

static void status(void)
{
    if (two_players) {
        game_number(30, 3, wins[0], C_LEFT, GFX_BLACK);
        game_number(272, 3, wins[1], C_RIGHT, GFX_BLACK);
    } else {
        game_number(48, 3, score, GFX_YELLOW, GFX_BLACK);
        game_number(142, 3, lives, GFX_YELLOW, GFX_BLACK);
        game_number(280, 3, best, GFX_YELLOW, GFX_BLACK);
        LEDS = (uint8_t)score;
    }
}

/* ---- lights ------------------------------------------------------------------------------------ */

/* Free cells ahead in a direction, at most sight. */
static uint8_t room(const uint8_t *at, uint8_t dir)
{
    static uint8_t n;
    static int8_t d;

    d = step[dir & 3];
    for (n = 0; n < sight; n++) {
        at += d;
        if (*at) break;
    }
    return n;
}

/* The computer turns before a wall, to the side with more room, and sometimes just so. */
static void think(light_t *l)
{
    uint8_t ahead, r, s;

    ahead = room(l->at, l->dir);
    if (ahead > 2 && (ahead > 5 || game_dice(3)) && game_dice(40)) return;
    r = room(l->at, l->dir + 1);
    s = room(l->at, l->dir + 3);
    if (ahead >= r && ahead >= s) return;
    if (r == s) l->turn = game_dice(2) ? 1 : 3;
    else l->turn = r > s ? 1 : 3;
}

static void move(uint8_t i)
{
    light_t *l = &light[i];

    l->dir = (l->dir + l->turn) & 3;
    l->turn = l->turn2;
    l->turn2 = 0;
    l->at += step[l->dir];
    l->x += step_x[l->dir];
    l->y += step_y[l->dir];
    if (*l->at) l->crashed = 1;
}

static void press(uint8_t i, uint8_t turn)
{
    light_t *l = &light[i];

    if (!l->turn) l->turn = turn;
    else l->turn2 = turn;             /* two quick presses: one after the other */
}

static void explode(uint8_t i)
{
    light_t *l = &light[i];
    int16_t x, y = TOP + (int16_t)l->y * CELL;
    uint8_t r;

    if (l->x > 200) x = 0;            /* left of the field */
    else x = (int16_t)l->x * CELL + 2;
    if (l->y > 200) y = TOP;
    if (x > 305) x = 305;
    if (x < 14) x = 14;
    if (y < TOP + 14) y = TOP + 14;
    if (y > 222) y = 222;
    for (r = 4; r < 16; r += 4) {
        gfx_fill_circle(x, y, r, r & 4 ? GFX_WHITE : GFX_RED);
        game_wait(2);
    }
}

/* One round; light[].crashed tells who hit a wall. */
static void round_of(void)
{
    uint8_t i;

    clear_field();
    place(0, 14, 20 + game_dice(16), 1);
    place(1, COLUMNS - 15, 20 + game_dice(16), 3);
    phase = 0;
    for (i = 3; i; i--) {
        game_number(142, 100, i, GFX_WHITE, C_FIELD);
        game_wait(12);
        if (game_quit) return;
    }
    gfx_fill_rect(142, 100, 30, 8, C_FIELD);
    while (!light[0].crashed && !light[1].crashed) {
        game_frame();
        if (game_quit) return;
        if (two_players) {
            if (game_pressed & GAME_A) press(0, 1);
            if (game_pressed & GAME_B) press(1, 1);
        } else {
            if (game_pressed == GAME_A) press(0, 3);
            else if (game_pressed == GAME_B) press(0, 1);
        }
        phase += rate;                /* rate/16 steps per picture */
        work = 2;
        if (phase < 16) continue;
        phase -= 16;
        work = two_players ? 5 : 11;
        if (!two_players) think(&light[1]);
        move(0);
        move(1);
        if (light[0].at == light[1].at) light[0].crashed = light[1].crashed = 1;
        for (i = 0; i < 2; i++) if (!light[i].crashed) mark(i);
    }
    work = 2;
    for (i = 0; i < 2; i++) if (light[i].crashed) explode(i);
}

static void play(void)
{
    const char *text;
    uint16_t colour;

    score = 0;
    wins[0] = wins[1] = 0;
    lives = 3;
    rate = 10;
    sight = 5;
    gfx_fill_rect(0, 0, 320, TOP, GFX_BLACK);
    if (two_players) {
        gfx_text(4, 3, "LEFT", C_LEFT, GFX_BLACK, 1);
        gfx_text(232, 3, "RIGHT", C_RIGHT, GFX_BLACK, 1);
    } else {
        gfx_text(0, 3, "SCORE", GFX_WHITE, GFX_BLACK, 1);
        gfx_text(106, 3, "LIVES", GFX_WHITE, GFX_BLACK, 1);
        gfx_text(240, 3, "BEST", GFX_WHITE, GFX_BLACK, 1);
    }
    status();
    for (;;) {
        round_of();
        if (game_quit) return;
        text = "DRAW";
        colour = GFX_WHITE;
        if (!light[0].crashed) {
            text = two_players ? "LEFT WINS" : "YOU WIN";
            colour = C_LEFT;
            wins[0]++;
            score++;
            if (!two_players) {       /* faster, and the computer sees more */
                if (rate < 15) rate++;
                if (sight < 30) sight += 3;
            }
        } else if (!light[1].crashed) {
            text = two_players ? "RIGHT WINS" : CPU " WINS";
            colour = C_RIGHT;
            wins[1]++;
            lives--;
        }
        if (score > best && !two_players) best = score;
        status();
        game_centre(100, text, colour, C_FIELD, 3);
        game_wait(40);
        if (two_players ? wins[0] == 5 || wins[1] == 5 : !lives) break;
    }
    game_centre(140, "GAME OVER", GFX_WHITE, C_FIELD, 2);
    game_wait(15);
    game_button();
}

int main(void)
{
    game_start();
    while (game_title("LIGHT TRAIL", "Left button: one player, left and right turn", "Right button: two players, one button each")) {
        two_players = game_pressed == GAME_B;
        play();
    }
    game_end();
    return 0;
}
