using System.Diagnostics;
using System.Text;

namespace NovaCommander.Services;

/// <summary>User-defined command: a program with arguments, optional shortcut</summary>
public sealed class CustomTool
{
    public string Name { get; set; } = "";
    public string Program { get; set; } = "";
    public string Arguments { get; set; } = "";
    public string Gesture { get; set; } = "";
    /// <summary>Show a console window (for scripts)</summary>
    public bool ShowWindow { get; set; } = true;
}

/// <summary>What a custom tool runs on</summary>
public sealed record ToolContext(string Folder, string OtherFolder, string? Current, IReadOnlyList<string> Selected);

public static class CustomTools
{
    public const string Help = "%P current folder  •  %T other panel folder  •  %F file under the cursor  •  %N its name  •  %E name without extension  •  %S all selected files (quoted)  •  %% a percent sign";

    /// <summary>Replaces the placeholders in an argument string</summary>
    public static string Expand(string template, ToolContext ctx)
    {
        var sb = new StringBuilder(template.Length + 64);
        for (int i = 0; i < template.Length; i++)
        {
            char c = template[i];
            if (c != '%' || i + 1 >= template.Length) { sb.Append(c); continue; }
            char k = char.ToUpperInvariant(template[++i]);
            switch (k)
            {
                case 'P': sb.Append(ctx.Folder); break;
                case 'T': sb.Append(ctx.OtherFolder); break;
                case 'F': sb.Append(ctx.Current ?? ""); break;
                case 'N': sb.Append(ctx.Current is null ? "" : Path.GetFileName(ctx.Current)); break;
                case 'E': sb.Append(ctx.Current is null ? "" : Path.GetFileNameWithoutExtension(ctx.Current)); break;
                case 'S': sb.Append(string.Join(' ', ctx.Selected.Select(s => "\"" + s + "\""))); break;
                case '%': sb.Append('%'); break;
                default: sb.Append('%').Append(template[i]); break;
            }
        }
        return sb.ToString();
    }

    public static void Run(CustomTool tool, ToolContext ctx)
    {
        var psi = new ProcessStartInfo
        {
            FileName = Expand(tool.Program, ctx),
            Arguments = Expand(tool.Arguments, ctx),
            WorkingDirectory = Directory.Exists(ctx.Folder) ? ctx.Folder : "",
            UseShellExecute = true,
            WindowStyle = tool.ShowWindow ? ProcessWindowStyle.Normal : ProcessWindowStyle.Hidden
        };
        Process.Start(psi);
    }
}
