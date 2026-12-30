using KleeneStar.Import.Atlas.WebAtlas;
using KleeneStar.Import.Atlas.WebMarkup;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace KleeneStar.Import.Atlas.Test.WebAtlas
{
    /// <summary>
    /// Tests that every message has its text in both languages, and the derived ids.
    /// </summary>
    public class UnitTestAtlasTexts
    {
        private static string Source([CallerFilePath] string file = null) => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file), "..", "..", "KleeneStar.Import.Atlas"));

        private static Dictionary<string, string> Read(string language)
        {
            return File.ReadAllLines(Path.Combine(Source(), "Internationalization", language))
                .Where(x => x.Contains('=') && !x.StartsWith('#'))
                .ToDictionary(x => x[..x.IndexOf('=')], x => x[(x.IndexOf('=') + 1)..]);
        }

        [Fact]
        public void BothLanguagesHaveTheSameTexts()
        {
            var (en, de) = (Read("en"), Read("de"));

            Assert.Equal(en.Keys.Order(), de.Keys.Order());
            Assert.All(en, x => Assert.Equal(Regex.Matches(x.Value, @"\{\d\}").Select(y => y.Value).Order(), Regex.Matches(de[x.Key], @"\{\d\}").Select(y => y.Value).Order()));
        }

        [Fact]
        public void EveryMessageOfTheCodeHasAText()
        {
            var texts = Read("en");
            var code = string.Concat(Directory.GetFiles(Source(), "*.cs", SearchOption.AllDirectories).Where(x => !x.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")).Select(File.ReadAllText));
            var keys = Regex.Matches(code, @"new AtlasException\(""(\w+)""").Select(x => "problem." + x.Groups[1].Value)
                .Concat(Regex.Matches(code, @"\.Note\(""(\w+)""").Select(x => "note." + x.Groups[1].Value))
                .Concat(Regex.Matches(code, @"\.Advance\([^"";]*?""(\w+)""").Select(x => "phase." + x.Groups[1].Value))
                .Concat(Regex.Matches(code, @"kleenestar\.import\.atlas:([\w.]*\w)""").Select(x => x.Groups[1].Value))
                .Concat(Enum.GetNames<MarkupChange>().Select(x => "note." + x.ToLowerInvariant()))
                .Concat(Enum.GetNames<AtlasCount>().Select(x => "count." + x.ToLowerInvariant()))
                .Distinct()
                .ToList();

            Assert.True(keys.Count >= 50, keys.Count.ToString());
            Assert.Empty(keys.Where(x => !texts.ContainsKey(x)));
        }

        /// <summary>
        /// The host ships the plugin too, with a settings file of its own beside the others.
        /// </summary>
        [Fact]
        public void HostAndPackageShipTheSameSettings()
        {
            const string Name = "kleenestar.import.atlas.settings.json";

            var host = Path.Combine(Source(), "..", "..", "..", "KleeneStar", "src", "KleeneStar", "settings", Name);

            Assert.SkipUnless(File.Exists(host), "The repository of the host is not beside this one.");
            Assert.Equal(File.ReadAllText(Path.Combine(Source(), "settings", Name)).ReplaceLineEndings(), File.ReadAllText(host).ReplaceLineEndings());
        }

        [Fact]
        public void IdsAreStableAndDistinct()
        {
            var id = AtlasId.Of("jira", "issue", "1001");

            Assert.Equal(id, AtlasId.Of("Jira", "issue", "1001"));
            Assert.NotEqual(id, AtlasId.Of("jira", "comment", "1001"));
            Assert.NotEqual(id, AtlasId.Of("other", "issue", "1001"));
            Assert.Equal('5', id.ToString()[14]);
        }

        [Theory]
        [InlineData("2020-01-02T03:04:05.000+0100", "2020-01-02 02:04")]
        [InlineData("2020-01-02T03:04:05.000Z", "2020-01-02 03:04")]
        [InlineData("2020-01-02T03:04:05.000+01:00", "2020-01-02 02:04")]
        [InlineData("2020-01-02", "2020-01-02 00:00")]
        [InlineData("soon", null)]
        public void Moments(string text, string expected)
        {
            Assert.Equal(expected, AtlasJson.ParseMoment(text)?.ToString("yyyy-MM-dd HH:mm"));
        }
    }
}
