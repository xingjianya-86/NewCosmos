using NewCosmos.ViewModels.Base;
using NewCosmos.ViewModels.ChangeManagement;

namespace NewCosmos.Pages.ChangeManagement;

public partial class SupportChangePage : ContentPage, IParameterizedPage<long>
{
    private readonly SupportChangeViewModel _viewModel;

    public SupportChangePage(SupportChangeViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        BindingContext = _viewModel;
    }

    /// <summary>导航参数入口（接口显式实现，仅经 NavigateToPageAsync 单一通道调用）</summary>
    Task IParameterizedPage<long>.SetParameterAsync(long applicationId)
        => _viewModel.LoadDataAsync(applicationId);
}
