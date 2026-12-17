-- 20261215_alimony_family_size.sql
-- 计赡养费人口（独立于申请表家庭人口，作为年赡养费乘数；为空回退 family_size）。
-- 共享库 nc_biz_applications 增加可空列，历史数据不回填（为空时按申请表家庭人口回退，与原口径一致）。
-- Web 端镜像迁移：NewCosmosWeb/src/NewCosmos.Server/Migrations/024_alimony_family_size.sql
--
-- 执行：psql -h <host> -U <user> -d <dbname> -f docs\migrations\20261215_alimony_family_size.sql
-- 登记：powershell -File deploy\check_migrations.ps1 -Mark 20261215_alimony_family_size.sql
-- 回滚：ALTER TABLE nc_biz_applications DROP COLUMN IF EXISTS alimony_family_size;

ALTER TABLE nc_biz_applications
    ADD COLUMN IF NOT EXISTS alimony_family_size INTEGER;

COMMENT ON COLUMN nc_biz_applications.alimony_family_size
    IS '计赡养费人口（赡养费乘数；为空回退 family_size）';
