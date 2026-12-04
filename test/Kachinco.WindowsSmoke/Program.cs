using System.IO;
using System.Collections.Immutable;
using System.Windows;
using System.Windows.Threading;
using Kachinco.App;
using Kachinco.Core;
using Kachinco.Infrastructure;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var app = new Application(); int exit = 1;
        app.Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                if (args is ["--caption-timing"]) { await CaptionTimingChecks.Run();
            await CaptionTimingChecks.Run(Kachinco.Core.TrackKind.EditNote); exit = 0; return; }
                if(args is ["--caption-styles",var screenshot]) { await CaptionStyleChecks.Run(screenshot);exit=0;return; }
                if (args is ["--export-bench", var project, var output, var device])
                {
                    await ExportBench.Run(project, output, int.Parse(device, System.Globalization.CultureInfo.InvariantCulture));
                    exit = 0; return;
                }
                if (args is ["--packaged", var bundle])
                {
                    await PackagedMcpChecks.Run(Path.GetFullPath(bundle));
                    await PackagedMcpChecks.RunMediaImport(Path.GetFullPath(bundle));
                    exit = 0; return;
                }
                if (WindowsPreviewAudioOutput.ConvertPositionToFrames(1, 125) != 6000 ||
                    WindowsPreviewAudioOutput.ConvertPositionToFrames(2, 6000) != 6000 ||
                    WindowsPreviewAudioOutput.ConvertPositionToFrames(4, 24000) != 6000)
                    throw new Exception("Windows audio position format conversion failed.");
                var main = new MainWindow(); main.Show();
                await TimelineLayoutChecks.Run(main);
                await NextMvChecks.Run();
                await TimelineRippleChecks.Run();
                await TimelineGestureChecks.Run();
                await CaptionTimingChecks.Run();
            await CaptionTimingChecks.Run(Kachinco.Core.TrackKind.EditNote);
                await CreationWorkflowChecks.Run();
                await InspectorChecks.Run(main);
                await CaptionTextChecks.Run(main);
            EditNoteChecks.Run(main);
                await CaptionStyleChecks.Run();
                await VolumeChecks.Run(main);
                await EffectChecks.Run(main);
                await GpuPreviewChecks.Run(main);
                await PreviewFrameChecks.Run(main);
                await GpuExportChecks.Run(main);
                var compiler = new RecipeCompiler();
                var compiled = await compiler.CompileAsync("text(text='�O�G�[', x=10, y=20)\nparticles(count=3,x=30,y=100,size=3)");
                if (!compiled.Success) throw new Exception(string.Join(";",compiled.Diagnostics.Select(d=>d.Message)));
                var clapper = new Clapper(Guid.NewGuid(),"A-1",0,TimelineTime.TicksPerSecond,new(ClapperGeometryKind.Rectangle,0,0,500,500),null,null,"");
                var recipe = new Recipe(Guid.NewGuid(),clapper.Id,"text(text='�O�G�[')",1,42,"1","1");
                var renderer = new WindowsRecipeRasterizer(app.Dispatcher);
                var a = await renderer.RenderAsync(compiled.Value!,recipe,clapper,SequenceSettings.Landscape,TimelineTime.TicksPerSecond/2,default);
                var b = await renderer.RenderAsync(compiled.Value!,recipe,clapper,SequenceSettings.Landscape,TimelineTime.TicksPerSecond/2,default);
                if (!a.SequenceEqual(b) || !a.Where((_,i)=>i%4==3).Any(x=>x>0)) throw new Exception("Recipe RGBA determinism/visible output failed.");
                var caption = await new WindowsCaptionRasterizer(app.Dispatcher).RasterizeAsync([new(Guid.NewGuid(),Guid.NewGuid(),"���ݔ���")],1920,1080,default);
                if (!caption.Where((_,i)=>i%4==3).Any(x=>x>0)) throw new Exception("Caption rasterization is empty.");
                await InteractivePreviewChecks.Run(main);
                main.Close(); exit=0; Console.WriteLine("Windows Recipe worker limits, repeatable RGBA, captions and shell: PASS");
            }
            catch(Exception e) { Console.Error.WriteLine(e); }
            finally { app.Shutdown(); }
        });
        app.Run(); return exit;
    }
}


