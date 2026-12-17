using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using InventorAssemblyGen.Core.Macros;
using InventorAssemblyGen.Core.Mcp;

namespace InventorAssemblyGen.Core.Tests;

internal static class MacroTests
{
    public static int RunAll()
    {
        int failures = 0;
        var tests = new (string Name, Action Body)[]
        {
            (nameof(MacroStore_SaveGetRoundTrip), MacroStore_SaveGetRoundTrip),
            (nameof(MacroStore_LeavesNoTmpFile), MacroStore_LeavesNoTmpFile),
            (nameof(MacroStore_RejectsInvalidNames), MacroStore_RejectsInvalidNames),
            (nameof(MacroStore_OverwriteNeedsFlagAndKeepsCreatedUtc), MacroStore_OverwriteNeedsFlagAndKeepsCreatedUtc),
            (nameof(MacroStore_DeleteNeedsConfirmationAndMovesToTrash), MacroStore_DeleteNeedsConfirmationAndMovesToTrash),
            (nameof(MacroStore_CorruptFileListedAsInvalidAndGetIsUnsupported), MacroStore_CorruptFileListedAsInvalidAndGetIsUnsupported),
            (nameof(MacroStore_ListFiltersByTag), MacroStore_ListFiltersByTag),
            (nameof(MacroStore_RecordRunUpdatesLastRun), MacroStore_RecordRunUpdatesLastRun),
            (nameof(MacroStore_RoundTripsNonAsciiText), MacroStore_RoundTripsNonAsciiText),
            (nameof(MacroStore_ConcurrentSavesLeaveValidJson), MacroStore_ConcurrentSavesLeaveValidJson),
            (nameof(MacroStore_TwoInstancesSameDirectoryStayConsistent), MacroStore_TwoInstancesSameDirectoryStayConsistent),
            (nameof(MacroStore_RacingCreatesWithoutOverwriteYieldOneWinner), MacroStore_RacingCreatesWithoutOverwriteYieldOneWinner),
            (nameof(MacroStore_SaveRetriesWhileReaderHoldsFile), MacroStore_SaveRetriesWhileReaderHoldsFile),
            (nameof(MacroArgs_TypeMatrix), MacroArgs_TypeMatrix),
            (nameof(MacroArgs_UnknownAndMissingListedTogether), MacroArgs_UnknownAndMissingListedTogether),
            (nameof(MacroArgs_DefaultsApplied), MacroArgs_DefaultsApplied),
            (nameof(MacroArgs_ArgsMustBeObject), MacroArgs_ArgsMustBeObject),
            (nameof(MacroArgs_ValidateParametersRejectsBadDefinitions), MacroArgs_ValidateParametersRejectsBadDefinitions),
            (nameof(MacroArgs_IsCultureInvariantUnderGreekLocale), MacroArgs_IsCultureInvariantUnderGreekLocale),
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
        if (expected != actual) throw new InvalidOperationException($"expected '{expected}' but was '{actual}'");
    }

    private static string ExpectCode(Action action)
    {
        try { action(); }
        catch (MacroStoreException ex) { return ex.Code; }
        throw new InvalidOperationException("expected MacroStoreException");
    }

    private static void WithStore(Action<MacroStore, string> body)
    {
        string dir = Path.Combine(Path.GetTempPath(), "macrotests-" + Guid.NewGuid().ToString("N"), "macros");
        try { body(new MacroStore(dir), dir); }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(dir), true); } catch { }
        }
    }

    private static MacroDefinition Sample(string name = "box-wdh", params string[] tags) => new MacroDefinition
    {
        Name = name,
        Description = "Rectangular block",
        Script = "public static class Script { }",
        Parameters = new List<MacroParameter> { new MacroParameter { Name = "w", Type = "number", Default = "4", Description = "Width (cm)" } },
        Tags = tags.ToList(),
        Verified = true,
    };

    static void MacroStore_SaveGetRoundTrip()
    {
        WithStore((store, dir) =>
        {
            store.Save(Sample("box-wdh", "part", "primitive"), false);
            var m = store.Get("box-wdh");
            Equal("box-wdh", m.Name); Equal("Rectangular block", m.Description);
            Equal("public static class Script { }", m.Script);
            Equal("1", m.Parameters.Count.ToString());
            Equal("w", m.Parameters[0].Name); Equal("number", m.Parameters[0].Type);
            Equal("4", m.Parameters[0].Default); Equal("Width (cm)", m.Parameters[0].Description);
            Equal("part,primitive", string.Join(",", m.Tags));
            Assert(m.Verified && !m.ReadOnly, "flags");
            string json = File.ReadAllText(Path.Combine(dir, "box-wdh.json"));
            foreach (var key in new[] { "\"name\"", "\"description\"", "\"script\"", "\"parameters\"", "\"default\"", "\"tags\"", "\"readOnly\"", "\"verified\"", "\"createdUtc\"", "\"updatedUtc\"" })
                Assert(json.Contains(key), "missing " + key + " in " + json);
        });
    }

    static void MacroStore_LeavesNoTmpFile()
    {
        WithStore((store, dir) =>
        {
            store.Save(Sample(), false);
            store.Save(Sample(), true);
            Assert(Directory.GetFiles(dir, "*.tmp").Length == 0, "tmp file left behind");
            Equal("1", Directory.GetFiles(dir).Length.ToString());
        });
    }

    static void MacroStore_RejectsInvalidNames()
    {
        WithStore((store, dir) =>
        {
            foreach (var bad in new[] { "Box", "abc\n", "-a", "a b", new string('a', 65), "..\\x", "", null })
            {
                Assert(!MacroStore.IsValidName(bad), "should be invalid: " + bad);
                var m = Sample(); m.Name = bad;
                Equal("invalid_args", ExpectCode(() => store.Save(m, false)));
                Equal("invalid_args", ExpectCode(() => store.Get(bad)));
                Equal("invalid_args", ExpectCode(() => store.Delete(bad, true)));
            }
            Assert(MacroStore.IsValidName("box-wdh"), "box-wdh");
            Assert(MacroStore.IsValidName("m8"), "m8");
            Assert(MacroStore.IsValidName(new string('a', 64)), "64 chars");
        });
    }

    static void MacroStore_OverwriteNeedsFlagAndKeepsCreatedUtc()
    {
        WithStore((store, dir) =>
        {
            store.Save(Sample(), false);
            var created = store.Get("box-wdh").CreatedUtc;
            Thread.Sleep(20);
            Equal("confirmation_required", ExpectCode(() => store.Save(Sample(), false)));
            var again = Sample(); again.Description = "v2";
            store.Save(again, true);
            var m = store.Get("box-wdh");
            Equal("v2", m.Description);
            Assert(m.CreatedUtc == created, "CreatedUtc must be preserved");
            Assert(m.UpdatedUtc > created, "UpdatedUtc must advance");
        });
    }

    static void MacroStore_DeleteNeedsConfirmationAndMovesToTrash()
    {
        WithStore((store, dir) =>
        {
            store.Save(Sample(), false);
            Equal("confirmation_required", ExpectCode(() => store.Delete("box-wdh", false)));
            Assert(File.Exists(Path.Combine(dir, "box-wdh.json")), "still there");
            string trash = store.Delete("box-wdh", true);
            Assert(!File.Exists(Path.Combine(dir, "box-wdh.json")), "gone from macros");
            Assert(File.Exists(trash), "trash file exists");
            Equal("1", Directory.GetFiles(Path.Combine(dir, ".trash")).Length.ToString());
            Assert(Path.GetFileName(trash).StartsWith("box-wdh.") && trash.EndsWith(".json"), "trash name " + trash);
            Equal("0", store.List().Macros.Count.ToString());
            Equal("0", store.List().Invalid.Count.ToString());
            Equal("invalid_args", ExpectCode(() => store.Delete("box-wdh", true)));
        });
    }

    static void MacroStore_CorruptFileListedAsInvalidAndGetIsUnsupported()
    {
        WithStore((store, dir) =>
        {
            store.Save(Sample(), false);
            File.WriteAllText(Path.Combine(dir, "bad.json"), "{not json");
            var list = store.List();
            Equal("1", list.Macros.Count.ToString());
            Equal("1", list.Invalid.Count.ToString());
            Equal("bad.json", list.Invalid[0].File);
            Assert(!string.IsNullOrEmpty(list.Invalid[0].Reason), "reason");
            try { store.Get("bad"); throw new InvalidOperationException("expected exception"); }
            catch (MacroStoreException ex)
            {
                Equal("unsupported", ex.Code);
                Assert(ex.Message.Contains("bad.json"), "message has path: " + ex.Message);
            }
        });
    }

    static void MacroStore_ListFiltersByTag()
    {
        WithStore((store, dir) =>
        {
            store.Save(Sample("a1", "part"), false);
            store.Save(Sample("b2", "asm"), false);
            store.Save(Sample("c3", "part", "asm"), false);
            Equal("3", store.List().Macros.Count.ToString());
            Equal("a1,c3", string.Join(",", store.List("part").Macros.Select(m => m.Name)));
            Equal("b2,c3", string.Join(",", store.List("asm").Macros.Select(m => m.Name)));
            Equal("0", store.List("none").Macros.Count.ToString());
            Assert(store.List().Macros.All(m => m.Script == null), "listing must omit Script");
        });
    }

    static void MacroStore_RecordRunUpdatesLastRun()
    {
        WithStore((store, dir) =>
        {
            store.Save(Sample(), false);
            Assert(store.Get("box-wdh").LastRun == null, "no run yet");
            var when = new DateTime(2026, 10, 30, 12, 5, 0, DateTimeKind.Utc);
            store.RecordRun("box-wdh", new MacroLastRun { Utc = when, Ok = false, Error = "boom" });
            var run = store.Get("box-wdh").LastRun;
            Assert(run != null && !run.Ok && run.Error == "boom" && run.Utc == when, "lastRun");
            Equal("invalid_args", ExpectCode(() => store.RecordRun("missing", new MacroLastRun())));
        });
    }

    static void MacroStore_RoundTripsNonAsciiText()
    {
        WithStore((store, dir) =>
        {
            var m = Sample();
            m.Description = "Ø20 H7 ±0.01 °";
            m.Script = "// Γεια σου\npublic static class Script { }";
            store.Save(m, false);
            var back = store.Get("box-wdh");
            Equal("Ø20 H7 ±0.01 °", back.Description);
            Equal("// Γεια σου\npublic static class Script { }", back.Script);
            string raw = File.ReadAllText(Path.Combine(dir, "box-wdh.json"));
            Assert(raw.Contains("Ø20") && raw.Contains("Γεια"), "non-ASCII must stay readable on disk");
        });
    }

    static void MacroStore_ConcurrentSavesLeaveValidJson()
    {
        WithStore((store, dir) =>
        {
            store.Save(Sample(), false);
            var errors = new System.Collections.Concurrent.ConcurrentBag<Exception>();
            var a = Task.Run(() => Parallel.For(0, 50, i =>
            {
                try { var m = Sample(); m.Description = "d" + i; store.Save(m, true); } catch (Exception ex) { errors.Add(ex); }
            }));
            var b = Task.Run(() => Parallel.For(0, 50, i =>
            {
                try { store.RecordRun("box-wdh", new MacroLastRun { Utc = DateTime.UtcNow, Ok = true }); } catch (Exception ex) { errors.Add(ex); }
            }));
            Task.WaitAll(a, b);
            Assert(errors.IsEmpty, "concurrent errors: " + string.Join(" | ", errors.Select(e => e.GetType().Name + ": " + e.Message)));
            var final = store.Get("box-wdh");
            Equal("box-wdh", final.Name);
            Assert(Directory.GetFiles(dir, "*.tmp").Length == 0, "tmp file left behind");
        });
    }

    static void MacroStore_TwoInstancesSameDirectoryStayConsistent()
    {
        WithStore((store, dir) =>
        {
            var other = new MacroStore(dir);
            store.Save(Sample(), false);
            var errors = new System.Collections.Concurrent.ConcurrentBag<Exception>();
            var tasks = new[]
            {
                Task.Run(() => Parallel.For(0, 40, i => { try { var m = Sample(); m.Description = "a" + i; store.Save(m, true); } catch (Exception ex) { errors.Add(ex); } })),
                Task.Run(() => Parallel.For(0, 40, i => { try { var m = Sample(); m.Description = "b" + i; other.Save(m, true); } catch (Exception ex) { errors.Add(ex); } })),
                Task.Run(() => Parallel.For(0, 40, i => { try { other.RecordRun("box-wdh", new MacroLastRun { Utc = DateTime.UtcNow, Ok = true }); } catch (Exception ex) { errors.Add(ex); } })),
                Task.Run(() => Parallel.For(0, 40, i => { try { store.RecordRun("box-wdh", new MacroLastRun { Utc = DateTime.UtcNow, Ok = false }); } catch (Exception ex) { errors.Add(ex); } })),
            };
            Task.WaitAll(tasks);
            Assert(errors.IsEmpty, "errors: " + string.Join(" | ", errors.Select(e => e.GetType().Name + ": " + e.Message)));
            Equal("box-wdh", store.Get("box-wdh").Name);
            Assert(Directory.GetFiles(dir, "*.tmp").Length == 0, "tmp file left behind");
        });
    }

    static void MacroStore_RacingCreatesWithoutOverwriteYieldOneWinner()
    {
        WithStore((store, dir) =>
        {
            var other = new MacroStore(dir);
            for (int round = 0; round < 20; round++)
            {
                string name = "race-" + round;
                int wins = 0, conf = 0; var unexpected = new System.Collections.Concurrent.ConcurrentBag<string>();
                Parallel.For(0, 4, i =>
                {
                    var m = Sample(); m.Name = name; m.Description = "w" + i;
                    try { (i % 2 == 0 ? store : other).Save(m, false); Interlocked.Increment(ref wins); }
                    catch (MacroStoreException ex) when (ex.Code == "confirmation_required") { Interlocked.Increment(ref conf); }
                    catch (Exception ex) { unexpected.Add(ex.GetType().Name + ": " + ex.Message); }
                });
                Assert(unexpected.IsEmpty, "unexpected: " + string.Join(" | ", unexpected));
                Assert(wins == 1 && conf == 3, "round " + round + ": wins=" + wins + " conf=" + conf);
            }
        });
    }

    static void MacroStore_SaveRetriesWhileReaderHoldsFile()
    {
        WithStore((store, dir) =>
        {
            store.Save(Sample(), false);
            string path = Path.Combine(dir, "box-wdh.json");
            // A reader without delete-share makes the replace fail until it lets go.
            var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var release = Task.Run(() => { Thread.Sleep(80); reader.Dispose(); });
            var m = Sample(); m.Description = "after-reader";
            store.Save(m, true);
            release.Wait();
            Equal("after-reader", store.Get("box-wdh").Description);
        });
    }

    private static JsonElement Json(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static MacroParameter P(string name, string type, string def = null) =>
        new MacroParameter { Name = name, Type = type, Default = def };

    // expected == null means the input must be rejected with invalid_args.
    private static void CheckCase(string type, string jsonValue, string expected)
    {
        var ps = new List<MacroParameter> { P("v", type) };
        var args = Json("{\"v\":" + jsonValue + "}");
        if (expected == null)
        {
            Equal("invalid_args", ExpectCode(() => MacroArgs.Normalize(ps, args)));
            return;
        }
        var result = MacroArgs.Normalize(ps, args);
        Equal(expected, result["v"]);
    }

    static void MacroArgs_TypeMatrix()
    {
        var cases = new (string Type, string Json, string Expected)[]
        {
            ("number", "2.5", "2.5"), ("number", "\"2.5\"", "2.5"), ("number", "\"abc\"", null),
            ("number", "\"NaN\"", null), ("number", "\"Infinity\"", null), ("number", "true", null), ("number", "null", null),
            ("number", "3", "3"),
            ("integer", "3", "3"), ("integer", "\"3\"", "3"), ("integer", "3.5", null), ("integer", "\"3.5\"", null),
            ("integer", "\"9223372036854775808\"", null), ("integer", "-7", "-7"),
            ("boolean", "true", "true"), ("boolean", "false", "false"), ("boolean", "\"true\"", "true"),
            ("boolean", "\"false\"", "false"), ("boolean", "\"yes\"", null), ("boolean", "1", null),
            ("string", "\"x\"", "x"), ("string", "5", null), ("string", "null", null), ("string", "\"\"", ""),
        };
        foreach (var (type, json, expected) in cases)
        {
            try { CheckCase(type, json, expected); }
            catch (Exception ex) { throw new InvalidOperationException($"{type} {json} -> {expected ?? "error"}: {ex.Message}"); }
        }
    }

    static void MacroArgs_UnknownAndMissingListedTogether()
    {
        var ps = new List<MacroParameter> { P("w", "number"), P("h", "number", "1") };
        try
        {
            MacroArgs.Normalize(ps, Json("{\"a\":1,\"b\":2}"));
            throw new InvalidOperationException("expected exception");
        }
        catch (MacroStoreException ex)
        {
            Equal("invalid_args", ex.Code);
            Equal("Unknown args: a, b. Missing args: w.", ex.Message);
        }
    }

    static void MacroArgs_DefaultsApplied()
    {
        var ps = new List<MacroParameter> { P("w", "number", "4"), P("n", "integer", "2"), P("f", "boolean", "true"), P("s", "string", "hi"), P("x", "number", "4.50") };
        var r = MacroArgs.Normalize(ps, Json("{\"n\":5}"));
        Equal("4", r["w"]); Equal("5", r["n"]); Equal("true", r["f"]); Equal("hi", r["s"]); Equal("4.5", r["x"]);
        Equal("5", r.Count.ToString());
        Equal("0", MacroArgs.Normalize(new List<MacroParameter>(), Json("{}")).Count.ToString());
    }

    static void MacroArgs_ArgsMustBeObject()
    {
        var ps = new List<MacroParameter> { P("w", "number", "4") };
        foreach (var bad in new[] { "[1]", "\"x\"", "5", "true" })
            Equal("invalid_args", ExpectCode(() => MacroArgs.Normalize(ps, Json(bad))));
        // Absent or null args behave as an empty object (args are optional on run).
        Equal("4", MacroArgs.Normalize(ps, default)["w"]);
        Equal("4", MacroArgs.Normalize(ps, Json("null"))["w"]);
    }

    static void MacroArgs_ValidateParametersRejectsBadDefinitions()
    {
        Assert(MacroArgs.ValidateParameters(null) == null, "null ok");
        Assert(MacroArgs.ValidateParameters(new List<MacroParameter>()) == null, "empty ok");
        Assert(MacroArgs.ValidateParameters(new List<MacroParameter> { P("w", "number", "4"), P("_n2", "string"), P("flag", "boolean", "false"), P("i", "integer", "-3") }) == null, "good set");
        var bad = new[]
        {
            new List<MacroParameter> { P("1a", "number") },
            new List<MacroParameter> { P("a b", "number") },
            new List<MacroParameter> { P(new string('a', 33), "number") },
            new List<MacroParameter> { P(null, "number") },
            new List<MacroParameter> { P("w", "number"), P("w", "string") },
            new List<MacroParameter> { P("w", "float") },
            new List<MacroParameter> { P("w", null) },
            new List<MacroParameter> { P("w", "Number") },
            new List<MacroParameter> { P("w", "number", "abc") },
            new List<MacroParameter> { P("w", "integer", "1.5") },
            new List<MacroParameter> { P("w", "boolean", "yes") },
            new List<MacroParameter> { P("w\n", "number") },
            new List<MacroParameter> { null },
        };
        for (int i = 0; i < bad.Length; i++)
            Assert(!string.IsNullOrEmpty(MacroArgs.ValidateParameters(bad[i])), "bad definition #" + i + " accepted");
    }

    static void MacroArgs_IsCultureInvariantUnderGreekLocale()
    {
        var saved = CultureInfo.CurrentCulture;
        var savedUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("el-GR");
            CultureInfo.CurrentUICulture = new CultureInfo("el-GR");
            var ps = new List<MacroParameter> { P("v", "number") };
            Equal("invalid_args", ExpectCode(() => MacroArgs.Normalize(ps, Json("{\"v\":\"4,5\"}"))));
            Equal("4.5", MacroArgs.Normalize(ps, Json("{\"v\":4.5}"))["v"]);
            Equal("4.5", MacroArgs.Normalize(ps, Json("{\"v\":\"4.5\"}"))["v"]);
            Equal("0.1", MacroArgs.Normalize(new List<MacroParameter> { P("v", "number", "0.1") }, Json("{}"))["v"]);
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
            CultureInfo.CurrentUICulture = savedUi;
        }
    }
}
