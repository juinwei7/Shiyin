#!/usr/bin/env python3
"""安裝說明的 Developer ID 版（design §112.6）：拿掉 <!-- unsigned:start -->～<!-- unsigned:end --> 的段落，
打開 <!-- devid:start ～ devid:end --> 註解裡的段落。用法：install-guide-variant.py <輸入.html> <輸出.html>"""
import re
import sys

text = open(sys.argv[1], encoding="utf-8").read()
text = re.sub(r"<!-- unsigned:start -->.*?<!-- unsigned:end -->\n?", "", text, flags=re.S)
text = re.sub(r"<!-- devid:start\n(.*?)devid:end -->\n?", r"\1", text, flags=re.S)
if "unsigned:" in text or "devid:" in text:
    sys.exit("安裝說明的標記沒有成對：" + sys.argv[1])
open(sys.argv[2], "w", encoding="utf-8").write(text)
