using System.Runtime.CompilerServices;
using System.Text;
using Crafto.Abstractions;
using Microsoft.Agents.AI.Compaction;
using Microsoft.Extensions.AI;

namespace Crafto.Agent;

/// <summary>在每次模型请求前裁剪完整的旧轮次；不写回会话存档，也不调用额外模型。</summary>
internal sealed class MafCompactingChatClient(IChatClient inner, AssistantSettings settings) : DelegatingChatClient(inner)
{
    private readonly long _window = settings.ActiveModel?.ContextWindow ?? ModelContextCatalog.Resolve(settings.Model);
    private readonly int _output = settings.MaxTokens;

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var compacted = await CompactAsync(messages, options, cancellationToken).ConfigureAwait(false);
        await foreach (var update in InnerClient.GetStreamingResponseAsync(compacted, options, cancellationToken)
                           .ConfigureAwait(false))
            yield return update;
    }

    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var compacted = await CompactAsync(messages, options, cancellationToken).ConfigureAwait(false);
        return await InnerClient.GetResponseAsync(compacted, options, cancellationToken).ConfigureAwait(false);
    }

    private Task<IEnumerable<ChatMessage>> CompactAsync(IEnumerable<ChatMessage> messages, ChatOptions? options, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // MAF 按 UTF-8 字节估算；留 20% 余量，加上不在消息列表里的指令与工具 schema。
        long overhead = Encoding.UTF8.GetByteCount(options?.Instructions ?? string.Empty) / 4;
        if (options?.Tools is { } tools)
            foreach (var tool in tools.OfType<AIFunctionDeclaration>())
                overhead += (Encoding.UTF8.GetByteCount(tool.JsonSchema.GetRawText()) +
                    Encoding.UTF8.GetByteCount(tool.Name) + (long)Encoding.UTF8.GetByteCount(tool.Description)) / 4 + 16;
        var budget = (int)Math.Clamp((_window - (options?.MaxOutputTokens ?? _output)) * 0.8 - overhead, 1, int.MaxValue);
        // 保留最后一个完整轮次（包括正在执行的 tool_use/tool_result）及系统指令。
        // 不使用持久化 AIContextProvider：Crafto 每轮重建会话；此处在工具循环每次调用时生效。
#pragma warning disable MAAI001
        return CompactionProvider.CompactAsync(new SlidingWindowCompactionStrategy(
            CompactionTriggers.TokensExceed(budget), minimumPreservedTurns: 1), messages, cancellationToken: token);
#pragma warning restore MAAI001
    }
}
