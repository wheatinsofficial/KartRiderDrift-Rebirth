import ctypes, sys
from ctypes import wintypes
k32 = ctypes.WinDLL('kernel32', use_last_error=True)
pid=int(sys.argv[1]); addr=int(sys.argv[2],0); size=int(sys.argv[3],0)
h=wintypes.HANDLE(k32.OpenProcess(0x0410,False,pid))
buf=(ctypes.c_char*size)(); got=ctypes.c_size_t()
if not k32.ReadProcessMemory(h,ctypes.c_void_p(addr),buf,size,ctypes.byref(got)): raise SystemExit("read failed")
data=bytes(buf.raw[:got.value])
txt=data.decode('utf-16-le',errors='replace')
out=[]
for ch in txt:
    o=ord(ch)
    out.append(ch if 32<=o<0x2fff and o not in (0x3000,) else ('\n' if o in (0,0x0a) else '.'))
print(''.join(out))
