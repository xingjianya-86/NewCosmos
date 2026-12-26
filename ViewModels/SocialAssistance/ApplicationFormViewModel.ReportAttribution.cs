using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NewCosmos.Constants;
using NewCosmos.Services.Core;
using NewCosmos.Services.Domain.Reporting;
using NewCosmos.Services.UserManagement;

namespace NewCosmos.ViewModels.SocialAssistance;

/// <summary>
/// 月报补报归属（report_date）UI：仅已停保档案可见；只调整月报归集周期，不改真实死亡/停保/变更日期。
/// </summary>
public partial class ApplicationFormViewModel
{
    [ObservableProperty]
    private bool _isReportAttributionVisible;

    [ObservableProperty]
    private string _reportAttributionText = string.Empty;

    [ObservableProperty]
    private bool _hasReportAttribution;

    /// <summary>已停保档案顶部提示条（含停保原因/停保日期/死亡日期）</summary>
    [ObservableProperty]
    private bool _isStoppedArchive;

    [ObservableProperty]
    private string _stopArchiveBannerText = string.Empty;

    private async Task LoadReportAttributionAsync(long applicationId, CancellationToken ct = default)
    {
        if (applicationId <= 0)
        {
            IsReportAttributionVisible = false;
            HasReportAttribution = false;
            ReportAttributionText = string.Empty;
            IsStoppedArchive = false;
            StopArchiveBannerText = string.Empty;
            return;
        }

        var result = await _monthlyReportService.GetReportAttributionAsync(applicationId, ct);
        if (result.IsFailure || result.Value is null)
        {
            IsReportAttributionVisible = false;
            HasReportAttribution = false;
            IsStoppedArchive = false;
            StopArchiveBannerText = string.Empty;
            return;
        }

        var info = result.Value;
        HasReportAttribution = info.ReportDate.HasValue;
        IsReportAttributionVisible = string.Equals(info.Status, ApplicationStatusCodes.STOPPED, StringComparison.OrdinalIgnoreCase);
        IsStoppedArchive = IsReportAttributionVisible;
        if (!IsReportAttributionVisible)
        {
            ReportAttributionText = string.Empty;
            StopArchiveBannerText = string.Empty;
            return;
        }

        var actualDate = info.DeathDate ?? info.StopDate;
        var actualText = actualDate.HasValue ? $"实际日期 {actualDate.Value:yyyy-MM-dd}" : "实际日期未登记";
        if (info.ReportDate.HasValue)
        {
            ReportAttributionText = $"月报归属：{info.ReportDate.Value:yyyy年M月}（补报） · {actualText}";
        }
        else
        {
            ReportAttributionText = $"月报归属：按实际日期 · {actualText}";
        }

        var bannerParts = new List<string> { "已停保" };
        if (!string.IsNullOrWhiteSpace(info.StopReason))
            bannerParts.Add(info.StopReason.Trim());
        if (info.StopDate.HasValue)
            bannerParts.Add($"停保日期 {info.StopDate.Value:yyyy-MM-dd}");
        if (info.DeathDate.HasValue)
            bannerParts.Add($"死亡日期 {info.DeathDate.Value:yyyy-MM-dd}");
        StopArchiveBannerText = string.Join(" · ", bannerParts);
    }

    [RelayCommand]
    private async Task AdjustReportAttributionAsync()
    {
        if (_applicationId <= 0) return;

        var dialog = _serviceProvider.GetRequiredService<IDialogService>();
        var userId = App.CurrentUserId;
        if (userId.HasValue)
        {
            var permissionService = _serviceProvider.GetRequiredService<INewPermissionService>();
            if (!await permissionService.HasPermissionAsync(userId.Value, PermissionCodes.CHANGE_MANAGE, CancellationToken.None))
            {
                await dialog.DisplayAlertAsync("提示", "当前账号无「办理信息变更」权限（CHANGE_MANAGE），不能设置月报补报归属。", "确定");
                return;
            }
        }

        var infoResult = await _monthlyReportService.GetReportAttributionAsync(_applicationId, CancellationToken.None);
        if (infoResult.IsFailure || infoResult.Value is null)
        {
            await dialog.DisplayAlertAsync("提示", infoResult.Message ?? "加载月报归属信息失败", "确定");
            return;
        }

        var hasReport = infoResult.Value.ReportDate.HasValue;
        var options = new List<(string Label, int Year, int Month)>();
        var current = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);
        for (var offset = 0; offset < 6; offset++)
        {
            var d = current.AddMonths(-offset);
            options.Add(($"归属 {d:yyyy年M月}（补报）", d.Year, d.Month));
        }

        var actualDate = infoResult.Value.DeathDate ?? infoResult.Value.StopDate;
        var actualText = actualDate.HasValue ? $"实际死亡/停保日期 {actualDate.Value:yyyy-MM-dd} 保持不变。" : "真实业务日期保持不变。";
        var choice = await dialog.DisplayActionSheetAsync(
            $"设置月报补报归属（仅调整月报归集周期，{actualText}）",
            "取消",
            hasReport ? "恢复按实际日期" : null!,
            options.Select(o => o.Label).ToArray());
        if (string.IsNullOrWhiteSpace(choice) || choice == "取消") return;

        int? year = null;
        int? month = null;
        string actionText;
        if (choice == "恢复按实际日期")
        {
            actionText = "确认为该档案恢复按实际业务日期归属月报？（真实日期不变）";
        }
        else
        {
            var match = options.FirstOrDefault(o => o.Label == choice);
            if (match.Label is null) return;
            year = match.Year;
            month = match.Month;
            actionText = $"确认将该档案月报归属设为 {year}年{month}月（补报）？\n仅调整月报归集周期，不改真实死亡/停保/变更日期。";
        }

        var confirm = await dialog.DisplayAlertAsync("确认设置月报归属", actionText, "确定", "取消");
        if (!confirm) return;

        var adjustResult = await _monthlyReportService.AdjustReportAttributionAsync(
            _applicationId, year, month,
            string.IsNullOrWhiteSpace(App.CurrentUserFullName) ? "System" : App.CurrentUserFullName,
            CancellationToken.None);
        if (adjustResult.IsFailure)
        {
            await dialog.DisplayAlertAsync("设置失败", adjustResult.Message ?? "设置月报补报归属失败", "确定");
            return;
        }

        await LoadReportAttributionAsync(_applicationId);
        await dialog.DisplayAlertAsync("成功",
            year.HasValue ? $"已设置月报补报归属：{year}年{month}月" : "已恢复按实际业务日期归属", "确定");
    }
}
