"""从 pakchunk0 批量提取指定名字的文件（修复后的解密/解压路径）。"""
import sys
from pathlib import Path
import pakx

out = Path(sys.argv[1])
out.mkdir(parents=True, exist_ok=True)
names = sys.argv[2:]

b, ver, foff, fsz = pakx.load_index()
files = pakx.read_fdi(b, foff, fsz)
for want in names:
    hit = None
    for fn, eo in files:
        if fn.lower().endswith(want.lower()):
            hit = (fn, eo)
            break
    if not hit:
        print('missing', want)
        continue
    fn, eo = hit
    e = pakx.entry(b, eo)
    try:
        d = pakx.extract(b, e)
    except Exception as ex:
        print('ERR', fn, ex)
        continue
    dest = out / Path(fn).name
    dest.write_bytes(d)
    print('%-64s comp=%d enc=%d usize=%-7d got=%d -> %s' % (fn[-64:], e['comp'], e['enc'], e['usize'], len(d), dest))