/* Z180 Studio example (aZ80 VDP): Chess, a game with mouse or keys on the aZ80 VDP.
   You play White against the computer, level 1 (fast) to 7 (strong); while it thinks, the LEDs count
   the positions searched. Started from SCM with  g 8000

   Click a piece with the left mouse button, then one of its marked squares, or type the move (e2e4) and
   Enter. Buttons: New, Undo, Flip, Go, L - and L +; help shows all commands. While the computer thinks,
   a key makes it play.

   The chess program of examples/c/chess for the VDP card: the same engine, the picture drawn with escape
   sequences by a small VDP layer of its own (there is no room for vgfx.c below the tables); messages and
   the typed line under the board.

   Memory: program and variables from 8000h, the aligned tables E900h-F1FFh, stack below SCM's area.
   Part 1 is the engine (also compiled with a PC compiler for its tests: CHESS_NATIVE), part 2 the
   user interface. */
#include <stdint.h>
#ifndef CHESS_NATIVE
#include "scm.h"
#define AT(address) __at(address)
#else
#define AT(address)
#endif

/* ======================================================================================
   1. Engine
   ====================================================================================== */

/* Pieces: type in bits 0..2 (bit 2 = slides), colour in bits 4 and 5. */
#define EMPTY   0
#define PAWN    1
#define KNIGHT  2
#define KING    3
#define BISHOP  4
#define ROOK    5
#define QUEEN   6
#define TYPE    7
#define SLIDER  4
#define WHITE   0x10
#define BLACK   0x20
#define COLOURS 0x30

/* Squares: 0x88 board, file + 16 * rank, a1 = 00h, h8 = 77h. */
#define SQ(file, rank) ((uint8_t)((file) | (rank) << 4))
#define OFF      0x88
#define NONE     0xFF

/* Move flags; bits 0..2 = piece after a promotion. */
#define F_PROMO   0x07
#define F_EP      0x08
#define F_CASTLE  0x10
#define F_DOUBLE  0x20
#define F_CAPTURE 0x40

#define CR_WK 1
#define CR_WQ 2
#define CR_BK 4
#define CR_BQ 8

#define MAXPLY    28
#define MAXMOVES  552                 /* move stack of the search (8 fewer than in examples/c/chess: room for the key queue) */
#define ROOM      120                 /* free entries needed before generating again */
#define INF       32000
#define MATE      30000

typedef struct { uint8_t from, to, flag, score; } move_t;

typedef struct {
    uint8_t from, to, flag;
    uint8_t cap, capsq, capidx;       /* captured piece, its square and index */
    uint8_t cr, ep, half;
    int16_t score;
} undo_t;

/* One page each. board[square] = piece; board[square | 8] = its index in the piece list (those
   squares are off the board); the upper half holds the lists: 80h.. white, 90h.. black, the king
   first, NONE = captured. */
AT(0xF000) uint8_t board[256];
#define LIST(colour, i) board[((colour) == WHITE ? 0x80 : 0x90) | (i)]

/* pst[type * 256 + square]: piece-square value of a white piece, | 80h: of a black piece. */
AT(0xE800) int8_t pst[7 * 256];       /* page 0 (E800h) is not used: pieces start at 1 */

/* By (target - source) as a byte: which pieces attack along it (bit = type, bit 7 = black pawn)
   and the step of one square, 0 = not on a line. */
AT(0xEF00) uint8_t attmask[256];
AT(0xF100) int8_t dirtab[256];

#define BIT_BPAWN 0x80

static const uint8_t typebit[8] = { 0, 1 << PAWN, 1 << KNIGHT, 1 << KING, 1 << BISHOP, 1 << ROOK, 1 << QUEEN, 0 };
static const int16_t value[8] = { 0, 100, 320, 0, 330, 500, 950, 0 };
static const uint8_t rank_of_type[8] = { 0, 1, 2, 6, 3, 4, 5, 0 };
static const uint8_t mvv[8] = { 0, 8, 16, 0, 24, 32, 40, 0 };

static const int8_t steps[] = {
    15, 17, -15, -17, 1, -1, 16, -16, 0,      /* 0: king, queen; 0..3 + end below: bishop */
    15, 17, -15, -17, 0,                      /* 9: bishop */
    31, 33, 14, 18, -31, -33, -14, -18, 0,    /* 14: knight */
};
static const uint8_t first_step[8] = { 0, 0, 14, 0, 9, 4, 0, 0 };   /* rook: 4..8 */

/* position */
static uint8_t side, xside;           /* to move, opponent */
static uint8_t castling, ep_square, halfmove;
static int16_t score;                 /* material + squares, positive = good for White */
static uint8_t ply;

/* search */
static move_t moves[MAXMOVES];
static move_t *mp;                    /* end of the move stack */
static undo_t undos[MAXPLY + 2];
static undo_t *up;
static uint8_t check_at[MAXPLY + 2];  /* side to move at this ply is in check */
static uint8_t killer_from[MAXPLY + 2], killer_to[MAXPLY + 2];
static uint8_t killer2_from[MAXPLY + 2], killer2_to[MAXPLY + 2];
static uint16_t nodes, node_limit;
static uint8_t stopped, can_stop;

static void poll(void);               /* every 256 nodes: user interface */

/* ---- tables ------------------------------------------------------------------------- */

static void init_tables(void)
{
    int16_t from, to;
    uint8_t i, n;
    int8_t d;

    for (from = 0; from < 256; from++) { attmask[from] = 0; dirtab[from] = 0; }
    for (i = 0; i < 8; i++) {
        d = steps[i];
        to = 0;
        for (n = 1; n < 8; n++) {
            to += d;
            attmask[(uint8_t)to] |= i < 4 ? 1 << BISHOP | 1 << QUEEN : 1 << ROOK | 1 << QUEEN;
            dirtab[(uint8_t)to] = d;
        }
        attmask[(uint8_t)d] |= 1 << KING;
    }
    for (i = 14; steps[i]; i++) attmask[(uint8_t)steps[i]] |= 1 << KNIGHT;
    attmask[15] |= 1 << PAWN;
    attmask[17] |= 1 << PAWN;
    attmask[(uint8_t)-15] |= BIT_BPAWN;
    attmask[(uint8_t)-17] |= BIT_BPAWN;
}

/* ---- attacks -------------------------------------------------------------------------- */

static uint8_t a_target, a_square, a_bits;
static int8_t a_dir;

/* Does the piece on a_square attack a_target? */
static uint8_t piece_attacks(void)
{
    static uint8_t p, s;

    p = board[a_square];
    a_bits = attmask[(uint8_t)(a_target - a_square)];
    if ((p & (TYPE | BLACK)) == (PAWN | BLACK)) return a_bits & BIT_BPAWN;
    if (!(a_bits & typebit[p & TYPE])) return 0;
    if (!(p & SLIDER)) return 1;
    a_dir = dirtab[(uint8_t)(a_target - a_square)];
    s = a_square;
    for (;;) {
        s += a_dir;
        if (s == a_target) return 1;
        if (board[s]) return 0;
    }
}

/* Is the square attacked by that colour? */
static uint8_t attacked(uint8_t square, uint8_t by)
{
    static uint8_t i, n;

    a_target = square;
    i = by == WHITE ? 0x80 : 0x90;
    n = 16;
    do {
        a_square = board[i++];
        if (a_square != NONE && attmask[(uint8_t)(square - a_square)] && piece_attacks()) return 1;
    } while (--n);
    return 0;
}

/* Is the line from a_target through a_square (just left) open for a slider of that colour? */
static uint8_t opened(uint8_t by)
{
    static uint8_t s, p;

    a_dir = dirtab[(uint8_t)(a_square - a_target)];
    if (!a_dir) return 0;
    s = a_target;
    do {
        s += a_dir;
        if (s & OFF) return 0;
        p = board[s];
    } while (!p);
    if (!(p & by) || !(p & SLIDER)) return 0;
    p &= TYPE;
    if (p == QUEEN) return 1;
    if (a_dir == 1 || a_dir == -1 || !(a_dir & 15)) return p == ROOK;
    return p == BISHOP;
}

/* ---- move generation -------------------------------------------------------------------- */

static uint8_t g_from, g_to, g_flag, g_type, g_piece, g_colour;
static uint8_t g_half;                /* 0 = White, 80h = Black: half of the piece-square page */
static int8_t *g_pst;
static int8_t g_here;

static void add_quiet(void)
{
    static int8_t v;

    mp->from = g_from;
    mp->to = g_to;
    mp->flag = g_flag;
    v = g_pst[g_to];
    v >>= 1;
    v -= g_here;                      /* both halved: fits a byte */
    v >>= 1;
    mp->score = (uint8_t)(64 + v);
    mp++;
}

static void add_capture(uint8_t victim)
{
    mp->from = g_from;
    mp->to = g_to;
    mp->flag = g_flag | F_CAPTURE;
    mp->score = (uint8_t)(0x80 + mvv[victim & TYPE] - rank_of_type[g_type] + 7);
    mp++;
}

static void add_promotions(uint8_t victim)
{
    static const uint8_t to_piece[4] = { QUEEN, KNIGHT, ROOK, BISHOP };
    static uint8_t i;

    for (i = 0; i < 4; i++) {
        mp->from = g_from;
        mp->to = g_to;
        mp->flag = to_piece[i] | (victim ? F_CAPTURE : 0);
        mp->score = (uint8_t)(i ? 1 : 0xC0 + mvv[victim & TYPE]);
        mp++;
    }
}

static void pawn_moves(uint8_t captures_only)
{
    static uint8_t q, i;
    static int8_t up_step;
    static uint8_t last, start;

    g_pst = pst + (PAWN << 8) + g_half;
    if (side == WHITE) { up_step = 16; last = 0x70; start = 0x10; }
    else { up_step = -16; last = 0x00; start = 0x60; }

    for (i = 0; i < 2; i++) {
        g_to = (uint8_t)(g_from + up_step + (i ? 1 : -1));
        if (g_to & OFF) continue;
        q = board[g_to];
        g_flag = 0;
        if (q & xside) {
            if ((g_to & 0x70) == last) add_promotions(q);
            else add_capture(q);
        } else if (g_to == ep_square) {
            g_flag = F_EP;
            add_capture(PAWN);
        }
    }
    g_flag = 0;
    g_to = (uint8_t)(g_from + up_step);
    if (board[g_to]) return;
    if ((g_to & 0x70) == last) { add_promotions(0); return; }
    if (captures_only) return;
    g_here = g_pst[g_from];
    g_here >>= 1;
    add_quiet();
    if ((g_from & 0x70) == start) {
        g_to += up_step;
        if (!board[g_to]) {
            g_flag = F_DOUBLE;
            add_quiet();
        }
    }
}

static void castling_moves(void)
{
    static uint8_t k;

    k = side == WHITE ? 0x04 : 0x74;
    g_from = k;
    g_flag = F_CASTLE;
    if (castling & (side == WHITE ? CR_WK : CR_BK)) {
        if (!board[k + 1] && !board[k + 2] && !attacked(k + 1, xside)) { g_to = k + 2; add_quiet(); }
    }
    if (castling & (side == WHITE ? CR_WQ : CR_BQ)) {
        if (!board[k - 1] && !board[k - 2] && !board[k - 3] && !attacked(k - 1, xside)) { g_to = k - 2; add_quiet(); }
    }
}

static uint8_t g_mode;                /* bit 0 captures only, bits 4/5 = xside */
static uint8_t g_capture_score;       /* score of a capture without the victim */
static const uint8_t capture_base[8] = { 0, 0x86, 0x85, 0x81, 0x84, 0x83, 0x82, 0 };

/* The moves of the piece (not a pawn) on g_from along g_steps: a third of the time of a search. */
#ifndef CHESS_NATIVE
static void piece_moves(void) __naked
{
    __asm
        ld      a,(_g_type)
        ld      c,a
        ld      b,0
        ld      hl,_first_step
        add     hl,bc
        ld      e,(hl)
        ld      d,b
        ld      hl,_steps
        add     hl,de
        push    hl
        ld      hl,_capture_base
        add     hl,bc
        ld      a,(hl)
        ld      (_g_capture_score),a
        ld      a,(_g_mode)
        bit     2,c
        jr      z,pm_step
        or      0x80
pm_step:
        push    af                      ; mode of this piece: bit 7 slider
        ld      a,c
        add     a,0xE8                  ; page of pst
        ld      d,a
        ld      a,(_g_from)
        ld      c,a
        ld      hl,_g_half
        or      (hl)
        ld      e,a
        ld      a,(de)
        sra     a
        ld      b,a
        ld      hl,(_mp)
        exx                             ; HL` move stack, C` from, D` pst page, B` value here
        pop     bc                      ; B mode
        pop     hl                      ; steps
        ld      d,0xF0                  ; D board page, E square
pm_dir: ld      a,(hl)
        inc     hl
        or      a
        jr      z,pm_end
        ld      c,a                     ; C step
        ld      a,(_g_from)
        ld      e,a
pm_next:
        ld      a,e
        add     a,c
        ld      e,a
        and     0x88
        jr      nz,pm_dir
        ld      a,(de)
        or      a
        jr      nz,pm_hit
        bit     0,b
        jr      nz,pm_slide
        ld      a,e
        exx
        ld      (hl),c
        inc     hl
        ld      (hl),a
        inc     hl
        ld      (hl),0
        inc     hl
        ld      e,a
        ld      a,(_g_half)
        or      e
        ld      e,a
        ld      a,(de)
        sra     a
        sub     b
        sra     a
        add     a,64
        ld      (hl),a
        inc     hl
        exx
pm_slide:
        bit     7,b
        jr      nz,pm_next
        jr      pm_dir
pm_hit: and     b                       ; a piece of the opponent?
        and     0x30
        jr      z,pm_dir
        ld      a,e
        exx
        ld      (hl),c
        inc     hl
        ld      (hl),a
        inc     hl
        ld      (hl),0x40               ; F_CAPTURE
        inc     hl
        exx
        ld      a,(de)
        and     7
        cp      3
        jr      c,pm_low
        dec     a
pm_low: rlca                            ; as mvv[]
        rlca
        rlca
        exx
        ld      e,a
        ld      a,(_g_capture_score)
        add     a,e
        ld      (hl),a
        inc     hl
        exx
        jr      pm_dir
pm_end: exx
        ld      (_mp),hl
        exx
        ret
    __endasm;
}
#else
static void piece_moves(void)
{
    static uint8_t q;
    static int8_t d;
    const int8_t *s = steps + first_step[g_type];

    g_flag = 0;
    g_pst = pst + (g_type << 8) + g_half;
    g_here = g_pst[g_from] >> 1;
    while ((d = *s++) != 0) {
        g_to = g_from;
        do {
            g_to += d;
            if (g_to & OFF) break;
            q = board[g_to];
            if (q) {
                if (q & xside) add_capture(q);
                break;
            }
            if (!(g_mode & 1)) add_quiet();
        } while (g_type & SLIDER);
    }
}
#endif

/* Appends the pseudo-legal moves (captures_only: captures and promotions) to the move stack. */
static void generate(uint8_t captures_only)
{
    static uint8_t n;
    static const uint8_t *list;

    list = board + (side == WHITE ? 0x80 : 0x90);
    g_half = side == WHITE ? 0 : 0x80;
    g_mode = captures_only ? xside | 1 : xside;
    n = 16;
    do {
        g_from = *list++;
        if (g_from == NONE) continue;
        g_type = board[g_from] & TYPE;
        if (g_type == PAWN) pawn_moves(captures_only);
        else piece_moves();
    } while (--n);
    if (!captures_only && castling && !check_at[ply]) {
        g_type = KING;
        g_pst = pst + (KING << 8) + g_half;
        g_here = g_pst[side == WHITE ? 0x04 : 0x74];
        g_here >>= 1;
        castling_moves();
    }
}

/* ---- make and take back ------------------------------------------------------------------ */

/* Puts the piece at from to the square to (an empty one); from is empty afterwards. */
static void shift(uint8_t from, uint8_t to)
{
    static uint8_t p, i;

    p = board[from];
    i = board[from | 8];
    board[from] = EMPTY;
    board[to] = p;
    board[to | 8] = i;
    LIST(p & WHITE ? WHITE : BLACK, i) = to;
}

/* Plays the move. Returns 0 if the own king is attacked afterwards (then undo_move must follow
   as well). check_at[ply] says whether the opponent, now to move, is in check. */
static uint8_t do_move(const move_t *m)
{
    static uint8_t from, to, flag, t, was_check, half, v;
    static int16_t delta;

    from = m->from;
    to = m->to;
    flag = m->flag;
    up->from = from;
    up->to = to;
    up->flag = flag;
    up->cr = castling;
    up->ep = ep_square;
    up->half = halfmove;
    up->score = score;
    half = side == WHITE ? 0 : 0x80;
    t = board[from] & TYPE;
    delta = pst[((uint16_t)t << 8) + (to | half)];
    delta -= pst[((uint16_t)t << 8) + (from | half)];
    halfmove++;

    if (flag & F_CAPTURE) {
        v = to;
        if (flag & F_EP) v = (uint8_t)(side == WHITE ? to - 16 : to + 16);
        up->capsq = v;
        up->cap = board[v];
        up->capidx = board[v | 8];
        LIST(xside, up->capidx) = NONE;
        board[v] = EMPTY;
        delta += value[up->cap & TYPE];
        delta += pst[((uint16_t)(up->cap & TYPE) << 8) + (v | (half ^ 0x80))];
        halfmove = 0;
    }

    ep_square = NONE;
    if (castling) {
        if (from == 0x04) castling &= ~(CR_WK | CR_WQ);
        else if (from == 0x74) castling &= ~(CR_BK | CR_BQ);
        if (from == 0x00 || to == 0x00) castling &= ~CR_WQ;
        if (from == 0x07 || to == 0x07) castling &= ~CR_WK;
        if (from == 0x70 || to == 0x70) castling &= ~CR_BQ;
        if (from == 0x77 || to == 0x77) castling &= ~CR_BK;
    }

    shift(from, to);
    if (t == PAWN) {
        halfmove = 0;
        if (flag & F_DOUBLE) ep_square = (uint8_t)(from + to) >> 1;
        else if (flag & F_PROMO) {
            t = flag & F_PROMO;
            board[to] = t | side;
            delta += value[t] - 100;
            delta += pst[((uint16_t)t << 8) + (to | half)];
            delta -= pst[(PAWN << 8) + (to | half)];
        }
    } else if (flag & F_CASTLE) {
        if (to & 2 && to & 4) {       /* g file */
            shift(to + 1, to - 1);
            delta += pst[(ROOK << 8) + ((to - 1) | half)];
            delta -= pst[(ROOK << 8) + ((to + 1) | half)];
        } else {                      /* c file */
            shift(to - 2, to + 1);
            delta += pst[(ROOK << 8) + ((to + 1) | half)];
            delta -= pst[(ROOK << 8) + ((to - 2) | half)];
        }
    }
    if (side == WHITE) score += delta; else score -= delta;

    was_check = check_at[ply];
    ply++;
    up++;
    v = side;
    side = xside;
    xside = v;                        /* side = opponent, xside = the one who moved */

    /* does the move leave the own king attacked? */
    v = LIST(xside, 0);
    if (t == KING || was_check || flag & F_EP) {
        if (attacked(v, side)) return 0;
    } else {
        a_target = v;
        a_square = from;
        if (dirtab[(uint8_t)(from - v)] && opened(side)) return 0;
    }

    /* does it give check? */
    v = LIST(side, 0);
    if (flag & (F_EP | F_CASTLE)) {
        check_at[ply] = attacked(v, xside);
        return 1;
    }
    a_target = v;
    a_square = to;
    if (attmask[(uint8_t)(v - to)] && piece_attacks()) { check_at[ply] = 1; return 1; }
    a_square = from;
    check_at[ply] = dirtab[(uint8_t)(from - v)] ? opened(xside) : 0;
    return 1;
}

static void undo_move(void)
{
    static uint8_t v, to;

    v = side;
    side = xside;
    xside = v;
    ply--;
    up--;
    to = up->to;
    if (up->flag & F_PROMO) board[to] = PAWN | side;
    if (up->flag & F_CASTLE) {
        if (to & 2 && to & 4) shift(to - 1, to + 1);
        else shift(to + 1, to - 2);
    }
    shift(to, up->from);
    if (up->flag & F_CAPTURE) {
        v = up->capsq;
        board[v] = up->cap;
        board[v | 8] = up->capidx;
        LIST(xside, up->capidx) = v;
    }
    castling = up->cr;
    ep_square = up->ep;
    halfmove = up->half;
    score = up->score;
}

/* ---- position ------------------------------------------------------------------------------ */

/* Empties the board and both piece lists. */
static void clear_board(void)
{
    uint8_t i = 0;

    do board[i] = i & 0x80 ? NONE : EMPTY; while (++i);
    side = WHITE;
    xside = BLACK;
    castling = 0;
    ep_square = NONE;
    halfmove = 0;
    ply = 0;
    up = undos;
    mp = moves;
}

/* Puts a piece on the board; the king takes index 0. */
static void put_piece(uint8_t square, uint8_t piece)
{
    uint8_t c = piece & WHITE ? WHITE : BLACK;
    uint8_t i = 0;

    if ((piece & TYPE) != KING) {
        i = 1;
        while (LIST(c, i) != NONE) i++;
    }
    board[square] = piece;
    board[square | 8] = i;
    LIST(c, i) = square;
}

static void start_position(void)
{
    static const uint8_t row[8] = { ROOK, KNIGHT, BISHOP, QUEEN, KING, BISHOP, KNIGHT, ROOK };
    uint8_t f;

    clear_board();
    for (f = 0; f < 8; f++) {
        put_piece(SQ(f, 0), row[f] | WHITE);
        put_piece(SQ(f, 1), PAWN | WHITE);
        put_piece(SQ(f, 6), PAWN | BLACK);
        put_piece(SQ(f, 7), row[f] | BLACK);
    }
    castling = CR_WK | CR_WQ | CR_BK | CR_BQ;
    check_at[0] = 0;
}

/* Reads a position in FEN; 0 = not valid. */
static uint8_t read_fen(const char *s)
{
    uint8_t f = 0, r = 7, p, c;

    clear_board();
    for (; *s && *s != ' '; s++) {
        if (*s == '/') { if (!r) return 0; f = 0; r--; continue; }
        if (*s >= '1' && *s <= '8') { f += *s - '0'; continue; }
        p = 0;
        c = *s & 0x20 ? BLACK : WHITE;
        switch (*s | 0x20) {
            case 'p': p = PAWN; break;
            case 'n': p = KNIGHT; break;
            case 'b': p = BISHOP; break;
            case 'r': p = ROOK; break;
            case 'q': p = QUEEN; break;
            case 'k': p = KING; break;
        }
        if (!p || f > 7) return 0;
        if (p == KING ? LIST(c, 0) != NONE : LIST(c, 15) != NONE) return 0;
        if (p == PAWN && (r == 0 || r == 7)) return 0;
        put_piece(SQ(f, r), p | c);
        f++;
    }
    if (LIST(WHITE, 0) == NONE || LIST(BLACK, 0) == NONE) return 0;
    if (*s) s++;
    if (*s == 'b') { side = BLACK; xside = WHITE; }
    if (*s) s++;
    if (*s) s++;
    for (; *s && *s != ' '; s++) {
        if (*s == 'K' && board[0x04] == (KING | WHITE) && board[0x07] == (ROOK | WHITE)) castling |= CR_WK;
        if (*s == 'Q' && board[0x04] == (KING | WHITE) && board[0x00] == (ROOK | WHITE)) castling |= CR_WQ;
        if (*s == 'k' && board[0x74] == (KING | BLACK) && board[0x77] == (ROOK | BLACK)) castling |= CR_BK;
        if (*s == 'q' && board[0x74] == (KING | BLACK) && board[0x70] == (ROOK | BLACK)) castling |= CR_BQ;
    }
    if (*s) s++;
    if (s[0] >= 'a' && s[0] <= 'h' && (s[1] == '3' || s[1] == '6')) {
        ep_square = SQ(s[0] - 'a', s[1] - '1');
        f = (uint8_t)(side == WHITE ? ep_square - 16 : ep_square + 16);
        if (board[ep_square] || board[f] != (PAWN | xside)) ep_square = NONE;
    }
    if (attacked(LIST(xside, 0), side)) return 0;      /* the side not to move is in check */
    check_at[0] = attacked(LIST(side, 0), xside);
    return 1;
}

/* Closes the gaps of captured pieces in the lists (between the moves of a game). */
static void pack_lists(void)
{
    uint8_t c, i, n, s;

    for (c = WHITE; c != 0x40; c <<= 1) {
        n = 1;
        for (i = 1; i < 16; i++) {
            s = LIST(c, i);
            if (s == NONE) continue;
            LIST(c, i) = NONE;
            LIST(c, n) = s;
            board[s | 8] = n++;
        }
    }
    ply = 0;
    up = undos;
    mp = moves;
}

/* Two 16-bit hashes of the position, for repetitions. */
static uint16_t hash_a, hash_b;

static void hash_position(void)
{
    uint8_t s = 0, p;

    hash_a = castling + side;
    hash_b = ep_square;
    do {
        p = board[s];
        hash_a = (hash_a << 5) + hash_a + p;
        hash_b = (hash_b << 3) + hash_b + (hash_b >> 11) + p;
        s++;
        if (s & 8) s += 8;
    } while (!(s & 0x80));
}

/* ---- evaluation ------------------------------------------------------------------------------- */

static const uint8_t centre[8] = { 0, 1, 2, 3, 3, 2, 1, 0 };
static const uint8_t pawn_rank_open[8] = { 0, 0, 2, 6, 14, 26, 46, 0 };
static const uint8_t pawn_rank_end[8] = { 0, 4, 8, 14, 24, 40, 60, 0 };
static const uint8_t passed_bonus[8] = { 0, 4, 8, 14, 24, 40, 56, 0 };
static const int8_t king_file[8] = { 14, 20, 8, -4, -4, 0, 22, 14 };

static uint8_t distance(uint8_t a, uint8_t b)
{
    uint8_t f = (a & 7) > (b & 7) ? (a & 7) - (b & 7) : (b & 7) - (a & 7);
    uint8_t r = (a >> 4) > (b >> 4) ? (a >> 4) - (b >> 4) : (b >> 4) - (a >> 4);

    return f > r ? f : r;
}

/* Prepares the piece-square tables for the position at the root of the search: the positional
   knowledge costs nothing in the search itself. Then counts the score of the position. */
static void set_up_evaluation(void)
{
    static uint8_t pawns[2][10];      /* pawns on file + 1 */
    static uint8_t most[2][10];       /* most backward pawn of the own side on that file (rank as seen by it), 7 = none */
    static int16_t pieces[2];         /* material without pawns and king */
    uint8_t c, i, s, r, f, t, ks, xks, endgame, cen;
    int8_t *p;
    int16_t v;

    for (c = 0; c < 2; c++) {
        pieces[c] = 0;
        for (i = 0; i < 10; i++) { pawns[c][i] = 0; most[c][i] = 7; }
        for (i = 0; i < 16; i++) {
            s = LIST(c ? BLACK : WHITE, i);
            if (s == NONE) continue;
            t = board[s] & TYPE;
            if (t != PAWN) { pieces[c] += value[t]; continue; }
            r = c ? 7 - (s >> 4) : s >> 4;
            f = (s & 7) + 1;
            pawns[c][f]++;
            if (r < most[c][f]) most[c][f] = r;
        }
    }
    endgame = pieces[0] + pieces[1] < 2900;

    for (c = 0; c < 2; c++) {
        ks = LIST(c ? BLACK : WHITE, 0);
        xks = LIST(c ? WHITE : BLACK, 0);
        for (s = 0; s < 0x80; s++) {
            if (s & OFF) continue;
            f = s & 7;
            r = c ? 7 - (s >> 4) : s >> 4;
            cen = centre[f] + centre[r];
            p = pst + (c ? 0x80 : 0) + s;

            v = endgame ? pawn_rank_end[r] : pawn_rank_open[r];
            if (!endgame) {
                if (f == 3 || f == 4) v += r == 3 ? 16 : r == 2 ? 6 : r == 1 ? -12 : 4;
                else if (f == 2 || f == 5) v += r == 3 ? 4 : 0;
                else if (f == 0 || f == 7) v -= 3;
                /* shield of the castled king */
                if (r < 3 && distance(s, ks) <= 2 && (ks & 7) != 3 && (ks & 7) != 4) v += r == 1 ? 12 : 6;
            }
            i = 8;                    /* passed: no enemy pawn in front on this file and beside it */
            if (r) {
                uint8_t x;
                for (x = f; x <= f + 2; x++)
                    if (most[!c][x] != 7 && 7 - most[!c][x] > r) i = 0;
            }
            if (i && r && r < 7) v += passed_bonus[r];
            if (pawns[c][f + 1] > 1) v -= 6;
            if (!pawns[c][f] && !pawns[c][f + 2]) v -= 6;
            p[PAWN << 8] = (int8_t)v;

            v = 5 * cen - 16;
            if (r == 0) v -= 4;
            if (f == 0 || f == 7) v -= 6;
            if (!endgame && r > 4 && cen > 3) v += 2;
            p[KNIGHT << 8] = (int8_t)v;

            v = 3 * cen - 8;
            if (r == 0) v -= 8;
            p[BISHOP << 8] = (int8_t)v;

            v = 2 * centre[f];
            if (r == 6) v += 14;
            if (!pawns[c][f + 1]) v += pawns[!c][f + 1] ? 8 : 14;
            p[ROOK << 8] = (int8_t)v;

            v = endgame ? 3 * cen : (r ? cen : 2);
            if (distance(s, xks) <= 2) v += 4;
            p[QUEEN << 8] = (int8_t)v;

            if (endgame) {
                v = 6 * cen - 18;
                if (pieces[c] >= 500 && pieces[!c] == 0) {
                    v = 40 - 8 * distance(s, xks);          /* go to the lone king ... */
                } else if (pieces[c] == 0 && pieces[!c] >= 500) {
                    v = 16 * cen - 48;                      /* ... which dislikes the edge and corners */
                }
            } else {
                v = king_file[f] - 14 * r;
                if (v < -60) v = -60;
            }
            p[KING << 8] = (int8_t)v;
        }
    }

    score = 0;
    for (i = 0x80; i < 0xA0; i++) {
        s = board[i];
        if (s == NONE) continue;
        t = board[s] & TYPE;
        if (i < 0x90) score += value[t] + pst[((uint16_t)t << 8) + s];
        else score -= value[t] + pst[((uint16_t)t << 8) + (s | 0x80)];
    }
}

/* ---- search ------------------------------------------------------------------------------------- */

/* Best move of the list [m, mp) goes to m. */
#ifndef CHESS_NATIVE
static move_t *pick_at;

static void pick(move_t *m) __naked
{
    (void)m;
    __asm
        pop     bc
        pop     de                      ; m
        push    de
        push    bc
        ld      hl,(_mp)
        or      a
        sbc     hl,de
        srl     h
        rr      l
        srl     h
        rr      l
        ld      b,l                     ; number of moves
        dec     b
        ret     z
        inc     de
        inc     de
        inc     de
        ld      h,d
        ld      l,e                     ; score of m
        ld      (_pick_at),hl
        push    hl
        ld      de,4
        ld      a,(hl)
pk_loop:
        add     hl,de
        cp      (hl)
        jr      nc,pk_low
        ld      a,(hl)
        ld      (_pick_at),hl
pk_low: djnz    pk_loop
        pop     de
        ld      hl,(_pick_at)
        or      a
        sbc     hl,de
        ret     z
        add     hl,de
        ld      b,4
pk_swap:
        ld      c,(hl)
        ld      a,(de)
        ld      (hl),a
        ld      a,c
        ld      (de),a
        dec     hl
        dec     de
        djnz    pk_swap
        ret
    __endasm;
}
#else
static void pick(move_t *m)
{
    static move_t *b, *e;
    static uint8_t best, t;

    b = m;
    best = m->score;
    e = m;
    while (++e != mp)
        if (e->score > best) { best = e->score; b = e; }
    if (b == m) return;
    t = m->from; m->from = b->from; b->from = t;
    t = m->to; m->to = b->to; b->to = t;
    t = m->flag; m->flag = b->flag; b->flag = t;
    b->score = m->score;
    m->score = best;
}
#endif

static void count_node(void)
{
    nodes++;
    if (!(uint8_t)nodes) poll();
    if (nodes >= node_limit && can_stop) stopped = 1;
}

static int16_t quiesce(int16_t alpha, int16_t beta)
{
    move_t *base, *m;
    int16_t v, stand;

    count_node();
    stand = side == WHITE ? score : -score;
    if (stand >= beta || stopped) return beta;
    if (stand > alpha) alpha = stand;
    if (ply >= MAXPLY || mp > moves + MAXMOVES - ROOM) return alpha;
    base = mp;
    generate(1);
    for (m = base; m != mp; m++) {
        pick(m);
        /* a capture that cannot reach alpha, also with 120 points more */
        if (!(m->flag & F_PROMO) && stand + value[board[m->to] & TYPE] + 120 < alpha && !(m->flag & F_EP)) continue;
        if (do_move(m)) v = -quiesce(-beta, -alpha);
        else v = -INF;
        undo_move();
        if (stopped) break;
        if (v > alpha) {
            alpha = v;
            if (v >= beta) { alpha = beta; break; }
        }
    }
    mp = base;
    return alpha;
}

static void order_killers(move_t *m)
{
    static uint8_t f1, t1, f2, t2;

    f1 = killer_from[ply];
    t1 = killer_to[ply];
    f2 = killer2_from[ply];
    t2 = killer2_to[ply];
    for (; m != mp; m++) {
        if (m->score >= 0x80) continue;
        if (m->from == f1 && m->to == t1) m->score = 0x7F;
        else if (m->from == f2 && m->to == t2) m->score = 0x7E;
    }
}

static int16_t search(int8_t depth, int16_t alpha, int16_t beta)
{
    move_t *base, *m;
    int16_t v;
    uint8_t legal, n, in_check, ep;

    in_check = check_at[ply];
    if (in_check && ply < MAXPLY - 8) depth++;
    if (depth <= 0) return quiesce(alpha, beta);
    if (halfmove >= 100) return 0;
    if (ply >= MAXPLY - 4 || mp > moves + MAXMOVES - 2 * ROOM) return quiesce(alpha, beta);
    count_node();
    if (stopped) return alpha;

    /* null move: if passing is still good enough, a move will be as well */
    if (depth >= 3 && !in_check && up[-1].flag != 0xFF && (side == WHITE ? score : -score) >= beta) {
        for (n = 1; n < 16; n++) {
            legal = LIST(side, n);
            if (legal != NONE && (board[legal] & TYPE) != PAWN) break;
        }
        if (n < 16) {                 /* not with pawns only (zugzwang) */
            ep = ep_square;
            ep_square = NONE;
            up->flag = 0xFF;
            up++;
            ply++;
            n = side; side = xside; xside = n;
            check_at[ply] = 0;
            v = -search(depth - 3, -beta, -beta + 1);
            n = side; side = xside; xside = n;
            ply--;
            up--;
            ep_square = ep;
            if (stopped) return alpha;
            if (v >= beta) return beta;
        }
    }

    base = mp;
    generate(0);
    order_killers(base);
    legal = 0;
    for (m = base; m != mp; m++) {
        pick(m);
        if (do_move(m)) {
            legal++;
            /* late quiet moves first one ply shallower */
            if (legal > 4 && depth >= 3 && m->score < 0x7E && !in_check && !check_at[ply]) {
                v = -search(depth - 2, -alpha - 1, -alpha);
                if (v > alpha) v = -search(depth - 1, -beta, -alpha);
            } else {
                v = -search(depth - 1, -beta, -alpha);
            }
        } else {
            v = -INF;
        }
        undo_move();
        if (stopped) break;
        if (v > alpha) {
            alpha = v;
            if (v >= beta) {
                alpha = beta;
                if (!(m->flag & (F_CAPTURE | F_PROMO)) && (killer_from[ply] != m->from || killer_to[ply] != m->to)) {
                    killer2_from[ply] = killer_from[ply];
                    killer2_to[ply] = killer_to[ply];
                    killer_from[ply] = m->from;
                    killer_to[ply] = m->to;
                }
                break;
            }
        }
    }
    mp = base;
    if (!legal && !stopped) return in_check ? (int16_t)(-MATE + ply) : 0;
    return alpha;
}

/* Legal moves of the position at moves[0..root_count); check_at[0] must be right. */
static uint8_t root_count;

static void root_moves(void)
{
    move_t *m, *w;

    mp = moves;
    generate(0);
    w = moves;
    for (m = moves; m != mp; m++) {
        if (do_move(m)) *w++ = *m;
        undo_move();
    }
    mp = w;
    root_count = (uint8_t)(mp - moves);
}

static move_t best_move;
static int16_t best_value;
static uint8_t search_depth;          /* last completed depth */

static uint8_t is_repeated(void);     /* position after a root move was on the board before */
static void show_thinking(void);

/* Searches at most max_depth deep and about limit positions; needs set_up_evaluation and
   root_moves before. The result is in best_move and best_value. */
static void think(uint8_t max_depth, uint16_t limit)
{
    move_t *m, *end;
    move_t t;
    int16_t alpha, v;
    uint8_t i, depth;

    nodes = 0;
    node_limit = limit;
    stopped = 0;
    can_stop = 0;
    search_depth = 0;
    best_value = 0;
    for (i = 0; i < MAXPLY + 2; i++) killer_from[i] = killer2_from[i] = NONE;
    end = mp;
    /* repetitions: marked with a score of 0 in the root list */
    for (m = moves; m != end; m++) {
        do_move(m);
        m->score = is_repeated() ? 0 : m->score ? m->score : 1;
        undo_move();
    }
    best_move = moves[0];
    for (depth = 1; depth <= max_depth; depth++) {
        alpha = -INF;
        for (i = 0; i < root_count; i++) {
            m = moves + i;
            mp = end;
            if (depth == 1) pick(m);
            do_move(m);
            if (m->score == 0) v = 0;
            else if (i) {
                v = -search(depth - 1, -alpha - 1, -alpha);
                if (v > alpha && !stopped) v = -search(depth - 1, -INF, -alpha);
            } else {
                v = -search(depth - 1, -INF, INF);
            }
            undo_move();
            if (stopped) break;
            if (v > alpha) {
                alpha = v;
                best_value = v;
                t = *m;               /* to the front, the others keep their order */
                for (; m != moves; m--) *m = m[-1];
                *m = t;
                best_move = t;
            }
        }
        if (stopped) break;
        search_depth = depth;
        can_stop = 1;
        show_thinking();
        if (root_count == 1 || alpha > MATE - 100 || alpha < -MATE + 100) break;
        if (nodes > node_limit / 2) break;
    }
    mp = end;
}

#ifndef CHESS_NATIVE
/* ======================================================================================
   2. User interface
   ====================================================================================== */

#ifdef __AZ80__
#define CPU      "Z80"
#define LEVEL    3
#else
#define CPU      "Z180"
#define LEVEL    4
#endif

#define CELL     26                   /* size of a square in pixels */
#define BOARD_X  8
#define BOARD_Y  0
#define PANEL_X  216                  /* text column 27 */
#define COLUMNS  13                   /* characters of a panel line */
#define LIST_ROWS 10
#define MSG_ROW  27                   /* two lines of messages, then the typed line */
#define MSG_COLS 27

/* colours: indices of the card's palette */
#define GFX_BLACK   0
#define GFX_GREEN   2
#define GFX_YELLOW  3
#define GFX_CYAN    6
#define GFX_WHITE   7
#define GFX_GREY    24
#define GFX_ORANGE  86
#define C_LIGHT  33
#define C_DARK   41
#define C_LAST_L 179
#define C_LAST_D 181
#define C_PICK   217
#define C_TARGET 168
#define C_PANEL  30
#define C_BUTTON 27

/* ---- the VDP: escape sequences on the console ------------------------------------------------------- */

static int16_t cur_x, cur_y;          /* the card's graphics cursor */
static uint8_t text_fg = 255, text_bg = 255;
static uint8_t fixed;                 /* firmware 1.9.10: rectangles w x h; 1.9.9: cursor + w */
static const uint16_t tens[4] = { 10000, 1000, 100, 10 };

static void v_num(uint16_t n)
{
    uint8_t i, d, started = 0;

    for (i = 0; i < 4; i++) {
        d = 0;
        while (n >= tens[i]) {
            n -= tens[i];
            d++;
        }
        if (d || started) {
            scm_put_raw((uint8_t)('0' + d));
            started = 1;
        }
    }
    scm_put_raw((uint8_t)('0' + n));
}

/* ESC [ a ; b ... end: n numbers */
static void v_seq(uint8_t n, uint16_t a, uint16_t b, uint16_t c, uint16_t d, char end)
{
    scm_put_raw(0x1B);
    scm_put_raw('[');
    v_num(a);
    if (n > 1) { scm_put_raw(';'); v_num(b); }
    if (n > 2) { scm_put_raw(';'); v_num(c); }
    if (n > 3) { scm_put_raw(';'); v_num(d); }
    scm_put_raw((uint8_t)end);
}

static void v_str(const char *s)
{
    while (*s) scm_put_raw((uint8_t)*s++);
}

static void v_move(int16_t x, int16_t y)
{
    if (x == cur_x && y == cur_y) return;
    v_seq(3, 1, x, y, 0, 'g');
    cur_x = x;
    cur_y = y;
}

static void v_box(uint8_t cmd, int16_t x, int16_t y, int16_t w, int16_t h, uint8_t c)
{
    uint16_t pw = fixed ? (uint16_t)w : (uint16_t)(w - x), ph = fixed ? (uint16_t)h : (uint16_t)(h - y);

    v_move(x, y);
    v_seq(4, cmd, pw, ph, c, 'g');
    cur_x = (int16_t)(x + pw);
    cur_y = (int16_t)(y + ph);
}

#define gfx_fill_rect(x, y, w, h, c) v_box(11, x, y, w, h, c)
#define gfx_rect(x, y, w, h, c) v_box(10, x, y, w, h, c)

static void gfx_fill_circle(int16_t x, int16_t y, uint8_t r, uint8_t c)
{
    v_move(x, y);
    v_seq(3, 21, r, c, 0, 'g');
}

static const uint8_t bit[8] = { 0x80, 0x40, 0x20, 0x10, 0x08, 0x04, 0x02, 0x01 };

/* the set pixels as runs, relative commands within a row */
static void gfx_bitmap(int16_t x, int16_t y, const uint8_t *bits, uint8_t c)
{
    uint8_t row, i, start, on;

    for (row = 0; row < 24; row++, bits += 3) {
        start = 255;
        for (i = 0; i <= 24; i++) {
            on = i < 24 && (bits[i >> 3] & bit[i & 7]);
            if (on) {
                if (start == 255) start = i;
            } else if (start != 255) {
                if (cur_y == y + row && cur_x <= x + start) {
                    if (cur_x < x + start) v_seq(3, 2, x + start - cur_x, 0, 0, 'g');
                } else v_seq(3, 1, x + start, y + row, 0, 'g');
                v_seq(4, 7, i - 1 - start, 0, c, 'g');
                cur_x = x + i - 1;
                cur_y = y + row;
                start = 255;
            }
        }
    }
}

/* text in the card's 40 columns: column and row of the 8 x 8 cell at x, y */
static void v_text(uint8_t col, uint8_t row, const char *t, uint8_t fg, uint8_t bg)
{
    v_seq(2, row + 1, col + 1, 0, 0, 'H');
    if (fg != text_fg) { v_seq(3, 38, 5, fg, 0, 'm'); text_fg = fg; }
    if (bg != text_bg) { v_seq(3, 48, 5, bg, 0, 'm'); text_bg = bg; }
    v_str(t);
}

#define gfx_text(x, y, t, fg, bg, size) v_text((uint8_t)(((x) + 4) >> 3), (uint8_t)(((y) + 4) >> 3), t, fg, bg)

static void gfx_clear(uint8_t c)
{
    v_seq(3, 49, 5, c, 0, 'm');
    v_str("\x1B[99g\x1B[0m\x1B[2J");
    text_bg = 0;
    cur_x = cur_y = 0;
}

/* ---- keyboard and mouse of the card ------------------------------------------------------------------ */

static uint8_t in_state;              /* 1 after ESC, 2 in ESC [ */
static uint16_t in_num[3];
static uint8_t in_nums;
static uint8_t asked;                 /* ESC[9n sent, answer not yet read */
static uint8_t mouse_b, mouse_click;  /* buttons; 1 = the left one went down */
static int16_t mouse_x, mouse_y;

/* One byte from the card: 0 = part of a sequence (a mouse answer is kept), otherwise the key. */
static char take(char c)
{
    if (in_state == 1) {
        in_state = 0;
        if (c == '[') {
            in_state = 2;
            in_nums = 0;
            in_num[0] = in_num[1] = in_num[2] = 0;
            return 0;
        }
        return c;
    }
    if (in_state == 2) {
        if (c >= '0' && c <= '9') {
            if (in_nums < 3) in_num[in_nums] = in_num[in_nums] * 10 + (c - '0');
            return 0;
        }
        if (c == ';') { in_nums++; return 0; }
        in_state = 0;
        if (c == 'R' && in_nums == 2) {         /* ESC[y;x;bR */
            asked = 0;
            if ((in_num[2] & 1) && !(mouse_b & 1)) {
                mouse_click = 1;
                mouse_x = (int16_t)(in_num[1] >> 1);    /* 640 -> 320 */
                mouse_y = (int16_t)in_num[0];
            }
            mouse_b = (uint8_t)in_num[2];
        }
        return 0;                              /* cursor keys and the rest */
    }
    if (c == 0x1B) { in_state = 1; return 0; }
    return c;
}


static void v_start(void)
{
    uint8_t row = 0;
    uint16_t n;
    char c;

    v_str("\x1B[=40h\x1B[?25l\x1B[1;1H\x1B[2d\x1B[6n");     /* 40 columns; firmware test as in vgfx.c */
    /* the answer ESC[row;columnR, row counted from 0: 1.9.9 counts ESC[2d from 0 (row 2), 1.9.10 from 1 */
    for (n = 0; n < 30000; n++) {
        if (!scm_kbhit()) continue;
        c = scm_getc();
        if (c == 'R') break;
        if (c == ';') row |= 0x80;                    /* the column: not counted */
        else if (c >= '0' && c <= '9' && !(row & 0x80)) row = row * 10 + (c - '0');
    }
    fixed = row == 0x81;
    v_str("\x1B[?1033h");                      /* the mouse pointer: a cross */
}

static void v_end(void)
{
    v_str("\x1B[?1030h\x1B[=80h");
}

static const uint8_t glyphs[6][72] = {   /* 24 x 24 pixels: pawn, knight, king, bishop, rook, queen */
    {
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x3C, 0x00,
        0x00, 0x7E, 0x00, 0x00, 0x7E, 0x00, 0x00, 0xFF, 0x00, 0x00, 0x7E, 0x00,
        0x00, 0x7E, 0x00, 0x00, 0x3C, 0x00, 0x00, 0x7E, 0x00, 0x00, 0x7E, 0x00,
        0x00, 0x3C, 0x00, 0x00, 0x3C, 0x00, 0x00, 0x7E, 0x00, 0x00, 0x7E, 0x00,
        0x00, 0xFF, 0x00, 0x00, 0xFF, 0x00, 0x01, 0xFF, 0x80, 0x00, 0x00, 0x00,
        0x07, 0xFF, 0xE0, 0x07, 0xFF, 0xE0, 0x07, 0xFF, 0xE0, 0x00, 0x00, 0x00,
    },
    {
        0x00, 0x00, 0x00, 0x00, 0x40, 0x00, 0x00, 0x60, 0x00, 0x00, 0xF0, 0x00,
        0x00, 0xFE, 0x00, 0x01, 0xFF, 0x00, 0x03, 0xBF, 0x80, 0x03, 0x3F, 0xC0,
        0x07, 0xFF, 0xC0, 0x0F, 0xFF, 0xE0, 0x0F, 0xFF, 0xE0, 0x1F, 0xFF, 0xE0,
        0x1F, 0xDF, 0xF0, 0x1F, 0x1F, 0xF0, 0x0C, 0x3F, 0xF0, 0x00, 0x7F, 0xF0,
        0x00, 0xFF, 0xF0, 0x00, 0xFF, 0xF0, 0x01, 0xFF, 0xF0, 0x01, 0xFF, 0xF0,
        0x00, 0x00, 0x00, 0x07, 0xFF, 0xF8, 0x07, 0xFF, 0xF8, 0x00, 0x00, 0x00,
    },
    {
        0x00, 0x18, 0x00, 0x00, 0x18, 0x00, 0x00, 0x7E, 0x00, 0x00, 0x7E, 0x00,
        0x00, 0x18, 0x00, 0x00, 0x18, 0x00, 0x07, 0x9D, 0xE0, 0x1F, 0xFF, 0xF8,
        0x1F, 0xFF, 0xF8, 0x3F, 0xFF, 0xFC, 0x3F, 0xFF, 0xFC, 0x3F, 0xFF, 0xFC,
        0x3F, 0xFF, 0xFC, 0x1F, 0xFF, 0xF8, 0x1F, 0xFF, 0xF8, 0x0F, 0xFF, 0xF0,
        0x07, 0xFF, 0xE0, 0x03, 0xFF, 0xC0, 0x03, 0xFF, 0xC0, 0x03, 0xFF, 0xC0,
        0x00, 0x00, 0x00, 0x0F, 0xFF, 0xF0, 0x0F, 0xFF, 0xF0, 0x00, 0x00, 0x00,
    },
    {
        0x00, 0x00, 0x00, 0x00, 0x3C, 0x00, 0x00, 0x3C, 0x00, 0x00, 0x3C, 0x00,
        0x00, 0x18, 0x00, 0x00, 0x3C, 0x00, 0x00, 0x7E, 0x00, 0x00, 0xFF, 0x00,
        0x01, 0xFF, 0x80, 0x01, 0xFF, 0x80, 0x01, 0xC3, 0x80, 0x01, 0xFF, 0x80,
        0x01, 0xFF, 0x80, 0x01, 0xFF, 0x80, 0x00, 0xFF, 0x00, 0x00, 0xFF, 0x00,
        0x00, 0x3C, 0x00, 0x00, 0xFF, 0x00, 0x00, 0xFF, 0x00, 0x00, 0x00, 0x00,
        0x0F, 0xFF, 0xF0, 0x0F, 0xFF, 0xF0, 0x0F, 0xFF, 0xF0, 0x00, 0x00, 0x00,
    },
    {
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x07, 0x3C, 0xE0, 0x07, 0x3C, 0xE0,
        0x07, 0x3C, 0xE0, 0x07, 0xFF, 0xE0, 0x07, 0xFF, 0xE0, 0x07, 0xFF, 0xE0,
        0x00, 0x00, 0x00, 0x03, 0xFF, 0xC0, 0x03, 0xFF, 0xC0, 0x01, 0xFF, 0x80,
        0x01, 0xFF, 0x80, 0x01, 0xFF, 0x80, 0x01, 0xFF, 0x80, 0x01, 0xFF, 0x80,
        0x01, 0xFF, 0x80, 0x03, 0xFF, 0xC0, 0x03, 0xFF, 0xC0, 0x00, 0x00, 0x00,
        0x0F, 0xFF, 0xF0, 0x0F, 0xFF, 0xF0, 0x0F, 0xFF, 0xF0, 0x00, 0x00, 0x00,
    },
    {
        0x00, 0x00, 0x00, 0x00, 0x18, 0x00, 0x03, 0xBD, 0xC0, 0x07, 0xBD, 0xE0,
        0x23, 0x99, 0xC4, 0x71, 0x00, 0x8E, 0x71, 0x18, 0x8E, 0x21, 0x18, 0x84,
        0x11, 0x99, 0x80, 0x11, 0x99, 0x88, 0x19, 0xBD, 0x98, 0x0D, 0xFF, 0x90,
        0x0F, 0xFF, 0xF0, 0x0F, 0xFF, 0xF0, 0x07, 0xFF, 0xE0, 0x07, 0xFF, 0xE0,
        0x07, 0xFF, 0xE0, 0x03, 0xFF, 0xC0, 0x03, 0xFF, 0xC0, 0x03, 0xFF, 0xC0,
        0x00, 0x00, 0x00, 0x0F, 0xFF, 0xF0, 0x0F, 0xFF, 0xF0, 0x00, 0x00, 0x00,
    },
};

/* positions searched per level; 1 looks one half-move ahead */
static const uint16_t level_nodes[8] = { 0, 60, 250, 800, 2500, 7000, 20000, 60000 };

#define MAXGAME 260                   /* half-moves */
static move_t game[MAXGAME];          /* played moves; score is not used */
static uint16_t seen_a[MAXGAME + 1], seen_b[MAXGAME + 1];
static uint16_t played;
static char start_fen[80];            /* empty: the normal start position */
static uint8_t start_side;

static uint8_t level, human, flipped, quit;
static uint8_t mark_from, mark_to;    /* last move */
static uint8_t picked;                /* square clicked first */
static uint8_t result;                /* 0 = game goes on */
static uint16_t seed;

static char keys[8];                  /* keys typed while listening: key_r up to key_w wait */
static char *key_w, *key_r;

/* About 2 ms of listening. The aZ80's serial port holds one byte: the card's answer (14 bytes) is only
   received whole while the program reads (scm_kbhit takes in the whole burst), not while it draws. */
static void tick(void)
{
    uint8_t k;
    char c;

    for (k = 0; k < 120; k++)
        while (scm_kbhit())
            if ((c = take(scm_getc())) && key_w < keys + sizeof(keys)) *key_w++ = c;
    seed++;
}

/* Waits for the answer to the last mouse question (about half a second at most). */
static void settle(void)
{
    uint8_t n;

    for (n = 0; asked && n < 250; n++) tick();
    asked = 0;
}

enum { R_NONE, R_MATE, R_STALEMATE, R_REPETITION, R_FIFTY, R_MATERIAL, R_LENGTH };
static const char * const result_text[] = { "", "Checkmate", "Stalemate", "Repetition", "50 moves", "No material", "Game too long" };

/* ---- text ------------------------------------------------------------------------------ */

static char text[24];
static uint8_t text_n;

static void t_char(char c) { if (text_n < sizeof(text) - 1) text[text_n++] = c; }
static void t_str(const char *s) { while (*s) t_char(*s++); }

static void t_num(uint16_t n)
{
    char d[5];
    uint8_t k = 0;

    do { d[k++] = '0' + n % 10; n /= 10; } while (n);
    while (k) t_char(d[--k]);
}

static void t_square(uint8_t s)
{
    t_char('a' + (s & 7));
    t_char('1' + (s >> 4));
}

static void t_move(const move_t *m)
{
    t_square(m->from);
    t_square(m->to);
    if (m->flag & F_PROMO) t_char(" pnkbrq"[m->flag & F_PROMO]);
}

/* A value as the human sees it: positive = good for White. */
static void t_value(int16_t v)
{
    if (v > MATE - 100) { t_str("mate "); t_num((MATE - v + 1) >> 1); return; }
    if (v < -MATE + 100) { t_str("mate -"); t_num((MATE + v + 1) >> 1); return; }
    if (v < 0) { t_char('-'); v = -v; } else t_char('+');
    t_num(v / 100);
    t_char('.');
    v %= 100;
    t_char('0' + v / 10);
    t_char('0' + v % 10);
}

/* Messages: two lines under the board, the newest below; a new line moves the last one up. */
static char msg[2][MSG_COLS + 1], cur[MSG_COLS + 1];
static uint8_t msg_n;

static void show_msg(void)
{
    v_text(0, MSG_ROW, msg[0], GFX_GREY, C_PANEL);
    v_text(0, MSG_ROW + 1, msg[1], GFX_WHITE, C_PANEL);
}

static void c_str(const char *s)
{
    uint8_t i;

    for (; *s; s++) {
        if (*s == '\n' || msg_n == MSG_COLS) {
            while (msg_n < MSG_COLS) cur[msg_n++] = ' ';
            for (i = 0; i < MSG_COLS; i++) {
                msg[0][i] = msg[1][i] ? msg[1][i] : ' ';
                msg[1][i] = cur[i];
            }
            msg_n = 0;
            show_msg();
            if (*s == '\n') continue;
        }
        cur[msg_n++] = *s;
    }
}

/* The collected text: to the console, or padded to a line of the panel. */
static void to_console(void)
{
    text[text_n] = 0;
    text_n = 0;
    c_str(text);
}

static uint8_t str_len(const char *t)
{
    uint8_t n = 0;

    while (t[n]) n++;
    return n;
}

static void to_panel(uint8_t y, uint8_t colour)
{
    while (text_n < COLUMNS) text[text_n++] = ' ';
    text[COLUMNS] = 0;
    text_n = 0;
    gfx_text(PANEL_X, y, text, colour, C_PANEL, 1);
}

/* ---- drawing ------------------------------------------------------------------------------ */

#define Y_TITLE  0
#define Y_WHITE  16
#define Y_BLACK  24
#define Y_LEVEL  32
#define Y_MOVES  48
#define Y_STATE  136
#define Y_STATE2 144
#define Y_DEPTH  160
#define Y_VALUE  168
#define Y_NODES  176
#define Y_BUTTON 188                  /* three rows of two buttons, 16 pixels high */

static int16_t px, py;

static void cell_position(uint8_t s)
{
    uint8_t f = s & 7, r = s >> 4;

    if (flipped) f = 7 - f; else r = 7 - r;
    px = BOARD_X + f * CELL;
    py = BOARD_Y + r * CELL;
}

static void draw_cell(uint8_t s)
{
    uint8_t p = board[s];
    uint8_t dark = !((s ^ s >> 4) & 1);
    uint8_t bg;

    cell_position(s);
    if (s == picked) bg = C_PICK;
    else if (s == mark_from || s == mark_to) bg = dark ? C_LAST_D : C_LAST_L;
    else bg = dark ? C_DARK : C_LIGHT;
    gfx_fill_rect(px, py, CELL, CELL, bg);
    if (p) gfx_bitmap(px + 1, py + 1, glyphs[(p & TYPE) - 1], p & WHITE ? GFX_WHITE : GFX_BLACK);
}

static void draw_board(void)
{
    uint8_t s, i;

    for (i = 0; i < 8; i++) {
        text[1] = 0;
        s = flipped ? 7 - i : i;
        text[0] = 'a' + s;
        gfx_text(BOARD_X + i * CELL + 11, BOARD_Y + 8 * CELL + 3, text, GFX_GREY, C_PANEL, 1);
        text[0] = '8' - s;
        gfx_text(1, BOARD_Y + i * CELL + 10, text, GFX_GREY, C_PANEL, 1);
    }
    for (s = 0; s < 0x78; s++) if (!(s & OFF)) draw_cell(s);
}

static void draw_players(void)
{
    t_str("White: ");
    t_str(human & WHITE ? "you" : CPU);
    to_panel(Y_WHITE, GFX_WHITE);
    t_str("Black: ");
    t_str(human & BLACK ? "you" : CPU);
    to_panel(Y_BLACK, GFX_WHITE);
    t_str("Level: ");
    t_char('0' + level);
    to_panel(Y_LEVEL, GFX_WHITE);
}

static void draw_moves(void)
{
    uint16_t first = 0, i, last;
    uint8_t row, black_first = start_side == BLACK;

    last = (played + black_first + 1) >> 1;           /* number of lines */
    if (last > LIST_ROWS) first = last - LIST_ROWS;
    for (row = 0; row < LIST_ROWS; row++) {
        i = (first + row) << 1;
        if ((first + row) < last) {
            t_num(first + row + 1);
            t_char(' ');
            if (i >= black_first) t_move(&game[i - black_first]); else t_str("...");
            t_char(' ');
            if (i + 1 - black_first < played) t_move(&game[i + 1 - black_first]);
        }
        to_panel(Y_MOVES + row * 8, GFX_CYAN);
    }
}

static void state(const char *line1, const char *line2, uint8_t colour)
{
    t_str(line1);
    to_panel(Y_STATE, colour);
    t_str(line2);
    to_panel(Y_STATE2, colour);
}

static const char * const button_text[6] = { "New", "Undo", "Flip", "Go", "L -", "L +" };

static void draw_panel(void)
{
    uint8_t i, n;
    int16_t x, y;

    t_str(CPU " Chess");
    to_panel(Y_TITLE, GFX_YELLOW);
    draw_players();
    draw_moves();
    for (i = 0; i < 6; i++) {
        x = PANEL_X + (i & 1) * 54;
        y = Y_BUTTON + (i >> 1) * 16;
        gfx_fill_rect(x, y, 50, 15, C_BUTTON);
        n = 0;
        while (button_text[i][n]) n++;
        gfx_text(x + 25 - 4 * n, y + 4, button_text[i], GFX_WHITE, C_BUTTON, 1);
    }
}

static void draw_all(void)
{
    gfx_clear(C_PANEL);
    draw_board();
    draw_panel();
    show_msg();
}

static void show_thinking(void)
{
    t_str("depth ");
    t_num(search_depth);
    t_char(' ');
    t_move(&best_move);
    to_panel(Y_DEPTH, GFX_GREY);
    t_str("value ");
    t_value(side == WHITE ? best_value : -best_value);
    to_panel(Y_VALUE, GFX_GREY);
    t_num(nodes);
    t_str(" nodes");
    to_panel(Y_NODES, GFX_GREY);
}

/* Every 256 positions: LEDs, and any key = play the best move found (a mouse answer is no key). */
static void poll(void)
{
    LEDS = (uint8_t)(nodes >> 8);
    while (scm_kbhit()) if (take(scm_getc())) node_limit = 0;
}

/* ---- the game --------------------------------------------------------------------------------- */

static void remember(void)
{
    hash_position();
    seen_a[played] = hash_a;
    seen_b[played] = hash_b;
}

static uint8_t count_seen(void)
{
    uint16_t i;
    uint8_t n = 0;

    for (i = 0; i <= played; i++) if (seen_a[i] == hash_a && seen_b[i] == hash_b) n++;
    return n;
}

static uint8_t is_repeated(void)
{
    hash_position();
    return count_seen() != 0;
}

/* Neither side can mate: bare kings, or one bishop or knight. */
static uint8_t no_material(void)
{
    uint8_t i, s, t, n = 0;

    for (i = 0x80; i < 0xA0; i++) {
        s = board[i];
        if (s == NONE) continue;
        t = board[s] & TYPE;
        if (t == KING) continue;
        if (t != BISHOP && t != KNIGHT) return 0;
        n++;
    }
    return n < 2;
}

/* Legal moves and the end of the game. */
static void look(void)
{
    root_moves();
    result = R_NONE;
    if (!root_count) result = check_at[0] ? R_MATE : R_STALEMATE;
    else if (halfmove >= 100) result = R_FIFTY;
    else if (no_material()) result = R_MATERIAL;
    else if (played >= MAXGAME) result = R_LENGTH;
    else {
        hash_position();
        if (count_seen() >= 3) result = R_REPETITION;
    }
}

static void make_game_move(const move_t *m)
{
    move_t t;

    t = *m;
    do_move(&t);
    check_at[0] = check_at[1];
    pack_lists();
    game[played++] = t;
    remember();
}

static void set_start(void)
{
    if (!start_fen[0] || !read_fen(start_fen)) {
        start_fen[0] = 0;
        start_position();
    }
    start_side = side;
    played = 0;
    remember();
}

static void show_last(void)
{
    mark_from = mark_to = NONE;
    if (played) {
        mark_from = game[played - 1].from;
        mark_to = game[played - 1].to;
    }
}

static void new_game(void)
{
    picked = NONE;
    set_start();
    show_last();
    look();
    draw_all();
}

static void undo_game(uint8_t half_moves)
{
    uint16_t n, i;

    if (half_moves > played) half_moves = (uint8_t)played;
    if (!half_moves) return;
    n = played - half_moves;
    set_start();
    for (i = 0; i < n; i++) make_game_move(&game[i]);
    picked = NONE;
    show_last();
    look();
    draw_board();
    draw_moves();
}

static void say_move(const char *who, const move_t *m)
{
    t_str(who);
    t_str(": ");
    t_move(m);
    t_char('\n');
    to_console();
}

/* Plays a move and shows it. */
static void play(const move_t *m)
{
    uint8_t old_from = mark_from, old_to = mark_to;

    make_game_move(m);
    picked = NONE;
    show_last();
    if (old_from != NONE) {
        draw_cell(old_from);
        draw_cell(old_to);
    }
    m = &game[played - 1];
    draw_cell(m->from);
    draw_cell(m->to);
    if (m->flag & F_EP) draw_cell((m->from & 0x70) | (m->to & 7));
    if (m->flag & F_CASTLE) {
        if (m->to & 2 && m->to & 4) {
            draw_cell(m->to + 1);
            draw_cell(m->to - 1);
        } else {
            draw_cell(m->to - 2);
            draw_cell(m->to + 1);
        }
    }
    draw_moves();
    look();
}

/* ---- openings ------------------------------------------------------------------------------------ */

static const char * const book[] = {
    "e2e4e7e5g1f3b8c6f1b5a7a6b5a4g8f6e1g1f8e7",
    "e2e4e7e5g1f3b8c6f1c4f8c5c2c3g8f6d2d3d7d6",
    "e2e4e7e5g1f3b8c6f1c4g8f6d2d3f8e7e1g1e8g8",
    "e2e4e7e5g1f3b8c6d2d4e5d4f3d4g8f6d4c6b7c6",
    "e2e4c7c5g1f3d7d6d2d4c5d4f3d4g8f6b1c3a7a6",
    "e2e4c7c5g1f3b8c6d2d4c5d4f3d4g8f6b1c3d7d6",
    "e2e4e7e6d2d4d7d5b1c3g8f6c1g5f8e7e4e5f6d7",
    "e2e4e7e6d2d4d7d5e4e5c7c5c2c3b8c6g1f3d8b6",
    "e2e4c7c6d2d4d7d5b1c3d5e4c3e4c8f5e4g3f5g6",
    "d2d4d7d5c2c4e7e6b1c3g8f6c1g5f8e7e2e3e8g8",
    "d2d4d7d5c2c4c7c6g1f3g8f6b1c3d5c4a2a4c8f5",
    "d2d4d7d5c2c4d5c4g1f3g8f6e2e3e7e6f1c4c7c5",
    "d2d4g8f6c2c4g7g6b1c3f8g7e2e4d7d6g1f3e8g8",
    "d2d4g8f6c2c4e7e6b1c3f8b4e2e3e8g8f1d3d7d5",
    "d2d4g8f6g1f3e7e6c2c4b7b6g2g3c8b7f1g2f8e7",
    "c2c4e7e5b1c3g8f6g1f3b8c6g2g3d7d5c4d5f6d5",
    "g1f3d7d5g2g3g8f6f1g2e7e6e1g1f8e7d2d3e8g8",
};
#define BOOK_LINES 17

static uint8_t sq_from(const char *s) { return SQ(s[0] - 'a', s[1] - '1'); }

/* A move of the opening lines for this position; 0 = none. */
static uint8_t book_move(void)
{
    uint8_t n, tries, i;
    const char *s;
    move_t *m;

    if (start_fen[0] || played >= 10) return 0;
    n = (uint8_t)(seed % BOOK_LINES);
    for (tries = 0; tries < BOOK_LINES; tries++) {
        s = book[n];
        for (i = 0; i < played; i++) {
            if (sq_from(s) != game[i].from || sq_from(s + 2) != game[i].to) break;
            s += 4;
        }
        if (i == played) {
            for (m = moves; m != mp; m++)
                if (m->from == sq_from(s) && m->to == sq_from(s + 2)) {
                    best_move = *m;
                    return 1;
                }
        }
        if (++n == BOOK_LINES) n = 0;
    }
    return 0;
}

static void compute(void)
{
    settle();                         /* no mouse answer may arrive during the search */
    state("Thinking ...", "key: move now", GFX_YELLOW);
    set_up_evaluation();
    root_moves();                     /* again: their order comes from the tables */
    think(level == 1 ? 1 : 20, level_nodes[level]);
    LEDS = 0;
}

static void engine_turn(void)
{
    if (book_move()) {
        t_str("book");
        to_panel(Y_DEPTH, GFX_GREY);
        to_panel(Y_VALUE, GFX_GREY);
        to_panel(Y_NODES, GFX_GREY);
    } else {
        compute();
    }
    say_move(CPU, &best_move);
    play(&best_move);
}

/* ---- input ------------------------------------------------------------------------------------------ */

static char line[96];
static uint8_t line_n;
static int16_t click_x, click_y;
static const char *prompt;

/* the typed line in the last row: the prompt, the end of the line, a cursor */
static void show_line(void)
{
    char row[MSG_COLS + 1];
    uint8_t n = 0, i = 0;

    while (prompt[n]) { row[n] = prompt[n]; n++; }
    if (line_n > MSG_COLS - 1 - n) i = line_n - (MSG_COLS - 1 - n);
    while (i < line_n) row[n++] = line[i++];
    row[n++] = '_';
    while (n < MSG_COLS) row[n++] = ' ';
    row[n] = 0;
    v_text(0, MSG_ROW + 2, row, GFX_YELLOW, C_PANEL);
}

/* A line typed (1) or a click with the left mouse button (2). The card is asked for the mouse about every
   30 ms (ESC[9n) and the program listens until the answer is in; a click is the left button going down. */
static uint8_t read_input(void)
{
    char c;
    uint8_t n;

    line_n = 0;
    show_line();
    mouse_click = n = 0;
    key_w = key_r = keys;
    for (;;) {
        tick();
        if (asked) {                          /* listen until the answer is in: nothing is drawn meanwhile */
            if (++n < 250) continue;
            asked = 0;
        } else if (++n >= 15) {
            v_str("\x1B[9n");
            asked = 1;
            n = 0;
            continue;
        }
        if (mouse_click) {
            mouse_click = 0;
            click_x = mouse_x;
            click_y = mouse_y;
            return 2;
        }
        if (key_r == key_w) {                 /* the answer to the mouse question takes a while over USB: */
            key_w = key_r = keys;             /* keys typed meanwhile wait in keys */
            continue;
        }
        c = *key_r++;
        if (c == '\r') {
            line[line_n] = 0;
            c_str(prompt);
            c_str(line);
            c_str("\n");
            line_n = 0;
            show_line();
            line_n = str_len(line);
            return 1;
        }
        if (c == 8 || c == 127) {
            if (line_n) line_n--;
        } else if (c >= ' ' && line_n < sizeof(line) - 1) {
            line[line_n++] = c;
        }
        show_line();
    }
}

static uint8_t starts_with(const char *word)
{
    uint8_t i = 0;

    while (*word) if (line[i++] != *word++) return 0;
    return 1;
}

static uint16_t number(const char *s)
{
    uint16_t n = 0;

    while (*s == ' ') s++;
    while (*s >= '0' && *s <= '9') n = n * 10 + *s++ - '0';
    return n;
}

static void show_targets(void)
{
    move_t *m;
    uint8_t last = NONE;

    for (m = moves; m != mp; m++) {
        if (m->from != picked || m->to == last) continue;
        last = m->to;
        cell_position(last);
        if (board[last]) {
            gfx_rect(px, py, CELL, CELL, C_TARGET);
            gfx_rect(px + 1, py + 1, CELL - 2, CELL - 2, C_TARGET);
        } else {
            gfx_fill_circle(px + CELL / 2, py + CELL / 2, 4, C_TARGET);
        }
    }
}

static void unpick(void)
{
    move_t *m;
    uint8_t s = picked;

    if (s == NONE) return;
    picked = NONE;
    draw_cell(s);
    for (m = moves; m != mp; m++) if (m->from == s) draw_cell(m->to);
}

static void set_level(uint16_t n)
{
    if (n < 1) n = 1;
    if (n > 7) n = 7;
    level = (uint8_t)n;
    draw_players();
}

static void flip(void)
{
    flipped = !flipped;
    draw_all();
}

/* The computer plays the side to move, the human the other one. */
static void go(void)
{
    human = xside;
    unpick();
    draw_players();
}

/* Takes back so that the human is to move again. */
static void undo(void)
{
    undo_game(side == human ? 2 : 1);
    if (side != human) {              /* only one half-move was there */
        human = side;
        draw_players();
    }
}

static void fresh_game(void)
{
    start_fen[0] = 0;
    new_game();
}

/* Returns a move to play or 0. */
static move_t *click(void)
{
    uint8_t f, r, s;
    move_t *m;

    if (click_x >= PANEL_X) {
        if (click_y < Y_BUTTON) return 0;
        f = (uint8_t)((click_y - Y_BUTTON) >> 4);
        if (f > 2) f = 2;
        switch (f * 2 + (click_x >= PANEL_X + 52)) {
            case 0: fresh_game(); break;
            case 1: undo(); break;
            case 2: flip(); break;
            case 3: if (!result) go(); break;
            case 4: set_level(level - 1); break;
            case 5: set_level(level + 1); break;
        }
        return 0;
    }
    if (click_x < BOARD_X || click_y < BOARD_Y) return 0;
    f = (uint8_t)((click_x - BOARD_X) / CELL);
    r = (uint8_t)((click_y - BOARD_Y) / CELL);
    if (f > 7 || r > 7 || result) return 0;
    if (flipped) f = 7 - f; else r = 7 - r;
    s = SQ(f, r);
    if (picked != NONE) {
        f = picked;
        unpick();
        for (m = moves; m != mp; m++)         /* a pawn becomes a queen */
            if (m->from == f && m->to == s && (!(m->flag & F_PROMO) || (m->flag & F_PROMO) == QUEEN)) return m;
        if (f == s) return 0;
    }
    if (board[s] & side) {
        picked = s;
        draw_cell(s);
        show_targets();
    }
    return 0;
}

/* Help and the list of moves: in the panel instead of the moves played, until the next move. */
static const char * const help_lines[LIST_ROWS] = {
    "Click piece,", "then square,", "or type e2e4", "e7e8n o-o", "new  undo",
    "go   flip", "level n", "hint moves", "fen ... ", "perft n quit",
};

static void help(void)
{
    uint8_t i;

    for (i = 0; i < LIST_ROWS; i++) {
        t_str(help_lines[i]);
        to_panel(Y_MOVES + i * 8, GFX_GREEN);
    }
}

static uint32_t perft(uint8_t depth)
{
    move_t *base = mp, *m;
    uint32_t n = 0;

    generate(0);
    for (m = base; m != mp; m++) {
        if (do_move(m)) {
            if (depth == 1) n++;
            else n += perft(depth - 1);
        }
        undo_move();
    }
    mp = base;
    return n;
}

static void list_moves(void)
{
    move_t *m = moves;
    uint8_t row, n;

    for (row = 0; row < LIST_ROWS; row++) {          /* two moves a line, the last line: how many more */
        if (row == LIST_ROWS - 1 && mp - m > 2) {
            t_char('+');
            t_num((uint16_t)(mp - m));
            t_str(" more");
        } else for (n = 0; n < 2 && m != mp; n++, m++) {
            t_move(m);
            t_char(' ');
        }
        to_panel(Y_MOVES + row * 8, GFX_GREEN);
    }
}

static void perft_command(uint8_t depth)
{
    uint32_t n;

    if (depth < 1 || depth > 4) depth = 2;
    n = perft(depth);
    t_str("nodes ");
    if (n > 9999) {
        t_num((uint16_t)(n / 10000));
        n = n % 10000 + 10000;        /* keeps the zeros: drop the leading 1 below */
        t_num((uint16_t)n);
        text[text_n - 5] = ' ';
    } else {
        t_num((uint16_t)n);
    }
    t_char('\n');
    to_console();
}

static uint8_t is_square(const char *s)
{
    return s[0] >= 'a' && s[0] <= 'h' && s[1] >= '1' && s[1] <= '8';
}

/* Returns a move to play or 0. */
static move_t *command(void)
{
    move_t *m;
    uint8_t i, from, to;

    if (!line_n) return 0;
    for (i = 0; line[i] && line[i] != ' '; i++)       /* the first word in small letters */
        if (line[i] >= 'A' && line[i] <= 'Z') line[i] |= 0x20;
    if (starts_with("new")) fresh_game();
    else if (starts_with("undo")) undo();
    else if (starts_with("flip")) flip();
    else if (starts_with("level")) set_level(number(line + 5));
    else if (starts_with("moves")) list_moves();
    else if (starts_with("quit")) quit = 1;
    else if (starts_with("help")) help();
    else if (starts_with("perft")) perft_command((uint8_t)number(line + 5));
    else if (starts_with("fen ")) {
        for (i = 0; i < sizeof(start_fen) - 1 && line[i + 4]; i++) start_fen[i] = line[i + 4];
        start_fen[i] = 0;
        human = WHITE;
        if (read_fen(start_fen)) human = side;
        else {
            start_fen[0] = 0;
            c_str("Bad position: new game\n");
        }
        new_game();
    } else if (result) {
        c_str("Game over: new, undo, quit\n");
    } else if (starts_with("go")) {
        go();
    } else if (starts_with("hint")) {
        compute();
        say_move("hint", &best_move);
        t_str("depth ");
        t_num(search_depth);
        t_str(", ");
        t_num(nodes);
        t_str(" nodes\n");
        to_console();
    } else {
        from = LIST(side, 0);
        if (starts_with("o-o")) {
            to = line[3] == '-' ? from - 2 : from + 2;
            i = F_CASTLE;
        } else {
            if (line_n < 4 || !is_square(line) || !is_square(line + 2)) {
                c_str("? (help)\n");
                return 0;
            }
            from = sq_from(line);
            to = sq_from(line + 2);
            i = QUEEN;
            if (line[4] == 'n') i = KNIGHT;
            else if (line[4] == 'b') i = BISHOP;
            else if (line[4] == 'r') i = ROOK;
        }
        for (m = moves; m != mp; m++) {
            if (m->from != from || m->to != to) continue;
            if (i == F_CASTLE && !(m->flag & F_CASTLE)) continue;
            if (m->flag & F_PROMO && (m->flag & F_PROMO) != i) continue;
            return m;
        }
        c_str("Not a legal move\n");
    }
    return 0;
}

static void show_state(void)
{
    const char *who;

    if (result) {
        who = result != R_MATE ? "draw" : side == WHITE ? "Black wins" : "White wins";
        state(result_text[result], who, GFX_ORANGE);
        c_str(result_text[result]);
        c_str(": ");
        c_str(who);
        c_str("\n");
    } else {
        state(side == WHITE ? "White to move" : "Black to move", check_at[0] ? "Check!" : "", check_at[0] ? GFX_ORANGE : GFX_GREEN);
        if (check_at[0]) c_str("Check\n");
    }
}

static void human_turn(void)
{
    move_t *m;

    show_state();
    prompt = result ? "Chess> " : side == WHITE ? "White> " : "Black> ";
    for (;;) {
        if (read_input() == 1) {
            unpick();
            m = command();
            break;
        }
        m = click();
        if (m) {
            t_str(prompt);
            t_move(m);
            t_char('\n');
            to_console();
            break;
        }
        if (result || side != human) break;
    }
    if (m) play(m);
}

int main(void)
{
    init_tables();
    v_start();
    level = LEVEL;
    human = WHITE;
    flipped = 0;
    quit = 0;
    start_fen[0] = 0;
    new_game();
    c_str(CPU " Chess: help, or click\n");
    while (!quit) {
        if (result || side == human) human_turn();
        else engine_turn();
    }
    v_end();
    LEDS = 0;
    return 0;
}
#endif
