namespace NewCosmos.Helpers;

/// <summary>
/// 历史导入库表名单一来源。
/// <para>
/// 变更管理“导入库检索”（<c>ImportedArchiveService</c>）与照片补传候选/数据范围
/// （<c>ArchivePhotoService</c>）共用本清单；新增或调整导入库时只改这里，禁止各服务另抄表名。
/// </para>
/// </summary>
public static class ImportedArchiveTables
{
    /// <summary>单个导入库的家庭表 / 人员表。</summary>
    public sealed record LibraryTables(string Families, string Persons);

    public static readonly LibraryTables RuralSubsistence = new(
        "nc_biz_rural_subsistence_families", "nc_biz_rural_subsistence_persons");

    public static readonly LibraryTables UrbanSubsistence = new(
        "nc_biz_urban_subsistence_families", "nc_biz_urban_subsistence_persons");

    public static readonly LibraryTables LowIncomeEdge = new(
        "nc_biz_low_income_edge_families", "nc_biz_low_income_edge_persons");

    public static readonly LibraryTables Destitute = new(
        "nc_biz_destitute_families", "nc_biz_destitute_persons");

    public static readonly LibraryTables RigidExpenditure = new(
        "nc_biz_rigid_expenditure_families", "nc_biz_rigid_expenditure_persons");

    public static readonly LibraryTables OtherDifficulty = new(
        "nc_biz_other_difficulty_families", "nc_biz_other_difficulty_persons");

    /// <summary>6 个低收入历史导入库（顺序与变更页一致）。</summary>
    public static readonly IReadOnlyList<LibraryTables> All =
    [
        RuralSubsistence,
        UrbanSubsistence,
        LowIncomeEdge,
        Destitute,
        RigidExpenditure,
        OtherDifficulty,
    ];

    /// <summary>高龄补贴历史导入名册（导入库口径，仅 Active 记录参与检索）。</summary>
    public const string ElderlySubsidyHistory = "nc_biz_elderly_subsidy_history";
}
