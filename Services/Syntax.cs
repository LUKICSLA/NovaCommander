using System.Reflection;
using System.Windows.Media;
using System.Xml;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;

namespace NovaCommander.Services;

/// <summary>Syntax highlighting for the viewer and the editor: AvalonEdit's definitions plus SQF,
/// loaded twice - original colors for the light theme, brightened colors for the dark one</summary>
public static class Syntax
{
    /// <summary>Extension -> definition name, on top of the extensions the definitions declare</summary>
    private static readonly Dictionary<string, string> ExtraExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        // Real Virtuality configs are C-like
        [".cpp"] = "C++", [".hpp"] = "C++", [".h"] = "C++", [".c"] = "C++", [".cc"] = "C++", [".inc"] = "C++",
        [".ext"] = "C++", [".sqm"] = "C++", [".rvmat"] = "C++", [".bisurf"] = "C++", [".fsm"] = "C++", [".bin"] = "C++",
        [".sqf"] = "SQF", [".sqs"] = "SQF",
        [".json"] = "Json", [".jsonc"] = "Json",
        [".xaml"] = "XML", [".csproj"] = "XML", [".props"] = "XML", [".targets"] = "XML", [".config"] = "XML",
        [".manifest"] = "XML", [".svg"] = "XML", [".resx"] = "XML", [".nuspec"] = "XML", [".xshd"] = "XML",
        [".ts"] = "JavaScript", [".mjs"] = "JavaScript", [".cjs"] = "JavaScript",
        [".ps1"] = "PowerShell", [".psm1"] = "PowerShell", [".psd1"] = "PowerShell",
        [".md"] = "MarkDown", [".markdown"] = "MarkDown",
        [".sql"] = "TSQL", [".htm"] = "HTML", [".html"] = "HTML",
    };

    private static readonly object Gate = new();
    /// <summary>Definition name -> how to load a fresh (mutable) XSHD model</summary>
    private static Dictionary<string, Func<XshdSyntaxDefinition>>? _sources;
    private static readonly Dictionary<string, string> DeclaredExtensions = new(StringComparer.OrdinalIgnoreCase);
    private static ThemeSet? _light, _dark;

    /// <summary>Definition for a file (by extension), in the colors of the current theme; null = plain text</summary>
    public static IHighlightingDefinition? For(string path)
    {
        var ext = Path.GetExtension(path);
        if (string.IsNullOrEmpty(ext)) return null;
        try
        {
            lock (Gate)
            {
                EnsureSources();
                string? name = ExtraExtensions.TryGetValue(ext, out var n) ? n : DeclaredExtensions.GetValueOrDefault(ext);
                if (name is null) return null;
                var set = ThemeManager.IsDark ? _dark ??= new ThemeSet(true) : _light ??= new ThemeSet(false);
                return set.GetDefinition(name);
            }
        }
        catch { return null; } // highlighting is a nicety: never break the viewer
    }

    private static void EnsureSources()
    {
        if (_sources is not null) return;
        var sources = new Dictionary<string, Func<XshdSyntaxDefinition>>(StringComparer.OrdinalIgnoreCase);
        var asm = typeof(HighlightingManager).Assembly;
        foreach (var res in asm.GetManifestResourceNames().Where(r => r.EndsWith(".xshd", StringComparison.OrdinalIgnoreCase)))
        {
            XshdSyntaxDefinition probe;
            try { probe = LoadResource(asm, res); } catch { continue; }
            if (string.IsNullOrEmpty(probe.Name)) continue;
            string resource = res;
            sources[probe.Name] = () => LoadResource(asm, resource);
            foreach (var e in probe.Extensions) DeclaredExtensions.TryAdd(e, probe.Name);
        }
        sources["SQF"] = () => LoadText(SqfDefinition());
        _sources = sources;
    }

    private static XshdSyntaxDefinition LoadResource(Assembly asm, string name)
    {
        using var s = asm.GetManifestResourceStream(name) ?? throw new FileNotFoundException(name);
        using var r = XmlReader.Create(s);
        return HighlightingLoader.LoadXshd(r);
    }

    private static XshdSyntaxDefinition LoadText(string xml)
    {
        using var r = XmlReader.Create(new StringReader(xml));
        return HighlightingLoader.LoadXshd(r);
    }

    /// <summary>All definitions in one theme; also resolves references between them (HTML -> JavaScript...)</summary>
    private sealed class ThemeSet : IHighlightingDefinitionReferenceResolver
    {
        private readonly bool _dark;
        private readonly Dictionary<string, IHighlightingDefinition?> _defs = new(StringComparer.OrdinalIgnoreCase);
        public ThemeSet(bool dark) => _dark = dark;

        public IHighlightingDefinition? GetDefinition(string name)
        {
            if (_defs.TryGetValue(name, out var d)) return d;
            _defs[name] = null; // guards against reference cycles while loading
            if (_sources is null || !_sources.TryGetValue(name, out var load)) return null;
            var xshd = load();
            if (_dark) new DarkColors().Apply(xshd);
            return _defs[name] = HighlightingLoader.Load(xshd, this);
        }
    }

    /// <summary>Brightens foreground colors (and drops light backgrounds) so they read on the dark theme</summary>
    private sealed class DarkColors : IXshdVisitor
    {
        private readonly HashSet<object> _seen = new(ReferenceEqualityComparer.Instance);

        public void Apply(XshdSyntaxDefinition def) => def.AcceptElements(this);

        private void Color(XshdColor? c)
        {
            if (c is null || !_seen.Add(c)) return;
            if (c.Foreground?.GetColor(null) is { } fg) c.Foreground = new SimpleHighlightingBrush(Brighten(fg));
            if (c.Background?.GetColor(null) is { } bg && Luminance(bg) > 0.5) c.Background = null;
        }

        private void Visit<T>(XshdReference<T> r) where T : XshdElement
        {
            if (r.InlineElement is { } e && _seen.Add(e)) e.AcceptVisitor(this);
        }

        public object? VisitRuleSet(XshdRuleSet ruleSet) { ruleSet.AcceptElements(this); return null; }
        public object? VisitColor(XshdColor color) { Color(color); return null; }
        public object? VisitKeywords(XshdKeywords keywords) { Visit(keywords.ColorReference); return null; }
        public object? VisitRule(XshdRule rule) { Visit(rule.ColorReference); return null; }
        public object? VisitImport(XshdImport import) { Visit(import.RuleSetReference); return null; }

        public object? VisitSpan(XshdSpan span)
        {
            Visit(span.SpanColorReference);
            Visit(span.BeginColorReference);
            Visit(span.EndColorReference);
            Visit(span.RuleSetReference);
            return null;
        }
    }

    private static double Luminance(System.Windows.Media.Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255;

    /// <summary>Same hue, at least 68 % lightness (grays and black become light gray)</summary>
    public static System.Windows.Media.Color Brighten(System.Windows.Media.Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double l = (max + min) / 2, s = 0, h = 0;
        double d = max - min;
        if (d > 1e-6)
        {
            s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
            h /= 6;
        }
        l = s < 0.12 ? Math.Max(l, 0.82) : Math.Max(l, 0.68);
        s = Math.Min(s, 0.85);
        double q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
        static double Hue(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            return t < 1 / 6.0 ? p + (q - p) * 6 * t : t < 0.5 ? q : t < 2 / 3.0 ? p + (q - p) * (2 / 3.0 - t) * 6 : p;
        }
        byte B(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return s < 1e-6
            ? System.Windows.Media.Color.FromArgb(c.A, B(l), B(l), B(l))
            : System.Windows.Media.Color.FromArgb(c.A, B(Hue(p, q, h + 1 / 3.0)), B(Hue(p, q, h)), B(Hue(p, q, h - 1 / 3.0)));
    }

    // ---------------------------------------------------------------- SQF (Arma scripting)
    private static readonly string[] SqfKeywords =
    {
        "if", "then", "else", "exitWith", "switch", "case", "default", "do", "while", "for", "from", "to", "step",
        "forEach", "forEachReversed", "call", "spawn", "private", "params", "select", "with", "waitUntil",
        "try", "catch", "throw", "and", "or", "not", "in", "isEqualTo", "isNotEqualTo", "isNil", "true", "false",
        "nil", "count", "apply", "findIf", "breakOut", "breakTo", "breakWith", "continue", "continueWith", "scopeName"
    };

    private static readonly string[] SqfMagic =
    {
        "this", "_this", "_x", "_y", "_forEachIndex", "_thisEventHandler", "_thisScript", "_thisFSM",
        "player", "objNull", "grpNull", "controlNull", "displayNull", "locationNull", "taskNull", "scriptNull", "configNull"
    };

    private static readonly string[] SqfCommands =
    {
        "hint", "hintSilent", "format", "systemChat", "diag_log", "str", "parseNumber", "toUpper", "toLower",
        "getPos", "setPos", "getPosATL", "setPosATL", "getPosASL", "setPosASL", "getDir", "setDir", "distance",
        "createVehicle", "createUnit", "createGroup", "deleteVehicle", "deleteGroup", "isServer", "isDedicated",
        "hasInterface", "remoteExec", "remoteExecCall", "publicVariable", "addAction", "removeAction",
        "sleep", "uiSleep", "allPlayers", "allUnits", "alive", "damage", "setDamage", "typeOf", "side", "group",
        "units", "leader", "vehicle", "getVariable", "setVariable", "missionNamespace", "profileNamespace",
        "uiNamespace", "pushBack", "pushBackUnique", "append", "deleteAt", "find", "resize", "sort", "selectRandom",
        "random", "floor", "ceil", "round", "abs", "sqrt", "compile", "compileFinal", "preprocessFileLineNumbers",
        "execVM", "addEventHandler", "removeEventHandler", "addMissionEventHandler", "time", "serverTime",
        "diag_tickTime", "isNull", "getText", "getNumber", "getArray", "configFile", "missionConfigFile", "createMarker",
        "setMarkerPos", "nearestObjects", "nearEntities", "lineIntersectsSurfaces", "playSound3D", "say3D", "titleText"
    };

    private static string SqfDefinition()
    {
        static string Words(IEnumerable<string> words) => string.Concat(words.Select(w => $"<Word>{w}</Word>"));
        return $"""
            <SyntaxDefinition name="SQF" extensions=".sqf;.sqs" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
              <Color name="Comment" foreground="#008000" />
              <Color name="String" foreground="#A31515" />
              <Color name="Keyword" foreground="#0000FF" fontWeight="bold" />
              <Color name="Magic" foreground="#AF00DB" />
              <Color name="Command" foreground="#795E26" />
              <Color name="Local" foreground="#001080" />
              <Color name="Number" foreground="#098658" />
              <Color name="Preprocessor" foreground="#808080" />
              <RuleSet ignoreCase="true">
                <Span color="Comment" begin="//" />
                <Span color="Comment" multiline="true" begin="/\*" end="\*/" />
                <Span color="Preprocessor" begin="\#(define|include|ifdef|ifndef|else|endif|undef|if)\b" />
                <Span color="String" multiline="true" begin="&quot;" end="&quot;" />
                <Span color="String" multiline="true" begin="'" end="'" />
                <Keywords color="Keyword">{Words(SqfKeywords)}</Keywords>
                <Keywords color="Magic">{Words(SqfMagic)}</Keywords>
                <Keywords color="Command">{Words(SqfCommands)}</Keywords>
                <Rule color="Local">\b_[A-Za-z0-9_]+\b</Rule>
                <Rule color="Number">\b(0x[0-9a-fA-F]+|[0-9]+(\.[0-9]+)?([eE][-+]?[0-9]+)?)\b</Rule>
              </RuleSet>
            </SyntaxDefinition>
            """;
    }
}
