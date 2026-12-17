using NewCosmos.Constants;
using NewCosmos.Models.Results;
using NewCosmos.Services.Core;
using NewCosmos.Services.Database;
using System.Collections.Concurrent;

namespace NewCosmos.Services.Domain.ElderlyBenefits;

/// <summary>
/// 普惠高龄身份判类服务：读取低保/低保边缘/特困/低收入导入库数据，按身份证比对人员身份。
/// </summary>
public class ElderlyCategoryService : BaseService
{
    protected override string ServiceName => "ElderlyCategoryService";

    private readonly IDatabaseService _db;

    /// <summary>
    /// 表存在性进程内缓存（Singleton 服务持有静态不可变语义缓存，符合 AGENTS §6.3）：
    /// 表不会在运行时消失，原实现每 match 5 次 information_schema 查询 × 每人调用
    /// → 1000 人 = 10,000 次往返（首页"高龄身份升级自检"后台任务路径）。
    /// </summary>
    private static readonly ConcurrentDictionary<string, bool> TableExistsCache = new(StringComparer.Ordinal);

    public ElderlyCategoryService(IDatabaseService db, ILoggerService logger) : base(logger)
    {
        _db = db;
    }

    /// <summary>
    /// 按身份证比对导入库，返回身份结果（IdentityFlag + 命中来源表）。
    /// 2026-11 性能收口：① 表存在性进程缓存（首查后免查）；② 5 表探测合并为一条
    /// UNION ALL 批查（按优先级 MIN(prio) 取首个命中），单人往返 10 次 → 1~2 次。
    /// </summary>
    public async Task<Result<ElderlyIdentityResult>> MatchIdentityAsync(string idCard, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idCard))
            return Result.Failure<ElderlyIdentityResult>(ErrorCodes.VALIDATION_FAILED, "身份证号不能为空");

        // 命中优先级：低保对象（城乡）> 低保边缘 > 特困 > 低收入；任一命中即返回。
        // 生效月：各库表「起始月份」列口径不一（varchar '2017-10' / date / timestamp），
        // 统一用 substring(x::text, 1, 7) 截成 yyyy-MM，由 NormalizeMonth 归一（非法值按未知处理）。
        // 导入库的起始月列（first_receive_month/include_month/admission_month）本身即「首次发放月」，
        // 待遇已在该月生效，**不再 +1 个月**；仅申请库（nc_biz_applications）按审批次月换算。
        // [SQL 白名单背书] probes 为本方法内硬编码常量表名与列表达式（无外部输入），UNION ALL 片段
        // 拼接仅由该常量数组生成（check_standards.ps1 SQL1 豁免 unionParts）。
        var probes = new (string Table, string Flag, int Prio, string MonthExpr)[]
        {
            ("nc_biz_urban_subsistence_persons", ElderlyBenefitConstants.IdentityLowSubsidy, 1,
                MonthText("first_receive_month", "enrollment_date")),
            ("nc_biz_rural_subsistence_persons", ElderlyBenefitConstants.IdentityLowSubsidy, 2,
                MonthText("first_receive_month", "enrollment_date")),
            ("nc_biz_low_income_edge_persons", ElderlyBenefitConstants.IdentityLowIncomeEdge, 3,
                MonthText("include_month")),
            ("nc_biz_destitute_persons", ElderlyBenefitConstants.IdentityDestitute, 4,
                MonthText("first_receive_month", "enrollment_date")),
            ("nc_biz_low_income_persons", ElderlyBenefitConstants.IdentityLowIncome, 5,
                MonthText("admission_month", "enrollment_date"))
        };

        var tableToFlag = new Dictionary<int, (string Table, string Flag)>(probes.Length);
        var unionParts = new List<string>();
        foreach (var (table, flag, prio, monthExpr) in probes)
        {
            if (!await TableExistsAsync(table, ct)) continue;
            tableToFlag[prio] = (table, flag);
            unionParts.Add($"SELECT {prio} AS prio, {monthExpr} AS eff_month FROM {table} WHERE id_card = $1");
        }

        if (unionParts.Count > 0)
        {
            // 按优先级取首个命中行，同时带出该行的生效月（prio=0 表示无命中）。
            // [SQL 白名单背书] unionSql 仅由上方硬编码 probes 常量数组生成（无外部输入）；
            // 元组列序 = SELECT 列序（prio, eff_month），符合 TupleRowMapper 位置映射约定。
            var unionSql = string.Join(" UNION ALL ", unionParts);
            var sql = $"SELECT prio, eff_month FROM ({unionSql}) p ORDER BY prio LIMIT 1";
            var result = await _db.QueryAsync<(long Prio, string? EffMonth)>(sql, ct, idCard);
            if (result.IsFailure)
            {
                LogError($"导入库身份比对失败: {result.ErrorCode} {result.Message}");
                return Result.Failure<ElderlyIdentityResult>(
                    result.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                    $"导入库身份比对失败: {result.Message}");
            }
            var hit = result.Value is { Count: > 0 } ? result.Value[0] : default;
            if (hit.Prio > 0 && tableToFlag.TryGetValue((int)hit.Prio, out var hitTarget))
            {
                LogDebug($"身份证命中导入库: {hitTarget.Table}");
                return Result.Success(new ElderlyIdentityResult(hitTarget.Flag, hitTarget.Table, NormalizeMonth(hit.EffMonth)));
            }
        }

        // 未命中导入台账 → 扩展查低保申请库（nc_biz_applications）：
        // 身份证为已审批(Approved)档案的户主或家庭成员即按分类识别身份（低保>低保边缘>特困，刚性支出不算）。
        var appIdentityResult = await MatchApplicationIdentityAsync(idCard, ct);
        if (appIdentityResult.IsFailure)
            return Result.Failure<ElderlyIdentityResult>(appIdentityResult.ErrorCode!, appIdentityResult.Message!);
        if (appIdentityResult.Value != null)
            return Result.Success(appIdentityResult.Value);

        return Result.Success(new ElderlyIdentityResult(ElderlyBenefitConstants.IdentityNone, string.Empty));
    }

    /// <summary>
    /// 从低保申请库（nc_biz_applications）识别身份：已审批档案的户主或家庭成员按 classification_result 映射。
    /// 优先级：最低生活保障 > 低保边缘 > 特困（刚性支出等不视为高身份）；未命中返回 null。
    /// </summary>
    private async Task<Result<ElderlyIdentityResult?>> MatchApplicationIdentityAsync(string idCard, CancellationToken ct)
    {
        try
        {
            // 生效月 = 首次审批**次月**（低收入待遇自审批次月起发放，高龄高补贴档同步自次月适用）；
            // first_approved_at 为空（历史脏数据）时退级建档月，同样取次月；
            // 两者皆空则返回 NULL（= 未知生效月，补发按旧行为全区间判档）。
            const string sql = @"
                SELECT a.classification_result,
                       COALESCE(to_char(a.first_approved_at + INTERVAL '1 month', 'YYYY-MM'),
                                to_char(a.created_at + INTERVAL '1 month', 'YYYY-MM')) AS eff_month
                FROM nc_biz_applications a
                WHERE a.deleted_at IS NULL AND a.status = $2
                  AND (a.applicant_id_card = $1
                       OR EXISTS (SELECT 1 FROM nc_biz_family_members fm
                                  WHERE fm.application_id = a.id AND fm.id_card = $1 AND fm.deleted_at IS NULL))
                  AND a.classification_result IS NOT NULL
                ORDER BY a.updated_at DESC
                LIMIT 5";
            var result = await _db.QueryAsync<(string? Classification, string? EffMonth)>(sql, ct, idCard, ApplicationStatusCodes.APPROVED);
            if (result.IsFailure)
            {
                LogError($"申请库身份比对失败: {result.ErrorCode} {result.Message}");
                return Result.Failure<ElderlyIdentityResult?>(
                    result.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                    $"申请库身份比对失败: {result.Message}");
            }
            if (result.Value == null || result.Value.Count == 0)
                return Result.Success<ElderlyIdentityResult?>(null);

            foreach (var row in result.Value)
            {
                var code = row.Classification ?? string.Empty;
                if (ClassificationConstants.IsCodeSubsistence(code))
                    return Result.Success<ElderlyIdentityResult?>(
                        new ElderlyIdentityResult(ElderlyBenefitConstants.IdentityLowSubsidy, "nc_biz_applications", NormalizeMonth(row.EffMonth)));
            }
            foreach (var row in result.Value)
            {
                var code = row.Classification ?? string.Empty;
                if (ClassificationConstants.IsCodeLowIncome(code))
                    return Result.Success<ElderlyIdentityResult?>(
                        new ElderlyIdentityResult(ElderlyBenefitConstants.IdentityLowIncomeEdge, "nc_biz_applications", NormalizeMonth(row.EffMonth)));
            }
            foreach (var row in result.Value)
            {
                var code = row.Classification ?? string.Empty;
                if (ClassificationConstants.IsCodeDestitute(code))
                    return Result.Success<ElderlyIdentityResult?>(
                        new ElderlyIdentityResult(ElderlyBenefitConstants.IdentityDestitute, "nc_biz_applications", NormalizeMonth(row.EffMonth)));
            }
            return Result.Success<ElderlyIdentityResult?>(null);
        }
        catch (Exception ex)
        {
            LogError($"申请库身份比对异常: {ex.Message}");
            return Result.FromException<ElderlyIdentityResult?>(ex);
        }
    }

    /// <summary>
    /// 月份列表达式（常量列名，无外部输入）：主列取前 7 位 yyyy-MM，空串/NULL 退级到回退列。
    /// varchar '2017-10' 与 date/timestamp '2017-10-05 …' 经 ::text 截取后口径一致。
    /// </summary>
    private static string MonthText(string primary, string? fallback = null)
    {
        var primaryExpr = $"substring(NULLIF({primary}::text, '') from 1 for 7)";
        return fallback is null
            ? primaryExpr
            : $"COALESCE({primaryExpr}, substring(NULLIF({fallback}::text, '') from 1 for 7))";
    }

    /// <summary>归一化生效月：yyyy-MM 才保留，其余（空串/NULL/格式异常）按未知处理返回空串。</summary>
    private static string NormalizeMonth(string? month)
    {
        if (string.IsNullOrWhiteSpace(month)) return string.Empty;
        var trimmed = month.Trim();
        return trimmed.Length == 7 && trimmed[4] == '-' &&
               trimmed[..4].All(char.IsDigit) && trimmed[5..].All(char.IsDigit)
            ? trimmed
            : string.Empty;
    }

    /// <summary>
    /// 检查导入库表是否存在（不存在时跳过，避免查询报错）。
    /// 表存在性进程内缓存：表不会运行时消失，首次查询后免往返。
    /// </summary>
    private async Task<bool> TableExistsAsync(string table, CancellationToken ct)
    {
        if (TableExistsCache.TryGetValue(table, out var cached))
            return cached;

        var sql = "SELECT EXISTS(SELECT 1 FROM information_schema.tables WHERE table_name = $1)";
        var result = await _db.ExecuteScalarAsync(sql, ct, table);
        var exists = result.IsSuccess && Convert.ToBoolean(result.Value);
        TableExistsCache[table] = exists;
        return exists;
    }
}

/// <summary>
/// 身份比对结果
/// </summary>
public class ElderlyIdentityResult
{
    public ElderlyIdentityResult(string identityFlag, string sourceTable, string identityEffectiveMonth = "")
    {
        IdentityFlag = identityFlag;
        SourceTable = sourceTable;
        IdentityEffectiveMonth = identityEffectiveMonth;
    }

    /// <summary>身份比对结果</summary>
    public string IdentityFlag { get; }

    /// <summary>命中导入库表名</summary>
    public string SourceTable { get; }

    /// <summary>
    /// 身份生效月（yyyy-MM，导入库取首次发放月、申请库取首次审批次月）。
    /// 空 = 未知：补发按旧行为全区间按命中身份判档。
    /// </summary>
    public string IdentityEffectiveMonth { get; }
}
