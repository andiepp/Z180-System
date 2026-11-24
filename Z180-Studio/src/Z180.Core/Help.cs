using System.Text.Json;
using System.Text.Json.Serialization;

namespace Z180.Core;

/// <summary>One help entry, taken from the manual's reference chapter (tools/make_help.py).</summary>
public sealed record HelpEntry(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("section")] string Section,
    [property: JsonPropertyName("area")] string Area,
    [property: JsonPropertyName("related")] IReadOnlyList<string> Related,
    [property: JsonPropertyName("examples")] IReadOnlyList<string> Examples);

/// <summary>
/// The help and its search (as in ZYNQ-DualCore-FORTH32): every term of the query must appear in
/// an entry's name, code, area or description; a hit in the name counts most (exact, prefix,
/// anywhere), then the code, the area and the description.
/// </summary>
public sealed class HelpIndex
{
    public const string AllAreas = "All";
    private readonly Dictionary<string, HelpEntry> _byName;

    public HelpIndex(IReadOnlyList<HelpEntry> entries)
    {
        Entries = entries;
        _byName = new Dictionary<string, HelpEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries) _byName.TryAdd(e.Name, e);
        Areas = [AllAreas, .. entries.Select(e => e.Area).Distinct()];
    }

    public IReadOnlyList<HelpEntry> Entries { get; }

    /// <summary>"All", then the manual's reference sections in their order.</summary>
    public IReadOnlyList<string> Areas { get; }

    public static HelpIndex Parse(string json) => new(JsonSerializer.Deserialize<List<HelpEntry>>(json) ?? []);

    /// <summary>The entry of a name; "LD A,B" or "ld" finds the entry of its first word.</summary>
    public HelpEntry? Find(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        if (_byName.TryGetValue(text, out var e)) return e;
        var first = text.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries)[0];
        return _byName.GetValueOrDefault(first);
    }

    public IReadOnlyList<HelpEntry> Search(string query, string area = AllAreas)
    {
        var terms = query.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        var hits = new List<(HelpEntry Entry, int Score)>();
        foreach (var e in Entries)
        {
            if (area != AllAreas && e.Area != area) continue;
            int score = 0;
            bool all = true;
            foreach (var t in terms)
            {
                int s = Score(e, t);
                if (s == 0) { all = false; break; }
                score += s;
            }
            if (all) hits.Add((e, score));
        }
        // stable: equal scores keep the manual's order
        return [.. hits.Select((h, i) => (h, i)).OrderByDescending(x => x.h.Score).ThenBy(x => x.i).Select(x => x.h.Entry)];
    }

    private static int Score(HelpEntry e, string term)
    {
        const StringComparison ic = StringComparison.OrdinalIgnoreCase;
        if (e.Name.Equals(term, ic)) return 1000;
        if (e.Name.StartsWith(term, ic)) return 400;
        if (e.Name.Contains(term, ic)) return 200;
        if (e.Code.Contains(term, ic)) return 60;
        if (e.Area.Contains(term, ic)) return 40;
        int at = e.Text.IndexOf(term, ic);
        if (at < 0) return 0;
        bool start = at == 0 || !char.IsLetterOrDigit(e.Text[at - 1]);
        bool end = at + term.Length >= e.Text.Length || !char.IsLetterOrDigit(e.Text[at + term.Length]);
        return start && end ? 30 : 20;
    }
}
