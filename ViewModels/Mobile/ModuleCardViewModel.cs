using System.Collections.ObjectModel;
using System.Windows.Input;

namespace NewCosmos.ViewModels.Mobile;

/// <summary>
/// 模块卡片数据（纯数据，不含 UI 类型）：图标/标题/副标题/瓦片底色/点击命令。
/// 视图渲染在 MobileMainPage.xaml 的 DataTemplate 中完成。
/// </summary>
public class ModuleCardViewModel
{
    public string Icon { get; init; } = string.Empty;

    /// <summary>Material Icons 字形（FontFamily=MaterialIconsRound）。</summary>
    public string IconGlyph { get; init; } = string.Empty;

    public string Title { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;

    /// <summary>图标底色（#RRGGBB 字符串，经 StringToColorConverter 转换）</summary>
    public string BgColor { get; init; } = "#FFFFFF";

    /// <summary>瓦片底色（Windows 8 风格磁贴主色）</summary>
    public string AccentColor { get; init; } = "#2563EB";

    /// <summary>瓦片最小高度（瀑布流高低错落）</summary>
    public int MinHeight { get; init; } = 96;

    /// <summary>是否宽瓦片（占满一行）</summary>
    public bool IsWide { get; init; }

    /// <summary>点击命令（AsyncRelayCommand 包装导航方法）</summary>
    public ICommand Command { get; init; } = null!;

    /// <summary>卡片尾部箭头（功能卡 true，模块卡 false）</summary>
    public bool ShowArrow { get; init; }
}

/// <summary>Windows 8 风格磁贴分组：同一分组的卡片在一个 FlexLayout 中换行排列。</summary>
public sealed class MobileTileGroup
{
    public string Title { get; init; } = string.Empty;
    public ObservableCollection<ModuleCardViewModel> Cards { get; } = new();
    public string CountText => $"{Cards.Count} 项";
}
