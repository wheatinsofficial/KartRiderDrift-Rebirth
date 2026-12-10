"""定位 UE4 的名字池块数组（FNamePool::Blocks），并换算某个字符串的名字索引。

做法：已知目标字符串位于某个 64KB 块内，就在 exe 映像里找"指向该块基址"的指针；
块指针往往成组出现（块数组），用这一点进一步确认。

用法：python find-fnamepool.py <pid> <目标字符串所在绝对地址>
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

    def q(self, a):
        b = self.read(a, 8)
        return struct.unpack('<Q', b)[0] if b and len(b) == 8 else None


BLOCK = 0x10000       # FNamePool 每块 64KB


def main(pid, target):
    m = Mem(pid)
    print('exe base=%x size=%x  目标字符串=%x' % (m.base, m.size, target))

    # 反推可能的块基址：64KB 对齐、且目标落在块内
    cands = set()
    for align in (BLOCK, 0x1000):
        base = target & ~(align - 1)
        for delta in range(0, align * 1, 0x1000):
            b = base + delta
            if b <= target < b + BLOCK:
                cands.add(b)
    print('块基址候选 %d 个，最小的：%s' % (len(cands), hex(min(cands))))

    # 在 exe 映像里找指向这些块基址的 8 字节值
    CH = 4 << 20
    addr = m.base
    found = []
    while addr < m.base + m.size:
        n = min(CH, m.base + m.size - addr)
        buf = m.read(addr, n)
        if not buf:
            addr += n
            continue
        mv = memoryview(buf)
        for off in range(0, len(buf) - 8, 8):
            v = struct.unpack_from('<Q', mv, off)[0]
            if v in cands:
                found.append((addr + off, v))
        addr += n

    print('找到指向这些块的指针 %d 个' % len(found))
    for a, v in found[:20]:
        # 往前后看，判断是不是一个块指针数组
        neigh = []
        for d in range(-8 * 4, 8 * 5, 8):
            q = m.q(a + d)
            if q and (q & 0xFFFF) == 0:
                neigh.append(hex(q))
        print('  ptr@%x -> %x   附近块指针: %s' % (a, v, ' '.join(neigh[:6])))

    if not found:
        return
    # 取第一个指针所在的数组：往回走到连续块指针的起点
    a0 = found[0][0]
    while True:
        prev = m.q(a0 - 8)
        if prev and (prev & 0xFFFF) == 0:
            a0 -= 8
        else:
            break
    # 找出该数组里目标块的下标
    idx = 0
    p = a0
    block_index = None
    for i in range(0, 9000):
        q = m.q(p + i * 8)
        if q == found[0][1]:
            block_index = i
            break
    print('\n块数组起点=%x  目标块下标=%s' % (a0, block_index))
    if block_index is not None:
        offset = target - found[0][1]
        name_index = (block_index << 16) | offset
        print('>>> 名字索引 = 0x%X  (block=%d offset=0x%X)' % (name_index, block_index, offset))


if __name__ == '__main__':
    main(int(sys.argv[1]), int(sys.argv[2], 0))
