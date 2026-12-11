/* Z180 Studio example (aZ80 VDP): Lane Change, a game with two buttons on the aZ80 VDP.
   Your car drives up the road with three lanes; the left and right buttons change the lane. Do not
   touch the other cars. Started from SCM with  g 8000

   Left = left mouse button, a or Left key, joystick left;  right = right mouse button, d or Right key,
   joystick right;  both = Space or Up key. A key counts for a moment (the VDP sends no key release):
   hold a mouse button to hold. */
#include "scm.h"
#include "vgfx.h"
#define GAME_WORK 6
#include "vgame.h"

#define C_GRASS  GFX_RGB(40, 110, 50)
#define C_ROAD   GFX_RGB(60, 60, 66)
#define C_LINE   GFX_RGB(220, 220, 220)
#define C_CAR    GFX_RGB(250, 200, 40)
#define C_GLASS  GFX_RGB(120, 190, 230)

#define TOP      14                   /* below the text line */
#define ROAD_X   100
#define LANE_W   40
#define CW       24                   /* a car */
#define CH       36
#define PY       190                  /* your car */
#define CARS     5
#ifdef __AZ80__
#define MARKS    0                    /* half the line speed: no marks */
#else
#define MARKS    4                    /* moving marks at the side of the road */
#endif

static const uint16_t colours[4] = { GFX_RGB(220, 60, 60), GFX_RGB(80, 140, 240), GFX_RGB(240, 240, 240), GFX_RGB(160, 90, 200) };

static int16_t car_y[CARS];           /* in 1/16 pixel, < -1000 = free */
static uint8_t car_lane[CARS], car_c[CARS];
static int16_t mark_y[MARKS + 1];
static uint8_t lane, px, target_x;    /* your car: lane and x */
static uint8_t speed, crashed, spawn;
static uint16_t score, best, passed;

#define lane_x(l) (ROAD_X + (l) * LANE_W + (LANE_W - CW) / 2)

static void car(int16_t x, int16_t y, uint16_t c)
{
    int16_t top = y < TOP ? TOP : y;

    if (y + CH <= TOP) return;
    gfx_fill_rect(x, top, CW, y + CH - top, c);
    if (y + 6 >= TOP) gfx_fill_rect(x + 4, y + 6, CW - 8, 8, C_GLASS);
}

static void status(void)
{
    game_number(48, 3, score, GFX_YELLOW, GFX_BLACK);
    LEDS = (uint8_t)score;
}

static void draw_road(void)
{
    uint8_t i;

    gfx_fill_rect(0, TOP, ROAD_X, 240 - TOP, C_GRASS);
    gfx_fill_rect(ROAD_X + 3 * LANE_W, TOP, 320 - ROAD_X - 3 * LANE_W, 240 - TOP, C_GRASS);
    gfx_fill_rect(ROAD_X, TOP, 3 * LANE_W, 240 - TOP, C_ROAD);
    for (i = 1; i < 3; i++) gfx_fill_rect(ROAD_X + i * LANE_W - 1, TOP, 2, 240 - TOP, GFX_GREY);
    gfx_fill_rect(ROAD_X - 3, TOP, 3, 240 - TOP, C_LINE);
    gfx_fill_rect(ROAD_X + 3 * LANE_W, TOP, 3, 240 - TOP, C_LINE);
}

/* the marks on the grass show the speed */
static void move_marks(void)
{
#if MARKS
    static uint8_t i;
    static int16_t y, old;

    for (i = 0; i < MARKS; i++) {
        old = mark_y[i] >> 4;
        mark_y[i] += speed;
        if ((mark_y[i] >> 4) >= 240) mark_y[i] -= (240 - TOP) * 16;
        y = mark_y[i] >> 4;
        if (old >= TOP) {
            gfx_fill_rect(ROAD_X - 14, old, 6, 10, C_GRASS);
            gfx_fill_rect(ROAD_X + 3 * LANE_W + 8, old, 6, 10, C_GRASS);
        }
        if (y >= TOP && y + 10 <= 240) {
            gfx_fill_rect(ROAD_X - 14, y, 6, 10, GFX_WHITE);
            gfx_fill_rect(ROAD_X + 3 * LANE_W + 8, y, 6, 10, GFX_WHITE);
        }
    }
#endif
}

static void new_car(void)
{
    uint8_t i, j, l, free_lanes;

    for (i = 0; i < CARS; i++) if (car_y[i] < -1000) break;
    if (i == CARS) return;
    /* never all three lanes closed near the top */
    free_lanes = 7;
    for (j = 0; j < CARS; j++)
        if (car_y[j] > -1000 && (car_y[j] >> 4) < TOP + CH + 30) free_lanes &= ~(1 << car_lane[j]);
    l = game_dice(3);
    if (!(free_lanes & (1 << l))) return;
    free_lanes &= ~(1 << l);
    if (!free_lanes) return;
    car_lane[i] = l;
    car_c[i] = game_dice(4);
    car_y[i] = (TOP - CH) * 16;
}

static void move_cars(void)
{
    static uint8_t i;
    static int16_t old, y, x;

    for (i = 0; i < CARS; i++) {
        if (car_y[i] < -1000) continue;
        old = car_y[i] >> 4;
        car_y[i] += speed;            /* the other cars are slower: they come towards you */
        y = car_y[i] >> 4;
        x = lane_x(car_lane[i]);
        if (y >= 240) {
            if (old < 240) gfx_fill_rect(x, old, CW, 240 - old, C_ROAD);
            car_y[i] = -2000;
            score++;
            passed++;
            if (!(passed % 6) && speed < 72) speed += 4;
            status();
            continue;
        }
        if (y != old) {
            /* only what changes: the road above it, a strip of the car below, the window */
            if (old + CH > TOP) gfx_fill_rect(x, old < TOP ? TOP : old, CW, y - (old < TOP ? TOP : old), C_ROAD);
            if (old + CH <= TOP || y < TOP + 2) car(x, y, colours[car_c[i]]);
            else {
                gfx_fill_rect(x, old + CH, CW, y - old, colours[car_c[i]]);
                gfx_fill_rect(x + 4, old + 6, CW - 8, y - old, colours[car_c[i]]);
                gfx_fill_rect(x + 4, old + 14, CW - 8, y - old, C_GLASS);
            }
        }
        if (car_lane[i] == lane && y + CH > PY + 2 && y < PY + CH - 2) crashed = 1;
        else if (px != target_x && y + CH > PY + 2 && y < PY + CH - 2 && px + CW > x + 2 && px < x + CW - 2) crashed = 1;
    }
}

static void play(void)
{
    uint8_t i, old;

    score = 0;
    passed = 0;
    speed = 40;
    crashed = 0;
    lane = 1;
    px = (uint8_t)lane_x(1);
    target_x = px;
    for (i = 0; i < CARS; i++) car_y[i] = -2000;
#if MARKS
    for (i = 0; i < MARKS; i++) mark_y[i] = (TOP + i * 56) * 16;
#endif
    gfx_fill_rect(0, 0, 320, TOP, GFX_BLACK);
    gfx_text(0, 3, "SCORE", GFX_WHITE, GFX_BLACK, 1);
    gfx_text(240, 3, "BEST", GFX_WHITE, GFX_BLACK, 1);
    game_number(280, 3, best, GFX_YELLOW, GFX_BLACK);
    draw_road();
    status();
    spawn = 1;
    car(px, PY, C_CAR);
    while (!crashed && !game_quit) {
        game_frame();
        if (game_pressed == GAME_A && lane > 0) lane--;
        if (game_pressed == GAME_B && lane < 2) lane++;
        target_x = (uint8_t)lane_x(lane);
        if (px != target_x) {         /* slides over in 4 pictures */
            old = px;
            px = px < target_x ? (px + 10 > target_x ? target_x : px + 10) : (px - 10 < target_x ? target_x : px - 10);
            gfx_fill_rect(old, PY, CW, CH, C_ROAD);
            if (old < ROAD_X + LANE_W && old + CW > ROAD_X + LANE_W) gfx_fill_rect(ROAD_X + LANE_W - 1, PY, 2, CH, GFX_GREY);
            if (old < ROAD_X + 2 * LANE_W && old + CW > ROAD_X + 2 * LANE_W) gfx_fill_rect(ROAD_X + 2 * LANE_W - 1, PY, 2, CH, GFX_GREY);
            car(px, PY, C_CAR);
        }
        move_marks();
        move_cars();
        if (--spawn == 0) {
            new_car();
            /* fewer cars at first, more with every car passed */
            spawn = 20 + game_dice(24) - (passed > 56 ? 14 : (uint8_t)(passed / 4));
        }
    }
    if (game_quit) return;
    for (i = 6; i < 22; i += 5) {
        gfx_fill_circle(px + CW / 2, PY + CH / 2, i, i & 1 ? GFX_RED : GFX_ORANGE);
        game_wait(2);
    }
    if (score > best) best = score;
    game_number(280, 3, best, GFX_YELLOW, GFX_BLACK);
    game_centre(90, "CRASH", GFX_WHITE, C_ROAD, 3);
    game_wait(20);
    game_button();
}

int main(void)
{
    game_start();
    while (game_title("LANE CHANGE", "Left and right button change the lane", "Do not touch the other cars"))
        play();
    game_end();
    return 0;
}
