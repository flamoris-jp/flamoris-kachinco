using System.Text.Json;
using Flamoris.Mcp.Core;
using Kachinco.Core;
using Kachinco.Infrastructure;
using Kachinco.Native;
using Microsoft.VisualStudio.TestTools.UnitTesting;
namespace Kachinco.Tests;
[TestClass]
public sealed class KineticRegistrationTests
{
    private static string Composition() {
        var d=KineticComposition.New(640,360);d["clips"]![0]!["source"]="raise RuntimeError('must not execute on open')";return d.ToJsonString();
    }
    [TestMethod]
    public async Task RegisterInsertPersistAndUndoUseOneGuardedNativeTransaction() {
        using var h=new McpCoreHarness();using var grant=await h.Boundary.EnableAsync(McpPermission.Edit);
        var before=h.Fixture.Session.GetProject();string original=ProjectJson.Serialize(before.Project!).Value!;
        Guid asset=Guid.NewGuid(),sequence=Guid.NewGuid(),track=Guid.NewGuid(),clip=Guid.NewGuid();string composition=Composition();
        using var d=JsonDocument.Parse(composition);string duration=d.RootElement.GetProperty("durationTicks").GetString()!;
        object[] commands=[new {type="RegisterKineticText",mediaAssetId=asset,name="Embedded",textComposition=composition},
            new {type="CreateSequence",sequenceId=sequence,name="Acceptance",settings=new {width=1920,height=1080,frameRate=new {numerator=30,denominator=1}},durationTicks=duration},
            new {type="AddTrack",sequenceId=sequence,trackId=track,name="Text",kind="Video"},
            new {type="InsertClip",sequenceId=sequence,trackId=track,clip=new {id=clip,mediaAssetId=asset,startTicks="0",sourceInTicks="0",durationTicks=duration,enabled=true,
                appearance=new {transform=new {x=0,y=0,scaleX=1,scaleY=1,rotationDegrees=0},opacity=1,blend="Normal"},audio=new {gain=1,muted=true}}}];
        var guard=h.Guard();var dry=await h.Call(grant,"edit_batch",new {commands,dryRun=true},guard);
        Assert.IsTrue(dry.Value!.Value.GetProperty("success").GetBoolean());Assert.AreEqual(before,h.Fixture.Session.GetProject());
        var result=await h.Call(grant,"edit_batch",new {commands},guard);Assert.IsFalse(result.IsError);Assert.IsTrue(result.Value!.Value.GetProperty("success").GetBoolean());
        var a=h.Fixture.Project.Assets.Single(a=>a.Id==asset);Assert.AreEqual(MediaKind.KineticText,a.Kind);
        Assert.AreEqual("embedded-"+asset+".ktproj",a.SourcePath);Assert.AreEqual(long.Parse(duration),a.DurationTicks);Assert.AreEqual(composition,a.TextComposition);
        Assert.IsTrue(MediaReferenceResolver.Inspect(h.Fixture.Project,null).Single(a=>a.MediaAssetId==asset).IsAvailable);
        string saved=ProjectJson.Serialize(h.Fixture.Project).Value!;var reopened=ProjectJson.Deserialize(saved);Assert.IsTrue(reopened.Success);
        Assert.AreEqual(composition,reopened.Value!.Assets.Single(a=>a.Id==asset).TextComposition);
        Assert.AreEqual(McpErrors.StaleRevision,(await h.Call(grant,"edit_batch",new {commands},guard)).Error);
        Assert.IsFalse((await h.Call(grant,"undo",guard:h.Guard())).IsError);Assert.AreEqual(original,ProjectJson.Serialize(h.Fixture.Project).Value);
        Assert.IsFalse((await h.Call(grant,"redo",guard:h.Guard())).IsError);Assert.AreEqual(saved,ProjectJson.Serialize(h.Fixture.Project).Value);
    }
    [TestMethod]
    public async Task InvalidCompositionDuplicateIdentityAndPathFieldsCannotChangeTheProject() {
        using var h=new McpCoreHarness();using var grant=await h.Boundary.EnableAsync(McpPermission.Edit);var before=h.Fixture.Session.GetProject();
        foreach(var command in new object[]{new {type="RegisterKineticText",mediaAssetId=Guid.NewGuid(),name="bad",textComposition="{}"},
            new {type="RegisterKineticText",mediaAssetId=h.Fixture.MovId,name="duplicate",textComposition=Composition()}}) {
            var r=await h.Call(grant,"edit_batch",new {commands=new[]{command}},h.Guard());Assert.IsFalse(r.Value!.Value.GetProperty("success").GetBoolean());Assert.AreEqual(before,h.Fixture.Session.GetProject());
        }
        var path=await h.Call(grant,"edit_batch",new {commands=new[]{new {type="RegisterKineticText",mediaAssetId=Guid.NewGuid(),name="path",textComposition=Composition(),sourcePath="/etc/passwd"}}},h.Guard());
        Assert.AreEqual(McpErrors.InvalidRequest,path.Error);Assert.AreEqual(before,h.Fixture.Session.GetProject());
        Assert.AreEqual(McpErrors.Forbidden,(await h.Call(grant,"edit_batch",new {commands=new[]{new {type="RegisterMedia"}}},h.Guard())).Error);
    }
    [TestMethod]
    public async Task ReadOnlyCannotRegister() {
        using var h=new McpCoreHarness();using var grant=await h.Boundary.EnableAsync(McpPermission.ReadOnly);var before=h.Fixture.Session.GetProject();
        var r=await h.Call(grant,"edit_batch",new {commands=new[]{new {type="RegisterKineticText",mediaAssetId=Guid.NewGuid(),name="read only",textComposition=Composition()}}},h.Guard());
        Assert.AreEqual(McpErrors.Forbidden,r.Error);Assert.AreEqual(before,h.Fixture.Session.GetProject());
    }
    [TestMethod]
    public void NativeRegistrationIndependentlyRejectsCallerPaths() {
        string response=NativeEditorSession.CodecRequest(JsonSerializer.Serialize(new {action="project",project=new {id=Guid.NewGuid(),name="native",assets=Array.Empty<object>(),sequences=Array.Empty<object>()},
            commands=new[]{new {type="RegisterKineticText",value=new {mediaAssetId=Guid.NewGuid(),name="bad",textComposition=Composition(),sourcePath="/etc/passwd"}}}}));
        StringAssert.Contains(response,"INVALID_TEXT_REGISTRATION");
    }
}
