namespace Z180.Core.Tests;

/// <summary>File > Games: the list of games read from the example sources and their pictures.</summary>
public class GamesListTests
{
    private static string StudioDir()
    {
        string d = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(d, "Z180Studio.slnx"))) d = Path.GetDirectoryName(d)!;
        return d;
    }

    private static IReadOnlyList<GameInfo> All() => Games.Find(Path.Combine(StudioDir(), "examples"));

    [Fact]
    public void Every_game_example_has_a_picture_and_a_description()
    {
        var games = All();
        Assert.Equal(12, games.Count);
        foreach (var g in games)
        {
            Assert.False(string.IsNullOrWhiteSpace(g.Title), g.SourceFile);
            Assert.False(string.IsNullOrWhiteSpace(g.Controls), g.Title);
            Assert.True(g.Description.Length > 40, $"{g.Title}: {g.Description}");
            Assert.True(g.Keys.Length > 10, $"{g.Title}: {g.Keys}");
            Assert.DoesNotContain("Started from SCM", g.Description);
            Assert.DoesNotContain("Z180 Studio example", g.Description);
            Assert.True(File.Exists(g.PictureFile), g.PictureFile);
            var head = File.ReadAllBytes(g.PictureFile)[..24];
            Assert.Equal(0x89, head[0]);                              // PNG
            Assert.Equal(320, (head[16] << 24) | (head[17] << 16) | (head[18] << 8) | head[19]);
            Assert.Equal(240, (head[20] << 24) | (head[21] << 16) | (head[22] << 8) | head[23]);
        }
        Assert.Equal(games.Select(g => g.Title).OrderBy(t => t, StringComparer.OrdinalIgnoreCase), games.Select(g => g.Title));
    }

    [Fact]
    public void Titles_and_controls_come_from_the_first_sentence()
    {
        var games = All().ToDictionary(g => g.Title);
        Assert.Equal("mouse or keys", games["Chess"].Controls);
        Assert.Contains(games.Values, g => g.Controls == "one button");
        Assert.Contains(games.Values, g => g.Controls == "two buttons");
        Assert.All(games.Values.Where(g => g.Title != "Chess"), g => Assert.EndsWith(".c", g.SourceFile));
    }

    [Fact]
    public void A_folder_without_a_picture_is_no_game()
    {
        string dir = Path.Combine(Path.GetTempPath(), "z180studio-tests", "games-list");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(Path.Combine(dir, "a"));
        Directory.CreateDirectory(Path.Combine(dir, "b"));
        File.WriteAllText(Path.Combine(dir, "a", "a.c"),
            "/* Z180 Studio example (SC126): Pong, a game with two buttons on the 320 x 240 display.\n" +
            "   Bounce the ball. Started from SCM with  g 8000\n\n   A = up, B = down. */\nint main(void) { return 0; }\n");
        File.WriteAllBytes(Path.Combine(dir, "a", "a.png"), new byte[] { 0x89 });
        File.WriteAllText(Path.Combine(dir, "b", "b.c"), "/* no picture */\n");
        var g = Assert.Single(Games.Find(dir));
        Assert.Equal(("Pong", "two buttons", "Bounce the ball.", "A = up, B = down."), (g.Title, g.Controls, g.Description, g.Keys));
    }
}
