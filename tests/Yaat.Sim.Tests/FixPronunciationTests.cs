using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Proto;
using Yaat.Sim.Speech;

namespace Yaat.Sim.Tests;

/// <summary>
/// Tests for fix pronunciation loading. These verify that
/// non-obviously-spelled fix names like SYRAH ship with phonetic hints and that the NavigationDatabase
/// returns them whatever the casing of the fix name.
/// </summary>
public class FixPronunciationTests
{
    // --- Test 1: Loader parses the shipped ZOA data file ---

    [Fact]
    public void FixPronunciationLoader_LoadsZoaAmbiguousFromDataDir()
    {
        string baseDir = Path.Combine(AppContext.BaseDirectory, "Data", "ARTCCs");

        FixPronunciationLoadResult result = FixPronunciationLoader.LoadAll(baseDir);

        Assert.Empty(result.Warnings);
        Assert.NotEmpty(result.Definitions);

        // SYRAH is the canonical example from the feature spec
        FixPronunciationDefinition? syrah = result.Definitions.FirstOrDefault(d => d.Fix.Equals("SYRAH", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(syrah);
        Assert.Contains("see rah", syrah!.Pronunciations);
    }

    // --- Test 2: Loader handles malformed JSON without throwing ---

    [Fact]
    public void FixPronunciationLoader_MalformedFile_ReportsWarningAndContinues()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"yaat-fp-test-{Guid.NewGuid():N}");
        string categoryDir = Path.Combine(tempDir, "ZTEST", "FixPronunciations");
        Directory.CreateDirectory(categoryDir);
        try
        {
            File.WriteAllText(Path.Combine(categoryDir, "bad.json"), "{ this is not valid json ]");
            File.WriteAllText(Path.Combine(categoryDir, "good.json"), """[{"fix": "TESTA", "pronunciations": ["test ay"]}]""");

            FixPronunciationLoadResult result = FixPronunciationLoader.LoadAll(tempDir);

            Assert.NotEmpty(result.Warnings);
            Assert.Single(result.Definitions);
            Assert.Equal("TESTA", result.Definitions[0].Fix);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    // --- Test 3: Loader skips entries missing required fields ---

    [Fact]
    public void FixPronunciationLoader_EntriesWithoutFixOrPronunciations_AreSkipped()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"yaat-fp-test-{Guid.NewGuid():N}");
        string categoryDir = Path.Combine(tempDir, "ZTEST", "FixPronunciations");
        Directory.CreateDirectory(categoryDir);
        try
        {
            string json = """
                [
                    {"fix": "", "pronunciations": ["empty"]},
                    {"fix": "NOHINT", "pronunciations": []},
                    {"fix": "GOODFIX", "pronunciations": ["good fix"]}
                ]
                """;
            File.WriteAllText(Path.Combine(categoryDir, "mixed.json"), json);

            FixPronunciationLoadResult result = FixPronunciationLoader.LoadAll(tempDir);

            Assert.Equal(2, result.Warnings.Count);
            Assert.Single(result.Definitions);
            Assert.Equal("GOODFIX", result.Definitions[0].Fix);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    // --- Test 4: NavigationDatabase looks up pronunciations case-insensitively ---

    [Fact]
    public void NavigationDatabase_GetFixPronunciations_CaseInsensitive()
    {
        TestVnasData.EnsureInitialized();
        NavigationDatabase db = NavigationDatabase.Instance;

        IReadOnlyList<string> lower = db.GetFixPronunciations("syrah");
        IReadOnlyList<string> upper = db.GetFixPronunciations("SYRAH");

        Assert.NotEmpty(upper);
        Assert.Equal(upper, lower);
    }

    // --- Tests 7-9: a generated one-word form stays a TTS/STT-context form and never collapses a transcript ---

    private const string GeneratedAndAuthoredEntries = """
        [
            {"fix": "CITYY", "pronunciations": ["city"], "generated": true},
            {"fix": "PTRYS", "pronunciations": ["point reyes"], "generated": true},
            {"fix": "NIKLZ", "pronunciations": ["nickels"]}
        ]
        """;

    [Fact]
    public void GeneratedOneWordForm_DoesNotCollapse_ButIsStillAPronunciation()
    {
        WithDatabaseOver(
            GeneratedAndAuthoredEntries,
            db =>
            {
                List<string> collapsed = PhraseologyMapper.CollapseCustomFixNames(["direct", "to", "city"], db.CustomFixSpeechPatterns);
                Assert.Equal(["direct", "to", "city"], collapsed);
                Assert.Equal(["city"], db.GetFixPronunciations("CITYY"));
            }
        );
    }

    [Fact]
    public void GeneratedMultiWordForm_Collapses()
    {
        WithDatabaseOver(
            GeneratedAndAuthoredEntries,
            db =>
            {
                List<string> collapsed = PhraseologyMapper.CollapseCustomFixNames(["direct", "to", "point", "reyes"], db.CustomFixSpeechPatterns);
                Assert.Equal(["direct", "to", "PTRYS"], collapsed);
            }
        );
    }

    [Fact]
    public void AuthoredOneWordForm_StillCollapses()
    {
        WithDatabaseOver(
            GeneratedAndAuthoredEntries,
            db =>
            {
                List<string> collapsed = PhraseologyMapper.CollapseCustomFixNames(["direct", "to", "nickels"], db.CustomFixSpeechPatterns);
                Assert.Equal(["direct", "to", "NIKLZ"], collapsed);
            }
        );
    }

    /// <summary>Builds a NavigationDatabase over the real navdata and a temp ARTCC dir holding one FixPronunciations file.</summary>
    private static void WithDatabaseOver(string fixPronunciationsJson, Action<NavigationDatabase> assert)
    {
        string? cifpPath = TestVnasData.GetCifpPath();
        Assert.NotNull(cifpPath);
        NavDataSet navData = NavDataSet.Parser.ParseFrom(File.ReadAllBytes(Path.Combine("TestData", "NavData.dat")));

        string tempDir = Path.Combine(Path.GetTempPath(), $"yaat-fp-gen-{Guid.NewGuid():N}");
        string categoryDir = Path.Combine(tempDir, "ZTEST", "FixPronunciations");
        Directory.CreateDirectory(categoryDir);
        try
        {
            File.WriteAllText(Path.Combine(categoryDir, "test.json"), fixPronunciationsJson);
            assert(new NavigationDatabase(navData, cifpPath!, tempDir, supplementaryCifpFilePaths: []));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
