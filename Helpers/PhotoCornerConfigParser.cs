using NewCosmos.Models.Options;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace NewCosmos.Helpers;

/// <summary>
/// print_settings.yaml 的 photo_corner 段解析（纯函数，便于单测）。
/// 只取照片特殊位置段，其余打印/COM 配置由各自模块读取；解析失败由调用方回退默认值。
/// </summary>
public static class PhotoCornerConfigParser
{
    /// <summary>解析 YAML 文本中的 photo_corner；缺段/空文本返回默认值并已 Normalize。</summary>
    public static PhotoCornerOptions Parse(string? yamlText)
    {
        var options = new PhotoCornerOptions();
        if (string.IsNullOrWhiteSpace(yamlText))
        {
            options.Normalize();
            return options;
        }

        var deserializer = new DeserializerBuilder()
            .WithNamingConvention(UnderscoredNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();
        var dto = deserializer.Deserialize<PrintSettingsYamlDto>(yamlText);
        var section = dto?.PhotoCorner;
        if (section != null)
        {
            if (!string.IsNullOrWhiteSpace(section.Corner))
                options.Corner = section.Corner.Trim();
            if (section.WidthMm is > 0)
                options.WidthMm = (float)section.WidthMm.Value;
            if (section.HeightMm is > 0)
                options.HeightMm = (float)section.HeightMm.Value;
            if (section.MarginXMm is >= 0)
                options.MarginXMm = (float)section.MarginXMm.Value;
            if (section.MarginYMm is >= 0)
                options.MarginYMm = (float)section.MarginYMm.Value;
            if (!string.IsNullOrWhiteSpace(section.FitMode))
                options.FitMode = section.FitMode.Trim();
        }

        options.Normalize();
        return options;
    }

    private sealed class PrintSettingsYamlDto
    {
        public PhotoCornerYamlDto? PhotoCorner { get; set; }
    }

    private sealed class PhotoCornerYamlDto
    {
        [YamlMember(Alias = "corner")]
        public string? Corner { get; set; }

        [YamlMember(Alias = "width_mm")]
        public double? WidthMm { get; set; }

        [YamlMember(Alias = "height_mm")]
        public double? HeightMm { get; set; }

        // 连续大写（XM / YM）在 UnderscoredNamingConvention 下会变成 margin_xmm，
        // 与配置文件里的 margin_x_mm 不匹配，这里显式别名保证用户按文档写的键生效。
        [YamlMember(Alias = "margin_x_mm")]
        public double? MarginXMm { get; set; }

        [YamlMember(Alias = "margin_y_mm")]
        public double? MarginYMm { get; set; }

        [YamlMember(Alias = "fit_mode")]
        public string? FitMode { get; set; }
    }
}
