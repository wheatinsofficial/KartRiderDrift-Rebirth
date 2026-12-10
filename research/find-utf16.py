# 在进程内存里按 UTF-16LE 搜索（UE 的 FString 就是这个编码）。
import ctypes, sys
from ctypes import wintypes
k32 = ctypes.WinDLL('kernel32', use_last_error=True)
class MBI(ctypes.Structure):
    _fields_ = [("BaseAddress", ctypes.c_void_p), ("AllocationBase", ctypes.c_void_p),
                ("AllocationProtect", wintypes.DWORD), ("__a1", wintypes.DWORD),
                ("RegionSize", ctypes.c_size_t), ("State", wintypes.DWORD),
                ("Protect", wintypes.DWORD), ("Type", wintypes.DWORD), ("__a2", wintypes.DWORD)]
pid = int(sys.argv[1]); needles = [(s, s.encode('utf-16-le')) for s in sys.argv[2:]]
h = wintypes.HANDLE(k32.OpenProcess(0x0410, False, pid))
addr = 0; info = MBI(); hits = {s: [] for s, _ in needles}
while k32.VirtualQueryEx(h, ctypes.c_void_p(addr), ctypes.byref(info), ctypes.sizeof(info)):
    size = info.RegionSize
    if info.State == 0x1000 and not (info.Protect & 0x101) and 0 < size < 200*1024*1024:
        buf = (ctypes.c_char * size)(); got = ctypes.c_size_t()
        if k32.ReadProcessMemory(h, ctypes.c_void_p(addr), buf, size, ctypes.byref(got)):
            data = bytes(buf.raw[:got.value])
            for s, n in needles:
                i = data.find(n)
                while i >= 0:
                    if len(hits[s]) < 6: hits[s].append(hex(addr + i))
                    i = data.find(n, i + 1)
    addr += size
    if addr > 0x7fffffffffff: break
for s, _ in needles:
    print("%-28s %s" % (s, hits[s] if hits[s] else "NOT FOUND"))
