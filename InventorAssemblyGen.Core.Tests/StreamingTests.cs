using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using InventorAssemblyGen.Core.LLM;
using InventorAssemblyGen.Core.Models;

namespace InventorAssemblyGen.Core.Tests;

internal static class StreamingTests
{
    public static int RunAll()
    {
        int failures = 0;
        var tests = new (string Name, Action Body)[]
        {
            (nameof(Sse_ParsesContentAndReasoningDeltas), Sse_ParsesContentAndReasoningDeltas),
            (nameof(Sse_IgnoresKeepAlivesBlankLinesAndCrLf), Sse_IgnoresKeepAlivesBlankLinesAndCrLf),
            (nameof(Sse_ErrorObjectThrows), Sse_ErrorObjectThrows),
            (nameof(Sse_FinishReasonCountsAsDone), Sse_FinishReasonCountsAsDone),
            (nameof(OpenAiStream_SendsStreamTrueAndDeliversDeltasInOrder), OpenAiStream_SendsStreamTrueAndDeliversDeltasInOrder),
            (nameof(OpenAiStream_SplitChunkAcrossReads), OpenAiStream_SplitChunkAcrossReads),
            (nameof(OpenAiStream_Http400JsonErrorIsReported), OpenAiStream_Http400JsonErrorIsReported),
            (nameof(OpenAiStream_EndWithoutDoneThrowsCutOff), OpenAiStream_EndWithoutDoneThrowsCutOff),
            (nameof(OpenAiStream_CancellationStops), OpenAiStream_CancellationStops),
            (nameof(OpenAiStream_ConnectionDropIsCutOff), OpenAiStream_ConnectionDropIsCutOff),
            (nameof(CopilotAndOmniRoute_AreStreaming), CopilotAndOmniRoute_AreStreaming),
            (nameof(Planner_StreamsDeltasThenParsesPlan), Planner_StreamsDeltasThenParsesPlan),
        };
        foreach (var (name, body) in tests)
        {
            try
            {
                body();
                Console.WriteLine($"PASS {name}");
            }
            catch (Exception ex)
            {
                failures++;
                Console.WriteLine($"FAIL {name}: {ex.Message}");
            }
        }
        return failures;
    }

    private static string Chunk(string field, string text) =>
        "data: " + JsonSerializer.Serialize(new { choices = new[] { new Dictionary<string, object> { ["delta"] = new Dictionary<string, string> { [field] = text } } } });

    private static void Sse_ParsesContentAndReasoningDeltas()
    {
        var parser = new SseChatStreamParser();
        var deltas = new List<ChatStreamDelta>();
        deltas.AddRange(parser.PushLine(Chunk("reasoning_content", "hm")));
        deltas.AddRange(parser.PushLine(Chunk("content", "Hel")));
        deltas.AddRange(parser.PushLine(Chunk("content", "lo")));
        Assert(!parser.IsDone, "Not done before [DONE].");
        deltas.AddRange(parser.PushLine("data: [DONE]"));

        Assert(deltas.Count == 3, $"Expected 3 deltas, got {deltas.Count}.");
        Assert(deltas[0].Reasoning == "hm" && string.IsNullOrEmpty(deltas[0].Content), "First delta is reasoning.");
        Assert(deltas[1].Content == "Hel" && string.IsNullOrEmpty(deltas[1].Reasoning), "Second delta is content.");
        Assert(deltas[2].Content == "lo", "Third delta is content.");
        Assert(parser.IsDone, "[DONE] ends the stream.");
    }

    private static void Sse_IgnoresKeepAlivesBlankLinesAndCrLf()
    {
        var parser = new SseChatStreamParser();
        var deltas = new List<ChatStreamDelta>();
        deltas.AddRange(parser.PushLine(": ping"));
        deltas.AddRange(parser.PushLine(""));
        deltas.AddRange(parser.PushLine(Chunk("content", "a") + "\r"));
        Assert(deltas.Count == 1 && deltas[0].Content == "a", "Only the content chunk produces a delta.");
    }

    private static void Sse_ErrorObjectThrows()
    {
        var parser = new SseChatStreamParser();
        try
        {
            parser.PushLine("data: {\"error\":{\"message\":\"model not loaded\"}}");
        }
        catch (InvalidOperationException ex)
        {
            Assert(ex.Message.Contains("model not loaded"), "The error message is kept.");
            return;
        }
        throw new Exception("An error object must throw.");
    }

    private static void Sse_FinishReasonCountsAsDone()
    {
        var parser = new SseChatStreamParser();
        parser.PushLine("data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}");
        Assert(parser.IsDone, "finish_reason ends the stream.");
    }

    private static void OpenAiStream_SendsStreamTrueAndDeliversDeltasInOrder()
    {
        string requestBody = null;
        string sse = Chunk("content", "A") + "\n\n" + Chunk("content", "B") + "\n\n" + Chunk("content", "C") + "\n\ndata: [DONE]\n\n";
        var handler = new StreamHandler(request =>
        {
            requestBody = request.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            return SseResponse(sse);
        });
        var provider = new OpenAiChatProvider(new HttpClient(handler), "http://localhost:1234/v1", "m", null);
        var seen = new List<string>();

        string text = ((IStreamingChatProvider)provider)
            .StreamAsync(new[] { new ChatMessage(ChatRole.User, "hi") }, d => seen.Add(d.Content))
            .GetAwaiter().GetResult();

        Assert(requestBody.Contains("\"stream\":true"), "Request must ask for streaming.");
        Assert(string.Join("", seen) == "ABC" && seen.Count == 3, "Deltas arrive in order.");
        Assert(text == "ABC", "Return value is the full content.");
    }

    private static void OpenAiStream_SplitChunkAcrossReads()
    {
        var handler = new StreamHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new ChunkedStream(
                "data: {\"choices\":[{\"delta\":{\"con",
                "tent\":\"X\"}}]}\n\ndata: [DONE]\n"))
        });
        var provider = new OpenAiChatProvider(new HttpClient(handler), "http://localhost:1234/v1", "m", null);
        string text = provider.StreamAsync(new[] { new ChatMessage(ChatRole.User, "hi") }, _ => { }).GetAwaiter().GetResult();
        Assert(text == "X", $"Expected X, got '{text}'.");
    }

    private static void OpenAiStream_Http400JsonErrorIsReported()
    {
        var handler = new StreamHandler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("{\"error\":\"Engine protocol predict request returned 500\"}", Encoding.UTF8, "application/json")
        });
        var provider = new OpenAiChatProvider(new HttpClient(handler), "http://localhost:1234/v1", "m", null);
        try
        {
            provider.StreamAsync(new[] { new ChatMessage(ChatRole.User, "hi") }, _ => { }).GetAwaiter().GetResult();
        }
        catch (HttpRequestException ex)
        {
            Assert(ex.StatusCode == HttpStatusCode.BadRequest, "Status code is kept.");
            Assert(ex.Message.Contains("Engine protocol"), "Server message is kept.");
            return;
        }
        throw new Exception("HTTP 400 must throw HttpRequestException.");
    }

    private static void OpenAiStream_EndWithoutDoneThrowsCutOff()
    {
        var handler = new StreamHandler(_ => SseResponse(Chunk("content", "partial") + "\n\n"));
        var provider = new OpenAiChatProvider(new HttpClient(handler), "http://localhost:1234/v1", "m", null);
        try
        {
            provider.StreamAsync(new[] { new ChatMessage(ChatRole.User, "hi") }, _ => { }).GetAwaiter().GetResult();
        }
        catch (IOException ex)
        {
            Assert(ex.Message == "The reply was cut off before it finished.", $"Unexpected message: {ex.Message}");
            return;
        }
        throw new Exception("A stream without [DONE] must throw.");
    }

    private static void OpenAiStream_CancellationStops()
    {
        var gate = new BlockingStream(Chunk("content", "first") + "\n\n");
        var handler = new StreamHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(gate) });
        var provider = new OpenAiChatProvider(new HttpClient(handler), "http://localhost:1234/v1", "m", null);
        using var cts = new CancellationTokenSource();
        try
        {
            provider.StreamAsync(
                new[] { new ChatMessage(ChatRole.User, "hi") },
                _ => cts.Cancel(),
                cts.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            return;
        }
        throw new Exception("Cancellation must stop the stream.");
    }

    private static void OpenAiStream_ConnectionDropIsCutOff()
    {
        var handler = new StreamHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new DroppingStream(Chunk("content", "partial") + "\n\n"))
        });
        var provider = new OpenAiChatProvider(new HttpClient(handler), "http://localhost:1234/v1", "m", null);
        try
        {
            provider.StreamAsync(new[] { new ChatMessage(ChatRole.User, "hi") }, _ => { }).GetAwaiter().GetResult();
        }
        catch (IOException ex)
        {
            Assert(ex.Message == "The reply was cut off before it finished.", $"Unexpected message: {ex.Message}");
            Assert(ex.InnerException != null, "The original error is kept as the inner exception.");
            return;
        }
        throw new Exception("A dropped connection must throw the cut-off IOException.");
    }

    /// <summary>Returns its text once, then fails like a dropped connection.</summary>
    private sealed class DroppingStream : Stream
    {
        private byte[] _first;

        public DroppingStream(string first)
        {
            _first = Encoding.UTF8.GetBytes(first);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_first == null)
                throw new IOException("The response ended prematurely.");
            Array.Copy(_first, 0, buffer, offset, _first.Length);
            int length = _first.Length;
            _first = null;
            return length;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static void CopilotAndOmniRoute_AreStreaming()
    {
        var client = new HttpClient(new StreamHandler(_ => SseResponse("data: [DONE]\n")));
        Assert(new GitHubCopilotChatProvider(client, GitHubCopilotChatProvider.DefaultBaseUrl, "m", "k") is IStreamingChatProvider, "Copilot streams.");
        Assert(new OmniRouteChatProvider(client, OmniRouteChatProvider.DefaultBaseUrl, "m", "k") is IStreamingChatProvider, "OmniRoute streams.");
    }

    private static void Planner_StreamsDeltasThenParsesPlan()
    {
        string planJson = DesignPlanSerializer.Serialize(MachineDesignTests.LatheConcept(FourthAxisKind.C));
        int third = planJson.Length / 3;
        var provider = new FakeStreamingProvider(new[]
        {
            planJson.Substring(0, third),
            planJson.Substring(third, third),
            planJson.Substring(2 * third)
        });
        var deltas = new List<ChatStreamDelta>();

        MachineDesignPlanResult result = new MachineDesignPlanner(provider)
            .CreatePlanAsync(new[] { new ChatMessage(ChatRole.User, "Build a lathe.") }, deltas.Add, CancellationToken.None)
            .GetAwaiter().GetResult();

        Assert(deltas.Count == 3, $"Expected 3 deltas, got {deltas.Count}.");
        Assert(result.Validation.IsValid, "The streamed plan must validate.");
    }

    private static HttpResponseMessage SseResponse(string body) =>
        new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/event-stream") };

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    private sealed class StreamHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

        public StreamHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            _respond = respond;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(_respond(request));
        }
    }

    /// <summary>Returns each piece from a separate Read call, like a network stream.</summary>
    private sealed class ChunkedStream : Stream
    {
        private readonly Queue<byte[]> _pieces;

        public ChunkedStream(params string[] pieces)
        {
            _pieces = new Queue<byte[]>(pieces.Select(Encoding.UTF8.GetBytes));
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_pieces.Count == 0)
                return 0;
            byte[] piece = _pieces.Dequeue();
            Array.Copy(piece, 0, buffer, offset, piece.Length);
            return piece.Length;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>Returns its text once, then blocks until the read is cancelled.</summary>
    private sealed class BlockingStream : Stream
    {
        private byte[] _first;

        public BlockingStream(string first)
        {
            _first = Encoding.UTF8.GetBytes(first);
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_first != null)
            {
                _first.CopyTo(buffer);
                int length = _first.Length;
                _first = null;
                return length;
            }
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class FakeStreamingProvider : IStreamingChatProvider
    {
        private readonly string[] _pieces;

        public FakeStreamingProvider(string[] pieces)
        {
            _pieces = pieces;
        }

        public string DisplayName => "Fake streaming provider";

        public bool IsRemote => false;

        public Task<IReadOnlyList<string>> GetModelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(new[] { "m" });

        public Task<string> CompleteAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The planner must stream when the provider supports it.");

        public Task<string> StreamAsync(IReadOnlyList<ChatMessage> messages, Action<ChatStreamDelta> onDelta, CancellationToken cancellationToken = default)
        {
            foreach (string piece in _pieces)
                onDelta(new ChatStreamDelta(piece, null));
            return Task.FromResult(string.Concat(_pieces));
        }
    }
}
