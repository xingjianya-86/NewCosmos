using NewCosmos.Models.Requests;
using NewCosmos.ViewModels.ArchiveManagement;
using NewCosmos.ViewModels.Base;
#if WINDOWS
using Windows.Storage;
#endif

namespace NewCosmos.Pages.ArchiveManagement;

/// <summary>
/// 档案照片（桌面端）：上半部分与手机端同构（查询 / 扫描识别 / 导出 / 上传类别 / 拍照 / 选择照片 /
/// 待归属 / 全选 / 推送打印 / 打印机选择），下半部分为照片清单 + 右侧预览栏双栏布局。
/// 支持从业务列表（高龄/工作流/月度审核等）带身份证号进入并自动检索。
/// Windows 端另支持把图片文件直接拖进窗口插入（归属人校验与「选择照片」同一链路）。
/// </summary>
public partial class ArchivePhotoQueryPage : ContentPage, IParameterizedPage<ArchivePhotoQueryParameter>
{
    private readonly ArchivePhotoQueryViewModel _viewModel;

    public ArchivePhotoQueryPage(ArchivePhotoQueryViewModel viewModel)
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

#if WINDOWS
    // ────────── 拖拽插入（仅 Windows）──────────
    // MAUI 无跨平台拖放 API，此处是本页唯一的平台代码：
    // 对页面的 WinUI 视图开 AllowDrop → DragOver 置 Copy → Drop 取图片路径 →
    // 回到 ViewModel.InsertFromDroppedPathsAsync（归属人校验、类别判定、入库与按钮插入完全同源）。

    /// <summary>允许拖入的图片扩展名。</summary>
    private static readonly HashSet<string> DropImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif"
    };

    private Microsoft.UI.Xaml.UIElement? _dropTarget;
    private bool _dropHooked;

    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();

        if (Handler?.PlatformView is Microsoft.UI.Xaml.UIElement element)
            HookDragDrop(element);
        else
            UnhookDragDrop();
    }

    private void HookDragDrop(Microsoft.UI.Xaml.UIElement element)
    {
        if (_dropHooked && ReferenceEquals(_dropTarget, element)) return;

        UnhookDragDrop();

        _dropTarget = element;
        element.AllowDrop = true;
        element.DragOver += OnDragOver;
        element.Drop += OnDrop;
        _dropHooked = true;
    }

    private void UnhookDragDrop()
    {
        if (!_dropHooked || _dropTarget == null) return;

        _dropTarget.DragOver -= OnDragOver;
        _dropTarget.Drop -= OnDrop;
        _dropTarget.AllowDrop = false;
        _dropTarget = null;
        _dropHooked = false;
    }

    private static void OnDragOver(object sender, Microsoft.UI.Xaml.DragEventArgs e)
    {
        e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "插入到查询框指定的档案人员";
        e.DragUIOverride.IsContentVisible = true;
    }

    private async void OnDrop(object sender, Microsoft.UI.Xaml.DragEventArgs e)
    {
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var paths = items.OfType<StorageFile>()
                .Select(f => new { f.FileType, f.Path })
                .Where(x => DropImageExtensions.Contains(x.FileType) && !string.IsNullOrEmpty(x.Path))
                .Select(x => x.Path)
                .ToList();

            await _viewModel.InsertFromDroppedPathsAsync(paths);
        }
        catch (Exception ex)
        {
            // 拖放失败不打断页面（按钮插入链路不受影响），但必须给用户可见反馈 + 日志。
            Serilog.Log.Warning(ex, "[ArchivePhotoQueryPage] 拖拽插入照片失败");
            await DisplayAlertAsync("插入失败", $"拖拽的照片未能插入：{ex.Message}", "确定");
        }
    }
#endif
}
