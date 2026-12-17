namespace NewCosmos.Components;

/// <summary>
/// 模块首页统计胶囊：数值 + 标签，半透明白底嵌于域色渐变头部。
/// 替代三个 HomePage 中 12 枚逐字同构的手写统计块。
/// </summary>
public partial class StatCapsule : ContentView
{
    public static readonly BindableProperty ValueProperty =
        BindableProperty.Create(nameof(Value), typeof(string), typeof(StatCapsule), string.Empty,
            propertyChanged: (b, o, n) => { if (b is StatCapsule v) v.ValueLabel.Text = n as string; });

    public static readonly BindableProperty CaptionProperty =
        BindableProperty.Create(nameof(Caption), typeof(string), typeof(StatCapsule), string.Empty,
            propertyChanged: (b, o, n) => { if (b is StatCapsule v) v.CaptionLabel.Text = n as string; });

    /// <summary>统计值（通常绑定 *Text 属性，失败降级显示 "—"）</summary>
    public string Value
    {
        get => (string)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>统计项名称（含单位）</summary>
    public string Caption
    {
        get => (string)GetValue(CaptionProperty);
        set => SetValue(CaptionProperty, value);
    }

    public static readonly BindableProperty IsLightProperty =
        BindableProperty.Create(nameof(IsLight), typeof(bool), typeof(StatCapsule), false,
            propertyChanged: OnIsLightChanged);

    /// <summary>浅色变体：白底页面统计栏用（InfoSoft 底 + PrimaryDark 数值）；默认深色 Hero 半透明白底</summary>
    public bool IsLight
    {
        get => (bool)GetValue(IsLightProperty);
        set => SetValue(IsLightProperty, value);
    }

    public StatCapsule()
    {
        InitializeComponent();
    }

    private static void OnIsLightChanged(BindableObject b, object o, object n)
    {
        if (b is not StatCapsule v) return;

        if ((bool)n)
        {
            // 手机端：冷灰/蓝统计胶囊；桌面端沿用纸墨风（InfoSoft + PrimaryDark）
            var isPhone = Microsoft.Maui.Devices.DeviceInfo.Idiom == Microsoft.Maui.Devices.DeviceIdiom.Phone;
            if (isPhone)
            {
                v.HostBorder.BackgroundColor = ResolveColor("MobilePrimarySoft", Color.FromArgb("#E8EFFF"));
                v.ValueLabel.TextColor = ResolveColor("MobilePrimary", Color.FromArgb("#2563EB"));
                v.CaptionLabel.TextColor = ResolveColor("MobileTextTertiary", Color.FromArgb("#6B7280"));
                return;
            }

            v.HostBorder.BackgroundColor = ResolveColor("CardBackground", Colors.White);
            v.HostBorder.Stroke = ResolveColor("Line", Color.FromArgb("#E5E7EB"));
            v.HostBorder.StrokeThickness = 1;
            v.ValueLabel.TextColor = ResolveColor("Primary", Color.FromArgb("#2563EB"));
            v.CaptionLabel.TextColor = ResolveColor("TextTertiary", Color.FromArgb("#6B7280"));
        }
        else
        {
            // 深色 Hero：底恒为深色渐变 → 反白字（与 StatValueText/StatLabelText 样式一致，避免切换后回落旧色）
            v.HostBorder.BackgroundColor = Color.FromArgb("#26FFFFFF");
            v.ValueLabel.TextColor = ResolveColor("White", Colors.White);
            v.CaptionLabel.TextColor = ResolveColor("White", Colors.White);
        }
    }

    private static Color ResolveColor(string key, Color fallback) =>
        Application.Current?.Resources.TryGetValue(key, out var v) == true && v is Color c ? c : fallback;
}
