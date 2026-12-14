# Z180 Studio

Z180 Studio is the development environment for two computers that run the Small Computer Monitor (SCM):

- the **SC126**, a Z180 system: a Z8S180 at 18.432 MHz on Stephen C Cousins' SC126 motherboard with a Z80
  PIO card, a Z80 CTC card and an ESP32-C3 WiFi bridge (sections 1.2 to 1.4);
- the **aZ80**, a Z80 system of the Attraktor e.V.: a Z80 at 3.6864 MHz with a 6850 serial card and a
  Digital I/O card with LEDs and buttons (section 1.5).

Z180 Studio edits, assembles and compiles programs (zmac for assembler, z88dk with SDCC for C), runs them in
a simulator of the whole computer - CPU, cards and the real SCM ROM - and debugs them on the simulator and
on the real board: the SC126 over USB or WiFi, the aZ80 over USB. Programs can draw on a 320 x 240 display
that Z180 Studio shows next to the source, or use the aZ80's VDP video card, which Z180 Studio emulates (8.6). The system box in the toolbar selects the computer; the simulator,
the board link, the builds, the I/O card and the examples follow it. Where the two differ, this manual says
so; otherwise everything applies to both:

| | SC126 | aZ80 |
|---|---|---|
| CPU | Z8S180, 18.432 MHz, Z180 instructions | Z80, 3.6864 MHz |
| Memory for programs | RAM 8000h-FFFFh, loaded at 8000h | RAM 8000h-FFFFh, loaded at 8000h |
| Monitor | SCM 1.3.1 | SCM 1.0.0 (and EfexMon) |
| Console | ASCI0, 115200 baud, USB or WiFi | 6850 ACIA, 57600 baud, USB |
| LEDs | port 0Dh | port 00h (Digital I/O card) |
| Inputs, timers | PIO 68h, CTC 88h, PRT | buttons and joystick, port 00h |
| Reset by the IDE | DTR of the USB adapter, or WiFi bridge | SCM's RESET command, or the button |
| SCM delay of 500 | 500 ms | 998 ms |

This manual describes Z180 Studio 1.11 and the WiFi bridge firmware 1.2. Chapters 1 to 8 explain the
system and the program; chapter 9 is the reference: every instruction, monitor command, API function,
register, port and library function. The help window of the program (F2) shows the same reference,
entry by entry. Appendix A explains how the program works inside.

## 1. The system

### 1.1 History

**2024: the SC126 and ZASMO.** The SC126 kit (Small Computer Central) was built in 2024 with an SC717 Z80
PIO card and an SC718 Z80 CTC card on its RCBus backplane. The first PC side was ZASMO, a WPF application
(.NET 8, Prism, Syncfusion) that assembled with zmac, loaded programs into SCM and single-stepped them with
SCM's own commands, with a small display emulation for a game demo.

**2025: WiFi and displays.** An ESP32-C3 on the second serial port (serial B) forwarded graphics commands
over WiFi (UDP) to a Mega 2560 with a Gameduino and to an ESP32 "Cheap Yellow Display" (CYD).

**2026: Z180 Studio.** Z180 Studio replaces ZASMO. It is built in eight steps (design in docs/Design.md):
a Z180 CPU core verified with the Z80 instruction exercisers, a model of the SC126 that boots the real
SCM ROM, a build pipeline for assembler and C with source-line maps, the IDE with simulator debugging,
debugging on the board through SCM, a graphics protocol with libraries and a display, and the WiFi
bridge. The simulator was checked against the board: register read-back after power-up and a
150-instruction trace through the C library are identical. Version 1.1 added the aZ80, with the ROM read
from the board, Z80 clock states and SCM debugging over USB; version 1.2 the reset over WiFi for the SC126; version 1.3 clicks on the display
and the chess program; versions 1.4 to 1.7 games with one and two
buttons; version 1.8 the list of games with pictures (File > Games); version 1.10 the emulation of the aZ80 VDP card by Frank Hellmann; version 1.11 the games
and chess on the VDP, tested on the real card, and programs started from the card's flash.

![The SC126 Z180 system: SC126 motherboard with the PIO and CTC cards on the backplane (left); at the top the USB adapter (red) on serial B, the ESP32-C3 WiFi bridge (green carrier) on serial A, the SD card module (blue)](images/sc126-system.jpg)

### 1.2 The SC126 hardware

| Part | Details |
|---|---|
| CPU | Zilog Z8S180 at 18.432 MHz (9.216 MHz after reset until SCM sets the clock divider) |
| Flash | two 512 KB flash chips: U1 = SCM S6 (Small Computer Monitor 1.3.1), U2 = RomWBW; jumper P3 selects |
| RAM | 512 KB (physical 80000h-FFFFFh) |
| LEDs | 8 diagnostic LEDs, output port 0Dh |
| Serial A | header P5, Z180 ASCI0 at C0h, SCM's console after a reset: USB adapter (FTDI), 115200 8N1, DTR resets the Z180 - or the WiFi bridge (7.3) |
| Serial B | header P6, Z180 ASCI1, 115200 8N1: free, or the WiFi bridge (7.3) |
| PIO | SC717: Z80 PIO at 68h-6Bh (A data, B data, A control, B control) |
| CTC | SC718: Z80 CTC at 88h-8Bh, clocked at 18.432 MHz |
| RTC, SD | DS1302 clock with CR2032, SD card module (used by RomWBW, not by SCM or the simulator) |

Jumper P3 removed: the Z180 starts SCM (U1); fitted: RomWBW with CP/M (U2). Z180 Studio uses SCM.

The ZASMO modification connects the reset input P8 to the serial A header, so the USB adapter's DTR line
resets the Z180. Opening the COM port with DTR off does not reset the board; Z180 Studio asserts DTR only for a
reset.

### 1.3 How the parts work together

```
  SC126:  Z180 Studio --USB--- FTDI adapter (115200) ---------+
                      --WiFi-- ESP32-C3 bridge (z180.local) --+-- serial A -- Z8S180 ASCI0
          (either one; the bridge can also be on serial B, section 7.3)

  aZ80:   Z180 Studio --USB--- FTDI adapter (57600) --- 6850 ACIA -- Z80

  simulator: Z180 core + SC126 model, or Z80 core + aZ80 model, each with its SCM ROM (same protocol)
```

SCM is the monitor in flash (SC126) or ROM (aZ80). It prints its prompt `*` on the console, loads Intel HEX, runs programs
with `G`, shows and edits registers and memory, and single-steps. Z180 Studio uses exactly these commands
on the board; in the simulator the same SCM runs on the simulated CPU.

### 1.4 Memory under SCM (SC126)

| Logical | Physical | Content |
|---|---|---|
| 0000h-7FFFh | 00000h-07FFFh | SCM in flash (RST 30h = API entry, RST 28h = breakpoint) |
| 8000h-FFFFh | 88000h-8FFFFh | RAM: programs from 8000h; SCM's variables and stack at the top (SP near FC80h) |

SCM sets the MMU so (CBAR = 80h, CBR = 80h, BBR = 00h) and moves the Z180's internal registers to C0h-FFh.
Programs are loaded at 8000h and started with `G 8000`; a program that ends with `RET` returns to the
monitor prompt.

### 1.5 The aZ80 (Z80) system

The aZ80 is a Z80 computer on a 40-pin backplane, designed by Frank Hellmann (Attraktor e.V., Grant Searle / RC2014
lineage; https://github.com/attraktorhh/aZ80_Computer). Its VDP video card, also by Frank Hellmann, is described in 8.6.
Choose "aZ80 (Z80)" in the system box of the toolbar to work with it.

![The aZ80: the bus board with its Reset button and Power LED; from the front the Digital I/O card (LEDs), ROM, CPU, RAM, serial I/O and clock card](images/az80-system.jpg)

| Card | What Z180 Studio uses |
|---|---|
| CPU | Z80 at 3.6864 MHz (clock card, full speed jumper) |
| ROM | 16 KB at 0000h-3FFFh: SCM 1.0.0 configuration R1 "for Attraktor aZ80 system" in 0000h-1FFFh, EfexMon 1.1 in 2000h-3FFFh |
| RAM | 32 KB at 8000h-FFFFh: programs from 8000h, SCM's variables and stack at the top (SP near FCBEh) |
| Serial | 6850 ACIA at 80h/81h, 57600 baud 8N1 (CPU clock / 64), on the backplane's FTDI header |
| Digital I/O | port 00h: 8 LEDs (write), buttons and joystick (read, 1 = pressed) |

4000h-7FFFh is empty (reads return whatever the bus held last). The ROM image the simulator boots
(`roms\SCM-100-R1-aZ80-EfexMon11.hex`) was read from the board with SCM's `M` command on 2026-11-24.

Differences from the SC126 that matter for programs and debugging:

- **Z80 only.** Assembler programs are built with `zmac -z` (Z180 instructions such as `MLT` or `IN0`
  are errors), C programs with `-D__AZ80__`; `scm.h` then declares `LEDS` and `BUTTONS` at port 00h and
  `SCM_SYSTEM` = "aZ80 (Z80)". Undocumented Z80 instructions (IXH, SLL ...) work - the Z80 has no TRAP.
- **SCM delays count double.** SCM 1.0 R1 is built for the RC2014's 7.3728 MHz; at 3.6864 MHz the delay
  API 0Ah waits twice as long (measured on the board: 500 -> 998 ms). Pass half the time. The simulator
  shows the same.
- **No reset line.** The USB adapter cannot reset the aZ80. Reset (Shift+F5, and the reset before every
  F5) sends SCM's `RESET` command when SCM answers; while a program runs, Z180 Studio asks for the RESET
  button on the backplane and continues as soon as the banner arrives (60 s).
- **Banner** "Small Computer Monitor - RC2014"; a planted breakpoint stops with "Trap" as on the SC126.
- **One serial device.** Device 1 is the ACIA. `CONSOLE 2` (or API 0Dh with A = 2) takes the console away:
  only the RESET button brings it back.
- **Fewer SCM commands.** SCM 1.0.0 has no `BASIC`, `WBASIC` and `CPM` (reference 9.5).
- **No WiFi bridge, PIO, CTC or Z180 registers**: `z180_in`, `z180_out`, `PIO_...` and `CTC_...` of scm.h
  are not defined for the aZ80, so a program that uses them does not compile.

| Memory | Content |
|---|---|
| 0000h-1FFFh | SCM (RST 30h = API entry, RST 28h = breakpoint) |
| 2000h-3FFFh | EfexMon |
| 4000h-7FFFh | empty |
| 8000h-FBFFh | free RAM for programs (top of free memory: API 28h) |
| FC00h-FFFFh | SCM's variables, stack and jump table (FE00h) |

## 2. Installing and starting

**Toolchain.** Z180 Studio uses zmac and z88dk. They are in the repository (`Z180-Studio\toolchain`, only the
parts Z180 Studio needs), so a fresh clone builds programs without further installation. The program looks for
the toolchain in this order:

1. the folder `ToolchainRoot` of the settings file, if it holds `zmac\zmac.exe` (and `z88dk`);
2. a folder `toolchain` in the program's folder or in a folder above it (the repository);
3. `%LocalAppData%\Programs\Z180-Toolchain`, which the install script filled up to version 1.11.2.

z88dk does not work in a folder with spaces. Z180 Studio uses the Windows short names then; on a drive without
short names it says so, and the toolchain folder must be copied to a path without spaces. To use your own
toolchain, enter its folder as `ToolchainRoot` while Z180 Studio is closed (it writes the file when it closes).
In the file, backslashes are written twice, for example `"ToolchainRoot": "D:\\Tools\\Z180-Toolchain"`.

**From GitHub on another PC.** Install the .NET 10 SDK, clone the repository, then either open
`Z180-Studio\Z180Studio.slnx` in Visual Studio and start the project Z180.Studio, or install the program with the
script below.

**Installing.** `tools\Publish-Z180Studio.ps1` runs the tests, publishes one self-contained
Z180Studio.exe (no .NET installation needed) with the ROMs of both systems, the runtime library and the examples, installs
it into the folder `Z180-Studio\app` of the repository (not in git; the program finds the repository's toolchain in
the folder above it) and puts the shortcut "Z180 Studio" on the desktop. Apart from the shortcut nothing is
installed on drive C:; a later build in the repository does not disturb the installed copy. Run it in
PowerShell from the `Z180-Studio` folder of the repository:

```
& .\tools\Publish-Z180Studio.ps1
```

**Settings** (open files, breakpoints, target, ports, window) are kept in
`%AppData%\Z180 Studio\settings.json`. The manual (F1) is written to the folder
`ManualFolder` of the settings, or next to them when that folder cannot be used.

**Starting.** At the start Z180 Studio boots SCM in the simulator of the system selected last: the console
shows "Small Computer Monitor - SC126" (SC126) or "Small Computer Monitor - RC2014" (aZ80) and the prompt. The
files open last time are opened again.

**Changing the system.** Choose SC126 or aZ80 in the system box of the toolbar. A connected board is
disconnected, the other simulator starts at its SCM prompt, the port box shows that system's port, and the
next F5 builds the program for that system.

## 3. The window

| Area | Content |
|---|---|
| Toolbar (shrinks in a narrow window) | new, open, save; system SC126 (Z180) / aZ80 (Z80); target Simulator / board with the port (COM port of the USB adapter, or z180.local for the SC126); build; run, pause, step into, step over, step out, run to cursor, breakpoint, reset; real time (simulator only); instruction steps; the 8 LEDs of the board (SC126 port 0Dh, aZ80 DIO port 00h; bit 7 left as on the board); state |
| Editor | one tab per file; colours for Z180 assembler and C; breakpoint margin (click), the line where the CPU stopped (amber arrow), lines with build errors (red) |
| Z8S180 CPU / Z80 CPU | PC SP AF BC DE HL IX IY, flags, alternate registers, I and R; values that changed since the last stop in amber; editable while stopped (Enter); the source line and symbol of PC; in the simulator clock and MMU (SC126) or clock, interrupt mode and ACIA (aZ80) |
| Display 320 x 240 | the graphics of the program (chapter 8); with a hand cursor the program waits for a click; save as PNG, clear, larger window |
| I/O | simulator: SC126 - LEDs, PIO A and B (outputs as LEDs, inputs as switches), CTC channels; aZ80 - LEDs and the 8 buttons of the Digital I/O card (click to press) |
| Memory | 128 bytes from an address or symbol; edit the hex and press Enter to write |
| Console | SCM's console (SC126: ASCI0, or ASCI1 with the WiFi bridge on serial B; aZ80: ACIA): type commands, paste HEX files |
| Output, Problems | build output and messages; double-click a problem to go to its line |
| Disassembly | the code around PC with symbols, bytes, instructions, source lines and breakpoints; data of the program (`.DB`, `.DW`, C strings and variables) as `DB` lines, strings in quotes; "From" shows any address or symbol (C strings are `file.str_N`, e.g. `hello.str_1`), the PC button returns to PC |
| Status bar | progress of long steps (connect, build, reset, download and verify in %, start) with the seconds so far; messages, board time of the simulator, keys |

## 4. Writing programs

### 4.1 Assembler

Assembler programs are assembled with zmac (`.z`, `.asm`, `.z80` files): for the SC126 with the Z180
instructions enabled, for the aZ80 with Z80 instructions only. A program starts at 8000h and returns to SCM with `RET`; SCM's API is called with `RST 30h` and
the function number in C (reference 9.6).

```
LED_PORT    .EQU 0Dh              ; SC126 LEDs; on the aZ80: 00h
            .ORG 8000h
start:      ld   a,55h
            out  (LED_PORT),a
            ld   de,500           ; on the aZ80: 250 for 500 ms (section 1.5)
            ld   c,0Ah            ; SCM API 0Ah: delay DE ms
            rst  30h
            ret                   ; back to the SCM prompt
```

On the aZ80 the same port read gives the buttons:

```
            .ORG 8000h            ; aZ80: show the buttons on the LEDs until a key is pressed
loop:       in   a,(00h)
            out  (00h),a
            ld   c,03h            ; SCM API 03h: key waiting?
            rst  30h
            jr   z,loop
            ld   c,01h            ; read the key
            rst  30h
            ret
```

`include file` inserts another file; zmac looks for it in the program's folder and in Z180 Studio's
library folder (gfx.inc). Labels, `.EQU`, `.DB`/`.DW`/`.DS` and the other directives are zmac's
(reference 9.11). On the SC126 the Z180 instructions IN0, OUT0, TST, TSTIO, MLT, OTIM/OTDM(R) and SLP can be
used, and undocumented Z80 instructions (IXH, SLL, ...) trap. On the aZ80 it is the other way round: the
Z180 instructions are build errors ("Invalid Z-80 instruction"), and the undocumented ones work.

### 4.2 C

C programs (`.c`) are compiled by z88dk with the SDCC compiler and z88dk's classic library, as plain Z80
code loaded at 8000h. `main()` returning goes back to the SCM prompt. `printf`, `getchar` and the other
console functions use SCM's console. `scm.h` (reference 9.7) adds the delay, the ports of the selected system
and, for the SC126, the Z180 registers:

```
#include <stdio.h>
#include "scm.h"

int main(void)
{
    uint8_t i;
    for (i = 0; i < 8; i++) {
        LEDS = 1 << i;          /* SC126 port 0Dh, aZ80 port 00h */
        scm_delay(100);         /* 100 ms; on the aZ80 200 ms */
    }
    printf("Hello from the %s\n", SCM_SYSTEM);
#ifdef __SC126__
    printf("CNTLA0 = %02X\n", z180_in(0x00));    /* Z180 register */
#else
    printf("buttons = %02X\n", BUTTONS);         /* aZ80 Digital I/O card */
#endif
    return 0;
}
```

The program builds for both systems: the build defines `__SC126__` or `__AZ80__`.

External ports are declared with `__sfr __at` and used like variables; scm.h declares `LEDS`, `PIO_A_DATA`,
`CTC_0` ... for the SC126 and `LEDS`, `BUTTONS` for the aZ80. The Z180's own registers (C0h-FFh, SC126) need the upper address byte 0: use `z180_in` and
`z180_out`. Notes on the build: code, data and variables are one RAM image from 8000h (`CRT_MODEL=0`);
z88dk's classic library exists only for the Z80, so C code uses no Z180 instructions - put those into an
assembler file of the project or into the runtime.

### 4.3 Building

F7 builds the program of the active tab for the selected system (an included file builds the program last
built). Building the same source for the other system replaces the results. They
are in the `build` folder next to the source:

| File | Content |
|---|---|
| program.hex | Intel HEX for SCM |
| program.lst / .bds | zmac listing and line map (assembler) |
| program.map / *.lis | linker map and listings (C) |

Errors appear in the Problems list and as red lines in the editor. After a successful build Z180 Studio
knows for every address the source line (the line map) - this is what breakpoints and line steps use.

### 4.4 Examples

File > Examples opens the examples (installed with the program):

| Example | Shows |
|---|---|
| asm/counter/counter.z | SC126: binary counter on the LEDs, SCM delay and key test |
| asm/graphics/graphics.z | both: rectangles, circle and text with gfx.inc |
| c/hello/hello.c | both: printf, a loop, a global variable (for breakpoints and steps) |
| c/leds/leds.c | SC126: LEDs, PIO port A, a Z180 register from C |
| c/graphics/graphics.c | both: a graphics scene, a bitmap and a bouncing ball |
| c/chess/chess.c | both: a chess program on the display, with the mouse (4.5) |
| c/lander/lander.c | both: land a ship with two engines, two buttons (4.6) |
| c/glider/glider.c | both: fly through a cave, one button (4.6) |
| c/tower/tower.c | both: build a tower, one button (4.6) |
| c/orbit/orbit.c | both: hop from planet to planet, one button (4.6) |
| c/bits/bits.c | both: catch falling bits, two buttons (4.6) |
| c/trail/trail.c | both: light trails, one or two players (4.6) |
| c/safe/safe.c | both: open safes with a dial, one button (4.6) |
| c/ice/ice.c | both: ride down a slope, one button (4.6) |
| c/signal/signal.c | both: set points for trains, two buttons (4.6) |
| c/lanes/lanes.c | both: change lanes on a road, two buttons (4.6) |
| c/spiral/spiral.c | both: find the gap in closing walls, two buttons (4.6) |
| c/vdp_demo/vdp_demo.c | both: the aZ80 VDP card - text, colours, graphics, sprites, sound, mouse (8.6) |
| c/vdp_games/... | aZ80 VDP: the chess program and the eleven games of 4.6 for the VDP card (8.6b) |
| aZ80/asm/counter/counter.z | aZ80: binary counter on the DIO LEDs; a pressed button is shown instead |
| aZ80/c/leds/leds.c | aZ80: running light on the DIO LEDs, buttons stop it |

The menu lists the examples of the selected system; hello.c, chess.c, the games, the VDP demo and the two graphics
examples (first line "(SC126 and aZ80)") are listed for both.

**File > Games (Ctrl+G)** shows the games as cards: a picture, the title, the controls (one button, two buttons,
mouse or keys), what the game is about and its keys. **Play**, a double-click on a card or Enter opens the game and
starts it on the selected target, the simulator or the board, without breakpoints; the build comes first if needed.
Esc closes the list. Two buttons at the top switch between the games for the **Display card** and those for the
**aZ80 VDP** (8.6b); the list opens with the set of the display mode, and Play switches the mode to the game's.

![File > Games: a picture and a short description per game](images/games-window.png)

A game in this list is an example folder with a picture of the same name beside the source, for example
`lander/lander.c` and `lander/lander.png` (320 x 240). Title, controls and description come from the comment at
the top of the source: the first sentence names the game (`Lander, a game with two buttons on the 320 x 240
display.`, for the VDP `... on the aZ80 VDP.`), the rest of the first paragraph describes it, and the second
paragraph gives the keys. A new game of
your own appears in the list once its folder under the installed examples holds such a picture; the Save button of
the Display card writes one.

### 4.5 The chess program

![The chess program: the knight was clicked, its squares are marked](images/chess.png)

File > Examples > c\chess\chess.c, then F5. The build takes about 20 s, as the compiler works long on the
engine. You play White against the computer:

- **Mouse:** click a piece on the Display card; its squares get a green mark. Click one of them to move, the
  piece again to leave it. A pawn on the last rank becomes a queen. The larger window works the same way.
- **Console:** type the move: `e2e4`, `e7e8n` for another piece than a queen, `o-o` and `o-o-o` to castle.

| Button | Command | Function |
|---|---|---|
| New | `new` | new game with the same colours |
| Undo | `undo` | takes back your last move and the answer |
| Flip | `flip` | turns the board |
| Go | `go` | the computer plays the side to move, you the other one |
| L - / L + | `level n` | level 1 (fast) to 7 (strong) |
| | `hint` | a move for you, with the depth and the number of positions searched |
| | `moves` | all legal moves |
| | `fen ...` | sets up a position in FEN; you play the side to move |
| | `perft n` | counts the positions n half-moves deep (test of the move generator) |
| | `quit` | back to SCM |

While the computer thinks, the LEDs show the count of positions (one step per 256), and a key makes it play the
best move found so far. The panel shows the depth in half-moves, the value (positive = good for White, 1.00 =
a pawn) and the positions searched; the first moves come from a small opening list.

| Level | Positions | SC126 up to about | aZ80 up to about |
|---|---|---|---|
| 1 | one half-move and captures | below 1 s | 2 s |
| 2 | 250 | below 1 s | 3 s |
| 3 | 800 | 1 s | 8 s |
| 4 | 2500 | 4 s | 25 s |
| 5 | 7000 | 10 s | 70 s |
| 6 | 20000 | 28 s | 3 minutes |
| 7 | 60000 | 85 s | 10 minutes |

The SC126 searches about 700 to 850 positions per second, the aZ80 100 to 160, depending on the position. The rules are complete: castling, en
passant, all promotions, stalemate, the 50 moves rule, a position for the third time, not enough material.

The program shows techniques for larger programs: aligned tables at fixed addresses (`__at`), short assembler
routines in C (`__naked`, `__asm`), and a check in the tests that the program stays below its tables. Appendix
A.3 explains how it works. Both boards play it; on the aZ80 the start takes about 47 s, as 26 KB are downloaded (12 s)
and read back (33 s) at 57600 baud.

### 4.6 Games with one and two buttons

![The eleven games: Lander, Cave Glider, Tower, Orbit Hopper, Bit Catcher, Light Trail, Safe Cracker, Ice Rider, Signal Box, Lane Change, Spiral](images/games.png)

File > Games (Ctrl+G, 4.4) lists them with a picture and starts the one chosen; File > Examples > c\lander, c\glider,
c\tower, c\orbit, c\bits, c\trail, c\safe, c\ice, c\signal, c\lanes or c\spiral, then F5, does the same. All run at
about 25 pictures per second on both systems.

| Button | Mouse on the display | Keys | aZ80 joystick and buttons |
|---|---|---|---|
| A (left) | left button | Left | left (bit 2) |
| B (right) | right button | Right | right (bit 3) |
| both | both | Space or Up | up, fire (bits 0, 4, 5, 6) |

The keys work while the console or the larger display window has the focus; a click on the display puts it there. The
buttons count as long as they are held. Q ends the game and returns to SCM; the mouse hand cursor shows
that a program uses the buttons.

**Lander.** The left engine pushes the ship up and to the right, the right one up and to the left, both push it
straight up. Land on a green pad while the light beside SPEED is green. The wide pad counts 50 points,
the narrow one 100, plus the remaining fuel. Every landing makes the ground rougher, then the pads narrower. Three ships.
With a paddle (8.4b: the slider under the display, the poti of the HHB handheld) the paddle is the throttle of the main
engine as soon as it is moved (until then the buttons are the engines) - about a third of the way holds the ship, the
flames grow with it - and the buttons push it sideways with a
small jet on the side of the ship; the engine sounds, and the display's
LED blinks when the fuel runs low.

**Cave Glider.** Hold a button to rise, let it go to sink. Every rock passed counts one point, a crystal three. The
gap becomes narrower with every point, the speed grows every 16 points. The LEDs show the points.

**Tower.** A block swings from side to side; a press drops it on the tower. What overhangs falls off, and the next block is
only as wide as the rest. A hit within two pixels is exact and costs nothing, three exact hits in a row make the block wider.
The blocks become faster up to height 40; the LEDs show the height.

**Orbit Hopper.** The ship circles a planet; a press lets it fly off straight ahead, and the next planet catches it. Reach the
planet with the green ring. A hop counts 15 points when it comes soon, later 10 or 5, a planet jumped over 10 more, a star
5, a system reached 20. From level 3 there are rocks; the planets become smaller and the ship faster. Three ships. Every
system can be solved from planet to planet.

**Bit Catcher.** The bits of a byte fall, the highest one first. Catch each between the two green lines: button A catches a 0,
button B a 1. Eight bits are a letter in ASCII, the letters make a word; the LEDs show the byte as it grows. A wrong button or
a missed bit costs one of five lives, and the bit comes again. A bit counts 1 point, a letter 5 more, a word 20. The bits become
faster with every word; after four words both values have the same colour.

**Light Trail.** Your light runs on and leaves a wall behind it; do not hit a wall. On the title screen, button A starts a game
against the computer (A turns left, B turns right; three lives, every win makes the lights faster and the computer see farther),
button B a game for two players with one button each: a press turns to the right, five wins end the game.

**Safe Cracker.** The pointer of a dial turns; press when it is on the green mark. Three numbers open a safe; after each
number the pointer turns the other way and faster, and with every safe the mark becomes narrower. A press beside the mark
costs one of three tries. With a dial (8.4b: the mouse wheel over the display, the encoder of the HHB handheld) the player
turns the pointer, one number per step, to the green mark; on the mark the click sounds deeper and the display's LED
lights.

**Ice Rider.** The rider slides down the slope at an angle; a press changes the direction. Ride between the trees, through the
red flags (5 points); every slope counts 10 and makes the rider faster and the free way narrower. Every slope has a free way.

**Signal Box.** Trains come from the left. Button A switches the first points (up or on), button B the second ones (on or
down); the white line shows the way. Each train must reach the station of its colour; a wrong station costs one of three
lives. The trains become faster and closer.

**Lane Change.** Your car drives on a road with three lanes; buttons A and B change the lane. Every car passed counts one
point; the traffic becomes faster and denser.

**Spiral.** Your marker circles the middle: button A turns it one way, button B the other. Walls with a gap close in; be at
the gap when a wall arrives. The walls become faster and begin to turn; the time between them grows with their speed, so
that the gap can always be reached.

**Own games.** The games use `game.h` (9.14a): buttons, a steady picture rate, random numbers, title screen. A game is
one C file:

```
#include "scm.h"
#include "gfx.h"
#include "game.h"

static void play(void)
{
    int16_t x = 152, old;

    gfx_clear(GFX_NAVY);
    while (!game_quit) {
        old = x;
        if (game_held & GAME_A && x > 4) x -= 4;
        if (game_held & GAME_B && x < 300) x += 4;
        gfx_fill_rect(old, 200, 16, 16, GFX_NAVY);
        gfx_fill_rect(x, 200, 16, 16, GFX_YELLOW);
        game_frame();              /* show the picture, wait, read the buttons */
    }
}

int main(void)
{
    game_start();
    while (game_title("MOVER", "Left and right move the box", "")) play();
    game_end();
    return 0;
}
```

A picture may send about 400 bytes on the SC126 and 200 on the aZ80 (a filled rectangle takes 13, a bitmap of 24 x 24
pixels 85): draw only what changes. A moving object is erased and drawn; the player sees only complete pictures.

## 5. The simulator

The simulator runs the whole selected computer with its real SCM ROM. This is the SC126; section 5.1
describes the aZ80:

- **CPU**: the Z8S180 instruction set with exact flags and Z180 clock states, TRAP on undefined opcodes,
  interrupts NMI, INT0 (modes 0, 1, 2) and the vectored Z180 interrupts. Measured on the board: the
  Z8S180 never changes flag bits 5 and 3 in instructions (only POP AF and EX AF,AF' load them); the
  simulator does the same.
- **Z180 peripherals**: MMU, ASCI0/1 with baud rate and character timing, PRT0/1, FRC, CSI/O, wait states,
  refresh, clock divider. Not modelled: DMA transfers, power-down modes.
- **SC126**: flash, RAM, LEDs, SC717 PIO (modes 0 to 3, interrupts), SC718 CTC (timer and counter, ZC/TO,
  interrupts), the interrupt daisy chain (CTC before PIO). Empty ports return the last byte on the data
  bus, as on the real bus (SCM's device detection depends on it).

**Real time.** With "Real time" on, the simulator runs at the board's speed (SC126 18.432 MHz, aZ80 3.6864
MHz); off, as fast as possible. The board time is shown in the status bar.

**LEDs.** The eight green LEDs in the toolbar show the LED port (SC126 0Dh, aZ80 00h; bit 7 left), also in the
I/O card. On the real board they stay dark and dimmed: the LED port is a write-only latch, so the IDE cannot
read it - the board's own LEDs show the value.

**I/O card (SC126).** PIO ports show their mode and pins: outputs as LEDs, inputs as
switches 0/1 that set the input pins (and can trigger PIO interrupts in mode 3). The CTC lines show mode,
time constant, period and the number of zero counts.

**Serial B (SC126).** In the simulator, what a program sends on serial B (device 2) also reaches the Display card.

### 5.1 The aZ80 in the simulator

With "aZ80 (Z80)" selected the simulator runs the aZ80 with the ROM read from the board: a Z80 core
(documented and undocumented instructions and flags, checked with ZEXALL) with the Zilog clock states at
3.6864 MHz, the 6850 ACIA with its character timing and interrupt, 16 KB ROM, 32 KB RAM and the Digital
I/O card. Reads of the empty area 4000h-7FFFh and of unused ports return the last byte on the bus. There is
no TRAP: undefined opcodes run as on the Z80.

**I/O card (aZ80).** It shows the eight LEDs of port 00h and eight buttons. Click a button to press it (blue)
and again to release it; `IN A,(00h)` and `BUTTONS` read 1 for a pressed button. The CPU card shows the clock,
the interrupt mode, the ACIA's control and status bytes, the LEDs and the buttons.

The SC126 and the aZ80 are two separate simulated computers: switching the system keeps the RAM of the other
one; it is reset when it becomes active.

## 6. Debugging

| Key | Command |
|---|---|
| F5 | start (reset, load, `G 8000`) or continue after a stop |
| F11 | when no program is stopped: start and stop at the first instruction; else step into |
| F10 | step over |
| Shift+F11 | step out (run until the current function returns) |
| Ctrl+F10 | run to the line of the cursor |
| F9 | breakpoint on the cursor line (or click the margin) |
| F6 | pause (simulator) |
| Shift+F5 | reset: SCM restarts |
| Ctrl+F5 | start without breakpoints |

**Breakpoints** belong to source lines. After a build they are placed on the code of their line; a
breakpoint on a line without code moves to the next line with code. They are kept in the settings.

**Steps.** Where the line map knows the PC, F10 and F11 step by source lines (a C statement, an assembler
line); a call to a library function like printf runs through. Elsewhere - in SCM, in the library - and
with "Instruction steps" ticked, they step machine instructions.

**When stopped**, the CPU card, the memory card and the disassembly show the state; registers, flags and
memory can be changed. A TRAP (undefined opcode, SC126 only) stops the simulator with a message.

## 7. The real board

### 7.1 The SC126 over USB

Choose the COM port of the USB adapter in the port box and then "SC126 board". The list shows the COM ports
of this PC; Windows assigns the number, and the Device Manager ("Ports (COM & LPT)", "USB Serial Port") shows
which one appears when the adapter is plugged in. Z180 Studio remembers the port of each system. It checks that SCM answers; the
text next to the port box shows the result ("SCM answers" or "no SCM prompt") and is updated
by every reset, download, start and stop. "No SCM prompt" usually means that the console is still on
serial B after WiFi work, that a program is running, or that jumper P3 is fitted: Shift+F5 resets the
board. F5
resets the board (DTR), downloads the program as Intel HEX, reads it back to verify, and starts it with
`G 8000`; the console shows what the program prints. Jumper P3 must be removed (SCM).

![The SC126 over USB: the USB adapter (red) on the serial A header P5](images/sc126-usb.jpg)

### 7.1a The aZ80 over USB

Select aZ80 in the system box, choose the COM port of its USB adapter (57600 baud; 7.1 tells how to find it)
and then "aZ80 board". The same F5, F9, F10, F11
work as on the SC126 (table in 7.2) - verified on the board 2026-11-24: download and verify, entry stop,
SCM single steps, step over the SCM API, breakpoints, register changes, C line steps, run to cursor and
the return to SCM. The reset is SCM's `RESET` command, or the RESET button while a program runs (the
status bar asks for it). Measured: a download of 256 bytes takes about 0.15 s.

Before a reset Z180 Studio sends Enter to see whether SCM answers. A program that reads the console gets this
key: an example such as the counter ends on it, and the reset then goes on without the button. The aZ80's
clock card must run at full speed, and with a VDP card its switch SW2 must be on "PC" (8.6c).

![The aZ80 from above: the USB cable on the FTDI header of the backplane (right)](images/az80-usb.jpg)

### 7.2 How debugging works on the board

Z180 Studio drives SCM through its console:

| Function | How |
|---|---|
| download | Intel HEX records (SCM answers "Ready"), then `M` to read back and compare |
| breakpoints | Z180 Studio writes RST 28h at the addresses; SCM stops on it with "Trap" and the registers and continues with `G` at that address; the original bytes are put back at every stop |
| instruction step | SCM's `S`: SCM works out the next address (jumps, calls, conditions) and steps over calls into the monitor |
| line step, step over/out | temporary breakpoints on the line starts of the program (code lines only) |
| registers | `R` (two lines), changed with `R name` |
| memory | `M` (128 bytes per page) |
| end of the program | SCM's bare prompt; SC126: a restart banner with ITC bit 7 set = TRAP |

The protocol traffic is not shown in the console. Measured on the SC126 over USB: a step takes about 90 ms, a
line step about 95 ms, a 2 KB download and verify about 1.8 s. A running program cannot be paused (neither
board uses the NMI): it stops at a breakpoint, or reset it.

Pause (F6) is therefore disabled for the board. Step into (F11) is disabled while a program runs on the
board (it would reset the board and restart the program); when no program runs, F11 starts the program
and stops at its first instruction, as in the simulator.

While a program runs on the board, SCM is busy executing it and Z180 Studio cannot write a new
breakpoint into memory: adding one is refused with a message (set it while the program is stopped, or
before F5). Removing a breakpoint works at any time - when the program reaches it, Z180 Studio continues
silently. In the simulator, breakpoints can be added while the program runs.

### 7.3 WiFi (SC126)

The aZ80 is connected with its USB adapter only.

The ESP32-C3 bridge joins the home WiFi as `z180.local` and passes TCP port 2323 to one serial port of the
Z180. Enter `z180.local` (or its IP address) in the port box and choose "SC126 board".

**Bridge on serial A (recommended).** SCM starts with its console on serial A after every reset and power
up, so it answers over WiFi at once, without the USB cable. The bridge then takes the place of the USB
adapter on the serial A header. With one transistor it also resets the Z180:

![Bridge on serial A: the ESP32-C3 on its green carrier with the reset transistor, on header P5 in place of the USB adapter](images/sc126-wifi.jpg)

```
  C3 GPIO 3 --- 10k ---+--- base          collector --- P8 /RESET
                      10k        BC547
                      GND        emitter ------------- GND
```

The ZASMO modification brings /RESET to the CTS pin of the serial A header, so that pin can be used if it
connects to P8 (check it with a meter). Do not connect the C3 directly: /RESET is a 5 V line, and the
firmware drives GPIO 3 low when idle, which would hold the Z180 in reset. Test the wiring once, from the `Z180-Studio` folder of the repository:

```
& .\tools\Test-WifiReset.ps1
```

The bridge resets the Z180 and answers `OK A` when SCM's banner arrives; only then does it remember the
wiring (`reset=1`). Connect Z180 Studio again: Shift+F5 and F5 reset over WiFi, also while a program runs,
and the console shows SCM's banner. `-Off` makes the bridge forget the wiring. Measured: reset 1.3 s.

**Bridge on serial B.** The USB adapter stays on serial A. SCM must be moved to serial B with `CONSOLE 2`
(ROM byte 0040h always selects serial A after a reset): Z180 Studio resets the board through the USB
adapter (DTR), waits for the banner on serial A and types `CONSOLE 2` there; a silent SCM is switched the
same way when connecting. Without USB this needs a second transistor, so that the bridge can type it:

```
  C3 GPIO 4 --- 4k7 ---+--- base          collector --- RXA (RCBus pin RX)
                      10k        BC547
                      GND        emitter ------------- GND
```

RXA is the Z180's side of the 2.2 k series resistor (R2) of the serial A header (read from the schematic
text: check it). A USB adapter left on the header without power can hold RXA or the reset line low. Before
connecting the collector, `p` on the bridge's USB serial must show both pins idle 0 and 79 or 80 pulses near
115200 baud. `Test-WifiReset.ps1` then answers `OK B`; the console shows "Small Computer Monitor (reset
over WiFi)", because SCM's own banner goes to serial A.

**Without a reset** (no tested wiring, no USB adapter): as long as SCM answers, F5 loads and starts the
program without a reset (`G` with an address sets up a new user stack). Shift+F5, and F5 while a program
runs, are refused with a message and nothing is sent to the program. With the bridge on serial B, SCM's own
`RESET` command must not be typed over WiFi: it restarts SCM with its console on serial A.

Measured over WiFi: reset and console switch over USB 1.1-2.1 s, 2 KB download and verify 1.6 s, a line step
about 70 ms, an instruction step about 60 ms.

### 7.4 Firmware of the ESP32 boards

**WiFi bridge** (`firmware/Z180WiFiBridge`, ESP32-C3 Super Mini): the WiFi networks are in `secrets.h`
(copy `secrets.example.h`; never committed): `WIFI_SSID`/`WIFI_PASSWORD`, and `WIFI_SSID_AUX`/
`WIFI_PASSWORD_AUX` used when the regular network does not connect within 12 s. Over its USB serial,
`?` shows the network, IP address, signal and byte counts, `p` checks the two reset pins. TCP port 2324
takes the commands `?`, `RESET`, `TEST` and `UNWIRED` (one line each; section 7.3). Build and flash with the Arduino CLI
(board `esp32:esp32:esp32c3:CDCOnBoot=cdc`).

**CYD display** (`firmware/Z180Display` 2.0, ESP32-2432S028R): draws the graphics frames of chapter 8 on
its 320 x 240 screen from its serial port (GPIO 35/22) or USB; built with TFT_eSPI and the CYD setup.

## 8. Graphics

### 8.1 The display

Programs draw on a 320 x 240 screen with 16-bit RGB565 colours (as the CYD), origin top left. They send
frames on a serial device:

```
08h  LEN  CMD  parameters...      LEN = 1 + number of parameter bytes, 16-bit values little endian
```

The frames are those of reference 9.12. Z180 Studio takes them out of the console stream and draws them
in the Display card; the text around them goes to the console as before. 08h is also Backspace: a frame
is only accepted when LEN fits the command, so SCM's backspace echo (08 20 08) stays text.

| Device | Where the frames go |
|---|---|
| 0 = console | SCM's current console: Z180 Studio's Display card (simulator, board over USB or WiFi) |
| 1 | SC126: serial A; aZ80: the ACIA, which is also the console |
| 2 | SC126 only: serial B (a WiFi bridge or the CYD there); in the simulator also the Display card |

The aZ80 draws with device 0, like the SC126; the graphics examples run unchanged (tested in the simulator). A
VDP card listening on the aZ80's serial line does not know these frames and shows them as characters; it has its
own commands (8.6).

### 8.2 From C

```
#include "scm.h"
#include "gfx.h"

int main(void)
{
    gfx_clear(GFX_NAVY);
    gfx_text(10, 8, "Hello Z180", GFX_YELLOW, GFX_NAVY, 2);
    gfx_fill_circle(160, 120, 40, GFX_GREEN);
    gfx_rect(100, 60, 120, 120, GFX_WHITE);
    return 0;
}
```

Including `gfx.h` is enough: Z180 Studio adds gfx.c to the build. The functions are in reference 9.13.

### 8.3 From assembler

```
            ld   hl,GFX_BLUE
            ld   (gfx_c),hl
            call GfxClear
            ld   hl,160
            ld   (gfx_x0),hl
            ld   hl,120
            ld   (gfx_y0),hl
            ld   hl,40
            ld   (gfx_x1),hl          ; radius
            ld   hl,GFX_YELLOW
            ld   (gfx_c),hl
            call GfxFillCircle
            ret
            include gfx.inc
```

The routines take their parameters from the variables of gfx.inc (reference 9.14).

### 8.4 Mouse

A program can ask for a click: `gfx_mouse(1)` in C, `GfxMouse` in assembler. Z180 Studio then shows the hand
cursor over the Display card and sends the next click as console input: the character 1Dh (`GFX_CLICK`), x as
3 and y as 2 hex digits. One request is answered with one click, so a click never arrives while the program
does something else; the program asks again when it wants the next one. `gfx_mouse(0)` takes the request back.

```
    char c;
    int16_t x, y;

    gfx_mouse(1);
    c = scm_getc();
    if (c == GFX_CLICK) {
        gfx_get_click(&x, &y);
        gfx_fill_circle(x, y, 5, GFX_RED);
    }
```

Typed keys arrive as before. Clicks need Z180 Studio and the console (device 0); the CYD ignores the request. Appendix
A.2 explains the details and shows a program with two buttons.

### 8.4a Buttons and complete pictures

**Button mode.** After `gfx_buttons(1)` the program gets the state of two buttons instead of clicks: one character
1Ch + 1 (A held) + 2 (B held), that is 1Ch to 1Fh, at every change. A held button is repeated every 100 ms and a
release is sent twice, so a lost character does no harm. A is the left mouse button or the Left key, B the right
ones, Space and Up are both. `gfx_buttons(0)` ends it.

**Complete pictures.** A picture of many frames would be seen while it is being drawn, and a moving object would
flicker. `gfx_show()` says that the picture is complete: from the first one on, the display shows only complete
pictures. A program that stops using it for 0.4 s gets the normal display again. The CYD draws at once.

`game.h` (9.14a) does both. On the SC126 it also clears a receive overrun of the serial port: when more characters
arrive than the Z180 can hold between two reads, the port would otherwise receive nothing more until a reset.

### 8.4b Paddle, dial, LED and sound

The MOUSE frame's parameter is a set of inputs: 1 the next click, 2 the buttons (both as before), 4 a paddle, 8 a dial;
`gfx_inputs(GFX_IN_BUTTONS | GFX_IN_PADDLE)` asks for two at once. Z180 Studio shows a slider under the display while a
program wants the paddle, and the mouse wheel over the display turns the dial; the HHB-Z180 handheld uses its poti and
its encoder. Their values arrive as console input:

- paddle: 0Eh and the value 00..FF as 2 hex digits,
- dial: 0Fh and the position modulo 256 as 2 hex digits,

as soon as the program asks, at every change and again every 0.5 s. The values are absolute, so a lost character does no
harm. A display without them - the CYD, Z180 Studio before 1.9 - never sends them, and an older game never asks.

The LED frame switches the display's LED (Studio: the lamp beside the display's title; the handheld: its LED button):
off, on, blinking slowly or fast. The SOUND frame plays a MIDI note (21..108, 69 = 440 Hz) as a square wave for a
time in ms, 0 = until the next one; note 0 is silence. The speaker button on the display switches Studio's sound off.

`game.h` reads paddle and dial for the game (`#define GAME_INPUTS` before the include, 9.14a) and sends LED and SOUND
frames only once the display has reported a paddle or a dial - older displays would show them as text. Lander and Safe
Cracker (4.6) use them.

### 8.5 Speed

Every byte goes through SCM's console output at 115200 baud (87 us per byte): a filled rectangle
(13 bytes) takes about 1.2 ms, a text of 20 characters about 2.6 ms. The example c/graphics sends
147 frames; on the SC126, over USB and over WiFi, the picture is identical to the simulator's. On the aZ80
the line is half as fast (57600 baud, 174 us per byte): about 2.3 ms and 5.2 ms.

### 8.6 The aZ80 VDP

The aZ80 VDP is a video card for the aZ80, designed and programmed by Frank Hellmann
(https://github.com/attraktorhh/aZ80_Computer): a Raspberry Pi Pico 2 with HDMI output, a USB keyboard and mouse, a
beeper, firmware "aZ80 VDP 1.9.9". For Z180 Studio the firmware was slightly modified as version 1.9.10 (8.6a,
Appendix A.10): corrections of some escape sequences, sprites with their own images, the mouse buttons, and programs
loaded from the card's flash at full speed. The changes have been sent to Frank Hellmann; the firmware is his and is
not part of Z180 Studio. It takes the PC's place on the aZ80's serial line (57600 baud) and is a
terminal: it shows what the computer sends on a monitor and sends what is typed on its keyboard. ANSI escape sequences
(ESC = 1Bh) set colours and the cursor, draw graphics, move sprites and play tones (reference 9.17).

**VDP mode.** The button **VDP** in the Display card's title switches the card to the VDP: the console of the selected
target - simulator or board, aZ80 or SC126 - is shown as the VDP would show it on the monitor:

- a graphics layer of 320 x 240 pixels with 256 palette colours, each pixel two screen pixels wide;
- 80 x 30 characters of text (40 x 30 with double width) in an 8 x 8 font over the graphics; text with background
  colour 0 is transparent;
- 63 sprites of 16 x 16 pixels on top (1.9.10: own images up to 24 x 24, 8.6a), which move on their own 60 times a second and bounce off the edges;
- the mouse pointer; the palette colours 248 to 255 cycle about 20 times a second.

The picture has 640 x 240 pixels and is shown with every line twice, 4:3 like on the monitor. In VDP mode graphics
frames (8.1) are not decoded - 08h is a backspace for the card - and the console tab shows the text without the escape
sequences. Tones and the bell are played as square waves (speaker button). Z180 Studio keeps the mode (`VdpMode`, 9.10).

**Firmware.** Next to the VDP button a button shows the firmware the card runs; a click switches between **1.9.9** as
delivered, quirks included, and **1.9.10** with the escape sequence fixes (8.6a). The choice takes effect with the next byte and is kept
(`VdpFirmware`, 9.10). Choose what is flashed on the card, so that the picture matches the monitor.

![VDP mode: the graphics page of the VDP demo, text over the graphics layer](images/vdp-graphics.png)

**Keyboard and mouse.** A click on the picture gives it the keyboard; the keys go to the computer as the card's
keyboard sends them: characters, Enter 0Dh, Backspace 08h, Tab 09h, Esc 1Bh, Del 7Fh, Ctrl+A..Z 01h..1Ah, the cursor
keys ESC[A, ESC[B, ESC[C, ESC[D and Home ESC[H; like the card, a held key is sent once (no repeat, and no message when
it is released). The console tab sends the same while VDP mode is on. The mouse over the
picture is the card's mouse: a program asks with ESC[9n and gets ESC[yyy;xxx;bbbR back (x 0..639, y 0..239, buttons
1 left, 2 right, 4 middle). The pointer is drawn when the program switches it on.

**From C**, `vdp.h` sends the sequences (reference 9.16); Z180 Studio adds vdp.c to the build:

```
#include "scm.h"
#include "vdp.h"

int main(void)
{
    vdp_clear();
    vdp_color(VDP_YELLOW);
    vdp_print("Hello VDP");
    vdp_move(160, 120);                  /* graphics cursor */
    vdp_fill_circle(40, VDP_RED);
    vdp_sprite_move(0, 300, 100);
    vdp_sprite_speed(0, 2, -1);
    vdp_sprite_show(0, 1);
    vdp_tone(440, 200);
    return 0;
}
```

From BASIC or assembler the sequences are plain text, for example `PRINT CHR$(27);"[1;100;100g";` moves the graphics
cursor. Numbers are decimal; spaces between them, as BASIC prints them, are ignored. The example c/vdp_demo shows
everything on four pages (keys 1 to 4, Q ends it).

![VDP mode: the text page of the VDP demo](images/vdp-text.png)

### 8.6a VDP compatibility

The emulation follows the firmware's source statement by statement, its peculiarities included, so that a program
looks the same in Z180 Studio and on the monitor. Version 1.9.9 behaves like this (1.9.10 below):

| Sequence | On the card (and in Z180 Studio) |
|---|---|
| ESC[H, ESC[;H | without numbers the cursor goes to row -1, column -1, outside the screen: the next 81 characters are not seen. Give the position: ESC[1;1H (`vdp_goto(0, 0)`) |
| ESC[nA, ESC[nD, ESC[nF | do not stop at the top or left edge: the cursor leaves the screen, text written there is not seen (a line feed brings the row back) |
| ESC[nd, ESC[nG | count from 0, not from 1 |
| ESC[10;w;h;cg, ESC[11;w;h;cg | the rectangle is cursor + w wide and cursor + h high; with the cursor at 0,0 it is w x h. `vdp_box` draws an exact outline |
| ESC[50;i;r;g;bm | the colour is stored in RGB565 where the palette holds RGB888: entry i shows red 0, green and blue from the RGB565 bytes |
| ESC[0m | attributes and background colour off, the text colour stays; one attribute per sequence (ESC[1;31m changes nothing) |
| ESC[7, ESC[8 | do nothing (digits are parameters); ESC[s and ESC[u save and restore the cursor |
| - | a minus sign is ignored; negative coordinates are sent as 16-bit values (65535 = -1), sprite speeds as 8-bit (255 = -1); vdp.h does this |
| ESC[c, ESC[=40h, ESC[=80h | reset the card: every sprite gets a random place and speed (hidden), palette and graphics are reset |
| ESC[80;63;..m | sprite 63 does not exist (0..62): the card writes past its table, Z180 Studio ignores it |

Where the firmware writes outside its buffers (cursor outside the screen, sprite 63), the emulation leaves the write
out; the card may show it somewhere or misbehave. Not emulated: the status and file manager windows (Win+Esc,
Win+Home), the start-up logo (the card clears the text 5 s after power-on), files from a USB stick and WAV playback, the
CR LF switch (Win+Enter) and the card's keyboard layouts (the PC's layout is used). The emulation assumes 60 frames per
second, the refresh rate of the card's HDMI picture, for the sprite speed and the colour cycling.

**Firmware 1.9.10** corrects these points (firmware button next to the VDP button, 8.6):

| Sequence | 1.9.10 |
|---|---|
| ESC[H, ESC[;H, ESC[0;0H | top left; a missing or 0 row or column counts as 1, too large values go to the last row or column |
| ESC[nA, ESC[nD, ESC[nF | stop at the top and left edge |
| ESC[nd, ESC[nG | count from 1, like ESC[H |
| ESC[10;w;h;cg, ESC[11;w;h;cg | w x h at the cursor (the graphics cursor still moves to the opposite corner) |
| ESC[50;i;r;g;bm | the colour r, g, b as asked for |
| ESC 7, ESC 8 | save and restore the cursor (without "["), like ESC[s and ESC[u |
| - | a minus sign makes the number negative: ESC[7;-20;10;37g, ESC[82;3;-2;1m; 65535 and 255 still work |
| 40 columns | scrolling clears the new bottom line (1.9.9 brings up text from the buffer's hidden part) |
| cursor | the blinking underline and bar are drawn in the cursor's row in 40 columns too |
| ESC[83..85 | own sprite images (below); 1.9.9 ignores the commands and shows the image bytes as text |
| ESC[9n | the buttons held now. 1.9.9 takes the buttons of the card's USB mouse only when one goes down: after the first click it reports that button as held until the card is reset, so a program sees no further click with the same button. This matters only with the VDP switch on "VDP"; with the switch on "PC", Z180 Studio answers ESC[9n with its own mouse |

Sprite 63 is refused (Z180 Studio ignores it with both versions). Unchanged in 1.9.10: ESC[0m keeps the text colour,
one attribute per sequence, ESC[c resets the card. A program that works on both versions sets positions with ESC[row;colH (`vdp_goto`), draws outlines
with `vdp_box` and sends negative numbers unsigned, as vdp.h does.

**Own sprite images (1.9.10).** On 1.9.9 every sprite shows the card's logo: the firmware has room for images of up
to 24 x 24 pixels, but no command to load them. 1.9.10 adds three:

| Sequence | Meaning |
|---|---|
| ESC[83;n;w;h;fm | size w x h (1..24) and flags; f = 1 "wide": every pixel two screen pixels wide, like the graphics, and the x of ESC[81 and ESC[82 counts graphics pixels (0..319) |
| ESC[84;n;fg;bgm + bytes | image with 1 bit a pixel, (w + 7) / 8 bytes a row, rows from the top, bit 7 left: set bits colour fg, the others colour bg, or clear when bg is not 0..255 (-1) |
| ESC[85;n;tm + bytes | image with 1 byte a pixel: w x h palette colours, rows from the top; colour t is clear |

The image bytes follow the `m` unchanged (any value, ESC too) and are counted; on the card a pause of more than
half a second ends an image early, so that a broken transfer does not swallow later text (Z180 Studio always waits
for all bytes). Set the size first, then load the image; a reset makes every sprite the 16 x 16 logo again. Without
"wide" a sprite is half as wide as the same bitmap on the graphics layer. In C: `vdp_sprite_size`, `vdp_sprite_bits`,
`vdp_sprite_pixels` and `vdp_version` to find out whether the card has them (9.16); the demo's sprite page (key 3)
shows wide balls and narrow gems when it finds 1.9.10.

### 8.6b Games on the VDP

![The games on the aZ80 VDP: Lander, Cave Glider, Tower, Orbit Hopper, Bit Catcher, Light Trail, Safe Cracker, Ice Rider, Signal Box, Lane Change, Spiral and Chess](images/vdp-games.png)

The games of 4.6 and the chess program (4.5) also run on the VDP card: File > Games (Ctrl+G), button **aZ80 VDP**, or File > Examples >
c\vdp_games. Each is the game of 4.6 with two other includes and a few positions changed, so the rules and the
points are the same:

```
#include "scm.h"
#include "vgfx.h"      /* gfx.h for the VDP: the same functions, sent as escape sequences */
#include "vgame.h"     /* game.h for the VDP: keyboard and mouse of the card */
```

**Controls.** The card's keyboard sends a key once when it is pressed, nothing while it is held and nothing when it is
released. A key is therefore a short press of a button (5 pictures, in Lander 12: half a second of an engine); a
mouse button is held as long as it is held:

| Button | Mouse | Keys | aZ80 joystick and buttons |
|---|---|---|---|
| A (left) | left button | a or Left | left |
| B (right) | right button | d or Right | right |
| both | middle button, or left and right | Space or Up | up, fire |

Q ends the game. For Cave Glider and Lander, which want a button held, the mouse is the better choice. Lander
takes only the mouse buttons (the two engines) and sounds on the card's beeper while an engine fires; moving the mouse
does nothing, since the same mouse gives the buttons (on the Display card the paddle slider is the throttle). In Safe
Cracker the mouse, moved left and right, turns the pointer like a dial (one number per 6 pixels). The press that
starts a game counts only once it is released, so it does not fire an engine or turn the rider.

**On the card and in Z180 Studio.** The game asks the card for the mouse with ESC[9n once per picture and reads the
answer together with the keys from the console. With VDP mode on (8.6), Z180 Studio is the card: the keys and clicks on
the picture and the answers to ESC[9n go to the target over the serial line, the simulator's or the board's, just as
the card sends them from its USB keyboard and mouse. On the board this needs the card's input switch set to serial,
so that the card does not send its own keyboard and mouse at the same time.

**Games from the card, without the PC (firmware 1.9.10).** The games and your own programs can be kept in the card's
flash and started from its file manager, with the switch SW2 staying on the card: 8.6d.

**Input on the aZ80.** The aZ80's serial port (a 6850 ACIA, polled, without handshake) holds one received byte. At
57600 baud the next one comes 174 µs later, so the card's answer to ESC[9n (about 12 bytes in a row) gets lost if the
program does not wait for it. For aZ80 C programs `scm_kbhit` and `scm_getc` therefore read the ACIA themselves: when a
byte is there, they take in the whole burst (up to 32 bytes, until 2 ms pass without a byte) and hand it out byte by
byte. The games and chess ask only while they are not drawing and then listen until the answer is complete. While a
game draws (a new slope in Ice Rider takes a few seconds), only the first byte that arrives is kept: a key may then
need a second press, and a cursor key that arrives then counts as nothing (a lone ESC no longer ends a game, Q does).

**What is different.** The card has its own palette of 256 colours: `vgfx_colour` takes the nearest one for each
RGB565 colour (a few shades differ). Text uses the card's text layer with 40 columns: 8 x 8 pixels per character,
one size for all (gfx_text's size is ignored); a text cell is used for the character at x, y when its middle
lies under the character's, and a filled rectangle over a text cell clears it. All bytes go over the serial line at
57600 baud as text, about 5700 bytes per second: a filled rectangle costs about 20 bytes, a line about 25. The games
send 500 to 2500 bytes per second, Lander's ground and the title screens take a moment longer. Sprites are drawn row by
row, and `vgfx_uncover` clears only what a moved sprite leaves free, so that nothing flickers. The firmware version is
found at the start (`vgfx_start`, with ESC[6n), so that rectangles have the right size on 1.9.9 and 1.9.10.

A picture lasts 40 ms (25 per second) as long as it sends less than about 200 bytes; a bigger one lasts as long as its
bytes take. Ice Rider's rider redrawn row by row is about 500 bytes, so on 1.9.9 the game runs at about 5 pictures per
second. On 1.9.10 three games use card sprites with their own images (8.6a): moving one is a single command of
about 15 bytes. Ice Rider's rider and trees (a new slope comes up at once instead of after about 2.5 s), Cave
Glider's glider and crystal, and Lander's ship are sprites, and these games run at full speed. On 1.9.9 they draw
as before. `vgfx_sprite` loads an image (the gfx_bitmap format, one colour, the rest clear), `vgfx_sprite_at`
shows the sprite at a place of the 320 x 240 graphics, `vgfx_sprite_hide` hides it; a program asks `vgfx_fixed`
first.

**Chess** on the VDP plays as in 4.5, with the left mouse button on the card's picture; the pointer is a cross. The
board has squares of 26 pixels, the panel 13 columns of text on the right with three rows of buttons. Under the board
are two lines of messages (the newest below: your moves, the computer's, errors) and the line you type, for example
`e2e4` and Enter; `help` and `moves` show their lists in the panel instead of the moves played, until the next move.
While the computer thinks, a key makes it play; mouse clicks wait. The engine is the same, level 3 on the aZ80. The
program does not use vgfx.c: with the engine and its tables there is no room for it below E900h, so the chess program
has a small VDP layer of its own with fixed palette colours (it ends at about E880h). Sprites would suit the pieces,
but firmware 1.9.9 has no command to load a sprite image: every sprite shows the card's logo (1.9.10 can, 8.6a). The pieces are drawn
as 24 x 24 bitmaps, about 300 bytes each; a whole board (New, Flip) is about 18 KB, 3 s at 57600 baud, a move
under a second.

**Own games** for the VDP are written as in 4.6 with these includes. Keep the pictures small: only what changes, no
full-screen redraw per picture; text positions in multiples of 8. Reference: 9.14b.

### 8.6c From the simulator to the real aZ80 with the VDP card

A program for the VDP is written and tried in the simulator first: system **aZ80 (Z80)**, target **simulator**, VDP mode
on (8.6). The Display card then shows what the monitor will show, and the mouse and keyboard on the picture are the
card's. The same program then runs on the real aZ80 with the card.

![The aZ80 with the VDP card on top: HDMI to the monitor (left), power and the serial USB cable to the PC (top), SW2 (right edge of the VDP card: left = PC, right = VDP), the USB hub with keyboard and mouse (right)](images/az80-vdp.jpg)

The VDP card sits on top of the aZ80. Its connectors: **HDMI** to the monitor (left), **power and serial** - the USB
cable to the PC (top), the **USB hub** with keyboard and mouse (right), and the switch **SW2** at the right edge of the
card: **left = PC, right = VDP**.

**SW2.** The VDP card's switch SW2 chooses who sends to the aZ80: on **PC** the USB adapter, that is Z180 Studio; on
**VDP** the card, with its USB keyboard and mouse. What the aZ80 sends always reaches both: the card shows it on the
monitor, and Z180 Studio shows it in its console and on the Display card. So Z180 Studio can load, start and debug
programs only with SW2 on PC; with SW2 on VDP it still shows the picture but its keys and clicks no longer reach the
aZ80.

**Once, before the first start:**

1. Plug the USB keyboard and a mouse into the card before it is switched on (the card does not see devices plugged
   in later). The card takes only "boot" mice: a simple mouse works, a gaming mouse may show as a joystick on the
   card's status screen (Win+Esc) and does nothing.
2. In Z180 Studio choose the system **aZ80 (Z80)**, the COM port of the aZ80's USB adapter and the target **aZ80
   board** (7.1a).
3. Switch VDP mode on and set the firmware button next to it to the firmware the card runs: **1.9.9** or **1.9.10**
   (the card shows its version at power-up). A game asks for the firmware when it starts, and with SW2 on PC Z180
   Studio answers: a wrong button makes rectangles far too large and the picture falls apart (10).

**Each time:**

1. Set **SW2 to PC** and press the aZ80's RESET button. The SCM banner appears on the monitor and in the console.
2. Start the program: File > Games, Play, or open it and Ctrl+F5 (start without debugging; F5 with breakpoints
   works too). Z180 Studio downloads it, checks it and starts it. A program of 40 KB takes about 40 s, chess about
   100 s.
3. With SW2 on PC, Z180 Studio is the card's keyboard and mouse: click on the Display card's picture and type, or use
   the mouse there.
4. To play with the card's own keyboard and mouse, set **SW2 to VDP** while the program runs. Nothing else changes:
   the program goes on and now gets its keys and mouse from the card.
5. End the program (Q in the games and in chess): SCM's prompt appears. Set **SW2 back to PC** before Z180 Studio
   loads the next program. If Z180 Studio gets no answer from SCM ("no answer", or it asks for the RESET button), SW2
   is probably still on VDP.

Back to the simulator: choose the target **simulator**; SW2 does not matter there.

### 8.6d Programs in the card's flash (firmware 1.9.10)

The card has 3 MB of flash for files and a file manager. With firmware 1.9.10 it sends an Intel HEX file from there
to SCM at full speed, so a game or your own program loads and starts with SW2 staying on **VDP**, without the PC. A
game takes about 40 KB; all twelve VDP games take about 530 KB.

**Making the files** (on the PC, in Z180 Studio):

- **File > VDP games for the card...** builds all VDP games for the aZ80 and writes them into a folder you choose:
  `BITS.HEX`, `CHESS.HEX`, `GLIDER.HEX`, `ICE.HEX` and so on.
- **Build > Card file for this program...** builds the open program for the aZ80 and saves it as a .hex file (the
  name of the source in capitals, at most 8 letters). It is started at its load address (8000h for C programs).

Each file holds an empty line, the program as Intel HEX records, and SCM's start command, for example `G 8000`.
Write the files to a USB stick (FAT), best directly into its top folder.

**Copying them into the card's flash:**

1. Switch the card off, plug the stick into the card's USB hub, and switch it on again.
2. Press **Win+Home**: the file manager opens. The left list is the card's flash, the right one the USB stick.
   Left and Right choose the list, Up and Down the file, Home goes to the top of the list.
3. In the right list, choose a file and press **C**: it is copied into the card's flash. Do this for each file.
   (C in the left list copies a file from the flash to the stick; **Del** deletes the chosen file.)
4. **Win+Home** closes the file manager. The files stay in the flash when the card is switched off; the stick can be
   removed.

**Starting a program from the flash:**

1. **SW2 on VDP**, and the aZ80 at SCM's prompt: press its RESET button, or end the running game with Q.
2. **Win+Home**, choose the file in the left list, press **Enter**. The file manager closes, the card sends the file
   (its beeper ticks), SCM loads it and starts it: about 8 s for a game, 13 s for chess.

If SCM answers "Bad command" or the program does not start, the aZ80 was not at the prompt (a game was still running
and took the file as keys): reset it and press Enter on the file again. Firmware 1.9.9 does not send .hex files.

## 9. Reference

### 9.1 Z180 instructions

The instructions the Z180 adds to the Z80 (SC126 only; build errors for the aZ80). States: Z180 clock states
without wait states.

| Name | Code | Description |
|---|---|---|
| `IN0` | ED 00+8r n, 12 states | `IN0 r,(n)`: read internal port n (upper address 00h) into r; flags S Z P, H=N=0. `IN0 (n)` (ED 30) only sets the flags |
| `OUT0` | ED 01+8r n, 13 states | `OUT0 (n),r`: write r to port n with upper address 00h - for the Z180's own registers |
| `TST` | ED 04+8r / ED 34 / ED 64 n | `TST r`, `TST (HL)`, `TST n`: A AND operand, only the flags (S Z P, H=1, N=C=0); 7 / 10 / 9 states |
| `TSTIO` | ED 74 n, 12 states | `TSTIO (n)`: the port in C (upper address 00h) AND n, only the flags |
| `MLT` | ED 4C/5C/6C/7C, 17 states | `MLT BC/DE/HL/SP`: high byte x low byte of the pair, 16-bit result in the pair; no flags |
| `OTIM` | ED 83, 14 states | (HL) to port C (upper 00h), HL+1, C+1, B-1; Z when B = 0, N = bit 7 of the data |
| `OTIMR` | ED 93, 16/14 states | OTIM repeated until B = 0 |
| `OTDM` | ED 8B, 14 states | (HL) to port C (upper 00h), HL-1, C-1, B-1 |
| `OTDMR` | ED 9B, 16/14 states | OTDM repeated until B = 0 |
| `SLP` | ED 76, 8 states | sleep until an interrupt or reset |

### 9.2 Z80 instructions

The Z80 instructions of both systems. The clock states in the table are the Z180's (SC126, undocumented
opcodes cause a TRAP). The aZ80's Z80 needs more states for most of them and runs at 3.6864 MHz (0.271 us per
state); the simulator counts Zilog's values:

- loads: `LD r,r'` 4, `LD r,n` 7, `LD r,(HL)` 7, `LD rr,nn` 10, `LD A,(nn)` 13, `LD HL,(nn)` 16,
  `LD r,(IX+d)` 19, `PUSH` 11, `POP` 10, `EX DE,HL` 4, `EXX` 4, `EX (SP),HL` 19, `LDIR` 21 (last 16)
- arithmetic: 8-bit with r 4, with n or (HL) 7, with (IX+d) 19; `INC r` 4, `INC (HL)` 11, `INC rr` 6,
  `ADD HL,rr` 11, `ADC HL,rr` 15, `NEG` 8, `DAA` 4
- shifts and bits: r 8, (HL) 15, `BIT b,(HL)` 12, (IX+d) 23, `BIT b,(IX+d)` 20, `RLCA` 4, `RRD` 18
- jumps: `JP` 10, `JP (HL)` 4, `JR` 12, `JR cc` 12 / 7, `DJNZ` 13 / 8, `CALL` 17 (not taken 10), `RET` 10,
  `RET cc` 11 / 5, `RST` 11, `RETI` 14
- input and output: `IN A,(n)` 11, `OUT (n),A` 11, `IN r,(C)` 12, `OUT (C),r` 12, `OTIR` 21 (last 16)

r = B C D E H L A, rr = BC DE HL SP, (HL) also (IX+d) and (IY+d).

| Name | Code | Description |
|---|---|---|
| `LD` | 40-7F, 06+8r n, 01+16p nn, ... | load: `LD r,r'` 4, `LD r,n` 6, `LD r,(HL)` 6, `LD (HL),r` 7, `LD rr,nn` 9, `LD A,(nn)` 12, `LD (nn),A` 13, `LD HL,(nn)` 15, `LD (nn),HL` 16, `LD r,(IX+d)` 14 states |
| `PUSH` | C5+16p, 11 states | push BC DE HL AF (IX, IY: 14) |
| `POP` | C1+16p, 9 states | pop BC DE HL AF (IX, IY: 12) |
| `EX` | EB, 08, E3 | `EX DE,HL` 3, `EX AF,AF'` 4, `EX (SP),HL` 16 states |
| `EXX` | D9, 3 states | exchange BC DE HL with the alternate set |
| `LDI` | ED A0, 12 states | (DE) = (HL), HL+1, DE+1, BC-1; P/V = BC not 0 |
| `LDIR` | ED B0, 14/12 states | LDI repeated until BC = 0 |
| `LDD` | ED A8, 12 states | (DE) = (HL), HL-1, DE-1, BC-1 |
| `LDDR` | ED B8, 14/12 states | LDD repeated until BC = 0 |
| `CPI` | ED A1, 12 states | compare A with (HL), HL+1, BC-1 |
| `CPIR` | ED B1, 14/12 states | CPI repeated until equal or BC = 0 |
| `CPD` | ED A9, 12 states | compare A with (HL), HL-1, BC-1 |
| `CPDR` | ED B9, 14/12 states | CPD repeated until equal or BC = 0 |
| `ADD` | 80+r, C6 n, 09+16p | `ADD A,r` 4, `ADD A,n` 6, `ADD A,(HL)` 6, `ADD HL,rr` 7 (IX/IY 10) states |
| `ADC` | 88+r, CE n, ED 4A+16p | add with carry: A 4/6, `ADC HL,rr` 10 states |
| `SUB` | 90+r, D6 n | subtract from A: 4 / 6 states |
| `SBC` | 98+r, DE n, ED 42+16p | subtract with carry: A 4/6, `SBC HL,rr` 10 states |
| `AND` | A0+r, E6 n | A AND operand; H=1: 4 / 6 states |
| `XOR` | A8+r, EE n | A XOR operand: 4 / 6 states |
| `OR` | B0+r, F6 n | A OR operand: 4 / 6 states |
| `CP` | B8+r, FE n | compare A with the operand (A - operand, only flags): 4 / 6 states |
| `INC` | 04+8r, 03+16p | `INC r` 4, `INC (HL)` 10, `INC rr` 4, `INC (IX+d)` 18 states |
| `DEC` | 05+8r, 0B+16p | `DEC r` 4, `DEC (HL)` 10, `DEC rr` 4 states |
| `DAA` | 27, 4 states | decimal adjust A after BCD add or subtract |
| `CPL` | 2F, 3 states | complement A |
| `NEG` | ED 44, 6 states | A = 0 - A |
| `CCF` | 3F, 3 states | complement carry |
| `SCF` | 37, 3 states | set carry |
| `NOP` | 00, 3 states | no operation |
| `HALT` | 76, 3 states | wait for an interrupt |
| `DI` | F3, 3 states | disable maskable interrupts |
| `EI` | FB, 3 states | enable maskable interrupts (after the next instruction) |
| `IM` | ED 46/56/5E, 6 states | interrupt mode 0, 1, 2 for INT0 |
| `RLCA` | 07, 3 states | rotate A left, bit 7 to carry |
| `RLA` | 17, 3 states | rotate A left through carry |
| `RRCA` | 0F, 3 states | rotate A right, bit 0 to carry |
| `RRA` | 1F, 3 states | rotate A right through carry |
| `RLC` | CB 00+r, 7 states | rotate left circular (HL: 13, IX+d: 19) |
| `RL` | CB 10+r, 7 states | rotate left through carry |
| `RRC` | CB 08+r, 7 states | rotate right circular |
| `RR` | CB 18+r, 7 states | rotate right through carry |
| `SLA` | CB 20+r, 7 states | shift left arithmetic |
| `SRA` | CB 28+r, 7 states | shift right arithmetic (bit 7 kept) |
| `SRL` | CB 38+r, 7 states | shift right logical |
| `RLD` | ED 6F, 16 states | rotate a BCD digit left between A and (HL) |
| `RRD` | ED 67, 16 states | rotate a BCD digit right between A and (HL) |
| `BIT` | CB 40+8b+r | test bit b: 6 states, (HL) 9, (IX+d) 15 |
| `SET` | CB C0+8b+r | set bit b: 7 states, (HL) 13, (IX+d) 19 |
| `RES` | CB 80+8b+r | reset bit b: 7 states, (HL) 13, (IX+d) 19 |
| `JP` | C3 nn, C2+8c nn, E9 | jump: 9 states; conditional 9 / 6 (not taken); `JP (HL)` 3 |
| `JR` | 18 e, 20+8c e | relative jump: 8 states; `JR NZ/Z/NC/C` 8 / 6 |
| `DJNZ` | 10 e | B-1, jump if not 0: 9 / 7 states |
| `CALL` | CD nn, C4+8c nn | call: 16 states; conditional 16 / 6 |
| `RET` | C9, C0+8c | return: 9 states; conditional 10 / 5 |
| `RETI` | ED 4D, 12 states | return from interrupt (Z80 peripherals end their service) |
| `RETN` | ED 45, 12 states | return from NMI (IEF1 = IEF2) |
| `RST` | C7+8n, 11 states | call 00h 08h ... 38h; RST 30h = SCM API, RST 28h = breakpoint |
| `IN` | DB n, ED 40+8r | `IN A,(n)` 9 (upper address A), `IN r,(C)` 9 (upper address B) |
| `OUT` | D3 n, ED 41+8r | `OUT (n),A` 10, `OUT (C),r` 10 states |
| `INI` | ED A2, 12 states | (HL) = port C, HL+1, B-1 |
| `INIR` | ED B2, 14/12 states | INI repeated until B = 0 |
| `IND` | ED AA, 12 states | (HL) = port C, HL-1, B-1 |
| `INDR` | ED BA, 14/12 states | IND repeated until B = 0 |
| `OUTI` | ED A3, 12 states | port C = (HL), HL+1, B-1 |
| `OTIR` | ED B3, 14/12 states | OUTI repeated until B = 0 |
| `OUTD` | ED AB, 12 states | port C = (HL), HL-1, B-1 |
| `OTDR` | ED BB, 14/12 states | OUTD repeated until B = 0 |

### 9.3 Z180 internal registers (SC126)

Under SCM at C0h-FFh (ICR = C0h); read and write them with IN0/OUT0, or `z180_in`/`z180_out` in C.

| Name | Code | Description |
|---|---|---|
| `CNTLA0` | C0h | ASCI0 control A: RE, TE, data format (SCM: 64h = 8N1, receiver and transmitter on) |
| `CNTLA1` | C1h | ASCI1 control A (serial B) |
| `CNTLB0` | C2h | ASCI0 control B: prescaler, divide ratio, speed (SCM: 115200); bit 5 reads /CTS0 |
| `CNTLB1` | C3h | ASCI1 control B |
| `STAT0` | C4h | ASCI0 status: RDRF (bit 7, byte received), OVRN, PE, FE, RIE, DCD0, TDRE (bit 1, ready to send), TIE |
| `STAT1` | C5h | ASCI1 status |
| `TDR0` | C6h | ASCI0 transmit data |
| `TDR1` | C7h | ASCI1 transmit data |
| `RDR0` | C8h | ASCI0 receive data (4-byte FIFO) |
| `RDR1` | C9h | ASCI1 receive data |
| `CNTR` | CAh | CSI/O control and status |
| `TRDR` | CBh | CSI/O data |
| `TMDR0` | CCh/CDh | PRT0 counter (low, high); counts down at phi/20 |
| `RLDR0` | CEh/CFh | PRT0 reload value |
| `TCR` | D0h | timer control: TIF1 TIF0 (bit 7/6, cleared by reading TCR then TMDR), TIE1 TIE0, TDE1 TDE0 |
| `ASEXT0` | D2h | ASCI0 extension (SCM: 60h) |
| `ASEXT1` | D3h | ASCI1 extension |
| `TMDR1` | D4h/D5h | PRT1 counter |
| `RLDR1` | D6h/D7h | PRT1 reload value |
| `FRC` | D8h | free running counter (phi/10) |
| `ASTC0` | DAh/DBh | ASCI0 time constant (baud rate generator mode) |
| `ASTC1` | DCh/DDh | ASCI1 time constant |
| `CMR` | DEh | clock multiplier (bit 7: x2) |
| `CCR` | DFh | CPU control (bit 7: phi = XTAL instead of XTAL/2; SCM sets it) |
| `DCNTL` | F2h | wait states: bits 7-6 memory, 5-4 I/O (SCM: 30h = no memory waits) |
| `IL` | F3h | interrupt vector low (bits 7-5) for the Z180's own interrupts |
| `ITC` | F4h | INT/TRAP control: TRAP (bit 7, set by an undefined opcode), UFO, ITE2-ITE0 |
| `RCR` | F6h | refresh control (SCM: refresh off) |
| `CBR` | F8h | MMU common base (SCM: 80h) |
| `BBR` | F9h | MMU bank base (SCM: 00h) |
| `CBAR` | FAh | MMU common/bank areas (SCM: 80h) |
| `OMCR` | FEh | operation mode control |
| `ICR` | FFh | I/O base (SCM: C0h) |

### 9.4 Ports of the SC126 system

| Name | Code | Description |
|---|---|---|
| `LEDS` | 0Dh | 8 diagnostic LEDs (write) |
| `RTC/SPI` | 0Ch | DS1302 clock and SD card SPI latch (not modelled in the simulator) |
| `PIO_A_DATA` | 68h | SC717 PIO port A data |
| `PIO_B_DATA` | 69h | SC717 PIO port B data |
| `PIO_A_CTRL` | 6Ah | PIO port A control: mode (xF: 0Fh output, 4Fh input, 8Fh bidirectional, CFh bit mode + I/O mask), interrupt control (x7), vector (bit 0 = 0) |
| `PIO_B_CTRL` | 6Bh | PIO port B control |
| `CTC_0` | 88h | SC718 CTC channel 0: control word (bit 0 = 1: interrupt, counter/timer, prescaler 16/256, time constant follows, reset), time constant, vector (channel 0); reading gives the counter |
| `CTC_1` | 89h | CTC channel 1 |
| `CTC_2` | 8Ah | CTC channel 2 |
| `CTC_3` | 8Bh | CTC channel 3 |

### 9.4a Ports of the aZ80 system

| Name | Code | Description |
|---|---|---|
| `LEDS` | 00h | Digital I/O card: 8 LEDs (write); the card decodes 0000xx00, so 04h, 08h and 0Ch work too |
| `BUTTONS` | 00h | Digital I/O card: buttons and joystick (read, 1 = pressed) |
| `ACIA control` | 80h | 6850 ACIA: control (write; SCM uses 16h = /64, 8N1, RTS low, no interrupts) and status (read: bit 0 RDRF, bit 1 TDRE, bit 7 IRQ); decoded 10xxxxx0 |
| `ACIA data` | 81h | 6850 ACIA: received byte (read), byte to send (write) |

### 9.5 SCM commands

SCM 1.3.1 of the SC126. SCM 1.0.0 of the aZ80 has the same commands except `BASIC`, `WBASIC` and `CPM`.

| Name | Code | Description |
|---|---|---|
| `A` | A [addr] | assemble (Z80 mnemonics) into memory |
| `B` | B [addr] | set or clear SCM's one breakpoint (RST 28h) |
| `D` | D [addr] | disassemble |
| `E` | E [addr] | edit memory |
| `F` | F [name] | show or change flags |
| `G` | G [addr] | go: run from addr, or continue after a breakpoint with the saved registers |
| `I` | I port | read a port and show the byte |
| `M` | M [addr] | memory display, 128 bytes; Enter shows more, Esc ends |
| `O` | O port data | write a byte to a port |
| `R` | R [name] | show the registers (two lines); `R HL` asks for a new value |
| `S` | S [addr] | single step: shows the registers, Enter executes one instruction, Esc ends |
| `BAUD` | BAUD device rate | baud rate of device 1 to 6 (rate code 1 = 230400, 2 = 115200, 3 = 57600, or the first digits) |
| `CONSOLE` | CONSOLE device | console device: SC126 1 = serial A, 2 = serial B; aZ80 only 1 = ACIA (2 loses the console until RESET) |
| `FILL` | FILL start end byte | fill memory |
| `API` | API fn [A] [DE] | call an API function |
| `DEVICES` | DEVICES | list the devices and which were detected |
| `DIR` | DIR | list the ROM files |
| `HELP` | HELP or ? | commands and version (SC126: Configuration S6 20221016, Monitor 1.3.1, SCZ180 BIOS 1.3.1; aZ80: Version 1.0.0 configuration R1) |
| `RESET` | RESET | restart the system (the SC126's console is then serial A) |
| `BASIC` | BASIC | SC126: Grant Searle's Microsoft BASIC from the ROM |
| `WBASIC` | WBASIC | SC126: warm start BASIC (keeps the program) |
| `CPM` | CPM | SC126: load CP/M from a compact flash card |
| `:` | :LLAAAATT... | an Intel HEX record: loads into memory; the end record answers "Ready" |

### 9.6 SCM API (RST 30h)

Function number in C, call with `RST 30h`. AF BC DE HL may change; IX IY and the alternate registers are
kept.

| Name | Code | Description |
|---|---|---|
| `API 00h` | system reset | A = 0 cold start, 1 warm start |
| `API 01h` | input character | waits for a character from the console; returns A |
| `API 02h` | output character | A = character to the console; waits until sent. 05h is a new line (CR LF) |
| `API 03h` | input status | NZ if a character is waiting |
| `API 04h` | input line | DE = buffer, A = size; returns the line, A = length |
| `API 05h` | input line default | input line with the default buffer; returns DE |
| `API 06h` | output line | DE = zero-terminated string to the console |
| `API 07h` | output new line | CR LF |
| `API 08h` | get version details | D E A = monitor version, B C = configuration, HL = hardware |
| `API 09h` | claim jump table entry | A = entry, DE = new address |
| `API 0Ah` | delay | DE = milliseconds (exact on the SC126; twice as long on the aZ80) |
| `API 0Bh` | output embedded message | the zero-terminated string after the RST |
| `API 0Ch` | read jump table entry | A = entry; returns DE |
| `API 0Dh` | select console device | A = device for input and output |
| `API 0Eh` | select console input device | A = device |
| `API 0Fh` | select console output device | A = device |
| `API 10h` | input from a device | E = device; NZ and A = character if one came |
| `API 11h` | output to a device | A = character, E = device; Z if the device was busy (try again) |
| `API 12h` | poll idle events | |
| `API 13h` | configure idle events | A = event mode |
| `API 14h` | timer 1 event set up | A = period, DE = handler |
| `API 15h` | timer 2 event set up | A = period, DE = handler |
| `API 16h` | timer 3 event set up | A = period, DE = handler |
| `API 17h` | output port initialise | A = port address |
| `API 18h` | write to output port | A = byte |
| `API 19h` | read from output port | returns A |
| `API 1Ah` | test output port bit | A = bit; Z if low |
| `API 1Bh` | set output port bit | A = bit |
| `API 1Ch` | clear output port bit | A = bit |
| `API 1Dh` | invert output port bit | A = bit |
| `API 1Eh` | input port initialise | A = port address |
| `API 1Fh` | read from input port | returns A |
| `API 20h` | test input port bit | A = bit; Z if low |
| `API 21h` | set baud rate | A = device, E = rate code |
| `API 22h` | execute command line | DE = command line |
| `API 23h` | get pointer to command line | returns DE |
| `API 24h` | skip delimiter | in the command line |
| `API 25h` | skip non-delimiters | in the command line |
| `API 26h` | get hexadecimal parameter | from the command line; returns DE |
| `API 27h` | get console device numbers | returns D = input, E = output device |
| `API 28h` | get top of free memory | returns DE |
| `API 29h` | set top of free memory | DE = top |

### 9.7 C runtime (scm.h)

| Name | Code | Description |
|---|---|---|
| `scm_delay` | void scm_delay(uint16_t ms) | wait ms milliseconds (SCM API 0Ah); on the aZ80 twice as long, pass half the time |
| `scm_putc` | void scm_putc(char c) | character to the console (API 02h); 05h is a new line |
| `scm_put_raw` | void scm_put_raw(uint8_t b) | any byte to the console, 05h as well (binary data) |
| `scm_getc` | char scm_getc(void) | wait for a character from the console (API 01h; on the aZ80 the ACIA directly, burst-buffered, 8.6b) |
| `scm_kbhit` | uint8_t scm_kbhit(void) | 1 if a character is waiting (API 03h; aZ80 as scm_getc) |
| `scm_set_baud` | void scm_set_baud(uint8_t device, uint8_t rate) | baud rate of a serial device (API 21h) |
| `scm_putc_dev` | void scm_putc_dev(uint8_t device, char c) | character to a device, waits while it is busy (API 11h) |
| `z180_in` | uint8_t z180_in(uint8_t reg) | SC126: read Z180 register C0h + reg |
| `z180_out` | void z180_out(uint8_t reg, uint8_t value) | SC126: write Z180 register C0h + reg |
| `printf` | printf, puts, putchar, getchar, getk | z88dk's classic library on SCM's console ('\n' sent as CR LF) |
| `__sfr` | __sfr __at 0x40 MYPORT; | declares an external port: `MYPORT = 5;` writes, `x = MYPORT;` reads (OUT/IN) |
| `SCM_SYSTEM` | "Z180" / "aZ80 (Z80)" | name of the selected system (`__SC126__` or `__AZ80__` is defined by the build) |
| `BUTTONS` | __sfr __at 0x00 BUTTONS; | aZ80: buttons and joystick of the Digital I/O card (read, 1 = pressed); `LEDS` is port 00h there |

### 9.8 Build settings (C)

| Name | Code | Description |
|---|---|---|
| `zcc` | +z80 -clib=classic -compiler=sdcc | z88dk with SDCC and the classic library, plain Z80 code |
| `CRT_ORG_CODE` | 0x8000 | load and start address |
| `CRT_MODEL` | 0 | code, data and variables in one RAM image |
| `CRT_ON_EXIT` | 0x10002 | main() returning goes back to SCM |
| `zmac` | --z180 | assembler with the Z180 instructions (SC126); `-z` = Z80 only (aZ80); the .bds file gives the line map |
| `-D` | __SC126__ / __AZ80__ | the selected system, for `#ifdef` in C |

### 9.9 Debugger stops

| Name | Code | Description |
|---|---|---|
| `Breakpoint` | F9 | the CPU reached a breakpoint |
| `Program entry` | F11 | stopped at the first instruction of the program |
| `Stopped` | F10, F11 | a step ended |
| `Paused` | F6 | paused (simulator) |
| `TRAP` | Z180 | (SC126 only) an undefined opcode: the Z180 stacks PC and restarts at 0000h (simulator: stops there; board: SCM restarts) |
| `Exited` | board | the program returned to the SCM prompt |

### 9.10 Settings

| Name | Code | Description |
|---|---|---|
| `ToolchainRoot` | folder | own toolchain folder with zmac and z88dk; empty: the bundled one (section 2) |
| `System` | SC126 | the selected system: SC126 or aZ80 |
| `BoardPort` | COM port or host | SC126 port box: COM port of the USB adapter, or the WiFi bridge |
| `Az80Port` | COM port | aZ80 port box: COM port of its USB adapter |
| `WifiHost` | z180.local | the WiFi bridge, offered in the port list |
| `ResetPort` | COM port | USB adapter used for reset and CONSOLE 2 over WiFi (bridge on serial B; set it when the adapter has another number) |
| `ManualFolder` | folder | where F1 writes and opens the manual; empty: next to the settings file |
| `VdpMode` | false | the Display card emulates the aZ80 VDP (8.6) |
| `VdpFirmware` | 1.9.9 | emulated VDP firmware: 1.9.9 or 1.9.10 (8.6a) |

### 9.11 zmac directives

| Name | Code | Description |
|---|---|---|
| `.ORG` | .ORG 8000h | address of the following code |
| `.EQU` | name .EQU value | constant |
| `.DB` | .DB 1,2,"text" | bytes and strings |
| `.DW` | .DW 1234h,label | 16-bit words |
| `.DS` | .DS 16 | reserve bytes |
| `include` | include file | insert a file (program folder, then the library folder) |
| `MACRO` | name MACRO args ... ENDM | macro |
| `IF` | IF expr ... ELSE ... ENDIF | conditional assembly |
| `hex` | 0FFh, 0xFF, $FF | hexadecimal numbers (a leading digit before h) |

### 9.12 Graphics frames

Each frame: 08h, LEN (1 + parameter bytes), the command, the parameters (16-bit little endian, colours
RGB565).

| Name | Code | Description |
|---|---|---|
| `SHIP` | 01h x | 2024 demo: the ship at x (one byte), y = 200 |
| `CLEAR` | 10h c | fill the screen with colour c |
| `PIXEL` | 11h x y c | one pixel |
| `LINE` | 12h x0 y0 x1 y1 c | line |
| `RECT` | 13h x y w h c | rectangle outline |
| `FILLRECT` | 14h x y w h c | filled rectangle |
| `CIRCLE` | 15h x y r c | circle outline |
| `FILLCIRCLE` | 16h x y r c | filled circle |
| `TRIANGLE` | 17h x0 y0 x1 y1 x2 y2 c | triangle outline |
| `FILLTRIANGLE` | 18h x0 y0 x1 y1 x2 y2 c | filled triangle |
| `TEXT` | 19h x y fg bg size text | text in the 5x7 font, cell 6 x 8 times size; fg = bg: transparent |
| `BITMAP` | 1Ah x y w(1) h(1) fg bg bits | 1 bit per pixel, MSB left, rows padded to whole bytes; fg = bg: transparent |
| `MOUSE` | 1Bh mask(1) | the inputs wanted, a set: 1 the next click on the display as console input (1Dh, x as 3 and y as 2 hex digits); 2 button mode, 1Ch + buttons held (1 = A, 2 = B) at every change; 4 paddle, 0Eh + 2 hex digits; 8 dial, 0Fh + position modulo 256 as 2 hex digits (8.4b); 0: off |
| `SHOW` | 1Ch | the picture is complete: show it now; without it for 0.4 s the display shows every frame at once |
| `LED` | 1Dh state(1) | the display's LED: 0 off, 1 on, 2 blinks slowly, 3 blinks fast (8.4b) |
| `SOUND` | 1Eh note(1) ms | MIDI note 21..108 as a square wave for ms (0 = until the next SOUND); note 0 = silence (8.4b) |

### 9.13 Graphics in C (gfx.h)

| Name | Code | Description |
|---|---|---|
| `gfx_device` | void gfx_device(uint8_t device) | GFX_CONSOLE (0, default), GFX_SERIAL_A (1), GFX_SERIAL_B (2, SC126 only) |
| `gfx_clear` | void gfx_clear(uint16_t color) | CLEAR |
| `gfx_pixel` | gfx_pixel(x, y, color) | PIXEL |
| `gfx_line` | gfx_line(x0, y0, x1, y1, color) | LINE |
| `gfx_rect` | gfx_rect(x, y, w, h, color) | RECT |
| `gfx_fill_rect` | gfx_fill_rect(x, y, w, h, color) | FILLRECT |
| `gfx_circle` | gfx_circle(x, y, r, color) | CIRCLE |
| `gfx_fill_circle` | gfx_fill_circle(x, y, r, color) | FILLCIRCLE |
| `gfx_triangle` | gfx_triangle(x0, y0, x1, y1, x2, y2, color) | TRIANGLE |
| `gfx_fill_triangle` | gfx_fill_triangle(x0, y0, x1, y1, x2, y2, color) | FILLTRIANGLE |
| `gfx_text` | gfx_text(x, y, text, fg, bg, size) | TEXT (up to 240 characters) |
| `gfx_bitmap` | gfx_bitmap(x, y, w, h, bits, fg, bg) | BITMAP (w * h / 8 up to 244 bytes) |
| `gfx_mouse` | gfx_mouse(on) | MOUSE: 1 asks for the next click (8.4) |
| `gfx_get_click` | gfx_get_click(&x, &y) | the position, after GFX_CLICK was read with scm_getc |
| `gfx_buttons` | gfx_buttons(on) | button mode: the input contains GFX_BUTTONS + 1 (A) + 2 (B) at every change (8.4a) |
| `gfx_inputs` | gfx_inputs(mask) | MOUSE with a set: GFX_IN_CLICK, GFX_IN_BUTTONS, GFX_IN_PADDLE, GFX_IN_DIAL; 0 = off (8.4b) |
| `gfx_led` | gfx_led(state) | LED: GFX_LED_OFF, GFX_LED_ON, GFX_LED_SLOW, GFX_LED_FAST |
| `gfx_sound` | gfx_sound(note, ms) | SOUND: MIDI note for ms, 0 = until the next; note 0 = silence |
| `GFX_PADDLE` | GFX_PADDLE GFX_DIAL | the input characters 0Eh and 0Fh before 2 hex digits (game.h reads them) |
| `gfx_show` | gfx_show() | SHOW: the picture is complete |
| `gfx_count` | extern uint16_t gfx_count | bytes sent so far |
| `GFX_RGB` | GFX_RGB(r, g, b) | RGB565 colour from 8-bit components |
| `GFX_BLACK` | GFX_BLACK GFX_WHITE GFX_RED ... | colours: BLACK WHITE RED GREEN BLUE YELLOW CYAN MAGENTA ORANGE GREY DARKGREY NAVY |

### 9.14 Graphics in assembler (gfx.inc)

| Name | Code | Description |
|---|---|---|
| `GfxClear` | gfx_c | CLEAR |
| `GfxPixel` | gfx_x0 gfx_y0 gfx_c | PIXEL |
| `GfxLine` | gfx_x0 gfx_y0 gfx_x1 gfx_y1 gfx_c | LINE |
| `GfxRect` | gfx_x0 gfx_y0 gfx_x1 (w) gfx_y1 (h) gfx_c | RECT |
| `GfxFillRect` | as GfxRect | FILLRECT |
| `GfxCircle` | gfx_x0 gfx_y0 gfx_x1 (r) gfx_c | CIRCLE |
| `GfxFillCircle` | as GfxCircle | FILLCIRCLE |
| `GfxTriangle` | gfx_x0 ... gfx_y2 gfx_c | TRIANGLE |
| `GfxFillTriangle` | as GfxTriangle | FILLTRIANGLE |
| `GfxText` | HL = text; gfx_x0 gfx_y0 gfx_c gfx_bg gfx_size | TEXT (zero-terminated) |
| `GfxMouse` | A = 1, 2 or 0 | MOUSE: click, button mode, off (8.4, 8.4a) |
| `GfxShow` | no parameters | SHOW (8.4a) |
| `GfxPut` | A = byte | one byte to gfx_dev (0 = console, 1 = serial A, 2 = serial B) |
| `gfx_dev` | .DB 0 | output device of the graphics routines |

### 9.14a Games (game.h)

For one C file with `scm.h`, `gfx.h` and `game.h`; see 4.6. `#define GAME_MS` before the include changes the time of
a picture. On the aZ80, which has no timer, the waiting time is calculated from the bytes sent and `GAME_WORK`, the time
in ms the program itself needs for a picture.

| Name | Code | Description |
|---|---|---|
| `GAME_INPUTS` | #define GAME_INPUTS (GFX_IN_BUTTONS \| GFX_IN_PADDLE) | before the include: the inputs asked for (default the buttons) |
| `game_start` | game_start() | timer, inputs (button mode) |
| `game_end` | game_end() | inputs off, sound off, black display |
| `game_frame` | game_frame() | shows the picture, waits until it has lasted GAME_MS (40 ms), reads the buttons |
| `game_held` | uint8_t game_held | buttons held: GAME_A, GAME_B, GAME_BOTH |
| `game_pressed` | uint8_t game_pressed | buttons pressed since the last picture |
| `game_quit` | uint8_t game_quit | Q was typed |
| `game_paddle` | uint8_t game_paddle | the paddle 0..255, once `game_paddled` is set |
| `game_dial` | int8_t game_dial | steps of the dial in the last picture, once `game_dialed` is set |
| `game_extras` | uint8_t game_extras | the display has reported a paddle or a dial: it knows LED and SOUND |
| `game_led` | game_led(state) | gfx_led on a display that knows it |
| `game_sound` | game_sound(note, ms) | gfx_sound on a display that knows it |
| `game_poll` | game_poll() | reads the input now (in long calculations) |
| `game_wait` | game_wait(frames) | that many pictures |
| `game_button` | uint8_t game_button() | waits for a new press; 0 = the player leaves |
| `game_title` | uint8_t game_title(name, line1, line2) | title screen, waits for a press; 0 = the player leaves |
| `game_random` | uint16_t game_random() | 16-bit random number |
| `game_dice` | uint8_t game_dice(n) | 0 to n - 1 |
| `game_number` | game_number(x, y, n, fg, bg) | number with 5 places |
| `game_centre` | game_centre(y, text, fg, bg, size) | text in the middle of the line |

### 9.14b Games on the VDP (vgfx.h, vgame.h)

`vgfx.h` has the functions and colours of `gfx.h` (9.13) for the aZ80 VDP; Z180 Studio adds vgfx.c to the build.
`vgame.h` has the names of `game.h` (9.14a); see 8.6b. Differences and additions:

| Name | Code | Description |
|---|---|---|
| `vgfx_start` | vgfx_start() | resets the card to 40 columns without cursor and finds the firmware (game_start calls it) |
| `vgfx_end` | vgfx_end() | tone off, 80 columns, cursor on (game_end calls it) |
| `vgfx_fixed` | uint8_t vgfx_fixed | 1 = firmware 1.9.10 found, 0 = 1.9.9 |
| `vgfx_colour` | uint8_t vgfx_colour(color) | the palette index nearest to an RGB565 colour (remembers the last 24) |
| `vgfx_uncover` | vgfx_uncover(ox, oy, nx, ny, w, h, color) | fills what a w x h sprite moved from ox, oy to nx, ny leaves free |
| `vgfx_sprite` | vgfx_sprite(n, w, h, bits, color) | 1.9.10: card sprite n (0..62, higher over lower) gets a w x h image (1..24, gfx_bitmap format): set bits in color, the rest clear, pixels as wide as the graphics; hidden |
| `vgfx_sprite_at` | vgfx_sprite_at(n, x, y) | 1.9.10: shows sprite n with its upper left corner at x, y of the graphics (ESC[81, about 15 bytes) |
| `vgfx_sprite_hide` | vgfx_sprite_hide(n) | 1.9.10: hides sprite n |
| `gfx_text` | gfx_text(x, y, text, fg, bg, size) | the text layer: column (x + 4) / 8, row (y + 4) / 8; size ignored; fg = bg: transparent |
| `gfx_bitmap` | gfx_bitmap(x, y, w, h, bits, fg, bg) | row by row; fg = bg: only the set pixels |
| `gfx_sound` | gfx_sound(note, ms) | the card's tone (ESC[f;msN), note 0 = off |
| `gfx_led`, `gfx_inputs`, `gfx_show`, `gfx_device` | | do nothing |
| `game_digits` | game_digits(x, y, n, digits, fg, bg) | number in that many characters (game_number: 5) |
| `game_centre` | game_centre(y, text, fg, bg, size) | text in the middle of the 40 columns |
| `game_title` | uint8_t game_title(name, line1, line2) | title screen; a line longer than 40 characters is split in two |
| `game_paddle` | uint8_t game_paddle | the mouse x as 0..255, once `game_paddled` is set (the mouse has moved) |
| `game_dial` | int8_t game_dial | mouse steps of `GAME_DIAL_PIXELS` (6) left and right, once `game_dialed` is set |
| `game_extras` | uint8_t game_extras | 1: the card has a beeper (game_sound plays), no LED |
| `GAME_TAP` | #define GAME_TAP 5 | pictures that a key counts as held |

### 9.15 Keys

| Name | Code | Description |
|---|---|---|
| `F1` | manual | open this manual (PDF) |
| `F2` | help | the help window, on the word at the cursor |
| `F5` | run | start, or continue after a stop |
| `Ctrl+F5` | run | start without breakpoints |
| `Shift+F5` | reset | reset the selected computer: SCM restarts |
| `F6` | pause | pause the simulator |
| `F7` | build | build the program |
| `F9` | breakpoint | breakpoint on the cursor line |
| `F10` | step over | step over (line or instruction) |
| `Ctrl+F10` | run to cursor | run to the cursor line |
| `F11` | step into | step into; with no program stopped: start and stop at entry |
| `Shift+F11` | step out | run until the function returns |
| `Ctrl+S` | save | save; Ctrl+Shift+S saves all |
| `Ctrl+O` | open | open a file |
| `Ctrl+N` | new | new C program |
| `Ctrl+G` | games | the list of games (4.4) |
| `Ctrl+W` | close | close the tab |

### 9.16 aZ80 VDP in C (vdp.h)

For programs that use the aZ80 VDP (8.6). Colours are palette indices 0..255 (`VDP_BLACK` .. `VDP_WHITE` = 0..7),
graphics coordinates 0..319 x 0..239, sprite and mouse coordinates 0..639 x 0..239.

| Name | Code | Description |
|---|---|---|
| `vdp_print` | vdp_print(text) | text at the cursor |
| `vdp_putc` | vdp_putc(c) | one byte, unchanged |
| `vdp_number` | vdp_number(n) | n (0..65535) in decimal |
| `vdp_clear` | vdp_clear() | clears the text, cursor top left (ESC[2J) |
| `vdp_goto` | vdp_goto(column, row) | text cursor, 0-based (ESC[row+1;column+1H) |
| `vdp_clear_line` | vdp_clear_line() | from the cursor to the end of the line (ESC[K) |
| `vdp_color` | vdp_color(fg) | text colour (ESC[38;5;n m) |
| `vdp_background` | vdp_background(bg) | text background, 0 = transparent (ESC[48;5;n m) |
| `vdp_normal` | vdp_normal() | attributes and background off (ESC[0m) |
| `vdp_reverse` | vdp_reverse() | reverse text (ESC[7m) |
| `vdp_blink` | vdp_blink() | blinking text (ESC[5m) |
| `vdp_scroll` | vdp_scroll(lines) | scrolls the text up (ESC[nS) |
| `vdp_cursor` | vdp_cursor(shape) | 0 off, 1/2 block, 3/4 underline, 5/6 bar; odd = blinking (ESC[n q) |
| `vdp_columns` | vdp_columns(40 or 80) | text width; resets the card (ESC[=40h, ESC[=80h) |
| `vdp_reset` | vdp_reset() | resets text, graphics, palette and sprites (ESC[c) |
| `vdp_palette` | vdp_palette(index, r, g, b) | palette entry (ESC[50;i;r;g;bm, see 8.6a) |
| `vdp_screen_color` | vdp_screen_color(c) | colour of vdp_gfx_clear (ESC[49;5;n m) |
| `vdp_gfx_clear` | vdp_gfx_clear() | fills the graphics layer, graphics cursor to 0,0 (ESC[99g) |
| `vdp_move` | vdp_move(x, y) | graphics cursor (ESC[1;x;yg) |
| `vdp_move_rel` | vdp_move_rel(dx, dy) | graphics cursor by dx, dy (ESC[2;dx;dyg) |
| `vdp_plot` | vdp_plot(x, y, c) | one pixel (ESC[4;x;y;cg) |
| `vdp_line_to` | vdp_line_to(x, y, c) | line from the graphics cursor, which moves to x, y (ESC[6;x;y;cg) |
| `vdp_line_rel` | vdp_line_rel(dx, dy, c) | line by dx, dy (ESC[7;dx;dy;cg) |
| `vdp_rect` | vdp_rect(w, h, c) | rectangle at the graphics cursor (ESC[10;w;h;cg, see 8.6a) |
| `vdp_fill_rect` | vdp_fill_rect(w, h, c) | filled rectangle (ESC[11;w;h;cg, see 8.6a) |
| `vdp_box` | vdp_box(x, y, w, h, c) | exact rectangle outline from four lines |
| `vdp_circle` | vdp_circle(r, c) | circle around the graphics cursor (ESC[20;r;cg) |
| `vdp_fill_circle` | vdp_fill_circle(r, c) | filled circle (ESC[21;r;cg) |
| `vdp_sprite_show` | vdp_sprite_show(n, on) | sprite 0..62 on or off (ESC[80;n;1m) |
| `vdp_sprite_move` | vdp_sprite_move(n, x, y) | sprite position (ESC[81;n;x;ym) |
| `vdp_sprite_speed` | vdp_sprite_speed(n, dx, dy) | pixels per frame, -128..127 (ESC[82;n;dx;dym) |
| `vdp_sprite_size` | vdp_sprite_size(n, w, h, flags) | 1.9.10: size 1..24 x 1..24, flags VDP_SPRITE_WIDE or 0 (ESC[83;n;w;h;fm) |
| `vdp_sprite_bits` | vdp_sprite_bits(n, w, h, bits, fg, bg) | 1.9.10: image with 1 bit a pixel (gfx_bitmap format), bg VDP_CLEAR = clear (ESC[84) |
| `vdp_sprite_pixels` | vdp_sprite_pixels(n, w, h, pixels, clear) | 1.9.10: image with 1 byte a pixel, colour clear is clear (ESC[85) |
| `vdp_tone` | vdp_tone(hz, ms) | square wave on the beeper; ms 0 = until the next, hz 0 = off (ESC[hz;msN) |
| `vdp_beep` | vdp_beep() | the bell, 800 Hz for 150 ms (07h) |
| `vdp_pointer` | vdp_pointer(type) | mouse pointer: VDP_POINTER_OFF, VDP_POINTER_POINT, VDP_POINTER_CROSS |
| `vdp_get_mouse` | uint8_t vdp_get_mouse(&x, &y, &buttons) | asks the card (ESC[9n); 0 = no answer within about a second |
| `vdp_get_cursor` | uint8_t vdp_get_cursor(&column, &row) | text cursor, 0-based (ESC[6n); 0 = no answer |
| `vdp_version` | uint8_t vdp_version() | firmware: 10 = 1.9.10 (sprite images), 9 = 1.9.9, 0 = no answer |
| `vdp_key` | uint8_t vdp_key() | a key or 0 (also one typed while `vdp_get_mouse` or `vdp_get_cursor` waited for the answer); cursor keys as VDP_KEY_UP, VDP_KEY_DOWN, VDP_KEY_RIGHT, VDP_KEY_LEFT, VDP_KEY_HOME |

### 9.17 VDP escape sequences

What the aZ80 VDP 1.9.9 understands (n, x, y, c decimal; 8.6a lists its peculiarities and what 1.9.10 changes):

| Name | Code | Description |
|---|---|---|
| `ESC[row;colH` | ESC[row;colH, ESC[row;colf | cursor to row, column (1-based) |
| `ESC[nA` | ESC[nA ESC[nB ESC[nC ESC[nD | cursor up, down, right, left by n (default 1) |
| `ESC[nE` | ESC[nE ESC[nF | cursor to the start of the line n down, n up |
| `ESC[nd` | ESC[nd ESC[nG | cursor to row n, column n (1.9.9: 0-based, 1.9.10: 1-based) |
| `ESC[s` | ESC[s ESC[u | save, restore the cursor |
| `ESC 7` | ESC 7 ESC 8 | save, restore the cursor (1.9.10) |
| `ESC[nJ` | ESC[0J ESC[1J ESC[2J | clear to the end, from the start, all (2J: cursor top left); FF (0Ch) clears too |
| `ESC[nK` | ESC[0K ESC[1K ESC[2K | clear the line to the end, from the start, all |
| `ESC[nS` | ESC[nS | scroll the text up by n lines |
| `ESC[nm` | ESC[0m ESC[5m ESC[7m | normal (background 0), blinking, reverse |
| `ESC[30m` | ESC[30m .. ESC[37m, ESC[40m .. ESC[47m | text colour, background 0..7 |
| `ESC[38;5;nm` | ESC[38;5;nm ESC[48;5;nm ESC[49;5;nm | text colour, background, screen colour (graphics clear) 0..255 |
| `ESC[50;i;r;g;bm` | ESC[50;i;r;g;bm | palette entry i |
| `ESC[80;n;em` | ESC[80;n;em ESC[81;n;x;ym ESC[82;n;dx;dym | sprite n on (e = 1) / off, position, speed |
| `ESC[83;n;w;h;fm` | ESC[83;n;w;h;fm ESC[84;n;fg;bgm ESC[85;n;tm | 1.9.10: sprite size and flags, image 1 bit / 1 byte a pixel, bytes follow (8.6a) |
| `ESC[f;msN` | ESC[f;msN ESC[0N | tone of f Hz for ms (0 = until the next), off; BEL (07h) beeps |
| `ESC[n;x;y;cg` | ESC[1;x;yg ESC[2;dx;dyg ESC[4;x;y;cg | graphics: cursor, cursor relative, pixel |
| `ESC[6;x;y;cg` | ESC[6;x;y;cg ESC[7;dx;dy;cg | line to x, y; line by dx, dy |
| `ESC[10;w;h;cg` | ESC[10;w;h;cg ESC[11;w;h;cg | rectangle, filled rectangle at the cursor |
| `ESC[20;r;cg` | ESC[20;r;cg ESC[21;r;cg | circle, filled circle around the cursor |
| `ESC[99g` | ESC[99g | clear the graphics layer with the screen colour, cursor 0,0 |
| `ESC[=80h` | ESC[=40h ESC[=80h (also =1h, =3h) | 40 or 80 columns; resets the card |
| `ESC[?25l` | ESC[?25l ESC[?25h ESC[?12l ESC[?12h | cursor off, on (blinking), steady, blinking |
| `ESC[n q` | ESC[0 q .. ESC[6 q | cursor shape (vdp_cursor) |
| `ESC[?1033h` | ESC[?1030h ESC[?1032h ESC[?1033h | mouse pointer off, point, cross |
| `ESC[5n` | ESC[5n ESC[6n ESC[9n | status (answer ESC[0n), cursor (ESC[row;colR, 0-based), mouse (ESC[y;x;buttonsR) |
| `ESC[c` | ESC[c | reset the card |

## 10. Troubleshooting

| Problem | What to do |
|---|---|
| zmac or z88dk not found | the toolchain folder of the repository or of the installation is missing (section 2) |
| C programs are not built, assembler programs are (Z180 Studio 1.11.1 and older) | the C compiler needs three DLLs of the MinGW-w64 runtime that z88dk does not bring along: `libstdc++-6.dll`, `libgcc_s_seh-1.dll`, `libwinpthread-1.dll`. 1.11.2 has them in `toolchain\z88dk\bin`; for an older version copy them there, for example from Git for Windows (`mingw64\bin`) |
| the COM port cannot be opened | the adapter is unplugged, has another number on this PC (7.1), or another program (terminal) uses it |
| SC126: no answer over USB | the right COM port? Jumper P3 removed? Power on? Shift+F5 resets |
| over WiFi: "cannot reset the board" | no USB cable (7.3): at the SCM prompt F5 starts without a reset; a running program needs the USB cable or the reset button |
| over WiFi: "The bridge could not reset the Z180" | the bridge's reason follows: reset or serial wiring, an unpowered USB adapter on the serial A header, or P3 fitted; `Test-WifiReset.ps1` tests it, `-Off` goes back to USB |
| SC126: no SCM banner after reset | P3 fitted (RomWBW starts), or the DTR reset wire is missing |
| aZ80: no SCM banner after reset | board not powered, or a program that does not return: press RESET on the backplane |
| aZ80: console dead after `CONSOLE 2` | there is no device 2: press RESET on the backplane |
| a C program does not compile for the aZ80 (`PIO_A_DATA`, `z180_in` undefined) | these belong to the SC126: use `LEDS`, `BUTTONS`, or `#ifdef __SC126__` |
| over WiFi: "SCM does not answer on serial B" | plug in the USB adapter and press Shift+F5, or type CONSOLE 2 on serial A |
| z180.local not found | the bridge's USB serial shows its IP (`?`); enter the IP in the port box |
| a step "did not reach a new line" | an endless loop or waiting for input: use instruction steps or a breakpoint |
| SC126: TRAP | an undefined opcode (undocumented Z80 instruction, or code overwritten): look at the stacked PC |
| graphics appear as strange characters in a terminal | expected: frames are binary; Z180 Studio's console removes them |
| the board cannot be paused | neither board uses the NMI: set breakpoints before F5 (or while stopped), or reset |
| "The program runs on the board: breakpoints can be added while it is stopped" | see 7.2: reset (Shift+F5) or wait for a stop, then set it |
| aZ80: "press the RESET button" | a program runs and SCM does not answer; the USB adapter has no reset line - press RESET on the backplane |
| aZ80: no answer over USB | the right COM port? Clock card on full speed (not 4-20 Hz); VDP switch on "PC"; press RESET |
| aZ80: delays twice as long | SCM 1.0 R1 counts for 7.3728 MHz (1.5): pass half the time to scm_delay / API 0Ah |
| aZ80: "Invalid Z-80 instruction" | a Z180 instruction (MLT, IN0, OUT0, TST, SLP ...): the aZ80 has a Z80 |
| VDP mode: a graphics program (gfx.h) shows nothing or odd characters | its frames are for the Display card: switch VDP off |
| VDP mode: text after ESC[H does not appear | VDP 1.9.9 needs the position: ESC[1;1H, `vdp_goto(0, 0)` (8.6a); 1.9.10 goes top left |
| VDP mode: picture differs from the monitor, or on the card rectangles are much too large and the picture falls apart | the firmware button next to the VDP button must match the card's firmware (1.9.9 or 1.9.10): a VDP game asks for the firmware when it starts, and with the switch on "PC" Z180 Studio answers it |
| Card: "Bad command" when a game is loaded from the card's file manager, or the game does not start | the aZ80 was not at the SCM prompt (a game was still running): reset it or end the game with Q, then Enter on the file again |
| aZ80, VDP switch on "VDP": the card's mouse moves the pointer, but clicks do nothing | firmware 1.9.9 reports the first button pressed as held for ever (8.6a): use 1.9.10, or play with the switch on "PC" |
| aZ80, VDP switch on "VDP": the pointer does not move | the card takes only USB "boot" mice: its status screen (Win + ESC on the card's keyboard) shows a mouse symbol for one and a joystick for others (many gaming mice). Use a plain mouse, plugged in before the card is switched on |
| VDP mode: keys do nothing | click the picture first (or type in the console tab); a program reads them with `vdp_key` or `scm_getc` |

## Appendix A. Implementation details

This appendix explains how Z180 Studio works inside. It is not needed for using it, but helps when a program
draws or uses the mouse, when something behaves in an unexpected way, or when the source code is changed.

### A.1 The parts of the program

| Part | Content |
|---|---|
| `src/Z180.Core/Cpu`, `Machine` | the simulated computers: CPU, MMU, serial channels, PIO, CTC, ACIA, the two boards |
| `src/Z180.Core/Build` | starts zmac and z88dk, reads their output, makes the line map |
| `src/Z180.Core/Debugging` | the debug targets: simulator and real board, USB and WiFi connection |
| `src/Z180.Core/Graphics` | frame decoder and the 320 x 240 display; the aZ80 VDP (`VdpTerminal`, `Canvas8`) |
| `src/Z180.Studio` | the window (WPF): editor, cards, console, help |
| `lib/scm` | what is compiled into programs: SCM API, C runtime, graphics and VDP libraries |
| `firmware` | ESP32-C3 WiFi bridge and CYD display |
| `tests` | automatic tests of all this, partly on the real boards |

Z180.Core has no user interface, so the tests use the same code as the window. The window knows only one
interface, `IDebugTarget` (load, start, step, registers, memory, console); the simulator and the real board are
two implementations of it. This is why the keys, the cards and the display behave the same in both cases.

### A.2 Display and interaction

**The display knows nothing about the program.** The program on the Z180 decides what is drawn, and sends drawing
commands. Z180 Studio draws them, and on request it sends back where the mouse was clicked. There is nothing
about chess in Z180 Studio: buttons, squares and menus of a program are only pixels for the PC.

```
   Z180 (program)                            PC (Z180 Studio)

   gfx_fill_rect, gfx_bitmap,   ------>      GfxDecoder --- text ----> console
   gfx_text, gfx_mouse(1)       serial          |
                                or WiFi         +--- frames --> GfxDisplay (320 x 240)
                                                                   |
                                                      60 times per second: picture

   scm_getc, gfx_get_click      <------      typed keys; for a click:  1Dh X X X Y Y
```

| Z180 | PC |
|---|---|
| contents and state of the program | the picture memory, 320 x 240 pixels |
| positions and sizes of everything drawn | drawing lines, rectangles, circles, bitmaps |
| shapes of its own pictures (bitmaps) | the font of the texts |
| colours, highlighting | scaling, larger window, hand cursor |
| what a click at (x, y) means | turning the mouse position into (x, y) |

The Z180 keeps no copy of the picture: at 16 bits per pixel it would take 150 KB. A program keeps its own
data and draws from it what has changed. The three icons above the display (save, clear, larger window) belong to
Z180 Studio and work on the picture only; the program is not told. After "clear", the display stays empty
until the program draws again.

**From the Z180 to the PC.** Both directions use the normal console connection. The decoder looks at every byte:
08h may start a frame (9.12). As 08h is also Backspace, a frame is accepted only if the command is known and its
length fits; otherwise the bytes are text. If the rest does not come, the bytes received
so far become text too: after 150 ms if it was a single 08h, otherwise after 3 s. The frames are executed at once, the window shows the new picture up to 60 times
per second (after SHOW: only complete pictures). The driver of a USB adapter delivers a long burst in lumps, which may end
anywhere in a frame; therefore the waiting time is long while a program draws. On the real board the debugger also looks for SCM's stop reports in the same bytes; it does this in
the text without the frames, so that a picture can never look like a breakpoint.

**The byte 05h.** SCM's console output (API 02h) makes a new line (CR LF) of 05h, which would damage a frame. The
graphics libraries therefore send this one byte with API 11h to the device that is the console (API 27h). Use
`scm_put_raw` for your own binary data. `scm_putc` and printf are for text.

**From the PC to the Z180.** Typed keys are sent as they are. A click goes through these steps:

1. The program sends the MOUSE frame 08h 02h 1Bh 01h (`gfx_mouse(1)`): "send me the next click".
2. Z180 Studio notes the request and shows the hand cursor over the display.
3. On a click it scales the position to 320 x 240 (also in the larger window) and deletes the request.
4. It sends six characters: 1Dh, x as three and y as two hexadecimal digits. A click at x = 134, y = 183 is
   1Dh `086` `B7`.
5. The program reads 1Dh (`GFX_CLICK`), then the position with `gfx_get_click`, works out what is at this
   place, and sends the next request when it wants another click.

A click is **not** always sent: one request is answered with one click. Without a request Z180 Studio ignores it.
The reason is the serial input of the boards: the Z180's channel holds four characters and the aZ80's ACIA one, and
programs read them by polling. Clicks during a long calculation would be lost or disturb the next input. With
the request, a click comes only while the program waits for it. For the same reason the six characters are
sent one by one with a short pause.

- The request is deleted when the program ends, when the board is reset, after a TRAP and when the target is
  changed. While the program is stopped in the debugger, clicks are ignored. So a click does not arrive at SCM
  as a command.
- Only the press of the left button is reported: no movement, no dragging, no release. Games use the button mode
  (8.4a) instead.
- Only the console is answered: a MOUSE frame on the simulator's serial B (device 2) is ignored.

**Simulator, USB, WiFi.** For the program there is no difference; only the way of the bytes changes: the simulated
serial channel, the USB adapter, or the WiFi bridge, which passes them unchanged. The simulator makes the PC wait
while the serial input is full; the boards do not, there a program that reads too slowly loses
characters. Typing by hand is slow enough; a text pasted into a running program may not be.

This program shows the pattern: draw, ask, wait, decide, ask again. It has two buttons.

```
#include "scm.h"
#include "gfx.h"

int main(void)
{
    int16_t x, y;
    uint8_t count = 0;

    gfx_clear(GFX_NAVY);
    gfx_fill_rect(20, 100, 80, 30, GFX_GREEN);          /* button 1: 20..99 */
    gfx_text(45, 111, "Count", GFX_BLACK, GFX_GREEN, 1);
    gfx_fill_rect(120, 100, 80, 30, GFX_RED);           /* button 2: 120..199 */
    gfx_text(148, 111, "Quit", GFX_WHITE, GFX_RED, 1);
    for (;;) {
        gfx_mouse(1);                                   /* ask for one click */
        if (scm_getc() != GFX_CLICK) continue;          /* a key */
        gfx_get_click(&x, &y);
        if (y < 100 || y >= 130) continue;              /* above or below the buttons */
        if (x >= 20 && x < 100) LEDS = ++count;
        if (x >= 120 && x < 200) break;
    }
    return 0;
}
```

### A.3 The chess program

**Division of work.** The whole game runs on the Z180: position, legal moves, search, end of the game, and the layout
of the display. The squares are 28 pixels wide, the board starts at x = 8, y = 3. A click at (134, 183) is
file (134 - 8) / 28 = 4, the e file, and row (183 - 3) / 28 = 6 from the top, the second rank: e2. Right of
x = 238 are the buttons, which are told apart by dividing x by 27 and looking at y.

| Drawing | Frames | Bytes | SC126 | aZ80 |
|---|---|---|---|---|
| a square | FILLRECT | 13 | 1.1 ms | 2.3 ms |
| a piece on it | BITMAP 24 x 24 | 85 | 7.4 ms | 14.8 ms |
| a line of the panel | TEXT, 13 characters | 25 | 2.2 ms | 4.3 ms |
| the whole display | about 140 frames | about 4000 | 0.4 s | 0.8 s |

After a move only the marked squares, the squares of the move, the list and the state are drawn again. The times follow
from the line speed; the whole display was measured on the SC126.

**Memory.** The program and its variables start at 8000h, the tables are at fixed addresses:

| Address | Content |
|---|---|
| 8000h-E565h | program, constants and variables (moves of the game, move stack of the search) |
| E900h-EEFFh | value of each square for each piece: one page per piece, White in the lower half, Black in the upper |
| EF00h-EFFFh | which pieces attack along a difference of two squares |
| F000h-F0FFh | board, and the two piece lists |
| F100h-F1FFh | direction of one step for a difference of two squares |
| FAE6h-FC7Fh | stack (lowest address measured in a level 6 search) |

The tables start at page boundaries: the high byte of an address selects the table and the low byte is the square,
which is fast on a Z80. The program must end below E900h; a test checks this.

**Board.** A square is file + 16 x rank (a1 = 00h, h8 = 77h). A step that leaves the board sets bit 7 or bit 3, so one
`AND 88h` finds it. The free places between the ranks hold the number of the piece in its piece list, so
a captured piece is removed from the list without searching.

**Search.** Alpha-beta search with increasing depth: each depth begins with the best move of the one before. At the
end of a line only captures and promotions are searched, until the position is quiet. Good captures and moves that
refuted other lines come first; a side in check is searched one half-move deeper; late quiet moves are first
searched one half-move shallower; and a position that is too good even after passing is left early. A level is
a number of positions, not a time: the search stops there, and starts no new depth after half of them.

**Evaluation.** The search only adds and subtracts the values of pieces and squares, when a move is made. What depends on
the position as a whole - pawn structure, passed pawns, king safety or an active king in the endgame, open files - is
put into the square values once, before the search. A position that was on the board before counts as a draw.

**Speed.** Generating the moves of the pieces and choosing the next move took half of the time in C. These two
are assembler routines (`piece_moves`, `pick`) in the C file; the search became about 1.45 times faster.

**Tests.** The engine part also compiles on a PC (`CHESS_NATIVE`). The test of a move generator is the number of
positions after n half-moves: `perft 3` from the start must give 8902. The tests compare five such numbers on the
simulated SC126; on the real boards `perft 3` takes
3.1 s (SC126) and 18.3 s (aZ80), as in the simulator (3.1 and 18.1 s).

### A.4 The simulator

The simulated computer runs on its own thread, in slices of 2 ms of board time. After each slice the console output
is passed on; in real time the thread then sleeps until the board time has come. A PC that is more than 0.2 s late does
not try to catch up. Each instruction returns its clock states, and serial channels, timers and the CTC count
the same states: a character at 115200 baud takes as long as on the board, and so does a delay of SCM.

Breakpoints are compared with the PC before each instruction; memory is not changed. When no program is debugged, SCM
runs on, so the console always works. Because the simulator boots the real ROM, the SCM API, its messages and
also its peculiarities (the byte 05h above) are the same as on the board.

### A.5 Building and the line map

z88dk and zmac run as separate programs in the folder `build`. The **line map** connects addresses and source lines:

| | Source of the line map | Code without lines |
|---|---|---|
| assembler | zmac's debug file (`.bds`), which follows `include` | - |
| C | the listing of each C file, moved to its final address with the linker map | library, runtime |

Breakpoints, line steps, the amber arrow and the disassembly use this map. Constants, strings and variables are marked
as data, so that the disassembly shows them as DB, not as instructions. A C program is one block from 8000h with
code, constants and variables; it is downloaded as a whole, so a large array makes the download longer.

### A.6 Debugging on the board

Section 7.2 lists the SCM commands. Three rules make it work:

- **Planted breakpoints are never left.** Z180 Studio writes RST 28h (EFh) at the breakpoints just before `G`, and puts the
  original bytes back at every stop. Memory, disassembly and SCM's own single step see the real program.
- **One exchange at a time.** While Z180 Studio talks to SCM, the replies are collected and not shown, and typed
  keys are not sent. A reply counts as complete when the echo of the command is followed by the prompt.
- **Stops are found in the text.** SCM reports a planted breakpoint with "Trap" and the registers. Output of the program is
  shown at once, except when it could be the beginning of such a report.

To go on from a breakpoint, the instruction there is first executed with SCM's single step, then the breakpoint is planted
again. At the end of a program SCM shows its bare prompt. If SCM restarts with its banner, bit 7 of the Z180's ITC
register tells whether an undefined opcode (TRAP) was the reason.

### A.7 The WiFi bridge

| TCP port | Purpose |
|---|---|
| 2323 | the serial port, bytes unchanged in both directions; one client, a new one replaces the old one |
| 2324 | control: `?`, `RESET`, `TEST`, `UNWIRED`, one line with the answer |

Z180 Studio keeps the first connection open, and asks the second one for the reset. For the bridge, frames, HEX records and clicks are
only bytes. It looks at them only during a reset, to see SCM's banner and prompt: they prove that the reset
wiring works, and this result is kept in the bridge's flash memory (`reset=1`).

### A.8 The VDP emulation

`VdpTerminal` is a translation of the VDP firmware's ansi_esc.ino, display.ino, gfx.ino and sprite.ino into C#: the
same variables with the same types (unsigned cursor, 16-bit graphics cursor, 8-bit colours), the same order of
statements. `Canvas8` draws lines, rectangles, circles and masked sprites with the algorithms of Adafruit_GFX, which the
card uses, so pixels match. Palette, font and the default sprite are taken from the firmware's bitmaps.ino by
`tools/make_vdp_tables.py`. The console bytes reach the emulation on the receiving thread; the window runs the card's
main loop (sprites, colour cycling) at 60 frames per second and draws the picture when the display timer ticks. Answers
to ESC[5n, 6n and 9n go back to the target at once, as the card sends them. The property `Firmware` selects 1.9.9 or
1.9.10; each correction of 1.9.10 is a branch at the place the firmware patch changes, so 1.9.9 stays exact.

**vgfx.c** (8.6b) keeps the card's graphics cursor and leaves out a move to where the cursor already is; within a row
of a bitmap it uses the relative commands ESC[2 and ESC[7, which are shorter. Numbers are sent without division
(powers of ten subtracted). The palette is a table of 248 colours (248..255 cycle); the nearest is found with squared
differences of red, green and blue in steps of 4, weighted 2 : 4 : 3, and kept in a small cache. A filled triangle is
drawn as lines across its smaller extent. A bitmap of 150 bytes marks the text cells in use, so that a filled rectangle
clears only those. The firmware test sends ESC[1;1H ESC[2d ESC[6n: 1.9.9 counts ESC[d from 0 and answers row 002, 1.9.10 counts from 1
and answers 001 (the answer counts from 0); without an answer within about a second 1.9.9 is assumed.

### A.9 The VDP games on the real card

**The aZ80's serial input.** The 6850 ACIA holds one received byte and is polled, without a handshake. At 57600 baud
the next byte follows 174 µs (about 640 clocks) later. When a byte arrives while the old one is still unread, the new
one is lost, and the 6850 returns the old byte once more (a duplicate) before it reports the overrun. The card's
answer to ESC[9n (`ESC[yyy;xxx;bbbR`, 14 bytes) and a cursor key (ESC [ A) come as such bursts. For aZ80 C programs
`scm_kbhit` in scm_runtime.asm therefore reads the ACIA itself: when a byte is there, it takes in the whole burst into
a buffer of 32 bytes, waiting after each byte about 2 ms (150 rounds of 48 clocks) for the next one, and `scm_getc`
hands the bytes out from the buffer. SCM's own input (API function 1) is used only on the SC126. The simulator's ACIA
(`Acia6850`) loses and repeats bytes in the same way when `HostFlowControl` is off, which the tests use.

**A picture in vgame.h.** `game_frame` asks for the mouse with ESC[9n (again after 12 pictures without an answer),
then waits until the picture has lasted `GAME_MS` (40 ms). On the aZ80 the time is counted, not measured: the
picture's own work is `GAME_WORK` (3 ms) plus 3/16 ms per byte sent (0.174 ms each); the rest is spent in
`game_listen`, about 2 ms of polling (43 rounds of about 170 clocks at 3.6864 MHz), so that the answer is taken in as
it arrives. If the answer has not come yet, the frame listens up to 60 ms more. A picture of more than about 200
bytes therefore lasts as long as its bytes take. The card's keyboard sends a key once (no repeat, no release): a key
counts as a button held for `GAME_TAP` pictures (5; Lander 12). A lone ESC does not end a game, since a cursor key
that arrives while the program draws can lose its last two bytes; Q ends it. `game_button` waits until the press that
started the game is released, so that it does not count as a move. `game_end` waits for the last answer, so that it
does not reach SCM's command line.

**Sprites (1.9.10).** `vgfx_sprite(n, w, h, bits, color)` hides sprite n (ESC[80;n;0m), stops its own motion
(ESC[82;n;0;0m), sets its size with the "wide" flag (ESC[83;n;w;h;1m) and sends the image with 1 bit a pixel
(ESC[84;n;colour;-1m, then ((w + 7) / 8) x h bytes; -1 = clear). `vgfx_sprite_at` sends ESC[81;n;x;ym and shows the
sprite the first time; `vgfx_sprite_hide` hides it. A bit for each sprite remembers which are shown, so that
each costs a command only when it changes; `vgfx_start` resets the card (ESC[=40h) and the table. The card draws
the sprites in ascending numbers, so a higher number lies on top: the games use 62 for the player and lower numbers
for the rest. A gfx_clear does not reset the card, so loaded images survive a new round. Moving a sprite costs about
15 bytes instead of redrawing a bitmap (Ice Rider's rider: about 500 bytes), which is what makes Ice Rider, Cave
Glider and Lander run at full speed on 1.9.10.

**Chess.** The VDP chess program reads keys into a queue of its own while it draws, so that typed moves are not lost
while a piece is drawn (about 300 bytes, 50 ms); its move stack is 8 entries smaller (`MAXMOVES` 552) to make room.
`vdp.c` keeps keys that arrive before the answer to ESC[6n or ESC[9n (`pending`) and hands them out afterwards.

### A.10 Firmware 1.9.10

1.9.10 is firmware 1.9.9 by Frank Hellmann with the changes below, as a patch for 1.9.9 (eight files: the main .ino,
ansi_esc.ino, gfx.ino, display.ino, sprite.ino, usbhost.ino, serial.ino, filemanager.ino). It needs 2960 bytes more
flash and 44 bytes more RAM. It was built with the settings of 1.9.9 (Pico 2, 150 MHz, 4 MB with 3 MB file system,
-O3, Adafruit TinyUSB host) and tested on the card with the aZ80. The emulation (A.8) follows each change with the
firmware button.

| No. | Change | Why |
|---|---|---|
| 1 | ESC[H, ESC[;H and ESC[f go to row 1, column 1 | missing numbers were 0, minus 1 gave -1: the next 81 characters were written in front of the text buffer |
| 2 | cursor up and left stop at the edge | the unsigned cursor ran below 0 and wrote in front of the text buffer |
| 3 | ESC[nd and ESC[nG count from 1 | they counted from 0, unlike the other cursor commands |
| 4 | rectangles ESC[10 and ESC[11 have the given size | they came out as wide as the cursor position plus w |
| 5 | ESC[50 sets the palette colour given | RGB565 was stored in the RGB888 palette: red came out green |
| 6 | sprite 63 is refused | it was accepted but does not exist |
| 7 | ESC 7 / ESC 8 save and restore the cursor | the code could never be reached |
| 8 | 40 columns scroll the visible area | the hidden part of the buffer was scrolled onto the screen |
| 9 | blinking underline and bar cursor in the right row | the row was multiplied by the character width (16 in 40 columns) instead of 8 |
| 10 | a minus sign in parameters | programs had to send 65535 or 255 for -1; both still work |
| 11 | own sprite images: ESC[83 size and "wide", ESC[84 1 bit a pixel, ESC[85 1 byte a pixel | every sprite showed the card's logo; image bytes follow the command as binary, a pause of 0.5 s ends a broken image |
| 12 | released mouse buttons are reported as released | the buttons were taken only when one went down: after the first click ESC[9n reported it held for ever |
| 13 | .hex files from the file manager at 57600 baud | .txt goes 16 characters per pass of the main loop (about 320 a second, two minutes for 40 KB); see A.11 |

The firmware itself is not part of Z180 Studio. A program finds out which version runs with ESC[1;1H ESC[2d ESC[6n:
1.9.10 answers row 1, 1.9.9 row 2 (change 3, A.8).

### A.11 Card files

A card file (`CardFiles` in Z180.Core) is plain text with CR between the lines, as SCM gets a download from Z180
Studio: an empty line, which ends whatever was typed at SCM's prompt (SCM answers "Bad command" or nothing), the
program as Intel HEX data records of 16 bytes and the end record, and the start command, for example `G 8000`. The
name is the source's name in capitals, letters and digits only, at most 8 of them, with .HEX, since a USB stick shows
8.3 names.

SCM reads Intel HEX records at its prompt as fast as they come: at 57600 baud without a pause, as Z180 Studio's own
download shows. It answers only after the end record ("Ready" and its prompt), and while it prints that, a byte that
arrives is lost (the 6850 holds one). Firmware 1.9.10 therefore sends a .hex file in `serial_transfer_hex`: each pass
of the main loop sends for up to 200 ms (writing to the UART waits while its FIFO of 32 bytes is full, so this is
line speed); after a line that is not a HEX data record (type 00) - the empty line, the end record, the start
command - it waits until the line has left the card and then 100 ms more. A program of 40 KB loads and starts in
about 8 s. .txt and .bas files are sent as in 1.9.9, 16 characters per pass, which BASIC needs since it echoes every
character.

`CardFileTests` sends card files of Ice Rider and chess to the simulated aZ80 the way the card sends them (data
records back to back, a pause after every other line, a character typed at the prompt before) and checks that SCM
loads them without "Bad command", that the start command starts the game, and the time. File > VDP games for the card
and Build > Card file for this program build the programs for the aZ80 in a folder of their own, so the build folder
of the program stays as it is.
