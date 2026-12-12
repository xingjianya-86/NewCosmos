#if WINDOWS
using System.Runtime.InteropServices;
using NewCosmos.Constants;
using NewCosmos.Helpers;
using NewCosmos.Models.Options;
using NewCosmos.Models.Results;
using NewCosmos.Services.Core;
using NewCosmos.Services.Templates;

namespace NewCosmos.Services.Domain.Printing;

/// <summary>
/// 照片打印服务实现（PC 端，无模板）：入参 WebP/JPEG/PNG 统一转 JPEG，Word COM 建空白文档 →
/// 按版式插入并等比缩放 → 存临时 docx → 复用既有打印管线输出。
/// COM 调用统一走 <see cref="OfficeComWorker"/>（STA 串行 + 超时保护），与 WordEngine 同源。
/// </summary>
public class PhotoPrintService : IPhotoPrintService
{
    /// <summary>毫米 → Word 点（1/72 英寸）。</summary>
    private const float MmToPoints = 72f / 25.4f;

    private readonly ILoggerService _logger;
    private readonly StorageOptions _storageOptions;
    private readonly IConfigService _configService;

    public PhotoPrintService(ILoggerService logger, StorageOptions storageOptions, IConfigService configService)
    {
        _logger = logger;
        _storageOptions = storageOptions ?? throw new ArgumentNullException(nameof(storageOptions));
        _configService = configService ?? throw new ArgumentNullException(nameof(configService));
    }

    public async Task<Result> PrintPhotoAsync(
        byte[] photoData,
        string? layout,
        string? printerName,
        bool isDuplex,
        int copies,
        string? captionName,
        string? captionIdCard,
        string? captionCategory,
        CancellationToken ct = default)
    {
        if (photoData == null || photoData.Length == 0)
            return Result.Failure(ErrorCodes.VALIDATION_FAILED, "照片数据为空，无法打印");

        if (!ImageTranscoder.TryToJpeg(photoData, out var printJpeg))
            return Result.Failure(ErrorCodes.PRINT_FAILED, "照片格式无法转换为打印格式");

        // 纸面抬头（2026-11-15）：姓名 ｜ 身份证号 ｜ 照片类别；三者全空 → 不插行，行为与旧版一致。
        // 「特殊位置」模式固定不出抬头（只出照片），避免与角落照片重叠。
        var isCorner = PhotoLayoutConstants.IsCorner(layout);
        var caption = BuildCaption(captionName, captionIdCard, captionCategory);
        var hasCaption = !isCorner && caption.Length > 0;
        var cornerOptions = isCorner ? _configService.GetPhotoCornerOptions() : null;

        // 特殊位置 cover：先按目标宽高比居中裁剪，再装入同一框 → 打印尺寸严格等于配置宽高，
        // 同时避免 Word/GDI+ 各自裁剪语义差异（不拉伸、不变形）。
        if (isCorner && cornerOptions!.IsCover)
        {
            if (!ImageTranscoder.TryCropToAspect(
                    printJpeg, cornerOptions.WidthMm, cornerOptions.HeightMm, out var cropped))
            {
                return Result.Failure(ErrorCodes.PRINT_FAILED, "照片按证件照比例裁剪失败，无法打印");
            }
            printJpeg = cropped;
        }

        var imgPath = string.Empty;
        var docxPath = string.Empty;
        try
        {
            // 1) 照片字节落临时文件（AddPicture 按文件插入，SaveWithDocument 内嵌进 docx）
            imgPath = TemplateEngineHelpers.NewTempFilePath(_storageOptions, ".jpg", prefix: "photo_");
            await File.WriteAllBytesAsync(imgPath, printJpeg, ct);

            // 2) 建空白文档 →（特殊位置：浮动图片定角）或（常规：抬头行 + 文末插图）→ 存临时 docx
            //    COM 在 STA worker 上串行执行；特殊位置不插抬头，避免与角落照片重叠。
            docxPath = TemplateEngineHelpers.NewTempFilePath(_storageOptions, ".docx", prefix: "photo_print_");
            var fullDocx = Path.GetFullPath(docxPath);
            var (boxW, boxH) = PhotoLayoutConstants.GetBox(layout);
            // 有抬头时给照片预留抬头行高（≈30 点），避免整页版式加行后照片被挤到第二页
            var effectiveBoxH = hasCaption ? Math.Max(boxH - 30f, 100f) : boxH;

            await OfficeComWorker.Instance.InvokeAsync<object?>("照片打印排版", OfficeAppKind.Word, ctx =>
            {
                var app = ctx.App;
                dynamic? doc = null;
                dynamic? shape = null;
                try
                {
                    doc = app.Documents.Add();
                    ctx.DocumentOpened();

                    // 标准页边距（36 点 = 0.5 英寸），给照片留白
                    try
                    {
                        dynamic ps = doc.PageSetup;
                        ps.TopMargin = 36f; ps.BottomMargin = 36f;
                        ps.LeftMargin = 36f; ps.RightMargin = 36f;
                    }
                    catch
                    {
                        // 页边距设置失败不影响出图（用文档默认边距）
                    }

                    if (isCorner)
                    {
                        // 特殊位置：照片作为浮动图形锚定到纸张页面，按配置的角落/尺寸/边距定位
                        InsertCornerPicture(doc, imgPath, cornerOptions!, _logger);
                    }
                    else
                    {
                        // 文首插入抬头行（居中加粗 12pt；格式化失败仅降级为普通文本，不阻断出图）
                        if (hasCaption)
                        {
                            try
                            {
                                dynamic capRange = doc.Range(0, 0);
                                capRange.InsertAfter(caption + "\r");
                                capRange.ParagraphFormat.Alignment = 1;  // wdAlignParagraphCenter
                                capRange.Font.Bold = true;
                                capRange.Font.Size = 12;
                            }
                            catch (Exception ex)
                            {
                                _logger.Warn($"照片打印：抬头行插入失败（继续出图）: {ex.Message}");
                            }
                        }

                        // 照片插到文末（有抬头时即抬头之后的下一行）
                        dynamic range = doc.Range(doc.Content.End - 1, doc.Content.End - 1);
                        shape = doc.InlineShapes.AddPicture(imgPath, false, true, range);

                        // 按版式包围盒等比缩放（不放大失真由调用方保证照片分辨率；此处统一 fit-in-box）
                        try
                        {
                            float w = shape.Width;
                            float h = shape.Height;
                            if (w > 0 && h > 0)
                            {
                                float scale = Math.Min(boxW / w, effectiveBoxH / h);
                                shape.Width = w * scale;
                                shape.Height = h * scale;
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.Warn($"照片打印：按版式缩放失败（保留原尺寸）: {ex.Message}");
                        }
                    }

                    doc.SaveAs2(fullDocx);
                    return null;
                }
                finally
                {
                    try { if (shape != null) Marshal.ReleaseComObject(shape); } catch { /* 忽略 */ }
                    try { if (doc != null) doc.Close(false); } catch { /* 忽略 */ }
                    try { if (doc != null) Marshal.ReleaseComObject(doc); } catch { /* 忽略 */ }
                    try { ctx.DocumentClosed(); } catch { /* 忽略 */ }
                }
            }, ct: ct);

            if (!File.Exists(docxPath))
                return Result.Failure(ErrorCodes.PRINT_FAILED, "照片排版文档未生成，无法打印");

            // 3) 复用既有 Word 打印管线输出
            await OfficeComDocuments.PrintFileAsync(
                OfficeAppKind.Word, docxPath, printerName ?? string.Empty, isDuplex, copies, _logger, ct);

            _logger.Info($"照片打印完成: Layout={PhotoLayoutConstants.GetDisplayName(layout)}, Copies={copies}");
            return Result.Success();
        }
        catch (OperationCanceledException)
        {
            return Result.Failure(ErrorCodes.PRINT_FAILED, "照片打印已取消");
        }
        catch (BusinessException be)
        {
            _logger.Error($"照片打印失败: {be.Message}");
            return Result.Failure(be.ErrorCode, be.Message ?? "照片打印失败");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "照片打印异常");
            return Result.Failure(ErrorCodes.PRINT_FAILED, $"照片打印失败: {ex.Message}");
        }
        finally
        {
            TemplateEngineHelpers.TryDeleteFile(imgPath, _logger, "PhotoPrintService");
            TemplateEngineHelpers.TryDeleteFile(docxPath, _logger, "PhotoPrintService");
        }
    }

    /// <summary>
    /// 插入「特殊位置」照片：固定 A4 竖版，浮动图片锚定到纸张页面，按配置角落/毫米尺寸/边距定位。
    /// cover 模式已在调用前按目标比例裁剪，此处等比装入框内；contain 模式完整不裁剪（可能小于框）。
    /// COM 对象在本方法内释放；定位失败抛异常由外层统一转打印失败，避免错位静默出图。
    /// </summary>
    private static void InsertCornerPicture(dynamic doc, string imgPath, PhotoCornerOptions options, ILoggerService logger)
    {
        dynamic? shape = null;
        try
        {
            dynamic ps = doc.PageSetup;
            // 特殊位置固定 A4 竖版：不能依赖 Word/打印机默认纸张（可能是 Letter）
            try
            {
                ps.PaperSize = 7; // wdPaperA4
            }
            catch (Exception ex)
            {
                logger.Warn($"照片特殊位置：设置 A4 纸张失败（按当前纸张继续）: {ex.Message}");
                try
                {
                    ps.PageWidth = 595.3f;  // A4 宽（点）
                    ps.PageHeight = 841.9f; // A4 高（点）
                }
                catch (Exception inner)
                {
                    logger.Warn($"照片特殊位置：强制 A4 页面尺寸失败（按当前纸张继续）: {inner.Message}");
                }
            }

            var pageWidth = (float)ps.PageWidth;
            var pageHeight = (float)ps.PageHeight;
            if (pageWidth <= 0 || pageHeight <= 0)
                throw new InvalidOperationException("Word 页面尺寸无效，无法定位特殊位置");

            var boxWidth = options.WidthMm * MmToPoints;
            var boxHeight = options.HeightMm * MmToPoints;
            var (leftMm, topMm) = options.GetOffsetMm(pageWidth / MmToPoints, pageHeight / MmToPoints);
            var boxLeft = leftMm * MmToPoints;
            var boxTop = topMm * MmToPoints;

            shape = doc.Shapes.AddPicture(imgPath, false, true, 0f, 0f);
            float sourceWidth = shape.Width;
            float sourceHeight = shape.Height;
            if (sourceWidth <= 0 || sourceHeight <= 0)
                throw new InvalidOperationException("照片尺寸无效，无法定位特殊位置");

            // 等比装入配置框；贴齐目标外角（右/下角由框边反推，避免因照片比例留下外侧空隙）
            var scale = Math.Min(boxWidth / sourceWidth, boxHeight / sourceHeight);
            var drawWidth = sourceWidth * scale;
            var drawHeight = sourceHeight * scale;
            var left = options.IsRight ? boxLeft + boxWidth - drawWidth : boxLeft;
            var top = options.IsBottom ? boxTop + boxHeight - drawHeight : boxTop;

            shape.Width = drawWidth;
            shape.Height = drawHeight;
            shape.WrapFormat.Type = 3;               // wdWrapNone：浮动于文字上方
            shape.RelativeHorizontalPosition = 1;    // wdRelativeHorizontalPositionPage
            shape.RelativeVerticalPosition = 1;      // wdRelativeVerticalPositionPage
            shape.LockAnchor = true;
            shape.Left = left;
            shape.Top = top;

            logger.Info(
                $"照片特殊位置排版: Corner={options.Corner}, Fit={options.FitMode}, " +
                $"{options.WidthMm}×{options.HeightMm}mm, 距边 {options.MarginXMm}/{options.MarginYMm}mm, " +
                $"实际 {drawWidth / MmToPoints:F1}×{drawHeight / MmToPoints:F1}mm");
        }
        finally
        {
            try { if (shape != null) Marshal.ReleaseComObject(shape); }
            catch (Exception ex) { logger.Debug($"照片特殊位置：释放 COM 图片对象失败: {ex.Message}"); }
        }
    }

    /// <summary>
    /// 纸面抬头文本：姓名 ｜ 身份证号 ｜ 照片类别——只拼有值字段；
    /// 三者全空返回空串（调用方据此不插抬头行，维持旧版行为）。
    /// </summary>
    private static string BuildCaption(string? name, string? idCard, string? category)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(name)) parts.Add($"姓名：{name.Trim()}");
        if (!string.IsNullOrWhiteSpace(idCard)) parts.Add($"身份证号：{idCard.Trim()}");
        if (!string.IsNullOrWhiteSpace(category)) parts.Add($"照片类别：{category.Trim()}");
        return string.Join(" ｜ ", parts);
    }
}
#endif
