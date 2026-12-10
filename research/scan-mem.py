import ctypes, ctypes.wintypes as wt, sys, re

PROCESS_VM_READ = 0x0010
PROCESS_QUERY_INFORMATION = 0x0400

k32 = ctypes.WinDLL('kernel32', use_last_error=True)

class MEMORY_BASIC_INFORMATION64(ctypes.Structure):
    _fields_ = [('BaseAddress', ctypes.c_ulonglong),
                ('AllocationBase', ctypes.c_ulonglong),
                ('AllocationProtect', wt.DWORD),
                ('__alignment1', wt.DWORD),
                ('RegionSize', ctypes.c_ulonglong),
                ('State', wt.DWORD),
                ('Protect', wt.DWORD),
                ('Type', wt.DWORD),
                ('__alignment2', wt.DWORD)]

MEM_COMMIT = 0x1000
PAGE_READABLE = {0x02, 0x04, 0x20, 0x40, 0x80, 0x01}

pid = int(sys.argv[1])
needles = {
    'utf16-熟练': '熟练'.encode('utf-16-le'),
    'utf8-熟练': '熟练'.encode('utf-8'),
}

h = k32.OpenProcess(PROCESS_VM_READ | PROCESS_QUERY_INFORMATION, False, pid)
if not h:
    print('OpenProcess failed', ctypes.get_last_error()); sys.exit(1)

addr = 0
maxaddr = 0x7FFFFFFF0000
mbi = MEMORY_BASIC_INFORMATION64()
hits = []
read_total = 0
while addr < maxaddr:
    if k32.VirtualQueryEx(ctypes.c_void_p(h), ctypes.c_void_p(addr), ctypes.byref(mbi), ctypes.sizeof(mbi)) == 0:
        break
    base = mbi.BaseAddress
    size = mbi.RegionSize
    if mbi.State == MEM_COMMIT and (mbi.Protect & 0xFF) in PAGE_READABLE and size < 200 * 1024 * 1024:
        buf = ctypes.create_string_buffer(size)
        got = ctypes.c_size_t(0)
        if k32.ReadProcessMemory(ctypes.c_void_p(h), ctypes.c_void_p(base), buf, ctypes.c_size_t(size), ctypes.byref(got)):
            data = buf.raw[:got.value]
            read_total += len(data)
            for name, nd in needles.items():
                i = 0
                while True:
                    i = data.find(nd, i)
                    if i < 0: break
                    hits.append((name, base + i, data[max(0, i - 160): i + 260]))
                    i += len(nd)
    addr = base + size

print('read %.1f MB, hits %d' % (read_total / 1048576.0, len(hits)))
seen = set()
for name, pos, ctx in hits[:200]:
    if name.startswith('utf16'):
        try:
            text = ctx.decode('utf-16-le', 'ignore')
        except Exception:
            text = ''
    else:
        text = ctx.decode('utf-8', 'ignore')
    text = re.sub(r'[\x00-\x08\x0b\x0c\x0e-\x1f]', '.', text)
    key = text[-140:]
    if key in seen: continue
    seen.add(key)
    print('--- %s @0x%X' % (name, pos))
    print('   ', text.replace('\n', ' ')[:380])
