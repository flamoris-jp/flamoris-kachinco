using System.Text.Json.Nodes;
using Kachinco.Core;
using Kachinco.Infrastructure;
using Kachinco.Native;
using Flamoris.Mcp.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;
namespace Kachinco.Tests;
[TestClass]
[DoNotParallelize]
public sealed class ScriptAuthoringTests
{
    private static ScriptAuthoring Runner()
    {
        string? root = Environment.GetEnvironmentVariable("KACHINCO_SCRIPT_TEST_RUNTIME");
        if (root is null) Assert.Inconclusive("Pinned WASI runtime is not installed for integration tests.");
        return new(root!);
    }
    [TestMethod]
    public async Task McpAuthoringAndOutlineQueriesShareTheVisibleReadOnlyBoundary()
    {
        string? root=Environment.GetEnvironmentVariable("KACHINCO_SCRIPT_TEST_RUNTIME");
        if(root is null)Assert.Inconclusive("Pinned runtime not installed.");
        using var h=new McpCoreHarness(additional:[ScriptAuthoringMcpTools.Create(root),ScriptAuthoringMcpTools.CreateOutlines()]);
        using var grant=await h.Boundary.EnableAsync(McpPermission.ReadOnly);
        var before=h.Fixture.Session.GetProject();
        var output=await h.Call(grant,"author_script",new { domain="data",source="def build(inputs):\n    return {'value':sum(range(200))}",inputs=new {} });
        Assert.IsFalse(output.IsError,output.Error);
        Assert.AreEqual(19900,output.Value!.Value.GetProperty("result").GetProperty("value").GetInt32());
        var doc=KineticComposition.New();doc["clips"]![0]!["text"]="a";
        var outlines=await h.Call(grant,"text_outlines",new { compositionJson=doc.ToJsonString() });
        Assert.IsFalse(outlines.IsError,outlines.Error);
        Assert.AreEqual(before,h.Fixture.Session.GetProject());
    }
    [TestMethod]
    public async Task CollectionsLoopsHelpersAndRepeatableGuestTimeAndRandomWork()
    {
        const string source = """
            import os, time, random
            def build(inputs):
                values = [i*i for i in range(1000)]
                values[3] = inputs['value']
                return {'sum':sum(values), 'first':values[:4], 'env':dict(os.environ),
                        'time':time.time(), 'random':random.random()}
            """;
        var runner = Runner(); var inputs = new JsonObject { ["value"] = 42 };
        var first = await runner.RunAsync("data", source, inputs, 42);
        var second = await runner.RunAsync("data", source, inputs, 42);
        Assert.IsTrue(JsonNode.DeepEquals(first, second));
        Assert.AreEqual(0, first["result"]!["env"]!.AsObject().Count);
        Assert.AreEqual(332833533, first["result"]!["sum"]!.GetValue<int>());
        Assert.AreEqual(0d, first["result"]!["time"]!.GetValue<double>());
        Assert.IsTrue(JsonNode.DeepEquals(first, ScriptAuthoring.Open(first.ToJsonString())));
        Assert.AreEqual(42, inputs["value"]!.GetValue<int>());
    }
    [TestMethod]
    public async Task HostFilesWritesNetworkingProcessesAndRuntimeModificationAreDenied()
    {
        string marker = Path.Combine(Path.GetTempPath(), "kachinco-secret-" + Guid.NewGuid());
        await File.WriteAllTextAsync(marker, "not-for-the-guest");
        try
        {
            string escaped = System.Text.Json.JsonSerializer.Serialize(marker);
            var input = new JsonObject(); var runner = Runner();
            foreach (string statement in new[] { $"return open({escaped}).read()", $"open({escaped},'w').write('bad'); return 1",
                "open('/usr/local/lib/python3.15/json/__init__.py','w').write('bad'); return 1",
                "open('/bootstrap/../request.json').read(); return 1",
                "import socket; socket.socket().connect(('127.0.0.1',80)); return 1",
                "import subprocess; subprocess.run(['whoami']); return 1",
                "import ctypes; return ctypes.CDLL(None).system(b'whoami')" })
            {
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => runner.RunAsync("data", "def build(inputs):\n    " + statement, input));
                Assert.AreEqual("not-for-the-guest", await File.ReadAllTextAsync(marker));
            }
        }
        finally { File.Delete(marker); }
    }
    [TestMethod]
    public async Task AllocationAndOutputFloodFailWithoutPublicationAndCancellationJoins()
    {
        var runner = Runner(); var input = new JsonObject();
        foreach (string source in new[] { "def build(inputs):\n    return bytearray(512*1024*1024)",
            "def build(inputs):\n    import os\n    while True: os.write(1,b'x'*1048576)" })
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => runner.RunAsync("data", source, input));
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var running=runner.RunAsync("data", "def build(inputs):\n    while True: pass", input, token:cancel.Token);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(()=>runner.RunAsync("data","def build(inputs): return 1",input));
        await Assert.ThrowsAsync<OperationCanceledException>(()=>running);
        string? root=Environment.GetEnvironmentVariable("KACHINCO_SCRIPT_TEST_RUNTIME");
        var bounded=new ScriptAuthoring(root!,fuelLimit:2_000_000_000);
        var exhausted=await Assert.ThrowsExactlyAsync<InvalidDataException>(()=>bounded.RunAsync("data",
            "def build(inputs):\n    import os\n    os.write(2,b'entered-loop')\n    while True: pass",input));
        StringAssert.Contains(exhausted.Message,"entered-loop");
    }
    [TestMethod]
    public async Task KinetaiAndEffectAndTransitionUseOneRunnerAndNativeHistory()
    {
        var runner = Runner(); var template = KineticComposition.New();
        var text = await runner.RunAsync("kinetai", "def build(inputs):\n    inputs['clips'][0]['x'] = 99\n    return inputs", template);
        Assert.AreEqual(99, text["result"]!["clips"]![0]!["x"]!.GetValue<int>());
        using var doc = new NativeKineticDocument();
        Assert.IsTrue(doc.Edit(text["result"]!.AsObject(), 0)["success"]!.GetValue<bool>());
        Assert.IsTrue(JsonNode.DeepEquals(text["result"], doc.Get()["document"]));
        var fixture = new Fixture(); using var fixtureSession = fixture.Session;
        const string source = """
            def build(inputs):
                def side(id, up):
                    return {'schemaVersion':1,'id':id,'name':'curve','description':'script',
                        'version':1,'apiVersion':'1','curves':[{'property':'Opacity','samples':[
                            {'time':i/100,'value':i/100 if up else 1-i/100} for i in range(101)]}],
                        'defaults':{'intensity':1,'durationScale':1},'recipeSource':None,'seed':1}
                a=side(inputs['a'],False)
                return {'outgoing':a,'incoming':side(inputs['b'],True)} if inputs['pair'] else a
            """;
        var args = new JsonObject { ["a"] = Guid.NewGuid().ToString(), ["b"] = Guid.NewGuid().ToString(), ["pair"] = false };
        var effect = await runner.RunAsync("effect", source, args);
        var snapshot = fixture.Session.GetProject();
        var plan = ScriptAuthoringAdapters.Plan(snapshot, fixture.SequenceId, fixture.ClipId, null, effect);
        Assert.IsTrue(plan.Success); Assert.IsTrue(fixture.Session.Execute(plan.Value!).Success);
        Assert.IsTrue(fixture.Session.Undo().Success);
        Guid incoming = Guid.NewGuid(), track = Guid.NewGuid();
        Assert.IsTrue(fixture.Edit(new AddTrack(fixture.SequenceId,track,"incoming",TrackKind.Video),
            new InsertClip(fixture.SequenceId,track,Fixture.Clip(incoming,fixture.MovId,0,0,8*Fixture.T))).Success);
        args["pair"] = true;
        var transition = await runner.RunAsync("transition", source, args);
        snapshot = fixture.Session.GetProject();
        plan = ScriptAuthoringAdapters.Plan(snapshot,fixture.SequenceId,fixture.ClipId,incoming,transition);
        Assert.IsTrue(plan.Success); Assert.IsTrue(fixture.Session.Execute(plan.Value!).Success);
        var saved = ProjectJson.Serialize(fixture.Project); Assert.IsTrue(saved.Success);
        var reopened = ProjectJson.Deserialize(saved.Value!); Assert.IsTrue(reopened.Success);
        Assert.IsTrue(fixture.Session.Undo().Success); Assert.IsTrue(fixture.Session.Redo().Success);
    }
    [TestMethod]
    public async Task PixelDataUsesTheSameRunnerAndMaterializesNativeImageClipsAtomically()
    {
        const string source = """
            import base64
            def build(inputs):
                raw=bytearray([255,0,0,255]*256)
                return {'format':'kachinco-script-frames','version':1,'width':16,'height':16,
                    'fpsNumerator':30,'fpsDenominator':1,'frames':[{'rgba':base64.b64encode(raw).decode()}]}
            """;
        var runner=Runner();var d=await runner.RunAsync("transition",source,new JsonObject());
        string root=Path.Combine(Path.GetTempPath(),"script-pixels-"+Guid.NewGuid());
        try
        {
            await ScriptFramePack.MaterializeAsync(d,root,new Kachinco.Cli.FfmpegImageEncoder());
            var loaded=ProjectJson.Deserialize(await File.ReadAllTextAsync(Path.Combine(root,"frames.fkproj")));
            Assert.IsTrue(loaded.Success);Assert.AreEqual(MediaKind.Image,loaded.Value!.Assets[0].Kind);
            Assert.IsTrue(File.Exists(Path.Combine(root,loaded.Value.Assets[0].SourcePath)));
            Assert.IsTrue(File.Exists(Path.Combine(root,"authoring.script.json")));
            await Assert.ThrowsExactlyAsync<IOException>(()=>ScriptFramePack.MaterializeAsync(d,root,new Kachinco.Cli.FfmpegImageEncoder()));
            var invalid=d.DeepClone().AsObject();invalid["result"]!["frames"]![0]!["rgba"]="invalid";
            Assert.ThrowsExactly<InvalidDataException>(()=>ScriptAuthoring.Open(invalid.ToJsonString()));
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }
    [TestMethod]
    public void LoadingDoesNotExecuteAndMalformedDomainResultsAreRejected()
    {
        var d = new JsonObject { ["format"]="kachinco-script",["version"]=1,["domain"]="data",
            ["source"]="raise Exception('must not execute')",["inputs"]=new JsonObject(),["seed"]=1,
            ["runtime"]="cpython-3.15.2-wasi/wasmtime-51.0.0",["result"]=new JsonObject { ["value"]=3 } };
        Assert.AreEqual(3,ScriptAuthoring.Open(d.ToJsonString())["result"]!["value"]!.GetValue<int>());
        Assert.ThrowsExactly<InvalidDataException>(()=>ScriptAuthoring.Parse("{\"a\":1,\"a\":2}"));
        d["domain"]="kinetai"; Assert.ThrowsExactly<InvalidDataException>(()=>ScriptAuthoring.Open(d.ToJsonString()));
        d["domain"]="transition"; Assert.ThrowsExactly<InvalidDataException>(()=>ScriptAuthoring.Open(d.ToJsonString()));
    }
    [TestMethod]
    public async Task ReplacedRuntimeInventoryFailsBeforeLaunchingPython()
    {
        string root=Path.Combine(Path.GetTempPath(),"script-runtime-invalid-"+Guid.NewGuid());Directory.CreateDirectory(root);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root,"runtime-manifest.json"), """
                {"version":1,"python":"3.15.2-wasi-sdk33","wasmtime":"51.0.0","files":{}}
                """);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(()=>new ScriptAuthoring(root)
                .RunAsync("data","raise Exception('must not run')",new JsonObject()));
        }
        finally { Directory.Delete(root,true); }
    }
    [TestMethod]
    public async Task MissingRuntimeNeverRunsSourceInHostPython()
    {
        await Assert.ThrowsExactlyAsync<InvalidDataException>(()=>new ScriptAuthoring(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString()))
            .RunAsync("data","raise Exception('not in host')",new JsonObject()));
    }
    [TestMethod]
    public void NativeOutlineSnapshotsAreEditableDataAndDoNotMutateTheDocument()
    {
        var d=KineticComposition.New(); d["clips"]![0]!["text"]="a";
        d["clips"]![0]!["fontFamily"]=OperatingSystem.IsWindows()?"Segoe UI":"Noto Sans CJK JP";
        string before=d.ToJsonString(); using var renderer=new NativeKineticRenderer(forceWarp:OperatingSystem.IsWindows());
        var a=renderer.Outlines(before); Assert.AreEqual("kachinco-outline",a["format"]!.GetValue<string>());
        Assert.IsTrue(a["units"]!.AsArray().Count>0);
        Assert.IsTrue(a["units"]![0]!["paths"]!.AsArray().Count>0);
        Assert.AreEqual(before,d.ToJsonString()); Assert.IsTrue(JsonNode.DeepEquals(a,renderer.Outlines(before)));
    }
}
