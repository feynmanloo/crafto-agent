using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using AvaloniaAssistant.Abstractions;
using AvaloniaAssistant.Storage;
using Xunit;

namespace AvaloniaAssistant.Agent.Tests;

public sealed class StorageJsonContractTests
{
    // Compare persisted data to the old JIT contract, not just a round trip with the new reader.
    private static readonly JsonSerializerOptions Legacy = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    [Fact]
    public void GeneratedContractsReadAndWriteLegacyFiles()
    {
        var context = AssistantJson.Context;
        Check(new AssistantSettings
        {
            Models = [new ModelProfile { Id = "one", Name = "本地", Protocol = AgentProtocol.OpenAiResponses }],
            ActiveModelId = "one", Permission = PermissionMode.ReadOnly,
        }, context.AssistantSettings);
        Check(new ChatSession
        {
            Entries = [new ChatEntry { Kind = ChatEntryKind.Assistant, Text = "内容" }],
        }, context.ChatSession);
        Check(new WorkbenchData
        {
            ScheduledTasks = [new ScheduledTask { Frequency = ScheduleFrequency.Weekly }],
        }, context.WorkbenchData);
        Check(new ExpertPack.Pack { Experts = [new ExpertPreset { Name = "测试", Directive = "示例" }] },
            context.ExpertPackData);
    }

    private static void Check<T>(T value, JsonTypeInfo<T> contract)
    {
        var legacy = JsonSerializer.SerializeToElement(value, Legacy);
        var restored = legacy.Deserialize(contract);
        Assert.NotNull(restored);
        Assert.True(JsonElement.DeepEquals(legacy, JsonSerializer.SerializeToElement(restored, contract)));
    }
}
