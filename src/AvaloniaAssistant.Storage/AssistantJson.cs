using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using AvaloniaAssistant.Abstractions;

namespace AvaloniaAssistant.Storage;

// 持久化格式固定为 Web 命名、枚举字符串和可读中文，JIT 与 Native AOT 共用同一份契约。
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true, WriteIndented = true)]
[JsonSerializable(typeof(AssistantSettings))]
[JsonSerializable(typeof(ChatSession))]
[JsonSerializable(typeof(WorkbenchData))]
[JsonSerializable(typeof(ExpertPack.Pack), TypeInfoPropertyName = "ExpertPackData")]
public partial class StorageJsonContext : JsonSerializerContext;

public static class AssistantJson
{
    public static readonly StorageJsonContext Context = new(new JsonSerializerOptions(StorageJsonContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    public static JsonSerializerOptions Options => Context.Options;
}
