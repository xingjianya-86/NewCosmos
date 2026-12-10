using System.Text;
using NewCosmos.Constants;
using NewCosmos.Helpers;
using NewCosmos.Models.Results;
using NewCosmos.Services.Domain.ElderlyBenefits;
using PdfSharp.Pdf.IO;
using SkiaSharp;
using Xunit;

namespace NewCosmos.Core.Tests;

public class ElderlyCertificationPersonReportTests
{
    [Fact]
    public void Render_WithWebpPhoto_ProducesReadablePdf()
    {
        if (!ChinesePdfFontResolver.EnsureRegistered(out _)) return;

        var report = BuildReport(webpPhoto: true);
        var result = ElderlyCertificationPersonReportRenderer.Render(report);

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(result.Value!, 0, 4));
        using var document = PdfReader.Open(
            new MemoryStream(result.Value!), PdfDocumentOpenMode.Import);
        Assert.Equal(1, document.PageCount);
    }

    [Fact]
    public void Render_WithoutPhoto_StillProducesPdf()
    {
        if (!ChinesePdfFontResolver.EnsureRegistered(out _)) return;

        var result = ElderlyCertificationPersonReportRenderer.Render(BuildReport(webpPhoto: false));

        Assert.True(result.IsSuccess, result.Message);
        Assert.True(result.Value!.Length > 1_000);
    }

    [Fact]
    public void SelectedPhoto_FallsBackToRecommended_ThenFirst()
    {
        var row = new ElderlyCertImportRowPreview
        {
            PhotoCandidates =
            {
                new ElderlyCertPhotoCandidate { FileName = "a.jpg", EntryName = "a.jpg" },
                new ElderlyCertPhotoCandidate { FileName = "b.jpg", EntryName = "b.jpg", IsRecommended = true }
            }
        };

        Assert.Equal("b.jpg", row.SelectedPhoto?.FileName);

        row.SelectedPhotoFileName = "a.jpg";
        Assert.Equal("a.jpg", row.SelectedPhoto?.FileName);

        row.SelectedPhotoFileName = "missing.jpg";
        Assert.Equal("b.jpg", row.SelectedPhoto?.FileName);
    }

    [Fact]
    public void DefaultCertStatus_PassIsVerified_OtherwisePending()
    {
        Assert.Equal(
            ElderlyCertificationConstants.CertStatusVerified,
            ElderlyCertificationConstants.ResolveDefaultCertStatus(
                ElderlyCertificationConstants.CheckStatusPass));
        Assert.Equal(
            ElderlyCertificationConstants.CertStatusPending,
            ElderlyCertificationConstants.ResolveDefaultCertStatus(
                ElderlyCertificationConstants.CheckStatusWarn));
        Assert.Equal(
            ElderlyCertificationConstants.CertStatusPending,
            ElderlyCertificationConstants.ResolveDefaultCertStatus(
                ElderlyCertificationConstants.CheckStatusFail));
    }

    private static ElderlyCertificationPersonReport BuildReport(bool webpPhoto)
    {
        return new ElderlyCertificationPersonReport
        {
            TaskId = 1001,
            CampaignId = 1,
            CampaignNo = "RZ2026",
            Year = 2026,
            CampaignName = "2026年度高龄津贴领取资格认证",
            ReportNo = "RZ2026-柳树村-001001",
            VillageName = "柳树村",
            Name = "张三",
            IdCard = "231025194001011234",
            Gender = "男",
            BirthDate = new DateTime(1940, 1, 1),
            Age = 86,
            Category = ElderlyBenefitConstants.CatOtherElderly,
            CategoryText = ElderlyBenefitConstants.GetCategoryName(ElderlyBenefitConstants.CatOtherElderly),
            IssueAmount = 100m,
            HukouAddress = "柳树镇柳树村1号",
            FamilyAddress = "柳树镇柳树村1号",
            Phone = "13800000000",
            AgentName = "李四",
            AgentRelation = "女儿",
            CertStatus = ElderlyCertificationConstants.CertStatusVerified,
            CertStatusText = ElderlyCertificationConstants.GetCertStatusName(
                ElderlyCertificationConstants.CertStatusVerified),
            VerifyMethod = ElderlyCertificationConstants.VerifyMethodPhoto,
            VerifyMethodText = ElderlyCertificationConstants.GetVerifyMethodName(
                ElderlyCertificationConstants.VerifyMethodPhoto),
            VerifiedAt = new DateTime(2026, 12, 5),
            VerifiedBy = "李四",
            StopDecision = ElderlyCertificationConstants.StopDecisionNone,
            StopDecisionText = ElderlyCertificationConstants.GetStopDecisionName(
                ElderlyCertificationConstants.StopDecisionNone),
            ResultNote = "定位：黑龙江省/牡丹江市/林口县/柳树村",
            Location = "黑龙江省/牡丹江市/林口县/柳树村",
            PhotoData = webpPhoto ? CreateWebP() : null,
            PhotoFormat = PhotoFormatConstants.WebP,
            PhotoCapturedAt = new DateTime(2026, 12, 5, 17, 46, 13)
        };
    }

    private static byte[] CreateWebP()
    {
        using var bitmap = new SKBitmap(48, 64);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
            using var paint = new SKPaint { Color = SKColors.DarkSlateGray };
            canvas.DrawRect(new SKRect(8, 8, 40, 56), paint);
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Webp, 80);
        return data.ToArray();
    }
}
