namespace Crafto.Abstractions;

/// <summary>模型接口协议的界面名称和说明。</summary>
public sealed record ProtocolOption(
    AgentProtocol Kind,
    string Name,
    string Description);

public static class ProtocolCatalog
{
    public static readonly ProtocolOption Chat = new(
        AgentProtocol.OpenAiCompatible,
        "Chat Completions",
        "OpenAI /chat/completions，兼容面最广：vLLM、Ollama、One-API 和多数公司网关。");

    public static readonly ProtocolOption Responses = new(
        AgentProtocol.OpenAiResponses,
        "Responses",
        "OpenAI /responses，支持 reasoning；只有官方端点或代理了 Responses 的网关可用。");

    public static readonly ProtocolOption Messages = new(
        AgentProtocol.AnthropicMessages,
        "Anthropic Messages",
        "Claude /messages，消息结构、工具 schema、流式事件都和 OpenAI 不同。");

    public static readonly IReadOnlyList<ProtocolOption> All = [Chat, Responses, Messages];

    public static ProtocolOption For(AgentProtocol kind)
        => All.FirstOrDefault(option => option.Kind == kind) ?? Chat;
}
