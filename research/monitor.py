"""实时监控客户端：每 1.5 秒采样 磁盘读速率 / 对象数 / 最忙单线程。

用法：python monitor.py <pid> [秒数]

判据：
    进图成功 -> ReadTransfer 持续几 MB~几十 MB/s，对象数明显跳增
    卡加载   -> ReadTransfer 掉到 0，某个线程 cpu 稳定 90%+
"""
import ctypes
import struct
import sys
import time
from ctypes import wintypes

k32 = ctypes.WinDLL('kernel32', use_last_error=True)
psapi = ctypes.WinDLL('psapi', use_last_error=True)
k32.OpenProcess.restype = wintypes.HANDLE

TH32CS_SNAPTHREAD = 0x4


class THREADENTRY32(ctypes.Structure):
    _fields_ = [("dwSize", wintypes.DWORD), ("cntUsage", wintypes.DWORD),
                ("th32ThreadID", wintypes.DWORD), ("th32OwnerProcessID", wintypes.DWORD),
                ("tpBasePri", ctypes.c_long), ("tpDeltaPri", ctypes.c_long),
                ("dwFlags", wintypes.DWORD)]


class IO_COUNTERS(ctypes.Structure):
    _fields_ = [("ReadOperationCount", ctypes.c_ulonglong),
                ("WriteOperationCount", ctypes.c_ulonglong),
                ("OtherOperationCount", ctypes.c_ulonglong),
                ("ReadTransferCount", ctypes.c_ulonglong),
                ("WriteTransferCount", ctypes.c_ulonglong),
                ("OtherTransferCount", ctypes.c_ulonglong)]


class MODULEINFO(ctypes.Structure):
    _fields_ = [("lpBaseOfDll", ctypes.c_void_p), ("SizeOfImage", wintypes.DWORD),
                ("EntryPoint", ctypes.c_void_p)]


k32.GetProcessIoCounters.argtypes = [wintypes.HANDLE, ctypes.POINTER(IO_COUNTERS)]
psapi.EnumProcessModules.argtypes = [wintypes.HANDLE, ctypes.POINTER(wintypes.HMODULE),
                                     wintypes.DWORD, ctypes.POINTER(wintypes.DWORD)]
psapi.GetModuleInformation.argtypes = [wintypes.HANDLE, wintypes.HMODULE,
                                       ctypes.POINTER(MODULEINFO), wintypes.DWORD]
k32.OpenThread.restype = wintypes.HANDLE

GOBJECTS_RVA = 0x69C28A0


def u32(h, addr):
    buf = ctypes.create_string_buffer(4)
    got = ctypes.c_size_t()
    if not k32.ReadProcessMemory(h, ctypes.c_void_p(addr), buf, 4, ctypes.byref(got)):
        return None
    return struct.unpack('<I', buf.raw)[0]


def read_u64(h, addr):
    buf = ctypes.create_string_buffer(8)
    got = ctypes.c_size_t()
    if not k32.ReadProcessMemory(h, ctypes.c_void_p(addr), buf, 8, ctypes.byref(got)):
        return None
    return struct.unpack('<Q', buf.raw)[0]


def thread_times(pid):
    snap = k32.CreateToolhelp32Snapshot(TH32CS_SNAPTHREAD, 0)
    te = THREADENTRY32()
    te.dwSize = ctypes.sizeof(te)
    out = {}
    if k32.Thread32First(snap, ctypes.byref(te)):
        while True:
            if te.th32OwnerProcessID == pid:
                th = k32.OpenThread(0x0040, False, te.th32ThreadID)
                if th:
                    c = wintypes.FILETIME()
                    e = wintypes.FILETIME()
                    kr = wintypes.FILETIME()
                    us = wintypes.FILETIME()
                    if k32.GetThreadTimes(th, ctypes.byref(c), ctypes.byref(e),
                                          ctypes.byref(kr), ctypes.byref(us)):
                        k100 = (kr.dwHighDateTime << 32) | kr.dwLowDateTime
                        u100 = (us.dwHighDateTime << 32) | us.dwLowDateTime
                        out[te.th32ThreadID] = k100 + u100
                    k32.CloseHandle(th)
            te.dwSize = ctypes.sizeof(te)
            if not k32.Thread32Next(snap, ctypes.byref(te)):
                break
    k32.CloseHandle(snap)
    return out


def main(pid, secs):
    h = k32.OpenProcess(0x0410, False, pid)
    if not h:
        raise SystemExit('OpenProcess 失败')
    mods = (wintypes.HMODULE * 1024)()
    need = wintypes.DWORD()
    psapi.EnumProcessModules(h, mods, ctypes.sizeof(mods), ctypes.byref(need))
    mi = MODULEINFO()
    psapi.GetModuleInformation(h, mods[0], ctypes.byref(mi), ctypes.sizeof(mi))
    base = mi.lpBaseOfDll

    step = 1.5
    n = int(secs / step)
    print('t     IO读MB/s  读ops/s   对象数    最忙线程')
    prev = None
    for i in range(n):
        io = IO_COUNTERS()
        ok = k32.GetProcessIoCounters(h, ctypes.byref(io))
        tt = thread_times(pid)
        num = u32(h, base + GOBJECTS_RVA + 0x24)
        cur = (io.ReadTransferCount, io.ReadOperationCount)
        if prev:
            d = (cur[0] - prev[0]) / step / 1048576.0
            ops = (cur[1] - prev[1]) / step
            top = 0.0
            tid = 0
            for t, v in tt.items():
                p = prev_tt.get(t)
                if p is None:
                    continue
                pct = (v - p) / step / 1e7 * 100.0
                if pct > top:
                    top, tid = pct, t
            print('%4.1f  %8.2f  %7.1f  %8s  tid %-6d %5.1f%%'
                  % (i * step, d, ops, num, tid, top))
        prev = cur
        prev_tt = tt
        time.sleep(step)
    print('done')


if __name__ == '__main__':
    main(int(sys.argv[1]), float(sys.argv[2]) if len(sys.argv) > 2 else 60)
