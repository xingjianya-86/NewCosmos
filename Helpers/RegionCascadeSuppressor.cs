namespace NewCosmos.Helpers;

/// <summary>
/// 地址级联抑制器（纯逻辑，便于单测）。
/// <para>
/// 替代原高龄表单里的非重入 <c>bool _suppressRegionCascade</c>：
/// 用**深度计数**支持嵌套/并发作用域，任何作用域释放后深度必然归零，
/// 不再出现"并发链路把 true 写回、标志永久卡死、用户改省不再联动"的问题。
/// </para>
/// <para>
/// 抑制期间的变更由调用方直接忽略（程序化赋值/回显由显式 <c>await</c> 负责），
/// 不做"挂起冲刷"——避免加载结束后二次重载把已回显的选中值重置成第一个。
/// </para>
/// </summary>
public sealed class RegionCascadeSuppressor
{
    private readonly object _gate = new();
    private int _depth;

    /// <summary>当前抑制深度（并发/嵌套安全；0 = 未抑制）。</summary>
    public int Depth
    {
        get { lock (_gate) return _depth; }
    }

    public bool IsSuppressed => Depth > 0;

    /// <summary>进入抑制作用域；Dispose 时深度递减（幂等，不会减成负数）。</summary>
    public IDisposable Suppress()
    {
        lock (_gate) _depth++;
        return new Scope(this);
    }

    private void Release()
    {
        lock (_gate)
        {
            if (_depth > 0) _depth--;
        }
    }

    private sealed class Scope : IDisposable
    {
        private RegionCascadeSuppressor? _owner;

        public Scope(RegionCascadeSuppressor owner) => _owner = owner;

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            owner?.Release();
        }
    }
}
