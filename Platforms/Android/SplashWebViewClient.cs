using System.Globalization;
using Android.Webkit;
using NewCosmos.Services.Core;

namespace NewCosmos.Platforms.Android;

/// <summary>
/// 启动动画 Android WebView 客户端：
/// 1) 把虚拟主机 https://splash.newcosmos.local/* 映射到 APK assets\splash\（config.js 与背景图由内存提供），
///    这样动画里的 fetch('audio/*.mp3') 走 https 同源，不受 file:// 限制；
/// 2) 拦截 newcosmos-splash:// 桥协议，交给页面放行启动闸门；
/// 3) 其余请求/导航原样交还给 MAUI 自己的 WebViewClient，保留 Navigating/Navigated 事件。
/// </summary>
public sealed class SplashWebViewClient : WebViewClient
{
    private const string BridgeSchemePrefix = "newcosmos-splash://";
    private const string AssetRoot = "splash/";

    private readonly ISplashAssetsService _assets;
    private readonly Action<string> _onBridge;
    private readonly WebViewClient? _inner;

    public SplashWebViewClient(ISplashAssetsService assets, Action<string> onBridge, WebViewClient? inner)
    {
        _assets = assets;
        _onBridge = onBridge;
        _inner = inner;
    }

    public override bool ShouldOverrideUrlLoading(global::Android.Webkit.WebView? view, IWebResourceRequest? request)
    {
        var url = request?.Url?.ToString();
        if (!string.IsNullOrEmpty(url) && url.StartsWith(BridgeSchemePrefix, StringComparison.OrdinalIgnoreCase))
        {
            _onBridge(url);
            return true;
        }

        return _inner?.ShouldOverrideUrlLoading(view, request) ?? false;
    }

    public override WebResourceResponse? ShouldInterceptRequest(global::Android.Webkit.WebView? view, IWebResourceRequest? request)
    {
        var uri = request?.Url;
        if (uri != null && string.Equals(uri.Host, ISplashAssetsService.VirtualHost, StringComparison.OrdinalIgnoreCase))
        {
            var path = uri.Path?.TrimStart('/') ?? string.Empty;
            var bytes = _assets.TryReadVirtualFile(path);

            if (bytes == null)
            {
                // 返回 200 空正文会让脚本静默黑屏；返回 404 并留痕，便于定位缺失资产。
                Serilog.Log.Error("[SplashWebViewClient] 虚拟主机资产缺失: {Path}", path);
                return new WebResourceResponse("text/plain", "utf-8", 404, "Not Found",
                    new Dictionary<string, string>(), new MemoryStream(Array.Empty<byte>()));
            }

            var mime = GetMimeType(path);

            // 视频（media/stardust.mp4）在 Android WebView 走媒体加载器：需正确的 video/mp4
            // 与 Range/206 应答；否则 <video> 触发 error，星尘闭眼过场播不出来。
            var range = ParseRange(request?.RequestHeaders, bytes.Length);
            if (range is { } part)
            {
                var length = part.End - part.Start + 1;
                var partialHeaders = new Dictionary<string, string>
                {
                    ["Cache-Control"] = "no-store",
                    ["Accept-Ranges"] = "bytes",
                    ["Content-Range"] = $"bytes {part.Start}-{part.End}/{bytes.Length}",
                    ["Content-Length"] = length.ToString(CultureInfo.InvariantCulture)
                };
                return new WebResourceResponse(mime, null, 206, "Partial Content", partialHeaders,
                    new MemoryStream(bytes, part.Start, length, writable: false));
            }

            var headers = new Dictionary<string, string>
            {
                ["Cache-Control"] = "no-store",
                ["Accept-Ranges"] = "bytes",
                ["Content-Length"] = bytes.Length.ToString(CultureInfo.InvariantCulture)
            };
            return new WebResourceResponse(mime, null, 200, "OK", headers, new MemoryStream(bytes));
        }

        return _inner?.ShouldInterceptRequest(view, request);
    }

    /// <summary>
    /// 解析单段 Range 请求头（bytes=start-end / bytes=start- / bytes=-suffix）。
    /// 多段、格式非法或起点越界返回 null → 按整段 200 返回（浏览器可接受）。
    /// </summary>
    private static (int Start, int End)? ParseRange(IDictionary<string, string>? requestHeaders, int total)
    {
        if (requestHeaders == null || total <= 0)
            return null;

        string? range = null;
        foreach (var header in requestHeaders)
        {
            if (string.Equals(header.Key, "Range", StringComparison.OrdinalIgnoreCase))
            {
                range = header.Value;
                break;
            }
        }

        if (string.IsNullOrWhiteSpace(range) || !range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
            return null;

        var spec = range.Substring("bytes=".Length).Trim();
        if (spec.Length == 0 || spec.Contains(','))
            return null;

        var dash = spec.IndexOf('-');
        if (dash < 0)
            return null;

        var startText = spec[..dash].Trim();
        var endText = spec[(dash + 1)..].Trim();

        int start;
        int end;
        if (startText.Length == 0)
        {
            // bytes=-N：最后 N 字节
            if (!int.TryParse(endText, NumberStyles.None, CultureInfo.InvariantCulture, out var suffix) || suffix <= 0)
                return null;
            start = Math.Max(0, total - suffix);
            end = total - 1;
        }
        else
        {
            if (!int.TryParse(startText, NumberStyles.None, CultureInfo.InvariantCulture, out start)
                || start < 0 || start >= total)
                return null;

            if (endText.Length == 0)
            {
                end = total - 1;
            }
            else if (!int.TryParse(endText, NumberStyles.None, CultureInfo.InvariantCulture, out end)
                     || end < start)
            {
                return null;
            }
            else
            {
                end = Math.Min(end, total - 1);
            }
        }

        return (start, end);
    }

    private static string GetMimeType(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".html" => "text/html",
            ".css" => "text/css",
            ".js" => "application/javascript",
            ".mp3" => "audio/mpeg",
            ".mp4" => "video/mp4",
            ".png" => "image/png",
            ".webp" => "image/webp",
            ".svg" => "image/svg+xml",
            _ => "application/octet-stream"
        };
    }
}
