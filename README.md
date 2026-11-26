# Z180 System

Z180 Studio: editor, assembler, C compiler, simulator and debugger for two computers that run the Small
Computer Monitor, the SC126 (Z180) and the aZ80 (Z80).

<p>
<img width="32%" src="images/Z180-System-Board-USB.jpg" alt="The SC126 (Z180) with the USB adapter on serial A" />
<img width="32%" src="images/Z180-System-Board-WIFI.jpg" alt="The SC126 (Z180) with the ESP32-C3 WiFi bridge on serial A" />
<img width="32%" src="images/aZ80b.jpg" alt="The aZ80 (Z80)" />
</p>

The SC126 over USB, the SC126 over WiFi, and the aZ80. More photos in [images](images).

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
