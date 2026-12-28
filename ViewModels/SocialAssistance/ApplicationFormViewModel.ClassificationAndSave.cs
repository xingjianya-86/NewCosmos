using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NewCosmos.Constants;
using NewCosmos.Helpers;
using NewCosmos.Models;
using NewCosmos.Models.Entities;
using NewCosmos.Models.Enums;
using NewCosmos.Models.Exceptions;
using NewCosmos.Models.NavigationData;
using NewCosmos.Models.Requests;
using NewCosmos.Models.Results;
using NewCosmos.Services.Core;
using NewCosmos.Services.Database;
using NewCosmos.Services.Domain.AssetVerification;
using NewCosmos.Services.Domain.ChangeManagement;
using NewCosmos.Services.Domain.SocialAssistance;

using NewCosmos.Services.Domain.UserManagement;
using NewCosmos.Services.System;
using NewCosmos.ViewModels.Base;
using NewCosmos.ViewModels.ChangeManagement;
using System.Collections.ObjectModel;
using System.ComponentModel;

using Application = NewCosmos.Models.Entities.Application;

namespace NewCosmos.ViewModels.SocialAssistance;

public partial class ApplicationFormViewModel
{
    #region 收入计算

    /// <summary>
    /// 从土地登记信息更新土地面积汇总字段
    /// </summary>
    private void UpdateLandAreasFromRegistrations()
    {
        // 有归户表时，不从土地登记更新（归户表优先）
        if (LandConfirmationGroups.Count > 0)
            return;

        decimal selfFarmed = 0, subleased = 0, contracted = 0;

        foreach (var reg in LandRegistrations)
        {
            // 归一后再 switch：历史写法有 4 种（含 Rust 侧标准显示「自行耕种」），
            // 原样比对会静默落到分支外、该行面积不计入任何一桶。
            switch (DictionaryConstants.LandUsage.Normalize(reg.LandUsage))
            {
                case DictionaryConstants.LandUsage.SELF_FARM:
                    selfFarmed += (decimal)reg.Area;
                    break;
                case DictionaryConstants.LandUsage.SUBLEASE:
                    subleased += (decimal)reg.Area;
                    break;
                case DictionaryConstants.LandUsage.CONTRACT:
                    contracted += (decimal)reg.Area;
                    break;
            }
        }

        SelfFarmedLandArea = selfFarmed;
        SubleasedLandArea = subleased;
        ContractedLandArea = contracted;
    }

    /// <summary>
    /// 重新计算收入
    /// </summary>
    [RelayCommand]
    private void RecalculateIncome()
    {
        try
        {
            RecalculateIncomeCore();
        }
        catch (Exception ex)
        {
            // 收入重算绝不因异常崩溃：记录错误，保留上一轮计算结果
            _logger.LogError(ex, "收入重算失败");
        }
    }

    /// <summary>收入重算核心（异常由调用方捕获）</summary>
    private void RecalculateIncomeCore()
    {
        // 从土地登记信息更新汇总字段
        UpdateLandAreasFromRegistrations();

        // 【月收入】计算务工收入：Σ(每人月收入)
        WorkIncomeTotal = _incomeCalculationService.CalculateLaborIncome(LaborIncomes.ToList());

        // 【月收入】计算经营净收入：Σ(每人月收入)
        BusinessIncomeTotal = _incomeCalculationService.CalculateBusinessNetIncome(BusinessIncomes.ToList());

        // 【月收入】计算土地收入（年收入，不除以12）
        if (LandConfirmationGroups.Count == 0)
        {
            LandIncomeTotal = _incomeCalculationService.CalculateLandIncome(
                SelfFarmedLandArea, (double)SelfFarmUnitPrice,
                SubleasedLandArea, (double)SubleaseUnitPrice,
                ContractedLandArea, (double)ContractUnitPrice);
        }

        // 【年收入】计算农业补贴（年总额，不除以12）
        SubsidyTotal = _incomeCalculationService.CalculateSubsidyIncome(Subsidies.ToList());

        // 【年收入】计算赡养费（年值 = Σ每笔年赡养费）
        AlimonyIncome = _incomeCalculationService.CalculateAlimonyAnnual(Supporters.ToList());

        // 【月收入】计算刚性支出（月支出）
        RigidExpenditure = _incomeCalculationService.CalculateRigidExpenditure(RigidExpenditures.ToList());

        // 【月收入】计算财产净收入（月收入）
        PropertyIncomeTotal = PropertyIncomes.Sum(p => p.Amount);

        // 【月收入】计算转移净收入（月收入）
        // 月收入体系：计入收入 = 月发放额，不乘发放次数。
        TransferIncomeTotal = TransferIncomes.Sum(t => t.MonthlyAmount ?? t.TotalAmount);

        // 【月收入】计算其他收入（月收入）
        OtherIncomeTotal = OtherIncomes.Sum(o => o.Amount);

        // 【年值基准】年家庭总收入 = Σ(月项×12) + 赡养年值 + 土地年值 + 补贴年值 − 刚性×12，一次性舍入
        TotalAnnualIncome = _incomeCalculationService.CalculateAnnualFamilyIncome(
            WorkIncomeTotal,
            BusinessIncomeTotal,
            PropertyIncomeTotal,
            TransferIncomeTotal,
            OtherIncomeTotal,
            AlimonyIncome,       // 年值
            LandIncomeTotal,     // 年值
            SubsidyTotal,        // 年值
            RigidExpenditure);   // 月值

        // 月值 = 年值÷12（分解显示口径，禁止从月值×12 反推年值）
        TotalFamilyIncome = _incomeCalculationService.MonthlyFromAnnual(TotalAnnualIncome);

        // 年人均 / 月人均（一次舍入，判定与落库同口径）
        PerCapitaAnnualIncome = _incomeCalculationService.CalculatePerCapitaAnnual(TotalAnnualIncome, FamilySize);
        PerCapitaIncome = _incomeCalculationService.PerCapitaMonthly(TotalAnnualIncome, FamilySize);

        // 通知刚性支出明细变化
        OnPropertyChanged(nameof(MedicalExpenditure));
        OnPropertyChanged(nameof(EducationExpenditure));
        OnPropertyChanged(nameof(DisabilityRehabExpenditure));
        OnPropertyChanged(nameof(LivingExpenditure));
        OnPropertyChanged(nameof(IncomeSubtotal));
        OnPropertyChanged(nameof(TotalFamilyIncomeAnnual));
        OnPropertyChanged(nameof(PerCapitaIncomeAnnual));

        // 农业补贴折算说明随明细/比例变化（顶栏「补贴(年)」条件注记）
        OnPropertyChanged(nameof(SubsidyRatioNote));
    }

    #endregion

    #region 分类判定

    [RelayCommand]
    private async Task DetermineClassificationAsync()
    {
        if (IsDetermining) return;

        // 异地协助不走分类认定（与服务端 ClassifyAsync「异地协助不走分类认定流程」同口径）
        if (IsRemoteAssistance)
        {
            await _serviceProvider.GetRequiredService<IDialogService>()
                .DisplayAlertAsync("提示", "异地协助不走分类认定流程，请填写基本信息与入户调查后点击「办结」", "确定");
            return;
        }

        // 补全模式：认定结果锁定，不允许重新判定（补全不应改变认定结果）
        if (IsCompletionMode)
        {
            await _serviceProvider.GetRequiredService<IDialogService>()
                .DisplayAlertAsync("提示", "补全模式下认定结果已锁定，不允许重新分类判定", "确定");
            return;
        }

        // 单人保申请锁定分类结果，不允许重新判定
        if (IsSingleRescueApplication)
        {
            await _serviceProvider.GetRequiredService<IDialogService>()
                .DisplayAlertAsync("提示", "该申请已标记为单人保，分类结果已锁定，无需重新判定", "确定");
            return;
        }

        // 已确定档案（Approved/Stopped）仅允许在合法变更流程模式下重算
        if (IsClassificationLocked)
        {
            await _serviceProvider.GetRequiredService<IDialogService>()
                .DisplayAlertAsync("提示", "已确定的档案不允许重新分类判定，请通过经济复核/家庭信息修正等变更流程办理", "确定");
            return;
        }

        try
        {
            IsDetermining = true;
            _logger.LogBusiness("开始分类判定（Step5）");

            // 强制重新计算收入，确保汇总字段是最新的
            RecalculateIncome();

            var application = BuildApplication(ApplicationStatusCodes.DRAFT);
            // 变更链（户主死亡停旧建新等）：带上上游原分类，否则渐退期"低保→低收入"判不出
            application.OriginalClassificationResult =
                _originalClassificationContext ?? application.OriginalClassificationResult;

            var result = await _classificationService.DetermineClassificationAsync(
                application,
                FamilyMembers.ToList(),
                Supporters.ToList(),
                Caregivers.ToList(),
                CancellationToken);

            if (result.HasValue)
            {
                var classification = result.Value;

                // 一事一议档案：算法照跑（收入/标准/分类施保/照料费全链数据运算），但【结论与保障金】
                // 按审议指定分类强制——算法对本档的"不符合"结论不适用（乡镇集体研究已指定分类）；
                // 且服务端保障金按算法结论走 switch、不合格兜底 0（"钱没算/不依托数据"的根源）。
                // 落库走共享尾链（SaveClassificationResultAsync）：分类=审议值不变，金额按数据刷新。
                if (_isSpecialApproval && !string.IsNullOrEmpty(ClassificationResult))
                {
                    var lockedCode = ClassificationResult;
                    classification.Classification = lockedCode;
                    classification.IsEligible = true;
                    classification.IneligibleReason = string.Empty;
                    classification.Description = ClassificationConstants.ConvertFromCode(lockedCode);
                    classification.DeterminationBasis =
                        $"一事一议审议指定：经乡镇集体研究决定，按「{ClassificationConstants.ConvertFromCode(lockedCode)}」施保";
                    classification.DeterminationDetails = new List<string> { classification.DeterminationBasis };
                    classification.GracePeriod = null;               // 审议新档不进渐退（算法按其结论给出的渐退不适用）
                    classification.NeedsSingleRescueDraft = false;   // 指定分类非单人保，不触发单人保草稿
                    classification.SingleRescueMembers = null;

                    // 保障金按【指定分类】重算：入参镜像服务端 DetermineClassificationAsync 的推导（§9 同口径）
                    var lockedIsRural = ClassificationConstants.HukouType.IsHukouRural(application.HukouType ?? "");
                    var lockedFamilySize = application.FamilySize > 0 ? application.FamilySize : FamilyMembers.Count + 1;
                    var lockedMonthlyIncome = application.TotalAnnualIncome > 0
                        ? application.TotalAnnualIncome / 12m
                        : application.TotalFamilyIncome;
                    var lockedGuarantee = await _classificationService.CalculateGuaranteeAmountAsync(
                        lockedCode, lockedFamilySize, lockedIsRural, lockedMonthlyIncome, CancellationToken);
                    if (lockedGuarantee.IsFailure)
                    {
                        // 保障金取数失败绝不能按 0 落库（正式审批金额）。
                        _logger.Error($"一事一议保障金计算失败: {lockedGuarantee.ErrorCode} {lockedGuarantee.Message}");
                        throw new BusinessException(
                            lockedGuarantee.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                            $"一事一议保障金计算失败，本次判定未完成: {lockedGuarantee.Message}");
                    }
                    classification.GuaranteeAmount = lockedGuarantee.Value;
                }

                _lastClassificationResult = classification;

                ClassificationResult = classification.Classification;
                ClassificationDescription = classification.Description;
                IsEligible = classification.IsEligible;
                IneligibleReason = classification.IneligibleReason;
                var priorGuaranteeForGrace = GuaranteeAmount;
                GuaranteeAmount = classification.GuaranteeAmount;
                DeterminationBasis = classification.DeterminationBasis;

                DeterminationDetails.Clear();
                foreach (var detail in classification.DeterminationDetails)
                {
                    DeterminationDetails.Add(detail);
                }

                // 分类施保（Types=界面显示；Type=落库字段，BuildApplication 保存用，两者须同步）
                if (classification.ClassifiedSubsidy != null)
                {
                    ClassifiedSubsidyTypes = classification.ClassifiedSubsidy.Types;
                    ClassifiedSubsidyType = classification.ClassifiedSubsidy.Types;
                    ClassifiedSubsidyCount = classification.ClassifiedSubsidy.Count;
                    ClassifiedSubsidyPerPerson = classification.ClassifiedSubsidy.PerPersonAmount;
                    ClassifiedSubsidyAmount = classification.ClassifiedSubsidy.TotalAmount;
                }

                // 渐退期（1B：判定命中先弹确认页，确认后才应用；取消则本次不进渐退、可改数据再判定）
                if (classification.GracePeriod != null && classification.GracePeriod.IsEligible)
                {
                    // 链档案渐退期内按原分类待遇重算分类施保（低收入判定不算分类施保，死亡/变更链新档需保住幸存成员份额）
                    var graceClassified = await TryCalcChainGraceClassifiedAsync(application, CancellationToken);
                    var selectedMonths = await ShowGracePeriodConfirmAsync(classification, graceClassified, CancellationToken);
                    if (selectedMonths is int months && GracePeriodConstants.IsValidMonths(months))
                    {
                        IsInGracePeriod = true;
                        GracePeriodMonths = months;
                        GracePeriodStartDate = classification.GracePeriod.StartDate;
                        GracePeriodEndDate = classification.GracePeriod.StartDate.AddMonths(months).AddDays(-1);
                        OriginalClassificationResult = classification.GracePeriod.OriginalClassification;
                        if (graceClassified != null)
                            ApplyGraceClassifiedSubsidy(graceClassified);
                        await ApplyGraceCapAsync(priorGuaranteeForGrace, CancellationToken);
                    }
                    else
                    {
                        IsInGracePeriod = false;
                        GraceGrantAmount = null;
                    }
                }
                else
                {
                    IsInGracePeriod = false;
                    GraceGrantAmount = null;
                }
                _gracePeriodEvaluated = true;

                // 特困：自动计算照料护理费（集中供养不发钱，护理费为 0；仅分散供养按能力鉴定计算）
                // 非特困：清零旧照料费（H2——分类离开特困后禁止沿用旧值进总额）
                if (ClassificationConstants.IsCodeDestitute(ClassificationResult))
                {
                    CaregiverSubsidyAmount = IsCentralizedSupport
                        ? 0
                        : await _classificationService.CalculateCareAllowanceAsync(
                            _applicationId, CancellationToken);
                }
                else
                {
                    CaregiverSubsidyAmount = 0;
                }

                TotalGuaranteeAmount = _guaranteeAmountService.CalculateTotalGuaranteeAmount(
                    GuaranteeAmount,
                    ClassifiedSubsidyAmount,
                    CaregiverSubsidyAmount);

                IsClassificationDone = true;

                // 单人保信息
                NeedsSingleRescueDraft = classification.NeedsSingleRescueDraft;
                SingleRescueMembers.Clear();
                if (classification.SingleRescueMembers != null)
                {
                    foreach (var member in classification.SingleRescueMembers)
                    {
                        SingleRescueMembers.Add(member);
                    }
                }
                OnPropertyChanged(nameof(SingleRescueHint));

                // 通知特困分类属性变更
                OnPropertyChanged(nameof(IsDestituteClassification));

                // 立即保存分类结果到数据库。
                // 补充设计：成员变更 / 经济复核模式只做内存试算不落库——旧档在最终提交事务前保持原貌，
                // 避免用户判定后放弃/刷新留下“分类金额已变但无停旧建新/无变更记录”的脏档案；
                // 提交时由 Core 在事务内重新认定并一次落库。
                if (!IsMemberChangeMode && !IsReviewMode)
                {
                    await SaveClassificationResultAsync();
                }

                _logger.LogBusiness("分类判定完成",
                    ("Classification", ClassificationResult),
                    ("Description", ClassificationDescription),
                    ("IsEligible", IsEligible),
                    ("GuaranteeAmount", GuaranteeAmount));
            }
            else
            {
                _logger.Error($"分类判定失败: {result.Message}");
                await _serviceProvider.GetRequiredService<IDialogService>()
                    .DisplayAlertAsync("错误", $"分类判定失败: {result.Message}", "确定");
            }
        }
        catch (Exception ex)
        {
            _logger.Error($"分类判定异常: {ex.Message}");
            await _serviceProvider.GetRequiredService<IDialogService>()
                .DisplayAlertAsync("错误", $"分类判定异常: {ex.Message}", "确定");
        }
        finally
        {
            IsDetermining = false;
        }
    }

    /// <summary>
    /// 弹出渐退期确认页（modal，模式与 MemberChangeReasonPopup 一致）：
    /// 确认 => 所选月数（调用方应用渐退状态并继续保存）；取消/异常 => null（本次不进渐退）。
    /// graceClassified：链档案渐退口径的分类施保预估（null=非链/预估失败，确认页不显示分类施保行）。
    /// </summary>
    private async Task<int?> ShowGracePeriodConfirmAsync(
        Services.Domain.SocialAssistance.ClassificationResult classification,
        ClassifiedSubsidyResult? graceClassified,
        CancellationToken ct)
    {
        try
        {
            var standard = await GetCachedSubsistenceStandardAsync();
            var grace = classification.GracePeriod;
            var parameter = new GracePeriodConfirmParameter(
                ClassificationConstants.ConvertFromCode(grace.OriginalClassification),
                ClassificationConstants.ConvertFromCode(classification.Classification),
                standard,
                PerCapitaIncome,
                TotalAnnualIncome,
                FamilySize,
                classification.GuaranteeAmount,
                grace.Months,
                grace.StartDate,
                grace.EndDate,
                _originalClassifiedContext,
                graceClassified?.TotalAmount);

            ContentPage popup;
            Task<GracePeriodConfirmResult> resultTask;
            if (DeviceInfo.Platform == DevicePlatform.Android)
            {
                var mobilePopup = _serviceProvider.GetRequiredService<Pages.Mobile.MobileGracePeriodConfirmPage>();
                mobilePopup.Initialize(parameter);
                popup = mobilePopup;
                resultTask = mobilePopup.Result;
            }
            else
            {
                var desktopPopup = _serviceProvider.GetRequiredService<Pages.ChangeManagement.GracePeriodConfirmPage>();
                desktopPopup.Initialize(parameter);
                popup = desktopPopup;
                resultTask = desktopPopup.Result;
            }

            var navigation = Helpers.WindowNavigator.CurrentPage?.Navigation;
            if (navigation == null)
            {
                _logger.Warn("当前页面为空，无法弹出渐退期确认页");
                return null;
            }
            await navigation.PushModalAsync(popup);
            var result = await resultTask.WaitAsync(ct);
            if (navigation.ModalStack.Contains(popup))
            {
                await navigation.PopModalAsync();
            }
            return result.Confirmed ? result.SelectedMonths : null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            _logger.Error($"渐退期确认页异常: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 链档案渐退期内分类施保预估：低收入分类不计算分类施保（ClassificationService 口径），
    /// 渐退期内待遇按原分类（低保）对幸存成员延续，故按权威 CalculateClassifiedSubsidyAsync 重算。
    /// 非链档案返回 null（沿用判定值，行为不变）；标准配置缺失等异常返回 null 并告警——
    /// 预估只用于确认页展示与"确认"后应用，异常禁止按 0 写库。
    /// </summary>
    private async Task<ClassifiedSubsidyResult?> TryCalcChainGraceClassifiedAsync(
        Application application, CancellationToken ct)
    {
        if (_originalApplicationId <= 0) return null;
        try
        {
            var isRural = ClassificationConstants.HukouType.IsHukouRural(application.HukouType ?? "");
            var sub = await _classificationService.CalculateClassifiedSubsidyAsync(
                isRural, application, FamilyMembers.ToList(), ct);
            if (sub == null || sub.PerPersonAmount <= 0)
            {
                _logger.Warn($"渐退分类施保预估无效（标准缺失或空结果），不应用: ApplicationId={_applicationId}");
                return null;
            }
            return sub;
        }
        catch (Exception ex)
        {
            _logger.Warn($"渐退分类施保预估失败，不应用: ApplicationId={_applicationId}, {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 应用渐退期内分类施保（确认进入渐退期后调用）：Types/Count/PerPerson/Amount 与判定路径四项同步覆写，
    /// 保障金总额由调用方后续统一合成。
    /// </summary>
    private void ApplyGraceClassifiedSubsidy(ClassifiedSubsidyResult sub)
    {
        ClassifiedSubsidyTypes = sub.Types;
        ClassifiedSubsidyType = sub.Types;
        ClassifiedSubsidyCount = sub.Count;
        ClassifiedSubsidyPerPerson = sub.PerPersonAmount;
        ClassifiedSubsidyAmount = sub.TotalAmount;
    }

    /// <summary>
    /// 创建单人保草稿
    /// </summary>
    [RelayCommand]
    private async Task CreateSingleRescueDraftAsync()
    {
        if (!NeedsSingleRescueDraft || SingleRescueMembers.Count == 0)
        {
            await _serviceProvider.GetRequiredService<IDialogService>()
                .DisplayAlertAsync("提示", "当前没有符合单人保条件的成员", "确定");
            return;
        }

        // 先保存当前申请
        if (_applicationId <= 0)
        {
            await _serviceProvider.GetRequiredService<IDialogService>()
                .DisplayAlertAsync("提示", "请先保存当前申请，再创建单人保草稿", "确定");
            return;
        }

        var dialogService = _serviceProvider.GetRequiredService<IDialogService>();

        foreach (var member in SingleRescueMembers)
        {
            var result = await _applicationService.CreateSingleRescueDraftAsync(
                _applicationId, member, CancellationToken);

            if (result.IsSuccess)
            {
                _logger.LogBusiness("单人保草稿已创建",
                    ("SourceApplicationId", _applicationId),
                    ("NewApplicationId", result.Value),
                    ("MemberName", NewCosmos.Services.Core.DataMasker.MaskName(member.Name)));

                await dialogService.DisplayAlertAsync("成功",
                    $"已为 {member.Name} 创建单人保草稿申请，请在工作流中继续处理", "确定");
            }
            else
            {
                _logger.Error($"创建单人保草稿失败: {result.Message}");
                await dialogService.DisplayAlertAsync("错误",
                    $"为 {member.Name} 创建单人保草稿失败: {result.Message}", "确定");
            }
        }
    }

    /// <summary>
    /// 编辑能力鉴定
    /// </summary>
    [RelayCommand]
    private async Task EditCapabilityAssessmentAsync()
    {
        if (_applicationId <= 0)
        {
            await _serviceProvider.GetRequiredService<IDialogService>()
                .DisplayAlertAsync("提示", "请先保存申请", "确定");
            return;
        }

        try
        {
            await NavigateToPageAsync<Pages.SocialAssistance.CapabilityAssessmentPage, ApplicationScopedParameter>(new ApplicationScopedParameter(_applicationId));
        }
        catch (Exception ex)
        {
            _logger.Error($"打开能力鉴定失败: {ex.Message}");
            await _serviceProvider.GetRequiredService<IDialogService>()
                .DisplayAlertAsync("错误", $"打开能力鉴定失败: {ex.Message}", "确定");
        }
    }

    /// <summary>
    /// 发起一事一议（Step5 分类判定不符合时）
    /// </summary>
    [RelayCommand]
    private async Task OpenSpecialApprovalAsync()
    {
        // 补全模式：认定结果锁定、不改变认定状态，不触发一事一议（完成补全后在复核模式重新认定再申报）
        if (IsCompletionMode)
        {
            await _serviceProvider.GetRequiredService<IDialogService>()
                .DisplayAlertAsync("提示", "数据补全模式下不可发起一事一议。请先完成补全保存，后续在经济状况复核模式重新认定后，按程序申报。", "确定");
            return;
        }

        if (_applicationId <= 0)
        {
            await _serviceProvider.GetRequiredService<IDialogService>()
                .DisplayAlertAsync("提示", "请先保存申请再发起一事一议", "确定");
            return;
        }

        try
        {
            await NavigateToPageAsync<Pages.SocialAssistance.SpecialApprovalFormPage, ApplicationScopedParameter>(new ApplicationScopedParameter(_applicationId));
        }
        catch (Exception ex)
        {
            _logger.Error($"打开一事一议申报表失败: {ex.Message}");
            await _serviceProvider.GetRequiredService<IDialogService>()
                .DisplayAlertAsync("错误", $"打开一事一议申报表失败: {ex.Message}", "确定");
        }
    }

    /// <summary>
    /// 保存分类结果到数据库。返回是否成功。
    /// 失败时弹窗明示（原实现仅记日志，UI 仍显示"判定成功"，用户会误以为已保存）。
    /// </summary>
    private async Task<bool> SaveClassificationResultAsync()
    {
        if (_applicationId <= 0) return true;

        try
        {
            // 保留原状态（Approved 等）——UpdateAsync 不写 status 列，此处为语义一致；
            // 新建/普通草稿兜底 Draft
            var originalStatus = string.IsNullOrEmpty(_originalStatus) ? ApplicationStatusCodes.DRAFT : _originalStatus;
            var application = BuildApplication(originalStatus);
            application.Id = _applicationId;
            // 变更流程模式（复核/成员变更等）必须放行非 Draft 档案：
            // UpdateAsync 默认只允许 Draft（ApplicationStateMachine.IsEditable），
            // 已归档 Approved 档案在 Step5 判定保存会报"当前状态不允许编辑"
            var allowNonEditable = IsCompletionMode || IsChangeMode;
            var updateResult = await _applicationService.UpdateAsync(application, CancellationToken, allowNonEditable);
            if (updateResult.IsSuccess)
            {
                // 本次更新改变了 updated_at，刷新并发令牌，避免后续保存误报冲突
                var refreshed = await _applicationService.GetByIdAsync(_applicationId, CancellationToken);
                if (refreshed.HasValue && refreshed.Value.UpdatedAt != default)
                {
                    _loadedDataUpdatedAt = refreshed.Value.UpdatedAt;
                    if (_workingDraftId == 0)
                        _loadedUpdatedAt = refreshed.Value.UpdatedAt;
                }

                _logger.LogBusiness("分类结果已保存到数据库",
                    ("ApplicationId", _applicationId),
                    ("Classification", ClassificationResult ?? ""));

                // A1：Step5 分类确认即同步渐退行——不依赖完整保存，避免「只出文书不保存」时库里无行
                if (IsInGracePeriod && GracePeriodMonths > 0)
                    await SyncGracePeriodRecordAsync(CancellationToken);

                // 接续链（户主死亡/成员变更等停旧建新）Step5 判定跨大类时补写 CategoryAdd：
                // 月报「新增救助明细」跨类新增行与本档变更记录列表依赖此行（服务幂等，失败不阻断分类保存）
                await EnsureChainCategoryAddAsync(CancellationToken);

                // 接续链 Step5 判定后保障金变更登记 + 分类施保变动登记（服务幂等，失败不阻断分类保存）：
                // ①旧/新同属低保群体且户月保障金差 ≥ 阈值 → 写"保障金变更登记"记录（进月报增减发/增减员调整表/告知书）；
                // ②分类施保金额有变动（不套阈值，也不套低保同码门）→ 写分类施保变更记录（增/减双向，挂旧档）。
                // 两个挂点合并成一次调用：结算入口内部按上述两步分别把关，第 2 步独立于第 1 步的门槛。
                // 户主死亡链的最终保障金额在本步才确定（死亡瞬间只建链不判金额），故登记必须在此做。
                // 户主死亡进渐退期（低保→低收入）时：第 1 步被渐退期跳过（待遇走封顶减发），
                // 第 2 步照写分类施保减发记录（月保障金 313→313 无增减发，该减发由月报施保金减发表承载）。
                await EnsureChainFundChangeSettlementAsync(CancellationToken);
                return true;
            }

            _logger.Error($"保存分类结果失败: {updateResult.Message}");
            await _serviceProvider.GetRequiredService<IDialogService>().DisplayAlertAsync(
                "保存失败", $"分类结果未能保存到数据库：{updateResult.Message}\n\n请重试分类判定或检查数据库连接后重新保存。", "确定");
            return false;
        }
        catch (Exception ex)
        {
            _logger.Error($"保存分类结果异常: {ex.Message}");
            await _serviceProvider.GetRequiredService<IDialogService>().DisplayAlertAsync(
                "保存失败", $"分类结果保存异常：{ex.Message}\n\n请重试分类判定或检查数据库连接后重新保存。", "确定");
            return false;
        }
    }

    /// <summary>
    /// 接续链跨大类 CategoryAdd 同步（服务端幂等：一致跳过/变化更新/回同大类软删）。
    /// 分类已落库，同步失败仅告警不抛出，避免分类保存被报告类记录拖失败。
    /// </summary>
    private async Task EnsureChainCategoryAddAsync(CancellationToken ct)
    {
        try
        {
            var result = await _changeService.EnsureChainCategoryAddAsync(
                _applicationId,
                string.IsNullOrEmpty(App.CurrentUserName) ? "System" : App.CurrentUserName,
                ct);
            if (result.IsSuccess)
            {
                if (result.Value is long changeId && changeId > 0)
                    _logger.LogBusiness("接续链跨类新增CategoryAdd已同步",
                        ("ApplicationId", _applicationId),
                        ("ChangeId", changeId));
            }
            else
            {
                _logger.Warn($"接续链跨类新增CategoryAdd同步失败: {result.Message}");
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"接续链跨类新增CategoryAdd同步异常: {ex.Message}");
        }
    }

    /// <summary>
    /// 接续链 Step5 判定后保障金变更登记 + 分类施保变动登记同步（服务端幂等）。
    /// ①旧/新同属低保群体且户月保障金差 ≥ 阈值 → "保障金变更登记"记录（月报增减发/增减员调整表/告知书数据源）；
    /// ②分类施保有变动（不套阈值）→ 分类施保变更记录（增/减双向，挂旧档）。
    /// 分类已落库，同步失败仅告警不抛出，避免分类保存被报告类记录拖失败。
    /// </summary>
    private async Task EnsureChainFundChangeSettlementAsync(CancellationToken ct)
    {
        try
        {
            var result = await _changeService.EnsureChainFundChangeSettlementAsync(
                _applicationId,
                string.IsNullOrEmpty(App.CurrentUserName) ? "System" : App.CurrentUserName,
                ct);
            if (result.IsSuccess)
            {
                if (result.Value is long changeId && changeId > 0)
                    _logger.LogBusiness("接续链保障金变更/分类施保变动登记已同步",
                        ("ApplicationId", _applicationId),
                        ("ChangeId", changeId));
            }
            else
            {
                _logger.Warn($"接续链保障金变更登记同步失败: {result.Message}");
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"接续链保障金变更登记同步异常: {ex.Message}");
        }
    }

    [RelayCommand]
    private void ResetClassification()
    {
        // 补全模式：认定结果锁定，不允许重置（补全不应改变认定结果）
        if (IsCompletionMode) return;

        // 一事一议档案：分类由审议锁定，禁止重置清空——清空后保存会把审议分类写成 NULL（二次冲掉）
        if (_isSpecialApproval) return;

        // 已确定档案（Approved/Stopped）在非变更流程模式下不允许重置
        if (IsClassificationLocked) return;

        IsClassificationDone = false;
        ClassificationResult = null;
        ClassificationDescription = null;
        IsEligible = false;
        IneligibleReason = null;
        GuaranteeAmount = 0;
        DeterminationBasis = string.Empty;
        DeterminationDetails.Clear();
        ClassifiedSubsidyTypes = string.Empty;
        ClassifiedSubsidyCount = 0;
        ClassifiedSubsidyPerPerson = 0;
        ClassifiedSubsidyAmount = 0;
        TotalGuaranteeAmount = 0;
        IsInGracePeriod = false;
        GracePeriodMonths = 0;
        GracePeriodStartDate = null;
        GracePeriodEndDate = null;
        OriginalClassificationResult = null;
        OriginalGuaranteeAmount = null;
        // 重置分类结果 ≠ 结清服务端渐退期：保存前须重新判定，禁止内存默认 false 触发 Clear
        _gracePeriodEvaluated = false;
        OnPropertyChanged(nameof(IsDestituteClassification));
        _logger.LogBusiness("重置分类判定结果");
    }

    /// <summary>
    /// 更新供养方式
    /// </summary>
    [RelayCommand]
    private async Task UpdateSupportModeAsync()
    {
        if (SelectedSupportModeObj == null)
        {
            await _serviceProvider.GetRequiredService<IDialogService>()
                .DisplayAlertAsync("提示", "请选择供养方式", "确定");
            return;
        }

        DestituteSupportType = SelectedSupportModeObj.Key;
        _logger.LogBusiness("更新供养方式", ("Type", DestituteSupportType));

        // 重新执行分类判定
        await DetermineClassificationAsync();

        // 保存到数据库（成员变更 / 经济复核模式只试算不落旧档）
        if (!IsMemberChangeMode && !IsReviewMode)
        {
            await SaveClassificationResultAsync();
        }
    }

    /// <summary>
    /// 导航到档案制作页面
    /// </summary>
    private async Task NavigateToArchiveProductionAsync()
    {
        try
        {
            _logger.LogBusiness("开始导航到档案制作页面", ("ApplicationId", _applicationId));
            _logger.LogBusiness("档案制作页面导航开始", ("ApplicationId", _applicationId));
            // 参数先于 Push 注入：页面 OnAppearing 时数据已就绪（原"先推页再加载数据"的时序收敛）
            await NavigateToPageAsync<Pages.ArchiveManagement.ArchiveProductionPage, ApplicationArchiveParameter>(new ApplicationArchiveParameter(_applicationId));
            _logger.LogBusiness("档案制作页面导航完成");
        }
        catch (Exception ex)
        {
            _logger.Error($"导航到档案制作页面失败: {ex.Message}\n{ex.StackTrace}");
        }
    }

    #endregion

    #region 渐退期命令

    [RelayCommand]
    private void SetGracePeriod()
    {
        var info = _gracePeriodService.SetGracePeriod(GracePeriodMonths, OriginalGuaranteeAmount);

        IsInGracePeriod = info.IsInGracePeriod;
        GracePeriodMonths = info.GracePeriodMonths;
        GracePeriodStartDate = info.GracePeriodStartDate;
        GracePeriodEndDate = info.GracePeriodEndDate;
        _gracePeriodEvaluated = true;

        _logger.LogBusiness("设置渐退期",
            ("月数", GracePeriodMonths),
            ("开始", GracePeriodStartDate?.ToString("yyyy-MM-dd") ?? string.Empty),
            ("结束", GracePeriodEndDate?.ToString("yyyy-MM-dd") ?? string.Empty));
    }

    [RelayCommand]
    private void ClearGracePeriod()
    {
        IsInGracePeriod = false;
        GracePeriodMonths = 0;
        GracePeriodStartDate = null;
        GracePeriodEndDate = null;
        OriginalClassificationResult = null;
        OriginalGuaranteeAmount = null;
        GraceGrantAmount = null;
        // 用户显式清除 → 允许保存时落库 Clear
        _gracePeriodEvaluated = true;

        _logger.LogBusiness("清除渐退期");
    }

    #endregion

    #region 保存草稿

    /// <summary>
    /// 保存草稿命令
    /// </summary>
    [RelayCommand]
    private async Task SaveDraftAsync()
    {
        // 查看模式禁止保存
        if (IsViewMode) return;

        // 草稿最小验证：姓名和身份证号不能为空
        if (!await ValidateDraftBasicsAsync()) return;

        // 如果是特困分类，验证照料人信息
        if (IsDestituteClassification && Caregivers.Count == 0)
        {
            await _serviceProvider.GetRequiredService<IDialogService>()
                .DisplayAlertAsync("提示", "特困供养需要填写照料人信息，请先添加照料人", "确定");
            return;
        }

        // 如果是特困分类，验证供养方式（以 Picker 实际选择为准）
        if (IsDestituteClassification && SelectedSupportModeObj == null)
        {
            await _serviceProvider.GetRequiredService<IDialogService>()
                .DisplayAlertAsync("提示", "特困供养需要选择供养方式，请先选择集中供养或分散供养", "确定");
            return;
        }

        // 异地协助：跳过特困校验（不适用），保存状态用 RemoteAssistanceDraft
        if (IsRemoteAssistance)
        {
            var dialog = _serviceProvider.GetRequiredService<IDialogService>();
            var result = await ExecuteAsync(async () =>
            {
                _logger.LogBusiness("异地协助保存");
                await SaveApplicationInternalAsync(ApplicationStatusCodes.REMOTE_ASSISTANCE_DRAFT, CancellationToken);
                return Result.Success();
            }, "保存中...");

            if (result.IsFailure)
            {
                // 异地协助准入/校验失败必须弹窗说明；历史上这里只写 ErrorMessage，用户会误以为已保存。
                await dialog.DisplayAlertAsync("保存失败", result.Message ?? "未知错误", "确定");
                return;
            }

            await ShowSnackBarAsync("异地协助已保存，可在异地协助列表点「出文书」进入档案制作");
            return;
        }

        await ExecuteAsync(async ct =>
        {
            _logger.LogBusiness("保存草稿");
            // 补全模式 / 经济复核（Review）/ 家庭修正/编辑家庭信息模式：保存草稿保持原状态（Approved 等），不降级为 Draft；
            // 契合经济复核流程（ChangeViewModel.NavigateToEconomicReviewAsync 以 Review 模式打开表单）
            var saveStatus = (IsCompletionMode || IsReviewMode || IsFamilyCorrectionMode || IsEditFamilyInfoMode)
                ? (string.IsNullOrEmpty(_originalStatus) ? ApplicationStatusCodes.APPROVED : _originalStatus)
                : ApplicationStatusCodes.DRAFT;
            await SaveApplicationInternalAsync(saveStatus, ct);
            // 轻提示替代阻断弹窗（原 DisplayAlert 每次保存都要多点一次"确定"）
            await ShowSnackBarAsync("草稿保存成功");
        }, "保存草稿中...");
    }

    /// <summary>
    /// 草稿最小验证：姓名与身份证号必填。
    /// 「保存草稿」与异地协助「办结」前的自动保存共用，避免绕过校验建出空记录。
    /// </summary>
    private async Task<bool> ValidateDraftBasicsAsync()
    {
        if (string.IsNullOrWhiteSpace(ApplicantName))
        {
            await _serviceProvider.GetRequiredService<IDialogService>()
                .DisplayAlertAsync("提示", "请填写申请人姓名", "确定");
            return false;
        }
        if (string.IsNullOrWhiteSpace(ApplicantIdCard))
        {
            await _serviceProvider.GetRequiredService<IDialogService>()
                .DisplayAlertAsync("提示", "请填写身份证号", "确定");
            return false;
        }
        return true;
    }

    /// <summary>
    /// 统一的申请保存内部方法（SaveDraft 和 ExecuteSave 共用）。
    /// 整个保存过程运行在同一个数据库事务中：主表 + 家庭成员 + 赡养人 + 入户调查/照料人 + 经济明细
    /// 任一环节失败即抛 BusinessException → 事务自动回滚，ExecuteAsync 捕获后向用户展示错误
    /// （成功提示只会在本方法无异常返回后出现）。
    /// 内部各服务通过 BeginTransactionScopeAsync 嵌套加入本环境事务（嵌套作用域提交权归最外层）。
    /// </summary>
    private async Task SaveApplicationInternalAsync(string status, CancellationToken ct)
    {
        // Step2 新增的赡养抚养扶养人合并进 Supporters（未点"导入家庭成员"也不丢；赡养费计入收入）
        await MergeSupportMembersIntoSupportersAsync();

        // （2026-11-12 口径变更）原"家庭人口双编辑口调和"（ReconcileSupporterFamilySizes）已废弃：
        // Step3「家庭人口」改绑申请表 FamilySize（只读自动）、Step2「赡养人家庭人口」单向同步
        // 进 Supporter（SyncSupporterBasicsFromMember），同列双编辑冲突面不复存在

        // 强制重新计算收入，确保汇总字段是最新的
        LoadingMessage = "正在计算收入...";
        RecalculateIncome();

        var application = BuildApplication(status);

        var wasCreateMode = _applicationId <= 0;

        // 新建模式：事务内会静默删除同身份证的旧草稿（原实现无声丢失他人的编辑）。
        // 进事务前先查并明确提示，用户确认后才覆盖（确认框必须在事务外——对话框会挂起异步流）。
        if (wasCreateMode && !string.IsNullOrWhiteSpace(ApplicantIdCard))
        {
            var oldDrafts = await _applicationService.GetByIdCardAsync(ApplicantIdCard, ct);
            var draftList = oldDrafts.HasValue
                ? oldDrafts.Value.Where(a => a.Status == ApplicationStatusCodes.DRAFT).ToList()
                : new List<Application>();
            if (draftList.Count > 0)
            {
                var names = string.Join("、", draftList.Select(d => $"{d.ApplicationNo}（{d.CreatedAt:yyyy-MM-dd HH:mm}）"));
                var cover = await _serviceProvider.GetRequiredService<IDialogService>().DisplayAlertAsync(
                    "发现同身份证旧草稿",
                    $"身份证 {ApplicantIdCard} 已有 {draftList.Count} 条未提交草稿：\n{names}\n\n" +
                    "继续保存将删除这些旧草稿并以本次录入替代。\n是否继续？",
                    "覆盖保存", "返回修改");
                if (!cover)
                    throw new BusinessException(ErrorCodes.VALIDATION_FAILED, "用户取消保存：存在同身份证旧草稿，未做覆盖");
            }
        }

        try
        {
            await _applicationService.ExecuteInTransactionAsync(
                transactionCt => SaveApplicationCoreAsync(application, transactionCt), ct);
        }
        catch
        {
            // 新建流程失败时事务已回滚（记录不存在），还原为新建状态，
            // 避免用户重试时误走"更新不存在记录"的路径
            if (wasCreateMode)
            {
                _applicationId = 0;
                OperationMode = IsRemoteAssistance ? FormOperationMode.RemoteAssistance : FormOperationMode.Create;
                NotifyModeDependentProperties();
                _loadedUpdatedAt = null;
                _loadedCurrentStep = 0;
            }
            throw;
        }

        // 刷新"加载时名册"基线：保存成功后名册已与库一致。原先基线只在初始化时捕获，
        // 同一表单会话里新加的成员会在下一次保存被再次判成"增员"（草稿保存后再点提交
        // 误弹"停旧建新"——2026-12 邹吉伦实测）。与 Web 端保存成功后 refreshRosterSnapshot 同口径。
        RefreshMemberChangeBaseline();

        _logger.LogBusiness("申请保存成功", ("ApplicationId", _applicationId), ("Status", status));
    }

    /// <summary>
    /// 重建成员变更的"加载时名册"基线（保存成功后调用，语义 = 刚提交的名册）。
    /// 与初始化时 Initialization.cs 的快照构造完全同口径：实体列表 + 按身份证分组，
    /// 身份类型统一过 MemberCategoryHelper.Normalize，避免中文/代码值造成伪"身份变更"。
    /// 只重建快照，不改动 FamilyMembers 本身。
    /// </summary>
    private void RefreshMemberChangeBaseline()
    {
        _loadedMemberEntities = FamilyMembers.ToList();
        _loadedMembersByIdCard = _loadedMemberEntities
            .Where(m => !string.IsNullOrWhiteSpace(m.IdCard))
            .GroupBy(m => m.IdCard!.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Name ?? string.Empty, StringComparer.OrdinalIgnoreCase);
        _loadedMemberCategoryByIdCard = _loadedMemberEntities
            .Where(m => !string.IsNullOrWhiteSpace(m.IdCard))
            .GroupBy(m => m.IdCard!.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key,
                g => MemberCategoryHelper.Normalize(
                    g.First().MemberCategory, g.First().IsApplicant, g.First().RelationshipToHead),
                StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 申请保存事务体（主表 + 家庭成员 + 赡养人 + 入户调查 + 经济明细 + 渐退期）。
    /// 由 <see cref="IApplicationService.ExecuteInTransactionAsync"/> 包裹：正常完成提交，异常回滚。
    /// </summary>
    private async Task SaveApplicationCoreAsync(Application application, CancellationToken ct)
    {
        LoadingMessage = "正在保存申请信息...";
        if (_applicationId > 0)
        {
            // 编辑模式：更新已有记录（携带乐观并发令牌）；补全模式允许更新已建档的 Approved 档案
            application.Id = _applicationId;
            var updateResult = await _applicationService.UpdateAsync(application, ct, IsCompletionMode || IsEditFamilyInfoMode || IsFamilyCorrectionMode);
            if (!updateResult.IsSuccess)
                _logger.Error($"申请保存失败: {updateResult.Message}");
            updateResult.ThrowIfFailure("申请保存");
        }
        else
        {
            // 新建模式：删除同身份证旧草稿 + 创建新记录
            // 异地协助跳过旧草稿删除（允许同一人多条协助记录）
            if (!IsRemoteAssistance)
            {
                var existsResult = await _applicationService.GetByIdCardAsync(ApplicantIdCard, ct);
                if (existsResult.IsSuccess && existsResult.Value?.Count > 0)
                {
                    foreach (var existing in existsResult.Value)
                    {
                        if (existing.Status == ApplicationStatusCodes.DRAFT)
                        {
                            var deleteResult = await _applicationService.DeleteAsync(existing.Id, ct);
                            if (!deleteResult.IsSuccess)
                                _logger.Error($"删除旧草稿失败: {deleteResult.Message}");
                            deleteResult.ThrowIfFailure("删除旧草稿");
                            _logger.LogBusiness("已删除旧草稿", ("OldApplicationId", existing.Id));
                        }
                    }
                }
            }

            var createResult = await _applicationService.CreateAsync(application, ct);
            if (!createResult.IsSuccess)
                _logger.Error($"申请创建失败: {createResult.Message}");
            createResult.ThrowIfFailure("申请创建");
            _applicationId = createResult.Value;
            // 异地协助建档后仍须停留在异地协助模式：转 Edit 会让 IsRemoteAssistance 变 false，
            // 「办结/出文书」按钮消失、保存状态退回 DRAFT（而非 RemoteAssistanceDraft）。
            OperationMode = IsRemoteAssistance ? FormOperationMode.RemoteAssistance : FormOperationMode.Edit;
            NotifyModeDependentProperties();
        }

        // 保存家庭成员（失败抛异常），返回 IdCard → 新 ID 映射
        LoadingMessage = "正在保存家庭成员...";
        var memberIdCardToNewId = await SaveFamilyMembersAsync(ct);

        // 户主成员行：主表 → 成员表单向同步（历史遗留：表单建档曾不写户主行，导致户主死亡/月报/打印定位不到户主）
        var headSyncResult = await _familyMemberService.UpsertHouseholdHeadFromApplicationAsync(_applicationId, ct);
        if (headSyncResult.IsFailure)
            _logger.Error($"户主成员行同步失败: {headSyncResult.Message}");
        headSyncResult.ThrowIfFailure("户主成员行同步");

        // 保存赡养人（失败抛异常），传入新 ID 映射避免 DB 查询
        LoadingMessage = "正在保存赡养人...";
        await SaveSupportersAsync(memberIdCardToNewId, ct);

        // 保存入户调查（失败抛异常）
        LoadingMessage = "正在保存入户调查...";
        await SaveHouseholdSurveyAsync(ct);

        // 保存经济明细（可能需要较长时间，失败抛异常）
        LoadingMessage = "正在保存经济明细...";
        await SaveEconomicDetailsAsync(ct);

        // 同步渐退期记录到独立表 nc_biz_grace_periods（与主表同事务提交）
        await SyncGracePeriodRecordAsync(ct);

        // 刷新乐观并发令牌：在事务内读取本次写入的 updated_at，
        // 避免下一次保存因令牌过期而误报并发冲突
        var refreshedResult = await _applicationService.GetByIdAsync(_applicationId, ct);
        refreshedResult.ThrowIfFailure("读取保存结果");
        if (refreshedResult.Value != null && refreshedResult.Value.UpdatedAt != default)
        {
            _loadedDataUpdatedAt = refreshedResult.Value.UpdatedAt;
            if (_workingDraftId == 0)
                _loadedUpdatedAt = refreshedResult.Value.UpdatedAt;
        }
    }

    /// <summary>
    /// 同步渐退期记录到独立表 nc_biz_grace_periods（与主表同事务）
    /// M1：仅当本会话已判定/加载过渐退期状态（_gracePeriodEvaluated）才允许 Clear——
    /// 内存默认 false 不得误清服务端活动记录（户主死亡新建档等）。
    /// </summary>
    private async Task SyncGracePeriodRecordAsync(CancellationToken ct)
    {
        if (IsInGracePeriod)
        {
            var months = GracePeriodMonths > 0 ? GracePeriodMonths : GracePeriodConstants.DEFAULT_MONTHS;
            // 起止日缺失时按服务单点兜底（起算 = 业务所属月份的次月1日）。
            // 原兜底用"今天所在日历月的1日"（当月而非次月），与判定/确认两处口径均不同，属隐藏 bug，一并收敛。
            var fallback = _gracePeriodService.CalculatePeriod(months);
            var start = GracePeriodStartDate ?? fallback.GracePeriodStartDate;
            var end = GracePeriodEndDate ?? fallback.GracePeriodEndDate;

            var actRes = await _gracePeriodService.ActivateAsync(
                _applicationId, months, start, end,
                string.IsNullOrEmpty(OriginalClassificationResult) ? null : OriginalClassificationResult,
                OriginalGuaranteeAmount > 0 ? OriginalGuaranteeAmount : null,
                GraceGrantAmount,
                ct);
            actRes.ThrowIfFailure("渐退期记录保存");
            _gracePeriodEvaluated = true;

            // 超限封顶产生减发 → 补写 FundChange，供月报「保障金减发表」捕获（幂等：同户同额只写一次）
            if (OriginalGuaranteeAmount is decimal orig && orig > 0
                && GraceGrantAmount is decimal grant && grant > 0
                && orig > grant)
            {
                await RecordGraceCapFundChangeAsync(orig, grant, ct);
            }
        }
        else if (_gracePeriodEvaluated)
        {
            var clrRes = await _gracePeriodService.ClearAsync(_applicationId, ct);
            clrRes.ThrowIfFailure("渐退期记录清除");
        }
    }

    /// <summary>
    /// 保存赡养人（失败抛 BusinessException，由外层统一事务回滚）
    /// </summary>
    private async Task SaveSupportersAsync(Dictionary<string, long> memberIdCardToNewId, CancellationToken ct)
    {
        var supporterService = _supporterService;

        // 用 SaveFamilyMembersAsync 返回的 IdCard→新ID 映射同步 Supporters 的 ID，
        // 不再查 DB——新 ID 已在内存中，直接使用。
        // 身份证无匹配的家庭成员不再移除：可能是 Step3 手动新增或用户改过身份证的独立赡养人
        //（Step2 删除赡养人时已在 RemoveFamilyMemberAsync 同步移除对应 Supporter），
        // 静默移除会丢数据（曾导致"部分数据保存失败"）。
        foreach (var supporter in Supporters.ToList())
        {
            if (string.IsNullOrWhiteSpace(supporter.IdCard)) continue;

            var idCard = supporter.IdCard.Trim();
            if (memberIdCardToNewId.TryGetValue(idCard, out var newId))
            {
                supporter.Id = newId;
            }
        }

        // 直接保存当前内存中的赡养人列表（含用户编辑的赡养费等字段）
        var supporters = Supporters.ToList();
        // 无赡养能力者落库前统一归零：人员行保留，金额按 0 保存（与 Web 服务端 SaveSupportersAsync 同口径）。
        foreach (var supporter in supporters)
        {
            if (!supporter.IsSupportAbility)
            {
                supporter.MonthlySupportFee = 0;
                supporter.AnnualSupportFee = 0;
            }
        }
        var result = await supporterService.SaveAsync(_applicationId, supporters, ct);
        if (!result.IsSuccess)
            _logger.Error($"赡养人保存失败: {result.Message}");
        result.ThrowIfFailure("赡养人保存");

        // 新增赡养人 Id 反填（2026-11-12）：SaveFamilyMembersAsync 已跳过赡养行，成员实体的 Id
        // 只能从 SupporterService 的 RETURNING 回填取——否则同一会话内该成员下次保存仍按 Id=0
        // 当新行再插，产生重复行
        foreach (var s in supporters)
        {
            if (s.Id <= 0 || string.IsNullOrWhiteSpace(s.IdCard)) continue;
            var trimmed = s.IdCard.Trim();
            var member = FamilyMembers.FirstOrDefault(m =>
                m.MemberCategory == MemberCategoryConstants.SUPPORT
                && m.IdCard != null
                && m.IdCard.Trim().Equals(trimmed, StringComparison.OrdinalIgnoreCase));
            if (member != null && member.Id != s.Id) member.Id = s.Id;
        }

        _logger.LogBusiness("赡养人保存完成", ("Count", supporters.Count));
    }

    /// <summary>
    /// 保存入户调查数据
    /// </summary>
    private async Task SaveHouseholdSurveyAsync(CancellationToken ct)
    {
        // 入户调查无数据时仅跳过调查表本身；照料人必须无条件保存
        // （此前早退连带跳过照料人，特困申请只填照料人时会静默丢失）
        var surveyResult = await SaveHouseholdSurveyForApplicationAsync(_applicationId, ct);
        if (surveyResult.IsFailure)
        {
            throw new BusinessException(
                string.IsNullOrEmpty(surveyResult.ErrorCode) ? ErrorCodes.DB_QUERY_ERROR : surveyResult.ErrorCode,
                surveyResult.Message ?? "入户调查保存失败");
        }

        // 保存照料人
        var caregiverService = _caregiverService;
        var caregiverResult = await caregiverService.SaveAsync(_applicationId, Caregivers.ToList(), ct);
        if (!caregiverResult.IsSuccess)
            _logger.Error($"照料人保存失败: {caregiverResult.Message}");
        caregiverResult.ThrowIfFailure("照料人保存");

        _logger.LogBusiness("入户调查+照料人保存完成");
    }

    /// <summary>
    /// 按指定申请ID保存入户调查（成员变更保存工作草稿时复用；不写照料人）。
    /// 入户调查无数据（无日期且无调查员）时跳过返回成功。
    /// </summary>
    private async Task<Result> SaveHouseholdSurveyForApplicationAsync(long applicationId, CancellationToken ct)
    {
        if (!SurveyDate.HasValue && string.IsNullOrWhiteSpace(SurveyorName))
            return Result.Success();

        var survey = new HouseholdSurvey
        {
            ApplicationId = applicationId,
            // 补全模式：入户调查日期强制取纳入时间（锁定值），防止绕过 UI 改动
            SurveyDate = _lockedSurveyDate ?? SurveyDate ?? DateTime.Today,
            SurveyorName = SurveyorName,
            SurveyorOrganization = SurveyorOrganization,
            RespondentName = RespondentName,
            RespondentRelation = RespondentRelation,
            ApplicationReason = SelectedApplicationReasonObj?.Key ?? "",
            ApplicationReasonDetail = ApplicationReasonDetail,
            SurveyConclusion = SurveyConclusion,
            SurveyNotes = SurveyNotes
        };
        var surveyResult = await _householdSurveyService.SaveAsync(applicationId, survey, ct);
        if (surveyResult.IsFailure)
        {
            _logger.Error($"入户调查保存失败: {surveyResult.Message}");
            return Result.Failure(
                string.IsNullOrEmpty(surveyResult.ErrorCode) ? ErrorCodes.DB_QUERY_ERROR : surveyResult.ErrorCode,
                $"入户调查保存失败: {surveyResult.Message}");
        }

        return Result.Success();
    }

    /// <summary>
    /// 保存经济明细
    /// </summary>
    private async Task SaveEconomicDetailsAsync(CancellationToken ct)
    {
        // 金融资产：Step3 单对象绑定确保集合有载体行（新建户首次编辑也能落库）
        EnsureFinancialAssetRow();

        var result = await _economicDetailService.SaveAllAsync(_applicationId,
            LaborIncomes.ToList(),
            BusinessIncomes.ToList(),
            PropertyIncomes.ToList(),
            TransferIncomes.ToList(),
            OtherIncomes.ToList(),
            Subsidies.ToList(),
            BreedingIncomes.ToList(),
            RigidExpenditures.ToList(),
            FamilyProperties.ToList(),
            Vehicles.ToList(),
            Machineries.ToList(),
            FinancialAssets.ToList(),
            LandRegistrations.ToList(),
            LandConfirmationGroups.ToList(),
            ct);

        if (result.IsSuccess)
        {
            _logger.LogBusiness("经济明细保存完成");

            // 同步更新 Application 表的收入汇总字段
            await UpdateApplicationIncomeAsync(ct);
        }
        else
        {
            _logger.Error($"经济明细保存失败: {result.Message}");
            result.ThrowIfFailure("经济明细保存");
        }
    }

    /// <summary>
    /// 更新 Application 表的收入汇总字段（失败抛 BusinessException，由外层统一事务回滚；
    /// 此前失败被静默吞掉，会造成明细与汇总不一致）
    /// </summary>
    private async Task UpdateApplicationIncomeAsync(CancellationToken ct)
    {
        var request = new EconomicInfoUpdateRequest
        {
            ApplicationId = _applicationId,
            WageIncome = WorkIncomeTotal,
            BusinessIncome = BusinessIncomeTotal,
            PropertyIncome = PropertyIncomeTotal,
            TransferIncome = TransferIncomeTotal,
            OtherIncome = OtherIncomeTotal,
            SupportIncome = AlimonyIncome,
            RigidExpenditure = RigidExpenditure,
            LandIncome = LandIncomeTotal,
            SubsidyIncome = SubsidyTotal,
            TotalAnnualIncome = TotalAnnualIncome,
            PerCapitaAnnualIncome = PerCapitaAnnualIncome,
            FamilySize = FamilySize,
            // 统一记用户名（原为 App.CurrentUserId?.ToString()，落库成 updated_by='1'，
            // 与主表另两条路径的用户名语义不一致——同字段三套写法并存）
            UpdatedBy = string.IsNullOrEmpty(App.CurrentUserName) ? "System" : App.CurrentUserName
        };

        var updateResult = await _applicationService.UpdateEconomicInfoAsync(request, ct);
        if (!updateResult.IsSuccess)
            _logger.Error($"Application收入汇总更新失败: {updateResult.Message}");
        updateResult.ThrowIfFailure("收入汇总更新");

        _logger.LogBusiness("Application收入汇总已更新",
            ("ApplicationId", _applicationId),
            ("TotalIncome", TotalFamilyIncome),
            ("PerCapitaIncome", PerCapitaIncome));
    }

    /// <summary>
    /// 保存家庭成员（先删除旧的，再重新插入）。
    /// 任一成员保存失败会聚合为一个 BusinessException 抛出，由外层统一事务回滚，
    /// 避免"删了旧成员、只插入了一半新成员"的中间状态被提交。
    /// </summary>
    private async Task<Dictionary<string, long>> SaveFamilyMembersAsync(CancellationToken ct)
    {
        var idCardToNewId = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        // ── 第1步：软删该申请的【非赡养】现有成员（同事务，失败整体回滚，零数据丢失风险）──
        // 赡养行（member_category='Support'）不参与本方法的删/插：其唯一写入方是 SupporterService
        //（2026-11-12 修复：原"全删全插 + SupporterService 复活/差集删"互相对打，每次保存产生
        //  "同刻创建即删除"孤儿行、且有效赡养行在代际间跳变导致赡养费跳变）。
        var deleteResult = await _familyMemberService.DeleteNonSupportByApplicationIdAsync(_applicationId, ct);
        if (deleteResult.IsFailure)
            _logger.Error($"删除旧家庭成员失败: {deleteResult.Message}");
        deleteResult.ThrowIfFailure("删除旧家庭成员");
        if (deleteResult.Value > 0)
            _logger.LogBusiness("已软删旧家庭成员", ("DeletedCount", deleteResult.Value.ToString()));

        // ── 第2步：插入所有新家庭成员（旧记录已删，批插防重复校验自然通过）──
        // 防重复：同批表单内可能携带重复身份证（历史导入脏数据、用户重复录入），
        // 保留首个出现、跳过后续重复并记日志（2026-11 前移：Step2 校验已拦新录入的重复，
        // 此处仅兜底存量脏数据）。
        // 2026-11 性能收口：逐人 AddAsync（每人 COUNT+INSERT，6 口之家 ≈18 条串行 SQL）
        // → AddRangeAsync 多行 VALUES 一次批写（2 条 SQL），id_card→id 映射取自 RETURNING。
        var seenIdCards = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skippedDuplicates = new List<string>();
        var supportSkipped = 0;
        var headSkipped = 0;
        var requests = new List<FamilyMemberCreateRequest>(FamilyMembers.Count);
        foreach (var member in FamilyMembers)
        {
            // 赡养行跳过（2026-11-12）：删/插均由 SupporterService 独占负责，本方法不再触碰——
            // 原全删全插会与其"复活+差集删"对打，产生孤儿行并使赡养费在代际间跳变
            if (member.MemberCategory == MemberCategoryConstants.SUPPORT)
            {
                supportSkipped++;
                continue;
            }

            // 户主行不参与"全删全插"：由 FamilyMemberService.UpsertHouseholdHeadFromApplicationAsync
            // 从主表单向同步（2026-11-19）。否则会把界面加载时的旧快照写回，覆盖主表刚改的户主信息。
            if (member.IsHouseholdHead
                || string.Equals(member.MemberCategory, MemberCategoryConstants.HOUSEHOLD_HEAD, StringComparison.OrdinalIgnoreCase))
            {
                headSkipped++;
                continue;
            }

            if (string.IsNullOrWhiteSpace(member.Name) || string.IsNullOrWhiteSpace(member.IdCard))
                continue;

            var idCard = member.IdCard.Trim();
            if (!seenIdCards.Add(idCard))
            {
                var masked = DataMasker.MaskIdCard(idCard);
                _logger.Info($"跳过重复身份证成员: {DataMasker.MaskName(member.Name)}({masked})");
                skippedDuplicates.Add($"{DataMasker.MaskName(member.Name)}({masked})");
                continue;
            }

            // 共同生活成员的户籍界面本就「共享只读」（显示主申请人户籍），
            // 保存时同步为主申请人的户籍，避免库里残留建档时的旧快照
            if (member.MemberCategory == MemberCategoryConstants.SHARED_LIVING)
            {
                member.HukouProvince = HukouProvince;
                member.HukouCity = HukouCity;
                member.HukouDistrict = HukouDistrict;
                member.HukouTown = HukouTown;
                member.HukouAddress = HukouAddress;
            }

            requests.Add(new FamilyMemberCreateRequest
            {
                ApplicationId = _applicationId,
                Name = member.Name,
                IdCard = member.IdCard,
                Relation = member.RelationshipToHead,
                Gender = member.Gender,
                Age = member.Age,
                Ethnicity = member.Ethnicity,
                Phone = member.Phone,
                HukouType = member.HukouType,
                HukouAddress = member.HukouAddress,
                HomeProvince = member.HomeProvince,
                HomeCity = member.HomeCity,
                HomeDistrict = member.HomeDistrict,
                HomeTown = member.HomeTown,
                HomeVillage = member.HomeVillage,
                HomeAddress = member.HomeAddress,
                HukouProvince = member.HukouProvince,
                HukouCity = member.HukouCity,
                HukouDistrict = member.HukouDistrict,
                HukouTown = member.HukouTown,
                MaritalStatus = member.MaritalStatus,
                EducationLevel = member.EducationLevel,
                PoliticalStatus = member.PoliticalStatus,
                HealthStatus = member.HealthStatus,
                HasSevereIllness = member.IsSevereDisability,
                HasDisability = member.IsDisabled,
                BirthDate = member.BirthDate,
                DisabilityType = member.DisabilityType,
                DisabilityLevel = member.DisabilityLevel,
                DisabilityCertificateNo = member.DisabilityCertificateNo,
                DiseaseCategory = member.DiseaseCategory,
                DiseaseName = member.DiseaseName,
                SecondaryDiseaseName = member.SecondaryDisease,
                DiseaseCode = member.DiseaseCode,
                IsSevereDisease = member.IsSevereDisease,
                MedicalSelfPaid12m = member.MedicalSelfPaid12m,
                IsLaborExempt = member.IsLaborExempt,
                IsHouseholdHead = member.IsHouseholdHead,
                MemberCategory = member.MemberCategory,
                EmploymentStatus = member.EmploymentStatus,
                WorkUnit = member.WorkUnit,
                MainIncomeSource = member.MainIncomeSource,
                AnnualIncome = member.AnnualIncome,
                WorkCapacity = member.WorkCapacity,
                MonthlyIncomeCapacity = member.MonthlyIncomeCapacity,
                FamilySize = member.FamilySize,
                PersonType = member.PersonType,
                AnnualSupportFee = member.AnnualSupportFee,
                MonthlySupportFee = member.MonthlySupportFee,
                SupportMonths = member.SupportMonths,
                IsSupportAbility = member.IsSupportAbility,
            });
        }

        if (skippedDuplicates.Count > 0)
            _logger.LogBusiness("已跳过重复身份证成员", ("Skipped", string.Join("；", skippedDuplicates)));

        var insertResult = await _familyMemberService.AddRangeAsync(requests, ct);
        if (insertResult.IsFailure)
        {
            // 显式失败（§7）：批插整体回滚，绝不静默丢成员
            _logger.Error($"批量保存家庭成员失败: {insertResult.ErrorCode} {insertResult.Message}");
            insertResult.ThrowIfFailure("家庭成员保存");
        }

        foreach (var (idCard, newId) in insertResult.Value)
            idCardToNewId[idCard] = newId;

        _logger.LogBusiness("家庭成员保存完成",
            ("Total", FamilyMembers.Count.ToString()),
            ("Saved", requests.Count.ToString()),
            ("SupportSkipped", supportSkipped.ToString()),
            ("HeadSkipped", headSkipped.ToString()));   // 赡养行由 SupporterService、户主行由 UpsertHouseholdHeadFromApplicationAsync 维护
        return idCardToNewId;
    }

    #endregion
}
