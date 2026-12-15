using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Maui.ApplicationModel;
using NewCosmos.Constants;
using NewCosmos.Components;
using NewCosmos.Services.Core;
using NewCosmos.Services.Domain.UserManagement;
using NewCosmos.Navigation;
using NewCosmos.Services.Domain.Reporting;
using NewCosmos.Services.UserManagement;
using NewCosmos.ViewModels.Base;
using System.Collections.ObjectModel;

namespace NewCosmos.ViewModels.Mobile;

public partial class MobileMainViewModel : ViewModelBase
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILoggerService _logger;
    private readonly INewPermissionService _permissionService;
    private readonly IConfigService _configService;
    private readonly IDialogService _dialogService;
    private readonly IWindowTitleService _windowTitleService;
    private readonly IStatisticsService _statisticsService;
    private readonly IAppUpdateCoordinator _updateCoordinator;
    private readonly IUpdateService _updateService;
    private readonly ISessionStore _sessionStore;
    private readonly INavigationService _navigationService;
    private readonly IUserSessionService _sessionService;
    private readonly ISessionLifecycleService _sessionLifecycle;

    private bool _permissionsLoading;
    private int _permissionRetryCount;
    private bool _hasAnyModulePermission;
    private bool _redirectingToLogin;

    protected override IServiceProvider ServiceProvider => _serviceProvider;
    protected override ILoggerService Logger => _logger;

    public string AppVersion => _configService.GetAppOptions().Version;
    public string CurrentUserName => App.CurrentUserName ?? "用户";

    /// <summary>当前 Tab 的简洁页头标题/副标题。</summary>
    [ObservableProperty] private string _pageTitle = "工作台";
    [ObservableProperty] private string _pageSubtitle = "日常业务与待办";

    /// <summary>今日日期（工作台副标题用，形如 12月14日）。</summary>
    public string TodayText => DateTime.Now.ToString("M月d日");

    #region Tab 状态

    [ObservableProperty] private bool _isWorkspaceSelected = true;
    [ObservableProperty] private bool _isVerifySelected;
    [ObservableProperty] private bool _isArchiveSelected;
    [ObservableProperty] private bool _isProfileSelected;

    #endregion

    #region 权限

    [ObservableProperty] private bool _canAccessSocialAssistance;
    [ObservableProperty] private bool _canAccessElderlyBenefit;
    [ObservableProperty] private bool _canAccessAssetVerification;
    [ObservableProperty] private bool _canAccessMonthlyAudit;
    [ObservableProperty] private bool _canAccessArchiveQuery;
    [ObservableProperty] private bool _canAccessDatabaseManagement;
    [ObservableProperty] private bool _canAccessUserManagement;
    [ObservableProperty] private bool _canAccessLottery;
    [ObservableProperty] private bool _canAccessDuty;
    [ObservableProperty] private bool _canAccessReprint;
    [ObservableProperty] private bool _canAccessRecovery;
    [ObservableProperty] private bool _canAccessChange;
    [ObservableProperty] private bool _canAccessTempRelief;
    [ObservableProperty] private bool _canAccessSocialAssistanceReport;
    [ObservableProperty] private bool _canAccessAssetMonthlyReport;
    [ObservableProperty] private bool _canAccessCollegeStudent;
    [ObservableProperty] private bool _canAccessOrganizationManagement;
    [ObservableProperty] private bool _canAccessTemplateManagement;

    #endregion

    #region 核对模块统计

    [ObservableProperty] private string _pendingReportCount = "—";
    [ObservableProperty] private string _monthlyCompletedCount = "—";
    [ObservableProperty] private string _monthlyNewCount = "—";
    [ObservableProperty] private string _yearTotalCount = "—";

    #endregion

    #region 内容区（卡片数据，视图在 MobileMainPage.xaml 模板渲染）

    public ObservableCollection<MobileTileGroup> WorkspaceGroups { get; } = new();
    public ObservableCollection<ModuleCardViewModel> VerifyFeatureCards { get; } = new();
    public ObservableCollection<ModuleCardViewModel> ArchiveCards { get; } = new();
    public ObservableCollection<ModuleCardViewModel> ManagementCards { get; } = new();

    public bool HasNoWorkspaceGroups => WorkspaceGroups.Count == 0;
    public bool HasNoVerifyCards => VerifyFeatureCards.Count == 0;
    public bool HasNoArchiveCards => ArchiveCards.Count == 0;
    public bool HasManagementCards => ManagementCards.Count > 0;

    #endregion

    public MobileMainViewModel(
        IServiceProvider serviceProvider,
        ILoggerService logger,
        INewPermissionService permissionService,
        IConfigService configService,
        IDialogService dialogService,
        IWindowTitleService windowTitleService,
        IStatisticsService statisticsService,
        IAppUpdateCoordinator updateCoordinator,
        IUpdateService updateService,
        ISessionStore sessionStore,
        INavigationService navigationService,
        IUserSessionService sessionService,
        ISessionLifecycleService sessionLifecycle)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
        _permissionService = permissionService;
        _configService = configService;
        _dialogService = dialogService;
        _windowTitleService = windowTitleService;
        _statisticsService = statisticsService;
        _updateCoordinator = updateCoordinator;
        _updateService = updateService;
        _sessionStore = sessionStore;
        _navigationService = navigationService;
        _sessionService = sessionService;
        _sessionLifecycle = sessionLifecycle;

        // 卡片数据在构造期构建一次；权限到位后 RebuildCards 重建（权限未加载时全部隐藏，与原实现一致）
        RebuildCards();

        // 简洁页头：工作台显示问候 + 日期，其余 Tab 在切换时更新
        _pageTitle = $"你好，{CurrentUserName}";
        _pageSubtitle = $"{TodayText} · 日常业务与待办";
    }

    public async Task InitializeAsync()
    {
        try
        {
            var userId = App.CurrentUserId ?? 0;
            if (userId <= 0)
            {
                var restored = await TryRestoreSessionAsync();
                if (!restored)
                {
                    await GoToLoginAsync("会话已失效，请重新登录");
                    return;
                }
            }

            await LoadPermissionsAsync();
            if (IsWorkspaceSelected)
            {
                PageTitle = $"你好，{CurrentUserName}";
                PageSubtitle = $"{TodayText} · 日常业务与待办";
            }
            _ = LoadStatsAsync();
            // 启动静默检查更新：免登录（会话恢复）直达主页时登录页的检查不会执行，此处兜底（每次进程一次）
            _ = CheckForUpdatesOnStartupAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "手机端首页初始化失败");
        }
    }

    private async Task<bool> TryRestoreSessionAsync()
    {
        try
        {
            var session = await _sessionStore.LoadAsync();
            if (session == null || session.UserId <= 0 || session.SessionId == Guid.Empty)
                return false;

            // 启动流程已负责保留/清除本地缓存；此处查询失败仅表示无法恢复，不能再误判为会话失效
            var validation = await _sessionService.ValidateAsync(session.SessionId, session.DeviceId);
            if (validation.IsFailure)
            {
                _logger.Warn($"恢复会话校验失败: {validation.Message}");
                return false;
            }

            if (!validation.Value.IsActive)
            {
                _logger.Warn($"会话已失效: {validation.Value.Status}/{validation.Value.EndReason}");
                try { await _sessionStore.ClearAsync(); } catch { /* 已尽力清除 */ }
                return false;
            }

            App.ApplySession(session);
            App.SetCurrentSessionId(session.SessionId);
            await _sessionLifecycle.StartAsync(session.SessionId);
            _logger.Info($"会话已恢复: UserId={session.UserId}");
            return true;
        }
        catch (Exception ex)
        {
            _logger.Warn($"恢复会话失败: {ex.Message}");
            return false;
        }
    }

    private async Task GoToLoginAsync(string? toast = null)
    {
        if (_redirectingToLogin) return;
        _redirectingToLogin = true;

        if (!string.IsNullOrEmpty(toast))
            await ShowSnackBarAsync(toast!, SnackBarType.Warning);

        try { await _sessionLifecycle.StopAsync(); } catch { /* 已尽力停止 */ }
        App.ClearSession();
        try { await _sessionStore.ClearAsync(); } catch { /* 已尽力清除 */ }

        await _navigationService.SetRootAsync(NavigationKeys.Login);
        _windowTitleService.SetPageTitle(null);
        _redirectingToLogin = false;
    }

    #region SnackBar

    // 隐藏基类同名成员：本实现语义不同（阻塞 4 秒 + 先复位再显示），故保留而不是改用基类
    private new async Task ShowSnackBarAsync(string message, SnackBarType type = SnackBarType.Warning)
    {
        SnackBarMessage = message;
        SnackBarType = type;
        IsSnackBarVisible = false;
        IsSnackBarVisible = true;
        await Task.Delay(4000);
        IsSnackBarVisible = false;
    }

    #endregion

    #region 权限加载

    private async Task LoadPermissionsAsync()
    {
        if (_permissionsLoading) return;
        var userId = App.CurrentUserId ?? 0;
        if (userId <= 0)
        {
            await GoToLoginAsync("会话已失效，请重新登录");
            return;
        }

        _permissionsLoading = true;
        try
        {
            var codes = new[]
            {
                PermissionCodes.INCOME_VIEW,
                PermissionCodes.ELDERLY_VIEW,
                PermissionCodes.ASSET_VIEW,
                PermissionCodes.ASSET_MAUDIT,
                PermissionCodes.ARCHIVE_VIEW,
                PermissionCodes.DB_CENTER_ACCESS,
                PermissionCodes.USER_VIEW,
                PermissionCodes.LOTTERY_ACCESS,
                PermissionCodes.DUTY_VIEW,
                PermissionCodes.RECOVERY_VIEW,
                PermissionCodes.CHANGE_VIEW,
                PermissionCodes.TEMP_CREATE,
                PermissionCodes.REPORT_VIEW,
                PermissionCodes.ASSET_REPORT,
                PermissionCodes.COLLEGE_MANAGE,
                PermissionCodes.ORG_VIEW,
                PermissionCodes.TEMPLATE_MANAGE,
            };
            var result = await _permissionService.CheckPermissionsAsync(userId, codes);
            if (result != null)
            {
                bool Has(string code) => result.TryGetValue(code, out var v) && v;
                CanAccessSocialAssistance = Has(PermissionCodes.INCOME_VIEW);
                CanAccessElderlyBenefit = Has(PermissionCodes.ELDERLY_VIEW);
                CanAccessAssetVerification = Has(PermissionCodes.ASSET_VIEW);
                CanAccessMonthlyAudit = Has(PermissionCodes.ASSET_MAUDIT);
                CanAccessArchiveQuery = Has(PermissionCodes.ARCHIVE_VIEW);
                CanAccessDatabaseManagement = Has(PermissionCodes.DB_CENTER_ACCESS);
                CanAccessUserManagement = Has(PermissionCodes.USER_VIEW);
                CanAccessLottery = Has(PermissionCodes.LOTTERY_ACCESS);
                CanAccessDuty = Has(PermissionCodes.DUTY_VIEW);
                CanAccessRecovery = Has(PermissionCodes.RECOVERY_VIEW);
                CanAccessChange = Has(PermissionCodes.CHANGE_VIEW);
                CanAccessTempRelief = Has(PermissionCodes.TEMP_CREATE);
                CanAccessSocialAssistanceReport = Has(PermissionCodes.REPORT_VIEW);
                CanAccessAssetMonthlyReport = Has(PermissionCodes.ASSET_REPORT);
                // 大学生管理入口与承接同权（与桌面 MainViewModel.NavigateToCollegeStudentAsync 口径一致，
                // 旧实现用 INCOME_VIEW 导致手机端低收入查看权即可进大学生管理页）
                CanAccessCollegeStudent = Has(PermissionCodes.COLLEGE_MANAGE);
                CanAccessOrganizationManagement = Has(PermissionCodes.ORG_VIEW);
                CanAccessTemplateManagement = Has(PermissionCodes.TEMPLATE_MANAGE);
                // 与桌面 MainViewModel 同口径：任一业务域查看/办理权限即可进入补打中心
                CanAccessReprint = Has(PermissionCodes.INCOME_VIEW) || Has(PermissionCodes.TEMP_CREATE)
                    || Has(PermissionCodes.ELDERLY_VIEW) || Has(PermissionCodes.ASSET_VIEW)
                    || Has(PermissionCodes.CHANGE_VIEW);

                _hasAnyModulePermission = CanAccessSocialAssistance || CanAccessElderlyBenefit
                    || CanAccessAssetVerification || CanAccessMonthlyAudit || CanAccessArchiveQuery
                    || CanAccessDatabaseManagement || CanAccessUserManagement || CanAccessLottery
                    || CanAccessDuty || CanAccessRecovery || CanAccessChange || CanAccessTempRelief
                    || CanAccessSocialAssistanceReport || CanAccessAssetMonthlyReport
                    || CanAccessCollegeStudent || CanAccessOrganizationManagement
                    || CanAccessTemplateManagement || CanAccessReprint;
                _permissionRetryCount = 0;

                // 权限到位后重建内容区：构造期构建时权限尚未加载，工作台卡片会全部隐藏
                RebuildCards();
                OnPropertyChanged(nameof(HasNoWorkspaceGroups));
                OnPropertyChanged(nameof(HasNoVerifyCards));
                OnPropertyChanged(nameof(HasNoArchiveCards));
                OnPropertyChanged(nameof(HasManagementCards));
            }
        }
        catch (Exception ex)
        {
            // 失败不清零：保留上次 CanAccess*（有旧状态则菜单不消失）
            _logger.LogError(ex, "加载权限失败（保留上次状态）");
            if (_hasAnyModulePermission)
            {
                await ShowSnackBarAsync("权限加载失败，正在重试", SnackBarType.Warning);
            }
            else
            {
                await ShowSnackBarAsync("权限加载失败，请检查网络后重试", SnackBarType.Error);
            }
            _ = RetryPermissionsLaterAsync();
        }
        finally
        {
            _permissionsLoading = false;
        }
    }

    private async Task RetryPermissionsLaterAsync()
    {
        // 指数退避：2s、4s、8s…上限 30s，最多自动重试 5 次
        if (_permissionRetryCount >= 5) return;
        _permissionRetryCount++;
        var delayMs = Math.Min(30_000, 2_000 * (1 << (_permissionRetryCount - 1)));
        await Task.Delay(delayMs);
        if (_redirectingToLogin) return;
        await LoadPermissionsAsync();
    }

    #endregion

    #region 统计加载

    private async Task LoadStatsAsync()
    {
        try
        {
            var result = await _statisticsService.GetAssetVerificationStatsAsync();
            if (result.HasValue)
            {
                PendingReportCount = result.Value.PendingReportCount.ToString("N0");
                MonthlyCompletedCount = result.Value.MonthlyCompleted.ToString("N0");
                MonthlyNewCount = result.Value.MonthlyNew.ToString("N0");
                YearTotalCount = result.Value.YearTotal.ToString("N0");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "核对模块统计加载异常");
        }
    }

    #endregion

    #region 卡片数据构建（视图在 MobileMainPage.xaml 模板渲染）

    private void RebuildCards()
    {
        WorkspaceGroups.Clear();

        var common = new MobileTileGroup { Title = "常用业务" };
        AddTile(common, "\ue85d", "低收入人口救助帮扶", "申请建档 · 草稿续办 · 档案编辑", "#EFF6FF", CanAccessSocialAssistance, NavigateToSocialAssistanceAsync);
        AddTile(common, "\ue914", "高龄津贴发放", "申请登记 · 停发 · 复核", "#F5F3FF", CanAccessElderlyBenefit, NavigateToElderlyBenefitsAsync);
        AddTile(common, "\ue548", "临时救助", "急难型 · 支出型救助", "#FFF7ED", CanAccessTempRelief, NavigateToTempReliefAsync);
        AddTile(common, "\ue627", "保障对象动态管理", "户主变更 · 成员增减 · 死亡减员", "#ECFDF5", CanAccessChange, NavigateToChangeManagementAsync);
        AddGroup(common);

        var lowIncome = new MobileTileGroup { Title = "低收入专项" };
        AddTile(lowIncome, "\ue88b", "渐退期管理", "进行中与已到期的渐退户", "#FFFBEB", CanAccessSocialAssistance, NavigateToGracePeriodAsync);
        AddTile(lowIncome, "\ue80c", "大学生管理", "在校大学生救助帮扶管理", "#E0F2FE", CanAccessCollegeStudent, NavigateToCollegeStudentAsync);
        AddTile(lowIncome, "\ue850", "后补追缴", "停止人员追缴 · 手工录入", "#ECFDF5", CanAccessRecovery, NavigateToRecoveryAsync);
        AddTile(lowIncome, "\ue85c", "救助月报表", "救助统计月度报表", "#EEF2FF", CanAccessSocialAssistanceReport, NavigateToSocialAssistanceMonthlyReportAsync);
        AddGroup(lowIncome);

        var other = new MobileTileGroup { Title = "其他" };
        AddTile(other, "\ue838", "彩票助手", "机选 · 智能预测", "#FFF1F2", CanAccessLottery, NavigateToLotteryAsync);
        AddGroup(other);

        VerifyFeatureCards.Clear();
        if (CanAccessAssetVerification)
            AddFeatureCard("\ue8e8", "快速经济核对", "发起单户家庭经济状况核对申请", "#FFF7ED", OpenQuickVerificationAsync);
        if (CanAccessMonthlyAudit)
            AddFeatureCard("\ue862", "月度审核", "核对报告上传、复核与批量处理", "#FFF7ED", OpenMonthlyAuditAsync);
        if (CanAccessAssetMonthlyReport)
            AddFeatureCard("\ue85c", "核对月报表", "资产核查月度报表统计", "#FFF7ED", OpenAssetMonthlyReportAsync);

        ArchiveCards.Clear();
        AddArchiveCard("\ue2c7", "救助档案管理", "历史档案检索查阅", "#ECFDF5", CanAccessArchiveQuery, NavigateToMobileArchiveAsync);
        AddArchiveCard("\ue413", "档案照片", "查询 · 采集 · 补全 · 打印", "#F5F3FF", CanAccessArchiveQuery, OpenPhotoBackfillAsync);
        AddArchiveCard("\ue8ad", "打印任务", "查看推送打印任务状态", "#EEF2FF", true, NavigateToPrintJobsAsync);
        AddArchiveCard("\ue889", "历史补打中心", "按人检索 · 批量补打", "#E0F2FE", CanAccessReprint, NavigateToReprintAsync);
        AddArchiveCard("\ue873", "死亡情况说明", "死亡申报 · 身份聚合 · 文书出具", "#F1F0FB", CanAccessArchiveQuery, NavigateToDeathStatementAsync);

        ManagementCards.Clear();
        AddManagementCard("\ue1db", "数据中心", "备份恢复 · 数据导入导出", CanAccessDatabaseManagement, NavigateToDatabaseAsync);
        AddManagementCard("\ue8d3", "用户与权限管理", "账户 · 角色 · 权限配置", CanAccessUserManagement, NavigateToUserManagementAsync);
        AddManagementCard("\ue0af", "经办机构管理", "组织架构与机构树", CanAccessOrganizationManagement, NavigateToOrganizationAsync);
        AddManagementCard("\ue02f", "文书模板管理", "模板上传 · 字段映射 · 维护", CanAccessTemplateManagement, NavigateToTemplateManagementAsync);
        AddManagementCard("\ue916", "值班管理", "按月查看值班表", CanAccessDuty, NavigateToDutyScheduleAsync);
    }

    private static void AddTile(MobileTileGroup group, string iconGlyph, string title, string subtitle, string bgColor, bool accessible, Func<Task> onTap)
    {
        if (!accessible) return;
        group.Cards.Add(new ModuleCardViewModel
        {
            Icon = iconGlyph,
            IconGlyph = iconGlyph,
            Title = title,
            Subtitle = subtitle,
            BgColor = bgColor,
            ShowArrow = true,
            Command = new AsyncRelayCommand(onTap)
        });
    }

    private void AddGroup(MobileTileGroup group)
    {
        if (group.Cards.Count > 0)
            WorkspaceGroups.Add(group);
    }

    private void AddFeatureCard(string iconGlyph, string title, string subtitle, string bgColor, Func<Task> onTap)
    {
        VerifyFeatureCards.Add(new ModuleCardViewModel
        {
            Icon = iconGlyph, IconGlyph = iconGlyph, Title = title, Subtitle = subtitle, BgColor = bgColor,
            ShowArrow = true, Command = new AsyncRelayCommand(onTap)
        });
    }

    private void AddArchiveCard(string iconGlyph, string title, string subtitle, string bgColor, bool accessible, Func<Task> onTap)
    {
        if (!accessible) return;
        ArchiveCards.Add(new ModuleCardViewModel
        {
            Icon = iconGlyph, IconGlyph = iconGlyph, Title = title, Subtitle = subtitle, BgColor = bgColor,
            ShowArrow = true, Command = new AsyncRelayCommand(onTap)
        });
    }

    private void AddManagementCard(string iconGlyph, string title, string subtitle, bool accessible, Func<Task> onTap)
    {
        if (!accessible) return;
        ManagementCards.Add(new ModuleCardViewModel
        {
            Icon = iconGlyph, IconGlyph = iconGlyph, Title = title, Subtitle = subtitle,
            BgColor = "#EEF2FF", ShowArrow = true, Command = new AsyncRelayCommand(onTap)
        });
    }

    [RelayCommand]
    private async Task LogoutAsync()
    {
        var confirm = await _dialogService.DisplayAlertAsync("确认", "确定要退出登录吗", "确定", "取消");
        if (!confirm) return;

        _logger.LogSecurity("用户登出", ("UserId", App.CurrentUserId ?? 0));
        await _sessionLifecycle.LogoutAsync();
    }

    /// <summary>检查更新（共用在线更新流程；Android 下载 APK 并触发系统安装）。</summary>
    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        await _updateCoordinator.CheckAndPromptAsync(manual: true);
    }

    /// <summary>
    /// 启动静默检查更新（每次进程一次）：手机端常态是免登录直达主页，
    /// 登录页的启动检查不执行；失败仅记日志，不阻断使用（与 Windows 登录页检查同策略）。
    /// </summary>
    private async Task CheckForUpdatesOnStartupAsync()
    {
        // 一次性闸：与登录页/Windows 主页的启动检查共用，同进程只真正检查一次
        if (!_updateService.TryBeginStartupCheck()) return;

        try
        {
            var options = _configService.GetUpdateOptions();
            if (!options.Enabled || !options.CheckOnStartup) return;

            await _updateCoordinator.CheckAndPromptAsync(manual: false);
        }
        catch (Exception ex)
        {
            _logger.Warn($"手机端启动更新检查异常（放行）: {ex.Message}");
        }
    }

    #endregion
    #region Tab 选择

    [RelayCommand]
    private void SelectWorkspace()
    {
        IsWorkspaceSelected = true; IsVerifySelected = false; IsArchiveSelected = false; IsProfileSelected = false;
        PageTitle = $"你好，{CurrentUserName}";
        PageSubtitle = $"{TodayText} · 日常业务与待办";
    }

    [RelayCommand]
    private void SelectVerify()
    {
        IsWorkspaceSelected = false; IsVerifySelected = true; IsArchiveSelected = false; IsProfileSelected = false;
        PageTitle = "家庭经济状况核对";
        PageSubtitle = "核对报告上传 · 月度审核 · 统计报表";
    }

    [RelayCommand]
    private void SelectArchive()
    {
        IsWorkspaceSelected = false; IsVerifySelected = false; IsArchiveSelected = true; IsProfileSelected = false;
        PageTitle = "档案管理";
        PageSubtitle = "档案检索 · 照片补全 · 打印补打";
    }

    [RelayCommand]
    private void SelectProfile()
    {
        IsWorkspaceSelected = false; IsVerifySelected = false; IsArchiveSelected = false; IsProfileSelected = true;
        PageTitle = "我的";
        PageSubtitle = "账号 · 管理工具 · 更新与关于";
    }

    #endregion

    #region 导航命令

    private async Task NavigateToSocialAssistanceAsync()
    {
        await NavigateToPageAsync<Pages.SocialAssistance.ApplicationWorkflowPage>("业务申请工作流");
    }

    private async Task NavigateToElderlyBenefitsAsync()
    {
        await NavigateToPageAsync<Pages.ElderlyBenefits.ElderlyBenefitsHomePage>("高龄津贴发放");
    }

    private async Task NavigateToChangeManagementAsync()
    {
        await NavigateToPageAsync<Pages.ChangeManagement.ChangePage>("保障对象动态管理");
    }

    private async Task NavigateToTempReliefAsync()
    {
        await NavigateToPageAsync<Pages.TempRelief.TempReliefListPage>("临时救助");
    }

    private async Task NavigateToGracePeriodAsync()
    {
        await NavigateToPageAsync<Pages.SocialAssistance.GracePeriodExpiringListPage>("渐退期管理");
    }

    private async Task NavigateToMobileArchiveAsync()
    {
        await NavigateToPageAsync<Pages.Mobile.MobileArchiveQueryPage>("救助档案管理");
    }

    /// <summary>死亡情况说明（工作台卡片入口：六步线性向导——申报填写 → 身份与提醒 → 文书输出）</summary>
    private async Task NavigateToDeathStatementAsync()
    {
        await NavigateToPageAsync<Pages.Mobile.MobileDeathStatementPage>("死亡情况说明");
    }

    /// <summary>照片管理（统一页）：按人检索 → 补全/采集/打印/导出。</summary>
    private async Task OpenPhotoBackfillAsync()
    {
        await NavigateToPageAsync<Pages.ArchiveManagement.ArchivePhotoQueryPage, Models.Requests.ArchivePhotoQueryParameter>(
            new Models.Requests.ArchivePhotoQueryParameter(OpenBackfill: false, AutoSearch: false));
    }

    /// <summary>更新日志（当前版本 / 检查更新 / 升级历史：本机轨迹 + 服务端全量）。</summary>
    [RelayCommand]
    private Task OpenUpdateLogAsync() => NavigateToPageAsync<Pages.Config.UpdateLogPage>("更新日志");

    /// <summary>在线会话：当前账号登录设备与强制下线。</summary>
    [RelayCommand]
    private Task OpenOnlineSessionsAsync() => NavigateToPageAsync<Pages.UserManagement.OnlineSessionsPage>("在线会话");

    [RelayCommand]
    private async Task OpenWebsite1Async()
    {
        try
        {
            await Launcher.OpenAsync(new Uri("https://sua17.cn"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "打开作者官网失败");
            await _dialogService.DisplayAlertAsync("提示", "无法打开作者官网，请检查网络或浏览器", "确定");
        }
    }

    [RelayCommand]
    private async Task OpenWebsite2Async()
    {
        try
        {
            await Launcher.OpenAsync(new Uri("https://zwfw.mzt.hlj.gov.cn/casserver/login"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "打开民政官网失败");
            await _dialogService.DisplayAlertAsync("提示", "无法打开民政官网，请检查网络或浏览器", "确定");
        }
    }

    private async Task NavigateToCollegeStudentAsync()
    {
        // 入口门控（与桌面 MainViewModel.NavigateToCollegeStudentAsync 同口径：COLLEGE_MANAGE）
        var userId = App.CurrentUserId ?? 0;
        if (userId <= 0 ||
            !await _permissionService.HasPermissionAsync(userId, PermissionCodes.COLLEGE_MANAGE, CancellationToken))
        {
            _logger.LogSecurity("大学生管理入口被拦截", ("UserId", userId), ("Reason", "NoPermission"), ("Platform", "Android"));
            await _dialogService.DisplayAlertAsync("无权限", "无权限访问大学生管理，请联系管理员分配权限。", "确定");
            return;
        }

        await NavigateToPageAsync<Pages.SocialAssistance.CollegeStudentManagementPage>("大学生管理");
    }

    private async Task NavigateToSocialAssistanceMonthlyReportAsync()
    {
        await NavigateToPageAsync<Pages.Reporting.MonthlyReportPage>("救助月报表");
    }

    private async Task NavigateToDutyScheduleAsync()
    {
        await NavigateToPageAsync<Pages.DutyManagement.DutySchedulePage>("值班管理");
    }

    private async Task NavigateToPrintJobsAsync()
    {
        await NavigateToPageAsync<Pages.Mobile.MobilePrintJobsPage>("打印任务");
    }

    /// <summary>数据中心（Android 由 PageResolver 解析 MobileDatabaseManagementPage）</summary>
    private async Task NavigateToDatabaseAsync()
    {
        await NavigateToPageAsync<Pages.DatabaseManagement.DatabaseManagementPage>("数据中心");
    }

    /// <summary>用户与权限管理（Android 由 PageResolver 解析 MobileUserManagementPage）</summary>
    private async Task NavigateToUserManagementAsync()
    {
        await NavigateToPageAsync<Pages.UserManagement.UserManagementPage>("用户与权限管理");
    }

    /// <summary>经办机构管理（Android 由 PageResolver 解析 MobileOrganizationPage）</summary>
    private async Task NavigateToOrganizationAsync()
    {
        await NavigateToPageAsync<Pages.UserManagement.OrganizationPage>("经办机构管理");
    }

    /// <summary>文书模板管理（Android 由 PageResolver 解析 MobileTemplateManagementPage）</summary>
    private async Task NavigateToTemplateManagementAsync()
    {
        await NavigateToPageAsync<Pages.ArchiveManagement.TemplateManagementPage>("文书模板管理");
    }

    /// <summary>历史补打中心（Android 由 PageResolver 解析 MobileUnifiedReprintPage）</summary>
    private async Task NavigateToReprintAsync()
    {
        await NavigateToPageAsync<Pages.Reprint.UnifiedReprintPage>("历史补打中心");
    }

    /// <summary>彩票助手（现有页面 2 列卡片，手机基本可用）</summary>
    private async Task NavigateToLotteryAsync()
    {
        await NavigateToPageAsync<Pages.Lottery.LotteryHomePage>("彩票助手");
    }

    private async Task NavigateToRecoveryAsync()
    {
        await NavigateToPageAsync<Pages.Recovery.RecoverySearchPage>("后补追缴");
    }

    private async Task OpenQuickVerificationAsync()
    {
        if (!CanAccessAssetVerification)
        {
            await _dialogService.DisplayAlertAsync("权限不足", "您没有快速核对的访问权限", "确定");
            return;
        }
        await NavigateToPageAsync<Pages.AssetVerification.QuickAssetVerificationPage>("快速经济核对");
    }

    private async Task OpenMonthlyAuditAsync()
    {
        if (!CanAccessMonthlyAudit)
        {
            await _dialogService.DisplayAlertAsync("权限不足", "您没有月度审核的访问权限", "确定");
            return;
        }
        await NavigateToPageAsync<Pages.AssetVerification.MonthlyAssetAuditPage>("月度审核");
    }

    private async Task OpenAssetMonthlyReportAsync()
    {
        if (!CanAccessAssetMonthlyReport)
        {
            await _dialogService.DisplayAlertAsync("权限不足", "您没有核对月报表的访问权限", "确定");
            return;
        }
        await NavigateToPageAsync<Pages.AssetVerification.MonthlyReportPage>("核对月报表");
    }

    // 已删除（2026-11 死代码）：ShowPcOnlyAsync——非 RelayCommand 且全仓无调用方/无 XAML 绑定。

    #endregion
}
