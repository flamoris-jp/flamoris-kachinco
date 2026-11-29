using System.Collections.Immutable;
using System.Text;
using System.Text.Json.Nodes;
using Kachinco.Core;
using Kachinco.Native;
namespace Kachinco.Infrastructure;

/// <summary>Generic pixel data produced by the common authoring runner. Native
/// decode validation and normal Image clips feed the existing compositor/export.</summary>
public static class ScriptFramePack
{
    public static bool IsPack(JsonNode value) => value is JsonObject o && o["format"]?.GetValue<string>() == "kachinco-script-frames";
    public static (int Width, int Height, FrameRate Rate, int Count) Validate(JsonNode value)
    {
        var d=value.AsObject(); string[] keys=["format","version","width","height","fpsNumerator","fpsDenominator","frames"];
        if(d.Count!=keys.Length||keys.Any(k=>!d.ContainsKey(k))||d["format"]!.GetValue<string>()!="kachinco-script-frames"||d["version"]!.GetValue<int>()!=1)
            throw new InvalidDataException("SCRIPT_FRAME_FIELDS");
        int w=d["width"]!.GetValue<int>(),h=d["height"]!.GetValue<int>();
        var rate=new FrameRate(d["fpsNumerator"]!.GetValue<int>(),d["fpsDenominator"]!.GetValue<int>());
        if(w<16||h<16||w>4096||h>4096||w%2!=0||h%2!=0||(long)w*h>8294400||!rate.IsValid)
            throw new InvalidDataException("SCRIPT_FRAME_DIMENSIONS");
        var frames=d["frames"]!.AsArray();if(frames.Count<1||frames.Count>4998)throw new InvalidDataException("SCRIPT_FRAME_COUNT");
        foreach(var frame in frames) {
            var item=frame!.AsObject();if(item.Count!=1||!item.ContainsKey("rgba"))throw new InvalidDataException("SCRIPT_FRAME_FIELDS");
            _=Pixels(frame,w,h);
        }
        return(w,h,rate,frames.Count);
    }
    private static byte[] Pixels(JsonNode frame,int width,int height)
    {
        string encoded=frame["rgba"]!.GetValue<string>();
        int count=checked(width*height*4);
        if(encoded.Length!=((count+2)/3)*4)throw new InvalidDataException("SCRIPT_RGBA_SIZE");
        byte[] raw;
        try{raw=Convert.FromBase64String(encoded);}catch(FormatException e){throw new InvalidDataException("SCRIPT_RGBA_ENCODING",e);}
        return NativeDecodedMedia.Rgba(raw,width,height);
    }
    public static async Task MaterializeAsync(JsonObject script,string outputDirectory,IPreviewImageEncoder encoder,CancellationToken token=default)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromMinutes(30));token=deadline.Token;
        var doc=ScriptAuthoring.Open(script.ToJsonString());var pack=doc["result"]!;
        if(!IsPack(pack))throw new InvalidDataException("SCRIPT_FRAME_PACK_REQUIRED");
        var (w,h,rate,count)=Validate(pack);
        string destination=Path.GetFullPath(outputDirectory),parent=Path.GetDirectoryName(destination)!;
        if(!Directory.Exists(parent)||File.Exists(destination)||Directory.Exists(destination)||new DirectoryInfo(destination).LinkTarget is not null)
            throw new IOException("SCRIPT_OUTPUT_EXISTS_OR_PARENT_MISSING");
        string staging=Path.Combine(parent,".script-frames-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Path.Combine(staging,"frames"));
        try {
            using var session=new EditorSession();Guid project=Guid.NewGuid(),sequence=Guid.NewGuid(),track=Guid.NewGuid();
            var settings=(w>=h?SequenceSettings.Landscape:SequenceSettings.Portrait) with { FrameRate=rate };
            long duration=TimelineTime.FrameToTicks(count,rate);
            var commands=ImmutableArray.CreateBuilder<EditCommand>();
            commands.Add(new CreateProject(project,"Script generated frames"));commands.Add(new CreateSequence(sequence,"Script",settings,duration));
            commands.Add(new AddTrack(sequence,track,"Script output",TrackKind.Video));
            for(int i=0;i<count;++i) {
                token.ThrowIfCancellationRequested();long tick=TimelineTime.FrameToTicks(i,rate),end=TimelineTime.FrameToTicks(i+1,rate);
                var rgba=Pixels(pack["frames"]![i]!,w,h);
                var frame=new RenderedVideoFrame(i,tick,w,h,ImmutableArray.CreateRange(rgba));
                byte[] png=await encoder.EncodeAsync(frame,w,h,"png",90,token);
                string relative="frames/frame-"+i.ToString("D6",System.Globalization.CultureInfo.InvariantCulture)+".png";
                await File.WriteAllBytesAsync(Path.Combine(staging,relative),png,token);
                Guid asset=Guid.NewGuid();commands.Add(new RegisterMedia(new MediaAsset(asset,"Script frame "+i,relative,MediaKind.Image,end-tick)));
                commands.Add(new InsertClip(sequence,track,new(Guid.NewGuid(),asset,tick,0,end-tick,true,ClipAppearance.Default,AudioProperties.Default)));
            }
            token.ThrowIfCancellationRequested();var applied=session.Execute(new(commands.ToImmutable()),token);
            if(!applied.Success)throw new InvalidDataException(string.Join("; ",applied.Diagnostics.Select(x=>x.Message)));
            var encoded=ProjectJson.Serialize(session.GetProject().Project!);
            if(!encoded.Success)throw new InvalidDataException("SCRIPT_PROJECT_SERIALIZATION");
            await File.WriteAllTextAsync(Path.Combine(staging,"frames.fkproj"),encoded.Value!,new UTF8Encoding(false),token);
            await File.WriteAllTextAsync(Path.Combine(staging,"authoring.script.json"),doc.ToJsonString(),new UTF8Encoding(false),token);
            token.ThrowIfCancellationRequested();Directory.Move(staging,destination);
        } finally {if(Directory.Exists(staging))Directory.Delete(staging,true);}
    }
}
