#!/usr/bin/env python3
"""Makes the pictures of the games list (File > Games): examples/c/<game>/<game>.png, 320 x 240.

The pictures come from the screenshots the tests write during a game (GameTests, ChessTests) into
%TEMP%/z180studio-tests: run the tests first, then

    dotnet test tests/Z180.Core.Tests -c Release --filter "FullyQualifiedName~GameTests|FullyQualifiedName~ChessTests"
    python tools/make_game_pictures.py
"""

import os
import sys

from PIL import Image

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..')
SHOTS = os.path.join(os.environ.get('TEMP', '/tmp'), 'z180studio-tests')

# game folder -> screenshot of the test (in the middle of a game, on the SC126)
PICTURES = {
    'lander': 'lander-Sc126.ppm',
    'glider': 'glider-Sc126.ppm',
    'tower': 'tower-Sc126.ppm',
    'orbit': 'orbit-Sc126.ppm',
    'bits': 'bits-Sc126.ppm',
    'trail': 'trail-Sc126.ppm',
    'safe': 'safe-Sc126.ppm',
    'ice': 'ice-Sc126.ppm',
    'signal': 'signal-Sc126.ppm',
    'lanes': 'lanes-Sc126.ppm',
    'spiral': 'spiral-Sc126.ppm',
    'chess': 'chess-picked.ppm',
}

missing = 0
for game, shot in PICTURES.items():
    src = os.path.join(SHOTS, shot)
    dst = os.path.join(ROOT, 'examples', 'c', game, game + '.png')
    if not os.path.exists(src):
        print(f'missing: {src}')
        missing += 1
        continue
    Image.open(src).convert('RGB').save(dst, optimize=True)
    print(f'{dst}: {os.path.getsize(dst)} bytes')
sys.exit(1 if missing else 0)
