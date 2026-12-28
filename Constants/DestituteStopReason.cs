using System.Globalization;

namespace NewCosmos.Constants;

/// <summary>
/// 特困供养人员取消（停止）情况表：停发原因/时间文本口径。
/// 2026-12-17 起特困取消备案表改输出详细文本（停发时间整句 / 停发原因自由文本），不再输出 ☑/□ 五行选择；
/// 下方旧 key 归一与勾选文本工具保留供兼容调用，特困取消备案表已不再使用。
/// 原勾选口径（与普惠高龄取消备案表一致）单点复用 <see cref="ElderlyBenefitConstants.BuildStopReasonCheckText"/>。
/// </summary>
public static class DestituteStopReason
{
    // ── 场景常量（供各停发入口引用；值即 ElderlyBenefitConstants 的停发原因 key，保持单点） ──
    /// <summary>去世（户主死亡/最后成员死亡整户停止）</summary>
    public const string Deceased = ElderlyBenefitConstants.StopReasonDeceased;

    /// <summary>户籍迁出本县</summary>
    public const string MovedOut = ElderlyBenefitConstants.StopReasonMovedOut;

    /// <summary>特困资格取消（经济复核/成员变更停旧建新、归档终结判定不合格等不再符合特困条件）</summary>
    public const string QualificationLost = ElderlyBenefitConstants.StopReasonQualificationLost;

    /// <summary>不符合每月认证要求</summary>
    public const string CertificationFail = ElderlyBenefitConstants.StopReasonCertificationFail;

    /// <summary>其他（自由文本走 app.StopReason 填入下划线）</summary>
    public const string Other = ElderlyBenefitConstants.StopReasonOther;

    /// <summary>生成「取消（停止）原因」☑/□ 勾选文本：选中项 ☑、其余 □，各选项一行。
    /// reasonKey 非五项之一（含自由文本/null）时全部 □，与高龄取消备案表口径一致。</summary>
    public static string BuildCheckText(string? reasonKey) =>
        ElderlyBenefitConstants.BuildStopReasonCheckText(reasonKey);

    /// <summary>
    /// 自由文本停发原因 → key 归一（制作中心按 app.StopReason 自由文本回填 ☑/□ 用）。
    /// 技术停保场景的句式启发式映射：死亡→去世、迁出/户籍→迁出、
    /// 资格取消/不符合/复核/超标/终止→特困资格取消，其余→其他。无法判定时返回 null（全 □）。
    /// 显式 key（五项常量）原样返回；退出直出入口应直接传 key，本方法仅作自由文本兜底。
    /// </summary>
    public static string? ResolveKeyFromText(string? stopReason)
    {
        if (string.IsNullOrWhiteSpace(stopReason)) return null;
        var t = stopReason.Trim();
        if (t is Deceased or MovedOut or QualificationLost or CertificationFail or Other) return t;
        if (t.Contains("死亡")) return Deceased;
        if (t.Contains("迁出") || t.Contains("户籍")) return MovedOut;
        if (t.Contains("资格") || t.Contains("不符合") || t.Contains("复核") || t.Contains("超标")
            || t.Contains("终止") || t.Contains("停保") || t.Contains("不予认定"))
            return QualificationLost;
        if (t.Contains("认证")) return CertificationFail;
        return Other;
    }

    /// <summary>
    /// 特困供养方式短名（集中 / 分散）：优先停发档案的 destitute_support_type（Centralized/Scattered 或中文），
    /// 为空时按分类码后缀兜底；均无法判断返回空串（句子省略供养方式）。
    /// </summary>
    public static string ResolveSupportModeName(string? destituteSupportType, string? classificationResult)
    {
        var type = (destituteSupportType ?? string.Empty).Trim();
        if (type.Contains("集中", StringComparison.Ordinal)
            || string.Equals(type, "Centralized", StringComparison.OrdinalIgnoreCase))
            return "集中";
        if (type.Contains("分散", StringComparison.Ordinal)
            || string.Equals(type, "Scattered", StringComparison.OrdinalIgnoreCase))
            return "分散";

        var code = classificationResult ?? string.Empty;
        if (code.Contains("Centralized", StringComparison.OrdinalIgnoreCase)) return "集中";
        if (code.Contains("Scattered", StringComparison.OrdinalIgnoreCase)) return "分散";
        return string.Empty;
    }

    /// <summary>
    /// 停发时间全文句：于2027年1月1日停止其特困分散供养待遇。
    /// 生效日取停发办理日（StopDate）所属 **B 线业务月** 的次月 1 日——与月报、渐退期同源：
    /// 如 2026-11-30 落在 2026-12 业务月（11-24～12-23）→ 2027-01-01；
    /// 业务年月由调用方用 IBusinessTimelineService.GetTimelineForDate(stopDate, BusinessProcess) 解析后传入。
    /// 无停发日期返回空串；供养方式取不到时省略（于{日期}停止其特困供养待遇。）；不额外加空格。
    /// </summary>
    public static string BuildStopTimeSentence(
        DateTime? stopDate, string? destituteSupportType, string? classificationResult,
        int businessYear, int businessMonth)
    {
        if (!stopDate.HasValue)
            return string.Empty;

        // 停发待遇自办理日所属业务月的次月 1 日起生效（跨年自动进位）。
        var effectiveDate = new DateTime(businessYear, businessMonth, 1).AddMonths(1);
        var date = effectiveDate.ToString("yyyy年M月d日", CultureInfo.InvariantCulture);
        var mode = ResolveSupportModeName(destituteSupportType, classificationResult);
        return string.IsNullOrEmpty(mode)
            ? $"于{date}停止其特困供养待遇。"
            : $"于{date}停止其特困{mode}供养待遇。";
    }

    /// <summary>
    /// 停发原因详细文本（单段自由文本，取代原 ☑/□ 五行勾选）：
    /// 以 app.StopReason 停保原因为准；原因为「户主死亡」且取到死亡原因时补全为「户主死亡（因病自然死亡）」；
    /// 原因为空时按死亡原因回填「户主死亡（…）」，都为空回退「其他」。
    /// </summary>
    public static string BuildReasonText(string? stopReason, string? deathReason = null, string? stopReasonFallback = null)
    {
        var reason = (stopReason ?? string.Empty).Trim();
        var death = (deathReason ?? string.Empty).Trim();
        var fallback = (stopReasonFallback ?? string.Empty).Trim();
        if (reason.Length == 0)
        {
            if (death.Length > 0) return $"户主死亡（{death}）";
            return fallback.Length > 0 ? fallback : "其他";
        }

        if (death.Length > 0
            && string.Equals(reason, ChangeReasonTypeConstants.HeadDeceased, StringComparison.Ordinal)
            && !reason.Contains(death, StringComparison.Ordinal))
        {
            return $"{reason}（{death}）";
        }

        return reason;
    }
}
