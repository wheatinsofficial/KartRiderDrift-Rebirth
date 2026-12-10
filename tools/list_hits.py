import json
from pathlib import Path
import pakx

b, ver, foff, fsz = pakx.load_index()
files = pakx.read_fdi(b, foff, fsz)
names = sorted(fn for fn, _ in files)
Path('pak-filelist.txt').write_text('\n'.join(names), encoding='utf-8')
print('total', len(names))
keys = ['Protocol', 'Packet', 'MyInfo', 'LevelUp', 'Reward', 'Level', 'Exp', 'Rider', 'Profile', 'TimeAttack']
for k in keys:
    hit = [n for n in names if k.lower() in n.lower()]
    print('%-12s %d' % (k, len(hit)))
    for n in hit[:14]:
        print('    ', n)