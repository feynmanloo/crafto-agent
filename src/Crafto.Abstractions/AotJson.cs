using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Crafto.Abstractions;

/// <summary>
/// 动态工具参数的已知 JSON 类型。设置、会话和工作台的存储契约由 StorageJsonContext 生成。
/// </summary>
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(JsonArray))]
[JsonSerializable(typeof(JsonNode))]
[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(object))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(Dictionary<string, object>))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(long))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(decimal))]
internal partial class AssistantAotJsonContext : JsonSerializerContext
{
}

public static class AssistantAotJson
{
    public static JsonTypeInfo<Dictionary<string, object?>> ToolObject => AssistantAotJsonContext.Default.DictionaryStringObject;
    public static JsonSerializerOptions Options => AssistantAotJsonContext.Default.Options;
}
