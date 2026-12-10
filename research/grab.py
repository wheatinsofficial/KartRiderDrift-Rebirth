"""抓取游戏窗口画面：PrintWindow(PW_RENDERFULLCONTENT) 对 D3D 窗口也有效。

用法：python grab.py <pid> <out.png>
"""
import ctypes
import sys
from ctypes import wintypes

u = ctypes.WinDLL('user32', use_last_error=True)
g = ctypes.WinDLL('gdi32', use_last_error=True)

u.EnumWindows.argtypes = [ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM), wintypes.LPARAM]
u.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
u.GetClientRect.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.RECT)]
u.PrintWindow.argtypes = [wintypes.HWND, wintypes.HDC, wintypes.UINT]
u.GetDC.argtypes = [wintypes.HWND]
u.ReleaseDC.argtypes = [wintypes.HWND, wintypes.HDC]
g.CreateCompatibleDC.argtypes = [wintypes.HDC]
g.CreateCompatibleBitmap.argtypes = [wintypes.HDC, ctypes.c_int, ctypes.c_int]
g.SelectObject.argtypes = [wintypes.HDC, wintypes.HGDIOBJ]
g.GetDIBits.argtypes = [wintypes.HDC, wintypes.HBITMAP, wintypes.UINT, wintypes.UINT,
                        ctypes.c_void_p, ctypes.c_void_p, wintypes.UINT]


class BITMAPINFOHEADER(ctypes.Structure):
    _fields_ = [("biSize", wintypes.DWORD), ("biWidth", ctypes.c_long), ("biHeight", ctypes.c_long),
                ("biPlanes", wintypes.WORD), ("biBitCount", wintypes.WORD), ("biCompression", wintypes.DWORD),
                ("biSizeImage", wintypes.DWORD), ("biXPelsPerMeter", ctypes.c_long),
                ("biYPelsPerMeter", ctypes.c_long), ("biClrUsed", wintypes.DWORD), ("biClrImportant", wintypes.DWORD)]


def find_window(pid):
    found = []

    def cb(h, l):
        p = wintypes.DWORD()
        u.GetWindowThreadProcessId(h, ctypes.byref(p))
        if p.value == pid and u.IsWindowVisible(h):
            n = u.GetWindowTextLengthW(h)
            if n > 0:
                found.append((h, n))
        return True

    u.EnumWindows(ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)(cb), 0)
    best = None
    for h, _ in found:
        r = wintypes.RECT()
        u.GetClientRect(h, ctypes.byref(r))
        area = (r.right - r.left) * (r.bottom - r.top)
        if best is None or area > best[0]:
            best = (area, h)
    return best[1] if best else 0


def grab(pid, out):
    hwnd = find_window(pid)
    if not hwnd:
        print("no window for pid", pid)
        return 1
    r = wintypes.RECT()
    u.GetClientRect(hwnd, ctypes.byref(r))
    w, h = r.right - r.left, r.bottom - r.top
    print("hwnd=%x client=%dx%d" % (hwnd, w, h))
    hdc = u.GetDC(hwnd)
    mdc = g.CreateCompatibleDC(hdc)
    bmp = g.CreateCompatibleBitmap(hdc, w, h)
    g.SelectObject(mdc, bmp)
    # 2 = PW_RENDERFULLCONTENT，D3D 窗口必须用这个标志
    ok = u.PrintWindow(hwnd, mdc, 2)
    print("PrintWindow ->", ok)

    bi = BITMAPINFOHEADER()
    bi.biSize = ctypes.sizeof(BITMAPINFOHEADER)
    bi.biWidth = w
    bi.biHeight = -h          # 负值 = 自上而下
    bi.biPlanes = 1
    bi.biBitCount = 32
    bi.biCompression = 0
    buf = ctypes.create_string_buffer(w * h * 4)
    lines = g.GetDIBits(mdc, bmp, 0, h, buf, ctypes.byref(bi), 0)
    print("GetDIBits lines", lines)

    # 直接落成 24 位 BMP，不依赖任何图像库
    row = w * 3
    pad = (4 - row % 4) % 4
    pixels = bytearray()
    src = buf.raw
    for y in range(h):
        base_i = (h - 1 - y) * w * 4          # BMP 自下而上
        line = bytearray()
        for x in range(w):
            o = base_i + x * 4
            line += bytes((src[o], src[o + 1], src[o + 2]))
        line += b'\x00' * pad
        pixels += line
    hdr = bytearray()
    hdr += b'BM'
    hdr += (14 + 40 + len(pixels)).to_bytes(4, 'little')
    hdr += b'\x00\x00\x00\x00'
    hdr += (54).to_bytes(4, 'little')
    hdr += (40).to_bytes(4, 'little')
    hdr += w.to_bytes(4, 'little') + h.to_bytes(4, 'little')
    hdr += (1).to_bytes(2, 'little') + (24).to_bytes(2, 'little')
    hdr += (0).to_bytes(4, 'little') + len(pixels).to_bytes(4, 'little')
    hdr += (2835).to_bytes(4, 'little') * 2
    hdr += (0).to_bytes(4, 'little') * 2
    open(out, 'wb').write(bytes(hdr) + bytes(pixels))
    print("saved", out)

    g.DeleteObject(bmp)
    g.DeleteDC(mdc)
    u.ReleaseDC(hwnd, hdc)
    return 0


if __name__ == "__main__":
    sys.exit(grab(int(sys.argv[1]), sys.argv[2]))
