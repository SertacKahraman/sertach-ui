using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace SertachUI.Tests;

public sealed class LocaleParityTests
{
    private static readonly string[] ExpectedCodes =
        ["ar", "de", "en", "es", "fr", "ja", "pt-BR", "ru", "tr", "zh-CN"];

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SertachUI.sln"))
                && Directory.Exists(Path.Combine(dir.FullName, "shell", "SertachUI", "Locales")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root containing SertachUI.sln.");
    }

    [Fact]
    public void AllTenLocales_HaveNoBomAndIdenticalKeySets()
    {
        string root = FindRepoRoot();
        string localesDir = Path.Combine(root, "shell", "SertachUI", "Locales");
        var files = Directory.GetFiles(localesDir, "*.json")
            .OrderBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.Ordinal)
            .ToList();

        Assert.Equal(
            ExpectedCodes.OrderBy(c => c, StringComparer.Ordinal).ToArray(),
            files.Select(f => Path.GetFileNameWithoutExtension(f)).ToArray());

        HashSet<string>? referenceKeys = null;
        foreach (string file in files)
        {
            byte[] bytes = File.ReadAllBytes(file);
            bool hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            Assert.False(hasBom, $"Locale file has UTF-8 BOM: {Path.GetFileName(file)}");

            using var doc = JsonDocument.Parse(bytes);
            Assert.True(doc.RootElement.TryGetProperty("strings", out var stringsObj), $"Missing 'strings' object in {Path.GetFileName(file)}");

            var keys = stringsObj.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            if (referenceKeys == null)
            {
                referenceKeys = keys;
            }
            else
            {
                var missing = referenceKeys.Except(keys).OrderBy(x => x).ToList();
                var extra = keys.Except(referenceKeys).OrderBy(x => x).ToList();
                Assert.True(missing.Count == 0, $"{Path.GetFileName(file)} missing keys: {string.Join(", ", missing)}");
                Assert.True(extra.Count == 0, $"{Path.GetFileName(file)} extra keys: {string.Join(", ", extra)}");
            }
        }
    }

    [Fact]
    public void AllStaticLocTKeysInCode_ExistInEnglishLocale()
    {
        string root = FindRepoRoot();
        string enPath = Path.Combine(root, "shell", "SertachUI", "Locales", "en.json");
        using var enDoc = JsonDocument.Parse(File.ReadAllBytes(enPath));
        var enKeys = enDoc.RootElement.GetProperty("strings").EnumerateObject()
            .Select(p => p.Name)
            .ToHashSet(StringComparer.Ordinal);

        string srcRoot = Path.Combine(root, "shell", "SertachUI");
        var rx = new Regex(@"Loc\.T\(\s*""([^""]+)""", RegexOptions.Compiled);
        var missing = new SortedSet<string>(StringComparer.Ordinal);

        foreach (string csFile in Directory.EnumerateFiles(srcRoot, "*.cs", SearchOption.AllDirectories))
        {
            if (csFile.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                || csFile.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                continue;

            string text = File.ReadAllText(csFile);
            foreach (Match m in rx.Matches(text))
            {
                string key = m.Groups[1].Value;
                if (!enKeys.Contains(key))
                {
                    missing.Add($"{key} ({Path.GetFileName(csFile)})");
                }
            }
        }

        Assert.True(missing.Count == 0, $"Missing Loc.T keys in en.json: {string.Join("; ", missing)}");
    }
}
