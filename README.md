# Z180 System

Z180 Studio: editor, assembler, C compiler, simulator and debugger for two computers that run the Small
Computer Monitor, the SC126 (Z180) and the aZ80 (Z80).

<p>
<img width="32%" src="images/Z180-System-Board-USB.jpg" alt="The SC126 (Z180) with the USB adapter on serial A" />
<img width="32%" src="images/Z180-System-Board-WIFI.jpg" alt="The SC126 (Z180) with the ESP32-C3 WiFi bridge on serial A" />
<img width="32%" src="images/aZ80b.jpg" alt="The aZ80 (Z80)" />
</p>

The SC126 over USB, the SC126 over WiFi, and the aZ80. More photos in [images](images).

## The aZ80 and its VDP card

The aZ80 computer and its VDP video card were designed and written by **Frank Hellmann**:
[aZ80_Computer](https://github.com/attraktorhh/aZ80_Computer). The VDP card (a Raspberry Pi Pico 2 with HDMI output,
USB keyboard and mouse, and a beeper) is a terminal for the aZ80's serial line that draws text, graphics and sprites
from ANSI escape sequences.

<img width="60%" src="images/aZ80-VDP.jpg" alt="The aZ80 with the VDP card: HDMI, power and serial, USB hub for keyboard and mouse, and SW2 (left = PC, right = VDP)" />

The VDP card sits on top of the aZ80: HDMI to the monitor, power and the serial USB cable to the PC, a USB hub for
keyboard and mouse, and the switch SW2 (left = PC: Z180 Studio sends to the aZ80; right = VDP: the card's keyboard and
mouse do). Z180 Studio loads programs with SW2 on PC; to play with the card's keyboard and mouse, or to start programs
from the card's flash, set it to VDP (manual 8.6c and 8.6d).

Z180 Studio emulates the VDP card (firmware 1.9.9) and runs its games on the real card. For this the card's firmware
was slightly modified, as version 1.9.10: corrections of some escape sequences, sprites with their own images, mouse
buttons that are released again, and programs loaded at full speed from the card's own flash (the input switch can
stay on the card). The changes have been sent to Frank Hellmann; the firmware itself is his and is not part of this
repository. Z180 Studio uses the palette, font and logo sprite of his firmware with his permission.

## Download (ready to run)

Open [Releases](../../releases/latest), download `Z180Studio-<version>-win-x64.zip`, unpack it to a folder you can
write to (best without spaces in its path) and start `Z180Studio.exe`. Windows 10 or 11, 64 bit; Visual Studio
and .NET are not needed. The manual is in the zip and on F1.

## Folders

| Folder | Content |
|---|---|
| `Z180-Studio` | source of Z180 Studio, firmware, toolchain, examples, tests ([README](Z180-Studio/README.md)) |
| `Z80-System` | hardware documentation of the aZ80 |
| `docs` | the manual (PDF) |
| `images` | photos |

To build from source: .NET 10 SDK, then open `Z180-Studio/Z180Studio.slnx` or run `Z180-Studio/tools/Publish-Z180Studio.ps1`.

## Licence

MIT for this project's own work (Z180 Studio, its libraries, examples, firmware and documentation): see
[LICENSE](LICENSE). These parts are by others and keep their own terms:

| Part | Author and terms |
|---|---|
| `Z180-Studio/roms` | Small Computer Monitor by Stephen C Cousins: free for non-commercial use, see `SCM-Copyright.txt`; EfexMon 1.1 by M. Peker (in the aZ80 ROM image) |
| `Z180-Studio/toolchain` | zmac (George Phillips and others) and z88dk (Clarified Artistic License; z88dk-zsdcc is SDCC, GPL): see its [README](Z180-Studio/toolchain/README.md) |
| `Z80-System` | aZ80 hardware documentation: the aZ80 by Frank Hellmann ([aZ80_Computer](https://github.com/attraktorhh/aZ80_Computer)), Attraktor e.V. and the card authors; `Z80.pdf` |
| `Z180-Studio/src/Z180.Core/Graphics/VdpTables.cs` | palette, 8 x 8 font and default sprite of the aZ80 VDP firmware 1.9.9 by Frank Hellmann, used with his permission (taken from its bitmaps.ino by `tools/make_vdp_tables.py`) |
