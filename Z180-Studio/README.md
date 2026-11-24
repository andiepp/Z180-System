# Z180 Studio

Development environment for the SC126 Z180 system (Z8S180, SCM / RomWBW, SC717 PIO, SC718 CTC):
assembler and C programs, a simulator of the whole computer, debugging on the simulator and the real
board (USB or WiFi), virtual I/O, an emulated graphics display, console, help and manual.
Successor of ZASMO (History\SC126_Z180_Motherboard\ZASMO). Design and steps: [docs/Design.md](docs/Design.md).

## Status

| Step | Content | State |
|---|---|---|
| S1 | Z180 CPU core + tests | done: ZEXDOC/ZEXALL pass (Z80 model), Z180 instructions, TRAP, timing, interrupts unit-tested |
| S2 | SC126 system model, boots SCM | done: SCM S6 1.3.1 boots, `help`/`devices` identical to the board, hex download + `g 8000` LED demo at 209.9 ms period; runs 4x real time |
| S3 | Build pipeline zmac + z88dk | done: all 13 ZASMO demos assemble (byte-identical to their old listings), C programs build and run under SCM in the simulator, address <-> line maps for asm and C |
| S4 | WPF window, simulator debugging | done: editor (AvalonEdit), build, run, breakpoints on source lines, line and instruction steps, registers/flags/memory editable, disassembly, LEDs/PIO/CTC with virtual PIO inputs, SCM console; verified with scripted runs |
| S5 | Board link COM30 | open |
| S6 | Graphics display | open |
| S7 | WiFi bridge | open |
| S8 | Manual, help, installer | open |

## Build and test

```
dotnet build Z180Studio.slnx
dotnet test tests/Z180.Core.Tests --filter "Category!=Long&Category!=Board"   # unit + toolchain tests, ~20 s
dotnet test tests/Z180.Core.Tests -c Release --filter "Category=Long" # ZEXDOC + ZEXALL, ~4 min
dotnet test tests/Z180.Core.Tests --filter "Category=Board"          # real SC126 on COM30, ~2 min
```

## Build pipeline (Z180.Core.Build)

Toolchains in `I:\Z180-Toolchain` (zmac 18oct2022, z88dk 2.3), set in `ToolchainSettings`.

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

- Run `src/Z180.Studio/bin/Debug/net10.0-windows/Z180Studio.exe` (installer and shortcut come with S8).
- F7 build, F5 start/continue (reset, load, `G 8000` in SCM), F11 start and stop at entry / step into,
  F10 step over, Shift+F11 step out, Ctrl+F10 run to cursor, F9 breakpoint, F6 pause, Shift+F5 reset.
- Steps follow source lines where the line map knows the PC (C and assembler), machine instructions
  elsewhere or with "Instruction steps".
- Script mode for checks without mouse/keyboard (window opens without focus, settings untouched):
  `Z180Studio.exe file.c --bp 13 --build --start --wait 2500 --over 1 --shot a.png --exit`
  (also `--entry`, `--continue`, `--step N`, `--type TEXT`, `--pio A|B HEX`, `--tab N`).
- Debugging goes through `IDebugTarget` (Core/Debugging); `SimulatorSession` runs the board on its own
  thread in real time or as fast as possible. The board target follows in S5.

## The real board (Z180.Core.Debugging.ScmTarget)

![Debugging hello.c on the SC126](docs/images/main-window-board.png)

The board target talks to SCM S6 1.3.1 on serial A (COM30, 115200):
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
