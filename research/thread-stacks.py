# 采样客户端各线程的调用栈，把返回地址映射回模块名。
# 没有符号表，但足以看出主线程是卡在网络、磁盘、还是某个等待原语上。
import ctypes, sys, collections
from ctypes import wintypes

k32 = ctypes.WinDLL('kernel32', use_last_error=True)
psapi = ctypes.WinDLL('psapi', use_last_error=True)
ntdll = ctypes.WinDLL('ntdll')

TH32CS_SNAPTHREAD = 0x00000004
THREAD_SUSPEND_RESUME = 0x0002
THREAD_GET_CONTEXT = 0x0008
THREAD_QUERY_INFORMATION = 0x0040
CONTEXT_X64 = 0x00100001
LIST_MODULES_ALL = 0x03

class THREADENTRY32(ctypes.Structure):
    _fields_ = [("dwSize", wintypes.DWORD), ("cntUsage", wintypes.DWORD),
                ("th32ThreadID", wintypes.DWORD), ("th32OwnerProcessID", wintypes.DWORD),
                ("tpBasePri", ctypes.c_long), ("tpDeltaPri", ctypes.c_long), ("dwFlags", wintypes.DWORD)]

class MODULEINFO(ctypes.Structure):
    _fields_ = [("lpBaseOfDll", ctypes.c_void_p), ("SizeOfImage", wintypes.DWORD), ("EntryPoint", ctypes.c_void_p)]

class M128A(ctypes.Structure):
    _fields_ = [("Low", ctypes.c_ulonglong), ("High", ctypes.c_longlong)]

class CONTEXT(ctypes.Structure):
    _fields_ = [("P1Home", ctypes.c_ulonglong), ("P2Home", ctypes.c_ulonglong), ("P3Home", ctypes.c_ulonglong),
                ("P4Home", ctypes.c_ulonglong), ("P5Home", ctypes.c_ulonglong), ("P6Home", ctypes.c_ulonglong),
                ("ContextFlags", wintypes.DWORD), ("MxCsr", wintypes.DWORD),
                ("SegCs", wintypes.WORD), ("SegDs", wintypes.WORD), ("SegEs", wintypes.WORD),
                ("SegFs", wintypes.WORD), ("SegGs", wintypes.WORD), ("SegSs", wintypes.WORD), ("EFlags", wintypes.DWORD),
                ("Dr0", ctypes.c_ulonglong), ("Dr1", ctypes.c_ulonglong), ("Dr2", ctypes.c_ulonglong),
                ("Dr3", ctypes.c_ulonglong), ("Dr6", ctypes.c_ulonglong), ("Dr7", ctypes.c_ulonglong),
                ("Rax", ctypes.c_ulonglong), ("Rcx", ctypes.c_ulonglong), ("Rdx", ctypes.c_ulonglong),
                ("Rbx", ctypes.c_ulonglong), ("Rsp", ctypes.c_ulonglong), ("Rbp", ctypes.c_ulonglong),
                ("Rsi", ctypes.c_ulonglong), ("Rdi", ctypes.c_ulonglong), ("R8", ctypes.c_ulonglong),
                ("R9", ctypes.c_ulonglong), ("R10", ctypes.c_ulonglong), ("R11", ctypes.c_ulonglong),
                ("R12", ctypes.c_ulonglong), ("R13", ctypes.c_ulonglong), ("R14", ctypes.c_ulonglong),
                ("R15", ctypes.c_ulonglong), ("Rip", ctypes.c_ulonglong)]

pid = int(sys.argv[1])
_h = k32.OpenProcess(0x0400 | 0x0010, False, pid)
h = _h
psapi.EnumProcessModulesEx.argtypes = [wintypes.HANDLE, ctypes.c_void_p, wintypes.DWORD, ctypes.POINTER(wintypes.DWORD), wintypes.DWORD]
psapi.GetModuleFileNameExW.argtypes = [wintypes.HANDLE, wintypes.HMODULE, ctypes.c_wchar_p, wintypes.DWORD]
psapi.GetModuleInformation.argtypes = [wintypes.HANDLE, wintypes.HMODULE, ctypes.c_void_p, wintypes.DWORD]
k32.ReadProcessMemory.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t, ctypes.POINTER(ctypes.c_size_t)]
snap = k32.CreateToolhelp32Snapshot(TH32CS_SNAPTHREAD, 0)
te = THREADENTRY32(); te.dwSize = ctypes.sizeof(te)
k32.Thread32First(snap, ctypes.byref(te))
threads = []
while True:
    if te.th32OwnerProcessID == pid: threads.append(te.th32ThreadID)
    if not k32.Thread32Next(snap, ctypes.byref(te)): break

mods = (wintypes.HMODULE * 2048)(); need = wintypes.DWORD()
psapi.EnumProcessModulesEx(h, ctypes.byref(mods), ctypes.sizeof(mods), ctypes.byref(need), LIST_MODULES_ALL)
print('modules need=', need.value, 'last_error=', ctypes.get_last_error())
regions = []
for m in mods[:need.value // ctypes.sizeof(wintypes.HMODULE)]:
    name = ctypes.create_unicode_buffer(260); psapi.GetModuleFileNameExW(h, m, name, 260)
    info = MODULEINFO(); psapi.GetModuleInformation(h, m, ctypes.byref(info), ctypes.sizeof(info))
    base = info.lpBaseOfDll or 0
    regions.append((base, base + info.SizeOfImage, name.value.split('\\')[-1]))
regions.sort()

def resolve(addr):
    for lo, hi, name in regions:
        if lo <= addr < hi: return name
    return None

def rpm(addr, size):
    buf = (ctypes.c_char * size)(); got = ctypes.c_size_t()
    if not k32.ReadProcessMemory(h, ctypes.c_void_p(addr), buf, size, ctypes.byref(got)):
        return None
    return bytes(buf.raw[:got.value])

print("threads:", len(threads), "modules:", len(regions))
for tid in threads:
    th = k32.OpenThread(THREAD_SUSPEND_RESUME | THREAD_GET_CONTEXT | THREAD_QUERY_INFORMATION, False, tid)
    if not th: continue
    if k32.SuspendThread(th) == 0xFFFFFFFF: k32.CloseHandle(th); continue
    ctx = CONTEXT(); ctx.ContextFlags = CONTEXT_X64
    k32.GetThreadContext(th, ctypes.byref(ctx))
    k32.ResumeThread(th); k32.CloseHandle(th)
    chain = []; rsp = ctx.Rsp
    data = rpm(rsp, 8 * 64) or b''
    addrs = [ctx.Rip] + [int.from_bytes(data[i:i+8], 'little') for i in range(0, len(data) - 7, 8)]
    for a in addrs:
        n = resolve(a)
        if n and (not chain or chain[-1][0] != n):
            chain.append((n, a))
        if len(chain) >= 6: break
    print("tid %-6d %s" % (tid, " <- ".join("%s+%x" % (n, a - dict((r[2], r[0]) for r in regions)[n]) for n, a in chain)))
