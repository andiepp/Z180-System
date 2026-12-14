# Z180 Studio

Development environment for the SC126 Z180 system (Z8S180, SCM / RomWBW, SC717 PIO, SC718 CTC) and the aZ80
Z80 system (SCM, 6850 ACIA, Digital I/O card):
assembler and C programs, a simulator of the whole computer, debugging on the simulator and the real
board (USB or WiFi), virtual I/O, an emulated graphics display, console, help and manual.
Since 1.1 also for the aZ80 Z80 system (by Frank Hellmann, Attraktor e.V., [aZ80_Computer](https://github.com/attraktorhh/aZ80_Computer); SCM 1.0.0 R1, 6850 ACIA, USB 57600): the
system box in the toolbar switches simulator, board link, builds, I/O card and examples (Design.md section 6).
Successor of ZASMO. Design and steps: [docs/Design.md](docs/Design.md).

## Status

| Step | Content | State |
|---|---|---|
| S1 | Z180 CPU core + tests | done: ZEXDOC/ZEXALL pass (Z80 model), Z180 instructions, TRAP, timing, interrupts unit-tested |
| S2 | SC126 system model, boots SCM | done: SCM S6 1.3.1 boots, `help`/`devices` identical to the board, hex download + `g 8000` LED demo at 209.9 ms period; runs 4x real time |
| S3 | Build pipeline zmac + z88dk | done: all 13 ZASMO demos assemble (byte-identical to their old listings), C programs build and run under SCM in the simulator, address <-> line maps for asm and C |
| S4 | WPF window, simulator debugging | done: editor (AvalonEdit), build, run, breakpoints on source lines, line and instruction steps, registers/flags/memory editable, disassembly, LEDs/PIO/CTC with virtual PIO inputs, SCM console; verified with scripted runs |
| S5 | Board link over USB | done: download, breakpoints, steps and registers through SCM on the real board |
| S6 | Graphics display | done: frame protocol, gfx.h/gfx.c and gfx.inc, Display card fed by the console (simulator and board) and the simulator's serial B; board picture pixel-identical to the simulator; CYD firmware 2.0 written and compiled (flashing with S7) |
| S7 | WiFi bridge | done: ESP32-C3 bridge 1.0 (home WiFi + AUX fallback, z180.local, TCP 2323 = serial B) flashed; debugging and graphics over WiFi on the real board (line step 68 ms, picture pixel-identical); CYD flashing postponed |
| S8 | Manual, help, installer | done: Z180 Studio 1.0 installed (desktop shortcut), manual (27 pages, F1), help window (274 entries, F2), icon |
| 1.1 | aZ80 (Z80) system | done: Az80Board (Z80 timing, 6850 ACIA, DIO) boots the ROM read from the board; Z80-only builds; SCM link at 57600 without reset line; verified on the real aZ80 |

## Build and test

```
dotnet build Z180Studio.slnx
dotnet test tests/Z180.Core.Tests --filter "Category!=Long&Category!=Board"   # unit + toolchain tests, ~20 s
dotnet test tests/Z180.Core.Tests -c Release --filter "Category=Long" # ZEXDOC + ZEXALL, ~4 min
dotnet test tests/Z180.Core.Tests --filter "Category=Board"          # real SC126 over USB, ~2 min (port: Z180_BOARD_PORT)
```

## Build pipeline (Z180.Core.Build)

The toolchain (zmac 18oct2022, the needed part of z88dk 2.3) is in `toolchain` and found automatically; another one
can be set as `ToolchainRoot` in the settings file. `tools/make_toolchain.py` makes the folder from the full packages.

- **Assembler** (`.z`, `.asm`, ...): `zmac --z180`; the line map comes from zmac's `.bds` debug file
  (follows `include`), errors from `file(line) : message`.
- **C** (`.c`): `zcc +z80 -clib=classic -compiler=sdcc`, `CRT_ORG_CODE` = 8000h, `CRT_MODEL=0` (code,
  data and BSS in one RAM image), `CRT_ON_EXIT=0x10002` (main returns to the SCM prompt), plus the
  runtime `lib/scm` (`scm.h`, `scm_runtime.asm`: printf/getchar on the SCM console, `scm_delay`,
  `LEDS`/`PIO_*`/`CTC_*` ports, `z180_in/out` for the internal registers). The line map comes from
  the SDCC listing (`;file.c:N:` markers) relocated with the linker map.
  C code is plain Z80: z88dk's classic library is only built for the Z80 and its Z180 classic
  startup is missing in 2.3; Z180 instructions can be used in `.asm` modules or the SCM runtime.
- z88dk's preprocessor drops backslashes, so paths are passed with `/`; the `.lis` listings are moved
  from the source folder into `build/`.

## The IDE (Z180.Studio)

![C program stopped at a breakpoint](docs/images/main-window-c-breakpoint.png)

- Install: `tools/Publish-Z180Studio.ps1` (tests, single-file exe, installed into `app` here (git-ignored, nothing on C:),
  desktop shortcut "Z180 Studio"). Rerun it after changes.
- Manual: `docs/Manual.md` -> `../docs/Z180 Studio Manual.pdf` (`python tools/manual_pdf.py`,
  needs the `markdown` package and Edge); embedded, F1 opens it. Help (F2): `python tools/make_help.py`
  turns the manual's chapter 9 into `src/Z180.Studio/Help/help.json`; `HelpTests` check that every
  mnemonic, library function and SCM API call has an entry. Icon: `python tools/make_icon.py src/Z180.Studio/Z180Studio.ico`.
- F7 build, F5 start/continue (reset, load, `G 8000` in SCM), F11 start and stop at entry / step into,
  F10 step over, Shift+F11 step out, Ctrl+F10 run to cursor, F9 breakpoint, F6 pause, Shift+F5 reset.
- Steps follow source lines where the line map knows the PC (C and assembler), machine instructions
  elsewhere or with "Instruction steps".
- Script mode for checks without mouse/keyboard (window opens without focus, settings untouched):
  `Z180Studio.exe file.c --bp 13 --build --start --wait 2500 --over 1 --shot a.png --exit`
  (also `--entry`, `--continue`, `--step N`, `--type TEXT`, `--pio A|B HEX`, `--tab N`, `--games`,
  `--gamesshot FILE.png`, `--play TITLE`).
- Debugging goes through `IDebugTarget` (Core/Debugging); `SimulatorSession` runs the board on its own
  thread in real time or as fast as possible. The board target follows in S5.

## The real board (Z180.Core.Debugging.ScmTarget)

Progress (1.7): `ScmTarget.Progress` reports reset, download and verify (shares) and start; the app shows them with build
and connect in the status bar (`MainViewModel.Progress.cs`).

Serial writes go out in pieces of 1 KB (since 1.3.2): a single write longer than the 5 s WriteTimeout was cut off
without an error, so programs above 10 KB (aZ80) or 20 KB (SC126 over USB) did not start.

![Debugging hello.c on the SC126](docs/images/main-window-board.png)

The board target talks to SCM S6 1.3.1 on serial A (USB, 115200):
- **Reset**: DTR (ZASMO modification: DTR asserted holds the Z180 in reset); opening the port does not reset.
- **Download**: Intel HEX records at full speed (SCM answers `Ready`), read back with `M` and compared.
  2 KB: 0.5 s download + 1.3 s verify.
- **Breakpoints**: the IDE plants `RST 28` bytes (SCM reports a foreign RST 28 as `Trap` with the
  registers and resumes with `G` at that address). All planted bytes are removed at every stop.
- **Steps**: instruction steps with SCM's `S` (SCM predicts the next address and steps over monitor
  calls), ~90 ms each; line steps and step over/out with temporary breakpoints on every other line
  start of the program (only code lines: zmac `u` records / SDCC code sections), ~95 ms.
- **Registers**: `R` (two lines incl. SP, alternate set, IR), edits with `R name` + value.
- **End of program**: a bare prompt = returned to SCM; the SCM banner = restart, ITC bit 7 tells a TRAP.
- The protocol traffic is not shown in the console: only the program's own output.
- A running program cannot be paused (no NMI on the SC126): it stops at breakpoints, or reset.
- Tests: `ScmTargetTests` run the same protocol against the simulator's SCM;
  `dotnet test --filter Category=Board` runs them on the real board (resets it, uses its RAM).

**Measured on the board:** the Z8S180 never changes F bits 5 and 3 in instructions (only POP AF and
EX AF,AF' load them), unlike the Z80. The Z180 model does the same; a 150-instruction trace through the
C startup and printf is now identical on board and simulator.

Appendix A of the manual explains the implementation for readers; this file keeps the notes for developers.

## Graphics (Z180.Core.Graphics, lib/scm/gfx.*)

![Graphics example on the board](docs/images/main-window-graphics.png)

Programs draw on a 320 x 240 RGB565 screen by sending frames on a serial device:

    08h  LEN  CMD  parameters...       LEN = 1 + parameter bytes, 16-bit values little endian

| CMD | Name | Parameters |
|---|---|---|
| 01h | SHIP | x (1 byte) - 2024 demo: ship at x, y = 200 |
| 10h | CLEAR | colour |
| 11h | PIXEL | x y colour |
| 12h | LINE | x0 y0 x1 y1 colour |
| 13h / 14h | RECT / FILLRECT | x y w h colour |
| 15h / 16h | CIRCLE / FILLCIRCLE | x y r colour |
| 17h / 18h | TRIANGLE / FILLTRIANGLE | x0 y0 x1 y1 x2 y2 colour |
| 19h | TEXT | x y fg bg size(1) chars... (5x7 font in a 6x8 cell; fg = bg: transparent) |
| 1Ah | BITMAP | x y w(1) h(1) fg bg rows... (1 bit per pixel, MSB left, rows padded) |
| 1Bh | MOUSE | mask(1) - 1: the next click on the Display card is sent as console input (1Dh, x 3 and y 2 hex digits); 2: button mode, 1Ch + buttons held (1 A, 2 B) at every change; 4: paddle, 0Eh + 2 hex digits; 8: dial, 0Fh + position modulo 256 as 2 hex digits (1.9) |
| 1Ch | SHOW | the picture is complete (from the first one on, only complete pictures are shown) |
| 1Dh | LED | state(1) - 0 off, 1 on, 2 / 3 blinking slowly / fast (1.9) |
| 1Eh | SOUND | note(1) ms - MIDI note as a square wave, ms 0 = until the next, note 0 = silence (1.9) |

- 08h is also Backspace: a frame is only accepted when LEN fits the command (SCM's `08 20 08` stays text);
  an unfinished frame start becomes text after 150 ms of silence, after 3 s while a program draws: the FTDI driver
  delivers long bursts in lumps up to 0.7 s late, and a lump may end anywhere in a frame (stray characters in 1.3).
- Device 0 = SCM's current console (`GFX_CONSOLE`, SCM API 02h): wherever Z180 Studio is connected -
  serial A over USB, serial B over WiFi, the simulator - so the Display card shows it in every case.
  Devices 1 / 2 = serial A / B explicitly (API 11h); serial B = the WiFi bridge / CYD.
- C: `#include "gfx.h"` (Z180 Studio adds gfx.c to the build); assembler: `include gfx.inc` (zmac finds
  it in lib/scm). Examples: examples/c/graphics, examples/asm/graphics.
- SCM's console output turns the byte 05h into CR LF; the libraries send that byte with API 11h to the console's
  device (`scm_put_raw`), so frames may contain it (since 1.3).
- `examples/c/chess`: a chess program for both systems with the mouse (manual 4.5). 2050 lines of C, two loops
  in assembler; 700-850 positions/s on the SC126, 100-160 on the aZ80 (both measured on the boards). The engine
  part also compiles on a PC (`CHESS_NATIVE`); `ChessTests` checks perft counts, rules, clicks and memory.
- `firmware/Z180Display`: CYD (ESP32-2432S028R) firmware 2.0 with the same frames (TFT_eSPI with the
  CYD setup in History/.../Display/libraries); input serial 35/22 and USB. Not flashed yet (postponed).

- `examples/c/lander`, `glider`, `tower`, `orbit`, `bits`, `trail`, `safe`, `ice`, `signal`, `lanes`, `spiral`: games with one or two buttons, 25 pictures/s on both boards (`lib/scm/game.h`:
  PRT1 of the Z180 as the clock, on the aZ80 the time is calculated from the bytes sent). `GameTests`: bots play them in the
  simulators by reading their variables; on the real boards (`Az80BoardTests`, `WifiBoardTests`) a bot plays the glider by
  looking at the picture.
- File > Games (1.8, `GamesWindow`): every example folder with `<name>.png` beside `<name>.c` is a game; `Z180.Core.Games`
  reads title, controls, description and keys from the comment at the top of the source (`GamesListTests`). The pictures
  come from the test screenshots: run `GameTests` and `ChessTests`, then `python tools/make_game_pictures.py`.
  Play opens the game and starts it without breakpoints (a fresh start, also when the target is stopped).
- Paddle, dial, LED and sound (1.9, manual 8.4b): the Display card shows a slider (paddle) and turns a dial with the mouse
  wheel while a program asks for them, a lamp for the LED frame and plays the SOUND frame (`SquareTone`); `InputReporter`
  sends the values as the HHB-Z180 handheld does. game.h: `GAME_INPUTS`, `game_paddle`, `game_dial`, `game_led`,
  `game_sound` - LED and sound only after the display has reported a paddle or dial. Lander (paddle = throttle) and Safe
  Cracker (dial) use them and still play with the buttons elsewhere (`InputExtrasTests`, `GameTests`).
- aZ80 VDP (1.10, manual 8.6): the button VDP on the Display card shows the console as the aZ80's HDMI video card
  (firmware 1.9.9) would: ANSI text 80/40 x 30 over a 320 x 240 palette graphics layer, 63 sprites, tones, mouse
  (ESC[9n), keyboard. `VdpTerminal` is a statement-by-statement port of the firmware (quirks included, manual 8.6a),
  `Canvas8` draws like Adafruit_GFX; tables from the firmware via `tools/make_vdp_tables.py`. C library `lib/scm/vdp.h`
  (added to the build like gfx.c), example `examples/c/vdp_demo`; `VdpTests` run it in both simulators.
- Sprite images (VDP 1.9.10, manual 8.6a): the firmware patch adds ESC[83 (size, "wide"), ESC[84 (1 bit a pixel) and
  ESC[85 (1 byte a pixel), followed by binary image bytes; `VdpTerminal` emulates them only for 1.9.10, vdp.h has
  `vdp_sprite_size`, `vdp_sprite_bits`, `vdp_sprite_pixels` and `vdp_version`. Tests in VdpTests.
- Games on the VDP (1.11, manual 8.6b): `examples/c/vdp_games` holds the eleven games with `lib/scm/vgfx.h` (the gfx.h
  functions as escape sequences: nearest palette colour, the 40-column text layer, rows of bitmaps with relative
  commands, firmware 1.9.9/1.9.10 found with ESC[6n) and `lib/scm/vgame.h` (the game.h names: a key of the card is a
  short press, the mouse is asked with ESC[9n every picture and is also paddle and dial). File > Games shows the
  Display card set or the VDP set; Play switches VDP mode to the game's. In VDP mode keys on the picture are sent once,
  without repeat, like the card's keyboard. `VdpGameTests` start, play and quit each game in the aZ80 simulator with
  the VDP emulation; the pictures are screenshots of the emulation reduced to 320 x 240.
  The chess program for the VDP (`examples/c/vdp_games/chess`, made from examples/c/chess by a script, not kept)
  has its own small VDP layer, as vgfx.c does not fit below its tables at E900h; messages and the typed line are under
  the board, clicks come from the mouse answers. `VdpGameTests.Vdp_chess_plays_with_mouse_and_keys` checks the end
  address and plays with mouse and keys.

## WiFi (TcpLink, firmware/Z180WiFiBridge)

![Graphics over WiFi](docs/images/main-window-wifi.png)

- The ESP32-C3 on serial B (GPIO 9/10, 115200) joins the home WiFi - the regular network from
  `secrets.h`, the AUX network when that does not connect within 12 s - as `z180.local` and passes TCP
  port 2323 unchanged to and from serial B. USB serial: `?` shows IP, RSSI and byte counts.
- In Z180 Studio choose "SC126 board" and enter `z180.local` (or an IP) in the port box.
- SCM starts with its console on serial A after every reset (ROM byte 0040h), so reset (DTR) and
  `CONSOLE 2` go through the USB adapter when it is plugged in; a silent SCM is switched
  automatically when connecting. Without the USB cable: press reset and type CONSOLE 2 on serial A.
- Measured on the board: reset + console switch 1.1-2.1 s, 2 KB download + verify 1.6 s,
  line step 68-81 ms, instruction step 56-64 ms.
- Graphics on `GFX_CONSOLE` (device 0 = SCM's current console) reach the Display card over WiFi too.
- `secrets.h` (WiFi credentials) and `firmware/backup` are git-ignored.
- Tests: `WifiLinkTests` against a simulated bridge (TCP <-> simulator serial B); real board:
  `dotnet test --filter Category=BoardWifi` (shares the "Real board" collection with Category=Board).

## Simulator model (Z180.Core.Machine)

- `Z180Chip`: CPU, MMU (CBAR/CBR/BBR), internal I/O at ICR base, ASCI0/1 (baud rate, character timing,
  4-byte RX FIFO), PRT0/1, FRC, CSI/O (byte transfer to a delegate), DCNTL wait states, refresh,
  CCR/CMR clock (phi = 9.216 MHz after reset, 18.432 MHz after SCM sets CCR).
  Not modelled yet: DMA transfers (registers only), power-down modes.
- `Sc126Board`: two 512 KB flash images (U1 SCM / U2 RomWBW, jumper P3), 512 KB RAM, LEDs 0Dh, RTC/SPI
  latch 0Ch (stub), SC717 PIO 68h, SC718 CTC 88h (clocked at phi), Z80 daisy chain on INT0 (CTC before PIO).
  Empty ports return the last data-bus byte (SCM's floating-bus test depends on it). Flash writes ignored.
- Register read-back after SCM boot is identical to the board (snapshot read with `I` on 2026-11-24).
- `roms/`: the SCM ROM image of the board (Stephen C Cousins, free for non-commercial use, see SCM-Copyright.txt).

## Third-party test programs

`tests/Z180.Core.Tests/zex`: ZEXDOC and ZEXALL by Frank D. Cringle (GPL, see `zex/LICENSE`), sources and
binaries from github.com/agn453/ZEXALL. They exercise the Z80 instruction set including undocumented
opcodes, so they run on the core's Z80 model; the Z180 model traps those opcodes like the real chip.
