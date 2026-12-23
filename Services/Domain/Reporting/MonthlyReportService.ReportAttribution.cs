using NewCosmos.Constants;
using NewCosmos.Helpers;
using NewCosmos.Models.Results;
using NewCosmos.Services.Core;

namespace NewCosmos.Services.Domain.Reporting;

/// <summary>
/// 月报补报归属（report_date）：漏报补报只改月报归集周期，不改 death_date/stop_date/change_date。
/// 归属日期固定取所选月报周期最后一天（落在报表月份内），NULL 表示按原业务日期归属。
/// </summary>
public partial class MonthlyReportService
{
    public async Task<Result<MonthlyReportAttributionInfo>> GetReportAttributionAsync(long applicationId, CancellationToken ct = default)
    {
        var sql = @"SELECT a.id AS application_id, a.status, a.stop_date,
                           COALESCE(a.stop_reason, '') AS stop_reason, a.report_date,
                           (SELECT d.death_date FROM nc_biz_death_records d
                             WHERE d.application_id = a.id AND d.is_household_head = TRUE
                             ORDER BY d.id DESC LIMIT 1) AS death_date
                      FROM nc_biz_applications a
                     WHERE a.id = $1 AND a.deleted_at IS NULL";
        var result = await _db.QuerySingleAsync<AttributionInfoRow>(sql, ct, applicationId);
        if (result.IsFailure)
            return Result.Failure<MonthlyReportAttributionInfo>(result.ErrorCode!, result.Message ?? "加载月报归属信息失败");
        if (result.Value is null)
            return Result.Failure<MonthlyReportAttributionInfo>(ErrorCodes.APPLICATION_NOT_FOUND, "申请不存在");

        var r = result.Value;
        return Result.Success(new MonthlyReportAttributionInfo
        {
            ApplicationId = r.ApplicationId,
            Status = r.Status ?? string.Empty,
            StopDate = r.StopDate,
            StopReason = r.StopReason ?? string.Empty,
            ReportDate = r.ReportDate,
            DeathDate = r.DeathDate
        });
    }

    public async Task<Result<MonthlyReportAttributionInfo>> AdjustReportAttributionAsync(
        long applicationId, int? year, int? month, string operatorName, CancellationToken ct = default)
    {
        var targetResult = await _db.QuerySingleAsync<AttributionTargetRow>(
            @"SELECT id, applicant_name, applicant_id_card, status
                FROM nc_biz_applications
               WHERE id = $1 AND deleted_at IS NULL", ct, applicationId);
        if (targetResult.IsFailure)
            return Result.Failure<MonthlyReportAttributionInfo>(targetResult.ErrorCode!, targetResult.Message ?? "加载申请失败");
        var target = targetResult.Value;
        if (target is null)
            return Result.Failure<MonthlyReportAttributionInfo>(ErrorCodes.APPLICATION_NOT_FOUND, "申请不存在");
        if (!string.Equals(target.Status, ApplicationStatusCodes.STOPPED, StringComparison.OrdinalIgnoreCase))
            return Result.Failure<MonthlyReportAttributionInfo>(ErrorCodes.VALIDATION_FAILED, "仅已停保档案可设置月报补报归属");

        var clear = year is null or <= 0 || month is null or <= 0;
        DateTime? reportDate = null;
        if (!clear)
        {
            if (month is < 1 or > 12)
                return Result.Failure<MonthlyReportAttributionInfo>(ErrorCodes.VALIDATION_FAILED, "归属月份无效");
            var cycleResult = await GetCycleRangeAsync(year.GetValueOrDefault(), month.GetValueOrDefault(), ct);
            if (cycleResult.IsFailure)
                return Result.Failure<MonthlyReportAttributionInfo>(cycleResult.ErrorCode!, cycleResult.Message!);
            reportDate = cycleResult.Value.End.AddDays(-1).Date;
        }

        var updateResult = await _db.ExecuteNonQueryAsync(
            "UPDATE nc_biz_applications SET report_date = $2 WHERE id = $1 AND deleted_at IS NULL",
            ct, applicationId, (object?)reportDate ?? DBNull.Value);
        if (updateResult.IsFailure)
            return Result.Failure<MonthlyReportAttributionInfo>(updateResult.ErrorCode!, updateResult.Message ?? "保存月报归属失败");

        Logger.LogBusiness(clear ? "清除月报补报归属" : "设置月报补报归属",
            ("ApplicationId", applicationId.ToString()),
            ("ApplicantName", DataMasker.MaskName(target.ApplicantName ?? string.Empty)),
            ("ApplicantIdCard", DataMasker.MaskIdCard(target.ApplicantIdCard ?? string.Empty)),
            ("ReportDate", reportDate?.ToString("yyyy-MM-dd") ?? "NULL"),
            ("Operator", operatorName ?? string.Empty));

        var infoResult = await GetReportAttributionAsync(applicationId, ct);
        if (infoResult.IsFailure)
            return infoResult;
        return Result.Success(infoResult.Value!);
    }

    public async Task<Result<List<MonthlyLateReportRow>>> GetLateReportRowsAsync(
        int year, int month, string town, CancellationToken ct = default)
    {
        var cycle = await GetCycleRangeAsync(year, month, ct);
        if (cycle.IsFailure) return Result.Failure<List<MonthlyLateReportRow>>(cycle.ErrorCode!, cycle.Message!);
        var c = cycle.Value;

        var sql = $@"SELECT a.id AS application_id, a.applicant_name, a.applicant_id_card,
                            COALESCE(a.classification_result, '') AS classification_result,
                            COALESCE(a.stop_reason, '') AS stop_reason,
                            a.stop_date, a.report_date,
                            (SELECT d.death_date FROM nc_biz_death_records d
                              WHERE d.application_id = a.id AND d.is_household_head = TRUE
                              ORDER BY d.id DESC LIMIT 1) AS death_date
                       FROM nc_biz_applications a
                       {ReportTownJoinSql}
                      WHERE a.deleted_at IS NULL
                        AND a.status = $4
                        AND a.report_date IS NOT NULL
                        AND COALESCE(a.report_date, a.stop_date) >= $1
                        AND COALESCE(a.report_date, a.stop_date) < $2
                        AND ($3 = '' OR {ReportTownNameSql} = $3)
                      ORDER BY a.report_date, a.id";
        var result = await _db.QueryAsync<LateReportRow>(sql, ct, c.Start, c.End, town ?? string.Empty, ApplicationStatusCodes.STOPPED);
        return result.IsFailure
            ? Result.Failure<List<MonthlyLateReportRow>>(result.ErrorCode!, result.Message ?? "加载月报补报名单失败")
            : Result.Success((result.Value ?? new List<LateReportRow>()).Select(r => new MonthlyLateReportRow
            {
                ApplicationId = r.ApplicationId,
                ApplicantName = r.ApplicantName ?? string.Empty,
                ApplicantIdCard = r.ApplicantIdCard ?? string.Empty,
                ClassificationResult = r.ClassificationResult ?? string.Empty,
                Category = ClassificationConstants.ConvertToMajorCategoryName(r.ClassificationResult ?? string.Empty),
                StopReason = r.StopReason ?? string.Empty,
                StopDate = r.StopDate,
                DeathDate = r.DeathDate,
                ReportDate = r.ReportDate
            }).ToList());
    }

    private sealed class AttributionInfoRow
    {
        public long ApplicationId { get; set; }
        public string? Status { get; set; }
        public DateTime? StopDate { get; set; }
        public string? StopReason { get; set; }
        public DateTime? ReportDate { get; set; }
        public DateTime? DeathDate { get; set; }
    }

    private sealed class AttributionTargetRow
    {
        public long Id { get; set; }
        public string? ApplicantName { get; set; }
        public string? ApplicantIdCard { get; set; }
        public string? Status { get; set; }
    }

    private sealed class LateReportRow
    {
        public long ApplicationId { get; set; }
        public string? ApplicantName { get; set; }
        public string? ApplicantIdCard { get; set; }
        public string? ClassificationResult { get; set; }
        public string? StopReason { get; set; }
        public DateTime? StopDate { get; set; }
        public DateTime? ReportDate { get; set; }
        public DateTime? DeathDate { get; set; }
    }
}
