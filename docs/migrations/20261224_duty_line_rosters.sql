-- 值班 2027-01-01 新规范：轮转线名单表（按 组 + 日期类型 独立维护顺序）
-- 背景：白班/夜班节假日名单顺序与工作日及周末不同，节假日夜班另含仅节假日参与人员；
--       旧 nc_duty_member_groups 保留用于历史月份与旧分组归属，不覆盖。
-- 幂等：CREATE TABLE/INDEX IF NOT EXISTS，可重复执行。
-- 同步：与 Resources/Schema/duty_management/database.yaml 的 nc_duty_line_rosters 保持一致
--       （SchemaService 运行时也会按 YAML 幂等建表/补列）。
-- 执行：psql -w -v ON_ERROR_STOP=1 -f docs/migrations/20261224_duty_line_rosters.sql

CREATE TABLE IF NOT EXISTS nc_duty_line_rosters (
    id BIGSERIAL PRIMARY KEY,
    group_code VARCHAR(20) NOT NULL,
    date_type VARCHAR(20) NOT NULL,
    member_id BIGINT NOT NULL REFERENCES nc_duty_members(id) ON DELETE CASCADE,
    sort_order INTEGER NOT NULL DEFAULT 0,
    created_at TIMESTAMP WITHOUT TIME ZONE DEFAULT NOW()
);

CREATE UNIQUE INDEX IF NOT EXISTS uq_duty_line_rosters_member
    ON nc_duty_line_rosters (group_code, date_type, member_id);

CREATE INDEX IF NOT EXISTS idx_duty_line_rosters_line
    ON nc_duty_line_rosters (group_code, date_type, sort_order);
