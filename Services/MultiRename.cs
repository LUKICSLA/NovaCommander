using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace NovaCommander.Services;

public enum RenameCase { Unchanged, Lower, Upper, FirstUpper, Title }

public sealed class RenameOptions
{
    public string NameMask { get; set; } = "[N]";
    public string ExtMask { get; set; } = "[E]";
    public string Search { get; set; } = "";
    public string Replace { get; set; } = "";
    public bool UseRegex { get; set; }
    public bool CaseSensitive { get; set; }
    public RenameCase Case { get; set; }
    public int CounterStart { get; set; } = 1;
    public int CounterStep { get; set; } = 1;
    public int CounterDigits { get; set; } = 1;
}

public readonly record struct RenameSource(string Name, string BaseName, string Extension, bool IsDirectory, DateTime Modified, string ParentName);

/// <summary>
/// Multi-rename mask placeholders:
/// [N] name, [N2-5] chars 2-5, [N3,4] 4 chars from 3rd, [N-3] last 3, [E] extension,
/// [C] counter ([C:3] = 3 digits), [P] parent folder, [Y][M][D][h][m][s] date/time, [YMD] combined
/// </summary>
public static class MultiRename
{
    private static readonly Regex Token = new(@"\[([^\[\]]+)\]", RegexOptions.Compiled);
    private static readonly Regex Range = new(@"^([NEP])(-?\d+)?(?:([-,])(\d+)?)?$", RegexOptions.Compiled);

    public static string Apply(RenameOptions o, RenameSource src, int index)
    {
        string name = Expand(o.NameMask, o, src, index);
        string ext = src.IsDirectory ? "" : Expand(o.ExtMask, o, src, index);
        string result = ext.Length > 0 ? name + "." + ext : name;

        if (!string.IsNullOrEmpty(o.Search))
        {
            if (o.UseRegex)
            {
                var rx = new Regex(o.Search, o.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
                result = rx.Replace(result, o.Replace);
            }
            else result = ReplacePlain(result, o.Search, o.Replace, o.CaseSensitive);
        }
        return ApplyCase(result, o.Case, src.IsDirectory);
    }

    private static string ReplacePlain(string s, string find, string repl, bool cs)
    {
        var cmp = cs ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var sb = new StringBuilder();
        int i = 0, j;
        while ((j = s.IndexOf(find, i, cmp)) >= 0)
        {
            sb.Append(s, i, j - i).Append(repl);
            i = j + find.Length;
        }
        return sb.Append(s, i, s.Length - i).ToString();
    }

    private static string ApplyCase(string s, RenameCase c, bool isDir)
    {
        switch (c)
        {
            case RenameCase.Lower: return s.ToLowerInvariant();
            case RenameCase.Upper: return s.ToUpperInvariant();
            case RenameCase.FirstUpper:
                return s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..].ToLowerInvariant();
            case RenameCase.Title:
                int dot = isDir ? -1 : s.LastIndexOf('.');
                string body = dot > 0 ? s[..dot] : s, tail = dot > 0 ? s[dot..].ToLowerInvariant() : "";
                return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(body.ToLowerInvariant()) + tail;
            default: return s;
        }
    }

    private static string Expand(string mask, RenameOptions o, RenameSource src, int index) =>
        Token.Replace(mask, m => ExpandToken(m.Groups[1].Value, o, src, index) ?? m.Value);

    private static string? ExpandToken(string t, RenameOptions o, RenameSource src, int index)
    {
        if (t[0] == 'C' && (t.Length == 1 || t[1] == ':'))
        {
            int digits = o.CounterDigits;
            if (t.Length > 2 && int.TryParse(t[2..], out var d)) digits = d;
            long value = o.CounterStart + (long)index * o.CounterStep;
            return value.ToString(new string('0', Math.Clamp(digits, 1, 12)), CultureInfo.InvariantCulture);
        }

        var m = Range.Match(t);
        if (m.Success)
        {
            string source = m.Groups[1].Value switch { "N" => src.BaseName, "E" => src.Extension, _ => src.ParentName };
            if (!m.Groups[2].Success) return source;
            int start = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            string sep = m.Groups[3].Value;
            if (start < 0) // [N-3] = last 3 characters
            {
                int count = Math.Min(-start, source.Length);
                return source[^count..];
            }
            int from = Math.Max(1, start) - 1;
            if (from >= source.Length) return "";
            if (sep.Length == 0) return source[from].ToString();             // [N3] = 3rd character
            if (!m.Groups[4].Success) return source[from..];                   // [N3-] = from the 3rd character
            int arg = int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
            int len = sep == "-" ? arg - from : arg;                          // [N2-5] / [N2,4]
            len = Math.Clamp(len, 0, source.Length - from);
            return source.Substring(from, len);
        }

        if (t.All(ch => "YMDhms".Contains(ch)))
        {
            var sb = new StringBuilder();
            var d = src.Modified;
            foreach (char ch in t)
                sb.Append(ch switch
                {
                    'Y' => d.Year.ToString("D4"),
                    'M' => d.Month.ToString("D2"),
                    'D' => d.Day.ToString("D2"),
                    'h' => d.Hour.ToString("D2"),
                    'm' => d.Minute.ToString("D2"),
                    _ => d.Second.ToString("D2")
                });
            return sb.ToString();
        }
        return null; // unknown tokens stay literal
    }

    public static string? Validate(string newName)
    {
        if (string.IsNullOrWhiteSpace(newName)) return "empty name";
        if (newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "invalid character";
        if (newName.EndsWith('.') || newName.EndsWith(' ')) return "name cannot end with a dot or space";
        return null;
    }
}
