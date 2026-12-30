#!/usr/bin/env python3
"""假的拾音雲端（design §109.6）：照 design §109.2 的 API 回應，給 app 端驗證帳號、方案和用量、工作區、額度用完、分享的密碼和只能看。
真的雲端伺服器在私人伺服器專案；這裡只用 Python 內建模組、資料只放記憶體。

  轉得慢時推薦雲端（R176、design §148.4）：--max-meeting <分鐘>（單場上限，預設 60）、--minutes-left <分鐘>（帳號這個月剩幾分鐘）、
    --old-cloud（info、account 不給上限，同還沒更新的雲端）

用法：scripts/dev/fake-cloud-server.py [--port 8789] [--quota transcribe,summarize,meeting] [--team] [--no-share-links] [--announcements <檔案>] [--records]
  拾音 DEBUG 版：open … --args -cloudServerURL http://127.0.0.1:8789
  登入：瀏覽器的登入頁輸入任何信箱；或 shiyinctl enterprise login http://127.0.0.1:8789 amy@example.com <輸出.json>
  --announcements：GET /api/v1/announcements 回這個檔案的內容（{"announcements": […]}，每次重讀：改檔案就是發新的、撤掉，design §123.5）；
    沒給是舊的伺服器（404）。POST、DELETE /api/v1/push/devices 印出收到的（token 只印前 8 個字）
  --quota：雲端轉錄、整理回 403 quota_exceeded（meeting：錄音超過單場上限的回 maxMeetingMinutes，短的照舊回伺服器忙）；--team：帳號多一個團隊工作區；--no-share-links：同舊的伺服器（沒有 share-links）
"""
import argparse, base64, hashlib, html, json, re, secrets, threading, time, urllib.error, urllib.parse, urllib.request
from pathlib import Path
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

parser = argparse.ArgumentParser()
parser.add_argument("--port", type=int, default=8789)
parser.add_argument("--quota", default="")
parser.add_argument("--team", action="store_true")
parser.add_argument("--no-share-links", action="store_true")
parser.add_argument("--announcements", default="")
# 雲端紀錄（design §117.1）：info 的 records.enabled、/api/v1/records/…（同 Windows 測試的 FakeEnterprise，記憶體裡；同一個信箱的兩台共用）
parser.add_argument("--records", action="store_true")
# 下載錄音前等幾秒：看會議頁的「正在從雲端下載錄音…」（design §117.3）
parser.add_argument("--audio-delay", type=float, default=0)
# 某一場壞掉（D302、design §117.3）：檔案裡一行一個「第幾場 content|audio|put|delete 狀態碼」，照第一次存上來的順序、從 1 數，狀態碼 0 是傳到一半斷線，200 是傳得完、內容是壞的。
# 402 是公司伺服器的授權到期、413 是空間放不下（同伺服器的回法）、503 是磁碟快滿；第幾場寫 * 是每一場。
# 每次重讀：清空檔案就是修好了（看其他場照常、側欄寫「N 場沒辦法同步」、按「再試一次」就好）
parser.add_argument("--records-broken", default="")
# 整理（design §125）：--llm-proxy 把 /api/v1/llm/chat/completions 轉給 fake-llm-server.py（例如 http://127.0.0.1:8792/v1）；
# 沒給是「假的雲端不整理」（503）。--llm-busy N：前 N 個整理請求先回 503（看 app 的重試，R150）
parser.add_argument("--llm-proxy", default="")
parser.add_argument("--llm-busy", type=int, default=0)
# 提問邊產生邊顯示（R161.9、design §36.2）：info 加 llmStream，帶 "stream": true 的整理請求把上游的 event-stream 逐行轉回
# （開頭先送一行 ": ping" 註解）；--llm-stream-error：轉幾行之後改送伺服器自己的錯誤事件再結束（看 app 只顯示訊息）
parser.add_argument("--llm-stream", action="store_true")
parser.add_argument("--llm-stream-error", action="store_true")
# 轉錄（design §36.3）：--transcribe 排隊秒數,轉錄秒數。收完錄音後先排隊（前一半前面還有 1 場），再慢慢轉、回一段假的逐字稿；
# 沒給是「假的雲端不轉錄」（503）。看會議頁排隊、轉錄中的進度和剩餘時間
parser.add_argument("--transcribe", default="")
# 上傳卡住（R165、design §36.2）：前 N 個 PATCH（錄音、分享的封包、雲端紀錄）只讀 64 KB 就不讀、不回，2 分鐘後才關掉連線。
# 看 app 30 秒後斷掉這一塊、等一下再從收到的地方接著傳
parser.add_argument("--upload-stall", type=int, default=0)
# 帳號的方案（R167：排隊時付費寫「訂閱優先」、free 多「訂閱優先轉錄…」）；給了狀態也回 prioritized。沒給照舊（第二個工作區 team、其他 free）
parser.add_argument("--plan", default="")
# --plan-expires：收到第一個轉錄就把方案換成 free（訂閱剛到期，app 還記著付費方案；看排隊時重拿帳號、給「訂閱優先轉錄…」）
parser.add_argument("--plan-expires", action="store_true")
# 加分享名單先等幾秒再做（R160.24：檔案傳完、正在加名單時關掉彈窗，一樣是不分享了）
parser.add_argument("--recipients-delay", type=float, default=0)
# 這個檔案在的時候分享的請求都回 503（R160.25：分享過、讀不到狀態；刪掉檔案再按「再試一次」）
parser.add_argument("--shares-down-file", default="")
# 方案的上限（R176、design §148.4）：info 的 freePlan、account 的 limits；--old-cloud 兩個都不給
parser.add_argument("--max-meeting", type=int, default=60)
parser.add_argument("--minutes-left", type=int, default=None)
parser.add_argument("--old-cloud", action="store_true")
parser.add_argument("--reserved", type=int, default=0)
options = parser.parse_args()
QUOTA = set(filter(None, options.quota.split(",")))
BASE = f"http://127.0.0.1:{options.port}"
lock = threading.Lock()
codes, tokens, refresh_tokens, shares, guesses = {}, {}, {}, {}, {}
records, uploads, record_state = {}, {}, {"seq": 0, "folders_revision": 0, "folders": []}
llm_state = {"requests": 0}
upload_state = {"stalls": 0}
plan_state = {"plan": options.plan}
transcriptions = {}


def b64url(data):
    return base64.urlsafe_b64encode(data).rstrip(b"=").decode()


def workspaces(email):
    personal = {"id": "1", "kind": "personal", "name": email.split("@")[0], "role": "owner"}
    return [personal] + ([{"id": "2", "kind": "team", "name": "設計部", "role": "member"}] if options.team else [])


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, fmt, *args):
        print("fake-cloud:", self.command, self.path.split("?")[0], args[1] if len(args) > 1 else "")

    # MARK: 回應

    def stream_llm(self):
        """把上游（fake-llm-server.py）的 event-stream 逐行轉回 app（design §36.2）"""
        with lock:
            if self.user() is None:
                return self.error(401, "unauthorized", "要先登入")
            llm_state["requests"] += 1
            count = llm_state["requests"]
        print("fake-cloud: llm request", count, "stream", self.headers.get("X-Shiyin-Purpose"), flush=True)
        forward = urllib.request.Request(options.llm_proxy.rstrip("/") + "/chat/completions", data=self.request_body, method="POST",
                                         headers={"Content-Type": "application/json", "Authorization": "Bearer fake"})
        try:
            response = urllib.request.urlopen(forward, timeout=120)
        except urllib.error.HTTPError as e:
            return self.send(e.code, e.read())
        with response:
            if "text/event-stream" not in (response.headers.get("Content-Type") or ""):
                return self.send(response.status, response.read())   # 上游不理 stream：照一般的 JSON 回
            self.send_response(200)
            self.send_header("Content-Type", "text/event-stream")
            self.send_header("Cache-Control", "no-cache")
            self.send_header("X-Accel-Buffering", "no")
            self.send_header("Connection", "close")   # 沒有 Content-Length：轉完關掉連線才算結束
            self.close_connection = True
            self.end_headers()
            self.wfile.write(b": ping\n\n")
            self.wfile.flush()
            data_lines = 0
            for raw in response:
                if raw.startswith(b"data:"):
                    data_lines += 1
                    if options.llm_stream_error and data_lines > 4:
                        error = {"error": {"kind": "server_error", "message": "假的雲端：整理的模型中途出錯了"}}
                        self.wfile.write(b"data: " + json.dumps(error, ensure_ascii=False).encode() + b"\n\n")
                        self.wfile.flush()
                        return print("fake-cloud: 串流中送了錯誤事件", flush=True)
                self.wfile.write(raw)
                self.wfile.flush()
            print("fake-cloud: 串流轉完", data_lines, "段", flush=True)

    def send(self, status, body=b"", content_type="application/json", headers=None):
        if isinstance(body, (dict, list)):
            body = json.dumps(body, ensure_ascii=False).encode()
        elif isinstance(body, str):
            body = body.encode()
        self.send_response(status)
        if body or status not in (204, 304):
            self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(body)))
        for k, v in (headers or {}).items():
            self.send_header(k, v)
        self.end_headers()
        if self.command != "HEAD":
            self.wfile.write(body)
        return True   # 已經回應了（呼叫的地方 return self.send(...)／self.error(...) 就不會再往下走）

    def error(self, status, kind, message, **extra):
        return self.send(status, {"error": {"kind": kind, "message": message, **extra}})

    def stall_upload(self):
        """--upload-stall：這個 PATCH 要不要卡住；要的話讀 64 KB 就停著，2 分鐘後關掉連線"""
        with lock:
            if upload_state["stalls"] >= options.upload_stall:
                return False
            upload_state["stalls"] += 1
        self.rfile.read(min(64 * 1024, int(self.headers.get("Content-Length") or 0)))
        print("fake-cloud: upload stalled", self.path, flush=True)
        time.sleep(120)
        self.close_connection = True
        return True

    def body(self):
        """請求的內容：route 一開始就讀完（提早回錯誤時沒讀的內容會留在連線裡，下一個請求就解析錯了）"""
        return self.request_body

    def json(self):
        try:
            return json.loads(self.body() or b"{}")
        except ValueError:
            return {}

    def user(self):
        auth = self.headers.get("Authorization", "")
        return tokens.get(auth[7:]) if auth.startswith("Bearer ") else None

    def transcription(self, m, job_id, part):
        """假的轉錄（--transcribe 排隊秒數,轉錄秒數）：分塊上傳 → 排隊 → 轉錄 → 結果（design §36.2、§36.3）"""
        job = transcriptions.get(job_id)
        if job is None:
            return self.error(404, "not_found", "找不到這個轉錄工作")
        queue_seconds, run_seconds = (float(v) for v in options.transcribe.split(","))
        offset = {"Upload-Offset": str(job["received"])}
        if part == "/audio" and m == "HEAD":
            return self.send(200, headers=offset)
        if part == "/audio" and m == "PATCH":
            if int(self.headers.get("Upload-Offset", "-1")) != job["received"]:
                return self.send(409, headers=offset)
            job["received"] += len(self.body())
            if job["received"] >= job["bytes"] and job["uploaded"] is None:
                job["uploaded"] = time.time()
                print("fake-cloud: transcription uploaded", job_id[:8], flush=True)
            return self.send(204, headers={"Upload-Offset": str(job["received"])})
        if part == "/result" and m == "GET":
            return self.send(200, {"segments": [{"start": 0.0, "end": 3.0, "text": "假的雲端轉錄的第一句。"}], "engine": "breeze"})
        if part == "" and m == "DELETE":
            transcriptions.pop(job_id, None)
            return self.send(204)
        if part == "" and m == "GET":
            if job["uploaded"] is None:
                return self.send(200, {"id": job_id, "status": "uploading"})
            elapsed = time.time() - job["uploaded"]
            if elapsed < queue_seconds:
                return self.send(200, {"id": job_id, "status": "queued", "queueAhead": 1 if elapsed < queue_seconds / 2 else 0,
                                       # 給了 --plan 才回（照方案：不是 free 就是優先）；沒給等於舊的雲端
                                       **({"prioritized": plan_state["plan"] != "free"} if plan_state["plan"] else {})})
            if elapsed < queue_seconds + run_seconds:
                return self.send(200, {"id": job_id, "status": "running", "stage": "transcribe", "progress": (elapsed - queue_seconds) / run_seconds})
            return self.send(200, {"id": job_id, "status": "done"})
        return self.error(405, "method_not_allowed", "不支援")

    # MARK: 路由

    def do_HEAD(self): self.route()
    def do_GET(self): self.route()
    def do_POST(self): self.route()
    def do_PATCH(self): self.route()
    def do_DELETE(self): self.route()
    def do_PUT(self): self.route()

    def route(self):
        # 卡住的上傳不拿著 lock（其他請求照常回）
        if self.command == "PATCH" and self.stall_upload():
            return
        length = int(self.headers.get("Content-Length") or 0)
        self.request_body = self.rfile.read(length) if length else b""
        url = urllib.parse.urlsplit(self.path)
        path, query = url.path, urllib.parse.parse_qs(url.query)
        if options.shares_down_file and path.startswith("/api/v1/shares") and Path(options.shares_down_file).exists():
            return self.error(503, "unavailable", "假的雲端：分享暫時不能用")
        # 串流的整理請求不拿著 lock（要好幾秒，其他請求不能被卡住）
        if options.llm_stream and options.llm_proxy and path in ("/api/v1/llm", "/api/v1/llm/chat/completions") and self.command == "POST" \
                and (self.json() or {}).get("stream") is True and "summarize" not in QUOTA:
            try:
                return self.stream_llm()
            except BrokenPipeError:
                return print("fake-cloud: app 關掉了串流的連線", flush=True)
        with lock:
            try:
                self.dispatch(path, query)
            except BrokenPipeError:
                pass

    def dispatch(self, path, query):
        m = self.command
        if path == "/api/v1/info":
            return self.send(200, {
                "server": "shiyin", "apiVersion": 1, "minAppApi": 1, "name": "拾音雲端（測試）", "version": "0.1.0-fake", "login": "/login",
                "maxAudioSeconds": 28800, "transcription": {"engine": "breeze", "languages": ["zh", "en", "ja", "yue", "ko"]}, "llm": True, "cloud": True,
                **({} if options.old_cloud else {"freePlan": {"transcribeMinutes": 120, "maxMeetingMinutes": options.max_meeting, "summaries": 10}}),
                **({"llmStream": True} if options.llm_stream else {}),
                "sharing": {"enabled": True, "publicLinks": True, "maxDays": 30, "maxBytes": 2 * 1024 ** 3,
                            "linkAccess": ["team", "password", "public"] if options.team else ["password", "public"], "viewOnly": True},
                **({"records": {"enabled": True}} if options.records else {})})
        if path == "/login" and m == "GET":
            return self.login_page(query)
        if path == "/login/dev" and m == "POST":
            return self.dev_login()
        if path == "/api/v1/auth/token" and m == "POST":
            return self.token()
        if path == "/api/v1/auth/logout":
            return self.send(204)
        if path.startswith("/s/") or path.startswith("/shares/"):
            return self.web(path)
        if path.startswith("/api/v1/share-links/") and m == "GET":
            if options.no_share_links:
                return self.send(404)
            token = path.rsplit("/", 1)[1]
            share = next((s for s in shares.values() if s.get("link") and s["link"]["token"] == token), None)
            if share is None:
                return self.guess() or self.error(404, "not_found", "找不到這個分享（可能已經停止分享或過期）")
            return self.link_summary(share, token, include_id=True)
        if re.fullmatch(r"/api/v1/shares/[0-9a-f]{32}/(summary|package|imported)", path) and query.get("t"):
            share = shares.get(path.split("/")[4])
            token = query["t"][0]
            if share is None or not share.get("link") or share["link"]["token"] != token:
                return self.guess() or self.error(404, "not_found", "找不到這個分享（可能已經停止分享或過期）")
            if (denied := self.link_access(share)) is not None:
                return denied
            return self.share_content(share, path.rsplit("/", 1)[1])
        user = self.user()
        if user is None:
            return self.error(401, "unauthorized", "要先登入")
        workspace = self.headers.get("X-Shiyin-Workspace")
        if workspace and workspace not in [w["id"] for w in workspaces(user)]:
            return self.error(403, "workspace_forbidden", "你不是這個工作區的成員")
        if path == "/api/v1/glossary":
            return self.error(404, "not_found", "沒有詞彙表")
        if path == "/api/v1/account":
            return self.account(user, workspace)
        if path == "/api/v1/transcriptions" and m == "POST":
            if options.plan_expires:
                plan_state["plan"] = "free"
            if "meeting" in QUOTA:
                # 長度照 16 kHz、16 位元算（同雲端的 estimated_seconds）
                seconds = (int((self.json().get("audio") or {}).get("bytes") or 0) - 44) / 32000 / max(1, int((self.json().get("audio") or {}).get("channels") or 1))
                if seconds > options.max_meeting * 60:
                    return self.error(403, "quota_exceeded", "這場比方案的單場上限長", limit="maxMeetingMinutes", used=round(seconds / 60), max=options.max_meeting)
            if "transcribe" in QUOTA:
                return self.error(403, "quota_exceeded", "這個月的雲端轉錄用完了", limit="transcribeMinutes", used=60, max=60, resetsAt="2026-12-01T00:00:00+08:00")
            if not options.transcribe:
                return self.error(503, "busy", "假的雲端不轉錄")
            job_id = secrets.token_hex(16)
            transcriptions[job_id] = {"bytes": int((self.json().get("audio") or {}).get("bytes") or 0), "received": 0, "uploaded": None}
            # 建工作的 settings 印出來（看 app 帶的 engine、detectLanguage，公開 Shiyin design §138.1、§36.2）
            print("fake-cloud: transcription created", job_id[:8], "settings", json.dumps(self.json().get("settings"), ensure_ascii=False), flush=True)
            return self.send(201, {"id": job_id, "status": "uploading"})
        if options.transcribe and (match := re.fullmatch(r"/api/v1/transcriptions/([0-9a-f]{32})(/audio|/result)?", path)):
            return self.transcription(m, match.group(1), match.group(2) or "")
        if path in ("/api/v1/llm", "/api/v1/llm/chat/completions") and m == "POST":
            body = self.body()
            if "summarize" in QUOTA:
                return self.error(403, "quota_exceeded", "這個月的雲端整理用完了", limit="summaries", used=10, max=10, resetsAt="2026-12-01T00:00:00+08:00")
            llm_state["requests"] += 1   # route 已經拿著 lock
            busy = llm_state["requests"] <= options.llm_busy
            print("fake-cloud: llm request", llm_state["requests"], "busy" if busy or not options.llm_proxy else "proxy", flush=True)
            if busy or not options.llm_proxy:
                return self.error(503, "busy", "假的雲端不整理")
            forward = urllib.request.Request(options.llm_proxy.rstrip("/") + "/chat/completions", data=body, method="POST",
                                             headers={"Content-Type": "application/json", "Authorization": "Bearer fake"})
            with urllib.request.urlopen(forward, timeout=120) as response:
                return self.send(response.status, json.loads(response.read()))
        if path == "/api/v1/llm/models":
            return self.send(200, {"data": [{"id": "default", "name": "雲端的模型", "default": True}]})
        if options.records and path.startswith("/api/v1/records"):
            return self.records_api(m, path, query)
        if path == "/api/v1/people":
            return self.send(200, {"people": []})
        if path == "/api/v1/announcements" and m == "GET":
            if not options.announcements:
                return self.error(404, "not_found", "沒有這個 API")
            with open(options.announcements, encoding="utf-8") as f:
                return self.send(200, json.load(f))
        if path == "/api/v1/push/devices" and m in ("POST", "DELETE"):
            request = self.json()
            print("fake-cloud: push", m, str(request.get("token", ""))[:8], request.get("environment"), request.get("language"), flush=True)
            return self.send(204)
        if path == "/api/v1/shared-with-me" and m == "GET":
            return self.send(200, {"shares": [self.item(s, user) for s in shares.values() if user in s["recipients"] and s["status"] == "ready"]})
        if path.startswith("/api/v1/shared-with-me/") and m == "DELETE":
            return self.send(204)
        if path == "/api/v1/shares" and m == "POST":
            return self.create(user)
        match = re.fullmatch(r"/api/v1/shares/([0-9a-f]{32})(/.*)?", path)
        if match:
            return self.share_api(user, shares.get(match.group(1)), match.group(2) or "")
        return self.error(404, "not_found", "沒有這個端點")

    # MARK: 登入（M§36.2；開發用的登入：輸入信箱就好）

    def login_page(self, query):
        state, challenge = query.get("state", [""])[0], query.get("code_challenge", [""])[0]
        page = f"""<!doctype html><meta charset="utf-8"><title>拾音雲端（測試）</title>
<body style="font: 15px -apple-system; max-width: 420px; margin: 60px auto">
<h2>拾音雲端（測試用的假伺服器）</h2><p>輸入任何信箱就能登入或註冊。</p>
<form method="post" action="/login/dev"><input name="email" value="amy@example.com" style="width: 100%; padding: 8px">
<input type="hidden" name="state" value="{html.escape(state)}"><input type="hidden" name="challenge" value="{html.escape(challenge)}">
<p><button style="padding: 8px 16px">登入</button></p></form></body>"""
        self.send(200, page, "text/html; charset=utf-8")

    def dev_login(self):
        form = urllib.parse.parse_qs(self.body().decode())
        email = form.get("email", ["amy@example.com"])[0].strip().lower()
        code = secrets.token_urlsafe(16)
        codes[code] = {"email": email, "challenge": form.get("challenge", [""])[0]}
        callback = "shiyin://auth?" + urllib.parse.urlencode({"code": code, "state": form.get("state", [""])[0]})
        self.send(200, f"<!doctype html><meta charset=utf-8><p>回到拾音…</p><script>window.location.replace({json.dumps(callback)})</script>",
                  "text/html; charset=utf-8")

    def token(self):
        body = self.json()
        if body.get("grant_type") == "authorization_code":
            entry = codes.pop(body.get("code", ""), None)
            if entry is None or b64url(hashlib.sha256(body.get("code_verifier", "").encode()).digest()) != entry["challenge"]:
                return self.error(400, "bad_request", "授權碼不對")
            email = entry["email"]
        elif body.get("grant_type") == "refresh_token":
            email = refresh_tokens.pop(body.get("refresh_token", ""), None)
            if email is None:
                return self.error(401, "unauthorized", "登入已失效")
        else:
            return self.error(400, "bad_request", "grant_type 不對")
        access, refresh = secrets.token_urlsafe(24), secrets.token_urlsafe(24)
        tokens[access], refresh_tokens[refresh] = email, email
        self.send(200, {"access_token": access, "refresh_token": refresh, "expires_in": 3600, "user": {"email": email, "name": email.split("@")[0]}})

    def account(self, user, workspace):
        spaces = workspaces(user)
        current = workspace or spaces[-1]["id"]
        self.send(200, {
            "email": user, "name": user.split("@")[0], "workspaces": spaces, "workspace": current,
            "plan": {"id": plan_state["plan"], "name": plan_state["plan"].capitalize()} if plan_state["plan"]
                    else {"id": "team", "name": "Team"} if current == "2" else {"id": "free", "name": "Free"},
            "usage": {"resetsAt": "2026-12-01T00:00:00+08:00",
                      "transcribeMinutes": {"used": 60 if "transcribe" in QUOTA else 12, "limit": 60} if options.minutes_left is None
                                           else {"used": max(120, options.minutes_left) - options.minutes_left, "limit": max(120, options.minutes_left)},
                      "summaries": {"used": 10 if "summarize" in QUOTA else 3, "limit": None if current == "2" else 10},
                      **({"records": {"used": sum(len(r["content"]) + len(r["audio"] or b"") for r in records.values() if not r["deleted"]),
                                      "limit": 20_000_000_000}} if options.records else {})},
            # transcribeMinutesLeft 是真的雲端算的（正在轉、排隊的也扣掉）；--reserved 模擬別台正在轉的：usage 的 used 不含它
            **({} if options.old_cloud else {"limits": {"maxMeetingMinutes": options.max_meeting,
                "transcribeMinutesLeft": max(0, ((0 if "transcribe" in QUOTA else 48) if options.minutes_left is None else options.minutes_left) - options.reserved)}}),
            "links": {"pricing": BASE + "/pricing", "account": BASE + "/account"}})

    # MARK: 雲端紀錄（design §117.1；同 Windows 測試的 FakeEnterprise）

    def describe(self, rid, r):
        o = {"id": rid, "revision": r["revision"], "deleted": r["deleted"]}
        if r["deleted"]:
            o["purged"] = r["purged"]
            return o
        o["meta"] = r["meta"]
        if r["audio_sha"]:
            o["audio"] = {"sha256": r["audio_sha"], "bytes": len(r["audio"]), "channels": 1}
        return o

    def commit(self, r, up):
        record_state["seq"] += 1
        r.update(revision=r["revision"] + 1, seq=record_state["seq"], meta=up["meta"], content_sha=up["content_sha"], deleted=False, purged=False)
        if up["content"] is not None:
            r["content"] = up["content"]
        if up["audio"] is not None:
            r["audio"], r["audio_sha"] = up["audio"], up["audio_sha"]
        elif not up["keep_audio"]:
            r["audio"], r["audio_sha"] = None, None
        print("fake-cloud: record", r["revision"], "audio" if r["audio_sha"] else "-", flush=True)

    def broken_status(self, m, parts):
        """--records-broken：這個請求要壞掉的話是哪個狀態碼，沒有是 None"""
        file = Path(options.records_broken) if options.records_broken else None
        if file is None or not file.exists() or not parts:
            return None
        number = list(records).index(parts[0]) + 1 if parts[0] in records else 0   # 0：還沒存過的（* 才算）、資料夾
        what = parts[1] if m == "GET" and len(parts) == 2 else {"PUT": "put", "DELETE": "delete"}.get(m)
        for line in file.read_text(encoding="utf-8").splitlines():
            fields = line.split()
            if len(fields) != 3 or fields[1] != what:
                continue
            # 資料夾只有授權到期時不收
            if number and fields[0] == str(number) or fields[0] == "*" and (parts[0] != "folders" or fields[2] == "402"):
                print("fake-cloud: broken", number, what, fields[2], flush=True)
                return int(fields[2])
        return None

    def records_api(self, m, path, query):
        parts = [p for p in path[len("/api/v1/records"):].split("/") if p]
        head = parts[0] if parts else ""
        if (status := self.broken_status(m, parts)) is not None:
            if status == 413:
                return self.send(413, {"kind": "too_large", "usedBytes": 9_900_000_000, "quotaBytes": 10_000_000_000, "message": "雲端紀錄的空間滿了（9.9／10 GB）"})
            if status not in (0, 200):
                return self.error(status, *{402: ("license_required", "企業伺服器的授權已經到期，請聯絡公司的管理者"),
                                            503: ("busy", "企業伺服器的磁碟快滿了，請通知管理者")}.get(status, ("server_error", "這場壞了")))
            self.send_response(200)
            self.send_header("Content-Length", "1000" if status else "1000000")
            self.end_headers()
            self.wfile.write(b"x" * 1000)
            self.close_connection = True
            return None
        if m == "GET" and head == "changes":
            since = int((query.get("since") or ["0"])[0] or 0)
            changed = sorted(((k, r) for k, r in records.items() if r["seq"] > since and r["revision"] > 0), key=lambda p: p[1]["seq"])
            return self.send(200, {"records": [self.describe(k, r) for k, r in changed], "cursor": str(record_state["seq"]), "more": False})
        if head == "folders":
            if m == "GET":
                return self.send(200, {"revision": record_state["folders_revision"], "folders": record_state["folders"]})
            body = self.json()
            if body.get("baseRevision") != record_state["folders_revision"]:
                return self.error(409, "conflict", "資料夾別台先改了")
            record_state["folders_revision"] += 1
            record_state["folders"] = body.get("folders") or []
            return self.send(200, {"revision": record_state["folders_revision"]})
        if m == "GET" and head == "usage":
            alive = [r for r in records.values() if not r["deleted"] and r["revision"] > 0]
            return self.send(200, {"count": len(alive), "usedBytes": sum(len(r["content"]) + len(r["audio"] or b"") for r in alive),
                                   "quotaBytes": 20_000_000_000})
        if m == "DELETE" and not head and query.get("confirm") == ["all"]:
            for r in records.values():
                if not r["deleted"]:
                    record_state["seq"] += 1
                    r.update(deleted=True, purged=True, revision=r["revision"] + 1, seq=record_state["seq"])
            record_state["folders_revision"], record_state["folders"] = 0, []
            return self.send(200, {"ok": True})
        if m == "DELETE":
            r = records.get(head)
            if r is None or r["deleted"]:
                return self.error(404, "not_found", "沒有這場")
            base = (query.get("baseRevision") or [None])[0]
            if base is not None and int(base) != r["revision"]:
                return self.send(409, {"revision": r["revision"]})
            record_state["seq"] += 1
            r.update(deleted=True, revision=r["revision"] + 1, seq=record_state["seq"])
            return self.send(200, {"revision": r["revision"]})
        if m == "PUT" and len(parts) == 1:
            body = self.json()
            r = records.setdefault(head, {"revision": 0, "seq": 0, "deleted": False, "purged": False, "meta": {}, "content": b"",
                                          "content_sha": "", "audio": None, "audio_sha": None})
            if r["revision"] != body.get("baseRevision"):
                return self.send(409, {"revision": r["revision"], "deleted": r["deleted"]})
            audio = body.get("audio")
            up = {"id": head, "meta": body.get("meta") or {}, "content_sha": (body.get("content") or {}).get("sha256", ""), "content": None,
                  "audio": None, "audio_sha": None, "keep_audio": audio == "keep", "parts": {}, "sizes": {}}
            need = []
            if up["content_sha"] != r["content_sha"]:
                need.append("content")
                up["sizes"]["content"] = int(body["content"]["bytes"])
            if isinstance(audio, dict):
                need.append("audio")
                up["sizes"]["audio"] = int(audio["bytes"])
                up["audio_sha"] = audio["sha256"]
            if not need:
                self.commit(r, up)
                return self.send(200, {"revision": r["revision"]})
            token = secrets.token_hex(16)
            uploads[token] = up
            return self.send(202, {"pending": token, "uploads": need})
        if m == "PATCH" and len(parts) == 4 and parts[1] == "uploads":
            up = uploads.get(parts[2])
            if up is None or up["id"] != head:
                return self.error(404, "not_found", "沒有這次上傳")
            part = parts[3]
            data = up["parts"].setdefault(part, bytearray())
            offset = int(self.headers.get("Upload-Offset") or 0)
            if offset != len(data):
                return self.send(409, {"error": {"kind": "offset", "message": "位置不對"}}, headers={"Upload-Offset": str(len(data))})
            data.extend(self.body())
            if len(data) < up["sizes"][part] or any(len(up["parts"].get(k, b"")) < n for k, n in up["sizes"].items()):
                return self.send(204, headers={"Upload-Offset": str(len(data))})
            if "audio" in up["parts"]:
                up["audio"] = bytes(up["parts"]["audio"])
            if "content" in up["parts"]:
                up["content"] = bytes(up["parts"]["content"])
            self.commit(records[head], up)
            del uploads[parts[2]]
            return self.send(200, {"revision": records[head]["revision"]})
        if m == "GET" and len(parts) == 2:
            r = records.get(head)
            data = None if r is None else (r["audio"] if parts[1] == "audio" else r["content"])
            if r is None or data is None:
                return self.error(404, "not_found", "沒有這場")
            revision = (query.get("revision") or [None])[0]
            if revision is not None and int(revision) != r["revision"]:
                return self.error(409, "revision", "版本換了")
            if parts[1] == "audio" and options.audio_delay:
                time.sleep(options.audio_delay)
            return self.send(200, data, "application/octet-stream")
        return self.error(404, "not_found", "沒有這個端點")

    # MARK: 分享（M§99.2、design §109.2）

    def guess(self):
        ip = self.client_address[0]
        guesses[ip] = guesses.get(ip, 0) + 1
        if guesses[ip] > 20:
            return self.error(429, "busy", "錯誤的連結太多次，請稍後再試")
        return None

    def link_access(self, share):
        """可以打開時回 None；不行時已經回應了錯誤，回 True。分享者、名單上的人用自己的登入不用密碼（design §109.2）"""
        link = share["link"]
        user = self.user()
        if user is not None and (user == share["owner"] or user in share["recipients"]):
            return None
        if link["access"] in ("company", "team") and user is None:
            return self.error(401, "unauthorized", "要先登入")
        if link["access"] == "password":
            given = urllib.parse.unquote(self.headers.get("X-Shiyin-Share-Password") or "")   # UTF-8 的百分比編碼（design §109.2）
            if not given:
                return self.error(403, "password_required", "這個連結要密碼")
            if given != link["password"]:
                return self.guess() or self.error(403, "wrong_password", "密碼不對")
        return None

    def link_summary(self, share, token, include_id):
        if (denied := self.link_access(share)) is not None:
            return denied
        body = self.summary(share)
        if include_id:
            body = {"id": share["id"], **body}
        self.send(200, body)

    def summary(self, share):
        return {"from": {"email": share["owner"], "name": share["owner"].split("@")[0]}, "meeting": share["meeting"], "contents": share["contents"],
                "bytes": share["bytes"], "version": share["version"], "expiresAt": share["expiresAt"], "viewOnly": share["viewOnly"]}

    def item(self, share, user):
        return {"id": share["id"], **self.summary(share), "updatedAt": share["updatedAt"], "importedVersion": share["imported"].get(user)}

    def share_content(self, share, what, user=None):
        if what == "summary":
            return self.send(200, self.summary(share))
        if what == "imported":
            body = self.json()
            if user:
                share["imported"][user] = body.get("version", share["version"])
            return self.send(204)
        if share["viewOnly"] and user != share["owner"]:
            return self.error(403, "view_only", "分享的人設定只能看，不能下載")
        data = share["package"]
        headers = {"X-Shiyin-Share-Version": str(share["version"]), "Accept-Ranges": "bytes"}
        if (match := re.fullmatch(r"bytes=(\d+)-(\d*)", self.headers.get("Range", ""))):
            start, end = int(match.group(1)), int(match.group(2) or len(data) - 1)
            if start >= len(data):
                return self.send(416)
            headers["Content-Range"] = f"bytes {start}-{min(end, len(data) - 1)}/{len(data)}"
            return self.send(206, data[start:end + 1], "application/octet-stream", headers)
        self.send(200, data, "application/octet-stream", headers)

    def create(self, user):
        body = self.json()
        package = body.get("package") or {}
        share_id = secrets.token_hex(16)
        shares[share_id] = {
            "id": share_id, "owner": user, "status": "uploading", "version": 1, "meeting": body.get("meeting"), "contents": body.get("contents"),
            "bytes": int(package.get("bytes") or 0), "sha256": package.get("sha256", ""), "received": b"", "package": b"", "viewOnly": bool(body.get("viewOnly")),
            "expiresAt": "2026-12-29T00:00:00Z", "updatedAt": "2026-11-29T00:00:00Z", "recipients": [], "imported": {}, "link": None, "pending": None}
        self.send(200, {"id": share_id, "status": "uploading"})

    def detail(self, share):
        link = share["link"]
        return {"id": share["id"], "status": share["status"], "version": share["version"], "createdAt": "2026-11-29T00:00:00Z",
                "updatedAt": share["updatedAt"], "expiresAt": share["expiresAt"], "meeting": share["meeting"], "contents": share["contents"],
                "bytes": share["bytes"], "uploading": share["pending"] is not None, "viewOnly": share["viewOnly"],
                "recipients": [{"email": r, "name": None, "openedAt": None, "importedAt": None, "importedVersion": share["imported"].get(r)} for r in share["recipients"]],
                "link": {"url": f"{BASE}/s/{link['token']}", "access": link["access"], "createdAt": "2026-11-29T00:00:00Z"} if link else None}

    def share_api(self, user, share, rest):
        m = self.command
        if share is None:
            return self.error(404, "not_found", "找不到這個分享（可能已經停止分享或過期）")
        owner = share["owner"] == user
        if rest in ("/summary", "/package", "/imported"):
            if not owner and user not in share["recipients"]:
                return self.error(404, "not_found", "找不到這個分享（可能已經停止分享或過期）")
            if rest == "/package" and m in ("HEAD", "PATCH") and owner:
                return self.upload(share, m)
            return self.share_content(share, rest[1:], user)
        if not owner:
            return self.error(404, "not_found", "找不到這個分享（可能已經停止分享或過期）")
        if rest == "" and m == "GET":
            return self.send(200, self.detail(share))
        if rest == "" and m == "PATCH":
            body = self.json()
            if "viewOnly" in body:
                share["viewOnly"] = bool(body["viewOnly"])
            return self.send(200, self.detail(share))
        if rest == "" and m == "DELETE":
            del shares[share["id"]]
            return self.send(204)
        if rest == "/versions" and m == "POST":
            body = self.json()
            package = body.get("package") or {}
            share["pending"] = {"bytes": int(package.get("bytes") or 0), "sha256": package.get("sha256", ""), "meeting": body.get("meeting"),
                                "contents": body.get("contents"), "viewOnly": body.get("viewOnly")}
            share["received"] = b""
            return self.send(200, {"id": share["id"], "status": "uploading", "version": share["version"] + 1})
        if rest == "/recipients" and m == "POST":
            time.sleep(options.recipients_delay)
            for email in self.json().get("emails", []):
                if email != user and email not in share["recipients"]:
                    share["recipients"].append(email.lower())
            return self.send(200, {"recipients": self.detail(share)["recipients"]})
        if rest.startswith("/recipients/") and m == "DELETE":
            email = urllib.parse.unquote(rest.split("/", 2)[2]).lower()
            share["recipients"] = [r for r in share["recipients"] if r != email]
            return self.send(204)
        if rest == "/link" and m == "POST":
            body = self.json()
            access = body.get("access")
            allowed = ["team", "password", "public"] if options.team else ["password", "public"]
            if access not in allowed:
                return self.error(403, "forbidden_link", "這個權限不能用")
            password = body.get("password")
            current = share["link"]
            if access == "password" and not password and not (current and current["access"] == "password"):
                return self.error(400, "bad_request", "要設密碼")
            if password is not None and not (4 <= len(password) <= 64):
                return self.error(400, "bad_request", "密碼要 4～64 個字")
            token = current["token"] if current else secrets.token_urlsafe(16)
            keep = current["password"] if current and current["access"] == "password" else None
            share["link"] = {"token": token, "access": access, "password": (password or keep) if access == "password" else None}
            return self.send(200, self.detail(share)["link"])
        if rest == "/link" and m == "DELETE":
            share["link"] = None
            return self.send(204)
        return self.error(404, "not_found", "沒有這個端點")

    def upload(self, share, method):
        pending = share["pending"]
        expected, sha = (pending["bytes"], pending["sha256"]) if pending else (share["bytes"], share["sha256"])
        if method == "HEAD":
            return self.send(200, b"", headers={"Upload-Offset": str(len(share["received"])), "Upload-Length": str(expected)})
        offset = int(self.headers.get("Upload-Offset") or -1)
        chunk = self.body()
        if offset != len(share["received"]):
            return self.send(409, b"", headers={"Upload-Offset": str(len(share["received"]))})
        share["received"] += chunk
        if len(share["received"]) >= expected:
            if hashlib.sha256(share["received"]).hexdigest() != sha:
                share["received"] = b""
                return self.error(400, "bad_request", "SHA-256 不對")
            share["package"], share["received"] = share["received"], b""
            if pending:
                share.update(version=share["version"] + 1, bytes=pending["bytes"], sha256=sha, meeting=pending["meeting"] or share["meeting"],
                             contents=pending["contents"] or share["contents"], pending=None)
                if pending.get("viewOnly") is not None:
                    share["viewOnly"] = bool(pending["viewOnly"])
            share["status"] = "ready"
        self.send(204, b"", headers={"Upload-Offset": str(len(share["received"]) if share["received"] else expected)})

    def web(self, path):
        """網頁版（只是讓「在網頁上看」打得開）"""
        share = None
        if path.startswith("/s/"):
            share = next((s for s in shares.values() if s.get("link") and s["link"]["token"] == path[3:]), None)
        else:
            share = shares.get(path.split("/")[2])
        if share is None:
            return self.send(404, "<p>找不到這個分享</p>", "text/html; charset=utf-8")
        title = html.escape((share["meeting"] or {}).get("title", ""))
        note = "（只能看）" if share["viewOnly"] else ""
        self.send(200, f"<!doctype html><meta charset=utf-8><title>{title}</title><h1>{title}</h1><p>假的雲端的網頁版{note}</p>", "text/html; charset=utf-8")


print(f"fake cloud on {BASE} quota={sorted(QUOTA)} team={options.team}")
ThreadingHTTPServer(("127.0.0.1", options.port), Handler).serve_forever()
