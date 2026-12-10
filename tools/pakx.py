# KartRider Drift pakchunk0-WindowsNoEditor.pak entry extractor (v11, AES-256-ECB index)
import os, struct, subprocess, sys, zlib
from pathlib import Path

# 游戏安装目录（含 KartDrift 文件夹）从环境变量读，缺省用当前目录。
#   set KARTRIFT_GAME_DIR=E:\SteamLibrary\steamapps\common\KartRider Drift
GAME = Path(os.environ.get('KARTRIFT_GAME_DIR', '.'))
PAK = GAME / 'KartDrift/Content/Paks/pakchunk0-WindowsNoEditor.pak'
KEY = '81D17527F7B00BB2FE1E61CBCBA5D340FAD33885C375958F07AF4C64B01B39E4'
MAG = b'\xe1\x12\x6f\x5a'

_AES = None
def dec(d):
    """AES-256-ECB decrypt, no padding (pure-python via `cryptography`)."""
    global _AES
    if len(d) % 16:
        d = d[:len(d) - (len(d) % 16)]
    if not d:
        return b''
    if _AES is None:
        from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes
        _AES = Cipher(algorithms.AES(bytes.fromhex(KEY)), modes.ECB())
    dc = _AES.decryptor()
    return dc.update(d) + dc.finalize()

class R:
    def __init__(self, b): self.b = b; self.o = 0
    def take(self, n):
        v = self.b[self.o:self.o+n]; self.o += n
        if len(v) != n: raise EOFError('need %d at %d' % (n, self.o-n))
        return v
    def u32(self): return struct.unpack('<I', self.take(4))[0]
    def i32(self): return struct.unpack('<i', self.take(4))[0]
    def u64(self): return struct.unpack('<Q', self.take(8))[0]
    def s(self):
        n = struct.unpack('<i', self.take(4))[0]
        if n < 0:  # UTF-16, -n chars
            c = -n
            return self.take(c*2).decode('utf-16le','replace').rstrip('\0')
        if n < 100000:  # UTF-8
            return self.take(n).rstrip(b'\0').decode('utf-8','replace')
        # custom: positive length where low 16 bits are UTF-16 char count
        c = struct.unpack('<H', self.b[self.o-4:self.o-2])[0]
        return self.take(c*2).decode('utf-16le','replace').rstrip('\0')

def load_index():
    b = PAK.read_bytes()
    i = b.rfind(MAG)
    ver, idx, size = struct.unpack_from('<IQQ', b, i+4)
    r = R(dec(b[idx:idx+size]))
    r.s()                      # mount point
    r.u32()                    # num entries
    if ver >= 10:
        r.u64()                # path hash seed
        if r.u32():            # path hash index
            r.u64(); r.u64(); r.take(20)
        if r.u32():            # full directory index
            foff, fsz = struct.unpack('<QQ', r.take(16)); r.take(20)
        else:
            foff, fsz = 0, 0
    encsize = r.u32()          # encrypted index auth blob (rest)
    return b, ver, foff, fsz

def read_fdi(b, foff, fsz):
    fr = R(dec(b[foff:foff+fsz]))
    files = []
    nd = fr.u32()
    for _ in range(nd):
        dn = fr.s(); nf = fr.u32()
        for j in range(nf):
            fn = fr.s(); eo = fr.i32()
            files.append((dn.lstrip('/')+fn, eo))
    return files

_blob = None
def blob(b):
    global _blob
    if _blob is None:
        i = b.rfind(MAG)
        ver, idx, size = struct.unpack_from('<IQQ', b, i+4)
        r = R(dec(b[idx:idx+size]))
        r.s(); r.u32(); r.u64()
        if r.u32(): r.u64(); r.u64(); r.take(20)
        if r.u32(): foff, fsz = struct.unpack('<QQ', r.take(16)); r.take(20)
        encsize = r.u32()
        _blob = r.take(encsize)
    return _blob

def entry(b, eo):
    r = R(blob(b)[eo:])
    bits = r.u32()
    comp = (bits >> 23) & 0x3f
    enc = (bits >> 22) & 1
    bc = (bits >> 6) & 0xffff
    cbs = bits & 0x3f
    if cbs == 0x3f: cbs = r.u32()
    else: cbs <<= 11
    def vi(bit): return r.u32() if bits & (1 << bit) else r.u64()
    offset = vi(31); usize = vi(30)
    csize = usize if comp == 0 else vi(29)
    ah = r.take(20) if bits & (1 << 22) else b''
    blocks = []
    if bc == 1:
        blocks = [(0, csize)]  # single block descriptors are implicit in UE4.22+ paks
    elif bc > 1:
        for k in range(bc):
            bo = vi(28); bu = vi(27)
            blocks.append((bo, bu))
    if bits & (1 << 26): r.take(4)
    e = dict(comp=comp, enc=enc, offset=offset, usize=usize, csize=csize, blocks=blocks, cbs=cbs, ah=ah)
    # fallback: compact record may point at a full FPakEntry record followed by data
    try:
        head = b[offset:offset+24]
        if len(head) == 24:
            o0, cs0, us0 = struct.unpack_from('<QQQ', head, 0)
            m0 = struct.unpack_from('<I', head, 24)[0] if False else struct.unpack_from('<I', b[offset+24:offset+28])[0]
            if o0 == 0 and cs0 == csize and us0 == usize and m0 == comp:
                cnt = struct.unpack_from('<I', b[offset+48:offset+52])[0]  # after 20-byte hash at +28
                rec_blocks = []
                p = offset + 52
                for k in range(cnt):
                    s0, e0 = struct.unpack_from('<QQ', b, p); p += 16
                    rec_blocks.append((s0, e0))
                if cnt == 0:
                    rec_blocks = [(73, 73 + csize)]
                e['fullrec'] = True
                e['blocks'] = rec_blocks
                return e
    except Exception:
        pass
    return e

OODLE = None
def oodle_decompress(src, usize):
    """oo2core 的实际 ABI 是 14 个参数（12 个声明 + 2 个内部参数），
    按 12 个声明会崩；照原样传 14 个即可（冒烟测试 30000B 往返通过）。"""
    global OODLE
    import ctypes
    if OODLE is None:
        local = Path(__file__).parent / 'oo2core_9_win64.dll'
        cands = [local] + list(GAME.rglob('oo2core*win64*.dll'))
        cands = [c for c in cands if c.exists()]
        if not cands: raise RuntimeError('no oo2core dll')
        OODLE = ctypes.CDLL(str(cands[0]))
        fn = OODLE.OodleLZ_Decompress
        fn.restype = ctypes.c_longlong
        fn.argtypes = ([ctypes.c_char_p, ctypes.c_longlong, ctypes.c_char_p, ctypes.c_longlong]
                       + [ctypes.c_int] * 3 + [ctypes.c_void_p] * 6 + [ctypes.c_int])
    fn = OODLE.OodleLZ_Decompress
    out = ctypes.create_string_buffer(usize)
    n = fn(src, len(src), out, usize, 0, 0, 0, None, None, None, None, None, None, 3)
    if n != usize: raise RuntimeError('oodle fail %d (want %d)' % (n, usize))
    return out.raw[:n]

def blocks_of(b, e):
    """返回 [(记录内起点, 真实压缩字节数, 存储字节数)]。
    存储字节数 = 下一个块起点（或 csize 末尾）− 本块起点；加密时按 16 补齐，
    所以真实字节数比存储字节数小，必须解密后再截断。"""
    out = []
    if not e['blocks']:
        return [(0, e['csize'], e['csize'])]
    for k, (s, en) in enumerate(e['blocks']):
        real = en - s
        if k + 1 < len(e['blocks']):
            stored = e['blocks'][k + 1][0] - s
        else:
            stored = real + (-real % 16) if e['enc'] else real
        out.append((s, real, stored))
    return out


def extract(b, e):
    comp, enc, offset, usize, cbs = e['comp'], e['enc'], e['offset'], e['usize'], e['cbs']
    if comp == 0:
        # 未压缩：完整记录 53 字节（method 0），数据紧跟其后
        start = 53 if e.get('fullrec') else 0
        stored = usize + (-usize % 16) if enc else usize
        raw = b[offset + start: offset + start + stored]
        if enc:
            raw = dec(raw[:len(raw) - len(raw) % 16])
        return raw[:usize]
    out = bytearray()
    for (s, real, stored) in blocks_of(b, e):
        raw = b[offset + s: offset + s + stored]
        if enc:
            raw = dec(raw[:len(raw) - len(raw) % 16])
        raw = raw[:real]
        left = usize - len(out)
        if comp == 1:
            exp = left if len(e['blocks']) <= 1 else min(cbs or left, left)
            out += oodle_decompress(raw, exp)
        elif comp == 2:
            out += zlib.decompress(raw)
        else:
            raise RuntimeError('comp %d unsupported' % comp)
    return bytes(out[:usize])

if __name__ == '__main__':
    b, ver, foff, fsz = load_index()
    files = read_fdi(b, foff, fsz)
    print('pak v%d files %d' % (ver, len(files)))
    mode = sys.argv[1] if len(sys.argv) > 1 else 'find'
    if mode == 'find':
        pat = sys.argv[2].lower()
        for fn, eo in files:
            if pat in fn.lower(): print(fn, eo)
    elif mode == 'get':
        target = sys.argv[2]; outp = Path(sys.argv[3])
        for fn, eo in files:
            if fn.lower() == target.lower():
                e = entry(b, eo)
                data = extract(b, e)
                outp.write_bytes(data)
                print('extracted', fn, len(data), '->', outp)
                break
        else:
            print('not found:', target)
