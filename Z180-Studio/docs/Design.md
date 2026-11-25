# Z180 Studio - design draft

Status: APPROVED 2026-11-24 with decisions D1-D8 as recommended (D2: CONSOLE 2 via USB; D3: no reset wire). Steps S1-S8 done 2026-11-24 (Z180 Studio 1.0); the CYD firmware is written but not flashed. Section 6: the aZ80 (Z80) system, Z180 Studio 1.1.

Z180 Studio replaces ZASMO (2024, .NET 8, Prism + Syncfusion) as the development environment for the
SC126 Z180 system. It follows IM6100 Studio: one .NET 10 WPF window (Fluent dark), a core library with
its own unit tests, a simulator of the whole computer, a board link, a manual (Markdown -> PDF, F1) and
a help window (F2), installed with a Publish script and a desktop shortcut.

## 1. What it must do

| # | Requirement | How |
|---|---|---|
| R1 | Assembler programs | zmac (as in ZASMO, keeps the existing `.z` demos) -> Intel HEX + listing |
| R2 | C programs | z88dk 2.3 `zcc +z180` with zsdcc (tested 2026-11-24: builds at `CRT_ORG_CODE=0x8000`), C and inline/linked assembler |
| R3 | Simulator and real board | same Run/Step/Breakpoint commands; target switch Simulator / Board (USB) / Board (WiFi) |
| R4 | Debugging | run, stop, step into, step over, run to cursor, several breakpoints, registers (main + alternate, flags, IX, IY, SP, I, R, MMU), memory, disassembly, C source lines |
| R5 | Virtual I/O | LED port 0x0D, SC717 PIO (0x68) ports A/B with switches for inputs and LEDs for outputs, SC718 CTC (0x88) channel state |
| R6 | WiFi | the ESP32-C3 on serial B becomes a transparent WiFi bridge; the IDE talks TCP instead of USB |
| R7 | Graphics display | an emulated 320x240 display in the IDE, driven by escape frames from programs in the simulator or on the board; the CYD display stays usable |
| R8 | Console, help, manual | terminal pane to SCM/CP/M, F2 help window (instructions, SCM commands and API, graphics frames, library), F1 manual PDF |

## 2. Facts it builds on (checked 2026-11-24)

- SC126: Z8S180 at 18.432 MHz, internal I/O relocated to 0xC0 (ASCI0/1, PRT, MMU, DMA), LEDs at 0x0D,
  ROM U1 = SCM S6, U2 = RomWBW, jumper P3 selects. Console serial A = FTDI USB adapter, 115200 8N1.
- SCM answers a CR with `Small Computer Monitor - SC126` and `*`. ZASMO used its text commands:
  Intel HEX paste, `G`, `B`, `S`, `R`, `M`, and the board mod P8-Reset <- serial A CTS (PC RTS resets the Z180).
- SCM breakpoints and single steps replace an instruction by `RST 28`; an unexpected `RST 28` stops with
  "Trap" and the registers. So the IDE can plant several breakpoints itself. `CONSOLE B` moves the
  monitor to serial B.
- SCM 1.3.1 source and the SC126 ROM image (`SCM-S6-2022-10-16-Monitor-v131-BIOS-v131-SC126.hex`) are in
  History\...\SmallComputerWorkshop. The ROM version on the board is still to be read (D5).
- z88dk 2.3 (zcc, zsdcc, sccz80, z88dk-z80asm, targets z180/scz180) is unpacked in History\Z88DK;
  SDCC itself is not installed (ZASMO pointed at an old X: path).
- Today's C3 firmware (SerialToWiFiHHB) only forwards 0x08 graphics frames as UDP to the display/HHB
  side; the console does not go over WiFi.

## 3. Architecture

```
Z180Studio.slnx
  src/Z180.Core        CPU + system simulator, toolchain runner, listing/map parser,
                       SCM link protocol, graphics frame decoder, help data (no WPF)
  src/Z180.Studio      WPF window: editor, panes, view models
  tests/Z180.Core.Tests
  firmware/WiFiBridge  ESP32-C3 PlatformIO project (R6)
  lib/                 gfx.inc (zmac), gfx.h + gfx.c (z88dk), scm.h (SCM API from C)
  examples/            LED, PIO, CTC, console, C demos, graphics demos
  tools/               Publish-Z180Studio.ps1, manual_pdf.py, make_help.py
  docs/                Design.md, Manual.md -> Manual.pdf
```

**Simulator.** A Z80 core (documented + undocumented flags) with the Z180 additions (MLT, TST, TSTIO,
IN0/OUT0, OTIM/OTDM..., SLP, TRAP on illegal opcodes), the MMU (CBAR/CBR/BBR, 1 MB physical: 512 KB ROM,
512 KB RAM), ASCI0/1, PRT0/1 and the SC126 board (LEDs, ROM/RAM, RTC as a stub). It boots the real SCM
ROM image, so the console in the simulator is the real monitor and the program sees the same RST 30 API
as on the board. SC717 PIO and SC718 CTC are modelled for the modes the examples use (byte in/out, bit
mode, CTC timer and counter, interrupt mode 2). Cycle counting gives a virtual clock of 18.432 MHz, so
delays and the CTC run in board time. Verified with the ZEXDOC/ZEXALL instruction exercisers (D7) and by
comparing register traces with the board.

**Build.** One project = one main file (`.z`/`.asm` or `.c`). zmac or zcc runs in the background; the IDE
reads the HEX, the listing (zmac `.lst`) or the map + `-debug` C line symbols (z88dk) into one
address <-> source-line table, which drives breakpoints, the current-line marker and the disassembly.

**Debug engine.** One interface, two implementations:
- *Simulator*: direct access to CPU and memory; breakpoints are checked by the core (no memory patching).
- *Board*: SCM text protocol over a byte stream (USB serial or TCP). Reset by RTS, download as Intel HEX,
  breakpoints as `RST 28` bytes written with `M`, step with SCM `S` (or a planted `RST 28` at the
  predicted next instruction for step over), registers parsed from the stop message, memory with `M`,
  I/O with `I`/`O`. Same idea as IM6100 Studio 1.4.

**Graphics.** A documented frame format on the program's output stream:
`0x08 <command> <parameters>` (the escape of the existing demos), commands such as clear, colour, pixel,
line, rectangle, filled rectangle, circle, text, sprite/bitmap and flush. The IDE separates frames from
console text and draws them on a 320x240 canvas (simulator and board). The same frames go to the CYD
display server, which gets the same command set. Libraries `gfx.inc` and `gfx.h` wrap the frames.

**WiFi.** New C3 firmware: station on the home WiFi (fixed IP or mDNS name), TCP port = transparent
serial B, a second TCP/UDP port for graphics to the CYD, and optionally a GPIO that resets the Z180 (D3).
In WiFi mode the board runs its monitor on serial B (`CONSOLE B`, or an SCM configuration with B as
default - D2). The IDE transport is then TCP; everything above it is identical.

**Window.** Editor (AvalonEdit, MIT, D6: syntax colouring for Z180 assembler and C, breakpoint gutter,
current line), toolbar (target, build, run, stop, step, step over, reset, download), panes for console,
registers, memory, disassembly, I/O (LEDs/PIO/CTC), graphics display, build output. Settings remember
port, address and layout.

## 4. Steps (each ends tested and committed; the user sees the result before the next one)

| Step | Content | Done when |
|---|---|---|
| S1 | Repository, solution, Z180 CPU core + tests | ZEXDOC passes; Z180 instructions unit-tested |
| S2 | SC126 system model, boots SCM ROM | the simulator shows the SCM prompt and runs the LED demo from the console |
| S3 | Build pipeline zmac + z88dk, line tables | ZASMO demos and a C test build; addresses map to lines |
| S4 | WPF window, editor, simulator debugging, I/O pane | step/breakpoints/registers in asm and C in the simulator |
| S5 | Board link over USB | download, run, breakpoints, step, registers on the board == simulator trace |
| S6 | Graphics protocol, libraries, display pane (+ CYD firmware update) | a demo draws the same picture in sim, IDE-from-board and on the CYD |
| S7 | C3 WiFi bridge firmware + TCP transport | S5 tests pass over WiFi without USB data |
| S8 | Manual, help window, examples, publish script, shortcut | installed Z180 Studio 1.0, manual PDF on F1 |

ZASMO stays untouched in History as the reference.

## 5. Decisions

| # | Question | Recommendation |
|---|---|---|
| D1 | Assembler | zmac for assembler files (existing demos, ZASMO listings); z88dk-z80asm only inside C builds. No own assembler (unlike IM6100 Studio, the Z180 instruction set is large and zmac is proven). |
| D2 | Monitor port in WiFi mode | `CONSOLE B` sent by the IDE over USB once, or a rebuilt SCM ROM with serial B as default console (needs reprogramming U1 - later, only if wanted) |
| D3 | Reset over WiFi | small mod: C3 GPIO (open drain) to P8 reset, like the RTS mod on serial A |
| D4 | Repository | local git in H:\Z180-System (installers, zips and ZASMO bin/obj ignored); GitHub (private) later |
| D5 | SCM version | read the board's version (`?`/banner) and use the matching ROM image in the simulator |
| D6 | Editor control | AvalonEdit NuGet package (MIT) - first external UI package; needed for C/asm colouring and the gutter |
| D7 | Test programs | ZEXDOC/ZEXALL (public, GPL) downloaded into tests/ - needs your OK for the download |
| D8 | Toolchain location | z88dk and zmac copied to I:\Z180-Toolchain (like the other toolchains on I:), path in settings |

## 6. Extension: the aZ80 (Z80) system (Z180 Studio 1.1, 2026-11-24)

Request: the IDE should also work with the user's second computer, the aZ80 (Attraktor e.V., hardware in
`X:\Projects\Applications\Z80_Attraktor\aZ80_Computer\Hardware`), over USB.

Facts checked on the board (2026-11-24):
- Z80 at 3.6864 MHz; 6850 ACIA at 80h/81h, 57600 8N1; DIO card at port 00h (LEDs out, buttons in);
  RAM 8000h-FFFFh; 4000h-7FFFh empty (floating bus).
- The ROM is not the documented BIOS/EfexMon set: it runs **SCM 1.0.0 configuration R1 "for Attraktor
  aZ80 system"** (0000h-1FFFh) plus EfexMon 1.1 (2000h-3FFFh). Read out with `M` into
  `roms/SCM-100-R1-aZ80-EfexMon11.hex`. Banner "Small Computer Monitor - RC2014".
- SCM 1.0 has the same commands and the same register/memory formats as 1.3.1; a planted RST 28 stops
  with "Trap" and PC = the RST; `RESET` restarts the monitor; HEX download at full 57600 is reliable
  (256 bytes in 0.15 s, verified).
- SCM's delay API is calibrated for 7.3728 MHz: 500 ms take 998 ms on the board (and in the simulator).
- No reset line from the USB adapter.

Design: one `SystemProfile` (SC126 / aZ80) selects the simulated machine (`ISimMachine`: `Sc126Board` or
the new `Az80Board` with `Acia6850`; the CPU core's Z80 model now has Zilog clock states), the board
link (`SerialPortLink` with baud and without reset line; `ScmTarget` with baud, CPU and a reset that uses
SCM's `RESET` or asks for the reset button), the build (`zmac -z` vs `--z180`, `-D__AZ80__` vs
`-D__SC126__`, `scm.h` ports), the I/O card (DIO LEDs and buttons) and the examples menu (`examples/aZ80`,
shared examples marked "(SC126 and aZ80)"). Both simulated machines stay alive; switching resets the
one that becomes active.

Verified: simulator tests (boot banner, Z80 timing, ACIA, delay factor, builds and runs of the examples,
the SCM board protocol against the simulated SCM 1.0) and `Category=Az80Board` tests on the real aZ80
(reset, download/verify, entry, steps, breakpoints, registers, C line steps, exit), plus the IDE in
script mode on the real board.

## 7. Reset over WiFi (Z180 Studio 1.2, bridge firmware 1.1, 2026-11-25)

Replaces decision D3 as an option: the ESP32-C3 pulls /RESET (GPIO 3) and types `CONSOLE 2` on serial A
(GPIO 4, inverted UART), each through an NPN transistor; control port TCP 2324 (`?`, `RESET`, `TEST`,
`UNWIRED`). `TEST` resets twice - after the first round SCM is on serial B, so only a real reset gives the
second prompt - and stores the result; without it Z180 Studio behaves as in 1.1.1. Considered and rejected:
ROM byte 0040h = 2 (USB console silent after every reset), SCM's `RESET` (cold start, back to serial A).
Checked: simulated wired bridge (reset of a running program, F5, errors), the firmware's pins on the C3,
normal WiFi debugging with firmware 1.1 on the board. Open: the wiring itself.

**Update (1.2.1, firmware 1.2):** the user moved the bridge to serial A, where SCM answers after every reset:
no `CONSOLE 2`, one transistor (GPIO 3 to /RESET, built 2026-11-25). The firmware recognises the port by SCM's
banner (`OK A` / `OK B`) and passes the banner on. Verified on the board: `TEST` OK A, reset 1.05 s (bridge) /
1.27 s (app), three resets of a running endless loop, F5 over a running program, graphics pixel-identical.
