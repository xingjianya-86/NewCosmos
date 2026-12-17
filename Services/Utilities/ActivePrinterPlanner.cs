#if WINDOWS
namespace NewCosmos.Services.Utilities;

/// <summary>
/// Office（Word/Excel）活动打印机切换规划（纯字符串逻辑，便于单测）。
///
/// 背景：Excel 的 <c>Application.ActivePrinter</c> 是<b>本地化</b>格式，例如英文
/// <c>"Canon G4010 series on Ne01:"</c>、简体中文 <c>"Canon G4010 series 在 WSD-xxx:"</c>。
/// 旧实现固定尝试「纯打印机名」和英文 <c>"&lt;打印机名&gt; on &lt;端口&gt;:"</c>，
/// 在中文 Excel 上两条都会抛「不能设置类 Application 的 ActivePrinter 属性」；
/// 若此时系统默认打印机本就是目标打印机（Office 启动后 ActivePrinter 已指向它），
/// 再重复设置一次反而失败。
///
/// 因此这里：
/// 1. 先从当前 ActivePrinter 中解析出本机 Office 实际使用的连接词（如「在」/「on」）；
/// 2. 当前已指向目标（含目标名前缀被更长打印机名占用的场景）时直接跳过设置；
/// 3. 需要切换时优先给出「目标名 + 本地化连接词 + 端口:」写法，再兜底英文写法与纯名称。
/// </summary>
internal static class ActivePrinterPlanner
{
    private const string DefaultConnector = "on";
    private const int MaxConnectorLength = 8;

    /// <summary>切换计划：AlreadyActive=true 时调用方不应再写 ActivePrinter；Candidates 为按优先级尝试的写法。</summary>
    internal sealed record Plan(
        bool AlreadyActive,
        string? Connector,
        IReadOnlyList<string> Candidates);

    /// <summary>
    /// 规划一次活动打印机切换。
    /// </summary>
    /// <param name="targetPrinter">任务要求的目标打印机（系统打印机名称）。</param>
    /// <param name="targetPort">目标打印机端口（GetPrinter 返回的端口名，可带或不带尾冒号）。</param>
    /// <param name="activePrinter">读取到的 Office ActivePrinter 当前值；读取失败传 null。</param>
    /// <param name="currentPrinterName">当前 ActivePrinter 对应的打印机名（上次切入的打印机或系统默认打印机）。</param>
    /// <param name="currentPrinterPort">currentPrinterName 的端口名。</param>
    public static Plan Build(
        string targetPrinter,
        string? targetPort,
        string? activePrinter,
        string? currentPrinterName,
        string? currentPrinterPort)
    {
        if (string.IsNullOrWhiteSpace(targetPrinter))
            throw new ArgumentException("目标打印机名称不能为空", nameof(targetPrinter));

        var target = targetPrinter.Trim();
        var active = string.IsNullOrWhiteSpace(activePrinter) ? null : activePrinter.Trim();
        var connector = ExtractConnector(active, currentPrinterName, currentPrinterPort);

        if (active is not null && IsActivePrinter(active, target, connector))
        {
            return new Plan(AlreadyActive: true, connector, Array.Empty<string>());
        }

        var portText = NormalizePort(targetPort);
        var candidates = new List<string>();
        AddCandidate(candidates, connector is not null && portText is not null
            ? $"{target} {connector} {portText}"
            : null);
        AddCandidate(candidates, portText is not null ? $"{target} {DefaultConnector} {portText}" : null);
        AddCandidate(candidates, target);

        return new Plan(AlreadyActive: false, connector, candidates);
    }

    /// <summary>
    /// 从 Office 的 ActivePrinter 当前值中提取本地化连接词（英文 "on"、简体中文 "在" 等）。
    /// 无法可靠提取时返回 null（调用方仍会尝试 on / 纯打印机名候选）。
    /// </summary>
    public static string? ExtractConnector(
        string? activePrinter,
        string? currentPrinterName,
        string? currentPrinterPort)
    {
        if (string.IsNullOrWhiteSpace(activePrinter) || string.IsNullOrWhiteSpace(currentPrinterName))
            return null;

        var active = activePrinter.Trim();
        var current = currentPrinterName.Trim();
        if (!active.StartsWith(current, StringComparison.OrdinalIgnoreCase))
            return null;
        if (active.Length == current.Length || !char.IsWhiteSpace(active[current.Length]))
            return null;

        var remainder = active[current.Length..].TrimStart();
        if (remainder.Length == 0)
            return null;

        string? connector;
        var portBare = NormalizePort(currentPrinterPort)?.TrimEnd(':');
        if (!string.IsNullOrEmpty(portBare))
        {
            var portIndex = remainder.IndexOf(portBare, StringComparison.OrdinalIgnoreCase);
            connector = portIndex > 0
                ? remainder[..portIndex].Trim()
                : BeforeLastPortToken(remainder);
        }
        else
        {
            connector = BeforeLastPortToken(remainder);
        }

        connector = connector?.Trim().TrimEnd(':').Trim();
        if (string.IsNullOrEmpty(connector)
            || connector.Length > MaxConnectorLength
            || connector.Any(char.IsWhiteSpace)
            || connector.Any(char.IsDigit))
        {
            return null;
        }

        return connector;
    }

    /// <summary>
    /// 判断 ActivePrinter 当前值是否已指向目标打印机。
    /// 连接词已知时要求「目标名 + 空白 + 连接词」，避免把
    /// 「Canon G4010 series FAX 在 ...」误判为目标「Canon G4010 series」。
    /// </summary>
    public static bool IsActivePrinter(string activePrinter, string targetPrinter, string? connector)
    {
        if (string.IsNullOrWhiteSpace(activePrinter) || string.IsNullOrWhiteSpace(targetPrinter))
            return false;

        var active = activePrinter.Trim();
        var target = targetPrinter.Trim();
        if (active.Equals(target, StringComparison.OrdinalIgnoreCase))
            return true;

        if (string.IsNullOrEmpty(connector) || !active.StartsWith(target, StringComparison.OrdinalIgnoreCase))
            return false;

        var rest = active[target.Length..];
        if (rest.Length == 0 || !char.IsWhiteSpace(rest[0]))
            return false;

        rest = rest.TrimStart();
        if (!rest.StartsWith(connector, StringComparison.OrdinalIgnoreCase))
            return false;

        return rest.Length == connector.Length || char.IsWhiteSpace(rest[connector.Length]);
    }

    /// <summary>端口写法归一：去首尾空白并保证以冒号结尾（Office ActivePrinter 端口部分以 ":" 收尾）。</summary>
    public static string? NormalizePort(string? port)
    {
        if (string.IsNullOrWhiteSpace(port))
            return null;

        var trimmed = port.Trim();
        return trimmed.EndsWith(':') ? trimmed : $"{trimmed}:";
    }

    private static string? BeforeLastPortToken(string remainder)
    {
        var lastSpace = remainder.LastIndexOf(' ');
        return lastSpace > 0 ? remainder[..lastSpace] : null;
    }

    private static void AddCandidate(List<string> candidates, string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
            return;

        if (!candidates.Contains(candidate, StringComparer.OrdinalIgnoreCase))
            candidates.Add(candidate);
    }
}
#endif
