# Toolchain of Z180 Studio

The assembler and C compiler Z180 Studio uses, so that a fresh clone builds programs without further
installation. Made by `tools/make_toolchain.py` from the full packages:

| Folder | Content | Origin and licence |
|---|---|---|
| `zmac` | zmac 18oct2022, Z80/Z180 macro assembler | George Phillips and others, http://48k.ca/zmac.html |
| `z88dk` | the part of z88dk 2.3 for Windows needed for the Z80 target with the classic library and SDCC | https://github.com/z88dk/z88dk - Clarified Artistic License (`z88dk/LICENSE`); z88dk-zsdcc is SDCC (GPL) |

The files are unchanged; only the parts that are not needed are left out (other targets, sources,
examples, the new library). Another toolchain folder can be set as `ToolchainRoot` in the settings file.
