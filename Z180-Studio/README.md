# Z180 Studio

Development environment for the SC126 Z180 system (Z8S180, SCM / RomWBW, SC717 PIO, SC718 CTC):
assembler and C programs, a simulator of the whole computer, debugging on the simulator and the real
board (USB or WiFi), virtual I/O, an emulated graphics display, console, help and manual.
Successor of ZASMO (History\SC126_Z180_Motherboard\ZASMO). Design and steps: [docs/Design.md](docs/Design.md).

## Status

| Step | Content | State |
|---|---|---|
| S1 | Z180 CPU core + tests | done: ZEXDOC/ZEXALL pass (Z80 model), Z180 instructions, TRAP, timing, interrupts unit-tested |
| S2 | SC126 system model, boots SCM | open |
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

## Third-party test programs

`tests/Z180.Core.Tests/zex`: ZEXDOC and ZEXALL by Frank D. Cringle (GPL, see `zex/LICENSE`), sources and
binaries from github.com/agn453/ZEXALL. They exercise the Z80 instruction set including undocumented
opcodes, so they run on the core's Z80 model; the Z180 model traps those opcodes like the real chip.
