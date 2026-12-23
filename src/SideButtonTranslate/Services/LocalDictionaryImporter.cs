using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SideButtonTranslate.Services;

internal static class LocalDictionaryImporter
{
    private static readonly Regex CedictRegex = new(
        @"^(\S+)\s+(\S+)\s+\[([^\]]+)\]\s+/(.+)/$",
        RegexOptions.Compiled);

    private static readonly Regex TokenSplitRegex = new(
        @"[^a-zA-Z0-9]+",
        RegexOptions.Compiled);

    public static string ImportToDirectory(string sourceFilePath, string targetDirectory, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            throw new FileNotFoundException("Dictionary file not found.", sourceFilePath);

        Directory.CreateDirectory(targetDirectory);

        string fullSource = Path.GetFullPath(sourceFilePath);
        string fullTargetDir = Path.GetFullPath(targetDirectory);

        string fileName = Path.GetFileName(fullSource);
        bool isGzip = fileName.EndsWith(".gz", StringComparison.OrdinalIgnoreCase);
        string nameWithoutGz = isGzip ? fileName[..^3] : fileName;
        string innerExt = Path.GetExtension(nameWithoutGz).ToLowerInvariant();

        string rawStem = Path.GetFileNameWithoutExtension(nameWithoutGz);
        string safeStem = SanitizeStem(rawStem);

        if (string.Equals(innerExt, ".bin", StringComparison.OrdinalIgnoreCase) && !isGzip)
        {
            using var validated = BinaryDictionaryIndex.TryOpen(fullSource);
            if (validated is null || validated.EntryCount == 0)
                throw new InvalidDataException("Invalid or empty SBD1 dictionary file.");

            if (IsDirectChildOf(fullSource, fullTargetDir))
                return fullSource;

            string binDest = GetUniqueDestinationPath(fullTargetDir, safeStem);
            File.Copy(fullSource, binDest, overwrite: false);
            return binDest;
        }

        var entries = new List<(string PrefixedKey, string Word, string? Phonetic, string Definition, string? EngDef)>();

        if (innerExt == ".csv")
        {
            ParseCsv(fullSource, isGzip, safeStem, entries, ct);
        }
        else if (innerExt == ".json")
        {
            ParseJson(fullSource, isGzip, safeStem, entries, ct);
        }
        else
        {
            ParseTextOrTsv(fullSource, isGzip, safeStem, entries, ct);
        }

        if (entries.Count == 0)
            throw new InvalidDataException("No valid dictionary entries found.");

        string destPath = GetUniqueDestinationPath(fullTargetDir, safeStem);
        BinaryDictionaryIndex.Build(destPath, entries);
        return destPath;
    }

    private static string SanitizeStem(string rawStem)
    {
        if (string.IsNullOrWhiteSpace(rawStem))
            return "dictionary";

        char[] invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(rawStem.Length);
        foreach (char ch in rawStem.Trim())
        {
            sb.Append(Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);
        }

        string result = sb.ToString().Trim(' ', '.');
        return string.IsNullOrWhiteSpace(result) ? "dictionary" : result;
    }

    private static bool IsDirectChildOf(string filePath, string directoryPath)
    {
        string? parent = Path.GetDirectoryName(filePath);
        if (parent is null)
            return false;

        string normParent = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string normDir = Path.GetFullPath(directoryPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(normParent, normDir, StringComparison.OrdinalIgnoreCase);
    }

    private static string GetUniqueDestinationPath(string targetDirectory, string stem)
    {
        string candidate = Path.Combine(targetDirectory, $"{stem}.bin");
        if (!File.Exists(candidate))
            return candidate;

        int index = 2;
        while (true)
        {
            candidate = Path.Combine(targetDirectory, $"{stem}_{index}.bin");
            if (!File.Exists(candidate))
                return candidate;
            index++;
        }
    }

    private static Stream OpenReadStream(string path, bool isGzip)
    {
        var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!isGzip)
            return fs;
        return new GZipStream(fs, CompressionMode.Decompress, leaveOpen: false);
    }

    private static void ParseCsv(
        string path,
        bool isGzip,
        string fileStem,
        List<(string PrefixedKey, string Word, string? Phonetic, string Definition, string? EngDef)> entries,
        CancellationToken ct)
    {
        using var stream = OpenReadStream(path, isGzip);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

        bool initialized = false;
        int wordCol = -1;
        int phoneticCol = -1;
        int transCol = -1;
        int defCol = -1;
        int langCol = -1;
        bool hasHeader = false;
        int rowIndex = 0;

        foreach (var row in ReadCsvRows(reader))
        {
            if ((++rowIndex & 0x3FF) == 0)
                ct.ThrowIfCancellationRequested();

            if (row.Count == 0 || row.All(string.IsNullOrWhiteSpace))
                continue;

            if (!initialized)
            {
                initialized = true;
                for (int i = 0; i < row.Count; i++)
                {
                    string h = row[i].Trim().ToLowerInvariant();
                    if (wordCol < 0 && h is "word" or "headword" or "term")
                        wordCol = i;
                    else if (phoneticCol < 0 && h is "phonetic" or "pronunciation" or "ipa" or "reading" or "pinyin")
                        phoneticCol = i;
                    else if (transCol < 0 && h is "translation" or "trans" or "meaning")
                        transCol = i;
                    else if (defCol < 0 && h is "definition" or "def")
                        defCol = i;
                    else if (langCol < 0 && h is "lang" or "language")
                        langCol = i;
                }

                hasHeader = wordCol >= 0 && (transCol >= 0 || defCol >= 0);
                if (hasHeader)
                    continue;
            }

            if (hasHeader)
            {
                string word = GetCol(row, wordCol).Trim();
                if (string.IsNullOrWhiteSpace(word))
                    continue;

                string trans = UnescapeNewlines(GetCol(row, transCol)).Trim();
                string engDef = UnescapeNewlines(GetCol(row, defCol)).Trim();
                if (string.IsNullOrWhiteSpace(trans) && string.IsNullOrWhiteSpace(engDef))
                    continue;

                string? phonetic = NormalizePhonetic(GetCol(row, phoneticCol));
                string? explicitLang = langCol >= 0 ? GetCol(row, langCol).Trim() : null;

                string primaryDef = !string.IsNullOrWhiteSpace(trans) ? trans : engDef;
                string? secondaryEng = !string.IsNullOrWhiteSpace(trans) && !string.IsNullOrWhiteSpace(engDef)
                    ? engDef
                    : null;

                string prefix = InferPrefix(word, explicitLang, fileStem);
                string keyWord = IsLatinPrefix(prefix) ? word.ToLowerInvariant() : word;
                entries.Add(($"{prefix}:{keyWord}", word, phonetic, primaryDef, secondaryEng));
            }
            else
            {
                AddPositionalRow(row, fileStem, entries);
            }
        }
    }

    internal static IEnumerable<List<string>> ReadCsvRows(StreamReader reader)
    {
        var row = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false;
        bool hasContent = false;

        int chInt;
        while ((chInt = reader.Read()) != -1)
        {
            char ch = (char)chInt;
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (reader.Peek() == '"')
                    {
                        reader.Read();
                        field.Append('"');
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(ch);
                }
            }
            else
            {
                if (ch == '"')
                {
                    inQuotes = true;
                    hasContent = true;
                }
                else if (ch == ',')
                {
                    row.Add(field.ToString());
                    field.Clear();
                    hasContent = true;
                }
                else if (ch == '\r')
                {
                    if (reader.Peek() == '\n')
                        reader.Read();
                    if (hasContent || field.Length > 0 || row.Count > 0)
                    {
                        row.Add(field.ToString());
                        yield return row;
                        row = new List<string>();
                        field.Clear();
                        hasContent = false;
                    }
                }
                else if (ch == '\n')
                {
                    if (hasContent || field.Length > 0 || row.Count > 0)
                    {
                        row.Add(field.ToString());
                        yield return row;
                        row = new List<string>();
                        field.Clear();
                        hasContent = false;
                    }
                }
                else
                {
                    field.Append(ch);
                    hasContent = true;
                }
            }
        }

        if (hasContent || field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            yield return row;
        }
    }

    private static void ParseTextOrTsv(
        string path,
        bool isGzip,
        string fileStem,
        List<(string PrefixedKey, string Word, string? Phonetic, string Definition, string? EngDef)> entries,
        CancellationToken ct)
    {
        using var stream = OpenReadStream(path, isGzip);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

        int lineNo = 0;
        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            if ((++lineNo & 0x3FF) == 0)
                ct.ThrowIfCancellationRequested();

            string line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#'))
                continue;

            var cedictMatch = CedictRegex.Match(line);
            if (cedictMatch.Success)
            {
                string trad = cedictMatch.Groups[1].Value;
                string simp = cedictMatch.Groups[2].Value;
                string pinyin = cedictMatch.Groups[3].Value.Trim();
                string defsRaw = cedictMatch.Groups[4].Value;
                string formattedDefs = string.Join(
                    "; ",
                    defsRaw.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

                if (!string.IsNullOrWhiteSpace(formattedDefs))
                {
                    string phone = $"[{pinyin}]";
                    entries.Add(($"zh:{simp}", simp, phone, formattedDefs, null));
                    if (!string.Equals(trad, simp, StringComparison.Ordinal))
                        entries.Add(($"zh:{trad}", trad, phone, formattedDefs, null));
                }
                continue;
            }

            string[] parts;
            if (rawLine.Contains('\t'))
            {
                parts = rawLine.Split('\t');
            }
            else if (rawLine.Contains(','))
            {
                parts = rawLine.Split(',');
            }
            else
            {
                continue;
            }

            AddPositionalRow(parts, fileStem, entries);
        }
    }

    private static void ParseJson(
        string path,
        bool isGzip,
        string fileStem,
        List<(string PrefixedKey, string Word, string? Phonetic, string Definition, string? EngDef)> entries,
        CancellationToken ct)
    {
        using var stream = OpenReadStream(path, isGzip);
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;

        if (root.ValueKind == JsonValueKind.Object)
        {
            int count = 0;
            foreach (var prop in root.EnumerateObject())
            {
                if ((++count & 0x3FF) == 0)
                    ct.ThrowIfCancellationRequested();

                string word = prop.Name.Trim();
                if (string.IsNullOrWhiteSpace(word))
                    continue;

                if (prop.Value.ValueKind == JsonValueKind.String)
                {
                    string def = UnescapeNewlines(prop.Value.GetString() ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(def))
                        continue;

                    string prefix = InferPrefix(word, null, fileStem);
                    string keyWord = IsLatinPrefix(prefix) ? word.ToLowerInvariant() : word;
                    entries.Add(($"{prefix}:{keyWord}", word, null, def, null));
                }
                else if (prop.Value.ValueKind == JsonValueKind.Object)
                {
                    AddJsonObjectEntry(prop.Value, fallbackWord: word, fileStem, entries);
                }
            }
        }
        else if (root.ValueKind == JsonValueKind.Array)
        {
            int count = 0;
            foreach (var item in root.EnumerateArray())
            {
                if ((++count & 0x3FF) == 0)
                    ct.ThrowIfCancellationRequested();

                if (item.ValueKind == JsonValueKind.Object)
                    AddJsonObjectEntry(item, fallbackWord: null, fileStem, entries);
            }
        }
    }

    private static void AddJsonObjectEntry(
        JsonElement obj,
        string? fallbackWord,
        string fileStem,
        List<(string PrefixedKey, string Word, string? Phonetic, string Definition, string? EngDef)> entries)
    {
        string word = GetStringProperty(obj, "word", "w", "headword") ?? fallbackWord ?? "";
        word = word.Trim();
        if (string.IsNullOrWhiteSpace(word))
            return;

        string trans = UnescapeNewlines(GetStringProperty(obj, "translation", "trans", "t", "meaning") ?? "").Trim();
        string def = UnescapeNewlines(GetStringProperty(obj, "definition", "def") ?? "").Trim();
        string engDef = UnescapeNewlines(GetStringProperty(obj, "englishDefinition", "e") ?? "").Trim();

        string primaryDef = !string.IsNullOrWhiteSpace(trans)
            ? trans
            : (!string.IsNullOrWhiteSpace(def) ? def : engDef);
        if (string.IsNullOrWhiteSpace(primaryDef))
            return;

        string? secondaryEng = !string.IsNullOrWhiteSpace(engDef) && !string.Equals(engDef, primaryDef, StringComparison.Ordinal)
            ? engDef
            : (!string.IsNullOrWhiteSpace(trans) && !string.IsNullOrWhiteSpace(def) ? def : null);

        string? phonetic = NormalizePhonetic(GetStringProperty(obj, "phonetic", "p", "pronunciation", "ipa", "reading", "pinyin"));
        string? explicitLang = GetStringProperty(obj, "lang", "language");

        string prefix = InferPrefix(word, explicitLang, fileStem);
        string keyWord = IsLatinPrefix(prefix) ? word.ToLowerInvariant() : word;
        entries.Add(($"{prefix}:{keyWord}", word, phonetic, primaryDef, secondaryEng));
    }

    private static void AddPositionalRow(
        IReadOnlyList<string> cols,
        string fileStem,
        List<(string PrefixedKey, string Word, string? Phonetic, string Definition, string? EngDef)> entries)
    {
        if (cols.Count < 2)
            return;

        string word = cols[0].Trim();
        if (string.IsNullOrWhiteSpace(word))
            return;

        string? phonetic = null;
        string def;
        if (cols.Count == 2)
        {
            def = UnescapeNewlines(cols[1]).Trim();
        }
        else
        {
            phonetic = NormalizePhonetic(cols[1]);
            def = UnescapeNewlines(cols[2]).Trim();
        }

        if (string.IsNullOrWhiteSpace(def))
            return;

        string prefix = InferPrefix(word, null, fileStem);
        string keyWord = IsLatinPrefix(prefix) ? word.ToLowerInvariant() : word;
        entries.Add(($"{prefix}:{keyWord}", word, phonetic, def, null));
    }

    private static string GetCol(IReadOnlyList<string> row, int index) =>
        index >= 0 && index < row.Count ? row[index] : string.Empty;

    private static string? GetStringProperty(JsonElement obj, params string[] names)
    {
        foreach (string name in names)
        {
            if (obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
                return prop.GetString();
        }
        return null;
    }

    private static string UnescapeNewlines(string text) =>
        text.Replace("\\r\\n", "\n").Replace("\\n", "\n");

    private static string? NormalizePhonetic(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        string p = raw.Trim();
        if (!p.StartsWith('/') && !p.StartsWith('['))
            p = $"/{p}/";
        return p;
    }

    private static bool IsLatinPrefix(string prefix) =>
        prefix is "en" or "es" or "fr" or "de";

    private static string InferPrefix(string word, string? explicitLang, string fileStem)
    {
        if (!string.IsNullOrWhiteSpace(explicitLang))
        {
            string norm = explicitLang.Trim().ToLowerInvariant();
            if (norm.StartsWith("en")) return "en";
            if (norm.StartsWith("zh") || norm.StartsWith("cn")) return "zh";
            if (norm.StartsWith("ja") || norm.StartsWith("jp")) return "ja";
            if (norm.StartsWith("es")) return "es";
            if (norm.StartsWith("fr")) return "fr";
            if (norm.StartsWith("de")) return "de";
        }

        bool hasKana = false;
        bool hasCjk = false;
        foreach (char ch in word)
        {
            if (ch is >= '\u3040' and <= '\u30FF')
            {
                hasKana = true;
                break;
            }
            if (ch is >= '\u4E00' and <= '\u9FFF')
            {
                hasCjk = true;
            }
        }

        if (hasKana) return "ja";
        if (hasCjk) return "zh";

        string[] tokens = TokenSplitRegex.Split(fileStem.ToLowerInvariant());
        foreach (string token in tokens)
        {
            if (token is "ja" or "jp" or "japanese") return "ja";
            if (token is "fr" or "french") return "fr";
            if (token is "es" or "spanish") return "es";
            if (token is "de" or "german") return "de";
        }

        return "en";
    }
}
