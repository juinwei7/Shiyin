-- 整理工具 Grok（R185、design §154.5）。整理工具是 Grok 的次數、用它整理失敗的次數。
-- 已經部署過的資料庫先跑這個，再部署新的 worker.js：
--   npx wrangler@4 d1 execute shiyin-usage --remote --file migrate-grok.sql
ALTER TABLE usage_daily ADD COLUMN summarizer_grok INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_daily ADD COLUMN summarize_err_grok INTEGER NOT NULL DEFAULT 0;
