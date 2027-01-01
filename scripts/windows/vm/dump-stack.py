#!/usr/bin/env python3 -I
"""在 Mac 上看虛擬機（ARM64）的傾印停在哪：原生的函式名稱，dotnet-dump 看不到 WinUI、CoreCLR 裡面（design-windows §15.2）。

  scripts/windows/vm/scp.sh vm:C:/dumps/Shiyin.exe.1234.dmp /tmp/a.dmp
  scripts/windows/vm/dump-stack.py /tmp/a.dmp              # 當掉的執行緒、主執行緒；0xc000027b 列出裡面存的錯誤
  scripts/windows/vm/dump-stack.py /tmp/a.dmp --threads    # 每一條執行緒

符號檔從微軟的符號伺服器抓（WinUI 約 300 MB），放 ~/Library/Caches/ShiyinBuild-win/symbols，抓過的不再抓。
寫「程式產生的」是 C# 的函式，用虛擬機裡的 dotnet-dump 看（setthread、clrstack）。
"""
import argparse, bisect, concurrent.futures, mmap, os, struct, subprocess, sys, urllib.request

SYMBOLS = os.path.expanduser('~/Library/Caches/ShiyinBuild-win/symbols')
NAMED = {'coreclr.dll', 'microsoft.ui.xaml.dll'}   # 其他的模組只寫位移（WinUI 的控制項庫也有 300 MB，很少停在裡面）
SERVER = 'https://msdl.microsoft.com/download/symbols'


def mapped(path):
    with open(path, 'rb') as f: return mmap.mmap(f.fileno(), 0, access=mmap.ACCESS_READ)


class Dump:
    def __init__(self, path):
        self.m = m = mapped(path)
        if m[:4] != b'MDMP': sys.exit('不是傾印檔')
        _, _, count, rva = struct.unpack_from('<IIII', m, 0)
        self.streams = {}
        for i in range(count):
            kind, size, at = struct.unpack_from('<III', m, rva + 12 * i)
            self.streams.setdefault(kind, at)
        at = self.streams[7]
        if struct.unpack_from('<H', m, at)[0] != 12: sys.exit('只會看 ARM64 的傾印（x64 沒有一路串起來的堆疊框）')
        self.modules = sorted(self._modules(self.streams[4]))
        self.ranges = []
        count, offset = struct.unpack_from('<QQ', m, self.streams[9])
        for i in range(count):
            start, size = struct.unpack_from('<QQ', m, self.streams[9] + 16 + 16 * i)
            self.ranges.append((start, size, offset))
            offset += size
        self.starts = [r[0] for r in self.ranges]
        self.symbols = {}

    def _modules(self, at):
        m = self.m
        for i in range(struct.unpack_from('<I', m, at)[0]):
            o = at + 4 + 108 * i
            base, size, _, _, name = struct.unpack_from('<QIIII', m, o)
            length, = struct.unpack_from('<I', m, name)
            cv_size, cv = struct.unpack_from('<II', m, o + 76)
            data, pdb = m[cv:cv + cv_size], None
            if data[:4] == b'RSDS':
                a, b, c = struct.unpack_from('<IHH', data, 4)
                key = '%08X%04X%04X%s%X' % (a, b, c, data[12:20].hex().upper(), struct.unpack_from('<I', data, 20)[0])
                pdb = (data[24:].split(b'\0')[0].decode('utf8', 'replace').split('\\')[-1], key)
            yield base, size, m[name + 4:name + 4 + length].decode('utf-16le').split('\\')[-1], pdb

    def read(self, address, size):
        i = bisect.bisect_right(self.starts, address) - 1
        if i < 0: return b''
        start, length, offset = self.ranges[i]
        at = address - start
        return self.m[offset + at:offset + at + min(size, length - at)] if at < length else b''

    def name(self, address):
        for base, size, module, pdb in self.modules:
            if base <= address < base + size:
                if module.lower() in NAMED and pdb:
                    if module not in self.symbols: self.symbols[module] = load_symbols(*pdb)
                    if found := self.symbols[module]:
                        i = bisect.bisect_right(found[1], address - base) - 1
                        if i >= 0: return f'{module}!{undecorated(found[0][i][1])}+0x{address - base - found[0][i][0]:x}'
                return f'{module}+0x{address - base:x}'
        return '（程式產生的）'

    def threads(self):
        at = self.streams[3]
        for i in range(struct.unpack_from('<I', self.m, at)[0]):
            o = at + 4 + 48 * i
            yield struct.unpack_from('<I', self.m, o)[0], struct.unpack_from('<I', self.m, o + 44)[0]

    def stack(self, context, limit):
        """從暫存器的內容（CONTEXT）一路往回走：堆疊框（x29）串起來的"""
        x = struct.unpack_from('<31Q', self.m, context + 8)
        pc, = struct.unpack_from('<Q', self.m, context + 8 + 32 * 8)
        lines, frame = [self.name(pc), self.name((x[30] & 0xffffffffffff) - 4)], x[29]
        while len(lines) < limit:
            data = self.read(frame, 16)
            if len(data) < 16: break
            following, back = struct.unpack('<QQ', data)
            lines.append(self.name((back & 0xffffffffffff) - 4))
            if following <= frame: break
            frame = following
        return lines


def undecorated(name):
    try: return subprocess.run(['/usr/bin/c++filt', '-_', name], capture_output=True, text=True).stdout.strip() or name
    except OSError: return name


def load_symbols(pdb, key):
    """公開的符號（S_PUB32）：位移 → 名稱"""
    folder = os.path.join(SYMBOLS, pdb, key)
    path = os.path.join(folder, pdb)
    if not os.path.exists(path):
        os.makedirs(folder, exist_ok=True)
        if not download(f'{SERVER}/{pdb}/{key}/{pdb}', path): return None
    m = mapped(path)
    block, _, _, directory, _, map_at = struct.unpack_from('<6I', m, 32)
    need = (directory + block - 1) // block
    table = b''.join(m[b * block:(b + 1) * block] for b in struct.unpack_from(f'<{need}I', m, map_at * block))[:directory]
    count, = struct.unpack_from('<I', table, 0)
    sizes, at, streams = struct.unpack_from(f'<{count}I', table, 4), 4 + 4 * count, []
    for size in sizes:
        size = 0 if size == 0xffffffff else size
        used = (size + block - 1) // block
        streams.append((size, struct.unpack_from(f'<{used}I', table, at)))
        at += 4 * used

    def stream(i): return b''.join(m[b * block:(b + 1) * block] for b in streams[i][1])[:streams[i][0]]
    info = stream(3)
    extra = 64 + sum(struct.unpack_from('<5I', info, 24)) + struct.unpack_from('<I', info, 52)[0]
    headers = stream(struct.unpack_from('<11H', info, extra)[5])
    sections = [struct.unpack_from('<I', headers, 40 * i + 12)[0] for i in range(len(headers) // 40)]
    records, at, found = stream(struct.unpack_from('<H', info, 20)[0]), 0, []
    while at + 4 <= len(records):
        length, kind = struct.unpack_from('<HH', records, at)
        if kind == 0x110E:
            offset, section = struct.unpack_from('<IH', records, at + 8)
            if 1 <= section <= len(sections):
                found.append((sections[section - 1] + offset, records[at + 14:records.index(b'\0', at + 14)].decode('utf8', 'replace')))
        at += length + 2
    found.sort()
    return found, [f[0] for f in found]


def download(url, path):
    """分段同時抓：整個檔案一次抓會逾時"""
    try:
        with urllib.request.urlopen(urllib.request.Request(url, method='HEAD'), timeout=60) as r: url, total = r.url, int(r.headers['Content-Length'])
    except OSError as e:
        print(f'沒有符號檔 {os.path.basename(path)}（{e}）', file=sys.stderr)
        return False
    print(f'下載符號檔 {os.path.basename(path)}，{total >> 20} MB', file=sys.stderr)
    part, step = path + '.part', 4 << 20
    with open(part, 'wb') as f: f.truncate(total)

    def one(start):
        end = min(start + step, total) - 1
        for attempt in range(6):
            try:
                with urllib.request.urlopen(urllib.request.Request(url, headers={'Range': f'bytes={start}-{end}'}), timeout=60) as r: data = r.read()
                if len(data) != end - start + 1: continue
                with open(part, 'r+b') as f:
                    f.seek(start)
                    f.write(data)
                return
            except OSError:
                if attempt == 5: raise
        raise OSError(f'第 {start} 段抓不完整')
    with concurrent.futures.ThreadPoolExecutor(12) as pool: list(pool.map(one, range(0, total, step)))
    os.replace(part, path)
    return True


def main():
    args = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    args.add_argument('dump')
    args.add_argument('--threads', action='store_true', help='每一條執行緒')
    args.add_argument('--depth', type=int, default=40, help='每一條最多幾層')
    args = args.parse_args()
    dump = Dump(args.dump)
    crashed = None
    if at := dump.streams.get(6):
        crashed, _, code, _, _, address, count = struct.unpack_from('<IIIIQQI', dump.m, at)
        values = struct.unpack_from('<15Q', dump.m, at + 40)[:min(count, 15)]
        print(f'代碼 0x{code:x}，執行緒 {crashed:#x}，{dump.name(address)}，參數 {" ".join(hex(v) for v in values)}')
        show(dump.stack(struct.unpack_from('<I', dump.m, at + 164)[0], args.depth))
        if code == 0xc000027b: stowed(dump, *values[:2])
    for i, (thread, context) in enumerate(dump.threads()):
        if thread == crashed or not (args.threads or i == 0): continue
        print(f'\n{"主執行緒" if i == 0 else "執行緒"} {thread:#x}')
        show(dump.stack(context, args.depth))


def stowed(dump, array, count):
    """0xc000027b：WinUI 把一路上的錯誤存起來才結束程式。最後一個是最早發生的"""
    for i in range(min(count, 8)):
        data = dump.read(struct.unpack('<Q', dump.read(array + 8 * i, 8))[0], 56)
        code, form = struct.unpack_from('<II', data, 8)
        word, words, at = struct.unpack_from('<IIQ', data, 24)
        print(f'\n存起來的錯誤 {i + 1}/{count}：0x{code:x}')
        if form & 3 != 1 or word != 8: continue   # 只有文字，沒有堆疊
        trace = dump.read(at, 8 * min(words, 200))
        show([dump.name(v - 4) for v, in struct.iter_unpack('<Q', trace[:len(trace) // 8 * 8])][:30])


def show(lines):
    for line in lines: print('  ' + line[:200])


main()
