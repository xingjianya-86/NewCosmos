-- 20261212_asset_check_residence_address.sql
-- 经济核对申请增加「居住地址」（授权承诺书模板1 {居住地址}）。
-- 口径（2026-12-12 用户确认）：不做读取兼容；存量数据一律以家庭住址回填，列置 NOT NULL DEFAULT ''。
--
-- 执行：psql -h <host> -U <user> -d <dbname> -f docs\migrations\20261212_asset_check_residence_address.sql
-- 登记：powershell -File deploy\check_migrations.ps1 -Mark 20261212_asset_check_residence_address.sql
-- 回滚：ALTER TABLE nc_biz_asset_checks DROP COLUMN IF EXISTS residence_address;

ALTER TABLE nc_biz_asset_checks
    ADD COLUMN IF NOT EXISTS residence_address VARCHAR(500);

-- 存量更正：旧记录没有独立居住地址，统一复制家庭住址（family_address 可能为空，用 ''）
UPDATE nc_biz_asset_checks
   SET residence_address = COALESCE(family_address, '')
 WHERE residence_address IS NULL;

ALTER TABLE nc_biz_asset_checks ALTER COLUMN residence_address SET DEFAULT '';
ALTER TABLE nc_biz_asset_checks ALTER COLUMN residence_address SET NOT NULL;

COMMENT ON COLUMN nc_biz_asset_checks.residence_address IS '居住地址（经济核对申请；授权承诺书 {居住地址}；存量=家庭住址）';

-- 复核（应为 0 / 0）
-- SELECT count(*) AS null_rows FROM nc_biz_asset_checks WHERE residence_address IS NULL;
-- SELECT count(*) AS empty_rows FROM nc_biz_asset_checks WHERE residence_address = '';
