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
| S3 | Build pipeline zmac + z88dk | open |
| S4 | WPF window, simulator debugging | open |
| S5 | Board link COM30 | open |
| S6 | Graphics display | open |
| S7 | WiFi bridge | open |
| S8 | Manual, help, installer | open |

## Build and test

```
dotnet build Z180Studio.slnx
dotnet test tests/Z180.Core.Tests --filter "Category!=Long"          # unit tests, < 1 s
dotnet test tests/Z180.Core.Tests -c Release --filter "Category=Long" # ZEXDOC + ZEXALL, ~4 min
```

## Simulator model (Z180.Core.Machine)

- `Z180Chip`: CPU, MMU (CBAR/CBR/BBR), internal I/O at ICR base, ASCI0/1 (baud rate, character timing,
  4-byte RX FIFO), PRT0/1, FRC, CSI/O (byte transfer to a delegate), DCNTL wait states, refresh,
  CCR/CMR clock (phi = 9.216 MHz after reset, 18.432 MHz after SCM sets CCR).
  Not modelled yet: DMA transfers (registers only), power-down modes.
- `Sc126Board`: two 512 KB flash images (U1 SCM / U2 RomWBW, jumper P3), 512 KB RAM, LEDs 0Dh, RTC/SPI
  latch 0Ch (stub), SC717 PIO 68h, SC718 CTC 88h (clocked at phi), Z80 daisy chain on INT0 (CTC before PIO).
  Empty ports return the last data-bus byte (SCM's floating-bus test depends on it). Flash writes ignored.
- `roms/`: the SCM ROM image of the board (Stephen C Cousins, free for non-commercial use, see SCM-Copyright.txt).

## Third-party test programs

`tests/Z180.Core.Tests/zex`: ZEXDOC and ZEXALL by Frank D. Cringle (GPL, see `zex/LICENSE`), sources and
binaries from github.com/agn453/ZEXALL. They exercise the Z80 instruction set including undocumented
opcodes, so they run on the core's Z80 model; the Z180 model traps those opcodes like the real chip.
