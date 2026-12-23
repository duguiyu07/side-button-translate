using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using SideButtonTranslate.Models;
using SideButtonTranslate.Native;

namespace SideButtonTranslate.Services;

internal sealed class DictionaryService : IDisposable
{
    private string _dataDirectory;
    private readonly string _cachePath;
    private readonly HttpClient _http;
    private readonly PresetDictionaryService _presetService;
    private readonly ConcurrentDictionary<string, DictionaryEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _cacheWriteLock = new();
    private readonly object _indexLock = new();
    private readonly List<(LocalDictionaryInfo Info, BinaryDictionaryIndex Index)> _offlineIndices = new();

    public string DictionariesDirectory => Path.Combine(_dataDirectory, "dictionaries");

    public int OfflineEntryCount
    {
        get
        {
            lock (_indexLock)
                return _offlineIndices.Sum(item => item.Index.EntryCount);
        }
    }

    public bool HasOfflineDictionary => OfflineEntryCount > 0;

    public DictionaryService(string dataDirectory, HttpClient? httpClient = null)
    {
        _dataDirectory = dataDirectory;
        _cachePath = Path.Combine(dataDirectory, "dict_cache.json");
        _http = httpClient ?? new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        })
        {
            Timeout = TimeSpan.FromMilliseconds(2800)
        };
        _presetService = new PresetDictionaryService();

        LoadCache();
        ReloadOfflineIndices();
    }

    public IReadOnlyList<LocalDictionaryInfo> GetLocalDictionaries()
    {
        lock (_indexLock)
            return _offlineIndices.Select(item => item.Info).ToList();
    }

    public void ReloadOfflineIndex(string dataDirectory)
    {
        if (!string.IsNullOrWhiteSpace(dataDirectory))
            _dataDirectory = dataDirectory;
        ReloadOfflineIndices();
    }

    public void ReloadOfflineIndices()
    {
        var candidates = new List<(string FullPath, bool IsBundled)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAddCandidate(string rawPath, bool isBundled)
        {
            try
            {
                if (!File.Exists(rawPath))
                    return;
                string full = Path.GetFullPath(rawPath);
                if (seen.Add(full))
                    candidates.Add((full, isBundled));
            }
            catch
            {
                // Ignore invalid paths.
            }
        }

        string dictsDir = DictionariesDirectory;
        if (Directory.Exists(dictsDir))
        {
            try
            {
                foreach (string binFile in Directory.GetFiles(dictsDir, "*.bin")
                             .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase))
                {
                    TryAddCandidate(binFile, isBundled: false);
                }
            }
            catch
            {
                // Ignore directory enumeration errors.
            }
        }

        TryAddCandidate(Path.Combine(_dataDirectory, "dict.bin"), isBundled: false);

        string bundledPath = Path.Combine(AppContext.BaseDirectory, "dict.bin");
        bool isBundledAppDir = !IsInsideDirectory(bundledPath, _dataDirectory);
        TryAddCandidate(bundledPath, isBundled: isBundledAppDir);

        lock (_indexLock)
        {
            foreach (var item in _offlineIndices)
                item.Index.Dispose();
            _offlineIndices.Clear();

            foreach (var (fullPath, isBundled) in candidates)
            {
                string fileName = Path.GetFileName(fullPath);
                string stem = Path.GetFileNameWithoutExtension(fullPath);
                var presetMatch = PresetDictionaryCatalog.FindByFileName(fileName);
                string displayName = presetMatch is not null
                    ? PresetDictionaryCatalog.GetLocalizedDisplayName(presetMatch)
                    : (string.Equals(stem, "dict", StringComparison.OrdinalIgnoreCase) ? "本地词典" : stem);

                var idx = BinaryDictionaryIndex.TryOpen(fullPath, sourceName: displayName);
                if (idx is null)
                    continue;

                long sizeBytes = 0;
                try
                {
                    sizeBytes = new FileInfo(fullPath).Length;
                }
                catch
                {
                    // Non-fatal.
                }

                var info = new LocalDictionaryInfo(
                    Id: fullPath.ToLowerInvariant(),
                    Name: displayName,
                    FilePath: fullPath,
                    EntryCount: idx.EntryCount,
                    FileSizeBytes: sizeBytes,
                    IsBundled: isBundled);
                _offlineIndices.Add((info, idx));
            }
        }
    }

    public bool IsPresetInstalled(string presetId)
    {
        var preset = PresetDictionaryCatalog.FindById(presetId);
        if (preset is null)
            return false;

        lock (_indexLock)
        {
            return _offlineIndices.Any(item =>
                string.Equals(Path.GetFileName(item.Info.FilePath), preset.FileName, StringComparison.OrdinalIgnoreCase));
        }
    }

    public async Task<LocalDictionaryInfo> DownloadPresetDictionaryAsync(
        PresetDictionaryInfo preset,
        IProgress<DictionaryDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        string destPath = await _presetService
            .DownloadAndBuildAsync(preset, DictionariesDirectory, progress, ct)
            .ConfigureAwait(false);

        ReloadOfflineIndices();

        string fullDest = Path.GetFullPath(destPath);
        var match = GetLocalDictionaries()
            .FirstOrDefault(d => string.Equals(Path.GetFullPath(d.FilePath), fullDest, StringComparison.OrdinalIgnoreCase));

        return match ?? throw new InvalidOperationException("Downloaded dictionary failed to load.");
    }

    public async Task<LocalDictionaryInfo> ImportDictionaryAsync(string sourceFilePath, CancellationToken ct = default)
    {
        string destPath = await Task.Run(
            () => LocalDictionaryImporter.ImportToDirectory(sourceFilePath, DictionariesDirectory, ct),
            ct).ConfigureAwait(false);

        ReloadOfflineIndices();

        string fullDest = Path.GetFullPath(destPath);
        var match = GetLocalDictionaries()
            .FirstOrDefault(d => string.Equals(Path.GetFullPath(d.FilePath), fullDest, StringComparison.OrdinalIgnoreCase));

        return match ?? throw new InvalidOperationException("Imported dictionary failed to load.");
    }

    public bool RemoveDictionary(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return false;

        string fullPath = Path.GetFullPath(filePath);
        bool removedFromMemory = false;

        lock (_indexLock)
        {
            int idx = _offlineIndices.FindIndex(item =>
                string.Equals(Path.GetFullPath(item.Info.FilePath), fullPath, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                _offlineIndices[idx].Index.Dispose();
                _offlineIndices.RemoveAt(idx);
                removedFromMemory = true;
            }
        }

        try
        {
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
                return true;
            }
            return removedFromMemory;
        }
        catch
        {
            ReloadOfflineIndices();
            throw;
        }
    }

    private DictionaryEntry? LookupOffline(string word, LanguageCode sourceLang, LanguageCode targetLang)
    {
        lock (_indexLock)
        {
            // Pass 1: exact source->target pair matches
            for (int i = 0; i < _offlineIndices.Count; i++)
            {
                var hit = _offlineIndices[i].Index.LookupExactPair(word, sourceLang, targetLang);
                if (hit is not null)
                    return hit;
            }

            // Pass 2: legacy single-language-prefix keys (user-imported / build_dict.py)
            for (int i = 0; i < _offlineIndices.Count; i++)
            {
                var hit = _offlineIndices[i].Index.LookupLegacy(word, sourceLang, targetLang);
                if (hit is not null)
                    return hit;
            }

            // Pass 3: English bridge fallback (e.g. ja->en for ja->zh, or ECDICT English def)
            for (int i = 0; i < _offlineIndices.Count; i++)
            {
                var hit = _offlineIndices[i].Index.LookupEnglishFallback(word, sourceLang, targetLang);
                if (hit is not null)
                    return hit;
            }
        }
        return null;
    }

    private static bool IsInsideDirectory(string filePath, string directoryPath)
    {
        try
        {
            string normFile = Path.GetFullPath(filePath);
            string normDir = Path.GetFullPath(directoryPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return normFile.StartsWith(normDir, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public async Task<DictionaryEntry?> LookupAsync(
        string word,
        LanguageCode sourceLang,
        LanguageCode targetLang,
        bool useOfflineDict,
        CancellationToken ct)
    {
        string clean = word.Trim();
        if (string.IsNullOrEmpty(clean))
            return null;

        // Tier 1: Local binary dictionaries (< 1ms)
        if (useOfflineDict)
        {
            var localHit = LookupOffline(clean, sourceLang, targetLang);
            if (localHit is not null)
                return localHit;
        }

        // Tier 2: Persistent local cache
        string cacheKey = $"{sourceLang}->{targetLang}:{clean.ToLowerInvariant()}";
        if (_cache.TryGetValue(cacheKey, out var cached))
            return cached;

        // Tier 3: Fast online dictionary APIs
        DictionaryEntry? online = null;
        if (sourceLang == LanguageCode.En && targetLang.IsChinese())
        {
            online = await QueryYoudaoEnToZhAsync(clean, targetLang, ct).ConfigureAwait(false);
        }
        else if (sourceLang.IsChinese() && targetLang == LanguageCode.En)
        {
            online = await QueryYoudaoZhToEnAsync(clean, ct).ConfigureAwait(false);
        }
        else if (sourceLang == LanguageCode.Ja && targetLang == LanguageCode.En)
        {
            online = await QueryJishoJaToEnAsync(clean, ct).ConfigureAwait(false);
        }
        else if (sourceLang is LanguageCode.Ja or LanguageCode.Fr && targetLang.IsChinese())
        {
            online = await QueryYoudaoMultilingualToZhAsync(clean, sourceLang, targetLang, ct).ConfigureAwait(false);
        }

        if (online is null && targetLang == LanguageCode.En &&
            sourceLang is LanguageCode.Ja or LanguageCode.Es or LanguageCode.Fr or LanguageCode.De)
        {
            online = await QueryWiktionaryEnAsync(clean, sourceLang, ct).ConfigureAwait(false);
        }

        if (online is null && sourceLang == LanguageCode.En && !targetLang.IsChinese())
        {
            online = await QueryFreeDictionaryEnAsync(clean, ct).ConfigureAwait(false);
        }

        if (online is not null)
        {
            _cache[cacheKey] = online;
            PersistCacheAsync();
        }

        return online;
    }

    private async Task<DictionaryEntry?> QueryYoudaoEnToZhAsync(string word, LanguageCode targetLang, CancellationToken ct)
    {
        try
        {
            string url = $"https://dict.youdao.com/jsonapi?q={Uri.EscapeDataString(word)}";
            using var resp = await _http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode)
                return null;

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);

            if (!doc.RootElement.TryGetProperty("ec", out var ec) ||
                !ec.TryGetProperty("word", out var wordArr) ||
                wordArr.ValueKind != JsonValueKind.Array ||
                wordArr.GetArrayLength() == 0)
            {
                return await QueryYoudaoSuggestFallbackAsync(word, targetLang, ct);
            }

            var wObj = wordArr[0];
            string headword = wObj.TryGetProperty("return-phrase", out var rp) &&
                              rp.TryGetProperty("l", out var rpl) &&
                              rpl.TryGetProperty("i", out var rpi)
                ? rpi.GetString() ?? word
                : word;

            string? usPhone = wObj.TryGetProperty("usphone", out var usp) ? usp.GetString() : null;
            string? ukPhone = wObj.TryGetProperty("ukphone", out var ukp) ? ukp.GetString() : null;
            string? phonetic = !string.IsNullOrWhiteSpace(usPhone)
                ? $"/{usPhone}/"
                : (!string.IsNullOrWhiteSpace(ukPhone) ? $"/{ukPhone}/" : null);

            var lines = new List<string>();
            if (wObj.TryGetProperty("trs", out var trs) && trs.ValueKind == JsonValueKind.Array)
            {
                foreach (var trItem in trs.EnumerateArray())
                {
                    if (!trItem.TryGetProperty("tr", out var trArr) || trArr.ValueKind != JsonValueKind.Array)
                        continue;

                    foreach (var t in trArr.EnumerateArray())
                    {
                        if (t.TryGetProperty("l", out var lObj) &&
                            lObj.TryGetProperty("i", out var iArr) &&
                            iArr.ValueKind == JsonValueKind.Array)
                        {
                            var parts = iArr.EnumerateArray()
                                .Select(x => x.GetString())
                                .Where(s => !string.IsNullOrWhiteSpace(s));
                            string line = string.Join(" ", parts);
                            if (!string.IsNullOrWhiteSpace(line))
                                lines.Add(line);
                        }
                    }
                }
            }

            if (lines.Count == 0)
                return null;

            string def = string.Join("\n", lines);
            if (targetLang == LanguageCode.ZhHant)
                def = Win32Methods.ToTraditionalChinese(def);

            return new DictionaryEntry(headword, phonetic, def, null, "有道词典");
        }
        catch
        {
            return null;
        }
    }

    private async Task<DictionaryEntry?> QueryYoudaoSuggestFallbackAsync(string word, LanguageCode targetLang, CancellationToken ct)
    {
        try
        {
            string url = $"https://dict.youdao.com/suggest?num=1&doctype=json&q={Uri.EscapeDataString(word)}";
            using var resp = await _http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode)
                return null;

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("data", out var data) &&
                data.TryGetProperty("entries", out var entries) &&
                entries.ValueKind == JsonValueKind.Array &&
                entries.GetArrayLength() > 0)
            {
                var first = entries[0];
                string entryWord = first.TryGetProperty("entry", out var ew) ? ew.GetString() ?? word : word;
                if (!string.Equals(entryWord, word, StringComparison.OrdinalIgnoreCase))
                    return null;

                string explain = first.TryGetProperty("explain", out var ex) ? ex.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(explain))
                    return null;

                if (targetLang == LanguageCode.ZhHant)
                    explain = Win32Methods.ToTraditionalChinese(explain);

                return new DictionaryEntry(entryWord, null, explain, null, "有道词典");
            }
        }
        catch
        {
            // Ignore network errors and let caller fall back to LLM.
        }
        return null;
    }

    private async Task<DictionaryEntry?> QueryYoudaoZhToEnAsync(string word, CancellationToken ct)
    {
        try
        {
            string url = $"https://dict.youdao.com/jsonapi?q={Uri.EscapeDataString(word)}";
            using var resp = await _http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode)
                return null;

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);

            if (!doc.RootElement.TryGetProperty("ce", out var ce) ||
                !ce.TryGetProperty("word", out var wordArr) ||
                wordArr.ValueKind != JsonValueKind.Array ||
                wordArr.GetArrayLength() == 0)
            {
                return null;
            }

            var wObj = wordArr[0];
            string? pinyin = wObj.TryGetProperty("phone", out var ph) ? ph.GetString() : null;
            var lines = new List<string>();

            if (wObj.TryGetProperty("trs", out var trs) && trs.ValueKind == JsonValueKind.Array)
            {
                foreach (var trItem in trs.EnumerateArray())
                {
                    if (!trItem.TryGetProperty("tr", out var trArr) || trArr.ValueKind != JsonValueKind.Array)
                        continue;

                    foreach (var t in trArr.EnumerateArray())
                    {
                        if (t.TryGetProperty("l", out var lObj) &&
                            lObj.TryGetProperty("i", out var iArr) &&
                            iArr.ValueKind == JsonValueKind.Array)
                        {
                            var words = new List<string>();
                            foreach (var item in iArr.EnumerateArray())
                            {
                                if (item.ValueKind == JsonValueKind.String)
                                {
                                    string? s = item.GetString();
                                    if (!string.IsNullOrWhiteSpace(s))
                                        words.Add(s);
                                }
                                else if (item.ValueKind == JsonValueKind.Object &&
                                         item.TryGetProperty("#text", out var txt))
                                {
                                    string? s = txt.GetString();
                                    if (!string.IsNullOrWhiteSpace(s))
                                        words.Add(s);
                                }
                            }
                            if (words.Count > 0)
                                lines.Add(string.Join(" ", words));
                        }
                    }
                }
            }

            if (lines.Count == 0)
                return null;

            return new DictionaryEntry(
                word,
                string.IsNullOrWhiteSpace(pinyin) ? null : $"[{pinyin}]",
                string.Join("\n", lines.Take(6)),
                null,
                "有道词典");
        }
        catch
        {
            return null;
        }
    }

    private async Task<DictionaryEntry?> QueryFreeDictionaryEnAsync(string word, CancellationToken ct)
    {
        try
        {
            string url = $"https://api.dictionaryapi.dev/api/v2/entries/en/{Uri.EscapeDataString(word)}";
            using var resp = await _http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode)
                return null;

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                return null;

            var first = doc.RootElement[0];
            string headword = first.TryGetProperty("word", out var w) ? w.GetString() ?? word : word;
            string? phonetic = first.TryGetProperty("phonetic", out var p) ? p.GetString() : null;

            var lines = new List<string>();
            if (first.TryGetProperty("meanings", out var meanings) && meanings.ValueKind == JsonValueKind.Array)
            {
                foreach (var m in meanings.EnumerateArray().Take(3))
                {
                    string pos = m.TryGetProperty("partOfSpeech", out var posProp) ? posProp.GetString() ?? "" : "";
                    if (m.TryGetProperty("definitions", out var defs) &&
                        defs.ValueKind == JsonValueKind.Array &&
                        defs.GetArrayLength() > 0)
                    {
                        string? d = defs[0].TryGetProperty("definition", out var dProp) ? dProp.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(d))
                            lines.Add(string.IsNullOrWhiteSpace(pos) ? d : $"{pos}. {d}");
                    }
                }
            }

            if (lines.Count == 0)
                return null;

            return new DictionaryEntry(headword, phonetic, string.Join("\n", lines), null, "DictionaryAPI");
        }
        catch
        {
            return null;
        }
    }

    private async Task<DictionaryEntry?> QueryJishoJaToEnAsync(string word, CancellationToken ct)
    {
        try
        {
            string url = $"https://jisho.org/api/v1/search/words?keyword={Uri.EscapeDataString(word)}";
            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return null;

            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data) ||
                data.ValueKind != JsonValueKind.Array ||
                data.GetArrayLength() == 0)
            {
                return null;
            }

            var first = data[0];
            string headword = word;
            string? reading = null;
            if (first.TryGetProperty("japanese", out var jpArr) &&
                jpArr.ValueKind == JsonValueKind.Array &&
                jpArr.GetArrayLength() > 0)
            {
                var jp = jpArr[0];
                if (jp.TryGetProperty("word", out var wProp) && !string.IsNullOrWhiteSpace(wProp.GetString()))
                    headword = wProp.GetString()!;
                if (jp.TryGetProperty("reading", out var rProp) && !string.IsNullOrWhiteSpace(rProp.GetString()))
                    reading = $"[{rProp.GetString()}]";
            }

            var lines = new List<string>();
            if (first.TryGetProperty("senses", out var senses) && senses.ValueKind == JsonValueKind.Array)
            {
                foreach (var s in senses.EnumerateArray().Take(4))
                {
                    if (!s.TryGetProperty("english_definitions", out var defs) || defs.ValueKind != JsonValueKind.Array)
                        continue;

                    var defList = defs.EnumerateArray()
                        .Select(d => d.GetString())
                        .Where(d => !string.IsNullOrWhiteSpace(d))
                        .ToList();
                    if (defList.Count == 0)
                        continue;

                    string pos = "";
                    if (s.TryGetProperty("parts_of_speech", out var posArr) &&
                        posArr.ValueKind == JsonValueKind.Array &&
                        posArr.GetArrayLength() > 0)
                    {
                        pos = posArr[0].GetString() ?? "";
                    }

                    string joined = string.Join("; ", defList);
                    lines.Add(string.IsNullOrWhiteSpace(pos) ? joined : $"({pos}) {joined}");
                }
            }

            if (lines.Count == 0)
                return null;

            return new DictionaryEntry(headword, reading, string.Join("\n", lines), null, "Jisho");
        }
        catch
        {
            return null;
        }
    }

    private async Task<DictionaryEntry?> QueryWiktionaryEnAsync(string word, LanguageCode sourceLang, CancellationToken ct)
    {
        string langKey = sourceLang switch
        {
            LanguageCode.Ja => "ja",
            LanguageCode.Es => "es",
            LanguageCode.Fr => "fr",
            LanguageCode.De => "de",
            _ => ""
        };
        if (string.IsNullOrEmpty(langKey))
            return null;

        try
        {
            string url = $"https://en.wiktionary.org/api/rest_v1/page/definition/{Uri.EscapeDataString(word)}";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "SideButtonTranslate/1.0");
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return null;

            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty(langKey, out var langSections) ||
                langSections.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var lines = new List<string>();
            foreach (var sec in langSections.EnumerateArray().Take(3))
            {
                string pos = sec.TryGetProperty("partOfSpeech", out var posProp) ? posProp.GetString() ?? "" : "";
                if (!sec.TryGetProperty("definitions", out var defs) || defs.ValueKind != JsonValueKind.Array)
                    continue;

                foreach (var d in defs.EnumerateArray().Take(2))
                {
                    string? rawDef = d.TryGetProperty("definition", out var defProp) ? defProp.GetString() : null;
                    if (string.IsNullOrWhiteSpace(rawDef))
                        continue;

                    string cleanDef = StripHtml(rawDef);
                    if (!string.IsNullOrWhiteSpace(cleanDef))
                        lines.Add(string.IsNullOrWhiteSpace(pos) ? cleanDef : $"{pos}. {cleanDef}");
                }
            }

            if (lines.Count == 0)
                return null;

            return new DictionaryEntry(word, null, string.Join("\n", lines), null, "Wiktionary");
        }
        catch
        {
            return null;
        }
    }

    private async Task<DictionaryEntry?> QueryYoudaoMultilingualToZhAsync(
        string word,
        LanguageCode sourceLang,
        LanguageCode targetLang,
        CancellationToken ct)
    {
        string sectionKey = sourceLang switch
        {
            LanguageCode.Ja => "jc",
            LanguageCode.Fr => "fc",
            _ => ""
        };
        if (string.IsNullOrEmpty(sectionKey))
            return null;

        try
        {
            string url = $"https://dict.youdao.com/jsonapi?q={Uri.EscapeDataString(word)}";
            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return null;

            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty(sectionKey, out var sec) ||
                !sec.TryGetProperty("word", out var wordArr) ||
                wordArr.ValueKind != JsonValueKind.Array ||
                wordArr.GetArrayLength() == 0)
            {
                return null;
            }

            var wObj = wordArr[0];
            string? phone = wObj.TryGetProperty("phone", out var ph) ? ph.GetString() : null;
            var lines = new List<string>();

            if (wObj.TryGetProperty("trs", out var trs) && trs.ValueKind == JsonValueKind.Array)
            {
                foreach (var trItem in trs.EnumerateArray())
                {
                    if (!trItem.TryGetProperty("tr", out var trArr) || trArr.ValueKind != JsonValueKind.Array)
                        continue;

                    foreach (var t in trArr.EnumerateArray())
                    {
                        if (t.TryGetProperty("l", out var lObj) &&
                            lObj.TryGetProperty("i", out var iArr) &&
                            iArr.ValueKind == JsonValueKind.Array)
                        {
                            var parts = iArr.EnumerateArray()
                                .Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : null)
                                .Where(s => !string.IsNullOrWhiteSpace(s));
                            string line = string.Join(" ", parts);
                            if (!string.IsNullOrWhiteSpace(line))
                                lines.Add(line);
                        }
                    }
                }
            }

            if (lines.Count == 0)
                return null;

            string def = string.Join("\n", lines.Take(6));
            if (targetLang == LanguageCode.ZhHant)
                def = Win32Methods.ToTraditionalChinese(def);

            return new DictionaryEntry(word, string.IsNullOrWhiteSpace(phone) ? null : $"[{phone}]", def, null, "有道词典");
        }
        catch
        {
            return null;
        }
    }

    private static string StripHtml(string html)
    {
        string noTags = Regex.Replace(html, "<[^>]+>", string.Empty);
        return WebUtility.HtmlDecode(noTags).Trim();
    }

    private void LoadCache()
    {
        try
        {
            if (!File.Exists(_cachePath))
                return;

            string json = File.ReadAllText(_cachePath);
            var loaded = JsonSerializer.Deserialize<Dictionary<string, DictionaryEntry>>(json);
            if (loaded is null)
                return;

            foreach (var kv in loaded)
                _cache[kv.Key] = kv.Value;
        }
        catch
        {
            // Ignore malformed cache.
        }
    }

    private void PersistCacheAsync()
    {
        _ = Task.Run(() =>
        {
            lock (_cacheWriteLock)
            {
                try
                {
                    var snapshot = _cache.Take(1000).ToDictionary(k => k.Key, v => v.Value);
                    string json = JsonSerializer.Serialize(snapshot);
                    File.WriteAllText(_cachePath, json);
                }
                catch
                {
                    // Non-fatal.
                }
            }
        });
    }

    public void Dispose()
    {
        lock (_indexLock)
        {
            foreach (var item in _offlineIndices)
                item.Index.Dispose();
            _offlineIndices.Clear();
        }
        _presetService.Dispose();
        _http.Dispose();
    }
}
