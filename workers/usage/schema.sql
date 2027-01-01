-- 拾音匿名使用統計的資料表（docs/design.md §30.10）。一台（install_id）一天（date）一列，重送就覆蓋。
-- 欄位攤平成一欄一個數字，直接用 SQL 加總。沒有 IP、沒有任何會議內容。
CREATE TABLE IF NOT EXISTS usage_daily (
  install_id TEXT NOT NULL,
  date TEXT NOT NULL,
  platform TEXT NOT NULL,          -- mac、windows
  app_version TEXT,
  os TEXT,
  chip TEXT,
  ui_language TEXT,
  meetings_recorded INTEGER NOT NULL DEFAULT 0,
  recorded_seconds INTEGER NOT NULL DEFAULT 0,
  meetings_imported INTEGER NOT NULL DEFAULT 0,
  imported_seconds INTEGER NOT NULL DEFAULT 0,
  transcribed_seconds INTEGER NOT NULL DEFAULT 0,
  transcribe_wall_seconds INTEGER NOT NULL DEFAULT 0,
  engine_breeze INTEGER NOT NULL DEFAULT 0,
  engine_qwen INTEGER NOT NULL DEFAULT 0,
  engine_builtin INTEGER NOT NULL DEFAULT 0,   -- Mac：macOS 內建辨識；Windows：快速辨識（SenseVoice）
  engine_whisper_ja INTEGER NOT NULL DEFAULT 0,
  engine_server INTEGER NOT NULL DEFAULT 0,    -- 4.2（R52.2）：企業伺服器轉錄；已經建好的資料庫跑 migrate-enterprise.sql
  lang_zh INTEGER NOT NULL DEFAULT 0,
  lang_en INTEGER NOT NULL DEFAULT 0,
  lang_ja INTEGER NOT NULL DEFAULT 0,
  lang_yue INTEGER NOT NULL DEFAULT 0,         -- 4.5（R63.7）：粵語、韓文；已經建好的資料庫跑 migrate-languages.sql
  lang_ko INTEGER NOT NULL DEFAULT 0,
  diarization_runs INTEGER NOT NULL DEFAULT 0,
  summarizer_claude_code INTEGER NOT NULL DEFAULT 0,
  summarizer_codex INTEGER NOT NULL DEFAULT 0,
  summarizer_api INTEGER NOT NULL DEFAULT 0,
  summarizer_local INTEGER NOT NULL DEFAULT 0,
  summarizer_enterprise INTEGER NOT NULL DEFAULT 0,   -- 4.2（R52.2）：整理工具是「公司」
  summarizer_antigravity INTEGER NOT NULL DEFAULT 0,  -- 5.4（R121.8）：整理工具是 Antigravity；已經建好的資料庫跑 migrate-antigravity.sql
  summarizer_grok INTEGER NOT NULL DEFAULT 0,  -- 2027-01-01（R185）：整理工具是 Grok；已經建好的資料庫跑 migrate-grok.sql
  questions_asked INTEGER NOT NULL DEFAULT 0,
  review_answered INTEGER NOT NULL DEFAULT 0,   -- 2026-10-23 加（R41.7）：待確認送出的題數；已經建好的資料庫跑 migrate-review.sql
  review_confirmed INTEGER NOT NULL DEFAULT 0,
  review_skipped INTEGER NOT NULL DEFAULT 0,
  errors_recording INTEGER NOT NULL DEFAULT 0,
  errors_transcribe INTEGER NOT NULL DEFAULT 0,
  errors_diarize INTEGER NOT NULL DEFAULT 0,
  errors_summarize INTEGER NOT NULL DEFAULT 0,
  -- 2026-10-25 加（R47、docs/design.md §34.5）：整理失敗的種類、整理工具、草稿；已經建好的資料庫跑 migrate-summarize-errors.sql
  summarize_err_not_installed INTEGER NOT NULL DEFAULT 0,
  summarize_err_not_logged_in INTEGER NOT NULL DEFAULT 0,
  summarize_err_missing_key INTEGER NOT NULL DEFAULT 0,
  summarize_err_not_configured INTEGER NOT NULL DEFAULT 0,
  summarize_err_key_rejected INTEGER NOT NULL DEFAULT 0,
  summarize_err_limited INTEGER NOT NULL DEFAULT 0,
  summarize_err_timeout INTEGER NOT NULL DEFAULT 0,
  summarize_err_unreachable INTEGER NOT NULL DEFAULT 0,
  summarize_err_bad_output INTEGER NOT NULL DEFAULT 0,
  summarize_err_other INTEGER NOT NULL DEFAULT 0,
  summarize_err_claude_code INTEGER NOT NULL DEFAULT 0,
  summarize_err_codex INTEGER NOT NULL DEFAULT 0,
  summarize_err_api INTEGER NOT NULL DEFAULT 0,
  summarize_err_local INTEGER NOT NULL DEFAULT 0,
  summarize_err_enterprise INTEGER NOT NULL DEFAULT 0,   -- 4.2（R52.2）
  summarize_err_antigravity INTEGER NOT NULL DEFAULT 0,  -- 5.4（R121.8）
  summarize_err_grok INTEGER NOT NULL DEFAULT 0,  -- 2027-01-01（R185）
  summarize_err_draft INTEGER NOT NULL DEFAULT 0,
  summarize_err_other_detail TEXT,                       -- 2026-11-15（R86）：「其他」的種類 {"http404": 2, …}
  diarization_nemotron INTEGER NOT NULL DEFAULT 0,       -- 2026-11-15（R87.4）：說話者辨識用了 Nemotron-3 的次數
  shares_shared INTEGER NOT NULL DEFAULT 0,              -- 2026-11-29（R125.10）：透過企業伺服器分享、匯入、停止、從連結匯入的次數；已經建好的資料庫跑 migrate-shares.sql
  shares_imported INTEGER NOT NULL DEFAULT 0,
  shares_stopped INTEGER NOT NULL DEFAULT 0,
  shares_link_imported INTEGER NOT NULL DEFAULT 0,
  update_prompted INTEGER NOT NULL DEFAULT 0,            -- 2026-12-03（R149）：app 內更新的詢問、稍後、開始下載、失敗、檢查失敗的次數；已經建好的資料庫跑 migrate-updates.sql
  update_later INTEGER NOT NULL DEFAULT 0,
  update_started INTEGER NOT NULL DEFAULT 0,
  update_failed INTEGER NOT NULL DEFAULT 0,
  update_check_failed INTEGER NOT NULL DEFAULT 0,
  update_failed_busy INTEGER NOT NULL DEFAULT 0,         -- 2026-12-09（R149.4）：更新失敗的原因，加起來等於 update_failed；已經建好的資料庫跑 migrate-update-failures.sql
  update_failed_permission INTEGER NOT NULL DEFAULT 0,
  update_failed_download INTEGER NOT NULL DEFAULT 0,
  update_failed_signature INTEGER NOT NULL DEFAULT 0,
  update_failed_other INTEGER NOT NULL DEFAULT 0,
  cloud_offer_shown INTEGER NOT NULL DEFAULT 0,          -- 2026-12-18（R168.2）：會議頁的「用拾音雲端整理」出現過（一天最多 1）、按了、確認、改用雲端、取消、失敗的次數；已經建好的資料庫跑 migrate-summarizer-state.sql
  cloud_offer_tapped INTEGER NOT NULL DEFAULT 0,
  cloud_offer_confirmed INTEGER NOT NULL DEFAULT 0,
  cloud_offer_switched INTEGER NOT NULL DEFAULT 0,
  cloud_offer_cancelled INTEGER NOT NULL DEFAULT 0,
  cloud_offer_failed INTEGER NOT NULL DEFAULT 0,
  cloud_speed_shown INTEGER NOT NULL DEFAULT 0,          -- 2026-12-29（R176.10，只有 Windows）：轉得慢時推薦用雲端轉錄，出現過（一天最多 1）、按了、確認、換過去、取消、失敗、按了「不用」的次數；已經建好的資料庫跑 migrate-cloud-speed.sql
  cloud_speed_tapped INTEGER NOT NULL DEFAULT 0,
  cloud_speed_confirmed INTEGER NOT NULL DEFAULT 0,
  cloud_speed_switched INTEGER NOT NULL DEFAULT 0,
  cloud_speed_cancelled INTEGER NOT NULL DEFAULT 0,
  cloud_speed_failed INTEGER NOT NULL DEFAULT 0,
  cloud_speed_dismissed INTEGER NOT NULL DEFAULT 0,
  accel_nvidia INTEGER NOT NULL DEFAULT 0,               -- 2026-12-29（R176.10，只有 Windows）：在這台電腦轉錄的秒數，照用了哪一種顯示卡分
  accel_amd INTEGER NOT NULL DEFAULT 0,
  accel_intel INTEGER NOT NULL DEFAULT 0,
  accel_none INTEGER NOT NULL DEFAULT 0,
  state_summarizer TEXT,                                 -- 2026-12-18（R168.1）：那一天最後的整理工具（notChosen、off、claudeCode…、cloud、enterprise）、沒準備好的原因、帳號（none、company、cloud）；舊版 app 是 null
  state_summarizer_problem TEXT,
  state_account TEXT,
  received_at TEXT NOT NULL,
  PRIMARY KEY (install_id, date)
);
CREATE INDEX IF NOT EXISTS usage_daily_date ON usage_daily (date);
CREATE INDEX IF NOT EXISTS usage_daily_platform_date ON usage_daily (platform, date);
