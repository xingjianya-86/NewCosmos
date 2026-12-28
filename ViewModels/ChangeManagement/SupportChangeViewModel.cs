using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NewCosmos.Constants;
using NewCosmos.Helpers;
using NewCosmos.Models.Entities;
using NewCosmos.Models.NavigationData;
using NewCosmos.Models.Results;
using NewCosmos.Services.Core;
using NewCosmos.Services.Domain.ChangeManagement;
using NewCosmos.Services.Domain.SocialAssistance;
using NewCosmos.Services.Domain.UserManagement;
using NewCosmos.ViewModels.Base;
using System.Collections.ObjectModel;

namespace NewCosmos.ViewModels.ChangeManagement;

/// <summary>
/// 特困人员变更供养机构（变更供养方式）ViewModel：
/// 分散↔集中或集中 A→集中 B，提交后停旧建新，新档输出审批表/评估报告/协议。
/// </summary>
public partial class SupportChangeViewModel : ViewModelBase
{
    private readonly IServiceProvider _serviceProvider;
    private readonly IApplicationService _applicationService;
    private readonly IChangeService _changeService;
    private readonly IOrganizationService _organizationService;
    private readonly ICaregiverService _caregiverService;
    private readonly ICapabilityAssessmentService _capabilityAssessmentService;
    private readonly IDialogService _dialogService;
    private readonly ILoggerService _logger;

    private List<Organization> _institutions = new();
    private CapabilityAssessment? _existingAssessment;

    protected override IServiceProvider ServiceProvider => _serviceProvider;
    protected override ILoggerService Logger => _logger;

    #region 当前档案信息

    [ObservableProperty]
    private long _applicationId;

    [ObservableProperty]
    private string _applicantName = string.Empty;

    [ObservableProperty]
    private string _applicantIdCard = string.Empty;

    [ObservableProperty]
    private string _currentClassificationName = string.Empty;

    [ObservableProperty]
    private decimal _currentAmount;

    [ObservableProperty]
    private string _currentSupportMode = string.Empty;

    [ObservableProperty]
    private string _currentSupportModeName = "—";

    [ObservableProperty]
    private long _currentInstitutionId;

    [ObservableProperty]
    private string _currentInstitutionName = "—";

    [ObservableProperty]
    private bool _hasCaregiver;

    [ObservableProperty]
    private bool _hasExistingAssessment;

    #endregion

    #region 变更信息

    /// <summary>新供养方式选项（下拉固定两项）。</summary>
    public ObservableCollection<string> TargetModeOptions { get; } = new() { "集中供养", "分散供养" };

    /// <summary>新供养方式下拉索引：0=集中供养，1=分散供养。</summary>
    [ObservableProperty]
    private int _selectedTargetModeIndex;

    /// <summary>目标为分散供养但原档案无照料人时提示先补全。</summary>
    [ObservableProperty]
    private bool _needCaregiverWarning;

    [ObservableProperty]
    private string _targetMode = ClassificationConstants.SupportMode.CENTRALIZED;

    [ObservableProperty]
    private bool _isTargetCentralized = true;

    [ObservableProperty]
    private ObservableCollection<string> _institutionNames = new();

    [ObservableProperty]
    private int _selectedInstitutionIndex = -1;

    [ObservableProperty]
    private long? _targetInstitutionId;

    [ObservableProperty]
    private string _changeReason = string.Empty;

    [ObservableProperty]
    private DateTime _approvalDate = DateTime.Today;

    [ObservableProperty]
    private ObservableCollection<string> _reasonPresets = new();

    [ObservableProperty]
    private string _directionText = "未发生变化";

    [ObservableProperty]
    private bool _requiresAssessment;

    #endregion

    #region 自理能力评估（跨方式必填）

    [ObservableProperty]
    private bool _eating = true;

    [ObservableProperty]
    private bool _dressing = true;

    [ObservableProperty]
    private bool _gettingInOutOfBed = true;

    [ObservableProperty]
    private bool _usingToilet = true;

    [ObservableProperty]
    private bool _indoorWalking = true;

    [ObservableProperty]
    private bool _bathing = true;

    [ObservableProperty]
    private DateTime _assessmentDate = DateTime.Today;

    [ObservableProperty]
    private string _assessorName = string.Empty;

    [ObservableProperty]
    private string _remark = string.Empty;

    #endregion

    public SupportChangeViewModel(
        IServiceProvider serviceProvider,
        IApplicationService applicationService,
        IChangeService changeService,
        IOrganizationService organizationService,
        ICaregiverService caregiverService,
        ICapabilityAssessmentService capabilityAssessmentService,
        IDialogService dialogService,
        ILoggerService logger)
    {
        _serviceProvider = serviceProvider;
        _applicationService = applicationService;
        _changeService = changeService;
        _organizationService = organizationService;
        _caregiverService = caregiverService;
        _capabilityAssessmentService = capabilityAssessmentService;
        _dialogService = dialogService;
        _logger = logger;
        Title = "变更供养机构";
    }

    /// <summary>
    /// 加载档案、供养机构列表、照料人与既有能力评估。
    /// </summary>
    public async Task LoadDataAsync(long applicationId)
    {
        ApplicationId = applicationId;
        IsBusy = true;
        try
        {
            _logger.LogBusiness("加载变更供养机构数据", ("ApplicationId", applicationId));

            var appResult = await _applicationService.GetByIdAsync(applicationId, CancellationToken);
            if (appResult.IsFailure || appResult.Value == null)
            {
                await _dialogService.DisplayAlertAsync("提示", appResult.Message ?? "档案不存在", "确定");
                return;
            }
            var app = appResult.Value;

            ApplicantName = app.ApplicantName;
            ApplicantIdCard = app.ApplicantIdCard;
            CurrentClassificationName = ClassificationConstants.ConvertFromCode(app.ClassificationResult ?? string.Empty);
            CurrentAmount = app.TotalGuaranteeAmount;
            CurrentInstitutionId = app.SupportInstitutionId;

            var mode = DestituteSupportChangeHelper.NormalizeMode(app.DestituteSupportType);
            if (mode.Length == 0) mode = DestituteSupportChangeHelper.NormalizeMode(app.SupportMode);
            if (mode.Length == 0)
            {
                mode = (app.ClassificationResult ?? string.Empty).Contains("Centralized", StringComparison.OrdinalIgnoreCase)
                    ? ClassificationConstants.SupportMode.CENTRALIZED
                    : ClassificationConstants.SupportMode.SCATTERED;
            }
            CurrentSupportMode = mode;
            CurrentSupportModeName = DestituteSupportChangeHelper.ModeName(mode);

            // 供养机构列表
            var instResult = await _organizationService.GetSpecialCareInstitutionsAsync(CancellationToken);
            if (instResult.IsFailure)
            {
                _logger.Warn($"加载特困供养机构失败: {instResult.Message}");
            }
            _institutions = instResult.Value ?? new List<Organization>();
            InstitutionNames.Clear();
            foreach (var inst in _institutions)
            {
                InstitutionNames.Add(inst.Name);
            }

            var currentInst = _institutions.FirstOrDefault(i => i.Id == CurrentInstitutionId);
            if (currentInst != null)
            {
                CurrentInstitutionName = currentInst.Name;
            }
            else if (CurrentInstitutionId > 0)
            {
                var currentInstResult = await _organizationService.GetByIdAsync((int)CurrentInstitutionId, CancellationToken);
                if (currentInstResult.IsSuccess && currentInstResult.Value != null)
                {
                    CurrentInstitutionName = currentInstResult.Value.Name;
                }
            }

            // 照料人
            var caregiverResult = await _caregiverService.GetByApplicationIdAsync(applicationId, CancellationToken);
            HasCaregiver = caregiverResult.IsSuccess && (caregiverResult.Value?.Count ?? 0) > 0;
            NeedCaregiverWarning = !IsTargetCentralized && !HasCaregiver;

            // 既有能力评估（预填勾选项）
            var assessmentResult = await _capabilityAssessmentService.GetByApplicationIdAsync(applicationId, CancellationToken);
            _existingAssessment = assessmentResult.IsSuccess ? assessmentResult.Value : null;
            HasExistingAssessment = _existingAssessment != null;
            if (_existingAssessment != null)
            {
                Eating = _existingAssessment.Eating == 1;
                Dressing = _existingAssessment.Dressing == 1;
                GettingInOutOfBed = _existingAssessment.GettingInOutOfBed == 1;
                UsingToilet = _existingAssessment.UsingToilet == 1;
                IndoorWalking = _existingAssessment.IndoorWalking == 1;
                Bathing = _existingAssessment.Bathing == 1;
                AssessmentDate = _existingAssessment.AssessmentDate == default
                    ? DateTime.Today
                    : _existingAssessment.AssessmentDate;
                AssessorName = _existingAssessment.AssessorName ?? string.Empty;
                Remark = _existingAssessment.Remark ?? string.Empty;
            }

            // 默认新方式：原为分散则默认集中（优待集中），原为集中则默认保持集中换机构
            SelectedTargetModeIndex = mode == ClassificationConstants.SupportMode.SCATTERED ? 0 : 0;
            ApplyTargetMode(ClassificationConstants.SupportMode.CENTRALIZED);
            // 默认选中当前机构（集中换机构时便于对比）
            if (CurrentInstitutionId > 0)
            {
                var idx = _institutions.FindIndex(i => i.Id == CurrentInstitutionId);
                if (idx >= 0) SelectedInstitutionIndex = idx;
            }
        }
        catch (Exception ex)
        {
            _logger.Error($"加载变更供养机构数据失败: {ex.Message}");
            await _dialogService.DisplayAlertAsync("错误", "加载变更供养机构数据失败", "确定");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private string ResolveDirection()
    {
        var newMode = TargetMode;
        var newInstitutionId = newMode == ClassificationConstants.SupportMode.CENTRALIZED
            ? (TargetInstitutionId ?? 0)
            : 0;
        return DestituteSupportChangeHelper.ResolveDirection(
            CurrentSupportMode, newMode, CurrentInstitutionId, newInstitutionId);
    }

    private void ApplyTargetMode(string mode)
    {
        TargetMode = mode;
        IsTargetCentralized = mode == ClassificationConstants.SupportMode.CENTRALIZED;
        if (!IsTargetCentralized)
        {
            SelectedInstitutionIndex = -1;
            TargetInstitutionId = null;
        }
        else if (SelectedInstitutionIndex >= 0 && SelectedInstitutionIndex < _institutions.Count)
        {
            TargetInstitutionId = _institutions[SelectedInstitutionIndex].Id;
        }

        NeedCaregiverWarning = !IsTargetCentralized && !HasCaregiver;
        RequiresAssessment = DestituteSupportChangeHelper.RequiresAssessmentReport(ResolveDirection());
        UpdateDirectionAndPresets();
    }

    private void UpdateDirectionAndPresets()
    {
        var direction = ResolveDirection();
        RequiresAssessment = DestituteSupportChangeHelper.RequiresAssessmentReport(direction);
        DirectionText = direction switch
        {
            DestituteSupportChangeHelper.DirectionScatteredToCentralized => "分散供养 → 集中供养",
            DestituteSupportChangeHelper.DirectionCentralizedToScattered => "集中供养 → 分散供养",
            DestituteSupportChangeHelper.DirectionCentralizedInstitutionChange => "集中供养机构变更",
            _ => "未发生变化"
        };

        ReasonPresets.Clear();
        string[] presets;
        if (direction == DestituteSupportChangeHelper.DirectionScatteredToCentralized)
        {
            presets =
            [
                "生活自理能力下降，需集中照护",
                "经评估属部分或完全丧失生活自理能力，按政策优先集中供养",
                "本人自愿申请转为集中供养",
                "亲属无照料条件，无法继续居家照料",
                "原照料服务人无法继续履行照料义务"
            ];
        }
        else if (direction == DestituteSupportChangeHelper.DirectionCentralizedToScattered)
        {
            presets =
            [
                "生活自理能力恢复或稳定，具备居家生活条件",
                "本人自愿申请转回分散供养",
                "亲属愿意接回照料，经本人同意转为分散供养",
                "经评估具备生活自理能力，按政策鼓励居家分散供养",
                "本人申请退出集中供养"
            ];
        }
        else
        {
            presets =
            [
                "原供养机构服务调整，不再具备供养条件",
                "本人自愿申请变更供养机构",
                "为便于亲属探视和就近照料，申请变更供养机构",
                "供养机构统筹调整安排至新供养机构",
                "原供养机构协议解除或到期，转至新供养机构"
            ];
        }
        foreach (var preset in presets)
        {
            ReasonPresets.Add(preset);
        }
    }

    partial void OnSelectedTargetModeIndexChanged(int value)
    {
        if (value < 0) return;
        ApplyTargetMode(value == 0
            ? ClassificationConstants.SupportMode.CENTRALIZED
            : ClassificationConstants.SupportMode.SCATTERED);
    }

    partial void OnSelectedInstitutionIndexChanged(int value)
    {
        if (value >= 0 && value < _institutions.Count)
        {
            TargetInstitutionId = _institutions[value].Id;
        }
        else
        {
            TargetInstitutionId = IsTargetCentralized ? null : 0;
        }
        UpdateDirectionAndPresets();
    }

    [RelayCommand]
    private void ApplyReasonPreset(string? preset)
    {
        if (!string.IsNullOrWhiteSpace(preset))
        {
            ChangeReason = preset;
        }
    }

    [RelayCommand]
    private async Task ConfirmChangeAsync()
    {
        if (string.IsNullOrWhiteSpace(TargetMode))
        {
            await _dialogService.DisplayAlertAsync("验证失败", "请选择新供养方式", "确定");
            return;
        }

        var direction = ResolveDirection();
        if (direction.Length == 0)
        {
            await _dialogService.DisplayAlertAsync("验证失败", "请选择与原档案不同的供养方式或供养机构", "确定");
            return;
        }

        if (string.IsNullOrWhiteSpace(ChangeReason))
        {
            await _dialogService.DisplayAlertAsync("验证失败", "请填写特困供养方式转变原因", "确定");
            return;
        }

        var targetInstitutionId = IsTargetCentralized ? (TargetInstitutionId ?? 0) : 0;
        if (IsTargetCentralized && targetInstitutionId <= 0)
        {
            await _dialogService.DisplayAlertAsync("验证失败", "集中供养必须选择供养机构", "确定");
            return;
        }

        if (!IsTargetCentralized && !HasCaregiver)
        {
            await _dialogService.DisplayAlertAsync("验证失败",
                "转为分散供养前请先在档案信息中补全照料人信息", "确定");
            return;
        }

        var confirm = await _dialogService.DisplayAlertAsync(
            "确认变更供养机构",
            $"确认办理 {ApplicantName} 的变更供养机构（{DirectionText}）？\n提交后旧档案停止，并生成新档案（草稿），需输出审批表、评估报告及协议后完成归档。",
            "确认变更", "取消");
        if (!confirm) return;

        var operatorName = string.IsNullOrEmpty(App.CurrentUserName) ? "System" : App.CurrentUserName;
        CapabilityAssessment? assessment = null;
        if (RequiresAssessment)
        {
            assessment = new CapabilityAssessment
            {
                ApplicationId = ApplicationId,
                AssessmentDate = AssessmentDate.Date,
                AssessorName = string.IsNullOrWhiteSpace(AssessorName) ? operatorName : AssessorName.Trim(),
                Eating = Eating ? 1 : 0,
                Dressing = Dressing ? 1 : 0,
                GettingInOutOfBed = GettingInOutOfBed ? 1 : 0,
                UsingToilet = UsingToilet ? 1 : 0,
                IndoorWalking = IndoorWalking ? 1 : 0,
                Bathing = Bathing ? 1 : 0,
                Remark = Remark?.Trim() ?? string.Empty
            };
        }

        IsBusy = true;
        try
        {
            var result = await _changeService.ExecuteDestituteSupportChangeAsync(new DestituteSupportChangeContext
            {
                ApplicationId = ApplicationId,
                NewSupportType = TargetMode,
                NewInstitutionId = IsTargetCentralized ? targetInstitutionId : null,
                ChangeReason = ChangeReason.Trim(),
                ApprovalDate = ApprovalDate.Date,
                OperatorName = operatorName,
                Assessment = assessment
            }, CancellationToken);

            if (result.IsFailure)
            {
                await _dialogService.DisplayAlertAsync("错误", $"变更供养机构失败: {result.Message}", "确定");
                return;
            }

            await _dialogService.DisplayAlertAsync("成功", "变更供养机构已完成，请输出并归档新材料", "确定");

            // 整档归档模式：清掉文书模式字段，保证「完成归档」入口可用
            PrintNavigationData.OutputCategories = null;
            PrintNavigationData.OperationOverride = null;
            PrintNavigationData.PrefilterDocTypes = null;
            PrintNavigationData.TemplateDocTypeFilter = null;

            var newAppId = result.Value?.NewApplicationId is long na && na > 0 ? na : ApplicationId;
            long? originalId = result.Value?.NewApplicationId is long na2 && na2 > 0 ? ApplicationId : null;
            await NavigateToPageAsync<Pages.ArchiveManagement.ArchiveProductionPage, ApplicationReviewArchiveParameter>(
                new ApplicationReviewArchiveParameter(newAppId, originalId, "变更供养机构", PrintBusinessTypes.FamilyApplication));
        }
        catch (Exception ex)
        {
            _logger.Error($"变更供养机构失败: {ex.Message}");
            await _dialogService.DisplayAlertAsync("错误", $"变更供养机构失败: {ex.Message}", "确定");
        }
        finally
        {
            IsBusy = false;
        }
    }
}
