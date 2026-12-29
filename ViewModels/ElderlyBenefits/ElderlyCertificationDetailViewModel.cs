using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NewCosmos.Constants;
using NewCosmos.Models.Entities;
using NewCosmos.Models.Results;
using NewCosmos.Services.Core;
using NewCosmos.Services.Domain.ElderlyBenefits;
using NewCosmos.Services.UserManagement;
using NewCosmos.ViewModels.Base;
using System.Collections.ObjectModel;

namespace NewCosmos.ViewModels.ElderlyBenefits;

/// <summary>
/// 高龄年度认证·任务详情页：人员信息 + 凭证图片网格 + 核查结果表单 + 信息变更入口。
/// 与 Web 端认证详情抽屉同口径（凭证带图预览、结果表单可保存），
/// 替代原行内「凭证 Alert / 改结果 ActionSheet」两个零散弹窗。
/// </summary>
public partial class ElderlyCertificationDetailViewModel : ViewModelBase
{
    private readonly IElderlyCertificationService _certificationService;
    private readonly IDialogService _dialogService;
    private readonly ILoggerService _logger;
    private readonly IServiceProvider _serviceProvider;
    private readonly INewPermissionService _permissionService;

    private long _taskId;

    #region 抽象属性实现

    protected override IServiceProvider ServiceProvider => _serviceProvider;
    protected override ILoggerService Logger => _logger;

    #endregion

    #region 数据

    /// <summary>当前认证任务（XAML 绑定 CertTask.*；避免与 System.Threading.Tasks.Task 撞名）。</summary>
    [ObservableProperty]
    private ElderlyCertTask? _certTask;

    [ObservableProperty]
    private bool _canManage;

    /// <summary>认证状态下拉当前项（显示名，须与 CertStatusOptions 一致；保存时转回 Key）。</summary>
    [ObservableProperty]
    private string _certStatus = string.Empty;

    /// <summary>认证方式下拉当前项（显示名，须与 VerifyMethodOptions 一致；保存时转回 Key）。</summary>
    [ObservableProperty]
    private string _verifyMethod = string.Empty;

    [ObservableProperty]
    private string _verifiedAt = string.Empty;

    [ObservableProperty]
    private string _verifiedBy = string.Empty;

    [ObservableProperty]
    private string _resultNote = string.Empty;

    [ObservableProperty]
    private string _deathDate = string.Empty;

    [ObservableProperty]
    private bool _saving;

    /// <summary>认证状态下拉（显示名）；选中后回写 Key。</summary>
    public ObservableCollection<string> CertStatusOptions { get; } = new();

    /// <summary>认证方式下拉（显示名）。</summary>
    public ObservableCollection<string> VerifyMethodOptions { get; } = new();

    private readonly Dictionary<string, string> _certStatusLabelToKey = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _verifyMethodLabelToKey = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _certStatusKeyToLabel = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _verifyMethodKeyToLabel = new(StringComparer.Ordinal);

    /// <summary>凭证列表（含缩略图；PhotoData 转 ImageSource 后不再重复持有原始字节）。</summary>
    public ObservableCollection<ElderlyCertEvidenceItem> EvidenceItems { get; } = new();

    [ObservableProperty]
    private bool _evidenceLoading;

    [ObservableProperty]
    private bool _hasEvidence;

    [ObservableProperty]
    private string _loadError = string.Empty;

    /// <summary>类别中文名（任务快照只存类别码，展示时转中文 + 月金额）。</summary>
    public string CategoryDisplay =>
        CertTask is null
            ? string.Empty
            : $"{ElderlyBenefitConstants.GetCategoryName(CertTask.Category)}"
              + (CertTask.IssueAmount.HasValue ? $" · ￥{CertTask.IssueAmount.Value:0.00}" : string.Empty);

    /// <summary>任务切换后同步类别展示。</summary>
    partial void OnCertTaskChanged(ElderlyCertTask? value) => OnPropertyChanged(nameof(CategoryDisplay));

    #endregion

    public ElderlyCertificationDetailViewModel(
        IElderlyCertificationService certificationService,
        IDialogService dialogService,
        ILoggerService logger,
        IServiceProvider serviceProvider,
        INewPermissionService permissionService)
    {
        _certificationService = certificationService;
        _dialogService = dialogService;
        _logger = logger;
        _serviceProvider = serviceProvider;
        _permissionService = permissionService;

        Title = "认证详情";

        foreach (var option in ElderlyCertificationConstants.CertStatusOptions)
        {
            CertStatusOptions.Add(option.Name);
            _certStatusLabelToKey[option.Name] = option.Key;
            _certStatusKeyToLabel[option.Key] = option.Name;
        }
        foreach (var option in ElderlyCertificationConstants.VerifyMethodOptions)
        {
            VerifyMethodOptions.Add(option.Name);
            _verifyMethodLabelToKey[option.Name] = option.Key;
            _verifyMethodKeyToLabel[option.Key] = option.Name;
        }

        // Picker 的 ItemsSource 是显示名，SelectedItem 也必须用显示名（用英文 Key 会选不中而显示空白）。
        CertStatus = _certStatusKeyToLabel[ElderlyCertificationConstants.CertStatusPending];
        VerifyMethod = _verifyMethodKeyToLabel[ElderlyCertificationConstants.VerifyMethodFace];
    }

    /// <summary>导航参数入口（仅经 NavigateToPageAsync 单一通道调用）。</summary>
    public void Initialize(long taskId) => _taskId = taskId;

    public override async Task OnAppearingAsync()
    {
        await LoadPermissionAsync();
        await LoadAsync();
    }

    private async Task LoadPermissionAsync()
    {
        try
        {
            var userId = App.CurrentUserId ?? 0;
            if (userId <= 0) return;
            var permissions = await _permissionService.CheckPermissionsAsync(
                userId, new[] { PermissionCodes.ELDERLY_EDIT });
            CanManage = permissions.TryGetValue(PermissionCodes.ELDERLY_EDIT, out var canEdit) && canEdit;
        }
        catch (Exception ex)
        {
            CanManage = false;
            _logger.LogError(ex, "认证详情权限加载失败");
        }
    }

    /// <summary>加载任务详情 + 凭证（含图片数据，供网格缩略图）。</summary>
    private async Task LoadAsync()
    {
        if (_taskId <= 0)
        {
            LoadError = "缺少任务编号，请从年度认证名单进入";
            return;
        }

        await ExecuteAsync(async () =>
        {
            var ct = CancellationToken;
            LoadError = string.Empty;

            var taskResult = await _certificationService.GetTaskAsync(_taskId, ct);
            if (taskResult.IsFailure)
                return Result.Failure(taskResult.ErrorCode!, taskResult.Message!);
            if (taskResult.Value is null)
                return Result.Failure(ErrorCodes.NOT_FOUND, "认证任务不存在或已删除");

            CertTask = taskResult.Value;
            Title = $"{CertTask.Name} · 认证详情";

            // 结果表单回填（与 Web 详情抽屉同字段）。Picker 选项是中文显示名，需先把 Key 转回显示名；
            // 未知状态留空由用户明确选择，避免把异常数据静默当成「待核查」保存。
            CertStatus = _certStatusKeyToLabel.GetValueOrDefault(CertTask.CertStatus, string.Empty);
            VerifyMethod = _verifyMethodKeyToLabel.GetValueOrDefault(
                CertTask.VerifyMethod ?? string.Empty,
                _verifyMethodKeyToLabel[ElderlyCertificationConstants.VerifyMethodFace]);
            VerifiedAt = CertTask.VerifiedAt?.ToString("yyyy-MM-dd") ?? string.Empty;
            VerifiedBy = CertTask.VerifiedBy ?? string.Empty;
            ResultNote = CertTask.ResultNote ?? string.Empty;
            DeathDate = CertTask.DeathDate?.ToString("yyyy-MM-dd") ?? string.Empty;

            await LoadEvidenceAsync(ct);
            return Result.Success();
        }, "加载认证详情...");
    }

    /// <summary>凭证带图加载；失败不阻断详情展示，只记日志。</summary>
    private async Task LoadEvidenceAsync(CancellationToken ct)
    {
        EvidenceLoading = true;
        try
        {
            var result = await _certificationService.GetEvidenceAsync(_taskId, includeData: true, ct);
            EvidenceItems.Clear();
            if (result.IsSuccess)
            {
                foreach (var item in (result.Value ?? new List<ElderlyCertEvidence>()).OrderBy(e => e.Seq))
                {
                    EvidenceItems.Add(new ElderlyCertEvidenceItem(item));
                }
            }
            else
            {
                _logger.Warn($"认证凭证加载失败: {result.ErrorCode} {result.Message}");
            }
            HasEvidence = EvidenceItems.Count > 0;
        }
        finally
        {
            EvidenceLoading = false;
        }
    }

    [RelayCommand]
    private async Task ReloadAsync() => await LoadAsync();

    /// <summary>保存核查结果（与 Web 抽屉「保存结果」同口径：死亡必填死亡日期）。</summary>
    [RelayCommand]
    private async Task SaveResultAsync()
    {
        var task = CertTask;
        if (task is null || !CanManage) return;

        var statusKey = _certStatusLabelToKey.GetValueOrDefault(CertStatus, CertStatus);
        if (string.IsNullOrWhiteSpace(statusKey))
        {
            await _dialogService.DisplayAlertAsync("提示", "请选择认证状态", "确定");
            return;
        }
        if (string.Equals(statusKey, ElderlyCertificationConstants.CertStatusDeceased, StringComparison.Ordinal)
            && string.IsNullOrWhiteSpace(DeathDate))
        {
            await _dialogService.DisplayAlertAsync("提示", "认证状态为「已去世」时请填写死亡日期", "确定");
            return;
        }
        if (!string.IsNullOrWhiteSpace(VerifiedAt) && !DateTime.TryParse(VerifiedAt, out _))
        {
            await _dialogService.DisplayAlertAsync("提示", "认证日期格式不正确（yyyy-MM-dd）", "确定");
            return;
        }
        if (!string.IsNullOrWhiteSpace(DeathDate) && !DateTime.TryParse(DeathDate, out _))
        {
            await _dialogService.DisplayAlertAsync("提示", "死亡日期格式不正确（yyyy-MM-dd）", "确定");
            return;
        }

        var verifyMethodKey = _verifyMethodLabelToKey.GetValueOrDefault(
            VerifyMethod, ElderlyCertificationConstants.VerifyMethodOther);
        DateTime? verifiedAt = string.IsNullOrWhiteSpace(VerifiedAt)
            ? (statusKey == ElderlyCertificationConstants.CertStatusPending ? task.VerifiedAt : DateTime.Today)
            : DateTime.Parse(VerifiedAt);
        DateTime? deathDate = string.Equals(statusKey, ElderlyCertificationConstants.CertStatusDeceased, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(DeathDate)
            ? DateTime.Parse(DeathDate)
            : null;

        Saving = true;
        try
        {
            var result = await _certificationService.UpdateTaskResultAsync(
                task.Id,
                statusKey,
                verifyMethodKey,
                verifiedAt,
                string.IsNullOrWhiteSpace(VerifiedBy) ? App.CurrentUserName : VerifiedBy.Trim(),
                ResultNote?.Trim() ?? string.Empty,
                deathDate,
                App.CurrentUserName,
                CancellationToken);

            if (result.IsFailure)
            {
                await _dialogService.DisplayAlertAsync("保存失败",
                    UserFriendlyMessages.Get(result.ErrorCode!, result.Message), "确定");
                return;
            }

            _logger.LogBusiness("高龄认证-详情保存结果",
                ("TaskId", task.Id), ("CertStatus", statusKey));

            await _dialogService.ShowSnackBarAsync("认证结果已保存");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "认证详情保存结果异常");
            await _dialogService.DisplayAlertAsync("保存失败", $"保存异常：{ex.Message}", "确定");
        }
        finally
        {
            Saving = false;
        }
    }

    /// <summary>信息变更入口：改走档案补全页承载录入（合同 §6，与名单行入口同路径）。</summary>
    [RelayCommand]
    private async Task OpenInfoChangeAsync()
    {
        var task = CertTask;
        if (task is null) return;

        if (!CanManage)
        {
            await _dialogService.DisplayAlertAsync(
                "无权限", "当前账号没有高龄编辑权限，不能提交信息变更。", "确定");
            return;
        }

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
}

/// <summary>
/// 凭证行：展示用实体 + 缩略图。
/// PhotoData 只在构造时转一次 ImageSource，之后不再额外持有原始字节，避免列表常驻大对象。
/// </summary>
public sealed class ElderlyCertEvidenceItem
{
    public ElderlyCertEvidenceItem(ElderlyCertEvidence entity)
    {
        Id = entity.Id;
        Seq = entity.Seq;
        EvidenceTypeName = entity.EvidenceTypeName;
        DisplayName = entity.Display;
        FileSizeDisplay = entity.FileSizeDisplay;
        Thumbnail = entity.PhotoData is { Length: > 0 }
            ? ImageSource.FromStream(() => new MemoryStream(entity.PhotoData))
            : null;
    }

    public long Id { get; }
    public int Seq { get; }
    public string EvidenceTypeName { get; }
    public string DisplayName { get; }
    public string FileSizeDisplay { get; }
    public ImageSource? Thumbnail { get; }
    public bool HasThumbnail => Thumbnail is not null;
}
