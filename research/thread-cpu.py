# 采样每个线程的 CPU 时间（GetThreadTimes），两次对比找出真正在自旋的线程，
# 并抓它的 RIP 与调用栈（按模块）——没有符号表也能看出卡在哪个模块。
import ctypes, sys, time
from ctypes import wintypes
k32 = ctypes.WinDLL('kernel32', use_last_error=True)
psapi = ctypes.WinDLL('psapi', use_last_error=True)

TH32CS_SNAPTHREAD = 0x4
THREAD_QUERY_LIMITED_INFORMATION = 0x0800
THREAD_SUSPEND_RESUME = 0x0002
THREAD_GET_CONTEXT = 0x0008
CONTEXT_CONTROL = 0x00100001
LIST_MODULES_ALL = 0x03

class THREADENTRY32(ctypes.Structure):
    _fields_ = [("dwSize", wintypes.DWORD), ("cntUsage", wintypes.DWORD), ("th32ThreadID", wintypes.DWORD),
                ("th32OwnerProcessID", wintypes.DWORD), ("tpBasePri", ctypes.c_long),
                ("tpDeltaPri", ctypes.c_long), ("dwFlags", wintypes.DWORD)]

class MODULEINFO(ctypes.Structure):
    _fields_ = [("lpBaseOfDll", ctypes.c_void_p), ("SizeOfImage", wintypes.DWORD), ("EntryPoint", ctypes.c_void_p)]

class CONTEXT(ctypes.Structure):
    _fields_ = [("P1", ctypes.c_ulonglong), ("P2", ctypes.c_ulonglong), ("P3", ctypes.c_ulonglong),
                ("P4", ctypes.c_ulonglong), ("P5", ctypes.c_ulonglong), ("P6", ctypes.c_ulonglong),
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

class FT(ctypes.Structure):
    _fields_ = [("low", wintypes.DWORD), ("high", wintypes.DWORD)]

pid = int(sys.argv[1])
h = k32.OpenProcess(0x0400 | 0x0010, False, pid)
psapi.EnumProcessModulesEx.argtypes = [wintypes.HANDLE, ctypes.c_void_p, wintypes.DWORD, ctypes.POINTER(wintypes.DWORD), wintypes.DWORD]
psapi.GetModuleInformation.argtypes = [wintypes.HANDLE, wintypes.HMODULE, ctypes.c_void_p, wintypes.DWORD]
psapi.GetModuleFileNameExW.argtypes = [wintypes.HANDLE, wintypes.HMODULE, ctypes.c_wchar_p, wintypes.DWORD]
k32.ReadProcessMemory.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t, ctypes.POINTER(ctypes.c_size_t)]
k32.GetThreadTimes.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_void_p]

mods = (wintypes.HMODULE * 2048)(); need = wintypes.DWORD()
psapi.EnumProcessModulesEx(h, ctypes.byref(mods), ctypes.sizeof(mods), ctypes.byref(need), LIST_MODULES_ALL)
regions = []
for m in mods[:need.value // ctypes.sizeof(wintypes.HMODULE)]:
    name = ctypes.create_unicode_buffer(260); psapi.GetModuleFileNameExW(h, m, name, 260)
    info = MODULEINFO(); psapi.GetModuleInformation(h, m, ctypes.byref(info), ctypes.sizeof(info))
    base = info.lpBaseOfDll or 0
    regions.append((base, base + info.SizeOfImage, name.value.rsplit('\\', 1)[-1]))
regions.sort()

def resolve(addr):
    for lo, hi, n in regions:
        if lo <= addr < hi: return n, addr - lo
    return None, 0

def threads():
    snap = k32.CreateToolhelp32Snapshot(TH32CS_SNAPTHREAD, 0)
    te = THREADENTRY32(); te.dwSize = ctypes.sizeof(te)
    out = []
    if k32.Thread32First(snap, ctypes.byref(te)):
        while True:
            if te.th32OwnerProcessID == pid: out.append(te.th32ThreadID)
            if not k32.Thread32Next(snap, ctypes.byref(te)): break
    k32.CloseHandle(snap)
    return out


def cpu_of(tid):
    th = k32.OpenThread(THREAD_QUERY_LIMITED_INFORMATION, False, tid)
    if not th: return None
    c = FT(); e = FT(); k = FT(); u = FT()
    ok = k32.GetThreadTimes(th, ctypes.byref(c), ctypes.byref(e), ctypes.byref(k), ctypes.byref(u))
    k32.CloseHandle(th)
    if not ok: return None
    return (k.high << 32) + k.low + (u.high << 32) + u.low


def rip_of(tid):
    th = k32.OpenThread(THREAD_SUSPEND_RESUME | THREAD_GET_CONTEXT | THREAD_QUERY_LIMITED_INFORMATION, False, tid)
    if not th: return None, []
    if k32.SuspendThread(th) == 0xFFFFFFFF:
        k32.CloseHandle(th); return None, []
    ctx = CONTEXT(); ctx.ContextFlags = CONTEXT_CONTROL
    ok = k32.GetThreadContext(th, ctypes.byref(ctx))
    k32.ResumeThread(th)
    chain = []
    if ok:
        data = (ctypes.c_char * 512)(); got = ctypes.c_size_t()
        if k32.ReadProcessMemory(h, ctypes.c_void_p(ctx.Rsp), data, 512, ctypes.byref(got)):
            raw = bytes(data.raw[:got.value])
            for i in range(0, len(raw) - 7, 8):
                a = int.from_bytes(raw[i:i+8], 'little')
                n, off = resolve(a)
                if n and (not chain or chain[-1][0] != n):
                    chain.append((n, off))
                    if len(chain) >= 5: break
    k32.CloseHandle(th)
    return ctx.Rip, chain


tids = threads()
s1 = {t: cpu_of(t) for t in tids}
time.sleep(3)
rows = []
for t in tids:
    c1 = s1.get(t); c2 = cpu_of(t)
    if c1 is None or c2 is None: continue
    rows.append((t, (c2 - c1) / 1e7 * 100 / 3.0))
rows.sort(key=lambda r: -r[1])
print("threads=%d" % len(tids))
for t, pct in rows[:6]:
    rip, chain = rip_of(t)
    n, off = resolve(rip) if rip else (None, 0)
    print("tid %-6d cpu=%5.1f%%  rip=%s+%x  %s" % (t, pct, n or '?', off,
          " <- ".join("%s+%x" % x for x in chain)))
