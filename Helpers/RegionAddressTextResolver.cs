using NewCosmos.Models.Entities;
using NewCosmos.Services.System;

namespace NewCosmos.Helpers;

/// <summary>
/// 完整地址文本 → 区划 ID 解析（市 → 县 → 镇 → 村逐级按名称匹配）。
/// <para>
/// 口径与低收入五步表单的地址名称匹配一致：名称**包含**匹配、同级取**最长**命中，
/// 避免「林口县 / 林口镇」互相误配。匹配规则只此一份，勿在别处重抄。
/// </para>
/// <para>
/// 用途：高龄信息变更审批写回 <c>family_address</c> 文本列时同步 <c>family_*_id</c>。
/// 只写文本会让数值 ID 停在旧区划，而数据范围（<c>VillageScopeResolver</c> 按
/// <c>family_village_id</c>/<c>hukou_village_id</c> 判定）与地址文本脱节。
/// </para>
/// </summary>
public static class RegionAddressTextResolver
{
    /// <summary>
    /// 市、县必须在文本中命中才返回结果（任一缺失返回 null，调用方保留原 ID）；
    /// 镇、村在文本中没有对应名称时为 null —— 表示地址本身不含该级，而非解析失败。
    /// </summary>
    public sealed record ResolvedIds(int? CityId, int? CountyId, int? TownId, int? VillageId);

    /// <summary>
    /// 从 <c>family_address</c> 文本解析区划 ID。
    /// <c>family_address</c> 由「市+县+镇+村+门牌」拼成（不含省），故从市级起逐级下钻；
    /// 市级或县级匹配不到、或区划查询失败时返回 null，调用方保留原 ID 并记日志 ——
    /// 一次查询失败不得清空历史值。
    /// </summary>
    public static async Task<ResolvedIds?> ResolveAsync(
        IRegionService regions,
        string? text,
        CancellationToken ct = default)
    {
        var working = (text ?? string.Empty).Trim();
        if (working.Length == 0)
        {
            return null;
        }

        var citiesResult = await regions.GetCitiesAsync(ct);
        if (citiesResult.IsFailure)
        {
            return null;
        }
        var city = MatchByName(citiesResult.Value, working, x => x.CityName);
        if (city is null)
        {
            return null;
        }

        var countiesResult = await regions.GetCountiesByCityIdAsync(city.Id, ct);
        if (countiesResult.IsFailure)
        {
            return null;
        }
        var county = MatchByName(countiesResult.Value, working, x => x.CountyName);
        if (county is null)
        {
            return null;
        }

        int? townId = null;
        int? villageId = null;

        var townsResult = await regions.GetTownsByCountyIdAsync(county.Id, ct);
        if (townsResult.IsSuccess)
        {
            var town = MatchByName(townsResult.Value, working, x => x.TownName);
            if (town is not null)
            {
                townId = town.Id;

                var villagesResult = await regions.GetVillagesByTownIdAsync(town.Id, ct);
                if (villagesResult.IsSuccess)
                {
                    villageId = MatchByName(villagesResult.Value, working, x => x.VillageName)?.Id;
                }
            }
        }

        return new ResolvedIds(city.Id, county.Id, townId, villageId);
    }

    /// <summary>名称匹配：优先取文本中出现的最长名称，避免「林口县 / 林口镇」互相误配。</summary>
    public static T? MatchByName<T>(
        IEnumerable<T>? options,
        string text,
        Func<T, string?> nameSelector)
        where T : class
    {
        if (options is null || string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        T? matched = null;
        var matchedLength = 0;
        foreach (var option in options)
        {
            var name = nameSelector(option)?.Trim();
            if (string.IsNullOrEmpty(name) || !text.Contains(name, StringComparison.Ordinal))
            {
                continue;
            }

            if (name.Length > matchedLength)
            {
                matched = option;
                matchedLength = name.Length;
            }
        }

        return matched;
    }
}
