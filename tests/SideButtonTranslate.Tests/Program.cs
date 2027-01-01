using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using SideButtonTranslate.Models;
using SideButtonTranslate.Native;
using SideButtonTranslate.Services;
using SideButtonTranslate.Views;
using Drawing = System.Drawing;
using Drawing2D = System.Drawing.Drawing2D;
using Imaging = System.Drawing.Imaging;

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
            ("UpdateServiceTests.VersionParsingAssetsAndSafety", TestUpdateService),
            ("LocalDictionaryManagerTests.ImportLookupAndRemove", TestLocalDictionaryManager),
            ("PresetDictionaryTests.ParsersPairRoutingAndLanguagePrompt", TestPresetDictionaries),
            ("ForegroundAppGuardTests.NormalizationTerminalsFullscreenAndBlacklist", TestForegroundAppGuard),
            ("HotkeyBindingTests.ValidationFormattingAndSettingsClone", TestHotkeyBinding),
            ("SideButtonGestureTests.ClickDragThresholdAndCancel", TestSideButtonGestureTracker),
            ("WindowsOcrTests.CjkNormalizationAndLiveBitmapRecognition", TestWindowsOcr),
            ("TranslationStreamOrderingTests.OrderingAndCancellation", TestTranslationStreamOrdering),
            ("PinnedTranslationTests.OpacityBoundsOriginalFormatAndSourceText", TestPinnedTranslationHelpers),
            ("LatexMathParserTests.ParseFormulasAndEdgeCases", TestLatexMathParser),
            ("MarkdownAndSynonymParserTests.BlocksInlinesCurrencyAndSynonyms", TestMarkdownAndSynonymParser),
            ("RichDocumentBuilderTests.FlowDocumentAndMathVisualBuildOnSta", TestRichDocumentBuilderOnSta)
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
        Assert.True(sys.Contains("- **<word>**"), "Synonym prompt enforces bold word + tag compact bullet format");
        Assert.Equal("审查", usr, "User prompt preserves source word");
        Assert.True(!sys.Contains("OCR", StringComparison.OrdinalIgnoreCase), "Non-OCR synonym prompt omits OCR note");

        // Sentence translation preserves Markdown & LaTeX
        var normSentPlan = new TranslationPlan("Consider $E = mc^2$.", LanguageCode.En, LanguageCode.ZhHans, QueryMode.SentenceLlmTranslation);
        var (normSentSys, _) = LlmTranslationService.BuildPrompts(normSentPlan, settings);
        Assert.True(normSentSys.Contains("LaTeX", StringComparison.OrdinalIgnoreCase) && normSentSys.Contains("Markdown", StringComparison.OrdinalIgnoreCase),
            "Sentence prompt instructs preserving Markdown and LaTeX formulas");

        // AI OCR error correction prompt rules
        var (synOcrSys, _) = LlmTranslationService.BuildPrompts(synPlan, settings, isFromOcr: true);
        Assert.True(synOcrSys.Contains("OCR", StringComparison.OrdinalIgnoreCase), "OCR synonym prompt includes OCR correction note");

        var sentPlan = new TranslationPlan("He11o wor1d", LanguageCode.En, LanguageCode.ZhHans, QueryMode.SentenceLlmTranslation);
        var (sentOcrSys, _) = LlmTranslationService.BuildPrompts(sentPlan, settings, isFromOcr: true);
        Assert.True(sentOcrSys.Contains("OCR", StringComparison.OrdinalIgnoreCase), "OCR sentence prompt includes OCR correction instruction");

        var dictPlan = new TranslationPlan("scrut1ny", LanguageCode.En, LanguageCode.ZhHans, QueryMode.SecondLanguageWordDict);
        var (dictOcrSys, _) = LlmTranslationService.BuildPrompts(dictPlan, settings, isFromOcr: true);
        Assert.True(dictOcrSys.Contains("OCR", StringComparison.OrdinalIgnoreCase), "OCR dict prompt includes OCR correction instruction");

        var noAiSettings = new AppSettings
        {
            MyLanguage = LanguageCode.ZhHans,
            SecondLanguage = LanguageCode.En,
            EnableOcrAiCorrection = false
        };
        var (sentNoOcrSys, _) = LlmTranslationService.BuildPrompts(sentPlan, noAiSettings, isFromOcr: true);
        Assert.True(!sentNoOcrSys.Contains("OCR", StringComparison.OrdinalIgnoreCase), "Disabled EnableOcrAiCorrection emits standard prompt");
        var (dictNoOcrSys, _) = LlmTranslationService.BuildPrompts(dictPlan, noAiSettings, isFromOcr: true);
        Assert.True(!dictNoOcrSys.Contains("OCR", StringComparison.OrdinalIgnoreCase), "Disabled EnableOcrAiCorrection omits OCR note for dict");
        var (synNoOcrSys, _) = LlmTranslationService.BuildPrompts(synPlan, noAiSettings, isFromOcr: true);
        Assert.True(!synNoOcrSys.Contains("OCR", StringComparison.OrdinalIgnoreCase), "Disabled EnableOcrAiCorrection omits OCR note for synonym");
    }

    private static void TestLocalizationAndDefaults()
    {
        var defaults = new AppSettings();
        Assert.Equal(AppThemeMode.System, defaults.ThemeMode, "Default theme mode follows system");
        Assert.True(!defaults.EnableDragOcr, "Default EnableDragOcr is false");
        Assert.True(defaults.SmartIntercept, "Default SmartIntercept is true");
        Assert.True(defaults.UseOfflineDictionary, "Default UseOfflineDictionary is true");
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

        Assert.Equal("扩展", LocalizationService.Get(LanguageCode.ZhHans, "Str_SectionExtensions"), "ZhHans Extensions tab text");
        Assert.Equal("应用并关闭", LocalizationService.Get(LanguageCode.ZhHans, "Str_ApplyAndClose"), "ZhHans ApplyAndClose text");
        Assert.Equal("Apply & Close", LocalizationService.Get(LanguageCode.En, "Str_ApplyAndClose"), "En ApplyAndClose text");
        Assert.Equal("好的", LocalizationService.Get(LanguageCode.ZhHans, "Str_DictPromptYes"), "ZhHans prompt Yes text");
        Assert.Equal("不要", LocalizationService.Get(LanguageCode.ZhHans, "Str_DictPromptNo"), "ZhHans prompt No text");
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

    private static void TestLocalDictionaryManager()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"sbt_dict_mgr_{Guid.NewGuid():N}");
        string dataDir = Path.Combine(tempRoot, "data");
        string inputDir = Path.Combine(tempRoot, "input");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(inputDir);

        try
        {
            using var service = new DictionaryService(dataDir);

            // 1. Import ECDICT-style CSV with quoted fields, escaped quotes, and \n
            string csvPath = Path.Combine(inputDir, "my_ecdict.csv");
            File.WriteAllText(
                csvPath,
                "word,phonetic,definition,translation\n" +
                "\"scrutiny\",\"ˈskruːtəni\",\"critical observation, \"\"close\"\" look\",\"n. 仔细检查\\n审查\"\n" +
                "run,rʌn,move quickly,v. 跑；运行\n",
                Encoding.UTF8);

            var csvInfo = service.ImportDictionaryAsync(csvPath).GetAwaiter().GetResult();
            Assert.Equal("my_ecdict", csvInfo.Name, "CSV dictionary name");
            Assert.Equal(2, csvInfo.EntryCount, "CSV entry count");

            var hitScrutiny = service.LookupAsync("scrutiny", LanguageCode.En, LanguageCode.ZhHans, useOfflineDict: true, CancellationToken.None).GetAwaiter().GetResult();
            Assert.NotNull(hitScrutiny, "CSV lookup hit");
            Assert.True(hitScrutiny!.Definition.Contains("仔细检查\n审查"), "CSV unescaped newline definition");
            Assert.Equal("/ˈskruːtəni/", hitScrutiny.Phonetic, "CSV phonetic normalized");
            Assert.Equal("my_ecdict", hitScrutiny.SourceName, "SourceName matches dictionary name");

            var hitRunning = service.LookupAsync("running", LanguageCode.En, LanguageCode.ZhHans, useOfflineDict: true, CancellationToken.None).GetAwaiter().GetResult();
            Assert.NotNull(hitRunning, "CSV lemma lookup running -> run");
            Assert.Equal("run", hitRunning!.Headword, "Lemma headword is run");

            // 2. Import CC-CEDICT .txt.gz (Simplified & Traditional Chinese lookups)
            string cedictGzPath = Path.Combine(inputDir, "cedict.txt.gz");
            using (var fs = File.Create(cedictGzPath))
            using (var gz = new GZipStream(fs, CompressionLevel.Fastest))
            using (var sw = new StreamWriter(gz, Encoding.UTF8))
            {
                sw.WriteLine("# comment line");
                sw.WriteLine("審查 审查 [shen3 cha2] /to examine/to inspect/");
            }

            var cedictInfo = service.ImportDictionaryAsync(cedictGzPath).GetAwaiter().GetResult();
            Assert.Equal("cedict", cedictInfo.Name, "CEDICT name strips .txt.gz");
            Assert.Equal(2, cedictInfo.EntryCount, "CEDICT adds both simp and trad entries");

            var hitZhSimp = service.LookupAsync("审查", LanguageCode.ZhHans, LanguageCode.En, useOfflineDict: true, CancellationToken.None).GetAwaiter().GetResult();
            Assert.NotNull(hitZhSimp, "CEDICT simplified lookup");
            Assert.True(hitZhSimp!.Definition.Contains("to examine; to inspect"), "CEDICT formatted defs");

            var hitZhTrad = service.LookupAsync("審查", LanguageCode.ZhHant, LanguageCode.En, useOfflineDict: true, CancellationToken.None).GetAwaiter().GetResult();
            Assert.NotNull(hitZhTrad, "CEDICT traditional lookup");
            Assert.Equal("[shen3 cha2]", hitZhTrad!.Phonetic, "CEDICT pinyin phonetic");

            // 3. Import JSON (French) and TSV (Japanese)
            string frJsonPath = Path.Combine(inputDir, "french_basic.json");
            File.WriteAllText(
                frJsonPath,
                "{\"Bonjour\": \"你好；早上好\"}",
                Encoding.UTF8);
            var frInfo = service.ImportDictionaryAsync(frJsonPath).GetAwaiter().GetResult();
            Assert.Equal(1, frInfo.EntryCount, "French JSON entry count");

            var hitFr = service.LookupAsync("bonjour", LanguageCode.Fr, LanguageCode.ZhHans, useOfflineDict: true, CancellationToken.None).GetAwaiter().GetResult();
            Assert.NotNull(hitFr, "French lowercase lookup");
            Assert.True(hitFr!.Definition.Contains("你好"), "French definition returned");

            string jaTsvPath = Path.Combine(inputDir, "ja_mini.tsv");
            File.WriteAllText(jaTsvPath, "食べる\tたべる\tv. 吃\n", Encoding.UTF8);
            var jaInfo = service.ImportDictionaryAsync(jaTsvPath).GetAwaiter().GetResult();
            Assert.Equal(1, jaInfo.EntryCount, "Japanese TSV entry count");

            var hitJa = service.LookupAsync("食べる", LanguageCode.Ja, LanguageCode.ZhHans, useOfflineDict: true, CancellationToken.None).GetAwaiter().GetResult();
            Assert.NotNull(hitJa, "Japanese lookup");
            Assert.Equal("/たべる/", hitJa!.Phonetic, "Japanese reading phonetic");

            // 4. Import .bin directly, duplicate filename disambiguation, and reject corrupt .bin
            string sourceBin = Path.Combine(inputDir, "my_ecdict.bin");
            BinaryDictionaryIndex.Build(
                sourceBin,
                [("en:audit", "audit", "/ˈɔːdɪt/", "n. 审计", null)]);
            var binInfo = service.ImportDictionaryAsync(sourceBin).GetAwaiter().GetResult();
            Assert.Equal("my_ecdict_2", binInfo.Name, "Duplicate name auto-disambiguated");
            Assert.Equal(1, binInfo.EntryCount, "Direct bin entry count");

            string corruptBin = Path.Combine(inputDir, "bad.bin");
            File.WriteAllText(corruptBin, "NOT_A_DICT", Encoding.UTF8);
            bool rejected = false;
            try
            {
                _ = service.ImportDictionaryAsync(corruptBin).GetAwaiter().GetResult();
            }
            catch (InvalidDataException)
            {
                rejected = true;
            }
            Assert.True(rejected, "Corrupt .bin rejected with InvalidDataException");

            // 5. Remove dictionary releases file handle, deletes file, keeps other dictionaries active
            Assert.True(File.Exists(csvInfo.FilePath), "CSV bin file exists before delete");
            bool removed = service.RemoveDictionary(csvInfo.FilePath);
            Assert.True(removed, "RemoveDictionary returned true");
            Assert.True(!File.Exists(csvInfo.FilePath), "Deleted dictionary file removed from disk");

            var stillThere = service.LookupAsync("audit", LanguageCode.En, LanguageCode.ZhHans, useOfflineDict: true, CancellationToken.None).GetAwaiter().GetResult();
            Assert.NotNull(stillThere, "Other dictionary remains active after deletion");

            var remaining = service.GetLocalDictionaries();
            Assert.Equal(4, remaining.Count, "Remaining dictionary count matches");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static void TestPresetDictionaries()
    {
        // 1. Catalog integrity
        Assert.Equal(7, PresetDictionaryCatalog.All.Count, "7 verified preset dictionaries");
        Assert.NotNull(PresetDictionaryCatalog.FindById("ecdict-en-zh"), "ecdict preset exists");
        Assert.NotNull(PresetDictionaryCatalog.FindByFileName("wiktionary-de-en.bin"), "de-en preset lookup by file");

        // 2. Test all 5 streaming parsers
        // (a) ECDICT CSV
        string ecdictCsv =
            "word,phonetic,definition,translation\n" +
            "hello world,həˈləʊ wɜːld,greeting phrase,你好世界\n" +
            "scrutiny,ˈskruːtəni,critical observation,n. 仔细检查\\n审查\n" +
            "run,rʌn,move fast,v. 跑\n";
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(ecdictCsv)))
        {
            var enEntries = PresetDictionaryService.ParseEcdictCsv(ms, CancellationToken.None);
            Assert.Equal(2, enEntries.Count, "ECDICT skips multi-word phrases");
            Assert.Equal("en->zh:scrutiny", enEntries[0].PrefixedKey, "ECDICT target-aware key");
            Assert.Equal("/ˈskruːtəni/", enEntries[0].Phonetic, "ECDICT phonetic normalized");
            Assert.True(enEntries[0].Definition.Contains("仔细检查\n审查"), "ECDICT unescapes newlines");
        }

        // (b) CC-CEDICT .txt.gz
        using (var gzMs = new MemoryStream())
        {
            using (var gz = new GZipStream(gzMs, CompressionLevel.Fastest, leaveOpen: true))
            using (var sw = new StreamWriter(gz, Encoding.UTF8))
            {
                sw.WriteLine("# comment");
                sw.WriteLine("審查 审查 [shen3 cha2] /to examine/to inspect/");
            }
            gzMs.Position = 0;
            var zhEntries = PresetDictionaryService.ParseCedictGz(gzMs, CancellationToken.None);
            Assert.Equal(2, zhEntries.Count, "CEDICT emits simp and trad");
            Assert.Equal("zh->en:审查", zhEntries[0].PrefixedKey, "CEDICT simp target-aware key");
            Assert.Equal("zh->en:審查", zhEntries[1].PrefixedKey, "CEDICT trad target-aware key");
        }

        // (c) JMdict JSON ZIP
        using (var zipMs = new MemoryStream())
        {
            using (var archive = new ZipArchive(zipMs, ZipArchiveMode.Create, leaveOpen: true))
            {
                var entry = archive.CreateEntry("jmdict-eng-common.json");
                using var sw = new StreamWriter(entry.Open(), Encoding.UTF8);
                sw.Write("""
                    {
                      "words": [
                        {
                          "id": "1358280",
                          "kanji": [{ "text": "食べる", "common": true }],
                          "kana": [{ "text": "たべる", "common": true }],
                          "sense": [
                            {
                              "partOfSpeech": ["v1"],
                              "gloss": [{ "lang": "eng", "text": "to eat" }]
                            }
                          ]
                        }
                      ]
                    }
                    """);
            }
            zipMs.Position = 0;
            var jaEntries = PresetDictionaryService.ParseJmdictJsonZip(zipMs, CancellationToken.None);
            Assert.Equal(2, jaEntries.Count, "JMdict emits kanji and kana keys");
            Assert.Equal("ja->en:食べる", jaEntries[0].PrefixedKey, "JMdict kanji key");
            Assert.Equal("[たべる]", jaEntries[0].Phonetic, "JMdict reading phonetic");
            Assert.Equal("(v1) to eat", jaEntries[0].Definition, "JMdict formatted sense");
        }

        // (d) Compact Wiktionary JSONL
        string wikJsonl =
            "{\"\":\"123\",\"p\":[\"num\"],\"d\":[\"number\"]}\n" +
            "{\"\":\"Überraschung\",\"p\":[\"noun\"],\"d\":[\"surprise\",\"astonishment\"],\"i\":\"/yːbɐˈʁaʃʊŋ/\"}\n" +
            "{\"\":\"guten Tag\",\"p\":[\"phrase\"],\"d\":[\"hello\"]}\n" +
            "{not valid json\n";
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(wikJsonl)))
        {
            var deEntries = PresetDictionaryService.ParseCompactWiktionaryJsonl(ms, "de", "en", CancellationToken.None);
            Assert.Equal(1, deEntries.Count, "Wiktionary JSONL skips non-letter, multi-word, and malformed lines");
            Assert.Equal("de->en:überraschung", deEntries[0].PrefixedKey, "Wiktionary lowercase Latin key");
            Assert.Equal("/yːbɐˈʁaʃʊŋ/", deEntries[0].Phonetic, "Wiktionary IPA phonetic");
            Assert.True(deEntries[0].Definition.StartsWith("(noun) surprise\nastonishment"), "Wiktionary formatted defs");
        }

        // (e) FreeDict TEI XML (including back-to-back <entry> elements with no whitespace)
        string teiXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <TEI xmlns="http://www.tei-c.org/ns/1.0">
              <text><body>
                <entry><form><orth>book</orth><pron>bʊk</pron></form><gramGrp><pos>n</pos></gramGrp><sense><cit type="trans"><quote>livre</quote></cit></sense></entry><entry><form><orth>cat</orth></form><sense><def>chat</def></sense></entry>
                <entry><form><orth>ice cream</orth></form><sense><cit type="trans"><quote>glace</quote></cit></sense></entry>
              </body></text>
            </TEI>
            """;
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(teiXml)))
        {
            var frEntries = PresetDictionaryService.ParseFreeDictTeiXml(ms, "en", "fr", CancellationToken.None);
            Assert.Equal(2, frEntries.Count, "FreeDict reads back-to-back entries and skips phrases");
            Assert.Equal("en->fr:book", frEntries[0].PrefixedKey, "FreeDict first entry key");
            Assert.Equal("/bʊk/", frEntries[0].Phonetic, "FreeDict phonetic normalized");
            Assert.Equal("(n) livre", frEntries[0].Definition, "FreeDict cit/trans definition");
            Assert.Equal("en->fr:cat", frEntries[1].PrefixedKey, "FreeDict second back-to-back entry not skipped");
            Assert.Equal("chat", frEntries[1].Definition, "FreeDict def fallback");
        }

        // 3. Target-aware routing across multiple installed preset files
        string tempRoot = Path.Combine(Path.GetTempPath(), $"sbt_preset_test_{Guid.NewGuid():N}");
        string dictsDir = Path.Combine(tempRoot, "dictionaries");
        Directory.CreateDirectory(dictsDir);
        try
        {
            BinaryDictionaryIndex.Build(
                Path.Combine(dictsDir, "ecdict-en-zh.bin"),
                [("en->zh:book", "book", "/bʊk/", "n. 书", "a written work")]);
            BinaryDictionaryIndex.Build(
                Path.Combine(dictsDir, "freedict-en-fr.bin"),
                [("en->fr:book", "book", "/bʊk/", "(n) livre", null)]);
            BinaryDictionaryIndex.Build(
                Path.Combine(dictsDir, "jmdict-ja-en.bin"),
                [("ja->en:食べる", "食べる", "[たべる]", "(v1) to eat", null)]);

            using var svc = new DictionaryService(tempRoot);
            Assert.True(svc.IsPresetInstalled("ecdict-en-zh"), "IsPresetInstalled detects ecdict");
            Assert.True(!svc.IsPresetInstalled("wiktionary-de-en"), "IsPresetInstalled false for missing de-en");

            // Exact pair en->fr wins over en->zh
            var enFrHit = svc.LookupAsync("book", LanguageCode.En, LanguageCode.Fr, true, CancellationToken.None).GetAwaiter().GetResult();
            Assert.NotNull(enFrHit, "en->fr exact hit");
            Assert.Equal("(n) livre", enFrHit!.Definition, "en->fr returns French instead of Chinese");

            // English def fallback when querying en->de (no en->de installed)
            var enDeFallback = svc.LookupAsync("book", LanguageCode.En, LanguageCode.De, true, CancellationToken.None).GetAwaiter().GetResult();
            Assert.NotNull(enDeFallback, "en->de falls back to ECDICT English definition");
            Assert.Equal("a written work", enDeFallback!.Definition, "Does NOT leak Chinese definition into En->De");

            // ja->zh falls back to ja->en
            var jaZhFallback = svc.LookupAsync("食べる", LanguageCode.Ja, LanguageCode.ZhHans, true, CancellationToken.None).GetAwaiter().GetResult();
            Assert.NotNull(jaZhFallback, "ja->zh falls back to ja->en");
            Assert.Equal("(v1) to eat", jaZhFallback!.Definition, "ja->en serves ja->zh offline fallback");

            // 4. Language change recommendation logic
            var recJa = PresetDictionaryCatalog.FindRecommendationForLanguageChange(
                LanguageCode.ZhHans, LanguageCode.En,
                LanguageCode.ZhHans, LanguageCode.Ja,
                _ => false);
            Assert.NotNull(recJa, "Switching second lang to Ja recommends preset");
            Assert.Equal(LanguageCode.Ja, recJa!.Value.NewLanguage, "Recommended language is Ja");
            Assert.Equal("jmdict-ja-en", recJa.Value.Preset.Id, "Recommended preset is jmdict-ja-en");

            var recEnZh = PresetDictionaryCatalog.FindRecommendationForLanguageChange(
                LanguageCode.ZhHans, LanguageCode.En,
                LanguageCode.En, LanguageCode.ZhHans,
                _ => false);
            Assert.NotNull(recEnZh, "Auto-swap to En/ZhHans recommends preset");
            Assert.Equal("cedict-zh-en", recEnZh!.Value.Preset.Id, "Recommended preset is cedict-zh-en");

            var recFrEn = PresetDictionaryCatalog.FindRecommendationForLanguageChange(
                LanguageCode.ZhHans, LanguageCode.En,
                LanguageCode.Fr, LanguageCode.En,
                _ => false);
            Assert.NotNull(recFrEn, "Switching my lang to Fr with second En recommends preset");
            Assert.Equal(LanguageCode.Fr, recFrEn!.Value.NewLanguage, "New language is Fr");
            Assert.Equal("freedict-en-fr", recFrEn.Value.Preset.Id, "Exact pair en->fr chosen for Fr/En");

            var recDeEn = PresetDictionaryCatalog.FindRecommendationForLanguageChange(
                LanguageCode.ZhHans, LanguageCode.En,
                LanguageCode.De, LanguageCode.En,
                _ => false);
            Assert.NotNull(recDeEn, "Switching my lang to De with second En recommends preset");
            Assert.Equal("wiktionary-de-en", recDeEn!.Value.Preset.Id, "Fallback primary de-en chosen for De/En");

            var recZhVariant = PresetDictionaryCatalog.FindRecommendationForLanguageChange(
                LanguageCode.ZhHans, LanguageCode.En,
                LanguageCode.ZhHant, LanguageCode.En,
                _ => false);
            Assert.Null(recZhVariant, "ZhHans -> ZhHant does not prompt");

            var recInstalled = PresetDictionaryCatalog.FindRecommendationForLanguageChange(
                LanguageCode.ZhHans, LanguageCode.En,
                LanguageCode.ZhHans, LanguageCode.Ja,
                id => id == "jmdict-ja-en");
            Assert.Null(recInstalled, "Already installed preset does not prompt");

            var recUnchanged = PresetDictionaryCatalog.FindRecommendationForLanguageChange(
                LanguageCode.ZhHans, LanguageCode.En,
                LanguageCode.ZhHans, LanguageCode.En,
                _ => false);
            Assert.Null(recUnchanged, "Unchanged language does not prompt");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static void TestForegroundAppGuard()
    {
        // Normalization
        Assert.Equal("windowsterminal", ForegroundAppGuard.NormalizeProcessName("WindowsTerminal.exe"), "Strips .exe and lowercases");
        Assert.Equal("notepad", ForegroundAppGuard.NormalizeProcessName(@"C:\Windows\System32\notepad.EXE"), "Strips path and uppercase .EXE");
        Assert.Equal("my-game", ForegroundAppGuard.NormalizeProcessName("  \"my-game.exe\"  "), "Trims quotes and whitespace");
        Assert.Equal("", ForegroundAppGuard.NormalizeProcessName("   "), "Whitespace normalizes to empty");

        var settings = new AppSettings
        {
            EnableAppExclusions = true,
            ProtectTerminals = true,
            AutoPauseInFullscreen = true,
            ExcludedProcesses = ["Photoshop.exe", "cs2"]
        };

        Assert.True(ForegroundAppGuard.ShouldBypass("WindowsTerminal", isFullscreen: false, settings), "Terminal bypassed when ProtectTerminals=true");
        Assert.True(ForegroundAppGuard.ShouldBypass("pwsh.exe", isFullscreen: false, settings), "PowerShell 7 bypassed");
        Assert.True(ForegroundAppGuard.ShouldBypass("cmd", isFullscreen: false, settings), "cmd bypassed");
        Assert.True(ForegroundAppGuard.ShouldBypass("mintty", isFullscreen: false, settings), "Git Bash mintty bypassed");

        Assert.True(ForegroundAppGuard.ShouldBypass("photoshop", isFullscreen: false, settings), "Custom blacklist match case-insensitive");
        Assert.True(ForegroundAppGuard.ShouldBypass("CS2.exe", isFullscreen: false, settings), "Custom blacklist match strips .exe");
        Assert.True(!ForegroundAppGuard.ShouldBypass("chrome", isFullscreen: false, settings), "Non-excluded windowed app allowed");

        Assert.True(ForegroundAppGuard.ShouldBypass("chrome", isFullscreen: true, settings), "Fullscreen app paused when AutoPauseInFullscreen=true");
        Assert.True(!ForegroundAppGuard.ShouldBypass("SideButtonTranslate", isFullscreen: true, settings), "Self process is never bypassed");

        // Disabled flags
        settings.ProtectTerminals = false;
        Assert.True(!ForegroundAppGuard.ShouldBypass("WindowsTerminal", isFullscreen: false, settings), "Terminal allowed when ProtectTerminals=false");

        settings.AutoPauseInFullscreen = false;
        Assert.True(!ForegroundAppGuard.ShouldBypass("chrome", isFullscreen: true, settings), "Fullscreen allowed when AutoPauseInFullscreen=false");

        settings.EnableAppExclusions = false;
        Assert.True(!ForegroundAppGuard.ShouldBypass("photoshop", isFullscreen: false, settings), "Master switch off allows blacklisted app");
    }

    private static void TestHotkeyBinding()
    {
        Assert.True(HotkeyBinding.IsValid(HotkeyBinding.ModControl | HotkeyBinding.ModAlt, 0x54), "Ctrl+Alt+T is valid");
        Assert.True(HotkeyBinding.IsValid(HotkeyBinding.ModAlt, 0x51), "Alt+Q is valid");
        Assert.True(HotkeyBinding.IsValid(0, 0x77), "F8 without modifier is valid");
        Assert.True(!HotkeyBinding.IsValid(0, 0x54), "Bare letter T without modifier is invalid");
        Assert.True(!HotkeyBinding.IsValid(HotkeyBinding.ModControl, 0x11), "Modifier-only Ctrl is invalid");
        Assert.True(!HotkeyBinding.IsValid(HotkeyBinding.ModControl, 0x1B), "Esc hotkey is invalid");
        Assert.True(!HotkeyBinding.IsValid(HotkeyBinding.ModControl, 0), "Zero vkCode is invalid");

        Assert.Equal("Ctrl + Alt + T", HotkeyBinding.FormatDisplay(HotkeyBinding.ModControl | HotkeyBinding.ModAlt, 0x54), "Formats Ctrl + Alt + T");
        Assert.Equal("Alt + Q", HotkeyBinding.FormatDisplay(HotkeyBinding.ModAlt, 0x51), "Formats Alt + Q");
        Assert.Equal("Ctrl + Shift + F8", HotkeyBinding.FormatDisplay(HotkeyBinding.ModControl | HotkeyBinding.ModShift, 0x77), "Formats Ctrl + Shift + F8");

        var original = new AppSettings
        {
            ExcludedProcesses = ["code", "obsidian"],
            EnableHotkey = true,
            HotkeyModifiers = HotkeyBinding.ModAlt,
            HotkeyKey = 0x51,
            EnableDragOcr = true,
            DragOcrSensitivity = DragOcrSensitivity.VeryLow,
            OcrLanguageTag = "en-US",
            SmartIntercept = false,
            UseOfflineDictionary = false
        };
        var defaults = new AppSettings();
        Assert.Equal(DragOcrSensitivity.Medium, defaults.DragOcrSensitivity, "Default DragOcrSensitivity is Medium");
        Assert.True(!defaults.EnableDragOcr, "Default EnableDragOcr is false");
        Assert.True(defaults.EnableOcrAiCorrection, "Default EnableOcrAiCorrection is true");
        var clone = original.Clone();
        clone.ExcludedProcesses.Add("vlc");
        Assert.Equal(2, original.ExcludedProcesses.Count, "Clone makes defensive copy of ExcludedProcesses");
        Assert.Equal(3, clone.ExcludedProcesses.Count, "Mutating clone does not affect original");
        Assert.Equal(0x51u, clone.HotkeyKey, "HotkeyKey cloned");
        Assert.True(clone.EnableDragOcr, "EnableDragOcr cloned");
        Assert.Equal(DragOcrSensitivity.VeryLow, clone.DragOcrSensitivity, "DragOcrSensitivity cloned");
        Assert.Equal("en-US", clone.OcrLanguageTag, "OcrLanguageTag cloned");
        Assert.True(clone.EnableOcrAiCorrection, "EnableOcrAiCorrection cloned");
        Assert.True(clone.SmartIntercept, "Clone forces SmartIntercept=true");
        Assert.True(clone.UseOfflineDictionary, "Clone forces UseOfflineDictionary=true");

        original.EnableOcrAiCorrection = false;
        Assert.True(!original.Clone().EnableOcrAiCorrection, "EnableOcrAiCorrection=false preserved by Clone");

        string tempSettingsDir = Path.Combine(Path.GetTempPath(), $"sbt_settings_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempSettingsDir);
        try
        {
            File.WriteAllText(
                Path.Combine(tempSettingsDir, "settings.json"),
                """{"SmartIntercept":false,"UseOfflineDictionary":false,"EnableDragOcr":false,"EnableOcrAiCorrection":false}""",
                Encoding.UTF8);
            var settingsSvc = new SettingsService(tempSettingsDir);
            Assert.True(settingsSvc.Current.SmartIntercept, "Load forces SmartIntercept=true");
            Assert.True(settingsSvc.Current.UseOfflineDictionary, "Load forces UseOfflineDictionary=true");
            Assert.True(!settingsSvc.Current.EnableDragOcr, "Load preserves EnableDragOcr=false");
            Assert.True(!settingsSvc.Current.EnableOcrAiCorrection, "Load preserves EnableOcrAiCorrection=false");
        }
        finally
        {
            if (Directory.Exists(tempSettingsDir))
                Directory.Delete(tempSettingsDir, recursive: true);
        }
    }

    private static void TestSideButtonGestureTracker()
    {
        var tracker = new SideButtonGestureTracker();

        // 1. Default Medium (36px): 20px stays a click, 36px starts drag
        tracker.OnDown(100, 100);
        var tinyMove = tracker.OnMove(120, 100, dragOcrEnabled: true); // 20 < 36
        Assert.Equal(GestureMoveKind.None, tinyMove.Kind, "20px jitter stays a click at default Medium (36px)");
        var clickUp = tracker.OnUp(120, 100);
        Assert.Equal(GestureUpKind.Clicked, clickUp.Kind, "Up before default threshold emits Clicked");

        // 2. Drag past default threshold completes OCR drag
        tracker.OnDown(100, 100);
        var startMove = tracker.OnMove(136, 100, dragOcrEnabled: true); // 36 >= 36
        Assert.Equal(GestureMoveKind.DragStarted, startMove.Kind, "Movement >= 36px emits DragStarted");
        Assert.Equal(100, startMove.StartX, "StartX preserved");
        var contMove = tracker.OnMove(250, 180, dragOcrEnabled: true);
        Assert.Equal(GestureMoveKind.DragMoved, contMove.Kind, "Subsequent move emits DragMoved");
        var dragUp = tracker.OnUp(250, 180);
        Assert.Equal(GestureUpKind.DragCompleted, dragUp.Kind, "Up after drag emits DragCompleted");
        Assert.Equal(100, dragUp.StartX, "DragCompleted StartX matches");
        Assert.Equal(250, dragUp.EndX, "DragCompleted EndX matches");

        // 3. Cancelled drag suppresses completion and click
        tracker.OnDown(100, 100);
        Assert.Equal(GestureMoveKind.DragStarted, tracker.OnMove(150, 150, dragOcrEnabled: true).Kind, "Drag started before cancel");
        Assert.True(tracker.OnCancel(), "OnCancel returns true when dragging");
        Assert.Equal(GestureUpKind.Cancelled, tracker.OnUp(150, 150).Kind, "Up after cancel emits Cancelled");

        // 4. Drag OCR disabled always yields Clicked
        tracker.OnDown(100, 100);
        Assert.Equal(GestureMoveKind.None, tracker.OnMove(300, 300, dragOcrEnabled: false).Kind, "Drag ignored when disabled");
        Assert.Equal(GestureUpKind.Clicked, tracker.OnUp(300, 300).Kind, "Up yields Clicked when drag OCR disabled");

        // 5. All 4 sensitivity presets are strictly increasing and accurate at threshold-1 vs threshold
        DragOcrSensitivity[] levels =
        [
            DragOcrSensitivity.High,
            DragOcrSensitivity.Medium,
            DragOcrSensitivity.Low,
            DragOcrSensitivity.VeryLow
        ];
        int prevThreshold = 0;
        foreach (var level in levels)
        {
            int threshold = level.ToDragThresholdPx();
            Assert.True(threshold > prevThreshold, $"{level} threshold ({threshold}) > previous ({prevThreshold})");
            prevThreshold = threshold;

            tracker.OnDown(0, 0);
            Assert.Equal(GestureMoveKind.None, tracker.OnMove(threshold - 1, 0, true, threshold).Kind, $"{level}: {threshold - 1}px stays click");
            Assert.Equal(GestureMoveKind.DragStarted, tracker.OnMove(threshold, 0, true, threshold).Kind, $"{level}: {threshold}px starts drag");
            Assert.Equal(GestureUpKind.DragCompleted, tracker.OnUp(threshold, 0).Kind, $"{level}: drag completes");
        }
    }

    private static void TestWindowsOcr()
    {
        // CJK inner space compaction while keeping Latin spaces intact, plus hyphenated wrap rejoining
        string normalized = WindowsOcrService.NormalizeOcrLines([
            "你 好 世 界",
            "  ",
            "Hello   World",
            "日 本 語 テ ス ト",
            "transla-",
            "tion works"
        ]);
        Assert.Equal("你好世界\nHello   World\n日本語テスト\ntranslation works", normalized, "CJK spaces removed, Latin spaces preserved, hyphenated wrap joined");

        // Auto-language candidate scoring: native English beats hallucinated single CJK, genuine mixed CJK wins
        string pickedEn = WindowsOcrService.SelectBestAutoCandidate("He11o 一 world", "zh-Hans-CN", "Hello world", "en-US");
        Assert.Equal("Hello world", pickedEn, "Latin engine wins when CJK engine only emits isolated hallucinated CJK");

        string pickedMixed = WindowsOcrService.SelectBestAutoCandidate("你好世界 Hello World", "zh-Hans-CN", "Hello World", "en-US");
        Assert.Equal("你好世界 Hello World", pickedMixed, "CJK engine wins on genuine mixed Chinese+English");

        // Preprocessing checks: dark background detection, upscaling, and dark-mode inversion
        Assert.True(ScreenCaptureService.IsDarkBackground(Drawing.Color.FromArgb(30, 30, 30)), "Dark #1E1E1E detected");
        Assert.True(!ScreenCaptureService.IsDarkBackground(Drawing.Color.FromArgb(245, 245, 245)), "Light #F5F5F5 detected");

        using (var smallDark = new Drawing.Bitmap(360, 90, Imaging.PixelFormat.Format32bppPArgb))
        {
            using (var g = Drawing.Graphics.FromImage(smallDark))
            {
                g.Clear(Drawing.Color.FromArgb(30, 30, 30));
            }
            using var enhancedDark = ScreenCaptureService.PrepareEnhancedForOcr(smallDark, 2600);
            Assert.True(enhancedDark.Width > smallDark.Width && enhancedDark.Height > smallDark.Height, "Adaptive upscaling enlarges 360x90 bitmap");
            var corner = enhancedDark.GetPixel(2, 2);
            Assert.True(corner.R >= 220 && corner.G >= 220 && corner.B >= 220, $"Dark background inverted to light ({corner.R},{corner.G},{corner.B})");
        }

        // Live Windows native OCR smoke test
        var ocr = new WindowsOcrService();
        var available = ocr.GetAvailableLanguages();
        Assert.True(available.Count > 0, "At least one Windows OCR language pack is installed");
        Console.WriteLine($"  [INFO] OCR languages available: {string.Join(", ", available.Select(l => l.LanguageTag))}");

        using var bmp = new Drawing.Bitmap(460, 120, Imaging.PixelFormat.Format32bppPArgb);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.Clear(Drawing.Color.White);
            g.TextRenderingHint = Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.SmoothingMode = Drawing2D.SmoothingMode.AntiAlias;
            using var font = new Drawing.Font("Segoe UI", 36f, Drawing.FontStyle.Bold, Drawing.GraphicsUnit.Pixel);
            g.DrawString("Hello World", font, Drawing.Brushes.Black, new Drawing.PointF(24, 30));
        }

        var settings = new AppSettings
        {
            MyLanguage = LanguageCode.ZhHans,
            SecondLanguage = LanguageCode.En,
            OcrLanguageTag = "auto"
        };
        string recognized = ocr.RecognizeBitmapAsync(bmp, settings, CancellationToken.None).GetAwaiter().GetResult();
        Console.WriteLine($"  [INFO] OCR recognized: \"{recognized}\"");
        Assert.True(
            recognized.Contains("Hello", StringComparison.OrdinalIgnoreCase) &&
            recognized.Contains("World", StringComparison.OrdinalIgnoreCase),
            $"Live OCR should recognize 'Hello World', got '{recognized}'");

        // Live OCR test: dark-mode small text (14px white on #1E1E1E)
        using var darkSmallBmp = new Drawing.Bitmap(360, 90, Imaging.PixelFormat.Format32bppPArgb);
        using (var g = Drawing.Graphics.FromImage(darkSmallBmp))
        {
            g.Clear(Drawing.Color.FromArgb(30, 30, 30));
            g.TextRenderingHint = Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using var font = new Drawing.Font("Segoe UI", 14f, Drawing.FontStyle.Regular, Drawing.GraphicsUnit.Pixel);
            g.DrawString("Dark mode small text test", font, Drawing.Brushes.White, new Drawing.PointF(20, 32));
        }
        string darkRecognized = ocr.RecognizeBitmapAsync(darkSmallBmp, settings, CancellationToken.None).GetAwaiter().GetResult();
        Console.WriteLine($"  [INFO] OCR dark small recognized: \"{darkRecognized}\"");
        Assert.True(
            darkRecognized.Contains("Dark", StringComparison.OrdinalIgnoreCase) &&
            darkRecognized.Contains("text", StringComparison.OrdinalIgnoreCase),
            $"Live OCR should recognize dark-mode small text, got '{darkRecognized}'");

        // Live OCR test: light-mode small text (14px dark on #FFFFFF)
        using var lightSmallBmp = new Drawing.Bitmap(360, 90, Imaging.PixelFormat.Format32bppPArgb);
        using (var g = Drawing.Graphics.FromImage(lightSmallBmp))
        {
            g.Clear(Drawing.Color.White);
            g.TextRenderingHint = Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using var font = new Drawing.Font("Segoe UI", 14f, Drawing.FontStyle.Regular, Drawing.GraphicsUnit.Pixel);
            g.DrawString("Light mode small text test", font, Drawing.Brushes.Black, new Drawing.PointF(20, 32));
        }
        string lightRecognized = ocr.RecognizeBitmapAsync(lightSmallBmp, settings, CancellationToken.None).GetAwaiter().GetResult();
        Console.WriteLine($"  [INFO] OCR light small recognized: \"{lightRecognized}\"");
        Assert.True(
            lightRecognized.Contains("Light", StringComparison.OrdinalIgnoreCase) &&
            lightRecognized.Contains("text", StringComparison.OrdinalIgnoreCase),
            $"Live OCR should recognize light-mode small text, got '{lightRecognized}'");
    }

    private static void TestTranslationStreamOrdering()
    {
        // 1. Delayed/out-of-order partial update must NEVER overwrite finalized result (FIFO & inverted)
        foreach (bool invertedOrder in new[] { false, true })
        {
            var queue = new List<Action>();
            var published = new List<TranslationUpdate>();
            long clock = 100;
            var gate = new TranslationUpdateGate(35, a => queue.Add(a), u => published.Add(u), () => clock);

            long req1 = gate.BeginRequest();
            gate.PublishThrottled(req1, new TranslationUpdate(true, false, false, null, null, "威尔能"));
            clock += 10;
            gate.PublishThrottled(req1, new TranslationUpdate(true, false, false, null, null, "威尔能发现"));
            gate.PublishImmediate(req1, new TranslationUpdate(false, false, false, null, null, "威尔能发现玛丽。"));

            if (invertedOrder)
            {
                for (int i = queue.Count - 1; i >= 0; i--)
                    queue[i]();
            }
            else
            {
                foreach (var action in queue)
                    action();
            }

            Assert.Equal(1, published.Count, $"Only finalized update published (inverted={invertedOrder})");
            Assert.Equal("威尔能发现玛丽。", published[^1].BodyText, $"Final text preserved (inverted={invertedOrder})");
        }

        // 2. Request generation isolation: stale request 1 updates dropped after request 2 or cancel
        {
            var queue = new List<Action>();
            var published = new List<TranslationUpdate>();
            long clock = 100;
            var gate = new TranslationUpdateGate(35, a => queue.Add(a), u => published.Add(u), () => clock);

            long req1 = gate.BeginRequest();
            gate.PublishThrottled(req1, new TranslationUpdate(true, false, false, null, null, "old partial"));
            gate.PublishImmediate(req1, new TranslationUpdate(false, false, false, null, null, "old final"));

            long req2 = gate.BeginRequest();
            foreach (var action in queue)
                action();
            Assert.Equal(0, published.Count, "Stale req1 callbacks produce zero UI updates after req2 begins");

            queue.Clear();
            gate.PublishThrottled(req2, new TranslationUpdate(true, false, false, null, null, "new partial"));
            gate.CancelCurrent();
            foreach (var action in queue)
                action();
            Assert.Equal(0, published.Count, "Cancelled req2 callbacks produce zero UI updates");
        }

        // 3. LlmTranslationService streams full SSE result and cancels promptly on stalled stream
        var settings = new AppSettings
        {
            ApiBaseUrl = "https://mock.local/v1",
            ModelName = "mock-model",
            ApiKey = "sk-test",
            MyLanguage = LanguageCode.ZhHans,
            SecondLanguage = LanguageCode.En
        };
        var plan = new TranslationPlan("Will can spot Mary.", LanguageCode.En, LanguageCode.ZhHans, QueryMode.SentenceLlmTranslation);

        using (var http = new HttpClient(new FakeSseHandler(stallAfterFirstChunk: false)))
        using (var llm = new LlmTranslationService(http))
        {
            var partials = new List<string>();
            string result = llm.StreamTranslateAsync(plan, settings, p => partials.Add(p), false, CancellationToken.None)
                .GetAwaiter().GetResult();
            Assert.Equal("威尔能发现玛丽。", result, "StreamTranslateAsync returns concatenated SSE deltas");
            Assert.True(partials.Count >= 2, "Partial callbacks emitted during streaming");
        }

        using (var http = new HttpClient(new FakeSseHandler(stallAfterFirstChunk: true)))
        using (var llm = new LlmTranslationService(http))
        using (var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(120)))
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool cancelled = false;
            try
            {
                _ = llm.StreamTranslateAsync(plan, settings, _ => { }, false, cts.Token)
                    .GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            sw.Stop();
            Assert.True(cancelled, "Stalled SSE stream throws OperationCanceledException on cancel");
            Assert.True(sw.ElapsedMilliseconds < 1000, $"Stalled SSE stream cancelled promptly ({sw.ElapsedMilliseconds} ms)");
        }
    }

    private sealed class FakeSseHandler(bool stallAfterFirstChunk) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Stream stream = stallAfterFirstChunk
                ? new StallingSseStream()
                : new MemoryStream(Encoding.UTF8.GetBytes(
                    "data: {\"choices\":[{\"delta\":{\"content\":\"威尔能\"}}]}\n\n" +
                    "data: {\"choices\":[{\"delta\":{\"content\":\"发现玛丽。\"}}]}\n\n" +
                    "data: [DONE]\n\n"));

            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(stream)
            };
            return Task.FromResult(response);
        }
    }

    private sealed class StallingSseStream : Stream
    {
        private readonly byte[] _firstChunk = Encoding.UTF8.GetBytes(
            "data: {\"choices\":[{\"delta\":{\"content\":\"威尔能\"}}]}\n\n");
        private bool _sentFirst;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Sync Read must not be called!");
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_sentFirst)
            {
                _sentFirst = true;
                _firstChunk.CopyTo(buffer);
                return _firstChunk.Length;
            }

            await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
            return 0;
        }
    }

    private static void TestPinnedTranslationHelpers()
    {
        // 1. Opacity clamping
        Assert.Equal(0.25, PinnedTranslationWindow.ClampOpacity(0.05), "Below min opacity clamped to 0.25");
        Assert.Equal(1.0, PinnedTranslationWindow.ClampOpacity(1.4), "Above max opacity clamped to 1.0");
        Assert.Equal(1.0, PinnedTranslationWindow.ClampOpacity(double.NaN), "NaN opacity defaults to 1.0");
        Assert.Equal(1.0, PinnedTranslationWindow.ClampOpacity(double.PositiveInfinity), "Infinity opacity defaults to 1.0");
        Assert.Equal(0.65, PinnedTranslationWindow.ClampOpacity(0.654), "Valid opacity rounded to 2 decimals");

        // 2. Work-area clamping
        var workArea = new Rect(0, 0, 1920, 1040);
        var inBounds = PinnedTranslationWindow.ClampWindowBoundsToWorkArea(200, 150, 320, 180, workArea, shadowMargin: 10);
        Assert.Equal(200.0, inBounds.X, "In-bounds X unchanged");
        Assert.Equal(150.0, inBounds.Y, "In-bounds Y unchanged");

        var tooFarRight = PinnedTranslationWindow.ClampWindowBoundsToWorkArea(1850, 980, 320, 180, workArea, shadowMargin: 10);
        Assert.Equal(1606.0, tooFarRight.X, "Right edge clamped cleanly inside work area");
        Assert.Equal(866.0, tooFarRight.Y, "Bottom edge clamped cleanly inside work area");

        var tooFarLeft = PinnedTranslationWindow.ClampWindowBoundsToWorkArea(-100, -50, 320, 180, workArea, shadowMargin: 10);
        Assert.Equal(-6.0, tooFarLeft.X, "Left edge clamped cleanly inside work area");
        Assert.Equal(-6.0, tooFarLeft.Y, "Top edge clamped cleanly inside work area");

        // 3. Original text formatting (plain, exact dictionary, inflected lemma dictionary)
        var plainData = new PinnedTranslationData("Hello world", "你好世界", false, null, null, 100, 100, 12);
        Assert.Equal("Hello world", PinnedTranslationWindow.FormatOriginalDisplayText(plainData), "Plain sentence original text");

        var exactDict = new PinnedTranslationData("scrutiny", "n. 仔细检查", true, "scrutiny", "/ˈskruːtəni/", 100, 100, 12);
        Assert.Equal("scrutiny /ˈskruːtəni/", PinnedTranslationWindow.FormatOriginalDisplayText(exactDict), "Exact dictionary headword + phonetic");

        var lemmaDict = new PinnedTranslationData("running", "v. 跑；运行", true, "run", "/rʌn/", 100, 100, 12);
        Assert.Equal("running → run /rʌn/", PinnedTranslationWindow.FormatOriginalDisplayText(lemmaDict), "Inflected source shows arrow to lemma");

        var emptySourceDict = new PinnedTranslationData("", "v. 跑", true, "run", null, 100, 100, 12);
        Assert.Equal("run", PinnedTranslationWindow.FormatOriginalDisplayText(emptySourceDict), "Empty source falls back to headword");

        // 4. Control bar auto-hide logic
        Assert.True(!PinnedTranslationWindow.ShouldShowControlBar(false, false, false), "Control bar hidden when pointer leaves and idle");
        Assert.True(PinnedTranslationWindow.ShouldShowControlBar(true, false, false), "Control bar visible while hovered");
        Assert.True(PinnedTranslationWindow.ShouldShowControlBar(false, true, false), "Control bar stays visible while dragging opacity slider");
        Assert.True(PinnedTranslationWindow.ShouldShowControlBar(false, false, true), "Control bar stays visible while resizing");

        // 5. TranslationUpdate.SourceText propagation
        var update = new TranslationUpdate(false, false, false, null, null, "译文", SourceText: "Original text");
        Assert.Equal("Original text", update.SourceText, "TranslationUpdate preserves SourceText");
        var defaultUpdate = new TranslationUpdate(false, false, false, null, null, "译文");
        Assert.Null(defaultUpdate.SourceText, "TranslationUpdate SourceText defaults to null for existing callers");
    }

    private static void TestLatexMathParser()
    {
        // 1. Fraction + sqrt + superscript/subscript (quadratic formula)
        MathNode quad = LatexMathParser.Parse(@"x = \frac{-b \pm \sqrt{b^2 - 4ac}}{2a}");
        Assert.True(quad is MathSequence { Items.Count: 3 }, "Quadratic formula parses into x, =, frac");
        var quadSeq = (MathSequence)quad;
        Assert.True(quadSeq.Items[2] is MathFraction, "Third atom is MathFraction");

        // 2. Indexed root
        MathNode cubeRoot = LatexMathParser.Parse(@"\sqrt[3]{x + 1}");
        Assert.True(cubeRoot is MathSqrt { Index: not null }, "Indexed sqrt preserves index");

        // 3. Big operator with limits
        MathNode sum = LatexMathParser.Parse(@"\sum_{i=1}^{n} \frac{1}{i^2} = \frac{\pi^2}{6}");
        Assert.True(sum is MathSequence s && s.Items[0] is MathScript { Base: MathOperator { IsBigOperator: true }, Subscript: not null, Superscript: not null },
            "Sum with lower and upper limits parsed");

        // 4. Matrix & cases environments
        MathNode pmat = LatexMathParser.Parse(@"\begin{pmatrix} a & b \\ c & d \end{pmatrix}");
        Assert.True(pmat is MathMatrix { Environment: "pmatrix", Rows.Count: 2 } pm && pm.Rows[0].Count == 2,
            "2x2 pmatrix parsed cleanly");

        MathNode cases = LatexMathParser.Parse(@"\begin{cases} x & x \ge 0 \\ -x & x < 0 \end{cases}");
        Assert.True(cases is MathMatrix { Environment: "cases", Rows.Count: 2 }, "cases environment parsed cleanly");

        // 5. Delimiters, accents, blackboard & calligraphic styles
        MathNode del = LatexMathParser.Parse(@"\left( \hat{x} + \vec{v} \right) \in \mathbb{R}^n");
        Assert.True(del is MathSequence ds && ds.Items[0] is MathDelimited { Left: "(", Right: ")" }, "Left/right delimiters parsed");
        Assert.Equal("ℝ", LatexMathParser.ToBlackboardChar('R'), "Blackboard R");
        Assert.Equal("ℒ", LatexMathParser.ToCalligraphicChar('L'), "Calligraphic L");

        // 6. Unicode math & surrogate pairs (copied from KaTeX/MathML)
        MathNode uniGrad = LatexMathParser.Parse("∇ℒ(𝜃) = ∂ℒ/∂𝜃_i");
        Assert.True(uniGrad is MathSequence ug && ug.Items.Count >= 6, "Unicode gradient with surrogate pair 𝜃 parsed cleanly");

        // 7. Malformed / streaming partial LaTeX never throws
        MathNode partial1 = LatexMathParser.Parse(@"\frac{a + b");
        Assert.NotNull(partial1, "Unclosed frac tolerated during streaming");
        MathNode partial2 = LatexMathParser.Parse(@"\left(\sqrt{x^");
        Assert.NotNull(partial2, "Unclosed left/sqrt/script tolerated during streaming");
    }

    private static void TestMarkdownAndSynonymParser()
    {
        // 1. Plain text vs rich formatting detection (currency safety!)
        Assert.True(!MarkdownParser.HasRichFormatting("这是一个普通的中文句子。"), "Plain Chinese has no rich formatting");
        Assert.True(!MarkdownParser.HasRichFormatting("This item costs $100 today."), "Single dollar currency is plain text");
        Assert.True(!MarkdownParser.HasRichFormatting("The price ranges from $5 to $10 per month."), "Two currency values are NOT math");
        Assert.True(!MarkdownParser.HasRichFormatting("snake_case_var and 2 * 3 * 4"), "Snake case and spaced multiplication are plain text");

        Assert.True(MarkdownParser.HasRichFormatting("质能方程为 $E = mc^2$。"), "Inline $...$ detected as rich");
        Assert.True(MarkdownParser.HasRichFormatting(@"公式 \(\alpha + \beta = 1\)"), "Inline \\(...\\) detected as rich");
        Assert.True(MarkdownParser.HasRichFormatting("$$\n\\int_0^1 x^2 dx = \\frac{1}{3}\n$$"), "Display $$...$$ detected as rich");
        Assert.True(MarkdownParser.HasRichFormatting("这是 **重点** 内容"), "Bold Markdown detected as rich");
        Assert.True(MarkdownParser.HasRichFormatting("调用 `foo()` 函数"), "Inline code detected as rich");
        Assert.True(MarkdownParser.HasRichFormatting("## 小标题\n- 条目一"), "Heading + list detected as rich");

        // 2. Block parsing: heading, paragraph with inline math/bold/code, display math, fenced code, list, table
        const string sampleMd = """
            ## 公式与代码

            能量公式为 **$E = mc^2$**，函数 `compute()` 返回结果：

            $$
            \sum_{i=1}^n i = \frac{n(n+1)}{2}
            $$

            ```python
            def f(x):
                return x * x
            ```

            - 第一项
            - 第二项

            | 符号 | 含义 |
            | --- | --- |
            | $\alpha$ | 学习率 |
            """;

        var blocks = MarkdownParser.ParseBlocks(sampleMd);
        Assert.True(blocks.Any(b => b is MdHeading { Level: 2 }), "H2 parsed");
        Assert.True(blocks.Any(b => b is MdParagraph), "Paragraph parsed");
        Assert.True(blocks.Any(b => b is MdMathBlock), "Display math block parsed");
        Assert.True(blocks.Any(b => b is MdCodeBlock { Language: "python" }), "Python fenced code block parsed");
        Assert.True(blocks.Any(b => b is MdList { Ordered: false, Items.Count: 2 }), "Bullet list parsed");
        Assert.True(blocks.Any(b => b is MdTable { Headers.Count: 2, Rows.Count: 1 }), "GFM table parsed");

        // 3. Inline currency vs math
        var currencyInlines = MarkdownParser.ParseInlines("Costs $5 to $10 total.");
        Assert.True(currencyInlines.All(i => i is MdText), "Currency inlines stay plain MdText");

        var mathInlines = MarkdownParser.ParseInlines(@"设 $x_1 = 2$ 且 \(\beta \ge 0\)。");
        Assert.Equal(2, mathInlines.Count(i => i is MdInlineMath), "Both $...$ and \\(...\\) parsed as MdInlineMath");

        // 4. Synonym parsing: new tagged format, legacy format, streaming partial format
        const string newSynonyms = """
            - **landscape** [常用]：自然或人工整体景色
            - **scenery** [不可数]：侧重自然风光
            - **vista** [书面]：开阔壮丽的远景
            """;
        var parsedNew = MarkdownParser.ParseSynonyms(newSynonyms);
        Assert.Equal(3, parsedNew.Count, "3 tagged synonyms parsed");
        Assert.Equal("landscape", parsedNew[0].Word, "First synonym word");
        Assert.Equal("常用", parsedNew[0].Tag, "First synonym tag");
        Assert.Equal("自然或人工整体景色", parsedNew[0].Explanation, "First synonym explanation");

        const string legacySynonyms = "- view：强调从某一位置看到的景色。";
        var parsedLegacy = MarkdownParser.ParseSynonyms(legacySynonyms);
        Assert.Equal(1, parsedLegacy.Count, "Legacy synonym parsed");
        Assert.Equal("view", parsedLegacy[0].Word, "Legacy word extracted");
        Assert.Null(parsedLegacy[0].Tag, "Legacy has no tag");
        Assert.Equal("强调从某一位置看到的景色", parsedLegacy[0].Explanation, "Trailing period trimmed cleanly");

        var streamingPartial = MarkdownParser.ParseSynonyms("- **landsc");
        Assert.Equal(1, streamingPartial.Count, "Streaming partial synonym parsed");
        Assert.Equal("landsc", streamingPartial[0].Word, "Streaming partial word stripped of raw asterisks");
        // 5. Broken KaTeX/MathJax vertical math line normalization
        string brokenKatex = "For calculating the gradients of the loss function\n∇\nL\n(\nθ\n)\n=\n∂\nL\n/\n∂\nθ\ni";
        string fixedKatex = MarkdownParser.NormalizeBrokenMathLines(brokenKatex);
        Assert.True(!fixedKatex.Contains('\n'), $"Broken KaTeX formula reassembled onto one line, got '{fixedKatex}'");
        Assert.True(fixedKatex.Contains("∇L(θ) = ∂L/∂θi", StringComparison.Ordinal), $"Formula tokens preserved cleanly, got '{fixedKatex}'");

        string midSentenceKatex = "Compute\nx\n+\ny\n=\nz\nfor all values.";
        string fixedMid = MarkdownParser.NormalizeBrokenMathLines(midSentenceKatex);
        Assert.Equal("Compute x + y = z for all values.", fixedMid, "Mid-sentence vertical math joined inline");

        string dupKatex = "Gradient ∇L(θ) = ∂L/∂θi\n∇\nL\n(\nθ\n)\n=\n∂\nL\n/\n∂\nθ\ni";
        Assert.Equal("Gradient ∇L(θ) = ∂L/∂θi", MarkdownParser.NormalizeBrokenMathLines(dupKatex), "KaTeX double-copy deduplicated");

        string normalMultiLine = "Line one\nLine two\nLine three";
        Assert.Equal(normalMultiLine, MarkdownParser.NormalizeBrokenMathLines(normalMultiLine), "Normal multi-line prose untouched");
    }

    private static void TestRichDocumentBuilderOnSta()
    {
        Exception? threadError = null;
        var thread = new Thread(() =>
        {
            try
            {
                var mathDoc = RichDocumentBuilder.BuildDocument(
                    "## 欧拉公式\n\n内联公式 $e^{i\\pi} + 1 = 0$ 与分式：\n\n$$\\int_0^\\infty e^{-x^2}\\,dx = \\frac{\\sqrt{\\pi}}{2}$$\n\n> 经典结果，见 `math.h`。",
                    fontSize: 13.0,
                    isSynonyms: false);
                Assert.True(mathDoc.Blocks.Count >= 4, $"Math+Markdown FlowDocument built ({mathDoc.Blocks.Count} blocks)");

                var synDoc = RichDocumentBuilder.BuildDocument(
                    "- **check** [常用]：查看是否有问题\n- **inspect** [正式]：仔细查验细节\n- **examine** [书面]：系统审查或测试\n- **review** [常用]：复查评估已做之事",
                    fontSize: 12.0,
                    isSynonyms: true);
                Assert.Equal(4, synDoc.Blocks.Count, "Synonym FlowDocument produces 4 clean item blocks");

                double idealShort = RichDocumentBuilder.EstimateIdealWidth(synDoc, minContentWidth: 149, maxContentWidth: 329, pixelsPerDip: 1.0);
                Assert.True(idealShort >= 149 && idealShort < 260, $"Compact synonym list shrinks below max width (got {idealShort})");

                var longDoc = RichDocumentBuilder.BuildDocument(
                    "- **comprehensive** [正式]：涵盖范围极广、内容非常详尽且全面的表达方式示例文本",
                    fontSize: 12.0,
                    isSynonyms: true);
                double idealLong = RichDocumentBuilder.EstimateIdealWidth(longDoc, minContentWidth: 149, maxContentWidth: 329, pixelsPerDip: 1.0);
                Assert.Equal(329.0, idealLong, "Long synonym line clamps cleanly to maxContentWidth");
            }
            catch (Exception ex)
            {
                threadError = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (threadError is not null)
            throw new InvalidOperationException("STA RichDocumentBuilder test failed", threadError);
    }
}
