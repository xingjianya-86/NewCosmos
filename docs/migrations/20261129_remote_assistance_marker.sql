-- 2026-11-29 异地协助：nc_biz_applications 增加 remote_marker（方案 A 准入标记）
-- 说明：与 Web 侧 NewCosmos.Server\Migrations\006_remote_assistance.sql 第 5 节同列同义，
--      两端共库，本脚本幂等（IF NOT EXISTS），可重复执行。
-- 语义：仅 application_type='RemoteAssistance' 使用；
--      HukouMovedOut = 原本地档案已停保（按户籍迁出处理），其余为空。

ALTER TABLE nc_biz_applications
    ADD COLUMN IF NOT EXISTS remote_marker VARCHAR(32);

COMMENT ON COLUMN nc_biz_applications.remote_marker
    IS '异地协助标记：HukouMovedOut=原本地档案已停保（按户籍迁出处理），其余为空';
