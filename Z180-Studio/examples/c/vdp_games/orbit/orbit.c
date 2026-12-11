/* Z180 Studio example (aZ80 VDP): Orbit Hopper, a game with one button on the aZ80 VDP.
   Your ship circles a planet; a press lets it fly off straight ahead. The next planet catches it.
   Reach the last planet on the right; collect the stars, avoid the rocks. Started from SCM with  g 8000

   Any button: a mouse button (hold it to hold), Space, a, d or an arrow key (a short press), joystick. */
#include "scm.h"
#include "vgfx.h"
#define GAME_WORK 6
#include "vgame.h"

#define C_SPACE  GFX_RGB(4, 4, 20)
#define C_RING   GFX_RGB(50, 60, 100)
#define C_SHIP   GFX_WHITE
#define C_TRAIL  GFX_RGB(255, 170, 70)
#define C_STAR   GFX_YELLOW
#define C_ROCK   GFX_RGB(110, 110, 110)

#define TOP      14                   /* below the text line */
#define PLANETS  4
#define STARS    3
#define ROCKS    3
#define ONE      16                   /* positions in 1/16 pixel */
#define TRAIL    24                   /* points of the trail that are kept */

/* sine of 0 .. 64 (a quarter of 256) times 127 */
static const uint8_t quarter[65] = {
    0, 3, 6, 9, 12, 16, 19, 22, 25, 28, 31, 34, 37, 40, 43, 46, 49, 51, 54, 57, 60, 63, 65, 68, 71, 73, 76, 78, 81, 83, 85, 88,
    90, 92, 94, 96, 98, 100, 102, 104, 106, 107, 109, 111, 112, 113, 115, 116, 117, 118, 120, 121, 122, 122, 123, 124, 125, 125,
    126, 126, 126, 127, 127, 127, 127,
};

static const uint16_t tints[6] = {
    GFX_RGB(230, 110, 60), GFX_RGB(80, 160, 240), GFX_RGB(90, 200, 110), GFX_RGB(200, 100, 220), GFX_RGB(220, 190, 90), GFX_RGB(100, 210, 210),
};

static int16_t planet_x[PLANETS];
static uint8_t planet_y[PLANETS], planet_r[PLANETS], ring[PLANETS];
static int16_t star_x[STARS], rock_x[ROCKS];
static uint8_t star_y[STARS], star_on[STARS], rock_y[ROCKS], rock_count;

static int16_t sx, sy, vx, vy;        /* ship in 1/16 pixel */
static int16_t dx, dy;                /* ship as drawn, in pixels */
static uint16_t angle;                /* 0 .. 65535 around the planet */
static int16_t turn;                  /* angle per picture, sign = direction */
static uint8_t home, orbit, flying;   /* planet, distance to its middle */
static uint8_t speed;                 /* 1/16 pixel per picture */
static uint16_t laps;                 /* pictures at this planet */
static uint8_t ships, level, lost;
static uint16_t score, best;

static int16_t behind_x[2];           /* the ship one and two pictures ago */
static uint8_t behind_y[2];
static int16_t trail_x[TRAIL];
static uint8_t trail_y[TRAIL], trail_n, trail_i, trail_c;

static int8_t sine(uint8_t a)
{
    uint8_t q = a & 63;

    switch (a >> 6) {
        case 0: return (int8_t)quarter[q];
        case 1: return (int8_t)quarter[64 - q];
        case 2: return -(int8_t)quarter[q];
    }
    return -(int8_t)quarter[64 - q];
}

#define cosine(a) sine((uint8_t)((a) + 64))

/* ---- picture ---------------------------------------------------------------------------- */

static void draw_planet(uint8_t i)
{
    gfx_circle(planet_x[i], planet_y[i], ring[i], C_RING);
    gfx_fill_circle(planet_x[i], planet_y[i], planet_r[i], tints[(i + level) % 6]);
}

static void draw_star(uint8_t i, uint16_t c)
{
    int16_t x = star_x[i], y = star_y[i];

    gfx_line(x - 3, y, x + 3, y, c);
    gfx_line(x, y - 3, x, y + 3, c);
}

static void status(void)
{
    game_number(48, 3, score, GFX_YELLOW, GFX_BLACK);
    game_digits(144, 3, level, 2, GFX_YELLOW, GFX_BLACK);
    game_digits(216, 3, ships, 2, GFX_YELLOW, GFX_BLACK);
    LEDS = (uint8_t)score;
}

static void draw_system(void)
{
    uint8_t i;

    gfx_clear(C_SPACE);
    gfx_fill_rect(0, 0, 320, TOP, GFX_BLACK);
    gfx_text(0, 3, "SCORE", GFX_WHITE, GFX_BLACK, 1);
    gfx_text(96, 3, "LEVEL", GFX_WHITE, GFX_BLACK, 1);
    gfx_text(168, 3, "SHIPS", GFX_WHITE, GFX_BLACK, 1);
    gfx_text(240, 3, "BEST", GFX_WHITE, GFX_BLACK, 1);
    game_number(280, 3, best, GFX_YELLOW, GFX_BLACK);
    for (i = 0; i < 20; i++) gfx_pixel((int16_t)game_dice(160) << 1, 20 + game_dice(215), GFX_GREY);
    for (i = 0; i < PLANETS; i++) draw_planet(i);
    i = PLANETS - 1;                  /* the goal */
    gfx_circle(planet_x[i], planet_y[i], ring[i] + 2, GFX_GREEN);
    for (i = 0; i < STARS; i++) if (star_on[i]) draw_star(i, C_STAR);
    for (i = 0; i < rock_count; i++) gfx_fill_circle(rock_x[i], rock_y[i], 5, C_ROCK);
    status();
}

static void erase_ship(void)
{
    gfx_fill_rect(dx - 3, dy - 3, 7, 7, C_SPACE);
}

static void draw_ship(void)
{
    dx = sx >> 4;
    dy = sy >> 4;
    gfx_fill_circle(dx, dy, 3, C_SHIP);
}

static void clear_trail(void)
{
    while (trail_n) {
        trail_n--;
        gfx_pixel(trail_x[trail_n], trail_y[trail_n], C_SPACE);
    }
    trail_i = 0;
}

static void add_trail(void)
{
    if (trail_n == TRAIL) gfx_pixel(trail_x[trail_i], trail_y[trail_i], C_SPACE);
    else trail_n++;
    trail_x[trail_i] = behind_x[1];
    trail_y[trail_i] = behind_y[1];
    gfx_pixel(behind_x[1], behind_y[1], C_TRAIL);
    if (++trail_i == TRAIL) trail_i = 0;
}

/* ---- the system ------------------------------------------------------------------------------ */

/* Is the place at least that far from every planet's ring? */
static uint8_t is_free(int16_t x, int16_t y)
{
    uint8_t i, r;
    int16_t ax, ay;

    for (i = 0; i < PLANETS; i++) {
        ax = x - planet_x[i];
        ay = y - planet_y[i];
        if (ax < 0) ax = -ax;
        if (ay < 0) ay = -ay;
        r = ring[i] + 14;
        if (ax < r && ay < r) return 0;
    }
    return 1;
}

/* Does a rock there leave the ways between neighbouring planets open? A ship leaves its ring on a straight
   line beside the line from planet to planet: rocks must keep 38 pixels away from that line. */
static uint8_t is_open(int16_t x, int16_t y)
{
    uint8_t i;
    int16_t w, h, d, len;

    for (i = 0; i < PLANETS - 1; i++) {
        if (x < planet_x[i] - 40 || x > planet_x[i + 1] + 40) continue;
        w = planet_x[i + 1] - planet_x[i];
        h = (int16_t)planet_y[i + 1] - planet_y[i];
        d = (x - planet_x[i]) * h / w + planet_y[i] - y;     /* vertical distance to the line */
        if (d < 0) d = -d;
        if (h < 0) h = -h;
        len = w > h ? w + (h >> 1) : h + (w >> 1);           /* a little more than its length */
        if (d * w < 38 * len) return 0;
    }
    return 1;
}

static void make_system(void)
{
    uint8_t i, tries, y;
    int16_t x;

    for (i = 0; i < PLANETS; i++) {
        planet_x[i] = 42 + i * 78 + game_dice(9) - 4;
        planet_y[i] = 62 + game_dice(130);
        planet_r[i] = level > 5 ? 7 : 8 + game_dice(6);
        ring[i] = planet_r[i] + (level > 3 ? 13 : 16);
    }
    for (i = 0; i < STARS + ROCKS; i++) {
        tries = 0;
        do {
            x = 60 + game_dice(200);
            y = 30 + game_dice(190);
        } while ((!is_free(x, y) || (i >= STARS && !is_open(x, y))) && ++tries < 60);
        if (tries == 60) y = 250;     /* no place: outside the display */
        if (i < STARS) {
            star_x[i] = x;
            star_y[i] = y;
            star_on[i] = y < 240;
        } else {
            rock_x[i - STARS] = x;
            rock_y[i - STARS] = y;
        }
    }
    rock_count = level < 3 ? 0 : level - 2;
    if (rock_count > ROCKS) rock_count = ROCKS;
    speed = 44 + level * 2;
    if (speed > 64) speed = 64;
}

/* ---- flight --------------------------------------------------------------------------------------- */

/* On the circle around the home planet at the present angle. */
static void place(void)
{
    uint8_t a = (uint8_t)(angle >> 8);

    sx = (planet_x[home] << 4) + (((int16_t)orbit * cosine(a)) >> 3);
    sy = ((int16_t)planet_y[home] << 4) + (((int16_t)orbit * sine(a)) >> 3);
}

static void set_turn(int8_t direction)
{
    /* speed / orbit, in 65536ths of a circle: 65536 / (2 pi 16) = 652 */
    turn = (int16_t)((uint16_t)(652u * speed) / orbit);
    if (direction < 0) turn = -turn;
}

/* Caught by a planet: angle and direction. */
static void catch_ship(uint8_t i)
{
    int16_t ax, ay, d, most = -32000;
    uint8_t a;

    home = i;
    ax = (sx >> 4) - planet_x[i];
    ay = (sy >> 4) - planet_y[i];
    a = 0;
    do {                              /* the angle that points to the ship */
        d = ax * cosine(a) + ay * sine(a);
        if (d > most) {
            most = d;
            angle = (uint16_t)a << 8;
        }
        a += 4;
    } while (a);
    orbit = ring[i];
    set_turn(ax * vy - ay * vx >= 0 ? 1 : -1);
    flying = 0;
    laps = 0;
}

static void launch(void)
{
    uint8_t a = (uint8_t)(angle >> 8);
    int16_t c = cosine(a), s = sine(a);

    if (turn > 0) { vx = -s; vy = c; } else { vx = s; vy = -c; }
    vx = (vx * speed) >> 7;
    vy = (vy * speed) >> 7;
    flying = 1;
    trail_c = 0;
}

static uint8_t near(int16_t x, int16_t y, uint8_t r)
{
    x -= sx >> 4;
    y -= sy >> 4;
    if (x < 0) x = -x;
    if (y < 0) y = -y;
    if (x > r || y > r) return 0;
    return x * x + y * y <= (int16_t)r * r;
}

static void fly(void)
{
    uint8_t i;

    sx += vx;
    sy += vy;
    if (sx < 4 * ONE || sx > 316 * ONE || sy < (TOP + 4) * ONE || sy > 236 * ONE) {
        lost = 1;
        return;
    }
    for (i = 0; i < rock_count; i++) if (near(rock_x[i], rock_y[i], 8)) { lost = 1; return; }
    for (i = 0; i < STARS; i++) {
        if (!star_on[i] || !near(star_x[i], star_y[i], 9)) continue;
        star_on[i] = 0;
        draw_star(i, C_SPACE);
        score += 5;
        status();
    }
    for (i = 0; i < PLANETS; i++) {
        if (i == home || !near(planet_x[i], planet_y[i], ring[i] + 1)) continue;
        /* quick hops count more, planets jumped over as well */
        score += 5 + (laps < 100 ? 10 : laps < 200 ? 5 : 0) + (i > home + 1 ? 10 * (i - home - 1) : 0);
        status();
        erase_ship();
        draw_planet(home);
        clear_trail();
        catch_ship(i);
        place();
        return;
    }
}

static void explode(void)
{
    uint8_t r;
    int16_t x = dx, y = dy;

    if (x < 20) x = 20;
    if (x > 300) x = 300;
    if (y < TOP + 22) y = TOP + 22;
    if (y > 218) y = 218;
    for (r = 4; r < 20; r += 4) {
        gfx_fill_circle(x, y, r, r & 4 ? GFX_YELLOW : GFX_RED);
        game_wait(2);
    }
    gfx_fill_circle(x, y, 16, C_SPACE);
}

/* Back to the planet the ship came from. */
static void enter(void)
{
    orbit = ring[home];
    angle = (uint16_t)game_dice(255) << 8;
    set_turn(game_dice(2) ? 1 : -1);
    flying = 0;
    lost = 0;
    laps = 0;
    place();
    dx = sx >> 4;
    dy = sy >> 4;
}

static void play(void)
{
    uint8_t i;

    score = 0;
    ships = 3;
    level = 1;
    trail_n = trail_i = 0;
    while (ships) {
        make_system();
        home = 0;
        trail_n = trail_i = 0;
        enter();
        draw_system();
        while (home != PLANETS - 1 && ships) {
            game_frame();
            if (game_quit) return;
            erase_ship();
            if (flying) {
                /* a point of the trail is drawn when the ship has left it */
                if (++trail_c > 3 && trail_c & 1) add_trail();
                if (trail_c < 6) gfx_circle(planet_x[home], planet_y[home], ring[home], C_RING);
                if (trail_c > 250) trail_c = 100;
                behind_x[1] = behind_x[0];
                behind_y[1] = behind_y[0];
                behind_x[0] = dx;
                behind_y[0] = (uint8_t)dy;
                fly();
            } else {
                gfx_circle(planet_x[home], planet_y[home], ring[home], C_RING);
                laps++;
                angle += turn;
                place();
                if (game_pressed) launch();
            }
            if (lost) {
                explode();
                clear_trail();
                ships--;
                status();
                for (i = 0; i < PLANETS; i++) draw_planet(i);
                i = PLANETS - 1;
                gfx_circle(planet_x[i], planet_y[i], ring[i] + 2, GFX_GREEN);
                for (i = 0; i < STARS; i++) if (star_on[i]) draw_star(i, C_STAR);
                for (i = 0; i < rock_count; i++) gfx_fill_circle(rock_x[i], rock_y[i], 5, C_ROCK);
                enter();
                continue;
            }
            draw_ship();
        }
        if (ships) {
            score += 20;
            if (level < 99) level++;
            status();
            game_centre(110, "SYSTEM REACHED", GFX_GREEN, C_SPACE, 2);
            game_wait(35);
        }
    }
    if (score > best) best = score;
    game_number(280, 3, best, GFX_YELLOW, GFX_BLACK);
    game_centre(95, "GAME OVER", GFX_RED, C_SPACE, 3);
    gfx_text(124, 128, "SCORE", GFX_WHITE, C_SPACE, 1);
    game_number(168, 128, score, GFX_YELLOW, C_SPACE);
    gfx_text(124, 141, "BEST", GFX_WHITE, C_SPACE, 1);
    game_number(168, 141, best, GFX_YELLOW, C_SPACE);
    game_wait(20);
    game_button();
}

int main(void)
{
    game_start();
    while (game_title("ORBIT HOPPER", "Press a button to leave the orbit", "Fly to the planet with the green ring"))
        play();
    game_end();
    return 0;
}
