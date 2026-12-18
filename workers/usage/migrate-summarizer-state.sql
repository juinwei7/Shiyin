-- 整理工具和帳號的設定、「用拾音雲端整理」走到哪一步（R168、docs/design.md §139）。
-- 已經部署過的資料庫先跑這個，再部署新的 worker.js：
--   npx wrangler@4 d1 execute shiyin-usage --remote --file migrate-summarizer-state.sql
ALTER TABLE usage_daily ADD COLUMN cloud_offer_shown INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_daily ADD COLUMN cloud_offer_tapped INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_daily ADD COLUMN cloud_offer_confirmed INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_daily ADD COLUMN cloud_offer_switched INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_daily ADD COLUMN cloud_offer_cancelled INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_daily ADD COLUMN cloud_offer_failed INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_daily ADD COLUMN state_summarizer TEXT;
ALTER TABLE usage_daily ADD COLUMN state_summarizer_problem TEXT;
ALTER TABLE usage_daily ADD COLUMN state_account TEXT;
