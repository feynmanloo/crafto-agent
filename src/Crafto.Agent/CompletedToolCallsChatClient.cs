using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Crafto.Agent;

/// <summary>Do not hand provider tool calls to MEAI until that response has a valid tool-call terminator.</summary>
internal sealed class CompletedToolCallsChatClient(IChatClient inner) : DelegatingChatClient(inner)
{
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        List<ChatResponseUpdate>? trailing = null;
        ChatFinishReason? finish = null;
        await foreach (var update in InnerClient.GetStreamingResponseAsync(messages, options, cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            finish = update.FinishReason ?? finish;
            if (update.Contents.Any(content => content is ErrorContent))
            {
                yield return update;
                yield break;
            }
            if (trailing is null && update.Contents.Any(content => content is FunctionCallContent)) trailing = [];
            if (trailing is null) yield return update;
            else trailing.Add(update);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (trailing is null) yield break;
        if (finish != ChatFinishReason.ToolCalls)
            throw new InvalidOperationException("模型返回了未正常结束的工具调用，未执行工具。");
        foreach (var update in trailing) yield return update;
    }
}
