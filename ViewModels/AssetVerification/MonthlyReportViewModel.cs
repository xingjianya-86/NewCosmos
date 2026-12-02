using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NewCosmos.Constants;
using NewCosmos.Helpers;
using NewCosmos.Models.NavigationData;
using NewCosmos.Services.Core;
using NewCosmos.Services.Domain.AssetVerification;
using NewCosmos.Services.System;
using NewCosmos.ViewModels.Base;

namespace NewCosmos.ViewModels.AssetVerification;

public partial class MonthlyReportViewModel : ViewModelBase
{
    private readonly IAssetVerificationService _verificationService;
    private readonly IDialogService _dialogService;
    private readonly ILoggerService _logger;
    private readonly IServiceProvider _serviceProvider;
    private readonly AddressResolver _addressResolver;
    private readonly IDictCacheService _dictCacheService;

    [ObservableProperty]
    private int _selectedYear;

    [ObservableProperty]
    private int? _selectedMonth;

    [ObservableProperty]
    private string _periodText = string.Empty;

    [ObservableProperty]
    private int _totalCount;

    [ObservableProperty]
    private int _submittedCount;

    [ObservableProperty]
    private int _hasReportCount;

    [ObservableProperty]
    private int _archivedCount;

    [ObservableProperty]
    private int _rejectedCount;

    [ObservableProperty]
    private bool _isMonthSelected;

    /// <summary>仅导出状态筛选命中的人员，不展开同户其他状态成员（默认整户名册）</summary>
    [ObservableProperty]
    private bool _onlyCurrentStatusPersons;

    // ===== 周报支持 =====
    [ObservableProperty]
    private ReportPeriodMode _reportMode;

    [ObservableProperty]
    private bool _isWeeklyMode;

    /// <summary>周报模式下的自选起始日（含当天）；月报模式不使用。</summary>
    private DateTime _customStartDate;

    /// <summary>周报模式下的自选结束日（含当天）；月报模式不使用。</summary>
    private DateTime _customEndDate;

    /// <summary>年月切换时整体重置起止区间的同步标志，避免中间态触发统计。</summary>
    private bool _isSyncingRange;

    public DateTime CustomStartDate
    {
        get => _customStartDate;
        set
        {
            if (_customStartDate == value) return;
            _customStartDate = value;
            if (_isSyncingRange) return;
            OnPropertyChanged();
            ApplyRangeChanged();
        }
    }

    public DateTime CustomEndDate
    {
        get => _customEndDate;
        set
        {
            if (_customEndDate == value) return;
            _customEndDate = value;
            if (_isSyncingRange) return;
            OnPropertyChanged();
            ApplyRangeChanged();
        }
    }

    public bool CanExport => SelectedMonth.HasValue;

    /// <summary>所选起止是否恰为一个自然周（周一~周日）。</summary>
    public bool IsWholeWeekRange =>
        IsWeeklyMode
        && CustomStartDate.DayOfWeek == DayOfWeek.Monday
        && CustomEndDate.Date == CustomStartDate.Date.AddDays(6);

    public string TotalLabel =>
        !IsWeeklyMode ? "本月合计" : IsWholeWeekRange ? "本周合计" : "区间合计";

    public string ReportTypeLabel => IsWeeklyMode ? "周报" : "月报";

    public List<int> YearOptions { get; } = Enumerable.Range(DateTime.Now.Year - 5, 11).ToList();

    public List<int?> MonthOptions { get; } = new() { null, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 };

    public MonthlyReportViewModel(
        IAssetVerificationService verificationService,
        IDialogService dialogService,
        ILoggerService logger,
        IServiceProvider serviceProvider,
        AddressResolver addressResolver,
        IDictCacheService dictCacheService)
    {
        _verificationService = verificationService;
        _dialogService = dialogService;
        _logger = logger;
        _serviceProvider = serviceProvider;
        _addressResolver = addressResolver;
        _dictCacheService = dictCacheService;

        Title = "核查月报表";

        // 默认选中当前月
        _selectedYear = DateTime.Now.Year;
        _selectedMonth = DateTime.Now.Month;

        RefreshModeAndWeeks();
    }

    #region 抽象属性实现
    protected override IServiceProvider ServiceProvider => _serviceProvider;
    protected override ILoggerService Logger => _logger;
    #endregion

    partial void OnSelectedYearChanged(int value)
    {
        RefreshModeAndWeeks();
    }

    partial void OnSelectedMonthChanged(int? value)
    {
        IsMonthSelected = value.HasValue;
        RefreshModeAndWeeks();
    }

    private void ApplyRangeChanged()
    {
        // 年月切换时内部整体重置起止，两个字段都写好后再通知，避免中间态（新起 + 旧止）触发统计。
        if (_isSyncingRange)
        {
            return;
        }

        OnPropertyChanged(nameof(IsWholeWeekRange));
        OnPropertyChanged(nameof(TotalLabel));
        UpdatePeriodText();
    }

    private void RefreshModeAndWeeks()
    {
        if (!SelectedMonth.HasValue)
        {
            ReportMode = ReportPeriodMode.Monthly;
            IsWeeklyMode = false;
            UpdatePeriodText();
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(IsWholeWeekRange));
            OnPropertyChanged(nameof(TotalLabel));
            OnPropertyChanged(nameof(ReportTypeLabel));
            OnPropertyChanged(nameof(CanExport));
            return;
        }

        ReportMode = ReportPeriodHelper.GetMode(SelectedYear, SelectedMonth.Value);
        IsWeeklyMode = ReportMode == ReportPeriodMode.Weekly;

        if (IsWeeklyMode)
        {
            // 默认区间 = 所选月第一个自然周（周一~周日），与旧版默认选中第一周一致。
            var firstWeek = ReportPeriodHelper
                .GetWeeksInMonth(SelectedYear, SelectedMonth.Value)
                .FirstOrDefault();

            if (firstWeek != null)
            {
                _isSyncingRange = true;
                try
                {
                    CustomStartDate = firstWeek.StartDate;
                    CustomEndDate = firstWeek.EndDate;
                }
                finally
                {
                    _isSyncingRange = false;
                }
            }
            else
            {
                var monday = new DateTime(SelectedYear, SelectedMonth.Value, 1);
                while (monday.DayOfWeek != DayOfWeek.Monday)
                {
                    monday = monday.AddDays(1);
                }

                _isSyncingRange = true;
                try
                {
                    CustomStartDate = monday;
                    CustomEndDate = monday.AddDays(6);
                }
                finally
                {
                    _isSyncingRange = false;
                }
            }
        }

        UpdatePeriodText();
        Title = IsWeeklyMode ? "核查周报表" : "核查月报表";
        OnPropertyChanged(nameof(CustomStartDate));
        OnPropertyChanged(nameof(CustomEndDate));
        OnPropertyChanged(nameof(IsWholeWeekRange));
        OnPropertyChanged(nameof(TotalLabel));
        OnPropertyChanged(nameof(ReportTypeLabel));
        OnPropertyChanged(nameof(CanExport));
    }

    private void UpdatePeriodText()
    {
        if (IsWeeklyMode)
        {
            var (start, end) = ResolvePeriodRange();
            var lastDay = end.AddDays(-1);
            var prefix = IsWholeWeekRange ? "A线 核查周期（周报）" : "自定义区间";
            PeriodText = $"{prefix}：{start:yyyy-MM-dd} ~ {lastDay:yyyy-MM-dd}";
        }
        else if (SelectedMonth.HasValue)
        {
            var (start, end) = GetALinePeriod(SelectedYear, SelectedMonth);
            var lastDay = end.AddDays(-1);
            PeriodText = $"A线 核查周期：{start:yyyy-MM-dd} ~ {lastDay:yyyy-MM-dd}";
        }
        else
        {
            var (start, end) = ALinePeriodHelper.GetYearPeriod(SelectedYear);
            var lastDay = end.AddDays(-1);
            PeriodText = $"A线 核查年份：{SelectedYear}年（{start:yyyy-MM-dd} ~ {lastDay:yyyy-MM-dd}）";
        }
    }

    /// <summary>
    /// 解析当前统计/导出区间，返回 (起始日含, 排他上界)：
    /// 周报 = 自选起止日期（结束日次日的 00:00）；月报 = A 线周期。
    /// </summary>
    private (DateTime start, DateTime end) ResolvePeriodRange()
    {
        if (IsWeeklyMode)
        {
            var start = CustomStartDate.Date;
            var end = CustomEndDate.Date;
            return (start, end.AddDays(1));
        }

        return GetALinePeriod(SelectedYear, SelectedMonth);
    }

    private static (DateTime start, DateTime end) GetALinePeriod(int year, int? month)
    {
        return month.HasValue
            ? ALinePeriodHelper.GetPeriod(year, month.Value)
            : ALinePeriodHelper.GetYearPeriod(year);
    }

    [RelayCommand]
    private async Task LoadStatsAsync()
    {
        if (!SelectedMonth.HasValue) return;

        if (IsWeeklyMode && CustomStartDate.Date > CustomEndDate.Date)
        {
            ErrorMessage = "起始日期不能晚于结束日期";
            return;
        }

        await ExecuteAsync(async ct =>
        {
            var (start, end) = ResolvePeriodRange();

            var result = await _verificationService.GetStatsByDateRangeAsync(start, end, ct);
            if (result.IsFailure || result.Value == null)
            {
                // 失败不置 0：保留上次统计并显式提示，避免“查询失败”被当成“本月无人”
                ErrorMessage = "核查统计加载失败: " + (result.Message ?? "未知错误");
                return;
            }

            TotalCount = result.Value.TotalCount;
            SubmittedCount = result.Value.SubmittedCount;
            HasReportCount = result.Value.HasReportCount;
            ArchivedCount = result.Value.ArchivedCount;
            RejectedCount = result.Value.RejectedCount;
            ErrorMessage = null;
        }, "加载统计...");
    }

    [RelayCommand]
    private async Task ExportPendingAsync() => await NavigateToOutputAsync("0", "已提交申请");

    [RelayCommand]
    private async Task ExportCompletedAsync() => await NavigateToOutputAsync("1", "有报告未建档");

    [RelayCommand]
    private async Task ExportAllMonthlyAsync() => await NavigateToOutputAsync(null, "全部导出");

    [RelayCommand]
    private async Task ExportAllHasReportAsync() =>
        await ExportAllByStatusAsync("1", "有报告未建档", "加载全部有报告未建档数据...");

    [RelayCommand]
    private async Task ExportAllSubmittedAsync() =>
        await ExportAllByStatusAsync("0", "已提交申请", "加载全部已提交申请数据...");

    /// <summary>
    /// 全局导出指定核查状态人员（不限月份，与"有报告未建档"全局导出同口径）：
    /// 全时间范围分页拉取 → 同户全员展开（家庭成员随户主一并带出）→ 按身份证去重保留最新 → 跳转打印输出页。
    /// </summary>
    private async Task ExportAllByStatusAsync(string status, string label, string loadingText)
    {
        await ExecuteAsync(async ct =>
        {
            _logger.LogBusiness($"导出全部{label}人员");

            var startDate = UIConstants.FullRangeStart;
            var endDate = UIConstants.FullRangeEnd;

            // 分页拉全（单点：PagedQueryHelper.FetchAllPagesAsync）
            var fetchResult = await PagedQueryHelper.FetchAllPagesAsync<AssetVerificationTask>(
                (page, size, token) => _verificationService.SearchByDateRangePagedAsync(
                    startDate, endDate, null, status, page, size, token),
                $"加载{label}数据失败", ct);
            if (fetchResult.IsFailure)
            {
                ErrorMessage = fetchResult.Message;
                return;
            }
            var allItems = fetchResult.Value;

            if (allItems.Count == 0)
            {
                await _dialogService.DisplayAlertAsync("提示", $"没有{label}的数据", "确定");
                return;
            }

            // 默认同户全员展开（含各状态成员行）；勾选“仅当前状态人员”时保持状态筛选结果
            var beforeCount = allItems.Count;
            if (!OnlyCurrentStatusPersons)
                allItems = await ExpandHasReportFamilyMembersAsync(allItems, ct);
            _logger.LogBusiness($"导出全部{label}人员",
                ("TotalCount", beforeCount),
                ("ExpandedCount", allItems.Count),
                ("RosterScope", OnlyCurrentStatusPersons ? "当前状态人员" : "整户名册"));

            var dedupedItems = allItems
                .GroupBy(x => x.ArchiveIdCard)
                .Select(g => g.OrderByDescending(x => x.CreatedAt).First())
                .ToList();

            _logger.LogBusiness($"导出全部{label}人员",
                ("DedupedCount", dedupedItems.Count));

            // 预加载地址数据
            var communityCodes = dedupedItems
                .Where(x => !string.IsNullOrWhiteSpace(x.Community))
                .Select(x => x.Community!);
            await _addressResolver.WarmupAsync(communityCodes, CancellationToken);

            // 整档入口：先清文书模式上下文，防上一次「仅出文书」的静态残留被继承
            PrintNavigationData.ClearDocumentMode();
            PrintNavigationData.BusinessType = PrintBusinessTypes.AssetVerificationMonthlyReport;
            PrintNavigationData.BusinessId = null;
            PrintNavigationData.Classification = ClassificationConstants.AssetVerification;
            PrintNavigationData.FieldData = new Dictionary<string, string>
            {
                ["REPORT_PERIOD"] = "全部月份",
                ["REPORT_ROSTER_SCOPE"] = OnlyCurrentStatusPersons ? "当前状态人员" : "整户名册",
                ["REPORT_LABEL"] = label,
                ["REPORT_START_DATE"] = UIConstants.FullRangeStart.ToString("yyyy-MM-dd"),
                ["REPORT_END_DATE"] = UIConstants.FullRangeEnd.ToString("yyyy-MM-dd")
            };
            PrintNavigationData.TableData = dedupedItems.OrderBy(x => x.HeadIdCard).ThenBy(x => x.Relationship == "Head" ? 0 : x.Relationship == "Spouse" ? 1 : 2).Select(x =>
            {
                var fullAddress = _addressResolver.BuildAddress(x.Community, x.FamilyAddress);
                return new Dictionary<string, string>
                {
                    [FieldKeys.FAMILY_MEMBER_NAME] = x.ArchiveName ?? "",
                    [FieldKeys.FAMILY_MEMBER_ID_CARD] = x.ArchiveIdCard ?? "",
                    [FieldKeys.FAMILY_MEMBER_ADDRESS] = fullAddress,
                    [FieldKeys.FAMILY_MEMBER_RELATION] = _dictCacheService.GetValue(DictionaryTypeCodes.FamilyRelationships, x.Relationship),
                    [FieldKeys.HEAD_ID_CARD] = x.HeadIdCard ?? ""
                };
            }).ToList();

            await NavigateToPageAsync<Pages.ArchiveManagement.ArchiveOutputPage>();
        }, loadingText);
    }

    private async Task NavigateToOutputAsync(string? statusFilter, string label)
    {
        if (!SelectedMonth.HasValue)
        {
            await _dialogService.DisplayAlertAsync("提示", "请先选择月份", "确定");
            return;
        }

        if (IsWeeklyMode && CustomStartDate.Date > CustomEndDate.Date)
        {
            await _dialogService.DisplayAlertAsync("提示", "起始日期不能晚于结束日期", "确定");
            return;
        }

        await ExecuteAsync(async ct =>
        {
            var (start, end) = ResolvePeriodRange();

            var periodDesc = IsWeeklyMode
                ? (IsWholeWeekRange
                    ? $"{ReportPeriodHelper.GetWeekYear(start)}年第{ReportPeriodHelper.GetWeekOfYear(start)}周"
                    : $"{start:yyyy-MM-dd}~{CustomEndDate.Date:yyyy-MM-dd}")
                : $"{SelectedYear}年{SelectedMonth!.Value}月";

            _logger.LogBusiness($"核查报表-{label}",
                ("Year", SelectedYear), ("Month", SelectedMonth!.Value),
                ("StartDate", start.ToString("yyyy-MM-dd")),
                ("EndDate", end.AddDays(-1).ToString("yyyy-MM-dd")),
                ("PeriodType", IsWeeklyMode ? "weekly" : "monthly"),
                ("Status", statusFilter ?? "全部"));

            // 分页拉全（单点：PagedQueryHelper.FetchAllPagesAsync）
            var fetchResult = await PagedQueryHelper.FetchAllPagesAsync<AssetVerificationTask>(
                (page, size, token) => _verificationService.SearchByDateRangePagedAsync(
                    start, end, null, statusFilter, page, size, token),
                $"加载{label}数据失败", ct);
            if (fetchResult.IsFailure)
            {
                ErrorMessage = fetchResult.Message;
                return;
            }
            var allItems = fetchResult.Value;

            if (allItems.Count == 0)
            {
                await _dialogService.DisplayAlertAsync("提示", "没有可导出的数据", "确定");
                return;
            }

            // 默认整户名册；勾选“仅当前状态人员”时只保留状态筛选命中的人员
            var beforeCount = allItems.Count;
            if (!OnlyCurrentStatusPersons)
                allItems = await ExpandHasReportFamilyMembersAsync(allItems, ct);
            _logger.LogBusiness($"核查报表-名册范围-{label}",
                ("Before", beforeCount),
                ("After", allItems.Count),
                ("RosterScope", OnlyCurrentStatusPersons ? "当前状态人员" : "整户名册"));

            // 按身份证去重，只保留最新一条
            allItems = allItems
                .GroupBy(x => x.ArchiveIdCard)
                .Select(g => g.OrderByDescending(x => x.CreatedAt).First())
                .ToList();

            // 预加载社区名称
            var communityCodes = allItems
                .Where(x => !string.IsNullOrWhiteSpace(x.Community))
                .Select(x => x.Community!);
            await _addressResolver.WarmupAsync(communityCodes, CancellationToken);

            // 整档入口：先清文书模式上下文，防上一次「仅出文书」的静态残留被继承
            PrintNavigationData.ClearDocumentMode();
            PrintNavigationData.BusinessType = PrintBusinessTypes.AssetVerificationMonthlyReport;
            // BusinessId 编码统一按所选年月（yyyyMM）：周报/自定义区间与月报同编码，
            // 避免旧的 yyyyWW 被 LoadMonthlyReportDataAsync 按 6 位年月解析成“2026年47月”。
            PrintNavigationData.BusinessId = long.Parse($"{SelectedYear}{SelectedMonth!.Value:D2}");
            PrintNavigationData.Classification = ClassificationConstants.AssetVerification;
            PrintNavigationData.FieldData = new Dictionary<string, string>
            {
                ["REPORT_PERIOD"] = periodDesc,
                ["REPORT_ROSTER_SCOPE"] = OnlyCurrentStatusPersons ? "当前状态人员" : "整户名册",
                ["REPORT_LABEL"] = label,
                ["REPORT_START_DATE"] = start.ToString("yyyy-MM-dd"),
                ["REPORT_END_DATE"] = end.AddDays(-1).ToString("yyyy-MM-dd")
            };
            PrintNavigationData.TableData = allItems.OrderBy(x => x.HeadIdCard).ThenBy(x => x.Relationship == "Head" ? 0 : x.Relationship == "Spouse" ? 1 : 2).Select(x =>
            {
                var fullAddress = _addressResolver.BuildAddress(x.Community, x.FamilyAddress);
                return new Dictionary<string, string>
                {
                    [FieldKeys.FAMILY_MEMBER_NAME] = x.ArchiveName ?? "",
                    [FieldKeys.FAMILY_MEMBER_ID_CARD] = x.ArchiveIdCard ?? "",
                    [FieldKeys.FAMILY_MEMBER_ADDRESS] = fullAddress,
                    [FieldKeys.FAMILY_MEMBER_RELATION] = _dictCacheService.GetValue(DictionaryTypeCodes.FamilyRelationships, x.Relationship),
                    [FieldKeys.HEAD_ID_CARD] = x.HeadIdCard ?? ""
                };
            }).ToList();

            _logger.LogBusiness($"核查报表数据准备完成-{label}", ("TotalCount", allItems.Count));

            await NavigateToPageAsync<Pages.ArchiveManagement.ArchiveOutputPage>();
        }, $"加载{label}数据...");
    }

    /// <summary>
    /// 核查报表导出同户全员展开：
    /// 按名单记录的 head_id_card 取回同户全部核查记录（不筛状态——已建档/被拒成员也一并呈现，由经办人核实），
    /// 与原名单合并后按身份证去重保留最新一条。查询失败时降级返回原名单（不阻断导出）。
    /// 用于全部导出口径（已提交申请/有报告未建档/全部导出），保证整户成员随户主一并带出。
    /// </summary>
    private async Task<List<AssetVerificationTask>> ExpandHasReportFamilyMembersAsync(
        List<AssetVerificationTask> items, CancellationToken ct)
    {
        var headIds = items
            .Where(x => !string.IsNullOrWhiteSpace(x.HeadIdCard))
            .Select(x => x.HeadIdCard!)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (headIds.Count == 0) return items;

        var familyResult = await _verificationService.GetByHeadIdsAsync(headIds, ct);
        if (familyResult.IsFailure || familyResult.Value == null)
        {
            _logger.Warn($"同户成员展开失败（降级为原名单导出）: {familyResult.Message}");
            return items;
        }

        return items.Concat(familyResult.Value)
            .GroupBy(x => x.ArchiveIdCard)
            .Select(g => g.OrderByDescending(x => x.CreatedAt).First())
            .ToList();
    }
}
