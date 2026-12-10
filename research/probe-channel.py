# 从运行中的游戏进程读取 FKtKartChannelParam 构造函数的立即数默认值。
# 思路：UE 构造函数把 18 个 float 常量以 imm32 形式写进指令，读代码段即可还原默认值，
# 不需要调用游戏函数，也不落盘任何游戏数据。
import ctypes, struct, sys
from ctypes import wintypes

k32 = ctypes.WinDLL('kernel32', use_last_error=True)
psapi = ctypes.WinDLL('psapi', use_last_error=True)

PROCESS_QUERY_INFORMATION = 0x0400
PROCESS_VM_READ = 0x0010
LIST_MODULES_ALL = 0x03
MAX_PATH = 260

class MODULEINFO(ctypes.Structure):
    _fields_ = [("lpBaseOfDll", ctypes.c_void_p), ("SizeOfImage", wintypes.DWORD),
                ("EntryPoint", ctypes.c_void_p)]

def open_proc(pid):
    h = k32.OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, False, pid)
    if not h:
        raise OSError(ctypes.get_last_error(), "OpenProcess")
    return h

def main_module(h):
    mods = (wintypes.HMODULE * 1024)()
    need = wintypes.DWORD()
    if not psapi.EnumProcessModulesEx(wintypes.HANDLE(h), mods, ctypes.sizeof(mods), ctypes.byref(need), LIST_MODULES_ALL):
        raise OSError(ctypes.get_last_error(), "EnumProcessModulesEx")
    base = mods[0]
    name = ctypes.create_unicode_buffer(MAX_PATH)
    psapi.GetModuleFileNameExW(wintypes.HANDLE(h), wintypes.HMODULE(base), name, MAX_PATH)
    info = MODULEINFO()
    psapi.GetModuleInformation(wintypes.HANDLE(h), wintypes.HMODULE(base), ctypes.byref(info), ctypes.sizeof(info))
    return base, name.value, info.SizeOfImage

def rpm(h, addr, size):
    buf = (ctypes.c_char * size)()
    got = ctypes.c_size_t()
    if not k32.ReadProcessMemory(wintypes.HANDLE(h), ctypes.c_void_p(addr), buf, size, ctypes.byref(got)):
        return None
    return bytes(buf.raw[:got.value]) if got.value == size else None

def decode(code):
    # 布局：C7 01 <f0> | 48 8B C1 | C7 41 04 <f1> | C7 41 08 <f2> ... | C3
    if len(code) != 129 or code[0] != 0xc7 or code[1] != 0x01:
        return None
    if code[6] != 0x48 or code[7] != 0x8b or code[8] != 0xc1 or code[128] != 0xc3:
        return None
    for i in range(1, 18):
        at = 9 + (i - 1) * 7
        if code[at] != 0xc7 or code[at + 1] != 0x41 or code[at + 2] != i * 4:
            return None
    vals = [struct.unpack_from('<f', code, 2)[0]]
    for i in range(1, 18):
        vals.append(struct.unpack_from('<f', code, 12 + (i - 1) * 7)[0])
    return vals

FIELDS = ["mass","airFriction","dragFactor","forwardAccelForce","backwardAccelForce","gripBrake",
          "slipBrake","maxSteerDeg","steerConstraint","frontGripFactor","rearGripFactor",
          "driftTrigFactor","driftTrigTime","driftSlipFactor","driftEscapeForce",
          "cornerDrawFactor","driftMaxGauge","transAccelFactor"]
RVA = 0x1bd2870

h = open_proc(int(sys.argv[1]))
base, path, size = main_module(h)
print("module:", path, hex(base), hex(size))
code = rpm(h, base + RVA, 129)
if not code:
    print("读不到 0x%x（可能尚未解壳完成）" % RVA); sys.exit(2)
print("bytes:", ' '.join('%02x' % b for b in code))
vals = decode(code)
if not vals:
    print("字节特征不匹配，RVA 不属于本版本"); sys.exit(3)
for n, v in zip(FIELDS, vals):
    print("%-20s %g" % (n, v))
