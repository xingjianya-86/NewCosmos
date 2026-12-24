-- 值班名单批次与导入时间节点（2026-12-24）
-- 目的：区分名单批次（生效区间/修订版本/导入时间）与导入/校准/重生成操作时间节点；
--       旧 nc_duty_member_groups / nc_duty_line_rosters 保留为当前投影，不改历史班次。
-- 幂等：IF NOT EXISTS，可重复执行。
-- 执行：psql -w -v ON_ERROR_STOP=1 -f docs/migrations/20261224_duty_roster_batches.sql

CREATE TABLE IF NOT EXISTS nc_duty_roster_batches (
    id BIGSERIAL PRIMARY KEY,
    batch_no VARCHAR(40) NOT NULL,
    batch_name VARCHAR(100) NOT NULL,
    rule_version VARCHAR(20) NOT NULL DEFAULT 'NEW_2027',
    effective_from DATE NOT NULL,
    effective_to DATE,
    anchor_date DATE,
    revision_no INTEGER NOT NULL DEFAULT 1,
    supersedes_id BIGINT,
    status VARCHAR(20) NOT NULL DEFAULT 'CURRENT',
    imported_at TIMESTAMP WITHOUT TIME ZONE,
    imported_by VARCHAR(50),
    source_file_name VARCHAR(255),
    source_file_hash VARCHAR(64),
    remark VARCHAR(500),
    created_at TIMESTAMP WITHOUT TIME ZONE DEFAULT NOW()
);

CREATE UNIQUE INDEX IF NOT EXISTS uq_duty_roster_batches_no
    ON nc_duty_roster_batches (batch_no);
CREATE INDEX IF NOT EXISTS idx_duty_roster_batches_effective
    ON nc_duty_roster_batches (effective_from, status);

CREATE TABLE IF NOT EXISTS nc_duty_batch_line_rosters (
    id BIGSERIAL PRIMARY KEY,
    batch_id BIGINT NOT NULL REFERENCES nc_duty_roster_batches(id) ON DELETE CASCADE,
    group_code VARCHAR(20) NOT NULL,
    date_type VARCHAR(20) NOT NULL,
    member_id BIGINT REFERENCES nc_duty_members(id) ON DELETE SET NULL,
    member_name VARCHAR(50) NOT NULL,
    sort_order INTEGER NOT NULL DEFAULT 0
);

CREATE INDEX IF NOT EXISTS idx_duty_batch_line_rosters_batch
    ON nc_duty_batch_line_rosters (batch_id, group_code, date_type, sort_order);

CREATE TABLE IF NOT EXISTS nc_duty_batch_group_rosters (
    id BIGSERIAL PRIMARY KEY,
    batch_id BIGINT NOT NULL REFERENCES nc_duty_roster_batches(id) ON DELETE CASCADE,
    group_code VARCHAR(20) NOT NULL,
    member_id BIGINT REFERENCES nc_duty_members(id) ON DELETE SET NULL,
    member_name VARCHAR(50) NOT NULL,
    sort_order INTEGER NOT NULL DEFAULT 0
);

CREATE INDEX IF NOT EXISTS idx_duty_batch_group_rosters_batch
    ON nc_duty_batch_group_rosters (batch_id, group_code, sort_order);

CREATE TABLE IF NOT EXISTS nc_duty_import_logs (
    id BIGSERIAL PRIMARY KEY,
    batch_id BIGINT REFERENCES nc_duty_roster_batches(id) ON DELETE SET NULL,
    operation_type VARCHAR(30) NOT NULL,
    operated_at TIMESTAMP WITHOUT TIME ZONE NOT NULL DEFAULT NOW(),
    operated_by VARCHAR(50),
    file_name VARCHAR(255),
    effective_date DATE,
    anchor_date DATE,
    summary VARCHAR(1000),
    result VARCHAR(20) NOT NULL DEFAULT 'SUCCESS'
);

CREATE INDEX IF NOT EXISTS idx_duty_import_logs_time
    ON nc_duty_import_logs (operated_at);
CREATE INDEX IF NOT EXISTS idx_duty_import_logs_batch
    ON nc_duty_import_logs (batch_id);

ALTER TABLE nc_duty_schedules
    ADD COLUMN IF NOT EXISTS roster_batch_id BIGINT;

CREATE INDEX IF NOT EXISTS idx_duty_schedules_roster_batch
    ON nc_duty_schedules (roster_batch_id);
