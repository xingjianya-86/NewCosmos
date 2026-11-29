using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NewCosmos.Constants;
using NewCosmos.Models.Entities;
using NewCosmos.Models.Results;
using NewCosmos.Services.Domain.ElderlyBenefits;

namespace NewCosmos.ViewModels.ElderlyBenefits;

/// <summary>
/// 高龄档案表单 · 信息变更模式（年度认证名单「信息变更」入口）。
/// <para>
/// 合同 <c>docs/20261126_高龄年度认证.md</c> §1/§4：只放行 11 个白名单字段可改，
/// 姓名/身份证/户籍/享受类别不可走信息变更；保存**不写申请主表**，
/// 改为按加载原值 diff 生成 Pending 变更单，审批通过后才写回档案。
/// </para>
/// </summary>
public partial class ElderlyApplicationFormViewModel
{
    /// <summary>认证任务 ID（0 = 非信息变更模式，即普通档案编辑/补全）。</summary>
    public long InfoChangeTaskId { get; private set; }

    /// <summary>是否信息变更模式。</summary>
    public bool IsInfoChangeMode => InfoChangeTaskId > 0;

    /// <summary>加载时的白名单字段原值（提交时据此 diff；键=合同 field_key）。</summary>
    private Dictionary<string, string> _infoOriginal = new(StringComparer.Ordinal);

    /// <summary>家庭住址五级 + 门牌的加载原值：只比输入而非拼接文本，避免存量拼法差异误报变更。</summary>
    private string _origFamilyCity = string.Empty;
    private string _origFamilyCounty = string.Empty;
    private string _origFamilyTown = string.Empty;
    private string _origFamilyVillage = string.Empty;
    private string _origDetailAddress = string.Empty;

    private ElderlyCertTask? _infoChangeTask;

    /// <summary>变更原因（信息变更模式必填）。</summary>
    [ObservableProperty]
    private string _infoChangeReason = string.Empty;

    /// <summary>银行卡类字段生效月（YYYY-MM，默认下月，合同 §4.3）。</summary>
    [ObservableProperty]
    private string _infoChangeEffectiveMonth = string.Empty;

    /// <summary>阻断提示：已停发/已去世/停发申请已通过/档案非已确认（合同 §4.5）。</summary>
    [ObservableProperty]
    private string _infoChangeBlockedReason = string.Empty;

    /// <summary>该任务已有的待审批变更单数量提示。</summary>
    [ObservableProperty]
    private string _infoChangePendingText = string.Empty;

    /// <summary>信息变更说明卡 + 提交按钮的可见性。</summary>
    public bool IsInfoChangeInputVisible => IsInfoChangeMode;

    public bool IsInfoChangeSubmitVisible => IsSavable && IsInfoChangeMode;

    /// <summary>Tab 栏：普通模式 3 节、信息变更模式 2 节（判定认证不走信息变更，合同 §1）。</summary>
    public bool IsNormalTabBarVisible => !IsInfoChangeMode;

    public bool IsInfoChangeTabBarVisible => IsInfoChangeMode;

    /// <summary>信息变更模式下锁死的字段块。</summary>
    public bool IsNameIdCardEditable => !IsInfoChangeMode;

    public bool IsHukouAddressEditable => !IsInfoChangeMode;

    public bool IsAgentReceiveReasonEditable => !IsInfoChangeMode;

    /// <summary>设置信息变更任务（导航参数入口，须在 LoadAsync 之前调用）。</summary>
    public void SetInfoChangeTask(long taskId)
    {
        InfoChangeTaskId = taskId > 0 ? taskId : 0;
        if (IsInfoChangeMode && string.IsNullOrEmpty(InfoChangeEffectiveMonth))
        {
            InfoChangeEffectiveMonth = DateTime.Today.AddMonths(1).ToString("yyyy-MM");
        }
        if (!IsInfoChangeMode)
        {
            InfoChangeReason = string.Empty;
            InfoChangeBlockedReason = string.Empty;
            InfoChangePendingText = string.Empty;
        }

        SelectedSection = 0;
        NotifyInfoChangeProperties();
    }

    /// <summary>信息变更模式切换后统一刷新 XAML 依赖属性。</summary>
    private void NotifyInfoChangeProperties()
    {
        OnPropertyChanged(nameof(IsInfoChangeMode));
        OnPropertyChanged(nameof(IsInfoChangeInputVisible));
        OnPropertyChanged(nameof(IsInfoChangeSubmitVisible));
        OnPropertyChanged(nameof(IsNormalTabBarVisible));
        OnPropertyChanged(nameof(IsInfoChangeTabBarVisible));
        OnPropertyChanged(nameof(IsNameIdCardEditable));
        OnPropertyChanged(nameof(IsHukouAddressEditable));
        OnPropertyChanged(nameof(IsAgentReceiveReasonEditable));

        // 户籍级锁定属性在信息变更模式下额外锁死（见 Fields.cs IsHukouXxxLocked）
        OnPropertyChanged(nameof(IsHukouProvinceLocked));
        OnPropertyChanged(nameof(IsHukouCityLocked));
        OnPropertyChanged(nameof(IsHukouCountyLocked));
        OnPropertyChanged(nameof(IsHukouTownLocked));
        OnPropertyChanged(nameof(IsHukouVillageLocked));

        // 分节边界随模式变化（信息变更只有 0/1 两节）
        OnPropertyChanged(nameof(CanGoNext));
        NextSectionCommand.NotifyCanExecuteChanged();

        NotifyModeDependentProperties();
    }

    /// <summary>
    /// 加载信息变更上下文：认证任务（停发/去世阻断）、已有待审批变更单，
    /// 并记录白名单字段加载原值作为 diff 基线。须在 <see cref="LoadAsync"/> 之后调用。
    /// </summary>
    public async Task LoadInfoChangeContextAsync()
    {
        if (!IsInfoChangeMode) return;

        await ExecuteAsync(async () =>
        {
            var ct = CancellationToken;

            var taskResult = await _certificationService.GetTaskAsync(InfoChangeTaskId, ct);
            if (taskResult.IsFailure)
                return Result.Failure(taskResult.ErrorCode!, taskResult.Message!);
            _infoChangeTask = taskResult.Value;
            if (_infoChangeTask is null)
                return Result.Failure(ErrorCodes.NOT_FOUND, "认证任务不存在或已删除");

            CaptureInfoOriginal();

            InfoChangeBlockedReason = ResolveBlockedReason();
            InfoChangePendingText = await LoadPendingHintAsync(ct);

            return Result.Success();
        }, "加载信息变更上下文...");
    }

    /// <summary>合同 §4.5：已停发/已去世/停发申请已通过/档案非已确认 → 不允许再建信息变更。</summary>
    private string ResolveBlockedReason()
    {
        var task = _infoChangeTask;
        if (task is null) return string.Empty;

        if (string.Equals(task.CertStatus, ElderlyCertificationConstants.CertStatusStopped, StringComparison.Ordinal)
            || string.Equals(task.CertStatus, ElderlyCertificationConstants.CertStatusDeceased, StringComparison.Ordinal))
        {
            return "该任务已停发或已去世，不能新建信息变更；请先处理停发业务。";
        }
        if (string.Equals(task.StopDecision, ElderlyCertificationConstants.StopDecisionApproved, StringComparison.Ordinal))
        {
            return "该任务停发申请已通过，不能新建信息变更。";
        }
        if (!string.Equals(_loadedStatus, ElderlyBenefitConstants.StatusConfirmed, StringComparison.Ordinal))
        {
            return $"关联档案不是“已确认/在享”状态（当前：{ElderlyBenefitConstants.GetStatusName(_loadedStatus)}），不能提交信息变更。";
        }
        return string.Empty;
    }

    /// <summary>读取该任务已有的待审批变更单（失败不阻断，只记日志）。</summary>
    private async Task<string> LoadPendingHintAsync(CancellationToken ct)
    {
        var result = await _infoChangeService.GetByTaskAsync(InfoChangeTaskId, ct);
        if (result.IsFailure)
        {
            _logger.Warn($"信息变更待审批查询失败: {result.ErrorCode} {result.Message}");
            return string.Empty;
        }

        var pending = (result.Value ?? new List<ElderlyInfoChangeRecord>())
            .Count(r => r.IsPending);
        return pending > 0
            ? $"该人员已有 {pending} 张待审批变更单；同字段再次提交会把旧单置为已作废。"
            : string.Empty;
    }

    /// <summary>记录白名单字段加载原值（只读基线，不参与渲染）。</summary>
    private void CaptureInfoOriginal()
    {
        _infoOriginal = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ElderlyInfoChangeConstants.FieldPhone] = Phone ?? string.Empty,
            [ElderlyInfoChangeConstants.FieldFamilyAddress] = FamilyAddress ?? string.Empty,
            [ElderlyInfoChangeConstants.FieldDetailAddress] = DetailAddress ?? string.Empty,
            [ElderlyInfoChangeConstants.FieldBankName] = BankName ?? string.Empty,
            [ElderlyInfoChangeConstants.FieldBankAccount] = BankAccount ?? string.Empty,
            [ElderlyInfoChangeConstants.FieldAgentName] = AgentName ?? string.Empty,
            [ElderlyInfoChangeConstants.FieldAgentRelation] = AgentRelation ?? string.Empty,
            [ElderlyInfoChangeConstants.FieldAgentReceiveName] = AgentReceiveName ?? string.Empty,
            [ElderlyInfoChangeConstants.FieldAgentReceiveRelation] = AgentReceiveRelation ?? string.Empty,
            [ElderlyInfoChangeConstants.FieldAgentReceiveBankName] = AgentReceiveBankName ?? string.Empty,
            [ElderlyInfoChangeConstants.FieldAgentReceiveBankAccount] = AgentReceiveBankAccount ?? string.Empty,
        };

        _origFamilyCity = SelectedFamilyCity ?? string.Empty;
        _origFamilyCounty = SelectedFamilyCounty ?? string.Empty;
        _origFamilyTown = SelectedFamilyTown ?? string.Empty;
        _origFamilyVillage = SelectedFamilyVillage ?? string.Empty;
        _origDetailAddress = DetailAddress ?? string.Empty;
    }

    /// <summary>按档案保存同口径拼 family_address（市+县+镇+村+门牌，见 Evaluation.cs BuildApplication）。</summary>
    private string ComposeFamilyAddress() =>
        $"{SelectedFamilyCity}{SelectedFamilyCounty}{SelectedFamilyTown}{SelectedFamilyVillage}{DetailAddress}".Trim();

    /// <summary>
    /// 信息变更提交：与加载原值 diff → 生成 Pending 变更单（合同 §5 POST /tasks/{taskId}/info-changes）。
    /// 不写申请主表，审批通过后由审批页写回。
    /// </summary>
    [RelayCommand]
    private async Task SubmitInfoChangeAsync()
    {
        if (!IsInfoChangeMode) return;

        if (!string.IsNullOrEmpty(InfoChangeBlockedReason))
        {
            await _dialogService.DisplayAlertAsync("提示", InfoChangeBlockedReason, "确定");
            return;
        }
        if (_infoChangeTask is null)
        {
            await _dialogService.DisplayAlertAsync("提示", "认证任务未加载，请返回名单重试", "确定");
            return;
        }
        if (string.IsNullOrWhiteSpace(InfoChangeReason))
        {
            await _dialogService.DisplayAlertAsync("提示", "请填写变更原因", "确定");
            return;
        }

        var details = BuildInfoChangeDetails();
        if (details.Count == 0)
        {
            await _dialogService.DisplayAlertAsync("提示", "没有检测到修改内容。请修改白名单字段后再提交。", "确定");
            return;
        }

        var hasHighRisk = details.Any(d => ElderlyInfoChangeConstants.IsHighRisk(d.FieldKey));
        var confirmMessage = hasHighRisk
            ? $"本次包含社保卡/代办人高风险字段（{details.Count} 项），提交后需审批复核。\n是否提交？"
            : $"将提交 {details.Count} 项信息变更，是否继续？";
        if (!await _dialogService.DisplayAlertAsync("提交信息变更", confirmMessage, "提交", "取消"))
            return;

        var effectiveMonth = details.Any(d =>
                d.FieldKey is ElderlyInfoChangeConstants.FieldBankName
                    or ElderlyInfoChangeConstants.FieldBankAccount
                    or ElderlyInfoChangeConstants.FieldAgentReceiveBankName
                    or ElderlyInfoChangeConstants.FieldAgentReceiveBankAccount)
            ? InfoChangeEffectiveMonth?.Trim()
            : null;

        await ExecuteAsync(async () =>
        {
            var result = await _infoChangeService.CreateAsync(
                InfoChangeTaskId,
                InfoChangeReason.Trim(),
                ElderlyInfoChangeConstants.SourceManual,
                null,
                null,
                string.IsNullOrWhiteSpace(effectiveMonth) ? null : effectiveMonth,
                details,
                App.CurrentUserName,
                CancellationToken);

            if (result.IsFailure)
            {
                await _dialogService.DisplayAlertAsync("提交失败",
                    UserFriendlyMessages.Get(result.ErrorCode!, result.Message), "确定");
                return Result.Failure(result.ErrorCode!, result.Message!);
            }

            _logger.LogBusiness("高龄信息变更-档案表单提交",
                ("TaskId", InfoChangeTaskId),
                ("ChangeId", result.Value),
                ("Fields", details.Count));

            await _dialogService.ShowSnackBarAsync("信息变更已提交，等待审批通过后写入档案");
            await CloseAsync();
            return Result.Success();
        }, "提交信息变更...");
    }

    /// <summary>按加载原值 diff 出本次要提交的字段明细（新值为空或与原值相同则跳过，合同 §4）。</summary>
    private List<ElderlyInfoChangeDetailInput> BuildInfoChangeDetails()
    {
        var details = new List<ElderlyInfoChangeDetailInput>();

        void AddIfChanged(string fieldKey, string? current)
        {
            var newValue = current?.Trim() ?? string.Empty;
            if (newValue.Length == 0) return;

            var oldValue = _infoOriginal.TryGetValue(fieldKey, out var origin)
                ? origin.Trim()
                : string.Empty;
            if (string.Equals(newValue, oldValue, StringComparison.Ordinal)) return;

            details.Add(new ElderlyInfoChangeDetailInput
            {
                FieldKey = fieldKey,
                OldValue = oldValue,
                NewValue = newValue,
            });
        }

        AddIfChanged(ElderlyInfoChangeConstants.FieldPhone, Phone);
        AddIfChanged(ElderlyInfoChangeConstants.FieldBankName, BankName);
        AddIfChanged(ElderlyInfoChangeConstants.FieldBankAccount, BankAccount);
        AddIfChanged(ElderlyInfoChangeConstants.FieldAgentName, AgentName);
        AddIfChanged(ElderlyInfoChangeConstants.FieldAgentRelation, AgentRelation);
        AddIfChanged(ElderlyInfoChangeConstants.FieldAgentReceiveName, AgentReceiveName);
        AddIfChanged(ElderlyInfoChangeConstants.FieldAgentReceiveRelation, AgentReceiveRelation);
        AddIfChanged(ElderlyInfoChangeConstants.FieldAgentReceiveBankName, AgentReceiveBankName);
        AddIfChanged(ElderlyInfoChangeConstants.FieldAgentReceiveBankAccount, AgentReceiveBankAccount);

        // 地址：按输入（五级 picker + 门牌）是否变化判定，而非拼接文本 ——
        // 存量 family_address 拼法可能与当前区划名不完全一致，比文本会误报变更。
        var addressTouched =
            !string.Equals(SelectedFamilyCity ?? string.Empty, _origFamilyCity, StringComparison.Ordinal)
            || !string.Equals(SelectedFamilyCounty ?? string.Empty, _origFamilyCounty, StringComparison.Ordinal)
            || !string.Equals(SelectedFamilyTown ?? string.Empty, _origFamilyTown, StringComparison.Ordinal)
            || !string.Equals(SelectedFamilyVillage ?? string.Empty, _origFamilyVillage, StringComparison.Ordinal)
            || !string.Equals(DetailAddress ?? string.Empty, _origDetailAddress, StringComparison.Ordinal);

        if (addressTouched)
        {
            var composed = ComposeFamilyAddress();
            if (composed.Length > 0)
            {
                AddIfChanged(ElderlyInfoChangeConstants.FieldFamilyAddress, composed);
            }

            // 门牌单独成列（detail_address），且 family_address 已含门牌，两列都写才不脱节。
            AddIfChanged(ElderlyInfoChangeConstants.FieldDetailAddress, DetailAddress);
        }

        return details;
    }
}
