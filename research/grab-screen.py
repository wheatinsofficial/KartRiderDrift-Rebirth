"""把游戏窗口提到前台并截取其在桌面上的画面（走屏幕合成，绕开 D3D 窗口的 PrintWindow 限制）。

用法：python grab-screen.py <pid> <out.bmp>
"""
import ctypes
import sys
from ctypes import wintypes

u = ctypes.WinDLL('user32', use_last_error=True)
g = ctypes.WinDLL('gdi32', use_last_error=True)

u.EnumWindows.argtypes = [ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM), wintypes.LPARAM]
u.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
u.GetWindowRect.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.RECT)]
u.GetDC.argtypes = [wintypes.HWND]
u.ReleaseDC.argtypes = [wintypes.HWND, wintypes.HDC]
g.BitBlt.argtypes = [wintypes.HDC, ctypes.c_int, ctypes.c_int, ctypes.c_int, ctypes.c_int,
                     wintypes.HDC, ctypes.c_int, ctypes.c_int, wintypes.DWORD]


class BITMAPINFOHEADER(ctypes.Structure):
    _fields_ = [("biSize", wintypes.DWORD), ("biWidth", ctypes.c_long), ("biHeight", ctypes.c_long),
                ("biPlanes", wintypes.WORD), ("biBitCount", wintypes.WORD), ("biCompression", wintypes.DWORD),
                ("biSizeImage", wintypes.DWORD), ("biXPelsPerMeter", ctypes.c_long),
                ("biYPelsPerMeter", ctypes.c_long), ("biClrUsed", wintypes.DWORD), ("biClrImportant", wintypes.DWORD)]


def find(pid):
    best = None

    def cb(h, l):
        p = wintypes.DWORD()
        u.GetWindowThreadProcessId(h, ctypes.byref(p))
        if p.value == pid and u.IsWindowVisible(h) and u.GetWindowTextLengthW(h) > 0:
            r = wintypes.RECT()
            u.GetWindowRect(h, ctypes.byref(r))
            a = (r.right - r.left) * (r.bottom - r.top)
            nonlocal best
            if best is None or a > best[0]:
                best = (a, h)
        return True

    u.EnumWindows(ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)(cb), 0)
    return best[1] if best else 0


def main():
    pid, out = int(sys.argv[1]), sys.argv[2]
    hwnd = find(pid)
    if not hwnd:
        raise SystemExit('找不到窗口')
    u.ShowWindow(hwnd, 9)                  # SW_RESTORE
    u.SetForegroundWindow(hwnd)
    ctypes.windll.kernel32.Sleep(400)

    r = wintypes.RECT()
    u.GetWindowRect(hwnd, ctypes.byref(r))
    x, y = r.left, r.top
    w, h = r.right - r.left, r.bottom - r.top
    print('hwnd=%x rect=(%d,%d) %dx%d' % (hwnd, x, y, w, h))

    sdc = u.GetDC(0)                       # 桌面 DC
    mdc = g.CreateCompatibleDC(sdc)
    bmp = g.CreateCompatibleBitmap(sdc, w, h)
    g.SelectObject(mdc, bmp)
    ok = g.BitBlt(mdc, 0, 0, w, h, sdc, x, y, 0x00CC0020)   # SRCCOPY
    print('BitBlt ->', ok)

    bi = BITMAPINFOHEADER()
    bi.biSize = ctypes.sizeof(BITMAPINFOHEADER)
    bi.biWidth, bi.biHeight = w, -h
    bi.biPlanes, bi.biBitCount, bi.biCompression = 1, 32, 0
    buf = ctypes.create_string_buffer(w * h * 4)
    lines = g.GetDIBits(mdc, bmp, 0, h, buf, ctypes.byref(bi), 0)
    print('GetDIBits', lines)

    row = w * 3
    pad = (4 - row % 4) % 4
    src = buf.raw
    px = bytearray()
    for yy in range(h):
        b0 = (h - 1 - yy) * w * 4
        line = bytearray()
        for xx in range(w):
            o = b0 + xx * 4
            line += bytes((src[o], src[o + 1], src[o + 2]))
        line += b'\x00' * pad
        px += line
    hdr = bytearray(b'BM') + (14 + 40 + len(px)).to_bytes(4, 'little') + b'\x00\x00\x00\x00'
    hdr += (54).to_bytes(4, 'little') + (40).to_bytes(4, 'little')
    hdr += w.to_bytes(4, 'little') + h.to_bytes(4, 'little')
    hdr += (1).to_bytes(2, 'little') + (24).to_bytes(2, 'little')
    hdr += (0).to_bytes(4, 'little') + len(px).to_bytes(4, 'little')
    hdr += (2835).to_bytes(4, 'little') * 2 + (0).to_bytes(4, 'little') * 2
    open(out, 'wb').write(bytes(hdr) + bytes(px))
    print('saved', out)

    g.DeleteObject(bmp)
    g.DeleteDC(mdc)
    u.ReleaseDC(0, sdc)


if __name__ == '__main__':
    main()
