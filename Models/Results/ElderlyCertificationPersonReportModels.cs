namespace NewCosmos.Models.Results;

/// <summary>
/// 高龄年度认证·个人报告单（一人一页 PDF）。
/// 定位只作为留档信息打印，不参与认证结论。
/// </summary>
public sealed class ElderlyCertificationPersonReport
{
    public long TaskId { get; set; }
    public long CampaignId { get; set; }
    public string CampaignNo { get; set; } = string.Empty;
    public int Year { get; set; }
    public string CampaignName { get; set; } = string.Empty;

    public string ReportNo { get; set; } = string.Empty;
    public string TownName { get; set; } = string.Empty;
    public string VillageName { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;
    public string IdCard { get; set; } = string.Empty;
    public string Gender { get; set; } = string.Empty;
    public DateTime? BirthDate { get; set; }
    public int? Age { get; set; }
    public string Category { get; set; } = string.Empty;
    public string CategoryText { get; set; } = string.Empty;
    public decimal? IssueAmount { get; set; }

    public string HukouAddress { get; set; } = string.Empty;
    public string FamilyAddress { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string AgentName { get; set; } = string.Empty;
    public string AgentRelation { get; set; } = string.Empty;

    public string CertStatus { get; set; } = string.Empty;
    public string CertStatusText { get; set; } = string.Empty;
    public string VerifyMethod { get; set; } = string.Empty;
    public string VerifyMethodText { get; set; } = string.Empty;
    public DateTime? VerifiedAt { get; set; }
    public string VerifiedBy { get; set; } = string.Empty;
    public string StopDecision { get; set; } = string.Empty;
    public string StopDecisionText { get; set; } = string.Empty;
    public string ResultNote { get; set; } = string.Empty;

    /// <summary>定位文本，只打印留档。</summary>
    public string Location { get; set; } = string.Empty;

    public byte[]? PhotoData { get; set; }
    public string PhotoFormat { get; set; } = string.Empty;
    public string PhotoOriginalName { get; set; } = string.Empty;
    public DateTime? PhotoCapturedAt { get; set; }

    public DateTime GeneratedAt { get; set; } = DateTime.Now;
}
