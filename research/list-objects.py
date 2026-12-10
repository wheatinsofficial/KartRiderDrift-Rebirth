"""遍历 UE4 对象表（GObjects），并按需要用名字索引过滤。

对象基址布局（64 位 UE4.25+）：
    +0x00 虚表
    +0x08 ClassPrivate
    +0x10 ObjectFlags
    +0x14 InternalIndex
    +0x18 OuterPrivate
    +0x20 FName(ComparisonIndex:u32, Number:u32)

用法：
    python list-objects.py <pid>                 # 打印前 20 个对象做校准
    python list-objects.py <pid> --name 0x42994 # 找名字索引匹配的对象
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

GOBJECTS_RVA = 0x69C28A0     # 本轮在 build 15490952 上实测得到
PER = 65536
ITEM = 0x18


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

    def u64(self, a):
        b = self.read(a, 8)
        return struct.unpack('<Q', b)[0] if b and len(b) == 8 else None

    def u32(self, a):
        b = self.read(a, 4)
        return struct.unpack('<I', b)[0] if b and len(b) == 4 else None


def objects(m):
    g = m.base + GOBJECTS_RVA
    num = m.u32(g + 0x24)
    arr = m.u64(g + 0x10)
    if not num or not arr:
        raise SystemExit('GObjects 读取失败')
    chunks = {}
    for i in range(num):
        ci = i // PER
        if ci not in chunks:
            chunks[ci] = m.u64(arr + ci * 8)
        c = chunks[ci]
        if not c:
            continue
        item = c + (i % PER) * ITEM
        obj = m.u64(item)
        if not obj:
            continue
        yield i, obj


def main(pid):
    m = Mem(pid)
    g = m.base + GOBJECTS_RVA
    print('GObjects=%x num=%d' % (g, m.u32(g + 0x24)))

    if '--name' in sys.argv:
        want = int(sys.argv[sys.argv.index('--name') + 1], 0)
        print('查找 Name.ComparisonIndex = 0x%X' % want)
        n = 0
        for i, obj in objects(m):
            if m.u32(obj + 0x20) == want:
                n += 1
                print('  obj=%x  idx=%d  vtable=%x  class=%x  flags=%x  outer=%x  Number=%d'
                      % (obj, i, m.u64(obj) or 0, m.u64(obj + 8) or 0,
                         m.u32(obj + 0x10) or 0, m.u64(obj + 0x18) or 0, m.u32(obj + 0x24) or 0))
                if n >= 20:
                    break
        print('命中 %d 个' % n)
        return

    print('前 20 个对象（校准用）：')
    for k, (i, obj) in enumerate(objects(m)):
        print('  idx=%-6d obj=%x vtable=%x class=%x flags=%08x outer=%x name=%08x/%d'
              % (i, obj, m.u64(obj) or 0, m.u64(obj + 8) or 0, m.u32(obj + 0x10) or 0,
                 m.u64(obj + 0x18) or 0, m.u32(obj + 0x20) or 0, m.u32(obj + 0x24) or 0))
        if k >= 19:
            break


if __name__ == '__main__':
    main(int(sys.argv[1]))
