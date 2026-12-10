"""探测客户端当前所处阶段：遍历 GObjects，解析每个对象的 FName，按关键词归类。

用法：python probe-stage.py <pid> [--all]

build 15490952 上实测锚点：
    GObjects      rva 0x69C28A0  (+0x10 Objects, +0x24 NumElements)
    FNamePool     rva 0x6986150  (Blocks 数组，条目步长 2)
    UObjectBase   +0x08 Flags / +0x0C InternalIndex / +0x10 Class
                  +0x18 NamePrivate (ComparisonIndex u32, Number u32) / +0x20 Outer
"""
import ctypes
import struct
import sys
from collections import Counter
from ctypes import wintypes

k32 = ctypes.WinDLL('kernel32', use_last_error=True)
psapi = ctypes.WinDLL('psapi', use_last_error=True)
k32.OpenProcess.restype = wintypes.HANDLE
k32.ReadProcessMemory.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_void_p,
                                  ctypes.c_size_t, ctypes.POINTER(ctypes.c_size_t)]
psapi.EnumProcessModules.argtypes = [wintypes.HANDLE, ctypes.POINTER(wintypes.HMODULE),
                                     wintypes.DWORD, ctypes.POINTER(wintypes.DWORD)]

GOBJECTS_RVA = 0x69C28A0
FNAMEPOOL_RVA = 0x6986150
PER = 65536
ITEM = 0x18

GROUPS = {
    '赛道/地图': ['track', 'map', 'level', 'circuit', 'course'],
    '房间/比赛': ['room', 'race', 'match', 'timeattack', 'practice', 'trial'],
    '大厅/车库': ['lobby', 'garage', 'shop', 'store', 'mainmenu', 'frontend'],
    '加载': ['loading', 'wait', 'prepare', 'streamlevel', 'async'],
    '玩家': ['playercontroller', 'pawn', 'kart', 'rider'],
}


class MODULEINFO(ctypes.Structure):
    _fields_ = [("lpBaseOfDll", ctypes.c_void_p), ("SizeOfImage", wintypes.DWORD),
                ("EntryPoint", ctypes.c_void_p)]


psapi.GetModuleInformation.argtypes = [wintypes.HANDLE, wintypes.HMODULE,
                                       ctypes.POINTER(MODULEINFO), wintypes.DWORD]


class Mem:
    def __init__(self, pid):
        self.h = k32.OpenProcess(0x0410, False, pid)
        if not self.h:
            raise SystemExit('OpenProcess 失败，权限不足？')
        mods = (wintypes.HMODULE * 1024)()
        need = wintypes.DWORD()
        psapi.EnumProcessModules(self.h, mods, ctypes.sizeof(mods), ctypes.byref(need))
        mi = MODULEINFO()
        psapi.GetModuleInformation(self.h, mods[0], ctypes.byref(mi), ctypes.sizeof(mi))
        self.base, self.size = mi.lpBaseOfDll, mi.SizeOfImage

    def read(self, addr, size):
        buf = ctypes.create_string_buffer(size)
        got = ctypes.c_size_t()
        if not k32.ReadProcessMemory(self.h, ctypes.c_void_p(addr), buf, size, ctypes.byref(got)):
            return None
        return buf.raw[:got.value]

    def u64(self, a):
        b = self.read(a, 8)
        return struct.unpack('<Q', b)[0] if b and len(b) == 8 else None

    def u32(self, a):
        b = self.read(a, 4)
        return struct.unpack('<I', b)[0] if b and len(b) == 4 else None


class NamePool:
    def __init__(self, m):
        self.m = m
        self.blocks_addr = m.base + FNAMEPOOL_RVA
        self.cache = {}
        self.block_cache = {}

    def block(self, i):
        if i not in self.block_cache:
            self.block_cache[i] = self.m.u64(self.blocks_addr + i * 8)
        return self.block_cache[i]

    def name(self, idx):
        if idx in self.cache:
            return self.cache[idx]
        try:
            b = self.block(idx >> 16)
            if not b:
                return None
            entry = b + (idx & 0xFFFF) * 2
            head = self.m.read(entry, 2)
            if not head:
                return None
            h = struct.unpack('<H', head)[0]
            if h == 0:
                return None
            wide = h & 1
            ln = (h >> 6) & 0x3FF
            if ln == 0 or ln > 256:
                return None
            raw = self.m.read(entry + 2, ln * (2 if wide else 1))
            if not raw:
                return None
            s = raw.decode('utf-16-le', 'replace') if wide else raw.decode('latin-1', 'replace')
            self.cache[idx] = s
            return s
        except Exception:
            return None


def main(pid):
    m = Mem(pid)
    g = m.base + GOBJECTS_RVA
    num = m.u32(g + 0x24)
    arr = m.u64(g + 0x10)
    print('base=%x  GObjects=%x  num=%d  arr=%x' % (m.base, g, num or 0, arr or 0))
    if not num or not arr:
        raise SystemExit('GObjects 不可读')

    pool = NamePool(m)
    hits = {k: [] for k in GROUPS}
    kinds = Counter()
    named = 0
    cur = 0
    for i in range(num):
        ci = i // PER
        if i % PER == 0:
            cur = m.u64(arr + ci * 8)
        if not cur:
            continue
        obj = m.u64(cur + (i % PER) * ITEM)
        if not obj:
            continue
        ni = m.u32(obj + 0x18)
        if ni is None:
            continue
        nm = pool.name(ni)
        if not nm:
            continue
        named += 1
        low = nm.lower()
        for grp, keys in GROUPS.items():
            if any(k in low for k in keys):
                if len(hits[grp]) < 40:
                    hits[grp].append(nm)
                break

    print('可解析名字的对象: %d / %d' % (named, num))
    print()
    for grp in GROUPS:
        lst = hits[grp]
        print('### %s  命中 %d' % (grp, len(lst)))
        seen = set()
        out = []
        for n in lst:
            if n in seen:
                continue
            seen.add(n)
            out.append(n)
        print('   ' + ', '.join(out[:25]))
        print()


if __name__ == '__main__':
    main(int(sys.argv[1]))
