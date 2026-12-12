using NewCosmos.Models.NavigationData;
using NewCosmos.ViewModels.Reprint;

namespace NewCosmos.Pages.Mobile;

/// <summary>手机端·历史补打中心：单列“搜索→人→分类→记录→模板→打印”流程，复用桌面 ViewModel。</summary>
public partial class MobileUnifiedReprintPage : ContentPage
{
    private readonly UnifiedReprintViewModel _viewModel;

    public MobileUnifiedReprintPage(UnifiedReprintViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        BindingContext = _viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.OnAppearingAsync();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _viewModel.OnDisappearing();

        // 真正离开补打中心时清空打印上下文，避免 FieldData/TableData 中的 PII 驻留。
        var stack = Helpers.WindowNavigator.CurrentNavigation?.NavigationStack;
        if (stack == null || !stack.Contains(this))
        {
            PrintNavigationData.Clear();
        }
    }
}
