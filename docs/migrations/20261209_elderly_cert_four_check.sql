-- 高龄年度认证：四项核对留痕 + 一人一份照片（2026-12-09）
-- 1) 导入行增加定位/核对结论列（定位只留档，不参与认证判定）
-- 2) 认证凭证改为一人一份：先软删同人旧图，再建 (task_id) 唯一索引
BEGIN;

ALTER TABLE nc_biz_elderly_cert_import_rows
    ADD COLUMN IF NOT EXISTS raw_location TEXT;

ALTER TABLE nc_biz_elderly_cert_import_rows
    ADD COLUMN IF NOT EXISTS check_status VARCHAR(16);

ALTER TABLE nc_biz_elderly_cert_import_rows
    ADD COLUMN IF NOT EXISTS check_note VARCHAR(1000);

COMMENT ON COLUMN nc_biz_elderly_cert_import_rows.raw_location IS '原始定位信息（只留档，不参与认证判定）';
COMMENT ON COLUMN nc_biz_elderly_cert_import_rows.check_status IS '三项核对结论（Pass/Warn/Fail）';
COMMENT ON COLUMN nc_biz_elderly_cert_import_rows.check_note IS '核对提示（姓名不一致/照片缺失等）';

-- 存量一人多图：保留最新一张，其余软删，避免唯一索引创建失败。
WITH ranked AS (
    SELECT id,
           ROW_NUMBER() OVER (
               PARTITION BY task_id
               ORDER BY created_at DESC NULLS LAST, id DESC
           ) AS rn
    FROM nc_biz_elderly_cert_evidence
    WHERE task_id IS NOT NULL AND deleted_at IS NULL
)
UPDATE nc_biz_elderly_cert_evidence e
SET deleted_at = NOW()
FROM ranked r
WHERE e.id = r.id AND r.rn > 1;

DROP INDEX IF EXISTS uq_elderly_cert_evidence_task_seq;

CREATE UNIQUE INDEX IF NOT EXISTS uq_elderly_cert_evidence_task
    ON nc_biz_elderly_cert_evidence (task_id)
    WHERE task_id IS NOT NULL AND deleted_at IS NULL;

COMMIT;
