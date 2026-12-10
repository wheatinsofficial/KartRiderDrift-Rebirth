# 反查一段代码里引用的字符串常量：解析常见的 RIP 相对取址指令，
# 把目标地址当 ASCII/UTF-16 字符串读出来。没有符号表时用来猜函数用途。
import ctypes, struct, sys
from ctypes import wintypes
k32 = ctypes.WinDLL('kernel32', use_last_error=True)
psapi = ctypes.WinDLL('psapi', use_last_error=True)
psapi.EnumProcessModulesEx.argtypes = [wintypes.HANDLE, ctypes.c_void_p, wintypes.DWORD, ctypes.POINTER(wintypes.DWORD), wintypes.DWORD]
psapi.GetModuleInformation.argtypes = [wintypes.HANDLE, wintypes.HMODULE, ctypes.c_void_p, wintypes.DWORD]
k32.ReadProcessMemory.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t, ctypes.POINTER(ctypes.c_size_t)]

class MODULEINFO(ctypes.Structure):
    _fields_ = [("lpBaseOfDll", ctypes.c_void_p), ("SizeOfImage", wintypes.DWORD), ("EntryPoint", ctypes.c_void_p)]

pid = int(sys.argv[1]); rva = int(sys.argv[2], 0); size = int(sys.argv[3], 0) if len(sys.argv) > 3 else 0x400
h = k32.OpenProcess(0x0410, False, pid)
mods = (wintypes.HMODULE * 64)(); need = wintypes.DWORD()
psapi.EnumProcessModulesEx(h, ctypes.byref(mods), ctypes.sizeof(mods), ctypes.byref(need), 0x03)
info = MODULEINFO(); psapi.GetModuleInformation(h, mods[0], ctypes.byref(info), ctypes.sizeof(info))
base = info.lpBaseOfDll

def rpm(addr, n):
    buf = (ctypes.c_char * n)(); got = ctypes.c_size_t()
    if not k32.ReadProcessMemory(h, ctypes.c_void_p(addr), buf, n, ctypes.byref(got)): return None
    return bytes(buf.raw[:got.value])

code = rpm(base + rva, size)
if not code: raise SystemExit('read fail')

def read_str(addr):
    d = rpm(addr, 96)
    if not d: return None
    # ascii
    end = d.find(b'\0')
    if 0 < end <= 0x60:
        s = d[:end]
        if all(32 <= b < 127 for b in s) and len(s) >= 3: return s.decode('ascii')
    return None

hits = []
for i in range(len(code) - 7):
    # 48 8D /r  lea r64, [rip+disp32]    ; 48 8B /r mov r64, [rip+disp32]
    if code[i] == 0x48 and code[i+1] in (0x8d, 0x8b) and (code[i+2] & 0xc7) == 0x05:
        disp = struct.unpack_from('<i', code, i + 3)[0]
        tgt = base + rva + i + 7 + disp
        s = read_str(tgt)
        if s: hits.append((rva + i, hex(tgt), s))
seen = set()
for off, tgt, s in hits:
    if s in seen: continue
    seen.add(s)
    print("+%06x -> %s  %r" % (off, tgt, s))
print("--- total refs:", len(hits))
