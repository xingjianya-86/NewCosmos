using NewCosmos.Models.Entities;
using NewCosmos.Models.Results;

namespace NewCosmos.Services.Domain.Printing;

/// <summary>
/// 推送打印任务构建服务：解析模板并构建字段快照后入队。
/// 手机端调用本服务，避免在手机侧直接依赖打印执行链路。
/// </summary>
public interface IPrintJobFactory
{
    /// <summary>按请求入队（若未提供 TemplateId 则按业务类型+分类解析模板）。</summary>
    Task<Result<PrintJob>> EnqueueAsync(PrintJobRequest request, CancellationToken ct = default);

    /// <summary>
    /// 解析并固化定向推送目标（方案A）：模板/字段不含 SIGNATURE_* 占位时，
    /// 先按本机 machine_name 查 nc_sys_print_devices，查不到再回退按**当前账号的打印机绑定**
    /// （nc_sys_printer_bindings → 设备 + 打印机，手机/未注册本机的机器走这条）写入 target_*；
    /// 仍解析不到返回 false、target 留 NULL（交本机打印代理消费，Web 侧已对 NULL 兜底认领）。
    /// 已解析或已置 SkipTargetResolution 时不重复查询。
    /// </summary>
    /// <param name="ignoreOutputMode">
    /// true = 跳过 OutputMode=Local 的早退（入队动作本身已是"推给别人打"，不该再受本地打印开关约束）；
    /// false = 保持 Local 模式不解析（QueuePrintRunner 决定本地还是队列时用）。
    /// </param>
    Task<bool> TryResolveTargetAsync(
        PrintJobRequest request, bool ignoreOutputMode = false, CancellationToken ct = default);

    /// <summary>临时救助推送打印（构建单据字段后入队；copies 缺省时取模板配置的默认份数）。</summary>
    Task<Result<PrintJob>> EnqueueTempReliefAsync(
        long applicationId,
        int? copies = null,
        bool isDuplex = false,
        string? printerName = null,
        CancellationToken ct = default);

    /// <summary>高龄津贴推送打印（classification：新增 / Stop / Review 等）。</summary>
    Task<Result<PrintJob>> EnqueueElderlyAsync(
        long applicationId,
        string classification,
        int copies = 1,
        bool isDuplex = false,
        string? printerName = null,
        CancellationToken ct = default);
}
