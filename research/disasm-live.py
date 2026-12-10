"""反汇编运行中进程里指定 RVA 处的代码，并把 RIP 相对的内存引用顺手解析出来。

这样能看清"卡住的那个函数"到底在做什么、引用了哪些字符串/全局。

用法：python disasm-live.py <pid> <rva> <长度(十六进制)>
"""
import ctypes
import struct
import sys
from ctypes import wintypes

import capstone

k32 = ctypes.WinDLL('kernel32', use_last_error=True)
psapi = ctypes.WinDLL('psapi', use_last_error=True)
k32.OpenProcess.restype = wintypes.HANDLE
k32.ReadProcessMemory.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_void_p,
                                  ctypes.c_size_t, ctypes.POINTER(ctypes.c_size_t)]
psapi.EnumProcessModules.argtypes = [wintypes.HANDLE, ctypes.POINTER(wintypes.HMODULE),
                                     wintypes.DWORD, ctypes.POINTER(wintypes.DWORD)]


class MODULEINFO(ctypes.Structure):
    _fields_ = [("lpBaseOfDll", ctypes.c_void_p), ("SizeOfImage", wintypes.DWORD),
                ("EntryPoint", ctypes.c_void_p)]


psapi.GetModuleInformation.argtypes = [wintypes.HANDLE, wintypes.HMODULE,
                                       ctypes.POINTER(MODULEINFO), wintypes.DWORD]


class Mem:
    def __init__(self, pid):
        self.h = k32.OpenProcess(0x0410, False, pid)
        mods = (wintypes.HMODULE * 1024)()
        need = wintypes.DWORD()
        psapi.EnumProcessModules(self.h, mods, ctypes.sizeof(mods), ctypes.byref(need))
        mi = MODULEINFO()
        psapi.GetModuleInformation(self.h, mods[0], ctypes.byref(mi), ctypes.sizeof(mi))
        self.base, self.size = mi.lpBaseOfDll, mi.SizeOfImage

    def read(self, addr, n):
        buf = ctypes.create_string_buffer(n)
        got = ctypes.c_size_t()
        if not k32.ReadProcessMemory(self.h, ctypes.c_void_p(addr), buf, n, ctypes.byref(got)):
            return None
        return buf.raw[:got.value]

    def text_at(self, addr, n=64):
        d = self.read(addr, n)
        if not d:
            return None
        out = ''
        for c in d:
            if c == 0:
                break
            if 32 <= c < 127:
                out += chr(c)
            else:
                return None
        return out if len(out) >= 4 else None


def main(pid, rva, length):
    m = Mem(pid)
    addr = m.base + rva
    code = m.read(addr, length)
    if not code:
        raise SystemExit('读取失败')

    md = capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_64)
    md.detail = True

    lo, hi = m.base, m.base + m.size
    for ins in md.disasm(code, addr):
        note = ''
        for op in ins.operands:
            if op.type == capstone.x86.X86_OP_MEM and op.mem.base == capstone.x86.X86_REG_RIP:
                tgt = ins.address + ins.size + op.mem.disp
                if lo <= tgt < hi:
                    s = m.text_at(tgt)
                    note = '  ; -> %x' % (tgt - m.base) + ('  "%s"' % s if s else '')
                else:
                    note = '  ; -> %x' % tgt
        print('%x  %-8s %-46s%s' % (ins.address - m.base, ins.mnemonic, ins.op_str, note))


if __name__ == '__main__':
    main(int(sys.argv[1]), int(sys.argv[2], 0), int(sys.argv[3], 0))
