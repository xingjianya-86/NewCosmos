using Microsoft.Maui.Controls.Shapes;

namespace NewCosmos.Components;

public partial class LoadingOverlay : ContentView
{
    public static readonly BindableProperty IsLoadingProperty =
        BindableProperty.Create(nameof(IsLoading), typeof(bool), typeof(LoadingOverlay), false);

    public static readonly BindableProperty LoadingTextProperty =
        BindableProperty.Create(nameof(LoadingText), typeof(string), typeof(LoadingOverlay), "加载中...");

    public static readonly BindableProperty ShowProgressProperty =
        BindableProperty.Create(nameof(ShowProgress), typeof(bool), typeof(LoadingOverlay), false);

    public static readonly BindableProperty ProgressProperty =
        BindableProperty.Create(nameof(Progress), typeof(double), typeof(LoadingOverlay), 0.0);

    public bool IsLoading
    {
        get => (bool)GetValue(IsLoadingProperty);
        set => SetValue(IsLoadingProperty, value);
    }

    public string LoadingText
    {
        get => (string)GetValue(LoadingTextProperty);
        set => SetValue(LoadingTextProperty, value);
    }

    public bool ShowProgress
    {
        get => (bool)GetValue(ShowProgressProperty);
        set => SetValue(ShowProgressProperty, value);
    }

    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public LoadingOverlay()
    {
        InitializeComponent();
        ApplyMobileTheme();
    }

    /// <summary>
    /// 手机端：白卡 + 蓝色加载环（与移动端四栏同一视觉）；桌面端保持纸墨样式。
    /// </summary>
    private void ApplyMobileTheme()
    {
        if (Microsoft.Maui.Devices.DeviceInfo.Idiom != Microsoft.Maui.Devices.DeviceIdiom.Phone)
            return;

        var primary = Res("MobilePrimary") ?? Color.FromArgb("#2563EB");
        CardBorder.BackgroundColor = Res("MobileCardBackground") ?? Colors.White;
        CardBorder.Stroke = Res("MobileLine") ?? Color.FromArgb("#E5E7EB");
        CardBorder.StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(18) };
        RingBorder.Stroke = primary;
        Spinner.Color = primary;
        ProgressView.ProgressColor = primary;
        PercentLabel.TextColor = primary;
        LoadingTextLabel.TextColor = Res("MobileTextPrimary") ?? Color.FromArgb("#111827");
    }

    private static Color? Res(string key) =>
        Application.Current?.Resources.TryGetValue(key, out var v) == true && v is Color c ? c : null;
}
