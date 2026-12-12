using System.Text.Json.Serialization;
using AMCL.Core.Auth;

namespace AMCL.Core;

/// <summary>
/// System.Text.Json 源生成上下文。NativeAOT/裁剪发布必需——反射序列化在 AOT 下会丢元数据。
/// 枚举保持数字序列化（与旧版数据文件兼容），不启用 UseStringEnumConverter。
/// </summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(GameInstance))]
[JsonSerializable(typeof(List<GameInstance>))]
[JsonSerializable(typeof(Account))]
[JsonSerializable(typeof(AccountsFile))]
[JsonSerializable(typeof(List<Account>))]
[JsonSerializable(typeof(YggdrasilAuthRequest))]
[JsonSerializable(typeof(YggdrasilRefreshRequest))]
[JsonSerializable(typeof(YggdrasilSignoutRequest))]
[JsonSerializable(typeof(JavasFile))]
[JsonSerializable(typeof(List<JavaEntry>))]
public partial class AppJsonContext : JsonSerializerContext
{
}
