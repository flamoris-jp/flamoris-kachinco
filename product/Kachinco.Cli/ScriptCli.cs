using System.Text;
using System.Text.Json.Nodes;
using Kachinco.Core;
using Kachinco.Infrastructure;
using Kachinco.Native;
namespace Kachinco.Cli;
internal static class ScriptCli
{
    public static async Task<int> RunAsync(string[] args, CancellationToken token)
    {
        if (args.Length < 1) throw new ArgumentException("script run|result|apply|outlines required.");
        string mode = args[0];
        if (mode == "run")
        {
            var o = Program.Options.Parse(args[1..], ["kind", "source", "inputs", "runtime", "seed", "output"]);
            string output = o.Require("output"); CliOperations.NewOutput(output);
            string source = await Program.ReadBoundedAsync(o.Require("source"), 65536, token);
            var inputs = ScriptAuthoring.Parse(await Program.ReadBoundedAsync(o.Require("inputs"), ScriptAuthoring.MaximumBytes, token));
            var document = await new ScriptAuthoring(o.Get("runtime") ?? ScriptAuthoring.DefaultRuntimeDirectory)
                .RunAsync(o.Require("kind"), source, inputs, uint.Parse(o.Get("seed") ?? "1", System.Globalization.CultureInfo.InvariantCulture), token);
            await CliOperations.PublishAsync(output, Encoding.UTF8.GetBytes(document.ToJsonString()), token);
            Console.WriteLine(new JsonObject { ["output"] = output, ["domain"] = o.Require("kind"), ["runtime"] = document["runtime"]!.DeepClone() }); return 0;
        }
        if (args.Length < 2) throw new ArgumentException("script input path required.");
        if (mode == "outlines")
        {
            var o = Program.Options.Parse(args[2..], ["output", "clip"]);
            string output = o.Require("output"); CliOperations.NewOutput(output);
            var composition = KineticComposition.Read(args[1]); using var renderer = new NativeKineticRenderer();
            var snapshot = renderer.Outlines(composition.ToJsonString(), uint.Parse(o.Get("clip") ?? "0", System.Globalization.CultureInfo.InvariantCulture));
            await CliOperations.PublishAsync(output, Encoding.UTF8.GetBytes(snapshot.ToJsonString()), token); Console.WriteLine(new JsonObject { ["output"] = output }); return 0;
        }
        if (mode == "result")
        {
            var o = Program.Options.Parse(args[2..], ["output"]); string output = o.Require("output"); CliOperations.NewOutput(output);
            var d = ScriptAuthoring.Open(await Program.ReadBoundedAsync(args[1], ScriptAuthoring.MaximumBytes, token));
            await CliOperations.PublishAsync(output, Encoding.UTF8.GetBytes(d["result"]!.ToJsonString()), token); Console.WriteLine(new JsonObject { ["output"] = output }); return 0;
        }
        if (mode == "apply")
        {
            var o = Program.Options.Parse(args[2..], ["document", "sequence", "clip", "incoming", "asset", "output"]);
            string output = o.Require("output"); CliOperations.NewOutput(output);
            var d = ScriptAuthoring.Open(await Program.ReadBoundedAsync(o.Require("document"), ScriptAuthoring.MaximumBytes, token));
            using var host = new HeadlessSession(args[1], output, writable: true); await host.LoadAsync(token);
            var snapshot = host.Session.GetProject(); EditBatch batch;
            if (d["domain"]!.GetValue<string>() == "kinetai")
                batch = new([new SetTextComposition(Guid.Parse(o.Require("asset")), d["result"]!.ToJsonString())], snapshot.Revision);
            else
            {
                var seq = o.Get("sequence") is { } id ? Guid.Parse(id) : snapshot.Project!.Sequences.Single().Id;
                var plan = ScriptAuthoringAdapters.Plan(snapshot, seq, Guid.Parse(o.Require("clip")), o.Get("incoming") is { } second ? Guid.Parse(second) : null, d);
                if (!plan.Success) throw new InvalidDataException(string.Join("; ", plan.Diagnostics.Select(x => x.Message)));
                batch = plan.Value!;
            }
            var result = host.Session.Execute(batch, token);
            if (!result.Success) throw new InvalidDataException(string.Join("; ", result.Diagnostics.Select(x => x.Message)));
            host.Save(); Console.WriteLine(new JsonObject { ["output"] = output }); return 0;
        }
        throw new ArgumentException("Unknown script command.");
    }
}
