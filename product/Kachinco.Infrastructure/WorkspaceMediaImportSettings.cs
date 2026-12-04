using System.Text.Json;
using Flamoris.Mcp.Core;

namespace Kachinco.Infrastructure;

// Explicit local operator opt-in. A remote tool cannot choose these paths/policy.
public static class WorkspaceMediaImportSettings
{
    public static WorkspaceMediaImportStore ForDesktop(string settingsPath, string? projectPath, IMediaProbe probe)
    {
        if (projectPath is null || !File.Exists(settingsPath)) throw new McpFault("import_not_configured");
        using var file = File.OpenRead(settingsPath);
        if (file.Length > 16384) throw new McpFault("import_not_configured");
        using var json = JsonDocument.Parse(file);
        var root = json.RootElement;
        string[] fields = ["projectDirectory", "journalRoot", "sourcePolicy"];
        string[] allowed = [.. fields, "importRelativePrefix"];
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().GroupBy(p => p.Name).Any(g => g.Count() != 1) ||
            root.EnumerateObject().Any(p => !allowed.Contains(p.Name) || p.Value.ValueKind != JsonValueKind.String) || fields.Any(f => !root.TryGetProperty(f, out _)) ||
            root.GetProperty("sourcePolicy").GetString() != "writeOnce") throw new McpFault("import_not_configured");
        string project = root.GetProperty("projectDirectory").GetString()!, control = root.GetProperty("journalRoot").GetString()!;
        if (!Path.IsPathFullyQualified(project) || !Path.IsPathFullyQualified(control) || Path.GetFullPath(project) != Path.GetDirectoryName(Path.GetFullPath(projectPath)))
            throw new McpFault("import_not_configured");
        string media = Path.Combine(project, "media");
        void Verify()
        {
            if (!Directory.Exists(media) || !Directory.Exists(control)) throw new McpFault("workspace_unavailable");
            for (string? p = media; p is not null; p = Path.GetDirectoryName(p))
                if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0) throw new McpFault("workspace_changed");
        }
        return new(media, project, control, probe, Verify,
            relativePrefix: root.TryGetProperty("importRelativePrefix", out var prefix) ? prefix.GetString() : null);
    }
}
