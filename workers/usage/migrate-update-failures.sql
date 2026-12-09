-- 更新失敗的原因（R149.4、docs/design.md §125.2）：錄音轉錄整理中被擋下、沒有權限替換、下載、簽章不符、其他，加起來等於 update_failed。
-- 已經部署過的資料庫先跑這個，再部署新的 worker.js：
--   npx wrangler@4 d1 execute shiyin-usage --remote --file migrate-update-failures.sql
ALTER TABLE usage_daily ADD COLUMN update_failed_busy INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_daily ADD COLUMN update_failed_permission INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_daily ADD COLUMN update_failed_download INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_daily ADD COLUMN update_failed_signature INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_daily ADD COLUMN update_failed_other INTEGER NOT NULL DEFAULT 0;
