namespace NewCosmos.Models.Options;

/// <summary>
/// 网络与连接配置（config\network.ini）。
/// 仅保留 Cosmos 自身需要的数据库地址、内网识别服务地址与高德 Key；
/// ZeroTier 客户端管理（网络接入、Moon、授权地址等）已独立为 ZTManager。
/// </summary>
public class NetworkOptions
{
    /// <summary>数据库主机（可通过配置向导填写；异网部署时可填 ZeroTier/内网地址）</summary>
    public string DbHost { get; set; } = "127.0.0.1";

    /// <summary>数据库端口</summary>
    public int DbPort { get; set; } = 5432;

    /// <summary>
    /// 内网证件 OCR 识别服务地址（deploy\ocr\ocr_api.py，如 http://192.168.0.2:8788）。
    /// 空 = 未启用识别；图片仅允许发内网端点（§12 PII 边界）。
    /// </summary>
    public string OcrServiceUrl { get; set; } = string.Empty;

    /// <summary>
    /// 高德 Web 服务 Key（村屯坐标在线定位/水印经纬度；空 = 回退 Nominatim）。
    /// 只存本机 network.ini（不入库）；Android 由打包时 assets 内的 network.ini 同步。
    /// </summary>
    public string AmapKey { get; set; } = string.Empty;
}
