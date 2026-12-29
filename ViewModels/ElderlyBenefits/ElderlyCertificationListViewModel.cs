using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NewCosmos.Constants;
using NewCosmos.Helpers;
using NewCosmos.Models.Entities;
using NewCosmos.Models.Results;
using NewCosmos.Services.Core;
using NewCosmos.Services.Domain.ElderlyBenefits;
using NewCosmos.Services.UserManagement;
using NewCosmos.ViewModels.Base;
using System.Collections.ObjectModel;
using System.Globalization;

namespace NewCosmos.ViewModels.ElderlyBenefits;

/// <summary>
/// 普惠高龄年度认证工作台：批次、名单快照、统计、筛选与逐人详情/信息变更入口。
/// 批量导入已拆到 <see cref="ElderlyCertificationImportViewModel"/>（与 Web 同为独立页）；
/// 凭证与核查结果并入 <see cref="ElderlyCertificationDetailViewModel"/> 详情页。
/// 停发走「停发预览」页逐人办理，停发成功后由停发页回写认证任务。
/// </summary>
public partial class ElderlyCertificationListViewModel : PagedSearchViewModelBase
{
    private readonly IElderlyCertificationService _certificationService;
    private readonly ElderlyCertificationPersonReportService _personReports;
    private readonly IFileService _fileService;
    private readonly IDialogService _dialogService;
    private readonly ILoggerService _logger;
    private readonly IServiceProvider _serviceProvider;
    private readonly INewPermissionService _permissionService;

    private bool _suppressCampaignReload;

    /// <summary>重置筛选时抑制下拉 setter 各自触发的重复加载。</summary>
    private bool _suppressFilterReload;

    #region 抽象属性实现

    protected override IServiceProvider ServiceProvider => _serviceProvider;
    protected override ILoggerService Logger => _logger;

    #endregion

    #region 数据集合

    public ObservableCollection<ElderlyCertCampaign> Campaigns { get; } = new();
    public ObservableCollection<ElderlyCertTask> Tasks { get; } = new();
    public ObservableCollection<string> CertStatusOptions { get; } = new();
    public ObservableCollection<string> EvidenceStatusOptions { get; } = new();

    private readonly Dictionary<string, string> _certStatusLabelToKey = new();
    private readonly Dictionary<string, string> _evidenceStatusLabelToKey = new();

    [ObservableProperty]
    private ElderlyCertCampaign? _selectedCampaign;

    [ObservableProperty]
    private string _selectedCertStatus = "全部";

    [ObservableProperty]
    private string _selectedEvidenceStatus = "全部";

    [ObservableProperty]
    private string _totalText = "0";

    [ObservableProperty]
    private string _pendingText = "0";

    [ObservableProperty]
    private string _verifiedText = "0";

    [ObservableProperty]
    private string _evidenceIssueText = "0";

    [ObservableProperty]
    private string _stopCandidateText = "0";

    [ObservableProperty]
    private string _completionRateText = "0%";

    [ObservableProperty]
    private string _campaignInfo = "请选择或新建认证批次";

    [ObservableProperty]
    private bool _canManage;

    /// <summary>ELDERLY_VIEW：停发预览查看入口（不要求编辑权限）。</summary>
    [ObservableProperty]
    private bool _canView;

    #endregion

    public ElderlyCertificationListViewModel(
        IElderlyCertificationService certificationService,
        ElderlyCertificationPersonReportService personReports,
        IFileService fileService,
        IDialogService dialogService,
        ILoggerService logger,
        IServiceProvider serviceProvider,
        INewPermissionService permissionService)
    {
        _certificationService = certificationService;
        _personReports = personReports;
        _fileService = fileService;
        _dialogService = dialogService;
        _logger = logger;
        _serviceProvider = serviceProvider;
        _permissionService = permissionService;

        Title = "高龄年度认证";
        PageSize = 20;

        CertStatusOptions.Add("全部");
        foreach (var option in ElderlyCertificationConstants.CertStatusOptions)
        {
            CertStatusOptions.Add(option.Name);
            _certStatusLabelToKey[option.Name] = option.Key;
        }

        EvidenceStatusOptions.Add("全部");
        foreach (var (key, label) in new[]
                 {
                     (ElderlyCertificationConstants.EvidenceStatusComplete, "凭证齐全"),
                     (ElderlyCertificationConstants.EvidenceStatusPartial, "部分缺失"),
                     (ElderlyCertificationConstants.EvidenceStatusMissing, "全部缺失"),
                     (ElderlyCertificationConstants.EvidenceStatusAmbiguous, "文件名歧义"),
                     (ElderlyCertificationConstants.EvidenceStatusNone, "无凭证")
                 })
        {
            EvidenceStatusOptions.Add(label);
            _evidenceStatusLabelToKey[label] = key;
        }
    }

    #region 生命周期

    public override async Task OnAppearingAsync()
    {
        await LoadPermissionAsync();
        await LoadCampaignsAsync();
        if (SelectedCampaign != null)
        {
            await LoadDataAsync();
            await LoadStatsAsync();
        }
    }

    private async Task LoadPermissionAsync()
    {
        try
        {
            var userId = App.CurrentUserId ?? 0;
            if (userId <= 0) return;
            var permissions = await _permissionService.CheckPermissionsAsync(
                userId, new[] { PermissionCodes.ELDERLY_VIEW, PermissionCodes.ELDERLY_EDIT });
            CanView = permissions.TryGetValue(PermissionCodes.ELDERLY_VIEW, out var canView) && canView;
            CanManage = permissions.TryGetValue(PermissionCodes.ELDERLY_EDIT, out var canManage) && canManage;
        }
        catch (Exception ex)
        {
            CanView = false;
            CanManage = false;
            _logger.LogError(ex, "高龄认证权限加载失败");
        }
    }

    private async Task LoadCampaignsAsync()
    {
        await ExecuteAsync(async () =>
        {
            var ct = CancellationToken;
            var result = await _certificationService.GetCampaignsAsync(ct);
            if (result.IsFailure)
                return Result.Failure(result.ErrorCode!, result.Message!);

            var list = result.Value ?? new List<ElderlyCertCampaign>();
            Campaigns.Clear();
            foreach (var campaign in list)
                Campaigns.Add(campaign);

            _suppressCampaignReload = true;
            if (SelectedCampaign == null || list.All(c => c.Id != SelectedCampaign.Id))
                SelectedCampaign = list.FirstOrDefault();
            _suppressCampaignReload = false;

            UpdateCampaignInfo();
            return Result.Success();
        }, "加载认证批次...");
    }

    partial void OnSelectedCampaignChanged(ElderlyCertCampaign? value)
    {
        UpdateCampaignInfo();

        if (_suppressCampaignReload) return;
        PageIndex = 1;
        SafeFireAndForget(async () =>
        {
            await LoadDataAsync();
            await LoadStatsAsync();
        });
    }

    partial void OnSelectedCertStatusChanged(string value)
    {
        if (_suppressFilterReload || SelectedCampaign == null) return;
        PageIndex = 1;
        SafeFireAndForget(LoadDataAsync);
    }

    partial void OnSelectedEvidenceStatusChanged(string value)
    {
        if (_suppressFilterReload || SelectedCampaign == null) return;
        PageIndex = 1;
        SafeFireAndForget(LoadDataAsync);
    }

    private void UpdateCampaignInfo()
    {
        CampaignInfo = SelectedCampaign == null
            ? "请选择或新建认证批次"
            : $"{SelectedCampaign.DisplayName} · {SelectedCampaign.PeriodDisplay} · {SelectedCampaign.StatusName}";
    }

    protected override async Task LoadDataAsync()
    {
        if (SelectedCampaign == null)
        {
            Tasks.Clear();
            TotalCount = 0;
            return;
        }

        await ExecuteAsync(async () =>
        {
            var ct = CancellationToken;
            var result = await _certificationService.GetTasksPagedAsync(
                SelectedCampaign.Id,
                SearchText,
                GetCertStatusKey(SelectedCertStatus),
                GetEvidenceStatusKey(SelectedEvidenceStatus),
                PageIndex,
                PageSize,
                ct);

            if (result.IsFailure)
                return Result.Failure(result.ErrorCode!, result.Message!);

            Tasks.Clear();
            foreach (var task in result.Value.Items)
                Tasks.Add(task);
            TotalCount = result.Value.TotalCount;
            return Result.Success();
        }, "加载认证名单...");
    }

    private async Task LoadStatsAsync()
    {
        if (SelectedCampaign == null) return;
        try
        {
            var result = await _certificationService.GetStatsAsync(SelectedCampaign.Id, CancellationToken);
            if (result.IsFailure)
            {
                _logger.Warn($"高龄认证统计加载失败: {result.Message}");
                return;
            }

            var stats = result.Value;
            TotalText = stats.Total.ToString("N0");
            PendingText = stats.Pending.ToString("N0");
            VerifiedText = stats.Verified.ToString("N0");
            EvidenceIssueText = stats.EvidenceIssue.ToString("N0");
            StopCandidateText = stats.StopCandidate.ToString("N0");
            CompletionRateText = stats.CompletionRateText;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "高龄认证统计加载异常");
        }
    }

    #endregion

    #region 命令

    [RelayCommand]
    private async Task ReloadAsync()
    {
        await LoadCampaignsAsync();
        if (SelectedCampaign != null)
        {
            await LoadDataAsync();
            await LoadStatsAsync();
        }
    }

    [RelayCommand]
    private async Task CreateCampaignAsync()
    {
        if (!CanManage)
        {
            await _dialogService.DisplayAlertAsync("无权限", "当前账号没有高龄编辑权限，不能新建认证批次", "确定");
            return;
        }

        var yearText = await _dialogService.DisplayPromptAsync(
            "新建认证批次",
            "认证年度",
            "下一步", "取消",
            DateTime.Today.Year.ToString(CultureInfo.InvariantCulture),
            4,
            Keyboard.Numeric);
        if (string.IsNullOrWhiteSpace(yearText)) return;
        if (!int.TryParse(yearText, out var year) || year is < 2000 or > 2100)
        {
            await _dialogService.DisplayAlertAsync("提示", "年度不合法", "确定");
            return;
        }

        var defaultName = $"{year}年度高龄津贴领取资格认证";
        var name = await _dialogService.DisplayPromptAsync("新建认证批次", "批次名称", "创建", "取消", defaultName, 100);
        if (string.IsNullOrWhiteSpace(name)) return;

        var start = new DateTime(year, 1, 1);
        var end = new DateTime(year, 12, 31);
        var result = await _certificationService.CreateCampaignAsync(
            year, 1, name.Trim(), start, end, true, App.CurrentUserName, CancellationToken);

        if (result.IsFailure)
        {
            await _dialogService.DisplayAlertAsync("创建失败", UserFriendlyMessages.Get(result.ErrorCode!, result.Message), "确定");
            return;
        }

        await LoadCampaignsAsync();
        var created = Campaigns.FirstOrDefault(c => c.Id == result.Value);
        if (created != null)
            SelectedCampaign = created;
        await _dialogService.ShowSnackBarAsync("认证批次已创建");
    }

    [RelayCommand]
    private async Task GenerateRosterAsync()
    {
        if (!CanManage)
        {
            await _dialogService.DisplayAlertAsync("无权限", "当前账号没有高龄编辑权限，不能生成名单", "确定");
            return;
        }
        if (SelectedCampaign == null)
        {
            await _dialogService.DisplayAlertAsync("提示", "请先选择认证批次", "确定");
            return;
        }

        var confirm = await _dialogService.DisplayAlertAsync(
            "生成应认证名单",
            $"将按“在享 Confirmed 档案 + 名册 Active 未建档人员”生成/刷新 {SelectedCampaign.DisplayName} 的名单快照。已存在的任务不会覆盖，只补新增人员。",
            "生成", "取消");
        if (!confirm) return;

        var result = await _certificationService.GenerateRosterAsync(SelectedCampaign.Id, App.CurrentUserName, CancellationToken);
        if (result.IsFailure)
        {
            await _dialogService.DisplayAlertAsync("生成失败", UserFriendlyMessages.Get(result.ErrorCode!, result.Message), "确定");
            return;
        }

        await LoadDataAsync();
        await LoadStatsAsync();
        await _dialogService.DisplayAlertAsync("提示", $"名单已刷新，本次新增 {result.Value} 人", "确定");
    }

    [RelayCommand]
    private async Task SyncDeceasedAsync()
    {
        if (!CanManage)
        {
            await _dialogService.DisplayAlertAsync("无权限", "当前账号没有高龄编辑权限，不能同步已去世人员", "确定");
            return;
        }
        if (SelectedCampaign == null)
        {
            await _dialogService.DisplayAlertAsync("提示", "请先选择认证批次", "确定");
            return;
        }

        var confirm = await _dialogService.DisplayAlertAsync(
            "同步已去世人员",
            $"将在“已退出高龄”且停发原因为“去世”的档案中检索 {SelectedCampaign.DisplayName} 名单。认证状态为“待核查”的匹配人员将自动改为“已去世”并回填死亡日期；已通过、已停发等已有结论的人员不会改动。",
            "开始同步", "取消");
        if (!confirm) return;

        var result = await _certificationService.SyncDeceasedFromStoppedArchivesAsync(
            SelectedCampaign.Id, App.CurrentUserName, CancellationToken);
        if (result.IsFailure)
        {
            await _dialogService.DisplayAlertAsync("同步失败", UserFriendlyMessages.Get(result.ErrorCode!, result.Message), "确定");
            return;
        }

        await LoadDataAsync();
        await LoadStatsAsync();
        var value = result.Value;
        var names = value.UpdatedNames.Count > 0
            ? "：" + string.Join("、", value.UpdatedNames.Take(20)) + (value.UpdatedNames.Count > 20 ? " 等" : string.Empty)
            : string.Empty;
        var skipped = value.Skipped > 0 ? $"，跳过 {value.Skipped} 人（非待核查状态）" : string.Empty;
        await _dialogService.DisplayAlertAsync(
            "同步完成",
            $"检索到匹配人员 {value.Matched} 人，已更新为“已去世” {value.Updated} 人{names}{skipped}",
            "确定");
    }

    /// <summary>
    /// 信息变更入口：改走档案补全页承载录入（合同 §6），保存时按白名单字段 diff 提交 Pending 变更单。
    /// 权限 ELDERLY_EDIT；名册未建档（ApplicationId 为空）先补建档 —— 合同 §4.1 只有已确认档案可写。
    /// </summary>
    /// <summary>单人认证报告单 PDF（含手持身份证照片），保存到输出根“认证报告单”目录。</summary>
    [RelayCommand]
    private async Task ExportPersonReportAsync(ElderlyCertTask? task)
    {
        if (task == null) return;

        try
        {
            var pdf = await _personReports.RenderPdfAsync(task.Id, CancellationToken);
            if (pdf.IsFailure)
            {
                await _dialogService.DisplayAlertAsync(
                    "生成失败", UserFriendlyMessages.Get(pdf.ErrorCode!, pdf.Message), "确定");
                return;
            }

            var directory = OutputPathHelper.GetCategoryDirectory(
                OutputCategories.ElderlyCertificationPersonReport);
            var name = new string((task.Name ?? "未命名")
                .Where(c => !Path.GetInvalidFileNameChars().Contains(c)).ToArray());
            var file = Path.Combine(directory,
                $"{name}_{task.Id}_认证报告单_{DateTime.Now:yyyyMMddHHmmss}.pdf");
            await _fileService.WriteAllBytesAsync(file, pdf.Value, CancellationToken);

            await _dialogService.DisplayAlertAsync("报告单已生成", file, "确定");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "生成高龄认证报告单失败");
            await _dialogService.DisplayAlertAsync("生成失败", $"生成报告单异常：{ex.Message}", "确定");
        }
    }

    [RelayCommand]
    private async Task OpenInfoChangeAsync(ElderlyCertTask? task)
    {
        if (!CanManage)
        {
            await _dialogService.DisplayAlertAsync(
                "无权限", "当前账号没有高龄编辑权限，不能提交信息变更。", "确定");
            return;
        }
        if (task == null) return;

        if (task.ApplicationId is not > 0)
        {
            var goCreate = await _dialogService.DisplayAlertAsync(
                "未建档",
                $"[{task.Name}] 名册尚未建档，无法提交信息变更。\n是否现在补建档？建档后请回到本名单再点「信息变更」。",
                "去建档", "取消");
            if (goCreate)
            {
                await NavigateToPageAsync<Pages.ElderlyBenefits.ElderlyApplicationFormPage, ElderlyFormPageParameter>(
                    new ElderlyFormPageParameter(FormOperationMode.Create,
                        PrefillIdCard: task.IdCard, PrefillName: task.Name));
            }
            return;
        }

        await NavigateToPageAsync<Pages.ElderlyBenefits.ElderlyApplicationFormPage, ElderlyFormPageParameter>(
            new ElderlyFormPageParameter(FormOperationMode.Edit, task.ApplicationId,
                InfoChangeTaskId: task.Id));
    }

    /// <summary>变更审批入口：查看用 ELDERLY_VIEW；通过/驳回在审批页再校验 ELDERLY_EDIT。</summary>
    [RelayCommand]
    private async Task OpenInfoChangeListAsync()
    {
        if (!CanView)
        {
            await _dialogService.DisplayAlertAsync(
                "无权限", "当前账号没有查看高龄认证的权限，不能打开变更审批。", "确定");
            return;
        }

        await NavigateToPageAsync<Pages.ElderlyBenefits.ElderlyInfoChangeListPage>();
    }

    /// <summary>
    /// 停发预览入口：查看用 ELDERLY_VIEW；逐人停发/暂缓/排除在预览页再校验 ELDERLY_EDIT。
    /// 返回本页时 OnAppearing 会重新加载名单与统计（认证任务已被停发回写）。
    /// </summary>
    [RelayCommand]
    private async Task OpenStopPreviewAsync()
    {
        if (!CanView)
        {
            await _dialogService.DisplayAlertAsync(
                "无权限", "当前账号没有查看高龄认证的权限，不能打开停发预览。", "确定");
            return;
        }
        if (SelectedCampaign == null)
        {
            await _dialogService.DisplayAlertAsync("提示", "请先选择认证批次", "确定");
            return;
        }

        await NavigateToPageAsync<Pages.ElderlyBenefits.ElderlyCertificationStopPreviewPage, ElderlyCertCampaign>(
            SelectedCampaign);
    }

    /// <summary>报表入口：查看用 ELDERLY_VIEW，导出所需权限与查看一致（ELDERLY_VIEW）。</summary>
    [RelayCommand]
    private async Task OpenReportAsync()    {
        if (!CanView)
        {
            await _dialogService.DisplayAlertAsync(
                "无权限", "当前账号没有查看高龄认证的权限，不能打开认证报表。", "确定");
            return;
        }
        if (SelectedCampaign == null)
        {
            await _dialogService.DisplayAlertAsync("提示", "请先选择认证批次", "确定");
            return;
        }

        await NavigateToPageAsync<Pages.ElderlyBenefits.ElderlyCertificationReportPage, long>(
            SelectedCampaign.Id);
    }

    [RelayCommand]
    private async Task OpenImportAsync()
    {
        if (!CanManage)
        {
            await _dialogService.DisplayAlertAsync("无权限", "当前账号没有高龄编辑权限，不能批量导入", "确定");
            return;
        }
        if (SelectedCampaign == null)
        {
            await _dialogService.DisplayAlertAsync("提示", "请先选择认证批次", "确定");
            return;
        }

        await NavigateToPageAsync<Pages.ElderlyBenefits.ElderlyCertificationImportPage, long>(
            SelectedCampaign.Id);
    }

    /// <summary>
    /// 详情入口：人员信息 + 凭证图片 + 核查结果表单（与 Web 详情抽屉同口径）。
    /// 原行内「凭证 Alert / 改结果 ActionSheet」两个零散弹窗并入本页。
    /// </summary>
    [RelayCommand]
    private async Task OpenDetailAsync(ElderlyCertTask? task)
    {
        if (task == null) return;
        await NavigateToPageAsync<Pages.ElderlyBenefits.ElderlyCertificationDetailPage, long>(task.Id);
    }

    /// <summary>重置筛选（搜索词 + 两个状态下拉）并回到第一页，与 Web「重置」同口径。</summary>
    [RelayCommand]
    private async Task ResetSearchAsync()
    {
        // 下拉 setter 会各自触发一次加载，这里抑制掉，只在末尾统一加载一次
        _suppressFilterReload = true;
        SearchText = string.Empty;
        SelectedCertStatus = "全部";
        SelectedEvidenceStatus = "全部";
        _suppressFilterReload = false;

        PageIndex = 1;
        await LoadDataAsync();
    }

    #endregion

    #region 工具

    private string? GetCertStatusKey(string label) =>
        string.IsNullOrWhiteSpace(label) || label == "全部" ? null : _certStatusLabelToKey.GetValueOrDefault(label);

    private string? GetEvidenceStatusKey(string label) =>
        string.IsNullOrWhiteSpace(label) || label == "全部" ? null : _evidenceStatusLabelToKey.GetValueOrDefault(label);

    #endregion
}
