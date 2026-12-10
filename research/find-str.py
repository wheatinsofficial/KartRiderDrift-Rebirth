# 在运行中进程的内存里找 ASCII 字符串，用来确认反射名（UStruct 属性名）等标识符。
import ctypes, sys
from ctypes import wintypes

k32 = ctypes.WinDLL('kernel32', use_last_error=True)

class MBI(ctypes.Structure):
    _fields_ = [("BaseAddress", ctypes.c_void_p), ("AllocationBase", ctypes.c_void_p),
                ("AllocationProtect", wintypes.DWORD), ("__alignment1", wintypes.DWORD),
                ("RegionSize", ctypes.c_size_t), ("State", wintypes.DWORD),
                ("Protect", wintypes.DWORD), ("Type", wintypes.DWORD), ("__alignment2", wintypes.DWORD)]

MEM_COMMIT = 0x1000
PAGE_NOACCESS = 0x01
PAGE_GUARD = 0x100

def main():
    pid = int(sys.argv[1]); needles = [s.encode() for s in sys.argv[2:]]
    h = k32.OpenProcess(0x0410, False, pid)
    if not h: raise SystemExit("OpenProcess failed")
    h = wintypes.HANDLE(h)
    addr = 0; info = MBI(); hits = {n: [] for n in needles}
    total = 0
    while k32.VirtualQueryEx(h, ctypes.c_void_p(addr), ctypes.byref(info), ctypes.sizeof(info)):
        size = info.RegionSize
        if info.State == MEM_COMMIT and not (info.Protect & PAGE_NOACCESS) and not (info.Protect & PAGE_GUARD) and size < 200*1024*1024:
            buf = (ctypes.c_char * size)()
            got = ctypes.c_size_t()
            if k32.ReadProcessMemory(h, ctypes.c_void_p(addr), buf, size, ctypes.byref(got)):
                data = bytes(buf.raw[:got.value]); total += len(data)
                for n in needles:
                    i = data.find(n)
                    while i >= 0:
                        if len(hits[n]) < 4: hits[n].append(hex(addr + i))
                        i = data.find(n, i + 1)
        addr += size
        if addr > 0x7fffffffffff: break
    print("scanned %.1f MB" % (total/1048576.0))
    for n in needles:
        print("%-24s %s" % (n.decode(errors='replace'), hits[n] if hits[n] else "NOT FOUND"))

main()
