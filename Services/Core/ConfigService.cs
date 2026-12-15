using NewCosmos.Constants;
using NewCosmos.Helpers;
using NewCosmos.Models.Exceptions;
using NewCosmos.Models.Options;
using System.Globalization;
using System.Text.Json;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace NewCosmos.Services.Core;

/// <summary>
/// 配置服务实现
/// 统一管理所有INI配置文件
/// </summary>
public class ConfigService : IConfigService
{
    /// <summary>加密密码的前缀标记：Password=enc:&lt;base64&gt;</summary>
    private const string EncryptedPasswordPrefix = "enc:";

    /// <summary>DPAPI 附加熵（防止其他程序用同一 DPAPI 范围直接解密）</summary>
    private static readonly byte[] PasswordEntropy = global::System.Text.Encoding.UTF8.GetBytes("NewCosmos.DbCredential.v1");

    private readonly string _configDirectory;
    
    private AppOptions _appOptions = null!;
    private DatabaseOptions _databaseOptions = null!;
    private StorageOptions _storageOptions = null!;
    private PerformanceOptions _performanceOptions = null!;
    private PreferencesOptions _preferencesOptions = null!;
    private SchemaOptions _schemaOptions = null!;
    private NetworkOptions _networkOptions = null!;
    private UpdateOptions _updateOptions = null!;
    private DocumentOutputOptions? _documentOutputOptions;
    private PhotoCornerOptions? _photoCornerOptions;

    /// <summary>INI 文件内容缓存：app.ini 会被 4 个 Get*Options 各读一遍，缓存后进程内只读一次磁盘</summary>
    private readonly Dictionary<string, string[]> _iniLinesCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _iniCacheLock = new();

    public ConfigService()
    {
        _configDirectory = GetConfigDirectory();
        Serilog.Log.Information("[ConfigService] 配置目录: {ConfigDirectory}", _configDirectory);
    }

    /// <summary>
    /// 读取 INI 文件行（带缓存），并对跨 section 的重名键发出告警——
    /// 本解析器按 key 全文件匹配、忽略 section，跨段重名会静默后者覆盖前者。
    /// </summary>
    private string[] ReadIniLines(string filePath)
    {
        lock (_iniCacheLock)
        {
            if (_iniLinesCache.TryGetValue(filePath, out var cached))
                return cached;

            var lines = File.ReadAllLines(filePath);
            _iniLinesCache[filePath] = lines;

            // 重名键检测（仅告警，不改变行为）
            var seenKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var currentSection = "";
            foreach (var line in lines)
            {
                var trimmed = line.Trim();
                if (trimmed.StartsWith('['))
                {
                    currentSection = trimmed;
                    continue;
                }
                if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#'))
                    continue;
                var parts = trimmed.Split('=', 2);
                if (parts.Length != 2)
                    continue;
                var key = parts[0].Trim();
                if (seenKeys.TryGetValue(key, out var firstSection) && firstSection != currentSection)
                {
                    Serilog.Log.Warning("[ConfigService] {File} 中键 {Key} 在 {S1} 与 {S2} 重复出现，后者将覆盖前者",
                        Path.GetFileName(filePath), key, firstSection, currentSection);
                }
                else
                {
                    seenKeys[key] = currentSection;
                }
            }

            return lines;
        }
    }

    private string GetConfigDirectory()
    {
#if ANDROID
        // Android: 使用应用私有存储（可写），首次启动从 assets 复制默认配置
        var writableConfigDir = Path.Combine(FileSystem.AppDataDirectory, "config");
        if (!Directory.Exists(writableConfigDir))
        {
            Directory.CreateDirectory(writableConfigDir);
            CopyDefaultConfigFromAssets(writableConfigDir);
        }
        else
        {
            // APK 升级不清空 AppData：旧 app.ini 会一直残留，导致显示旧版本号。
            // 启动时把 assets 里的 Version 同步进来（只改 Version 行，不动 BCycleSettleDay 等其他配置）。
            SyncAppIniVersionFromAsset(writableConfigDir);

            // update.ini 同样只在首装复制一次：若不随 APK 覆盖，老手机永远读首装旧副本，
            // 清单地址/开关变更后"检测不到更新"无法自愈（详见方法注释）。
            SyncUpdateIniFromAsset(writableConfigDir);

            // network.ini 也只在首装复制：老手机私有目录副本可能早于 OcrServiceUrl 键引入，
            // 升级 APK 不同步 → 扫码识别一直报"识别服务地址未配置"（详见方法注释）。
            SyncNetworkIniFromAsset(writableConfigDir);
        }
        return writableConfigDir;
#else
        var productionConfigPath = Path.Combine(AppContext.BaseDirectory, "config");

        // database.ini 不再复制进构建输出（凭据不随安装包分发），
        // 优先选择真正包含 database.ini 的目录：
        // - 部署机：exe 旁 config/ 内有向导生成的 database.ini → 用它
        // - 开发机：从输出目录逐级向上探测项目 config/（MAUI 输出含 RID 段，
        //   深度为 bin/Debug/net10.0-.../win-x64 共 4 级，固定"../../../"会探空）
        if (File.Exists(Path.Combine(productionConfigPath, "database.ini")))
            return Path.GetFullPath(productionConfigPath);

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && dir != null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "config");
            if (File.Exists(Path.Combine(candidate, "database.ini")))
                return Path.GetFullPath(candidate);
        }

        return Path.GetFullPath(productionConfigPath);
#endif
    }

#if ANDROID
    /// <summary>
    /// Android: 从 APK assets 复制默认配置到可写目录（首次启动）
    /// </summary>
    private static void CopyDefaultConfigFromAssets(string targetDir)
    {
        var defaultFiles = new[]
        {
            "app.ini",
            "performance.ini",
            "update.ini",
            "network.ini",
            "document_output.yaml",
            "print_settings.yaml",
            "timeline_config.yaml"
        };

        foreach (var fileName in defaultFiles)
        {
            try
            {
                using var assetStream = FileSystem.OpenAppPackageFileAsync(fileName).GetAwaiter().GetResult();
                var targetPath = Path.Combine(targetDir, fileName);
                using var fileStream = File.Create(targetPath);
                assetStream.CopyTo(fileStream);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning("[ConfigService] 复制默认配置 {File} 失败: {Message}", fileName, ex.Message);
            }
        }

        Serilog.Log.Information("[ConfigService] 已从 assets 复制默认配置到 {Dir}", targetDir);
    }

    /// <summary>
    /// Android: 把 APK assets 内 app.ini 的 Version 同步到可写目录的 app.ini。
    /// APK 升级不清空 AppData（只有卸载才清），旧 app.ini 会一直残留，
    /// 导致"升级后仍显示旧版本号"。app.ini 在运行期从不被本程序改写（无 SaveAppOptions），
    /// 这里只改 Version 一行，保留用户对 BCycleSettleDay 等其他键的改动。
    /// </summary>
    private static void SyncAppIniVersionFromAsset(string targetDir)
    {
        try
        {
            string assetVersion;
            using (var assetStream = FileSystem.OpenAppPackageFileAsync("app.ini").GetAwaiter().GetResult())
            using (var reader = new StreamReader(assetStream))
            {
                assetVersion = ReadIniValue(reader.ReadToEnd(), "Version");
            }
            if (string.IsNullOrWhiteSpace(assetVersion))
                return;

            var targetPath = Path.Combine(targetDir, "app.ini");
            if (!File.Exists(targetPath))
                return;

            var currentVersion = ReadIniValue(File.ReadAllText(targetPath), "Version");
            if (string.Equals(currentVersion, assetVersion, StringComparison.Ordinal))
                return;

            var lines = File.ReadAllLines(targetPath);
            var changed = false;
            for (var i = 0; i < lines.Length; i++)
            {
                var trimmed = lines[i].Trim();
                if (trimmed.StartsWith('#') || trimmed.StartsWith('['))
                    continue;
                var parts = trimmed.Split('=', 2);
                if (parts.Length == 2 && parts[0].Trim().Equals("Version", StringComparison.OrdinalIgnoreCase))
                {
                    lines[i] = $"Version={assetVersion}";
                    changed = true;
                    break;
                }
            }
            if (!changed)
                return;

            File.WriteAllLines(targetPath, lines, new global::System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            Serilog.Log.Information("[ConfigService] app.ini Version 已从 assets 同步: {Old} -> {New}",
                currentVersion, assetVersion);
        }
        catch (Exception ex)
        {
            // 同步失败不阻断启动（版本号显示旧值，其余功能不受影响）
            Serilog.Log.Warning("[ConfigService] 同步 app.ini Version 失败: {Message}", ex.Message);
        }
    }

    /// <summary>
    /// Android: 把 APK assets 内 update.ini 覆盖到可写目录（内容一致则跳过）。
    /// update.ini 在运行期从不被本程序改写、手机私有目录普通用户不可见，
    /// 覆盖不会丢本机修改；APK 升级后清单地址/开关等配置随包自愈，
    /// 避免旧副本导致"改地址后老手机永远检测不到更新"。
    /// </summary>
    private static void SyncUpdateIniFromAsset(string targetDir)
    {
        try
        {
            string assetText;
            using (var assetStream = FileSystem.OpenAppPackageFileAsync("update.ini").GetAwaiter().GetResult())
            using (var reader = new StreamReader(assetStream))
            {
                assetText = reader.ReadToEnd();
            }
            if (string.IsNullOrWhiteSpace(assetText))
                return;

            var targetPath = Path.Combine(targetDir, "update.ini");
            if (File.Exists(targetPath)
                && string.Equals(File.ReadAllText(targetPath), assetText, StringComparison.Ordinal))
            {
                return;
            }

            File.WriteAllText(targetPath, assetText, new global::System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            Serilog.Log.Information("[ConfigService] update.ini 已从 assets 同步到 {Path}", targetPath);
        }
        catch (Exception ex)
        {
            // 同步失败不阻断启动（沿用旧配置，手动检查更新仍可用）
            Serilog.Log.Warning("[ConfigService] 同步 update.ini 失败: {Message}", ex.Message);
        }
    }

    /// <summary>
    /// Android: 把 APK assets 内 network.ini 的白名单键补进可写目录的 network.ini
    /// （只补缺失或为空的键，已有非空值一律不覆盖）。
    /// network.ini 同样只在首装复制一次：老手机私有目录里的副本可能早于 OcrServiceUrl 键引入，
    /// 且 App 私有目录无任何同步机制，升级 APK 后仍读旧副本 → 扫码识别一直报
    /// "识别服务地址未配置（network.ini OcrServiceUrl）"。这里从 assets 读该键当前值做启动自愈，
    /// 用户手工配置过的地址不受影响；失败仅告警不阻断启动。
    /// </summary>
    private static void SyncNetworkIniFromAsset(string targetDir)
    {
        try
        {
            var targetPath = Path.Combine(targetDir, "network.ini");
            if (!File.Exists(targetPath))
                return; // 文件整体缺失时由 GetNetworkOptions 走默认值，不在此创建（避免向导流程外落半成品）

            string assetText;
            using (var assetStream = FileSystem.OpenAppPackageFileAsync("network.ini").GetAwaiter().GetResult())
            using (var reader = new StreamReader(assetStream))
            {
                assetText = reader.ReadToEnd();
            }

            var requiredKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["OcrServiceUrl"] = ReadIniValue(assetText, "OcrServiceUrl"),
                ["AmapKey"] = ReadIniValue(assetText, "AmapKey")
            };

            var (merged, changed) = MergeMissingIniKeys(File.ReadAllText(targetPath), requiredKeys);
            if (!changed)
                return;

            File.WriteAllText(targetPath, merged,
                new global::System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            Serilog.Log.Information("[ConfigService] network.ini 缺失键已从 assets 自愈补齐: {Path}", targetPath);
        }
        catch (Exception ex)
        {
            // 自愈失败不阻断启动（沿用旧配置，识别功能降级为"地址未配置"）
            Serilog.Log.Warning("[ConfigService] 自愈 network.ini 失败: {Message}", ex.Message);
        }
    }

    /// <summary>从 INI 文本按 key 全文件匹配取值（与 ReadIniLines 同口径：忽略 section、跳过注释）</summary>
    private static string ReadIniValue(string iniText, string key)
    {
        foreach (var raw in iniText.Split('\n'))
        {
            var trimmed = raw.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith('['))
                continue;
            var parts = trimmed.Split('=', 2);
            if (parts.Length == 2 && parts[0].Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                return parts[1].Trim();
        }
        return string.Empty;
    }
#endif

    /// <summary>
    /// 纯函数：把 <paramref name="requiredKeys"/> 中「文件里缺失或值为空」的键补进 INI 文本，
    /// 已有非空值一律不覆盖。用于启动时自愈老配置文件缺失的键（如 network.ini 的 OcrServiceUrl）。
    /// 口径与 ReadIniLines 一致：忽略 section、跳过 # 注释行，按键名大小写不敏感全文件匹配。
    /// - 键已存在且任一处为非空 → 不动（返回 Changed=false，文本原样）；
    /// - 键存在但全部为空 → 把最后一处空值行替换为 Key=Value（解析时后者覆盖前者）；
    /// - 键完全缺失 → 追加到文件末尾（补一个换行，保证追加行独立成行）；
    /// - 输入若带 BOM 会剥掉，输出保证无 BOM；注释、空行、CRLF 换行风格原样保留。
    /// </summary>
    /// <returns>(合并后文本, 是否发生变更)</returns>
    public static (string Text, bool Changed) MergeMissingIniKeys(
        string iniText,
        IReadOnlyDictionary<string, string> requiredKeys)
    {
        iniText ??= string.Empty;
        if (iniText.Length > 0 && iniText[0] == '\uFEFF')
            iniText = iniText[1..]; // BOM 会让首行注释/section 判定失效，先剥掉

        var changed = false;
        var newline = iniText.Contains("\r\n") ? "\r\n" : "\n";

        foreach (var pair in requiredKeys)
        {
            var key = pair.Key;
            var value = pair.Value?.Trim();
            if (string.IsNullOrWhiteSpace(value))
                continue; // 没有可补的默认值（assets 里该键也为空），补空行无意义

            var lines = iniText.Split('\n');
            var emptyIdx = -1;
            var rawKey = key;
            var hasNonEmpty = false;

            for (var i = 0; i < lines.Length; i++)
            {
                var trimmed = lines[i].Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith('['))
                    continue;
                var parts = trimmed.Split('=', 2);
                if (parts.Length != 2)
                    continue;
                if (!parts[0].Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (parts[1].Trim().Length > 0)
                {
                    hasNonEmpty = true; // 已有非空值（后者覆盖前者）→ 不覆盖用户配置
                    break;
                }
                emptyIdx = i;
                rawKey = parts[0].Trim();
            }

            if (hasNonEmpty)
                continue;

            if (emptyIdx >= 0)
            {
                // 全部为空 → 替换最后一处空值行，保留行内 CRLF 的 \r 与原键名拼写
                var keepCr = lines[emptyIdx].EndsWith('\r');
                lines[emptyIdx] = rawKey + "=" + value + (keepCr ? "\r" : "");
                iniText = string.Join('\n', lines);
            }
            else
            {
                // 完全缺失 → 追加到末尾，保证独立成行且文件以换行结尾
                var sb = new global::System.Text.StringBuilder(iniText);
                if (sb.Length > 0 && sb[^1] != '\n')
                    sb.Append(newline);
                sb.Append(key).Append('=').Append(value).Append(newline);
                iniText = sb.ToString();
            }
            changed = true;
        }

        return (iniText, changed);
    }

    public AppOptions GetAppOptions()
    {
        if (_appOptions != null)
            return _appOptions;

        var filePath = Path.Combine(_configDirectory, "app.ini");
        
        if (!File.Exists(filePath))
            throw new ConfigurationException("app.ini", $"配置文件不存在: {filePath}");

        _appOptions = new AppOptions();
        
        foreach (var line in ReadIniLines(filePath))
        {
            var trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#') || trimmed.StartsWith('['))
                continue;

            var parts = trimmed.Split('=', 2);
            if (parts.Length != 2) continue;

            var key = parts[0].Trim();
            var value = parts[1].Trim();

            switch (key)
            {
                case "Version": _appOptions.Version = value; break;
                case "ApplicationName": _appOptions.ApplicationName = value; break;
                case "WindowTitle": _appOptions.WindowTitle = value; break;
                case "BCycleSettleDay":
                    // B 线统计结算日（默认 15；上级业务截止 20 号 → 20）。非法值回退默认并告警，不阻断启动。
                    if (int.TryParse(value, out var settleDay)
                        && settleDay >= BusinessCycleConstants.MinSettleDay
                        && settleDay <= BusinessCycleConstants.MaxSettleDay)
                    {
                        _appOptions.BCycleSettleDay = settleDay;
                    }
                    else
                    {
                        Serilog.Log.Warning("[ConfigService] app.ini BCycleSettleDay 配置无效: {Value}，使用默认 {Default}",
                            value, BusinessCycleConstants.DefaultSettleDay);
                    }
                    break;
                case "FundChangeThreshold":
                    // 保障金变更登记阈值（默认 10 元/月）。非法值回退默认并告警，不阻断启动。
                    if (decimal.TryParse(value, out var fundThreshold)
                        && fundThreshold >= FundChangeThresholdConstants.MinThreshold
                        && fundThreshold <= FundChangeThresholdConstants.MaxThreshold)
                    {
                        _appOptions.FundChangeThreshold = fundThreshold;
                    }
                    else
                    {
                        Serilog.Log.Warning("[ConfigService] app.ini FundChangeThreshold 配置无效: {Value}，使用默认 {Default}",
                            value, FundChangeThresholdConstants.DefaultFundChangeThreshold);
                    }
                    break;
                case "SplashEnabled":
                    // 启动动画总开关（默认开）。关闭后直接进登录页。
                    _appOptions.SplashEnabled = ParseSwitch(value, defaultValue: true, key);
                    break;
                case "SplashSound":
                    // 启动动画音频（真声台词 + 音效）：现场静音分发用。
                    _appOptions.SplashSound = ParseSwitch(value, defaultValue: true, key);
                    break;
                case "SplashVideo":
                    // 终幕前奏视频（星尘闭眼，默认开）：关闭后验证序列走完直接进终幕。
                    _appOptions.SplashVideo = ParseSwitch(value, defaultValue: true, key);
                    break;
                case "SplashSpeed":
                    // 速度倍率（0.35–3；1 = 原速）。非法值回退默认并告警。
                    if (double.TryParse(value, NumberStyles.Float,
                            CultureInfo.InvariantCulture, out var splashSpeed)
                        && splashSpeed >= SplashConstants.MinSpeed
                        && splashSpeed <= SplashConstants.MaxSpeed)
                    {
                        _appOptions.SplashSpeed = splashSpeed;
                    }
                    else
                    {
                        Serilog.Log.Warning("[ConfigService] app.ini SplashSpeed 配置无效: {Value}，使用默认 {Default}",
                            value, SplashConstants.DefaultSpeed);
                    }
                    break;
                case "SplashRequireInteraction":
                    // 是否要求人工确认（默认关 = 自动连播）。
                    _appOptions.SplashRequireInteraction = ParseSwitch(value, defaultValue: false, key);
                    break;
                case "SplashTimeoutSeconds":
                    // 脚本异常兜底超时（10–180 秒）。非法值回退默认并告警。
                    if (int.TryParse(value, out var splashTimeout)
                        && splashTimeout >= SplashConstants.MinTimeoutSeconds
                        && splashTimeout <= SplashConstants.MaxTimeoutSeconds)
                    {
                        _appOptions.SplashTimeoutSeconds = splashTimeout;
                    }
                    else
                    {
                        Serilog.Log.Warning("[ConfigService] app.ini SplashTimeoutSeconds 配置无效: {Value}，使用默认 {Default}",
                            value, SplashConstants.DefaultTimeoutSeconds);
                    }
                    break;
                case "FullscreenMode":
                    // 安卓端系统栏形态：Immersive（默认，隐藏系统栏）/ EdgeToEdge（透明可见）。其它值按默认处理。
                    _appOptions.AndroidImmersiveFullscreen =
                        !string.Equals(value, "EdgeToEdge", StringComparison.OrdinalIgnoreCase);
                    break;
                case "OutputMode":
                    // [Print] 打印输出通道：Local（默认，零回归本地打印）/ Queue（入队推送 Windows Agent）。
                    if (string.Equals(value, PrintQueueConstants.OutputModeQueue, StringComparison.OrdinalIgnoreCase))
                        _appOptions.PrintOutputMode = PrintQueueConstants.OutputModeQueue;
                    else if (string.Equals(value, PrintQueueConstants.OutputModeLocal, StringComparison.OrdinalIgnoreCase))
                        _appOptions.PrintOutputMode = PrintQueueConstants.OutputModeLocal;
                    else
                        Serilog.Log.Warning("[ConfigService] app.ini OutputMode 配置无效: {Value}，使用默认 {Default}",
                            value, PrintQueueConstants.OutputModeLocal);
                    break;
                case "QueueWaitSeconds":
                    // Queue 模式回报等待上限（5–600 秒）。非法值回退默认并告警，不阻断启动。
                    if (int.TryParse(value, out var queueWait)
                        && queueWait >= PrintQueueConstants.MinWaitSeconds
                        && queueWait <= PrintQueueConstants.MaxWaitSeconds)
                    {
                        _appOptions.PrintQueueWaitSeconds = queueWait;
                    }
                    else
                    {
                        Serilog.Log.Warning("[ConfigService] app.ini QueueWaitSeconds 配置无效: {Value}，使用默认 {Default}",
                            value, PrintQueueConstants.DefaultWaitSeconds);
                    }
                    break;
                case "QueueFallbackToLocal":
                    // Queue 模式失败/超时是否回退本地打印。
                    _appOptions.PrintQueueFallbackToLocal =
                        ParseSwitch(value, PrintQueueConstants.DefaultFallbackToLocal, key);
                    break;
                case "LoginStyle":
                    // 登录页形态：sequence（默认，验证序列登录）/ classic（经典原生）。非法值回退默认并告警。
                    if (string.Equals(value, SplashConstants.LoginStyleSequence, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(value, SplashConstants.LoginStyleClassic, StringComparison.OrdinalIgnoreCase))
                    {
                        _appOptions.LoginStyle = value.Trim().ToLowerInvariant();
                    }
                    else
                    {
                        Serilog.Log.Warning("[ConfigService] app.ini LoginStyle 配置无效: {Value}，使用默认 {Default}",
                            value, SplashConstants.LoginStyleSequence);
                    }
                    break;
            }
        }

        _appOptions.Validate();
        Serilog.Log.Information("[ConfigService] 应用配置加载完成: Version={Version}", _appOptions.Version);
        
        return _appOptions;
    }

    /// <summary>
    /// 开关型配置解析：兼容 1/0、true/false、on/off、yes/no。
    /// 无法识别时回退默认值并告警，不阻断启动（与其它数值型配置口径一致）。
    /// </summary>
    private static bool ParseSwitch(string value, bool defaultValue, string key)
    {
        var trimmed = value.Trim();

        if (trimmed is "1" || trimmed.Equals("true", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("on", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("yes", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (trimmed is "0" || trimmed.Equals("false", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("off", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("no", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        Serilog.Log.Warning("[ConfigService] app.ini {Key} 配置无效: {Value}，使用默认 {Default}",
            key, value, defaultValue);
        return defaultValue;
    }

#if ANDROID
    /// <summary>
    /// Android 首装时的默认数据库主机探测：取 network.ini 中配置的 ZeroTier 数据库地址；
    /// 空值或回环地址视为"尚未配置"，退回 127.0.0.1 交给配置向导填写。
    /// </summary>
    private string ProbeDefaultDatabaseHost()
    {
        var host = GetNetworkOptions().DbHost?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(host) || IsLoopbackHost(host))
        {
            Serilog.Log.Information(
                "[ConfigService] network.ini 未配置可用的数据库地址（DbHost={DbHost}），退回 127.0.0.1 待配置向导填写", host);
            return "127.0.0.1";
        }
        return host;
    }

    /// <summary>回环/本机地址判定：在手机上等同于"没有可用的数据库主机"</summary>
    private static bool IsLoopbackHost(string host) =>
        host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
        || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || host.Equals("::1", StringComparison.OrdinalIgnoreCase)
        || host.Equals("0.0.0.0", StringComparison.OrdinalIgnoreCase);
#endif

    public DatabaseOptions GetDatabaseOptions()
    {
        if (_databaseOptions != null)
            return _databaseOptions;

        var filePath = Path.Combine(_configDirectory, "database.ini");
        
        if (!File.Exists(filePath))
        {
#if ANDROID
            // Android: 首次启动无 database.ini。这里不再写死 127.0.0.1（回环地址指向手机自身，必然连不上），
            // 改为按预定网络环境探测：优先取 network.ini 中配置的 ZeroTier 数据库地址；
            // 仅当它也未配置/仍是回环时才退回 127.0.0.1，等待配置向导填写。
            var probedHost = ProbeDefaultDatabaseHost();
            Serilog.Log.Information("[ConfigService] database.ini 不存在，按网络环境探测数据库主机: Host={Host}", probedHost);
            _databaseOptions = new DatabaseOptions
            {
                Host = probedHost,
                Port = 5432,
                DatabaseName = "new_cosmos",
                Username = "new_cosmos",
                Password = "",
                ConnectionTimeout = 5,
                CommandTimeout = 30,
                MaxPoolSize = 30,
                MinPoolSize = 5,
                SslMode = "Disable",
                TrustServerCertificate = true,
                IncludeErrorDetail = true,
                ApplicationName = "NewCosmos-Android"
            };
            return _databaseOptions;
#else
            throw new ConfigurationException("database.ini", $"数据库配置文件不存在: {filePath}");
#endif
        }

        _databaseOptions = new DatabaseOptions();
        
        foreach (var line in ReadIniLines(filePath))
        {
            var trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#') || trimmed.StartsWith('['))
                continue;

            var parts = trimmed.Split('=', 2);
            if (parts.Length != 2) continue;

            var key = parts[0].Trim();
            var value = parts[1].Trim();

            switch (key)
            {
                case "Host": _databaseOptions.Host = value; break;
                case "Port": if (int.TryParse(value, out var port)) _databaseOptions.Port = port; break;
                case "DatabaseName": _databaseOptions.DatabaseName = value; break;
                case "Username": _databaseOptions.Username = value; break;
                case "Password": _databaseOptions.Password = value; break;
                case "ConnectionTimeout": if (int.TryParse(value, out var connTimeout)) _databaseOptions.ConnectionTimeout = connTimeout; break;
                case "CommandTimeout": if (int.TryParse(value, out var cmdTimeout)) _databaseOptions.CommandTimeout = cmdTimeout; break;
                case "MaxPoolSize": if (int.TryParse(value, out var maxPool)) _databaseOptions.MaxPoolSize = maxPool; break;
                case "MinPoolSize": if (int.TryParse(value, out var minPool)) _databaseOptions.MinPoolSize = minPool; break;
                case "IsProduction": if (bool.TryParse(value, out var isProd)) _databaseOptions.IsProduction = isProd; break;
                case "SslMode": _databaseOptions.SslMode = value; break;
                case "TrustServerCertificate": if (bool.TryParse(value, out var trustCert)) _databaseOptions.TrustServerCertificate = trustCert; break;
                case "IncludeErrorDetail": if (bool.TryParse(value, out var includeDetail)) _databaseOptions.IncludeErrorDetail = includeDetail; break;
                case "ApplicationName": _databaseOptions.ApplicationName = value; break;
                case "PgDumpPath": _databaseOptions.PgDumpPath = value; break;
                case "RetentionDays": if (int.TryParse(value, out var retentionDays)) _databaseOptions.RetentionDays = retentionDays; break;
            }
        }

        // DPAPI 凭据保护：密文（enc: 前缀）解密使用；明文自动加密回写文件
        _databaseOptions.Password = ResolvePassword(filePath, _databaseOptions.Password);

#if ANDROID
        // Android: enc: 密码解密失败（SecureStorage 为空）时密码为空，跳过 Validate 由配置向导补填
        if (!string.IsNullOrEmpty(_databaseOptions.Password))
            _databaseOptions.Validate();
#else
        _databaseOptions.Validate();
#endif
        Serilog.Log.Information("[ConfigService] 数据库配置加载完成: Host={Host}", _databaseOptions.Host);

        return _databaseOptions;
    }

    /// <summary>
    /// 解析数据库密码：
    /// - "enc:" 前缀 → 解密后返回明文（仅驻留内存，用于连接串）；
    /// - 明文 → 首次运行自动加密回写 ini。
    /// Windows: DPAPI(LocalMachine) 加密，密文不可跨机复制。
    /// Android: SecureStorage (Android Keystore) 加密，密文绑定应用签名。
    /// </summary>
    private static string ResolvePassword(string filePath, string rawValue)
    {
        if (string.IsNullOrEmpty(rawValue))
            return rawValue;

        if (rawValue.StartsWith(EncryptedPasswordPrefix, StringComparison.Ordinal))
        {
            try
            {
                var cipher = Convert.FromBase64String(rawValue[EncryptedPasswordPrefix.Length..]);
#if WINDOWS
                var plain = global::System.Security.Cryptography.ProtectedData.Unprotect(
                    cipher, PasswordEntropy, global::System.Security.Cryptography.DataProtectionScope.LocalMachine);
                return global::System.Text.Encoding.UTF8.GetString(plain);
#elif ANDROID
                // Android AES 解密：密钥由 DeriveAesKey(PasswordEntropy) PBKDF2 派生，与 SecureStorage 无关
                using var aes = global::System.Security.Cryptography.Aes.Create();
                aes.Key = DeriveAesKey(PasswordEntropy);
                aes.IV = cipher[..16];
                using var decryptor = aes.CreateDecryptor();
                using var ms = new global::System.IO.MemoryStream(cipher[16..]);
                using var cs = new global::System.Security.Cryptography.CryptoStream(ms, decryptor, global::System.Security.Cryptography.CryptoStreamMode.Read);
                using var reader = new global::System.IO.StreamReader(cs);
                return reader.ReadToEnd();
#else
                return global::System.Text.Encoding.UTF8.GetString(cipher);
#endif
            }
            catch (ConfigurationException) { throw; }
            catch (Exception ex)
            {
                throw new ConfigurationException("database.ini",
                    "数据库密码解密失败。请重新填写明文密码，应用启动时会自动加密。原始错误: " + ex.Message);
            }
        }

        TryEncryptPasswordInFile(filePath, rawValue);
        return rawValue;
    }

    private static void TryEncryptPasswordInFile(string filePath, string plainPassword)
    {
        try
        {
#if WINDOWS
            var cipher = global::System.Security.Cryptography.ProtectedData.Protect(
                global::System.Text.Encoding.UTF8.GetBytes(plainPassword), PasswordEntropy,
                global::System.Security.Cryptography.DataProtectionScope.LocalMachine);
            var encValue = EncryptedPasswordPrefix + Convert.ToBase64String(cipher);
#elif ANDROID
            // Android: 使用 AES 加密，密钥派生自 PasswordEntropy
            using var aes = global::System.Security.Cryptography.Aes.Create();
            aes.Key = DeriveAesKey(PasswordEntropy);
            aes.GenerateIV();
            using var encryptor = aes.CreateEncryptor();
            using var ms = new global::System.IO.MemoryStream();
            ms.Write(aes.IV, 0, aes.IV.Length);
            using (var cs = new global::System.Security.Cryptography.CryptoStream(ms, encryptor, global::System.Security.Cryptography.CryptoStreamMode.Write))
            {
                var plainBytes = global::System.Text.Encoding.UTF8.GetBytes(plainPassword);
                cs.Write(plainBytes, 0, plainBytes.Length);
                cs.FlushFinalBlock();
            }
            var encValue = EncryptedPasswordPrefix + Convert.ToBase64String(ms.ToArray());
#else
            // 其他平台：不加密，明文存储
            return;
#endif

            var lines = File.ReadAllLines(filePath);
            var replaced = false;
            for (var i = 0; i < lines.Length; i++)
            {
                if (replaced) break;
                var parts = lines[i].Split('=', 2);
                if (parts.Length == 2 && parts[0].Trim().Equals("Password", StringComparison.OrdinalIgnoreCase))
                {
                    lines[i] = "Password=" + encValue;
                    replaced = true;
                }
            }

            if (replaced)
            {
                File.WriteAllLines(filePath, lines);
                Serilog.Log.Information("[ConfigService] 数据库密码已自动加密回写");
            }
        }
        catch (Exception ex)
        {
            // 回写失败不阻断启动（如配置目录只读）；下次启动会重试
            Serilog.Log.Warning("[ConfigService] 数据库密码自动加密回写失败: {Message}", ex.Message);
        }
    }

#if ANDROID
    /// <summary>
    /// 从 PasswordEntropy 派生 AES-256 密钥（PBKDF2）
    /// </summary>
    private static byte[] DeriveAesKey(byte[] entropy)
    {
        return global::System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(
            entropy,
            global::System.Text.Encoding.UTF8.GetBytes("NewCosmos.DbCredential.v2"),
            100000,
            global::System.Security.Cryptography.HashAlgorithmName.SHA256,
            32); // AES-256
    }
#endif

    public StorageOptions GetStorageOptions()
    {
        if (_storageOptions != null)
            return _storageOptions;

        var appOptions = GetAppOptions();
        var filePath = Path.Combine(_configDirectory, "app.ini");
        
        if (!File.Exists(filePath))
            throw new ConfigurationException("app.ini", $"配置文件不存在: {filePath}");

        _storageOptions = new StorageOptions
        {
            ApplicationName = appOptions.ApplicationName
        };
        
        foreach (var line in ReadIniLines(filePath))
        {
            var trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#') || trimmed.StartsWith('['))
                continue;

            var parts = trimmed.Split('=', 2);
            if (parts.Length != 2) continue;

            var key = parts[0].Trim();
            var value = parts[1].Trim();

            switch (key)
            {
                case "BackupDirectoryName": _storageOptions.BackupDirectoryName = value; break;
                case "LogDirectoryName": _storageOptions.LogDirectoryName = value; break;
                case "TempDirectoryName": _storageOptions.TempDirectoryName = value; break;
                case "UseAppDataDirectory": if (bool.TryParse(value, out var useAppData)) _storageOptions.UseAppDataDirectory = useAppData; break;
            }
        }

        _storageOptions.Validate();
        Serilog.Log.Information("[ConfigService] 存储配置加载完成: BackupPath={BackupPath}", _storageOptions.GetBackupPath());
        
        return _storageOptions;
    }

    public PerformanceOptions GetPerformanceOptions()
    {
        if (_performanceOptions != null)
            return _performanceOptions;

        var filePath = Path.Combine(_configDirectory, "performance.ini");
        
        if (!File.Exists(filePath))
            throw new ConfigurationException("performance.ini", $"配置文件不存在: {filePath}");

        _performanceOptions = new PerformanceOptions();
        
        foreach (var line in ReadIniLines(filePath))
        {
            var trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#') || trimmed.StartsWith('['))
                continue;

            var parts = trimmed.Split('=', 2);
            if (parts.Length != 2) continue;

            var key = parts[0].Trim();
            var value = parts[1].Trim();

            switch (key)
            {
                case "MaxRetries": if (int.TryParse(value, out var maxRetries)) _performanceOptions.MaxRetries = maxRetries; break;
                case "RetryDelayMilliseconds": if (int.TryParse(value, out var delay)) _performanceOptions.RetryDelayMilliseconds = delay; break;
                case "ExponentialBackoff": if (bool.TryParse(value, out var expBackoff)) _performanceOptions.ExponentialBackoff = expBackoff; break;
                case "SlowOperationThresholdMs": if (int.TryParse(value, out var slowMs)) _performanceOptions.SlowOperationThresholdMs = slowMs; break;
                case "PrintTaskTimeoutMinutes": if (int.TryParse(value, out var printTimeout)) _performanceOptions.PrintTaskTimeoutMinutes = printTimeout; break;
                case "PrintRetryBaseDelayMs": if (int.TryParse(value, out var retryBase)) _performanceOptions.PrintRetryBaseDelayMs = retryBase; break;
                case "PrintRetryIncrementMs": if (int.TryParse(value, out var retryInc)) _performanceOptions.PrintRetryIncrementMs = retryInc; break;
                case "PermissionCacheMinutes": if (int.TryParse(value, out var permCache)) _performanceOptions.PermissionCacheMinutes = permCache; break;
                case "PermissionVersionCheckIntervalSeconds": if (int.TryParse(value, out var permCheck)) _performanceOptions.PermissionVersionCheckIntervalSeconds = permCheck; break;
                case "DataCenterReloadSeconds": if (int.TryParse(value, out var dcReload)) _performanceOptions.DataCenterReloadSeconds = dcReload; break;
            }
        }

        _performanceOptions.Validate();
        Serilog.Log.Information("[ConfigService] 性能配置加载完成");
        
        return _performanceOptions;
    }

    public PreferencesOptions GetPreferencesOptions()
    {
        if (_preferencesOptions != null)
            return _preferencesOptions;

        var filePath = Path.Combine(_configDirectory, "app.ini");
        
        if (!File.Exists(filePath))
            throw new ConfigurationException("app.ini", $"配置文件不存在: {filePath}");

        _preferencesOptions = new PreferencesOptions();
        
        foreach (var line in ReadIniLines(filePath))
        {
            var trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#') || trimmed.StartsWith('['))
                continue;

            var parts = trimmed.Split('=', 2);
            if (parts.Length != 2) continue;

            var key = parts[0].Trim();
            var value = parts[1].Trim();

            switch (key)
            {
                case "RememberMeKey": _preferencesOptions.RememberMeKey = value; break;
                case "RememberedUsernameKey": _preferencesOptions.RememberedUsernameKey = value; break;
                case "RememberedPasswordKey": _preferencesOptions.RememberedPasswordKey = value; break;
                case "RememberPasswordKey": _preferencesOptions.RememberPasswordKey = value; break;
            }
        }

        _preferencesOptions.Validate();
        Serilog.Log.Information("[ConfigService] Preferences配置加载完成");
        
        return _preferencesOptions;
    }

    public SchemaOptions GetSchemaOptions()
    {
        if (_schemaOptions != null)
            return _schemaOptions;

        var filePath = Path.Combine(_configDirectory, "database.ini");
        
        if (!File.Exists(filePath))
            throw new ConfigurationException("database.ini", $"数据库配置文件不存在: {filePath}");

        _schemaOptions = new SchemaOptions();
        
        foreach (var line in ReadIniLines(filePath))
        {
            var trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#') || trimmed.StartsWith('['))
                continue;

            var parts = trimmed.Split('=', 2);
            if (parts.Length != 2) continue;

            var key = parts[0].Trim();
            var value = parts[1].Trim();

            switch (key)
            {
                case "CurrentVersion": _schemaOptions.CurrentVersion = value; break;
                case "InitializedAt": _schemaOptions.InitializedAt = value; break;
                case "InitializedBy": _schemaOptions.InitializedBy = value; break;
                case "TablePrefixFilter": _schemaOptions.TablePrefixFilter = value; break;
            }
        }

        _schemaOptions.Validate();
        Serilog.Log.Information("[ConfigService] Schema配置加载完成: Version={Version}", _schemaOptions.CurrentVersion);
        
        return _schemaOptions;
    }

    public void SaveSchemaOptions(SchemaOptions options)
    {
        if (options == null)
            throw new ArgumentNullException(nameof(options));

        var filePath = Path.Combine(_configDirectory, "database.ini");
        
        if (!File.Exists(filePath))
            throw new ConfigurationException("database.ini", $"数据库配置文件不存在: {filePath}");

        var lines = File.ReadAllLines(filePath).ToList();
        var inSchemaSection = false;
        var schemaKeys = new HashSet<string> { "CurrentVersion", "InitializedAt", "InitializedBy", "TablePrefixFilter" };
        var updatedKeys = new HashSet<string>();

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i].Trim();
            
            if (line == "[Schema]")
            {
                inSchemaSection = true;
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                if (inSchemaSection && updatedKeys.Count < 4)
                {
                    foreach (var key in schemaKeys)
                    {
                        if (!updatedKeys.Contains(key))
                        {
                            var value = key switch
                            {
                                "CurrentVersion" => options.CurrentVersion,
                                "InitializedAt" => options.InitializedAt ?? string.Empty,
                                "InitializedBy" => options.InitializedBy ?? string.Empty,
                                "TablePrefixFilter" => options.TablePrefixFilter ?? string.Empty,
                                _ => string.Empty
                            };
                            lines.Insert(i, $"{key}={value}");
                            i++;
                        }
                    }
                }
                inSchemaSection = false;
                continue;
            }

            if (inSchemaSection)
            {
                var parts = line.Split('=', 2);
                if (parts.Length == 2)
                {
                    var key = parts[0].Trim();
                    if (schemaKeys.Contains(key))
                    {
                        var value = key switch
                        {
                            "CurrentVersion" => options.CurrentVersion,
                            "InitializedAt" => options.InitializedAt ?? string.Empty,
                            "InitializedBy" => options.InitializedBy ?? string.Empty,
                            "TablePrefixFilter" => options.TablePrefixFilter ?? string.Empty,
                            _ => parts[1]
                        };
                        lines[i] = $"{key}={value}";
                        updatedKeys.Add(key);
                    }
                }
            }
        }

        File.WriteAllLines(filePath, lines);
        lock (_iniCacheLock) { _iniLinesCache.Remove(filePath); } // 写后失效，避免同进程读到旧值
        _schemaOptions = options;
        Serilog.Log.Information("[ConfigService] Schema配置已保存: Version={Version}", options.CurrentVersion);
    }

    public NetworkOptions GetNetworkOptions()
    {
        if (_networkOptions != null)
            return _networkOptions;

        _networkOptions = new NetworkOptions();
        var filePath = Path.Combine(_configDirectory, "network.ini");

        // 可选文件：缺失时使用默认值（不影响启动）
        if (File.Exists(filePath))
        {
            foreach (var line in ReadIniLines(filePath))
            {
                var trimmed = line.Trim();
                if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#') || trimmed.StartsWith('['))
                    continue;

                var parts = trimmed.Split('=', 2);
                if (parts.Length != 2) continue;

                var key = parts[0].Trim();
                var value = parts[1].Trim();
                switch (key)
                {
                    case "Mode": _networkOptions.Mode = value; break;
                    case "PrivateNetworkId": _networkOptions.PrivateNetworkId = value; break;
                    case "MoonId": _networkOptions.MoonId = value; break;
                    case "PublicNetworkId": _networkOptions.PublicNetworkId = value; break;
                    case "DbHost": _networkOptions.DbHost = value; break;
                    case "DbPort": if (int.TryParse(value, out var port)) _networkOptions.DbPort = port; break;
                    case "WebControllerUrl": _networkOptions.WebControllerUrl = value; break;
                    case "OcrServiceUrl": _networkOptions.OcrServiceUrl = value; break;
                    case "AmapKey": _networkOptions.AmapKey = value; break;
                }
            }
        }
        else
        {
            Serilog.Log.Information("[ConfigService] network.ini 不存在，使用默认网络配置");
        }

        // app.ini [Network]：ZeroTier CLI / 管理令牌路径覆盖（按 key 全文件匹配；
        // 留空则 NetworkAccessService 使用内置默认路径）
        var appIniPath = Path.Combine(_configDirectory, "app.ini");
        if (File.Exists(appIniPath))
        {
            foreach (var line in ReadIniLines(appIniPath))
            {
                var trimmed = line.Trim();
                if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#') || trimmed.StartsWith('['))
                    continue;

                var parts = trimmed.Split('=', 2);
                if (parts.Length != 2) continue;

                switch (parts[0].Trim())
                {
                    case "ZeroTierCliPaths": _networkOptions.ZeroTierCliPaths = parts[1].Trim(); break;
                    case "ZeroTierTokenPath": _networkOptions.ZeroTierTokenPath = parts[1].Trim(); break;
                }
            }
        }

        Serilog.Log.Information("[ConfigService] 网络配置加载完成: Mode={Mode}", _networkOptions.Mode);
        return _networkOptions;
    }

    public UpdateOptions GetUpdateOptions()
    {
        if (_updateOptions != null)
            return _updateOptions;

        _updateOptions = new UpdateOptions();
        var filePath = Path.Combine(_configDirectory, "update.ini");

        // 可选文件：缺失时 Enabled=false（在线更新关闭，不影响启动）
        if (!File.Exists(filePath))
        {
            Serilog.Log.Information("[ConfigService] update.ini 不存在，在线更新功能关闭");
            return _updateOptions;
        }

        foreach (var line in ReadIniLines(filePath))
        {
            var trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#') || trimmed.StartsWith('['))
                continue;

            var parts = trimmed.Split('=', 2);
            if (parts.Length != 2) continue;

            var key = parts[0].Trim();
            var value = parts[1].Trim();
            switch (key)
            {
                case "Enabled":
                    if (bool.TryParse(value, out var enabled)) _updateOptions.Enabled = enabled;
                    break;
                case "ManifestUrls":
                    _updateOptions.ManifestUrls = value
                        .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .ToList();
                    break;
                case "AndroidManifestUrls":
                    _updateOptions.AndroidManifestUrls = value
                        .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .ToList();
                    break;
                case "CheckOnStartup":
                    if (bool.TryParse(value, out var checkOnStartup)) _updateOptions.CheckOnStartup = checkOnStartup;
                    break;
                case "CheckIntervalMinutes":
                    if (int.TryParse(value, out var interval)) _updateOptions.CheckIntervalMinutes = interval;
                    break;
                case "HttpTimeoutSeconds":
                    if (int.TryParse(value, out var httpTimeout)) _updateOptions.HttpTimeoutSeconds = httpTimeout;
                    break;
                case "DownloadTimeoutSeconds":
                    if (int.TryParse(value, out var downloadTimeout)) _updateOptions.DownloadTimeoutSeconds = downloadTimeout;
                    break;
            }
        }

        _updateOptions.Normalize();
        Serilog.Log.Information("[ConfigService] 在线更新配置加载完成: Enabled={Enabled}, Urls={UrlCount}",
            _updateOptions.Enabled, _updateOptions.ManifestUrls.Count);
        return _updateOptions;
    }

    public void SaveNetworkOptions(NetworkOptions options)
    {
        EnsureConfigDirectoryExists();
        var filePath = Path.Combine(_configDirectory, "network.ini");

        var sb = new global::System.Text.StringBuilder();
        sb.AppendLine("# 网络接入配置（ZeroTier）");
        sb.AppendLine("# Mode: Public=公共服务器(ZeroTier Central) / Private=私有化服务器(自建控制器)");
        sb.AppendLine("# 由「系统配置向导 - 网络接入」自动维护；本文件不含密钥。");
        sb.AppendLine();
        sb.AppendLine("[Network]");
        sb.AppendLine($"Mode={options.Mode}");
        sb.AppendLine($"PrivateNetworkId={options.PrivateNetworkId}");
        sb.AppendLine($"MoonId={options.MoonId}");
        sb.AppendLine($"PublicNetworkId={options.PublicNetworkId}");
        sb.AppendLine($"DbHost={options.DbHost}");
        sb.AppendLine($"DbPort={options.DbPort}");
        sb.AppendLine($"WebControllerUrl={options.WebControllerUrl}");
        sb.AppendLine($"OcrServiceUrl={options.OcrServiceUrl}");
        sb.AppendLine($"AmapKey={options.AmapKey}");

        File.WriteAllText(filePath, sb.ToString(),
            new global::System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        lock (_iniCacheLock) { _iniLinesCache.Remove(filePath); }
        _networkOptions = options;
        Serilog.Log.Information("[ConfigService] 网络配置已保存: Mode={Mode}", options.Mode);
    }

    public void UpdateDatabaseEndpoint(string host, int port)
    {
        if (string.IsNullOrWhiteSpace(host))
            throw new ConfigurationException("DatabaseOptions.Host", "数据库主机地址不能为空");
        if (port <= 0 || port > 65535)
            throw new ConfigurationException("DatabaseOptions.Port", "数据库端口无效");

        var filePath = Path.Combine(_configDirectory, "database.ini");
        if (!File.Exists(filePath))
        {
#if ANDROID
            // Android 首装时 database.ini 可能尚未生成（配置向导还没跑完）：
            // 这里先补齐默认配置再就地改地址，避免"自动切换数据库地址"整条链路被抛异常打断。
            // GenerateDefaultConfigFiles 只补缺失文件，不会覆盖已有配置。
            Serilog.Log.Information("[ConfigService] database.ini 不存在，先生成默认配置再更新数据库地址");
            GenerateDefaultConfigFiles();
#else
            throw new ConfigurationException("database.ini", $"数据库配置文件不存在: {filePath}");
#endif
        }

        var lines = File.ReadAllLines(filePath);
        var hostUpdated = false;
        var portUpdated = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var parts = lines[i].Split('=', 2);
            if (parts.Length != 2) continue;

            var key = parts[0].Trim();
            if (!hostUpdated && key.Equals("Host", StringComparison.OrdinalIgnoreCase))
            {
                lines[i] = "Host=" + host;
                hostUpdated = true;
            }
            else if (!portUpdated && key.Equals("Port", StringComparison.OrdinalIgnoreCase))
            {
                lines[i] = "Port=" + port;
                portUpdated = true;
            }
        }

        // 键缺失（异常配置）时追加，保证解析器可见；解析按 key 全文件匹配，不受 section 影响
        if (!hostUpdated || !portUpdated)
        {
            var list = lines.ToList();
            if (!hostUpdated) list.Add("Host=" + host);
            if (!portUpdated) list.Add("Port=" + port);
            lines = list.ToArray();
        }

        File.WriteAllLines(filePath, lines, new global::System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        lock (_iniCacheLock) { _iniLinesCache.Remove(filePath); }

        if (_databaseOptions != null)
        {
            _databaseOptions.Host = host;
            _databaseOptions.Port = port;
        }

        Serilog.Log.Information("[ConfigService] 数据库地址已更新: Host={Host}, Port={Port}", host, port);
    }

    public void EnsureConfigDirectoryExists()
    {
        if (!Directory.Exists(_configDirectory))
        {
            Directory.CreateDirectory(_configDirectory);
            Serilog.Log.Information("[ConfigService] 配置目录已创建: {ConfigDirectory}", _configDirectory);
        }
    }

    public bool CheckConfigFilesExist()
    {
        var requiredFiles = new[] { "app.ini", "database.ini", "performance.ini" };

        foreach (var fileName in requiredFiles)
        {
            var filePath = Path.Combine(_configDirectory, fileName);
            if (!File.Exists(filePath))
            {
                Serilog.Log.Warning("[ConfigService] 配置文件缺失: {FileName}, 目录: {Directory}", fileName, _configDirectory);
                return false;
            }
        }
        
        return true;
    }

    public List<string> GetMissingConfigFiles()
    {
        var requiredFiles = new[] { "app.ini", "database.ini", "performance.ini" };
        var missingFiles = new List<string>();
        
        foreach (var fileName in requiredFiles)
        {
            var filePath = Path.Combine(_configDirectory, fileName);
            if (!File.Exists(filePath))
            {
                missingFiles.Add(fileName);
            }
        }
        
        return missingFiles;
    }

    public List<string> GenerateDefaultConfigFiles()
    {
        EnsureConfigDirectoryExists();

        var generated = new List<string>();

        // 网络配置先落盘：database.ini 的默认主机取 network.ini 的 DbHost
        // （默认 127.0.0.1；私有化/远程部署可在网络接入页配置后同步）
        var networkDbHost = GetNetworkOptions().DbHost?.Trim() ?? string.Empty;
        var databaseIniContent = string.IsNullOrWhiteSpace(networkDbHost)
            ? DefaultDatabaseIni
            : DefaultDatabaseIni.Replace("Host=127.0.0.1", "Host=" + networkDbHost, StringComparison.Ordinal);

#if ANDROID
        // Android: 用简洁的 flat 格式（与 GetDatabaseOptions 读取格式一致）
        // 主机同样按网络环境探测：空值/回环地址在手机上无意义，退回 127.0.0.1 等待向导填写，
        // 绝不写出 "Host="（空值会让后续所有连接失败且难以排查）。
        var androidDbHost = string.IsNullOrWhiteSpace(networkDbHost) || IsLoopbackHost(networkDbHost)
            ? "127.0.0.1"
            : networkDbHost;
        databaseIniContent =
            "# 数据库连接配置（由配置向导自动生成）\n" +
            "[Database]\n" +
            "Host=" + androidDbHost + "\n" +
            "Port=5432\n" +
            "DatabaseName=new_cosmos\n" +
            "Username=new_cosmos\n" +
            "Password=your_password\n" +
            "ConnectionTimeout=5\n" +
            "CommandTimeout=30\n" +
            "MaxPoolSize=30\n" +
            "MinPoolSize=5\n" +
            "IsProduction=true\n" +
            "SslMode=Disable\n" +
            "TrustServerCertificate=true\n" +
            "IncludeErrorDetail=true\n" +
            "ApplicationName=NewCosmos-Android\n";
#endif

        var templates = new (string FileName, string Content)[]
        {
            ("app.ini", DefaultAppIni),
            ("performance.ini", DefaultPerformanceIni),
            ("network.ini", DefaultNetworkIni),
            ("database.ini", databaseIniContent),
        };

        foreach (var (fileName, content) in templates)
        {
            var filePath = Path.Combine(_configDirectory, fileName);
            if (File.Exists(filePath))
                continue;

            // UTF-8 无 BOM，与现有配置文件编码一致
            File.WriteAllText(filePath, content, new global::System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            generated.Add(fileName);
            Serilog.Log.Information("[ConfigService] 已生成默认配置文件: {FileName}", fileName);
        }

        return generated;
    }

    /// <summary>app.ini 默认模板（与随包分发的 config\app.ini 保持一致，发版时同步版本号）</summary>
    private const string DefaultAppIni = """
        # 应用配置文件
        # 此文件包含应用元数据和UI配置

        [General]
        Version=1.1.20260912
        ApplicationName=帝皇权杖δ-me13
        WindowTitle=帝皇权杖δ-me13 社会救助管理系统

        [Storage]
        BackupDirectoryName=Backups
        LogDirectoryName=Logs
        TempDirectoryName=Temp
        TemplateCachePath=Cache/Templates
        UseAppDataDirectory=true

        [Preferences]
        RememberMeKey=RememberMe
        RememberedUsernameKey=RememberedUsername
        RememberedPasswordKey=RememberedPassword
        RememberPasswordKey=RememberPassword

        [Export]
        ExportBaseDirectoryName=帝皇权杖δ-me13
        ExportSchemaReportDirectory=Schema检查报告
        ExportArchiveDirectory=档案导出
        ExportMonthlyReportDirectory=月报表
        ExportDataBackupDirectory=数据备份
        ExportSystemLogDirectory=系统日志
        UseDocumentsDirectory=true
        """;

    /// <summary>performance.ini 默认模板（与随包分发的 config\performance.ini 保持一致）</summary>
    private const string DefaultPerformanceIni = """
        # 性能配置文件
        # 此文件包含性能相关参数配置

        [Retry]
        MaxRetries=3
        RetryDelayMilliseconds=1000
        ExponentialBackoff=true

        [Thresholds]
        SlowOperationThresholdMs=500
        # 打印三键已解析入 PerformanceOptions 但暂无运行时消费者（见 PerformanceOptions.Validate）
        PrintTaskTimeoutMinutes=5
        PrintRetryBaseDelayMs=2000
        PrintRetryIncrementMs=1000
        PermissionCacheMinutes=3
        PermissionVersionCheckIntervalSeconds=30
        DataCenterReloadSeconds=30
        """;

    /// <summary>
    /// database.ini 默认模板：默认数据库连接 + 默认密码明文（部署机内网默认库）。
    /// 密码在应用首次读取时由 ResolvePassword 自动加密为 enc: 密文；
    /// 该文件本身绝不随构建/安装包分发（csproj Exclude + iss Excludes）。
    /// </summary>
    private const string DefaultDatabaseIni = """
        # 综合数据库配置文件（默认配置，由配置向导生成）
        # 此文件包含数据库连接和操作控制的配置设置
        # 格式：标准INI格式，使用节(section)和键值对(key=value)

        [General]
        # 配置文件格式版本
        Version=1.0
        # 默认使用的数据库模块
        DefaultModule=primary

        # 模块 1: 主数据库配置
        [PrimaryConnection]
        # 数据库类型: PostgreSQL
        Type=PostgreSQL
        # 数据库服务器主机名或IP地址
        Host=127.0.0.1
        # 数据库服务器端口 (PostgreSQL: 5432)
        Port=5432
        # 数据库名称
        DatabaseName=new_cosmos
        # 连接超时时间（秒）
        ConnectionTimeout=5

        [PrimaryAuthentication]
        # 数据库用户名
        Username=new_cosmos
        # 数据库密码：请填写明文，应用首次读取时自动加密为 enc: 前缀的密文（DPAPI 机器级加密）。
        # 密文不可复制到其他机器使用；如需修改密码，请重新填写明文，启动后自动加密。
        Password=your_password

        [PrimaryPooling]
        # 连接池最大连接数
        MaxPoolSize=30
        # 连接池最小连接数
        MinPoolSize=10

        [PrimaryPostgreSQL]
        # PostgreSQL SSL模式
        SslMode=Disable
        # 是否信任服务器证书
        TrustServerCertificate=true

        [PrimaryEnvironment]
        # 是否为生产环境
        IsProduction=true
        # 数据库连接的应用程序名称
        ApplicationName=NewCosmos

        # 控制分类部分
        # 配置标志、验证规则和操作控制

        [Validation]
        # 是否验证数据库连接
        EnableConnectionValidation=true
        # 连接验证超时时间（秒）
        ConnectionValidationTimeout=5
        # 是否验证数据库架构
        EnableSchemaValidation=true

        [Operational]
        # 是否使用连接池
        EnableConnectionPooling=true
        # 是否支持事务
        EnableTransactionSupport=true

        [Performance]
        # 是否启用连接弹性
        EnableConnectionResiliency=true
        # 命令超时时间（秒）
        CommandTimeout=30
        # 批量操作大小
        BatchSize=1000
        # 连接保活间隔（秒）
        KeepAliveInterval=60
        # 是否启用连接保活
        EnableKeepAlive=true

        # 备份配置部分
        [Backup]
        # 备份工具路径（PostgreSQL bin目录）
        PgDumpPath=pg_dump
        # 备份文件名前缀
        BackupFilePrefix=cosmos_backup
        # 备份文件扩展名
        BackupFileExtension=.sql
        # 备份保留天数
        RetentionDays=30
        # 是否压缩备份
        EnableCompression=false

        # Schema版本控制部分
        [Schema]
        # 当前Schema版本号
        CurrentVersion=1.0
        # 初始化时间（首次初始化后自动填写）
        InitializedAt=
        # 初始化操作者（首次初始化后自动填写）
        InitializedBy=
        # 表名前缀过滤（只检测此前缀开头的表，为空则检测全部）
        TablePrefixFilter=nc_
        """;

    /// <summary>network.ini 默认模板（网络接入配置，可选文件）</summary>
    private const string DefaultNetworkIni = """
        # 网络接入配置（ZeroTier）
        # Mode: Public=公共服务器(ZeroTier Central) / Private=私有化服务器(自建控制器)

        [Network]
        Mode=Private
        PrivateNetworkId=
        MoonId=
        PublicNetworkId=
        DbHost=127.0.0.1
        DbPort=5432
        WebControllerUrl=
        # 内网证件 OCR 识别服务地址（deploy\ocr\ocr_api.py；空=不启用识别）
        OcrServiceUrl=
        # 高德 Web 服务 Key（村屯坐标在线定位/照片水印经纬度；空=回退 Nominatim）
        AmapKey=
        """;

    public void SaveDatabaseOptions(DatabaseOptions options)
    {
        var filePath = Path.Combine(_configDirectory, "database.ini");

        // 段落级更新：只改 [Database] 段的键值，保留其余段落（[Schema]、PgDumpPath 等）与注释。
        // 旧实现整文件重写只写 [Database] 段，会抹掉 SaveSchemaOptions 写入的 [Schema] 键。
        var sectionValues = new (string Key, string Value)[]
        {
            ("Host", options.Host),
            ("Port", options.Port.ToString()),
            ("DatabaseName", options.DatabaseName),
            ("Username", options.Username),
            ("Password", options.Password),
            ("ConnectionTimeout", options.ConnectionTimeout.ToString()),
            ("CommandTimeout", options.CommandTimeout.ToString()),
            ("MaxPoolSize", options.MaxPoolSize.ToString()),
            ("MinPoolSize", options.MinPoolSize.ToString()),
            ("IsProduction", options.IsProduction.ToString().ToLowerInvariant()),
            ("SslMode", options.SslMode),
            ("TrustServerCertificate", options.TrustServerCertificate.ToString().ToLowerInvariant()),
            ("IncludeErrorDetail", options.IncludeErrorDetail.ToString().ToLowerInvariant()),
            ("ApplicationName", options.ApplicationName)
        };

        var lines = File.Exists(filePath)
            ? File.ReadAllLines(filePath).ToList()
            : new List<string> { "# 数据库连接配置", "# 此文件由配置向导自动生成，也可手工编辑。" };

        UpdateIniSection(lines, "Database", sectionValues);

        File.WriteAllLines(filePath, lines);
        lock (_iniCacheLock) { _iniLinesCache.Remove(filePath); } // 写后失效，避免同进程读到旧值

        // 就地更新已有的 singleton（DI 中的引用不变，值同步更新）
        if (_databaseOptions != null)
        {
            _databaseOptions.Host = options.Host;
            _databaseOptions.Port = options.Port;
            _databaseOptions.DatabaseName = options.DatabaseName;
            _databaseOptions.Username = options.Username;
            _databaseOptions.Password = options.Password;
            _databaseOptions.ConnectionTimeout = options.ConnectionTimeout;
            _databaseOptions.CommandTimeout = options.CommandTimeout;
            _databaseOptions.MaxPoolSize = options.MaxPoolSize;
            _databaseOptions.MinPoolSize = options.MinPoolSize;
            _databaseOptions.IsProduction = options.IsProduction;
            _databaseOptions.SslMode = options.SslMode;
            _databaseOptions.TrustServerCertificate = options.TrustServerCertificate;
            _databaseOptions.IncludeErrorDetail = options.IncludeErrorDetail;
            _databaseOptions.ApplicationName = options.ApplicationName;
        }
        else
        {
            _databaseOptions = options;
        }

        Serilog.Log.Information("[ConfigService] 数据库配置已保存: Host={Host}", options.Host);
    }

    /// <summary>
    /// INI 段落级更新：更新指定 section 内已有键的值、追加缺失键，保留文件其余内容（段落/注释/顺序）。
    /// 段落不存在时在文件末尾追加。
    /// </summary>
    private static void UpdateIniSection(List<string> lines, string sectionName, (string Key, string Value)[] values)
    {
        var sectionHeader = $"[{sectionName}]";
        var inSection = false;
        var updatedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sectionEndIndex = -1;

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i].Trim();

            if (line.Equals(sectionHeader, StringComparison.OrdinalIgnoreCase))
            {
                inSection = true;
                sectionEndIndex = i;
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                if (inSection) break; // 段落结束
                continue;
            }

            if (!inSection) continue;

            sectionEndIndex = i;
            var parts = line.Split('=', 2);
            if (parts.Length != 2 || line.StartsWith('#')) continue;

            var key = parts[0].Trim();
            foreach (var (k, v) in values)
            {
                if (k.Equals(key, StringComparison.OrdinalIgnoreCase))
                {
                    lines[i] = $"{k}={v}";
                    updatedKeys.Add(k);
                    break;
                }
            }
        }

        // 段落不存在 → 追加到文件末尾
        if (sectionEndIndex < 0)
        {
            if (lines.Count > 0 && !string.IsNullOrWhiteSpace(lines[^1]))
                lines.Add(string.Empty);
            lines.Add(sectionHeader);
            sectionEndIndex = lines.Count - 1;
            inSection = true;
        }

        // 段内缺失键 → 插入段尾
        var insertIndex = sectionEndIndex + 1;
        foreach (var (k, v) in values)
        {
            if (updatedKeys.Contains(k)) continue;
            lines.Insert(insertIndex++, $"{k}={v}");
        }
    }

    /// <summary>document_output.yaml 反序列化 DTO（YamlDotNet 下划线命名约定映射）</summary>
    private sealed class DocumentOutputYamlDto
    {
        public DocumentOutputSectionDto? Output { get; set; }
    }

    private sealed class DocumentOutputSectionDto
    {
        public string? BaseDirectory { get; set; }
        public DocumentOutputSubdirectoriesDto? Subdirectories { get; set; }
        public DocumentOutputCleanupDto? Cleanup { get; set; }
    }

    private sealed class DocumentOutputSubdirectoriesDto
    {
        public string? Temp { get; set; }
    }

    private sealed class DocumentOutputCleanupDto
    {
        public int? TempFileRetentionHours { get; set; }
        public int? MaxTempFiles { get; set; }
    }

    public PhotoCornerOptions GetPhotoCornerOptions()
    {
        if (_photoCornerOptions != null)
            return _photoCornerOptions;

        var options = new PhotoCornerOptions();
        var filePath = Path.Combine(_configDirectory, "print_settings.yaml");

        try
        {
            if (File.Exists(filePath))
                options = PhotoCornerConfigParser.Parse(File.ReadAllText(filePath));
        }
        catch (Exception ex)
        {
            // 配置错误不阻断打印：回退默认值并告警（与 document_output.yaml 同口径）
            Serilog.Log.Warning(ex, "[ConfigService] 解析 print_settings.yaml 照片特殊位置失败，回退默认值");
            options = new PhotoCornerOptions();
        }

        options.Normalize();
        Serilog.Log.Information(
            "[ConfigService] 照片特殊位置: Corner={Corner}, {Width}×{Height}mm, 距边 {MarginX}/{MarginY}mm",
            options.Corner, options.WidthMm, options.HeightMm, options.MarginXMm, options.MarginYMm);

        _photoCornerOptions = options;
        return options;
    }

    public DocumentOutputOptions GetDocumentOutputOptions()
    {
        if (_documentOutputOptions != null)
            return _documentOutputOptions;

        var options = new DocumentOutputOptions();
        var filePath = Path.Combine(_configDirectory, "document_output.yaml");

        // 1) 用户级覆盖（「系统设置」选择的目录，存 AppData，升级/重装不丢）优先
        var overrideDirectory = ReadUserOutputOverride();
        if (!string.IsNullOrWhiteSpace(overrideDirectory))
        {
            options.BaseDirectory = overrideDirectory;
            options.IsUserOverride = true;
        }

        try
        {
            if (File.Exists(filePath))
            {
                var deserializer = new DeserializerBuilder()
                    .WithNamingConvention(UnderscoredNamingConvention.Instance)
                    .IgnoreUnmatchedProperties()
                    .Build();
                var dto = deserializer.Deserialize<DocumentOutputYamlDto>(File.ReadAllText(filePath));

                var raw = dto?.Output?.BaseDirectory?.Trim();
                if (!options.IsUserOverride && !string.IsNullOrWhiteSpace(raw))
                    options.BaseDirectory = ResolveOutputPlaceholders(raw);

                var tempDir = dto?.Output?.Subdirectories?.Temp?.Trim();
                if (!string.IsNullOrWhiteSpace(tempDir))
                    options.TempSubdirectory = tempDir;

                if (dto?.Output?.Cleanup?.TempFileRetentionHours > 0)
                    options.TempFileRetentionHours = dto.Output.Cleanup.TempFileRetentionHours.Value;
                if (dto?.Output?.Cleanup?.MaxTempFiles > 0)
                    options.MaxTempFiles = dto.Output.Cleanup.MaxTempFiles.Value;
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[ConfigService] 解析 document_output.yaml 失败，回退历史输出目录");
        }

        // 回退口径：yaml 缺失/损坏时保持历史行为（相对"输出"目录），不阻断启动
        if (string.IsNullOrWhiteSpace(options.BaseDirectory))
            options.BaseDirectory = Path.GetFullPath("输出");
        else
            options.BaseDirectory = Path.GetFullPath(options.BaseDirectory);

        Serilog.Log.Information("[ConfigService] 文档输出根: {Root}（{Source}）, 预览临时目录: {Temp}",
            options.BaseDirectory,
            options.IsUserOverride ? "用户自定义" : "默认配置",
            Path.Combine(options.BaseDirectory, options.TempSubdirectory));

        _documentOutputOptions = options;
        return options;
    }

    /// <summary>用户级输出根覆盖文件（AppData，升级/重装不丢；不写安装目录，规避 Program Files 权限与升级覆盖）</summary>
    private static string UserOutputOverridePath =>
        Path.Combine(FileSystem.AppDataDirectory, "document_output.user.json");

    /// <summary>读取用户覆盖的输出根；无文件/损坏/为空均返回 null（回退 yaml）</summary>
    private static string? ReadUserOutputOverride()
    {
        try
        {
            var path = UserOutputOverridePath;
            if (!File.Exists(path))
                return null;

            var dto = JsonSerializer.Deserialize<UserOutputOverrideDto>(File.ReadAllText(path));
            var raw = dto?.BaseDirectory?.Trim();
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            var resolved = ResolveOutputPlaceholders(raw);
            return string.IsNullOrWhiteSpace(resolved) ? null : Path.GetFullPath(resolved);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[ConfigService] 读取输出根用户覆盖失败，回退 yaml 配置");
            return null;
        }
    }

    /// <summary>
    /// 保存用户选择的输出根（写用户级覆盖文件并使缓存失效；不改 config/document_output.yaml）。
    /// 调用方随后须调用 OutputPathHelper.Configure 生效，必要时触发 OutputRootMigrationService 迁移。
    /// </summary>
    public void SetDocumentOutputBaseDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            throw new ConfigurationException("DocumentOutputOptions.BaseDirectory", "输出目录不能为空");

        var fullPath = Path.GetFullPath(directory.Trim());
        var dto = new UserOutputOverrideDto
        {
            BaseDirectory = fullPath,
            UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
        };
        File.WriteAllText(UserOutputOverridePath,
            JsonSerializer.Serialize(dto,
                new JsonSerializerOptions { WriteIndented = true }));

        _documentOutputOptions = null;
        Serilog.Log.Information("[ConfigService] 文档输出根已由用户改为: {Root}", fullPath);
    }

    /// <summary>恢复默认输出根（删除用户覆盖文件，回退 config/document_output.yaml）</summary>
    public void ResetDocumentOutputBaseDirectory()
    {
        try
        {
            if (File.Exists(UserOutputOverridePath))
                File.Delete(UserOutputOverridePath);
        }
        catch (Exception ex)
        {
            throw new ConfigurationException("DocumentOutputOptions.BaseDirectory", $"删除输出根覆盖文件失败: {ex.Message}");
        }

        _documentOutputOptions = null;
        Serilog.Log.Information("[ConfigService] 文档输出根已恢复为默认配置");
    }

    /// <summary>document_output.user.json DTO（用户级输出根覆盖）</summary>
    private sealed class UserOutputOverrideDto
    {
        public string? BaseDirectory { get; set; }
        public string? UpdatedAt { get; set; }
    }

    /// <summary>展开输出根占位符：{Documents} → 用户文档目录、{AppData} → 应用数据目录。
    /// Android 无共享「文档」目录写权限，{Documents} 一律落应用私有存储。</summary>
    private static string ResolveOutputPlaceholders(string raw)
    {
#if ANDROID
        var documents = FileSystem.AppDataDirectory;
#else
        var documents = Environment.GetFolderPath(global::System.Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrWhiteSpace(documents))
            documents = FileSystem.AppDataDirectory;
#endif
        return raw
            .Replace("{Documents}", documents, StringComparison.OrdinalIgnoreCase)
            .Replace("{documents}", documents, StringComparison.OrdinalIgnoreCase)
            .Replace("{AppData}", FileSystem.AppDataDirectory, StringComparison.OrdinalIgnoreCase)
            .Replace("{appdata}", FileSystem.AppDataDirectory, StringComparison.OrdinalIgnoreCase);
    }

}
