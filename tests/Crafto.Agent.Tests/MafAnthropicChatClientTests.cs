using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Crafto.Abstractions;
using Microsoft.Extensions.AI;
using Xunit;

namespace Crafto.Agent.Tests;

public sealed class MafAnthropicChatClientTests
{
    [Fact]
    public async Task RoundTripsSignedThinkingToolInputsResultsAndImages()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener = StartListener();
        using var client = CreateClient(listener);
        var firstRequest = ServeOnceAsync(listener, ToolStream, timeout.Token);
        var user = new ChatMessage(ChatRole.User, [new TextContent("look"), new DataContent(new byte[] { 1, 2 }, "image/png")]);
        var response = await client.GetResponseAsync([new ChatMessage(ChatRole.System, "policy"), user], new ChatOptions
        {
            Instructions = "instructions", ModelId = "fixture-override", MaxOutputTokens = 333,
            Temperature = 0.4f, StopSequences = ["stop-here"],
            Tools = [AIFunctionFactory.Create((string value) => value, "lookup")],
        }, timeout.Token);

        var first = await firstRequest;
        Assert.StartsWith("POST /gateway/v1/messages HTTP/", first.Headers);
        Assert.Contains("x-api-key: fake-anthropic-key", first.Headers, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("anthropic-version: 2023-06-01", first.Headers, StringComparison.OrdinalIgnoreCase);
        using (var request = JsonDocument.Parse(first.Body))
        {
            var body = request.RootElement;
            Assert.Equal("fixture-override", body.GetProperty("model").GetString());
            Assert.True(body.GetProperty("stream").GetBoolean());
            Assert.Equal(333, body.GetProperty("max_tokens").GetInt32());
            Assert.Equal(0.4f, body.GetProperty("temperature").GetSingle());
            Assert.Equal("stop-here", body.GetProperty("stop_sequences")[0].GetString());
            Assert.Equal("instructions", body.GetProperty("system")[0].GetProperty("text").GetString());
            Assert.Equal("policy", body.GetProperty("system")[1].GetProperty("text").GetString());
            Assert.Equal("lookup", body.GetProperty("tools")[0].GetProperty("name").GetString());
            Assert.Equal("object", body.GetProperty("tools")[0].GetProperty("input_schema").GetProperty("type").GetString());
            Assert.Equal("AQI=", body.GetProperty("messages")[0].GetProperty("content")[1].GetProperty("source").GetProperty("data").GetString());
        }

        Assert.Equal("msg_1", response.ResponseId);
        Assert.Equal("fixture-served", response.ModelId);
        Assert.Equal(ChatFinishReason.ToolCalls, response.FinishReason);
        Assert.Equal(15, response.Usage?.InputTokenCount); // 8 uncached + 4 cache reads + 3 cache writes
        Assert.Equal(4, response.Usage?.CachedInputTokenCount);
        Assert.Equal(7, response.Usage?.OutputTokenCount);
        Assert.Equal(22, response.Usage?.TotalTokenCount);
        Assert.Equal(3, response.Usage?.AdditionalCounts?["cache_creation_input_tokens"]);
        var assistant = Assert.Single(response.Messages);
        Assert.Collection(assistant.Contents,
            item =>
            {
                var reasoning = Assert.IsType<TextReasoningContent>(item);
                Assert.Equal("think twice", reasoning.Text);
                Assert.Equal("signed", reasoning.ProtectedData);
            },
            item => Assert.Equal("opaque", Assert.IsType<TextReasoningContent>(item).ProtectedData),
            item => Assert.Equal("before", Assert.IsType<TextContent>(item).Text),
            item =>
            {
                var call = Assert.IsType<FunctionCallContent>(item);
                Assert.Equal("tool_1", call.CallId);
                Assert.Equal("lookup", call.Name);
                Assert.Equal("world", Assert.IsType<JsonElement>(call.Arguments!["value"]).GetString());
                Assert.Equal(17, Assert.IsType<JsonElement>(call.Arguments["nested"]).GetProperty("k").GetInt32());
            },
            item => Assert.Equal("tool_2", Assert.IsType<FunctionCallContent>(item).CallId),
            item => Assert.Equal("after", Assert.IsType<TextContent>(item).Text));

        var secondRequest = ServeOnceAsync(listener, TextStream, timeout.Token);
        var second = await client.GetResponseAsync([user, assistant,
            new ChatMessage(ChatRole.Tool, [new FunctionResultContent("tool_1", "found")]),
            new ChatMessage(ChatRole.Tool, [new FunctionResultContent("tool_2", new AIContent[]
            {
                new TextContent("failed"), new DataContent(new byte[] { 3, 4 }, "image/jpeg"),
            }) { Exception = new IOException("failed") }]),
        ], cancellationToken: timeout.Token);
        Assert.Equal("hello back", second.Text);
        using var next = JsonDocument.Parse((await secondRequest).Body);
        var transcript = next.RootElement.GetProperty("messages");
        Assert.Equal(3, transcript.GetArrayLength());
        var replay = transcript[1].GetProperty("content");
        Assert.Equal("thinking", replay[0].GetProperty("type").GetString());
        Assert.Equal("think twice", replay[0].GetProperty("thinking").GetString());
        Assert.Equal("signed", replay[0].GetProperty("signature").GetString());
        Assert.Equal("redacted_thinking", replay[1].GetProperty("type").GetString());
        Assert.Equal("opaque", replay[1].GetProperty("data").GetString());
        Assert.Equal("world", replay[3].GetProperty("input").GetProperty("value").GetString());
        Assert.Equal("user", transcript[2].GetProperty("role").GetString());
        var results = transcript[2].GetProperty("content");
        Assert.Equal("tool_result", results[0].GetProperty("type").GetString());
        Assert.Equal("tool_1", results[0].GetProperty("tool_use_id").GetString());
        Assert.Equal("found", results[0].GetProperty("content").GetString());
        Assert.False(results[0].GetProperty("is_error").GetBoolean());
        Assert.Equal("tool_2", results[1].GetProperty("tool_use_id").GetString());
        Assert.True(results[1].GetProperty("is_error").GetBoolean());
        Assert.Equal("AwQ=", results[1].GetProperty("content")[1].GetProperty("source").GetProperty("data").GetString());
    }

    [Theory]
    [InlineData("tool_use", true)]
    [InlineData("end_turn", true)] // invalid JSON cannot execute if tools were not the finish reason
    [InlineData("max_tokens", true)]
    [InlineData("tool_use", false)]
    public async Task DoesNotEmitMalformedOrUnconfirmedToolCalls(string stopReason, bool complete)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener = StartListener();
        using var client = CreateClient(listener);
        var stream = ToolStream.Replace("world\\\", \\\"nested\\\": {\\\"k\\\": 17}}", "unfinished", StringComparison.Ordinal)
            .Replace("\"stop_reason\":\"tool_use\"", $"\"stop_reason\":\"{stopReason}\"", StringComparison.Ordinal);
        if (!complete) stream = stream[..stream.IndexOf("event: message_stop", StringComparison.Ordinal)];
        var request = ServeOnceAsync(listener, stream, timeout.Token);
        var seen = new List<ChatResponseUpdate>();
        async Task ReadAsync()
        {
            await foreach (var update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hello")], cancellationToken: timeout.Token))
                seen.Add(update);
        }
        if (!complete) await Assert.ThrowsAsync<InvalidOperationException>(ReadAsync);
        else await ReadAsync();
        var calls = seen.SelectMany(update => update.Contents).OfType<FunctionCallContent>().ToArray();
        if (complete && stopReason == "tool_use")
        {
            Assert.NotNull(calls[0].Exception);
            Assert.Empty(calls[0].Arguments!);
        }
        else Assert.Empty(calls);
        Assert.Contains(seen.SelectMany(update => update.Contents), content => content is TextContent { Text: "before" });
        await request;
    }

    [Fact]
    public async Task MalformedWriteReceivesPairedErrorAndOnlyValidRetryWrites()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var listener = StartListener();
        var workspace = Directory.CreateTempSubdirectory("crafto-invalid-tool-");
        try
        {
            var target = Path.Combine(workspace.FullName, "result.txt");
            var settings = new MafRuntimeTests.Settings();
            settings.Current.BaseUrl = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/gateway/v1";
            settings.Current.Protocol = AgentProtocol.AnthropicMessages;
            var server = ObserveAsync();
            var runtime = new MafAgentRuntime(settings, new AgentToolRegistry());
            var request = new AgentRunRequest("retry-test", "write a file", [], "office", PermissionMode.Workspace, workspace.FullName, null);
            var events = await MafRuntimeTests.Collect(runtime.RunAsync(request, timeout.Token));
            var requests = await server;
            Assert.IsType<AgentStreamEvent.RunCompleted>(events[^1]);
            var results = events.OfType<AgentStreamEvent.ToolFinished>().ToArray();
            Assert.Collection(results, result => Assert.True(result.IsError), result => Assert.False(result.IsError));
            Assert.Equal("valid retry", await File.ReadAllTextAsync(target, timeout.Token));
            using var second = JsonDocument.Parse(requests.Body);
            var result = second.RootElement.GetProperty("messages").EnumerateArray()
                .SelectMany(message => message.GetProperty("content").EnumerateArray())
                .Single(block => block.GetProperty("type").GetString() == "tool_result");
            Assert.Equal("bad-call", result.GetProperty("tool_use_id").GetString());
            Assert.True(result.GetProperty("is_error").GetBoolean());
            Assert.DoesNotContain("bad-secret-marker", requests.Body);

            async Task<(string Headers, string Body)> ObserveAsync()
            {
                await ServeOnceAsync(listener, WriteToolStream("bad-call", "{\"path\":\"result.txt\",\"content\":\"bad-secret-marker"), timeout.Token);
                Assert.False(File.Exists(target));
                var retry = await ServeOnceAsync(listener, WriteToolStream("good-call", """{"path":"result.txt","content":"valid retry"}"""), timeout.Token);
                await ServeOnceAsync(listener, TextStream, timeout.Token);
                return retry;
            }
        }
        finally { workspace.Delete(recursive: true); }
    }

    private static string WriteToolStream(string id, string input) => $$$$"""
        event: message_start
        data: {"type":"message_start","message":{"id":"fixture","model":"fixture","usage":{"input_tokens":4}}}

        event: content_block_start
        data: {"type":"content_block_start","index":0,"content_block":{"type":"tool_use","id":"{{{{id}}}}","name":"write_file","input":{}}}

        event: content_block_delta
        data: {"type":"content_block_delta","index":0,"delta":{"type":"input_json_delta","partial_json":{{{{JsonSerializer.Serialize(input)}}}}}}

        event: content_block_stop
        data: {"type":"content_block_stop","index":0}

        event: message_delta
        data: {"type":"message_delta","delta":{"stop_reason":"tool_use"},"usage":{"output_tokens":3}}

        event: message_stop
        data: {"type":"message_stop"}


        """;

    [Fact]
    public async Task RedactsCredentialsInHttpAndStreamErrorsAndNeverFollowsRedirects()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener = StartListener();
        using var destination = StartListener();
        using var client = CreateClient(listener);
        var prompt = new[] { new ChatMessage(ChatRole.User, "hello") };
        var redirected = ServeOnceAsync(listener, "", timeout.Token, "307 Temporary Redirect",
            $"Location: http://127.0.0.1:{((IPEndPoint)destination.LocalEndpoint).Port}/leak\r\n");
        var redirect = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetResponseAsync(prompt, cancellationToken: timeout.Token));
        Assert.Equal(HttpStatusCode.TemporaryRedirect, redirect.StatusCode);
        await redirected;
        Assert.False(destination.Pending());

        const string error = """{"type":"error","error":{"type":"overloaded_error","message":"retry fake-anthropic-key"}}""";
        var unready = ServeOnceAsync(listener, error, timeout.Token, "529 Overloaded");
        var httpError = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetResponseAsync(prompt, cancellationToken: timeout.Token));
        Assert.Equal(529, (int?)httpError.StatusCode);
        Assert.Contains("overloaded_error", httpError.Message);
        Assert.DoesNotContain("fake-anthropic-key", httpError.Message);
        await unready;

        var errored = ServeOnceAsync(listener, $"event: error\ndata: {error}\n\n", timeout.Token);
        var streamError = await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetResponseAsync(prompt, cancellationToken: timeout.Token));
        Assert.Contains("overloaded_error", streamError.Message);
        Assert.DoesNotContain("fake-anthropic-key", streamError.Message);
        await errored;
    }

    [Fact]
    public async Task YieldsBeforeCompletionAndCancelsPendingRead()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        using var listener = StartListener();
        using var client = CreateClient(listener);
        var server = HoldStreamOpenAsync();
        await using var updates = client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hello")], cancellationToken: cancellation.Token).GetAsyncEnumerator();
        Assert.True(await updates.MoveNextAsync());
        Assert.Equal("hello back", Assert.IsType<TextContent>(Assert.Single(updates.Current.Contents)).Text);
        var pending = updates.MoveNextAsync().AsTask();
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await server;

        async Task HoldStreamOpenAsync()
        {
            using var connection = await listener.AcceptTcpClientAsync(timeout.Token);
            await using var stream = connection.GetStream();
            await ReadRequestAsync(stream, timeout.Token);
            var prefix = TextStream[..TextStream.IndexOf("event: content_block_stop", StringComparison.Ordinal)];
            await stream.WriteAsync(Encoding.UTF8.GetBytes(ResponseHeaders("200 OK", "") + prefix), timeout.Token);
            // The client must dispose the response while the server is still waiting to send the tail.
            var buffer = new byte[1];
            Assert.Equal(0, await stream.ReadAsync(buffer, timeout.Token));
        }
    }

    private static IChatClient CreateClient(TcpListener listener) => MafChatClientFactory.Create(new AssistantSettings
    {
        BaseUrl = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/gateway/v1/",
        ApiKey = "fake-anthropic-key", Model = "fixture", Protocol = AgentProtocol.AnthropicMessages,
    });

    private static TcpListener StartListener()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return listener;
    }

    private static string ResponseHeaders(string status, string headers) => $"HTTP/1.1 {status}\r\nContent-Type: text/event-stream\r\nConnection: close\r\n{headers}\r\n";

    private static async Task<(string Headers, string Body)> ServeOnceAsync(TcpListener listener, string data,
        CancellationToken token, string status = "200 OK", string headers = "")
    {
        using var connection = await listener.AcceptTcpClientAsync(token);
        await using var stream = connection.GetStream();
        var request = await ReadRequestAsync(stream, token);
        await stream.WriteAsync(Encoding.UTF8.GetBytes(ResponseHeaders(status, headers) + data), token);
        return request;
    }

    private static async Task<(string Headers, string Body)> ReadRequestAsync(NetworkStream stream, CancellationToken token)
    {
        using var received = new MemoryStream();
        var buffer = new byte[4096];
        var headerEnd = -1;
        var length = 0;
        var headers = "";
        while (true)
        {
            var read = await stream.ReadAsync(buffer, token);
            Assert.True(read > 0);
            received.Write(buffer, 0, read);
            if (headerEnd < 0)
            {
                headerEnd = received.GetBuffer().AsSpan(0, (int)received.Length).IndexOf("\r\n\r\n"u8);
                if (headerEnd >= 0)
                {
                    headers = Encoding.ASCII.GetString(received.GetBuffer(), 0, headerEnd);
                    var contentLength = Assert.Single(headers.Split("\r\n"), header => header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
                    length = int.Parse(contentLength[(contentLength.IndexOf(':') + 1)..]);
                }
            }
            if (headerEnd >= 0 && received.Length - (headerEnd + 4) >= length)
                return (headers, Encoding.UTF8.GetString(received.GetBuffer(), headerEnd + 4, length));
        }
    }

    private const string ToolStream = """
        : test comment

        event: message_start
        data:{"type":"message_start","message":{"id":"msg_1","model":"fixture-served","usage":{"input_tokens":8,"output_tokens":1,"cache_read_input_tokens":4,"cache_creation_input_tokens":3}}}

        event: content_block_start
        data: {"index":0,"content_block":{"type":"thinking","thinking":"think "}}

        data: {"type":"content_block_delta","index":0,
        data: "delta":{"type":"thinking_delta","thinking":"twice"}}

        data: {"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"signed"}}

        data: {"type":"content_block_stop","index":0}

        data: {"type":"content_block_start","index":1,"content_block":{"type":"redacted_thinking","data":"opaque"}}

        data: {"type":"content_block_stop","index":1}

        data: {"type":"ping"}

        data: {"type":"content_block_start","index":2,"content_block":{"type":"text","text":"before"}}

        data: {"type":"content_block_stop","index":2}

        data: {"type":"content_block_start","index":3,"content_block":{"type":"tool_use","id":"tool_1","name":"lookup","input":{}}}

        data: {"type":"content_block_delta","index":3,"delta":{"type":"input_json_delta","partial_json":"{\"value\": \""}}

        data: {"type":"content_block_delta","index":3,"delta":{"type":"input_json_delta","partial_json":"world\", \"nested\": {\"k\": 17}}"}}

        data: {"type":"content_block_stop","index":3}

        data: {"type":"content_block_start","index":4,"content_block":{"type":"tool_use","id":"tool_2","name":"lookup","input":{"value":"other"}}}

        data: {"type":"content_block_stop","index":4}

        data: {"type":"content_block_start","index":5,"content_block":{"type":"text","text":"after"}}

        data: {"type":"content_block_stop","index":5}

        data: {"type":"message_delta","delta":{"stop_reason":"tool_use"},"usage":{"output_tokens":7}}

        event: message_stop
        data: {}


        """;

    private const string TextStream = """
        data: {"type":"message_start","message":{"id":"msg_2","model":"fixture-served"}}

        data: {"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}

        data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"hello back"}}

        event: content_block_stop
        data: {"index":0}

        data: {"type":"message_delta","delta":{"stop_reason":"end_turn"}}

        data: {"type":"message_stop"}


        """;
}
