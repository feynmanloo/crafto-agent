using Crafto.Abstractions;

namespace Crafto.Agent;

internal static class RuntimeModels
{
    /// <summary>
    /// 输入框里的模型列表就是用户配的那几套，不再按服务商预设脑补。
    /// 以前这里按 <c>KnownModels[provider]</c> 列一长串：连着公司网关、只配了一个 deepseek-flash，
    /// 却能把 OpenAI 预设里的三个 GPT 模型全摆出来，点了必然报错——那些模型端点根本没有。
    /// </summary>
    public static IReadOnlyList<ModelOption> BuildModels(AssistantSettings settings)
    {
        if (settings.Models.Count == 0)
        {
            return [];
        }

        return settings.Models.Select(CreateOption).ToList();
    }

    /// <summary>带上本地目录里的上下文窗口；模型配置里写了覆盖值就用它，查不到才标成估算。</summary>
    private static ModelOption CreateOption(ModelProfile profile)
    {
        var window = profile.ContextWindow ?? ModelContextCatalog.Find(profile.Model);
        return new ModelOption(
            profile.Id,
            profile.DisplayName,
            profile.ProviderName,
            Describe(profile),
            window ?? ModelContextCatalog.FallbackWindow,
            window is null);
    }

    /// <summary>浮层第二行：模型名 / 协议 / 主机。同名时不重复写两遍。</summary>
    private static string Describe(ModelProfile profile)
    {
        var parts = new List<string>(3);
        if (!string.Equals(profile.Model, profile.DisplayName, StringComparison.Ordinal))
        {
            parts.Add(profile.Model);
        }

        parts.Add(profile.EffectiveProtocol switch
        {
            AgentProtocol.AnthropicMessages => "Messages",
            AgentProtocol.OpenAiResponses => "Responses",
            _ => "Chat",
        });

        if (Uri.TryCreate(profile.BaseUrl, UriKind.Absolute, out var uri))
        {
            parts.Add(uri.Host);
        }

        return string.Join(" · ", parts.Where(part => !string.IsNullOrWhiteSpace(part)));
    }
}
