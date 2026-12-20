using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NewCosmos.Constants;
using NewCosmos.Models.Entities;
using NewCosmos.Models.NavigationData;
using NewCosmos.Services.Core;
using NewCosmos.Services.Domain.ElderlyBenefits;
using NewCosmos.Services.UserManagement;
using NewCosmos.ViewModels.Base;
using System.Collections.ObjectModel;

namespace NewCosmos.ViewModels.ElderlyBenefits;

public partial class ElderlyStopViewModel : ViewModelBase
{
    private readonly IElderlyApplicationService _applicationService = null!;
    private readonly IElderlyCertificationService _certificationService = null!;
    private readonly ILoggerService _logger = null!;
    private readonly IServiceProvider _serviceProvider = null!;
    private readonly IDialogService _dialogService = null!;
    private readonly INewPermissionService _permissionService = null!;

    #region 抽象属性实现
    protected override IServiceProvider ServiceProvider => _serviceProvider;
    protected override ILoggerService Logger => _logger;
    #endregion

    private long _applicationId;

    /// <summary>年度认证任务ID（仅认证停发预览跳转时非空，用于停发成功后回写认证任务）。</summary>
    private long? _certificationTaskId;

    /// <summary>当前办理关联的认证任务ID；普通停发为 null。</summary>
    public long? CertificationTaskId => _certificationTaskId;

    [ObservableProperty]
    private string _applicantName = string.Empty;

    [ObservableProperty]
    private string _applicantIdCard = string.Empty;

    [ObservableProperty]
    private string _applicationNo = string.Empty;

    [ObservableProperty]
    private string _categoryName = string.Empty;

    [ObservableProperty]
    private string _issueStartMonth = string.Empty;

    [ObservableProperty]
    private decimal _issueAmount;

    [ObservableProperty]
    private string _gender = string.Empty;

    [ObservableProperty]
    private string _ageDisplay = string.Empty;

    [ObservableProperty]
    private DateTime _dueStopDate = DateTime.Today;

    /// <summary>停发原因选项（key, 中文显示名）— 取消备案表模板使用的五项</summary>
    public IReadOnlyList<KeyValuePair<string, string>> StopReasonOptions { get; } =
        ElderlyBenefitConstants.StopReasonPickerOptions
            .Select(k => new KeyValuePair<string, string>(k, ElderlyBenefitConstants.GetStopReasonName(k)))
            .ToArray();

    [ObservableProperty]
    private KeyValuePair<string, string>? _selectedStopReason;

    /// <summary>选中"其他"时是否显示原因说明输入框</summary>
    [ObservableProperty]
    private bool _isOtherReasonVisible;

    /// <summary>选中"去世"时是否显示死亡日期输入框</summary>
    [ObservableProperty]
    private bool _isDeathDateVisible;

    /// <summary>死亡日期（选中去世时必填）</summary>
    [ObservableProperty]
    private DateTime _deathDate = DateTime.Today;

    /// <summary>"其他"停发原因说明（选中其他时必填，原样入库）</summary>
    [ObservableProperty]
    private string _otherReasonText = string.Empty;

    partial void OnSelectedStopReasonChanged(KeyValuePair<string, string>? value)
    {
        IsOtherReasonVisible = value?.Key == ElderlyBenefitConstants.StopReasonOther;
        IsDeathDateVisible = value?.Key == ElderlyBenefitConstants.StopReasonDeceased;
        OnPropertyChanged(nameof(CanConfirm));

        if (_suppressRecoverCalc) return;
        // 与 Web 同口径：停发原因在「去世 / 非去世」之间切换时，刷新追缴默认起止月并重算
        var deceased = value?.Key == ElderlyBenefitConstants.StopReasonDeceased;
        var contextChanged = deceased != _wasDeceasedForRecover;
        _wasDeceasedForRecover = deceased;
        if (!contextChanged) return;
        ApplyDeathRecoverMonths();
        if (IsRecover) ScheduleRecoverAmountRecalc(resetManualOverride: true);
    }

    partial void OnDeathDateChanged(DateTime value)
    {
        if (_suppressRecoverCalc) return;
        if (SelectedStopReason?.Key != ElderlyBenefitConstants.StopReasonDeceased) return;
        ApplyDeathRecoverMonths();
        if (IsRecover) ScheduleRecoverAmountRecalc(resetManualOverride: true);
    }

    [ObservableProperty]
    private bool _isRecover;

    partial void OnIsRecoverChanged(bool value)
    {
        OnPropertyChanged(nameof(CanConfirm));
        if (_suppressRecoverCalc) return;
        if (value)
        {
            ApplyDeathRecoverMonths();
            ScheduleRecoverAmountRecalc(resetManualOverride: true);
        }
        else
        {
            CancelRecoverCalculation();
        }
    }

    /// <summary>追缴起算年/月（yyyy-MM 由两项组合）</summary>
    public ObservableCollection<int> RecoverStartYearOptions { get; } = new();
    public ObservableCollection<int> RecoverStartMonthOptions { get; } = new(Enumerable.Range(1, 12));

    /// <summary>追缴止算年/月（yyyy-MM 由两项组合）</summary>
    public ObservableCollection<int> RecoverEndYearOptions { get; } = new();
    public ObservableCollection<int> RecoverEndMonthOptions { get; } = new(Enumerable.Range(1, 12));

    [ObservableProperty]
    private int _recoverStartYear;

    [ObservableProperty]
    private int _recoverStartMonth;

    [ObservableProperty]
    private int _recoverEndYear;

    [ObservableProperty]
    private int _recoverEndMonth;

    partial void OnRecoverStartYearChanged(int value)
    {
        OnPropertyChanged(nameof(CanConfirm));
        ScheduleIfRecoverChanged();
    }

    partial void OnRecoverStartMonthChanged(int value)
    {
        OnPropertyChanged(nameof(CanConfirm));
        ScheduleIfRecoverChanged();
    }

    partial void OnRecoverEndYearChanged(int value)
    {
        OnPropertyChanged(nameof(CanConfirm));
        ScheduleIfRecoverChanged();
    }

    partial void OnRecoverEndMonthChanged(int value)
    {
        OnPropertyChanged(nameof(CanConfirm));
        ScheduleIfRecoverChanged();
    }

    [ObservableProperty]
    private string _recoverAmountText = string.Empty;

    partial void OnRecoverAmountTextChanged(string value)
    {
        // 用户手工键入（非自动回填）时记录手改标记：异步试算返回后不覆盖手改值，直至起止月再次变化重置。
        if (!_applyingAutoAmount && IsRecover)
            _recoverAmountManualOverride = true;
    }

    /// <summary>追缴金额自动试算进行中</summary>
    [ObservableProperty]
    private bool _recoverCalcLoading;

    /// <summary>追缴金额自动试算提示（自动计算说明 / 暂无多发月份 / 反向区间提示）</summary>
    [ObservableProperty]
    private string _recoverCalcHint = string.Empty;

    /// <summary>追缴金额自动试算失败提示（此时请手工填写金额）</summary>
    [ObservableProperty]
    private string _recoverCalcError = string.Empty;

    [ObservableProperty]
    private string _remark = string.Empty;

    // ── 追缴金额自动试算内部状态 ──
    private bool _suppressRecoverCalc;
    private bool _applyingAutoAmount;
    private bool _recoverAmountManualOverride;
    private bool _wasDeceasedForRecover;
    private int _recoverCalcVersion;

    public ElderlyStopViewModel(
        IElderlyApplicationService applicationService,
        IElderlyCertificationService certificationService,
        ILoggerService logger,
        IServiceProvider serviceProvider,
        IDialogService dialogService,
        INewPermissionService permissionService)
    {
        _applicationService = applicationService;
        _certificationService = certificationService;
        _logger = logger;
        _serviceProvider = serviceProvider;
        _dialogService = dialogService;
        _permissionService = permissionService;

        var now = DateTime.Today;
        var startYear = ElderlyBenefitConstants.PolicyStartDate.Year;
        for (var y = startYear; y <= now.Year + 1; y++)
        {
            RecoverStartYearOptions.Add(y);
            RecoverEndYearOptions.Add(y);
        }
        RecoverStartYear = now.Year;
        RecoverStartMonth = now.Month;
        RecoverEndYear = now.Year;
        RecoverEndMonth = now.Month;
    }

    public void LoadApplication(ElderlyApplication app)
    {
        _suppressRecoverCalc = true;
        try
        {
            _applicationId = app.Id;
            _certificationTaskId = null;
            ApplicantName = app.Name;
            ApplicantIdCard = app.IdCard;
            ApplicationNo = app.ApplicationNo;
            CategoryName = ElderlyBenefitConstants.GetCategoryName(app.Category);
            IssueStartMonth = app.IssueStartMonth ?? string.Empty;
            IssueAmount = app.IssueAmount;
            Gender = app.Gender ?? string.Empty;
            AgeDisplay = app.BirthDate.HasValue
                ? $"{(DateTime.Today.Year - app.BirthDate.Value.Year)} 周岁"
                : string.Empty;
            DueStopDate = DateTime.Today;
            SelectedStopReason = null;
            OtherReasonText = string.Empty;
            IsDeathDateVisible = false;
            DeathDate = DateTime.Today;
            IsRecover = false;
            RecoverAmountText = string.Empty;
            Remark = string.Empty;

            var now = DateTime.Today;
            SetRecoverMonths(now.Year, now.Month, now.Year, now.Month);
            _recoverAmountManualOverride = false;
            _applyingAutoAmount = false;
            _wasDeceasedForRecover = false;
            CancelRecoverCalculation();
        }
        finally
        {
            _suppressRecoverCalc = false;
        }
    }

    public bool CanConfirm =>
        SelectedStopReason != null && (!IsRecover || RecoverEndYear >= RecoverStartYear);

    /// <summary>
    /// 跨流程联动预填（死亡情况说明「高龄停发」卡片跳转）：
    /// 预选停发原因=去世、死亡日期与建议应停日期回填申报值；追缴默认起止月按「死亡次月 ~ 当前月」预置，
    /// 勾选需要追缴后自动试算金额。仍走本页自身校验与确认。
    /// </summary>
    public void ApplyDeathPrefill(DateTime? deathDate, string? deathReason)
    {
        _suppressRecoverCalc = true;
        try
        {
            // 普通死亡联动不是认证停发来源，清掉可能残留的认证任务ID，避免误回写。
            _certificationTaskId = null;

            var deceased = StopReasonOptions.FirstOrDefault(o => o.Key == ElderlyBenefitConstants.StopReasonDeceased);
            if (!string.IsNullOrEmpty(deceased.Key))
            {
                SelectedStopReason = deceased;
                _wasDeceasedForRecover = true;
            }

            if (deathDate is { } date && date != default)
            {
                DeathDate = date;
                DueStopDate = date;
            }

            ApplyDeathRecoverMonths();
        }
        finally
        {
            _suppressRecoverCalc = false;
        }
    }

    /// <summary>
    /// 年度认证停发预览预填（逐人办理）：
    /// 记录认证任务ID、预选建议停发原因、回填应停日期/死亡日期与备注。
    /// 仍走本页自身校验、确认与权限门控，停发成功后再回写认证任务。
    /// </summary>
    public void ApplyCertificationPrefill(
        long certificationTaskId,
        string? stopReason,
        DateTime? dueStopDate,
        DateTime? deathDate,
        string? note = null)
    {
        _suppressRecoverCalc = true;
        try
        {
            _certificationTaskId = certificationTaskId;

            if (!string.IsNullOrWhiteSpace(stopReason))
            {
                var option = StopReasonOptions.FirstOrDefault(o =>
                    string.Equals(o.Key, stopReason, StringComparison.Ordinal));
                if (!string.IsNullOrEmpty(option.Key))
                {
                    SelectedStopReason = option;
                    _wasDeceasedForRecover = option.Key == ElderlyBenefitConstants.StopReasonDeceased;
                }
            }

            if (dueStopDate is { } due && due != default)
                DueStopDate = due.Date;

            if (deathDate is { } death && death != default)
            {
                DeathDate = death.Date;
                if (dueStopDate is null)
                    DueStopDate = death.Date;
            }

            if (!string.IsNullOrWhiteSpace(note))
                Remark = note.Trim();

            ApplyDeathRecoverMonths();
        }
        finally
        {
            _suppressRecoverCalc = false;
        }
    }

    /// <summary>
    /// 去世人员追缴默认月份：起算月 = 死亡次月，止算月 = 办理当月（与 Web 端 applyDeathRecoverMonths 同口径）。
    /// 仅在停发原因为「去世」时生效。
    /// </summary>
    private void ApplyDeathRecoverMonths()
    {
        if (SelectedStopReason?.Key != ElderlyBenefitConstants.StopReasonDeceased) return;

        var minStart = ElderlyRecoverPeriod.GetStartMonthAfterDeath(DeathDate);
        if (!TryParseYearMonth(minStart, out var startYear, out var startMonth)) return;

        EnsureYearOption(RecoverStartYearOptions, startYear);
        EnsureYearOption(RecoverEndYearOptions, startYear);

        var now = DateTime.Today;
        SetRecoverMonths(startYear, startMonth, now.Year, now.Month);
    }

    private static void EnsureYearOption(ObservableCollection<int> options, int year)
    {
        if (year >= 1 && !options.Contains(year))
        {
            var insertAt = 0;
            while (insertAt < options.Count && options[insertAt] < year) insertAt++;
            options.Insert(insertAt, year);
        }
    }

    /// <summary>在抑制自动试算的前提下一次性设置起止年月（避免逐项赋值触发多次重复试算）。</summary>
    private void SetRecoverMonths(int startYear, int startMonth, int endYear, int endMonth)
    {
        var previous = _suppressRecoverCalc;
        _suppressRecoverCalc = true;
        try
        {
            EnsureYearOption(RecoverStartYearOptions, startYear);
            EnsureYearOption(RecoverEndYearOptions, endYear);

            if (RecoverStartYear != startYear) RecoverStartYear = startYear;
            if (RecoverStartMonth != startMonth) RecoverStartMonth = startMonth;
            if (RecoverEndYear != endYear) RecoverEndYear = endYear;
            if (RecoverEndMonth != endMonth) RecoverEndMonth = endMonth;
        }
        finally
        {
            _suppressRecoverCalc = previous;
        }
    }

    private void ScheduleIfRecoverChanged()
    {
        if (_suppressRecoverCalc || !IsRecover) return;
        ScheduleRecoverAmountRecalc(resetManualOverride: true);
    }

    private void ScheduleRecoverAmountRecalc(bool resetManualOverride)
    {
        if (_suppressRecoverCalc) return;
        _ = RecalculateRecoverAmountAsync(resetManualOverride);
    }

    private void CancelRecoverCalculation()
    {
        _recoverCalcVersion++;
        RecoverCalcLoading = false;
        RecoverCalcHint = string.Empty;
        RecoverCalcError = string.Empty;
    }

    /// <summary>
    /// 高龄多发追缴金额自动试算（与 Web 端 useElderlyRecoverAmount 同口径）：
    /// 按起止月逐月取年龄档月标准分段累计；去世人员死亡当月不计算；
    /// 起止月变化时重置手改标记并重算，异步返回时若用户已手改金额则不覆盖手改值。
    /// </summary>
    private async Task RecalculateRecoverAmountAsync(bool resetManualOverride)
    {
        var version = ++_recoverCalcVersion;
        if (resetManualOverride) _recoverAmountManualOverride = false;
        RecoverCalcError = string.Empty;

        if (!IsRecover)
        {
            RecoverCalcHint = string.Empty;
            RecoverCalcLoading = false;
            return;
        }

        if (string.IsNullOrWhiteSpace(ApplicantIdCard)
            || RecoverStartYear < 1 || RecoverStartMonth < 1
            || RecoverEndYear < 1 || RecoverEndMonth < 1)
        {
            RecoverCalcHint = string.Empty;
            RecoverCalcLoading = false;
            return;
        }

        var startMonthText = $"{RecoverStartYear}-{RecoverStartMonth:D2}";
        var endMonthText = $"{RecoverEndYear}-{RecoverEndMonth:D2}";
        var isDeceased = SelectedStopReason?.Key == ElderlyBenefitConstants.StopReasonDeceased;
        DateTime? deathDate = isDeceased ? DeathDate.Date : null;

        if (deathDate is { } death)
        {
            var deathMonth = $"{death.Year}-{death.Month:D2}";
            if (string.CompareOrdinal(endMonthText, deathMonth) <= 0)
            {
                RecoverCalcHint = ElderlyRecoverPeriod.NoOverdueMonthsMessage;
                RecoverCalcLoading = false;
                ApplyAutoAmount(0m);
                return;
            }
        }

        if (string.CompareOrdinal(startMonthText, endMonthText) > 0)
        {
            RecoverCalcHint = "追缴止算月不能早于起算月";
            RecoverCalcLoading = false;
            return;
        }

        RecoverCalcLoading = true;
        try
        {
            var result = await _applicationService.PreviewRecoverAmountAsync(
                ApplicantIdCard, startMonthText, endMonthText, deathDate, null, CancellationToken);
            if (version != _recoverCalcVersion) return;

            if (result.IsFailure || result.Value is null)
            {
                RecoverCalcHint = string.Empty;
                RecoverCalcError = result.Message ?? "自动计算失败，请手工填写追缴金额";
                return;
            }

            var preview = result.Value;
            if (!string.IsNullOrWhiteSpace(preview.StartMonth)
                && preview.StartMonth != startMonthText
                && TryParseYearMonth(preview.StartMonth, out var normalizedStartYear, out var normalizedStartMonth))
            {
                // 服务端按死亡次月修正了起算月：回填到年月选择器（抑制重复试算）
                SetRecoverMonths(normalizedStartYear, normalizedStartMonth, RecoverEndYear, RecoverEndMonth);
            }

            if (string.IsNullOrWhiteSpace(preview.StartMonth)
                || string.IsNullOrWhiteSpace(preview.EndMonth)
                || preview.TotalMonths <= 0)
            {
                RecoverCalcHint = ElderlyRecoverPeriod.NoOverdueMonthsMessage;
                ApplyAutoAmount(0m);
                return;
            }

            ApplyAutoAmount(preview.TotalAmount);
            RecoverCalcHint = $"自动计算：{preview.StartMonth} 至 {preview.EndMonth}，共 {preview.TotalMonths} 个月（按年龄档分段），可手工修改";
        }
        catch (Exception ex)
        {
            if (version != _recoverCalcVersion) return;
            _logger.LogError(ex, "高龄多发追缴金额自动试算失败");
            RecoverCalcHint = string.Empty;
            RecoverCalcError = "自动计算失败，请手工填写追缴金额";
        }
        finally
        {
            if (version == _recoverCalcVersion) RecoverCalcLoading = false;
        }
    }

    private void ApplyAutoAmount(decimal amount)
    {
        if (_recoverAmountManualOverride) return;
        _applyingAutoAmount = true;
        try
        {
            RecoverAmountText = Math.Round(amount, 2).ToString("0.00");
        }
        finally
        {
            _applyingAutoAmount = false;
        }
    }

    private static bool TryParseYearMonth(string? value, out int year, out int month)
    {
        year = 0;
        month = 0;
        if (!DateTime.TryParseExact((value ?? string.Empty).Trim(), "yyyy-MM",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var parsed))
        {
            return false;
        }

        year = parsed.Year;
        month = parsed.Month;
        return true;
    }

    /// <summary>办理权限校验（异常按无权限处理，保守拒绝）</summary>
    private async Task<bool> HasEditPermissionAsync()
    {
        try
        {
            var userId = App.CurrentUserId ?? 0;
            if (userId <= 0) return false;
            var permissions = await _permissionService.CheckPermissionsAsync(userId, new[] { PermissionCodes.ELDERLY_EDIT });
            return permissions != null && permissions.TryGetValue(PermissionCodes.ELDERLY_EDIT, out var granted) && granted;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "停发办理权限校验失败");
            return false;
        }
    }

    [RelayCommand]
    private async Task ConfirmStopAsync()
    {
        // 办理权限门控（2026-10-31 方案2 堵洞）：此前本页零权限校验，村级可经
        // 待办列表/死亡联动跳入直接停发——停发是镇级手续，保存前强制 ELDERLY_EDIT。
        if (!await HasEditPermissionAsync())
        {
            await _dialogService.DisplayAlertAsync("提示", "无权限办理停发，请联系管理员分配「编辑普惠高龄」权限。", "确定");
            return;
        }

        if (SelectedStopReason == null)
        {
            await _dialogService.DisplayAlertAsync("提示", "请选择停发原因", "确定");
            return;
        }

        // 落库值：非"其他"存 key，显示/打印映射中文；"其他"存说明文字
        string stopReasonValue;
        if (SelectedStopReason.Value.Key == ElderlyBenefitConstants.StopReasonOther)
        {
            if (string.IsNullOrWhiteSpace(OtherReasonText))
            {
                await _dialogService.DisplayAlertAsync("提示", "请填写“其他”停发原因说明", "确定");
                return;
            }
            stopReasonValue = OtherReasonText.Trim();
        }
        else
        {
            stopReasonValue = SelectedStopReason.Value.Key;
        }

        var recoverStartMonth = string.Empty;
        var recoverEndMonth = string.Empty;
        if (IsRecover)
        {
            if (RecoverStartYear < 1 || RecoverStartMonth < 1 || RecoverEndYear < 1 || RecoverEndMonth < 1)
            {
                await _dialogService.DisplayAlertAsync("提示", "请选择追缴起止月份", "确定");
                return;
            }

            recoverStartMonth = $"{RecoverStartYear}-{RecoverStartMonth:D2}";
            recoverEndMonth = $"{RecoverEndYear}-{RecoverEndMonth:D2}";

            // 高龄多发：去世人员死亡当月不计算，追缴起算月不得早于死亡次月（先于通用起止顺序校验，与 Web 同口径）
            var isDeceased = SelectedStopReason.Value.Key == ElderlyBenefitConstants.StopReasonDeceased;
            var deathRuleError = ElderlyRecoverPeriod.ValidateRange(
                isDeceased ? ElderlyBenefitConstants.StopReasonDeceased : null,
                isDeceased ? DeathDate.Date : null,
                recoverStartMonth,
                recoverEndMonth);
            if (deathRuleError is not null)
            {
                await _dialogService.DisplayAlertAsync("提示", deathRuleError, "确定");
                return;
            }

            if (RecoverEndYear < RecoverStartYear ||
                (RecoverEndYear == RecoverStartYear && RecoverEndMonth < RecoverStartMonth))
            {
                await _dialogService.DisplayAlertAsync("提示", "追缴止算月不能早于起算月", "确定");
                return;
            }
        }

        decimal recoverAmount = 0;
        if (IsRecover && !string.IsNullOrWhiteSpace(RecoverAmountText))
        {
            if (!decimal.TryParse(RecoverAmountText, out recoverAmount))
            {
                await _dialogService.DisplayAlertAsync("提示", "追缴金额格式不正确", "确定");
                return;
            }
            if (recoverAmount < 0)
            {
                await _dialogService.DisplayAlertAsync("提示", "追缴金额不能为负数", "确定");
                return;
            }
        }

        var confirm = await _dialogService.DisplayAlertAsync("确认停发",
            $"确定要停发 [{ApplicationNo}] {ApplicantName} 的高龄补贴吗？", "停发", "取消");
        if (!confirm) return;

        await ExecuteAsync(async () =>
        {
            var deathDate = IsDeathDateVisible ? (DateTime?)DeathDate : null;

            var result = await _applicationService.StopAsync(
                _applicationId,
                stopReasonValue,
                App.CurrentUserName,
                DueStopDate,
                deathDate,
                IsRecover,
                recoverStartMonth,
                recoverEndMonth,
                recoverAmount,
                Remark?.Trim() ?? string.Empty,
                CancellationToken);

            if (result.IsSuccess)
            {
                _logger.LogBusiness("普惠高龄登记停发成功", ("ApplicationId", _applicationId));

                // 认证停发预览来源：停发成功后回写认证任务；回写失败只记 Warn，不阻断停发主流程。
                if (_certificationTaskId is { } certTaskId)
                {
                    try
                    {
                        var markResult = await _certificationService.MarkStoppedAsync(
                            certTaskId,
                            _applicationId,
                            stopReasonValue,
                            DueStopDate,
                            DateTime.Today,
                            App.CurrentUserName,
                            CancellationToken);

                        if (markResult.IsFailure)
                            _logger.Warn(
                                $"高龄认证停发回写失败（TaskId={certTaskId}）：{markResult.ErrorCode} {markResult.Message}");
                    }
                    catch (Exception ex)
                    {
                        _logger.Warn($"高龄认证停发回写异常（TaskId={certTaskId}）：{ex.Message}");
                    }
                }

                // 联动失败时主操作成功但带警告（SuccessWithWarning），需让用户看到可重试提示
                await _dialogService.ShowSnackBarAsync(
                    string.IsNullOrEmpty(result.Message) ? "停发成功" : result.Message);

                // 先关闭停发登记页，再推入档案输出页：
                // 导航栈由 …→停发办理列表→停发登记→档案输出 变为 …→停发办理列表→档案输出，
                // 打印完成后 GoBack 直接回到「停发办理」列表页。
                await CloseAsync();
                await NavigateToArchiveOutputAsync();
            }
            return result;
        }, "停发登记...");
    }

    /// <summary>
    /// 停发成功 → 跳转档案输出页（仿新增流程，分类 Stop 命中"普惠高龄/停止"模板）
    /// 数据补全模式下 SkipArchiveOutput=true 时直接返回，跳过档案输出。
    /// </summary>
    private async Task NavigateToArchiveOutputAsync()
    {
        var savedResult = await _applicationService.GetByIdAsync(_applicationId, CancellationToken);
        if (savedResult.HasValue)
        {
            var fields = ElderlyPrintDataBuilder.BuildSingleFields(savedResult.Value);
            // 整档入口：先清文书模式上下文，防上一次「仅出文书」的静态残留被继承
            PrintNavigationData.ClearDocumentMode();
            PrintNavigationData.BusinessType = PrintBusinessTypes.ElderlyBenefits;
            PrintNavigationData.BusinessId = _applicationId;
            PrintNavigationData.Classification = "Stop";
            PrintNavigationData.FieldData = fields;
            PrintNavigationData.TableData = new();
            PrintNavigationData.SupporterTableData = null;

            await NavigateToPageAsync<Pages.ArchiveManagement.ArchiveOutputPage>();
        }
        else
        {
            await CloseAsync();
        }
    }

    [RelayCommand]
    private async Task CancelAsync()
    {
        await CloseAsync();
    }

    private async Task CloseAsync()
    {
        if (Helpers.WindowNavigator.CurrentPage?.Navigation != null)
        {
            await Helpers.WindowNavigator.CurrentPage.Navigation.PopAsync();
            RestoreWindowTitleFromNavigation();
        }
    }
}
