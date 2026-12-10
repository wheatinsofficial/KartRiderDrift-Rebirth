"""定位 UE4 全局对象数组（FUObjectArray）——按自洽性判据，不依赖 ObjLastNonGCIndex。

关键约束（同一处内存里这几个数必须互相吻合）：
    MaxChunks == ceil(MaxElements / 65536)
    0 < NumElements <= MaxElements
    Objects 指针指向堆，且 chunk[0] 里的第一项是非空对象，其首字（虚表）在 exe 映像内

用法：python find-gobjects.py <pid> [--verbose]
"""
import ctypes
import struct
import sys
from ctypes import wintypes

k32 = ctypes.WinDLL('kernel32', use_last_error=True)
psapi = ctypes.WinDLL('psapi', use_last_error=True)
k32.OpenProcess.restype = wintypes.HANDLE
k32.ReadProcessMemory.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_void_p,
                                  ctypes.c_size_t, ctypes.POINTER(ctypes.c_size_t)]
psapi.EnumProcessModules.argtypes = [wintypes.HANDLE, ctypes.POINTER(wintypes.HMODULE),
                                     wintypes.DWORD, ctypes.POINTER(wintypes.DWORD)]

PER = 65536          # 每个 chunk 的对象数
ITEM = 0x18          # FUObjectItem 大小


class MODULEINFO(ctypes.Structure):
    _fields_ = [("lpBaseOfDll", ctypes.c_void_p), ("SizeOfImage", wintypes.DWORD),
                ("EntryPoint", ctypes.c_void_p)]


psapi.GetModuleInformation.argtypes = [wintypes.HANDLE, wintypes.HMODULE,
                                       ctypes.POINTER(MODULEINFO), wintypes.DWORD]


class Mem:
    def __init__(self, pid):
        self.h = k32.OpenProcess(0x0410, False, pid)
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

    def q(self, addr):
        b = self.read(addr, 8)
        return struct.unpack('<Q', b)[0] if b and len(b) == 8 else None

    def in_image(self, a):
        return a is not None and self.base <= a < self.base + self.size


def main(pid, verbose):
    m = Mem(pid)
    print('exe base=%x size=%x' % (m.base, m.size))
    step = 8
    lo, hi = m.base, m.base + m.size
    CH = 4 << 20
    addr = lo
    hits = []
    while addr < hi:
        n = min(CH, hi - addr)
        buf = m.read(addr, n)
        if not buf:
            addr += n
            continue
        mv = memoryview(buf)
        for off in range(0, len(buf) - 0x30, step):
            maxel = struct.unpack_from('<i', mv, off + 0x20)[0]
            if maxel <= 20000 or maxel > 40000000:
                continue
            num = struct.unpack_from('<i', mv, off + 0x24)[0]
            if num <= 0 or num > maxel:
                continue
            maxch = struct.unpack_from('<i', mv, off + 0x28)[0]
            numch = struct.unpack_from('<i', mv, off + 0x2C)[0]
            want = (maxel + PER - 1) // PER
            if maxch != want or numch <= 0 or numch > maxch:
                continue
            objarr = struct.unpack_from('<Q', mv, off + 0x10)[0]
            if objarr == 0:
                continue
            hits.append((addr + off, maxel, num, maxch, numch, objarr))
        addr += n

    print('自洽候选 %d 个' % len(hits))
    good = []
    for g, maxel, num, maxch, numch, objarr in hits:
        chunk0 = m.q(objarr)
        item0 = m.q(chunk0) if chunk0 else None
        vt0 = m.q(item0) if item0 else None
        okc = 0
        for t in range(8):
            k = int(num * (t + 0.5) / 8)
            cp = m.q(objarr + (k // PER) * 8)
            it = m.q(cp + (k % PER) * ITEM) if cp else None
            if it and m.in_image(m.q(it)):
                okc += 1
        tag = 'OK' if okc >= 6 else '  '
        if verbose or okc >= 6:
            print('%s global=%x rva=%x max=%d num=%d chunks=%d/%d Objects=%x 抽查=%d/8  首对象虚表=%s'
                  % (tag, g, g - m.base, maxel, num, numch, maxch, objarr, okc,
                     hex(vt0) if vt0 else 'n/a'))
        if okc >= 6:
            good.append((g, objarr, num))

    if good:
        g, objarr, num = good[0]
        print('\n>>> GObjects = 0x%X  (rva 0x%X)   Objects=0x%X   Num=%d' % (g, g - m.base, objarr, num))
    else:
        print('\n未找到，检查判据')
    return good


if __name__ == '__main__':
    main(int(sys.argv[1]), '--verbose' in sys.argv)
