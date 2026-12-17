using NewCosmos.Constants;
using NewCosmos.Models.Results;
using NewCosmos.Services.Core;
using NewCosmos.Services.Database;

namespace NewCosmos.Services.Domain.ElderlyBenefits;

/// <summary>
/// 高龄年度认证个人报告单：取单人任务 + 最新照片 + 定位留档，交渲染器出 PDF。
/// 数据范围由调用方（Web Server 的 QueryService / 桌面 ViewModel）先行校验。
/// </summary>
public sealed class ElderlyCertificationPersonReportService : BaseService
{
    private readonly IDatabaseService _db;

    protected override string ServiceName => "ElderlyCertificationPersonReportService";

    public ElderlyCertificationPersonReportService(IDatabaseService db, ILoggerService logger) : base(logger)
    {
        _db = db;
    }

    public async Task<Result<byte[]>> RenderPdfAsync(long taskId, CancellationToken ct = default)
    {
        var report = await GetAsync(taskId, ct);
        if (report.IsFailure) return Result.Failure<byte[]>(report.ErrorCode!, report.Message!);
        return ElderlyCertificationPersonReportRenderer.Render(report.Value!);
    }

    /// <summary>
    /// 批次内全部认证人员（批量生成个人报告单用；按村/姓名/身份证排序）。
    /// </summary>
    public async Task<Result<List<PersonReportTaskRef>>> GetCampaignTasksAsync(
        long campaignId, CancellationToken ct = default)
    {
        if (campaignId <= 0)
            return Result.Failure<List<PersonReportTaskRef>>(
                ErrorCodes.VALIDATION_FAILED, "认证批次ID无效");

        const string sql = @"
            SELECT t.id,
                   t.name,
                   t.id_card,
                   COALESCE(NULLIF(t.hukou_village, ''), v.village_name, '') AS village_name
            FROM nc_biz_elderly_cert_tasks t
            LEFT JOIN nc_regions_villages v ON v.id = t.hukou_village_id
            WHERE t.campaign_id = $1 AND t.deleted_at IS NULL
            ORDER BY village_name, t.name, t.id_card";

        var result = await _db.QueryAsync<PersonReportTaskRef>(sql, ct, campaignId);
        if (result.IsFailure)
            return Result.Failure<List<PersonReportTaskRef>>(result.ErrorCode!, result.Message!);

        return Result.Success(result.Value ?? new List<PersonReportTaskRef>());
    }

    public async Task<Result<ElderlyCertificationPersonReport>> GetAsync(
        long taskId,
        CancellationToken ct = default)
    {
        if (taskId <= 0)
            return Result.Failure<ElderlyCertificationPersonReport>(
                ErrorCodes.VALIDATION_FAILED, "认证任务ID无效");

        const string sql = @"
            SELECT t.id AS task_id,
                   t.campaign_id,
                   t.name,
                   t.id_card,
                   t.gender,
                   t.birth_date,
                   t.age_snapshot,
                   t.category,
                   t.issue_amount,
                   t.hukou_village,
                   t.hukou_address,
                   t.family_address,
                   t.phone,
                   t.agent_name,
                   t.agent_relation,
                   t.cert_status,
                   t.verify_method,
                   t.verified_at,
                   t.verified_by,
                   t.stop_decision,
                   t.result_note,
                   c.campaign_no,
                   c.year,
                   c.name AS display_name,
                   COALESCE(NULLIF(tw.town_name, ''),
                            CASE WHEN position('|' in COALESCE(t.hukou_address, '')) > 0
                                 THEN NULLIF(split_part(t.hukou_address, '|', 4), '') END) AS town_name,
                   COALESCE(v.village_name, NULLIF(t.hukou_village, ''),
                            CASE WHEN position('|' in COALESCE(t.hukou_address, '')) > 0
                                 THEN NULLIF(split_part(t.hukou_address, '|', 5), '') END) AS village_name
            FROM nc_biz_elderly_cert_tasks t
            JOIN nc_biz_elderly_cert_campaigns c ON c.id = t.campaign_id
            LEFT JOIN nc_regions_towns tw ON tw.id = t.hukou_town_id
            LEFT JOIN nc_regions_villages v ON v.id = t.hukou_village_id
            WHERE t.id = $1 AND t.deleted_at IS NULL
            LIMIT 1";

        var taskResult = await _db.QuerySingleAsync<PersonReportSourceRow>(sql, ct, taskId);
        if (taskResult.IsFailure)
            return Result.Failure<ElderlyCertificationPersonReport>(
                taskResult.ErrorCode!, taskResult.Message!);
        var row = taskResult.Value;
        if (row == null)
            return Result.Failure<ElderlyCertificationPersonReport>(
                ErrorCodes.NOT_FOUND, "认证任务不存在或已删除");

        const string photoSql = @"
            SELECT photo_data, image_format, original_name, created_at
            FROM nc_biz_elderly_cert_evidence
            WHERE task_id = $1 AND deleted_at IS NULL
            ORDER BY created_at DESC NULLS LAST, id DESC
            LIMIT 1";
        var photoResult = await _db.QuerySingleAsync<PersonReportPhotoRow>(photoSql, ct, taskId);
        if (photoResult.IsFailure)
            return Result.Failure<ElderlyCertificationPersonReport>(
                photoResult.ErrorCode!, photoResult.Message!);

        const string locationSql = @"
            SELECT raw_location
            FROM nc_biz_elderly_cert_import_rows
            WHERE task_id = $1 AND raw_location IS NOT NULL AND raw_location <> ''
            ORDER BY row_no DESC
            LIMIT 1";
        var locationResult = await _db.QuerySingleAsync<string>(locationSql, ct, taskId);

        var photo = photoResult.Value;
        var report = new ElderlyCertificationPersonReport
        {
            TaskId = row.TaskId,
            CampaignId = row.CampaignId,
            CampaignNo = row.CampaignNo ?? string.Empty,
            Year = row.Year,
            CampaignName = row.DisplayName ?? string.Empty,
            ReportNo = BuildReportNo(row),
            TownName = row.TownName ?? string.Empty,
            VillageName = row.VillageName ?? string.Empty,
            Name = row.Name ?? string.Empty,
            IdCard = row.IdCard ?? string.Empty,
            Gender = row.Gender ?? string.Empty,
            BirthDate = row.BirthDate,
            Age = row.AgeSnapshot,
            Category = row.Category ?? string.Empty,
            CategoryText = ElderlyBenefitConstants.GetCategoryName(row.Category),
            IssueAmount = row.IssueAmount,
            HukouAddress = row.HukouAddress ?? string.Empty,
            FamilyAddress = row.FamilyAddress ?? string.Empty,
            Phone = row.Phone ?? string.Empty,
            AgentName = row.AgentName ?? string.Empty,
            AgentRelation = row.AgentRelation ?? string.Empty,
            CertStatus = row.CertStatus ?? string.Empty,
            CertStatusText = ElderlyCertificationConstants.GetCertStatusName(row.CertStatus),
            VerifyMethod = row.VerifyMethod ?? string.Empty,
            VerifyMethodText = ElderlyCertificationConstants.GetVerifyMethodName(row.VerifyMethod),
            VerifiedAt = row.VerifiedAt,
            VerifiedBy = row.VerifiedBy ?? string.Empty,
            StopDecision = row.StopDecision ?? string.Empty,
            StopDecisionText = ElderlyCertificationConstants.GetStopDecisionName(row.StopDecision),
            ResultNote = row.ResultNote ?? string.Empty,
            Location = locationResult.IsSuccess ? locationResult.Value ?? string.Empty : string.Empty,
            PhotoData = photo?.PhotoData,
            PhotoFormat = photo?.ImageFormat ?? string.Empty,
            PhotoOriginalName = photo?.OriginalName ?? string.Empty,
            PhotoCapturedAt = photo?.CreatedAt,
            GeneratedAt = DateTime.Now
        };

        return Result.Success(report);
    }

    private static string BuildReportNo(PersonReportSourceRow row)
    {
        var village = string.IsNullOrWhiteSpace(row.VillageName) ? "未分组" : row.VillageName.Trim();
        return $"{row.CampaignNo}-{village}-{row.TaskId:D6}";
    }

    private sealed class PersonReportSourceRow
    {
        public long TaskId { get; set; }
        public long CampaignId { get; set; }
        public string? Name { get; set; }
        public string? IdCard { get; set; }
        public string? Gender { get; set; }
        public DateTime? BirthDate { get; set; }
        public int? AgeSnapshot { get; set; }
        public string? Category { get; set; }
        public decimal? IssueAmount { get; set; }
        public string? HukouVillage { get; set; }
        public string? HukouAddress { get; set; }
        public string? FamilyAddress { get; set; }
        public string? Phone { get; set; }
        public string? AgentName { get; set; }
        public string? AgentRelation { get; set; }
        public string? CertStatus { get; set; }
        public string? VerifyMethod { get; set; }
        public DateTime? VerifiedAt { get; set; }
        public string? VerifiedBy { get; set; }
        public string? StopDecision { get; set; }
        public string? ResultNote { get; set; }
        public string? CampaignNo { get; set; }
        public int Year { get; set; }
        public string? DisplayName { get; set; }
        public string? TownName { get; set; }
        public string? VillageName { get; set; }
    }

    private sealed class PersonReportPhotoRow
    {
        public byte[]? PhotoData { get; set; }
        public string? ImageFormat { get; set; }
        public string? OriginalName { get; set; }
        public DateTime? CreatedAt { get; set; }
    }
}

/// <summary>批次内认证人员（个人报告单批量生成用）</summary>
public sealed class PersonReportTaskRef
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? IdCard { get; set; }
    public string VillageName { get; set; } = string.Empty;
}
