#!/usr/bin/env python3
"""Makes Z180-Studio/toolchain: zmac and the part of z88dk that Z180 Studio uses (Z80 target, classic
library, SDCC) from a full toolchain folder (zmac/zmac.exe, z88dk 2.3 for Windows). The reduced set
builds every example byte-identical to the full one.

z88dk-zsdcc.exe (64 bit) needs the MinGW-w64 C++ runtime, which z88dk 2.3 for Windows does not bring along:
libstdc++-6.dll, libgcc_s_seh-1.dll and libwinpthread-1.dll go next to it, their licence texts into
mingw-runtime. They are taken from a MinGW-w64 folder (bin and share/licenses), by default Git for Windows'.

    python tools/make_toolchain.py <full toolchain folder> [<target folder>] [<MinGW-w64 folder>]
"""

import os
import shutil
import sys

HERE = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..')
src = sys.argv[1]
dst = sys.argv[2] if len(sys.argv) > 2 else os.path.join(HERE, 'toolchain')
mingw = sys.argv[3] if len(sys.argv) > 3 else r'C:\Program Files\Git\mingw64'

TOOLS = ('zcc', 'z88dk-ucpp', 'z88dk-zsdcc', 'z88dk-copt', 'z88dk-z80asm', 'z88dk-appmake', 'z88dk-zpragma', 'm4')
LIBRARIES = ('z80_clib', 'ndos', 'z80_crt0', 'genmath', 'math16', 'math32', 'math48')


def copy(rel):
    a, b = os.path.join(src, *rel.split('/')), os.path.join(dst, *rel.split('/'))
    if os.path.isdir(a):
        shutil.copytree(a, b, dirs_exist_ok=True)
    else:
        os.makedirs(os.path.dirname(b), exist_ok=True)
        shutil.copy2(a, b)


RUNTIME = ('libstdc++-6.dll', 'libgcc_s_seh-1.dll', 'libwinpthread-1.dll')
LICENCES = (('gcc-libs/COPYING3', 'COPYING3'), ('gcc-libs/COPYING.RUNTIME', 'COPYING.RUNTIME'),
            ('libwinpthread/COPYING', 'COPYING.winpthread'))

for part in ('zmac', 'z88dk', 'mingw-runtime'):
    shutil.rmtree(os.path.join(dst, part), ignore_errors=True)

copy('zmac/zmac.exe')
copy('z88dk/LICENSE')
for tool in TOOLS:
    copy(f'z88dk/bin/{tool}.exe')
for folder in ('lib/config', 'lib/target/z80', 'lib/crt', 'include'):
    copy(f'z88dk/{folder}')
for name in os.listdir(os.path.join(src, 'z88dk', 'lib')):
    if os.path.isfile(os.path.join(src, 'z88dk', 'lib', name)):
        copy(f'z88dk/lib/{name}')
for library in LIBRARIES:
    copy(f'z88dk/lib/clibs/{library}.lib')
development = os.path.join(src, 'z88dk', 'libsrc', '_DEVELOPMENT')
for name in os.listdir(development):
    if name.startswith('sdcc_'):           # peephole and optimiser rules
        copy(f'z88dk/libsrc/_DEVELOPMENT/{name}')

for dll in RUNTIME:
    shutil.copy2(os.path.join(mingw, 'bin', dll), os.path.join(dst, 'z88dk', 'bin', dll))
os.makedirs(os.path.join(dst, 'mingw-runtime'), exist_ok=True)
for licence, name in LICENCES:
    shutil.copy2(os.path.join(mingw, 'share', 'licenses', *licence.split('/')), os.path.join(dst, 'mingw-runtime', name))

files = [os.path.join(r, f) for r, _, fs in os.walk(dst) for f in fs]
print(f'{dst}: {len(files)} files, {sum(map(os.path.getsize, files)) / 1e6:.1f} MB')
