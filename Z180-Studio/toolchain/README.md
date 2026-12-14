# Toolchain of Z180 Studio

The assembler and C compiler Z180 Studio uses, so that a fresh clone builds programs without further
installation. Made by `tools/make_toolchain.py` from the full packages:

| Folder | Content | Origin and licence |
|---|---|---|
| `zmac` | zmac 18oct2022, Z80/Z180 macro assembler | George Phillips and others, http://48k.ca/zmac.html |
| `z88dk` | the part of z88dk 2.3 for Windows needed for the Z80 target with the classic library and SDCC | https://github.com/z88dk/z88dk - Clarified Artistic License (`z88dk/LICENSE`); z88dk-zsdcc is SDCC (GPL) |
| `z88dk/bin/libstdc++-6.dll`, `libgcc_s_seh-1.dll`, `libwinpthread-1.dll` | the MinGW-w64 C++ runtime that z88dk-zsdcc.exe (64 bit) needs; z88dk 2.3 for Windows does not bring it along | MinGW-w64 GCC runtime, taken from Git for Windows 2.55 (mingw64\bin): libstdc++ and libgcc under GPL 3 with the GCC Runtime Library Exception 3.1, winpthreads under an MIT licence - texts in `mingw-runtime` |

Without the three runtime DLLs the C compiler does not start on a PC that has no MinGW programs (such as Git for
Windows) on its PATH: Windows reports 0xC0000135, DLL not found, and C programs are not built (assembler works).

The files are unchanged; only the parts that are not needed are left out (other targets, sources,
examples, the new library). Another toolchain folder can be set as `ToolchainRoot` in the settings file.
