using NewCosmos.Constants;
using NewCosmos.Models.Entities;
using NewCosmos.Models.Results;
using NewCosmos.Services.Import;
using Xunit;

namespace NewCosmos.Tests.Domain;

/// <summary>
/// 高龄年度认证导入预览：同身份证重复提交合并 / 姓名核对 / 应用跳过规则。
/// 场景来源：收集表里代办人把同村另一人的身份证号误填到本人照片上（同证异名、后提交的把前一条正确行挤掉）。
/// </summary>
public class ElderlyCertificationImportMergeTests
{
    private const string IdCardLiCai = "231025193912294916";
    private const string IdCardZhong = "231025194202054912";

    private static ElderlyCertImportRowPreview Row(
        int rowNo,
        string name,
        string idCard,
        DateTime submittedAt,
        string? photoFile = null)
    {
        var row = new ElderlyCertImportRowPreview
        {
            RowNo = rowNo,
            Name = name,
            IdCard = idCard,
            SubmittedAt = submittedAt,
            CertStatus = ElderlyCertificationConstants.CertStatusPending,
            VerifyMethod = ElderlyCertificationConstants.VerifyMethodOther
        };
        if (photoFile != null)
        {
            row.FileNames.Add(photoFile);
            row.PhotoCandidates.Add(new ElderlyCertPhotoCandidate
            {
                FileName = photoFile,
                EntryName = photoFile,
                SourceRowNo = rowNo,
                SubmittedAt = submittedAt,
                Length = 1024,
                IsRecommended = true
            });
            row.SelectedPhotoFileName = photoFile;
            row.ExpectedEvidenceCount = 1;
            row.MatchedEvidenceCount = 1;
            row.EvidenceStatus = ElderlyCertificationConstants.EvidenceStatusComplete;
        }
        return row;
    }

    private static Dictionary<long, ElderlyCertTask> Roster(params (long Id, string Name, string IdCard)[] tasks)
        => tasks.ToDictionary(
            t => t.Id,
            t => new ElderlyCertTask
            {
                Id = t.Id,
                CampaignId = 1,
                Name = t.Name,
                IdCard = t.IdCard,
                CertStatus = ElderlyCertificationConstants.CertStatusPending
            });

    private static void Resolve(
        List<ElderlyCertImportRowPreview> rows,
        Dictionary<long, ElderlyCertTask> tasks,
        List<string> warnings,
        bool hasResultColumn = false)
        => ElderlyCertificationImportService.ResolvePreviewRows(rows, tasks, hasResultColumn, warnings);

    [Fact]
    public void SameId_DifferentNames_PrefersRosterName_AndNeverMergesPhotos()
    {
        // 第38行 李财 11:09（正确），第41行 仲丛礼 11:35（误填李财的身份证号）。
        var rows = new List<ElderlyCertImportRowPreview>
        {
            Row(38, "李财", IdCardLiCai, new DateTime(2026, 12, 17, 11, 9, 0), "li_cai.jpeg"),
            Row(41, "仲丛礼", IdCardLiCai, new DateTime(2026, 12, 17, 11, 35, 0), "zhong.jpeg")
        };
        var tasks = Roster((1, "李财", IdCardLiCai));
        var warnings = new List<string>();

        Resolve(rows, tasks, warnings);

        var li = rows.Single(r => r.RowNo == 38);
        var zhong = rows.Single(r => r.RowNo == 41);

        // 与名单姓名一致的第38行保留并自动通过（照片核查）
        Assert.False(li.IsDuplicate);
        Assert.False(li.IsNameMismatch);
        Assert.Equal(ElderlyCertificationConstants.ImportRowMatched, li.MatchStatus);
        Assert.Equal(ElderlyCertificationConstants.CheckStatusPass, li.CheckStatus);
        Assert.Equal(ElderlyCertificationConstants.CertStatusVerified, li.CertStatus);
        Assert.Equal(ElderlyCertificationConstants.VerifyMethodPhoto, li.VerifyMethod);
        Assert.Null(ElderlyCertificationImportService.GetSkipReason(li, true, false));

        // 第41行不是李财的提交：不并入第38行、不应用、保留自己的照片
        Assert.False(zhong.IsDuplicate);
        Assert.Null(zhong.MergedIntoRowNo);
        Assert.True(zhong.IsNameMismatch);
        Assert.Equal(ElderlyCertificationConstants.ImportRowNameMismatch, zhong.MatchStatus);
        Assert.Equal(ElderlyCertificationConstants.CheckStatusWarn, zhong.CheckStatus);
        Assert.Equal(ElderlyCertificationConstants.CertStatusPending, zhong.CertStatus);
        Assert.NotNull(ElderlyCertificationImportService.GetSkipReason(zhong, true, false));

        // 照片不串人：第38行只有自己的照片，第41行也保留自己的照片
        Assert.Single(li.PhotoCandidates);
        Assert.Equal("li_cai.jpeg", li.SelectedPhoto?.FileName);
        Assert.Single(zhong.PhotoCandidates);
        Assert.Equal("zhong.jpeg", zhong.SelectedPhoto?.FileName);
    }

    [Fact]
    public void SameId_DifferentNames_WhenRosterNameIsTheLaterRow_PrefersLaterRow()
    {
        // 反向场景：名单姓名对应后提交的行，则保留后提交的行并自动通过。
        var rows = new List<ElderlyCertImportRowPreview>
        {
            Row(10, "李财", IdCardLiCai, new DateTime(2026, 12, 17, 11, 9, 0), "li_cai.jpeg"),
            Row(11, "仲丛礼", IdCardLiCai, new DateTime(2026, 12, 17, 11, 35, 0), "zhong.jpeg")
        };
        var tasks = Roster((1, "仲丛礼", IdCardLiCai));
        var warnings = new List<string>();

        Resolve(rows, tasks, warnings);

        var li = rows.Single(r => r.RowNo == 10);
        var zhong = rows.Single(r => r.RowNo == 11);

        Assert.True(li.IsNameMismatch);
        Assert.False(li.IsDuplicate);
        Assert.NotNull(ElderlyCertificationImportService.GetSkipReason(li, true, false));

        Assert.False(zhong.IsNameMismatch);
        Assert.Equal(ElderlyCertificationConstants.CertStatusVerified, zhong.CertStatus);
        Assert.Single(zhong.PhotoCandidates);
        Assert.Equal("zhong.jpeg", zhong.SelectedPhoto?.FileName);
    }

    [Fact]
    public void SameId_SameName_LatestWins_AndMergesPhotos()
    {
        var rows = new List<ElderlyCertImportRowPreview>
        {
            Row(10, "李财", IdCardLiCai, new DateTime(2026, 12, 17, 11, 9, 0), "old.jpeg"),
            Row(11, "李 财", IdCardLiCai, new DateTime(2026, 12, 17, 11, 35, 0), "new.jpeg")
        };
        var tasks = Roster((1, "李财", IdCardLiCai));
        var warnings = new List<string>();

        Resolve(rows, tasks, warnings);

        var old = rows.Single(r => r.RowNo == 10);
        var latest = rows.Single(r => r.RowNo == 11);

        Assert.True(old.IsDuplicate);
        Assert.Equal(11, old.MergedIntoRowNo);
        Assert.Equal(ElderlyCertificationConstants.ImportRowDuplicate, old.MatchStatus);
        Assert.NotNull(ElderlyCertificationImportService.GetSkipReason(old, true, false));

        Assert.False(latest.IsDuplicate);
        Assert.Equal(ElderlyCertificationConstants.ImportRowMatched, latest.MatchStatus);
        Assert.Equal(ElderlyCertificationConstants.CertStatusVerified, latest.CertStatus);
        Assert.Equal(2, latest.PhotoCandidates.Count);
        Assert.Equal("new.jpeg", latest.SelectedPhoto?.FileName);
        Assert.True(latest.PhotoCandidates.Single(c => c.FileName == "new.jpeg").IsRecommended);
    }

    [Fact]
    public void SameId_SameNameAndForeignName_OnlySameNameMerged_ForeignKeptSeparate()
    {
        var rows = new List<ElderlyCertImportRowPreview>
        {
            Row(20, "李财", IdCardLiCai, new DateTime(2026, 12, 17, 9, 0, 0), "li_old.jpeg"),
            Row(21, "李财", IdCardLiCai, new DateTime(2026, 12, 17, 10, 0, 0), "li_new.jpeg"),
            Row(22, "仲丛礼", IdCardLiCai, new DateTime(2026, 12, 17, 11, 0, 0), "zhong.jpeg")
        };
        var tasks = Roster((1, "李财", IdCardLiCai));
        var warnings = new List<string>();

        Resolve(rows, tasks, warnings);

        var liOld = rows.Single(r => r.RowNo == 20);
        var liNew = rows.Single(r => r.RowNo == 21);
        var zhong = rows.Single(r => r.RowNo == 22);

        Assert.True(liOld.IsDuplicate);
        Assert.Equal(21, liOld.MergedIntoRowNo);

        Assert.False(liNew.IsDuplicate);
        Assert.Equal(ElderlyCertificationConstants.CertStatusVerified, liNew.CertStatus);
        // 只合并同名第20行的照片，不含第22行仲丛礼的照片
        Assert.Equal(new[] { "li_new.jpeg", "li_old.jpeg" }, liNew.PhotoCandidates.Select(c => c.FileName).OrderBy(x => x, StringComparer.Ordinal).ToArray());
        Assert.Equal("li_new.jpeg", liNew.SelectedPhoto?.FileName);

        Assert.False(zhong.IsDuplicate);
        Assert.True(zhong.IsNameMismatch);
        Assert.Equal(ElderlyCertificationConstants.ImportRowNameMismatch, zhong.MatchStatus);
        Assert.Single(zhong.PhotoCandidates);
        Assert.Equal("zhong.jpeg", zhong.SelectedPhoto?.FileName);
        Assert.NotNull(ElderlyCertificationImportService.GetSkipReason(zhong, true, false));
    }

    [Fact]
    public void SameId_DifferentNames_NoRowMatchesRoster_AllSkipped()
    {
        // 名单姓名是“王秀英”，两条提交都填了同一个身份证号但姓名都对不上：都不能自动应用。
        var rows = new List<ElderlyCertImportRowPreview>
        {
            Row(42, "徐秀兰", IdCardLiCai, new DateTime(2026, 12, 17, 11, 36, 0), "xu.jpeg"),
            Row(43, "关德祥", IdCardLiCai, new DateTime(2026, 12, 17, 11, 43, 0), "guan.jpeg")
        };
        var tasks = Roster((1, "王秀英", IdCardLiCai));
        var warnings = new List<string>();

        Resolve(rows, tasks, warnings);

        Assert.All(rows, r =>
        {
            Assert.False(r.IsDuplicate);
            Assert.True(r.IsNameMismatch);
            Assert.Equal(ElderlyCertificationConstants.ImportRowNameMismatch, r.MatchStatus);
            Assert.Equal(ElderlyCertificationConstants.CertStatusPending, r.CertStatus);
            Assert.NotNull(ElderlyCertificationImportService.GetSkipReason(r, true, false));
            Assert.Single(r.PhotoCandidates);
        });
        Assert.Equal("xu.jpeg", rows.Single(r => r.RowNo == 42).SelectedPhoto?.FileName);
        Assert.Equal("guan.jpeg", rows.Single(r => r.RowNo == 43).SelectedPhoto?.FileName);
    }

    [Fact]
    public void NameMismatch_IsNotApplicable_ButCanStillBeShownInPreview()
    {
        var rows = new List<ElderlyCertImportRowPreview>
        {
            Row(38, "李财", IdCardLiCai, new DateTime(2026, 12, 17, 11, 9, 0), "li_cai.jpeg"),
            Row(41, "仲丛礼", IdCardLiCai, new DateTime(2026, 12, 17, 11, 35, 0), "zhong.jpeg")
        };
        var tasks = Roster((1, "李财", IdCardLiCai));
        var warnings = new List<string>();

        Resolve(rows, tasks, warnings);

        Assert.True(rows.Single(r => r.RowNo == 38).CanApply);
        Assert.False(rows.Single(r => r.RowNo == 41).CanApply);
        Assert.Contains(warnings, w => w.Contains("不合并", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("姓名与名单不一致", StringComparison.Ordinal));
    }
}
