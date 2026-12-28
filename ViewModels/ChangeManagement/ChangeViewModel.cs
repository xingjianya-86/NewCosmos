using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NewCosmos.Constants;
using NewCosmos.Helpers;
using NewCosmos.Models.DeathStatement;
using NewCosmos.Models.Entities;
using NewCosmos.Models.Enums;
using NewCosmos.Models.NavigationData;
using NewCosmos.Models.Results;
using NewCosmos.Services.Core;
using NewCosmos.Services.Domain.ArchiveManagement;
using NewCosmos.Services.Domain.ChangeManagement;
using NewCosmos.Services.Domain.SocialAssistance;
using NewCosmos.Services.UserManagement;
using NewCosmos.ViewModels.Base;
using System.Collections.ObjectModel;

namespace NewCosmos.ViewModels.ChangeManagement;

using ApplicationEntity = NewCosmos.Models.Entities.Application;

/// <summary>
/// 变更入口ViewModel
/// </summary>
public partial class ChangeViewModel : ViewModelBase
{
    private readonly IApplicationService _applicationService;
    private readonly IChangeService _changeService;
    private readonly IImportedArchiveService _importedArchiveService;
    private readonly IFamilyMemberService _familyMemberService;
    private readonly IDynamicManagementRecordService _dynamicRecordService;
    private readonly IDeathStatementService _deathStatementService;
    private readonly INewPermissionService _permissionService;
    private readonly ILoggerService _logger;
    private readonly IServiceProvider _serviceProvider;

    #region 抽象属性实现
    protected override IServiceProvider ServiceProvider => _serviceProvider;
    protected override ILoggerService Logger => _logger;

    /// <summary>
    /// 页头统计栏对外初始化入口（Page.OnAppearing 触发）——
    /// 兼载死亡待变更任务（死亡联动待办承接面，2026-10-31 方案2；CHANGE_MANAGE 承接人可见）。
    /// </summary>
    public async Task InitializeHeaderAsync()
    {
        await LoadHeaderStatsAsync();
        await LoadDeathChangeTasksAsync();
    }

    #endregion

    #region 死亡待变更（死亡联动待办 ArchiveHead/ArchiveMember 域，2026-10-31 方案2 承接面）

    [ObservableProperty]
    private ObservableCollection<DeathLinkageTaskItem> _deathChangeTasks = new();

    /// <summary>是否展示死亡待变更区块（权限 ∧ 有任务）</summary>
    [ObservableProperty]
    private bool _hasDeathChangeTasks;

    [ObservableProperty]
    private string _deathChangeCountText = "0";

    /// <summary>加载死亡待变更任务（无 CHANGE_MANAGE → 区块隐藏；服务侧先补齐再实时判定）</summary>
    private async Task LoadDeathChangeTasksAsync()
    {
        DeathChangeTasks.Clear();
        HasDeathChangeTasks = false;
        DeathChangeCountText = "0";

        try
        {
            var userId = App.CurrentUserId ?? 0;
            if (userId <= 0) return;
            var permissions = await _permissionService.CheckPermissionsAsync(userId, new[] { PermissionCodes.CHANGE_MANAGE });
            if (permissions == null || !permissions.TryGetValue(PermissionCodes.CHANGE_MANAGE, out var granted) || !granted)
                return;

            var scopeResult = await _deathStatementService.ResolveScopeAsync(CancellationToken);
            if (scopeResult.IsFailure)
            {
                _logger.Warn($"死亡待变更加载跳过（范围解析失败）: {scopeResult.Message}");
                return;
            }

            var tasks = await _deathStatementService.GetLinkageTasksAsync(
                scopeResult.Value,
                new[] { DeathLinkageConstants.DomainArchiveHead, DeathLinkageConstants.DomainArchiveMember },
                CancellationToken);
            if (tasks.IsFailure)
            {
                _logger.Warn($"死亡待变更加载失败: {tasks.Message}");
                return;
            }

            foreach (var task in tasks.Value ?? new List<DeathLinkageTaskItem>())
                DeathChangeTasks.Add(task);
            DeathChangeCountText = DeathChangeTasks.Count.ToString("N0");
            HasDeathChangeTasks = DeathChangeTasks.Count > 0;

            _logger.LogBusiness("加载死亡待变更", ("Count", DeathChangeTasks.Count));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "死亡待变更加载异常");
        }
    }

    /// <summary>
    /// 办理死亡待变更：户主 → 户主死亡变更页（预填全套死亡要素）；
    /// 成员 → 本页载入该档案（减员走本页既有流程）。提交侧另有 CHANGE_MANAGE 保存门控。
    /// </summary>
    [RelayCommand]
    private async Task HandleDeathChangeAsync(DeathLinkageTaskItem? task)
    {
        if (task == null) return;

        var userId = App.CurrentUserId ?? 0;
        var canManage = userId > 0 &&
            await _permissionService.HasPermissionAsync(userId, PermissionCodes.CHANGE_MANAGE, CancellationToken);
        if (!canManage)
        {
            await ShowTipAsync("无权限办理档案变更，请联系管理员分配「办理信息变更」权限。");
            return;
        }

        _logger.LogBusiness("死亡待变更-去办理",
            ("Domain", task.TaskDomain),
            ("Name", DataMasker.MaskName(task.DeceasedName)),
            ("TaskId", task.Id));

        if (string.Equals(task.TaskDomain, DeathLinkageConstants.DomainArchiveHead, StringComparison.Ordinal))
        {
            if (task.RefApplicationId is not { } headAppId)
            {
                await ShowTipAsync("任务缺少关联档案ID，请到死亡情况说明页处理。");
                return;
            }

            DateTime? deathDate = DateTime.TryParse(task.DeathDateText, out var parsed) ? parsed : null;
            await NavigateToPageAsync<Pages.ChangeManagement.HouseholdDeathChangePage, HouseholdDeathPrefill>(
                new HouseholdDeathPrefill(headAppId, deathDate, task.DeathTimeText, task.DeathReason, task.DeathCertNo));
            return;
        }

        // ArchiveMember：本页载入该档案，走既有成员减员（人员死亡）流程
        if (task.RefApplicationId is not { } memberAppId)
        {
            await ShowTipAsync("任务缺少关联档案ID，请到死亡情况说明页处理。");
            return;
        }
        await LoadApplicationInfoAsync(memberAppId);
    }

    #endregion

    #region 当前档案信息

    [ObservableProperty]
    private long _applicationId;

    [ObservableProperty]
    private string _applicantName = string.Empty;

    [ObservableProperty]
    private string _applicantIdCard = string.Empty;

    [ObservableProperty]
    private string _currentClassification = string.Empty;

    [ObservableProperty]
    private string _currentClassificationName = string.Empty;

    [ObservableProperty]
    private decimal _currentAmount;

    [ObservableProperty]
    private int _familySize;

    /// <summary>家庭成员名单（户主+共同生活成员，格式：姓名（关系）、…）</summary>
    [ObservableProperty]
    private string _memberNamesDisplay = string.Empty;

    [ObservableProperty]
    private decimal _perCapitaIncome;

    /// <summary>人均年收入（元/年，年值权威口径）</summary>
    [ObservableProperty]
    private decimal _perCapitaAnnualIncome;

    /// <summary>人均年收入（元/年）= 年值权威口径，与归档页展示口径一致</summary>
    public decimal PerCapitaIncomeAnnual => PerCapitaAnnualIncome;

    partial void OnPerCapitaIncomeChanged(decimal value) => OnPropertyChanged(nameof(PerCapitaIncomeAnnual));
    partial void OnPerCapitaAnnualIncomeChanged(decimal value) => OnPropertyChanged(nameof(PerCapitaIncomeAnnual));

    [ObservableProperty]
    private string _hukouType = string.Empty;

    [ObservableProperty]
    private string _archiveStatus = string.Empty;

    [ObservableProperty]
    private string _statusDisplay = string.Empty;

    [ObservableProperty]
    private bool _isApplicationStopped;

    #endregion

    #region 变更入口可用性（智能化）

    /// <summary>家庭成员变更入口是否可用（单人户无其他成员可增减 → 隐藏）</summary>
    [ObservableProperty]
    private bool _canChangeMember;

    /// <summary>户主变更入口是否可用（单人户唯一成员即户主，无从变更 → 隐藏）</summary>
    [ObservableProperty]
    private bool _canChangeHead;

    /// <summary>变更供养机构入口是否可用（仅当前库在保特困供养人员档案）</summary>
    [ObservableProperty]
    private bool _canChangeSupport;

    /// <summary>户主死亡变更副标题（单人户=整户停止无继承人；多人口=选新户主建新档）</summary>
    [ObservableProperty]
    private string _householdDeathSubtitle = "户主死亡，整户停止，选择新户主建立新档案";

    /// <summary>本月已办：经济状况复核（FundChange + change_reason_type=经济复核）</summary>
    [ObservableProperty]
    private bool _isEconomicReviewDoneThisMonth;

    /// <summary>本月已办：家庭成员变更（增员/减员/修改/成员死亡）</summary>
    [ObservableProperty]
    private bool _isMemberChangeDoneThisMonth;

    /// <summary>本月已办：户主变更</summary>
    [ObservableProperty]
    private bool _isHeadChangeDoneThisMonth;

    /// <summary>本月已办：户主死亡变更</summary>
    [ObservableProperty]
    private bool _isHeadDeathDoneThisMonth;

    #endregion

    #region 变更历史

    [ObservableProperty]
    private ObservableCollection<ChangeRecord> _changeHistory = new();

    [ObservableProperty]
    private bool _hasChangeHistory;

    #endregion

    #region 档案选择

    /// <summary>档案搜索关键词（姓名/身份证号）</summary>
    [ObservableProperty]
    private string _searchKeyword = string.Empty;

    /// <summary>档案搜索结果（当前库 + 历史导入库统一项）</summary>
    [ObservableProperty]
    private ObservableCollection<ArchiveSearchResultItem> _searchResults = new();

    /// <summary>是否有搜索结果（控制结果列表可见性）</summary>
    [ObservableProperty]
    private bool _hasSearchResults;

    /// <summary>是否已选定档案（控制档案信息卡片可见性）</summary>
    [ObservableProperty]
    private bool _hasSelectedApplication;

    /// <summary>是否未选档案（控制引导提示可见性）</summary>
    [ObservableProperty]
    private bool _isNoArchiveHintVisible = true;

    /// <summary>选中的搜索结果项（导入库档案用于后续建档溯源）</summary>
    private ArchiveSearchResultItem? _selectedSearchItem;

    /// <summary>
    /// 搜索档案：当前库（nc_biz_applications）+ 6 个历史导入库 双源合并
    /// </summary>
    [RelayCommand]
    private async Task SearchApplicationsAsync()
    {
        var keyword = SearchKeyword?.Trim();
        if (string.IsNullOrEmpty(keyword))
        {
            await ShowTipAsync("请输入姓名或身份证号后再搜索");
            return;
        }

        try
        {
            IsBusy = true;
            _logger.LogBusiness("变更页搜索档案", ("Keyword", keyword));

            SearchResults.Clear();

            // ① 当前库
            var current = await _applicationService.GetPagedAsync(1, 20, null, keyword, CancellationToken);
            if (current.HasValue)
            {
                foreach (var app in current.Value.Items)
                {
                    SearchResults.Add(MapCurrentToItem(app));
                }
            }
            else if (current.IsFailure)
            {
                _logger.Error($"当前库档案搜索失败: {current.Message}");
            }

            // ② 6 个历史导入库（农村/城市最低生活保障、最低生活保障边缘、特困人员、刚性支出困难家庭、其他困难人员）
            var imported = await _importedArchiveService.SearchAsync(keyword, CancellationToken);
            if (imported.HasValue)
            {
                foreach (var item in imported.Value)
                {
                    SearchResults.Add(item);
                }
            }
            else if (imported.IsFailure)
            {
                _logger.Error($"导入库档案搜索失败: {imported.Message}");
                await ShowTipAsync($"历史导入库搜索失败：{imported.Message}\n当前仅显示当前库结果。");
            }

            HasSearchResults = SearchResults.Count > 0;

            if (!HasSearchResults)
            {
                await ShowTipAsync("未找到匹配的档案，请更换关键词重试");
            }
        }
        catch (Exception ex)
        {
            _logger.Error($"档案搜索失败: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>当前库档案映射为统一搜索结果项</summary>
    private static ArchiveSearchResultItem MapCurrentToItem(ApplicationEntity app) => new()
    {
        Source = ArchiveSearchSource.Current,
        ApplicationId = app.Id,
        ApplicantName = app.ApplicantName,
        ApplicantIdCard = app.ApplicantIdCard,
        Address = app.Address ?? string.Empty,
        FamilySize = app.FamilySize,
        TotalAmount = app.TotalGuaranteeAmount
    };

    /// <summary>
    /// 选中档案：当前库直接加载；导入库记录加载信息，待点击变更类型时自动建档
    /// </summary>
    [RelayCommand]
    private async Task SelectApplicationAsync(ArchiveSearchResultItem item)
    {
        if (item == null) return;

        SearchResults.Clear();
        HasSearchResults = false;

        if (item.IsFromCurrentLibrary)
        {
            _selectedSearchItem = null;
            await LoadApplicationInfoAsync(item.ApplicationId);
            return;
        }

        // 导入库档案：记录选中项，后续点击变更类型时自动建档
        _selectedSearchItem = item;

        // 用搜索项的基本信息显示摘要（无需加载完整档案）
        ApplicationId = 0;
        ApplicantName = item.ApplicantName;
        ApplicantIdCard = item.ApplicantIdCard;
        CurrentClassification = item.DerivedClassificationCode;
        CurrentClassificationName = item.DerivedClassificationName;
        CurrentAmount = item.TotalAmount;
        // 人均收入与户口类型从导入库带出（与当前库 LoadApplicationInfoAsync 的中文显示一致）
        // 导入库 per_capita_income 为年人均（城市库 monthly*12），月人均 = 年人均÷12；
        // 年人均原样存入 PerCapitaAnnualIncome（年值权威口径）
        PerCapitaIncome = item.PerCapitaIncome / 12;
        PerCapitaAnnualIncome = item.PerCapitaIncome;
        HukouType = PageDefaultValues.GetDisplay(
            PageDefaultValues.HukouTypeOptions,
            PageDefaultValues.HukouTypeCodes,
            item.HukouType);
        ArchiveStatus = "Imported";
        StatusDisplay = $"待建档（{item.SourceDisplay}）";
        IsApplicationStopped = false;
        HasSelectedApplication = true;
        IsNoArchiveHintVisible = false;

        // 家庭人数实读导入库成员计数（不再取搜索项的 FamilySize 值）
        await LoadImportedFamilyMemberSummaryAsync(item);
    }

    /// <summary>
    /// 加载导入库档案的家庭成员并计数、生成名单
    /// 导入库成员无赡养人概念，直接取人员表条数；户主关系为"本人/户主"等
    /// </summary>
    private async Task LoadImportedFamilyMemberSummaryAsync(ArchiveSearchResultItem item)
    {
        try
        {
            var detailResult = await _importedArchiveService.GetImportedFamilyDetailAsync(item, CancellationToken);
            if (detailResult.HasValue)
            {
                var detail = detailResult.Value;
                var names = new List<string>();
                foreach (var m in detail.Members)
                {
                    var rel = string.IsNullOrWhiteSpace(m.Relationship) ? "家庭成员" : DictDisplayHelper.GetFamilyRelationshipDisplay(m.Relationship);
                    names.Add($"{m.Name}（{rel}）");
                }
                FamilySize = detail.Members.Count;
                MemberNamesDisplay = string.Join("、", names);
            }
            else
            {
                _logger.Error($"导入库成员加载失败: {detailResult.Message}");
                FamilySize = item.FamilySize;
                MemberNamesDisplay = $"{item.ApplicantName}（户主）";
            }
        }
        catch (Exception ex)
        {
            _logger.Error($"导入库成员加载异常: {ex.Message}");
            FamilySize = item.FamilySize;
            MemberNamesDisplay = $"{item.ApplicantName}（户主）";
        }

        // 单人户智能化：重算变更入口可用性（导入库 IsApplicationStopped 恒 false）
        RebuildChangeOptionAvailability();
    }

    /// <summary>
    /// 更换档案：清空当前选择，回到搜索状态
    /// </summary>
    [RelayCommand]
    private void DeselectApplication()
    {
        ApplicationId = 0;
        ApplicantName = string.Empty;
        ApplicantIdCard = string.Empty;
        CurrentClassification = string.Empty;
        CurrentClassificationName = string.Empty;
        CurrentAmount = 0;
        FamilySize = 0;
        MemberNamesDisplay = string.Empty;
        PerCapitaIncome = 0;
        HukouType = string.Empty;
        ArchiveStatus = string.Empty;
        StatusDisplay = string.Empty;
        IsApplicationStopped = false;
        HasSelectedApplication = false;
        IsNoArchiveHintVisible = true;
        _selectedSearchItem = null;
        ChangeHistory.Clear();
        HasChangeHistory = false;
        ResetMonthlyChangeFlags();
        RebuildChangeOptionAvailability();
    }

    private async Task ShowTipAsync(string message)
    {
        var dialog = ServiceProvider.GetRequiredService<IDialogService>();
        await dialog.DisplayAlertAsync("提示", message, "确定");
    }

    /// <summary>
    /// 变更操作前置校验：必须先选定档案
    /// </summary>
    private async Task<bool> EnsureApplicationSelectedAsync()
    {
        if (HasSelectedApplication) return true;
        await ShowTipAsync("请先在页面上方搜索并选择档案");
        return false;
    }

    /// <summary>
    /// 变更入口兜底校验：必须存在有效的当前库档案ID（未建档/自动建档失败时拦截，防止带 0 进入导致页面空白）
    /// </summary>
    private async Task<bool> EnsureValidApplicationIdAsync()
    {
        if (ApplicationId > 0) return true;
        await ShowTipAsync("未找到有效档案，请返回重新搜索并选择当前库档案");
        return false;
    }

    /// <summary>
    /// 变更入口状态门槛（统一前置，6 个入口共用）：
    /// 只有已审批/已完结的在保档案才允许变更；Draft（未归档）/Stopped（已停保）/Refused 不允许。
    /// 例外：导入库建档档案尚未补全时先进入补全模式（NeedsCompletionAsync 为真），
    /// 此时放行——由 ResolveChangeEntryModeAsync 把表单切到 Completion 模式。
    /// 注意：只校验"家庭信息修正"会导致 Draft 档案从经济复核等入口溜进变更流程，
    /// 停旧建新会把 Draft 直写成 Stopped（状态机禁止的脏状态）。
    /// </summary>
    private async Task<bool> EnsureChangeableStatusAsync()
    {
        if (await NeedsCompletionAsync()) return true;

        var appResult = await _applicationService.GetByIdAsync(ApplicationId, CancellationToken);
        if (appResult.IsFailure || appResult.Value == null)
        {
            await ShowTipAsync("档案不存在或已被删除");
            return false;
        }

        var status = appResult.Value.Status;
        if (status == ApplicationStatusCodes.APPROVED || status == ApplicationStatusCodes.COMPLETED)
            return true;

        await ShowTipAsync(status switch
        {
            ApplicationStatusCodes.STOPPED => "已停保档案不可变更。请先在上方办理「恢复保障」。",
            ApplicationStatusCodes.REFUSED => "不予受理的档案不可变更。",
            _ => "档案尚未完成归档（仍在草稿阶段），请先完成建档归档后再办理变更。"
        });
        return false;
    }

    /// <summary>
    /// 变更入口权限门（6 个入口共用：经济复核/家庭信息修正/编辑家庭信息/家庭成员变更/户主变更/恢复保障）：
    /// 办理信息变更需 CHANGE_MANAGE，对齐 Web 端 ChangeManagementEndpoints 所有写端点的强制权限。
    /// 置于各入口最前——未授权时在导航与"导入库自动建档"副作用之前拦截，与死亡待办"去办理"入口时机一致。
    /// </summary>
    private async Task<bool> EnsureChangeManagePermissionAsync()
    {
        var userId = App.CurrentUserId ?? 0;
        var canManage = userId > 0 &&
            await _permissionService.HasPermissionAsync(userId, PermissionCodes.CHANGE_MANAGE, CancellationToken);
        if (!canManage)
        {
            await ShowTipAsync("当前账号无「办理信息变更」权限（CHANGE_MANAGE），不能办理该业务");
            return false;
        }
        return true;
    }

    /// <summary>
    /// 变更操作统一前置：读取数据来源 → 判断建档状态 → 导入库档案自动建档后进入对应变更流程
    /// </summary>
    private async Task<bool> PrepareForChangeAsync()
    {
        // 当前库档案（原生或已建档的导入库）：直接进入
        if (_selectedSearchItem == null) return true;

        try
        {
            IsBusy = true;

            // 导入库档案：自动建档迁移进入当前库，再进入对应变更流程（幂等：已建档直接返回既有档案ID）
            var item = _selectedSearchItem;
            _logger.LogBusiness("导入库档案自动建档后进入变更",
                ("SourceTable", item.SourceTable), ("SourceId", item.SourceId));

            var migrateResult = await _importedArchiveService.MigrateToCurrentAsync(
                item, item.DerivedClassificationCode, CancellationToken);
            if (migrateResult.IsFailure || migrateResult.Value == null)
            {
                await ShowTipAsync($"自动建档失败：{migrateResult.Message}");
                return false;
            }

            ApplicationId = migrateResult.Value.ApplicationId;
            _selectedSearchItem = null;
            _logger.LogBusiness("导入库档案建档完成",
                ("NewApplicationId", ApplicationId));

            // 若自动创建了高龄补贴草稿，提示用户
            var elderlyCount = migrateResult.Value.AutoCreatedElderlyIds?.Count ?? 0;
            if (elderlyCount > 0)
            {
                await ShowTipAsync($"已自动创建高龄补贴草稿 {elderlyCount} 条");
            }

            // 建档后刷新档案信息（户主/金额/分类等），供变更页面与原户主信息展示使用
            await LoadApplicationInfoAsync(ApplicationId);
            return true;
        }
        catch (Exception ex)
        {
            _logger.Error($"导入库档案自动建档失败: {ex.Message}");
            await ShowTipAsync("自动建档失败，请查看日志");
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    #endregion

    public ChangeViewModel(
        IApplicationService applicationService,
        IChangeService changeService,
        IImportedArchiveService importedArchiveService,
        IFamilyMemberService familyMemberService,
        IDynamicManagementRecordService dynamicRecordService,
        ILoggerService logger,
        IServiceProvider serviceProvider,
        Services.Domain.Reporting.IStatisticsService statisticsService,
        IGracePeriodService gracePeriodService,
        Services.Utilities.IBusinessTimelineService businessTimelineService,
        IApplicationStatusService applicationStatusService,
        IDeathStatementService deathStatementService,
        INewPermissionService permissionService)
    {
        _applicationService = applicationService;
        _changeService = changeService;
        _importedArchiveService = importedArchiveService;
        _familyMemberService = familyMemberService;
        _dynamicRecordService = dynamicRecordService;
        _logger = logger;
        _serviceProvider = serviceProvider;
        _statisticsService = statisticsService;
        _gracePeriodService = gracePeriodService;
        _businessTimelineService = businessTimelineService;
        _applicationStatusService = applicationStatusService;
        _deathStatementService = deathStatementService;
        _permissionService = permissionService;
        Title = "保障对象动态管理";
    }

    private readonly Services.Domain.Reporting.IStatisticsService _statisticsService = null!;
    private readonly IGracePeriodService _gracePeriodService = null!;
    private readonly Services.Utilities.IBusinessTimelineService _businessTimelineService = null!;
    private readonly IApplicationStatusService _applicationStatusService = null!;

    #region 页头统计栏

    /// <summary>统计加载失败占位</summary>
    private const string StatNA = "—";

    /// <summary>在享保障户数</summary>
    [ObservableProperty]
    private string _activeCountText = StatNA;

    /// <summary>本月变更笔数</summary>
    [ObservableProperty]
    private string _monthlyChangesText = StatNA;

    /// <summary>渐退期进行中/已到期户数</summary>
    [ObservableProperty]
    private string _graceExpiringText = StatNA;

    private async Task LoadHeaderStatsAsync()
    {
        try
        {
            var socialTask = SafeStat<Services.Domain.Reporting.SocialAssistanceModuleStats>(
                () => _statisticsService.GetSocialAssistanceStatsAsync(),
                s => ActiveCountText = s.ActiveCount.ToString("N0"));
            var changeTask = SafeStat<Services.Domain.Reporting.ChangeStats>(
                () => _statisticsService.GetChangeStatsAsync(),
                s => MonthlyChangesText = s.MonthlyChanges.ToString("N0"));
            var graceTask = SafeStat<int>(
                () => _gracePeriodService.GetExpiringCountAsync(GracePeriodConstants.EXPIRING_WARNING_DAYS),
                v => GraceExpiringText = v.ToString("N0"));
            await Task.WhenAll(socialTask, changeTask, graceTask);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "动态管理页头统计加载失败");
        }
    }

    private async Task SafeStat<T>(Func<Task<Result<T>>> call, Action<T> apply)
    {
        try
        {
            var result = await call();
            if (result.HasValue)
                apply(result.Value);
            else
                _logger.Warn($"页头统计加载失败: {result.Message}");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "页头统计加载失败");
        }
    }

    #endregion

    /// <summary>
    /// 加载当前库档案的家庭成员并计数、生成名单
    /// 家庭人数口径：共同生活成员（非赡养抚养扶养） + 户主 1 人，与分类判定一致
    /// </summary>
    private async Task<Result> LoadFamilyMemberSummaryAsync(long applicationId)
    {
        var result = await _familyMemberService.GetByApplicationIdAsync(applicationId, CancellationToken);
        if (result.IsFailure)
        {
            _logger.Error($"家庭成员加载失败: {result.Message}");
            return result;
        }

        var members = result.Value ?? new List<FamilyMember>();

        // 剔除赡养抚养扶养义务人（Support）——不计入家庭人口，仅共同生活成员参与
        var householdMembers = members
            .Where(m => !string.Equals(m.MemberCategory, MemberCategoryConstants.SUPPORT, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(m => m.IsApplicant)
            .ThenBy(m => m.CreatedAt)
            .ToList();

        // 户主是否已有成员记录（relationship_to_head = 'Head' 或 is_applicant）；否则由申请人补为户主
        var hasHeadRecord = householdMembers.Any(m => m.IsApplicant
            || string.Equals(m.RelationshipToHead, "Head", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(m.MemberCategory));

        var names = new List<string>();
        if (!hasHeadRecord)
        {
            names.Add($"{ApplicantName}（户主）");
        }

        foreach (var member in householdMembers)
        {
            var rel = string.IsNullOrWhiteSpace(member.RelationshipToHead)
                ? (member.IsApplicant ? "户主" : "家庭成员")
                : DictDisplayHelper.GetFamilyRelationshipDisplay(member.RelationshipToHead);
            names.Add($"{member.Name}（{rel}）");
        }

        FamilySize = householdMembers.Count + (hasHeadRecord ? 0 : 1);
        MemberNamesDisplay = string.Join("、", names);

        // 单人户智能化：重算变更入口可用性
        RebuildChangeOptionAvailability();
        return Result.Success();
    }

    /// <summary>
    /// 重算变更入口可用性（智能化）：单人户隐藏「家庭成员变更/户主变更」，户主死亡副标题随人口切换。
    /// 在档案/成员加载完成、取消选择后调用，保证 FamilySize / IsApplicationStopped 变化即时反映到卡片显隐。
    /// </summary>
    private void RebuildChangeOptionAvailability()
    {
        var singlePerson = FamilySize <= 1;
        CanChangeMember = !IsApplicationStopped && !singlePerson;
        CanChangeHead = !IsApplicationStopped && !singlePerson;
        // 当前库档案与导入库档案（尚未建档、ApplicationId=0）均显示入口：
        // 导入库特困对象点击后由 NavigateToSupportChangeAsync 先自动建档并进入数据补全。
        CanChangeSupport = !IsApplicationStopped
            && ClassificationConstants.IsCodeDestitute(CurrentClassification);
        HouseholdDeathSubtitle = singlePerson
            ? "户主死亡，整户停止（单人户无继承人）"
            : "户主死亡，整户停止，选择新户主建立新档案";
    }

    /// <summary>
    /// 加载「本月已办」标记（防重复办理提示）：
    /// 经济复核用 FundChange + change_reason_type='经济复核' 精确区分（不误报"保障金变更登记"）；
    /// 成员变更/户主变更/户主死亡按 change_type 判定。链双列关联 + changed_at 月窗口下推 SQL。
    /// </summary>
    private async Task LoadMonthlyChangeFlagsAsync()
    {
        if (ApplicationId <= 0)
        {
            ResetMonthlyChangeFlags();
            return;
        }

        try
        {
            var result = await _changeService.GetThisMonthChangeEntriesAsync(ApplicationId, CancellationToken);
            if (result.IsFailure || result.Value == null)
            {
                _logger.Error($"加载本月变更标记失败: {result.Message}");
                ResetMonthlyChangeFlags();
                return;
            }

            var entries = result.Value;
            IsEconomicReviewDoneThisMonth = entries.Any(e =>
                e.ChangeType == DictionaryConstants.ChangeType.FUND_CHANGE
                && e.ChangeReasonType == ChangeReasonTypeConstants.EconomicReview);
            IsMemberChangeDoneThisMonth = entries.Any(e =>
                e.ChangeType == DictionaryConstants.ChangeType.MEMBER_ADD
                || e.ChangeType == DictionaryConstants.ChangeType.MEMBER_REMOVE
                || e.ChangeType == DictionaryConstants.ChangeType.MEMBER_MODIFY
                || e.ChangeType == DictionaryConstants.ChangeType.MEMBER_DEATH);
            IsHeadChangeDoneThisMonth = entries.Any(e =>
                e.ChangeType == DictionaryConstants.ChangeType.HOUSEHOLD_HEAD_CHANGE);
            IsHeadDeathDoneThisMonth = entries.Any(e =>
                e.ChangeType == DictionaryConstants.ChangeType.HOUSEHOLD_DEATH);
        }
        catch (Exception ex)
        {
            _logger.Error($"加载本月变更标记异常: {ex.Message}");
            ResetMonthlyChangeFlags();
        }
    }

    /// <summary>复位「本月已办」标记（更换/取消档案时）</summary>
    private void ResetMonthlyChangeFlags()
    {
        IsEconomicReviewDoneThisMonth = false;
        IsMemberChangeDoneThisMonth = false;
        IsHeadChangeDoneThisMonth = false;
        IsHeadDeathDoneThisMonth = false;
    }

    #region 页面出现刷新（返回本页时刷新已选档案）

    /// <summary>参数化加载后置位：抑制紧随其后的首次 OnAppearing 重复刷新（消费后复位）</summary>
    private bool _suppressNextAppearRefresh;

    /// <summary>由 Page.SetParameterAsync 调用：标记刚完成参数化加载，跳过紧随的首次 OnAppearing 刷新</summary>
    public void SuppressNextAppearRefresh() => _suppressNextAppearRefresh = true;

    /// <summary>
    /// Page.OnAppearing 调用：从变更流程（如户主死亡整户停止）返回本页时刷新已选档案，
    /// 使状态 / 家庭人口 / 入口可用性（单人户智能化）/ 本月已办标记随之更新。
    /// 参数化加载后的首次出现被抑制，避免入口重复加载与 loading 闪烁。
    /// </summary>
    public void RefreshOnAppear()
    {
        if (_suppressNextAppearRefresh)
        {
            _suppressNextAppearRefresh = false;
            return;
        }

        if (HasSelectedApplication && ApplicationId > 0)
            _ = LoadApplicationInfoAsync(ApplicationId);
    }

    #endregion

    /// <summary>
    /// 加载档案信息
    /// </summary>
    public async Task LoadApplicationInfoAsync(long applicationId)
    {
        ApplicationId = applicationId;
        IsBusy = true;

        try
        {
            _logger.LogBusiness("加载档案信息", ("ApplicationId", applicationId));

            var result = await _applicationService.GetByIdAsync(applicationId, CancellationToken);

            if (result.HasValue)
            {
                var app = result.Value;
                ApplicantName = app.ApplicantName;
                ApplicantIdCard = app.ApplicantIdCard;
                CurrentClassification = app.ClassificationResult ?? string.Empty;
                CurrentClassificationName = ClassificationConstants.ConvertFromCode(CurrentClassification);
                CurrentAmount = app.TotalGuaranteeAmount;
                PerCapitaIncome = app.PerCapitaIncome;
                PerCapitaAnnualIncome = app.PerCapitaAnnualIncome;
                // 户口类型中文显示：复用 PageDefaultValues 标准映射（Rural→农村户口、Urban→城市户口），避免散落魔法值
                HukouType = PageDefaultValues.GetDisplay(
                    PageDefaultValues.HukouTypeOptions,
                    PageDefaultValues.HukouTypeCodes,
                    app.HukouType ?? string.Empty);

                ArchiveStatus = app.Status ?? ApplicationStatusCodes.DRAFT;
                var statusObj = ApplicationStatusExtensions.FromCode(ArchiveStatus);
                StatusDisplay = statusObj.GetDescription();
                IsApplicationStopped = statusObj == ApplicationStatus.Stopped;

                HasSelectedApplication = true;
                IsNoArchiveHintVisible = false;

                // 先按分类/状态刷新入口可用性（家庭成员加载失败也不致隐藏特困变更供养机构入口）
                RebuildChangeOptionAvailability();

                // 家庭人数实读家庭成员计数（不再取数据库 family_size 值）
                await LoadFamilyMemberSummaryAsync(applicationId);

                _logger.LogBusiness("档案信息加载完成");
            }
            else
            {
                _logger.Error($"档案信息加载失败: {result.ErrorCode} {result.Message}");
            }

            // 加载「本月已办」标记
            await LoadMonthlyChangeFlagsAsync();

            // 加载变更历史
            await LoadChangeHistoryAsync();
        }
        catch (Exception ex)
        {
            _logger.Error($"操作失败: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 加载变更历史
    /// </summary>
    private async Task LoadChangeHistoryAsync()
    {
        try
        {
            var historyResult = await _changeService.GetChangeHistoryAsync(ApplicationId, CancellationToken);
            if (historyResult.IsFailure)
            {
                _logger.Error($"加载变更历史失败: {historyResult.Message}");
                return;
            }

            ChangeHistory.Clear();
            foreach (var record in historyResult.Value)
            {
                ChangeHistory.Add(record);
            }

            HasChangeHistory = ChangeHistory.Count > 0;
        }
        catch (Exception ex)
        {
            _logger.Error($"操作失败: {ex.Message}");
        }
    }

    #region 导航命令

    /// <summary>
    /// 导航到经济状况复核（复用低收入人口认定申请表单，锁定户主/成员，放开经济/调查/认定）
    /// 导入库建档档案未补全时进入补全模式；已补全/原生档案进入复核模式
    /// </summary>
    [RelayCommand]
    private async Task NavigateToEconomicReviewAsync()
    {
        if (!await EnsureChangeManagePermissionAsync()) return;
        if (!await EnsureApplicationSelectedAsync()) return;
        if (!await PrepareForChangeAsync()) return;
        if (!await EnsureValidApplicationIdAsync()) return;
        if (!await EnsureChangeableStatusAsync()) return;

        var mode = await ResolveChangeEntryModeAsync(FormOperationMode.Review);

        _logger.LogBusiness("导航到经济状况复核", ("ApplicationId", ApplicationId), ("Mode", mode.ToString()));
        await NavigateToPageAsync<Pages.SocialAssistance.ApplicationFormPage, FormPageParameter>(new FormPageParameter(mode, ApplicationId));
    }

    /// <summary>
    /// 变更入口模式解析：导入库建档档案（source_type=ImportedArchive）且未补全（data_completed_at 为空）
    /// → 先进补全模式（保存后标记已补全，此后进入正常变更模式）；原生档案/已补全档案直接进入正常变更模式。
    /// 全部变更入口共用，保证"导入库数据先补全"的流程一致。
    /// </summary>
    private async Task<FormOperationMode> ResolveChangeEntryModeAsync(FormOperationMode normalMode)
    {
        return await NeedsCompletionAsync() ? FormOperationMode.Completion : normalMode;
    }

    /// <summary>
    /// 是否需要先进补全模式：导入库建档（source_type=ImportedArchive）且未补全（data_completed_at 为空）。
    /// 供进专用页面的变更入口（户主死亡变更/户主变更）做补全前置拦截。
    /// </summary>
    private async Task<bool> NeedsCompletionAsync()
    {
        var appResult = await _applicationService.GetByIdAsync(ApplicationId, CancellationToken);
        return appResult.HasValue
            && string.Equals(appResult.Value.SourceType, "ImportedArchive", StringComparison.OrdinalIgnoreCase)
            && appResult.Value.DataCompletedAt == null;
    }

    /// <summary>
    /// 导航到家庭信息修正（复用低收入人口认定申请表单，可编辑全部步骤但户主姓名/身份证锁定）
    /// 导入库建档档案未补全时先进入数据补全模式；仅限本月本周期的当前库档案
    /// </summary>
    [RelayCommand]
    private async Task NavigateToFamilyCorrectionAsync()
    {
        if (!await EnsureChangeManagePermissionAsync()) return;
        if (!await EnsureApplicationSelectedAsync()) return;
        if (!await PrepareForChangeAsync()) return;
        if (!await EnsureValidApplicationIdAsync()) return;
        if (!await EnsureChangeableStatusAsync()) return;

        // 前端周期校验：检查档案是否属于本月经济复核周期
        var periodValidation = await ValidateCurrentPeriodAsync();
        if (periodValidation != null)
        {
            await ShowTipAsync(periodValidation);
            return;
        }

        var mode = await ResolveChangeEntryModeAsync(FormOperationMode.ReviewWithFamilyCorrection);

        _logger.LogBusiness("导航到家庭信息修正", ("ApplicationId", ApplicationId), ("Mode", mode.ToString()));
        await NavigateToPageAsync<Pages.SocialAssistance.ApplicationFormPage, FormPageParameter>(
            new FormPageParameter(mode, ApplicationId));
    }

    /// <summary>
    /// 导航到编辑家庭信息（复用低收入人口认定申请表单，可编辑全部步骤但户主姓名/身份证锁定，无周期限制）
    /// 导入库建档档案未补全时先进入数据补全模式（与经济状况复核一致）
    /// </summary>
    [RelayCommand]
    private async Task NavigateToEditFamilyInfoAsync()
    {
        if (!await EnsureChangeManagePermissionAsync()) return;
        if (!await EnsureApplicationSelectedAsync()) return;
        if (!await PrepareForChangeAsync()) return;
        if (!await EnsureValidApplicationIdAsync()) return;
        if (!await EnsureChangeableStatusAsync()) return;

        var mode = await ResolveChangeEntryModeAsync(FormOperationMode.EditFamilyInfo);

        _logger.LogBusiness("导航到编辑家庭信息", ("ApplicationId", ApplicationId), ("Mode", mode.ToString()));
        await NavigateToPageAsync<Pages.SocialAssistance.ApplicationFormPage, FormPageParameter>(
            new FormPageParameter(mode, ApplicationId));
    }

    /// <summary>
    /// 校验档案是否属于本月经济复核周期
    /// </summary>
    private async Task<string?> ValidateCurrentPeriodAsync()
    {
        try
        {
            // 获取当前经济复核周期（A线）
            var currentTimeline = await _businessTimelineService.GetCurrentTimelineAsync(Models.Enums.TimelineType.EconomicReview);
            var cycleStart = currentTimeline.CycleStartDate;
            var cycleEnd = currentTimeline.CycleEndDate;

            // 获取档案信息
            var appResult = await _applicationService.GetByIdAsync(ApplicationId, CancellationToken);
            if (appResult.IsFailure || appResult.Value == null)
            {
                return "档案不存在或已被删除";
            }

            var application = appResult.Value;

            // 检查档案状态：必须是已批准（Approved）状态才能进行家庭信息修正
            if (application.Status != Constants.ApplicationStatusCodes.APPROVED)
            {
                return "只能修正已批准状态的档案";
            }

            // 检查档案的最近变更记录是否在当前周期内
            // 如果档案没有任何变更记录，说明是新档案，可以修正
            // 如果有变更记录，检查最近一次变更是否在当前周期内
            var changeHistoryResult = await _changeService.GetChangeHistoryAsync(ApplicationId, CancellationToken);
            if (changeHistoryResult.IsFailure)
            {
                _logger.Error($"变更历史查询失败: {changeHistoryResult.Message}");
                return "变更历史查询失败，请稍后重试";
            }
            var changeHistory = changeHistoryResult.Value;
            if (changeHistory != null && changeHistory.Count > 0)
            {
                var latestChange = changeHistory.OrderByDescending(c => c.ChangedAt).First();
                if (latestChange.ChangedAt < cycleStart || latestChange.ChangedAt > cycleEnd)
                {
                    return $"该档案最近一次变更不在当前复核周期内（{cycleStart:MM月dd日}-{cycleEnd:MM月dd日}）";
                }
            }

            return null; // 校验通过
        }
        catch (Exception ex)
        {
            _logger.Error($"周期校验失败: {ex.Message}");
            return "周期校验失败，请稍后重试";
        }
    }

    /// <summary>
    /// 导航到家庭成员变更（复用低收入人口认定申请表单：锁户主、Step2 增删成员、经济可调、重新认定，停旧建新）
    /// 导入库建档档案未补全时先进入数据补全模式（与经济状况复核一致）
    /// </summary>
    [RelayCommand]
    private async Task NavigateToMemberChangeAsync()
    {
        if (!await EnsureChangeManagePermissionAsync()) return;
        if (!await EnsureApplicationSelectedAsync()) return;
        if (!await PrepareForChangeAsync()) return;
        if (!await EnsureValidApplicationIdAsync()) return;
        if (!await EnsureChangeableStatusAsync()) return;

        var mode = await ResolveChangeEntryModeAsync(FormOperationMode.MemberChange);

        _logger.LogBusiness("导航到家庭成员变更", ("ApplicationId", ApplicationId), ("Mode", mode.ToString()));
        await NavigateToPageAsync<Pages.SocialAssistance.ApplicationFormPage, FormPageParameter>(new FormPageParameter(mode, ApplicationId));
    }

    /// <summary>
    /// 导航到户主死亡变更页面
    /// 导入库建档档案未补全时先进入数据补全模式（保存返回变更页后再进入本入口）
    /// </summary>
    [RelayCommand]
    private async Task NavigateToHouseholdDeathAsync()
    {
        if (!await EnsureApplicationSelectedAsync()) return;
        if (!await PrepareForChangeAsync()) return;
        if (!await EnsureValidApplicationIdAsync()) return;
        if (!await EnsureChangeableStatusAsync()) return;

        if (await NeedsCompletionAsync())
        {
            _logger.LogBusiness("导航到数据补全（户主死亡变更前置）", ("ApplicationId", ApplicationId));
            await NavigateToPageAsync<Pages.SocialAssistance.ApplicationFormPage, FormPageParameter>(
                new FormPageParameter(FormOperationMode.Completion, ApplicationId));
            return;
        }

        _logger.LogBusiness("导航到户主死亡变更", ("ApplicationId", ApplicationId));
        await NavigateToPageAsync<Pages.ChangeManagement.HouseholdDeathChangePage, long>(ApplicationId);
    }

    /// <summary>
    /// 导航到户主变更页面
    /// 导入库建档档案未补全时先进入数据补全模式（保存返回变更页后再进入本入口）
    /// </summary>
    [RelayCommand]
    private async Task NavigateToHeadChangeAsync()
    {
        if (!await EnsureChangeManagePermissionAsync()) return;
        if (!await EnsureApplicationSelectedAsync()) return;
        if (!await PrepareForChangeAsync()) return;
        if (!await EnsureValidApplicationIdAsync()) return;
        if (!await EnsureChangeableStatusAsync()) return;

        if (await NeedsCompletionAsync())
        {
            _logger.LogBusiness("导航到数据补全（户主变更前置）", ("ApplicationId", ApplicationId));
            await NavigateToPageAsync<Pages.SocialAssistance.ApplicationFormPage, FormPageParameter>(
                new FormPageParameter(FormOperationMode.Completion, ApplicationId));
            return;
        }

        _logger.LogBusiness("导航到户主变更", ("ApplicationId", ApplicationId));
        await NavigateToPageAsync<Pages.ChangeManagement.HeadChangePage, long>(ApplicationId);
    }

    /// <summary>
    /// 导航到变更供养机构页面（特困人员变更供养方式/机构，停旧建新）。
    /// 导入库建档档案未补全时先进入数据补全模式；仅特困供养人员可办理。
    /// </summary>
    [RelayCommand]
    private async Task NavigateToSupportChangeAsync()
    {
        if (!await EnsureChangeManagePermissionAsync()) return;
        if (!await EnsureApplicationSelectedAsync()) return;
        if (!await PrepareForChangeAsync()) return;
        if (!await EnsureValidApplicationIdAsync()) return;
        if (!await EnsureChangeableStatusAsync()) return;

        if (!ClassificationConstants.IsCodeDestitute(CurrentClassification))
        {
            await ShowTipAsync("仅特困供养人员可以办理变更供养机构");
            return;
        }

        if (await NeedsCompletionAsync())
        {
            _logger.LogBusiness("导航到数据补全（变更供养机构前置）", ("ApplicationId", ApplicationId));
            await NavigateToPageAsync<Pages.SocialAssistance.ApplicationFormPage, FormPageParameter>(
                new FormPageParameter(FormOperationMode.Completion, ApplicationId));
            return;
        }

        _logger.LogBusiness("导航到变更供养机构", ("ApplicationId", ApplicationId));
        await NavigateToPageAsync<Pages.ChangeManagement.SupportChangePage, long>(ApplicationId);
    }

    /// <summary>
    /// 恢复保障：已停保档案 → 在保（Stopped → Approved，清 stop_reason/stop_date，写审计）。
    /// 与 6 个变更入口不同，本命令只对已停保档案开放（IsApplicationStopped 门控），
    /// 服务层另有停旧建新链守卫（已有下游新档的旧档拒绝恢复）。
    /// </summary>
    [RelayCommand]
    private async Task ResumeGuaranteeAsync()
    {
        if (!await EnsureChangeManagePermissionAsync()) return;
        if (!await EnsureApplicationSelectedAsync()) return;

        // 先判停保再走 PrepareForChange：导入库档案 IsApplicationStopped 恒为 false，
        // 提前短路可避免"自动建档"产生无谓副作用（当前库停保档 ApplicationId 已就绪，无影响）
        if (!IsApplicationStopped)
        {
            await ShowTipAsync("该档案当前非已停保状态，无需恢复保障");
            return;
        }

        if (!await PrepareForChangeAsync()) return;
        if (!await EnsureValidApplicationIdAsync()) return;

        var dialog = ServiceProvider.GetRequiredService<IDialogService>();
        var confirm = await dialog.DisplayAlertAsync(
            "恢复保障", "确定将该档案恢复为在保？恢复后可继续办理变更业务。", "确定", "取消");
        if (!confirm) return;

        try
        {
            IsBusy = true;

            var operatorName = string.IsNullOrEmpty(App.CurrentUserName) ? "System" : App.CurrentUserName;
            var result = await _applicationStatusService.ResumeAsync(ApplicationId, operatorName, CancellationToken);
            if (result.IsFailure)
            {
                await ShowTipAsync(result.Message ?? "恢复保障失败");
                return;
            }

            _logger.LogBusiness("恢复保障成功", ("ApplicationId", ApplicationId), ("Operator", operatorName));

            // 刷新档案信息：状态徽标变「已审批」、IsApplicationStopped 复位 → 变更入口重新显示
            await LoadApplicationInfoAsync(ApplicationId);

            // 分类护栏：归档终结停保（判定不合格 / 分类属停保族）的档案恢复后分类仍是停保类，
            // 不重新认定会出现「在保但分类为停保类」的脏口径 → 明确引导先办经济状况复核。
            if (ClassificationConstants.StopCategoryCodes.Contains(CurrentClassification))
                await ShowTipAsync("恢复成功。该档案原判定不合格，请接着办理「经济状况复核」重新认定分类后再调整待遇。");
            else
                await ShowTipAsync("恢复保障成功，档案已恢复为在保，可继续办理变更业务。");
        }
        catch (Exception ex)
        {
            _logger.Error($"恢复保障失败: {ex.Message}");
            await ShowTipAsync("恢复保障失败，请查看日志");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 拒绝配合核验工作：核验失败直接停止保障（只停不建新档，分类与保障金不动）。
    /// 与其余 6 个入口同门（选定档案 → PrepareForChange → 有效 ID → 状态门），叠加 CHANGE_MANAGE 权限门，
    /// 二次确认后调服务；停保后本卡片隐藏、切换为「恢复保障」，可无损逆向恢复。
    /// </summary>
    [RelayCommand]
    private async Task RefuseVerifyStopAsync()
    {
        if (!await EnsureApplicationSelectedAsync()) return;
        if (!await PrepareForChangeAsync()) return;
        if (!await EnsureValidApplicationIdAsync()) return;
        if (!await EnsureChangeableStatusAsync()) return;

        if (await NeedsCompletionAsync())
        {
            _logger.LogBusiness("导航到数据补全（拒绝配合核验工作前置）", ("ApplicationId", ApplicationId));
            await NavigateToPageAsync<Pages.SocialAssistance.ApplicationFormPage, FormPageParameter>(
                new FormPageParameter(FormOperationMode.Completion, ApplicationId));
            return;
        }

        // 权限门（与死亡待办"去办理"同款）：办理档案变更需 CHANGE_MANAGE
        var userId = App.CurrentUserId ?? 0;
        var canManage = userId > 0 &&
            await _permissionService.HasPermissionAsync(userId, PermissionCodes.CHANGE_MANAGE, CancellationToken);
        if (!canManage)
        {
            await ShowTipAsync("无权限办理档案变更，请联系管理员分配「办理信息变更」权限。");
            return;
        }

        var dialog = ServiceProvider.GetRequiredService<IDialogService>();
        var confirm = await dialog.DisplayAlertAsync(
            "拒绝配合核验工作",
            $"确定以「拒绝配合核验工作」为由停止 {ApplicantName} 的保障？\n停止后档案转为已停保，可通过「恢复保障」恢复。",
            "停止保障", "取消");
        if (!confirm) return;

        try
        {
            IsBusy = true;

            var operatorName = string.IsNullOrEmpty(App.CurrentUserName) ? "System" : App.CurrentUserName;
            var result = await _changeService.ExecuteVerifyStopAsync(new VerifyStopContext
            {
                ApplicationId = ApplicationId,
                StopDate = DateTime.Today,
                OperatorName = operatorName
            }, CancellationToken);
            if (result.IsFailure)
            {
                await ShowTipAsync(result.Message ?? "停止保障失败");
                return;
            }

            _logger.LogBusiness("拒绝配合核验工作-停止保障",
                ("ApplicationId", ApplicationId), ("Operator", operatorName), ("ChangeId", result.Value?.ChangeId ?? 0));

            // 刷新档案信息：状态徽标变「已停保」、IsApplicationStopped=true → 本卡片隐藏、恢复保障卡片出现，
            // 变更历史同步出现"核验停止"记录
            await LoadApplicationInfoAsync(ApplicationId);
            await ShowTipAsync("已停止保障（拒绝配合核验工作）。可在「恢复保障」中恢复。");
        }
        catch (Exception ex)
        {
            _logger.Error($"拒绝配合核验工作停止保障失败: {ex.Message}");
            await ShowTipAsync("停止保障失败，请查看日志");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 整户停保（户籍迁出）：全家迁出本县 → 只停旧档、不建新档。
    /// 与核验停止共用同一条服务端链路，仅理由 / change_type / reason_type 参数化为「户籍迁出」口径。
    /// </summary>
    [RelayCommand]
    private async Task HouseholdMoveOutStopAsync()
    {
        if (!await EnsureApplicationSelectedAsync()) return;
        if (!await PrepareForChangeAsync()) return;
        if (!await EnsureValidApplicationIdAsync()) return;
        if (!await EnsureChangeableStatusAsync()) return;

        if (await NeedsCompletionAsync())
        {
            _logger.LogBusiness("导航到数据补全（整户停保户籍迁出前置）", ("ApplicationId", ApplicationId));
            await NavigateToPageAsync<Pages.SocialAssistance.ApplicationFormPage, FormPageParameter>(
                new FormPageParameter(FormOperationMode.Completion, ApplicationId));
            return;
        }

        // 权限门（与拒绝配合核验工作同款）：办理档案变更需 CHANGE_MANAGE
        var userId = App.CurrentUserId ?? 0;
        var canManage = userId > 0 &&
            await _permissionService.HasPermissionAsync(userId, PermissionCodes.CHANGE_MANAGE, CancellationToken);
        if (!canManage)
        {
            await ShowTipAsync("无权限办理档案变更，请联系管理员分配「办理信息变更」权限。");
            return;
        }

        var dialog = ServiceProvider.GetRequiredService<IDialogService>();
        var confirm = await dialog.DisplayAlertAsync(
            "整户停保（户籍迁出）",
            $"确定以「户籍迁出本县」为由停止 {ApplicantName} 的整户保障？\n停止后档案转为已停保，分类与保障金不变，可通过「恢复保障」恢复。",
            "停止保障", "取消");
        if (!confirm) return;

        try
        {
            IsBusy = true;

            var operatorName = string.IsNullOrEmpty(App.CurrentUserName) ? "System" : App.CurrentUserName;
            var result = await _changeService.ExecuteVerifyStopAsync(new VerifyStopContext
            {
                ApplicationId = ApplicationId,
                StopDate = DateTime.Today,
                OperatorName = operatorName,
                StopReason = DictionaryConstants.StopReason.HOUSEHOLD_MOVE_OUT,
                ChangeType = DictionaryConstants.ChangeType.HOUSEHOLD_MOVE_OUT,
                ChangeReasonType = ChangeReasonTypeConstants.HouseholdMoveOut
            }, CancellationToken);
            if (result.IsFailure)
            {
                await ShowTipAsync(result.Message ?? "整户停保（户籍迁出）失败");
                return;
            }

            _logger.LogBusiness("整户停保（户籍迁出）",
                ("ApplicationId", ApplicationId), ("Operator", operatorName), ("ChangeId", result.Value?.ChangeId ?? 0));

            // 刷新档案信息：状态徽标变「已停保」、IsApplicationStopped=true → 本卡片隐藏、恢复保障卡片出现，
            // 变更历史同步出现“整户停保（户籍迁出）”记录
            await LoadApplicationInfoAsync(ApplicationId);
            await ShowTipAsync("已办理整户停保（户籍迁出）。可在「恢复保障」中恢复。");
        }
        catch (Exception ex)
        {
            _logger.Error($"整户停保（户籍迁出）失败: {ex.Message}");
            await ShowTipAsync("整户停保（户籍迁出）失败，请查看日志");
        }
        finally
        {
            IsBusy = false;
        }
    }

    #endregion

}
