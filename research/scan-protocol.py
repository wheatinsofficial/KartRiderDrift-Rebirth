# 在客户端进程内存里扫协议名（Pq*/Pr*）：这些名字由客户端自己持有，
# 扫出来就是客户端会发的/会收的完整接口清单，用来核对我们本地实现了多少。
import ctypes, re, sys, collections
from ctypes import wintypes
k32 = ctypes.WinDLL('kernel32', use_last_error=True)

class MBI(ctypes.Structure):
    _fields_ = [("BaseAddress", ctypes.c_void_p), ("AllocationBase", ctypes.c_void_p),
                ("AllocationProtect", wintypes.DWORD), ("__a1", wintypes.DWORD),
                ("RegionSize", ctypes.c_size_t), ("State", wintypes.DWORD),
                ("Protect", wintypes.DWORD), ("Type", wintypes.DWORD), ("__a2", wintypes.DWORD)]

pat = re.compile(rb'P[qr][A-Z][A-Za-z0-9_]{2,48}')
def main():
    pid = int(sys.argv[1]); out = sys.argv[2] if len(sys.argv) > 2 else None
    h = wintypes.HANDLE(k32.OpenProcess(0x0410, False, pid))
    addr = 0; info = MBI(); names = collections.Counter()
    while k32.VirtualQueryEx(h, ctypes.c_void_p(addr), ctypes.byref(info), ctypes.sizeof(info)):
        size = info.RegionSize
        if info.State == 0x1000 and not (info.Protect & 0x101) and 0 < size < 200*1024*1024:
            buf = (ctypes.c_char * size)(); got = ctypes.c_size_t()
            if k32.ReadProcessMemory(h, ctypes.c_void_p(addr), buf, size, ctypes.byref(got)):
                for m in pat.findall(bytes(buf.raw[:got.value])):
                    try: names[m.decode('ascii')] += 1
                    except UnicodeDecodeError: pass
        addr += size
        if addr > 0x7fffffffffff: break
    pq = sorted(n for n in names if n.startswith('Pq'))
    pr = sorted(n for n in names if n.startswith('Pr'))
    print("Pq %d / Pr %d" % (len(pq), len(pr)))
    for n in pq: print(n)
    if out:
        open(out, 'w', encoding='utf-8').write("\n".join(pq + ['--'] + pr))

main()
