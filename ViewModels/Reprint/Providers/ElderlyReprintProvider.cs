using NewCosmos.Constants;
using NewCosmos.Models.Entities;
using NewCosmos.Models.Results;
using NewCosmos.Services.Domain.ElderlyBenefits;

namespace NewCosmos.ViewModels.Reprint.Providers;

/// <summary>
/// 普惠高龄域补打策略（自 ElderlyReprintViewModel 平移）：
/// 已确认+已停发双状态合并搜索 + ElderlyPrintDataBuilder 字段构建。
/// <para>
/// 业务方向（New=新增 / Stop=停发）是该域的一等概念：新增事件取受理日期（apply_date），
/// 停发事件取实际停发日期（actual_stop_date）；停发记录的业务时间必须是停发日期，
/// 否则补打中心的月份过滤会把停发名单滤掉；同档案同月既有新增又有停发时按 (BusinessId, Direction) 保留两条。
/// </para>
/// </summary>
public class ElderlyReprintProvider : IReprintDomainProvider
{
    public const string DomainKeyConst = "ElderlyBenefits";

    private readonly IElderlyApplicationService _applicationService;

    public ElderlyReprintProvider(IElderlyApplicationService applicationService)
    {
        _applicationService = applicationService;
    }

    public string DomainKey => DomainKeyConst;
    public string DisplayName => "普惠高龄";
    public ReprintDomainMode Mode => ReprintDomainMode.ArchiveSet;
    public ReprintMonthWindow MonthWindow => ReprintMonthWindow.NaturalMonth;

    public async Task<Result<List<ReprintArchiveItem>>> SearchByPersonAsync(
        string keyword, int limit = 20, CancellationToken ct = default, string? direction = null)
    {
        if (limit <= 0) limit = 20;
        // 全局搜索：同时查询 Confirmed 和 Stopped 两个状态源并合并；keyword 为空 = 默认最近名单
        var kw = string.IsNullOrWhiteSpace(keyword) ? null : keyword.Trim();
        var dir = ReprintDirections.Normalize(direction);
        var wantNew = dir != ReprintDirections.Stop;
        var wantStop = dir != ReprintDirections.New;

        Result<PagedResult<ElderlyApplication>>? confirmedResult = null;
        Result<PagedResult<ElderlyApplication>>? stoppedResult = null;
        if (wantNew)
            confirmedResult = await _applicationService.GetPagedAsync(kw!, ElderlyBenefitConstants.StatusConfirmed, 1, limit, ct);
        if (wantStop)
            stoppedResult = await _applicationService.GetPagedAsync(kw!, ElderlyBenefitConstants.StatusStopped, 1, limit, ct);

        // 所请求方向全部失败才显式失败（对齐 §6 禁止吞异常返回空集合）；单侧失败容忍为该方向无数据
        var confirmedFailed = wantNew && confirmedResult!.IsFailure;
        var stoppedFailed = wantStop && stoppedResult!.IsFailure;
        if ((!wantNew || confirmedFailed) && (!wantStop || stoppedFailed))
        {
            var failure = confirmedFailed ? confirmedResult : stoppedResult;
            return Result.Failure<List<ReprintArchiveItem>>(
                failure?.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                failure?.Message ?? "普惠高龄搜索失败");
        }

        var items = new List<ReprintArchiveItem>();
        if (confirmedResult is { HasValue: true })
        {
            items.AddRange((confirmedResult.Value?.Items ?? new List<ElderlyApplication>()).Select(app =>
                ToItem(app, ReprintDirections.New, NewBusinessTimeOf(app))));
        }

        if (stoppedResult is { HasValue: true })
        {
            items.AddRange((stoppedResult.Value?.Items ?? new List<ElderlyApplication>()).Select(app =>
                ToItem(app, ReprintDirections.Stop, StopBusinessTimeOf(app))));
        }

        return Result.Success(items
            .GroupBy(item => item.RecordKey, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderByDescending(item => item.BusinessTime)
            .Take(limit)
            .ToList());
    }

    public async Task<Result<List<ReprintArchiveItem>>> SearchByMonthAsync(
        int year, int month, int limit = 200, CancellationToken ct = default, string? direction = null)
    {
        if (limit <= 0) limit = 200;
        var dir = ReprintDirections.Normalize(direction);
        var wantNew = dir != ReprintDirections.Stop;
        var wantStop = dir != ReprintDirections.New;

        // 服务端按月查询（新增=apply_date 月、停发=actual_stop_date 月，域内既有口径）。
        // 新增方向：统一走「当月真正新增」单点口径（ElderlyNewArchiveFilter，含排除补录档），
        // 与月报新增明细/主页卡片同源——补打中心按月名单不再列出导入名册补录档与已故补录档；
        // 停发方向：excludeImported=false，与停发明细名单口径一致。
        Result<List<ElderlyApplication>>? confirmedResult = null;
        Result<List<ElderlyApplication>>? stoppedResult = null;
        if (wantNew)
            confirmedResult = await _applicationService.GetByMonthAsync(year, month, false, null, excludeImported: true, ct);
        if (wantStop)
            stoppedResult = await _applicationService.GetByMonthAsync(year, month, true, null, excludeImported: false, ct);

        var confirmedFailed = wantNew && confirmedResult!.IsFailure;
        var stoppedFailed = wantStop && stoppedResult!.IsFailure;
        if ((!wantNew || confirmedFailed) && (!wantStop || stoppedFailed))
        {
            var failure = confirmedFailed ? confirmedResult : stoppedResult;
            return Result.Failure<List<ReprintArchiveItem>>(
                failure?.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                failure?.Message ?? "普惠高龄按月查询失败");
        }

        var items = new List<ReprintArchiveItem>();
        if (confirmedResult is { HasValue: true })
        {
            // 当月新增事件：业务日期取受理日期；即使该档案现已停发，只要该月是它的新增月仍归新增方向。
            items.AddRange((confirmedResult.Value ?? new List<ElderlyApplication>()).Select(app =>
                ToItem(app, ReprintDirections.New, NewBusinessTimeOf(app))));
        }

        if (stoppedResult is { HasValue: true })
        {
            // 当月停发事件：业务日期取实际停发日期（月份过滤按此日期保留停发记录）。
            items.AddRange((stoppedResult.Value ?? new List<ElderlyApplication>()).Select(app =>
                ToItem(app, ReprintDirections.Stop, StopBusinessTimeOf(app))));
        }

        return Result.Success(items
            .GroupBy(item => item.RecordKey, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderByDescending(item => item.BusinessTime)
            .Take(limit)
            .ToList());
    }

    public async Task<Result<ReprintArchivePayload>> PrepareAsync(
        long businessId, CancellationToken ct = default, string? direction = null)
    {
        var result = await _applicationService.GetByIdAsync(businessId, ct);
        if (result.IsFailure || result.Value == null)
            return Result.Failure<ReprintArchivePayload>("ARCHIVE_DATA_INCOMPLETE", "加载该记录数据失败，请确认数据完整");
        var app = result.Value;
        var dir = ResolveDirection(direction, app);

        var fields = ElderlyPrintDataBuilder.BuildSingleFields(app);

        return Result.Success(new ReprintArchivePayload(
            DomainKey,
            businessId,
            app.Name ?? "",
            app.IdCard ?? "",
            // 按业务方向决定模板分类：新增→「普惠高龄/新增」，停发→「普惠高龄/停止」；
            // 未指定方向时按当前档案状态推断（已停发→Stop，其余→New）。
            dir,
            app.Status ?? "",
            fields,
            new List<Dictionary<string, string>>(),
            null));
    }

    private static ReprintArchiveItem ToItem(ElderlyApplication app, string direction, DateTime businessTime) => new(
        DomainKeyConst,
        app.Id,
        app.Name ?? "",
        app.IdCard ?? "",
        app.ApplicationNo ?? "",
        app.Status ?? "",
        businessTime,
        direction == ReprintDirections.Stop ? "已停发" : "已确认",
        direction);

    /// <summary>未指定方向时按当前状态推断（已停发→Stop，其余→New）；指定方向时以指定为准。</summary>
    private static string ResolveDirection(string? requested, ElderlyApplication app)
        => ReprintDirections.Normalize(requested)
           ?? (string.Equals(app.Status, ElderlyBenefitConstants.StatusStopped, StringComparison.Ordinal)
               ? ReprintDirections.Stop
               : ReprintDirections.New);

    private static DateTime NewBusinessTimeOf(ElderlyApplication app)
        => app.ApplyDate ?? app.ConfirmedAt ?? app.CreatedAt ?? DateTime.MinValue;

    private static DateTime StopBusinessTimeOf(ElderlyApplication app)
        => app.ActualStopDate ?? app.ApplyDate ?? app.ConfirmedAt ?? app.CreatedAt ?? DateTime.MinValue;
}
