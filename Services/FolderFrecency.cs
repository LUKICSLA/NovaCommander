namespace NovaCommander.Services;

public sealed class FolderVisit
{
    public int Count { get; set; }
    public DateTime LastUtc { get; set; }
}

/// <summary>Ranks folders by how often and how recently they were opened</summary>
public static class FolderFrecency
{
    public const int MaxEntries = 400;

    public static void Record(Dictionary<string, FolderVisit> visits, string path, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (!visits.TryGetValue(path, out var v)) visits[path] = v = new FolderVisit();
        v.Count++;
        v.LastUtc = nowUtc;
        if (visits.Count > MaxEntries)
        {
            foreach (var old in visits.OrderBy(kv => Score(kv.Value, nowUtc)).ThenBy(kv => kv.Value.LastUtc).Take(visits.Count - MaxEntries).Select(kv => kv.Key).ToList())
                visits.Remove(old);
        }
    }

    public static double Score(FolderVisit v, DateTime nowUtc)
    {
        var age = nowUtc - v.LastUtc;
        double w = age.TotalHours < 1 ? 4 : age.TotalDays < 1 ? 2 : age.TotalDays < 7 ? 1 : age.TotalDays < 30 ? 0.5 : 0.25;
        return v.Count * w;
    }

    /// <summary>Folders matching all words (in order of the path segments, case-insensitive), best first</summary>
    public static List<string> Query(Dictionary<string, FolderVisit> visits, string query, DateTime nowUtc)
    {
        var words = query.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return visits
            .Where(kv => Matches(kv.Key, words))
            .OrderByDescending(kv => Score(kv.Value, nowUtc) * (words.Length > 0 && LastSegmentMatches(kv.Key, words[^1]) ? 3 : 1))
            .Select(kv => kv.Key)
            .ToList();
    }

    /// <summary>Words must appear in the path in the given order</summary>
    public static bool Matches(string path, string[] words)
    {
        var hay = path.ToLowerInvariant();
        int pos = 0;
        foreach (var w in words)
        {
            int i = hay.IndexOf(w, pos, StringComparison.Ordinal);
            if (i < 0) return false;
            pos = i + w.Length;
        }
        return true;
    }

    private static bool LastSegmentMatches(string path, string word)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return name.Contains(word, StringComparison.OrdinalIgnoreCase);
    }
}
