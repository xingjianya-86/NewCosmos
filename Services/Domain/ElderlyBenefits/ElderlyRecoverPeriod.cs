using System.Globalization;
using NewCosmos.Constants;

namespace NewCosmos.Services.Domain.ElderlyBenefits;

/// <summary>
/// 高龄多发追缴周期口径（唯一实现，与 Web 端 NewCosmos.Core 同源）：
/// 停发原因为去世的，死亡当月不计算多发，追缴最早从死亡日期的次月起算。
/// </summary>
public static class ElderlyRecoverPeriod
{
    /// <summary>追缴起算月不能早于死亡次月的提示文案。</summary>
    public const string DeathMonthExcludedMessage = "死亡当月不计算，追缴起算月不能早于死亡次月";

    /// <summary>死亡当月办理、没有多发月份时的提示文案。</summary>
    public const string NoOverdueMonthsMessage = "死亡当月不计算，暂无多发月份";

    /// <summary>
    /// 最早可追缴起算月 = 死亡日期所在月的次月（yyyy-MM）；
    /// 无死亡日期返回空串。
    /// </summary>
    public static string GetStartMonthAfterDeath(DateTime? deathDate)
    {
        if (deathDate is not { } date) return string.Empty;
        return new DateTime(date.Year, date.Month, 1)
            .AddMonths(1)
            .ToString("yyyy-MM", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 校验追缴起止月是否违反“死亡当月不计算”规则；通过返回 null，否则返回错误文案。
    /// 起止月（yyyy-MM）格式与先后顺序由调用方先行校验。
    /// </summary>
    public static string? ValidateRange(
        string? stopReason, DateTime? deathDate, string startMonth, string endMonth)
    {
        if (!string.Equals(stopReason, ElderlyBenefitConstants.StopReasonDeceased, StringComparison.Ordinal)
            || deathDate is null)
        {
            return null;
        }

        var minStart = GetStartMonthAfterDeath(deathDate);
        if (string.CompareOrdinal(endMonth, minStart) < 0)
        {
            return NoOverdueMonthsMessage;
        }

        return string.CompareOrdinal(startMonth, minStart) < 0 ? DeathMonthExcludedMessage : null;
    }

    /// <summary>
    /// 按死亡日期修正起算月（取较晚者），确保死亡当月不进入追缴区间。
    /// </summary>
    public static string NormalizeStartMonth(string? stopReason, DateTime? deathDate, string startMonth)
    {
        if (!string.Equals(stopReason, ElderlyBenefitConstants.StopReasonDeceased, StringComparison.Ordinal)
            || deathDate is null)
        {
            return startMonth;
        }

        var minStart = GetStartMonthAfterDeath(deathDate);
        return string.CompareOrdinal(startMonth, minStart) < 0 ? minStart : startMonth;
    }
}
