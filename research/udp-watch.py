"""在城市比赛通道端口上观察客户端的第一批 UDP 数据报。

目的只是取证：确认客户端断开 WebSocket 后是否真的向 127.0.0.1:10206 发包，
以及包长什么样。默认只收不回，避免干扰判断。

用法：python udp-watch.py [端口] [监听秒数]
"""
import binascii
import socket
import sys
import time

port = int(sys.argv[1]) if len(sys.argv) > 1 else 10206
seconds = float(sys.argv[2]) if len(sys.argv) > 2 else 120.0

s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
s.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
s.bind(('127.0.0.1', port))
s.settimeout(1.0)
print('UDP 监听 127.0.0.1:%d，等待 %ds' % (port, seconds), flush=True)

count = 0
t0 = time.time()
while time.time() - t0 < seconds:
    try:
        data, addr = s.recvfrom(4096)
    except socket.timeout:
        continue
    count += 1
    print('\n[%d] %s -> %d 字节' % (count, addr, len(data)), flush=True)
    print('  hex: ' + binascii.hexlify(data[:96]).decode(), flush=True)
    txt = ''.join(chr(c) if 32 <= c < 127 else '.' for c in data[:96])
    print('  txt: ' + txt, flush=True)
    if count >= 20:
        break

print('\n共收到 %d 个数据报' % count, flush=True)
