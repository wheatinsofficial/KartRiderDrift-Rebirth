# 扫客户端内存里的 URL 主机名，统计出现次数，用来定位它到底在连谁的服务器。
import ctypes, re, sys, collections
from ctypes import wintypes
k32 = ctypes.WinDLL('kernel32', use_last_error=True)
class MBI(ctypes.Structure):
    _fields_ = [("BaseAddress", ctypes.c_void_p), ("AllocationBase", ctypes.c_void_p),
                ("AllocationProtect", wintypes.DWORD), ("__a1", wintypes.DWORD),
                ("RegionSize", ctypes.c_size_t), ("State", wintypes.DWORD),
                ("Protect", wintypes.DWORD), ("Type", wintypes.DWORD), ("__a2", wintypes.DWORD)]
pat = re.compile(rb'https?://([A-Za-z0-9][A-Za-z0-9\.\-]{3,60})')
pid = int(sys.argv[1])
h = wintypes.HANDLE(k32.OpenProcess(0x0410, False, pid))
addr = 0; info = MBI(); hosts = collections.Counter()
while k32.VirtualQueryEx(h, ctypes.c_void_p(addr), ctypes.byref(info), ctypes.sizeof(info)):
    size = info.RegionSize
    if info.State == 0x1000 and not (info.Protect & 0x101) and 0 < size < 200*1024*1024:
        buf = (ctypes.c_char * size)(); got = ctypes.c_size_t()
        if k32.ReadProcessMemory(h, ctypes.c_void_p(addr), buf, size, ctypes.byref(got)):
            for m in pat.findall(bytes(buf.raw[:got.value])):
                hosts[m.decode('ascii', 'replace')] += 1
    addr += size
    if addr > 0x7fffffffffff: break
for n, c in hosts.most_common(60):
    print(c, n)
