# 卡住时看“这条线程正在琢磨什么字符串”。
# 做法：取最忙线程的 RSP，dump 它的栈，把栈上所有像指针的值解引用，
# 抽出里面的 ASCII / UTF16 文本。没有符号表也能看到它正在查的资源名。
import ctypes, re, sys
from ctypes import wintypes

k32 = ctypes.WinDLL('kernel32', use_last_error=True)
ntdll = ctypes.WinDLL('ntdll', use_last_error=True)

TH32CS_SNAPTHREAD = 0x4
THREAD_GET_CONTEXT = 0x0008
THREAD_QUERY_INFORMATION = 0x0040
CONTEXT_CONTROL = 0x00100001
ThreadBasicInformation = 0

class THREADENTRY32(ctypes.Structure):
    _fields_ = [("dwSize", wintypes.DWORD), ("cntUsage", wintypes.DWORD), ("th32ThreadID", wintypes.DWORD),
                ("th32OwnerProcessID", wintypes.DWORD), ("tpBasePri", ctypes.c_long),
                ("tpDeltaPri", ctypes.c_long), ("dwFlags", wintypes.DWORD)]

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

class TBI(ctypes.Structure):
    _fields_ = [("ExitStatus", ctypes.c_long), ("TebBaseAddress", ctypes.c_void_p),
                ("UniqueProcess", wintypes.HANDLE), ("UniqueThread", wintypes.HANDLE),
                ("AffinityMask", ctypes.c_ulonglong), ("Priority", ctypes.c_long),
                ("BasePriority", ctypes.c_long)]

class MEMORY_BASIC(ctypes.Structure):
    _fields_ = [("BaseAddress", ctypes.c_void_p), ("AllocationBase", ctypes.c_void_p),
                ("AllocationProtect", wintypes.DWORD), ("RegionSize", ctypes.c_size_t),
                ("State", wintypes.DWORD), ("Protect", wintypes.DWORD), ("Type", wintypes.DWORD)]

pid = int(sys.argv[1])
want = int(sys.argv[2]) if len(sys.argv) > 2 else 0
h = k32.OpenProcess(0x0400 | 0x0010, False, pid)
k32.ReadProcessMemory.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t,
                                  ctypes.POINTER(ctypes.c_size_t)]
k32.VirtualQueryEx.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t]

def read(addr, size):
    buf = (ctypes.c_char * size)()
    got = ctypes.c_size_t()
    if not k32.ReadProcessMemory(h, ctypes.c_void_p(addr), buf, size, ctypes.byref(got)):
        return None
    return buf.raw[:got.value]

def snapshot():
    snap = k32.CreateToolhelp32Snapshot(TH32CS_SNAPTHREAD, 0)
    te = THREADENTRY32(); te.dwSize = ctypes.sizeof(te)
    out = []
    if k32.Thread32First(snap, ctypes.byref(te)):
        while True:
            if te.th32OwnerProcessID == pid: out.append(te.th32ThreadID)
            if not k32.Thread32Next(snap, ctypes.byref(te)): break
    return out

def cpu_times(tids):
    out = {}
    for tid in tids:
        th = k32.OpenThread(THREAD_QUERY_INFORMATION, False, tid)
        if not th: continue
        c, e, k, u = (wintypes.FILETIME() for _ in range(4))
        if k32.GetThreadTimes(th, ctypes.byref(c), ctypes.byref(e), ctypes.byref(k), ctypes.byref(u)):
            out[tid] = (k.dwHighDateTime << 32 | k.dwLowDateTime) + (u.dwHighDateTime << 32 | u.dwLowDateTime)
        k32.CloseHandle(th)
    return out

tids = snapshot()
a = cpu_times(tids)
import time; time.sleep(2)
b = cpu_times(tids)
busiest = max(((tid, b[tid] - a.get(tid, 0)) for tid in tids if tid in b), key=lambda x: x[1])
tid = want if want else busiest[0]
print("busiest tid=%d delta=%d" % (tid, busiest[1]))

th = k32.OpenThread(THREAD_GET_CONTEXT | THREAD_QUERY_INFORMATION, False, tid)
ctx = CONTEXT(); ctx.ContextFlags = CONTEXT_CONTROL
k32.GetThreadContext(th, ctypes.byref(ctx))
print("rip=%x rsp=%x rbp=%x" % (ctx.Rip, ctx.Rsp, ctx.Rbp))

tbi = TBI()
ntdll.NtQueryInformationThread(ctypes.c_void_p(th), ThreadBasicInformation, ctypes.byref(tbi), ctypes.sizeof(tbi), None)
teb = tbi.TebBaseAddress
header = read(teb, 0x20)
stack_base = int.from_bytes(header[0x08:0x10], 'little')
stack_limit = int.from_bytes(header[0x10:0x18], 'little')
print("teb=%x stackBase=%x stackLimit=%x" % (teb, stack_base, stack_limit))

size = min(0x4000, stack_base - ctx.Rsp)
raw = read(ctx.Rsp, size) or b""
print("stack bytes=%d" % len(raw))

ASCII = re.compile(rb'[\x20-\x7e]{4,}')
UTF16 = re.compile(rb'(?:[\x20-\x7e]\x00){4,}')
seen = []
for i in range(0, len(raw) - 8, 8):
    ptr = int.from_bytes(raw[i:i + 8], 'little')
    if ptr < 0x10000: continue
    blob = read(ptr, 256)
    if not blob: continue
    for m in ASCII.finditer(blob[:160]):
        s = m.group().decode('ascii', 'ignore')
        if s not in seen: seen.append(s)
    for m in UTF16.finditer(blob[:160]):
        s = m.group().decode('utf-16le', 'ignore')
        if s not in seen: seen.append(s)

print("--- 栈上指针指向的文本 ---")
for s in seen[:80]:
    print("  " + s)
