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
using NewCosmos.Services.Utilities;
using NewCosmos.ViewModels.Base;
using NewCosmos.ViewModels.ChangeManagement;
using System.Collections.ObjectModel;
using System.ComponentModel;

using Application = NewCosmos.Models.Entities.Application;

namespace NewCosmos.ViewModels.SocialAssistance;

public partial class ApplicationFormViewModel
{

    #region 验证和保存

    protected override Task<Result> ValidateCurrentStepAsync()
    {
        return Task.FromResult(CurrentStep switch
        {
            1 => ValidateStep1(),
            2 => ValidateStep2(),
            3 => ValidateStep3(),
            4 => ValidateStep4(),
            5 => ValidateStep5(),
            _ => Result.Success()
        });
    }

    private Result ValidateStep1()
    {
        if (string.IsNullOrWhiteSpace(ApplicantName))
            return Result.Failure(ErrorCodes.VALIDATION_FAILED, "申请人姓名不能为空");

        if (string.IsNullOrWhiteSpace(ApplicantIdCard))
            return Result.Failure(ErrorCodes.VALIDATION_FAILED, "申请人身份证号不能为空");

        if (!Helpers.IdCardValidator.IsValid(ApplicantIdCard))
            return Result.Failure(ErrorCodes.INVALID_ID_CARD, "身份证号格式不正确");

        return Result.Success();
    }

    private Result ValidateStep2()
    {
        if (FamilySize < 1)
            return Result.Failure(ErrorCodes.VALIDATION_FAILED, "家庭人数必须大于0");

        // 验证家庭成员
        foreach (var member in FamilyMembers)
        {
            if (string.IsNullOrWhiteSpace(member.Name))
                return Result.Failure(ErrorCodes.VALIDATION_FAILED, "家庭成员姓名不能为空");

            if (string.IsNullOrWhiteSpace(member.IdCard))
                return Result.Failure(ErrorCodes.VALIDATION_FAILED, $"家庭成员 {member.Name} 的身份证号不能为空");

            if (!Helpers.IdCardValidator.IsValid(member.IdCard))
                return Result.Failure(ErrorCodes.INVALID_ID_CARD, $"家庭成员 {member.Name} 的身份证号格式不正确");

            if (string.IsNullOrWhiteSpace(member.RelationshipToHead))
                return Result.Failure(ErrorCodes.VALIDATION_FAILED, $"家庭成员 {member.Name} 的与户主关系不能为空");
        }

        // 身份证查重前移（原静默跳过 = 用户以为保存成功、人数/收入口径对不上）：
        // 同批成员身份证重复时在本步即报错定位，不再留到保存时丢数据。
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var member in FamilyMembers)
            {
                var mid = member.IdCard?.Trim();
                if (string.IsNullOrEmpty(mid)) continue;
                if (!seen.Add(mid))
                    return Result.Failure(ErrorCodes.VALIDATION_FAILED,
                        $"家庭成员 {member.Name} 的身份证号 {DataMasker.MaskIdCard(mid)} 与其他成员重复，请删除重复行或更正身份证号");
            }
        }

        // 免于劳动力判定联动校验：任一成员勾选时，本户须存在重病或重残者（含户主本人）可供其照顾
        if (FamilyMembers.Any(m => m.IsLaborExempt))
        {
            var exemptNames = FamilyMembers.Where(m => m.IsLaborExempt)
                .Select(m => m.Name).ToList();

            // 照顾目标 = 户主本人（重病标记/重度残疾等级）+ 其他成员（重病/重残标记）
            bool headHasSevereCondition =
                IsSevereDisease   // 户主重病
                || (!string.IsNullOrEmpty(SelectedDisabilityTypeKey)
                    && ClassificationConstants.DisabilityLevel.IsSevereForAssistance(
                        SelectedDisabilityLevelKey, SelectedDisabilityTypeKey));  // 户主重度残疾
            var hasCareTarget = headHasSevereCondition
                || FamilyMembers.Any(m =>
                    !m.IsLaborExempt && (m.IsSevereDisease || m.IsSevereDisability));
            if (!hasCareTarget)
            {
                var who = string.Join("、", exemptNames);
                return Result.Failure(ErrorCodes.VALIDATION_FAILED,
                    $"家庭成员 [{who}] 勾选了\"因照顾重病重残亲属免于劳动力判定\"，但本户（含户主本人）未标注任何重病或重残成员，请先在本人或其他成员的健康状况中如实标注");
            }
        }

        return Result.Success();
    }

    private Result ValidateStep3()
    {
        // 验证务工收入
        foreach (var income in LaborIncomes)
        {
            if (income.MonthlyIncome < 0)
                return Result.Failure(ErrorCodes.VALIDATION_FAILED, "务工收入不能为负数");
        }

        // 验证经营收入
        foreach (var income in BusinessIncomes)
        {
            if (income.MonthlyIncome < 0)
                return Result.Failure(ErrorCodes.VALIDATION_FAILED, "经营收入不能为负数");
        }

        // 验证刚性支出（2026-11-19 起必须落户到人：支出人员姓名+身份证必填）
        foreach (var expenditure in RigidExpenditures)
        {
            if (expenditure.Amount < 0)
                return Result.Failure(ErrorCodes.VALIDATION_FAILED, "刚性支出不能为负数");
            if (string.IsNullOrWhiteSpace(expenditure.MemberName) || string.IsNullOrWhiteSpace(expenditure.MemberIdCard))
                return Result.Failure(ErrorCodes.VALIDATION_FAILED, "刚性支出需选择支出人员");
        }

        // 验证土地面积
        if (FamilyLandArea < 0)
            return Result.Failure(ErrorCodes.VALIDATION_FAILED, "家庭土地面积不能为负数");

        return Result.Success();
    }

    private Result ValidateStep4()
    {
        // 验证调查日期
        if (!SurveyDate.HasValue)
            return Result.Failure(ErrorCodes.VALIDATION_FAILED, "请选择调查日期");

        // 入户调查日期避公示：调查晚于公示开始前一工作日 = 打印出来「调查在公示期内」
        var publicityCheck = ValidateSurveyDateAgainstPublicity();
        if (publicityCheck.IsFailure) return publicityCheck;

        // 验证调查员
        if (string.IsNullOrWhiteSpace(SurveyorName))
            return Result.Failure(ErrorCodes.VALIDATION_FAILED, "请填写调查员姓名");

        // 验证申请理由
        if (SelectedApplicationReasonObj == null)
            return Result.Failure(ErrorCodes.VALIDATION_FAILED, "请选择申请理由");

        // 验证申请原因详情
        if (string.IsNullOrWhiteSpace(ApplicationReasonDetail))
            return Result.Failure(ErrorCodes.VALIDATION_FAILED, "请填写申请原因详情");

        return Result.Success();
    }

    /// <summary>
    /// Step4 入户调查日期时序校验——「时间排斥原则」（窗口与档案产出同源，按「申请日期」受理锚点）：
    /// ① 硬校验：调查日不得早于申请日期（否则文书上出现"调查早于建档"的倒挂）；
    /// ② 硬校验：调查日不得晚于今天（不倒填未来。建档晚于当月会议日时 ② 的上限会顺延下月成未来日，
    ///    仅靠上限拦不住未来日期，故单列）；
    /// ③ 硬校验：调查日不得晚于该档 B 线「公示开始前一个工作日」（=会议日）
    ///    （上限取自 BusinessTimelineService.GetPrePublicityWorkday，与 C 线口径一致）——
    ///    入户不得落进公示期、不得晚于会议日（铁律前移：新数据不可能再产生窗口外调查日，
    ///    打印侧 ArchiveAnchorHelper.ResolveBusinessAnchorDate 的周期差护栏只服务存量/豁免数据）。
    /// 窗口锚点 = ArchiveAnchorHelper.ResolveApplicationDate（申请编号内嵌日期→创建→…→今天，受理锚点），
    /// 与档案产出 GetTimelineForApplicationDate 同一口径，否则校验放行的日期打印时仍会落进公示期。
    ///
    /// 豁免①：补全锁定档（调查日=纳入时间，历史补录不可改）；
    /// 豁免②：已存档且本次会话未改动调查日期——存量档原值放行，
    ///         避免历史数据（调查日恰落在当时公示窗口内，或存量倒挂如仲立亮调查 10-08 早于建档）
    ///         一打开就被卡死无法保存。
    /// </summary>
    private Result ValidateSurveyDateAgainstPublicity()
    {
        if (!SurveyDate.HasValue) return Result.Success();
        if (IsSurveyDateLocked) return Result.Success();
        if (_applicationId > 0 && SurveyDate == _loadedSurveyDate) return Result.Success();

        try
        {
            var timeline = _serviceProvider.GetRequiredService<IBusinessTimelineService>();
            // 窗口与下限都按申请日期锚定（新建/草稿 = 今天），与档案产出完全同口径
            var applicationDate = (_applicationDateBase ?? DateTime.Today).Date;
            var bLine = timeline.GetTimelineForApplicationDate(applicationDate, TimelineType.BusinessProcess);

            var surveyDay = SurveyDate.Value.Date;
            if (surveyDay < applicationDate)
                return Result.Failure(ErrorCodes.VALIDATION_FAILED,
                    $"入户调查日期 {surveyDay:yyyy-MM-dd} 不能早于申请日期 {applicationDate:yyyy-MM-dd}（时序倒挂）");

            if (surveyDay > DateTime.Today)
                return Result.Failure(ErrorCodes.VALIDATION_FAILED,
                    $"入户调查日期 {surveyDay:yyyy-MM-dd} 不能晚于今天 {DateTime.Today:yyyy-MM-dd}（不倒填未来）");

            var limit = timeline.GetPrePublicityWorkday(bLine);
            if (surveyDay <= limit) return Result.Success();

            return Result.Failure(ErrorCodes.VALIDATION_FAILED,
                $"入户调查日期 {surveyDay:yyyy-MM-dd} 不能晚于公示开始前一个工作日 {limit:yyyy-MM-dd}"
                + $"（本档案公示期 {bLine.PublicityStartDate:yyyy-MM-dd} 至 {bLine.PublicityEndDate:yyyy-MM-dd}，入户调查须早于公示）");
        }
        catch (Exception ex)
        {
            // 时间轴为纯内存计算，异常属意外；放行并留痕，避免把用户锁死在无法保存的状态
            _logger.Warn($"入户调查日期时序校验异常，本次放行: {ex.Message}");
            return Result.Success();
        }
    }

    private Result ValidateStep5()
    {
        // 强校验：必须已进行分类判定
        if (string.IsNullOrEmpty(ClassificationResult))
            return Result.Failure(ErrorCodes.VALIDATION_FAILED, "请先进行分类判定");

        // 特困供养前置校验前移（原仅 SaveDraftAsync 拦截——用户填完 5 步点提交/保存才被拦，返工重填）：
        // 分类为特困时，照料人与供养方式在本步（判定后）即校验，与保存草稿同一口径。
        if (IsDestituteClassification)
        {
            if (Caregivers.Count == 0)
                return Result.Failure(ErrorCodes.VALIDATION_FAILED,
                    "特困供养需要填写照料人信息，请先在成员信息中添加照料人");
            if (SelectedSupportModeObj == null)
                return Result.Failure(ErrorCodes.VALIDATION_FAILED,
                    "特困供养需要选择供养方式（集中供养或分散供养）");
        }

        // 变更流程模式（复核/家庭修正/编辑家庭信息/成员变更）：必须在本次会话点过 Step5「分类判定」。
        // 分类/保障金只有判定按钮才落库（SaveClassificationResultAsync → UpdateAsync），
        // 跳过判定直接保存会让复核/变更结果丢失（只留变更记录、分类与保障金不落库），
        // 且 ChangeService 的"新旧对比"因缺少判定环节而无法判定是否需停旧建新。
        if (IsChangeMode && !IsClassificationDone)
            return Result.Failure(ErrorCodes.VALIDATION_FAILED,
                "请在 Step5 点击「分类判定」完成本次认定后再保存（变更流程必须以本次判定结果为准）");

        return Result.Success();
    }

    /// <summary>
    /// 保存前全量校验（五步）。
    /// 旧实现只验 Step1+2，而 NavigateToStepCommand 允许自由跳步——Step3（收入/支出非负）、
    /// Step4（入户调查日期时序）可被"跳步后直接保存"绕过。跳步【浏览】不拦，保存必须全量通过。
    /// Step4/Step5 的模式豁免与 ExecuteSaveAsync 同口径（补全模式自有提醒流程、成员变更不重判分类）。
    /// </summary>
    protected override Task<Result> ValidateAllStepsAsync()
    {
        var result = ValidateStep1();
        if (!result.IsSuccess) return Task.FromResult(WithStep(1, result));

        result = ValidateStep2();
        if (!result.IsSuccess) return Task.FromResult(WithStep(2, result));

        result = ValidateStep3();
        if (!result.IsSuccess) return Task.FromResult(WithStep(3, result));

        // 补全模式豁免 Step4（锁定档/历史补录的调查日不在本次补全范围，其自有提醒流程）
        if (!IsCompletionMode)
        {
            result = ValidateStep4();
            if (!result.IsSuccess) return Task.FromResult(WithStep(4, result));
        }

        // 与 ExecuteSaveAsync 同口径：补全/成员变更模式不重判分类
        if (!IsCompletionMode && !IsMemberChangeMode)
        {
            result = ValidateStep5();
            if (!result.IsSuccess) return Task.FromResult(WithStep(5, result));
        }

        return Task.FromResult(Result.Success());
    }

    /// <summary>给校验失败结果补步骤号前缀，让用户知道是哪一步没过（保存是全量校验，失败必须可定位）。</summary>
    private static Result WithStep(int step, Result inner) =>
        Result.Failure(inner.ErrorCode, $"第{step}步未通过：{inner.Message}");

    /// <summary>
    /// 构建 Application 实体对象
    /// </summary>
    private Application BuildApplication(string status)
    {
        return new Application
        {
            Id = _applicationId,
            ApplicationType = ApplicationType,
            ApplicantName = ApplicantName,
            ApplicantIdCard = ApplicantIdCard,
            ApplicantPhone = ApplicantPhone,
            HukouType = HukouType?.Key ?? DefaultValuesConstants.HUKOU_TYPE_KEY,
            Gender = Gender,
            Province = SelectedProvince,
        City = SelectedCity,
            District = SelectedDistrict,
            Town = SelectedTown,
            Community = SelectedVillage,
            Address = Address,
            HukouAddress = HukouAddress,
            HukouCityId = _hukouCityId,
            HukouCountyId = _hukouCountyId,
            HukouTownId = _hukouTownId,
            HukouVillageId = _hukouVillageId,
            BankName = BankName?.Trim() ?? string.Empty,
            BankAccount = BankAccount?.Trim() ?? string.Empty,
            Ethnicity = SelectedEthnicity?.Key ?? DefaultValuesConstants.ETHNICITY_KEY,
            MaritalStatus = SelectedMaritalStatus?.Key ?? DefaultValuesConstants.MARITAL_STATUS_KEY,
            EducationLevel = SelectedEducationLevel?.Key ?? DefaultValuesConstants.EDUCATION_LEVEL_KEY,
            PoliticalStatus = SelectedPoliticalStatus?.Key ?? DefaultValuesConstants.POLITICAL_STATUS_KEY,
            DisabilityCardNo = DisabilityCardNo,
            DisabilityType = SelectedDisabilityTypeObj?.Key ?? "",
            DisabilityLevel = SelectedDisabilityLevelObj?.Key ?? "",
            HealthStatus = SelectedHealthStatusObj?.Key ?? DefaultValuesConstants.HEALTH_STATUS_KEY,
            DiseaseName = SelectedDiseaseCategoryObj?.Key ?? DefaultValuesConstants.DISEASE_CATEGORY_KEY,
            SecondaryDiseaseName = string.IsNullOrWhiteSpace(DiseaseNameText) ? (SelectedDiseaseNameObj?.Key ?? "") : DiseaseNameText,
            DiseaseCode = DiseaseCode ?? "",
            IsSevereDisease = IsSevereDisease,
            MedicalSelfPaid12m = MedicalSelfPaid12m,
            ApplicationReason = SelectedApplicationReasonObj?.Key ?? DefaultValuesConstants.APPLICATION_REASON_KEY,
            ApplicationReasonDetail = ApplicationReasonDetail,
            FamilySize = FamilySize,
            AlimonyFamilySize = AlimonyFamilySize > 0 ? AlimonyFamilySize : null,
            WorkIncomeTotal = WorkIncomeTotal,
            BusinessIncomeTotal = BusinessIncomeTotal,
            PropertyIncomeTotal = PropertyIncomeTotal,
            TransferIncomeTotal = TransferIncomeTotal,
            OtherIncomeTotal = OtherIncomeTotal,
            AlimonyIncome = AlimonyIncome,
            TotalFamilyIncome = TotalFamilyIncome,
            PerCapitaIncome = PerCapitaIncome,
            TotalAnnualIncome = TotalAnnualIncome,
            PerCapitaAnnualIncome = PerCapitaAnnualIncome,
            RigidExpenditure = RigidExpenditure,
            FamilyLandArea = FamilyLandArea,
            SelfFarmedLandArea = SelfFarmedLandArea,
            SubleasedLandArea = SubleasedLandArea,
            ContractedLandArea = ContractedLandArea,
            LandIncomeTotal = LandIncomeTotal,
            SubsidyTotal = SubsidyTotal,
            ClassificationResult = ClassificationResult,
            IsEligible = IsEligible,
            ClassifiedSubsidyType = ClassifiedSubsidyType,
            ClassifiedSubsidyAmount = ClassifiedSubsidyAmount,
            HouseholdMonthlyGuaranteeAmount = GuaranteeAmount,
            CaregiverSubsidyAmount = CaregiverSubsidyAmount,
            TotalGuaranteeAmount = TotalGuaranteeAmount,
            IsInGracePeriod = IsInGracePeriod,
            GracePeriodMonths = IsInGracePeriod ? GracePeriodMonths : null,
            GracePeriodStartDate = GracePeriodStartDate,
            GracePeriodEndDate = GracePeriodEndDate,
            // 变更链上游原分类优先（内存承载，主表列已删）；渐退确认后 VM 属性已有值时用 VM
            OriginalClassificationResult = _originalClassificationContext ?? OriginalClassificationResult,
            OriginalGuaranteeAmount = OriginalGuaranteeAmount,
            CaregiverType = CaregiverType,
            DestituteSupportType = DestituteSupportType,
            SupportInstitutionId = SelectedInstitution?.Id ?? _loadedSupportInstitutionId,
            SupportInstitutionName = SelectedInstitution?.Name ?? string.Empty,
            SupportInstitutionFee = SelectedInstitution?.TotalFee ?? 0,
            // 表单未编辑的主表字段：原样回写，避免保存时被默认值清零
            SupportMode = _loadedSupportMode,
            ConfirmedFamilySize = _loadedConfirmedFamilySize,
            PersonCategoryProtectionTotalAmount = _loadedPersonCategoryProtectionTotalAmount,
            IsSpecialApproval = _loadedIsSpecialApproval,
            SpecialApprovalId = _loadedSpecialApprovalId,
            // 补全模式保存时写回已建档标记（current_step=6），UI 归位5不落库；
            // 变更流程模式（复核/家庭修正/编辑家庭信息/成员变更）UI 步骤被强制归位（3/1/2），
            // 不代表档案真实进度 —— 回写加载时的库中步骤，否则已归档的 step=6 会被冲成 5，
            // 档案从「已完结档案」掉进「已建档未提交」。
            CurrentStep = IsCompletionMode ? 6
                : (IsChangeMode && _loadedCurrentStep > 0) ? _loadedCurrentStep
                : CurrentStep,
            Status = status,
            IsSingleRescue = IsSingleRescueApplication,
            // 审计字段必须记真实操作人（原为硬编码 "System"，致主表成为普通保存唯一留痕却写假值，
            // nc_biz_application_logs 又不记普通保存——历史上 21:41 那次保存完全无法追溯到人）。
            // 注意 App.CurrentUserName 默认是 string.Empty 而非 null，?? 拦不住空串，
            // 须用 IsNullOrEmpty（与本文件 780/1209 行既有正确写法一致）。
            UpdatedBy = string.IsNullOrEmpty(App.CurrentUserName) ? "System" : App.CurrentUserName,
            CreatedBy = OperationMode == FormOperationMode.Create
                ? (string.IsNullOrEmpty(App.CurrentUserName) ? "System" : App.CurrentUserName)
                : null,
            // 乐观并发令牌约定：UpdatedAt 携带"加载时的 updated_at"；
            // default 表示无令牌（UpdateAsync 将跳过并发检查）
            UpdatedAt = _loadedDataUpdatedAt ?? _loadedUpdatedAt ?? default
        };
    }

    /// <summary>
    /// 保存成功后采集申请人本人签名（生物特征留痕，非 CA 认证签名）。
    /// 仅在有有效申请 ID + 身份证号且非查看模式时提示；用户跳过或采集失败一律静默跳过，绝不阻断保存/导航。
    /// 签名 PNG 存入 nc_biz_signatures（businessType=FamilyApplication），文书渲染时经 PrintExecuteService 内嵌。
    /// </summary>
    private async Task PromptApplicantSignatureAsync()
    {
        try
        {
            // 仅手机端（Android）采集签名；PC 端不弹采集（但文书渲染嵌入对两端打印都生效）。
            // 共用 VM 决定了必须在此做平台分流，避免桌面保存时误弹签名框。
            if (Microsoft.Maui.Devices.DeviceInfo.Platform != Microsoft.Maui.Devices.DevicePlatform.Android)
                return;

            if (_applicationId <= 0 || IsViewMode) return;
            if (string.IsNullOrWhiteSpace(ApplicantIdCard)) return;

            var dialog = _serviceProvider.GetRequiredService<IDialogService>();
            var proceed = await dialog.DisplayAlertAsync(
                "采集签名",
                $"是否采集 {ApplicantName} 本人手写签名？\n（签名将嵌入救助文书，可稍后重新采集）",
                "去签名", "暂不");

            if (!proceed) return;

            var png = await Components.SignaturePopupView.ShowAsync($"请 {ApplicantName} 本人签名", traceText: ApplicantName);
            if (png == null || png.Length == 0) return;

            var signatureService = _serviceProvider.GetRequiredService<Services.Domain.Signatures.ISignatureService>();
            var result = await signatureService.SaveSignatureAsync(new Models.Entities.Signature
            {
                SignatureData = png,
                ApplicantIdCard = ApplicantIdCard.Trim(),
                BusinessType = PrintBusinessTypes.FamilyApplication,
                BusinessId = _applicationId,
                SignerName = ApplicantName,
                SignerRole = "本人",
                CreatedBy = App.CurrentUserId.HasValue ? (int?)App.CurrentUserId.Value : null,
                CreatedByName = App.CurrentUserName
            });

            if (result.IsSuccess)
                _logger.LogBusiness("采集申请人签名", ("ApplicationId", _applicationId), ("SignatureId", result.Value));
            else
                await dialog.DisplayAlertAsync("提示", $"签名保存失败：{result.Message}", "确定");
        }
        catch (Exception ex)
        {
            // 签名环节任何异常都不影响主流程
            _logger.Warn($"采集签名异常（已跳过）: {ex.Message}");
        }
    }

    protected override async Task<Result> ExecuteSaveAsync()
    {
        // 查看模式禁止保存
        if (IsViewMode) return Result.Failure(ErrorCodes.VALIDATION_FAILED, "查看模式不可保存");

        // 异地协助不走「提交 → 档案制作」：出口是办结（CompleteRemoteAssistanceCommand），
        // 且提交前的 Step5 分类判定对异地协助不适用——直接拦下，避免误存 DRAFT 覆盖协助状态。
        if (IsRemoteAssistance)
            return Result.Failure(ErrorCodes.VALIDATION_FAILED, "异地协助不走提交归档，请点击「办结」");

        var validation = ValidateStep1();
        if (!validation.IsSuccess) return validation;

        // 提交前强制 Step5 已分类判定（补全/成员变更走各自路径，不在这里拦）。
        // 复核模式必须拦：分类/保障金只有 Step5「分类判定」按钮才落库（SaveClassificationResultAsync），
        // 跳过判定直接保存会让复核结果丢失（只留变更记录、分类与保障金不落库）。
        if (!IsCompletionMode && !IsMemberChangeMode)
        {
            var step5 = ValidateStep5();
            if (!step5.IsSuccess) return step5;
        }

        // 补全模式：保存前提示是否仍有未补全的关键字段（不阻断，仅提醒）
        if (IsCompletionMode)
        {
            var reminder = BuildCompletionReminder();
            if (reminder != null)
            {
                var dialog = _serviceProvider.GetRequiredService<IDialogService>();
                var proceed = await dialog.DisplayAlertAsync("数据补全提醒", reminder, "继续保存", "返回补全");
                if (!proceed) return Result.Failure(ErrorCodes.VALIDATION_FAILED, "用户取消保存，返回继续补全");
            }
        }

        // 经济复核模式：走经济复核专用保存（重新判定 + 记录变更），完成后返回变更页
        // 家庭成员变更模式：走成员变更专用保存（成员增删落库 + 重新判定 + 停旧建新）
        // 家庭信息修正/编辑家庭信息模式走普通保存路径（直接更新原档案，不创建新档案），
        // 但若期间发生了家庭成员增减，则自动接管为成员变更（停旧建新 + 变更记录，见 TryTakeOverMemberChangeAsync）
        if (IsReviewMode)
        {
            return await ExecuteReviewSaveAsync();
        }
        if (IsMemberChangeMode)
        {
            return await ExecuteMemberChangeSaveAsync();
        }

        var memberChangeTakeover = await TryTakeOverMemberChangeAsync();
        if (memberChangeTakeover != null) return memberChangeTakeover;

        await ExecuteAsync(async ct =>
        {

            // 补全模式 / 经济复核（Review）/ 家庭修正/编辑家庭信息模式保存时保留原状态（Approved 等），其他模式按原逻辑保存为草稿
            var saveStatus = (IsCompletionMode || IsReviewMode || IsFamilyCorrectionMode || IsEditFamilyInfoMode)
                ? (string.IsNullOrEmpty(_originalStatus) ? ApplicationStatusCodes.APPROVED : _originalStatus)
                : ApplicationStatusCodes.DRAFT;
            await SaveApplicationInternalAsync(saveStatus, ct);
        }, "保存申请...");

        // 保存失败时不导航（ExecuteAsync 捕获异常后 ErrorMessage 非空）
        if (ErrorMessage != null) return Result.Failure(ErrorCodes.VALIDATION_FAILED, ErrorMessage);

        // 状态闭环：从资产核查任务进入并提交后，受保护/其他非停保分类回写为 '2'（已建档）；
        // 停保类分类（如收入超标）不提前写终态，留待最终归档由 Core 按结果置为 '3'（不予认定）。
        // 失败容忍，不阻断保存流程。
        if (AssetCheckData != null && AssetCheckData.Id > 0 && _applicationId > 0)
        {
            var submitTargetStatus = AssetCheckOutcomeHelper.ResolveSubmitStatus(ClassificationResult);
            if (submitTargetStatus != null)
            {
                try
                {
                    // [CT 豁免] 保存收尾：核查状态闭环回写必须完成，不响应页面离开
                    var statusResult = await _assetVerificationService.UpdateCheckStatusAsync(AssetCheckData.Id, submitTargetStatus, CancellationToken.None);
                    if (statusResult.IsSuccess)
                        _logger.LogBusiness("核查任务状态闭环: 已建档", ("AssetCheckId", AssetCheckData.Id), ("ApplicationId", _applicationId));
                    else
                        _logger.Error($"回写核查状态'{submitTargetStatus}'失败: {statusResult.Message}");
                }
                catch (Exception ex)
                {
                    _logger.Error($"回写核查状态'{submitTargetStatus}'异常: {ex.Message}");
                }
            }
        }

        // 申请/救助文书签名：保存成功后采集申请人本人签名（生物特征留痕，非 CA 认证签名）。
        // 失败或用户跳过均不阻断保存与后续导航。
        await PromptApplicantSignatureAsync();

        // 保存成功后：补全模式返回上一页（变更页），其他模式导航到档案制作页面
        if (_applicationId > 0)
        {
            if (IsCompletionMode)
            {
                // 导入库建档档案补全保存后，标记已补全（此后经济复核进入复核模式，可重新判定分类）
                // [CT 豁免] 保存收尾：补全标记落库必须完成，不响应页面离开
                var markResult = await _applicationService.MarkDataCompletedAsync(_applicationId, CancellationToken.None);
                if (markResult.IsFailure)
                    _logger.Error($"标记数据补全完成失败（下次进入仍会重复提示补全）: {markResult.ErrorCode} {markResult.Message}");
                _logger.LogBusiness("数据补全保存完成，返回变更页", ("ApplicationId", _applicationId));

                // 数据补全并写入数据库后：删除对应的导入库家庭及人员行（防止重复建档/重复导入）
                // [CT 豁免] 保存收尾：删除导入库数据必须完成，不响应页面离开（中断会重新出现重复建档）
                var delResult = await _importedArchiveService.DeleteImportedFamilyByApplicationAsync(_applicationId, CancellationToken.None);
                if (delResult.IsFailure)
                    _logger.Error($"删除导入库家庭失败（存在重复建档风险）: {delResult.ErrorCode} {delResult.Message}");

                var completionPage = Helpers.WindowNavigator.CurrentPage;
                if (completionPage != null)
                    await completionPage.Navigation.PopAsync();
                RestoreWindowTitleFromNavigation();
            }
            else if (IsInGracePeriod)
            {
                // 渐退期未满：提醒原/现保障金，然后进档案制作页（输出文书分类+预勾选，不进整档完成归档）
                await ShowGracePeriodSavedReminderAsync();
            }
            else
            {
                ClearDocumentOutputContext();
                await NavigateToArchiveProductionAsync();
            }
        }

        return Result.Success();
    }

    /// <summary>
    /// 渐退封顶：原有享受额度 > 当前户口类型最低保障额×新家庭人数（不含分类施保）时，
    /// 渐退期内按上限发放；否则继续原额。原额优先取变更链上游档案（户主死亡停旧建新）。
    /// </summary>
    private async Task ApplyGraceCapAsync(decimal priorGuarantee, CancellationToken ct)
    {
        var original = _originalGuaranteeContext
            ?? (OriginalGuaranteeAmount is decimal og && og > 0 ? og : (decimal?)null)
            ?? (priorGuarantee > 0 ? priorGuarantee : (decimal?)null)
            ?? GuaranteeAmount;
        OriginalGuaranteeAmount = original;

        var standard = await GetCachedSubsistenceStandardAsync();
        if (standard <= 0 || FamilySize <= 0)
        {
            GraceGrantAmount = original;
            GuaranteeAmount = original;
            return;
        }

        var cap = standard * FamilySize;
        GraceGrantAmount = original > cap ? cap : original;
        // 渐退期内按原享受额（封顶后）发放，不按本次补差公式重算
        GuaranteeAmount = GraceGrantAmount.Value;

        _logger.LogBusiness("渐退封顶",
            ("原保障金", original),
            ("上限", cap),
            ("应发", GraceGrantAmount),
            ("人数", FamilySize));
    }

    /// <summary>
    /// 保存成功且处于渐退期：提醒月保障金/分类施保的原现值与减发去向，然后预置输出文书上下文并进档案制作页。
    /// 链档案（户主死亡等停旧建新）分类施保行取上游原值 vs 渐退后现值；非链档案无分类施保行。
    /// </summary>
    private async Task ShowGracePeriodSavedReminderAsync()
    {
        var period = GracePeriodEndDate?.ToString("yyyy-MM-dd") ?? "—";
        var original = OriginalGuaranteeAmount ?? 0;
        var current = GraceGrantAmount ?? GuaranteeAmount;
        var reduce = original - current;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"已进入渐退期（{GracePeriodMonths} 个月，至 {period}）");
        sb.AppendLine($"月保障金：原 {original:F2} → 现 {current:F2} 元/月");
        if (reduce > 0)
        {
            sb.AppendLine($"（超过本户口类型上限已封顶，减发 {reduce:F2} 元/月，该减发计入「保障金减发表」月报）");
        }
        else
        {
            sb.AppendLine("（渐退期内按原额发放，月保障金无变化）");
        }

        // 分类施保：链上游原额 vs 渐退后现额（原=现不显示；减发去向一并提示）
        if (_originalClassifiedContext is decimal origClassified)
        {
            var classifiedNow = ClassifiedSubsidyAmount;
            if (origClassified != classifiedNow)
            {
                var classifiedReduce = origClassified - classifiedNow;
                var headName = string.IsNullOrEmpty(_originalHeadNameContext) ? "原户主" : _originalHeadNameContext;
                sb.AppendLine(classifiedReduce > 0
                    ? $"分类施保：原 {origClassified:F2} → 现 {classifiedNow:F2} 元/月（减去原户主{headName}享受的 {classifiedReduce:F2} 元/月）"
                    : $"分类施保：原 {origClassified:F2} → 现 {classifiedNow:F2} 元/月");
                sb.AppendLine("分类施保减发已记入变更记录（分类施保减除），并计入月报「分类施保金减发人员表」。");
            }
            sb.AppendLine($"合计发放：原 {original + origClassified:F2} → 现 {current + classifiedNow:F2} 元/月");
        }
        sb.AppendLine("档案制作须待渐退期满后办理；可先在制作页「档案输出」打印所需文书。");

        var dialog = _serviceProvider.GetRequiredService<IDialogService>();
        await dialog.DisplayAlertAsync("渐退期确认", sb.ToString(), "确定");
        await OpenDocumentProductionAsync();
    }

    /// <summary>
    /// 预置输出文书上下文（OutputCategories/Prefilter/OperationOverride）并进档案制作页。
    /// 用户在制作页点「档案输出」→ Output 按变动分类加载并预勾选。
    /// 预勾选：告知书必选；有人员变动→增减员表；渐退→渐退审批表。
    /// （原「有减发→保障金减少」已删：模板档案_保障金减少 2026-10-16 起不在库，
    ///   减发场景由《档案_变更告知书》"待遇调整"方向承载）
    /// </summary>
    [RelayCommand]
    private async Task ShowGraceDocumentSheetAsync()
    {
        if (_applicationId <= 0) return;
        await OpenDocumentProductionAsync();
    }

    private async Task OpenDocumentProductionAsync()
    {
        try
        {
            IsBusy = true;
            LoadingMessage = "正在准备文书输出...";

            // A1+：出文书前再同步一次——「只出文书不保存」也不带病出单
            if (IsInGracePeriod && GracePeriodMonths > 0)
                await SyncGracePeriodRecordAsync(CancellationToken);

            // 预勾选名单与档案输出的清单过滤同源（ChangeDocumentApplicabilityService 单点口径，
            // 补打中心同用）：告知书必选；渐退→渐退审批表；有人员变动→增减员表。
            // （原「减发→档案_保障金减少」已删：模板不在库，减发由告知书"待遇调整"方向承载）
            var preselect = new List<string> { TemplateDocTypes.ChangeNotice }; // 告知书必选
            var factsResult = await _serviceProvider
                .GetRequiredService<IChangeDocumentApplicabilityService>()
                .GetFactsAsync(_applicationId, ClassificationResult, CancellationToken);
            if (factsResult.IsSuccess)
            {
                var facts = factsResult.Value;
                if (facts.HasActiveGracePeriod)
                    preselect.Add(TemplateDocTypes.GraceApproval);
                if (facts.HasMemberChange)
                    preselect.Add(TemplateDocTypes.MemberChangeTable);
            }
            else
            {
                // 取数失败不阻断：仅保留告知书必选项（与原「取数失败仅少预勾一张」同降级口径）
                _logger.Warn($"变动文书预勾选事实查询失败: ApplicationId={_applicationId}, {factsResult.ErrorCode} {factsResult.Message}");
            }

            ApplyDocumentOutputContext(preselect);
            await NavigateToArchiveProductionAsync();
        }
        catch (Exception ex)
        {
            // 导航失败：清文书模式上下文（ApplyDocumentOutputContext 已写入），防静态残留
            ClearDocumentOutputContext();
            _logger.LogError(ex, "打开文书输出失败");
            await _serviceProvider.GetRequiredService<IDialogService>()
                .DisplayAlertAsync("错误", $"打开文书输出失败: {ex.Message}", "确定");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 写入输出文书上下文（进 Production 前调用；PrepareAndNavigateAsync 不会清这些字段）。
    /// preselectDocTypes = 文档类型清单（TemplateDocTypes，方案B精准定位；原按模板名）。
    /// </summary>
    private void ApplyDocumentOutputContext(IEnumerable<string> preselectDocTypes)
    {
        ClearDocumentOutputContext();
        PrintNavigationData.OutputCategories = Helpers.ArchiveCategoryResolver.DocumentOperationCategories;
        PrintNavigationData.OperationOverride = "人员变更";
        PrintNavigationData.PrefilterDocTypes = preselectDocTypes
            .Distinct(StringComparer.Ordinal).ToArray();
        PrintNavigationData.TemplateDocTypeFilter = null; // 分类+预勾选，非强白名单
    }

    /// <summary>清理输出文书上下文（整档路径进入 Production 前调用）</summary>
    private void ClearDocumentOutputContext()
    {
        PrintNavigationData.OutputCategories = null;
        PrintNavigationData.OperationOverride = null;
        PrintNavigationData.PrefilterDocTypes = null;
        PrintNavigationData.TemplateDocTypeFilter = null;
    }

    /// <summary>
    /// 装配打印字段并进入档案输出页（保留：强白名单旁路，成员变更等若需直出仍可用）。
    /// 渐退/Step5 已改为 OpenDocumentProductionAsync → Production → Output。
    /// </summary>
    private async Task OpenDocumentOutputAsync(IReadOnlyList<string> docTypes, long applicationId)
    {
        if (applicationId <= 0 || docTypes == null || docTypes.Count == 0)
        {
            await _serviceProvider.GetRequiredService<IDialogService>()
                .DisplayAlertAsync("错误", "文书直出参数无效", "确定");
            return;
        }

        await _documentBuildGate.WaitAsync(CancellationToken);
        try
        {
            IsBusy = true;
            LoadingMessage = "正在装配文书字段...";

            // ArchiveProductionViewModel 为 Transient 且 BuildPrintDataAsync 使用实例内部字段状态（不可并发）——
            // 每次调用 DI 解析局部实例 + 静态 SemaphoreSlim 串行
            var production = _serviceProvider.GetRequiredService<ViewModels.ArchiveManagement.ArchiveProductionViewModel>();
            var printData = await production.BuildPrintDataAsync(applicationId);
            if (printData == null)
                throw new InvalidOperationException("文书字段装配失败，请确认档案数据完整");

            // 先清文书模式上下文（OutputCategories/OperationOverride/Prefilter 残留会污染白名单的候选分类集），下方再写 TemplateDocTypeFilter
            PrintNavigationData.ClearDocumentMode();
            PrintNavigationData.BusinessType = string.IsNullOrEmpty(printData.BusinessType)
                ? "FamilyApplication"
                : printData.BusinessType;
            PrintNavigationData.BusinessId = printData.BusinessId ?? applicationId;
            PrintNavigationData.Classification = printData.Classification;
            PrintNavigationData.FieldData = new Dictionary<string, string>(printData.FieldData, StringComparer.Ordinal);
            PrintNavigationData.TableData = printData.TableData?.ToList() ?? new();
            PrintNavigationData.SupporterTableData = printData.SupporterTableData;
            // 近亲属备案对数据：与档案制作页导航同口径显式携带（文书直出两表"每对一页"用）
            PrintNavigationData.NearRelativePairs = printData.NearRelativePairs;
            PrintNavigationData.Status = ApplicationStatus ?? string.Empty;
            PrintNavigationData.TemplateDocTypeFilter = docTypes.ToArray();

            _logger.Info($"文书直出: ApplicationId={applicationId}, 文档类型={string.Join("|", docTypes)}");

            await NavigateToPageAsync<Pages.ArchiveManagement.ArchiveOutputPage>();
        }
        catch (Exception ex)
        {
            // 导航失败时清 PII，避免驻留
            PrintNavigationData.Clear();
            _logger.LogError(ex, "文书直出打开档案输出页失败");
            await _serviceProvider.GetRequiredService<IDialogService>()
                .DisplayAlertAsync("错误", $"打开文书输出失败: {ex.Message}", "确定");
        }
        finally
        {
            _documentBuildGate.Release();
            IsBusy = false;
        }
    }

    /// <summary>
    /// 渐退超限减发：补写 change_type=FundChange（old&gt;new、同分类），供月报保障金减发表捕获。
    /// 幂等：同户同额已存在则跳过；本会话已写过也跳过。
    /// </summary>
    private async Task RecordGraceCapFundChangeAsync(decimal oldAmount, decimal newAmount, CancellationToken ct)
    {
        if (_graceFundChangeRecorded) return;

        try
        {
            var result = await _changeService.CreateGraceCapFundChangeAsync(
                _applicationId,
                ClassificationResult ?? string.Empty,
                OriginalClassificationResult ?? ClassificationResult ?? string.Empty,
                oldAmount,
                newAmount,
                ct);
            if (result.IsSuccess)
            {
                _graceFundChangeRecorded = true;
                _logger.LogBusiness("渐退超限减发已记入FundChange",
                    ("ApplicationId", _applicationId),
                    ("原保障金", oldAmount),
                    ("现保障金", newAmount));
            }
            else
            {
                _logger.Warn($"渐退超限FundChange写入失败: {result.Message}");
            }
        }
        catch (Exception ex)
        {
            _logger.Error($"渐退超限FundChange写入异常: {ex.Message}");
        }
    }

    /// <summary>
    /// 补全模式下检查是否仍有未补全的关键字段，返回提醒文案；全部补全返回 null
    /// </summary>
    private string? BuildCompletionReminder()
    {
        var missing = new List<string>();

        // 户主基本信息（值为空才算未补全，导入库已带出的默认值不算缺失）
        if (SelectedEthnicity == null || string.IsNullOrWhiteSpace(SelectedEthnicity.Key))
            missing.Add("民族");
        if (SelectedHealthStatusObj == null || string.IsNullOrWhiteSpace(SelectedHealthStatusObj.Key))
            missing.Add("健康状况");

        // 经济分项（务工收入代表）
        if (WorkIncomeTotal <= 0 && BusinessIncomeTotal <= 0 && TransferIncomeTotal <= 0 && OtherIncomeTotal <= 0)
            missing.Add("经济分项收入");

        // 地区（乡镇/社区）
        if (string.IsNullOrWhiteSpace(SelectedTown) || string.IsNullOrWhiteSpace(SelectedVillage))
            missing.Add("地区（乡镇/村）");

        if (missing.Count == 0) return null;

        return $"以下关键信息尚未补全：{string.Join("、", missing)}。\n\n可点击「返回补全」继续完善，或「继续保存」暂时保留当前数据。";
    }

    /// <summary>
    /// 经济复核专用保存：构建复核上下文 → 执行重新判定并记录变更 → 返回变更页
    /// </summary>
    private async Task<Result> ExecuteReviewSaveAsync()
    {
        // 复核原因必填
        if (string.IsNullOrWhiteSpace(ApplicationReasonDetail))
        {
            await _serviceProvider.GetRequiredService<IDialogService>()
                .DisplayAlertAsync("提示", "请填写复核原因", "确定");
            return Result.Failure(ErrorCodes.VALIDATION_FAILED, "复核原因不能为空");
        }

        try
        {
            IsBusy = true;
            LoadingMessage = "经济状况复核中...";

            var workingDraftId = _workingDraftId;
            var targetApplicationId = _reviewSourceApplicationId > 0 ? _reviewSourceApplicationId : _applicationId;

            _logger.LogBusiness("开始经济状况复核", ("ApplicationId", targetApplicationId));

            // ── 覆写前旧值：优先用向导入口固化的复核前快照 ──
            // 步骤保存/Step5 判定落库在进入本方法前已把新数据写回本档，此时再读库
            // 拿到的"旧值"已是覆写后值（Before 快照 / old_per_capita_income 失真）。
            // 入口快照缺失（未走加载路径的异常场景）才回退保存时读库（历史行为），并记 Warn。
            Application? oldSnapshot = _entryApplicationSnapshot;
            if (oldSnapshot == null)
            {
                var oldSnapshotResult = await _applicationService.GetByIdAsync(targetApplicationId, CancellationToken);
                if (oldSnapshotResult.HasValue)
                {
                    oldSnapshot = oldSnapshotResult.Value;
                }
                else
                {
                    _logger.Warn($"经济复核-覆写前旧值捕获失败: {oldSnapshotResult.Message}");
                }
            }

            // 经济复核模式下 Step3 经济明细 / Step4 调查表可编辑，先持久化用户修改（复核为草稿，旧档不改），
            // 再执行分类重新判定；否则 Step4 调查内容会被静默丢弃。
            try
            {
                await SaveHouseholdSurveyAsync(CancellationToken);
                await SaveEconomicDetailsAsync(CancellationToken);
            }
            catch (Exception ex)
            {
                _logger.Error($"经济复核-保存经济明细/调查表失败: {ex.Message}");
                await _serviceProvider.GetRequiredService<IDialogService>()
                    .DisplayAlertAsync("提示", $"经济明细/调查表保存失败：{ex.Message}", "确定");
                return Result.Failure(ErrorCodes.DB_QUERY_ERROR, $"经济明细/调查表保存失败：{ex.Message}");
            }

            // 复核工作新档与旧档业务字段差异判定：有差异必须停旧建新（原地定稿草稿）。
            var draftDiffers = false;
            if (workingDraftId > 0 && oldSnapshot != null)
            {
                var draftRowResult = await _applicationService.GetByIdAsync(workingDraftId, CancellationToken);
                if (draftRowResult.HasValue)
                {
                    var draftRow = draftRowResult.Value;
                    draftDiffers =
                        draftRow.ClassificationResult != oldSnapshot.ClassificationResult
                        || draftRow.IsEligible != oldSnapshot.IsEligible
                        || draftRow.TotalGuaranteeAmount != oldSnapshot.TotalGuaranteeAmount
                        || draftRow.HouseholdMonthlyGuaranteeAmount != oldSnapshot.HouseholdMonthlyGuaranteeAmount
                        || draftRow.ClassifiedSubsidyAmount != oldSnapshot.ClassifiedSubsidyAmount
                        || draftRow.FamilySize != oldSnapshot.FamilySize
                        || draftRow.TotalAnnualIncome != oldSnapshot.TotalAnnualIncome
                        || draftRow.TotalFamilyIncome != oldSnapshot.TotalFamilyIncome
                        || draftRow.PerCapitaAnnualIncome != oldSnapshot.PerCapitaAnnualIncome
                        || draftRow.PerCapitaIncome != oldSnapshot.PerCapitaIncome
                        || draftRow.RigidExpenditure != oldSnapshot.RigidExpenditure
                        || draftRow.WorkIncomeTotal != oldSnapshot.WorkIncomeTotal
                        || draftRow.BusinessIncomeTotal != oldSnapshot.BusinessIncomeTotal
                        || draftRow.PropertyIncomeTotal != oldSnapshot.PropertyIncomeTotal
                        || draftRow.TransferIncomeTotal != oldSnapshot.TransferIncomeTotal
                        || draftRow.OtherIncomeTotal != oldSnapshot.OtherIncomeTotal
                        || draftRow.AlimonyIncome != oldSnapshot.AlimonyIncome
                        || draftRow.LandIncomeTotal != oldSnapshot.LandIncomeTotal
                        || draftRow.SubsidyTotal != oldSnapshot.SubsidyTotal;

                    // 复核模式 Step4 调查表也可编辑：调查表相对旧档有差异同样视为业务数据差异。
                    var oldSurvey = await _householdSurveyService.GetByApplicationIdAsync(targetApplicationId, CancellationToken);
                    var draftSurvey = await _householdSurveyService.GetByApplicationIdAsync(workingDraftId, CancellationToken);
                    if (oldSurvey.IsSuccess && draftSurvey.IsSuccess)
                    {
                        var os = oldSurvey.Value;
                        var ds = draftSurvey.Value;
                        if ((os is null) != (ds is null))
                        {
                            draftDiffers = true;
                        }
                        else if (os is not null && ds is not null
                            && (os.SurveyDate != ds.SurveyDate
                                || !string.Equals(os.SurveyorName, ds.SurveyorName, StringComparison.Ordinal)
                                || !string.Equals(os.SurveyorOrganization, ds.SurveyorOrganization, StringComparison.Ordinal)
                                || !string.Equals(os.RespondentName, ds.RespondentName, StringComparison.Ordinal)
                                || !string.Equals(os.RespondentRelation, ds.RespondentRelation, StringComparison.Ordinal)
                                || !string.Equals(os.ApplicationReason, ds.ApplicationReason, StringComparison.Ordinal)
                                || !string.Equals(os.ApplicationReasonDetail, ds.ApplicationReasonDetail, StringComparison.Ordinal)
                                || !string.Equals(os.SurveyConclusion, ds.SurveyConclusion, StringComparison.Ordinal)
                                || !string.Equals(os.SurveyNotes, ds.SurveyNotes, StringComparison.Ordinal)))
                        {
                            draftDiffers = true;
                        }
                    }
                }
            }

            var changeService = _changeService;
            var context = new EconomicReviewContext
            {
                ApplicationId = targetApplicationId,
                WorkingDraftId = workingDraftId,
                ForceRebuild = draftDiffers,
                NewTotalFamilyIncome = TotalFamilyIncome,
                NewPerCapitaIncome = PerCapitaIncome,
                NewTotalAnnualIncome = TotalAnnualIncome,
                NewPerCapitaAnnualIncome = PerCapitaAnnualIncome,
                NewRigidExpenditure = RigidExpenditure,
                NewFamilySize = FamilySize,
                ReviewReason = ApplicationReasonDetail,
                OperatorName = string.IsNullOrEmpty(App.CurrentUserName) ? "System" : App.CurrentUserName,
                IsFamilyCorrection = IsFamilyCorrectionMode,
                // 覆写前捕获的真旧值（未捕获到为 null，ChangeService 回退读库）
                OldFamilySize = oldSnapshot?.FamilySize,
                OldTotalFamilyIncome = oldSnapshot?.TotalFamilyIncome,
                OldTotalAnnualIncome = oldSnapshot?.TotalAnnualIncome,
                OldPerCapitaIncome = oldSnapshot?.PerCapitaIncome,
                OldRigidExpenditure = oldSnapshot?.RigidExpenditure,
                // 分类/保障金用加载时刻的 _loaded*（与入口快照同一时刻捕获，口径一致；
                // Step5 判定落库会覆写 classification_result/total_guarantee_amount，读库会恒判"无变化"）
                OldClassification = _loadedClassification,
                OldIsEligible = _entryApplicationSnapshot?.IsEligible,
                OldGuaranteeAmount = _loadedTotalGuaranteeAmount,
                // 年值与年人均：停旧建新后回写旧档历史快照（RestoreSourceArchiveAsync）
                OldPerCapitaAnnualIncome = _entryApplicationSnapshot?.PerCapitaAnnualIncome,
                // 保障金变更登记口径旧值（户月保障金，不含分类施保/照料费）：Step5 覆写前捕获
                OldHouseholdMonthlyGuaranteeAmount = _loadedHouseholdMonthlyGuaranteeAmount,
                OldClassifiedSubsidyAmount = _loadedClassifiedSubsidyAmount,
                OldCaregiverSubsidyAmount = _loadedCaregiverSubsidyAmount,
                OldComponents = oldSnapshot == null ? null : new IncomeComponentValues
                {
                    WorkIncomeTotal = oldSnapshot.WorkIncomeTotal,
                    BusinessIncomeTotal = oldSnapshot.BusinessIncomeTotal,
                    PropertyIncomeTotal = oldSnapshot.PropertyIncomeTotal,
                    TransferIncomeTotal = oldSnapshot.TransferIncomeTotal,
                    OtherIncomeTotal = oldSnapshot.OtherIncomeTotal,
                    RigidExpenditure = oldSnapshot.RigidExpenditure,
                    AlimonyIncome = oldSnapshot.AlimonyIncome,
                    LandIncomeTotal = oldSnapshot.LandIncomeTotal,
                    SubsidyTotal = oldSnapshot.SubsidyTotal
                }
            };

            var result = await changeService.ExecuteEconomicReviewAsync(context, CancellationToken);
            if (result.IsFailure || !result.IsSuccess)
            {
                ErrorMessage = result.Message ?? "经济状况复核失败";
                await _serviceProvider.GetRequiredService<IDialogService>()
                    .DisplayAlertAsync("提示", ErrorMessage, "确定");
                return Result.Failure(result.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR, ErrorMessage);
            }

            // 复核完成后返回变更页，出口三选一：整套档案 / 仅出文书（渐退减发）/ 保持整档
            _logger.LogBusiness("经济状况复核完成",
                ("ApplicationId", targetApplicationId),
                ("OldClassification", result.Value.OldClassification),
                ("NewClassification", result.Value.NewClassification),
                ("OldAmount", result.Value.OldGuaranteeAmount),
                ("NewAmount", result.Value.NewGuaranteeAmount));

            var reviewPage = Helpers.WindowNavigator.CurrentPage;
            if (reviewPage != null)
                await reviewPage.Navigation.PopAsync();

            // 未生成新档案（保障金额/分类/停保三项均未变化）：提示后停在变更页，不进档案制作
            if (!result.Value.Rebuilt)
            {
                await _serviceProvider.GetRequiredService<IDialogService>()
                    .DisplayAlertAsync("提示", "复核完成，保障金额无变化，未生成新档案", "确定");
                return Result.Success();
            }

            // 渐退/超限减发 → 仅出文书（档案制作+输出，预勾选）；否则保持整档 ArchiveProduction
            var hasGraceReduce = IsInGracePeriod
                || (OriginalGuaranteeAmount is decimal ro && GraceGrantAmount is decimal rg && ro > rg);
            if (hasGraceReduce)
            {
                // 预勾选：告知书必选 + 渐退审批表（原「保障金减少」项已删：模板不在库，
                // 减发场景由《档案_变更告知书》"待遇调整"方向承载）
                var docs = new List<string> { TemplateDocTypes.ChangeNotice };
                if (IsInGracePeriod)
                    docs.Add(TemplateDocTypes.GraceApproval);
                try
                {
                    ApplyDocumentOutputContext(docs);
                    // 档案ID 必须用停旧建新后的新档：走到此处 result.Value.Rebuilt 必为 true（上方已拦未建新档），
                    // 而 _applicationId 仍是被复核的旧档（已 Stopped）。原传旧档致文书取旧档数据、
                    // 归档也作用于旧档，新档全程未被处理（与成员变更/户主变更传 NewApplicationId 对齐）。
                    // 第二个参数 = 变更前旧档ID（停保告知书判定用）。
                    await NavigateToPageAsync<Pages.ArchiveManagement.ArchiveProductionPage, ApplicationReviewArchiveParameter>(
                        new ApplicationReviewArchiveParameter(result.Value.NewApplicationId, targetApplicationId, "经济复核"));
                }
                catch (Exception navEx)
                {
                    _logger.Error($"导航到渐退文书输出失败: {navEx.Message}");
                }
                return Result.Success();
            }

            try
            {
                ClearDocumentOutputContext();
                // 参数先于 Push 注入，替代原"Push 后 InitializeFromApplicationReviewAsync"时序
                // 档案ID 同上用停旧建新后的新档（Rebuilt=true 必成立），第二参数为旧档ID
                await NavigateToPageAsync<Pages.ArchiveManagement.ArchiveProductionPage, ApplicationReviewArchiveParameter>(
                    new ApplicationReviewArchiveParameter(result.Value.NewApplicationId, targetApplicationId, "经济复核"));
            }
            catch (Exception navEx)
            {
                _logger.Error($"导航到经济复核档案输出失败: {navEx.Message}\n{navEx.StackTrace}");
            }

            return Result.Success();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            await _serviceProvider.GetRequiredService<IDialogService>()
                .DisplayAlertAsync("提示", $"经济状况复核失败：{ex.Message}", "确定");
            return Result.FromException(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 普通保存路径的成员变更自动接管：
    /// 当前成员名单相对表单加载快照存在增员/减员时，合成默认登记理由后转入 ExecuteMemberChangeSaveAsync
    /// （重新判定 + 停旧建新 + 变更记录），避免成员被原地覆盖而旧档案未停、无变更记录可查。
    /// 无成员增减或不满足接管条件时返回 null，调用方继续走原普通保存路径。
    ///
    /// 【检测口径】与 ExecuteMemberChangeSaveAsync 的增/减员判定同源——按身份证集合比对
    /// （增员=当前名单中加载快照没有的；减员=加载快照中当前名单没有的），不在别处另写第二套。
    /// 仅判定名册增减；既有成员的属性修改（婚姻/健康状况等）不接管，否则任何小改动都会造出新档案。
    ///
    /// 【理由合成】自动接管场景下用户未经过逐人登记弹窗，统一以 AUTO/"家庭成员变更" 合成，
    /// Remark 标注来源以便事后审计区分人工登记与自动接管；变更原因为空时同样给默认值。
    /// </summary>
    private async Task<Result?> TryTakeOverMemberChangeAsync()
    {
        // 仅已进入保障的档案才允许停旧建新：草稿/异地协助/已提交没有旧档案可停
        //（状态机 Draft→Stopped 非法，StopAsync 会拒绝），成员增减属于普通编辑、原地保存。
        // 原实现只判"有加载基准"，导致草稿保存后再点提交时把新增成员误判为增员并弹
        //"停止旧档案并建立新档案"（2026-12 邹吉伦实测）。与 Web 服务端守卫同口径。
        // 无可比对基准时同样不接管：新档/补全模式下加载快照为空，放行会把全部成员误判为"增员"。
        if (_applicationId <= 0
            || !MemberChangeTakeoverPolicy.IsAllowed(
                ApplicationStatus, IsCompletionMode, _loadedMemberEntities.Count > 0))
            return null;

        var loadedIdCardSet = new HashSet<string>(
            _loadedMembersByIdCard.Keys, StringComparer.OrdinalIgnoreCase);

        var currentMembers = FamilyMembers
            .Where(m => !string.IsNullOrWhiteSpace(m.IdCard))
            .GroupBy(m => m.IdCard!.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var addedMembers = currentMembers.Values
            .Where(m => !loadedIdCardSet.Contains(m.IdCard!.Trim()))
            .ToList();
        var removedMembers = _loadedMemberEntities
            .Where(m => !string.IsNullOrWhiteSpace(m.IdCard)
                && !currentMembers.ContainsKey(m.IdCard!.Trim()))
            .ToList();

        // 身份类型变更：同一身份证仍在册、但 member_category 变了。
        // UI 无身份类型编辑控件，实际路径是"在共同生活成员里删掉 → 在赡养抚养扶养里用同一身份证重新新增"，
        // 此时身份证集合前后一致，只比对增减会完全漏掉（旧档案不停、无变更记录）。
        // 只遍历当前在册成员，新成员/被删成员天然不会重复计数。
        var categoryChangedMembers = currentMembers.Values
            .Where(m => _loadedMemberCategoryByIdCard.TryGetValue(m.IdCard!.Trim(), out var oldCategory)
                && !string.Equals(
                    MemberCategoryHelper.Normalize(m.MemberCategory, m.IsApplicant, m.RelationshipToHead),
                    oldCategory, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (addedMembers.Count == 0 && removedMembers.Count == 0 && categoryChangedMembers.Count == 0)
            return null;

        // 合成默认登记理由（增员登记 + 减员登记两处都用，避免下游逐人登记必填校验拦截）
        var autoReason = new MemberChangeReasonResult(
            "AUTO", "家庭成员变更", DateTime.Today,
            "普通保存检测到家庭成员增减，系统自动转入成员变更流程");

        foreach (var m in addedMembers)
        {
            if (!_addedMemberReasons.ContainsKey(m)) _addedMemberReasons[m] = autoReason;
        }
        foreach (var m in removedMembers)
        {
            if (!_removedMemberEntries.Any(e => ReferenceEquals(e.Member, m)))
                _removedMemberEntries.Add((m, autoReason));
        }

        // 变更原因为 ExecuteMemberChangeSaveAsync 首道必填校验，为空时给默认值
        if (string.IsNullOrWhiteSpace(ApplicationReasonDetail))
            ApplicationReasonDetail = "家庭成员变更";

        // 只报有变化的项：纯身份类型变更时"新增 0 人、减少 0 人"会让人困惑
        var changeParts = new List<string>();
        if (addedMembers.Count > 0) changeParts.Add($"新增 {addedMembers.Count} 人");
        if (removedMembers.Count > 0) changeParts.Add($"减少 {removedMembers.Count} 人");
        if (categoryChangedMembers.Count > 0)
        {
            var transitions = categoryChangedMembers.Select(m =>
                $"{m.Name}（{MemberCategoryHelper.ToDisplay(_loadedMemberCategoryByIdCard[m.IdCard!.Trim()])}"
                + $"→{MemberCategoryHelper.ToDisplay(m.MemberCategory)}）");
            changeParts.Add($"身份类型变更 {categoryChangedMembers.Count} 人：{string.Join("、", transitions)}");
        }

        var dialog = _serviceProvider.GetRequiredService<IDialogService>();
        var proceed = await dialog.DisplayAlertAsync("家庭成员变更",
            $"检测到家庭成员变化（{string.Join("、", changeParts)}）。"
            + "\n该操作将停止旧档案并建立新档案，是否继续？", "继续", "取消");
        if (!proceed)
            return Result.Failure(ErrorCodes.VALIDATION_FAILED, "已取消：普通档案未保存");

        _logger.LogBusiness("普通保存自动接管为家庭成员变更",
            ("ApplicationId", _applicationId),
            ("AddedCount", addedMembers.Count),
            ("RemovedCount", removedMembers.Count),
            ("CategoryChangedCount", categoryChangedMembers.Count));

        return await ExecuteMemberChangeSaveAsync();
    }

    /// <summary>
    /// 家庭成员变更专用保存：成员增删/赡养人/经济明细落库 → 重新判定并停旧建新 → 返回变更页并进入档案输出。
    /// 成员、赡养人、经济明细与变更服务共用同一环境事务：任一步失败整体回滚，
    /// 避免"成员已改、分类未重算"的中间状态入库。
    /// </summary>
    private async Task<Result> ExecuteMemberChangeSaveAsync()
    {
        // 变更原因必填：家庭成员变更模式取独立「本次变更原因」；自动接管沿用原因详情/默认值
        if (IsMemberChangeMode)
        {
            if (string.IsNullOrWhiteSpace(MemberChangeReason))
            {
                await _serviceProvider.GetRequiredService<IDialogService>()
                    .DisplayAlertAsync("提示", "请填写本次变更原因", "确定");
                return Result.Failure(ErrorCodes.VALIDATION_FAILED, "变更原因不能为空");
            }
        }
        else if (string.IsNullOrWhiteSpace(ApplicationReasonDetail))
        {
            await _serviceProvider.GetRequiredService<IDialogService>()
                .DisplayAlertAsync("提示", "请填写变更原因（入户调查步骤的\"原因详情\"）", "确定");
            return Result.Failure(ErrorCodes.VALIDATION_FAILED, "变更原因不能为空");
        }

        IsBusy = true;
        LoadingMessage = "家庭成员变更处理中...";

        try
        {
            _logger.LogBusiness("开始家庭成员变更", ("ApplicationId", _applicationId));

            // 强制重新计算收入，确保汇总字段是最新的
            RecalculateIncome();

            // 变更类型与摘要：加载时名单 vs 当前名单（增员/减员/既有增又有减）
            var loadedIdCardSet = new HashSet<string>(_loadedMembersByIdCard.Keys, StringComparer.OrdinalIgnoreCase);
            var currentMembers = FamilyMembers
                .Where(m => !string.IsNullOrWhiteSpace(m.IdCard))
                .GroupBy(m => m.IdCard.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var addedMembers = currentMembers.Values
                .Where(m => !loadedIdCardSet.Contains(m.IdCard!.Trim()))
                .ToList();
            // 减员以登记记录为准（身份证被重新加回的不算减员）
            var removedEntries = _removedMemberEntries
                .Where(e => !string.IsNullOrWhiteSpace(e.Member.IdCard)
                    && !currentMembers.ContainsKey(e.Member.IdCard.Trim()))
                .ToList();

            // 成员身份类型变更：同一身份证仍在册、但 member_category 变了
            //（UI 无身份类型编辑控件，实际路径是删掉后按另一身份用同一身份证重新新增）。
            // 刻意独立成列、不并入 addedMembers/removedEntries：
            //   · blankAdded 用 ReferenceEqualityComparer 判新增，重加的成员是新对象会被误判为"未填全的新增行"
            //   · missingReason 会把共同生活成员身份强制要求逐人登记理由，而本路径没有弹窗入口，会直接卡死
            var categoryChangeEntries = new List<(FamilyMember Member, string OldCategory, string NewCategory)>();
            foreach (var m in currentMembers.Values)
            {
                if (string.IsNullOrWhiteSpace(m.IdCard)) continue;
                if (!_loadedMemberCategoryByIdCard.TryGetValue(m.IdCard.Trim(), out var oldCategory)) continue;

                var newCategory = MemberCategoryHelper.Normalize(m.MemberCategory, m.IsApplicant, m.RelationshipToHead);
                if (!string.Equals(newCategory, oldCategory, StringComparison.OrdinalIgnoreCase))
                    categoryChangeEntries.Add((m, oldCategory, newCategory));
            }

            // 补充设计：减员原因登记为「人员死亡」的成员不允许再以新身份加回本户
            // （否则会出现“已死亡但仍在新名册”的脏数据，且身份变更明细不再触发死亡记录联动）。
            var deathCategoryChange = categoryChangeEntries.FirstOrDefault(c =>
                _removedMemberEntries.Any(e =>
                    !string.IsNullOrWhiteSpace(e.Member.IdCard)
                    && string.Equals(e.Member.IdCard.Trim(), (c.Member.IdCard ?? string.Empty).Trim(),
                        StringComparison.OrdinalIgnoreCase)
                    && MemberChangeReasonConstants.IsDeath(e.Reason.ReasonCode)));
            if (deathCategoryChange.Member is not null)
            {
                await _serviceProvider.GetRequiredService<IDialogService>()
                    .DisplayAlertAsync("提示",
                        $"成员 {deathCategoryChange.Member.Name} 的减员原因为人员死亡，不能以新身份重新加入家庭成员",
                        "确定");
                return Result.Failure(ErrorCodes.VALIDATION_FAILED, "死亡减员成员不能以新身份重新加入");
            }

            // 新增行必须填全姓名/身份证号：否则会被保存静默跳过，增员登记与人数都会丢
            var blankAdded = FamilyMembers
                .Where(m => !_loadedMemberEntities.Contains(m, ReferenceEqualityComparer.Instance))
                .Where(m => string.IsNullOrWhiteSpace(m.Name) || string.IsNullOrWhiteSpace(m.IdCard))
                .ToList();
            if (blankAdded.Count > 0)
            {
                await _serviceProvider.GetRequiredService<IDialogService>()
                    .DisplayAlertAsync("提示", $"有 {blankAdded.Count} 名新增成员未填写姓名或身份证号，请补全后再提交", "确定");
                return Result.Failure(ErrorCodes.VALIDATION_FAILED, "新增成员信息不完整");
            }

            // 增员/减员必须逐人登记原因（弹窗登记；此处兜底校验，防止旁路修改列表）。
            // 赡养/抚养/扶养（SUPPORT）成员不构成增员事由，不登记理由（豁免）；
            // 共同生活成员增员与所有减员仍强制登记
            var missingReason = addedMembers
                .Where(m => m.MemberCategory != MemberCategoryConstants.SUPPORT && !_addedMemberReasons.ContainsKey(m))
                .Select(m => m.Name).ToList();
            missingReason.AddRange(removedEntries.Where(e => e.Reason == null).Select(e => e.Member.Name));
            if (missingReason.Count > 0)
            {
                await _serviceProvider.GetRequiredService<IDialogService>()
                    .DisplayAlertAsync("提示", $"以下成员缺少变更原因登记：{string.Join("、", missingReason)}", "确定");
                return Result.Failure(ErrorCodes.VALIDATION_FAILED, "成员变更原因未登记");
            }

            var changeType = addedMembers.Count > 0 && removedEntries.Count == 0
                ? DictionaryConstants.ChangeType.MEMBER_ADD
                : removedEntries.Count > 0 && addedMembers.Count == 0
                    ? DictionaryConstants.ChangeType.MEMBER_REMOVE
                    : DictionaryConstants.ChangeType.MEMBER_MODIFY;
            var summaryParts = new List<string>();
            if (addedMembers.Count > 0)
            {
                // 赡养/抚养/扶养成员无登记理由，只拼姓名，不拼空括号
                summaryParts.Add($"新增 {string.Join("、", addedMembers.Select(m =>
                    _addedMemberReasons.TryGetValue(m, out var r) ? $"{m.Name}（{r.ReasonName}）" : m.Name))}");
            }
            if (removedEntries.Count > 0)
            {
                summaryParts.Add($"减员 {string.Join("、", removedEntries.Select(e => $"{e.Member.Name}（{e.Reason.ReasonName}）"))}");
            }
            if (categoryChangeEntries.Count > 0)
            {
                // 身份类型变更同样合成 AUTO 理由（该路径无逐人登记弹窗），方向信息写在备注里
                summaryParts.Add($"身份变更 {string.Join("、", categoryChangeEntries.Select(c =>
                    $"{c.Member.Name}（{MemberCategoryHelper.ToDisplay(c.OldCategory)}"
                    + $"→{MemberCategoryHelper.ToDisplay(c.NewCategory)}）"))}");
            }
            var changeSummary = string.Join("；", summaryParts);

            // 无增员/减员/身份类型变更不允许提交：否则会无意义地停旧建新
            if (addedMembers.Count == 0 && removedEntries.Count == 0 && categoryChangeEntries.Count == 0)
            {
                await _serviceProvider.GetRequiredService<IDialogService>()
                    .DisplayAlertAsync("提示", "未检测到家庭成员变化（增员、减员或身份类型变更），无需执行成员变更", "确定");
                return Result.Failure(ErrorCodes.VALIDATION_FAILED, "未检测到家庭成员变化");
            }

            // 逐人变更明细（快照 + nc_biz_change_details；死亡减员联动死亡记录）
            var changeEntries = new List<MemberChangeEntry>();
            changeEntries.AddRange(addedMembers.Select(m =>
            {
                // 赡养/抚养/扶养成员无登记理由：ReasonCode/ReasonName 留空，EventDate 记当天
                _addedMemberReasons.TryGetValue(m, out var r);
                return new MemberChangeEntry
                {
                    Direction = DictionaryConstants.ChangeType.MEMBER_ADD,
                    MemberId = m.Id,
                    Name = m.Name ?? string.Empty,
                    IdCard = m.IdCard ?? string.Empty,
                    RelationshipToHead = m.RelationshipToHead ?? string.Empty,
                    MemberCategory = m.MemberCategory ?? string.Empty,
                    ReasonCode = r?.ReasonCode ?? string.Empty,
                    ReasonName = r?.ReasonName ?? string.Empty,
                    EventDate = r?.EventDate ?? DateTime.Today,
                    EventTime = r?.EventTime,
                    Remark = r?.Remark ?? string.Empty
                };
            }));
            changeEntries.AddRange(removedEntries.Select(e => new MemberChangeEntry
            {
                Direction = DictionaryConstants.ChangeType.MEMBER_REMOVE,
                MemberId = e.Member.Id,
                Name = e.Member.Name ?? string.Empty,
                IdCard = e.Member.IdCard ?? string.Empty,
                RelationshipToHead = e.Member.RelationshipToHead ?? string.Empty,
                MemberCategory = e.Member.MemberCategory ?? string.Empty,
                ReasonCode = e.Reason.ReasonCode,
                ReasonName = e.Reason.ReasonName,
                EventDate = e.Reason.EventDate,
                EventTime = e.Reason.EventTime,
                Remark = e.Reason.Remark
            }));

            // 身份类型变更明细：拆成"减旧身份 + 增新身份"两条。
            // Direction 契约只允许 MemberAdd/MemberRemove——DeathAndQueries 把任何非 MemberAdd 的
            // field_name 一律当作减员，若直接塞 MemberModify 会被误读成退出；
            // 记录级 change_type 仍自然落成 MemberModify（上方三元表达式的兜底分支）。
            // ReasonCode 固定 AUTO：IsDeath("AUTO")=false，不会误触发死亡减员联动写死亡记录。
            if (categoryChangeEntries.Count > 0)
            {
                foreach (var c in categoryChangeEntries)
                {
                    // 补充设计：保留用户在删除原身份时登记的逐人原因；自动接管（无人工登记）才回退 AUTO。
                    var registered = _removedMemberEntries
                        .Where(e => !string.IsNullOrWhiteSpace(e.Member.IdCard)
                            && string.Equals(e.Member.IdCard.Trim(), (c.Member.IdCard ?? string.Empty).Trim(),
                                StringComparison.OrdinalIgnoreCase))
                        .Select(e => e.Reason)
                        .FirstOrDefault(r => !string.Equals(r.ReasonCode, "AUTO", StringComparison.OrdinalIgnoreCase));
                    var reasonCode = registered?.ReasonCode ?? "AUTO";
                    var reasonName = registered?.ReasonName ?? "家庭成员变更";
                    var reasonDate = registered?.EventDate ?? DateTime.Today;

                    var transition = $"身份类型变更：{MemberCategoryHelper.ToDisplay(c.OldCategory)}"
                        + $"→{MemberCategoryHelper.ToDisplay(c.NewCategory)}";
                    changeEntries.Add(new MemberChangeEntry
                    {
                        Direction = DictionaryConstants.ChangeType.MEMBER_REMOVE,
                        MemberId = c.Member.Id,
                        Name = c.Member.Name ?? string.Empty,
                        IdCard = c.Member.IdCard ?? string.Empty,
                        RelationshipToHead = c.Member.RelationshipToHead ?? string.Empty,
                        MemberCategory = c.OldCategory,
                        ReasonCode = reasonCode,
                        ReasonName = reasonName,
                        EventDate = reasonDate,
                        Remark = transition + "（旧身份）"
                    });
                    changeEntries.Add(new MemberChangeEntry
                    {
                        Direction = DictionaryConstants.ChangeType.MEMBER_ADD,
                        MemberId = c.Member.Id,
                        Name = c.Member.Name ?? string.Empty,
                        IdCard = c.Member.IdCard ?? string.Empty,
                        RelationshipToHead = c.Member.RelationshipToHead ?? string.Empty,
                        MemberCategory = c.NewCategory,
                        ReasonCode = reasonCode,
                        ReasonName = reasonName,
                        EventDate = reasonDate,
                        Remark = transition + "（新身份）"
                    });
                }
            }

            ChangeResult? changeValue = null;
            var changeResult = await _applicationService.ExecuteInTransactionForResultAsync(async transactionCt =>
            {
                // 补充设计：乐观并发——入口加载后旧档被他人/其他入口改动则拒绝，防并发重复停旧建新。
                if (_loadedUpdatedAt is { } expectedUpdatedAt)
                {
                    var latestResult = await _applicationService.GetByIdAsync(_applicationId, transactionCt);
                    if (latestResult.HasValue
                        && latestResult.Value.UpdatedAt != default
                        && latestResult.Value.UpdatedAt != expectedUpdatedAt)
                    {
                        ErrorMessage = "档案已被他人修改，请刷新后重新办理";
                        return Result.Failure(ErrorCodes.VALIDATION_FAILED, ErrorMessage);
                    }
                }

                // 工作草稿模式：成员/赡养人/经济明细只写独立 Draft 草稿，旧档关联表全程不改；
                // 定稿由 Core 原地转正草稿并停旧档。
                var sourceApplicationId = _applicationId;
                var draftLookup = await _changeService.FindWorkingDraftAsync(
                    sourceApplicationId, ChainTypeConstants.MEMBER_CHANGE, transactionCt);
                if (draftLookup.IsFailure)
                {
                    ErrorMessage = draftLookup.Message ?? "查询成员变更工作新档失败";
                    return Result.Failure(draftLookup.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR, ErrorMessage);
                }
                long draftId;
                if (draftLookup.Value is > 0)
                {
                    draftId = draftLookup.Value.Value;
                }
                else
                {
                    var draftCreated = await _changeService.CreateWorkingDraftAsync(
                        sourceApplicationId, ChainTypeConstants.MEMBER_CHANGE,
                        string.IsNullOrEmpty(App.CurrentUserName) ? "System" : App.CurrentUserName,
                        transactionCt);
                    if (draftCreated.IsFailure)
                    {
                        ErrorMessage = draftCreated.Message ?? "创建成员变更工作新档失败";
                        return Result.Failure(draftCreated.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR, ErrorMessage);
                    }
                    draftId = draftCreated.Value;
                }

                // 旧档成员 ID → 草稿成员 ID（按身份证）：UI 成员/赡养人/经济明细改指草稿行，
                // 避免旧 ID 在草稿保存时匹配不到草稿行而被误删或丢数据。
                var sourceMembersForMap = await _familyMemberService.GetByApplicationIdAsync(sourceApplicationId, transactionCt);
                var draftMembersForMap = await _familyMemberService.GetByApplicationIdAsync(draftId, transactionCt);
                if (sourceMembersForMap.IsFailure || draftMembersForMap.IsFailure)
                {
                    ErrorMessage = "读取成员名册失败";
                    return Result.Failure(ErrorCodes.DB_QUERY_ERROR, ErrorMessage);
                }
                var draftIdByCard = (draftMembersForMap.Value ?? new List<FamilyMember>())
                    .Where(m => !string.IsNullOrWhiteSpace(m.IdCard))
                    .GroupBy(m => m.IdCard.Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);
                var oldMemberIdToDraftId = new Dictionary<long, long>();
                foreach (var oldMember in sourceMembersForMap.Value ?? new List<FamilyMember>())
                {
                    var card = (oldMember.IdCard ?? string.Empty).Trim();
                    if (card.Length > 0 && draftIdByCard.TryGetValue(card, out var mappedDraftId))
                        oldMemberIdToDraftId[oldMember.Id] = mappedDraftId;
                }
                long RemapMemberId(long oldId)
                    => oldId > 0 && oldMemberIdToDraftId.TryGetValue(oldId, out var mapped) ? mapped : oldId;
                foreach (var member in FamilyMembers)
                    if (member.Id > 0) member.Id = RemapMemberId(member.Id);
                foreach (var supporter in Supporters)
                    if (supporter.Id > 0) supporter.Id = RemapMemberId(supporter.Id);
                foreach (var item in LaborIncomes) item.MemberId = RemapMemberId(item.MemberId);
                foreach (var item in BusinessIncomes) item.MemberId = RemapMemberId(item.MemberId);
                foreach (var item in PropertyIncomes) item.MemberId = RemapMemberId(item.MemberId);
                foreach (var item in TransferIncomes) item.MemberId = RemapMemberId(item.MemberId);
                foreach (var item in RigidExpenditures) item.MemberId = RemapMemberId(item.MemberId);
                foreach (var item in FamilyProperties) item.MemberId = RemapMemberId(item.MemberId);
                foreach (var item in Vehicles) item.MemberId = RemapMemberId(item.MemberId);
                foreach (var item in Machineries) item.MemberId = RemapMemberId(item.MemberId);

                // 1) Step3/Step4 表单字段落到工作草稿（旧档全程不动，定稿后由新档继承）：
                //    · 主表 application_reason / application_reason_detail / alimony_family_size
                //      （计赡养费人口必须先落草稿：下方 ExecuteMemberChangeAsync 重新认定时会从草稿读年费乘数）
                //    · 入户调查表（调查员/机构/日期/申请理由/原因详情/结论/备注）
                var draftFieldsResult = await _applicationService.UpdateDraftFormFieldsAsync(
                    draftId,
                    SelectedApplicationReasonObj?.Key ?? DefaultValuesConstants.APPLICATION_REASON_KEY,
                    ApplicationReasonDetail,
                    AlimonyFamilySize > 0 ? AlimonyFamilySize : null,
                    transactionCt);
                if (draftFieldsResult.IsFailure)
                {
                    ErrorMessage = draftFieldsResult.Message ?? "保存成员变更表单字段失败";
                    return Result.Failure(draftFieldsResult.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR, ErrorMessage);
                }

                var draftSurveyResult = await SaveHouseholdSurveyForApplicationAsync(draftId, transactionCt);
                if (draftSurveyResult.IsFailure)
                {
                    ErrorMessage = draftSurveyResult.Message ?? "保存成员变更入户调查失败";
                    return Result.Failure(draftSurveyResult.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR, ErrorMessage);
                }

                // 2) 成员增删/赡养人/经济明细落库（只写工作草稿，同一环境事务，失败整体回滚）
                _applicationId = draftId;
                try
                {
                    await MergeSupportMembersIntoSupportersAsync();
                    var memberIdCardToNewId = await SaveFamilyMembersAsync(transactionCt);
                    await SaveSupportersAsync(memberIdCardToNewId, transactionCt);
                    await SaveEconomicDetailsAsync(transactionCt);
                }
                finally
                {
                    _applicationId = sourceApplicationId;
                }

                // 2) 重新判定分类 + 原地定稿草稿并停旧档 + 变更记录（含逐人明细/死亡减员联动）
                // 旧值口径统一为“接管时库内当前旧档状态”（PC/Web 一致），不使用页面初次加载的旧快照。
                var oldCurrentResult = await _applicationService.GetByIdAsync(sourceApplicationId, transactionCt);
                if (!oldCurrentResult.HasValue)
                {
                    ErrorMessage = "读取旧档案当前状态失败";
                    return Result.Failure(ErrorCodes.APPLICATION_NOT_FOUND, ErrorMessage);
                }
                var oldCurrent = oldCurrentResult.Value;
                var context = new MemberChangeContext
                {
                    ApplicationId = sourceApplicationId,
                    WorkingDraftId = draftId,
                    ChangeType = changeType,
                    ChangeSummary = changeSummary,
                    ChangeReason = IsMemberChangeMode ? MemberChangeReason.Trim() : ApplicationReasonDetail,
                    OldFamilySize = oldCurrent.FamilySize,
                    OldClassification = oldCurrent.ClassificationResult,
                    OldIsEligible = oldCurrent.IsEligible,
                    OldGuaranteeAmount = oldCurrent.TotalGuaranteeAmount,
                    OldHouseholdMonthlyGuaranteeAmount = oldCurrent.HouseholdMonthlyGuaranteeAmount,
                    OldClassifiedSubsidyAmount = oldCurrent.ClassifiedSubsidyAmount,
                    OldCaregiverSubsidyAmount = oldCurrent.CaregiverSubsidyAmount,
                    OldTotalFamilyIncome = oldCurrent.TotalFamilyIncome,
                    OldPerCapitaIncome = oldCurrent.PerCapitaIncome,
                    OldRigidExpenditure = oldCurrent.RigidExpenditure,
                    OldTotalAnnualIncome = oldCurrent.TotalAnnualIncome,
                    OldPerCapitaAnnualIncome = oldCurrent.PerCapitaAnnualIncome,
                    OldComponents = new IncomeComponentValues
                    {
                        WorkIncomeTotal = oldCurrent.WorkIncomeTotal,
                        BusinessIncomeTotal = oldCurrent.BusinessIncomeTotal,
                        PropertyIncomeTotal = oldCurrent.PropertyIncomeTotal,
                        TransferIncomeTotal = oldCurrent.TransferIncomeTotal,
                        OtherIncomeTotal = oldCurrent.OtherIncomeTotal,
                        RigidExpenditure = oldCurrent.RigidExpenditure,
                        AlimonyIncome = oldCurrent.AlimonyIncome,
                        LandIncomeTotal = oldCurrent.LandIncomeTotal,
                        SubsidyTotal = oldCurrent.SubsidyTotal
                    },
                    NewTotalFamilyIncome = TotalFamilyIncome,
                    NewPerCapitaIncome = PerCapitaIncome,
                    NewTotalAnnualIncome = TotalAnnualIncome,
                    NewPerCapitaAnnualIncome = PerCapitaAnnualIncome,
                    NewRigidExpenditure = RigidExpenditure,
                    NewFamilySize = FamilySize,
                    Entries = changeEntries,
                    OperatorName = string.IsNullOrEmpty(App.CurrentUserName) ? "System" : App.CurrentUserName
                };

                var result = await _changeService.ExecuteMemberChangeAsync(context, transactionCt);
                if (result.IsFailure || !result.IsSuccess)
                {
                    ErrorMessage = result.Message ?? "家庭成员变更失败";
                    return Result.Failure(result.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR, ErrorMessage);
                }

                changeValue = result.Value;
                return Result.Success();
            }, CancellationToken);

            if (changeResult.IsFailure)
            {
                await _serviceProvider.GetRequiredService<IDialogService>()
                    .DisplayAlertAsync("提示", ErrorMessage ?? "家庭成员变更失败", "确定");
                return changeResult;
            }

            _logger.LogBusiness("家庭成员变更完成",
                ("ApplicationId", _applicationId),
                ("ChangeType", changeType),
                ("OldClassification", changeValue!.OldClassification),
                ("NewClassification", changeValue.NewClassification),
                ("NewApplicationId", changeValue.NewApplicationId));

            // 返回变更页后直接进档案产出页（整档模式）。
            // 原「整套档案 / 仅出文书 / 稍后再说」三选一已合并为单一出口：
            //  · 停旧建新的新档必须归档才算收尾——旧档已 Stopped，新档若不归档，本户就没有任何在保档案；
            //  · 而「仅出文书」会设 OutputCategories/OperationOverride/PrefilterTemplateNames，
            //    触发 ArchiveOutputViewModel 的 IsDocumentMode=true →「完成归档」按钮被隐藏、
            //    CompleteAsync 入口直接 return，新档永远无法从这条路径归档（该绑定本是为渐退草稿设的护栏，
            //    成员变更复用同一上下文时被误伤）；
            //  ·「稍后再说」则新档留在列表里无人认领。
            // 合并后走整档模式（三个字段皆空 → IsDocumentMode=false），归档能力天然可用，无需新增开关。
            // 退路：用户随时可直接返回、不点归档；CompleteAsync 自带护栏（须先生成文件 + 二次确认）。
            var navigationPage = Helpers.WindowNavigator.CurrentPage;
            if (navigationPage != null)
                await navigationPage.Navigation.PopAsync();

            ClearDocumentOutputContext();
            try
            {
                // 第二个参数 = 变更前旧档ID（停保告知书判定用）
                await NavigateToPageAsync<Pages.ArchiveManagement.ArchiveProductionPage, ApplicationReviewArchiveParameter>(
                    new ApplicationReviewArchiveParameter(changeValue.NewApplicationId, _applicationId, "成员变更"));
            }
            catch (Exception navEx)
            {
                _logger.Error($"导航到家庭成员变更档案输出失败: {navEx.Message}\n{navEx.StackTrace}");
            }

            return Result.Success();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            await _serviceProvider.GetRequiredService<IDialogService>()
                .DisplayAlertAsync("提示", $"家庭成员变更失败：{ex.Message}", "确定");
            return Result.FromException(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    protected override async Task OnCancelAsync()
    {
        _logger.LogBusiness("取消编辑申请");
        await Task.CompletedTask;
    }

    #endregion

    #region 放弃申请

    /// <summary>
    /// 放弃申请：五步表单第一步原本没有任何退出途径（上一步在首步隐藏），
    /// 此命令提供带确认的放弃入口——确认后直接返回上一页，不保存已录入内容。
    /// </summary>
    [RelayCommand]
    private async Task AbandonAsync()
    {
        var dialog = _serviceProvider.GetRequiredService<IDialogService>();
        var confirm = await dialog.DisplayAlertAsync(
            "放弃申请",
            "确定要放弃本次操作吗？\n已录入但未保存的信息将会丢失。",
            "放弃并返回", "继续填写");
        if (!confirm)
            return;

        await GoBackAsync();
    }

    #endregion
}
