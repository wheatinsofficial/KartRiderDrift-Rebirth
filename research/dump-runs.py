# 把一段内存里的可打印 ASCII 连续串按长度过滤输出，用来读名字池。
import ctypes, sys, re
from ctypes import wintypes
k32=ctypes.WinDLL('kernel32',use_last_error=True)
pid=int(sys.argv[1]); addr=int(sys.argv[2],0); size=int(sys.argv[3],0); mint=int(sys.argv[4]) if len(sys.argv)>4 else 4
h=k32.OpenProcess(0x0410,False,pid)
buf=(ctypes.c_char*size)(); got=ctypes.c_size_t()
if not k32.ReadProcessMemory(h,ctypes.c_void_p(addr),buf,size,ctypes.byref(got)): raise SystemExit('read failed')
for m in re.finditer(rb'[\x20-\x7e]{4,80}', bytes(buf.raw[:got.value])):
    s=m.group().decode('ascii')
    if len(s)>=mint and not set(s)<=set('._/') : print(hex(addr+m.start()), s)
