"""在进程内存里汇总客户端注册过的协议类型名（Pq* 请求 / Pc* 推送）。

客户端把协议名当字符串常量保存，运行时明文可见。汇总出来就能知道
"服务端还能主动推哪些包"，据此判断客户端在等什么。

用法：python scan-protocols.py <pid>
"""
import ctypes
import re
import sys
from ctypes import wintypes

k32 = ctypes.WinDLL('kernel32', use_last_error=True)
k32.OpenProcess.restype = wintypes.HANDLE
k32.ReadProcessMemory.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_void_p,
                                  ctypes.c_size_t, ctypes.POINTER(ctypes.c_size_t)]
k32.VirtualQueryEx.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t]


class MEMORY_BASIC_INFORMATION(ctypes.Structure):
    _fields_ = [("BaseAddress", ctypes.c_void_p), ("AllocationBase", ctypes.c_void_p),
                ("AllocationProtect", wintypes.DWORD), ("RegionSize", ctypes.c_size_t),
                ("State", wintypes.DWORD), ("Protect", wintypes.DWORD),
                ("Type", wintypes.DWORD)]


PAT = re.compile(rb'(?:Pq|Pc)[A-Z][A-Za-z0-9]{3,40}')


def main(pid):
    h = k32.OpenProcess(0x0410, False, pid)
    if not h:
        raise SystemExit('OpenProcess failed')
    mbi = MEMORY_BASIC_INFORMATION()
    addr = 0x10000
    found = {}
    CH = 8 << 20
    while addr < 0x7FFFFFFF0000:
        if not k32.VirtualQueryEx(h, ctypes.c_void_p(addr), ctypes.byref(mbi), ctypes.sizeof(mbi)):
            break
        base = mbi.BaseAddress or 0
        size = mbi.RegionSize or 0
        if size == 0:
            addr += 0x1000
            continue
        # 只读可读的已提交区域，跳过映射文件（游戏资源几百 MB，没必要扫）
        if mbi.State == 0x1000 and (mbi.Protect & 0xEE) and mbi.Type != 0x40000:
            off = 0
            while off < size:
                n = min(CH, size - off)
                buf = ctypes.create_string_buffer(n)
                got = ctypes.c_size_t()
                if k32.ReadProcessMemory(h, ctypes.c_void_p(base + off), buf, n, ctypes.byref(got)):
                    for mt in PAT.finditer(buf.raw[:got.value]):
                        s = mt.group().decode()
                        found[s] = found.get(s, 0) + 1
                off += n
        addr = base + size

    pq = sorted(k for k in found if k.startswith('Pq'))
    pc = sorted(k for k in found if k.startswith('Pc'))
    print('Pq 共 %d 个，Pc 共 %d 个' % (len(pq), len(pc)))
    print('\n--- Pc（服务端推送）---')
    for k in pc:
        print('  ', k)
    print('\n--- Pq 中含关键字的 ---')
    for k in pq:
        if re.search(r'Ready|Start|Load|Game|Track|Race|Wait|Enter|Leave|Stage', k):
            print('  ', k)


if __name__ == '__main__':
    main(int(sys.argv[1]))
