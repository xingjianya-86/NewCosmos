using NewCosmos.Models.Requests;
using NewCosmos.ViewModels.ArchiveManagement;
using NewCosmos.ViewModels.Base;

namespace NewCosmos.Pages.Mobile;

/// <summary>
/// 手机端「档案照片」页（Android 专用布局）：单列、两列按钮、底部固定操作栏。
/// PageResolver 在 Android 优先解析本页；桌面仍用 ArchivePhotoQueryPage。
/// 命令与业务逻辑全部复用 <see cref="ArchivePhotoQueryViewModel"/>，本页只负责排版。
/// </summary>
public partial class MobileArchivePhotoPage : ContentPage, IParameterizedPage<ArchivePhotoQueryParameter>
{
    private readonly ArchivePhotoQueryViewModel _viewModel;

    public MobileArchivePhotoPage(ArchivePhotoQueryViewModel viewModel)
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

    Task IParameterizedPage<ArchivePhotoQueryParameter>.SetParameterAsync(ArchivePhotoQueryParameter parameter)
    {
        _viewModel.ApplyParameter(parameter);
        return Task.CompletedTask;
    }
}
