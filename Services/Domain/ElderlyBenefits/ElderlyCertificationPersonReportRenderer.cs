using System.Globalization;
using System.Text;
using NewCosmos.Constants;
using NewCosmos.Helpers;
using NewCosmos.Models.Results;
using PdfSharp;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using SkiaSharp;

namespace NewCosmos.Services.Domain.ElderlyBenefits;

/// <summary>
/// 高龄年度认证个人报告单 PDF 渲染器（A4 纵向、一人一页）。
/// 照片库存 WebP，PDFsharp 不能直接解码，先经 SkiaSharp 转 JPEG 再插入。
/// </summary>
public static class ElderlyCertificationPersonReportRenderer
{
    static ElderlyCertificationPersonReportRenderer()
    {
        PdfSharpLicenseBootstrap.EnsureLoaded();
    }

    private const double PageMargin = 46;
    private const double TitleFontSize = 16;
    private const double SectionFontSize = 10.5;
    private const double BodyFontSize = 9;
    private const double SmallFontSize = 7.5;

    private static readonly XColor LineColor = XColor.FromArgb(0x8A, 0x94, 0x9E);
    private static readonly XColor HeadFill = XColor.FromArgb(0xF2, 0xF4, 0xF6);

    public static Result<byte[]> Render(ElderlyCertificationPersonReport report)
    {
        if (report == null)
            return Result.Failure<byte[]>(ErrorCodes.VALIDATION_FAILED, "报告单数据为空");
        if (!ChinesePdfFontResolver.EnsureRegistered(out var fontError))
            return Result.Failure<byte[]>(ErrorCodes.DOCUMENT_GENERATION_FAILED, fontError ?? "中文字体不可用");

        var keepAlive = new List<IDisposable>();
        try
        {
            using var document = new PdfDocument();
            document.Info.Title = $"{report.Year}年度高龄津贴领取资格认证报告单";
            document.Info.Creator = "民政社会救助管理系统";

            var page = document.AddPage();
            page.Size = PageSize.A4;
            page.Orientation = PageOrientation.Portrait;
            using var gfx = XGraphics.FromPdfPage(page);

            var titleFont = new XFont(ChinesePdfFontResolver.FaceName, TitleFontSize, XFontStyleEx.Bold);
            var sectionFont = new XFont(ChinesePdfFontResolver.FaceName, SectionFontSize, XFontStyleEx.Bold);
            var bodyFont = new XFont(ChinesePdfFontResolver.FaceName, BodyFontSize, XFontStyleEx.Regular);
            var bodyBold = new XFont(ChinesePdfFontResolver.FaceName, BodyFontSize, XFontStyleEx.Bold);
            var smallFont = new XFont(ChinesePdfFontResolver.FaceName, SmallFontSize, XFontStyleEx.Regular);

            var contentWidth = page.Width.Point - PageMargin * 2;

            gfx.DrawString(
                $"{report.Year}年度高龄津贴领取资格认证报告单",
                titleFont, XBrushes.Black,
                new XRect(PageMargin, 30, contentWidth, 26), XStringFormats.TopCenter);

            gfx.DrawString(
                report.CampaignName,
                bodyFont, XBrushes.DimGray,
                new XRect(PageMargin, 58, contentWidth, 14), XStringFormats.TopCenter);

            gfx.DrawString($"报告编号：{report.ReportNo}", smallFont, XBrushes.Black,
                new XRect(PageMargin, 78, contentWidth / 2, 12), XStringFormats.TopLeft);
            gfx.DrawString($"打印时间：{report.GeneratedAt:yyyy-MM-dd HH:mm}", smallFont, XBrushes.Gray,
                new XRect(PageMargin + contentWidth / 2, 78, contentWidth / 2, 12), XStringFormats.TopRight);

            gfx.DrawLine(new XPen(LineColor, 0.8), PageMargin, 94, PageMargin + contentWidth, 94);

            // ── 一、基本信息 ──
            var y = DrawSection(gfx, sectionFont, bodyBold, "一、基本信息", 104, PageMargin, contentWidth);

            var leftX = PageMargin + 8;
            var rowStep = 21;
            var labelWidth = 60;

            // 右上角照片框：给正文预留 x ≤ photoX - 12，避免覆盖右侧字段
            const double photoW = 152;
            const double photoH = 202;
            var photoX = PageMargin + contentWidth - photoW;
            const double photoY = 112;
            var textRight = photoX - 12;
            var textWidth = textRight - leftX;
            const double colGap = 14;
            var halfWidth = (textWidth - colGap) / 2;
            var col2X = leftX + halfWidth + colGap;

            var gender = string.IsNullOrWhiteSpace(report.Gender)
                ? AddressResolver.ExtractGenderFromIdCard(report.IdCard)
                : report.Gender;
            var birthDate = report.BirthDate ?? ExtractBirthDateFromIdCard(report.IdCard);
            var age = report.Age ?? (birthDate is { } bd ? CalculateAge(bd, DateTime.Today) : (int?)null);

            DrawField(gfx, bodyBold, bodyFont, "姓    名", report.Name, leftX, y, labelWidth, halfWidth - labelWidth);
            DrawField(gfx, bodyBold, bodyFont, "性    别", gender, col2X, y, 50, halfWidth - 50);
            y += rowStep;

            DrawField(gfx, bodyBold, bodyFont, "身份证号", report.IdCard, leftX, y, labelWidth, halfWidth - labelWidth);
            DrawField(gfx, bodyBold, bodyFont, "出生日期", birthDate?.ToString("yyyy-MM-dd") ?? "", col2X, y, 56, halfWidth - 56);
            y += rowStep;

            DrawField(gfx, bodyBold, bodyFont, "年    龄", age?.ToString() ?? "", leftX, y, labelWidth, 60);
            DrawField(gfx, bodyBold, bodyFont, "月标准", report.IssueAmount is { } amount ? $"{amount:F2} 元" : "", col2X, y, 56, halfWidth - 56);
            y += rowStep;

            DrawField(gfx, bodyBold, bodyFont, "联系电话", report.Phone, leftX, y, labelWidth, textWidth - labelWidth);
            y += rowStep;

            DrawField(gfx, bodyBold, bodyFont, "享受类别", report.CategoryText, leftX, y, labelWidth, textWidth - labelWidth);
            y += rowStep + 4;

            y = DrawWrappedField(gfx, bodyBold, bodyFont, "户籍地址",
                FormatAddress(report.HukouAddress), leftX, y, labelWidth, textWidth - labelWidth);
            y = DrawWrappedField(gfx, bodyBold, bodyFont, "现居住地址",
                string.IsNullOrWhiteSpace(report.FamilyAddress) ? "未采集" : FormatAddress(report.FamilyAddress),
                leftX, y, labelWidth, textWidth - labelWidth);

            // ── 照片框（右上角） ──
            gfx.DrawRectangle(new XPen(LineColor, 0.9), photoX, photoY, photoW, photoH);

            var image = TryLoadImage(report.PhotoData, keepAlive);
            if (image != null)
            {
                gfx.DrawImage(image, photoX + 3, photoY + 3, photoW - 6, photoH - 6);
            }
            else
            {
                gfx.DrawString("无照片", bodyFont, XBrushes.Gray,
                    new XRect(photoX, photoY + photoH / 2 - 8, photoW, 16), XStringFormats.TopCenter);
            }

            gfx.DrawString("本人手持身份证照片", smallFont, XBrushes.Black,
                new XRect(photoX, photoY + photoH + 4, photoW, 12), XStringFormats.TopCenter);
            if (report.PhotoCapturedAt is { } captured)
            {
                gfx.DrawString($"采集时间：{captured:yyyy-MM-dd HH:mm}", smallFont, XBrushes.Gray,
                    new XRect(photoX - 20, photoY + photoH + 18, photoW + 40, 12), XStringFormats.TopCenter);
            }

            // ── 二、认证情况 ──
            y = Math.Max(y, photoY + photoH + 40);
            y = DrawSection(gfx, sectionFont, bodyBold, "二、认证情况", y, PageMargin, contentWidth);

            leftX = PageMargin + 8;
            DrawField(gfx, bodyBold, bodyFont, "认证方式", report.VerifyMethodText, leftX, y, labelWidth, 140);
            DrawField(gfx, bodyBold, bodyFont, "认证日期", report.VerifiedAt?.ToString("yyyy-MM-dd") ?? "", leftX + 260, y, 60, 120);
            y += rowStep;

            DrawField(gfx, bodyBold, bodyFont, "认证结论", report.CertStatusText, leftX, y, labelWidth, 160);
            DrawField(gfx, bodyBold, bodyFont, "停发决定", report.StopDecisionText, leftX + 260, y, 60, 120);
            y += rowStep;

            DrawField(gfx, bodyBold, bodyFont, "填报人",
                string.IsNullOrWhiteSpace(report.VerifiedBy) ? "—" : report.VerifiedBy,
                leftX, y, labelWidth, textWidth - labelWidth);
            y += rowStep;

            y = DrawWrappedField(gfx, bodyBold, bodyFont, "定位信息", string.IsNullOrWhiteSpace(report.Location)
                ? "（未采集）" : report.Location, leftX, y, labelWidth, 425);
            y = DrawWrappedField(gfx, bodyBold, bodyFont, "备    注", string.IsNullOrWhiteSpace(report.ResultNote)
                ? "" : report.ResultNote, leftX, y, labelWidth, 425);

            // ── 三、审核 ──
            y = Math.Max(y + 10, 640);
            y = DrawSection(gfx, sectionFont, bodyBold, "三、审核", y, PageMargin, contentWidth);
            leftX = PageMargin + 8;

            gfx.DrawString("经办人：________________", bodyFont, XBrushes.Black,
                new XRect(leftX, y + 8, 200, 16), XStringFormats.TopLeft);
            gfx.DrawString("审核人：________________", bodyFont, XBrushes.Black,
                new XRect(leftX + 220, y + 8, 200, 16), XStringFormats.TopLeft);
            gfx.DrawString("日　期：________________", bodyFont, XBrushes.Black,
                new XRect(leftX, y + 30, 200, 16), XStringFormats.TopLeft);

            gfx.DrawString("单位（盖章）：", bodyFont, XBrushes.Black,
                new XRect(leftX + 320, y + 30, 120, 16), XStringFormats.TopLeft);
            gfx.DrawString("柳树镇人民政府民政办", bodyFont, XBrushes.Black,
                new XRect(leftX + 320, y + 50, 160, 16), XStringFormats.TopLeft);

            // 页脚
            gfx.DrawString($"{report.CampaignNo} · 本报告单由系统生成", smallFont, XBrushes.Gray,
                new XRect(PageMargin, page.Height.Point - 36, contentWidth, 12), XStringFormats.TopLeft);
            gfx.DrawString("第 1 页 / 共 1 页", smallFont, XBrushes.Gray,
                new XRect(PageMargin, page.Height.Point - 36, contentWidth, 12), XStringFormats.TopRight);

            using var stream = new MemoryStream();
            document.Save(stream, false);
            return Result.Success(stream.ToArray());
        }
        catch (Exception ex)
        {
            return Result.Failure<byte[]>(
                ErrorCodes.DOCUMENT_GENERATION_FAILED, $"生成认证报告单失败：{ex.Message}");
        }
        finally
        {
            foreach (var item in keepAlive)
            {
                try { item.Dispose(); } catch { /* 忽略释放异常 */ }
            }
        }
    }

    private static double DrawSection(
        XGraphics gfx,
        XFont sectionFont,
        XFont bodyBold,
        string title,
        double y,
        double x,
        double width)
    {
        gfx.DrawRectangle(new XSolidBrush(HeadFill), x, y, width, 20);
        gfx.DrawString(title, sectionFont, XBrushes.Black,
            new XRect(x + 6, y + 4, width - 12, 14), XStringFormats.TopLeft);
        return y + 26;
    }

    private static void DrawField(
        XGraphics gfx,
        XFont labelFont,
        XFont valueFont,
        string label,
        string? value,
        double x,
        double y,
        double labelWidth,
        double valueWidth)
    {
        gfx.DrawString($"{label}：", labelFont, XBrushes.Black,
            new XRect(x, y, labelWidth, 14), XStringFormats.TopLeft);
        gfx.DrawString(value ?? string.Empty, valueFont, XBrushes.Black,
            new XRect(x + labelWidth, y, valueWidth, 14), XStringFormats.TopLeft);
    }

    private static double DrawWrappedField(
        XGraphics gfx,
        XFont labelFont,
        XFont valueFont,
        string label,
        string? value,
        double x,
        double y,
        double labelWidth,
        double valueWidth)
    {
        gfx.DrawString($"{label}：", labelFont, XBrushes.Black,
            new XRect(x, y, labelWidth, 14), XStringFormats.TopLeft);

        var text = value ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text)) return y + 20;

        const double lineHeight = 14;
        var maxChars = Math.Max(8, (int)(valueWidth / 9.5));
        var lines = Wrap(text, maxChars);
        var drawY = y;
        foreach (var line in lines)
        {
            gfx.DrawString(line, valueFont, XBrushes.Black,
                new XRect(x + labelWidth, drawY, valueWidth, lineHeight), XStringFormats.TopLeft);
            drawY += lineHeight;
        }
        return Math.Max(y + 20, drawY + 4);
    }

    /// <summary>地址展示归一：去掉名册里的 “|” 分隔与定位文本的 “/” 分隔，连续输出。</summary>
    private static string FormatAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return string.Empty;
        return address.Replace("|", string.Empty).Replace("/", string.Empty).Trim();
    }

    /// <summary>身份证号兜底取出生日期（数据缺失时使用）。</summary>
    private static DateTime? ExtractBirthDateFromIdCard(string? idCard)
    {
        if (idCard is { Length: 18 }
            && DateTime.TryParseExact(idCard.Substring(6, 8), "yyyyMMdd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
            return value;
        if (idCard is { Length: 15 }
            && DateTime.TryParseExact("19" + idCard.Substring(6, 6), "yyyyMMdd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var legacy))
            return legacy;
        return null;
    }

    private static int CalculateAge(DateTime birthDate, DateTime reference)
    {
        var age = reference.Year - birthDate.Year;
        if (birthDate.Date > reference.AddYears(-age)) age--;
        return age;
    }

    private static List<string> Wrap(string text, int maxChars)
    {
        var lines = new List<string>();
        var builder = new StringBuilder();
        foreach (var ch in text.Replace("\r", string.Empty).Replace("\n", " "))
        {
            builder.Append(ch);
            if (builder.Length >= maxChars)
            {
                lines.Add(builder.ToString());
                builder.Clear();
            }
        }
        if (builder.Length > 0) lines.Add(builder.ToString());
        if (lines.Count == 0) lines.Add(string.Empty);
        return lines;
    }

    /// <summary>WebP/JPEG/PNG → JPEG（PDFsharp 6 不支持 WebP）。失败返回 null，报告单显示“无照片”。</summary>
    private static XImage? TryLoadImage(byte[]? data, List<IDisposable> keepAlive)
    {
        if (data == null || data.Length == 0) return null;
        try
        {
            byte[] jpeg;
            if (ImageTranscoder.IsWebP(data))
            {
                using var bitmap = SKBitmap.Decode(data);
                if (bitmap == null) return null;
                using var image = SKImage.FromBitmap(bitmap);
                using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 88);
                if (encoded == null) return null;
                jpeg = encoded.ToArray();
            }
            else
            {
                jpeg = data;
            }

            var stream = new MemoryStream(jpeg);
            var pdfImage = XImage.FromStream(stream);
            keepAlive.Add(stream);
            keepAlive.Add(pdfImage);
            return pdfImage;
        }
        catch
        {
            return null;
        }
    }
}
