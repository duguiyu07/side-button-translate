using System.IO;
using System.Text;
using System.Text.Json;
using SideButtonTranslate.Models;
using SideButtonTranslate.Native;

namespace SideButtonTranslate.Services;

internal sealed class BinaryDictionaryIndex : IDisposable
{
    private const string Magic = "SBD1";
    private const int HeaderSize = 16;
    private const int IndexEntrySize = 16;

    private readonly FileStream _stream;
    private readonly BinaryReader _reader;
    private readonly Func<string, string> _toSimplified;
    private readonly Func<string, string> _toTraditional;

    public string FilePath { get; }
    public string SourceName { get; }
    public int EntryCount { get; }
    private readonly uint _indexOffset;

    private BinaryDictionaryIndex(
        FileStream stream,
        string filePath,
        string sourceName,
        int entryCount,
        uint indexOffset,
        Func<string, string>? toSimplified,
        Func<string, string>? toTraditional)
    {
        _stream = stream;
        _reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        FilePath = filePath;
        SourceName = sourceName;
        EntryCount = entryCount;
        _indexOffset = indexOffset;
        _toSimplified = toSimplified ?? Win32Methods.ToSimplifiedChinese;
        _toTraditional = toTraditional ?? Win32Methods.ToTraditionalChinese;
    }

    public static BinaryDictionaryIndex? TryOpen(
        string filePath,
        Func<string, string>? toSimplified = null,
        Func<string, string>? toTraditional = null,
        string? sourceName = null)
    {
        if (!File.Exists(filePath))
            return null;

        try
        {
            var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (fs.Length < HeaderSize)
            {
                fs.Dispose();
                return null;
            }

            using var br = new BinaryReader(fs, Encoding.ASCII, leaveOpen: true);
            byte[] magicBytes = br.ReadBytes(4);
            if (Encoding.ASCII.GetString(magicBytes) != Magic)
            {
                fs.Dispose();
                return null;
            }

            uint count = br.ReadUInt32();
            uint indexOffset = br.ReadUInt32();
            _ = br.ReadUInt32(); // dataOffset

            if (indexOffset < HeaderSize || (long)indexOffset + (long)count * IndexEntrySize > fs.Length)
            {
                fs.Dispose();
                return null;
            }

            string resolvedSource = string.IsNullOrWhiteSpace(sourceName) ? "本地词典" : sourceName;
            return new BinaryDictionaryIndex(fs, filePath, resolvedSource, (int)count, indexOffset, toSimplified, toTraditional);
        }
        catch
        {
            return null;
        }
    }

    internal static string GetLanguageTag(LanguageCode lang) => lang switch
    {
        LanguageCode.En => "en",
        LanguageCode.ZhHans or LanguageCode.ZhHant => "zh",
        LanguageCode.Ja => "ja",
        LanguageCode.Es => "es",
        LanguageCode.Fr => "fr",
        LanguageCode.De => "de",
        _ => string.Empty
    };

    public DictionaryEntry? Lookup(string word, LanguageCode sourceLang, LanguageCode targetLang)
    {
        return LookupExactPair(word, sourceLang, targetLang)
            ?? LookupLegacy(word, sourceLang, targetLang)
            ?? LookupEnglishFallback(word, sourceLang, targetLang);
    }

    internal DictionaryEntry? LookupExactPair(string word, LanguageCode sourceLang, LanguageCode targetLang)
    {
        string srcTag = GetLanguageTag(sourceLang);
        string tgtTag = GetLanguageTag(targetLang);
        if (string.IsNullOrEmpty(srcTag) || string.IsNullOrEmpty(tgtTag))
            return null;

        return LookupWithPrefix(word, sourceLang, targetLang, $"{srcTag}->{tgtTag}:", preferEnglishDef: false);
    }

    internal DictionaryEntry? LookupLegacy(string word, LanguageCode sourceLang, LanguageCode targetLang)
    {
        string srcTag = GetLanguageTag(sourceLang);
        if (string.IsNullOrEmpty(srcTag))
            return null;

        return LookupWithPrefix(word, sourceLang, targetLang, $"{srcTag}:", preferEnglishDef: false);
    }

    internal DictionaryEntry? LookupEnglishFallback(string word, LanguageCode sourceLang, LanguageCode targetLang)
    {
        string srcTag = GetLanguageTag(sourceLang);
        if (string.IsNullOrEmpty(srcTag))
            return null;

        if (targetLang != LanguageCode.En && sourceLang != LanguageCode.En)
        {
            return LookupWithPrefix(word, sourceLang, targetLang, $"{srcTag}->en:", preferEnglishDef: false);
        }

        if (sourceLang == LanguageCode.En && !targetLang.IsChinese())
        {
            return LookupWithPrefix(word, sourceLang, targetLang, "en->en:", preferEnglishDef: false)
                ?? LookupWithPrefix(word, sourceLang, targetLang, "en->zh:", preferEnglishDef: true);
        }

        return null;
    }

    private DictionaryEntry? LookupWithPrefix(
        string word,
        LanguageCode sourceLang,
        LanguageCode targetLang,
        string prefix,
        bool preferEnglishDef)
    {
        if (string.IsNullOrWhiteSpace(word) || EntryCount == 0)
            return null;

        string trimmed = word.Trim();
        lock (_stream)
        {
            if (sourceLang == LanguageCode.En)
            {
                foreach (string candidate in GenerateEnglishCandidates(trimmed))
                {
                    var found = BinarySearchKey(prefix + candidate, targetLang, preferEnglishDef);
                    if (found is not null)
                        return found;
                }
            }
            else if (sourceLang.IsChinese())
            {
                var found = BinarySearchKey(prefix + trimmed, targetLang, preferEnglishDef);
                if (found is not null)
                    return found;

                string simp = _toSimplified(trimmed);
                if (!string.Equals(simp, trimmed, StringComparison.Ordinal))
                {
                    found = BinarySearchKey(prefix + simp, targetLang, preferEnglishDef);
                    if (found is not null)
                        return found;
                }
            }
            else if (sourceLang == LanguageCode.Ja)
            {
                var found = BinarySearchKey(prefix + trimmed, targetLang, preferEnglishDef);
                if (found is not null)
                    return found;
            }
            else if (sourceLang is LanguageCode.Es or LanguageCode.Fr or LanguageCode.De)
            {
                string lower = trimmed.ToLowerInvariant();
                var found = BinarySearchKey(prefix + lower, targetLang, preferEnglishDef);
                if (found is not null)
                    return found;

                if (!string.Equals(lower, trimmed, StringComparison.Ordinal))
                {
                    found = BinarySearchKey(prefix + trimmed, targetLang, preferEnglishDef);
                    if (found is not null)
                        return found;
                }
            }
        }

        return null;
    }

    private DictionaryEntry? BinarySearchKey(string prefixedKey, LanguageCode targetLang, bool preferEnglishDef = false)
    {
        byte[] targetBytes = Encoding.UTF8.GetBytes(prefixedKey);
        int low = 0;
        int high = EntryCount - 1;

        while (low <= high)
        {
            int mid = low + ((high - low) / 2);
            _stream.Seek(_indexOffset + (long)mid * IndexEntrySize, SeekOrigin.Begin);

            uint keyOffset = _reader.ReadUInt32();
            ushort keyLen = _reader.ReadUInt16();
            _ = _reader.ReadUInt16(); // flags
            uint valOffset = _reader.ReadUInt32();
            uint valLen = _reader.ReadUInt32();

            _stream.Seek(keyOffset, SeekOrigin.Begin);
            byte[] keyBytes = _reader.ReadBytes(keyLen);

            int cmp = CompareBytesUnsigned(keyBytes, targetBytes);
            if (cmp == 0)
            {
                _stream.Seek(valOffset, SeekOrigin.Begin);
                byte[] valBytes = _reader.ReadBytes((int)valLen);
                return ParsePayload(valBytes, targetLang, preferEnglishDef);
            }
            if (cmp < 0)
                low = mid + 1;
            else
                high = mid - 1;
        }

        return null;
    }

    private DictionaryEntry? ParsePayload(byte[] jsonBytes, LanguageCode targetLang, bool preferEnglishDef = false)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonBytes);
            var root = doc.RootElement;
            string headword = root.TryGetProperty("w", out var wProp) ? wProp.GetString() ?? "" : "";
            string? phonetic = root.TryGetProperty("p", out var pProp) ? pProp.GetString() : null;
            string trans = root.TryGetProperty("t", out var tProp) ? tProp.GetString() ?? "" : "";
            string? eng = root.TryGetProperty("e", out var eProp) ? eProp.GetString() : null;

            string body;
            if (preferEnglishDef)
            {
                body = !string.IsNullOrWhiteSpace(eng) ? eng : string.Empty;
            }
            else
            {
                body = trans;
                if (string.IsNullOrWhiteSpace(body) && !string.IsNullOrWhiteSpace(eng))
                    body = eng;
            }

            if (string.IsNullOrWhiteSpace(body))
                return null;

            if (!preferEnglishDef && targetLang == LanguageCode.ZhHant)
                body = _toTraditional(body);

            return new DictionaryEntry(
                Headword: headword,
                Phonetic: string.IsNullOrWhiteSpace(phonetic) ? null : phonetic,
                Definition: body.Trim(),
                EnglishDefinition: string.IsNullOrWhiteSpace(eng) ? null : eng.Trim(),
                SourceName: SourceName);
        }
        catch
        {
            return null;
        }
    }

    internal static IEnumerable<string> GenerateEnglishCandidates(string word)
    {
        string lower = word.ToLowerInvariant();
        yield return lower;

        if (lower.EndsWith("ies", StringComparison.Ordinal) && lower.Length > 4)
            yield return lower[..^3] + "y";
        if (lower.EndsWith("ves", StringComparison.Ordinal) && lower.Length > 4)
        {
            yield return lower[..^3] + "f";
            yield return lower[..^3] + "fe";
        }
        if (lower.EndsWith("es", StringComparison.Ordinal) && lower.Length > 3)
            yield return lower[..^2];
        if (lower.EndsWith('s') && !lower.EndsWith("ss", StringComparison.Ordinal) && lower.Length > 2)
            yield return lower[..^1];

        if (lower.EndsWith("ied", StringComparison.Ordinal) && lower.Length > 4)
            yield return lower[..^3] + "y";
        if (lower.EndsWith("ed", StringComparison.Ordinal) && lower.Length > 3)
        {
            yield return lower[..^1]; // scrutinized -> scrutinize
            yield return lower[..^2]; // walked -> walk
            if (lower.Length > 4 && lower[^3] == lower[^4])
                yield return lower[..^3]; // stopped -> stop
        }

        if (lower.EndsWith("ing", StringComparison.Ordinal) && lower.Length > 4)
        {
            yield return lower[..^3];       // walking -> walk
            yield return lower[..^3] + "e"; // making -> make
            if (lower.Length > 5 && lower[^4] == lower[^5])
                yield return lower[..^4];   // running -> run
        }

        if (lower.EndsWith("er", StringComparison.Ordinal) && lower.Length > 3)
        {
            yield return lower[..^2];
            yield return lower[..^1];
        }
        if (lower.EndsWith("est", StringComparison.Ordinal) && lower.Length > 4)
        {
            yield return lower[..^3];
            yield return lower[..^2];
        }
    }

    private static int CompareBytesUnsigned(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        int min = Math.Min(a.Length, b.Length);
        for (int i = 0; i < min; i++)
        {
            if (a[i] != b[i])
                return a[i] < b[i] ? -1 : 1;
        }
        return a.Length.CompareTo(b.Length);
    }

    internal static void Build(string outputPath, IEnumerable<(string PrefixedKey, string Word, string? Phonetic, string Definition, string? EngDef)> entries)
    {
        var materialized = entries
            .Select(e =>
            {
                byte[] k = Encoding.UTF8.GetBytes(e.PrefixedKey);
                string payload = JsonSerializer.Serialize(new
                {
                    w = e.Word,
                    p = e.Phonetic ?? "",
                    t = e.Definition,
                    e = e.EngDef ?? ""
                });
                byte[] v = Encoding.UTF8.GetBytes(payload);
                return (KeyBytes: k, ValBytes: v);
            })
            .Where(x => x.KeyBytes.Length > 0 && x.KeyBytes.Length <= ushort.MaxValue)
            .OrderBy(x => x.KeyBytes, ByteSpanComparer.Instance)
            .ToList();

        // Deduplicate keys preserving first occurrence
        var unique = new List<(byte[] KeyBytes, byte[] ValBytes)>(materialized.Count);
        for (int i = 0; i < materialized.Count; i++)
        {
            if (unique.Count == 0 || CompareBytesUnsigned(unique[^1].KeyBytes, materialized[i].KeyBytes) != 0)
                unique.Add(materialized[i]);
        }

        uint entryCount = (uint)unique.Count;
        uint indexOffset = HeaderSize;
        uint dataOffset = indexOffset + entryCount * IndexEntrySize;

        string? dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string tempPath = outputPath + ".tmp";
        try
        {
            using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var bw = new BinaryWriter(fs, Encoding.UTF8))
            {
                // Header
                bw.Write(Encoding.ASCII.GetBytes(Magic));
                bw.Write(entryCount);
                bw.Write(indexOffset);
                bw.Write(dataOffset);

                // Reserve index table space
                bw.Write(new byte[entryCount * IndexEntrySize]);

                var offsets = new (uint KeyOffset, ushort KeyLen, uint ValOffset, uint ValLen)[unique.Count];
                uint cursor = dataOffset;
                for (int i = 0; i < unique.Count; i++)
                {
                    byte[] k = unique[i].KeyBytes;
                    byte[] v = unique[i].ValBytes;
                    uint kOff = cursor;
                    bw.Write(k);
                    cursor += (uint)k.Length;

                    uint vOff = cursor;
                    bw.Write(v);
                    cursor += (uint)v.Length;

                    offsets[i] = (kOff, (ushort)k.Length, vOff, (uint)v.Length);
                }

                fs.Seek(indexOffset, SeekOrigin.Begin);
                for (int i = 0; i < offsets.Length; i++)
                {
                    bw.Write(offsets[i].KeyOffset);
                    bw.Write(offsets[i].KeyLen);
                    bw.Write((ushort)0);
                    bw.Write(offsets[i].ValOffset);
                    bw.Write(offsets[i].ValLen);
                }
            }

            File.Move(tempPath, outputPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
                // Ignore cleanup error.
            }
            throw;
        }
    }

    private sealed class ByteSpanComparer : IComparer<byte[]>
    {
        public static readonly ByteSpanComparer Instance = new();
        public int Compare(byte[]? x, byte[]? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;
            return CompareBytesUnsigned(x, y);
        }
    }

    public void Dispose()
    {
        _reader.Dispose();
        _stream.Dispose();
    }
}
