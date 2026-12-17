namespace NewCosmos.Helpers;

/// <summary>
/// 高龄认证报表地址兜底（纯逻辑，便于单测）。
/// 历史名册 <c>nc_biz_elderly_subsidy_history.address</c> 为「省|市|县|镇|村」五段文本，
/// 认证任务未落区划 ID 时，报表用第 4/5 段补「乡镇 / 村社区」两列。
/// </summary>
public static class ElderlyCertificationAddressHelper
{
    /// <summary>五段地址分隔符。</summary>
    public const char Separator = '|';

    /// <summary>
    /// 解析五段地址，返回（乡镇名, 村社区名）；不足五段或空值返回空串，不抛异常。
    /// </summary>
    public static (string TownName, string VillageName) Parse(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return (string.Empty, string.Empty);

        var parts = address.Split(Separator);
        if (parts.Length < 5) return (string.Empty, string.Empty);

        return (parts[3].Trim(), parts[4].Trim());
    }

    public static string ParseTownName(string? address) => Parse(address).TownName;

    public static string ParseVillageName(string? address) => Parse(address).VillageName;
}
