using System.Net;
using System.Net.Http.Headers;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Crafto.Abstractions;
using Microsoft.Extensions.AI;

namespace Crafto.Agent;

/// <summary>MAF 的 Anthropic Messages 传输；只使用可在 Native AOT 下工作的 JSON 和 SSE API。</summary>
internal sealed class MafAnthropicChatClient(AssistantSettings settings, Uri endpoint) : IChatClient
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        // x-api-key 不能随重定向转发；共享连接池也不能在不同配置间共享 Cookie。
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    });
    private const string Provider = "anthropic";
    private const string RedactedThinking = "anthropic.redacted_thinking";
    private readonly string _key = settings.ApiKey.Trim();
    private readonly string _model = settings.Model.Trim();
    private readonly int _maxTokens = settings.MaxTokens;

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
        => GetStreamingResponseAsync(messages, options, cancellationToken).ToChatResponseAsync(cancellationToken);

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var modelId = options?.ModelId ?? _model;
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint, "v1/messages"));
        request.Headers.Add("x-api-key", _key);
        request.Headers.Add("anthropic-version", "2023-06-01");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Content = new StringContent(BuildBody(messages, options, modelId).ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var description = $"Anthropic Messages HTTP {(int)response.StatusCode}";
            if ((int)response.StatusCode is >= 300 and < 400)
                throw new HttpRequestException($"{description}：不会向重定向地址发送凭据。", null, response.StatusCode);
            throw new HttpRequestException($"{description}{await ReadHttpErrorAsync(response.Content, cancellationToken).ConfigureAwait(false)}", null, response.StatusCode);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        string? responseId = null, stopReason = null;
        var blocks = new Dictionary<int, StreamBlock>();
        var usage = new MessageUsage();
        // 工具必须等到 message_stop 且 stop_reason 为 tool_use 才能交给 MAF；其后的内容也暂存以保留块顺序。
        List<(AIContent? Content, StreamBlock? Call)>? pending = null;

        ChatResponseUpdate Update(params AIContent[] contents) => new(ChatRole.Assistant, contents)
        {
            ModelId = modelId,
            ResponseId = responseId,
        };
        ChatResponseUpdate? Publish(AIContent? content)
        {
            if (content is null) return null;
            if (pending is null) return Update(content);
            pending.Add((content, null));
            return null;
        }

        await foreach (var frame in SseParser.Create(stream).EnumerateAsync(cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(frame.Data)) continue;
            using var json = ParseFrame(frame.Data);
            var data = json.RootElement;
            switch (String(data, "type") ?? frame.EventType)
            {
                case "message_start":
                    var message = Property(data, "message");
                    responseId = String(message, "id");
                    modelId = String(message, "model") ?? modelId;
                    usage.Read(Property(message, "usage"));
                    break;
                case "content_block_start":
                    var startIndex = BlockIndex(data);
                    var source = Property(data, "content_block");
                    var block = new StreamBlock(source);
                    if (!blocks.TryAdd(startIndex, block)) throw InvalidStream();
                    if (block.Kind == "tool_use") (pending ??= []).Add((null, block));
                    if (Publish(block.InitialContent()) is { } initial) yield return initial;
                    break;
                case "content_block_delta":
                    if (!blocks.TryGetValue(BlockIndex(data), out var active)) throw InvalidStream();
                    if (Publish(active.Append(Property(data, "delta"))) is { } delta) yield return delta;
                    break;
                case "content_block_stop":
                    if (!blocks.Remove(BlockIndex(data), out var closed)) throw InvalidStream();
                    if (Publish(closed.Complete()) is { } end) yield return end;
                    break;
                case "message_delta":
                    stopReason = String(Property(data, "delta"), "stop_reason") ?? stopReason;
                    usage.Read(Property(data, "usage"));
                    break;
                case "message_stop":
                    if (blocks.Count != 0 || stopReason is null) throw InvalidStream();
                    var finishReason = stopReason switch
                    {
                        "tool_use" => ChatFinishReason.ToolCalls,
                        "max_tokens" or "model_context_window_exceeded" => ChatFinishReason.Length,
                        "refusal" => ChatFinishReason.ContentFilter,
                        "end_turn" or "stop_sequence" => ChatFinishReason.Stop,
                        _ => throw new InvalidOperationException($"Anthropic Messages 结束原因不受支持：{SafeDetail(stopReason)}。"),
                    };
                    var contents = new List<AIContent>();
                    if (pending is not null)
                    {
                        foreach (var (content, call) in pending)
                        {
                            if (content is not null) contents.Add(content);
                            else if (finishReason == ChatFinishReason.ToolCalls) contents.Add(call!.FunctionCall());
                        }
                    }
                    if (usage.ToContent() is { } counts) contents.Add(counts);
                    yield return new(ChatRole.Assistant, contents)
                    {
                        ModelId = modelId,
                        ResponseId = responseId,
                        FinishReason = finishReason,
                    };
                    yield break;
                case "error":
                    throw new InvalidOperationException($"Anthropic Messages 流错误{ErrorDetail(data)}");
                // ping 及后续新增的事件类型不影响已知块。
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        throw InvalidStream();
    }

    private JsonObject BuildBody(IEnumerable<ChatMessage> messages, ChatOptions? options, string modelId)
    {
        var transcript = new JsonArray();
        var system = new JsonArray();
        if (!string.IsNullOrWhiteSpace(options?.Instructions)) system.Add((JsonNode)TextBlock(options.Instructions));
        string? previousRole = null;
        JsonArray? previousBlocks = null;
        foreach (var message in messages)
        {
            if (message.Role == ChatRole.System)
            {
                if (!string.IsNullOrWhiteSpace(message.Text)) system.Add((JsonNode)TextBlock(message.Text));
                continue;
            }
            if (message.Role != ChatRole.User && message.Role != ChatRole.Assistant && message.Role != ChatRole.Tool) continue;
            var assistant = message.Role == ChatRole.Assistant;
            var role = assistant ? "assistant" : "user";
            foreach (var item in message.Contents)
            {
                var block = item switch
                {
                    FunctionResultContent result when message.Role == ChatRole.Tool => ToolResult(result),
                    _ when message.Role == ChatRole.Tool => null,
                    FunctionCallContent call when assistant => new JsonObject
                    {
                        ["type"] = "tool_use", ["id"] = call.CallId, ["name"] = call.Name,
                        ["input"] = call.Arguments is null ? new JsonObject() : JsonSerializer.SerializeToNode(
                            call.Arguments.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal), AssistantAotJson.ToolObject),
                    },
                    TextReasoningContent reasoning when assistant && !string.IsNullOrEmpty(reasoning.ProtectedData) =>
                        reasoning.AdditionalProperties?.ContainsKey(RedactedThinking) == true
                            ? new JsonObject { ["type"] = "redacted_thinking", ["data"] = reasoning.ProtectedData }
                            : new JsonObject { ["type"] = "thinking", ["thinking"] = reasoning.Text ?? string.Empty, ["signature"] = reasoning.ProtectedData },
                    _ => TextOrImage(item, allowImages: !assistant),
                };
                if (block is null) continue;
                if (role != previousRole)
                {
                    previousRole = role;
                    previousBlocks = new JsonArray();
                    transcript.Add((JsonNode)new JsonObject { ["role"] = role, ["content"] = previousBlocks });
                }
                previousBlocks!.Add((JsonNode)block);
            }
        }

        var body = new JsonObject
        {
            ["model"] = modelId, ["max_tokens"] = options?.MaxOutputTokens ?? _maxTokens,
            ["stream"] = true, ["messages"] = transcript,
        };
        if (system.Count != 0) body["system"] = system;
        if (options?.Temperature is { } temperature && SupportsTemperature(modelId)) body["temperature"] = temperature;
        if (options?.StopSequences is { Count: > 0 } stopSequences)
            body["stop_sequences"] = new JsonArray(stopSequences.Select(stop => (JsonNode?)JsonValue.Create(stop)).ToArray());
        if (options?.ToolMode is not NoneChatToolMode && options?.Tools is { Count: > 0 })
        {
            var tools = new JsonArray();
            foreach (var tool in options.Tools.OfType<AIFunctionDeclaration>())
            {
                tools.Add((JsonNode)new JsonObject
                {
                    ["name"] = tool.Name, ["description"] = tool.Description,
                    ["input_schema"] = JsonNode.Parse(tool.JsonSchema.GetRawText()),
                });
            }
            if (tools.Count != 0)
            {
                body["tools"] = tools;
                if (options.ToolMode is RequiredChatToolMode required)
                {
                    body["tool_choice"] = required.RequiredFunctionName is { } name
                        ? new JsonObject { ["type"] = "tool", ["name"] = name }
                        : new JsonObject { ["type"] = "any" };
                }
                if (options.AllowMultipleToolCalls == false)
                {
                    var choice = (JsonObject?)body["tool_choice"] ?? new JsonObject { ["type"] = "auto" };
                    choice["disable_parallel_tool_use"] = true;
                    if (choice.Parent is null) body["tool_choice"] = choice;
                }
            }
        }
        return body;
    }

    // 新一代 Claude 不接受非默认采样参数；兼容网关和旧模型仍保留用户的温度设置。
    private static bool SupportsTemperature(string modelId)
    {
        var parts = modelId.Split('-');
        if (parts.Length < 3 || !parts[0].Equals("claude", StringComparison.OrdinalIgnoreCase)) return true;
        if (parts[1].Equals("fable", StringComparison.OrdinalIgnoreCase) || parts[1].Equals("mythos", StringComparison.OrdinalIgnoreCase)) return false;
        return !int.TryParse(parts[2], out var major) || (major < 5
            && !(major == 4 && parts.Length > 3 && int.TryParse(parts[3], out var minor) && minor is >= 7 and <= 9));
    }

    private static JsonObject ToolResult(FunctionResultContent result)
    {
        JsonNode? content;
        if (result.Result is IEnumerable<AIContent> items)
        {
            var blocks = new JsonArray();
            foreach (var item in items)
                if (TextOrImage(item, allowImages: true) is { } block) blocks.Add((JsonNode)block);
            content = blocks.Count != 0 ? blocks : JsonValue.Create(string.Empty);
        }
        else if (result.Result is AIContent item && TextOrImage(item, allowImages: true) is { } block)
        {
            content = new JsonArray(block);
        }
        else
        {
            var text = result.Result switch
            {
                JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
                JsonElement { ValueKind: not JsonValueKind.Undefined } element => element.GetRawText(),
                IReadOnlyDictionary<string, object?> map => JsonSerializer.Serialize(
                    map.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal), AssistantAotJson.ToolObject),
                _ => result.Result?.ToString(),
            };
            content = JsonValue.Create(text ?? string.Empty);
        }
        return new JsonObject
        {
            ["type"] = "tool_result", ["tool_use_id"] = result.CallId,
            ["content"] = content, ["is_error"] = result.Exception is not null,
        };
    }

    private static JsonObject? TextOrImage(AIContent item, bool allowImages) => item switch
    {
        TextContent text when !string.IsNullOrEmpty(text.Text) => TextBlock(text.Text),
        DataContent data when allowImages && data.MediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) => new JsonObject
        {
            ["type"] = "image",
            ["source"] = new JsonObject
            {
                ["type"] = "base64", ["media_type"] = data.MediaType, ["data"] = Convert.ToBase64String(data.Data.Span),
            },
        },
        UriContent uri when allowImages && uri.MediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
            && uri.Uri.IsAbsoluteUri && uri.Uri.Scheme is "http" or "https" && uri.Uri.UserInfo.Length == 0 => new JsonObject
        {
            ["type"] = "image", ["source"] = new JsonObject { ["type"] = "url", ["url"] = uri.Uri.AbsoluteUri },
        },
        _ => null,
    };

    private static JsonObject TextBlock(string text) => new() { ["type"] = "text", ["text"] = text };

    private async Task<string> ReadHttpErrorAsync(HttpContent content, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var buffer = new char[8192];
        var length = await reader.ReadBlockAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
        try
        {
            using var error = JsonDocument.Parse(buffer.AsMemory(0, length));
            return ErrorDetail(error.RootElement);
        }
        catch (JsonException)
        {
            // 不回显未知格式的网关响应（可能包括请求或认证资料）。
            return string.Empty;
        }
    }

    private string ErrorDetail(JsonElement data)
    {
        var error = Property(data, "error");
        var detail = string.Join(": ", new[] { String(error, "type"), String(error, "message") }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        return detail.Length == 0 ? string.Empty : $"：{SafeDetail(detail)}";
    }

    private string SafeDetail(string detail)
    {
        if (_key.Length != 0) detail = detail.Replace(_key, "[redacted]", StringComparison.Ordinal);
        detail = detail.Replace('\r', ' ').Replace('\n', ' ');
        return detail.Length > 1000 ? detail[..1000] + "…" : detail;
    }

    private static InvalidOperationException InvalidStream() => new("Anthropic Messages 流无效或未正常结束。");
    private static JsonDocument ParseFrame(string data)
    {
        try { return JsonDocument.Parse(data); }
        catch (JsonException) { throw InvalidStream(); }
    }
    private static JsonElement Property(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) ? property : default;
    private static string? String(JsonElement value, string name) =>
        Property(value, name) is { ValueKind: JsonValueKind.String } property ? property.GetString() : null;
    private static long? Number(JsonElement value, string name) =>
        Property(value, name) is { ValueKind: JsonValueKind.Number } property && property.TryGetInt64(out var number) ? number : null;
    private static int BlockIndex(JsonElement value) =>
        Number(value, "index") is >= 0 and <= int.MaxValue and var index ? (int)index : throw InvalidStream();

    private sealed class StreamBlock
    {
        private readonly string? _initialText, _id, _name, _input, _redacted;
        private StringBuilder? _arguments, _signature;
        public string? Kind { get; }

        public StreamBlock(JsonElement source)
        {
            Kind = String(source, "type");
            switch (Kind)
            {
                case "text": _initialText = String(source, "text"); break;
                case "thinking":
                    _initialText = String(source, "thinking");
                    if (String(source, "signature") is { Length: > 0 } signature) _signature = new(signature);
                    break;
                case "redacted_thinking": _redacted = String(source, "data"); break;
                case "tool_use":
                    _id = String(source, "id");
                    _name = String(source, "name");
                    var input = Property(source, "input");
                    _input = input.ValueKind == JsonValueKind.Undefined ? null : input.GetRawText();
                    break;
            }
        }

        public AIContent? InitialContent() => Kind switch
        {
            "text" when !string.IsNullOrEmpty(_initialText) => new TextContent(_initialText),
            "thinking" when !string.IsNullOrEmpty(_initialText) => new TextReasoningContent(_initialText),
            "redacted_thinking" when !string.IsNullOrEmpty(_redacted) => new TextReasoningContent(null)
            {
                ProtectedData = _redacted,
                AdditionalProperties = new() { [RedactedThinking] = true },
            },
            _ => null,
        };

        public AIContent? Append(JsonElement delta)
        {
            switch (Kind, String(delta, "type"))
            {
                case ("text", "text_delta") when String(delta, "text") is { Length: > 0 } text:
                    return new TextContent(text);
                case ("thinking", "thinking_delta") when String(delta, "thinking") is { Length: > 0 } thinking:
                    return new TextReasoningContent(thinking);
                case ("thinking", "signature_delta") when String(delta, "signature") is { Length: > 0 } signature:
                    (_signature ??= new()).Append(signature);
                    break;
                case ("tool_use", "input_json_delta") when String(delta, "partial_json") is { Length: > 0 } arguments:
                    (_arguments ??= new()).Append(arguments);
                    break;
            }
            return null;
        }

        // M.E.AI coalesces the thinking deltas and retains ProtectedData from the final update.
        public AIContent? Complete() => _signature is null ? null : new TextReasoningContent(null) { ProtectedData = _signature.ToString() };

        public FunctionCallContent FunctionCall()
        {
            if (string.IsNullOrWhiteSpace(_id) || string.IsNullOrWhiteSpace(_name)) throw InvalidStream();
            try
            {
                using var doc = JsonDocument.Parse(_arguments?.ToString() ?? _input ?? "{}");
                if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();
                var args = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var property in doc.RootElement.EnumerateObject())
                    if (!args.TryAdd(property.Name, property.Value.Clone())) throw new JsonException();
                return new FunctionCallContent(_id, _name, args);
            }
            catch (JsonException)
            {
                // The provider completed the tool turn, but the payload cannot be executed.
                // Keep the call ID so MEAI can send a paired error result. Never replay the malformed JSON.
                return new FunctionCallContent(_id, _name, new Dictionary<string, object?>())
                {
                    Exception = new InvalidOperationException("模型返回了无效的工具参数，未执行工具。请用合法的 JSON 对象重新调用。"),
                };
            }
        }
    }

    private sealed class MessageUsage
    {
        private long? _input, _output, _cacheRead, _cacheWrite;
        public void Read(JsonElement data)
        {
            // message_delta 的值是累计计数，且可能省略 message_start 中的输入和缓存字段。
            _input = Number(data, "input_tokens") ?? _input;
            _output = Number(data, "output_tokens") ?? _output;
            _cacheRead = Number(data, "cache_read_input_tokens") ?? _cacheRead;
            _cacheWrite = Number(data, "cache_creation_input_tokens") ?? _cacheWrite;
        }

        public UsageContent? ToContent()
        {
            if (_input is null && _output is null && _cacheRead is null && _cacheWrite is null) return null;
            long? input = _input is null && _cacheRead is null && _cacheWrite is null
                ? null : (_input ?? 0) + (_cacheRead ?? 0) + (_cacheWrite ?? 0);
            return new(new UsageDetails
            {
                InputTokenCount = input, CachedInputTokenCount = _cacheRead,
                OutputTokenCount = _output, TotalTokenCount = (input ?? 0) + (_output ?? 0),
                AdditionalCounts = _cacheWrite is { } cacheWrite ? new() { ["cache_creation_input_tokens"] = cacheWrite } : null,
            });
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => serviceKey is not null ? null
        : serviceType == typeof(ChatClientMetadata) ? new ChatClientMetadata(Provider, endpoint, _model)
        : serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() { } // HTTP 连接池由进程共享；枚举器负责关闭单次响应。
}
