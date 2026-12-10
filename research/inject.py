# 把我们的 bridge.dll 注入到指定进程（第一版只用于验证链路）。
# 手法是标准三步：远程分配 >> 写入 DLL 路径 >> 远程调用 LoadLibraryW。
import ctypes, sys, time
from ctypes import wintypes

k32 = ctypes.WinDLL('kernel32', use_last_error=True)
k32.OpenProcess.restype = wintypes.HANDLE
k32.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
k32.VirtualAllocEx.restype = ctypes.c_void_p
k32.VirtualAllocEx.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_size_t, wintypes.DWORD, wintypes.DWORD]
k32.WriteProcessMemory.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t, ctypes.POINTER(ctypes.c_size_t)]
k32.GetModuleHandleW.restype = ctypes.c_void_p
k32.GetProcAddress.restype = ctypes.c_void_p
k32.GetProcAddress.argtypes = [ctypes.c_void_p, ctypes.c_char_p]
k32.CreateRemoteThread.restype = wintypes.HANDLE
k32.CreateRemoteThread.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_size_t, ctypes.c_void_p, ctypes.c_void_p, wintypes.DWORD, ctypes.c_void_p]
k32.WaitForSingleObject.argtypes = [wintypes.HANDLE, wintypes.DWORD]
k32.CloseHandle.argtypes = [wintypes.HANDLE]

PROCESS_ALL = 0x1F0FFF
MEM_COMMIT_RESERVE = 0x3000
PAGE_READWRITE = 0x04

pid = int(sys.argv[1])
dll = sys.argv[2]
h = k32.OpenProcess(PROCESS_ALL, False, pid)
if not h:
    raise SystemExit("OpenProcess 失败，错误码 %d" % ctypes.get_last_error())

payload = dll.encode('utf-16-le') + b'\x00\x00'
addr = k32.VirtualAllocEx(h, None, len(payload), MEM_COMMIT_RESERVE, PAGE_READWRITE)
if not addr:
    raise SystemExit("VirtualAllocEx 失败")
written = ctypes.c_size_t()
if not k32.WriteProcessMemory(h, ctypes.c_void_p(addr), payload, len(payload), ctypes.byref(written)):
    raise SystemExit("WriteProcessMemory 失败")

load = k32.GetProcAddress(ctypes.c_void_p(k32.GetModuleHandleW("kernel32.dll")), b"LoadLibraryW")
thread = k32.CreateRemoteThread(h, None, 0, ctypes.c_void_p(load), ctypes.c_void_p(addr), 0, None)
if not thread:
    raise SystemExit("CreateRemoteThread 失败，错误码 %d" % ctypes.get_last_error())

k32.WaitForSingleObject(thread, 8000)
k32.CloseHandle(thread)
k32.CloseHandle(h)
print("注入请求已发出 pid=%d dll=%s" % (pid, dll))
