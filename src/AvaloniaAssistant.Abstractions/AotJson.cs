using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace AvaloniaAssistant.Abstractions;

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
internal partial class AssistantAotJsonContext : JsonSerializerContext
{
}

public static class AssistantAotJson
{
    public static JsonSerializerOptions Configure(JsonSerializerOptions options)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported)
        {
            options.TypeInfoResolver = JsonTypeInfoResolver.Combine(
                AssistantAotJsonContext.Default,
                options.TypeInfoResolver ?? new DefaultJsonTypeInfoResolver());
        }

        return options;
    }
}
