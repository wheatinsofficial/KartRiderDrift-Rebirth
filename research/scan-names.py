# 扫描客户端内存中的 ASCII 短标识符，按关键词过滤，用来枚举反射属性名。
import ctypes, re, sys, collections
from ctypes import wintypes
k32 = ctypes.WinDLL('kernel32', use_last_error=True)
class MBI(ctypes.Structure):
    _fields_ = [("BaseAddress", ctypes.c_void_p), ("AllocationBase", ctypes.c_void_p),
                ("AllocationProtect", wintypes.DWORD), ("__a1", wintypes.DWORD),
                ("RegionSize", ctypes.c_size_t), ("State", wintypes.DWORD),
                ("Protect", wintypes.DWORD), ("Type", wintypes.DWORD), ("__a2", wintypes.DWORD)]
pat = re.compile(rb'[A-Za-z][A-Za-z0-9_]{2,40}')
pid = int(sys.argv[1]); want = [w.lower() for w in sys.argv[2:]]
h = wintypes.HANDLE(k32.OpenProcess(0x0410, False, pid))
addr = 0; info = MBI(); names = collections.Counter()
while k32.VirtualQueryEx(h, ctypes.c_void_p(addr), ctypes.byref(info), ctypes.sizeof(info)):
    size = info.RegionSize
    if info.State == 0x1000 and not (info.Protect & 0x101) and 0 < size < 200*1024*1024:
        buf = (ctypes.c_char * size)(); got = ctypes.c_size_t()
        if k32.ReadProcessMemory(h, ctypes.c_void_p(addr), buf, size, ctypes.byref(got)):
            for m in pat.findall(bytes(buf.raw[:got.value])):
                s = m.decode('ascii')
                low = s.lower()
                if any(w in low for w in want) and not s.startswith(('_','Default','/Script')):
                    names[s] += 1
    addr += size
    if addr > 0x7fffffffffff: break
for n, c in names.most_common(400):
    print(c, n)
