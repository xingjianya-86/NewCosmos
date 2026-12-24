using NewCosmos.Constants;
using NewCosmos.Models.Entities;
using NewCosmos.Models.Results;

namespace NewCosmos.Services.System;

public partial class DutyService
{
    #region 名单批次与导入记录

    private const string BatchSelectColumns = @"
        id, batch_no, batch_name, rule_version, effective_from, effective_to, anchor_date,
        revision_no, supersedes_id, status, imported_at, imported_by, source_file_name,
        source_file_hash, remark, created_at";

    private async Task<Result<DutyRosterBatch?>> GetCurrentRosterBatchAsync(CancellationToken ct)
    {
        var sql = $@"
            SELECT {BatchSelectColumns}
            FROM nc_duty_roster_batches
            WHERE status = $1
            ORDER BY effective_from DESC, revision_no DESC, id DESC
            LIMIT 1";
        var result = await _dbService.QuerySingleAsync<DutyRosterBatch>(sql, ct, DutyConstants.BatchStatuses.CURRENT);
        if (!result.IsSuccess)
            return Result.Failure<DutyRosterBatch?>(result.ErrorCode!, result.Message!);
        return Result.Success<DutyRosterBatch?>(result.Value);
    }

    private async Task<Result<DutyRosterBatch?>> GetLegacyRosterBatchAsync(CancellationToken ct)
    {
        var sql = $@"
            SELECT {BatchSelectColumns}
            FROM nc_duty_roster_batches
            WHERE rule_version = $1
            ORDER BY effective_from DESC, revision_no DESC, id DESC
            LIMIT 1";
        var result = await _dbService.QuerySingleAsync<DutyRosterBatch>(sql, ct, DutyConstants.RuleVersions.LEGACY);
        if (!result.IsSuccess)
            return Result.Failure<DutyRosterBatch?>(result.ErrorCode!, result.Message!);
        return Result.Success<DutyRosterBatch?>(result.Value);
    }

    /// <summary>确定目标月份应记录的名单批次（生效日期 ≤ 目标月首日的最新非替代批次）</summary>
    private async Task<long?> ResolveRosterBatchIdForMonthAsync(DateTime monthStart, CancellationToken ct)
    {
        var sql = @"
            SELECT id
            FROM nc_duty_roster_batches
            WHERE effective_from <= $1::date AND status <> $2
            ORDER BY effective_from DESC, revision_no DESC, id DESC
            LIMIT 1";
        var result = await _dbService.QuerySingleAsync<long?>(sql, ct, monthStart.Date, DutyConstants.BatchStatuses.SUPERSEDED);
        return result.IsSuccess ? result.Value : null;
    }

    /// <summary>重算各生效日期的失效日期（下一生效日期的前一天）</summary>
    private async Task RefreshBatchEffectiveToAsync(CancellationToken ct)
    {
        var sql = @"
            WITH periods AS (
                SELECT DISTINCT effective_from FROM nc_duty_roster_batches
            ), calc AS (
                SELECT effective_from,
                       (LEAD(effective_from) OVER (ORDER BY effective_from) - INTERVAL '1 day')::date AS next_to
                FROM periods
            )
            UPDATE nc_duty_roster_batches b
            SET effective_to = calc.next_to
            FROM calc
            WHERE b.effective_from = calc.effective_from";
        var result = await _dbService.ExecuteNonQueryAsync(sql, ct);
        if (result.IsFailure) LogWarn($"刷新批次生效区间失败: {result.Message}");
    }

    private async Task<Result> InsertImportOperationAsync(
        long? batchId, string operationType, string operatedBy, string? fileName,
        DateTime? effectiveDate, DateTime? anchorDate, string summary, CancellationToken ct)
    {
        var sql = @"
            INSERT INTO nc_duty_import_logs
                (batch_id, operation_type, operated_at, operated_by, file_name, effective_date, anchor_date, summary, result)
            VALUES ($1, $2, NOW(), $3, $4, $5, $6, $7, 'SUCCESS')";
        return await _dbService.ExecuteNonQueryAsync(sql, ct,
            batchId, operationType, operatedBy, fileName, effectiveDate, anchorDate, summary);
    }

    public async Task<Result<List<DutyRosterBatchView>>> GetRosterBatchesAsync(CancellationToken ct = default)
    {
        var ensureResult = await EnsureTablesExistAsync(ct);
        if (ensureResult.IsFailure)
            return Result.Failure<List<DutyRosterBatchView>>(ensureResult.ErrorCode!, ensureResult.Message!);

        var sql = $@"
            SELECT b.id, b.batch_no, b.batch_name, b.rule_version, b.effective_from, b.effective_to,
                   b.anchor_date, b.revision_no, b.supersedes_id, b.status, b.imported_at, b.imported_by,
                   b.source_file_name, b.source_file_hash, b.remark, b.created_at,
                   CASE WHEN EXISTS (SELECT 1 FROM nc_duty_batch_line_rosters r WHERE r.batch_id = b.id)
                        THEN (SELECT COUNT(DISTINCT r.member_name) FROM nc_duty_batch_line_rosters r WHERE r.batch_id = b.id)
                        ELSE (SELECT COUNT(DISTINCT g.member_name) FROM nc_duty_batch_group_rosters g WHERE g.batch_id = b.id)
                   END AS member_count
            FROM nc_duty_roster_batches b
            ORDER BY b.effective_from DESC, b.revision_no DESC, b.id DESC";
        var result = await _dbService.QueryAsync<DutyRosterBatchView>(sql, ct);
        if (!result.IsSuccess)
            return Result.Failure<List<DutyRosterBatchView>>(result.ErrorCode!, result.Message!);
        return Result.Success(result.Value ?? new List<DutyRosterBatchView>());
    }

    public async Task<Result<List<DutyImportLogView>>> GetImportLogsAsync(long? batchId = null, CancellationToken ct = default)
    {
        var ensureResult = await EnsureTablesExistAsync(ct);
        if (ensureResult.IsFailure)
            return Result.Failure<List<DutyImportLogView>>(ensureResult.ErrorCode!, ensureResult.Message!);

        Result<List<DutyImportLogView>> result;
        if (batchId.HasValue)
        {
            result = await _dbService.QueryAsync<DutyImportLogView>(@"
                SELECT l.id, l.batch_id, COALESCE(b.batch_no, '') AS batch_no, COALESCE(b.batch_name, '') AS batch_name,
                       l.operation_type, l.operated_at, COALESCE(l.operated_by, '') AS operated_by,
                       COALESCE(l.file_name, '') AS file_name, l.effective_date, l.anchor_date,
                       COALESCE(l.summary, '') AS summary, l.result
                FROM nc_duty_import_logs l
                LEFT JOIN nc_duty_roster_batches b ON b.id = l.batch_id
                WHERE l.batch_id = $1
                ORDER BY l.operated_at DESC, l.id DESC
                LIMIT 200", ct, batchId.Value);
        }
        else
        {
            result = await _dbService.QueryAsync<DutyImportLogView>(@"
                SELECT l.id, l.batch_id, COALESCE(b.batch_no, '') AS batch_no, COALESCE(b.batch_name, '') AS batch_name,
                       l.operation_type, l.operated_at, COALESCE(l.operated_by, '') AS operated_by,
                       COALESCE(l.file_name, '') AS file_name, l.effective_date, l.anchor_date,
                       COALESCE(l.summary, '') AS summary, l.result
                FROM nc_duty_import_logs l
                LEFT JOIN nc_duty_roster_batches b ON b.id = l.batch_id
                ORDER BY l.operated_at DESC, l.id DESC
                LIMIT 200", ct);
        }
        if (!result.IsSuccess)
            return Result.Failure<List<DutyImportLogView>>(result.ErrorCode!, result.Message!);
        return Result.Success(result.Value ?? new List<DutyImportLogView>());
    }

    public async Task<Result<List<DutyMemberView>>> GetMembersByBatchAsync(long batchId, CancellationToken ct = default)
    {
        var ensureResult = await EnsureTablesExistAsync(ct);
        if (ensureResult.IsFailure)
            return Result.Failure<List<DutyMemberView>>(ensureResult.ErrorCode!, ensureResult.Message!);

        var batchResult = await _dbService.QuerySingleAsync<DutyRosterBatch>(
            $@"SELECT {BatchSelectColumns} FROM nc_duty_roster_batches WHERE id = $1", ct, batchId);
        if (!batchResult.IsSuccess)
            return Result.Failure<List<DutyMemberView>>(batchResult.ErrorCode!, batchResult.Message!);
        var batch = batchResult.Value;
        if (batch == null)
            return Result.Failure<List<DutyMemberView>>(ErrorCodes.DUTY_MEMBER_NOT_FOUND, "未找到名单批次");

        var members = new List<DutyMemberView>();
        if (batch.RuleVersion == DutyConstants.RuleVersions.LEGACY)
        {
            var rowsResult = await _dbService.QueryAsync<DutyBatchLegacyMemberRow>(@"
                SELECT g.member_id, g.member_name, g.group_code, g.sort_order AS group_sort_order,
                       COALESCE(m.phone, '') AS phone, m.join_date, m.exit_date,
                       COALESCE(m.is_active, FALSE) AS is_active, COALESCE(m.remark, '') AS remark
                FROM nc_duty_batch_group_rosters g
                LEFT JOIN nc_duty_members m ON m.id = g.member_id
                WHERE g.batch_id = $1
                ORDER BY g.group_code, g.sort_order, g.id", ct, batchId);
            if (!rowsResult.IsSuccess)
                return Result.Failure<List<DutyMemberView>>(rowsResult.ErrorCode!, rowsResult.Message!);
            var memberMap = new Dictionary<string, DutyMemberView>(StringComparer.Ordinal);
            foreach (var row in rowsResult.Value ?? new List<DutyBatchLegacyMemberRow>())
            {
                if (!memberMap.TryGetValue(row.MemberName, out var member))
                {
                    member = new DutyMemberView
                    {
                        Id = row.MemberId ?? 0,
                        Name = row.MemberName,
                        Phone = row.Phone ?? string.Empty,
                        IsActive = row.IsActive,
                        JoinDate = row.JoinDate,
                        ExitDate = row.ExitDate,
                        Remark = row.Remark ?? string.Empty,
                        BatchTag = batch.BatchNo
                    };
                    memberMap[row.MemberName] = member;
                    members.Add(member);
                }
                member.Groups.Add(new DutyGroupAssignment
                {
                    MemberId = row.MemberId ?? 0,
                    GroupCode = row.GroupCode,
                    SortOrder = row.GroupSortOrder
                });
            }
        }
        else
        {
            var rowsResult = await _dbService.QueryAsync<DutyBatchLineMemberRow>(@"
                SELECT r.member_id, r.member_name, r.group_code, r.date_type, r.sort_order,
                       COALESCE(m.phone, '') AS phone, m.join_date, m.exit_date,
                       COALESCE(m.is_active, FALSE) AS is_active, COALESCE(m.remark, '') AS remark
                FROM nc_duty_batch_line_rosters r
                LEFT JOIN nc_duty_members m ON m.id = r.member_id
                WHERE r.batch_id = $1
                ORDER BY r.group_code, r.date_type, r.sort_order, r.id", ct, batchId);
            if (!rowsResult.IsSuccess)
                return Result.Failure<List<DutyMemberView>>(rowsResult.ErrorCode!, rowsResult.Message!);
            var memberMap = new Dictionary<string, DutyMemberView>(StringComparer.Ordinal);
            foreach (var row in rowsResult.Value ?? new List<DutyBatchLineMemberRow>())
            {
                if (!memberMap.TryGetValue(row.MemberName, out var member))
                {
                    member = new DutyMemberView
                    {
                        Id = row.MemberId ?? 0,
                        Name = row.MemberName,
                        Phone = row.Phone ?? string.Empty,
                        IsActive = row.IsActive,
                        JoinDate = row.JoinDate,
                        ExitDate = row.ExitDate,
                        Remark = row.Remark ?? string.Empty,
                        BatchTag = batch.BatchNo
                    };
                    memberMap[row.MemberName] = member;
                    members.Add(member);
                }
                member.LineRosters.Add(new DutyLineRosterAssignment
                {
                    MemberId = row.MemberId ?? 0,
                    GroupCode = row.GroupCode,
                    DateType = row.DateType,
                    SortOrder = row.SortOrder
                });
            }
        }

        return Result.Success(members);
    }

    private sealed class DutyBatchLegacyMemberRow
    {
        public long? MemberId { get; set; }
        public string MemberName { get; set; } = string.Empty;
        public string GroupCode { get; set; } = string.Empty;
        public int GroupSortOrder { get; set; }
        public string Phone { get; set; } = string.Empty;
        public DateTime? JoinDate { get; set; }
        public DateTime? ExitDate { get; set; }
        public bool IsActive { get; set; }
        public string Remark { get; set; } = string.Empty;
    }

    private sealed class DutyBatchLineMemberRow
    {
        public long? MemberId { get; set; }
        public string MemberName { get; set; } = string.Empty;
        public string GroupCode { get; set; } = string.Empty;
        public string DateType { get; set; } = string.Empty;
        public int SortOrder { get; set; }
        public string Phone { get; set; } = string.Empty;
        public DateTime? JoinDate { get; set; }
        public DateTime? ExitDate { get; set; }
        public bool IsActive { get; set; }
        public string Remark { get; set; } = string.Empty;
    }

    #endregion
}
