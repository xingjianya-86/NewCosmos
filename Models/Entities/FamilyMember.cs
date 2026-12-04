using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using NewCosmos.Constants;
using NewCosmos.Models;
using NewCosmos.Helpers;
using NewCosmos.Models.Results;
using NewCosmos.Services.System;

namespace NewCosmos.Models.Entities;

/// <summary>
/// 家庭成员实体，对对应 nc_biz_family_members
/// </summary>
public class FamilyMember : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    // 独立的地址选项集合（家庭住址级联用）
    public ObservableCollection<string> MemberCityOptions { get; } = new();
    public ObservableCollection<string> MemberDistrictOptions { get; } = new();
    public ObservableCollection<string> MemberTownOptions { get; } = new();
    public ObservableCollection<string> MemberVillageOptions { get; } = new();

    // 户籍地址专属选项集合（与家庭住址分离，各自按自己的上级加载）
    public ObservableCollection<string> HukouDistrictOptions { get; } = new();
    public ObservableCollection<string> HukouTownOptions { get; } = new();

    // 地区服务依赖（由 ViewModel 注入，避免实体持有 IServiceProvider 做服务定位）
    private IRegionService? _regionService;
    public void SetRegionService(IRegionService regionService)
    {
        _regionService = regionService;
    }

    /// <summary>
    /// 家庭成员ID，主键
    /// </summary>
    public long Id { get; set; }

    /// <summary>
    /// 申请ID
    /// </summary>
    public long ApplicationId { get; set; }

    /// <summary>
    /// 姓名
    /// </summary>
    [Required(ErrorMessage = "姓名不能为空")]
    private string _name = string.Empty;
    public string Name
    {
        get => _name;
        set
        {
            if (_name != value)
            {
                _name = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(NameIsValid));
            }
        }
    }

    /// <summary>
    /// 身份证号
    /// </summary>
    [Required(ErrorMessage = "身份证号不能为空")]
    private string _idCard = string.Empty;
    public string IdCard
    {
        get => _idCard;
        set
        {
            if (_idCard != value)
            {
                _idCard = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IdCardIsValid));
                UpdateGenderAndAgeFromIdCard();
            }
        }
    }

    /// <summary>
    /// 是否申请
/// </summary>
    public bool IsApplicant { get; set; }

    /// <summary>
    /// 是否户主
    /// </summary>
    public bool IsHouseholdHead { get; set; }

    /// <summary>
    /// 是否有重
/// </summary>
    public bool HasSevereIllness { get; set; }

    /// <summary>
    /// 性别
    /// </summary>
    public string Gender { get; set; } = string.Empty;

    /// <summary>
    /// 出生日期
    /// </summary>
    public DateTime BirthDate { get; set; }

    /// <summary>
    /// 年龄
    /// </summary>
    public int? Age { get; set; }

    /// <summary>
    /// 民族
    /// </summary>
    public string Ethnicity { get; set; } = string.Empty;

    /// <summary>
    /// 民族（DictItemOption，用于Picker绑定）
    /// </summary>
    private DictItemOption? _selectedEthnicity;
    public DictItemOption? SelectedEthnicity
    {
        get => _selectedEthnicity;
        set
        {
            if (_selectedEthnicity != value)
            {
                _selectedEthnicity = value;
                Ethnicity = value?.Key ?? string.Empty;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// 电话
    /// </summary>
    private string _phone = string.Empty;
    public string Phone
    {
        get => _phone;
        set
        {
            if (_phone != value)
            {
                _phone = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PhoneIsValid));
            }
        }
    }

    /// <summary>
    /// 户籍类型
    /// </summary>
    public string HukouType { get; set; } = string.Empty;

    /// <summary>
    /// 户籍类型（DictItemOption，用于Picker绑定）
    /// </summary>
    private DictItemOption? _selectedHukouType;
    public DictItemOption? SelectedHukouType
    {
        get => _selectedHukouType;
        set
        {
            if (_selectedHukouType != value)
            {
                _selectedHukouType = value;
                HukouType = value?.Key ?? string.Empty;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// 户籍地址
    /// </summary>
    public string HukouAddress { get; set; } = string.Empty;

    /// <summary>
    /// 家庭住址-省份
    /// </summary>
    private string _homeProvince = string.Empty;
    public string HomeProvince
    {
        get => _homeProvince;
        set
        {
            if (_homeProvince != value)
            {
                _homeProvince = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// 是否正在加载默认值（阻止级联触发）
    /// </summary>
    private bool _isLoadingDefaults;

    /// <summary>
    /// 家庭住址-城市
    /// </summary>
    private string _homeCity = string.Empty;
    public string HomeCity
    {
        get => _homeCity;
        set
        {
            if (_homeCity != value)
            {
                _homeCity = value;
                OnPropertyChanged();
                if (!_isLoadingDefaults)
                    _ = SafeLoadAsync(() => LoadDistrictsForCityAsync(value), nameof(LoadDistrictsForCityAsync));
            }
        }
    }

    /// <summary>
    /// 家庭住址-区县
    /// </summary>
    private string _homeDistrict = string.Empty;
    public string HomeDistrict
    {
        get => _homeDistrict;
        set
        {
            if (_homeDistrict != value)
            {
                _homeDistrict = value;
                OnPropertyChanged();
                if (!_isLoadingDefaults)
                    _ = SafeLoadAsync(() => LoadTownsForDistrictAsync(value), nameof(LoadTownsForDistrictAsync));
            }
        }
    }

    /// <summary>
    /// 家庭住址-乡镇
    /// </summary>
    private string _homeTown = string.Empty;
    public string HomeTown
    {
        get => _homeTown;
        set
        {
            if (_homeTown != value)
            {
                _homeTown = value;
                OnPropertyChanged();
                if (!_isLoadingDefaults)
                    _ = SafeLoadAsync(() => LoadVillagesForTownAsync(value), nameof(LoadVillagesForTownAsync));
            }
        }
    }

    /// <summary>
    /// 家庭住址-村社区
    /// </summary>
    private string _homeVillage = string.Empty;
    public string HomeVillage
    {
        get => _homeVillage;
        set
        {
            if (_homeVillage != value)
            {
                _homeVillage = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// 家庭住址-详细地址
    /// </summary>
    public string HomeAddress { get; set; } = string.Empty;

    /// <summary>
    /// 户籍地址-省份
    /// </summary>
    private string _hukouProvince = string.Empty;
    public string HukouProvince
    {
        get => _hukouProvince;
        set
        {
            if (_hukouProvince != value)
            {
                _hukouProvince = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// 户籍地址-城市
    /// </summary>
    private string _hukouCity = string.Empty;
    public string HukouCity
    {
        get => _hukouCity;
        set
        {
            if (_hukouCity != value)
            {
                _hukouCity = value;
                OnPropertyChanged();
                if (!_isLoadingDefaults)
                    _ = SafeLoadAsync(() => LoadHukouDistrictsForCityAsync(value), nameof(LoadHukouDistrictsForCityAsync));
            }
        }
    }

    /// <summary>
    /// 户籍地址-区县
    /// </summary>
    private string _hukouDistrict = string.Empty;
    public string HukouDistrict
    {
        get => _hukouDistrict;
        set
        {
            if (_hukouDistrict != value)
            {
                _hukouDistrict = value;
                OnPropertyChanged();
                if (!_isLoadingDefaults)
                    _ = SafeLoadAsync(() => LoadHukouTownsForDistrictAsync(value), nameof(LoadHukouTownsForDistrictAsync));
            }
        }
    }

    /// <summary>
    /// 户籍地址-乡镇
    /// </summary>
    private string _hukouTown = string.Empty;
    public string HukouTown
    {
        get => _hukouTown;
        set
        {
            if (_hukouTown != value)
            {
                _hukouTown = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// 婚姻状况
    /// </summary>
    public string MaritalStatus { get; set; } = string.Empty;

    /// <summary>
    /// 婚姻状况（DictItemOption，用于Picker绑定）
    /// </summary>
    private DictItemOption? _selectedMaritalStatus;
    public DictItemOption? SelectedMaritalStatus
    {
        get => _selectedMaritalStatus;
        set
        {
            if (_selectedMaritalStatus != value)
            {
                _selectedMaritalStatus = value;
                MaritalStatus = value?.Key ?? string.Empty;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// 文化程度
    /// </summary>
    public string EducationLevel { get; set; } = string.Empty;

    /// <summary>
    /// 文化程度（DictItemOption，用于Picker绑定）
    /// </summary>
    private DictItemOption? _selectedEducationLevel;
    public DictItemOption? SelectedEducationLevel
    {
        get => _selectedEducationLevel;
        set
        {
            if (_selectedEducationLevel != value)
            {
                _selectedEducationLevel = value;
                EducationLevel = value?.Key ?? string.Empty;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// 政治面貌
    /// </summary>
    public string PoliticalStatus { get; set; } = string.Empty;

    /// <summary>
    /// 政治面貌（DictItemOption，用于Picker绑定）
    /// </summary>
    private DictItemOption? _selectedPoliticalStatus;
    public DictItemOption? SelectedPoliticalStatus
    {
        get => _selectedPoliticalStatus;
        set
        {
            if (_selectedPoliticalStatus != value)
            {
                _selectedPoliticalStatus = value;
                PoliticalStatus = value?.Key ?? string.Empty;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// 与户主关系
    /// </summary>
    public string RelationshipToHead { get; set; } = string.Empty;

    /// <summary>
    /// 与户主关系（DictItemOption，用于Picker绑定）
    /// </summary>
    private DictItemOption? _selectedRelationshipToHead;
    public DictItemOption? SelectedRelationshipToHead
    {
        get => _selectedRelationshipToHead;
        set
        {
            if (_selectedRelationshipToHead != value)
            {
                _selectedRelationshipToHead = value;
                RelationshipToHead = value?.Key ?? string.Empty;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// 健康状况
    /// </summary>
    public string HealthStatus { get; set; } = string.Empty;

    /// <summary>
    /// 健康状况显示文本（中文）——收口到 DictDisplayHelper.GetHealthStatusDisplay
    /// （字典 HealthStatuses 优先 + HealthStatusConstants 内置回退），禁止在本类再维护 switch 副本
    /// </summary>
    public string HealthStatusDisplay => DictDisplayHelper.GetHealthStatusDisplay(HealthStatus);

    /// <summary>
    /// 劳动能力
    /// </summary>
    public string WorkCapacity { get; set; } = string.Empty;

    /// <summary>
    /// 免于劳动力判定（因照顾本户重病/重残亲属，经办人人工判定复选框）
    /// </summary>
    private bool _isLaborExempt;
    public bool IsLaborExempt
    {
        get => _isLaborExempt;
        set
        {
            if (_isLaborExempt != value)
            {
                _isLaborExempt = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// 疾病名称（二级疾病，可由疾病编码自动回填或手工录入）
    /// </summary>
    private string _diseaseName = string.Empty;
    public string DiseaseName
    {
        get => _diseaseName;
        set
        {
            if (_diseaseName != value)
            {
                _diseaseName = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// 疾病编码（ICD-10）；命中内置字典自动回填疾病名称与一级疾病分类（见 ApplyDiseaseCode）
    /// </summary>
    private string _diseaseCode = string.Empty;
    public string DiseaseCode
    {
        get => _diseaseCode;
        set
        {
            if (_diseaseCode != value)
            {
                _diseaseCode = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// 二级疾病（DictItemOption，用于Picker绑定）
    /// </summary>
    private DictItemOption? _selectedDiseaseNameObj;
    public DictItemOption? SelectedDiseaseNameObj
    {
        get => _selectedDiseaseNameObj;
        set
        {
            if (_selectedDiseaseNameObj != value)
            {
                _selectedDiseaseNameObj = value;
                DiseaseName = value?.Key ?? string.Empty;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// 疾病分类
    /// </summary>
    public string DiseaseCategory { get; set; } = string.Empty;

    /// <summary>
    /// 疾病分类（DictItemOption，用于Picker绑定）
    /// </summary>
    private DictItemOption? _selectedDiseaseCategory;
    public DictItemOption? SelectedDiseaseCategory
    {
        get => _selectedDiseaseCategory;
        set
        {
            if (_selectedDiseaseCategory != value)
            {
                _selectedDiseaseCategory = value;
                DiseaseCategory = value?.Key ?? string.Empty;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// 次要疾病名称
    /// </summary>
    public string SecondaryDisease { get; set; } = string.Empty;

    /// <summary>
    /// 所属分类（共同生活成员/赡养抚养扶养
/// </summary>
    public string MemberCategory { get; set; } = string.Empty;

    /// <summary>
    /// 是否残疾
    /// </summary>
    public bool IsDisabled { get; set; }

    /// <summary>
    /// 残疾证号
    /// </summary>
    private string _disabilityCertificateNo = string.Empty;
    public string DisabilityCertificateNo
    {
        get => _disabilityCertificateNo;
        set
        {
            if (_disabilityCertificateNo != value)
            {
                _disabilityCertificateNo = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// 残疾类型
    /// </summary>
    public string DisabilityType { get; set; } = string.Empty;

    /// <summary>
    /// 残疾等级
    /// </summary>
    public string DisabilityLevel { get; set; } = string.Empty;

    /// <summary>
    /// 残疾等级 Key（用于对比判断）
    /// </summary>
    public string DisabilityLevelKey { get; set; } = string.Empty;

    /// <summary>残疾类型 key → 字典显示值（XAML 绑定用；不参与判定）</summary>
    public string DisabilityTypeDisplay => DictDisplayHelper.GetDisabilityTypeDisplay(DisabilityType);

    /// <summary>残疾等级 key → 字典显示值（XAML 绑定用；不参与判定）</summary>
    public string DisabilityLevelDisplay => DictDisplayHelper.GetDisabilityLevelDisplay(DisabilityLevel);

    /// <summary>用于判定的残疾等级 key：会话内优先 DisabilityLevelKey，库内 DisabilityLevel 即 key</summary>
    public string DisabilityLevelKeyResolved =>
        !string.IsNullOrEmpty(DisabilityLevelKey) ? DisabilityLevelKey : DisabilityLevel;

    /// <summary>
    /// 是否重度残疾
    /// </summary>
    public bool IsSevereDisability { get; set; }

    /// <summary>
    /// 是否有重病（经办人人工判定复选框；分类认定按此字段与健康状态双通道判定）
    /// </summary>
    private bool _isSevereDisease;
    public bool IsSevereDisease
    {
        get => _isSevereDisease;
        set
        {
            if (_isSevereDisease != value)
            {
                _isSevereDisease = value;
                OnPropertyChanged();
                ApplySevereDiseaseToHealthStatus(value);
                // 人工否决跟踪：true→false 只可能来自用户（AI 自动勾选只勾不取消）；
                // 用户取消过一次后本会话不再自动勾选（ISevereDiseaseAdviceService.ShouldAutoCheck 闸门，人工优先）
                if (!value) AiSevereDiseaseRejected = true;
            }
        }
    }

    /// <summary>
    /// 用户已人工取消过 AI 自动勾选（transient 不落库；人工优先，本会话内 AI 不再自动勾选本成员）
    /// </summary>
    public bool AiSevereDiseaseRejected { get; set; }

    /// <summary>
    /// 前12个月个人医疗自付累计（元）——费用口径重病判定输入（黑龙政办法第六十八条）；空=未录入
    /// </summary>
    public decimal? MedicalSelfPaid12m { get; set; }

    private string _aiSuggestionText = string.Empty;

    /// <summary>AI 重病判定建议条文案（transient 不落库；空=隐藏）。仅 verdict=severe 时有值</summary>
    public string AiSuggestionText
    {
        get => _aiSuggestionText;
        set
        {
            if (_aiSuggestionText == value) return;
            _aiSuggestionText = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasAiSuggestion));
        }
    }

    /// <summary>是否显示 AI 建议条</summary>
    public bool HasAiSuggestion => !string.IsNullOrWhiteSpace(_aiSuggestionText);

    /// <summary>忽略 AI 建议条（点击隐藏；已自动勾选的保持不变，由经办人自行取消）</summary>
    public void DismissAiSuggestion() => AiSuggestionText = string.Empty;

    /// <summary>
    /// 勾选"是否重病"同步健康状态为重病；取消勾选仅在当前为重病时回退为健康
    /// （不破坏重残/重病且重残等其他状态）
    /// </summary>
    private void ApplySevereDiseaseToHealthStatus(bool isChecked)
    {
        if (isChecked)
            HealthStatus = HealthStatusConstants.SEVERE_DISEASE;
        else if (HealthStatus == HealthStatusConstants.SEVERE_DISEASE)
            HealthStatus = HealthStatusConstants.HEALTHY;

        OnPropertyChanged(nameof(HealthStatus));
        OnPropertyChanged(nameof(HealthStatusDisplay));
    }

    /// <summary>
    /// 疾病编码命中 ICD-10 字典时自动回填二级疾病名称并归类一级疾病分类；
    /// 未命中不改动（允许手工录入）。categoryOptions 传入时同步 Picker 选中项。
    /// 由页面 code-behind 的 TextChanged 即时调用（WinUI3 绑定默认失焦才提交源）。
    /// </summary>
    public void ApplyDiseaseCode(string? code, IEnumerable<DictItemOption>? categoryOptions = null)
    {
        if (string.IsNullOrWhiteSpace(code)) return;
        if (!Icd10Catalog.TryGetName(code, out var name)) return;

        DiseaseName = name;

        var category = Icd10Catalog.MapCategory(code);
        if (string.IsNullOrEmpty(category)) return;

        DiseaseCategory = category;
        OnPropertyChanged(nameof(DiseaseCategory));

        if (categoryOptions != null)
        {
            var match = categoryOptions.FirstOrDefault(o => o.Key == category);
            if (match != null) SelectedDiseaseCategory = match;
        }
    }

    /// <summary>
    /// 疾病信息是否需要用户确认（导入数据格式不一致时为true）
    /// </summary>
    public bool IsDiseaseUnconfirmed { get; set; }

    /// <summary>
    /// 就业状态
    /// </summary>
    public string EmploymentStatus { get; set; } = string.Empty;

    /// <summary>
    /// 就业状态（DictItemOption，用于Picker绑定）
    /// </summary>
    private DictItemOption? _selectedEmploymentStatus;
    public DictItemOption? SelectedEmploymentStatus
    {
        get => _selectedEmploymentStatus;
        set
        {
            if (_selectedEmploymentStatus != value)
            {
                _selectedEmploymentStatus = value;
                EmploymentStatus = value?.Key ?? string.Empty;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// 工作单位
    /// </summary>
    public string WorkUnit { get; set; } = string.Empty;

    /// <summary>
    /// 主要收入来源
    /// </summary>
    public string MainIncomeSource { get; set; } = string.Empty;

    /// <summary>
    /// 主要收入来源（DictItemOption，用于Picker绑定）
    /// </summary>
    private DictItemOption? _selectedIncomeSource;
    public DictItemOption? SelectedIncomeSource
    {
        get => _selectedIncomeSource;
        set
        {
            if (_selectedIncomeSource != value)
            {
                _selectedIncomeSource = value;
                MainIncomeSource = value?.Key ?? string.Empty;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// 年收
/// </summary>
    public decimal AnnualIncome { get; set; }

    // ── 赡养人特有字段（member_category = "赡养抚养扶养" 时使用）──

    /// <summary>
    /// 人员类型：赡养/抚养/扶养
    /// </summary>
    public string PersonType { get; set; } = string.Empty;

    /// <summary>
    /// 年赡养费（元）
    /// </summary>
    public decimal AnnualSupportFee { get; set; }

    /// <summary>
    /// 月赡养费（元）
    /// </summary>
    public decimal MonthlySupportFee { get; set; }

    /// <summary>
    /// 是否有赡养能力
    /// </summary>
    public bool IsSupportAbility { get; set; } = true;

    /// <summary>
    /// 月收入能力（元）
    /// </summary>
    public decimal MonthlyIncomeCapacity { get; set; }

    /// <summary>
    /// 赡养月数（赡养人字段，对应 support_months 列）
    /// </summary>
    public int? SupportMonths { get; set; }

    /// <summary>
    /// 赡养人家庭人口（赡养人**自己家庭**的人口，与本户认定无关；仅 member_category=赡养抚养扶养 时使用）。
    /// 2026-11-12 口径：Step2 成员卡「赡养人家庭人口」是**唯一编辑口**，保存时单向同步进
    /// Supporter（SyncSupporterBasicsFromMember）；**不参与赡养费计算**——年费乘数改用
    /// 申请表家庭人口（Supporter.CalcFamilySize）。Step3 卡「家庭人口」直接显示申请表 FamilySize。
    /// </summary>
    public int? FamilySize
    {
        get => _familySize;
        set
        {
            if (_familySize == value) return;
            _familySize = value;
            OnPropertyChanged();
        }
    }
    private int? _familySize;

    /// <summary>
    /// 赡养人家庭人数
    /// </summary>
    public int? SupporterFamilySize { get; set; }

    /// <summary>
    /// 是否单独救助
    /// </summary>
    public bool IsSingleRescue { get; set; }

    /// <summary>
    /// 自理能力
    /// </summary>
    public string SelfCareAbility { get; set; } = string.Empty;

    /// <summary>
    /// 性别/年龄显示文本
    /// </summary>
    public string GenderAgeDisplay { get; set; } = string.Empty;

    /// <summary>
    /// 户主姓名（用于大学生管理可关联成员显示）
    /// </summary>
    public string HouseholdHeadName { get; set; } = string.Empty;

    /// <summary>
    /// 所在地显示文本（乡镇+村），优先使用 SQL 映射值
    /// </summary>
    private string _homeLocationDisplay = string.Empty;
    public string HomeLocationDisplay
    {
        get => string.IsNullOrWhiteSpace(_homeLocationDisplay)
            ? string.Join(" ", new[] { HomeTown, HomeVillage }.Where(s => !string.IsNullOrWhiteSpace(s)))
            : _homeLocationDisplay;
        set
        {
            if (_homeLocationDisplay != value)
            {
                _homeLocationDisplay = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// 姓名是否有效
    /// </summary>
    public bool NameIsValid => !string.IsNullOrWhiteSpace(Name) && Name.Length >= 2;

    /// <summary>
    /// 身份证号是否有效
    /// </summary>
    public bool IdCardIsValid => !string.IsNullOrWhiteSpace(IdCard) && IdCard.Length == 18;

    /// <summary>
    /// 电话是否有效
    /// </summary>
    public bool PhoneIsValid => !string.IsNullOrWhiteSpace(Phone) && Phone.Length == 11;

    /// <summary>
    /// 从身份证号更新性别和年
/// </summary>
    public void UpdateGenderAndAgeFromIdCard()
    {
        if (!string.IsNullOrEmpty(IdCard) && IdCard.Length >= 17)
        {
            var genderDigit = IdCard[16] - '0';
            Gender = genderDigit % 2 == 1 ? "男" : "女";

            var age = Helpers.IdCardValidator.ExtractAgeBasic(IdCard);
            Age = age;
            GenderAgeDisplay = age.HasValue ? $"{Gender} {age.Value}岁" : Gender;
        }
        else
        {
            Gender = string.Empty;
            Age = null;
            GenderAgeDisplay = string.Empty;
        }

        OnPropertyChanged(nameof(Gender));
        OnPropertyChanged(nameof(Age));
        OnPropertyChanged(nameof(GenderAgeDisplay));
        OnPropertyChanged(nameof(BirthDate));
    }

    /// <summary>
    /// 从残疾证号解析残疾类型和等级（存字典 key，与主表/导入路径一致）
    /// </summary>
    public void ParseDisabilityCertificate(
        Dictionary<char, string> typeMap,
        Dictionary<char, string> levelMap)
    {
        if (string.IsNullOrWhiteSpace(DisabilityCertificateNo) || DisabilityCertificateNo.Length < 2)
        {
            DisabilityType = string.Empty;
            DisabilityLevel = string.Empty;
            DisabilityLevelKey = string.Empty;
            OnPropertyChanged(nameof(DisabilityType));
            OnPropertyChanged(nameof(DisabilityLevel));
            OnPropertyChanged(nameof(DisabilityLevelKey));
            OnPropertyChanged(nameof(DisabilityTypeDisplay));
            OnPropertyChanged(nameof(DisabilityLevelDisplay));
            return;
        }

        var typeKey = typeMap.TryGetValue(DisabilityCertificateNo[^2], out var tk) ? tk : string.Empty;
        var levelKey = levelMap.TryGetValue(DisabilityCertificateNo[^1], out var lk) ? lk : string.Empty;

        DisabilityType = typeKey;
        DisabilityLevel = levelKey;
        DisabilityLevelKey = levelKey;

        OnPropertyChanged(nameof(DisabilityType));
        OnPropertyChanged(nameof(DisabilityLevel));
        OnPropertyChanged(nameof(DisabilityLevelKey));
        OnPropertyChanged(nameof(DisabilityTypeDisplay));
        OnPropertyChanged(nameof(DisabilityLevelDisplay));
    }

    /// <summary>
    /// 清空所有残疾相关字段，并触发属性变更通知（UI 同步更新）
    /// </summary>
    public void ClearDisabilityInfo()
    {
        DisabilityType = string.Empty;
        DisabilityLevel = string.Empty;
        DisabilityLevelKey = string.Empty;
        IsDisabled = false;
        IsSevereDisability = false;
        OnPropertyChanged(nameof(DisabilityType));
        OnPropertyChanged(nameof(DisabilityLevel));
        OnPropertyChanged(nameof(DisabilityLevelKey));
        OnPropertyChanged(nameof(DisabilityTypeDisplay));
        OnPropertyChanged(nameof(DisabilityLevelDisplay));
        OnPropertyChanged(nameof(IsDisabled));
        OnPropertyChanged(nameof(IsSevereDisability));
    }

    /// <summary>
    /// 更新身体状况（与 Step 1 逻辑一致，使用 Key 值判断）。
    /// 根据疾病和残疾情况更新健康状态。
    /// </summary>
    public void UpdateHealthStatus(string noDiseaseKey, string? diseaseCategoryKey)
    {
        bool hasDisease = !string.IsNullOrEmpty(diseaseCategoryKey) && diseaseCategoryKey != noDiseaseKey;
        bool hasDisability = !string.IsNullOrEmpty(DisabilityType);
        // 一、二级任意类型 + 三级智力/精神均计重残；等级/类型判定单点 IsSevereForAssistance。
        bool hasSevereDisability = hasDisability
            && ClassificationConstants.DisabilityLevel.IsSevereForAssistance(
                DisabilityLevelKeyResolved, DisabilityType);
        bool hasNonSevereDisability = hasDisability && !hasSevereDisability;

        // 残疾标记按等级派生并落库（is_disabled / is_severe_disability），供分类判定与档案统计使用
        IsDisabled = hasDisability;
        IsSevereDisability = hasSevereDisability;

        if (hasDisease && hasSevereDisability)
            HealthStatus = HealthStatusConstants.SEVERE_DISEASE_AND_DISABILITY;
        else if (hasDisease)
            HealthStatus = HealthStatusConstants.SEVERE_DISEASE;
        else if (hasSevereDisability)
            HealthStatus = HealthStatusConstants.SEVERE_DISABILITY;
        else if (hasNonSevereDisability)
            HealthStatus = HealthStatusConstants.FAIR_OR_WEAK;
        else if (Age.HasValue && Age.Value >= 60)
            HealthStatus = HealthStatusConstants.FAIR_OR_WEAK;
        else
            HealthStatus = HealthStatusConstants.HEALTHY;

        OnPropertyChanged(nameof(HealthStatus));
        OnPropertyChanged(nameof(HealthStatusDisplay));
    }

    /// <summary>
    /// 二级疾病选项（每个成员独立维护）
    /// </summary>
    public ObservableCollection<DictItemOption> SecondaryDiseaseOptions { get; } = new();

    /// <summary>
    /// 从 DiseaseNames 字典加载二级疾病选项
    /// </summary>
    public void LoadSecondaryDiseases(Dictionary<string, List<DiseaseItem>> diseaseCategoryMap)
    {
        SecondaryDiseaseOptions.Clear();
        if (string.IsNullOrEmpty(DiseaseCategory))
            return;

        if (diseaseCategoryMap.TryGetValue(DiseaseCategory, out var diseases))
        {
            foreach (var disease in diseases.OrderBy(x => x.SortOrder))
            {
                SecondaryDiseaseOptions.Add(new DictItemOption { Key = disease.Key, Display = disease.Key });
            }
        }
    }

    /// <summary>
    /// 创建时间
    /// </summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// 更新时间
    /// </summary>
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// 是否选中（用于成员选择弹窗，不映射到数据库）
    /// </summary>
    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// 删除时间
    /// </summary>
    public DateTime DeletedAt { get; set; }

    #region 地址级联加载方法

    /// <summary>
    /// 地址级联加载的 fire-and-forget 包装：异常必须被观察并留痕，
    /// 否则区县/乡镇下拉框会莫名其妙变空且无任何日志。
    /// </summary>
    private static async Task SafeLoadAsync(Func<Task> load, string operation)
    {
        try
        {
            await load();
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[FamilyMember] 地址级联加载失败: {Operation}", operation);
        }
    }

    /// <summary>
    /// 初始化地址选项集合（加载指定地区的选项）
    /// </summary>
    public async Task LoadInitialAddressOptionsAsync(string? city, string? district, string? town)
    {
        if (_regionService == null) return;

        _isLoadingDefaults = true;
        try
        {
            var regionService =         _regionService!;

            // 加载城市选项
            var citiesResult = await regionService.GetCitiesAsync();
            MemberCityOptions.Clear();
            if (citiesResult.IsSuccess)
            {
                foreach (var c in citiesResult.Value ?? new List<RegionCity>())
                    MemberCityOptions.Add(c.CityName);
            }
            else
            {
                Serilog.Log.Warning("[FamilyMember] 加载城市选项失败: {Code} {Message}",
                    citiesResult.ErrorCode, citiesResult.Message);
            }

            // 加载区县选项
            if (!string.IsNullOrEmpty(city))
            {
                await LoadDistrictsForCityAsync(city);
            }

            // 加载乡镇选项
            if (!string.IsNullOrEmpty(district))
            {
                await LoadTownsForDistrictAsync(district);
            }

            // 加载村社区选项
            if (!string.IsNullOrEmpty(town))
            {
                await LoadVillagesForTownAsync(town);
            }

            // 设置家庭住址省份默认值（如果未设置）
            if (string.IsNullOrEmpty(HomeProvince))
            {
                HomeProvince = "黑龙江省";
            }

            // 设置户籍地址默认值（如果未设置）
            if (string.IsNullOrEmpty(HukouProvince))
            {
                HukouProvince = "黑龙江省";
            }
            if (string.IsNullOrEmpty(HukouCity) && !string.IsNullOrEmpty(city))
            {
                HukouCity = city;
            }
            if (string.IsNullOrEmpty(HukouDistrict) && !string.IsNullOrEmpty(district))
            {
                HukouDistrict = district;
            }
            if (string.IsNullOrEmpty(HukouTown) && !string.IsNullOrEmpty(town))
            {
                HukouTown = town;
            }

            // 户籍地址专属选项：按成员已有户籍值加载（与家庭住址集合互不干扰）
            if (!string.IsNullOrEmpty(HukouCity))
            {
                await LoadHukouDistrictsForCityAsync(HukouCity);
            }
            if (!string.IsNullOrEmpty(HukouDistrict))
            {
                await LoadHukouTownsForDistrictAsync(HukouDistrict);
            }
        }
        finally
        {
            _isLoadingDefaults = false;
        }
    }

    /// <summary>
    /// 根据城市加载区县选项
    /// </summary>
    private async Task LoadDistrictsForCityAsync(string city)
    {
        if (_regionService == null || string.IsNullOrEmpty(city)) return;

        var regionService = _regionService!;
        var countiesResult = await regionService.GetCountiesByCityAsync(city);

        MemberDistrictOptions.Clear();
        if (countiesResult.IsSuccess)
        {
            foreach (var county in countiesResult.Value ?? new List<RegionCounty>())
                MemberDistrictOptions.Add(county.CountyName);
        }
        else
        {
            Serilog.Log.Warning("[FamilyMember] 加载区县选项失败: {City} {Code} {Message}",
                city, countiesResult.ErrorCode, countiesResult.Message);
        }
    }

    /// <summary>
    /// 根据区县加载乡镇选项
    /// </summary>
    private async Task LoadTownsForDistrictAsync(string district)
    {
        if (_regionService == null || string.IsNullOrEmpty(district)) return;

        var regionService = _regionService!;
        
        // 先获取所有县区，找到匹配的县区ID
        var countiesResult = await regionService.GetCountiesAsync();
        MemberTownOptions.Clear();
        
        if (countiesResult.IsSuccess)
        {
            var county = countiesResult.Value?.FirstOrDefault(c => c.CountyName == district);
            if (county != null)
            {
                var townsResult = await regionService.GetTownsByCountyIdAsync(county.Id);
                if (townsResult.IsSuccess)
                {
                    foreach (var town in townsResult.Value ?? new List<RegionTown>())
                        MemberTownOptions.Add(town.TownName);
                }
                else
                {
                    Serilog.Log.Warning("[FamilyMember] 加载乡镇选项失败: {District} {Code} {Message}",
                        district, townsResult.ErrorCode, townsResult.Message);
                }
            }
        }
        else
        {
            Serilog.Log.Warning("[FamilyMember] 反查区县失败: {District} {Code} {Message}",
                district, countiesResult.ErrorCode, countiesResult.Message);
        }
    }

    /// <summary>
    /// 根据乡镇加载村社区选项
    /// </summary>
    private async Task LoadVillagesForTownAsync(string town)
    {
        if (_regionService == null || string.IsNullOrEmpty(town)) return;

        var regionService =         _regionService!;
        
        // 先搜索乡镇，找到匹配的乡镇ID
        var townsResult = await regionService.SearchTownsAsync(town);
        MemberVillageOptions.Clear();
        
        if (townsResult.IsSuccess)
        {
            var townEntity = townsResult.Value?.FirstOrDefault(t => t.TownName == town);
            if (townEntity != null)
            {
                var villagesResult = await regionService.GetVillagesByTownIdAsync(townEntity.Id);
                if (villagesResult.IsSuccess)
                {
                    foreach (var village in villagesResult.Value ?? new List<RegionVillage>())
                        MemberVillageOptions.Add(village.VillageName);
                }
                else
                {
                    Serilog.Log.Warning("[FamilyMember] 加载村社区选项失败: {Town} {Code} {Message}",
                        town, villagesResult.ErrorCode, villagesResult.Message);
                }
            }
        }
        else
        {
            Serilog.Log.Warning("[FamilyMember] 反查乡镇失败: {Town} {Code} {Message}",
                town, townsResult.ErrorCode, townsResult.Message);
        }
    }

    /// <summary>
    /// 根据户籍城市加载户籍区县选项（独立于家庭住址）
    /// </summary>
    private async Task LoadHukouDistrictsForCityAsync(string city)
    {
        HukouDistrictOptions.Clear();
        if (_regionService == null || string.IsNullOrEmpty(city)) return;

        var regionService =         _regionService!;
        var countiesResult = await regionService.GetCountiesByCityAsync(city);

        if (countiesResult.IsSuccess)
        {
            foreach (var county in countiesResult.Value ?? new List<RegionCounty>())
                HukouDistrictOptions.Add(county.CountyName);
        }
        else
        {
            Serilog.Log.Warning("[FamilyMember] 加载户籍区县选项失败: {City} {Code} {Message}",
                city, countiesResult.ErrorCode, countiesResult.Message);
        }
    }

    /// <summary>
    /// 根据户籍区县加载户籍乡镇选项（独立于家庭住址）
    /// </summary>
    private async Task LoadHukouTownsForDistrictAsync(string district)
    {
        HukouTownOptions.Clear();
        if (_regionService == null || string.IsNullOrEmpty(district)) return;

        var regionService =         _regionService!;

        // 先获取所有县区，找到匹配的县区ID
        var countiesResult = await regionService.GetCountiesAsync();

        if (countiesResult.IsSuccess)
        {
            var county = countiesResult.Value?.FirstOrDefault(c => c.CountyName == district);
            if (county != null)
            {
                var townsResult = await regionService.GetTownsByCountyIdAsync(county.Id);
                if (townsResult.IsSuccess)
                {
                    foreach (var town in townsResult.Value ?? new List<RegionTown>())
                        HukouTownOptions.Add(town.TownName);
                }
                else
                {
                    Serilog.Log.Warning("[FamilyMember] 加载户籍乡镇选项失败: {District} {Code} {Message}",
                        district, townsResult.ErrorCode, townsResult.Message);
                }
            }
        }
        else
        {
            Serilog.Log.Warning("[FamilyMember] 反查户籍区县失败: {District} {Code} {Message}",
                district, countiesResult.ErrorCode, countiesResult.Message);
        }
    }

    #endregion
}
