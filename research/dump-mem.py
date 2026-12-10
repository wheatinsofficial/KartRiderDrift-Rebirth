# 按地址 dump 一段可读内存，用可打印字符与换行还原字符串表。
import ctypes, sys
from ctypes import wintypes
k32 = ctypes.WinDLL('kernel32', use_last_error=True)
pid = int(sys.argv[1]); addr = int(sys.argv[2], 0); size = int(sys.argv[3], 0)
h = wintypes.HANDLE(k32.OpenProcess(0x0410, False, pid))
buf = (ctypes.c_char * size)(); got = ctypes.c_size_t()
if not k32.ReadProcessMemory(h, ctypes.c_void_p(addr), buf, size, ctypes.byref(got)):
    raise SystemExit("read failed")
data = bytes(buf.raw[:got.value])
out = []
for b in data:
    out.append(chr(b) if 32 <= b < 127 else ('\n' if b == 0 else '.'))
print(''.join(out))
