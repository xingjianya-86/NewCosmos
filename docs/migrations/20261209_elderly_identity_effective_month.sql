-- 2026-12-09 高龄津贴：nc_biz_elderly_applications 增加 identity_effective_month（身份生效月）
-- 说明：与 Web 侧 src/NewCosmos.Server/Migrations/021_elderly_identity_effective_month.sql 同列同义，
--      两端共库，本脚本幂等（IF NOT EXISTS），可重复执行。
-- 语义：命中身份（低保/低保边缘/特困/低收入）自 identity_effective_month 起适用高补贴档（CAT1），
--      该月之前的补发月份按无身份（CAT2 普通档）计算——一份补发由此可切出「先普通后特殊」
--      的混合分段（例：身份 2027-01 生效时，2024-10~2026-12 按 25 元/月、2027-01 起按 100 元/月）。
--      为空 = 退化为旧行为（补发全区间按当前命中身份）。
-- 取值来源：命中 nc_biz_applications → 首次审批次月（first_approved_at + 1 月，待遇自审批次月起发放）；
--      命中导入库 → first_receive_month / include_month / admission_month（空则退级 enrollment_date），
--      这些列本身即首次发放月，不再 +1。
-- 人工可覆盖：登记表单「身份生效月」字段（特殊情况下可改）。

ALTER TABLE nc_biz_elderly_applications
    ADD COLUMN IF NOT EXISTS identity_effective_month VARCHAR(7);

COMMENT ON COLUMN nc_biz_elderly_applications.identity_effective_month
    IS '身份生效月（YYYY-MM）：命中身份自该月起适用高补贴档，之前的补发月份按普通档；空=补发全区间按命中身份';
