#!/usr/bin/env python3
"""Builds the help of Z180 Studio (src/Z180.Studio/Help/help.json) from the reference
chapter of the manual (docs/Manual.md, "## 9. Reference"): every table row | Name | Code |
Description | becomes an entry with its section, the other names of the same table as related
entries, and example lines from the section's code blocks. The manual stays the one place
where instructions and functions are described; a test checks that every mnemonic the
assembler knows has an entry.

    python tools/make_help.py
"""

import json
import os
import re

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..')
SRC = os.path.join(ROOT, 'docs', 'Manual.md')
OUT = os.path.join(ROOT, 'src', 'Z180.Studio', 'Help', 'help.json')


def clean(text):
    """Markdown cell -> plain text."""
    text = re.sub(r'\[([^\]]+)\]\([^)]*\)', r'\1', text)
    text = text.replace('**', '').replace('\\|', '|')
    text = re.sub(r'`([^`]*)`', r'\1', text)
    return re.sub(r'\s+', ' ', text).strip()


def cells(line):
    parts = re.split(r'(?<!\\)\|', line.strip())
    return [p.strip() for p in parts[1:-1]]


def main():
    lines = open(SRC, encoding='utf-8').read().splitlines()
    start = next(i for i, l in enumerate(lines) if l.startswith('## 9. '))
    end = next(i for i, l in enumerate(lines) if l.startswith('## 10. '))
    entries, section, table, code, in_code = [], '', None, {}, False
    for line in lines[start:end]:
        if line.startswith('```'):
            in_code = not in_code
            continue
        if in_code:
            code.setdefault(section, []).append(line.rstrip())
            continue
        if line.startswith('### '):
            section, table = line[4:].strip(), None
            continue
        if not line.startswith('|'):
            table = None
            continue
        c = cells(line)
        if len(c) < 3 or c[0] == 'Name' or set(c[0]) <= set('-:'):
            continue
        names = re.findall(r'`([^`]+)`', c[0]) or [clean(c[0])]
        if table is None:
            table = []
        for n in names:
            e = dict(name=n.strip(), code=clean(c[1]), text=clean(c[2]), section=section,
                     area=re.sub(r'^\d+\.\d+\s+', '', section), related=table, examples=[])
            entries.append(e)
            table.append(n.strip())

    for e in entries:
        e['related'] = [r for r in dict.fromkeys(e['related']) if r != e['name']][:16]
        word = re.escape(e['name'].split()[0])
        pattern = re.compile(r'(?<![\w<])' + word + r'(?![\w])') if re.match(r'^\w', e['name']) else None
        if pattern:
            e['examples'] = [l for l in code.get(e['section'], []) if pattern.search(l)][:4]

    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    with open(OUT, 'w', encoding='utf-8', newline='\n') as f:
        json.dump(entries, f, indent=1, ensure_ascii=False)
        f.write('\n')
    areas = sorted({e['area'] for e in entries}, key=lambda a: [e['area'] for e in entries].index(a))
    print(f'wrote {OUT}: {len(entries)} entries in {len(areas)} areas')


if __name__ == '__main__':
    main()
