/* Z180 Studio example (SC126 and aZ80): Safe Cracker, a game with one button on the 320 x 240 display.
   The pointer of the dial turns; press when it is on the green mark. Three numbers open a safe. The
   pointer turns back after each number and becomes faster. Started from SCM with  g 8000

   Any button: mouse button on the display, Space or an arrow key, joystick.

   With a dial (the encoder of the HHB handheld, the mouse wheel over Z180 Studio's display) the player turns
   the pointer and the mark is hidden: the click sounds deeper and the display's LED lights on the mark. */
#include "scm.h"
#include "gfx.h"
#define GAME_WORK 4
#define GAME_SINE
#define GAME_INPUTS (GFX_IN_BUTTONS | GFX_IN_DIAL)
#include "game.h"

#define C_BACK   GFX_RGB(20, 24, 32)
#define C_DIAL   GFX_RGB(60, 64, 76)
#define C_FACE   GFX_RGB(36, 40, 50)
#define C_MARK   GFX_RGB(40, 220, 90)
#define C_HAND   GFX_RGB(255, 210, 80)
#define C_STEEL  GFX_RGB(110, 116, 128)

#define TOP      14                   /* below the text line */
#define CX       112                  /* middle of the dial */
#define CY       128
#define FACE     88
#define HAND     66                   /* length of the pointer */
#define MARK_IN  70                   /* the mark between these radii */
#define MARK_OUT 84
#define DIGITS   3

static uint16_t angle;                /* pointer, 65536 = one turn */
static int16_t speed;                 /* per picture, sign = direction */
static uint8_t target, width;         /* mark: middle and width, 256ths of a turn */
static uint8_t opened, digit, tries, safes;
static uint8_t numbers[DIGITS];
static uint16_t score, best;
static int16_t hand_x, hand_y;        /* end of the pointer as drawn */
static uint8_t hidden;                /* dial: the player turns the pointer, the mark is not drawn */
static uint8_t led;

static int16_t at_x(uint8_t a, uint8_t r)
{
    return CX + (((int16_t)r * game_sin(a)) >> 7);
}

static int16_t at_y(uint8_t a, uint8_t r)
{
    return CY - (((int16_t)r * game_cos(a)) >> 7);
}

/* ---- picture -------------------------------------------------------------------------------- */

static void draw_mark(uint16_t c)
{
    uint8_t a = target - (width >> 1), b = target + (width >> 1);

    if (hidden) return;
    gfx_fill_triangle(at_x(a, MARK_IN), at_y(a, MARK_IN), at_x(a, MARK_OUT), at_y(a, MARK_OUT), at_x(b, MARK_OUT), at_y(b, MARK_OUT), c);
    gfx_fill_triangle(at_x(a, MARK_IN), at_y(a, MARK_IN), at_x(b, MARK_IN), at_y(b, MARK_IN), at_x(b, MARK_OUT), at_y(b, MARK_OUT), c);
}

static void draw_dial(void)
{
    uint8_t i;
    static char text[3];

    gfx_fill_circle(CX, CY, FACE + 8, C_DIAL);
    gfx_fill_circle(CX, CY, FACE, C_FACE);
    for (i = 0; i < 100; i += 5) {    /* 100 numbers on the dial */
        uint8_t a = (uint8_t)(((uint16_t)i * 256) / 100);
        gfx_line(at_x(a, i % 10 ? 84 : 80), at_y(a, i % 10 ? 84 : 80), at_x(a, FACE), at_y(a, FACE), GFX_GREY);
        if (i % 10) continue;
        text[0] = '0' + i / 10;
        text[1] = '0';
        text[2] = 0;
        gfx_text(at_x(a, 100) - 6, at_y(a, 100) - 4, text, GFX_WHITE, C_BACK, 1);
    }
}

static void draw_numbers(void)
{
    uint8_t i;
    static char text[3];

    for (i = 0; i < DIGITS; i++) {
        gfx_fill_rect(232 + i * 28, 70, 24, 20, i < digit ? GFX_RGB(30, 80, 40) : GFX_RGB(50, 50, 60));
        if (i >= digit) continue;
        text[0] = '0' + numbers[i] / 10;
        text[1] = '0' + numbers[i] % 10;
        text[2] = 0;
        gfx_text(232 + i * 28, 72, text, GFX_WHITE, GFX_RGB(30, 80, 40), 2);
    }
}

static void draw_hand(uint16_t c)
{
    gfx_line(CX, CY, hand_x, hand_y, c);
}

static void status(void)
{
    game_number(40, 3, score, GFX_YELLOW, GFX_BLACK);
    game_number(118, 3, safes + 1, GFX_YELLOW, GFX_BLACK);
    game_number(196, 3, tries, GFX_YELLOW, GFX_BLACK);
    LEDS = (uint8_t)score;
}

static void set_led(uint8_t state)
{
    if (state != led) { led = state; game_led(state); }
}

/* ---- play ------------------------------------------------------------------------------------- */

static void new_mark(void)
{
    uint8_t a = (uint8_t)(angle >> 8);

    /* not close to the pointer */
    do target = game_random() >> 8;
    while ((uint8_t)(target - a) < 40 || (uint8_t)(a - target) < 40);
    draw_mark(C_MARK);
}

static void new_safe(void)
{
    gfx_fill_rect(0, TOP, 320, 240 - TOP, C_BACK);
    draw_dial();
    gfx_rect(224, 56, 92, 46, C_STEEL);
    gfx_text(232, 60, "COMBINATION", GFX_GREY, C_BACK, 1);
    digit = 0;
    draw_numbers();
    width = safes < 8 ? 20 - safes * 2 : 6;
    speed = 260 + safes * 50;
    if (speed > 900) speed = 900;
    angle = 0;
    hand_x = at_x(0, HAND);
    hand_y = at_y(0, HAND);
    new_mark();
    gfx_fill_circle(CX, CY, 6, C_STEEL);
}

static uint8_t on_mark(void)
{
    uint8_t d = (uint8_t)(angle >> 8) - target;

    if (d > 127) d = -d;
    return d <= (width >> 1) + 1;
}

static void open_door(void)
{
    uint8_t i;

    game_centre(190, "OPEN", C_MARK, C_BACK, 3);
    set_led(GFX_LED_SLOW);
    game_sound(72, 120);
    for (i = 0; i < 12; i++) {
        if (i == 3) game_sound(79, 250);
        gfx_fill_rect(CX - FACE - 8 + i * 8, CY - FACE - 8, 8, 2 * FACE + 16, GFX_RGB(240, 200, 60));
        game_frame();
    }
    game_wait(15);
}

static void play(void)
{
    uint8_t old;

    score = 0;
    safes = 0;
    tries = 3;
    hidden = game_dialed;
    gfx_clear(C_BACK);
    gfx_fill_rect(0, 0, 320, TOP, GFX_BLACK);
    gfx_text(4, 3, "SCORE", GFX_WHITE, GFX_BLACK, 1);
    gfx_text(88, 3, "SAFE", GFX_WHITE, GFX_BLACK, 1);
    gfx_text(160, 3, "TRIES", GFX_WHITE, GFX_BLACK, 1);
    gfx_text(254, 3, "BEST", GFX_WHITE, GFX_BLACK, 1);
    game_number(284, 3, best, GFX_YELLOW, GFX_BLACK);
    new_safe();
    status();
    if (hidden) game_centre(228, "Turn the dial - listen, and watch the LED", GFX_GREY, C_BACK, 1);
    while (tries) {
        game_frame();
        if (game_quit) return;
        if (game_pressed) {
            if (on_mark()) {
                numbers[digit++] = (uint8_t)(((uint16_t)target * 100) >> 8);
                score += 1 + safes;
                game_sound(76, 120);
                draw_numbers();
                draw_mark(C_FACE);
                if (digit == DIGITS) {
                    score += 10 * (safes + 1);
                    safes++;
                    status();
                    open_door();
                    new_safe();
                    continue;
                }
                speed = -speed;       /* the next number the other way round */
                speed += speed > 0 ? 40 : -40;
                new_mark();
            } else {
                tries--;
                draw_mark(GFX_RED);
                set_led(GFX_LED_FAST);
                game_sound(40, 300);
                game_wait(8);
                draw_mark(C_MARK);
            }
            status();
        }
        old = (uint8_t)(angle >> 8);
        if (hidden) {
            /* one step of the dial = one number of the 100 on the dial */
            angle += (int16_t)game_dial * 655;
            set_led(on_mark() ? GFX_LED_ON : GFX_LED_OFF);
            if (game_dial) game_sound(on_mark() ? 84 : 96, 12);
        } else angle += speed;
        if ((uint8_t)(angle >> 8) == old) continue;
        draw_hand(C_FACE);
        hand_x = at_x((uint8_t)(angle >> 8), HAND);
        hand_y = at_y((uint8_t)(angle >> 8), HAND);
        draw_hand(C_HAND);
        gfx_fill_circle(CX, CY, 6, C_STEEL);
    }
    if (score > best) best = score;
    game_number(284, 3, best, GFX_YELLOW, GFX_BLACK);
    game_centre(200, "ALARM!", GFX_RED, C_BACK, 3);
    set_led(GFX_LED_FAST);
    game_sound(88, 600);
    game_wait(20);
    set_led(GFX_LED_OFF);
    game_button();
}

int main(void)
{
    game_start();
    while (game_title("SAFE CRACKER", "Press when the pointer is on the green mark", "Three numbers open a safe"))
        play();
    game_end();
    return 0;
}
