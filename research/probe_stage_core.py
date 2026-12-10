"""共享的进程内存读取与 FName 解析（build 15490952 实测锚点）。

被 dump-struct.py 等探针复用；文件名用下划线以便 import。
"""
import ctypes
import struct
from ctypes import wintypes

k32 = ctypes.WinDLL('kernel32', use_last_error=True)
psapi = ctypes.WinDLL('psapi', use_last_error=True)
k32.OpenProcess.restype = wintypes.HANDLE
k32.ReadProcessMemory.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_void_p,
                                  ctypes.c_size_t, ctypes.POINTER(ctypes.c_size_t)]
psapi.EnumProcessModules.argtypes = [wintypes.HANDLE, ctypes.POINTER(wintypes.HMODULE),
                                     wintypes.DWORD, ctypes.POINTER(wintypes.DWORD)]

GOBJECTS_RVA = 0x69C28A0
FNAMEPOOL_RVA = 0x6986150


class MODULEINFO(ctypes.Structure):
    _fields_ = [("lpBaseOfDll", ctypes.c_void_p), ("SizeOfImage", wintypes.DWORD),
                ("EntryPoint", ctypes.c_void_p)]


psapi.GetModuleInformation.argtypes = [wintypes.HANDLE, wintypes.HMODULE,
                                       ctypes.POINTER(MODULEINFO), wintypes.DWORD]


class Mem:
    def __init__(self, pid):
        self.h = k32.OpenProcess(0x0410, False, pid)
        if not self.h:
            raise SystemExit('OpenProcess 失败，权限不足？')
        mods = (wintypes.HMODULE * 1024)()
        need = wintypes.DWORD()
        psapi.EnumProcessModules(self.h, mods, ctypes.sizeof(mods), ctypes.byref(need))
        mi = MODULEINFO()
        psapi.GetModuleInformation(self.h, mods[0], ctypes.byref(mi), ctypes.sizeof(mi))
        self.base, self.size = mi.lpBaseOfDll, mi.SizeOfImage

    def read(self, addr, size):
        buf = ctypes.create_string_buffer(size)
        got = ctypes.c_size_t()
        if not k32.ReadProcessMemory(self.h, ctypes.c_void_p(addr), buf, size, ctypes.byref(got)):
            return None
        return buf.raw[:got.value]

    def u64(self, a):
        b = self.read(a, 8)
        return struct.unpack('<Q', b)[0] if b and len(b) == 8 else None

    def u32(self, a):
        b = self.read(a, 4)
        return struct.unpack('<I', b)[0] if b and len(b) == 4 else None


class NamePool:
    def __init__(self, m):
        self.m = m
        self.blocks_addr = m.base + FNAMEPOOL_RVA
        self.cache = {}
        self.block_cache = {}

    def block(self, i):
        if i not in self.block_cache:
            self.block_cache[i] = self.m.u64(self.blocks_addr + i * 8)
        return self.block_cache[i]

    def name(self, idx):
        if idx in self.cache:
            return self.cache[idx]
        try:
            b = self.block(idx >> 16)
            if not b:
                return None
            entry = b + (idx & 0xFFFF) * 2
            head = self.m.read(entry, 2)
            if not head:
                return None
            h = struct.unpack('<H', head)[0]
            if h == 0:
                return None
            wide = h & 1
            ln = (h >> 6) & 0x3FF
            if ln == 0 or ln > 256:
                return None
            raw = self.m.read(entry + 2, ln * (2 if wide else 1))
            if not raw:
                return None
            s = raw.decode('utf-16-le', 'replace') if wide else raw.decode('latin-1', 'replace')
            self.cache[idx] = s
            return s
        except Exception:
            return None
