using NewCosmos.Helpers;
using Xunit;

namespace NewCosmos.Tests.Helpers;

/// <summary>
/// 认证凭证按人 SHA 比对：相同不处理（保留原批次），不同才替换。
/// </summary>
public class ElderlyCertificationEvidenceHelperTests
{
    [Theory]
    [InlineData("ABCDEF0123", "ABCDEF0123", true)]
    [InlineData("abcdef0123", "ABCDEF0123", true)]       // 大小写不敏感
    [InlineData("  ABCDEF0123  ", "ABCDEF0123", true)]   // 去首尾空白
    [InlineData("ABCDEF0123", "ABCDEF0124", false)]      // 不同
    [InlineData(null, "ABCDEF0123", false)]              // 无现有凭证 → 必须入库
    [InlineData("", "ABCDEF0123", false)]
    [InlineData("   ", "ABCDEF0123", false)]
    [InlineData("ABCDEF0123", null, false)]
    [InlineData("ABCDEF0123", "", false)]
    public void IsSameSha_按人比对(string? existing, string? incoming, bool expected)
    {
        Assert.Equal(expected, ElderlyCertificationEvidenceHelper.IsSameSha(existing, incoming));
    }
}
