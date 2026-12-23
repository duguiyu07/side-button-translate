using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using SideButtonTranslate.Models;

namespace SideButtonTranslate.Services;

internal static class PresetDictionaryCatalog
{
    public static IReadOnlyList<PresetDictionaryInfo> All { get; } =
    [
        new(
            Id: "ecdict-en-zh",
            FileName: "ecdict-en-zh.bin",
            SourceLanguage: LanguageCode.En,
            TargetLanguage: LanguageCode.ZhHans,
            PairBadge: "EN → ZH",
            SourceTag: "ECDICT",
            ApproxSizeText: "~63 MB",
            Format: PresetDictionaryFormat.EcdictCsv,
            DownloadUrl: "https://raw.githubusercontent.com/skywind3000/ECDICT/master/ecdict.csv"),
        new(
            Id: "cedict-zh-en",
            FileName: "cedict-zh-en.bin",
            SourceLanguage: LanguageCode.ZhHans,
            TargetLanguage: LanguageCode.En,
            PairBadge: "ZH → EN",
            SourceTag: "CC-CEDICT",
            ApproxSizeText: "~3.8 MB",
            Format: PresetDictionaryFormat.CedictGz,
            DownloadUrl: "https://www.mdbg.net/chinese/export/cedict/cedict_1_0_ts_utf-8_mdbg.txt.gz"),
        new(
            Id: "jmdict-ja-en",
            FileName: "jmdict-ja-en.bin",
            SourceLanguage: LanguageCode.Ja,
            TargetLanguage: LanguageCode.En,
            PairBadge: "JA → EN",
            SourceTag: "JMdict / Jisho",
            ApproxSizeText: "~1.4 MB",
            Format: PresetDictionaryFormat.JmdictGitHubZip,
            DownloadUrl: "https://api.github.com/repos/scriptin/jmdict-simplified/releases/latest",
            FallbackUrl: "https://github.com/scriptin/jmdict-simplified/releases/download/3.6.2%2B20261221203755/jmdict-eng-common-3.6.2%2B20261221203755.json.zip"),
        new(
            Id: "wiktionary-es-en",
            FileName: "wiktionary-es-en.bin",
            SourceLanguage: LanguageCode.Es,
            TargetLanguage: LanguageCode.En,
            PairBadge: "ES → EN",
            SourceTag: "Wiktionary",
            ApproxSizeText: "~80 MB",
            Format: PresetDictionaryFormat.CompactWiktionaryJsonl,
            DownloadUrl: "https://gitlab.com/tdulcet/compact-dictionary/-/raw/main/wiktionary/dictionary-es.json"),
        new(
            Id: "wiktionary-fr-en",
            FileName: "wiktionary-fr-en.bin",
            SourceLanguage: LanguageCode.Fr,
            TargetLanguage: LanguageCode.En,
            PairBadge: "FR → EN",
            SourceTag: "Wiktionary",
            ApproxSizeText: "~43 MB",
            Format: PresetDictionaryFormat.CompactWiktionaryJsonl,
            DownloadUrl: "https://gitlab.com/tdulcet/compact-dictionary/-/raw/main/wiktionary/dictionary-fr.json"),
        new(
            Id: "wiktionary-de-en",
            FileName: "wiktionary-de-en.bin",
            SourceLanguage: LanguageCode.De,
            TargetLanguage: LanguageCode.En,
            PairBadge: "DE → EN",
            SourceTag: "Wiktionary",
            ApproxSizeText: "~44 MB",
            Format: PresetDictionaryFormat.CompactWiktionaryJsonl,
            DownloadUrl: "https://gitlab.com/tdulcet/compact-dictionary/-/raw/main/wiktionary/dictionary-de.json"),
        new(
            Id: "freedict-en-fr",
            FileName: "freedict-en-fr.bin",
            SourceLanguage: LanguageCode.En,
            TargetLanguage: LanguageCode.Fr,
            PairBadge: "EN → FR",
            SourceTag: "FreeDict",
            ApproxSizeText: "~3.2 MB",
            Format: PresetDictionaryFormat.FreeDictTeiXml,
            DownloadUrl: "https://raw.githubusercontent.com/freedict/fd-dictionaries/master/eng-fra/eng-fra.tei")
    ];

    public static PresetDictionaryInfo? FindById(string? id) =>
        string.IsNullOrWhiteSpace(id)
            ? null
            : All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    public static PresetDictionaryInfo? FindByFileName(string? fileName) =>
        string.IsNullOrWhiteSpace(fileName)
            ? null
            : All.FirstOrDefault(p => string.Equals(p.FileName, fileName, StringComparison.OrdinalIgnoreCase));

    public static string GetLocalizedDisplayName(PresetDictionaryInfo preset)
    {
        string srcName = preset.SourceLanguage.IsChinese()
            ? LocalizationService.Get("Str_LangName_Zh")
            : LocalizationService.GetLanguageName(preset.SourceLanguage);
        string tgtName = preset.TargetLanguage.IsChinese()
            ? LocalizationService.Get("Str_LangName_Zh")
            : LocalizationService.GetLanguageName(preset.TargetLanguage);
        return $"{srcName} → {tgtName} ({preset.SourceTag})";
    }

    private static bool LanguagesEquivalent(LanguageCode a, LanguageCode b) =>
        a == b || (a.IsChinese() && b.IsChinese());

    public static PresetDictionaryInfo? FindBestForPair(LanguageCode source, LanguageCode target) =>
        All.FirstOrDefault(p =>
            LanguagesEquivalent(p.SourceLanguage, source) &&
            LanguagesEquivalent(p.TargetLanguage, target));

    public static PresetDictionaryInfo? FindPrimaryForLanguage(LanguageCode lang) =>
        All.FirstOrDefault(p => LanguagesEquivalent(p.SourceLanguage, lang));

    public static (LanguageCode NewLanguage, PresetDictionaryInfo Preset)? FindRecommendationForLanguageChange(
        LanguageCode prevMy,
        LanguageCode prevSecond,
        LanguageCode newMy,
        LanguageCode newSecond,
        Func<string, bool> isPresetInstalled)
    {
        bool secondChanged = !LanguagesEquivalent(prevSecond, newSecond);
        bool myChanged = !LanguagesEquivalent(prevMy, newMy);

        if (secondChanged)
        {
            var preset = FindBestForPair(newSecond, newMy) ?? FindPrimaryForLanguage(newSecond);
            if (preset is not null && !isPresetInstalled(preset.Id))
                return (newSecond, preset);
        }
        else if (myChanged)
        {
            var preset = FindBestForPair(newSecond, newMy) ?? FindPrimaryForLanguage(newMy);
            if (preset is not null && !isPresetInstalled(preset.Id))
                return (newMy, preset);
        }

        return null;
    }

    public static IReadOnlyList<(PresetDictionaryInfo Preset, bool IsRecommended)> GetOrderedPresets(
        LanguageCode myLang,
        LanguageCode secondLang)
    {
        var recommendedIds = new List<string>();

        void AddRec(PresetDictionaryInfo? info)
        {
            if (info is not null && !recommendedIds.Contains(info.Id, StringComparer.OrdinalIgnoreCase))
                recommendedIds.Add(info.Id);
        }

        AddRec(FindBestForPair(secondLang, myLang));
        AddRec(FindPrimaryForLanguage(secondLang));
        AddRec(FindBestForPair(myLang, secondLang));

        var recSet = new HashSet<string>(recommendedIds, StringComparer.OrdinalIgnoreCase);
        var ordered = new List<(PresetDictionaryInfo Preset, bool IsRecommended)>(All.Count);

        foreach (string id in recommendedIds)
        {
            var found = FindById(id);
            if (found is not null)
                ordered.Add((found, true));
        }

        foreach (var preset in All)
        {
            if (!recSet.Contains(preset.Id))
                ordered.Add((preset, false));
        }

        return ordered;
    }
}

internal sealed class PresetDictionaryService : IDisposable
{
    private const int MaxWordLength = 48;
    private static readonly Regex CedictRegex = new(
        @"^(\S+)\s+(\S+)\s+\[([^\]]+)\]\s+/(.+)/$",
        RegexOptions.Compiled);

    private readonly HttpClient _http;

    public PresetDictionaryService(HttpClient? httpClient = null)
    {
        _http = httpClient ?? CreateDefaultHttpClient();
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            AllowAutoRedirect = true,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMinutes(10)
        };
        client.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("SideButtonTranslate", UpdateService.CurrentVersionString));
        return client;
    }

    public async Task<string> DownloadAndBuildAsync(
        PresetDictionaryInfo preset,
        string dictionariesDirectory,
        IProgress<DictionaryDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(dictionariesDirectory);
        string tmpDir = Path.Combine(dictionariesDirectory, "_tmp");
        Directory.CreateDirectory(tmpDir);
        string tempFile = Path.Combine(tmpDir, $"{preset.Id}_{Guid.NewGuid():N}.dl");

        try
        {
            string downloadUrl = preset.Format == PresetDictionaryFormat.JmdictGitHubZip
                ? await ResolveJmdictZipUrlAsync(preset, ct).ConfigureAwait(false)
                : preset.DownloadUrl;

            await DownloadFileAsync(preset.Id, downloadUrl, tempFile, progress, ct).ConfigureAwait(false);

            progress?.Report(new DictionaryDownloadProgress(preset.Id, IsIndexing: true, BytesReceived: 0, TotalBytes: null, Percentage: null));

            string destPath = Path.Combine(dictionariesDirectory, preset.FileName);
            await Task.Run(() => BuildFromDownloadedFile(preset, tempFile, destPath, ct), ct).ConfigureAwait(false);

            return destPath;
        }
        finally
        {
            TryDeleteFile(tempFile);
            TryRemoveEmptyDir(tmpDir);
        }
    }

    private async Task<string> ResolveJmdictZipUrlAsync(PresetDictionaryInfo preset, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, preset.DownloadUrl);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            req.Headers.Add("X-GitHub-Api-Version", "2022-11-28");

            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                if (!string.IsNullOrWhiteSpace(preset.FallbackUrl))
                    return preset.FallbackUrl;
                resp.EnsureSuccessStatusCode();
            }

            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    string name = asset.TryGetProperty("name", out var nProp) ? nProp.GetString() ?? "" : "";
                    if (name.StartsWith("jmdict-eng-common-", StringComparison.OrdinalIgnoreCase) &&
                        name.EndsWith(".json.zip", StringComparison.OrdinalIgnoreCase))
                    {
                        string? url = asset.TryGetProperty("browser_download_url", out var uProp) ? uProp.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(url))
                            return url;
                    }
                }
            }
        }
        catch when (!ct.IsCancellationRequested && !string.IsNullOrWhiteSpace(preset.FallbackUrl))
        {
            return preset.FallbackUrl!;
        }

        if (!string.IsNullOrWhiteSpace(preset.FallbackUrl))
            return preset.FallbackUrl;

        throw new InvalidOperationException("No matching JMdict archive found in the latest release.");
    }

    private async Task DownloadFileAsync(
        string presetId,
        string url,
        string destinationPath,
        IProgress<DictionaryDownloadProgress>? progress,
        CancellationToken ct)
    {
        using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        long? totalBytes = resp.Content.Headers.ContentLength;
        long totalRead = 0;
        long lastReportTick = 0;
        double lastReportedPct = -1;

        await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var dst = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 81920, useAsync: true);

        byte[] buffer = new byte[81920];
        progress?.Report(new DictionaryDownloadProgress(presetId, IsIndexing: false, 0, totalBytes, totalBytes > 0 ? 0 : null));

        int read;
        while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            totalRead += read;

            double? pct = totalBytes is > 0 ? Math.Min(100.0, totalRead * 100.0 / totalBytes.Value) : null;
            long now = Environment.TickCount64;
            bool pctDeltaEnough = pct.HasValue && (pct.Value - lastReportedPct >= 1.0 || pct.Value >= 100.0);
            if (now - lastReportTick >= 80 || pctDeltaEnough)
            {
                lastReportTick = now;
                if (pct.HasValue)
                    lastReportedPct = pct.Value;
                progress?.Report(new DictionaryDownloadProgress(presetId, IsIndexing: false, totalRead, totalBytes, pct));
            }
        }
    }

    private static void BuildFromDownloadedFile(
        PresetDictionaryInfo preset,
        string downloadedFilePath,
        string outputBinPath,
        CancellationToken ct)
    {
        string srcTag = BinaryDictionaryIndex.GetLanguageTag(preset.SourceLanguage);
        string tgtTag = BinaryDictionaryIndex.GetLanguageTag(preset.TargetLanguage);

        using var fs = new FileStream(downloadedFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var entries = preset.Format switch
        {
            PresetDictionaryFormat.EcdictCsv => ParseEcdictCsv(fs, ct),
            PresetDictionaryFormat.CedictGz => ParseCedictGz(fs, ct),
            PresetDictionaryFormat.JmdictGitHubZip => ParseJmdictJsonZip(fs, ct),
            PresetDictionaryFormat.CompactWiktionaryJsonl => ParseCompactWiktionaryJsonl(fs, srcTag, tgtTag, ct),
            PresetDictionaryFormat.FreeDictTeiXml => ParseFreeDictTeiXml(fs, srcTag, tgtTag, ct),
            _ => throw new NotSupportedException($"Unsupported dictionary format: {preset.Format}")
        };

        if (entries.Count == 0)
            throw new InvalidDataException("No valid dictionary entries found.");

        BinaryDictionaryIndex.Build(outputBinPath, entries);
    }

    internal static List<(string PrefixedKey, string Word, string? Phonetic, string Definition, string? EngDef)> ParseEcdictCsv(
        Stream csvStream,
        CancellationToken ct)
    {
        var entries = new List<(string, string, string?, string, string?)>();
        using var reader = new StreamReader(csvStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 65536, leaveOpen: true);

        int wordCol = -1;
        int phoneticCol = -1;
        int defCol = -1;
        int transCol = -1;
        bool headerParsed = false;
        int rowIndex = 0;

        foreach (var row in LocalDictionaryImporter.ReadCsvRows(reader))
        {
            if ((++rowIndex & 0x3FF) == 0)
                ct.ThrowIfCancellationRequested();

            if (row.Count == 0)
                continue;

            if (!headerParsed)
            {
                headerParsed = true;
                for (int i = 0; i < row.Count; i++)
                {
                    string h = row[i].Trim().ToLowerInvariant();
                    if (h == "word") wordCol = i;
                    else if (h == "phonetic") phoneticCol = i;
                    else if (h == "definition") defCol = i;
                    else if (h == "translation") transCol = i;
                }
                if (wordCol < 0)
                    wordCol = 0;
                continue;
            }

            if (wordCol >= row.Count)
                continue;

            string word = row[wordCol].Trim();
            if (string.IsNullOrEmpty(word) || word.Length > MaxWordLength || word.Contains(' '))
                continue;

            string trans = transCol >= 0 && transCol < row.Count
                ? row[transCol].Replace("\\n", "\n").Trim()
                : string.Empty;
            string engDef = defCol >= 0 && defCol < row.Count
                ? row[defCol].Replace("\\n", "\n").Trim()
                : string.Empty;

            if (string.IsNullOrEmpty(trans) && string.IsNullOrEmpty(engDef))
                continue;

            string? phonetic = phoneticCol >= 0 && phoneticCol < row.Count
                ? NormalizePhonetic(row[phoneticCol])
                : null;

            entries.Add((
                $"en->zh:{word.ToLowerInvariant()}",
                word,
                phonetic,
                !string.IsNullOrEmpty(trans) ? trans : engDef,
                !string.IsNullOrEmpty(engDef) ? engDef : null));
        }

        return entries;
    }

    internal static List<(string PrefixedKey, string Word, string? Phonetic, string Definition, string? EngDef)> ParseCedictGz(
        Stream gzStream,
        CancellationToken ct)
    {
        var entries = new List<(string, string, string?, string, string?)>();
        var seenSimp = new HashSet<string>(StringComparer.Ordinal);
        var seenTrad = new HashSet<string>(StringComparer.Ordinal);

        using var gz = new GZipStream(gzStream, CompressionMode.Decompress, leaveOpen: true);
        using var reader = new StreamReader(gz, Encoding.UTF8);

        int lineNo = 0;
        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            if ((++lineNo & 0x3FF) == 0)
                ct.ThrowIfCancellationRequested();

            string line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#')
                continue;

            var match = CedictRegex.Match(line);
            if (!match.Success)
                continue;

            string trad = match.Groups[1].Value;
            string simp = match.Groups[2].Value;
            if (simp.Length > 8)
                continue;

            string pinyin = match.Groups[3].Value.Trim();
            string defsRaw = match.Groups[4].Value;
            string formattedDefs = string.Join(
                "; ",
                defsRaw.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            if (string.IsNullOrEmpty(formattedDefs))
                continue;

            string phone = $"[{pinyin}]";
            if (seenSimp.Add(simp))
                entries.Add(($"zh->en:{simp}", simp, phone, formattedDefs, null));

            if (!string.Equals(trad, simp, StringComparison.Ordinal) && seenTrad.Add(trad))
                entries.Add(($"zh->en:{trad}", trad, phone, formattedDefs, null));
        }

        return entries;
    }

    internal static List<(string PrefixedKey, string Word, string? Phonetic, string Definition, string? EngDef)> ParseJmdictJsonZip(
        Stream zipStream,
        CancellationToken ct)
    {
        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
        var jsonEntry = archive.Entries.FirstOrDefault(e => e.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
        if (jsonEntry is null)
            throw new InvalidDataException("No JSON file found inside JMdict archive.");

        using var entryStream = jsonEntry.Open();
        using var doc = JsonDocument.Parse(entryStream);

        var entries = new List<(string, string, string?, string, string?)>();
        if (!doc.RootElement.TryGetProperty("words", out var wordsArr) || wordsArr.ValueKind != JsonValueKind.Array)
            return entries;

        int index = 0;
        foreach (var wordObj in wordsArr.EnumerateArray())
        {
            if ((++index & 0x3FF) == 0)
                ct.ThrowIfCancellationRequested();

            var kanjiTexts = new List<string>();
            if (wordObj.TryGetProperty("kanji", out var kanjiArr) && kanjiArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var k in kanjiArr.EnumerateArray())
                {
                    if (k.TryGetProperty("text", out var tProp))
                    {
                        string? txt = tProp.GetString()?.Trim();
                        if (!string.IsNullOrEmpty(txt))
                            kanjiTexts.Add(txt);
                    }
                }
            }

            var kanaTexts = new List<string>();
            if (wordObj.TryGetProperty("kana", out var kanaArr) && kanaArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var k in kanaArr.EnumerateArray())
                {
                    if (k.TryGetProperty("text", out var tProp))
                    {
                        string? txt = tProp.GetString()?.Trim();
                        if (!string.IsNullOrEmpty(txt))
                            kanaTexts.Add(txt);
                    }
                }
            }

            if (kanjiTexts.Count == 0 && kanaTexts.Count == 0)
                continue;

            var senseLines = new List<string>();
            if (wordObj.TryGetProperty("sense", out var senseArr) && senseArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var sense in senseArr.EnumerateArray())
                {
                    if (senseLines.Count >= 4)
                        break;

                    var glosses = new List<string>();
                    if (sense.TryGetProperty("gloss", out var glossArr) && glossArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var g in glossArr.EnumerateArray())
                        {
                            if (g.TryGetProperty("text", out var gText))
                            {
                                string? txt = gText.GetString()?.Trim();
                                if (!string.IsNullOrEmpty(txt))
                                    glosses.Add(txt);
                            }
                        }
                    }

                    if (glosses.Count == 0)
                        continue;

                    string pos = string.Empty;
                    if (sense.TryGetProperty("partOfSpeech", out var posArr) &&
                        posArr.ValueKind == JsonValueKind.Array &&
                        posArr.GetArrayLength() > 0)
                    {
                        pos = posArr[0].GetString()?.Trim() ?? string.Empty;
                    }

                    string joined = string.Join("; ", glosses);
                    senseLines.Add(string.IsNullOrEmpty(pos) ? joined : $"({pos}) {joined}");
                }
            }

            if (senseLines.Count == 0)
                continue;

            string def = string.Join("\n", senseLines);
            string? reading = kanaTexts.Count > 0 ? $"[{kanaTexts[0]}]" : null;

            foreach (string kanji in kanjiTexts)
                entries.Add(($"ja->en:{kanji}", kanji, reading, def, null));

            foreach (string kana in kanaTexts)
                entries.Add(($"ja->en:{kana}", kana, reading, def, null));
        }

        return entries;
    }

    internal static List<(string PrefixedKey, string Word, string? Phonetic, string Definition, string? EngDef)> ParseCompactWiktionaryJsonl(
        Stream stream,
        string srcPrefix,
        string tgtPrefix,
        CancellationToken ct)
    {
        var entries = new List<(string, string, string?, string, string?)>();
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 65536, leaveOpen: true);

        int lineNo = 0;
        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            if ((++lineNo & 0x3FF) == 0)
                ct.ThrowIfCancellationRequested();

            string line = rawLine.Trim();
            if (line.Length == 0 || line[0] != '{')
                continue;

            JsonDocument? doc = null;
            try
            {
                doc = JsonDocument.Parse(line);
                var root = doc.RootElement;

                if (!root.TryGetProperty("", out var wordProp) || wordProp.ValueKind != JsonValueKind.String)
                    continue;

                string word = (wordProp.GetString() ?? string.Empty).Trim();
                if (word.Length == 0 || word.Length > MaxWordLength || word.Contains(' ') || !ContainsLetter(word))
                    continue;

                var defs = new List<string>(4);
                if (root.TryGetProperty("d", out var defArr) && defArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var d in defArr.EnumerateArray())
                    {
                        if (d.ValueKind != JsonValueKind.String)
                            continue;
                        string s = (d.GetString() ?? string.Empty).Trim();
                        if (s.Length > 0)
                        {
                            defs.Add(s);
                            if (defs.Count >= 4)
                                break;
                        }
                    }
                }

                if (defs.Count == 0)
                    continue;

                string? pos = null;
                if (root.TryGetProperty("p", out var posArr) && posArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var p in posArr.EnumerateArray())
                    {
                        if (p.ValueKind == JsonValueKind.String)
                        {
                            string ps = (p.GetString() ?? string.Empty).Trim();
                            if (ps.Length > 0)
                            {
                                pos = ps;
                                break;
                            }
                        }
                    }
                }

                if (!string.IsNullOrEmpty(pos))
                    defs[0] = $"({pos}) {defs[0]}";

                string? phonetic = root.TryGetProperty("i", out var ipaProp) && ipaProp.ValueKind == JsonValueKind.String
                    ? NormalizePhonetic(ipaProp.GetString())
                    : null;

                string keyWord = IsLatinPrefix(srcPrefix) ? word.ToLowerInvariant() : word;
                entries.Add(($"{srcPrefix}->{tgtPrefix}:{keyWord}", word, phonetic, string.Join("\n", defs), null));
            }
            catch (JsonException)
            {
                // Skip malformed line.
            }
            finally
            {
                doc?.Dispose();
            }
        }

        return entries;
    }

    internal static List<(string PrefixedKey, string Word, string? Phonetic, string Definition, string? EngDef)> ParseFreeDictTeiXml(
        Stream xmlStream,
        string srcPrefix,
        string tgtPrefix,
        CancellationToken ct)
    {
        var entries = new List<(string, string, string?, string, string?)>();
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true
        };

        using var reader = XmlReader.Create(xmlStream, settings);
        int entryIndex = 0;

        reader.MoveToContent();
        while (!reader.EOF)
        {
            if (reader.NodeType != XmlNodeType.Element || !string.Equals(reader.LocalName, "entry", StringComparison.Ordinal))
            {
                if (!reader.Read())
                    break;
                continue;
            }

            if ((++entryIndex & 0xFF) == 0)
                ct.ThrowIfCancellationRequested();

            if (XNode.ReadFrom(reader) is not XElement entryElem)
                continue;

            var orthElem = entryElem
                .Elements()
                .FirstOrDefault(e => e.Name.LocalName == "form")
                ?.Elements()
                .FirstOrDefault(e => e.Name.LocalName == "orth");

            string word = orthElem?.Value.Trim() ?? string.Empty;
            if (word.Length == 0 || word.Length > MaxWordLength || word.Contains(' '))
                continue;

            var pronElem = entryElem
                .Elements()
                .FirstOrDefault(e => e.Name.LocalName == "form")
                ?.Elements()
                .FirstOrDefault(e => e.Name.LocalName == "pron");
            string? phonetic = NormalizePhonetic(pronElem?.Value);

            string? pos = entryElem
                .Elements()
                .FirstOrDefault(e => e.Name.LocalName == "gramGrp")
                ?.Elements()
                .FirstOrDefault(e => e.Name.LocalName == "pos")
                ?.Value.Trim();

            var senseLines = new List<string>(5);
            foreach (var sense in entryElem.Elements().Where(e => e.Name.LocalName == "sense"))
            {
                if (senseLines.Count >= 5)
                    break;

                var quotes = sense
                    .Elements()
                    .Where(e => e.Name.LocalName == "cit" &&
                                string.Equals((string?)e.Attribute("type"), "trans", StringComparison.OrdinalIgnoreCase))
                    .SelectMany(c => c.Elements().Where(e => e.Name.LocalName == "quote"))
                    .Select(q => q.Value.Trim())
                    .Where(s => s.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (quotes.Count == 0)
                {
                    quotes = sense
                        .Elements()
                        .Where(e => e.Name.LocalName is "def" or "tr")
                        .Select(el => el.Value.Trim())
                        .Where(s => s.Length > 0)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                }

                if (quotes.Count > 0)
                    senseLines.Add(string.Join("; ", quotes));
            }

            if (senseLines.Count == 0)
                continue;

            if (!string.IsNullOrEmpty(pos))
                senseLines[0] = $"({pos}) {senseLines[0]}";

            string keyWord = IsLatinPrefix(srcPrefix) ? word.ToLowerInvariant() : word;
            entries.Add(($"{srcPrefix}->{tgtPrefix}:{keyWord}", word, phonetic, string.Join("\n", senseLines), null));
        }

        return entries;
    }

    private static bool ContainsLetter(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsLetter(text[i]))
                return true;
        }
        return false;
    }

    private static bool IsLatinPrefix(string prefix) =>
        prefix is "en" or "es" or "fr" or "de";

    private static string? NormalizePhonetic(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        string p = raw.Trim();
        if (!p.StartsWith('/') && !p.StartsWith('['))
            p = $"/{p}/";
        return p;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }

    private static void TryRemoveEmptyDir(string path)
    {
        try
        {
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
                Directory.Delete(path);
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }

    public void Dispose()
    {
        _http.Dispose();
    }
}
