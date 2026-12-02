using NewCosmos.Models.Options;
using NewCosmos.Models.Results;

namespace NewCosmos.Services.Core;

/// <summary>在线更新信息（清单解析并验签后）</summary>
public sealed record UpdateInfo(
    string LatestVersion,
    string MinSupportedVersion,
    bool ForceByManifest,
    string Notes,
    string PackageUrl,
    long PackageSize,
    string PackageSha256,
    DateTime? PublishedAt,
    // ── schema=2 增量 patch 字段（schema=1 为 null / 0）──
    string? PatchUrl,
    long PatchSize,
    string? PatchSha256,
    string? PatchBaseVersion);

/// <summary>更新检查结果</summary>
public sealed record UpdateCheckResult(bool UpdateAvailable, bool ForceUpdate, UpdateInfo? Info);

/// <summary>
/// 在线更新服务：清单验签 → 版本比较 → 下载校验 → 静默安装。
/// 更新开关与地址来自 config/update.ini（文件缺失=关闭）。
/// </summary>
public interface IUpdateService
{
    /// <summary>当前更新配置</summary>
    UpdateOptions Options { get; }

    /// <summary>当前运行版本（config/app.ini 的 Version）</summary>
    string CurrentVersion { get; }

    /// <summary>检查更新（多源按序回退；验签失败不采用该源）</summary>
    Task<Result<UpdateCheckResult>> CheckAsync(bool manual, CancellationToken ct = default);

    /// <summary>
    /// 启动检查一次性闸：进程内首次调用返回 true（放行本次启动检查），之后恒为 false。
    /// 登录页与主页的启动检查共用此闸，避免同一次进程连弹两次更新提示。
    /// </summary>
    bool TryBeginStartupCheck();

    /// <summary>下载安装包到本地缓存并校验 SHA-256，返回安装包路径</summary>
    Task<Result<string>> DownloadAsync(UpdateInfo info, Action<double>? onProgress, CancellationToken ct = default);

    /// <summary>静默启动安装器（调用方随后退出应用；安装器 /UPDATE=1 会重新拉起新版）</summary>
    Result LaunchInstaller(string installerPath, string version);

    /// <summary>已跳过的版本（非强制更新可跳过）</summary>
    string? GetSkippedVersion();

    /// <summary>记录跳过的版本</summary>
    void SetSkippedVersion(string version);

    /// <summary>
    /// 拉取服务端全量升级日志（与本平台清单同目录的 changelog.json，多源按序回退）。
    /// 仅作展示，不参与安装决策；未配置清单地址/全部源失败时返回 Failure（显式失败，不吞）。
    /// </summary>
    Task<Result<string>> FetchChangelogJsonAsync(CancellationToken ct = default);
}
