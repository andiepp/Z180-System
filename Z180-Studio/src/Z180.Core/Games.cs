using System.Text.RegularExpressions;

namespace Z180.Core;

/// <summary>A game among the examples: its title, controls and description, the source and its picture; Vdp: a game for
/// the aZ80 VDP (examples/c/vdp_games), not for the Display card.</summary>
public sealed record GameInfo(string Title, string Controls, string Description, string Keys, string SourceFile, string PictureFile,
    bool Vdp = false);

/// <summary>
/// The games among the examples: every example folder with a picture of the same name (lander/lander.c and
/// lander/lander.png). Title, controls and description come from the comment at the top of the source:
///
///   /* Z180 Studio example (SC126 and aZ80): Lander, a game with two buttons on the 320 x 240 display.
///      What the game is about. Started from SCM with  g 8000
///
///      Left = left mouse button on the display, ...   (the keys: the second paragraph)  */
///
/// A game for the aZ80 VDP ends its first sentence with "on the aZ80 VDP" instead of "on the 320 x 240 display".
/// </summary>
public static partial class Games
{
    [GeneratedRegex(@"^Z180 Studio example(?: \([^)]*\))?:\s*(?<what>[^.]*)\.\s*", RegexOptions.Singleline)]
    private static partial Regex FirstSentence();

    [GeneratedRegex(@"^(?<title>[^,]+), a game with (?<controls>[^,]+?) on the (?:320 x 240 display|(?<vdp>aZ80 VDP))$")]
    private static partial Regex GameSentence();

    [GeneratedRegex(@"\s*Started from SCM with\s+g\s+8000\.?\s*", RegexOptions.IgnoreCase)]
    private static partial Regex Started();

    /// <summary>All games below the examples folder: the Display card games, then the VDP games, each sorted by title.</summary>
    public static IReadOnlyList<GameInfo> Find(string examples)
    {
        var list = new List<GameInfo>();
        if (!Directory.Exists(examples)) return list;
        foreach (string picture in Directory.GetFiles(examples, "*.png", SearchOption.AllDirectories))
        {
            string source = Path.ChangeExtension(picture, ".c");
            if (!File.Exists(source)) source = Path.ChangeExtension(picture, ".z");
            if (!File.Exists(source)) continue;
            var game = Read(source, picture);
            if (game != null) list.Add(game);
        }
        return list.OrderBy(g => g.Vdp).ThenBy(g => g.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Reads the comment at the top of a source; null if it has none.</summary>
    public static GameInfo? Read(string source, string picture)
    {
        string text = File.ReadAllText(source).Replace("\r\n", "\n");
        string comment;
        if (text.StartsWith("/*", StringComparison.Ordinal))
        {
            int end = text.IndexOf("*/", StringComparison.Ordinal);
            if (end < 0) return null;
            comment = text[2..end];
        }
        else
        {
            // assembler: the leading ; lines
            comment = string.Join("\n", text.Split('\n').TakeWhile(l => l.StartsWith(';')).Select(l => l.TrimStart(';')));
        }
        // paragraphs: separated by an empty line; lines joined
        var paragraphs = comment.Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(p => Regex.Replace(p, @"\s+", " ").Trim()).Where(p => p.Length > 0).ToList();
        if (paragraphs.Count == 0) return null;

        string first = paragraphs[0];
        string title = Path.GetFileNameWithoutExtension(source), controls = "";
        bool vdp = false;
        var m = FirstSentence().Match(first);
        if (m.Success)
        {
            string what = m.Groups["what"].Value.Trim();
            var g = GameSentence().Match(what);
            if (g.Success)
            {
                title = g.Groups["title"].Value.Trim();
                controls = g.Groups["controls"].Value.Trim();
                vdp = g.Groups["vdp"].Success;
            }
            else
            {
                // "a small chess program on the 320 x 240 display": the folder name is the title
                title = char.ToUpperInvariant(title[0]) + title[1..];
                controls = "mouse or keys";
            }
            first = first[m.Length..];
        }
        string description = Started().Replace(first, " ").Trim();
        string keys = paragraphs.Count > 1 ? paragraphs[1] : "";
        return new GameInfo(title, controls, description, keys, source, picture, vdp);
    }
}
