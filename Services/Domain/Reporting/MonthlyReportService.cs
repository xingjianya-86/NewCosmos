using System.Text;
using System.Text.Json;
using NewCosmos.Constants;
using NewCosmos.Helpers;
using NewCosmos.Models.Entities;
using NewCosmos.Models.Results;
using NewCosmos.Services.Core;
using NewCosmos.Services.Database;
using NewCosmos.Services.Domain.SocialAssistance;
using NewCosmos.Services.Domain.TempRelief;
using NewCosmos.Services.System;

namespace NewCosmos.Services.Domain.Reporting;

/// <summary>
/// 月报表服务实现（统计基准：nc_biz_applications 状态流转；周期 B 线口径统一走 BusinessTimelineService，
/// 起点 = 上月(结算日+1)日、终点 = 本月结算日，遇法定节假日提前，见 GetCycleRangeAsync）
/// </summary>
public partial class MonthlyReportService : BaseService, IMonthlyReportService
{
    protected override string ServiceName => "MonthlyReportService";
    private readonly IDatabaseService _db;
    private readonly IStandardConfigService _standardConfigService;
    private readonly Services.Utilities.IBusinessTimelineService _timelineService;
    private readonly Services.Domain.UserManagement.IUserService _userService;

    /// <summary>
    /// 月报归属乡镇（户籍地优先，户籍乡镇缺失回退居住地 a.town）——须配合 alias 为 a 的应用表与 ht 连接。
    /// 救助按户籍地乡镇办理（如陈凤林：户籍柳树镇、居住海林镇，月报须归柳树镇）；存量 hukou_town_id 为空的
    /// 老档案由 COALESCE 回退 a.town，不丢人。下方所有月报乡镇过滤/下拉统一走本口径。
    /// </summary>
    private const string ReportTownJoinSql = "LEFT JOIN nc_regions_towns ht ON ht.id = a.hukou_town_id";
    private const string ReportTownNameSql = "COALESCE(NULLIF(ht.town_name, ''), a.town)";
    /// <summary>月报归属村/社区（户籍村优先，缺失回退居住 community）——须配合 alias 为 a 的应用表与 hv 连接。</summary>
    private const string ReportVillageJoinSql = "LEFT JOIN nc_regions_villages hv ON hv.id = a.hukou_village_id";
    private const string ReportCommunitySql = "COALESCE(NULLIF(hv.village_name, ''), a.community)";

    public MonthlyReportService(IDatabaseService db, ILoggerService logger, IStandardConfigService standardConfigService,
        Services.Utilities.IBusinessTimelineService timelineService,
        Services.Domain.UserManagement.IUserService userService) : base(logger)
    {
        _db = db;
        _standardConfigService = standardConfigService;
        _timelineService = timelineService;
        _userService = userService;
    }

    // ─────────────────────────── 周期与展示辅助 ───────────────────────────

    /// <summary>
    /// B 线统计周期：起点 = 上月(结算日+1)日，终点 = 本月结算日 + 1 天（半开区间，结算日遇法定节假日提前）。
    /// 与文书侧 BusinessTimelineService 同源（唯一事实来源），保证月报统计与档案公示/卷号落在同一批次。
    /// </summary>
    public async Task<Result<MonthlyCycleRange>> GetCycleRangeAsync(int year, int month, CancellationToken ct = default)
    {
        // 入参校验：非法年月直接显式失败，避免 new DateTime(year, 0, 16) 抛异常冒泡到 fire-and-forget
        if (year is < 1 or > 9999 || month is < 1 or > 12)
            return Result.Failure<MonthlyCycleRange>(ErrorCodes.VALIDATION_FAILED, $"无效的统计周期: {year}年{month}月");

        // 周期口径统一走 B 线时间轴（含结算日节假日惩罚），禁止调用点内联日期运算
        var tl = await _timelineService.CalculateTimelineAsync(year, month, Models.Enums.TimelineType.BusinessProcess);
        var start = tl.CycleStartDate.Date;
        var end = tl.CycleEndDate.Date.AddDays(1); // 半开区间：结算日当天仍属本周期
        LogInfo($"统计周期: {start:yyyy-MM-dd} ~ {end.AddDays(-1):yyyy-MM-dd}");
        return Result.Success(new MonthlyCycleRange { Start = start, End = end });
    }

    public async Task<Result<List<string>>> GetTownOptionsAsync(CancellationToken ct = default)
    {
        // 乡镇下拉与月报归属口径同源：户籍地乡镇优先、缺失回退居住地（否则只在户籍侧出现的乡镇选不到）
        var sql = $@"SELECT b.town FROM (
                        SELECT DISTINCT {ReportTownNameSql} AS town
                        FROM nc_biz_applications a
                        {ReportTownJoinSql}
                        WHERE a.deleted_at IS NULL
                          AND {ReportTownNameSql} IS NOT NULL AND {ReportTownNameSql} <> ''
                        UNION
                        SELECT DISTINCT town FROM nc_biz_monthly_reports WHERE town IS NOT NULL AND town <> ''
                    ) b ORDER BY b.town";
        var result = await _db.QueryAsync<string>(sql, ct);
        if (result.IsFailure)
            return Result.Failure<List<string>>(result.ErrorCode!, result.Message!);
        return Result.Success(result.Value ?? new List<string>());
    }

    // ─────────────────── 报表生成/读取 ───────────────────

    public async Task<Result<MonthlyReport>> GenerateAsync(int year, int month, string town, CancellationToken ct = default)
    {
        LogInfo($"生成月报表: {year}年{month}月 乡镇={town ?? "全部"}");

        // 同事务包住「先删后算再插」：统计失败时旧记录随之回滚，不再出现"已删未插"的数据丢失窗口
        await using var tx = await _db.BeginTransactionScopeAsync(ct);

        // 支持重新生成覆盖：先删同 (year, month) 记录（uk_monthly_reports_year_month 唯一）
        var delResult = await _db.ExecuteNonQueryAsync(
            "DELETE FROM nc_biz_monthly_reports WHERE year = $1 AND month = $2", ct, year, month);
        if (delResult.IsFailure)
            return Result.Failure<MonthlyReport>(delResult.ErrorCode!, delResult.Message!);

        var statsResult = await GetStatisticsAsync(year, month, ct);
        if (statsResult.IsFailure)
            return Result.Failure<MonthlyReport>(statsResult.ErrorCode!, statsResult.Message!);
        var stats = statsResult.Value;

        var sql = @"INSERT INTO nc_biz_monthly_reports 
            (year, month, town, report_type, status, total_archives, new_archives, stopped_archives,
             total_amount, new_amount, rural_subsistence_count, urban_subsistence_count,
             rural_low_income_count, urban_low_income_count, rural_destitute_count, urban_destitute_count,
             rigid_expenditure_count, generated_at, created_at)
            VALUES ($1, $2, $3, 'Monthly', 'Generated', $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, NOW(), NOW())
            RETURNING id";

        // 泛型版取 RETURNING id（AGENTS §8：旧版无泛型 API 无行时返回 Success(0)，勿用于 RETURNING id）
        var insertResult = await _db.ExecuteScalarAsync<long?>(sql, ct,
            year, month, string.IsNullOrEmpty(town) ? "全部" : town,
            stats.TotalArchives, stats.NewArchives, stats.StoppedArchives, stats.TotalAmount, 0,
            stats.ClassificationCounts.GetValueOrDefault(ClassificationConstants.RuralSubsistence, 0),
            stats.ClassificationCounts.GetValueOrDefault(ClassificationConstants.UrbanSubsistence, 0),
            stats.ClassificationCounts.GetValueOrDefault(ClassificationConstants.RuralLowIncome, 0),
            stats.ClassificationCounts.GetValueOrDefault(ClassificationConstants.UrbanLowIncome, 0),
            stats.ClassificationCounts.GetValueOrDefault(ClassificationConstants.RuralDestituteScattered, 0) + stats.ClassificationCounts.GetValueOrDefault(ClassificationConstants.RuralDestituteCentralized, 0),
            stats.ClassificationCounts.GetValueOrDefault(ClassificationConstants.UrbanDestituteScattered, 0) + stats.ClassificationCounts.GetValueOrDefault(ClassificationConstants.UrbanDestituteCentralized, 0),
            stats.ClassificationCounts.GetValueOrDefault(ClassificationConstants.RuralRigidExpenditure, 0) + stats.ClassificationCounts.GetValueOrDefault(ClassificationConstants.UrbanRigidExpenditure, 0));

        if (insertResult.IsFailure)
            return Result.Failure<MonthlyReport>(insertResult.ErrorCode!, insertResult.Message!);

        if (insertResult.Value is null or <= 0)
            return Result.Failure<MonthlyReport>(ErrorCodes.OPERATION_FAILED, "生成月报表失败：未返回新记录ID");

        await tx.CommitAsync(ct);

        var report = new MonthlyReport
        {
            Id = insertResult.Value.Value,
            Year = year,
            Month = month,
            Town = string.IsNullOrEmpty(town) ? "全部" : town,
            TotalArchives = stats.TotalArchives,
            NewArchives = stats.NewArchives,
            StoppedArchives = stats.StoppedArchives,
            TotalAmount = stats.TotalAmount
        };

        Logger.LogBusiness("生成月报表", ("ReportId", report.Id), ("Year", year), ("Month", month));
        return Result.Success(report);
    }

    public async Task<Result<MonthlyReport>> GetAsync(int year, int month, CancellationToken ct = default)
    {
        var sql = "SELECT " + WideTableColumns.MonthlyReportsColumns + " FROM nc_biz_monthly_reports WHERE year = $1 AND month = $2 ORDER BY id DESC LIMIT 1";
        return await _db.QuerySingleAsync<MonthlyReport>(sql, ct, year, month);
    }

    public async Task<Result<List<MonthlyReport>>> GetListAsync(int? year = null, CancellationToken ct = default)
    {
        string sql;
        object[] parameters;
        if (year.HasValue)
        {
            sql = "SELECT " + WideTableColumns.MonthlyReportsColumns + " FROM nc_biz_monthly_reports WHERE year = $1 ORDER BY month DESC LIMIT 1000";
            parameters = new object[] { year.Value };
        }
        else
        {
            sql = "SELECT " + WideTableColumns.MonthlyReportsColumns + " FROM nc_biz_monthly_reports ORDER BY year DESC, month DESC LIMIT 1000";
            parameters = Array.Empty<object>();
        }
        return await _db.QueryAsync<MonthlyReport>(sql, ct, parameters);
    }

    public async Task<Result<bool>> DeleteAsync(int year, int month, CancellationToken ct = default)
    {
        var result = await _db.ExecuteNonQueryAsync(
            "DELETE FROM nc_biz_monthly_reports WHERE year = $1 AND month = $2", ct, year, month);
        if (result.IsFailure)
            return Result.Failure<bool>(result.ErrorCode!, result.Message!);
        Logger.LogBusiness("删除月报历史", ("Year", year), ("Month", month));
        return Result.Success(result.Value > 0);
    }

    public async Task<Result<List<MonthlyReportSummary>>> GetReportHistoryAsync(int? year = null, CancellationToken ct = default)
    {
        string sql;
        object[] parameters;
        if (year.HasValue)
        {
            sql = "SELECT " + WideTableColumns.MonthlyReportsColumns + " FROM nc_biz_monthly_reports WHERE year = $1 ORDER BY month DESC LIMIT 1000";
            parameters = new object[] { year.Value };
        }
        else
        {
            sql = "SELECT " + WideTableColumns.MonthlyReportsColumns + " FROM nc_biz_monthly_reports ORDER BY year DESC, month DESC LIMIT 1000";
            parameters = Array.Empty<object>();
        }
        return await _db.QueryAsync<MonthlyReportSummary>(sql, ct, parameters);
    }

    public async Task<Result<List<MonthlyReportSummary>>> GetReportHistoryAsync(int? year, int? month, string town, string status, CancellationToken ct = default)
    {
        var conditions = new SqlConditionBuilder()
            .AddIf(year.HasValue, "year = {0}", (object?)year)
            .AddIf(month.HasValue, "month = {0}", (object?)month)
            .AddIf(!string.IsNullOrEmpty(town), "town = {0}", town)
            .AddIf(!string.IsNullOrEmpty(status), "status = {0}", status);

        var sql = $"SELECT {WideTableColumns.MonthlyReportsColumns} FROM nc_biz_monthly_reports{conditions.ToWhereClause()} ORDER BY year DESC, month DESC LIMIT 1000";
        return await _db.QueryAsync<MonthlyReportSummary>(sql, ct, conditions.GetParameters());
    }

    public async Task<Result<PagedResult<MonthlyReportSummary>>> GetReportHistoryAsync(int? year, int? month, int pageIndex, int pageSize, CancellationToken ct = default)
    {
        var conditions = new SqlConditionBuilder()
            .AddIf(year.HasValue, "year = {0}", (object?)year)
            .AddIf(month.HasValue, "month = {0}", (object?)month);

        var where = conditions.ToWhereClause();
        var countSql = $"SELECT COUNT(*) FROM nc_biz_monthly_reports{where}";
        var querySql = $"SELECT {WideTableColumns.MonthlyReportsColumns} FROM nc_biz_monthly_reports{where}";

        var countResult = await _db.ExecuteScalarAsync<long>(countSql, ct, conditions.GetParameters());
        if (countResult.IsFailure)
            return Result.Failure<PagedResult<MonthlyReportSummary>>(countResult.ErrorCode!, countResult.Message!);

        var offset = (pageIndex - 1) * pageSize;
        querySql += $" ORDER BY year DESC, month DESC LIMIT ${conditions.ParamCount + 1} OFFSET ${conditions.ParamCount + 2}";
        var pageParams = new List<object?>(conditions.GetParameters()) { pageSize, offset };

        var listResult = await _db.QueryAsync<MonthlyReportSummary>(querySql, ct, pageParams.ToArray());
        if (listResult.IsFailure)
            return Result.Failure<PagedResult<MonthlyReportSummary>>(listResult.ErrorCode!, listResult.Message!);

        return Result.Success(PagedResult<MonthlyReportSummary>.FromList(listResult.Value, pageIndex, pageSize, Convert.ToInt32(countResult.Value)));
    }

    public async Task<Result<PagedResult<MonthlyReportSummary>>> GetSummaryListAsync(int pageIndex, int pageSize, int? year = null, CancellationToken ct = default)
        => await GetReportHistoryAsync(year, null, pageIndex, pageSize, ct);

    // ─────────────────── 统计（基于 nc_biz_applications） ───────────────────

    public async Task<Result<MonthlyStatistics>> GetStatisticsAsync(int year, int month, CancellationToken ct = default)
    {
        LogInfo($"获取统计数据: {year}年{month}月");

        var cycleResult = await GetCycleRangeAsync(year, month, ct);
        if (cycleResult.IsFailure)
            return Result.Failure<MonthlyStatistics>(cycleResult.ErrorCode!, cycleResult.Message!);
        var start = cycleResult.Value.Start;
        var end = cycleResult.Value.End;

        // 口径（2026-08 与用户确认，基准=nc_biz_applications 状态流转）：
        // - 新增 = status=ApplicationStatusCodes.APPROVED 且 非停旧建新接续档案（NewArchiveFilter：排除
        //   original_application_id 非空的接续档案，但放行户内单人保 SingleRescue——旧户档案继续有效，
        //   新档案属真正新增）且 first_approved_at∈周期
        //   （用不可变的首次审批时间，避免编辑/变更把老档案重算成"新增"）
        // - 停保 = status=ApplicationStatusCodes.STOPPED 且 COALESCE(report_date, stop_date)∈周期
        //   （report_date=漏报补报归属日，空按 stop_date；不改真实业务日期）
        // - 在保 = status<>ApplicationStatusCodes.STOPPED 且 (stop_date IS NULL OR stop_date>=月末)
        var aggregateSql = $@"SELECT
                COUNT(*) FILTER (WHERE status = $4 AND (stop_date IS NULL OR stop_date >= $3::date)) AS total_archives,
                COUNT(*) FILTER (WHERE status = $4 AND {NewArchiveFilter.IsNewArchiveExpr("nc_biz_applications")} AND first_approved_at >= $1::timestamp AND first_approved_at < $2::timestamp) AS new_archives,
                COUNT(*) FILTER (WHERE status = $5 AND COALESCE(report_date, stop_date) >= $1::date AND COALESCE(report_date, stop_date) < $2::date
                    {StoppedArchiveFilter.NotRebuildContinuationForExitSql("nc_biz_applications")}
                    {StoppedArchiveFilter.NotGraceContinuationSql("nc_biz_applications")}
                    -- 真·首拒（从未享受）不是停保（app110 实测错例）
                    {StoppedArchiveFilter.NotFirstRefusalSql("nc_biz_applications")}) AS stopped_archives,
                COALESCE(SUM(total_guarantee_amount) FILTER (WHERE status = $4 AND (stop_date IS NULL OR stop_date >= $3::date)), 0) AS total_amount
            FROM nc_biz_applications
            WHERE deleted_at IS NULL;
";

        // 查询失败必须作为 Failure 向上传播，绝不允许"吞异常返回空集合"：
        // 全 0 的"成功"会被 GenerateAsync 写成一份全 0 的正式月报，且环境问题会被静默掩盖。
        var aggregateResult = await _db.QuerySingleAsync<MonthlyAggregate>(aggregateSql, ct, start, end, end,
            ApplicationStatusCodes.APPROVED, ApplicationStatusCodes.STOPPED);
        if (aggregateResult.IsFailure || aggregateResult.Value == null)
        {
            LogError($"月报聚合统计查询失败: {aggregateResult.Message}");
            return Result.Failure<MonthlyStatistics>(
                string.IsNullOrEmpty(aggregateResult.ErrorCode) ? ErrorCodes.DB_QUERY_ERROR : aggregateResult.ErrorCode,
                aggregateResult.Message ?? "月报聚合统计查询失败");
        }

        var stats = new MonthlyStatistics
        {
            TotalArchives = aggregateResult.Value.TotalArchives,
            NewArchives = aggregateResult.Value.NewArchives,
            StoppedArchives = aggregateResult.Value.StoppedArchives,
            TotalAmount = aggregateResult.Value.TotalAmount
        };
        stats.AverageAmount = stats.TotalArchives > 0 ? stats.TotalAmount / stats.TotalArchives : 0;

        var classificationSql = @"SELECT classification_result, COUNT(*) AS classification_count, COALESCE(SUM(total_guarantee_amount), 0) AS total_amount
                                  FROM nc_biz_applications
                                  WHERE status = $2 AND (stop_date IS NULL OR stop_date >= $1::date) AND deleted_at IS NULL
                                  GROUP BY classification_result;
";
        var classificationResult = await _db.QueryAsync<ClassificationCount>(classificationSql, ct, end, ApplicationStatusCodes.APPROVED);
        if (classificationResult.IsFailure)
        {
            LogError($"月报分类统计查询失败: {classificationResult.Message}");
            return Result.Failure<MonthlyStatistics>(
                string.IsNullOrEmpty(classificationResult.ErrorCode) ? ErrorCodes.DB_QUERY_ERROR : classificationResult.ErrorCode,
                classificationResult.Message ?? "月报分类统计查询失败");
        }

        foreach (var item in classificationResult.Value ?? new List<ClassificationCount>())
        {
            if (string.IsNullOrEmpty(item.ClassificationResult)) continue;
            stats.ClassificationCounts[item.ClassificationResult] = item.Count;
            stats.ClassificationAmounts[item.ClassificationResult] = item.TotalAmount;
        }

        return Result.Success(stats);
    }

    // ─────────────────── 六张表单数据 ───────────────────

    /// <summary>
    /// 分类过滤白名单（单点实现见 <see cref="MonthlyReportCategoryConstants.ResolveCodes"/>）。
    /// 空/null = 不过滤。返回 null 表示不过滤。
    /// </summary>
    private static string[]? CategoryCodes(string? category)
        => MonthlyReportCategoryConstants.ResolveCodes(category);

    /// <summary>
    /// 家庭住址（与 AddressResolver.BuildAddress 同口径）：
    /// 详细地址已含镇/村/街道时视为完整地址直接返回（避免重复前缀）；
    /// 否则拼 村/社区 + 详细地址，缺失段跳过、重复段去重。
    /// </summary>
    private static string JoinFullAddress(string? district, string? town, string? community, string? detail)
    {
        var detailTrim = detail?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(detailTrim)
            && (detailTrim.Contains("镇") || detailTrim.Contains("村") || detailTrim.Contains("街道")))
            return detailTrim;

        var parts = new[] { community?.Trim(), detailTrim }
            .Where(p => !string.IsNullOrEmpty(p))
            .Select(p => p!)
            .ToList();
        var result = string.Empty;
        foreach (var p in parts)
        {
            if (result.Contains(p, StringComparison.Ordinal)) continue;
            result += p;
        }
        return result;
    }

    /// <summary>
    /// 婚姻状况码 → 中文（与 nc_dict_items MaritalStatuses 字典一致）
    /// </summary>
    private static string MapMaritalStatus(string code)
        => code switch
        {
            "Widowed" => "丧偶",
            "Single" => "未婚",
            "Married" => "已婚",
            "Divorced" => "离婚",
            "Other" => "其他",
            _ => code
        };

    /// <summary>
    /// 健康状况码 → 中文（收口到 DictDisplayHelper.GetHealthStatusDisplay，
    /// 与 FamilyMember.HealthStatusDisplay 同源，禁止本地 switch 副本）
    /// </summary>
    private static string MapHealthStatus(string code)
        => DictDisplayHelper.GetHealthStatusDisplay(code);

    /// <summary>
    /// 分类施保类型（重病/重残/高龄/未成年，去重顿号连接；与 ClassificationService.CalculateClassifiedSubsidyAsync 的 Types 口径一致）。
    /// 月报「分类施保增加」查询限定为下月满 60 且未享受分类施保的成员，referenceDate 传下月 1 日，避免当前年龄未满 60 漏判高龄。
    /// </summary>
    private static string BuildClassifiedType(List<ClassifiedAddPersonRow> members, DateTime referenceDate)
    {
        var types = new List<string>();
        if (members.Any(m => DictionaryConstants.HealthStatus.HasSevereDisease(m.HealthStatus ?? "")))
            types.Add("重病");
        if (members.Any(m => DictionaryConstants.HealthStatus.HasSevereDisability(m.HealthStatus ?? "")
            || ClassificationConstants.DisabilityLevel.IsSevereForAssistance(
                m.DisabilityLevel ?? "", m.DisabilityType)))
            types.Add("重残");
        if (members.Any(m => AgeAt(m.BirthDate, referenceDate) >= AgeConstants.ELDERLY_THRESHOLD))
            types.Add("高龄");
        if (members.Any(m => AgeAt(m.BirthDate, referenceDate) < AgeConstants.MINOR_THRESHOLD))
            types.Add("未成年");
        return types.Count > 0 ? string.Join("、", types) : "";
    }

    /// <summary>
    /// 指定时点的周岁年龄（不足 1 岁记 0）
    /// </summary>
    private static int AgeAt(DateTime? birth, DateTime at)
    {
        if (!birth.HasValue) return 0;
        var age = at.Year - birth.Value.Year;
        if (at < birth.Value.AddYears(age)) age--;
        return age;
    }

    /// <summary>
    /// 身份证计算周岁（不足 1 岁记 0）
    /// </summary>
    private static string CalcAge(string idCard)
    {
        var birth = IdCardValidator.ExtractBirthDate(idCard);
        if (birth == null) return "";
        var now = DateTime.Today;
        var age = now.Year - birth.Value.Year;
        if (now.Month < birth.Value.Month || (now.Month == birth.Value.Month && now.Day < birth.Value.Day))
            age--;
        return age.ToString();
    }

    /// <summary>
    /// 享受人口实算 SQL 片段：按 nc_biz_family_members 统计（剔除赡养抚养扶养义务人 Support），
    /// 无户主成员记录时补计申请人本人；绝不为 0。与变更模块 LoadFamilyMemberSummaryAsync 同口径。
    /// </summary>
    /// <summary>
    /// 家庭人口计算：优先取主表 family_size（新档案核定享受人口，不含赡养人/非享受补录成员）；
    /// 主表为 0 时回退成员表剔赡养计算（兜底，避免未核定户显示 0）。
    /// </summary>
    private static string MemberCountSql(string alias)
        => $@"CASE WHEN {alias}.family_size > 0 THEN {alias}.family_size
              ELSE COALESCE((
                    SELECT COUNT(*) +
                        CASE WHEN EXISTS (
                            SELECT 1 FROM nc_biz_family_members fh
                            WHERE fh.application_id = {alias}.id AND fh.deleted_at IS NULL
                              AND (fh.is_applicant = true
                                   OR fh.relationship_to_head = 'Head'
                                   OR COALESCE(fh.member_category, '') = ''
                                   OR fh.member_category = 'HouseholdHead')
                        ) THEN 0 ELSE 1 END
                    FROM nc_biz_family_members fm
                    WHERE fm.application_id = {alias}.id AND fm.deleted_at IS NULL
                      AND COALESCE(fm.member_category, '') <> 'Support'
              ), 1) END AS family_size";

    /// <summary>
    /// 按户主身份证批量查询"初次享受日期"：
    /// 导入库建档户（链根 source_type='ImportedArchive'）取链根建档时间 created_at
    /// （= 纳入月份首日；无纳入月份的档案为迁移建档日），其余档案取首次审批时间 first_approved_at。
    /// 一次性查询避免 N+1。
    /// </summary>
    private async Task<Result<Dictionary<string, string>>> LoadApprovalDateMapAsync(IEnumerable<string?> idCards, CancellationToken ct = default)
    {
        var cards = (idCards ?? Enumerable.Empty<string?>())
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (cards.Length == 0)
            return Result.Success(new Dictionary<string, string>());

        // 初次享受日期：导入库建档户取链根建档时间（纳入时间），否则取首次审批时间；
        // MAX(first_approved_at) 兜底需在 COALESCE 内（GROUP BY 后逐户聚合）
        var sql = @"SELECT applicant_id_card,
                           TO_CHAR(COALESCE(MIN(created_at) FILTER (WHERE source_type = 'ImportedArchive'),
                                            MAX(first_approved_at)), 'YYYY-MM-DD') AS imported_date
                    FROM nc_biz_applications
                    WHERE applicant_id_card IS NOT NULL AND applicant_id_card <> ''
                      AND applicant_id_card = ANY($1::text[])
                    GROUP BY applicant_id_card";
        // 注意：string[] 必须包一层 object[]，否则会被 params object[] 展开成多个参数，
        // $1 将变成单个字符串而非数组，导致 ANY($1) 解析失败（42809/22P02）
        var result = await _db.QueryAsync<ImportedDateRow>(sql, ct, new object[] { cards });
        if (result.IsFailure)
            return Result.Failure<Dictionary<string, string>>(result.ErrorCode!, result.Message!);

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in result.Value ?? new List<ImportedDateRow>())
        {
            if (!string.IsNullOrWhiteSpace(item.ApplicantIdCard) && !string.IsNullOrWhiteSpace(item.ImportedDate))
                map[item.ApplicantIdCard] = item.ImportedDate;
        }
        return Result.Success(map);
    }

    public async Task<Result<List<MonthlyAddedRow>>> GetAddedRowsAsync(int year, int month, string town, string? category = null, CancellationToken ct = default)
    {
        var cycle = await GetCycleRangeAsync(year, month, ct);
        if (cycle.IsFailure) return Result.Failure<List<MonthlyAddedRow>>(cycle.ErrorCode!, cycle.Message!);
        var c = cycle.Value;

        var codes = CategoryCodes(category);
        var parameters = new List<object> { c.Start, c.End, town ?? "", ApplicationStatusCodes.APPROVED };
        var categorySql = string.Empty;
        if (codes != null)
        {
            parameters.Add(codes);
            categorySql = " AND a.classification_result = ANY($5::text[])";
        }

        var sql = $@"SELECT a.applicant_name, a.applicant_id_card, a.gender,
                            {MemberCountSql("a")},
                            a.classification_result, a.first_approved_at AS approval_at,
                            a.district, a.town, a.community, a.address,
                            {ReportTownNameSql} AS report_town,
                            {ReportCommunitySql} AS report_community,
                            a.hukou_type, a.application_reason, a.application_reason_detail,
                            a.marital_status, a.health_status, a.bank_account, a.total_family_income,
                            a.work_income_total, a.business_income_total, a.property_income_total,
                            a.transfer_income_total, a.other_income_total, a.per_capita_income,
                            a.total_annual_income, a.per_capita_annual_income,
                            a.rigid_expenditure, a.alimony_income, a.family_land_area,
                            a.land_income_total, a.subsidy_total,
                            a.id AS application_id
                     FROM nc_biz_applications a
                     {ReportTownJoinSql}
                     {ReportVillageJoinSql}
                     WHERE a.status = $4 AND a.first_approved_at >= $1 AND a.first_approved_at < $2 AND a.deleted_at IS NULL
                       {NewArchiveFilter.ExcludeRebuildContinuationSql("a")}
                       AND ($3 = '' OR {ReportTownNameSql} = $3)
                       {categorySql}
                       -- 排除停旧建新接续档案（此类属于变更接续非真正新增）；户内单人保（SingleRescue）放行——
                       -- 其旧户档案继续有效，新档案是新纳入保障的人员，属真正新增（口径单点：NewArchiveFilter）
                       -- 排除周期内经跨类复核（CategoryAdd）进入的户：此类户由下方跨类新增行体现，避免重复
                       AND NOT EXISTS (
                           SELECT 1 FROM nc_biz_change_records cr
                           WHERE cr.application_id = a.id
                             AND cr.change_type = 'CategoryAdd'
                             AND cr.change_date >= $1::date AND cr.change_date < $2::date
                             AND cr.deleted_at IS NULL
                       )
                     ORDER BY a.first_approved_at ASC";
        var result = await _db.QueryAsync<AddedRowData>(sql, ct, parameters.ToArray());
        if (result.IsFailure)
            return Result.Failure<List<MonthlyAddedRow>>(result.ErrorCode!, result.Message!);

        // 跨类新增行（周期内经跨类复核 CategoryAdd 进入本分类组的户）：
        // 以 cr.change_date 作为审批时间（approval_at 覆盖），new_classification 作为享受分类。
        // 同一申请人（身份证）存在多条 CategoryAdd 时（如停旧建新旧/新档案），只取最新一条，
        // 避免会议记录/新增明细重复（如杨树贵 43/47）。
        // 入选两道门（2026-10 增）：
        // ① 状态门：下游新档案须已生效（Approved/Completed）——Draft 未审批不算"开始享受"
        //    （卢永华 80 实测错例：户主死亡接续链 9-25 判类写 CategoryAdd，档案至今 Draft 却上了新增名单）；
        // ② 渐退期豁免：新档案存在渐退期行 = 待遇延续（封顶减发），不计新增
        //    （与保障金变更登记"渐退期链跳过"同口径；此类户仅由退出对象兜底纠治表承载——
        //    2026-10 业务确认：渐退期接续不算停保，停保汇总表也不再出现，见 StoppedArchiveFilter.NotGraceContinuationSql）。
        var crossParams = new List<object> { c.Start, c.End, town ?? "" };
        var crossCategorySql = string.Empty;
        if (codes != null)
        {
            crossParams.Add(codes);
            crossCategorySql = " AND cr.new_classification = ANY($4::text[])";
        }
        var crossSql = $@"SELECT a.applicant_name, a.applicant_id_card, a.gender,
                            {MemberCountSql("a")},
                            cr.new_classification AS classification_result,
                            cr.change_date::timestamp AS approval_at,
                            a.district, a.town, a.community, a.address,
                            {ReportTownNameSql} AS report_town,
                            {ReportCommunitySql} AS report_community,
                            a.hukou_type, a.application_reason, a.application_reason_detail,
                            a.marital_status, a.health_status, a.bank_account, a.total_family_income,
                            a.work_income_total, a.business_income_total, a.property_income_total,
                            a.transfer_income_total, a.other_income_total, a.per_capita_income,
                            a.total_annual_income, a.per_capita_annual_income,
                            a.rigid_expenditure, a.alimony_income, a.family_land_area,
                            a.land_income_total, a.subsidy_total,
                            a.id AS application_id
                     FROM (
                         SELECT cr.id AS change_id,
                                ROW_NUMBER() OVER (PARTITION BY a.applicant_id_card ORDER BY cr.change_date DESC, cr.id DESC) AS rn
                         FROM nc_biz_change_records cr
                         JOIN nc_biz_applications a ON cr.application_id = a.id AND a.deleted_at IS NULL
                         {ReportTownJoinSql}
                         WHERE cr.change_type = 'CategoryAdd'
                           AND cr.change_date >= $1::date AND cr.change_date < $2::date
                           AND cr.deleted_at IS NULL
                           AND ($3 = '' OR {ReportTownNameSql} = $3)
                           -- 门①：新档案须已生效（状态码为编译期常量，字面量拼接同 StoppedArchiveFilter 先例）
                           AND a.status IN ('{ApplicationStatusCodes.APPROVED}', '{ApplicationStatusCodes.COMPLETED}')
                           -- 门②：渐退期链 = 待遇延续，不算新增（无渐退期行才计）
                           AND NOT EXISTS (
                               SELECT 1 FROM nc_biz_grace_periods g
                               WHERE g.application_id = a.id AND g.deleted_at IS NULL)
                           {crossCategorySql}
                     ) t
                     JOIN nc_biz_change_records cr ON cr.id = t.change_id
                     JOIN nc_biz_applications a ON cr.application_id = a.id AND a.deleted_at IS NULL
                     {ReportTownJoinSql}
                     {ReportVillageJoinSql}
                     WHERE t.rn = 1";
        var crossResult = await _db.QueryAsync<AddedRowData>(crossSql, ct, crossParams.ToArray());
        if (crossResult.IsFailure)
            return Result.Failure<List<MonthlyAddedRow>>(crossResult.ErrorCode!, crossResult.Message!);

        var rows = result.Value ?? new List<AddedRowData>();
        rows.AddRange(crossResult.Value ?? new List<AddedRowData>());
        var dateMapResult = await LoadApprovalDateMapAsync(rows.Select(r => r.ApplicantIdCard), ct);
        if (dateMapResult.IsFailure)
            return Result.Failure<List<MonthlyAddedRow>>(dateMapResult.ErrorCode!, dateMapResult.Message!);

        var appIds = rows.Select(r => r.ApplicationId ?? 0).Where(i => i > 0).Distinct().ToArray();

        var outRows = new List<MonthlyAddedRow>();
        // 批量加载户主家庭关系（低收入模板新增家庭关系列）
        var relationMapResult = await LoadHeadRelationMapAsync(appIds, ct);
        var relationMap = relationMapResult.IsSuccess ? relationMapResult.Value : new Dictionary<long, string>();
        // 批量加载"家庭情况说明"重建所需的补充数据（病残家庭成员/赡养人/资产计数）
        var sickResult = await LoadSickMembersAsync(appIds, ct);
        if (sickResult.IsFailure)
            return Result.Failure<List<MonthlyAddedRow>>(sickResult.ErrorCode!, sickResult.Message!);
        var supporterResult = await LoadSupporterGroupsAsync(appIds, ct);
        if (supporterResult.IsFailure)
            return Result.Failure<List<MonthlyAddedRow>>(supporterResult.ErrorCode!, supporterResult.Message!);
        var assetResult = await LoadAssetCountsAsync(appIds, ct);
        if (assetResult.IsFailure)
            return Result.Failure<List<MonthlyAddedRow>>(assetResult.ErrorCode!, assetResult.Message!);
        var sickMap = sickResult.Value;
        var supporterMap = supporterResult.Value;
        var assetMap = assetResult.Value;
        // 农业补贴折算比例（家庭情况说明条件注记用；失败降级为 null = 不注，不阻断会议记录生成）
        var subsidyRatioResult = await LoadSubsidyRatioMapAsync(appIds, ct);
        var subsidyRatioMap = subsidyRatioResult.IsSuccess ? subsidyRatioResult.Value : new Dictionary<long, decimal>();
        foreach (var item in rows)
        {
            var categoryCode = item.ClassificationResult ?? "";
            var appId = item.ApplicationId ?? 0;
            outRows.Add(new MonthlyAddedRow
            {
                ApplicationId = appId,
                AuditDate = item.ApprovalAt?.ToString("yyyy-MM-dd") ?? "",
                Name = item.ApplicantName ?? "",
                IdCard = item.ApplicantIdCard ?? "",
                Gender = item.Gender ?? "",
                Address = JoinFullAddress(item.District, item.Town, item.Community, item.Address),
                // 会议记录等文书的乡镇前缀/村名按户籍地归属（ReportTown/ReportCommunity 已在 SQL 中回退居住地）；
                // Address 仍取实际居住地址，供新增明细住址列使用
                Town = string.IsNullOrWhiteSpace(item.ReportTown) ? item.Town ?? "" : item.ReportTown!,
                Community = string.IsNullOrWhiteSpace(item.ReportCommunity) ? item.Community ?? "" : item.ReportCommunity!,
                FamilySize = (item.FamilySize ?? 0).ToString(),
                Classification = ClassificationConstants.IsCodeSubsistence(categoryCode)
                    ? FormatSubsistenceCategoryLabel(ClassificationConstants.IsCodeRural(categoryCode))
                    : ClassificationConstants.ConvertToMajorCategoryName(categoryCode),
                CategoryCode = categoryCode,
                IsRural = ClassificationConstants.IsCodeRural(categoryCode),
                ReasonDetail = item.ApplicationReasonDetail ?? "",
                MaritalStatus = MapMaritalStatus(item.MaritalStatus ?? ""),
                HealthStatus = MapHealthStatus(item.HealthStatus ?? ""),
                BankAccount = item.BankAccount ?? "",
                // [历史数据兼容豁免] 年值列缺失（total_annual_income IS NULL 的老数据）时按月值×12 近似，
                // 一次性舍入到分；新数据一律走年值列（§9 禁止月值反推，此为无年值可用时的唯一兜底）
                AnnualIncome = item.TotalAnnualIncome ?? Math.Round((item.TotalFamilyIncome ?? 0) * 12, 2),
                Age = CalcAge(item.ApplicantIdCard ?? ""),
                Relation = relationMap.TryGetValue(appId, out var rel) && !string.IsNullOrWhiteSpace(rel)
                    ? rel
                    : "户主",
                // 现场重建"家庭情况说明"的数据快照（会议记录每次生成都用最新明细，不用库中旧文本）
                FamilyContext = new FamilySituationContext
                {
                    ApplicantName = item.ApplicantName ?? "",
                    HukouType = MapHukouType(item.HukouType ?? ""),
                    FamilySize = item.FamilySize ?? 0,
                    SickMembers = sickMap.TryGetValue(appId, out var sick) ? sick : new(),
                    Reason = MapApplicationReason(item.ApplicationReason ?? ""),
                    WorkIncomeTotal = item.WorkIncomeTotal ?? 0,
                    BusinessIncomeTotal = item.BusinessIncomeTotal ?? 0,
                    PropertyIncomeTotal = item.PropertyIncomeTotal ?? 0,
                    TransferIncomeTotal = item.TransferIncomeTotal ?? 0,
                    OtherIncomeTotal = item.OtherIncomeTotal ?? 0,
                    AlimonyIncome = item.AlimonyIncome ?? 0,
                    TotalFamilyIncome = item.TotalFamilyIncome ?? 0,
                    PerCapitaIncome = item.PerCapitaIncome ?? 0,
                    TotalAnnualIncome = item.TotalAnnualIncome ?? 0,
                    PerCapitaAnnualIncome = item.PerCapitaAnnualIncome ?? 0,
                    RigidExpenditure = item.RigidExpenditure ?? 0,
                    FamilyLandArea = item.FamilyLandArea ?? 0,
                    LandIncomeTotal = item.LandIncomeTotal ?? 0,
                    SubsidyTotal = item.SubsidyTotal ?? 0,
                    SubsidyRatioPercent = subsidyRatioMap.TryGetValue(appId, out var sr) ? sr : null,
                    PropertyCount = assetMap.TryGetValue(appId, out var a) ? a.Item1 : 0,
                    VehicleCount = assetMap.TryGetValue(appId, out var b) ? b.Item2 : 0,
                    MachineryCount = assetMap.TryGetValue(appId, out var m) ? m.Item3 : 0,
                    SupporterGroups = supporterMap.TryGetValue(appId, out var g) ? g : new()
                }
            });
        }
        return Result.Success(outRows);
    }

    /// <summary>
    /// 批量查询户主（is_applicant）的家庭关系，一次性查询避免 N+1
    /// </summary>
    private async Task<Result<Dictionary<long, string>>> LoadHeadRelationMapAsync(IEnumerable<long> applicationIds, CancellationToken ct = default)
    {
        var ids = (applicationIds ?? Array.Empty<long>())
            .Where(i => i > 0)
            .Distinct()
            .ToArray();
        var map = new Dictionary<long, string>();
        if (ids.Length == 0)
            return Result.Success(map);
        var result = await _db.QueryAsync<HeadRelationRow>(
            @"SELECT application_id, relationship_to_head
              FROM nc_biz_family_members
              WHERE application_id = ANY($1) AND deleted_at IS NULL AND is_applicant = true",
            ct, ids);
        if (result.HasValue)
        {
            foreach (var r in result.Value)
                if (r.ApplicationId.HasValue && !string.IsNullOrWhiteSpace(r.RelationshipToHead))
                    map[r.ApplicationId.Value] = r.RelationshipToHead;
        }
        return Result.Success(map);
    }

    /// <summary>
    /// 批量查询农业补贴有效折算比例（百分比 = Σamount ÷ Σ原始金额 × 100，逐户 GROUP BY）。
    /// 供"家庭情况说明"条件注记：比例 ≠ 100% 时标注已按家庭份额折算；老数据/无明细返回 100（不注）。
    /// 原始金额回退口径与 SubsidyRatioHelper 一致：original_amount > 0 用存量，否则 面积×单价×数量。
    /// 一次性批查避免 N+1。
    /// </summary>
    private async Task<Result<Dictionary<long, decimal>>> LoadSubsidyRatioMapAsync(long[] applicationIds, CancellationToken ct = default)
    {
        var map = new Dictionary<long, decimal>();
        if (applicationIds.Length == 0) return Result.Success(map);
        var result = await _db.QueryAsync<SubsidyRatioRow>(
            @"SELECT application_id,
                     CASE WHEN SUM(CASE WHEN original_amount > 0 THEN original_amount
                                        ELSE ROUND(COALESCE(area, 0) * COALESCE(unit_price, 0) * COALESCE(count, 1), 2) END) > 0
                          THEN ROUND(SUM(amount) / SUM(CASE WHEN original_amount > 0 THEN original_amount
                                                            ELSE ROUND(COALESCE(area, 0) * COALESCE(unit_price, 0) * COALESCE(count, 1), 2) END) * 100, 2)
                          ELSE 100 END AS ratio_percent
              FROM nc_biz_subsidies
              WHERE application_id = ANY($1) AND deleted_at IS NULL
              GROUP BY application_id",
            ct, applicationIds);
        if (result.IsFailure)
            return Result.Failure<Dictionary<long, decimal>>(result.ErrorCode!, result.Message!);
        foreach (var r in result.Value ?? new List<SubsidyRatioRow>())
        {
            if (r.ApplicationId.HasValue && r.RatioPercent.HasValue)
                map[r.ApplicationId.Value] = r.RatioPercent.Value;
        }
        return Result.Success(map);
    }

    /// <summary>
    /// 批量加载重病/重残家庭成员（家庭情况说明"家庭成员中…"一句）
    /// </summary>
    private async Task<Result<Dictionary<long, List<(string Name, string Health)>>>> LoadSickMembersAsync(
        long[] applicationIds, CancellationToken ct = default)
    {
        var map = new Dictionary<long, List<(string, string)>>();
        if (applicationIds.Length == 0) return Result.Success(map);
        var result = await _db.QueryAsync<SickMemberRow>(
            @"SELECT application_id, name, health_status
              FROM nc_biz_family_members
              WHERE application_id = ANY($1) AND deleted_at IS NULL
                AND health_status IN ('SevereIllness', 'SevereDisability', 'SevereIllnessAndDisability')",
            ct, applicationIds);
        if (result.IsFailure)
            return Result.Failure<Dictionary<long, List<(string, string)>>>(result.ErrorCode!, result.Message!);
        foreach (var m in result.Value ?? new List<SickMemberRow>())
        {
            if (!m.ApplicationId.HasValue) continue;
            var display = DictDisplayHelper.GetHealthStatusDisplay(m.HealthStatus);
            if (!map.TryGetValue(m.ApplicationId.Value, out var list))
                map[m.ApplicationId.Value] = list = new List<(string, string)>();
            list.Add((m.Name ?? "", display));
        }
        return Result.Success(map);
    }

    /// <summary>
    /// 批量加载赡养/抚养/扶养人汇总（按 application_id + person_type 分组，年给付合计）
    /// </summary>
    private async Task<Result<Dictionary<long, List<(string Type, int Count, decimal Fee)>>>> LoadSupporterGroupsAsync(
        long[] applicationIds, CancellationToken ct = default)
    {
        var map = new Dictionary<long, List<(string, int, decimal)>>();
        if (applicationIds.Length == 0) return Result.Success(map);
        var result = await _db.QueryAsync<SupporterGroupRow>(
            @"SELECT application_id, person_type, COUNT(*) AS cnt, SUM(annual_support_fee) AS total_fee
              FROM nc_biz_supporters
              WHERE application_id = ANY($1) AND deleted_at IS NULL
              GROUP BY application_id, person_type",
            ct, applicationIds);
        if (result.IsFailure)
            return Result.Failure<Dictionary<long, List<(string, int, decimal)>>>(result.ErrorCode!, result.Message!);
        foreach (var r in result.Value ?? new List<SupporterGroupRow>())
        {
            if (!r.ApplicationId.HasValue) continue;
            if (!map.TryGetValue(r.ApplicationId.Value, out var list))
                map[r.ApplicationId.Value] = list = new List<(string, int, decimal)>();
            list.Add((r.PersonType ?? "", (int)(r.Cnt ?? 0), r.TotalFee ?? 0));
        }

        // 兜底：nc_biz_supporters 无记录的存量户，取家庭成员年资助费（annual_support_fee>0），按"赡养人"归组
        var missingIds = applicationIds.Where(id => !map.ContainsKey(id)).ToArray();
        if (missingIds.Length > 0)
        {
            var fallback = await _db.QueryAsync<SupporterGroupRow>(
                @"SELECT x.application_id, '赡养' AS person_type, COUNT(*) AS cnt, SUM(x.fee) AS total_fee
                  FROM (
                      SELECT application_id, annual_support_fee AS fee
                      FROM nc_biz_family_members
                      WHERE application_id = ANY($1) AND deleted_at IS NULL AND annual_support_fee > 0
                  ) x
                  GROUP BY x.application_id",
                ct, missingIds);
            if (fallback.IsFailure)
                return Result.Failure<Dictionary<long, List<(string, int, decimal)>>>(fallback.ErrorCode!, fallback.Message!);
            foreach (var r in fallback.Value ?? new List<SupporterGroupRow>())
            {
                if (!r.ApplicationId.HasValue || map.ContainsKey(r.ApplicationId.Value)) continue;
                map[r.ApplicationId.Value] = new List<(string, int, decimal)> { (r.PersonType ?? "", (int)(r.Cnt ?? 0), r.TotalFee ?? 0) };
            }
        }
        return Result.Success(map);
    }

    /// <summary>
    /// 批量统计房产/车辆/农机具数量（家庭情况说明资产描述一句）
    /// </summary>
    private async Task<Result<Dictionary<long, (int Props, int Vehs, int Macs)>>> LoadAssetCountsAsync(
        long[] applicationIds, CancellationToken ct = default)
    {
        var map = new Dictionary<long, (int, int, int)>();
        if (applicationIds.Length == 0) return Result.Success(map);
        async Task<Result<Dictionary<long, int>>> CountAsync(string table)
        {
            // 表名来自下方白名单常量，禁止传参
            var r = await _db.QueryAsync<AssetCountRow>(
                $"SELECT application_id, COUNT(*) AS cnt FROM {table} WHERE application_id = ANY($1) AND deleted_at IS NULL GROUP BY application_id",
                ct, applicationIds);
            if (r.IsFailure)
                return Result.Failure<Dictionary<long, int>>(r.ErrorCode!, r.Message!);
            var m = new Dictionary<long, int>();
            foreach (var row in r.Value ?? new List<AssetCountRow>())
                if (row.ApplicationId.HasValue)
                    m[row.ApplicationId.Value] = (int)(row.Cnt ?? 0);
            return Result.Success(m);
        }

        var props = await CountAsync("nc_biz_properties");
        if (props.IsFailure) return Result.Failure<Dictionary<long, (int, int, int)>>(props.ErrorCode!, props.Message!);
        var vehs = await CountAsync("nc_biz_vehicles");
        if (vehs.IsFailure) return Result.Failure<Dictionary<long, (int, int, int)>>(vehs.ErrorCode!, vehs.Message!);
        var macs = await CountAsync("nc_biz_machineries");
        if (macs.IsFailure) return Result.Failure<Dictionary<long, (int, int, int)>>(macs.ErrorCode!, macs.Message!);

        foreach (var id in applicationIds)
        {
            map[id] = (props.Value.TryGetValue(id, out var p) ? p : 0,
                       vehs.Value.TryGetValue(id, out var v) ? v : 0,
                       macs.Value.TryGetValue(id, out var m) ? m : 0);
        }
        return Result.Success(map);
    }

    /// <summary>户口类型码→显示名（家庭情况说明用）</summary>
    private static string MapHukouType(string code) => code switch
    {
        "Rural" => "农村户口",
        "Urban" => "城市户口",
        _ => code
    };

    /// <summary>申请原因码→字典显示名（家庭情况说明"因…导致"一句用）</summary>
    private static string MapApplicationReason(string code) => code switch
    {
        "Illness" => "因病",
        "Disaster" => "因灾",
        "Disability" => "因残",
        "Education" => "因学",
        "LowIncome" => "收入低",
        "Unemployment" => "失业",
        "LandLoss" => "失地",
        "Accident" => "因意外事故",
        "Other" => "其他",
        _ => code
    };

    public async Task<Result<List<MonthlyStoppedRow>>> GetStoppedRowsAsync(int year, int month, string town, string? category = null, CancellationToken ct = default)
    {
        // 其他困难人员不是认定分类（无 nc_biz_applications 分类码），走独立停止表；
        // 不能落到下方 CategoryCodes(null)=不过滤 的分支，否则会把全部停保档案当成本表数据。
        if (string.Equals(category, "其他困难人员", StringComparison.Ordinal))
            return await GetOtherDifficultyStopRowsAsync(year, month, town, ct);

        var cycle = await GetCycleRangeAsync(year, month, ct);
        if (cycle.IsFailure) return Result.Failure<List<MonthlyStoppedRow>>(cycle.ErrorCode!, cycle.Message!);
        var c = cycle.Value;

        var codes = CategoryCodes(category);
        var parameters = new List<object> { c.Start, c.End, town ?? "", ApplicationStatusCodes.STOPPED };
        var categorySql = string.Empty;
        if (codes != null)
        {
            parameters.Add(codes);
            categorySql = " AND a.classification_result = ANY($5::text[])";
        }

        // 停保日期在 nc_biz_applications.stop_date；漏报补报按 report_date 归属本月（空按 stop_date，不改真实停保日期）
        // 初次享受日期：导入库建档户取纳入时间，其余取首次审批时间（LoadApprovalDateMapAsync）
        // 户月保障金=household_monthly_guarantee_amount（不含分类施保），分类施保独立列
        // 「停保汇总表（最低生活保障）」农保/城保页：保障金额/月 = 户月保障金 + 分类施保
        // （2026-12-21 口径，见出参组装处 MonthAmount 注释）
        var sql = $@"SELECT a.applicant_name AS head_name, a.applicant_id_card AS head_id_card,
                            {MemberCountSql("a")},
                            a.address, a.classification_result,
                            a.household_monthly_guarantee_amount AS total_guarantee_amount,
                            a.classified_subsidy_amount,
                            COALESCE(a.stop_reason, '') AS stop_reason, COALESCE(a.report_date, a.stop_date) AS stop_date, a.first_approved_at,
                            a.district, a.town, a.community
                     FROM nc_biz_applications a
                     {ReportTownJoinSql}
                     WHERE a.status = $4 AND COALESCE(a.report_date, a.stop_date) >= $1 AND COALESCE(a.report_date, a.stop_date) < $2 AND a.deleted_at IS NULL
                       AND ($3 = '' OR {ReportTownNameSql} = $3)
                       {categorySql}
                       -- 同大类停旧建新接续不算停保；户主死亡直接停旧建新除外（原户主真实退出，
                       -- 如黄金玉 826→827），渐退期接续仍由下方 NotGraceContinuationSql 排除
                       {StoppedArchiveFilter.NotRebuildContinuationForExitSql("a")}
                       -- 渐退期接续（跨大类但仍在渐退期内按原额续发，如户主死亡 低保→低收入）不算停保，
                       -- 该户由「退出对象兜底情况纠治表」承载（樊万河 68→80 实测错例）
                       {StoppedArchiveFilter.NotGraceContinuationSql("a")}
                       -- 终结档（停旧建新产物自身为停保码）与被停的旧档是同一户，避免重复计数
                       {StoppedArchiveFilter.TerminalRebuildArchiveSql("a")}
                       -- 真·首拒（从未审批享受、链上无在保前分类）不是停保（app110 实测错例）
                       {StoppedArchiveFilter.NotFirstRefusalSql("a")}
                     ORDER BY COALESCE(a.report_date, a.stop_date) ASC, a.first_approved_at DESC";
        var result = await _db.QueryAsync<StoppedRowData>(sql, ct, parameters.ToArray());
        if (result.IsFailure)
            return Result.Failure<List<MonthlyStoppedRow>>(result.ErrorCode!, result.Message!);

        // 跨类停止行（周期内经跨类复核 CategoryStop 离开本分类组的户）：
        // 旧分类作为享受分类（classification_result 覆盖），change_date 作为停保日期。
        var crossParams = new List<object> { c.Start, c.End, town ?? "", ApplicationStatusCodes.STOPPED };
        var crossCategorySql = string.Empty;
        if (codes != null)
        {
            crossParams.Add(codes);
            crossCategorySql = " AND cr.old_classification = ANY($5::text[])";
        }
        var crossSql = $@"SELECT a.applicant_name AS head_name, a.applicant_id_card AS head_id_card,
                            {MemberCountSql("a")},
                            a.address, cr.old_classification AS classification_result,
                            cr.old_guarantee_amount AS total_guarantee_amount,
                            0 AS classified_subsidy_amount,
                            cr.change_reason AS stop_reason, cr.change_date AS stop_date, a.first_approved_at,
                            a.district, a.town, a.community,
                            a.source_table, a.source_id
                     FROM nc_biz_change_records cr
                     JOIN nc_biz_applications a ON cr.application_id = a.id AND a.deleted_at IS NULL
                     {ReportTownJoinSql}
                     WHERE cr.change_type = 'CategoryStop'
                       AND cr.change_date >= $1::date AND cr.change_date < $2::date
                       AND cr.deleted_at IS NULL
                       -- 停保状态（Stopped）的档案由普通停保行显示（含户月保障金/分类施保），
                       -- 排除跨类 CategoryStop 行，避免停旧建新户重复（解维平 44）
                       AND a.status <> $4
                       -- 跨类后下游新档在效渐退期 = 待遇延续，不算停保（与 NotGraceContinuationSql 同口径）
                       AND NOT EXISTS (
                           SELECT 1 FROM nc_biz_grace_periods g
                           WHERE g.application_id = cr.new_application_id
                             AND g.deleted_at IS NULL AND g.is_active = TRUE)
                       AND ($3 = '' OR {ReportTownNameSql} = $3)
                       {crossCategorySql}";
        var crossResult = await _db.QueryAsync<StoppedRowData>(crossSql, ct, crossParams.ToArray());
        if (crossResult.IsFailure)
            return Result.Failure<List<MonthlyStoppedRow>>(crossResult.ErrorCode!, crossResult.Message!);

        var rows = result.Value ?? new List<StoppedRowData>();
        var crossRows = crossResult.Value ?? new List<StoppedRowData>();
        // 跨类停止行：批量追溯导入库（农村/城市低保家庭表）旧户月保障金 + 分类施保
        var importedMapResult = await LoadImportedStopAmountMapAsync(
            crossRows.Where(r => r.SourceId.HasValue && r.SourceId.Value > 0)
                     .Select(r => (r.SourceTable ?? "", r.SourceId!.Value)),
            ct);
        if (importedMapResult.IsFailure)
            return Result.Failure<List<MonthlyStoppedRow>>(importedMapResult.ErrorCode!, importedMapResult.Message!);
        var importedMap = importedMapResult.Value;
        foreach (var r in crossRows)
        {
            if (r.SourceId.HasValue
                && importedMap.TryGetValue((r.SourceTable ?? "", r.SourceId.Value), out var oldAmount))
            {
                // 户月保障金 = 导入库 monthly_guarantee_amount；分类施保 = 家庭分类施保 + 人员分类施保
                r.TotalGuaranteeAmount = oldAmount.Monthly;
                r.ClassifiedSubsidyAmount = oldAmount.Classified;
            }
        }
        rows.AddRange(crossRows);
        // 跨类停止行按停保日期排序（与现有停保行排序一致）
        rows = rows.OrderBy(r => r.StopDate).ThenByDescending(r => r.FirstApprovedAt).ToList();

        // 最低生活保障边缘家庭"停止、减员汇总表"：追加减员行
        // （成员变更减员 / 成员死亡；change_date∈周期，旧分类属低保边缘家庭）
        var reductionRows = new List<MemberReductionRowData>();
        if (string.Equals(category, "最低生活保障边缘家庭", StringComparison.Ordinal))
        {
            var reductionResult = await QueryMemberReductionRowsAsync(c, town, ct);
            if (reductionResult.IsFailure)
                return Result.Failure<List<MonthlyStoppedRow>>(reductionResult.ErrorCode!, reductionResult.Message!);
            reductionRows = reductionResult.Value;
        }

        var dateMapResult = await LoadApprovalDateMapAsync(
            rows.Select(r => r.HeadIdCard).Concat(reductionRows.Select(r => r.HeadIdCard)), ct);
        if (dateMapResult.IsFailure)
            return Result.Failure<List<MonthlyStoppedRow>>(dateMapResult.ErrorCode!, dateMapResult.Message!);
        var dateMap = dateMapResult.Value;
        var cycleEnd = c.End.AddDays(-1); // 周期末日（15 日）

        var outRows = new List<MonthlyStoppedRow>();
        foreach (var item in rows)
        {
            var birth = string.IsNullOrEmpty(item.HeadIdCard)
                ? ""
                : IdCardValidator.ExtractBirthDate(item.HeadIdCard)?.ToString("yyyy-MM-dd") ?? "";
            var categoryCode = item.ClassificationResult ?? "";
            var display = StopCategoryDisplay(categoryCode);
            var enjoy = dateMap.TryGetValue(item.HeadIdCard ?? "", out var dt) ? dt : cycleEnd.ToString("yyyy-MM-dd");
            // 「停保汇总表（最低生活保障）」农保/城保页统一将分类施保并入保障金额/月
            var isSubsistenceStop = string.Equals(category, "最低生活保障", StringComparison.Ordinal);
            outRows.Add(new MonthlyStoppedRow
            {
                HeadName = item.HeadName ?? "",
                HeadIdCard = item.HeadIdCard ?? "",
                HeadBirth = birth,
                FamilySize = (item.FamilySize ?? 0).ToString(),
                Address = JoinFullAddress(item.District, item.Town, item.Community, item.Address),
                Category = display,
                // 分类施保列=户分类施保金额（贺传波等停保户=208.00），独立列始终显示原值
                Classification = (item.ClassifiedSubsidyAmount ?? 0).ToString("F2"),
                // 2026-12-21 口径：停保汇总表（最低生活保障）农保/城保页「保障金额/月」均含分类施保
                // （黄金玉 615+208=823、虞德芳 685+142=827）；其他表维持"户月保障金不含分类施保"原口径。
                // 农保/城保是同一次查询后按 IsRural 拆页，按报表类别（最低生活保障）统一处理，不再区分城乡。
                MonthAmount = (isSubsistenceStop
                        ? (item.TotalGuaranteeAmount ?? 0) + (item.ClassifiedSubsidyAmount ?? 0)
                        : (item.TotalGuaranteeAmount ?? 0)).ToString("F2"),
                StopReason = item.StopReason ?? "",
                StopDate = item.StopDate?.ToString("yyyy-MM-dd") ?? "",
                EnjoyDate = enjoy,
                CategoryCode = categoryCode,
                BizType = "停止",
                IsRural = ClassificationConstants.IsCodeRural(categoryCode)
            });
        }

        // 减员行：户主/身份证/住址取变更所在档案；家庭人口=变更后（After 快照）；
        // 停止时间=变更日期；原因=减员成员「姓名（原因）」，死亡附死亡时间
        foreach (var item in reductionRows)
        {
            var categoryCode = item.OldClassification ?? "";
            var enjoy = !string.IsNullOrEmpty(item.HeadIdCard) && dateMap.TryGetValue(item.HeadIdCard!, out var dt)
                ? dt
                : cycleEnd.ToString("yyyy-MM-dd");
            outRows.Add(new MonthlyStoppedRow
            {
                HeadName = item.HeadName ?? "",
                HeadIdCard = item.HeadIdCard ?? "",
                HeadBirth = string.IsNullOrEmpty(item.HeadIdCard)
                    ? ""
                    : IdCardValidator.ExtractBirthDate(item.HeadIdCard)?.ToString("yyyy-MM-dd") ?? "",
                FamilySize = item.FamilySize?.ToString() ?? "",
                Address = JoinFullAddress(item.District, item.Town, item.Community, item.Address),
                Category = StopCategoryDisplay(categoryCode),
                Classification = "",
                MonthAmount = "",
                StopReason = BuildReductionReasonText(item),
                StopDate = item.ChangeDate?.ToString("yyyy-MM-dd") ?? "",
                EnjoyDate = enjoy,
                CategoryCode = categoryCode,
                BizType = "减员",
                IsRural = ClassificationConstants.IsCodeRural(categoryCode)
            });
        }

        return Result.Success(outRows);
    }

    /// <summary>
    /// 停保表「享受类别」显示（2026-11-17 用户口径）：低保行区分城乡输出「农村低保/城市低保」
    /// （城乡分页后两页同显"低保"无法区分）；其余维持四大类名（低保边缘/特困/刚性支出）。
    /// 单人保仍属低保边缘组展示，不按农村/城市低保输出。
    /// </summary>
    private static string StopCategoryDisplay(string code)
    {
        if (ClassificationConstants.IsCodeSubsistence(code) && !ClassificationConstants.IsCodeSingleRescue(code))
            return ClassificationConstants.IsCodeRural(code) ? "农村低保" : "城市低保";
        return ClassificationConstants.ConvertToMajorCategoryName(code);
    }

    /// <summary>
    /// 其他困难人员停止、减员汇总表：读独立停止表 nc_biz_other_difficulty_stops（B 线周期），
    /// 台账原行不删，停止表记录转出事实。停止/减员类型由写入方判定（整户转出=停止，部分成员转出=减员）。
    /// </summary>
    public async Task<Result<List<MonthlyStoppedRow>>> GetOtherDifficultyStopRowsAsync(
        int year, int month, string town, CancellationToken ct = default)
    {
        var cycle = await GetCycleRangeAsync(year, month, ct);
        if (cycle.IsFailure) return Result.Failure<List<MonthlyStoppedRow>>(cycle.ErrorCode!, cycle.Message!);
        var c = cycle.Value;

        // 整户转出由 OtherDifficultyLedgerService 按台账 person 逐人写停止行，同户同日会写多条；
        // 本表列是户主口径且「停止」型事由不带人名，不去重会渲染出 N 行完全相同的记录
        // （2026-11 实测：王兴久户 2 条 2026-11-12 停止行在表内重复出现两次）。
        // 守卫：同户同日「停止」只保留最小 id 一行（= 户主本人行）；「减员」行事由自带人名，照旧逐人列示。
        // 写入端/台账原行不动（alreadyStopped 防重与停保撤回联动均按 person 工作）。
        var sql = @"SELECT s.person_name, s.person_id_card, s.head_name, s.head_id_card, s.family_size,
                           s.hukou_type, s.district, s.street, s.community, s.address,
                           s.old_category, s.stop_type, s.stop_date, s.stop_reason, s.target_classification,
                           s.include_month
                    FROM nc_biz_other_difficulty_stops s
                    WHERE s.stop_date >= $1::date AND s.stop_date < $2::date
                      AND ($3 = '' OR s.street = $3)
                      AND (s.stop_type <> '停止'
                           OR NOT EXISTS (
                               SELECT 1 FROM nc_biz_other_difficulty_stops s2
                                WHERE s2.stop_date = s.stop_date
                                  AND s2.stop_type = '停止'
                                  AND COALESCE(NULLIF(s2.head_id_card, ''), s2.person_id_card)
                                    = COALESCE(NULLIF(s.head_id_card, ''), s.person_id_card)
                                  AND s2.id < s.id))
                    ORDER BY s.stop_date, s.person_id_card";
        var result = await _db.QueryAsync<OtherDifficultyStopRow>(sql, ct, c.Start, c.End, town ?? "");
        if (result.IsFailure)
            return Result.Failure<List<MonthlyStoppedRow>>(result.ErrorCode!, result.Message!);

        var outRows = new List<MonthlyStoppedRow>();
        foreach (var item in result.Value ?? new List<OtherDifficultyStopRow>())
        {
            var headName = !string.IsNullOrWhiteSpace(item.HeadName) ? item.HeadName : item.PersonName;
            var headIdCard = !string.IsNullOrWhiteSpace(item.HeadIdCard) ? item.HeadIdCard : item.PersonIdCard;
            var isRural = !ClassificationConstants.HukouType.IsHukouUrban(item.HukouType ?? string.Empty);
            var reason = item.StopType == "减员"
                ? (string.IsNullOrWhiteSpace(item.StopReason)
                    ? item.PersonName ?? ""
                    : $"{item.PersonName}（{item.StopReason}）")
                : (item.StopReason ?? string.Empty);

            outRows.Add(new MonthlyStoppedRow
            {
                HeadName = headName ?? "",
                HeadIdCard = headIdCard ?? "",
                HeadBirth = string.IsNullOrEmpty(headIdCard)
                    ? ""
                    : IdCardValidator.ExtractBirthDate(headIdCard)?.ToString("yyyy-MM-dd") ?? "",
                FamilySize = item.FamilySize?.ToString() ?? "",
                Address = JoinFullAddress(item.District, item.Street, item.Community, item.Address),
                Category = string.IsNullOrWhiteSpace(item.OldCategory) ? "其他困难人员" : item.OldCategory!,
                Classification = "",
                MonthAmount = "",
                StopReason = reason,
                StopDate = item.StopDate?.ToString("yyyy-MM-dd") ?? "",
                EnjoyDate = !string.IsNullOrWhiteSpace(item.IncludeMonth)
                    ? item.IncludeMonth!
                    : item.StopDate?.ToString("yyyy-MM-dd") ?? "",
                CategoryCode = "",
                BizType = item.StopType ?? "停止",
                IsRural = isRural
            });
        }
        return Result.Success(outRows);
    }

    /// <summary>其他困难人员停止表读取行</summary>
    private sealed class OtherDifficultyStopRow
    {
        public string? PersonName { get; set; }
        public string? PersonIdCard { get; set; }
        public string? HeadName { get; set; }
        public string? HeadIdCard { get; set; }
        public int? FamilySize { get; set; }
        public string? HukouType { get; set; }
        public string? District { get; set; }
        public string? Street { get; set; }
        public string? Community { get; set; }
        public string? Address { get; set; }
        public string? OldCategory { get; set; }
        public string? StopType { get; set; }
        public DateTime? StopDate { get; set; }
        public string? StopReason { get; set; }
        public string? TargetClassification { get; set; }
        public string? IncludeMonth { get; set; }
    }

    /// <summary>
    /// 成员减员行数据（边缘家庭停止、减员汇总表）：成员变更减员 / 成员死亡变更记录 / 户内单人保转出，
    /// change_date∈周期，旧分类属于最低生活保障边缘家庭；家庭人口取变更后（After 快照；
    /// 单人保转出无快照，按旧档人口−1 计）。旧户档案与成员行均保留，不删除。
    /// </summary>
    private async Task<Result<List<MemberReductionRowData>>> QueryMemberReductionRowsAsync(
        MonthlyCycleRange c, string? town, CancellationToken ct)
    {
        var codes = CategoryCodes("最低生活保障边缘家庭");
        if (codes == null)
            return Result.Success(new List<MemberReductionRowData>());

        var sql = $@"SELECT cr.id AS change_id, cr.application_id, cr.change_date, cr.old_classification,
                           a.applicant_name AS head_name, a.applicant_id_card AS head_id_card,
                           CASE WHEN cr.change_type = 'SingleRescueOut'
                                THEN GREATEST(COALESCE(a.family_size, 0) - 1, 0)
                                ELSE COALESCE((SELECT s.snapshot_data->>'FamilySize'
                                               FROM nc_biz_change_snapshots s
                                               WHERE s.change_id = cr.id AND s.snapshot_type = 'After'
                                               LIMIT 1), a.family_size::text)::int
                           END AS family_size,
                           a.district, a.town, a.community, a.address,
                           COALESCE((SELECT string_agg(d.field_label || '|' || COALESCE(d.new_value, ''), E'\n' ORDER BY d.id)
                                     FROM nc_biz_change_details d
                                     WHERE d.change_id = cr.id AND d.field_name IN ('MemberRemove','MemberDeath')), '') AS member_detail,
                           COALESCE((SELECT string_agg(dr.member_name || '|' || TO_CHAR(dr.death_date, 'YYYY-MM-DD'), E'\n')
                                     FROM nc_biz_death_records dr
                                     WHERE dr.application_id = cr.application_id), '') AS death_info,
                           COALESCE(cr.change_reason, '') AS fallback_reason
                    FROM nc_biz_change_records cr
                    JOIN nc_biz_applications a ON a.id = cr.application_id AND a.deleted_at IS NULL
                    {ReportTownJoinSql}
                    WHERE cr.deleted_at IS NULL
                      AND cr.change_type IN ('MemberRemove','MemberDeath','SingleRescueOut')
                      AND cr.change_date >= $1::date AND cr.change_date < $2::date
                      AND ($3 = '' OR {ReportTownNameSql} = $3)
                      AND cr.old_classification = ANY($4::text[])
                    ORDER BY cr.change_date, cr.id";
        // string[] 必须包一层 object[]，否则会被 params object[] 展开（同 LoadApprovalDateMapAsync 注释）
        var result = await _db.QueryAsync<MemberReductionRowData>(sql, ct,
            new object[] { c.Start, c.End, town ?? string.Empty, codes });
        if (result.IsFailure)
            return Result.Failure<List<MemberReductionRowData>>(result.ErrorCode!, result.Message!);
        return Result.Success(result.Value ?? new List<MemberReductionRowData>());
    }

    /// <summary>
    /// 减员原因文本：每人「姓名（原因）」，多人用"、"；
    /// 死亡写「姓名（人员死亡，死亡时间：yyyy-MM-dd）」（死亡时间优先取死亡记录，缺则明细事由日期）。
    /// 明细缺失的历史记录用死亡记录兜底，再兜底变更原因原文。
    /// </summary>
    private static string BuildReductionReasonText(MemberReductionRowData row)
    {
        var deathMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in (row.DeathInfo ?? string.Empty)
                     .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var seg = line.Split('|');
            if (seg.Length >= 2 && !string.IsNullOrWhiteSpace(seg[0]))
                deathMap[seg[0].Trim()] = seg[1].Trim();
        }

        var parts = new List<string>();
        foreach (var line in (row.MemberDetail ?? string.Empty)
                     .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var seg = line.Split('|');
            var name = seg.Length > 0 ? seg[0].Trim() : string.Empty;
            var reasonName = seg.Length > 1 ? seg[1].Trim() : string.Empty;
            var date = seg.Length > 2 ? seg[2].Trim() : string.Empty;
            if (string.IsNullOrWhiteSpace(name)) continue;

            var isDeath = string.Equals(reasonName,
                              MemberChangeReasonConstants.GetRemoveName(MemberChangeReasonConstants.RemoveDeath),
                              StringComparison.Ordinal)
                          || reasonName.Contains("死亡", StringComparison.Ordinal);
            if (isDeath)
            {
                if (deathMap.TryGetValue(name, out var deathDate) && !string.IsNullOrWhiteSpace(deathDate))
                    date = deathDate;
                parts.Add(string.IsNullOrWhiteSpace(date)
                    ? $"{name}（人员死亡）"
                    : $"{name}（人员死亡，死亡时间：{date}）");
            }
            else
            {
                parts.Add(string.IsNullOrWhiteSpace(reasonName) ? name : $"{name}（{reasonName}）");
            }
        }

        // 历史记录无明细：用死亡记录兜底
        if (parts.Count == 0)
        {
            parts.AddRange(deathMap.Select(kv => $"{kv.Key}（人员死亡，死亡时间：{kv.Value}）"));
        }

        return parts.Count > 0 ? string.Join("、", parts) : row.FallbackReason ?? string.Empty;
    }

    public async Task<Result<List<MonthlyAmountChangeRow>>> GetIncreaseRowsAsync(int year, int month, string town, string? category = null, CancellationToken ct = default)
        => await GetAmountChangeRowsAsync(year, month, town, increase: true, category, ct);

    public async Task<Result<List<MonthlyAmountChangeRow>>> GetDecreaseRowsAsync(int year, int month, string town, string? category = null, CancellationToken ct = default)
        => await GetAmountChangeRowsAsync(year, month, town, increase: false, category, ct);

    private async Task<Result<List<MonthlyAmountChangeRow>>> GetAmountChangeRowsAsync(int year, int month, string town, bool increase, string? category = null, CancellationToken ct = default)
    {
        var cycle = await GetCycleRangeAsync(year, month, ct);
        if (cycle.IsFailure) return Result.Failure<List<MonthlyAmountChangeRow>>(cycle.ErrorCode!, cycle.Message!);
        var c = cycle.Value;

        // 增发/减发业务上仅面向最低生活保障；CategoryCodes 兜底解析
        var codes = CategoryCodes(string.IsNullOrEmpty(category) ? "最低生活保障" : category);
        var parameters = new List<object> { c.Start, c.End, town ?? "" };
        var categorySql = string.Empty;
        if (codes != null)
        {
            parameters.Add(codes);
            categorySql = " AND a.classification_result = ANY($4::text[])";
        }

        // 增减方向仅由布尔分支硬编码，不拼接外部输入 → 无 SQL 注入
        var directionSql = increase
            ? "cr.new_guarantee_amount > cr.old_guarantee_amount"
            : "cr.new_guarantee_amount < cr.old_guarantee_amount";

        // 经济复核主记录（reason_type=经济复核，金额为合计口径）与同一事件补写的"保障金变更登记"记录
        //（reason_type=保障金变更登记，金额为户月口径）同为 change_type=FundChange，两者都进本表会
        // 使一次复核在增发（或减发）表出现两行。登记记录写入时已过阈值且为权威口径，故链上已有
        // 登记记录时排除主记录；末尾的 IS DISTINCT 保证登记记录自身不被自己排除。
        // 常量经编译期常量插值进 SQL（非用户输入，与下方 'FundChange' 字面量同理，无注入风险）。
        var regType = ChangeReasonTypeConstants.FundChangeRegistration;
        var dedupSql = $@"AND NOT EXISTS (
                            SELECT 1 FROM nc_biz_change_records reg
                            WHERE reg.deleted_at IS NULL
                              AND reg.change_reason_type = '{regType}'
                              AND (reg.application_id = cr.application_id
                                   OR reg.new_application_id = cr.new_application_id)
                              AND (cr.change_reason_type IS DISTINCT FROM '{regType}')
                          )";

        // 2026-10 口径改造（保障金变更登记为权威来源；分类施保变动在本表理由列补充说明，减发表仍独立出行）：
        // ① 方向与金额改按"保障金变更登记"记录（户月口径）判定——动态管理三分支（经济复核/成员变更/户主死亡）
        //    在旧/新同属低保群体且户月差 ≥ 阈值时补写登记记录，是本表权威数据源；
        // ② 存量/未登记记录（如经济复核主记录、渐退封顶减发）仍按 change_type='FundChange' 兜底纳入，
        //    但行金额在内存换算为户月口径并做阈值过滤（分类施保变动不并入保障金差）；
        // ③ 分类施保列显示本次变更的"原额→现额"（有变动时），无变动时保持旧语义显示现额——
        //    本表只回答"保障金增减发"；同时发生的分类施保减发仍独立进《分类施保金减发人员表》，
        //    两表各自完整反映自身口径，不再做二选一互斥。
        var sql = $@"SELECT cr.id AS change_id, a.id AS application_id, cr.changed_at,
                        a.applicant_name AS head_name, a.applicant_id_card AS head_id_card,
                        {MemberCountSql("a")},
                        a.address, a.classification_result, a.classified_subsidy_amount, cr.change_date,
                        cr.old_guarantee_amount, cr.new_guarantee_amount, cr.change_reason,
                        cr.change_reason_type,
                        cr.new_application_id,
                        a.district, a.town, a.community,
                        n.classified_subsidy_amount AS new_classified_subsidy_amount,
                        n.household_monthly_guarantee_amount AS new_household_monthly
                     FROM nc_biz_change_records cr
                     JOIN nc_biz_applications a ON cr.application_id = a.id
                     {ReportTownJoinSql}
                     LEFT JOIN nc_biz_applications n ON n.id = cr.new_application_id AND n.deleted_at IS NULL
                     WHERE cr.change_type = 'FundChange'
                       AND cr.old_guarantee_amount IS DISTINCT FROM cr.new_guarantee_amount
                       AND cr.changed_at >= $1 AND cr.changed_at < $2
                       AND a.deleted_at IS NULL
                       AND cr.deleted_at IS NULL
                       -- 增发/减发仅统计同类型变更（低保→低保等）；跨类（如低保→低收入/特困）走停保+新增明细，不在此表
                       AND cr.old_classification IS NOT DISTINCT FROM cr.new_classification
                       AND ({directionSql})
                       {dedupSql}
                       AND ($3 = '' OR {ReportTownNameSql} = $3)
                       {categorySql}
                     ORDER BY cr.changed_at ASC";

        var result = await _db.QueryAsync<AmountChangeRow>(sql, ct, parameters.ToArray());
        if (result.IsFailure)
            return Result.Failure<List<MonthlyAmountChangeRow>>(result.ErrorCode!, result.Message!);

        var rows = result.Value ?? new List<AmountChangeRow>();
        // 同链变更快照（Before/After 的家庭人口 + 户月口径旧值，批量加载避免 N+1）：
        // 快照挂在"主记录"上，而进本表的常是同事务补写的"保障金变更登记"记录（自身无快照），
        // 故按同 application_id / new_application_id 链、同事务（changed_at 相等）优先、其次时间最近取一次事件的快照，
        // 供减发人口数 / 原家庭人口 / 现家庭人口 / 户月原值与分类施保旧值共用。
        var chainMapResult = await LoadChainSnapshotMapAsync(rows.Select(r => r.ChangeId), ct);
        var chainMap = chainMapResult.IsSuccess
            ? chainMapResult.Value
            : new Dictionary<long, ChainSnapshot>();
        var dateMapResult = await LoadApprovalDateMapAsync(rows.Select(r => r.HeadIdCard), ct);
        if (dateMapResult.IsFailure)
            return Result.Failure<List<MonthlyAmountChangeRow>>(dateMapResult.ErrorCode!, dateMapResult.Message!);
        var dateMap = dateMapResult.Value;
        // 死亡人员姓名 + 原家庭人口兜底（从该户死亡/变更 Before 快照批量查，原家庭人口/历史理由兜底用）
        var deceasedMapResult = await LoadDeceasedInfoMapAsync(rows.Select(r => r.HeadIdCard), ct);
        if (deceasedMapResult.IsFailure)
            return Result.Failure<List<MonthlyAmountChangeRow>>(deceasedMapResult.ErrorCode!, deceasedMapResult.Message!);
        var deceasedMap = deceasedMapResult.Value;
        // 真实死亡记录（姓名 + 实际死亡日期）：按旧/新档批量读取，避免成员变更流程写入的死亡记录被漏判
        var deathRecordsResult = await LoadDecreaseDeathRecordsAsync(
            rows.SelectMany(r => new[] { r.ApplicationId, r.NewApplicationId }), ct);
        if (deathRecordsResult.IsFailure)
            return Result.Failure<List<MonthlyAmountChangeRow>>(deathRecordsResult.ErrorCode!, deathRecordsResult.Message!);
        var deathRecords = deathRecordsResult.Value ?? new List<DecreaseDeathRecord>();
        var cycleEnd = c.End.AddDays(-1);
        var threshold = FundChangeThresholdHelper.Threshold;

        var outRows = new List<MonthlyAmountChangeRow>();
        foreach (var item in rows)
        {
            var isRegistration = string.Equals(item.ChangeReasonType, ChangeReasonTypeConstants.FundChangeRegistration,
                global::System.StringComparison.Ordinal);

            // ── 户月口径换算（新旧必须同源配对，禁止"户月旧值 vs 合计新值"混口径）──
            //   ① 登记记录本身即户月口径，直接用记录金额；
            //   ② 其余记录（经济复核主记录等）：Before 快照有户月旧值 且 新档有户月新值 → 双双用户月；
            //   ③ 任一缺失（存量记录）→ 双双回退记录合计值（保持历史显示口径不变）。
            decimal oldHousehold, newHousehold;
            var chain = item.ChangeId.HasValue && chainMap.TryGetValue(item.ChangeId.Value, out var ch)
                ? ch
                : null;
            var hasSnapshotOld = chain?.OldHouseholdMonthly.HasValue == true;
            if (isRegistration)
            {
                oldHousehold = item.OldGuaranteeAmount ?? 0;
                newHousehold = item.NewGuaranteeAmount ?? 0;
            }
            else if (hasSnapshotOld && item.NewHouseholdMonthly.HasValue)
            {
                oldHousehold = chain!.OldHouseholdMonthly!.Value;
                newHousehold = item.NewHouseholdMonthly.Value;
            }
            else
            {
                oldHousehold = item.OldGuaranteeAmount ?? 0;
                newHousehold = item.NewGuaranteeAmount ?? 0;
            }

            // 阈值过滤：|户月差| < 阈值 → 不进月报（小额差异属噪声；登记记录写入时已过阈值，此处为存量记录兜底）
            var householdDiff = newHousehold - oldHousehold;
            if (global::System.Math.Abs(householdDiff) < threshold)
                continue;

            // ── 分类施保列：新额取新档（链尾现役档案），旧额优先取同链快照，缺失回退旧档当前值 ──
            var newClassified = item.NewClassifiedSubsidyAmount ?? item.ClassifiedSubsidyAmount ?? 0;
            var oldClassified = chain?.OldClassified.HasValue == true
                ? chain!.OldClassified!.Value
                : item.ClassifiedSubsidyAmount ?? 0;

            // ── 原家庭享受金（仅减发表）：原户月保障金 + 原分类施保 ──
            // 模板无"原分类施保"列、现分类施保单独成列，原额须合并成总额才与减发金额对平
            //（李增会：1106+104=1210，1210−79−104=1027）。
            // 仅在旧值本身是"户月口径"时叠加：① 保障金变更登记记录（写入即户月，不含分类施保）、
            // ② 取到 Before 快照户月旧值的记录；③ 存量/无快照记录的 old_guarantee_amount 本身就是
            // 合计口径（含分类施保，如张彦亮 311 = 207+104），再叠加会重复计算。
            // 增发表不改：模板无现分类施保列，改了会让"增发金额 = 新 − 原"对不上。
            var oldAmountDisplay = !increase && (isRegistration || hasSnapshotOld)
                ? oldHousehold + oldClassified
                : oldHousehold;

            var changeAmt = global::System.Math.Abs(householdDiff);
            var birth = string.IsNullOrEmpty(item.HeadIdCard)
                ? ""
                : IdCardValidator.ExtractBirthDate(item.HeadIdCard)?.ToString("yyyy-MM-dd") ?? "";
            var categoryCode = item.ClassificationResult ?? "";
            var isRural = ClassificationConstants.IsCodeRural(categoryCode);
            var baseDisplay = ClassificationConstants.ConvertToMajorCategoryName(categoryCode);
            // 保障金减发表：低保对象按城乡写农保/城保；保障金增发表保持原口径
            var display = !increase && ClassificationConstants.IsCodeSubsistence(categoryCode)
                ? FormatSubsistenceCategoryLabel(isRural)
                : baseDisplay;
            var enjoy = dateMap.TryGetValue(item.HeadIdCard ?? "", out var dt) ? dt : cycleEnd.ToString("yyyy-MM-dd");

            string reason;
            if (!increase)
            {
                // 保障金减发表理由：死亡优先输出「人员死亡：XXX于YYYY年M月D日死亡」；
                // 非死亡只保留简短原因类型，不再输出完整登记说明/分类施保变动长句。
                var snapshotDeceased = deceasedMap.TryGetValue(item.HeadIdCard ?? "", out var di) ? di : null;
                var rowDeathRecords = PickDecreaseDeathRecords(
                    item.ApplicationId, item.NewApplicationId, item.ChangedAt, item.ChangeDate,
                    item.ChangeReasonType, item.ChangeReason, deathRecords);
                reason = ResolveDecreaseReason(item, isRegistration, rowDeathRecords, snapshotDeceased);
            }
            else
            {
                // 保障金增发表原口径不变
                reason = isRegistration
                    ? item.ChangeReason ?? ""
                    : item.ChangeReasonType switch
                    {
                        ChangeReasonTypeConstants.EconomicReview => "收入减少",
                        ChangeReasonTypeConstants.HeadDeceased => "成员死亡",
                        var other => string.IsNullOrWhiteSpace(other) ? item.ChangeReason ?? "" : other
                    };
            }

            // 分类施保变动说明只保留在增发表理由列；减发表理由保持简短原因类型。
            if (increase && oldClassified != newClassified)
            {
                var classifiedDiff = global::System.Math.Abs(newClassified - oldClassified);
                var classifiedText = $"分类施保 原{oldClassified:F2}元 → 现{newClassified:F2}元"
                    + $"（{(newClassified > oldClassified ? "增发" : "减发")}{classifiedDiff:F2}元/月）";
                reason = string.IsNullOrEmpty(reason) ? classifiedText : $"{reason}；{classifiedText}";
            }

            // 原/现家庭人口与减发人口一律以同链变更快照为准：旧档的 family_size 已被 Step5 写成变更后值，
            // 而停旧建新后旧档又被还原为"变更前"快照，两种取法在某一段都会错位。
            // 无快照时回退：现人口 → 旧档当前值；原人口 → 死亡前快照 → 现人口。
            var beforeFamilySize = chain?.BeforeFamilySize ?? 0;
            var afterFamilySize = chain?.AfterFamilySize ?? 0;
            var currentFamilySize = afterFamilySize > 0 ? afterFamilySize : item.FamilySize ?? 0;
            var originalFamilySize = beforeFamilySize > 0
                ? beforeFamilySize
                : deceasedMap.TryGetValue(item.HeadIdCard ?? "", out var di2) && di2.OldFamilySize > 0
                    ? di2.OldFamilySize
                    : currentFamilySize;

            outRows.Add(new MonthlyAmountChangeRow
            {
                HeadName = item.HeadName ?? "",
                HeadBirth = birth,
                FamilySize = currentFamilySize.ToString(),
                Address = JoinFullAddress(item.District, item.Town, item.Community, item.Address),
                Category = display,
                EnjoyDate = enjoy,
                // 原家庭享受金（减发表合并分类施保，见上）；增发表保持户月口径不变
                OldAmount = oldAmountDisplay.ToString("F2"),
                NewAmount = newHousehold.ToString("F2"),
                Classification = display,
                ChangeAmount = changeAmt.ToString("F2"),
                // 减发人口=同链 Before/After 快照差（登记记录自身无快照，链上主记录快照补位）；
                // 现分类施保=新档（链尾现役档案）分类施保金额
                DecreasePerson = chain?.FamilySizeDiff ?? 0,
                ClassifiedSubsidyAmount = newClassified,
                Reason = reason,
                // 原家庭人口：同链变更前（Before）快照，含已死亡/已迁出成员；无则死亡前快照兜底
                OldFamilySize = originalFamilySize.ToString(),
                CategoryCode = categoryCode,
                IsRural = isRural
            });
        }
        return Result.Success(outRows);
    }

    /// <summary>
    /// 同链变更快照：一次变更事件（Before/After）的家庭人口与户月口径旧值。
    /// </summary>
    private sealed class ChainSnapshot
    {
        public int? BeforeFamilySize { get; set; }
        public int? AfterFamilySize { get; set; }

        /// <summary>Before 快照的原户月保障金（不含分类施保）</summary>
        public decimal? OldHouseholdMonthly { get; set; }

        /// <summary>Before 快照的原分类施保金额</summary>
        public decimal? OldClassified { get; set; }

        /// <summary>减发人口 = Before − After；任一快照缺失视为 0（不猜测）</summary>
        public int FamilySizeDiff
            => BeforeFamilySize.HasValue && AfterFamilySize.HasValue
                ? global::System.Math.Max(0, BeforeFamilySize.Value - AfterFamilySize.Value)
                : 0;
    }

    private class ChainSnapshotRow
    {
        public long ChangeId { get; set; }
        public string? SnapshotType { get; set; }
        public int? FamilySize { get; set; }
        public decimal? OldHouseholdMonthly { get; set; }
        public decimal? OldClassified { get; set; }
    }

    /// <summary>
    /// 批量加载"同链变更快照"（Before/After 的 FamilySize + 户月口径旧值）。
    /// 快照挂在主记录（经济复核/成员变更）上，而进增减发表的常是同事务补写的"保障金变更登记"记录，
    /// 登记记录自身无快照 → 按同链（application_id 相同、new_application_id 相同）、
    /// 同事务（changed_at 相等）优先、其次时间最近的一次事件补位取数。
    /// ⚠️ 候选记录必须**真的带 Before/After 快照**（EXISTS 过滤）：登记记录与主记录同一事务写入，
    ///    changed_at 相同、id 更小，若不过滤会先命中登记记录，JOIN 快照后整行丢失，
    ///    使减发表"现享受人口/减发人口"回退到旧档 family_size（李增会 89：还原快照后是变更前 3 人，
    ///    正确值应取 After 快照 2 人）。
    /// 快照缺失的 changeId 不入 map，消费端回退旧记录字段（历史显示不变）。
    /// </summary>
    private async Task<Result<Dictionary<long, ChainSnapshot>>> LoadChainSnapshotMapAsync(
        IEnumerable<long?> changeIds, CancellationToken ct = default)
    {
        var ids = (changeIds ?? Enumerable.Empty<long?>())
            .Where(i => i.HasValue && i.Value > 0)
            .Select(i => i!.Value)
            .Distinct()
            .ToArray();
        var map = new Dictionary<long, ChainSnapshot>();
        if (ids.Length == 0)
            return Result.Success(map);

        var sql = @"SELECT cr.id AS change_id, s.snapshot_type,
                           CASE WHEN jsonb_typeof(s.snapshot_data -> 'FamilySize') = 'number'
                                THEN (s.snapshot_data ->> 'FamilySize')::int END AS family_size,
                           CASE WHEN jsonb_typeof(s.snapshot_data -> 'OldHouseholdMonthlyGuaranteeAmount') = 'number'
                                THEN (s.snapshot_data ->> 'OldHouseholdMonthlyGuaranteeAmount')::numeric END AS old_household_monthly,
                           CASE WHEN jsonb_typeof(s.snapshot_data -> 'OldClassifiedSubsidyAmount') = 'number'
                                THEN (s.snapshot_data ->> 'OldClassifiedSubsidyAmount')::numeric END AS old_classified
                    FROM nc_biz_change_records cr
                    JOIN LATERAL (
                            SELECT x.id
                            FROM nc_biz_change_records x
                            WHERE x.deleted_at IS NULL
                              AND x.application_id = cr.application_id
                              AND x.new_application_id IS NOT DISTINCT FROM cr.new_application_id
                              -- 候选必须自带快照：同链中无快照的「保障金变更登记」记录（同事务、id 更小）
                              -- 不能当选，否则下方 JOIN 快照落空，整条链快照丢失
                              AND EXISTS (SELECT 1 FROM nc_biz_change_snapshots xs
                                          WHERE xs.change_id = x.id AND xs.snapshot_type IN ('Before','After'))
                            ORDER BY CASE WHEN x.changed_at = cr.changed_at THEN 0 ELSE 1 END,
                                     ABS(EXTRACT(EPOCH FROM (x.changed_at - cr.changed_at))),
                                     x.id
                            LIMIT 1
                          ) x ON TRUE
                    JOIN nc_biz_change_snapshots s
                      ON s.change_id = x.id AND s.snapshot_type IN ('Before','After')
                    WHERE cr.id = ANY($1)";
        var result = await _db.QueryAsync<ChainSnapshotRow>(sql, ct, ids);
        if (result.IsFailure)
            return Result.Failure<Dictionary<long, ChainSnapshot>>(result.ErrorCode!, result.Message!);

        foreach (var row in result.Value ?? new List<ChainSnapshotRow>())
        {
            if (!map.TryGetValue(row.ChangeId, out var snap))
            {
                snap = new ChainSnapshot();
                map[row.ChangeId] = snap;
            }
            if (global::System.String.Equals(row.SnapshotType, "Before", global::System.StringComparison.Ordinal))
            {
                snap.BeforeFamilySize = row.FamilySize;
                snap.OldHouseholdMonthly = row.OldHouseholdMonthly;
                snap.OldClassified = row.OldClassified;
            }
            else if (global::System.String.Equals(row.SnapshotType, "After", global::System.StringComparison.Ordinal))
            {
                snap.AfterFamilySize = row.FamilySize;
            }
        }
        return Result.Success(map);
    }

    /// <summary>户月口径旧值快照（Before JSON 中的 Old* 字段；缺失为 null，消费端回退原值）</summary>
    private sealed class HouseholdAmountSnapshot
    {
        public decimal? OldHouseholdMonthly { get; set; }
        public decimal? OldClassified { get; set; }
    }

    /// <summary>从 Before 快照 JSON 提取户月口径旧值；两个字段都缺失返回 null（不猜测）</summary>
    private static HouseholdAmountSnapshot? ParseHouseholdAmountSnapshot(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = global::System.Text.Json.JsonDocument.Parse(json);
            decimal? household = null, classified = null;
            if (doc.RootElement.TryGetProperty("OldHouseholdMonthlyGuaranteeAmount", out var h)
                && h.ValueKind == global::System.Text.Json.JsonValueKind.Number)
                household = h.GetDecimal();
            if (doc.RootElement.TryGetProperty("OldClassifiedSubsidyAmount", out var c)
                && c.ValueKind == global::System.Text.Json.JsonValueKind.Number)
                classified = c.GetDecimal();
            return household.HasValue || classified.HasValue
                ? new HouseholdAmountSnapshot { OldHouseholdMonthly = household, OldClassified = classified }
                : null;
        }
        catch (global::System.Text.Json.JsonException ex)
        {
            // 快照解析失败不影响主流程（消费端回退原值），但月报旧值列会失真，必须留痕。
            Serilog.Log.Warning(ex, "[MonthlyReport] 变更快照解析失败，月报户月旧值将回退原值");
            return null;
        }
    }

    /// <summary>
    /// 该户死亡/变更信息（减发理由/原家庭人口用）
    /// </summary>
    private sealed class DeceasedInfo
    {
        public string Names { get; set; } = string.Empty;      // 死亡人员姓名（顿号连接，去重）
        public int OldFamilySize { get; set; }                  // 原家庭人口（死亡前 Before 快照 FamilySize，含死亡成员）
    }

    /// <summary>
    /// 按户主身份证批量加载死亡人员姓名与原家庭人口：
    /// 从 HouseholdDeath/MemberDeath 变更的 Before 快照取 DeceasedHeadName/DeceasedName/FamilySize。
    /// 用于减发表"减发成员理由"（家庭人员死亡，死亡人员XXX…）与"原家庭人口"（从老数据档案计算，含死亡成员）。
    /// </summary>
    private async Task<Result<Dictionary<string, DeceasedInfo>>> LoadDeceasedInfoMapAsync(IEnumerable<string?> idCards, CancellationToken ct = default)
    {
        var cards = (idCards ?? Enumerable.Empty<string?>())
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var map = new Dictionary<string, DeceasedInfo>(StringComparer.OrdinalIgnoreCase);
        if (cards.Length == 0)
            return Result.Success(map);

        var sql = @"SELECT a.applicant_id_card AS head_id_card,
                           COALESCE(after_cs.snapshot_data->>'DeceasedHeadName', after_cs.snapshot_data->>'DeceasedName') AS deceased_name,
                           (before_cs.snapshot_data->>'FamilySize')::int AS old_family_size,
                           cr.change_date
                    FROM nc_biz_change_records cr
                    LEFT JOIN nc_biz_change_snapshots before_cs ON before_cs.change_id = cr.id AND before_cs.snapshot_type = 'Before'
                    LEFT JOIN nc_biz_change_snapshots after_cs ON after_cs.change_id = cr.id AND after_cs.snapshot_type = 'After'
                    JOIN nc_biz_applications a ON cr.application_id = a.id AND a.deleted_at IS NULL
                    WHERE cr.change_type IN ('HouseholdDeath','MemberDeath')
                      AND cr.deleted_at IS NULL
                      AND a.applicant_id_card = ANY($1::text[])
                      AND COALESCE(after_cs.snapshot_data->>'DeceasedHeadName', after_cs.snapshot_data->>'DeceasedName') IS NOT NULL
                      AND COALESCE(after_cs.snapshot_data->>'DeceasedHeadName', after_cs.snapshot_data->>'DeceasedName') <> ''
                    ORDER BY cr.change_date DESC, cr.id DESC";
        var result = await _db.QueryAsync<DeceasedInfoRow>(sql, ct, new object[] { cards });
        if (result.IsFailure)
            return Result.Failure<Dictionary<string, DeceasedInfo>>(result.ErrorCode!, result.Message!);

        foreach (var row in result.Value ?? new List<DeceasedInfoRow>())
        {
            if (string.IsNullOrEmpty(row.HeadIdCard)) continue;
            if (!map.TryGetValue(row.HeadIdCard!, out var info))
            {
                // 首条（最近一次死亡）的原家庭人口作为基准；多条死亡合并姓名
                info = new DeceasedInfo { OldFamilySize = row.OldFamilySize };
                map[row.HeadIdCard!] = info;
            }
            if (!string.IsNullOrEmpty(row.DeceasedName)
                && !info.Names.Split('、', StringSplitOptions.RemoveEmptyEntries).Contains(row.DeceasedName, StringComparer.Ordinal))
            {
                if (info.Names.Length > 0) info.Names += "、";
                info.Names += row.DeceasedName;
            }
        }
        return Result.Success(map);
    }

    private class DeceasedInfoRow
    {
        public string? HeadIdCard { get; set; }
        public string? DeceasedName { get; set; }
        public int OldFamilySize { get; set; }
        public DateTime? ChangeDate { get; set; }
    }

    /// <summary>
    /// 分类施保金减发（两个数据源，成员级/户级混合）：
    /// ① 低保导入库：农村/城市低保导入表 person_classified_amount&gt;0 的户，户内本月满 18 周岁成员
    ///    （含户主）每人一行——即 18 周岁生日落在本月自然月 [本月1日, 下月1日) 的成员，
    ///    享受日期=纳入时间（imported_at），减发金额=人员分类施保金额，原/现分类施保金=0。
    /// ② 变更链分类施保减发（nc_biz_change_records，change_type=ClassifiedSubsidyReduce/ClassifiedSubsidyAdd，
    ///    挂旧档）：changed_at 落在本月 B 线周期（与保障金增减发同口径）；户主/地址/类别/原现户月取旧档，
    ///    减发成员与理由取链主变更记录，原/现分类施保取记录 old/new_guarantee_amount。
    ///
    /// 【两表各自反映自身口径】② 不再按"该链是否有保障金变更登记"做互斥排除：只要发生分类施保减发
    /// 就进本表（本表回答"本月哪些人分类施保减发了"）；同一链若同时有保障金变更登记，仍照常在
    /// 「保障金增发/减发表」出行并在其理由列注明分类施保 原→现（该表回答"本月保障金增减发"）。
    /// 两表金额口径不同、各自完整，汇总分类施保减发合计只取本表，不得再叠加增减发表的分类施保文字。
    ///
    /// 【整户退出不出行（2026-10 业务确认）】链的新分类（new_classification → 新档 → 旧档兜底）属停保族
    /// （收入超标/不符合认定条件）时本表不出行——该对象已在「退出对象兜底情况纠治表/停保」体现，
    /// 避免一次退出两张表重复统计（张彦亮 98/99 实测：经济复核收入超标退出）。其余链（户主死亡渐退、
    /// 成员变更、经济复核降档/同类复核）正常出行。
    /// </summary>
    public async Task<Result<List<MonthlyShiBaoRow>>> GetShiBaoReductionRowsAsync(int year, int month, CancellationToken ct = default)
    {
        var monthStart = new DateTime(year, month, 1);
        var monthEnd = monthStart.AddMonths(1); // 下月1号，不在本区间内
        var monthLast = monthEnd.AddDays(-1);    // 本月末日

        var sql = @"SELECT '农保' AS category, applicant_name, applicant_id_card,
                            member_names, member_id_cards,
                            COALESCE(person_classified_amount, 0) AS person_classified_amount,
                            COALESCE(monthly_guarantee_amount, 0) AS monthly_guarantee_amount,
                            address, district, street, community,
                            TO_CHAR(imported_at, 'YYYY-MM-DD') AS imported_date,
                            TRUE AS is_rural
                     FROM nc_biz_rural_subsistence_families
                     WHERE person_classified_amount > 0
                     UNION ALL
                     SELECT '城保' AS category, applicant_name, applicant_id_card,
                            member_names, member_id_cards,
                            COALESCE(person_classified_amount, 0) AS person_classified_amount,
                            COALESCE(monthly_guarantee_amount, 0) AS monthly_guarantee_amount,
                            address, district, street, community,
                            TO_CHAR(imported_at, 'YYYY-MM-DD') AS imported_date,
                            FALSE AS is_rural
                     FROM nc_biz_urban_subsistence_families
                     WHERE person_classified_amount > 0";
        var result = await _db.QueryAsync<ShiBaoFamilyRow>(sql, ct);
        if (result.IsFailure)
            return Result.Failure<List<MonthlyShiBaoRow>>(result.ErrorCode!, result.Message!);

        var rows = new List<MonthlyShiBaoRow>();
        var families = result.Value ?? new List<ShiBaoFamilyRow>();

        // ② 变更链分类施保减发（B 线周期内 changed_at，与保障金增减发同口径；不按保障金变更登记互斥，见方法注释）
        var cycleResult = await GetCycleRangeAsync(year, month, ct);
        if (cycleResult.IsFailure)
            return Result.Failure<List<MonthlyShiBaoRow>>(cycleResult.ErrorCode!, cycleResult.Message!);
        var cycle = cycleResult.Value;

        var reduceSql = @"SELECT cr.id, cr.change_date, cr.changed_at, a.id AS application_id, cr.new_application_id,
                                 cr.old_guarantee_amount, cr.new_guarantee_amount,
                                 cr.old_classification, cr.new_classification, cr.change_reason,
                                 a.applicant_name, a.applicant_id_card, a.classification_result, a.hukou_type,
                                 a.address, a.district, a.town, a.community,
                                 a.household_monthly_guarantee_amount AS old_monthly,
                                 n.household_monthly_guarantee_amount AS new_monthly,
                                 n.classification_result AS new_classification_result,
                                 d.member_name AS deceased_name,
                                 main.change_reason_type AS main_reason_type,
                                 main.change_reason AS main_reason,
                                 main.remove_members AS remove_members,
                                 main.remove_reasons AS remove_reasons,
                                 old_snap.snapshot_json AS old_snapshot_json
                          FROM nc_biz_change_records cr
                          JOIN nc_biz_applications a ON a.id = cr.application_id AND a.deleted_at IS NULL
                          LEFT JOIN nc_biz_applications n ON n.id = cr.new_application_id AND n.deleted_at IS NULL
                          LEFT JOIN LATERAL (
                              SELECT member_name FROM nc_biz_death_records d
                              WHERE d.application_id = cr.application_id AND d.is_household_head
                                AND (cr.new_application_id IS NULL OR d.new_application_id = cr.new_application_id)
                              ORDER BY d.id DESC LIMIT 1
                          ) d ON TRUE
                          -- 链主变更记录（经济复核/户主死亡/成员变更/跨大类转入）：理由与减发成员的权威来源。
                          -- 分类施保减除/分类施保变更只是附属记录（change_reason_type 无原因语义），不能当理由；
                          -- 主记录取链上 id 最大一条（同链多条时以最近动作为准）。
                          LEFT JOIN LATERAL (
                              SELECT m.change_reason_type, m.change_reason,
                                     (SELECT string_agg(DISTINCT dd.field_label, '、' ORDER BY dd.field_label)
                                        FROM nc_biz_change_details dd
                                       WHERE dd.change_id = m.id
                                         AND dd.field_name IN ('MemberRemove','MemberDeath')
                                         AND dd.field_label IS NOT NULL AND dd.field_label <> '') AS remove_members,
                                     (SELECT string_agg(DISTINCT split_part(dd.new_value, '|', 1), '、'
                                                       ORDER BY split_part(dd.new_value, '|', 1))
                                        FROM nc_biz_change_details dd
                                       WHERE dd.change_id = m.id
                                         AND dd.field_name IN ('MemberRemove','MemberDeath')
                                         AND split_part(dd.new_value, '|', 1) <> '') AS remove_reasons
                              FROM nc_biz_change_records m
                              WHERE m.deleted_at IS NULL
                                AND m.change_reason_type = ANY($4::text[])
                                AND (m.application_id IN (cr.application_id, cr.new_application_id)
                                     OR (cr.new_application_id IS NOT NULL
                                         AND m.new_application_id = cr.new_application_id))
                              ORDER BY m.id DESC
                              LIMIT 1
                          ) main ON TRUE
                          -- 链上 Before 快照的户月口径旧值：旧档在停旧建新后可能被判定覆写为 0，
                          -- 快照才含真旧值（缺则回退旧档当前值，历史显示不变）
                          LEFT JOIN LATERAL (
                              SELECT s.snapshot_data::text AS snapshot_json
                              FROM nc_biz_change_snapshots s
                              JOIN nc_biz_change_records c2 ON c2.id = s.change_id
                              WHERE s.snapshot_type = 'Before'
                                AND s.snapshot_data ->> 'OldHouseholdMonthlyGuaranteeAmount' IS NOT NULL
                                AND (c2.application_id IN (cr.application_id, cr.new_application_id)
                                     OR (cr.new_application_id IS NOT NULL
                                         AND c2.new_application_id = cr.new_application_id))
                              ORDER BY s.change_id DESC
                              LIMIT 1
                          ) old_snap ON TRUE
                          WHERE cr.change_type = ANY($1::text[])
                            AND cr.deleted_at IS NULL
                            AND cr.old_guarantee_amount > cr.new_guarantee_amount
                            AND cr.changed_at >= $2 AND cr.changed_at < $3
                            -- 整户退出（新分类属停保族：收入超标/不符合认定条件）不进本表：
                            -- 停保事件由「退出对象兜底情况纠治表/停保」承载，两张表同出即重复统计
                            AND COALESCE(NULLIF(cr.new_classification, ''),
                                         COALESCE(n.classification_result, ''),
                                         a.classification_result, '') <> ALL($5::text[])
                          ORDER BY cr.id";
        var reduceResult = await _db.QueryAsync<ShiBaoReduceRow>(reduceSql, ct,
            new object[]
            {
                new string[]
                {
                    DictionaryConstants.ChangeType.CLASSIFIED_SUBSIDY_REDUCE,
                    DictionaryConstants.ChangeType.CLASSIFIED_SUBSIDY_ADD
                },
                cycle.Start,
                cycle.End,
                ShiBaoDecreaseMainReasonTypes,
                ClassificationConstants.StopCategoryCodes
            });
        if (reduceResult.IsFailure)
            return Result.Failure<List<MonthlyShiBaoRow>>(reduceResult.ErrorCode!, reduceResult.Message!);
        var reduceRows = reduceResult.Value ?? new List<ShiBaoReduceRow>();
        // 真实死亡记录（姓名 + 实际死亡日期）：按变更链旧/新档批量读取，成员变更中的死亡也有日期可印
        var shiBaoDeathResult = await LoadDecreaseDeathRecordsAsync(
            reduceRows.SelectMany(r => new[] { r.ApplicationId, r.NewApplicationId }), ct);
        if (shiBaoDeathResult.IsFailure)
            return Result.Failure<List<MonthlyShiBaoRow>>(shiBaoDeathResult.ErrorCode!, shiBaoDeathResult.Message!);
        var shiBaoDeathRecords = shiBaoDeathResult.Value ?? new List<DecreaseDeathRecord>();

        // 初次享受日期统一：导入库建档户取纳入时间、其余取首次审批时间（LoadApprovalDateMapAsync），与停保/增减发/自然减员同口径
        var dateMapResult = await LoadApprovalDateMapAsync(
            families.Select(f => f.ApplicantIdCard).Concat(reduceRows.Select(r => r.ApplicantIdCard)), ct);
        if (dateMapResult.IsFailure)
            return Result.Failure<List<MonthlyShiBaoRow>>(dateMapResult.ErrorCode!, dateMapResult.Message!);
        var dateMap = dateMapResult.Value;

        foreach (var fam in families)
        {
            foreach (var member in ParseShiBaoMembers(fam))
            {
                var birth = IdCardValidator.ExtractBirthDate(member.IdCard);
                if (birth == null) continue;
                var eighteen = birth.Value.AddYears(18);
                if (eighteen < monthStart || eighteen >= monthEnd) continue;

                var enjoy = dateMap.TryGetValue(fam.ApplicantIdCard ?? "", out var dt)
                    ? dt
                    : monthLast.ToString("yyyy-MM-dd");

                rows.Add(new MonthlyShiBaoRow
                {
                    HeadName = fam.ApplicantName ?? "",
                    MemberName = member.Name,
                    Address = JoinFullAddress(fam.District, fam.Street ?? fam.Town, fam.Community, fam.Address),
                    Category = fam.Category ?? "",
                    EnjoyDate = enjoy,
                    OriginalAmount = fam.MonthlyGuaranteeAmount.ToString("F2"),
                    OriginalClassified = "0.00",
                    Reason = "本月满18周岁",
                    DecreaseAmount = fam.PersonClassifiedAmount.ToString("F2"),
                    CurrentAmount = fam.MonthlyGuaranteeAmount.ToString("F2"),
                    CurrentClassified = "0.00",
                    IsRural = fam.IsRural
                });
            }
        }

        // ② 减发行装配：户主=旧档户主（樊万河户），减发成员/理由=链主变更记录（死亡记录 / 减员明细），
        //    低保金原值优先取链上 Before 快照（旧档可能被复核覆写为 0），现值取新档户月（无新档回退旧值），
        //    分类施保原/现=记录 old/new_guarantee_amount，类别=变更前分类
        foreach (var red in reduceRows)
        {
            var enjoy = dateMap.TryGetValue(red.ApplicantIdCard ?? "", out var rdt)
                ? rdt
                : monthLast.ToString("yyyy-MM-dd");

            var oldMonthly = ParseHouseholdAmountSnapshot(red.OldSnapshotJson)?.OldHouseholdMonthly ?? red.OldMonthly;
            var oldCode = !string.IsNullOrEmpty(red.OldClassification) ? red.OldClassification! : red.ClassificationResult ?? "";
            // 旧分类为空时按旧档户籍兜底判断城乡，避免缺分类的低保对象一律落到城保
            var isRural = ClassificationConstants.IsCodeRural(oldCode)
                || (string.IsNullOrEmpty(oldCode) && ClassificationConstants.HukouType.IsHukouRural(red.HukouType ?? ""));
            var category = string.IsNullOrEmpty(oldCode) || ClassificationConstants.IsCodeSubsistence(oldCode)
                ? FormatSubsistenceCategoryLabel(isRural)
                : ClassificationConstants.ConvertToMajorCategoryName(oldCode);
            var rowDeathRecords = PickDecreaseDeathRecords(
                red.ApplicationId, red.NewApplicationId, red.ChangedAt, red.ChangeDate,
                red.MainReasonType, red.MainReason ?? red.ChangeReason, shiBaoDeathRecords);

            rows.Add(new MonthlyShiBaoRow
            {
                HeadName = red.ApplicantName ?? "",
                MemberName = BuildShiBaoReduceMember(red),
                Address = JoinFullAddress(red.District, red.Town, red.Community, red.Address),
                Category = category,
                EnjoyDate = enjoy,
                OriginalAmount = oldMonthly.ToString("F2"),
                OriginalClassified = red.OldGuaranteeAmount.ToString("F2"),
                Reason = MapShiBaoDecreaseReason(red, rowDeathRecords),
                DecreaseAmount = (red.OldGuaranteeAmount - red.NewGuaranteeAmount).ToString("F2"),
                CurrentAmount = (red.NewMonthly ?? red.OldMonthly).ToString("F2"),
                CurrentClassified = red.NewGuaranteeAmount.ToString("F2"),
                IsRural = isRural
            });
        }

        return Result.Success(rows);
    }

    /// <summary>低保对象类别文案：按城乡写农保/城保（非低保对象另保留原大类文案）</summary>
    private const string RuralCategoryLabel = "农保";
    private const string UrbanCategoryLabel = "城保";

    private static string FormatSubsistenceCategoryLabel(bool isRural)
        => isRural ? RuralCategoryLabel : UrbanCategoryLabel;

    /// <summary>保障金减发表关联的死亡记录（真实死亡日期，不取变更日期）</summary>
    private sealed class DecreaseDeathRecord
    {
        public long ApplicationId { get; set; }
        public long? NewApplicationId { get; set; }
        public string? MemberName { get; set; }
        public DateTime? DeathDate { get; set; }
        public DateTime? CreatedAt { get; set; }
    }

    /// <summary>按变更行关联的旧/新档申请ID批量读取死亡记录（姓名 + 实际死亡日期），不在循环内逐行查库。</summary>
    private async Task<Result<List<DecreaseDeathRecord>>> LoadDecreaseDeathRecordsAsync(
        IEnumerable<long?> applicationIds, CancellationToken ct = default)
    {
        var ids = (applicationIds ?? Enumerable.Empty<long?>())
            .Where(id => id.HasValue && id.Value > 0)
            .Select(id => id!.Value)
            .Distinct()
            .ToArray();
        if (ids.Length == 0)
            return Result.Success(new List<DecreaseDeathRecord>());

        var sql = @"SELECT d.application_id, d.new_application_id, d.member_name, d.death_date, d.created_at
                    FROM nc_biz_death_records d
                    WHERE d.application_id = ANY($1::bigint[]) OR d.new_application_id = ANY($1::bigint[])
                    ORDER BY d.death_date, d.id";
        var result = await _db.QueryAsync<DecreaseDeathRecord>(sql, ct, ids);
        if (result.IsFailure)
            return Result.Failure<List<DecreaseDeathRecord>>(result.ErrorCode!, result.Message!);
        return Result.Success(result.Value ?? new List<DecreaseDeathRecord>());
    }

    /// <summary>
    /// 取本次变更链对应的死亡记录：优先新档 new_application_id 精确匹配；
    /// 其次按旧档匹配且死亡记录创建时间与本次变更写入时间同一事件（同事务或 5 分钟内），
    /// 避免把该户往年死亡记录误挂到本次减发行上。
    /// </summary>
    private static List<DecreaseDeathRecord> PickDecreaseDeathRecords(
        long? applicationId,
        long? newApplicationId,
        DateTime? changedAt,
        DateTime? changeDate,
        string? reasonType,
        string? changeReason,
        IReadOnlyList<DecreaseDeathRecord> all)
    {
        if (all.Count == 0) return new List<DecreaseDeathRecord>();

        if (newApplicationId is > 0)
        {
            var linked = all.Where(d => d.NewApplicationId == newApplicationId).ToList();
            if (linked.Count > 0) return DedupDecreaseDeathRecords(linked);
        }
        if (applicationId is not > 0) return new List<DecreaseDeathRecord>();

        var oldLinked = all.Where(d => d.ApplicationId == applicationId).ToList();
        if (oldLinked.Count == 0) return new List<DecreaseDeathRecord>();

        var anchor = changedAt ?? changeDate;
        if (anchor.HasValue)
        {
            var near = oldLinked
                .Where(d => d.CreatedAt.HasValue
                    && global::System.Math.Abs((d.CreatedAt.Value - anchor.Value).TotalMinutes) <= 5)
                .ToList();
            if (near.Count > 0) return DedupDecreaseDeathRecords(near);
        }

        var typeText = reasonType ?? string.Empty;
        var raw = changeReason ?? string.Empty;
        var isDeathHint = string.Equals(typeText, ChangeReasonTypeConstants.HeadDeceased, StringComparison.Ordinal)
            || raw.Contains("死亡", StringComparison.Ordinal);
        if (!isDeathHint) return new List<DecreaseDeathRecord>();

        // 明确死亡类型但无同事务时间戳（历史数据）：取与本次变更时间最接近的旧档死亡记录
        var closest = oldLinked
            .OrderBy(d => anchor.HasValue && d.CreatedAt.HasValue
                ? global::System.Math.Abs((d.CreatedAt.Value - anchor.Value).TotalMinutes)
                : double.MaxValue)
            .ThenByDescending(d => d.DeathDate)
            .First();
        var matched = oldLinked
            .Where(d => d.CreatedAt == closest.CreatedAt && d.DeathDate == closest.DeathDate)
            .ToList();
        return DedupDecreaseDeathRecords(matched.Count > 0 ? matched : new List<DecreaseDeathRecord> { closest });
    }

    private static List<DecreaseDeathRecord> DedupDecreaseDeathRecords(IEnumerable<DecreaseDeathRecord> records)
        => records
            .GroupBy(d => new { Name = (d.MemberName ?? string.Empty).Trim(), Date = d.DeathDate?.Date })
            .Select(g => g.OrderByDescending(d => d.DeathDate).First())
            .ToList();

    /// <summary>人员死亡格式：人员死亡：XXX于2026年12月18日死亡（多人按顿号拼接）。</summary>
    private static string FormatDecreaseDeathReason(
        IReadOnlyList<DecreaseDeathRecord> deathRecords,
        DeceasedInfo? snapshotDeceased,
        DateTime? fallbackDate)
    {
        var parts = new List<string>();
        foreach (var d in deathRecords.OrderBy(x => x.DeathDate ?? DateTime.MaxValue))
        {
            var name = (d.MemberName ?? string.Empty).Trim();
            var date = d.DeathDate?.ToString("yyyy年M月d日");
            var text = name.Length > 0
                ? (date != null ? $"{name}于{date}死亡" : $"{name}死亡")
                : (date != null ? $"{date}死亡" : string.Empty);
            if (text.Length > 0 && !parts.Contains(text)) parts.Add(text);
        }
        if (parts.Count == 0 && snapshotDeceased != null && !string.IsNullOrWhiteSpace(snapshotDeceased.Names))
        {
            var date = fallbackDate?.ToString("yyyy年M月d日");
            foreach (var name in snapshotDeceased.Names.Split('、', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var text = date != null ? $"{name}于{date}死亡" : $"{name}死亡";
                if (!parts.Contains(text)) parts.Add(text);
            }
        }
        return parts.Count > 0 ? $"人员死亡：{string.Join("、", parts)}" : "人员死亡";
    }

    /// <summary>
    /// 保障金减发表理由：有真实死亡记录时统一输出「人员死亡：XXX于YYYY年M月D日死亡」，
    /// 成员变更流程中的死亡同样按死亡输出；非死亡只保留简短原因类型，不输出完整登记说明。
    /// </summary>
    private static string ResolveDecreaseReason(
        AmountChangeRow item,
        bool isRegistration,
        IReadOnlyList<DecreaseDeathRecord> deathRecords,
        DeceasedInfo? snapshotDeceased)
    {
        var changeType = item.ChangeReasonType ?? string.Empty;
        var raw = item.ChangeReason ?? string.Empty;

        // 真实死亡记录优先：成员变更里的“人员死亡”也按死亡输出，不再被当成普通成员变更
        if (deathRecords.Count > 0)
        {
            return FormatDecreaseDeathReason(deathRecords, snapshotDeceased, item.ChangeDate);
        }
        if (string.Equals(changeType, ChangeReasonTypeConstants.HeadDeceased, StringComparison.Ordinal)
            || raw.Contains("死亡", StringComparison.Ordinal))
        {
            return FormatDecreaseDeathReason(Array.Empty<DecreaseDeathRecord>(), snapshotDeceased, item.ChangeDate);
        }
        if (string.Equals(changeType, ChangeReasonTypeConstants.EconomicReview, StringComparison.Ordinal))
        {
            return "收入增加";
        }
        if (string.Equals(changeType, ChangeReasonTypeConstants.MemberChange, StringComparison.Ordinal))
        {
            return "成员变更";
        }
        if (raw.Contains("经济复核", StringComparison.Ordinal))
        {
            return "收入增加";
        }
        if (raw.Contains("成员变更", StringComparison.Ordinal))
        {
            return "成员变更";
        }
        if (isRegistration)
        {
            // 登记记录未命中上述分支（如其他调整原因）：仅写简短类别，不输出整段登记说明
            return "保障金调整";
        }
        if (!string.IsNullOrWhiteSpace(changeType))
        {
            return changeType.Trim();
        }

        raw = raw.Replace("\r", " ").Replace("\n", " ").Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }
        return raw.Length <= 20 ? raw : $"{raw[..20]}…";
    }

    /// <summary>
    /// 理由/成员映射的链主变更原因类型（分类施保减除/分类施保变更/保障金变更登记为附属记录，不入此列）。
    /// </summary>
    private static readonly string[] ShiBaoDecreaseMainReasonTypes =
    {
        ChangeReasonTypeConstants.EconomicReview,
        ChangeReasonTypeConstants.HeadDeceased,
        ChangeReasonTypeConstants.MemberChange,
        ChangeReasonTypeConstants.CrossCategoryTransfer
    };

    /// <summary>
    /// 施保金减发表「减发分类施保理由」：有真实死亡记录时统一输出「人员死亡：XXX于YYYY年M月D日死亡」，
    /// 成员变更流程中的死亡同样按死亡输出；其余按链主变更记录 reason_type 映射：
    /// 经济复核→「经济复核转{新大类}」/同类「经济复核」；成员变更（非死亡）→「成员变更（减员理由）」；
    /// 跨大类转入→「转入{新大类}」；主记录缺失时回退变更原因原文（截断），再兜底「分类施保减发」。
    /// </summary>
    private static string MapShiBaoDecreaseReason(ShiBaoReduceRow red, IReadOnlyList<DecreaseDeathRecord> deathRecords)
    {
        if (deathRecords.Count > 0)
        {
            return FormatDecreaseDeathReason(deathRecords, null, null);
        }

        var oldCode = !string.IsNullOrEmpty(red.OldClassification) ? red.OldClassification! : red.ClassificationResult ?? "";
        var newCode = !string.IsNullOrEmpty(red.NewClassification)
            ? red.NewClassification!
            : red.NewClassificationResult ?? "";

        switch (red.MainReasonType)
        {
            case ChangeReasonTypeConstants.HeadDeceased:
                return FormatDecreaseDeathReason(
                    Array.Empty<DecreaseDeathRecord>(),
                    new DeceasedInfo { Names = red.DeceasedName ?? string.Empty },
                    null);
            case ChangeReasonTypeConstants.EconomicReview:
                // 整户退出（收入超标等）已被取数排除，此处只可能是降档（低保→低保边缘）或同类复核
                return string.IsNullOrEmpty(newCode) || string.Equals(newCode, oldCode, StringComparison.Ordinal)
                    ? "经济复核"
                    : $"经济复核转{ClassificationConstants.ConvertToMajorCategoryName(newCode)}";
            case ChangeReasonTypeConstants.MemberChange:
                if (!string.IsNullOrEmpty(red.RemoveReasons)
                    && red.RemoveReasons.Contains("死亡", StringComparison.Ordinal))
                {
                    var fallbackNames = !string.IsNullOrWhiteSpace(red.RemoveMembers)
                        ? red.RemoveMembers!
                        : red.DeceasedName ?? string.Empty;
                    return FormatDecreaseDeathReason(
                        Array.Empty<DecreaseDeathRecord>(),
                        new DeceasedInfo { Names = fallbackNames },
                        null);
                }
                return string.IsNullOrEmpty(red.RemoveReasons)
                    ? "成员变更"
                    : $"成员变更（{red.RemoveReasons}）";
            case ChangeReasonTypeConstants.CrossCategoryTransfer:
                return string.IsNullOrEmpty(newCode) || string.Equals(newCode, oldCode, StringComparison.Ordinal)
                    ? "跨大类转入"
                    : $"转入{ClassificationConstants.ConvertToMajorCategoryName(newCode)}";
        }

        var fallback = !string.IsNullOrEmpty(red.MainReason) ? red.MainReason : red.ChangeReason;
        if (string.IsNullOrWhiteSpace(fallback))
            return "分类施保减发";
        fallback = fallback.Replace("\r", " ").Replace("\n", " ").Trim();
        return fallback.Length <= 40 ? fallback : $"{fallback[..40]}…";
    }

    /// <summary>
    /// 施保金减发表「减发成员」：成员变更链取变更明细的被减成员（梁佳宁、张微）；
    /// 户主死亡链取死亡记录户主姓名；其余（经济复核等）减发的是旧档户主本人。
    /// </summary>
    private static string BuildShiBaoReduceMember(ShiBaoReduceRow red)
    {
        if (string.Equals(red.MainReasonType, ChangeReasonTypeConstants.MemberChange, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(red.RemoveMembers))
            return red.RemoveMembers!;

        return string.IsNullOrEmpty(red.DeceasedName) ? red.ApplicantName ?? "" : red.DeceasedName!;
    }

}