using System.Text.Json;
using System.Text.RegularExpressions;
using SplitScreen.Core;
using Xunit;

namespace SplitScreen.Core.Tests;

public class LocalizationTests
{
    private static readonly string Root = FindRoot();

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SplitScreen.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("SplitScreen.slnx introuvable");
    }

    /// <summary>Clés (texte français) de tous les appels L.T("…") / L.F("…", …) des sources.</summary>
    private static HashSet<string> SourceKeys()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")) continue;
            foreach (Match m in Regex.Matches(File.ReadAllText(file), @"\bL\.[TF]\(\s*""((?:[^""\\]|\\.)*)"""))
                keys.Add(Regex.Unescape(m.Groups[1].Value));
        }
        return keys;
    }

    private static IEnumerable<string> Placeholders(string s) =>
        Regex.Matches(s, @"(?<!\{)\{(\d+)(?:[,:][^}]*)?\}").Select(m => m.Groups[1].Value).Distinct().Order();

    [Fact]
    public void Resolve_SuitWindowsPuisAnglais()
    {
        Assert.Equal("fr", L.Resolve("auto", "fr"));
        Assert.Equal("de", L.Resolve(null, "de"));
        Assert.Equal("en", L.Resolve("auto", "nl"));   // langue non prise en charge → anglais
        Assert.Equal("zh", L.Resolve("ZH", "fr"));     // réglage explicite prioritaire
        Assert.Equal("en", L.Resolve("ja", "ja"));     // réglage inconnu et Windows non pris en charge
    }

    [Fact]
    public void Sources_NUtilisentPasDeChainesInterpolees()
    {
        var bad = Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .SelectMany(f => File.ReadLines(f).Select((l, i) => (f, i, l)))
            .Where(x => Regex.IsMatch(x.l, @"\bL\.[TF]\(\s*\$") || Regex.IsMatch(x.l, @"\bL\.[TF]\(\s*""(?:[^""\\]|\\.)*""\s*\+"))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}").ToList();
        Assert.True(bad.Count == 0, "L.T/L.F avec $\"…\" ou \"…\" + \"…\" (clé introuvable par les traductions) : " + string.Join(", ", bad));
    }

    [Theory]
    [InlineData("en"), InlineData("de"), InlineData("es"), InlineData("pt"), InlineData("it")]
    [InlineData("ru"), InlineData("ar"), InlineData("hi"), InlineData("zh")]
    public void ChaqueTexte_EstTraduit_AvecLesMemesParametres(string lang)
    {
        var path = Path.Combine(Root, "src", "SplitScreen.Core", "i18n", lang + ".json");
        Assert.True(File.Exists(path), $"{path} manquant");
        var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!;
        var missing = SourceKeys().Where(k => !dict.ContainsKey(k)).ToList();
        Assert.True(missing.Count == 0, $"{lang} : {missing.Count} texte(s) sans traduction, ex. « {string.Join(" », « ", missing.Take(5))} »");
        var badArgs = dict.Where(kv => !Placeholders(kv.Key).SequenceEqual(Placeholders(kv.Value)) || string.IsNullOrWhiteSpace(kv.Value))
                          .Select(kv => kv.Key).ToList();
        Assert.True(badArgs.Count == 0, $"{lang} : paramètres {{n}} différents ou traduction vide pour « {string.Join(" », « ", badArgs.Take(5))} »");
    }

    [Fact]
    public void Ressources_SontIntegrees()
    {
        foreach (var lang in L.Languages.Where(l => l != "fr"))
            Assert.NotEmpty(L.Load(lang));
    }
}
