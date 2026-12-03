-- app 內更新（R149、docs/design.md §125.2）：跳出詢問、按「稍後」、開始下載、更新失敗、檢查更新失敗的次數。
-- 已經部署過的資料庫先跑這個，再部署新的 worker.js：
--   npx wrangler@4 d1 execute shiyin-usage --remote --file migrate-updates.sql
ALTER TABLE usage_daily ADD COLUMN update_prompted INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_daily ADD COLUMN update_later INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_daily ADD COLUMN update_started INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_daily ADD COLUMN update_failed INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_daily ADD COLUMN update_check_failed INTEGER NOT NULL DEFAULT 0;
