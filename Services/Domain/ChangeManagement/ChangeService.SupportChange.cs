using System.Text.Json;
using NewCosmos.Constants;
using NewCosmos.Helpers;
using NewCosmos.Models.Entities;
using NewCosmos.Models.Results;
using NewCosmos.Services.Database;
using NewCosmos.Services.Domain.SocialAssistance;

namespace NewCosmos.Services.Domain.ChangeManagement;

using ApplicationEntity = NewCosmos.Models.Entities.Application;

/// <summary>特困人员变更供养方式/变更供养机构上下文。</summary>
public class DestituteSupportChangeContext
{
    public long ApplicationId { get; set; }
    public string NewSupportType { get; set; } = string.Empty;
    public long? NewInstitutionId { get; set; }
    public string ChangeReason { get; set; } = string.Empty;
    public DateTime ApprovalDate { get; set; } = DateTime.Today;
    public string OperatorName { get; set; } = string.Empty;

    /// <summary>变更页提交的自理能力评估（可空：沿用原档案已有评估；跨方式变更必须已有或本次提交）。</summary>
    public CapabilityAssessment? Assessment { get; set; }
}

/// <summary>特困人员变更供养方式/变更供养机构记录（新档打印取数）。</summary>
public class DestituteSupportChangeRecord
{
    public long Id { get; set; }
    public long ChangeId { get; set; }
    public long OldApplicationId { get; set; }
    public long NewApplicationId { get; set; }
    public string? OldSupportType { get; set; }
    public string? NewSupportType { get; set; }
    public long? OldInstitutionId { get; set; }
    public string? OldInstitutionName { get; set; }
    public long? NewInstitutionId { get; set; }
    public string? NewInstitutionName { get; set; }
    public string ChangeDirection { get; set; } = string.Empty;
    public string ChangeReason { get; set; } = string.Empty;
    public DateTime ApprovalDate { get; set; }
    public long? CapabilityAssessmentId { get; set; }
}

public partial class ChangeService
{
    /// <inheritdoc />
    public async Task<Result<DestituteSupportChangeRecord?>> GetDestituteSupportChangeAsync(
        long newApplicationId, CancellationToken ct = default)
    {
        const string sql = @"SELECT id, change_id, old_application_id, new_application_id,
                old_support_type, new_support_type, old_institution_id, old_institution_name,
                new_institution_id, new_institution_name, change_direction, change_reason,
                approval_date, capability_assessment_id
            FROM nc_biz_destitute_support_changes
            WHERE new_application_id = $1
            ORDER BY id DESC LIMIT 1";
        var res = await _db.QuerySingleAsync<DestituteSupportChangeRecord>(sql, ct, newApplicationId);
        if (res.IsFailure)
            return Result.Failure<DestituteSupportChangeRecord?>(
                res.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR, res.Message ?? "查询变更供养机构记录失败");
        return Result.Success<DestituteSupportChangeRecord?>(res.Value);
    }

    /// <summary>
    /// 特困人员变更供养方式/变更供养机构：停旧建新 + 复制成员/经济/照料人/能力评估 + 重算分类与金额 +
    /// 写变更记录与结构化变更表 + 复制申请人签名。旧档 Stopped，新档 Draft 待归档输出审批表/评估报告/协议。
    /// </summary>
    public async Task<Result<ChangeResult>> ExecuteDestituteSupportChangeAsync(
        DestituteSupportChangeContext context, CancellationToken ct = default)
    {
        LogInfo("执行特困人员变更供养方式（停旧建新）");

        await using var tx = await _db.BeginTransactionScopeAsync(ct);
        try
        {
            // 1. 读取并校验旧档
            var appResult = await _db.QuerySingleAsync<ApplicationEntity>(
                $"SELECT {ApplicationColumns.Full} FROM nc_biz_applications WHERE id = $1 AND deleted_at IS NULL",
                ct, context.ApplicationId);
            if (appResult.IsFailure || appResult.Value is null)
                return Result.Failure<ChangeResult>(ErrorCodes.APPLICATION_NOT_FOUND, "申请档案不存在");
            var oldApp = appResult.Value;

            if (string.Equals(oldApp.Status, ApplicationStatusCodes.STOPPED, StringComparison.OrdinalIgnoreCase))
                return Result.Failure<ChangeResult>(ErrorCodes.VALIDATION_FAILED, "该档案已停保，不能办理变更供养机构");
            if (!string.Equals(oldApp.Status, ApplicationStatusCodes.APPROVED, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(oldApp.Status, ApplicationStatusCodes.COMPLETED, StringComparison.OrdinalIgnoreCase))
                return Result.Failure<ChangeResult>(ErrorCodes.VALIDATION_FAILED, "仅已审批在保的特困人员档案可以变更供养机构");
            if (!ClassificationConstants.IsCodeDestitute(oldApp.ClassificationResult ?? string.Empty))
                return Result.Failure<ChangeResult>(ErrorCodes.VALIDATION_FAILED, "仅特困供养人员可以办理变更供养机构");

            var newMode = DestituteSupportChangeHelper.NormalizeMode(context.NewSupportType);
            if (newMode.Length == 0)
                return Result.Failure<ChangeResult>(ErrorCodes.VALIDATION_FAILED, "供养方式无效，只能选择集中供养或分散供养");

            var oldMode = DestituteSupportChangeHelper.NormalizeMode(oldApp.DestituteSupportType);
            if (oldMode.Length == 0) oldMode = DestituteSupportChangeHelper.NormalizeMode(oldApp.SupportMode);
            if (oldMode.Length == 0)
            {
                oldMode = (oldApp.ClassificationResult ?? string.Empty).Contains("Centralized", StringComparison.OrdinalIgnoreCase)
                    ? ClassificationConstants.SupportMode.CENTRALIZED
                    : ClassificationConstants.SupportMode.SCATTERED;
            }

            var oldInstitutionId = oldApp.SupportInstitutionId > 0 ? oldApp.SupportInstitutionId : 0;
            var newInstitutionId = newMode == ClassificationConstants.SupportMode.CENTRALIZED
                ? (context.NewInstitutionId ?? 0)
                : 0;
            if (context.NewInstitutionId is < 0)
                return Result.Failure<ChangeResult>(ErrorCodes.VALIDATION_FAILED, "供养机构ID无效");

            var direction = DestituteSupportChangeHelper.ResolveDirection(oldMode, newMode, oldInstitutionId, newInstitutionId);
            if (direction.Length == 0)
                return Result.Failure<ChangeResult>(ErrorCodes.VALIDATION_FAILED, "供养方式及供养机构未发生变化");

            if (string.IsNullOrWhiteSpace(context.ChangeReason))
                return Result.Failure<ChangeResult>(ErrorCodes.VALIDATION_FAILED, "请填写特困供养方式转变原因");

            // 2. 目标集中供养：机构必须存在且为特困供养机构
            var newInstitutionName = string.Empty;
            if (newMode == ClassificationConstants.SupportMode.CENTRALIZED)
            {
                if (newInstitutionId <= 0)
                    return Result.Failure<ChangeResult>(ErrorCodes.VALIDATION_FAILED, "集中供养必须选择供养机构");
                var instRes = await _db.QuerySingleAsync<string>(
                    "SELECT name FROM nc_sys_organizations WHERE id = $1 AND is_special_care_institution = TRUE",
                    ct, newInstitutionId);
                if (instRes.IsFailure || string.IsNullOrWhiteSpace(instRes.Value))
                    return Result.Failure<ChangeResult>(ErrorCodes.VALIDATION_FAILED, "所选机构不是有效的特困供养机构");
                newInstitutionName = instRes.Value!.Trim();
            }

            var oldInstitutionName = string.Empty;
            if (oldInstitutionId > 0)
            {
                var oldInstRes = await _db.QuerySingleAsync<string>(
                    "SELECT name FROM nc_sys_organizations WHERE id = $1", ct, oldInstitutionId);
                if (oldInstRes.IsSuccess && !string.IsNullOrWhiteSpace(oldInstRes.Value))
                    oldInstitutionName = oldInstRes.Value!.Trim();
            }

            // 3. 目标分散供养：必须有照料人（分散协议/照料护理费依赖）
            if (newMode == ClassificationConstants.SupportMode.SCATTERED)
            {
                var caregiverCountRes = await _db.ExecuteScalarAsync<long>(
                    "SELECT COUNT(*) FROM nc_biz_caregivers WHERE application_id = $1 AND deleted_at IS NULL",
                    ct, context.ApplicationId);
                if (caregiverCountRes.IsFailure)
                    return Result.Failure<ChangeResult>(caregiverCountRes.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                        caregiverCountRes.Message ?? "查询照料人失败");
                if (caregiverCountRes.Value <= 0)
                    return Result.Failure<ChangeResult>(ErrorCodes.VALIDATION_FAILED,
                        "转为分散供养前请先补全照料人信息（档案补全）");
            }

            // 4. 跨方式方向：必须有自理能力评估（原档已有或本次提交）
            var requiresAssessment = DestituteSupportChangeHelper.RequiresAssessmentReport(direction);
            if (requiresAssessment)
            {
                var existingAssessmentRes = await _db.QuerySingleAsync<CapabilityAssessment>(
                    "SELECT " + WideTableColumns.CapabilityAssessmentsColumns +
                    " FROM nc_biz_capability_assessments WHERE application_id = $1 AND deleted_at IS NULL " +
                    "ORDER BY created_at DESC LIMIT 1", ct, context.ApplicationId);
                if (existingAssessmentRes.IsFailure)
                    return Result.Failure<ChangeResult>(existingAssessmentRes.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                        existingAssessmentRes.Message ?? "查询能力评估失败");
                if (existingAssessmentRes.Value is null && context.Assessment is null)
                    return Result.Failure<ChangeResult>(ErrorCodes.VALIDATION_FAILED,
                        "分散供养与集中供养互转前，请先完成生活自理能力评估（档案补全）");
            }

            // 5. 停旧建新（内部复制成员/经济/入户调查/照料人/能力评估）
            var rebuildResult = await StopAndRebuildAsync(
                context.ApplicationId,
                DictionaryConstants.ChangeType.DESTITUTE_SUPPORT_CHANGE,
                ChainTypeConstants.SUPPORT_CHANGE,
                $"变更供养机构：{DestituteSupportChangeHelper.ModeName(oldMode)} -> {DestituteSupportChangeHelper.ModeName(newMode)}",
                context.OperatorName,
                ct: ct);
            if (rebuildResult.IsFailure)
                return Result.Failure<ChangeResult>(rebuildResult.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                    rebuildResult.Message ?? "变更供养机构停旧建新失败");

            var newApplicationId = rebuildResult.Value.NewApplicationId;

            // 6. 新档写回新供养方式/机构
            var updateSupportRes = await _db.ExecuteNonQueryAsync(
                @"UPDATE nc_biz_applications SET
                    destitute_support_type = $1, support_mode = $1, support_institution_id = $2::integer, updated_at = NOW()
                  WHERE id = $3",
                ct, newMode, newInstitutionId, newApplicationId);
            if (updateSupportRes.IsFailure)
                return Result.Failure<ChangeResult>(updateSupportRes.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                    updateSupportRes.Message ?? "更新新档案供养方式失败");

            // 7. 若本次提交评估（或跨方式），写入新档评估记录
            long? assessmentId = null;
            if (context.Assessment is not null)
            {
                var a = context.Assessment;
                a.Eating = a.Eating == 1 ? 1 : 0;
                a.Dressing = a.Dressing == 1 ? 1 : 0;
                a.GettingInOutOfBed = a.GettingInOutOfBed == 1 ? 1 : 0;
                a.UsingToilet = a.UsingToilet == 1 ? 1 : 0;
                a.IndoorWalking = a.IndoorWalking == 1 ? 1 : 0;
                a.Bathing = a.Bathing == 1 ? 1 : 0;
                var assessmentDate = a.AssessmentDate == default ? context.ApprovalDate.Date : a.AssessmentDate.Date;
                var assessorName = string.IsNullOrWhiteSpace(a.AssessorName) ? context.OperatorName : a.AssessorName.Trim();
                var delRes = await _db.ExecuteNonQueryAsync(
                    "DELETE FROM nc_biz_capability_assessments WHERE application_id = $1", ct, newApplicationId);
                if (delRes.IsFailure)
                    return Result.Failure<ChangeResult>(delRes.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                        delRes.Message ?? "重置新档能力评估失败");
                var insRes = await _db.ExecuteScalarAsync<long?>(
                    @"INSERT INTO nc_biz_capability_assessments
                        (application_id, assessment_date, assessor_name, eating, dressing, getting_in_out_bed,
                         using_toilet, indoor_walking, bathing, completed_items, self_care_level, care_level,
                         remark, created_at, updated_at)
                      VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,NOW(),NOW()) RETURNING id",
                    ct, newApplicationId, assessmentDate, assessorName,
                    a.Eating, a.Dressing, a.GettingInOutOfBed, a.UsingToilet, a.IndoorWalking, a.Bathing,
                    a.CompletedItems, a.SelfCareLevel, a.CareLevel, a.Remark ?? string.Empty);
                if (insRes.IsFailure)
                    return Result.Failure<ChangeResult>(insRes.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                        insRes.Message ?? "保存新档能力评估失败");
                assessmentId = insRes.Value;
            }
            else
            {
                var aidRes = await _db.QuerySingleAsync<long?>(
                    "SELECT id FROM nc_biz_capability_assessments WHERE application_id = $1 AND deleted_at IS NULL ORDER BY id DESC LIMIT 1",
                    ct, newApplicationId);
                if (aidRes.IsFailure)
                    return Result.Failure<ChangeResult>(aidRes.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                        aidRes.Message ?? "读取新档能力评估失败");
                assessmentId = aidRes.Value;
            }

            // 8. 重算分类/保障金/照料护理费（单点走 ClassificationService）
            var newAppResult = await _db.QuerySingleAsync<ApplicationEntity>(
                $"SELECT {ApplicationColumns.Full} FROM nc_biz_applications WHERE id = $1", ct, newApplicationId);
            if (newAppResult.IsFailure || newAppResult.Value is null)
                return Result.Failure<ChangeResult>(ErrorCodes.DB_QUERY_ERROR, "读取新档案失败");
            var newApp = newAppResult.Value;
            newApp.DestituteSupportType = newMode;
            newApp.SupportMode = newMode;
            newApp.SupportInstitutionId = newInstitutionId;

            var membersRes = await _db.QueryAsync<FamilyMember>(
                "SELECT " + WideTableColumns.FamilyMembersColumns +
                " FROM nc_biz_family_members WHERE application_id = $1 AND deleted_at IS NULL", ct, newApplicationId);
            if (membersRes.IsFailure)
                return Result.Failure<ChangeResult>(membersRes.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                    membersRes.Message ?? "读取新档家庭成员失败");
            var caregiversRes = await _db.QueryAsync<Caregiver>(
                "SELECT " + WideTableColumns.CaregiversColumns +
                " FROM nc_biz_caregivers WHERE application_id = $1 AND deleted_at IS NULL", ct, newApplicationId);
            if (caregiversRes.IsFailure)
                return Result.Failure<ChangeResult>(caregiversRes.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                    caregiversRes.Message ?? "读取新档照料人失败");
            var supportersRes = await _supporterService.GetByApplicationIdAsync(newApplicationId, ct);
            if (supportersRes.IsFailure)
                return Result.Failure<ChangeResult>(supportersRes.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                    supportersRes.Message ?? "读取新档赡养人失败");

            var classifyRes = await _classificationService.DetermineClassificationAsync(
                newApp,
                membersRes.Value ?? new List<FamilyMember>(),
                supportersRes.Value ?? new List<Supporter>(),
                caregiversRes.Value ?? new List<Caregiver>(),
                ct);
            if (classifyRes.IsFailure)
                return Result.Failure<ChangeResult>(classifyRes.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                    classifyRes.Message ?? "新档分类判定失败");
            var classified = classifyRes.Value;
            var classifiedAmount = classified.ClassifiedSubsidy?.TotalAmount ?? 0m;
            var caregiverSubsidy = ClassificationConstants.IsCodeDestitute(classified.Classification)
                && newMode == ClassificationConstants.SupportMode.SCATTERED
                    ? await _classificationService.CalculateCareAllowanceAsync(newApplicationId, ct)
                    : 0m;
            var totalGuarantee = classified.GuaranteeAmount + classifiedAmount + caregiverSubsidy;

            var updateAmountRes = await _db.ExecuteNonQueryAsync(
                @"UPDATE nc_biz_applications SET
                    classification_result = $2, is_eligible = $3,
                    household_monthly_guarantee_amount = $4, classified_subsidy_type = $5,
                    classified_subsidy_amount = $6, caregiver_subsidy_amount = $7,
                    total_guarantee_amount = $8, updated_by = $9, updated_at = NOW()
                  WHERE id = $1",
                ct, newApplicationId, classified.Classification, classified.IsEligible,
                classified.GuaranteeAmount, classified.ClassifiedSubsidy?.Types ?? string.Empty,
                classifiedAmount, caregiverSubsidy, totalGuarantee, context.OperatorName);
            if (updateAmountRes.IsFailure)
                return Result.Failure<ChangeResult>(updateAmountRes.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                    updateAmountRes.Message ?? "更新新档案分类与保障金失败");

            // 9. 变更记录（挂旧档，new_application_id 指向新档）
            var oldGuarantee = oldApp.HouseholdMonthlyGuaranteeAmount;
            var newGuarantee = classified.GuaranteeAmount;
            var changeContext = new ChangeContext
            {
                ApplicationId = context.ApplicationId,
                ChangeType = DictionaryConstants.ChangeType.DESTITUTE_SUPPORT_CHANGE,
                ChangeCategory = null,
                ChangeReason = context.ChangeReason.Trim(),
                ChangeReasonType = ChangeReasonTypeConstants.DestituteSupportChange,
                ChangeDate = context.ApprovalDate.Date,
                OperatorName = context.OperatorName
            };
            var beforeJson = JsonSerializer.Serialize(new
            {
                SupportType = oldMode,
                InstitutionId = oldInstitutionId,
                InstitutionName = oldInstitutionName,
                Classification = oldApp.ClassificationResult
            });
            var afterJson = JsonSerializer.Serialize(new
            {
                SupportType = newMode,
                InstitutionId = newInstitutionId,
                InstitutionName = newInstitutionName,
                Classification = classified.Classification,
                NewApplicationId = newApplicationId
            });
            var changeIdRes = await CreateChangeAsync(changeContext, beforeJson, afterJson, ct);
            if (changeIdRes.IsFailure)
                return Result.Failure<ChangeResult>(changeIdRes.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                    changeIdRes.Message ?? "创建变更记录失败");
            var changeId = changeIdRes.Value;

            var updateChangeRes = await _db.ExecuteNonQueryAsync(
                @"UPDATE nc_biz_change_records SET
                    old_classification = $1, new_classification = $2,
                    old_guarantee_amount = $3, new_guarantee_amount = $4,
                    new_application_id = $5, changed_at = NOW()
                  WHERE id = $6",
                ct, oldApp.ClassificationResult ?? string.Empty, classified.Classification,
                oldGuarantee, newGuarantee, newApplicationId, changeId);
            if (updateChangeRes.IsFailure)
                return Result.Failure<ChangeResult>(updateChangeRes.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                    updateChangeRes.Message ?? "回填变更记录失败");

            var insertDetailRes = await _db.ExecuteNonQueryAsync(
                @"INSERT INTO nc_biz_destitute_support_changes
                    (change_id, old_application_id, new_application_id, old_support_type, new_support_type,
                     old_institution_id, old_institution_name, new_institution_id, new_institution_name,
                     change_direction, change_reason, approval_date, capability_assessment_id, created_at, updated_at)
                  VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,NOW(),NOW())",
                ct, changeId, context.ApplicationId, newApplicationId, oldMode, newMode,
                oldInstitutionId, oldInstitutionName, newInstitutionId, newInstitutionName,
                direction, context.ChangeReason.Trim(), context.ApprovalDate.Date, assessmentId);
            if (insertDetailRes.IsFailure)
                return Result.Failure<ChangeResult>(insertDetailRes.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                    insertDetailRes.Message ?? "写入变更供养机构记录失败");

            // 10. 复制申请人签名（新档出审批表 SIGNATURE_APPLICANT 取最新本人签名）
            // 旧档签名不论来源业务类型（FamilyApplication / EconomicReview），统一落到新档
            // business_type=FamilyApplication + business_id=新档ID，与桌面/Web 新档统一按
            // FamilyApplication 查询签名副本的口径一致。
            var copySigRes = await _db.ExecuteNonQueryAsync(
                @"INSERT INTO nc_biz_signatures
                    (signature_data, applicant_id_card, business_type, business_id,
                     signer_name, signer_role, created_by, created_by_name, created_at)
                  SELECT signature_data, applicant_id_card, $3, $1,
                         signer_name, signer_role, created_by, created_by_name, created_at
                    FROM nc_biz_signatures
                   WHERE business_id = $2 AND signer_role = '本人'
                   ORDER BY created_at DESC
                   LIMIT 1",
                ct, newApplicationId, context.ApplicationId, PrintBusinessTypes.FamilyApplication);
            if (copySigRes.IsFailure)
                LogWarn($"变更供养机构：复制申请人签名失败（不阻断）: {copySigRes.Message}");

            await tx.CommitAsync(ct);
            Logger.LogBusiness("特困人员变更供养机构完成",
                ("OldApplicationId", context.ApplicationId),
                ("NewApplicationId", newApplicationId),
                ("OldSupportType", oldMode),
                ("NewSupportType", newMode),
                ("Direction", direction),
                ("NewClassification", classified.Classification));

            return Result.Success(new ChangeResult
            {
                ChangeId = changeId,
                IsSuccess = true,
                NewApplicationId = newApplicationId,
                Rebuilt = true,
                OldClassification = oldApp.ClassificationResult ?? string.Empty,
                NewClassification = classified.Classification,
                OldGuaranteeAmount = oldGuarantee,
                NewGuaranteeAmount = newGuarantee,
                TriggeredGracePeriod = false,
                TriggeredStop = false
            });
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync(ct);
            LogException(ex, "特困人员变更供养机构");
            return Result.FromException<ChangeResult>(ex);
        }
    }
}
