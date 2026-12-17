using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using InventorAssemblyGen.Core.Mcp;

namespace InventorAssemblyGen.Core.Tests;

internal static class PipeTests
{
    public static int RunAll()
    {
        int failures = 0;
        var tests = new (string Name, Action Body)[]
        {
            (nameof(Pipe_RoundTripsLargeImageAndUnicode), Pipe_RoundTripsLargeImageAndUnicode),
            (nameof(Pipe_ReportsAddInUnavailableWhenNoServer), Pipe_ReportsAddInUnavailableWhenNoServer),
            (nameof(Pipe_ClientReconnectsAfterServerRestart), Pipe_ClientReconnectsAfterServerRestart),
            (nameof(Pipe_MapsErrorResponseToToolError), Pipe_MapsErrorResponseToToolError),
            (nameof(Pipe_HandlerExceptionBecomesInternalError), Pipe_HandlerExceptionBecomesInternalError),
            (nameof(Pipe_SecondClientGetsBusyWhileFirstRequestInFlight), Pipe_SecondClientGetsBusyWhileFirstRequestInFlight),
            (nameof(Pipe_ClientReturnsTimeoutWhenResponseNeverArrives), Pipe_ClientReturnsTimeoutWhenResponseNeverArrives),
            (nameof(Pipe_ServerRecoversAfterPipeNameWasTaken), Pipe_ServerRecoversAfterPipeNameWasTaken),
            (nameof(Pipe_MalformedRequestBecomesInvalidArgs), Pipe_MalformedRequestBecomesInvalidArgs),
            (nameof(Pipe_HandlerTokenCancelledWhenClientDisconnects), Pipe_HandlerTokenCancelledWhenClientDisconnects),
            (nameof(AddInHost_RunsToolsViaPostedWorkAndWrapsResults), AddInHost_RunsToolsViaPostedWorkAndWrapsResults),
            (nameof(AddInHost_PassesCallerGoneTokenToTool), AddInHost_PassesCallerGoneTokenToTool),
            (nameof(Protocol_SerializationIsSingleLineWithoutBom), Protocol_SerializationIsSingleLineWithoutBom),
        };
        foreach (var (name, body) in tests)
        {
            try
            {
                var task = Task.Run(body);
                if (!task.Wait(TimeSpan.FromSeconds(60))) throw new TimeoutException("test timed out");
                Console.WriteLine($"PASS {name}");
            }
            catch (Exception ex)
            {
                failures++;
                Console.Error.WriteLine($"FAIL {name}: {(ex is AggregateException a ? a.InnerException?.Message : ex.Message)}");
            }
        }
        return failures;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Equal(string expected, string actual)
    {
        if (!StringComparer.Ordinal.Equals(expected, actual))
            throw new InvalidOperationException($"Expected '{expected}', got '{actual}'.");
    }

    /// <summary>Ordinal, case-sensitive comparison for exact (e.g. Unicode round-trip) checks.</summary>
    private static void EqualExact(string expected, string actual)
    {
        if (!string.Equals(expected, actual, StringComparison.Ordinal))
            throw new InvalidOperationException($"Expected exactly '{expected}', got '{actual}'.");
    }

    private static string NewName() => "IAG.Test." + Guid.NewGuid().ToString("N");

    /// <summary>Opens a raw client connection and sends one request line (no response is read).</summary>
    private static NamedPipeClientStream SendWithoutWaiting(string name, string tool)
    {
        var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut);
        pipe.Connect(5000);
        var w = new StreamWriter(pipe, new UTF8Encoding(false), 1024, leaveOpen: true) { NewLine = "\n" };
        w.WriteLine(PipeProtocol.Serialize(new PipeRequest { Id = "1", Tool = tool, Args = JsonDocument.Parse("{}").RootElement }));
        w.Flush();
        return pipe;
    }

    private static void Pipe_HandlerTokenCancelledWhenClientDisconnects()
    {
        var name = NewName();
        using var entered = new System.Threading.ManualResetEventSlim();
        using var cancelled = new System.Threading.ManualResetEventSlim();
        using var host = new PipeServerHost(name, (req, ct) =>
        {
            if (req.Tool == "wait")
            {
                entered.Set();
                if (ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(20))) cancelled.Set();
            }
            return new PipeResponse { Id = req.Id, Ok = true, Result = McpToolResult.Text(ct.IsCancellationRequested ? "cancelled" : "ok") };
        });
        host.Start();

        var pipe = SendWithoutWaiting(name, "wait");
        Assert(entered.Wait(TimeSpan.FromSeconds(10)), "request reached the handler");
        System.Threading.Thread.Sleep(500);
        Assert(!cancelled.IsSet, "token stays live while the client is connected");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        pipe.Dispose();
        Assert(cancelled.Wait(TimeSpan.FromSeconds(5)), "token cancelled after the client disconnected");
        Assert(sw.Elapsed < TimeSpan.FromSeconds(5), "cancelled within bound: " + sw.Elapsed);

        using var client = new AddInPipeClient(name, TimeSpan.FromSeconds(10));
        var next = client.Call("x", default);
        Assert(!next.IsError && next.Content[0].Text == "ok", "host serves the next client with a live token: " + next.Content[0].Text);
    }

    private static void AddInHost_PassesCallerGoneTokenToTool()
    {
        var name = NewName();
        using var entered = new System.Threading.ManualResetEventSlim();
        using var cancelled = new System.Threading.ManualResetEventSlim();
        var uiThreads = new System.Collections.Concurrent.BlockingCollection<Action>();
        var ui = new System.Threading.Thread(() => { foreach (var a in uiThreads.GetConsumingEnumerable()) a(); }) { IsBackground = true };
        ui.Start();
        using var host = new InventorAssemblyGen.AddIn.Mcp.McpAddInHost(
            (tool, args, ct) =>
            {
                entered.Set();
                if (ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(20))) cancelled.Set();
                return McpToolResult.Text("done");
            },
            a => uiThreads.Add(a),
            name);
        host.Start();
        try
        {
            var pipe = SendWithoutWaiting(name, "set_parameter");
            Assert(entered.Wait(TimeSpan.FromSeconds(10)), "tool reached on the UI thread");
            pipe.Dispose();
            Assert(cancelled.Wait(TimeSpan.FromSeconds(5)), "tool saw the caller-gone token cancelled");
        }
        finally { uiThreads.CompleteAdding(); }
    }

    private static void AddInHost_RunsToolsViaPostedWorkAndWrapsResults()
    {
        var name = NewName();
        int posted = 0;
        int handlerThread = -1;
        var uiThreads = new System.Collections.Concurrent.BlockingCollection<Action>();
        var ui = new System.Threading.Thread(() => { foreach (var a in uiThreads.GetConsumingEnumerable()) a(); }) { IsBackground = true };
        ui.Start();
        using var host = new InventorAssemblyGen.AddIn.Mcp.McpAddInHost(
            (tool, args) =>
            {
                handlerThread = Environment.CurrentManagedThreadId;
                return tool == "boom" ? McpToolResult.Error("unknown_tool", "nope Ø")
                                      : McpToolResult.Text(tool + ":" + args.GetProperty("x").GetInt32());
            },
            a => { System.Threading.Interlocked.Increment(ref posted); uiThreads.Add(a); },
            name);
        host.Start();
        using var client = new AddInPipeClient(name, TimeSpan.FromSeconds(5));
        var ok = client.Call("inventor_read", JsonDocument.Parse("{\"x\":7}").RootElement);
        Assert(ok.IsError != true && ok.Content[0].Text == "inventor_read:7", "ok result");
        var err = client.Call("boom", JsonDocument.Parse("{\"x\":1}").RootElement);
        Assert(err.IsError == true && err.Content[0].Text.Contains("nope Ø"), "tool error travels as result");
        Assert(posted == 2, "work posted to UI thread: " + posted);
        Assert(handlerThread == ui.ManagedThreadId, "ran on posted thread");
        uiThreads.CompleteAdding();
    }

    private static void Pipe_RoundTripsLargeImageAndUnicode()
    {
        var name = NewName();
        var png = new byte[5 * 1024 * 1024]; new Random(1).NextBytes(png);
        using var host = new PipeServerHost(name, req => new PipeResponse { Id = req.Id, Ok = true,
            Result = new McpToolResult { Content = { McpContent.FromImage(png), McpContent.FromText("Ø20 ° Σταύρος") } } });
        host.Start();
        using var client = new AddInPipeClient(name);
        var r = client.Call("inventor_read", JsonDocument.Parse("{}").RootElement);
        Assert(!r.IsError, "should succeed");
        Assert(Convert.FromBase64String(r.Content[0].Data).SequenceEqual(png), "image bytes intact");
        EqualExact("Ø20 ° Σταύρος", r.Content[1].Text);
    }

    private static void Pipe_ReportsAddInUnavailableWhenNoServer()
    {
        using var client = new AddInPipeClient("IAG.Test.none." + Guid.NewGuid().ToString("N"), TimeSpan.FromMilliseconds(300));
        var r = client.Call("inventor_read", JsonDocument.Parse("{}").RootElement);
        Assert(r.IsError && r.Content[0].Text.StartsWith("[addin_unavailable] Inventor add-in not running"), r.Content[0].Text);
        Equal("[addin_unavailable] Inventor add-in not running — start Inventor 2027 with the InventorAssemblyGen add-in loaded.", r.Content[0].Text);
    }

    private static void Pipe_ClientReconnectsAfterServerRestart()
    {
        var name = NewName();
        Func<PipeRequest, PipeResponse> ok = req => new PipeResponse { Id = req.Id, Ok = true, Result = McpToolResult.Text("ok") };
        using var client = new AddInPipeClient(name);
        using (var h1 = new PipeServerHost(name, ok)) { h1.Start(); Assert(!client.Call("x", default).IsError, "first"); }
        client.Call("x", default); // may fail while no server: allowed
        using var h2 = new PipeServerHost(name, ok); h2.Start();
        Assert(!client.Call("x", default).IsError, "must reconnect to restarted server");
    }

    private static void Pipe_MapsErrorResponseToToolError()
    {
        var name = NewName();
        using var host = new PipeServerHost(name, req => new PipeResponse { Id = req.Id, Ok = false, Error = new PipeError { Code = "unknown_tool", Message = "nope" } });
        host.Start();
        using var client = new AddInPipeClient(name);
        Equal("[unknown_tool] nope", client.Call("x", default).Content[0].Text);
    }

    private static void Pipe_HandlerExceptionBecomesInternalError()
    {
        var name = NewName();
        using var host = new PipeServerHost(name, req => throw new InvalidOperationException("boom"));
        host.Start();
        using var client = new AddInPipeClient(name);
        Equal("[internal_error] boom", client.Call("x", default).Content[0].Text);
        Equal("[internal_error] boom", client.Call("x", default).Content[0].Text);
    }

    private static void Pipe_SecondClientGetsBusyWhileFirstRequestInFlight()
    {
        var name = NewName();
        using var entered = new System.Threading.ManualResetEventSlim();
        using var gate = new System.Threading.ManualResetEventSlim();
        using var host = new PipeServerHost(name, req =>
        {
            entered.Set();
            gate.Wait(TimeSpan.FromSeconds(20));
            return new PipeResponse { Id = req.Id, Ok = true, Result = McpToolResult.Text("first done") };
        });
        host.Start();
        try
        {
            using var first = new AddInPipeClient(name);
            var inFlight = Task.Run(() => first.Call("x", default));
            Assert(entered.Wait(TimeSpan.FromSeconds(10)), "first request reached the handler");

            using var second = new AddInPipeClient(name, TimeSpan.FromMilliseconds(500));
            var busy = second.Call("x", default);
            Equal("[busy] Another MCP client is using Inventor right now; try again.", busy.Content[0].Text);

            gate.Set();
            Assert(inFlight.Wait(TimeSpan.FromSeconds(10)), "first call completes");
            Equal("first done", inFlight.Result.Content[0].Text);
            var later = second.Call("x", default);
            Assert(!later.IsError, "second client succeeds once the first is done: " + later.Content[0].Text);
        }
        finally { gate.Set(); }
    }

    private static void Pipe_ClientReturnsTimeoutWhenResponseNeverArrives()
    {
        var name = NewName();
        using var gate = new System.Threading.ManualResetEventSlim();
        using var host = new PipeServerHost(name, req =>
        {
            gate.Wait(TimeSpan.FromSeconds(20));
            return new PipeResponse { Id = req.Id, Ok = true, Result = McpToolResult.Text("late") };
        });
        host.Start();
        try
        {
            using var client = new AddInPipeClient(name, TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(300));
            var r = client.Call("x", default);
            Equal("[timeout] No response from the Inventor add-in.", r.Content[0].Text);
        }
        finally { gate.Set(); }
    }

    private static void Pipe_ServerRecoversAfterPipeNameWasTaken()
    {
        var name = NewName();
        Func<PipeRequest, PipeResponse> ok = req => new PipeResponse { Id = req.Id, Ok = true, Result = McpToolResult.Text("ok") };
        var squatter = new NamedPipeServerStream(name, PipeDirection.InOut, 1);
        using var host = new PipeServerHost(name, ok);
        host.Start();
        System.Threading.Thread.Sleep(300); // host fails to create its first instance and backs off
        squatter.Dispose();
        using var client = new AddInPipeClient(name, TimeSpan.FromSeconds(10));
        var r = client.Call("x", default);
        Assert(!r.IsError, "host serves once the name is free: " + r.Content[0].Text);
    }

    private static void Pipe_MalformedRequestBecomesInvalidArgs()
    {
        var name = NewName();
        using var host = new PipeServerHost(name, req => new PipeResponse { Id = req.Id, Ok = true, Result = McpToolResult.Text("ok") });
        host.Start();
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut);
        pipe.Connect(5000);
        var enc = new UTF8Encoding(false);
        var w = new StreamWriter(pipe, enc) { AutoFlush = true, NewLine = "\n" };
        var rd = new StreamReader(pipe, enc);
        w.WriteLine("this is not json");
        var resp = PipeProtocol.ParseResponse(rd.ReadLine());
        Assert(!resp.Ok && resp.Error.Code == PipeErrorCodes.InvalidArgs, "expected invalid_args");
    }

    private static void Protocol_SerializationIsSingleLineWithoutBom()
    {
        var req = new PipeRequest { Id = "1", Tool = "t", Args = JsonDocument.Parse("{\"a\":\"line1\\nline2 Ø\"}").RootElement };
        var s = PipeProtocol.Serialize(req);
        Assert(s.IndexOf('\n') < 0 && s.IndexOf('\r') < 0, "no raw newline");
        Assert(s[0] == '{', "no BOM / starts with brace");
        var back = PipeProtocol.ParseRequest(s);
        Equal("t", back.Tool);
        Equal("line1\nline2 Ø", back.Args.GetProperty("a").GetString());
        var rs = PipeProtocol.Serialize(new PipeResponse { Id = "1", Ok = true, Result = McpToolResult.Text("a\nb") });
        Assert(rs.IndexOf('\n') < 0, "no raw newline in response");
        Assert(PipeProtocol.ParseResponse(rs).Ok, "ok parsed");
    }
}
