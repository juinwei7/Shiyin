-- 轉得慢時推薦用拾音雲端轉錄、在這台電腦轉錄時用了哪一種顯示卡（R176.10、docs/design-windows.md §11.95），只有 Windows 會送。
-- 已經部署過的資料庫先跑這個，再部署新的 worker.js：
--   npx wrangler@4 d1 execute shiyin-usage --remote --file migrate-cloud-speed.sql
ALTER TABLE usage_daily ADD COLUMN cloud_speed_shown INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_daily ADD COLUMN cloud_speed_tapped INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_daily ADD COLUMN cloud_speed_confirmed INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_daily ADD COLUMN cloud_speed_switched INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_daily ADD COLUMN cloud_speed_cancelled INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_daily ADD COLUMN cloud_speed_failed INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_daily ADD COLUMN cloud_speed_dismissed INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_daily ADD COLUMN accel_nvidia INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_daily ADD COLUMN accel_amd INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_daily ADD COLUMN accel_intel INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_daily ADD COLUMN accel_none INTEGER NOT NULL DEFAULT 0;
