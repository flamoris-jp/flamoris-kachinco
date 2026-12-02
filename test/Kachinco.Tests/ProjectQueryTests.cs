using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using Flamoris.Mcp.Core;
using Kachinco.Core;
using Kachinco.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace Kachinco.Tests;

[TestClass]
public sealed class ProjectQueryTests
{
    private static int FrameBytes(McpResult result)
    {
        var method = typeof(McpBoundary).Assembly.GetType("Flamoris.Mcp.Core.McpProtocol")!
            .GetMethod("ToWire", BindingFlags.NonPublic | BindingFlags.Static)!;
        var wire = (CallToolResult)method.Invoke(null, [result])!;
        return JsonSerializer.SerializeToUtf8Bytes(new { type = "result", id = new string('a', 32), result = wire },
            McpJsonUtilities.DefaultOptions).Length;
    }

    [TestMethod]
    public async Task DefaultFullShapeAndExplicitSummaryLeaveNativeHistoryUntouched()
    {
        using var h = new McpCoreHarness();
        using var grant = await h.Boundary.EnableAsync(McpPermission.ReadOnly);
        var before = h.Fixture.Session.GetProject();
        var full = await h.Call(grant, "get_project");
        Assert.IsFalse(full.IsError, full.Error);
        Assert.IsTrue(full.Value!.Value.GetProperty("project").TryGetProperty("schemaVersion", out _));
        var summary = await h.Call(grant, "get_project", new { view = "summary" }, h.Guard());
        Assert.IsFalse(summary.IsError, summary.Error);
        var value = summary.Value!.Value;
        Assert.AreEqual(2, value.GetProperty("project").GetProperty("assetCount").GetInt32());
        Assert.AreEqual(1, value.GetProperty("project").GetProperty("sequenceCount").GetInt32());
        Assert.AreEqual(before, h.Fixture.Session.GetProject());
        Assert.AreEqual(0, h.Changes);
    }

    [TestMethod]
    public async Task OversizedDuplicatedWireBecomesSmallErrorAndTheGrantRemainsUsable()
    {
        using var h = new McpCoreHarness(new McpOptions { RequestTimeoutMs = 120000 });
        var f = h.Fixture;
        var assets = f.Project.Assets.ToBuilder();
        string directories = string.Join('/', Enumerable.Repeat(new string('x', 100), 10));
        for (int i = 0; i < 3000; i++)
            assets.Add(new(Fixture.Id(1000 + i), "asset-" + i, "media/" + directories + "/" + i + ".mp4", MediaKind.Mov, Fixture.T));
        var replaced = f.Session.ReplaceProject(f.Project with { Assets = assets.ToImmutable() });
        Assert.IsTrue(replaced.Success, string.Join(';', replaced.Diagnostics.Select(d => d.Message)));
        var before = f.Session.GetProject();
        var oldShape = JsonSerializer.SerializeToElement(new { revision = before.Revision.ToString(),
            project = JsonSerializer.Deserialize<JsonElement>(ProjectJson.Serialize(f.Project).Value!),
            context = new { sequenceId = f.SequenceId }, before.CanUndo, before.CanRedo });
        Assert.IsTrue(FrameBytes(new(oldShape)) > 4 * 1024 * 1024,
            "Fixture must reproduce the complete SDK envelope exceeding the connector's bound.");
        using var grant = await h.Boundary.EnableAsync(McpPermission.ReadOnly);
        var full = await h.Call(grant, "get_project", guard: h.Guard());
        Assert.AreEqual("project_snapshot_too_large", full.Error);
        Assert.IsTrue(FrameBytes(full) < 4096);
        var page = await h.Call(grant, "get_project", new { view = "assets", limit = 64 }, h.Guard());
        Assert.IsFalse(page.IsError, page.Error);
        Assert.AreEqual(3002, page.Value!.Value.GetProperty("total").GetInt32());
        Assert.AreEqual(64, page.Value.Value.GetProperty("items").GetArrayLength());
        Assert.IsTrue(FrameBytes(page) < 4 * 1024 * 1024);
        Assert.AreEqual(before, f.Session.GetProject());
    }

    [TestMethod]
    public async Task AssetPagingIsStableAndDoesNotInlineProgramBodies()
    {
        using var h = new McpCoreHarness();
        using var grant = await h.Boundary.EnableAsync(McpPermission.ReadOnly);
        var first = (await h.Call(grant, "get_project", new { view = "assets", limit = 1 }, h.Guard())).Value!.Value;
        var second = (await h.Call(grant, "get_project", new { view = "assets", limit = 1, offset = 1 }, h.Guard())).Value!.Value;
        Assert.AreEqual(1, first.GetProperty("nextOffset").GetInt32());
        Assert.AreEqual(JsonValueKind.Null, second.GetProperty("nextOffset").ValueKind);
        Assert.AreEqual(h.Fixture.MovId, first.GetProperty("items")[0].GetProperty("id").GetGuid());
        Assert.AreEqual(h.Fixture.WavId, second.GetProperty("items")[0].GetProperty("id").GetGuid());
        var asset = first.GetProperty("items")[0];
        Assert.IsTrue(asset.TryGetProperty("hasTextComposition", out _));
        Assert.IsFalse(asset.TryGetProperty("textComposition", out _));
        Assert.IsFalse(asset.TryGetProperty("provenance", out _));
        var empty = await h.Call(grant, "get_project", new { view = "assets", offset = 2 }, h.Guard());
        Assert.AreEqual(0, empty.Value!.Value.GetProperty("items").GetArrayLength());
        Assert.AreEqual(McpErrors.InvalidRequest,
            (await h.Call(grant, "get_project", new { view = "assets", offset = 3 }, h.Guard())).Error);
    }

    [TestMethod]
    public async Task ScopedQueriesKeepSemanticTrackOrderAndCanonicalStringTicks()
    {
        using var h = new McpCoreHarness();
        using var grant = await h.Boundary.EnableAsync(McpPermission.ReadOnly);
        var f = h.Fixture;
        var sequence = (await h.Call(grant, "get_project", new { view = "sequences" }, h.Guard())).Value!.Value.GetProperty("items")[0];
        Assert.AreEqual((8 * Fixture.T).ToString(), sequence.GetProperty("durationTicks").GetString());
        var tracks = (await h.Call(grant, "get_project", new { view = "tracks", sequenceId = f.SequenceId }, h.Guard())).Value!.Value.GetProperty("items");
        CollectionAssert.AreEqual(new[] { f.VideoTrackId, f.AudioTrackId, f.SubtitleTrackId },
            tracks.EnumerateArray().Select(t => t.GetProperty("id").GetGuid()).ToArray());
        var clip = (await h.Call(grant, "get_project", new { view = "clips", sequenceId = f.SequenceId, trackId = f.VideoTrackId }, h.Guard())).Value!.Value.GetProperty("items")[0];
        Assert.AreEqual("0", clip.GetProperty("startTicks").GetString());
        Assert.IsFalse(clip.TryGetProperty("pixelProgram", out _));
        Assert.IsTrue(clip.TryGetProperty("hasPixelProgram", out _));
        var caption = (await h.Call(grant, "get_project", new { view = "captions", sequenceId = f.SequenceId, trackId = f.SubtitleTrackId }, h.Guard())).Value!.Value.GetProperty("items")[0];
        Assert.AreEqual("存在薄明\nBefore the first", caption.GetProperty("text").GetString());
    }

    [TestMethod]
    public async Task SelectorsBoundsDuplicatesAndStalePagesFailWithoutEdits()
    {
        using var h = new McpCoreHarness();
        using var grant = await h.Boundary.EnableAsync(McpPermission.ReadOnly);
        var before = h.Fixture.Session.GetProject();
        foreach (object input in new object[] {
            new { view = "bogus" }, new { view = "summary", offset = 0 },
            new { view = "assets", sequenceId = h.Fixture.SequenceId },
            new { view = "tracks" }, new { view = "clips", sequenceId = h.Fixture.SequenceId },
            new { view = "assets", limit = 65 }, new { view = "assets", limit = 0 },
            new { view = "assets", offset = -1 }, new { view = "assets", offset = "0" },
            new { view = "assets", surprise = true }, new { view = (string?)null } })
            Assert.AreEqual(McpErrors.InvalidRequest, (await h.Call(grant, "get_project", input, h.Guard())).Error);
        var duplicate = JsonSerializer.Deserialize<JsonElement>("{\"view\":\"assets\",\"view\":\"assets\"}");
        Assert.AreEqual(McpErrors.InvalidRequest,
            (await h.Boundary.InvokeAsync(grant, "get_project", duplicate, h.Guard())).Error);
        Assert.AreEqual("sequence_not_found", (await h.Call(grant, "get_project",
            new { view = "tracks", sequenceId = Fixture.Id(500) }, h.Guard())).Error);
        Assert.AreEqual(before, h.Fixture.Session.GetProject());
        var stale = h.Guard();
        Assert.IsTrue(h.Fixture.Edit(new SetTrackEnabled(h.Fixture.SequenceId, h.Fixture.VideoTrackId, false)).Success);
        Assert.AreEqual(McpErrors.StaleRevision,
            (await h.Call(grant, "get_project", new { view = "assets", offset = 1 }, stale)).Error);
        Assert.AreEqual(0, h.Changes);
    }

    [TestMethod]
    public async Task UnicodePageBudgetRejectsLargePageAndAcceptsSmallerPage()
    {
        using var h = new McpCoreHarness();
        var assets = h.Fixture.Project.Assets.ToBuilder();
        string path = string.Join('/', Enumerable.Repeat(new string('あ', 90), 10));
        for (int i = 0; i < 64; i++)
            assets.Add(new(Fixture.Id(100 + i), "日本語-" + i, "media/" + path + "/" + i + ".mp4", MediaKind.Mov, Fixture.T));
        var replaced = h.Fixture.Session.ReplaceProject(h.Fixture.Project with { Assets = assets.ToImmutable() });
        Assert.IsTrue(replaced.Success, string.Join(';', replaced.Diagnostics.Select(d => d.Message)));
        using var grant = await h.Boundary.EnableAsync(McpPermission.ReadOnly);
        Assert.AreEqual("project_query_too_large",
            (await h.Call(grant, "get_project", new { view = "assets", limit = 64 }, h.Guard())).Error);
        var small = await h.Call(grant, "get_project", new { view = "assets", offset = 2, limit = 1 }, h.Guard());
        Assert.IsFalse(small.IsError, small.Error);
        Assert.IsTrue(FrameBytes(small) < 4 * 1024 * 1024);
    }
}
