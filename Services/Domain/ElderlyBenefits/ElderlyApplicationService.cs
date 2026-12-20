using NewCosmos.Constants;
using NewCosmos.Helpers;
using NewCosmos.Models.Entities;
using NewCosmos.Models.Results;
using NewCosmos.Services.Core;
using NewCosmos.Services.Database;
using NewCosmos.Services.System;

namespace NewCosmos.Services.Domain.ElderlyBenefits;

/// <summary>
/// 普惠高龄补贴申请服务实现
/// </summary>
public partial class ElderlyApplicationService : BaseService, IElderlyApplicationService
{
    protected override string ServiceName => "ElderlyApplicationService";

    /// <summary>
    /// 46 列全量 INSERT（登记建档/自动草稿两处共用——原实现全文抄两遍，改列只改一处必漏另一处）。
    /// 参数顺序 = 列顺序（$1..$47），created_at/updated_at 由 SQL 自填。
    /// </summary>
    private const string InsertApplicationSql = @"
                INSERT INTO nc_biz_elderly_applications
                (application_no, name, id_card, gender, birth_date, phone,
                 hukou_address, hukou_village,
                 hukou_city_id, hukou_county_id, hukou_town_id, hukou_village_id, hukou_detail_address,
                 family_address, family_city_id, family_county_id, family_town_id, family_village_id, detail_address,
                 bank_name, bank_account, agent_name, agent_relation,
                 agent_receive_name, agent_receive_relation, agent_receive_bank_name, agent_receive_bank_account, agent_receive_reason,
                 issue_start_month, issue_amount,
                 category, identity_flag, identity_source, identity_effective_month, is_category_manual,
                 payback_start_month, payback_end_month, auto_start_month, auto_end_month,
                 payback_months, payback_amount, is_special_case, special_reason, payback_reason,
                 status, apply_date, created_by, created_at, updated_at)
                VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$17,$18,$19,
                        $20,$21,$22,$23,$24,$25,$26,$27,$28,$29,$30,$31,$32,$33,$34,$35,$36,
                        $37,$38,$39,$40,$41,$42,$43,$44,$45,$46,$47,
                        NOW(), NOW())
                RETURNING id";

    private readonly IDatabaseService _db;
    private readonly IStandardConfigService _standardConfigService;
    private readonly ElderlyCategoryService _categoryService;

    public ElderlyApplicationService(
        IDatabaseService db,
        IStandardConfigService standardConfigService,
        ElderlyCategoryService categoryService,
        ILoggerService logger) : base(logger)
    {
        _db = db;
        _standardConfigService = standardConfigService;
        _categoryService = categoryService;
    }

    public async Task<Result<decimal>> GetMonthlyAmountAsync(string category, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(category))
            return Result.Failure<decimal>(ErrorCodes.VALIDATION_FAILED, "类别不能为空");

        var result = await _standardConfigService.GetConfigStandardByTypeAsync(
            ElderlyBenefitConstants.StandardType, category, null, ct);
        if (result.IsFailure || result.Value is null)
            return Result.Failure<decimal>(ErrorCodes.CONFIG_NOT_FOUND, $"未配置类别[{category}]的高龄补贴标准");

        return Result.Success(result.Value.StandardValue);
    }

    /// <summary>
    /// 「未死亡」SQL 条件（低收入流程对已死亡人员豁免高龄核查，2026-10-30）：
    /// 既无死亡登记（nc_biz_death_records）也无未作废死亡申报（nc_biz_death_declarations）才继续核查。
    /// 死亡判定口径 = 登记 ∪ 有效申报，按身份证**全库**匹配（人死与哪户无关）；
    /// 申报一落，「死亡情况说明」联动卡即接管提示，低收入侧不再重复核查高龄状态。
    /// idCardExpr 为代码内写死的身份证列表达式（列名/参数占位，非用户输入），同 ScopeApplicationSql 拼列先例。
    /// </summary>
    private static string NotDeadSql(string idCardExpr) =>
        $@"NOT EXISTS (SELECT 1 FROM nc_biz_death_records d WHERE d.member_id_card = {idCardExpr})
           AND NOT EXISTS (SELECT 1 FROM nc_biz_death_declarations dd
                           WHERE dd.deceased_id_card = {idCardExpr}
                             AND dd.deleted_at IS NULL AND dd.status <> 'Revoked')";

    public async Task<Result<ElderlyEvaluateResult>> EvaluateAsync(string idCard, DateTime applyDate, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idCard))
            return Result.Failure<ElderlyEvaluateResult>(ErrorCodes.VALIDATION_FAILED, "请先填写身份证号码");

        if (!IdCardValidator.IsValid(idCard))
            return Result.Failure<ElderlyEvaluateResult>(ErrorCodes.VALIDATION_FAILED, "身份证号码无效");

        var birthDate = IdCardValidator.ExtractBirthDate(idCard);
        if (birthDate == null)
            return Result.Failure<ElderlyEvaluateResult>(ErrorCodes.VALIDATION_FAILED, "身份证号码无效，无法提取出生日期");

        var gender = IdCardValidator.ExtractGender(idCard) ?? string.Empty;
        var today = DateTime.Today;
        var age = today.Year - birthDate.Value.Year;
        if (birthDate.Value.Date > today.AddYears(-age)) age--;

        if (age < ElderlyBenefitConstants.Threshold80)
            return Result.Failure<ElderlyEvaluateResult>(ErrorCodes.VALIDATION_FAILED, $"当前年龄 {age} 周岁，未达到80周岁享受门槛");

        // 身份比对（仅 80-89 档需要判断高低标准；90+ 不区分身份）
        var identityResult = await _categoryService.MatchIdentityAsync(idCard, ct);
        if (identityResult.IsFailure)
            return Result.Failure<ElderlyEvaluateResult>(identityResult.ErrorCode!, identityResult.Message!);

        var identityFlag = identityResult.Value.IdentityFlag;
        var identitySource = identityResult.Value.SourceTable;
        var identityEffectiveMonth = identityResult.Value.IdentityEffectiveMonth;

        var category = age >= ElderlyBenefitConstants.Threshold100 ? ElderlyBenefitConstants.Cat100Plus
            : age >= ElderlyBenefitConstants.Threshold90 ? ElderlyBenefitConstants.Cat90To99
            : ElderlyBenefitConstants.IsHighSubsidyIdentity(identityFlag) ? ElderlyBenefitConstants.CatLowSubsidy
            : ElderlyBenefitConstants.CatOtherElderly;

        var amountResult = await GetMonthlyAmountAsync(category, ct);
        if (amountResult.IsFailure)
            return Result.Failure<ElderlyEvaluateResult>(amountResult.ErrorCode!, amountResult.Message!);

        var endMonth = new DateTime(applyDate.Year, applyDate.Month, 1).ToString("yyyy-MM");

        // 预取各年龄档月标准（循环外一次性 await 获取，委托内纯内存查表）。
        // 禁止在同步分段循环内 sync-over-async：UI 上下文下 GetResult() 会死锁主线程（曾致页面冻结）。
        var standardMap = await LoadStandardMapAsync(ct);

        var payback = ElderlyPaybackCalculator.Calculate(birthDate.Value, identityFlag, endMonth,
            cat => standardMap.GetValueOrDefault(cat), identityEffectiveMonth);

        // 校验各段标准均有配置（避免标准缺失时静默算出0元）
        if (payback.TotalMonths > 0 && payback.Segments.Any(s => s.MonthlyAmount <= 0))
            return Result.Failure<ElderlyEvaluateResult>(ErrorCodes.CONFIG_NOT_FOUND, "部分年龄档位的补贴标准未配置，请先在标准配置管理中维护");

        // 计发年月 = 受理次月（补发已算到受理当月，次月起正常发放）
        var issueStartMonth = new DateTime(applyDate.Year, applyDate.Month, 1).AddMonths(1).ToString("yyyy-MM");

        return Result.Success(new ElderlyEvaluateResult
        {
            Gender = gender,
            BirthDate = birthDate,
            Age = age,
            Category = category,
            MonthlyAmount = amountResult.Value,
            IdentityFlag = identityFlag,
            IdentitySource = identitySource,
            IdentityEffectiveMonth = identityEffectiveMonth,
            IssueStartMonth = issueStartMonth,
            IssueAmount = amountResult.Value,
            Payback = payback
        });
    }

    /// <summary>
    /// 高龄多发追缴金额试算（与 Web 端 ElderlyApplicationWriteService.PreviewRecoverAmountAsync 同口径）：
    /// 按追缴起止月逐月取年龄档月标准分段累计；传入死亡日期时按「死亡当月不计算」修正起算月（不早于死亡次月）。
    /// </summary>
    public async Task<Result<ElderlyPaybackResult>> PreviewRecoverAmountAsync(
        string idCard, string startMonth, string endMonth, DateTime? deathDate,
        string? identityEffectiveMonth = null, CancellationToken ct = default)
    {
        var normalized = IdCardValidator.Normalize(idCard ?? string.Empty);
        if (!IdCardValidator.IsValid(normalized))
            return Result.Failure<ElderlyPaybackResult>(ErrorCodes.VALIDATION_FAILED, "身份证号码无效");

        if (!TryParseMonth(startMonth, out var start))
        {
            return Result.Failure<ElderlyPaybackResult>(
                ErrorCodes.VALIDATION_FAILED, "追缴起算月格式应为 yyyy-MM（如 2026-10）");
        }

        if (!TryParseMonth(endMonth, out var end))
        {
            return Result.Failure<ElderlyPaybackResult>(
                ErrorCodes.VALIDATION_FAILED, "追缴止算月格式应为 yyyy-MM（如 2026-12）");
        }

        if (deathDate is { } death)
        {
            var normalizedStart = ElderlyRecoverPeriod.NormalizeStartMonth(
                ElderlyBenefitConstants.StopReasonDeceased, death.Date, ToMonthString(start));
            if (TryParseMonth(normalizedStart, out var adjustedStart))
                start = adjustedStart;
        }

        if (start > end)
        {
            var deathRangeError = ElderlyRecoverPeriod.ValidateRange(
                ElderlyBenefitConstants.StopReasonDeceased, deathDate?.Date,
                ToMonthString(start), ToMonthString(end));
            if (deathRangeError is not null)
            {
                return Result.Failure<ElderlyPaybackResult>(
                    ErrorCodes.VALIDATION_FAILED, deathRangeError);
            }

            return Result.Failure<ElderlyPaybackResult>(
                ErrorCodes.VALIDATION_FAILED, "追缴止算月不能早于起算月");
        }

        var identityFlag = ElderlyBenefitConstants.IdentityNone;
        var evaluatedEffectiveMonth = string.Empty;
        var evaluateResult = await EvaluateAsync(normalized, start, ct);
        if (evaluateResult.IsSuccess && evaluateResult.Value is not null)
        {
            identityFlag = evaluateResult.Value.IdentityFlag;
            evaluatedEffectiveMonth = evaluateResult.Value.IdentityEffectiveMonth;
        }
        else
        {
            Logger.Warn($"高龄多发追缴试算：身份评估未成功，按无高补贴身份计算（{evaluateResult.ErrorCode}）");
        }

        var birthDate = (evaluateResult.IsSuccess ? evaluateResult.Value?.BirthDate : null)
            ?? IdCardValidator.ExtractBirthDate(normalized);
        if (birthDate is null)
        {
            return Result.Failure<ElderlyPaybackResult>(
                ErrorCodes.VALIDATION_FAILED, "身份证号码无效，无法提取出生日期");
        }

        var manualEffectiveMonth = (identityEffectiveMonth ?? string.Empty).Trim();
        var effectiveMonth = TryParseMonth(manualEffectiveMonth, out _)
            ? manualEffectiveMonth
            : evaluatedEffectiveMonth;

        var standards = await LoadStandardMapAsync(ct);
        var result = ElderlyPaybackCalculator.CalculateRange(
            birthDate.Value, identityFlag, ToMonthString(start), ToMonthString(end),
            category => standards.GetValueOrDefault(category), effectiveMonth);
        if (result.Segments.Any(s => s.MonthlyAmount <= 0))
        {
            return Result.Failure<ElderlyPaybackResult>(
                ErrorCodes.CONFIG_NOT_FOUND, "部分年龄档位的补贴标准未配置，请先在标准配置管理中维护");
        }

        return Result.Success(result);
    }

    /// <summary>预取四个年龄档月标准（缺配置按 0 处理，由调用方校验实际使用段是否有效）。</summary>
    private async Task<Dictionary<string, decimal>> LoadStandardMapAsync(CancellationToken ct)
    {
        var standardMap = new Dictionary<string, decimal>();
        foreach (var cat in new[]
                 {
                     ElderlyBenefitConstants.CatOtherElderly,
                     ElderlyBenefitConstants.CatLowSubsidy,
                     ElderlyBenefitConstants.Cat90To99,
                     ElderlyBenefitConstants.Cat100Plus
                 })
        {
            var stdResult = await _standardConfigService.GetStandardValueAsync(
                ElderlyBenefitConstants.StandardType, cat, null, ct);
            standardMap[cat] = stdResult.IsSuccess ? stdResult.Value : 0m;
        }
        return standardMap;
    }

    private static bool TryParseMonth(string? month, out DateTime value)
    {
        if (DateTime.TryParseExact((month ?? string.Empty).Trim(), "yyyy-MM",
                global::System.Globalization.CultureInfo.InvariantCulture,
                global::System.Globalization.DateTimeStyles.None, out var parsed))
        {
            value = new DateTime(parsed.Year, parsed.Month, 1);
            return true;
        }
        value = default;
        return false;
    }

    private static string ToMonthString(DateTime d) => d.ToString("yyyy-MM");

    public async Task<Result<ElderlyApplication>> GetByIdAsync(long id, CancellationToken ct = default)
    {
        LogInfo($"按ID查询: {id}");
        var sql = "SELECT " + WideTableColumns.ElderlyApplicationsColumns + @" FROM nc_biz_elderly_applications WHERE id = $1 AND deleted_at IS NULL";
        return await _db.QuerySingleAsync<ElderlyApplication>(sql, ct, id);
    }

    /// <summary>
    /// 查询登记补发分段明细（按登记ID，按 id 排序保持分段顺序）
    /// </summary>
    public async Task<Result<List<ElderlyPaybackSegment>>> GetSegmentsAsync(long applicationId, CancellationToken ct = default)
    {
        LogInfo($"查询补发分段: applicationId={applicationId}");
        var sql = @"SELECT id, application_id, category_code, monthly_amount,
                           segment_start_month, segment_end_month, months, segment_amount
                    FROM nc_biz_elderly_payback_segments
                    WHERE application_id = $1
                    ORDER BY id";
        return await _db.QueryAsync<ElderlyPaybackSegment>(sql, ct, applicationId);
    }

    // keyword 允许 null：补打中心等"关键词留空=默认最近名单"路径按设计传 null（曾因 keyword.Length 直接解引用致 NRE、跨域搜索整体失败）
    public async Task<Result<PagedResult<ElderlyApplication>>> GetPagedAsync(string? keyword, string status, int pageIndex, int pageSize, CancellationToken ct = default, bool distinctIdCard = false)
    {
        LogInfo($"分页查询: keywordLength={keyword?.Length ?? 0}, status={status}, 第{pageIndex}页, 每页{pageSize}条, 去重={distinctIdCard}");

        var conditions = new SqlConditionBuilder()
            .Add("deleted_at IS NULL")
            .AddIf(!string.IsNullOrEmpty(status), "status = {0}", status)
            .AddIf(!string.IsNullOrWhiteSpace(keyword), "(name ILIKE {0} OR id_card ILIKE {0})", $"%{keyword}%");

        var where = conditions.ToWhereClause();
        // 去重模式：同身份证存在多条在享档案时只取最新一条，计数同步按 distinct id_card，
        // 避免复核页"在享人员检索"把同一人显示成两行（历史重复档案的显示口径）。
        // 列收口：66 列宽表禁 SELECT *（§5#2），列表页只取显式列清单。
        var fromClause = distinctIdCard
            ? $"(SELECT DISTINCT ON (id_card) {WideTableColumns.ElderlyApplicationsColumns} FROM nc_biz_elderly_applications{where} ORDER BY id_card, created_at DESC) t"
            : $"nc_biz_elderly_applications{where}";
        var countSql = distinctIdCard
            ? $"SELECT COUNT(DISTINCT id_card) FROM nc_biz_elderly_applications{where}"
            : $"SELECT COUNT(*) FROM nc_biz_elderly_applications{where}";
        var querySql = $"SELECT {WideTableColumns.ElderlyApplicationsColumns} FROM {fromClause}";

        var countResult = await _db.ExecuteScalarAsync<long>(countSql, ct, conditions.GetParameters());
        if (countResult.IsFailure)
            return Result.Failure<PagedResult<ElderlyApplication>>(countResult.ErrorCode!, countResult.Message!);

        var offset = (pageIndex - 1) * pageSize;
        querySql += $" ORDER BY created_at DESC LIMIT ${conditions.ParamCount + 1} OFFSET ${conditions.ParamCount + 2}";
        var pageParams = new List<object?>(conditions.GetParameters()) { pageSize, offset };

        var listResult = await _db.QueryAsync<ElderlyApplication>(querySql, ct, pageParams.ToArray());
        if (listResult.IsFailure)
            return Result.Failure<PagedResult<ElderlyApplication>>(listResult.ErrorCode!, listResult.Message!);

        return Result.Success(PagedResult<ElderlyApplication>.FromList(listResult.Value, pageIndex, pageSize, Convert.ToInt32(countResult.Value)));
    }

    public async Task<Result<List<ElderlyApplication>>> GetByMonthAsync(int year, int month, bool isStop, string? categoryCode = null, bool excludeImported = false, CancellationToken ct = default)
    {
        LogInfo($"按月份查询: {year}-{month}, isStop={isStop}, categoryCode={categoryCode}, excludeImported={excludeImported}");

        var monthStart = new DateTime(year, month, 1);
        var monthEnd = monthStart.AddMonths(1);

        // 新增明细：受理日期落在该月 +「当月真正新增」统一口径（ElderlyNewArchiveFilter 单点，
        // 与主页卡片、模块统计同一判定：状态口径 + 排除导入名册补录 + 建档时已死亡兜底）；
        // 停止明细：实际停发时间落在该月，口径与新增无关。
        var conditions = new SqlConditionBuilder().Add("deleted_at IS NULL");
        string dateColumn;
        string orderBy;
        if (isStop)
        {
            conditions.Add("status = {0}", ApplicationStatusCodes.STOPPED);
            conditions.Add("(stop_reason IS NULL OR stop_reason <> {0})", ElderlyBenefitConstants.StopReasonReview);
            dateColumn = "actual_stop_date";
            orderBy = "actual_stop_date, id";
        }
        else
        {
            conditions.Add(ElderlyNewArchiveFilter.IsNewArchiveExpr("nc_biz_elderly_applications"));
            dateColumn = "apply_date";
            orderBy = "apply_date, id";
        }
        conditions.Add(dateColumn + " >= {0} AND " + dateColumn + " < {1}", monthStart, monthEnd);
        conditions.AddIf(!string.IsNullOrWhiteSpace(categoryCode), "category = {0}", categoryCode?.Trim());
        // source_type 过滤：新增方向已并入单点口径（恒排除补录档），此处只对停发方向按参数生效
        conditions.AddIf(isStop && excludeImported, "source_type IS NULL");

        var sql = $"SELECT {WideTableColumns.ElderlyApplicationsColumns} FROM nc_biz_elderly_applications{conditions.ToWhereClause()} ORDER BY {orderBy}";
        var result = await _db.QueryAsync<ElderlyApplication>(sql, ct, conditions.GetParameters());
        if (result.IsFailure)
            return Result.Failure<List<ElderlyApplication>>(result.ErrorCode!, result.Message!);

        return Result.Success(result.Value);
    }

    public async Task<Result<List<ElderlyApplication>>> GetByIdsAsync(List<long> ids, CancellationToken ct = default)
    {
        if (ids == null || ids.Count == 0)
            return Result.Success(new List<ElderlyApplication>());

        var sql = @"SELECT " + WideTableColumns.ElderlyApplicationsColumns + @" FROM nc_biz_elderly_applications
                    WHERE deleted_at IS NULL AND id = ANY($1)
                    ORDER BY id";
        var result = await _db.QueryAsync<ElderlyApplication>(sql, ct, ids.ToArray());
        if (result.IsFailure)
            return Result.Failure<List<ElderlyApplication>>(result.ErrorCode!, result.Message!);

        return Result.Success(result.Value);
    }

    public async Task<Result<long>> CreateAsync(ElderlyApplication application, List<ElderlyPaybackSegment> segments, CancellationToken ct = default)
    {
        ValidateNotNull(application, nameof(application));
        ValidateNotNullOrEmpty(application.Name, nameof(application.Name));
        ValidateNotNullOrEmpty(application.IdCard, nameof(application.IdCard));

        LogInfo($"创建登记: {DataMasker.MaskName(application.Name)}, 身份证={DataMasker.MaskIdCard(application.IdCard)}");

        await using var tx = await _db.BeginTransactionScopeAsync(ct);
        try
        {
            var existsResult = await CheckIdCardExistsAsync(application.IdCard, null, ct);
            if (existsResult.IsSuccess && existsResult.Value)
                return Result.Failure<long>(ErrorCodes.DUPLICATE_ID_CARD, "该身份证号已登记");

            var appNoResult = await GetNextApplicationNoAsync(ct);
            if (appNoResult.IsFailure)
                return Result.Failure<long>(appNoResult.ErrorCode!, appNoResult.Message!);

            var sql = InsertApplicationSql; // 47 列全量 INSERT 单点（登记建档与自动草稿共用）

            var insertResult = await _db.ExecuteScalarAsync(sql, ct,
                appNoResult.Value,
                application.Name, application.IdCard, application.Gender ?? "",
                application.BirthDate, application.Phone ?? "",
                application.HukouAddress ?? "", application.HukouVillage ?? "",
                (object?)application.HukouCityId, (object?)application.HukouCountyId,
                (object?)application.HukouTownId, (object?)application.HukouVillageId,
                application.HukouDetailAddress ?? "",
                application.FamilyAddress ?? "",
                (object?)application.FamilyCityId, (object?)application.FamilyCountyId,
                (object?)application.FamilyTownId, (object?)application.FamilyVillageId,
                application.DetailAddress ?? "",
                application.BankName ?? "", application.BankAccount ?? "",
                application.AgentName ?? "", application.AgentRelation ?? "",
                application.AgentReceiveName ?? "", application.AgentReceiveRelation ?? "",
                application.AgentReceiveBankName ?? "", application.AgentReceiveBankAccount ?? "",
                application.AgentReceiveReason ?? "",
                application.IssueStartMonth ?? "", application.IssueAmount,
                application.Category ?? "", application.IdentityFlag ?? "", application.IdentitySource ?? "",
                application.IdentityEffectiveMonth ?? "", application.IsCategoryManual,
                application.PaybackStartMonth ?? "", application.PaybackEndMonth ?? "",
                application.AutoStartMonth ?? "", application.AutoEndMonth ?? "",
                application.PaybackMonths, application.PaybackAmount,
                application.IsSpecialCase, application.SpecialReason ?? "",
                application.PaybackReason ?? "",
                application.Status ?? ElderlyBenefitConstants.StatusDraft,
                application.ApplyDate ?? DateTime.Today,
                application.CreatedBy ?? "System");

            if (insertResult.IsFailure)
                return Result.Failure<long>(insertResult.ErrorCode!, insertResult.Message!);

            var newId = insertResult.Value;

            if (segments != null && segments.Count > 0)
            {
                var segmentResult = await InsertSegmentsAsync(newId, segments, ct);
                if (segmentResult.IsFailure)
                    return Result.Failure<long>(segmentResult.ErrorCode!, segmentResult.Message!);
            }

            await tx.CommitAsync(ct);

            Logger.LogBusiness("创建普惠高龄登记",
                ("ApplicationId", newId),
                ("ApplicationNo", appNoResult.Value),
                ("Name", DataMasker.MaskName(application.Name)));
            return Result.Success(newId);
        }
        catch (Exception ex)
        {
            LogException(ex, "创建普惠高龄登记失败");
            return Result.FromException<long>(ex);
        }
    }

    public async Task<Result> UpdateAsync(ElderlyApplication application, List<ElderlyPaybackSegment> segments, CancellationToken ct = default)
    {
        ValidateNotNull(application, nameof(application));

        LogInfo($"更新登记: id={application.Id}, 姓名={DataMasker.MaskName(application.Name)}");

        await using var tx = await _db.BeginTransactionScopeAsync(ct);
        try
        {
            var existsResult = await CheckIdCardExistsAsync(application.IdCard, application.Id, ct);
            if (existsResult.IsSuccess && existsResult.Value)
                return Result.Failure(ErrorCodes.DUPLICATE_ID_CARD, "该身份证号已登记");

            const string sql = @"
                UPDATE nc_biz_elderly_applications SET
                 name = $1, id_card = $2, gender = $3, birth_date = $4, phone = $5,
                 hukou_address = $6, hukou_village = $7,
                 hukou_city_id = $8, hukou_county_id = $9, hukou_town_id = $10, hukou_village_id = $11,
                 hukou_detail_address = $12,
                 family_address = $13, family_city_id = $14, family_county_id = $15,
                 family_town_id = $16, family_village_id = $17, detail_address = $18,
                 bank_name = $19, bank_account = $20, agent_name = $21, agent_relation = $22,
                 agent_receive_name = $23, agent_receive_relation = $24,
                 agent_receive_bank_name = $25, agent_receive_bank_account = $26, agent_receive_reason = $27,
                 issue_start_month = $28, issue_amount = $29,
                 category = $30, identity_flag = $31, identity_source = $32,
                 identity_effective_month = $33, is_category_manual = $34,
                 payback_start_month = $35, payback_end_month = $36,
                 auto_start_month = $37, auto_end_month = $38,
                 payback_months = $39, payback_amount = $40,
                 is_special_case = $41, special_reason = $42, payback_reason = $43,
                 updated_by = $44, updated_at = NOW()
                WHERE id = $45 AND deleted_at IS NULL";

            var updateResult = await _db.ExecuteNonQueryAsync(sql, ct,
                application.Name, application.IdCard, application.Gender ?? "",
                application.BirthDate, application.Phone ?? "",
                application.HukouAddress ?? "", application.HukouVillage ?? "",
                (object?)application.HukouCityId, (object?)application.HukouCountyId,
                (object?)application.HukouTownId, (object?)application.HukouVillageId,
                application.HukouDetailAddress ?? "",
                application.FamilyAddress ?? "",
                (object?)application.FamilyCityId, (object?)application.FamilyCountyId,
                (object?)application.FamilyTownId, (object?)application.FamilyVillageId,
                application.DetailAddress ?? "",
                application.BankName ?? "", application.BankAccount ?? "",
                application.AgentName ?? "", application.AgentRelation ?? "",
                application.AgentReceiveName ?? "", application.AgentReceiveRelation ?? "",
                application.AgentReceiveBankName ?? "", application.AgentReceiveBankAccount ?? "",
                application.AgentReceiveReason ?? "",
                application.IssueStartMonth ?? "", application.IssueAmount,
                application.Category ?? "", application.IdentityFlag ?? "", application.IdentitySource ?? "",
                application.IdentityEffectiveMonth ?? "", application.IsCategoryManual,
                application.PaybackStartMonth ?? "", application.PaybackEndMonth ?? "",
                application.AutoStartMonth ?? "", application.AutoEndMonth ?? "",
                application.PaybackMonths, application.PaybackAmount,
                application.IsSpecialCase, application.SpecialReason ?? "",
                application.PaybackReason ?? "",
                application.UpdatedBy ?? "System",
                application.Id);

            if (updateResult.IsFailure)
                return Result.Failure(updateResult.ErrorCode!, updateResult.Message!);
            if (updateResult.Value == 0)
                return Result.Failure(ErrorCodes.RECORD_NOT_FOUND, "登记记录不存在或已删除");

            // 重建分段明细
            var deleteSegments = await _db.ExecuteNonQueryAsync(
                "DELETE FROM nc_biz_elderly_payback_segments WHERE application_id = $1", ct, application.Id);
            if (deleteSegments.IsFailure)
                return Result.Failure(deleteSegments.ErrorCode!, deleteSegments.Message!);

            if (segments != null && segments.Count > 0)
            {
                var segmentResult = await InsertSegmentsAsync(application.Id, segments, ct);
                if (segmentResult.IsFailure)
                    return Result.Failure(segmentResult.ErrorCode!, segmentResult.Message!);
            }

            await tx.CommitAsync(ct);
            Logger.LogBusiness("更新普惠高龄登记", ("ApplicationId", application.Id));
            return Result.Success();
        }
        catch (Exception ex)
        {
            LogException(ex, "更新普惠高龄登记失败");
            return Result.FromException(ex);
        }
    }

    public async Task<Result> ConfirmAsync(long id, string operatorName, CancellationToken ct = default)
    {
        LogInfo($"确认登记: id={id}, operator={operatorName}");

        // 同证在享预检（uq_elderly_confirmed_idcard 唯一索引的业务侧护栏）：
        // 已有在享档案时应走复核/停发流程，提前给出可操作提示而非数据库冲突原文。
        if (await HasOtherConfirmedAsync(id, ct))
            return Result.Failure(ErrorCodes.DB_UNIQUE_VIOLATION,
                "该身份证已存在在享档案，不能重复确认（请先办理复核或停发）");

        // 状态守卫：仅草稿可确认（同 TempReliefService.ConfirmAsync）。无守卫时已停发记录可被重新确认回在享。
        var sql = @"UPDATE nc_biz_elderly_applications SET
                    status = $1, confirmed_at = NOW(), confirmed_by = $2, updated_at = NOW()
                    WHERE id = $3 AND deleted_at IS NULL AND status = $4";
        var result = await _db.ExecuteNonQueryAsync(sql, ct, ElderlyBenefitConstants.StatusConfirmed, operatorName ?? "System", id, ElderlyBenefitConstants.StatusDraft);
        if (result.IsFailure)
            return result.ErrorCode == ErrorCodes.DB_UNIQUE_VIOLATION
                ? Result.Failure(ErrorCodes.DB_UNIQUE_VIOLATION,
                    "该身份证已存在在享档案，不能重复确认（请先办理复核或停发）")
                : Result.Failure(result.ErrorCode!, result.Message!);
        if (result.Value == 0)
            return Result.Failure(ErrorCodes.RECORD_NOT_FOUND, "登记记录不存在、已删除或已不是草稿状态（仅草稿可确认）");

        // 联动标记导入名册（同停发联动）：确认即视为已并入当前库，名册行 Active→Stopped，
        // 否则名册侧"待建档"语义残留（统计/待办不双计，但名册搜索仍当在册）。
        // 联动失败不回滚确认——主操作已提交，仅随结果带警告（同 StopAsync 口径）。
        var idCardResult = await _db.QuerySingleAsync<string?>(
            "SELECT id_card FROM nc_biz_elderly_applications WHERE id = $1 AND deleted_at IS NULL", ct, id);
        var linkageOk = idCardResult.IsSuccess
            && !string.IsNullOrWhiteSpace(idCardResult.Value)
            && (await MarkHistoryMigratedAsync(idCardResult.Value!, ct)).IsSuccess;

        Logger.LogBusiness("确认普惠高龄登记", ("ApplicationId", id));
        return linkageOk
            ? Result.Success()
            : Result.SuccessWithWarning("确认已保存，但导入名册联动标记失败（该人员可能仍在名册待建档名单中）。可稍后办理停发或联系管理员处理。");
    }

    public async Task<Result> CompleteArchiveAsync(long id, CancellationToken ct = default)
    {
        // 打印页「完成归档」入口：高龄登记确认后状态已是终态，无状态可推进，仅校验本表存在性。
        // 此前该入口误走 nc_biz_applications（社会救助主表），拿高龄 ID 查主表恒查不到，报「申请不存在」。
        var exists = await _db.ExecuteScalarAsync<long>(
            "SELECT id FROM nc_biz_elderly_applications WHERE id = $1 AND deleted_at IS NULL",
            ct, id);
        if (exists.IsFailure)
            return Result.Failure(exists.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                exists.Message ?? "读取高龄登记失败");
        if (exists.Value == 0)
            return Result.Failure(ErrorCodes.APPLICATION_NOT_FOUND, "申请不存在");

        Logger.LogBusiness("普惠高龄归档完成（幂等，状态已是已确认）", ("ApplicationId", id));
        return Result.Success();
    }

    /// <summary>同身份证是否已存在其它在享（Confirmed）档案；预检失败按"无冲突"处理，由唯一索引兜底。</summary>
    private async Task<bool> HasOtherConfirmedAsync(long applicationId, CancellationToken ct)
    {
        var result = await _db.ExecuteScalarAsync<long>(@"
            SELECT COUNT(*) FROM nc_biz_elderly_applications
            WHERE deleted_at IS NULL AND status = $1 AND id <> $2
              AND id_card = (SELECT id_card FROM nc_biz_elderly_applications
                             WHERE id = $2 AND deleted_at IS NULL)",
            ct, ElderlyBenefitConstants.StatusConfirmed, applicationId);
        return result.IsSuccess && result.Value > 0;
    }

    public async Task<Result> StopAsync(long id, string reason, string operatorName, DateTime? dueStopDate,
        DateTime? deathDate, bool isRecover,
        string recoverStartMonth, string recoverEndMonth, decimal recoverAmount, string remark,
        CancellationToken ct = default)
    {
        LogInfo($"停发登记: id={id}, operator={operatorName}");

        if (isRecover)
        {
            if (!TryParseMonth(recoverStartMonth, out var startMonth)
                || !TryParseMonth(recoverEndMonth, out var endMonth))
            {
                return Result.Failure(ErrorCodes.VALIDATION_FAILED, "追缴起止月格式应为 yyyy-MM");
            }

            if (startMonth > endMonth)
            {
                return Result.Failure(ErrorCodes.VALIDATION_FAILED, "追缴止算月不能早于起算月");
            }

            // 高龄多发：去世人员死亡当月不计算，追缴起算月不得早于死亡次月（与 Web 端同口径）
            var deathRuleError = ElderlyRecoverPeriod.ValidateRange(
                reason, deathDate?.Date, ToMonthString(startMonth), ToMonthString(endMonth));
            if (deathRuleError is not null)
            {
                return Result.Failure(ErrorCodes.VALIDATION_FAILED, deathRuleError);
            }

            if (recoverAmount < 0)
            {
                return Result.Failure(ErrorCodes.VALIDATION_FAILED, "追缴金额不能为负数");
            }
        }

        var sql = @"UPDATE nc_biz_elderly_applications SET
                    status = $1, stopped_at = NOW(), actual_stop_date = NOW(),
                    stopped_by = $2, stop_reason = $3,
                    due_stop_date = $4, death_date = $5,
                    is_recover = $6,
                    recover_start_month = $7, recover_end_month = $8,
                    recover_amount = $9, remark = $10, updated_at = NOW()
                    WHERE id = $11 AND deleted_at IS NULL";
        var result = await _db.ExecuteNonQueryAsync(sql, ct,
            ElderlyBenefitConstants.StatusStopped,
            operatorName ?? "System",
            reason ?? string.Empty,
            dueStopDate,
            deathDate,
            isRecover,
            recoverStartMonth ?? string.Empty,
            recoverEndMonth ?? string.Empty,
            recoverAmount,
            remark ?? string.Empty,
            id);
        if (result.IsFailure)
            return Result.Failure(result.ErrorCode!, result.Message!);
        if (result.Value == 0)
            return Result.Failure(ErrorCodes.RECORD_NOT_FOUND, "登记记录不存在或已删除");

        // 停发成功后联动标记导入台账（nc_biz_elderly_subsidy_history）：来源记录按 id 标记，另按身份证兜底标记全部 Active 记录
        var linkageOk = await MarkHistoryStoppedAsync(id, ct);

        Logger.LogBusiness("停发普惠高龄登记",
            ("ApplicationId", id),
            ("Reason", reason ?? string.Empty),
            ("DeathDate", deathDate?.ToString("yyyy-MM-dd") ?? ""),
            ("IsRecover", isRecover),
            ("RecoverAmount", recoverAmount));

        // 主操作已提交，联动失败不回滚停发——但必须让用户知道（台账侧残留 Active 会把已停发人员再算进"待建档"），
        // 由 UI 展示警告（原实现仅 LogWarn 静默，用户无从得知）。
        return linkageOk
            ? Result.Success()
            : Result.SuccessWithWarning("停发已保存，但导入台账联动标记失败（已停发人员可能仍出现在待建档名单）。可稍后重试停发或联系管理员处理。");
    }

    public async Task<Result> DeleteAsync(long id, CancellationToken ct = default)
    {
        LogInfo($"删除登记: id={id}");

        var sql = "UPDATE nc_biz_elderly_applications SET deleted_at = NOW(), updated_at = NOW() WHERE id = $1 AND deleted_at IS NULL";
        var result = await _db.ExecuteNonQueryAsync(sql, ct, id);
        if (result.IsFailure)
            return Result.Failure(result.ErrorCode!, result.Message!);
        if (result.Value == 0)
            return Result.Failure(ErrorCodes.RECORD_NOT_FOUND, "登记记录不存在或已删除");

        Logger.LogBusiness("删除普惠高龄登记", ("ApplicationId", id));
        return Result.Success();
    }

    /// <summary>
    /// 停发联动：将导入台账（nc_biz_elderly_subsidy_history）对应人员标记为已停发。
    /// 1) 来自导入库建档（source_type=ElderlySubsidyHistory）按 source_id 精确标记；
    /// 2) 无论来源，按身份证兜底将该人员全部 Active 记录标记 Stopped（用户口径：全部标记）。
    /// 返回是否全部联动成功（失败不抛异常——主停发已提交，由调用方转为用户可见警告）。
    /// </summary>
    private async Task<bool> MarkHistoryStoppedAsync(long applicationId, CancellationToken ct)
    {
        try
        {
            const string srcSql = @"SELECT COALESCE(source_type,'') AS source_type, source_id, id_card
                                    FROM nc_biz_elderly_applications WHERE id = $1 AND deleted_at IS NULL";
            var src = await _db.QuerySingleAsync<HistoryMarkRow>(srcSql, ct, applicationId);
            if (src.IsFailure || src.Value == null)
            {
                // 取数失败按联动失败处理（不能静默当作成功）；查无此人（已删）不算失败
                if (src.IsFailure)
                {
                    LogWarn($"停发联动：读取档案来源信息失败: {src.Message}");
                    return false;
                }
                return true;
            }
            var row = src.Value;

            var marked = 0;
            var allOk = true;
            if (string.Equals(row.SourceType, "ElderlySubsidyHistory", StringComparison.OrdinalIgnoreCase)
                && row.SourceId.HasValue)
            {
                var byId = await _db.ExecuteNonQueryAsync(
                    "UPDATE nc_biz_elderly_subsidy_history SET status = $2, stopped_at = NOW(), updated_at = NOW() WHERE id = $1",
                    ct, row.SourceId.Value, ElderlyBenefitConstants.StatusStopped);
                if (byId.IsSuccess) marked += byId.Value; else allOk = false;
            }

            if (!string.IsNullOrWhiteSpace(row.IdCard))
            {
                var byCard = await _db.ExecuteNonQueryAsync(
                    "UPDATE nc_biz_elderly_subsidy_history SET status = $2, stopped_at = NOW(), updated_at = NOW() WHERE id_card = $1 AND status = $3",
                    ct, row.IdCard, ElderlyBenefitConstants.StatusStopped, ElderlyBenefitConstants.StatusActive);
                if (byCard.IsSuccess) marked += byCard.Value; else allOk = false;
            }

            if (marked > 0)
                Logger.LogBusiness("停发联动标记导入台账", ("ApplicationId", applicationId), ("MarkedCount", marked));
            return allOk;
        }
        catch (Exception ex)
        {
            LogWarn($"停发联动标记导入台账失败: {ex.Message}");
            return false;
        }
    }

    private sealed class HistoryMarkRow
    {
        public string SourceType { get; set; } = string.Empty;
        public long? SourceId { get; set; }
        public string IdCard { get; set; } = string.Empty;
    }

    public async Task<Result<bool>> CheckIdCardExistsAsync(string idCard, long? excludeId = null, CancellationToken ct = default)
    {
        ValidateNotNullOrEmpty(idCard, nameof(idCard));

        string sql;
        object[] parameters;

        if (excludeId.HasValue)
        {
            sql = "SELECT COUNT(*) FROM nc_biz_elderly_applications WHERE id_card = $1 AND id != $2 AND deleted_at IS NULL";
            parameters = new object[] { idCard, excludeId.Value };
        }
        else
        {
            sql = "SELECT COUNT(*) FROM nc_biz_elderly_applications WHERE id_card = $1 AND deleted_at IS NULL";
            parameters = new object[] { idCard };
        }

        var result = await _db.ExecuteScalarAsync(sql, ct, parameters);
        if (result.IsFailure)
            return Result.Failure<bool>(result.ErrorCode!, result.Message!);

        return Result.Success(result.Value > 0);
    }

    /// <summary>
    /// 生成申请编号：GA{yyyyMMdd}{seq:D4}
    /// </summary>
    private async Task<Result<string>> GetNextApplicationNoAsync(CancellationToken ct = default)
    {
        var prefix = $"{ElderlyBenefitConstants.ApplicationNoPrefix}{DateTime.Now:yyyyMMdd}";

        var sql = @"SELECT COALESCE(MAX(CAST(SUBSTRING(application_no FROM 11) AS INTEGER)), 0) + 1
                    FROM nc_biz_elderly_applications
                    WHERE application_no LIKE $1";
        var result = await _db.ExecuteScalarAsync(sql, ct, $"{prefix}%");
        if (result.IsFailure)
            return Result.Failure<string>(result.ErrorCode!, result.Message!);

        var seq = result.Value;
        var appNo = $"{prefix}{seq:D4}";
        return Result.Success(appNo);
    }

    /// <summary>
    /// 批量插入补发分段明细
    /// </summary>
    private async Task<Result> InsertSegmentsAsync(long applicationId, List<ElderlyPaybackSegment> segments, CancellationToken ct)
    {
        if (segments == null || segments.Count == 0)
            return Result.Success();

        var (valuesClause, args) = MultiRowValuesBuilder.Build(segments.Count, 7, i =>
        {
            var segment = segments[i];
            return new object?[]
            {
                applicationId, segment.CategoryCode, segment.MonthlyAmount,
                segment.SegmentStartMonth, segment.SegmentEndMonth,
                segment.Months, segment.SegmentAmount
            };
        }, o => $"(${o}, ${o + 1}, ${o + 2}, ${o + 3}, ${o + 4}, ${o + 5}, ${o + 6}, NOW())");

        var result = await _db.ExecuteNonQueryAsync(@"
            INSERT INTO nc_biz_elderly_payback_segments
            (application_id, category_code, monthly_amount, segment_start_month, segment_end_month, months, segment_amount, created_at)
            VALUES " + valuesClause, ct, args);
        if (result.IsFailure)
            return result;

        return Result.Success();
    }

    /// <inheritdoc />
    public async Task<Result<List<ElderlyImportedSearchItem>>> SearchImportedLibraryAsync(string keyword, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(keyword))
            return Result.Success(new List<ElderlyImportedSearchItem>());

        try
        {
            var sql = @"
                SELECT id, name, id_card, gender, birth_date, age, phone, address,
                       subsidy_amount, bank_account, person_type, original_type, data_year
                FROM nc_biz_elderly_subsidy_history
                WHERE (name ILIKE $1 OR id_card ILIKE $1) AND status = $2
                LIMIT 20";

            var result = await _db.QueryAsync<ElderlyImportedSearchItem>(sql, ct,
                $"%{keyword.Trim()}%", ElderlyBenefitConstants.StatusActive);
            if (result.IsFailure)
                return Result.Failure<List<ElderlyImportedSearchItem>>(result.ErrorCode!, result.Message!);

            return Result.Success(result.Value ?? new List<ElderlyImportedSearchItem>());
        }
        catch (Exception ex)
        {
            LogException(ex, "SearchImportedLibraryAsync");
            return Result.FromException<List<ElderlyImportedSearchItem>>(ex);
        }
    }

    /// <inheritdoc />
    public async Task<Result<ElderlyImportedSearchItem?>> GetImportedByIdCardAsync(string idCard, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idCard))
            return Result.Success<ElderlyImportedSearchItem?>(null);

        try
        {
            const string sql = @"
                SELECT id, name, id_card, gender, birth_date, age, phone, address,
                       subsidy_amount, bank_account, person_type, original_type, data_year
                FROM nc_biz_elderly_subsidy_history
                WHERE id_card = $1
                ORDER BY data_year DESC, id DESC
                LIMIT 1";
            var result = await _db.QuerySingleAsync<ElderlyImportedSearchItem>(sql, ct, idCard.Trim());
            if (result.IsFailure)
                return Result.Failure<ElderlyImportedSearchItem?>(result.ErrorCode!, result.Message!);

            return Result.Success<ElderlyImportedSearchItem?>(result.Value);
        }
        catch (Exception ex)
        {
            LogException(ex, "GetImportedByIdCardAsync");
            return Result.FromException<ElderlyImportedSearchItem?>(ex);
        }
    }

    /// <inheritdoc />
    public async Task<Result<long>> CreateAutoDraftAsync(string idCard, string name, string? createdBy, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idCard))
            return Result.Failure<long>(ErrorCodes.VALIDATION_FAILED, "身份证不能为空");

        // 已有草稿 → 复用，避免重复（已在享/已停发记录不阻塞新建，属"停旧增新"）
        const string draftSql = "SELECT id FROM nc_biz_elderly_applications WHERE id_card = $1 AND status = $2 AND deleted_at IS NULL ORDER BY id DESC LIMIT 1";
        var draftResult = await _db.QuerySingleAsync<long?>(draftSql, ct, idCard, ElderlyBenefitConstants.StatusDraft);
        if (draftResult.IsFailure)
            return Result.Failure<long>(draftResult.ErrorCode!, draftResult.Message!);
        if (draftResult.Value.HasValue)
            return Result.Success(draftResult.Value.Value);

        var applyDate = DateTime.Today;
        var evaluateResult = await EvaluateAsync(idCard, applyDate, ct);
        if (evaluateResult.IsFailure)
            return Result.Failure<long>(evaluateResult.ErrorCode!, evaluateResult.Message!);
        var eval = evaluateResult.Value;

        await using var tx = await _db.BeginTransactionScopeAsync(ct);
        try
        {
            var appNoResult = await GetNextApplicationNoAsync(ct);
            if (appNoResult.IsFailure)
                return Result.Failure<long>(appNoResult.ErrorCode!, appNoResult.Message!);

            var sql = InsertApplicationSql; // 47 列全量 INSERT 单点（登记建档与自动草稿共用）

            var insertResult = await _db.ExecuteScalarAsync(sql, ct,
                appNoResult.Value,
                name ?? string.Empty, idCard, eval.Gender ?? "", eval.BirthDate, string.Empty,
                string.Empty, string.Empty,
                null, null, null, null, string.Empty,
                string.Empty, null, null, null, null, string.Empty,
                string.Empty, string.Empty, string.Empty, string.Empty,
                string.Empty, string.Empty, string.Empty, string.Empty, string.Empty,
                eval.IssueStartMonth ?? string.Empty, eval.IssueAmount,
                eval.Category ?? string.Empty, eval.IdentityFlag ?? string.Empty, eval.IdentitySource ?? string.Empty,
                eval.IdentityEffectiveMonth ?? string.Empty, false,
                eval.Payback.StartMonth ?? string.Empty, eval.Payback.EndMonth ?? string.Empty,
                eval.Payback.StartMonth ?? string.Empty, eval.Payback.EndMonth ?? string.Empty,
                eval.Payback.TotalMonths, eval.Payback.TotalAmount, false, string.Empty, string.Empty,
                ElderlyBenefitConstants.StatusDraft, applyDate, createdBy ?? "System");

            if (insertResult.IsFailure)
                return Result.Failure<long>(insertResult.ErrorCode!, insertResult.Message!);

            var newId = insertResult.Value;
            if (eval.Payback.Segments != null && eval.Payback.Segments.Count > 0)
            {
                var segmentResult = await InsertSegmentsAsync(newId, eval.Payback.Segments, ct);
                if (segmentResult.IsFailure)
                    return Result.Failure<long>(segmentResult.ErrorCode!, segmentResult.Message!);
            }

            await tx.CommitAsync(ct);

            Logger.LogBusiness("需停旧增新-自动生成草稿",
                ("ApplicationId", newId),
                ("ApplicationNo", appNoResult.Value),
                ("Name", DataMasker.MaskName(name ?? string.Empty)),
                ("IdCard", DataMasker.MaskIdCard(idCard)));
            return Result.Success(newId);
        }
        catch (Exception ex)
        {
            LogException(ex, "需停旧增新-自动生成草稿失败");
            return Result.FromException<long>(ex);
        }
    }

    /// <inheritdoc />
    public async Task<Result<long>> MigrateFromHistoryAsync(long historyId, string createdBy, CancellationToken ct = default)
    {
        try
        {
            // 1. 查询导入库记录
            var historySql = @"
                SELECT id, name, id_card, gender, birth_date, age, phone, address,
                       subsidy_amount, bank_account, person_type, original_type, data_year, imported_at
                FROM nc_biz_elderly_subsidy_history
                WHERE id = $1";

            var historyResult = await _db.QuerySingleAsync<ElderlyImportedSearchItem>(historySql, ct, historyId);
            if (historyResult.IsFailure || historyResult.Value == null)
                return Result.Failure<long>(ErrorCodes.RECORD_NOT_FOUND, "导入库记录不存在");

            var history = historyResult.Value;

            // 2. 检查是否已建档（幂等）
            var existingSql = "SELECT id FROM nc_biz_elderly_applications WHERE id_card = $1 AND deleted_at IS NULL LIMIT 1";
            var existingResult = await _db.QuerySingleAsync<long?>(existingSql, ct, history.IdCard);
            if (existingResult.IsFailure)
            {
                LogError($"导入库建档前查重失败，已中止: {existingResult.ErrorCode} {existingResult.Message}");
                return Result.Failure<long>(
                    existingResult.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                    $"导入库建档前查重失败: {existingResult.Message}");
            }
            if (existingResult.Value.HasValue)
            {
                LogInfo($"导入库记录已建档: historyId={historyId}, existingAppId={existingResult.Value.Value}");
                return Result.Success(existingResult.Value.Value);
            }

            // 3-6 步在同一事务内：评估/补全失败必须回滚，不能留下无类别空档。
            await using var tx = await _db.BeginTransactionScopeAsync(ct);

            // 3. 生成申请编号
            var appNoResult = await GetNextApplicationNoAsync(ct);
            if (appNoResult.IsFailure)
                return Result.Failure<long>(appNoResult.ErrorCode!, appNoResult.Message!);

            // 4. 使用当天日期作为受理日期和创建时间
            var applyDate = DateTime.Today;

            // 5. 创建新档案（status=Confirmed，可直接停发）
            var insertSql = @"
                INSERT INTO nc_biz_elderly_applications
                (application_no, name, id_card, gender, birth_date, phone, hukou_address,
                 bank_account, status, apply_date, created_at, created_by,
                 source_type, source_id)
                VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14)
                RETURNING id";

            var insertResult = await _db.ExecuteScalarAsync<long>(insertSql, ct,
                appNoResult.Value, history.Name, history.IdCard, history.Gender, history.BirthDate,
                history.Phone, history.Address, history.BankAccount,
                ElderlyBenefitConstants.StatusConfirmed, applyDate, applyDate, createdBy,
                "ElderlySubsidyHistory", historyId);

            if (insertResult.IsFailure)
                return Result.Failure<long>(insertResult.ErrorCode!, insertResult.Message!);

            var newAppId = insertResult.Value;

            // 6. 调用评估逻辑补全 category/identity/issue 字段
            var evaluateResult = await EvaluateAsync(history.IdCard, applyDate, ct);
            if (evaluateResult.IsFailure || evaluateResult.Value == null)
            {
                // 建档成功但评估失败会留下无类别/无发放月份的空档，必须显式失败由上层重试。
                LogError($"导入库建档后评估失败: HistoryId={historyId}, {evaluateResult.ErrorCode} {evaluateResult.Message}");
                return Result.Failure<long>(
                    evaluateResult.ErrorCode ?? ErrorCodes.UNKNOWN_ERROR,
                    $"导入库建档后评估失败: {evaluateResult.Message}");
            }
            {
                var eval = evaluateResult.Value;
                var updateSql = @"
                    UPDATE nc_biz_elderly_applications SET
                        category = $1, identity_flag = $2, identity_source = $3,
                        identity_effective_month = $4,
                        issue_start_month = $5, issue_amount = $6,
                        updated_at = NOW()
                    WHERE id = $7 AND deleted_at IS NULL";
                var updateResult = await _db.ExecuteNonQueryAsync(updateSql, ct,
                    eval.Category, eval.IdentityFlag, eval.IdentitySource,
                    eval.IdentityEffectiveMonth,
                    eval.IssueStartMonth, eval.IssueAmount,
                    newAppId);
                if (updateResult.IsFailure)
                {
                    LogError($"导入库建档后补全类别失败: NewApplicationId={newAppId}, {updateResult.ErrorCode} {updateResult.Message}");
                    return Result.Failure<long>(
                        updateResult.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                        $"导入库建档后补全类别失败: {updateResult.Message}");
                }
            }

            await tx.CommitAsync(ct);

            Logger.LogBusiness("从导入库建档",
                ("HistoryId", historyId),
                ("NewApplicationId", newAppId),
                ("Name", history.Name),
                ("ApplyDate", applyDate));

            return Result.Success(newAppId);
        }
        catch (Exception ex)
        {
            LogException(ex, "MigrateFromHistoryAsync");
            return Result.FromException<long>(ex);
        }
    }

    /// <inheritdoc />
    public async Task<Result<int>> MarkHistoryMigratedAsync(string idCard, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idCard))
            return Result.Failure<int>(ErrorCodes.VALIDATION_FAILED, "身份证不能为空");

        try
        {
            // 只标记不删除：停止明细表"实际发放"列依赖名册行读历史金额（删行即回退计发金额）。
            // Active→Stopped 后，各"待建档/在册"口径（status=Active 过滤）不再把它当名册待办。
            const string sql = @"UPDATE nc_biz_elderly_subsidy_history
                                 SET status = $2, stopped_at = NOW(), updated_at = NOW()
                                 WHERE id_card = $1 AND status = $3";
            var result = await _db.ExecuteNonQueryAsync(sql, ct, idCard.Trim(),
                ElderlyBenefitConstants.StatusStopped, ElderlyBenefitConstants.StatusActive);
            if (result.IsFailure)
                return Result.Failure<int>(result.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                    result.Message ?? "标记导入库记录失败");

            if (result.Value > 0)
                Logger.LogBusiness("导入台账标记已并入当前库",
                    ("IdCard", DataMasker.MaskIdCard(idCard)), ("MarkedCount", result.Value));
            return Result.Success(result.Value);
        }
        catch (Exception ex)
        {
            LogException(ex, "MarkHistoryMigratedAsync");
            return Result.FromException<int>(ex);
        }
    }

    /// <inheritdoc />
    public async Task<Result<int>> CreateDraftsForArchivedApplicationAsync(long applicationId, CancellationToken ct = default)
    {
        try
        {
            // 触发源档案：已完结 + 排除单人保（单人保档案不触发高龄联动，人员随家庭档案走）
            const string appSql = @"
                SELECT applicant_name, applicant_id_card, classification_result, address
                FROM nc_biz_applications
                WHERE id = $1 AND deleted_at IS NULL AND current_step = $2";
            var appResult = await _db.QuerySingleAsync<ArchivedApplicationRow>(appSql, ct, applicationId, WorkflowSteps.ARCHIVED);
            // 查询失败如实上抛：调用方（ApplicationService 归档联动）已有 IsFailure 分支，仅告警不阻断；
            // 折叠成 Success(0) 会把"数据库出错"报成"成功创建 0 份草稿"。
            // 查无此档案才是"无需创建"→ Success(0)
            if (appResult.IsFailure)
                return Result.Failure<int>(appResult.ErrorCode!, appResult.Message!);
            if (appResult.Value == null)
                return Result.Success(0);

            var app = appResult.Value;
            if (!string.IsNullOrEmpty(app.ClassificationResult)
                && ClassificationConstants.IsCodeSingleRescue(app.ClassificationResult))
            {
                LogInfo($"单人保档案不触发普惠高龄草稿联动: ApplicationId={applicationId}");
                return Result.Success(0);
            }

            // 候选人员 = 户主/申请人 + 共同生活成员（赡养抚养人不住本户不参与）；
            // 死亡豁免（登记∪有效申报，全库匹配）——已死亡不再建高龄草稿，由死亡情况说明联动卡承接
            string memberSql = @"
                SELECT DISTINCT m.name, m.id_card
                FROM nc_biz_family_members m
                WHERE m.application_id = $1 AND m.deleted_at IS NULL
                  AND m.id_card IS NOT NULL AND length(m.id_card) = 18
                  AND (m.is_applicant OR m.member_category = 'SharedLiving')
                  AND " + NotDeadSql("m.id_card");
            var membersResult = await _db.QueryAsync<ArchivedMemberRow>(memberSql, ct, applicationId);
            if (membersResult.IsFailure)
                return Result.Failure<int>(membersResult.ErrorCode!, membersResult.Message!);

            // 身份证去重合并候选名单
            var candidates = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var m in membersResult.Value ?? new List<ArchivedMemberRow>())
            {
                if (!string.IsNullOrWhiteSpace(m.IdCard) && !candidates.ContainsKey(m.IdCard))
                    candidates[m.IdCard] = m.Name ?? string.Empty;
            }

            var created = 0;

            // 批查已登记身份证（原逐人 CheckIdCardExistsAsync：每批一次 COUNT 往返；= ANY($1) 一次取全）
            var registeredSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // candidates.Keys.ToArray() 是 string[]（引用类型数组）：作为唯一实参会被 params object[] 按
            // normal form 当成形参数组本身 → 元素被摊成 $1..$N，$1 退化为首张卡，ANY($1) 报 42809
            //（2026-11-11 实测：完成归档即触发，位置 63 = 本 SQL 中 '=' 偏移；同型先例见
            // ReviewAge90.cs:1047 / BankFlowQueryService.cs:140 / SeedMergeService.cs:112）。
            var registeredResult = await _db.QueryAsync<string>(
                "SELECT id_card FROM nc_biz_elderly_applications WHERE id_card = ANY($1) AND deleted_at IS NULL",
                ct, new object[] { candidates.Keys.ToArray() });
            if (registeredResult.HasValue)
            {
                foreach (var c in registeredResult.Value)
                    if (!string.IsNullOrWhiteSpace(c)) registeredSet.Add(c.Trim());
            }

            foreach (var (idCard, name) in candidates)
            {
                // 满80周岁精确到月（口径与导入迁移 TryCreateElderlyBenefitsAsync 一致）
                var birthDate = IdCardValidator.ExtractBirthDate(idCard);
                if (birthDate == null) continue;
                var ageMonths = (DateTime.Today.Year - birthDate.Value.Year) * 12
                              + (DateTime.Today.Month - birthDate.Value.Month);
                if (ageMonths < ElderlyBenefitConstants.Threshold80 * 12) continue;

                // 查重：任意未删除登记记录（含停发历史）均视为已登记，不重复自动建
                if (registeredSet.Contains(idCard.Trim()))
                {
                    LogInfo($"归档联动跳过（已有普惠高龄登记）: {DataMasker.MaskName(name)}");
                    continue;
                }

                var eval = await EvaluateAsync(idCard, DateTime.Now, ct);
                if (eval.IsFailure || eval.Value == null)
                {
                    LogWarn($"归档联动评估失败（跳过）: {DataMasker.MaskName(name)}, {eval.Message}");
                    continue;
                }

                var segments = eval.Value.Payback?.Segments?
                    .Select(s => new ElderlyPaybackSegment
                    {
                        SegmentStartMonth = s.SegmentStartMonth,
                        SegmentEndMonth = s.SegmentEndMonth,
                        MonthlyAmount = s.MonthlyAmount,
                        Months = s.Months,
                        SegmentAmount = s.SegmentAmount
                    }).ToList() ?? new List<ElderlyPaybackSegment>();

                var elderlyApp = new ElderlyApplication
                {
                    Name = name,
                    IdCard = idCard,
                    Gender = eval.Value.Gender,
                    BirthDate = eval.Value.BirthDate,
                    HukouAddress = app.Address ?? string.Empty,
                    FamilyAddress = app.Address ?? string.Empty,
                    Category = eval.Value.Category,
                    IdentityFlag = eval.Value.IdentityFlag,
                    IdentitySource = eval.Value.IdentitySource,
                    IssueStartMonth = eval.Value.IssueStartMonth,
                    IssueAmount = eval.Value.IssueAmount,
                    Status = ElderlyBenefitConstants.StatusDraft,
                    ApplyDate = DateTime.Now
                };

                var createResult = await CreateAsync(elderlyApp, segments, ct);
                if (createResult.IsSuccess)
                {
                    created++;
                    Logger.LogBusiness("归档自动创建普惠高龄草稿",
                        ("ApplicationId", applicationId),
                        ("ElderlyId", createResult.Value),
                        ("Name", DataMasker.MaskName(name)),
                        ("Age", (ageMonths / 12).ToString()),
                        ("Category", eval.Value.Category));
                }
                else
                {
                    LogWarn($"归档联动创建草稿失败（继续处理其余成员）: {DataMasker.MaskName(name)}, {createResult.Message}");
                }
            }

            return Result.Success(created);
        }
        catch (Exception ex)
        {
            LogException(ex, "CreateDraftsForArchivedApplicationAsync");
            return Result.FromException<int>(ex);
        }
    }

    /// <inheritdoc />
    public async Task<Result<ElderlyPendingCounts>> GetPendingElderlyCountsAsync(CancellationToken ct = default)
    {
        try
        {
            // 人员集：已完结（排除单人保）档案的户主/申请人与共同生活成员（排除死亡登记），身份证去重；
            // 满80判定按身份证出生段精确到月；分流：
            //   待新增   = 无 Pending 复核 且正式表无 Confirmed 且名册无 Active
            //   需停旧增新 = 存在 Pending 复核（待办为复核队列的「已完结档案」子集，办结即消账）
            // 注意：persons 内拼 NotDeadSql（方法调用），故非常量串
            string sql = @"
                WITH target_apps AS (
                    SELECT a.id, a.applicant_id_card
                    FROM nc_biz_applications a
                    WHERE a.current_step = $3 AND a.deleted_at IS NULL
                      AND a.classification_result IS NOT NULL
                      AND a.classification_result <> ALL($1)
                ),
                persons AS (
                    SELECT DISTINCT ta.applicant_id_card AS id_card
                    FROM target_apps ta
                    WHERE ta.applicant_id_card IS NOT NULL AND length(ta.applicant_id_card) = 18
                      AND " + NotDeadSql("ta.applicant_id_card") + @"
                    UNION
                    SELECT DISTINCT m.id_card
                    FROM nc_biz_family_members m
                    JOIN target_apps ta ON ta.id = m.application_id
                    WHERE m.deleted_at IS NULL AND m.id_card IS NOT NULL AND length(m.id_card) = 18
                      AND (m.is_applicant OR m.member_category = 'SharedLiving')
                      AND " + NotDeadSql("m.id_card") + @"
                ),
                qualified AS (
                    SELECT DISTINCT p.id_card
                    FROM persons p
                    WHERE (SUBSTRING(p.id_card, 7, 4)::int * 12 + SUBSTRING(p.id_card, 11, 2)::int)
                        <= (EXTRACT(YEAR FROM CURRENT_DATE)::int * 12 + EXTRACT(MONTH FROM CURRENT_DATE)::int - $2)
                )
                SELECT
                    COUNT(*) FILTER (WHERE
                        NOT EXISTS (SELECT 1 FROM nc_biz_elderly_reviews r
                                    WHERE r.id_card = q.id_card AND r.status = $4 AND r.deleted_at IS NULL)
                        AND NOT EXISTS (SELECT 1 FROM nc_biz_elderly_applications e
                                        WHERE e.id_card = q.id_card AND e.deleted_at IS NULL AND e.status = $5)
                        AND NOT EXISTS (SELECT 1 FROM nc_biz_elderly_subsidy_history h
                                        WHERE h.id_card = q.id_card AND h.status = $6)) AS pending_new,
                    COUNT(*) FILTER (WHERE
                        EXISTS (SELECT 1 FROM nc_biz_elderly_reviews r
                                WHERE r.id_card = q.id_card AND r.status = $4 AND r.deleted_at IS NULL)) AS pending_transfer
                FROM qualified q";

            var excludeCodes = new[]
            {
                ClassificationConstants.RuralLowIncomeSingle,
                ClassificationConstants.UrbanLowIncomeSingle
            };
            // 满80周岁门槛（月数）：与 C# 侧 Threshold80 常量同源，禁止在 SQL 内写死 960
            var thresholdMonths = ElderlyBenefitConstants.Threshold80 * 12;
            var result = await _db.QuerySingleAsync<ElderlyPendingCounts>(sql, ct, excludeCodes, thresholdMonths, WorkflowSteps.ARCHIVED, ElderlyBenefitConstants.ReviewStatusPending, ElderlyBenefitConstants.StatusConfirmed, ElderlyBenefitConstants.StatusActive);
            if (result.IsFailure)
                return Result.Failure<ElderlyPendingCounts>(result.ErrorCode!, result.Message!);

            return Result.Success(result.Value ?? new ElderlyPendingCounts());
        }
        catch (Exception ex)
        {
            LogException(ex, "GetPendingElderlyCountsAsync");
            return Result.FromException<ElderlyPendingCounts>(ex);
        }
    }

    /// <inheritdoc />
    public async Task<Result<List<ElderlyPendingItem>>> GetPendingElderlyListAsync(CancellationToken ct = default)
    {
        try
        {
            // 人员集与 GetPendingElderlyCountsAsync 完全同口径：
            // 已完结（排除单人保）档案的户主/申请人与共同生活成员（死亡豁免：登记∪有效申报全库匹配），身份证去重优先户主；
            // 满80判定按身份证出生段精确到月；分流：
            //   待新增   = 无 Pending 复核 且正式表无 Confirmed 且名册无 Active
            //   需停旧增新 = 存在 Pending 复核（办结后队列置 Completed，该人自动退出列表）
            // 附带正式表在享ID/历史名册ID/复核记录ID，供跳转办理。
            // 注意：persons 内拼 NotDeadSql（方法调用），故非常量串
            string sql = @"
                WITH target_apps AS (
                    SELECT a.id, a.application_no, a.applicant_id_card, a.applicant_name
                    FROM nc_biz_applications a
                    WHERE a.current_step = $3 AND a.deleted_at IS NULL
                      AND a.classification_result IS NOT NULL
                      AND a.classification_result <> ALL($1)
                ),
                persons AS (
                    SELECT DISTINCT ta.id AS application_id, ta.application_no,
                           ta.applicant_id_card AS id_card, ta.applicant_name AS name, '户主' AS member_role
                    FROM target_apps ta
                    WHERE ta.applicant_id_card IS NOT NULL AND length(ta.applicant_id_card) = 18
                      AND " + NotDeadSql("ta.applicant_id_card") + @"
                    UNION
                    SELECT DISTINCT ta.id, ta.application_no,
                           m.id_card, m.name, '共同生活成员' AS member_role
                    FROM nc_biz_family_members m
                    JOIN target_apps ta ON ta.id = m.application_id
                    WHERE m.deleted_at IS NULL AND m.id_card IS NOT NULL AND length(m.id_card) = 18
                      AND (m.is_applicant OR m.member_category = 'SharedLiving')
                      AND " + NotDeadSql("m.id_card") + @"
                ),
                dedup AS (
                    SELECT DISTINCT ON (p.id_card)
                           p.application_id, p.application_no, p.id_card, p.name, p.member_role
                    FROM persons p
                    ORDER BY p.id_card, (p.member_role = '户主') DESC, p.application_id
                ),
                qualified AS (
                    SELECT d.application_id, d.application_no, d.id_card, d.name, d.member_role
                    FROM dedup d
                    WHERE (SUBSTRING(d.id_card, 7, 4)::int * 12 + SUBSTRING(d.id_card, 11, 2)::int)
                        <= (EXTRACT(YEAR FROM CURRENT_DATE)::int * 12 + EXTRACT(MONTH FROM CURRENT_DATE)::int - $2)
                ),
                with_status AS (
                    SELECT q.application_id, q.application_no, q.id_card, q.name, q.member_role,
                           e.id AS elderly_application_id, e.application_no AS elderly_application_no,
                           h.id AS history_id, rv.id AS review_id
                    FROM qualified q
                    LEFT JOIN nc_biz_elderly_applications e
                           ON e.id_card = q.id_card AND e.deleted_at IS NULL AND e.status = $4
                    LEFT JOIN nc_biz_elderly_subsidy_history h ON h.id_card = q.id_card AND h.status = $5
                    LEFT JOIN LATERAL (
                        SELECT id FROM nc_biz_elderly_reviews r
                        WHERE r.id_card = q.id_card AND r.status = $8 AND r.deleted_at IS NULL
                        ORDER BY id LIMIT 1) rv ON TRUE
                )
                SELECT application_id, application_no, id_card, name, member_role,
                       elderly_application_id, elderly_application_no, history_id, review_id,
                       CASE WHEN review_id IS NOT NULL THEN $7
                            WHEN elderly_application_id IS NULL AND history_id IS NULL THEN $6
                            ELSE NULL END AS pending_type
                FROM with_status
                WHERE review_id IS NOT NULL OR (elderly_application_id IS NULL AND history_id IS NULL)
                ORDER BY pending_type, name, id_card";

            var excludeCodes = new[]
            {
                ClassificationConstants.RuralLowIncomeSingle,
                ClassificationConstants.UrbanLowIncomeSingle
            };
            var thresholdMonths = ElderlyBenefitConstants.Threshold80 * 12;
            var result = await _db.QueryAsync<ElderlyPendingRow>(sql, ct, excludeCodes, thresholdMonths, WorkflowSteps.ARCHIVED,
            ElderlyBenefitConstants.StatusConfirmed, ElderlyBenefitConstants.StatusActive,
            ElderlyBenefitConstants.PendingTypeNew, ElderlyBenefitConstants.PendingTypeTransfer,
            ElderlyBenefitConstants.ReviewStatusPending);
            if (result.IsFailure)
                return Result.Failure<List<ElderlyPendingItem>>(result.ErrorCode!, result.Message!);

            // 调试日志：SQL 原始返回行数（按分流聚合计数，避免逐行 dump 淹没日志）
            var rawRows = result.Value ?? new List<ElderlyPendingRow>();
            var rawNew = rawRows.Count(r => r.PendingType == ElderlyBenefitConstants.PendingTypeNew);
            LogInfo($"下月待办-SQL原始返回: {rawRows.Count} 行（待新增={rawNew}，停旧增新={rawRows.Count - rawNew}）");

            var items = new List<ElderlyPendingItem>();
            foreach (var r in result.Value ?? new List<ElderlyPendingRow>())
            {
                var item = new ElderlyPendingItem
                {
                    PendingType = string.IsNullOrEmpty(r.PendingType) ? ElderlyBenefitConstants.PendingTypeNew : r.PendingType,
                    Name = r.Name ?? string.Empty,
                    IdCard = r.IdCard ?? string.Empty,
                    MemberRole = r.MemberRole ?? string.Empty,
                    SourceApplicationId = r.ApplicationId,
                    SourceApplicationNo = r.ApplicationNo ?? string.Empty,
                    ElderlyApplicationId = r.ElderlyApplicationId,
                    ElderlyApplicationNo = r.ElderlyApplicationNo ?? string.Empty,
                    HistoryId = r.HistoryId,
                    ReviewId = r.ReviewId,
                    Gender = IdCardValidator.ExtractGender(r.IdCard ?? string.Empty) ?? string.Empty
                };

                var birthDate = IdCardValidator.ExtractBirthDate(r.IdCard ?? string.Empty);
                item.BirthDate = birthDate;
                if (birthDate.HasValue)
                {
                    var today = DateTime.Today;
                    var age = today.Year - birthDate.Value.Year;
                    if (birthDate.Value.Date > today.AddYears(-age)) age--;
                    item.Age = age;
                }

                items.Add(item);
            }

            LogInfo($"下月待办明细加载完成: 共 {items.Count} 人（待新增={items.Count(i => !i.IsTransfer)}，停旧增新={items.Count(i => i.IsTransfer)}）");
            return Result.Success(items);
        }
        catch (Exception ex)
        {
            LogException(ex, "GetPendingElderlyListAsync");
            return Result.FromException<List<ElderlyPendingItem>>(ex);
        }
    }

    /// <inheritdoc />
    public async Task<Result<Dictionary<string, decimal>>> GetHistorySubsidyAmountsAsync(IEnumerable<string> idCards, CancellationToken ct = default)
    {
        var idCardList = idCards?
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.Ordinal)
            .ToList() ?? new List<string>();
        if (idCardList.Count == 0)
            return Result.Success(new Dictionary<string, decimal>());

        try
        {
            var sql = @"SELECT id_card, subsidy_amount
                        FROM nc_biz_elderly_subsidy_history
                        WHERE id_card = ANY($1)
                        ORDER BY data_year DESC NULLS LAST, id";
            // idCardList 是 List<string>：直接传递（展开为单个 text[] 参数）。
        // 勿改为 .ToArray()——单个 string[] 实参会因数组协变被当作 params 形参数组本身，
        // 导致 $1 退化为首个标量，ANY($1) 报 42809（同 NewPermissionService 重建 DELETE 的教训）。
        var result = await _db.QueryAsync<HistorySubsidyAmountRow>(sql, ct, idCardList);
            if (result.IsFailure)
                return Result.Failure<Dictionary<string, decimal>>(result.ErrorCode!, result.Message!);

            var map = new Dictionary<string, decimal>(StringComparer.Ordinal);
            foreach (var row in result.Value ?? new List<HistorySubsidyAmountRow>())
            {
                // 同身份证多条时取最新 data_year（排序已保证首条最新）
                if (!map.ContainsKey(row.IdCard) && row.SubsidyAmount.HasValue)
                    map[row.IdCard] = row.SubsidyAmount.Value;
            }
            LogInfo($"历史档案发放金额读取: 请求 {idCardList.Count} 人, 命中 {map.Count} 人");
            return Result.Success(map);
        }
        catch (Exception ex)
        {
            LogException(ex, "GetHistorySubsidyAmountsAsync");
            return Result.FromException<Dictionary<string, decimal>>(ex);
        }
    }

    /// <summary>历史名册发放金额行（snake_case 列自动映射）</summary>
    private sealed class HistorySubsidyAmountRow
    {
        public string IdCard { get; set; } = string.Empty;
        public decimal? SubsidyAmount { get; set; }
    }

    /// <summary>归档联动用：触发源档案行（snake_case 列自动映射）</summary>
    private sealed class ArchivedApplicationRow
    {
        public string ApplicantName { get; set; } = string.Empty;
        public string ApplicantIdCard { get; set; } = string.Empty;
        public string? ClassificationResult { get; set; }
        public string? Address { get; set; }
    }

    /// <summary>归档联动用：家庭成员行</summary>
    private sealed class ArchivedMemberRow
    {
        public string Name { get; set; } = string.Empty;
        public string IdCard { get; set; } = string.Empty;
    }

    /// <summary>下月待办明细行（snake_case 列自动映射 PascalCase 属性）</summary>
    private sealed class ElderlyPendingRow
    {
        public long ApplicationId { get; set; }
        public string ApplicationNo { get; set; } = string.Empty;
        public string IdCard { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string MemberRole { get; set; } = string.Empty;
        public long ElderlyApplicationId { get; set; }
        public string ElderlyApplicationNo { get; set; } = string.Empty;
        public long HistoryId { get; set; }
        public long ReviewId { get; set; }
        public string PendingType { get; set; } = string.Empty;
    }
}
