using NewCosmos.Constants;
using Xunit;

namespace NewCosmos.Tests.Constants;

/// <summary>
/// 模板行字段白名单（桌面 + 手机共用）：月报/花名册的 BASE_1..N 槽位必须被认可，
/// 同时保留对拼写错误的基础键的拦截；与 Web 端 TemplateRowFieldKeys 同一口径。
/// </summary>
public class TemplateRowFieldKeysTests
{
    private static readonly HashSet<string> Exact = new(StringComparer.Ordinal)
    {
        FieldKeys.REPORT_TITLE,
        FieldKeys.REPORT_UNIT,
        FieldKeys.HEAD_ID_CARD
    };

    [Theory]
    [InlineData("HEAD_NAME_1", true)]
    [InlineData("HEAD_NAME_10", true)]
    [InlineData("HEAD_ADDRESS_3", true)]
    [InlineData("ENJOY_DATE_10", true)]
    [InlineData("MONTH_AMOUNT_2", true)]
    [InlineData("STOP_REASON_7", true)]
    [InlineData("ELDERLY_NAME_13", true)]
    [InlineData("FAMILY_MEMBER_NAME_1", true)]
    [InlineData("HEAD_NAME", true)]
    [InlineData("HEAD_ID_CARD_4", true)]
    [InlineData("REPORT_TITLE", true)]
    [InlineData("HEAD_NAM_1", false)]
    [InlineData("HEAD_NAME_0", false)]
    [InlineData("HEAD_NAME_X", false)]
    [InlineData("NOT_A_FIELD_1", false)]
    public void IsKnownFieldKey_识别索引槽位且拦截拼写错误(string key, bool expected)
    {
        Assert.Equal(expected, TemplateRowFieldKeys.IsKnownFieldKey(key, Exact));
    }

    [Fact]
    public void TryGetIndexedBase_只接受正整数槽位()
    {
        Assert.True(TemplateRowFieldKeys.TryGetIndexedBase("HEAD_NAME_12", out var baseKey));
        Assert.Equal("HEAD_NAME", baseKey);
        Assert.False(TemplateRowFieldKeys.TryGetIndexedBase("HEAD_NAME", out _));
        Assert.False(TemplateRowFieldKeys.TryGetIndexedBase("HEAD_NAME_0", out _));
        Assert.False(TemplateRowFieldKeys.TryGetIndexedBase("HEAD_NAME_", out _));
    }
}
