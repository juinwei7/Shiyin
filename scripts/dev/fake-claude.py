#!/usr/bin/env python3
"""驗證用的假 claude CLI（design §40.3、§136.7）：照 claude -p 的輸出格式回固定的結果，不連網、不用帳號。

用法：建一個資料夾，把這支複製（或連結）成資料夾裡的 `claude`、加執行權限，DEBUG 版用 `-debugToolDirectory <資料夾>` 開。
同一個資料夾裡的 fake-claude.json 可以改行為（每次執行都重讀）：
  {"structured": {...}}   回的 structured_output（預設是提問的回答）
  {"delay": 0.2}          --include-partial-messages 時每一小段等幾秒（預設 0.05）
  {"fail": "訊息"}        回 is_error 的結果（測失敗）
  {"exit": 1}             什麼都不印、用這個結束代碼結束
每次執行把參數和 stdin 記在資料夾裡的 fake-claude.log（一行一個 JSON）。
"""
import json
import os
import sys
import time

# 被連結成工具資料夾裡的 claude 時，設定和紀錄放在那個資料夾
DIR = os.path.dirname(os.path.abspath(sys.argv[0]))
ANSWER = {"answer": "假的 claude 的回答：小王負責寄信，下週三前寄出。",
          "points": [{"text": "小王說他來寫信的範本", "sources": [1]}, {"text": "期限訂在下週三", "sources": [2]}],
          "suggestions": [],
          "found": True,
          "citations": [{"time": "00:05", "quote": "我來寫信的範本"}, {"time": "00:10", "quote": "那就下週三"}]}


def config():
    try:
        with open(os.path.join(DIR, "fake-claude.json"), encoding="utf-8") as f:
            return json.load(f)
    except (OSError, ValueError):
        return {}


def emit(obj):
    sys.stdout.write(json.dumps(obj, ensure_ascii=False) + "\n")
    sys.stdout.flush()


def main():
    args = sys.argv[1:]
    stdin = sys.stdin.read()
    with open(os.path.join(DIR, "fake-claude.log"), "a", encoding="utf-8") as f:
        f.write(json.dumps({"args": args, "stdin": stdin[:2000], "t": round(time.time(), 3)}, ensure_ascii=False) + "\n")
    cfg = config()
    if "exit" in cfg:
        sys.exit(int(cfg["exit"]))
    structured = cfg.get("structured", ANSWER)
    if cfg.get("fail"):
        result = {"type": "result", "subtype": "error", "is_error": True, "result": cfg["fail"]}
    else:
        result = {"type": "result", "subtype": "success", "is_error": False, "result": "", "structured_output": structured}
    streaming = "stream-json" in args and "--output-format" in args
    if not streaming:
        emit(result)
        return
    emit({"type": "system", "subtype": "init", "session_id": "fake"})
    if "--include-partial-messages" in args and not cfg.get("fail"):
        delay = float(cfg.get("delay", 0.05))
        emit({"type": "stream_event", "event": {"type": "message_start", "message": {}}})
        emit({"type": "stream_event", "event": {"type": "content_block_start", "index": 0,
                                                "content_block": {"type": "tool_use", "name": "StructuredOutput", "input": {}}}})
        text = json.dumps(structured, ensure_ascii=False)
        for i in range(0, len(text), 6):
            emit({"type": "stream_event", "event": {"type": "content_block_delta", "index": 0,
                                                    "delta": {"type": "input_json_delta", "partial_json": text[i:i + 6]}}})
            time.sleep(delay)
        emit({"type": "stream_event", "event": {"type": "content_block_stop", "index": 0}})
    emit(result)


if __name__ == "__main__":
    main()
