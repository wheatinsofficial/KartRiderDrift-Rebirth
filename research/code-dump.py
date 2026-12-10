# 按 exe 内的相对地址 dump 机器码，用来判断自旋循环/条件等待的实际写法。
# 客户端带壳，磁盘上的 exe 与内存里已解壳的映像不同，只能从进程里读。
import ctypes, sys
from ctypes import wintypes
k32 = ctypes.WinDLL('kernel32', use_last_error=True)
psapi = ctypes.WinDLL('psapi', use_last_error=True)
pid = int(sys.argv[1])

h = wintypes.HANDLE(k32.OpenProcess(0x0410, False, pid))
if not h:
    raise SystemExit("OpenProcess failed")

mods = (wintypes.HMODULE * 1024)()
need = wintypes.DWORD()
if not psapi.EnumProcessModules(h, ctypes.byref(mods), ctypes.sizeof(mods), ctypes.byref(need)):
    raise SystemExit("EnumProcessModules failed count=%d err=%d" % (need.value, ctypes.get_last_error()))

class MODULEINFO(ctypes.Structure):
    _fields_ = [("lpBaseOfDll", ctypes.c_void_p), ("SizeOfImage", wintypes.DWORD), ("EntryPoint", ctypes.c_void_p)]

mi = MODULEINFO()
first = wintypes.HMODULE(mods[0])
if not psapi.GetModuleInformation(h, first, ctypes.byref(mi), ctypes.sizeof(mi)):
    raise SystemExit("GetModuleInformation failed")
base = mi.lpBaseOfDll
print("base=%x image=%x" % (base, mi.SizeOfImage))

def dump(rva, ln):
    buf = (ctypes.c_char * ln)()
    got = ctypes.c_size_t()
    if not k32.ReadProcessMemory(h, ctypes.c_void_p(base + rva), buf, ln, ctypes.byref(got)):
        print("--- rva %x  读取失败" % rva)
        return
    b = bytes(buf.raw[:got.value])
    print("--- rva %x  abs %x" % (rva, base + rva))
    for i in range(0, len(b), 16):
        print("  %08x  %s" % (rva + i, " ".join("%02x" % c for c in b[i:i + 16])))

for arg in sys.argv[3:]:
    dump(int(arg, 0), int(sys.argv[2], 0))
