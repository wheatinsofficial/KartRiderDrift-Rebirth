"""挂起自旋线程，读出它此刻的寄存器，弄清那个线性查找在找什么。

做法：SuspendThread -> GetThreadContext -> ResumeThread。
x64 CONTEXT 里 Rax/Rcx/Rdx/R8/R9/Rip 的偏移是固定值。

用法：python reg-read.py <pid> <tid>
"""
import ctypes
import struct
import sys
from ctypes import wintypes

k32 = ctypes.WinDLL('kernel32', use_last_error=True)
k32.OpenProcess.restype = wintypes.HANDLE
k32.OpenThread.restype = wintypes.HANDLE
k32.ReadProcessMemory.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_void_p,
                                  ctypes.c_size_t, ctypes.POINTER(ctypes.c_size_t)]

OFF = {
    'Rax': 0x78, 'Rcx': 0x80, 'Rdx': 0x88, 'Rbx': 0x90,
    'Rsp': 0x98, 'Rbp': 0xA0, 'Rsi': 0xA8, 'Rdi': 0xB0,
    'R8': 0xB8, 'R9': 0xC0, 'R10': 0xC8, 'R11': 0xD0,
    'R12': 0xD8, 'R13': 0xE0, 'R14': 0xE8, 'R15': 0xF0, 'Rip': 0xF8,
}


def main(pid, tid):
    ph = k32.OpenProcess(0x0410, False, pid)
    if not ph:
        raise SystemExit('OpenProcess failed')
    th = k32.OpenThread(0x0008 | 0x0002, False, tid)   # SUSPEND_RESUME | GET_CONTEXT
    if not th:
        raise SystemExit('OpenThread failed: %d' % ctypes.get_last_error())

    k32.SuspendThread(th)
    try:
        buf = ctypes.create_string_buffer(0x4D0)
        ctypes.memset(buf, 0, 0x4D0)
        # 必须先把 ContextFlags 设成 CONTEXT_AMD64|CONTROL|INTEGER，否则系统返回全零
        struct.pack_into('<I', buf, 0x30, 0x00100003)
        if not k32.GetThreadContext(th, buf):
            raise SystemExit('GetThreadContext failed: %d' % ctypes.get_last_error())
        ctx = buf.raw
        regs = {k: struct.unpack_from('<Q', ctx, o)[0] for k, o in OFF.items()}
        for k in ('Rip', 'Rax', 'Rcx', 'Rdx', 'R8', 'R9', 'Rsi', 'Rdi', 'Rsp'):
            print('%-4s = %016x' % (k, regs[k]))

        def read(a, n):
            b = ctypes.create_string_buffer(n)
            got = ctypes.c_size_t()
            if not k32.ReadProcessMemory(ctypes.c_void_p(ph) if False else ph,
                                         ctypes.c_void_p(a), b, n, ctypes.byref(got)):
                return None
            return b.raw[:got.value]

        # 数组：rax 附近 vs r8 边界
        print('\n--- rax 附近（当前元素）---')
        window = read(regs['Rax'] - 0x20, 0x60)
        if window:
            for i in range(0, len(window), 8):
                a = regs['Rax'] - 0x20 + i
                v = struct.unpack_from('<Q', window, i)[0]
                print('  [%x] = %016x' % (a, v))
        else:
            print('  <不可读>')

        print('\n--- 数组边界 ---')
        print('  rax=%x  r8=%x  相差=%d 个 8 字节' % (regs['Rax'], regs['R8'],
                                                      (regs['R8'] - regs['Rax']) // 8))
    finally:
        k32.ResumeThread(th)


if __name__ == '__main__':
    main(int(sys.argv[1]), int(sys.argv[2]))
