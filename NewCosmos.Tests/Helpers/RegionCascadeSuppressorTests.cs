using NewCosmos.Helpers;
using Xunit;

namespace NewCosmos.Tests.Helpers;

/// <summary>
/// 地址级联抑制器：深度计数（并发/嵌套释放必然归零）。
/// 回归 2026-12-10 高龄表单「编辑回显并发级联把 bool 标志永久写成 true，用户改省不再联动」。
/// </summary>
public class RegionCascadeSuppressorTests
{
    [Fact]
    public void 初始未抑制()
    {
        var suppressor = new RegionCascadeSuppressor();

        Assert.Equal(0, suppressor.Depth);
        Assert.False(suppressor.IsSuppressed);
    }

    [Fact]
    public void 嵌套作用域_逐层释放后才归零()
    {
        var suppressor = new RegionCascadeSuppressor();

        var outer = suppressor.Suppress();
        var inner = suppressor.Suppress();

        Assert.Equal(2, suppressor.Depth);
        Assert.True(suppressor.IsSuppressed);

        outer.Dispose();
        Assert.Equal(1, suppressor.Depth);
        Assert.True(suppressor.IsSuppressed);

        inner.Dispose();
        Assert.Equal(0, suppressor.Depth);
        Assert.False(suppressor.IsSuppressed);
    }

    [Fact]
    public void 并发创建释放_深度最终归零()
    {
        var suppressor = new RegionCascadeSuppressor();

        Parallel.For(0, 200, _ =>
        {
            using (suppressor.Suppress())
            {
            }
        });

        Assert.Equal(0, suppressor.Depth);
        Assert.False(suppressor.IsSuppressed);
    }

    [Fact]
    public void 重复Dispose_只释放一次()
    {
        var suppressor = new RegionCascadeSuppressor();
        var scope = suppressor.Suppress();
        Assert.Equal(1, suppressor.Depth);

        scope.Dispose();
        scope.Dispose();   // 幂等，不能再减成负数

        Assert.Equal(0, suppressor.Depth);
    }
}
