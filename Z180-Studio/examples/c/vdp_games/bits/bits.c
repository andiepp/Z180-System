/* Z180 Studio example (aZ80 VDP): Bit Catcher, a game with two buttons on the aZ80 VDP.
   Bits fall from above, the highest bit of a byte first. Catch each one between the two lines: the left
   button catches a 0, the right one a 1. Eight bits are a letter (ASCII), the letters make a word. The
   LEDs show the byte. Started from SCM with  g 8000

   Left = left mouse button, a or Left key, joystick left;  right = right mouse button, d or Right key,
   joystick right;  both = Space or Up key. A key counts for a moment (the VDP sends no key release):
   hold a mouse button to hold. */
#include "scm.h"
#include "vgfx.h"
#define GAME_WORK 6
#include "vgame.h"

#define C_BACK   GFX_RGB(8, 16, 24)
#define C_LANE   GFX_RGB(14, 28, 40)
#define C_LINE   GFX_RGB(60, 120, 80)
#define C_BOX    GFX_RGB(60, 70, 90)
#define C_ZERO   GFX_RGB(80, 200, 255)
#define C_ONE    GFX_RGB(255, 170, 60)

#define TOP      14                   /* below the text line */
#define ZONE     160                  /* the catching zone */
#define ZONE_END 196
#define BOXES    201                  /* the byte caught so far */
#define WORD_Y   222
#define MAXBITS  4                    /* falling at the same time */
#define GAP      56                   /* pixels between two bits */
#define BW       12                   /* a digit of size 2 */
#define BH       16

static const char * const words[] = {
    "BIT", "Z80", "CPU", "RAM", "ROM", "Z180", "BYTE", "PORT", "HELLO", "STACK", "CLOCK", "RETRO",
    "OPCODE", "MEMORY", "ADDRESS", "MONITOR", "REGISTER", "ASSEMBLER",
};
#define WORDS 18

static uint8_t bit_no[MAXBITS];       /* falling bits, the lowest first: 7 .. 0 */
static int16_t bit_y[MAXBITS];        /* in 1/16 pixel */
static uint8_t falling;
static int8_t next_bit;               /* to come, -1 = all of this letter are on their way */
static uint8_t letter, caught;        /* the byte and what has been caught of it */
static const char *word;
static uint8_t letters, words_done, lives, speed;
static uint16_t score, best;

#define bit_x(n) (28 + (7 - (n)) * 34)

static uint16_t tint(uint8_t value)
{
    if (words_done > 3) return GFX_WHITE;      /* harder: both in the same colour */
    return value ? C_ONE : C_ZERO;
}

static void digit(int16_t x, int16_t y, uint8_t value, uint16_t fg, uint16_t bg)
{
    gfx_text(x, y, value ? "1" : "0", fg, bg, 2);
}

static uint8_t value_of(uint8_t n)
{
    return (letter >> n) & 1;
}

/* ---- picture ------------------------------------------------------------------------------ */

static void status(void)
{
    game_number(48, 3, score, GFX_YELLOW, GFX_BLACK);
    game_digits(144, 3, words_done, 2, GFX_YELLOW, GFX_BLACK);
    game_digits(216, 3, lives, 2, GFX_YELLOW, GFX_BLACK);
}

static void zone(uint16_t c)
{
    gfx_fill_rect(0, ZONE - 2, 320, 2, c);
    gfx_fill_rect(0, ZONE_END, 320, 2, c);
}

static void lanes(void)
{
    uint8_t n;

    gfx_fill_rect(0, TOP, 320, BOXES - TOP - 2, C_BACK);
    for (n = 0; n < 8; n++) gfx_fill_rect(bit_x(n) - 4, TOP, BW + 8, ZONE - TOP - 2, C_LANE);
    zone(C_LINE);
}

static void boxes(void)
{
    uint8_t n;

    gfx_fill_rect(0, BOXES - 2, 320, 20, C_BACK);
    for (n = 0; n < 8; n++) gfx_rect(bit_x(n) - 4, BOXES - 2, BW + 8, 20, C_BOX);
}

static void show_word(void)
{
    uint8_t i;
    static char one[2];

    gfx_fill_rect(0, WORD_Y - 1, 320, 240 - WORD_Y + 1, GFX_BLACK);
    for (i = 0; word[i]; i++) {
        one[0] = i < letters ? word[i] : '_';
        gfx_text(12 + i * 16, WORD_Y, one, i < letters ? GFX_GREEN : GFX_GREY, GFX_BLACK, 2);
    }
}

/* background of a digit: lane or zone */
static uint16_t behind(int16_t y)
{
    return y + BH <= ZONE - 2 ? C_LANE : C_BACK;
}

static void erase_bit(uint8_t i)
{
    int16_t y = bit_y[i] >> 4;

    gfx_fill_rect(bit_x(bit_no[i]), y, BW, BH, behind(y));
    if (y < ZONE - 2 && y + BH > ZONE - 2) gfx_fill_rect(bit_x(bit_no[i]), y, BW, ZONE - 2 - y, C_LANE);
}

/* ---- play -------------------------------------------------------------------------------------- */

static void next_letter(void)
{
    letter = word[letters];
    caught = 0;
    next_bit = 7;
    falling = 0;
    LEDS = 0;
    boxes();
}

static void next_word(void)
{
    uint8_t i;

    /* short words first */
    do i = words_done < 3 ? game_dice(5) : words_done < 7 ? 5 + game_dice(7) : 8 + game_dice(WORDS - 8);
    while (words[i] == word);         /* not the same word again */
    word = words[i];
    letters = 0;
    i = words_done > 11 ? 11 : words_done;
    speed = 24 + i * 4;
    show_word();
    next_letter();
}

static void remove_lowest(void)
{
    uint8_t i;

    falling--;
    for (i = 0; i < falling; i++) {
        bit_no[i] = bit_no[i + 1];
        bit_y[i] = bit_y[i + 1];
    }
}

/* The bit was missed or the wrong button pressed: it comes again. */
static void mistake(void)
{
    uint8_t i;

    next_bit = bit_no[0];
    for (i = 0; i < 4; i++) {
        zone(i & 1 ? C_LINE : GFX_RED);
        game_wait(4);
    }
    falling = 0;
    lanes();
    lives--;
    status();
}

static void catch_bit(void)
{
    static char text[12];
    static const char hex[] = "0123456789ABCDEF";
    uint8_t n = bit_no[0], v = value_of(n);

    erase_bit(0);
    zone(C_LINE);
    digit(bit_x(n), BOXES, v, tint(v), C_BACK);
    if (v) caught |= 1 << n;
    LEDS = caught;
    score++;
    remove_lowest();
    if (n) { status(); return; }
    /* a letter */
    letters++;
    score += 5;
    text[0] = caught;
    text[1] = ' ';
    text[2] = '=';
    text[3] = ' ';
    text[4] = hex[caught >> 4];
    text[5] = hex[caught & 15];
    text[6] = 'h';
    text[7] = 0;
    show_word();
    game_centre(80, text, GFX_WHITE, C_BACK, 3);
    if (!word[letters]) {
        words_done++;
        score += 20;
        game_centre(112, "WORD COMPLETE", GFX_GREEN, C_BACK, 2);
        game_wait(30);
    }
    status();
    game_wait(20);
    lanes();
    if (word[letters]) next_letter();
    else next_word();
}

static void play(void)
{
    uint8_t i, v;
    int16_t old, y;

    score = 0;
    words_done = 0;
    lives = 5;
    gfx_clear(C_BACK);
    gfx_fill_rect(0, 0, 320, TOP, GFX_BLACK);
    gfx_text(0, 3, "SCORE", GFX_WHITE, GFX_BLACK, 1);
    gfx_text(96, 3, "WORDS", GFX_WHITE, GFX_BLACK, 1);
    gfx_text(168, 3, "LIVES", GFX_WHITE, GFX_BLACK, 1);
    gfx_text(240, 3, "BEST", GFX_WHITE, GFX_BLACK, 1);
    game_number(280, 3, best, GFX_YELLOW, GFX_BLACK);
    lanes();
    status();
    next_word();
    while (lives) {
        game_frame();
        if (game_quit) return;
        if (next_bit >= 0 && falling < MAXBITS && (!falling || bit_y[falling - 1] > (TOP + GAP) * 16)) {
            bit_no[falling] = next_bit--;
            bit_y[falling++] = TOP * 16;
        }
        for (i = 0; i < falling; i++) {
            old = bit_y[i] >> 4;
            bit_y[i] += speed;
            y = bit_y[i] >> 4;
            v = value_of(bit_no[i]);
            if (y != old) gfx_fill_rect(bit_x(bit_no[i]), old, BW, y - old, old < ZONE - 2 ? C_LANE : C_BACK);
            digit(bit_x(bit_no[i]), y, v, tint(v), behind(y));
        }
        if (!falling) continue;
        y = bit_y[0] >> 4;
        if (y + BH > ZONE - 3) zone(C_LINE);
        if (y + BH > BOXES - 3) { mistake(); continue; }    /* missed */
        if (y + BH / 2 < ZONE) continue;                    /* not yet in the zone */
        if (game_pressed != GAME_A && game_pressed != GAME_B) continue;
        if ((game_pressed == GAME_B) == value_of(bit_no[0])) catch_bit();
        else mistake();
    }
    if (score > best) best = score;
    game_number(280, 3, best, GFX_YELLOW, GFX_BLACK);
    game_centre(70, "GAME OVER", GFX_RED, C_BACK, 3);
    game_wait(20);
    game_button();
}

int main(void)
{
    game_start();
    while (game_title("BIT CATCHER", "Left button catches a 0, right button a 1", "between the two green lines"))
        play();
    game_end();
    return 0;
}
