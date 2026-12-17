using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using SideButtonTranslate.Models;
using SideButtonTranslate.Services;

namespace SideButtonTranslate.Tests;

internal static class Assert
{
    public static void True(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException($"Assertion failed: {message}");
    }

    public static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Assertion failed ({message}): expected '{expected}', actual '{actual}'");
    }

    public static void NotNull(object? value, string message)
    {
        if (value is null)
            throw new InvalidOperationException($"Assertion failed: expected non-null ({message})");
    }

    public static void Null(object? value, string message)
    {
        if (value is not null)
            throw new InvalidOperationException($"Assertion failed: expected null ({message}), got '{value}'");
    }
}

internal static class Program
{
    private static int Main()
    {
        var tests = new (string Name, Action Run)[]
        {
            ("LanguageDetectorTests.DetectAndRoute", TestLanguageDetector),
            ("PopupPositionerTests.NonOverlappingPlacement", TestPopupPositioner),
            ("BinaryDictionaryIndexTests.LookupLemmasAndTraditional", TestBinaryDictionaryIndex),
            ("LlmStreamParserTests.SseParsingAndPrompts", TestLlmStreamParserAndPrompts),
            ("LocalizationAndDefaultsTests.AllLanguagesComplete", TestLocalizationAndDefaults),
            ("UpdateServiceTests.VersionParsingAssetsAndSafety", TestUpdateService)
        };

        int passed = 0;
        foreach (var (name, run) in tests)
        {
            try
            {
                run();
                Console.WriteLine($"[PASS] {name}");
                passed++;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[FAIL] {name}: {ex.Message}");
                return 1;
            }
        }

        Console.WriteLine($"All {passed}/{tests.Length} test suites passed.");
        return 0;
    }

    private static void TestLanguageDetector()
    {
        var detector = new LanguageDetector();

        // Language detection
        Assert.Equal(LanguageCode.En, detector.DetectLanguage("scrutiny", LanguageCode.ZhHans, LanguageCode.En), "English word");
        Assert.Equal(LanguageCode.ZhHans, detector.DetectLanguage("审查这个方案", LanguageCode.ZhHans, LanguageCode.En), "Simplified Chinese sentence");
        Assert.Equal(LanguageCode.ZhHant, detector.DetectLanguage("審查這個方案與繁體字", LanguageCode.ZhHans, LanguageCode.En), "Traditional Chinese sentence");
        Assert.Equal(LanguageCode.ZhHans, detector.DetectLanguage("你好", LanguageCode.ZhHans, LanguageCode.En), "Shared glyphs resolve to configured Chinese");
        Assert.Equal(LanguageCode.ZhHant, detector.DetectLanguage("你好", LanguageCode.ZhHant, LanguageCode.En), "Shared glyphs resolve to ZhHant when A is ZhHant");
        Assert.Equal(LanguageCode.Ja, detector.DetectLanguage("こんにちは世界", LanguageCode.ZhHans, LanguageCode.En), "Japanese Hiragana+Kanji -> Ja");
        Assert.Equal(LanguageCode.Ja, detector.DetectLanguage("コンピューター", LanguageCode.ZhHans, LanguageCode.En), "Japanese Katakana -> Ja");
        Assert.Equal(LanguageCode.Ja, detector.DetectLanguage("日本語", LanguageCode.Ja, LanguageCode.En), "Pure Kanji with Ja configured -> Ja");
        Assert.Equal(LanguageCode.Other, detector.DetectLanguage("안녕하세요", LanguageCode.ZhHans, LanguageCode.En), "Korean -> Other");
        Assert.Equal(LanguageCode.Fr, detector.DetectLanguage("Voilà un très bon café", LanguageCode.ZhHans, LanguageCode.En), "French -> Fr");
        Assert.Equal(LanguageCode.Es, detector.DetectLanguage("¿Cómo estás? Muchas gracias, amigo.", LanguageCode.ZhHans, LanguageCode.En), "Spanish -> Es");
        Assert.Equal(LanguageCode.De, detector.DetectLanguage("Das ist eine große Überraschung für die Arbeit.", LanguageCode.ZhHans, LanguageCode.En), "German -> De");
        Assert.Equal(LanguageCode.Other, detector.DetectLanguage("Dziękuję bardzo za pomoc", LanguageCode.ZhHans, LanguageCode.En), "Polish -> Other");

        // Word vs Sentence classification
        Assert.True(detector.IsSingleWord("scrutiny", LanguageCode.En), "Single English word");
        Assert.True(detector.IsSingleWord("well-known", LanguageCode.En), "Hyphenated English word");
        Assert.True(detector.IsSingleWord("don't", LanguageCode.En), "Apostrophe word");
        Assert.True(!detector.IsSingleWord("hello world", LanguageCode.En), "Two English words -> not single word");
        Assert.True(!detector.IsSingleWord("scrutiny.", LanguageCode.En), "Sentence with trailing period -> not single word");
        Assert.True(detector.IsSingleWord("审查", LanguageCode.ZhHans), "2-char Chinese word");
        Assert.True(detector.IsSingleWord("实事求是", LanguageCode.ZhHans), "4-char Chinese idiom");
        Assert.True(!detector.IsSingleWord("我今天去北京", LanguageCode.ZhHans), "6-char Chinese phrase -> sentence");
        Assert.True(detector.IsSingleWord("食べる", LanguageCode.Ja), "Japanese word");
        Assert.True(!detector.IsSingleWord("今日はいい天気ですね。", LanguageCode.Ja), "Japanese sentence -> not single word");
        Assert.True(detector.IsSingleWord("Überraschung", LanguageCode.De), "German word with umlaut");
        Assert.True(detector.IsSingleWord("français", LanguageCode.Fr), "French word with cedilla");
        Assert.True(detector.IsSingleWord("mañana", LanguageCode.Es), "Spanish word with tilde");

        // Routing matrix (A=ZhHans, B=En)
        var p1 = detector.PlanQuery("审查", LanguageCode.ZhHans, LanguageCode.En);
        Assert.Equal(LanguageCode.En, p1.TargetLanguage, "A word -> target B");
        Assert.Equal(QueryMode.MyLanguageWordSynonyms, p1.Mode, "A word -> synonyms mode");

        var p2 = detector.PlanQuery("scrutiny", LanguageCode.ZhHans, LanguageCode.En);
        Assert.Equal(LanguageCode.ZhHans, p2.TargetLanguage, "B word -> target A");
        Assert.Equal(QueryMode.SecondLanguageWordDict, p2.Mode, "B word -> dict mode");

        var p3 = detector.PlanQuery("This is a complete sentence.", LanguageCode.ZhHans, LanguageCode.En);
        Assert.Equal(LanguageCode.ZhHans, p3.TargetLanguage, "B sentence -> target A");
        Assert.Equal(QueryMode.SentenceLlmTranslation, p3.Mode, "B sentence -> LLM translation");

        var p4 = detector.PlanQuery("这是一个完整的句子。", LanguageCode.ZhHans, LanguageCode.En);
        Assert.Equal(LanguageCode.En, p4.TargetLanguage, "A sentence -> target B");
        Assert.Equal(QueryMode.SentenceLlmTranslation, p4.Mode, "A sentence -> LLM translation");

        // A=ZhHans, B=En, selected=ZhHant (3rd language outside A/B) -> target A
        var p5 = detector.PlanQuery("這是繁體中文句子", LanguageCode.ZhHans, LanguageCode.En);
        Assert.Equal(LanguageCode.ZhHans, p5.TargetLanguage, "Language outside A/B -> target MyLanguage A");
        Assert.Equal(QueryMode.SentenceLlmTranslation, p5.Mode, "Language outside A/B -> LLM translation");

        // A=En, B=ZhHans, selected=审查 (B word) -> Dict mode to En
        var p6 = detector.PlanQuery("审查", LanguageCode.En, LanguageCode.ZhHans);
        Assert.Equal(LanguageCode.En, p6.TargetLanguage, "Swapped A/B: B word -> target En");
        Assert.Equal(QueryMode.SecondLanguageWordDict, p6.Mode, "Swapped A/B: B word -> dict mode");

        // A=ZhHans, B=Ja, selected=食べる (B word) -> Dict mode to ZhHans
        var p7 = detector.PlanQuery("食べる", LanguageCode.ZhHans, LanguageCode.Ja);
        Assert.Equal(LanguageCode.ZhHans, p7.TargetLanguage, "A=ZhHans, B=Ja: Ja word -> target ZhHans");
        Assert.Equal(QueryMode.SecondLanguageWordDict, p7.Mode, "A=ZhHans, B=Ja: Ja word -> dict mode");

        // A=Ja, B=En, selected=Bonjour le monde (outside A/B) -> target Ja
        var p8 = detector.PlanQuery("Bonjour le monde", LanguageCode.Ja, LanguageCode.En);
        Assert.Equal(LanguageCode.Ja, p8.TargetLanguage, "A=Ja, B=En: Fr sentence -> target Ja");
        Assert.Equal(QueryMode.SentenceLlmTranslation, p8.Mode, "A=Ja, B=En: Fr sentence -> LLM translation");
    }

    private static void TestPopupPositioner()
    {
        var workArea = new Rect(0, 0, 1920, 1040);
        var popupSize = new Size(300, 140);

        // 1. Standard selection in middle of screen -> placed below without overlap
        var sel1 = new Rect(400, 300, 120, 22);
        var place1 = PopupPositioner.CalculatePlacement(sel1, new Point(450, 310), popupSize, workArea);
        var vis1 = new Rect(place1.VisibleLeft, place1.VisibleTop, popupSize.Width, popupSize.Height);
        Assert.True(!place1.PlacedAbove, "Middle screen places below");
        Assert.True(!vis1.IntersectsWith(sel1), "Below placement must not intersect selection");

        // 2. Selection near bottom edge -> flips above without overlap
        var sel2 = new Rect(400, 960, 120, 22);
        var place2 = PopupPositioner.CalculatePlacement(sel2, new Point(450, 970), popupSize, workArea);
        var vis2 = new Rect(place2.VisibleLeft, place2.VisibleTop, popupSize.Width, popupSize.Height);
        Assert.True(place2.PlacedAbove, "Bottom edge flips above");
        Assert.True(!vis2.IntersectsWith(sel2), "Above placement must not intersect selection");
        Assert.True(vis2.Bottom <= sel2.Top, "Visible popup bottom is above selection top");

        // 3. Very tall selection spanning almost full screen -> places to the right
        var sel3 = new Rect(100, 40, 250, 960);
        var place3 = PopupPositioner.CalculatePlacement(sel3, new Point(200, 500), popupSize, workArea);
        var vis3 = new Rect(place3.VisibleLeft, place3.VisibleTop, popupSize.Width, popupSize.Height);
        Assert.True(!vis3.IntersectsWith(sel3), "Tall selection right placement must not intersect selection");
        Assert.True(vis3.Left >= sel3.Right, "Popup placed cleanly to the right");

        // 4. Selection near right edge -> clamped inside monitor work area
        var sel4 = new Rect(1800, 200, 100, 20);
        var place4 = PopupPositioner.CalculatePlacement(sel4, new Point(1850, 210), popupSize, workArea);
        var vis4 = new Rect(place4.VisibleLeft, place4.VisibleTop, popupSize.Width, popupSize.Height);
        Assert.True(vis4.Right <= workArea.Right, "Clamped within monitor right bound");
        Assert.True(!vis4.IntersectsWith(sel4), "Right-edge clamped placement must not intersect selection");
    }

    private static void TestBinaryDictionaryIndex()
    {
        string tempBin = Path.Combine(Path.GetTempPath(), $"sbt_test_{Guid.NewGuid():N}.bin");
        try
        {
            BinaryDictionaryIndex.Build(tempBin,
            [
                ("en:scrutiny", "scrutiny", "/ˈskruːtəni/", "n. 仔细检查；审查", "critical observation"),
                ("en:run", "run", "/rʌn/", "v. 跑；运行", null),
                ("en:study", "study", "/ˈstʌdi/", "v. 学习；研究", null),
                ("en:scrutinize", "scrutinize", "/ˈskruːtənaɪz/", "v. 仔细审查", null),
                ("zh:审查", "审查", "[shěn chá]", "to examine; to investigate", null)
            ]);

            using var index = BinaryDictionaryIndex.TryOpen(tempBin);
            Assert.NotNull(index, "Binary dictionary opens cleanly");
            Assert.Equal(5, index!.EntryCount, "Entry count matches");

            var exact = index.Lookup("Scrutiny", LanguageCode.En, LanguageCode.ZhHans);
            Assert.NotNull(exact, "Case-insensitive exact lookup");
            Assert.True(exact!.Definition.Contains("仔细检查"), "Simplified definition returned");

            var trad = index.Lookup("scrutiny", LanguageCode.En, LanguageCode.ZhHant);
            Assert.NotNull(trad, "Traditional Chinese conversion lookup");
            Assert.True(trad!.Definition.Contains("仔細檢查"), "Converted to Traditional Chinese");

            var lemmaRun = index.Lookup("running", LanguageCode.En, LanguageCode.ZhHans);
            Assert.NotNull(lemmaRun, "Lemmatization running -> run");
            Assert.Equal("run", lemmaRun!.Headword, "Headword is run");

            var lemmaStudy = index.Lookup("studies", LanguageCode.En, LanguageCode.ZhHans);
            Assert.NotNull(lemmaStudy, "Lemmatization studies -> study");
            Assert.Equal("study", lemmaStudy!.Headword, "Headword is study");

            var lemmaScrutinized = index.Lookup("scrutinized", LanguageCode.En, LanguageCode.ZhHans);
            Assert.NotNull(lemmaScrutinized, "Lemmatization scrutinized -> scrutinize");
            Assert.Equal("scrutinize", lemmaScrutinized!.Headword, "Headword is scrutinize");

            var zhLookup = index.Lookup("審查", LanguageCode.ZhHant, LanguageCode.En);
            Assert.NotNull(zhLookup, "Traditional Chinese query maps to Simplified entry");
            Assert.True(zhLookup!.Definition.Contains("examine"), "Chinese-to-English definition returned");

            var miss = index.Lookup("nonexistentwordxyz", LanguageCode.En, LanguageCode.ZhHans);
            Assert.Null(miss, "Unknown word returns null");
        }
        finally
        {
            if (File.Exists(tempBin))
                File.Delete(tempBin);
        }
    }

    private static void TestLlmStreamParserAndPrompts()
    {
        Assert.True(!LlmStreamParser.TryParseSseLine("", out _, out _), "Blank line ignored");
        Assert.True(!LlmStreamParser.TryParseSseLine(": keep-alive", out _, out _), "Comment line ignored");
        Assert.True(!LlmStreamParser.TryParseSseLine("data: {bad json", out _, out _), "Malformed JSON tolerated");

        Assert.True(LlmStreamParser.TryParseSseLine("data: [DONE]", out var dDone, out bool isDone), "[DONE] parsed");
        Assert.True(isDone, "isDone true on [DONE]");
        Assert.Null(dDone, "delta null on [DONE]");

        string chunkLine = """data: {"id":"1","choices":[{"index":0,"delta":{"content":"你好"}}]}""";
        Assert.True(LlmStreamParser.TryParseSseLine(chunkLine, out var delta, out bool done2), "Valid delta parsed");
        Assert.True(!done2, "Not done yet");
        Assert.Equal("你好", delta, "Delta content matches");

        var settings = new AppSettings { MyLanguage = LanguageCode.ZhHans, SecondLanguage = LanguageCode.En };
        var synPlan = new TranslationPlan("审查", LanguageCode.ZhHans, LanguageCode.En, QueryMode.MyLanguageWordSynonyms);
        var (sys, usr) = LlmTranslationService.BuildPrompts(synPlan, settings);
        Assert.True(sys.Contains("- <word>："), "Synonym prompt enforces compact bullet format");
        Assert.Equal("审查", usr, "User prompt preserves source word");
    }

    private static void TestLocalizationAndDefaults()
    {
        var defaults = new AppSettings();
        Assert.Equal(AppThemeMode.System, defaults.ThemeMode, "Default theme mode follows system");
        Assert.Equal(7, LanguageCodeExtensions.SupportedTargetLanguages.Length, "7 supported languages");

        foreach (LanguageCode lang in LanguageCodeExtensions.SupportedTargetLanguages)
        {
            foreach (string key in LocalizationService.RequiredKeys)
            {
                string val = LocalizationService.Get(lang, key);
                Assert.True(!string.IsNullOrWhiteSpace(val) && val != key,
                    $"Missing or empty localization for {lang}.{key}");
            }
        }
    }

    private static void TestUpdateService()
    {
        // 1. SemVer comparison
        Assert.Equal(0, UpdateService.CompareVersions("0.1.0", "v0.1.0"), "Equal versions with v prefix");
        Assert.True(UpdateService.CompareVersions("0.1.0", "v0.2.0") < 0, "0.1.0 < v0.2.0");
        Assert.True(UpdateService.CompareVersions("0.10.0", "v0.2.0") > 0, "0.10.0 > v0.2.0");
        Assert.True(UpdateService.CompareVersions("0.2.0-beta.1", "v0.2.0") < 0, "prerelease < stable");
        Assert.Equal(0, UpdateService.CompareVersions("0.1.0+abc123", "v0.1.0"), "build metadata ignored");

        // 2. GitHub Release JSON parsing & asset selection
        const string releaseJson = """
            {
              "tag_name": "v0.2.0",
              "name": "SideButtonTranslate v0.2.0",
              "body": "- Added auto-updater\n- Bug fixes",
              "html_url": "https://github.com/duguiyu07/side-button-translate/releases/tag/v0.2.0",
              "published_at": "2026-12-18T10:00:00Z",
              "assets": [
                {
                  "name": "SHA256SUMS.txt",
                  "browser_download_url": "https://example.com/SHA256SUMS.txt",
                  "size": 128
                },
                {
                  "name": "SideButtonTranslate-v0.2.0-win-x64.exe",
                  "browser_download_url": "https://example.com/app.exe",
                  "size": 1000
                },
                {
                  "name": "SideButtonTranslate-v0.2.0-win-x64.zip",
                  "browser_download_url": "https://example.com/app.zip",
                  "size": 900,
                  "digest": "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"
                }
              ]
            }
            """;

        UpdateCheckResult parsed = UpdateService.ParseReleaseJson(releaseJson, "0.1.0", Architecture.X64, isSelfContained: false);
        Assert.True(parsed.IsUpdateAvailable, "0.1.0 -> v0.2.0 is available");
        Assert.Equal("0.2.0", parsed.LatestVersion, "Normalized latest version");
        Assert.NotNull(parsed.Asset, "Asset selected");
        Assert.Equal("SideButtonTranslate-v0.2.0-win-x64.zip", parsed.Asset!.Name, "Zip preferred over raw exe");
        Assert.Equal("https://example.com/SHA256SUMS.txt", parsed.Sha256SumsUrl, "SHA256SUMS.txt detected");
        Assert.Equal(
            "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
            UpdateService.ExtractSha256FromDigest(parsed.Asset.Digest),
            "Digest sha256 extracted");

        const string noBinaryJson = """
            {
              "tag_name": "v0.2.0",
              "name": "v0.2.0",
              "body": "",
              "html_url": "https://example.com/release",
              "assets": [
                { "name": "notes.txt", "browser_download_url": "https://example.com/notes.txt", "size": 12 }
              ]
            }
            """;
        UpdateCheckResult noAssetParsed = UpdateService.ParseReleaseJson(noBinaryJson, "0.1.0", Architecture.X64);
        Assert.True(noAssetParsed.IsUpdateAvailable, "Update flag still true without binary asset");
        Assert.Null(noAssetParsed.Asset, "Non-binary assets ignored");

        // 3. SHA256SUMS parsing & file hash verification
        string tempRoot = Path.Combine(Path.GetTempPath(), $"sbt_update_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            string sampleFile = Path.Combine(tempRoot, "payload.bin");
            byte[] payloadBytes = Encoding.UTF8.GetBytes("side-button-translate-test-payload");
            File.WriteAllBytes(sampleFile, payloadBytes);
            string expectedHex = Convert.ToHexString(SHA256.HashData(payloadBytes)).ToLowerInvariant();

            string sumsContent = $"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  other.zip\n{expectedHex}  dist/SideButtonTranslate-v0.2.0-win-x64.zip\n";
            Assert.Equal(
                expectedHex,
                UpdateService.ParseSha256Sums(sumsContent, "SideButtonTranslate-v0.2.0-win-x64.zip"),
                "SHA256SUMS line parsed");
            Assert.True(UpdateService.VerifyFileSha256(sampleFile, expectedHex), "Valid SHA256 passes");
            Assert.True(!UpdateService.VerifyFileSha256(sampleFile, new string('0', 64)), "Wrong SHA256 fails");

            // 4. Safe zip extraction (flat & nested) + Zip Slip rejection
            string flatZip = Path.Combine(tempRoot, "flat.zip");
            using (ZipArchive z = ZipFile.Open(flatZip, ZipArchiveMode.Create))
            {
                ZipArchiveEntry e = z.CreateEntry("SideButtonTranslate.exe");
                using var w = new StreamWriter(e.Open());
                w.Write("exe-stub");
            }
            string flatExtract = Path.Combine(tempRoot, "flat_out");
            UpdateService.ExtractZipSafely(flatZip, flatExtract);
            Assert.Equal(flatExtract, UpdateService.FindPayloadDirectory(flatExtract, "SideButtonTranslate.exe"), "Flat zip payload located");

            string nestedZip = Path.Combine(tempRoot, "nested.zip");
            using (ZipArchive z = ZipFile.Open(nestedZip, ZipArchiveMode.Create))
            {
                ZipArchiveEntry e = z.CreateEntry("app/SideButtonTranslate.exe");
                using var w = new StreamWriter(e.Open());
                w.Write("exe-stub");
            }
            string nestedExtract = Path.Combine(tempRoot, "nested_out");
            UpdateService.ExtractZipSafely(nestedZip, nestedExtract);
            Assert.Equal(Path.Combine(nestedExtract, "app"), UpdateService.FindPayloadDirectory(nestedExtract, "SideButtonTranslate.exe"), "Nested zip payload located");

            string evilZip = Path.Combine(tempRoot, "evil.zip");
            using (ZipArchive z = ZipFile.Open(evilZip, ZipArchiveMode.Create))
            {
                ZipArchiveEntry e = z.CreateEntry("../evil.txt");
                using var w = new StreamWriter(e.Open());
                w.Write("bad");
            }
            bool zipSlipBlocked = false;
            try
            {
                UpdateService.ExtractZipSafely(evilZip, Path.Combine(tempRoot, "evil_out"));
            }
            catch (InvalidDataException)
            {
                zipSlipBlocked = true;
            }
            Assert.True(zipSlipBlocked, "Zip Slip entry rejected");

            // 5. PowerShell script escaping
            var prepared = new PreparedUpdate("0.2.0", @"C:\Apps\O'Connor\staging\extracted", @"C:\Apps\O'Connor\staging", false, null);
            string script = UpdateService.BuildUpdateScript(1234, prepared, @"C:\Apps\O'Connor", "SideButtonTranslate.exe", "0.1.0");
            Assert.True(script.Contains("O''Connor", StringComparison.Ordinal), "Single quotes escaped in PowerShell script");
            Assert.True(script.Contains("--updated-from", StringComparison.Ordinal), "Updated-from flag present");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }
}
