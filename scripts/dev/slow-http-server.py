#!/usr/bin/env python3
# 慢慢送檔案的 HTTP 伺服器：測下載到一半的狀況（背景下載中開始錄音、下載中斷線，design §142.7）。
# 用法：python3 -u scripts/dev/slow-http-server.py <資料夾> <埠> <每秒位元組>
# 只聽 127.0.0.1；要讓下載中斷就把它停掉。
import http.server, sys, time

root, port, rate = sys.argv[1], int(sys.argv[2]), int(sys.argv[3])


class Handler(http.server.SimpleHTTPRequestHandler):
    def __init__(self, *args, **kwargs):
        super().__init__(*args, directory=root, **kwargs)

    def copyfile(self, source, output):
        while True:
            chunk = source.read(max(1, rate // 10))
            if not chunk:
                break
            try:
                output.write(chunk)
            except (BrokenPipeError, ConnectionResetError):
                return
            time.sleep(0.1)


http.server.ThreadingHTTPServer(("127.0.0.1", port), Handler).serve_forever()
