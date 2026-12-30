using System.Text.Json;
using Crafto.Abstractions;
using Microsoft.Extensions.AI;
using OpenAI.Chat;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Crafto.Agent;

/// <summary>Preserve legacy Chat Completions wire fields for DeepSeek and Moonshot using the SDK's typed messages.</summary>
internal sealed class CompatibleOpenAiChatClient(IChatClient inner, bool replayReasoning) : DelegatingChatClient(inner)
{
    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
        => InnerClient.GetResponseAsync(PrepareMessages(messages), PrepareOptions(options), cancellationToken);

    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default)
        => InnerClient.GetStreamingResponseAsync(PrepareMessages(messages), PrepareOptions(options), cancellationToken);

#pragma warning disable SCME0001 // JsonPatch is the SDK extension point for provider-specific wire fields.
    private static ChatOptions? PrepareOptions(ChatOptions? options)
    {
        if (options?.MaxOutputTokens is not { } max) return options;
        var compatible = options.Clone();
        compatible.MaxOutputTokens = null;
        var originalFactory = options.RawRepresentationFactory;
        compatible.RawRepresentationFactory = client =>
        {
            var raw = originalFactory?.Invoke(client) as ChatCompletionOptions ?? new ChatCompletionOptions();
            raw.MaxOutputTokenCount = null;
            raw.Patch.Set("$.max_tokens"u8, max);
            return raw;
        };
        return compatible;
    }

    private IEnumerable<ChatMessage> PrepareMessages(IEnumerable<ChatMessage> inputs)
    {
        foreach (var message in inputs)
        {
            if (!replayReasoning || message.Role != ChatRole.Assistant)
            {
                yield return message;
                continue;
            }
            var reasoning = string.Concat(message.Contents.OfType<TextReasoningContent>().Select(part => part.Text));
            if (reasoning.Length == 0 || !message.Contents.OfType<FunctionCallContent>().Any())
            {
                yield return message;
                continue;
            }
            var raw = new AssistantChatMessage(message.Text ?? string.Empty);
            foreach (var call in message.Contents.OfType<FunctionCallContent>())
            {
                var arguments = call.Arguments?.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal) ?? [];
                raw.ToolCalls.Add(ChatToolCall.CreateFunctionToolCall(call.CallId, call.Name,
                    BinaryData.FromBytes(JsonSerializer.SerializeToUtf8Bytes(arguments, AssistantAotJson.ToolObject))));
            }
            raw.Patch.Set("$.reasoning_content"u8, reasoning);
            var compatible = message.Clone();
            compatible.RawRepresentation = raw;
            yield return compatible;
        }
    }
#pragma warning restore SCME0001
}
