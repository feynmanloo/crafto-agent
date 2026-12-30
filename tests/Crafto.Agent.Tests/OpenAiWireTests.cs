using System.Net;
using System.Net.Sockets;
using System.Text;
using Crafto.Abstractions;
using Crafto.Agent;
using Xunit;

namespace Crafto.Agent.Tests;

public sealed class OpenAiWireTests
{
    [Fact]
    public async Task StreamsTextThroughOpenAiCompatibleEndpoint()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = ServeOnceAsync(listener);

        var settings = new WireSettings
        {
            Provider = AgentProviderKind.DeepSeek,
            ApiKey = "test-key",
            BaseUrl = $"http://127.0.0.1:{port}/v1",
            Model = "test-model",
        };

        var runtime = new MafAgentRuntime(settings, new AgentToolRegistry());
        var request = new AgentRunRequest(
            "wire-test",
            "打个招呼",
            [],
            "office",
            PermissionMode.ReadOnly,
            Path.GetTempPath(),
            null);

        var events = new List<AgentStreamEvent>();
        await foreach (var @event in runtime.RunAsync(request))
        {
            events.Add(@event);
        }

        var wire = await server;
        var body = wire.Split("\r\n\r\n", 2)[1];
        var text = string.Concat(events.OfType<AgentStreamEvent.TextDelta>().Select(item => item.Delta));

        Assert.Contains("你好，世界", text);
        Assert.Contains(events, item => item is AgentStreamEvent.RunCompleted { StopReason: AgentStopReason.Completed });
        Assert.Contains("current_time", body);
        Assert.Contains("test-model", body);
    }

    [Fact]
    public async Task DeepSeekUsesLegacyTokenFieldAndReplaysReasoningWithToolResults()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = ObserveAsync();
        var settings = new WireSettings
        {
            Provider = AgentProviderKind.DeepSeek, ApiKey = "fixture-key",
            BaseUrl = $"http://127.0.0.1:{port}/v1", Model = "deepseek-fixture",
        };
        var runtime = new MafAgentRuntime(settings, new AgentToolRegistry());
        var events = await MafRuntimeTests.Collect(runtime.RunAsync(new AgentRunRequest("deepseek-wire", "probe", [], "office",
            PermissionMode.ReadOnly, null, null), timeout.Token));
        Assert.IsType<AgentStreamEvent.RunCompleted>(events[^1]);
        var (first, second) = await server;
        Assert.Contains("\"max_tokens\"", first);
        Assert.DoesNotContain("max_completion_tokens", first);
        Assert.Contains("\"reasoning_content\":\"fixture-thinking\"", second);
        Assert.Contains("\"tool_call_id\":\"fixture-call\"", second);

        async Task<(string, string)> ObserveAsync()
        {
            var initial = await ServeOnceAsync(listener, DeepSeekToolSse, timeout.Token);
            var followup = await ServeOnceAsync(listener, token: timeout.Token);
            return (initial, followup);
        }
    }

    private const string DeepSeekToolSse = """
        data: {"id":"fixture","object":"chat.completion.chunk","created":1,"model":"deepseek-fixture","choices":[{"index":0,"delta":{"role":"assistant","reasoning_content":"fixture-thinking"},"finish_reason":null}]}

        data: {"id":"fixture","object":"chat.completion.chunk","created":1,"model":"deepseek-fixture","choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"id":"fixture-call","type":"function","function":{"name":"current_time","arguments":"{}"}}]},"finish_reason":null}]}

        data: {"id":"fixture","object":"chat.completion.chunk","created":1,"model":"deepseek-fixture","choices":[{"index":0,"delta":{},"finish_reason":"tool_calls"}]}

        data: [DONE]

        """;

    [Theory]
    [InlineData(AgentProtocol.OpenAiCompatible, "/gateway/v1/chat/completions")]
    [InlineData(AgentProtocol.OpenAiResponses, "/gateway/v1/responses")]
    [InlineData(AgentProtocol.AnthropicMessages, "/gateway/v1/messages")]
    public async Task MafUsesConfiguredEndpointAndStreamsEachProtocol(AgentProtocol protocol, string expectedPath)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = ServeOnceAsync(listener, protocol switch
        {
            AgentProtocol.OpenAiResponses => ResponsesSse,
            AgentProtocol.AnthropicMessages => AnthropicSse,
            _ => null,
        }, timeout.Token);
        var settings = new MafRuntimeTests.Settings();
        settings.Current.BaseUrl = $"http://127.0.0.1:{port}/gateway/v1";
        settings.Current.Protocol = protocol;
        var request = new AgentRunRequest("maf-wire", "hello", [], "office", PermissionMode.ReadOnly, null, null);
        var events = await MafRuntimeTests.Collect(new MafAgentRuntime(settings, new AgentToolRegistry()).RunAsync(request, timeout.Token));
        Assert.Contains(events, update => update is AgentStreamEvent.RunCompleted { StopReason: AgentStopReason.Completed });
        Assert.DoesNotContain(events, update => update is AgentStreamEvent.RunFailed);
        var wire = await server;
        Assert.StartsWith($"POST {expectedPath} HTTP/", wire);
        Assert.Contains(protocol == AgentProtocol.AnthropicMessages ? "x-api-key: local-fixture" : "Authorization: Bearer local-fixture",
            wire, StringComparison.OrdinalIgnoreCase);
        var output = string.Concat(events.OfType<AgentStreamEvent.TextDelta>().Select(update => update.Delta));
        Assert.Equal(protocol == AgentProtocol.OpenAiCompatible ? "你好，世界" : "hello back", output);
        if (protocol == AgentProtocol.OpenAiResponses)
        {
            using var body = System.Text.Json.JsonDocument.Parse(wire.Split("\r\n\r\n", 2)[1]);
            Assert.False(body.RootElement.GetProperty("store").GetBoolean());
            Assert.False(body.RootElement.TryGetProperty("previous_response_id", out _));
        }
    }

    private const string ResponsesSse = """
        event: response.created
        data: {"type":"response.created","sequence_number":0,"response":{"id":"resp_1","object":"response","created_at":1700000000,"status":"in_progress","model":"fixture","output":[]}}

        event: response.output_item.added
        data: {"type":"response.output_item.added","sequence_number":1,"output_index":0,"item":{"id":"msg_1","type":"message","status":"in_progress","role":"assistant","content":[]}}

        event: response.output_text.delta
        data: {"type":"response.output_text.delta","sequence_number":2,"item_id":"msg_1","output_index":0,"content_index":0,"delta":"hello back"}

        event: response.completed
        data: {"type":"response.completed","sequence_number":3,"response":{"id":"resp_1","object":"response","created_at":1700000000,"status":"completed","model":"fixture","output":[],"usage":{"input_tokens":2,"output_tokens":2,"total_tokens":4}}}


        """;

    private const string AnthropicSse = """
        event: message_start
        data: {"type":"message_start","message":{"id":"msg_1","type":"message","role":"assistant","content":[],"model":"fixture","stop_reason":null,"stop_sequence":null,"usage":{"input_tokens":2,"output_tokens":0}}}

        event: content_block_start
        data: {"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}

        event: content_block_delta
        data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"hello back"}}

        event: content_block_stop
        data: {"type":"content_block_stop","index":0}

        event: message_delta
        data: {"type":"message_delta","delta":{"stop_reason":"end_turn","stop_sequence":null},"usage":{"output_tokens":2}}

        event: message_stop
        data: {"type":"message_stop"}


        """;

    private static async Task<string> ServeOnceAsync(TcpListener listener, string? fixture = null, CancellationToken token = default)
    {
        using var client = await listener.AcceptTcpClientAsync(token);
        await using var stream = client.GetStream();

        var requestText = await ReadRequestAsync(stream, token);

        const string payload = """
            data: {"id":"chatcmpl-test","object":"chat.completion.chunk","created":1,"model":"test-model","choices":[{"index":0,"delta":{"role":"assistant","content":"你好"},"finish_reason":null}]}

            data: {"id":"chatcmpl-test","object":"chat.completion.chunk","created":1,"model":"test-model","choices":[{"index":0,"delta":{"content":"，世界"},"finish_reason":null}]}

            data: {"id":"chatcmpl-test","object":"chat.completion.chunk","created":1,"model":"test-model","choices":[{"index":0,"delta":{},"finish_reason":"stop"}]}

            data: [DONE]

            """;

        var response = Encoding.UTF8.GetBytes(
            "HTTP/1.1 200 OK\r\n" +
            "Content-Type: text/event-stream\r\n" +
            "Cache-Control: no-cache\r\n" +
            "Connection: close\r\n" +
            "\r\n" +
            (fixture ?? payload).Replace("\n", "\r\n"));

        await stream.WriteAsync(response);
        await stream.FlushAsync();
        return requestText;
    }

    private static async Task<string> ReadRequestAsync(NetworkStream stream, CancellationToken token)
    {
        using var received = new MemoryStream();
        var buffer = new byte[8192];
        var headerEnd = -1;
        var contentLength = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer, token);
            if (read == 0) break;
            received.Write(buffer, 0, read);
            if (headerEnd < 0)
            {
                headerEnd = received.GetBuffer().AsSpan(0, (int)received.Length).IndexOf("\r\n\r\n"u8);
                if (headerEnd >= 0)
                {
                    var headers = Encoding.ASCII.GetString(received.GetBuffer(), 0, headerEnd);
                    foreach (var line in headers.Split("\r\n"))
                    {
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                            int.TryParse(line[15..].Trim(), out contentLength);
                        if (line.Equals("Expect: 100-continue", StringComparison.OrdinalIgnoreCase))
                            await stream.WriteAsync("HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray(), token);
                    }
                }
            }
            if (headerEnd >= 0 && received.Length >= headerEnd + 4 + contentLength) break;
        }
        return Encoding.UTF8.GetString(received.GetBuffer(), 0, (int)received.Length);
    }

    private sealed class WireSettings : ISettingsProvider
    {
        public AssistantSettings Current { get; } = new();

        public AgentProviderKind Provider
        {
            init => Current.Provider = value;
        }

        public string ApiKey
        {
            init => Current.ApiKey = value;
        }

        public string BaseUrl
        {
            init => Current.BaseUrl = value;
        }

        public string Model
        {
            init => Current.Model = value;
        }

        public event EventHandler? Changed;

        public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task SaveAsync(AssistantSettings settings, CancellationToken cancellationToken = default)
        {
            Changed?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }
}
