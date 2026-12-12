using NewCosmos.Models.Options;

namespace NewCosmos.Services.Core;

/// <summary>
/// 配置服务接口
/// </summary>
public interface IConfigService
{
    /// <summary>
    /// 获取应用配置
    /// </summary>
    AppOptions GetAppOptions();

    /// <summary>
    /// 获取数据库配置（连接参数；enc: 密文自动解密）
/// </summary>
    DatabaseOptions GetDatabaseOptions();

    /// <summary>
    /// 获取存储配置
    /// </summary>
    StorageOptions GetStorageOptions();

    /// <summary>
    /// 获取性能配置
    /// </summary>
    PerformanceOptions GetPerformanceOptions();

    /// <summary>
    /// 获取Preferences配置
    /// </summary>
    PreferencesOptions GetPreferencesOptions();

    /// <summary>
    /// 获取Schema配置
    /// </summary>
    SchemaOptions GetSchemaOptions();

    /// <summary>
    /// 获取网络接入配置（ZeroTier）；文件缺失时返回默认值
    /// </summary>
    NetworkOptions GetNetworkOptions();

    /// <summary>
    /// 获取在线更新配置（config/update.ini）；文件缺失时 Enabled=false（功能关闭）
    /// </summary>
    UpdateOptions GetUpdateOptions();

    /// <summary>
    /// 获取文档输出配置（config/document_output.yaml + 用户覆盖 document_output.user.json）；
    /// 优先级：用户覆盖 > yaml > 历史相对"输出"；解析失败不抛异常
    /// </summary>
    DocumentOutputOptions GetDocumentOutputOptions();

    /// <summary>
    /// 获取照片「特殊位置」打印配置（config/print_settings.yaml 的 photo_corner 段）：
    /// 仅本人照片/证件照版式使用；缺失/非法值回退默认（右上角 25×35mm、距边 10mm），不抛异常。
    /// </summary>
    PhotoCornerOptions GetPhotoCornerOptions();

    /// <summary>
    /// 保存用户选择的输出根（写 AppData 用户级覆盖文件并使配置缓存失效）。
    /// 调用方随后须调用 OutputPathHelper.Configure 生效，必要时触发 IOutputRootMigrationService 迁移
    /// </summary>
    void SetDocumentOutputBaseDirectory(string directory);

    /// <summary>
    /// 恢复默认输出根（删除用户覆盖文件，回退 config/document_output.yaml）
    /// </summary>
    void ResetDocumentOutputBaseDirectory();

    /// <summary>
    /// 保存网络接入配置（写回 network.ini）
    /// </summary>
    void SaveNetworkOptions(NetworkOptions options);

    /// <summary>
    /// 更新数据库连接地址（写回 database.ini 的 Host/Port，保持其余行与密码密文不动）。
    /// 连接串已在运行期固化，改动需重启应用生效。
    /// </summary>
    void UpdateDatabaseEndpoint(string host, int port);

    /// <summary>
    /// 保存Schema配置
    /// </summary>
    void SaveSchemaOptions(SchemaOptions options);

    /// <summary>
    /// 确保配置目录存在，不存在则创
/// </summary>
    void EnsureConfigDirectoryExists();

    /// <summary>
    /// 检查所有配置文件是否存
/// </summary>
    bool CheckConfigFilesExist();

    /// <summary>
    /// 获取缺失的配置文件列
/// </summary>
    List<string> GetMissingConfigFiles();

    /// <summary>
    /// 按默认模板生成缺失的配置文件（配置向导"一键使用默认配置"），
    /// 已存在的文件不覆盖；返回本次实际生成的文件名列表
    /// </summary>
    List<string> GenerateDefaultConfigFiles();

    /// <summary>
    /// 保存数据库配置（写回 database.ini），用于 Android 首次配置向导
    /// </summary>
    void SaveDatabaseOptions(DatabaseOptions options);
}
