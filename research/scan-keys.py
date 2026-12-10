import ctypes, ctypes.wintypes as wt, sys, re

PROCESS_VM_READ = 0x0010
PROCESS_QUERY_INFORMATION = 0x0400
k32 = ctypes.WinDLL('kernel32', use_last_error=True)

class MBI(ctypes.Structure):
    _fields_ = [('BaseAddress', ctypes.c_ulonglong), ('AllocationBase', ctypes.c_ulonglong),
                ('AllocationProtect', wt.DWORD), ('__a1', wt.DWORD), ('RegionSize', ctypes.c_ulonglong),
                ('State', wt.DWORD), ('Protect', wt.DWORD), ('Type', wt.DWORD), ('__a2', wt.DWORD)]

MEM_COMMIT = 0x1000
READABLE = {0x02, 0x04, 0x20, 0x40, 0x80, 0x01}

pid = int(sys.argv[1])
h = k32.OpenProcess(PROCESS_VM_READ | PROCESS_QUERY_INFORMATION, False, pid)
if not h:
    print('open failed'); sys.exit(1)

# 只在 ASCII 里找 key 前缀，然后抓后面 64 字节
pat = re.compile(rb'(Item_Stat[:.]|Item_Consum\w*[:.]|Consumption_\w+|Proficien\w+|Item_[A-Za-z]*[:.])[0-9]{6,10}(_NAME)?')
addr = 0; mbi = MBI(); found = {}
total = 0
while addr < 0x7FFFFFFF0000:
    if k32.VirtualQueryEx(ctypes.c_void_p(h), ctypes.c_void_p(addr), ctypes.byref(mbi), ctypes.sizeof(mbi)) == 0: break
    base, size = mbi.BaseAddress, mbi.RegionSize
    if mbi.State == MEM_COMMIT and (mbi.Protect & 0xFF) in READABLE and size < 200*1024*1024:
        buf = ctypes.create_string_buffer(size); got = ctypes.c_size_t(0)
        if k32.ReadProcessMemory(ctypes.c_void_p(h), ctypes.c_void_p(base), buf, ctypes.c_size_t(size), ctypes.byref(got)):
            data = buf.raw[:got.value]; total += len(data)
            for m in pat.finditer(data):
                s = m.group().decode('ascii', 'ignore')
                found.setdefault(s, 0)
                found[s] += 1
    addr = base + size

print('read %.1f MB, distinct keys %d' % (total/1048576.0, len(found)))
byname = {}
for k in found:
    pre = re.split(r'[:.]', k)[0]
    num = re.sub(r'\D', '', k)
    byname.setdefault(pre, set()).add(num)

for pre in sorted(byname):
    nums = sorted(byname[pre])
    print('== %s : %d' % (pre, len(nums)))
    # 按前 3 位分段
    seg = {}
    for n in nums: seg.setdefault(n[:3], []).append(n)
    for p in sorted(seg):
        print('   %s  %d  %s' % (p, len(seg[p]), seg[p][:6]))
