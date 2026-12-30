using System.ClientModel;
using System.ClientModel.Primitives;
using Crafto.Abstractions;
using Microsoft.Extensions.AI;
using OpenAI;
using OpenAI.Responses;

namespace Crafto.Agent;

internal static class MafChatClientFactory
{
    public static IChatClient Create(AssistantSettings settings)
    {
        var baseUrl = settings.BaseUrl.Trim().TrimEnd('/');
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var endpoint)
            || (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps)
            || endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
        {
            throw new ArgumentException("Base URL 必须是无凭据、查询参数和片段的 HTTP(S) 地址。");
        }

        if (settings.EffectiveProtocol == AgentProtocol.AnthropicMessages)
        {
            // Messages 传输会追加 /v1/messages，保留网关前缀但不重复追加 /v1。
            if (baseUrl.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) baseUrl = baseUrl[..^3];
            return new MafAnthropicChatClient(settings, new Uri(baseUrl + "/"));
        }

        var openAi = new OpenAIClient(new ApiKeyCredential(settings.ApiKey.Trim()), new OpenAIClientOptions
        {
            Endpoint = new Uri(baseUrl + "/"),
            RetryPolicy = new ClientRetryPolicy(0),
        });

        if (settings.EffectiveProtocol == AgentProtocol.OpenAiResponses)
        {
            // 使用 Crafto 的本地历史；不要给服务端留续跑状态。部分兼容网关不接受加密推理字段。
#pragma warning disable MAAI001, OPENAI001
            return openAi.GetResponsesClient().AsIChatClientWithStoredOutputDisabled(settings.Model.Trim(), includeReasoningEncryptedContent: false);
#pragma warning restore MAAI001, OPENAI001
        }

        var chat = openAi.GetChatClient(settings.Model.Trim()).AsIChatClient();
        var deepSeek = settings.Provider == AgentProviderKind.DeepSeek || HostMatches(endpoint, "deepseek.com");
        var compatible = deepSeek || HostMatches(endpoint, "moonshot.cn") || HostMatches(endpoint, "moonshot.ai");
        return compatible ? new CompatibleOpenAiChatClient(chat, replayReasoning: deepSeek) : chat;
    }
    private static bool HostMatches(Uri uri, string domain) => uri.IdnHost.Equals(domain, StringComparison.OrdinalIgnoreCase)
        || uri.IdnHost.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
}
