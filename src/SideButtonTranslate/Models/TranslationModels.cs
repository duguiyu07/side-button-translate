using System.Windows;

namespace SideButtonTranslate.Models;

public enum QueryMode
{
    SecondLanguageWordDict,
    MyLanguageWordSynonyms,
    SentenceLlmTranslation
}

public sealed record CapturedSelection(
    string Text,
    Rect? PhysicalSelectionRect,
    Point PhysicalCursorPoint,
    bool HasText);

public sealed record TranslationPlan(
    string SourceText,
    LanguageCode DetectedLanguage,
    LanguageCode TargetLanguage,
    QueryMode Mode);

public sealed record DictionaryEntry(
    string Headword,
    string? Phonetic,
    string Definition,
    string? EnglishDefinition,
    string SourceName);

public sealed record LocalDictionaryInfo(
    string Id,
    string Name,
    string FilePath,
    int EntryCount,
    long FileSizeBytes,
    bool IsBundled);

public enum PresetDictionaryFormat
{
    EcdictCsv,
    CedictGz,
    JmdictGitHubZip,
    CompactWiktionaryJsonl,
    FreeDictTeiXml
}

public sealed record PresetDictionaryInfo(
    string Id,
    string FileName,
    LanguageCode SourceLanguage,
    LanguageCode TargetLanguage,
    string PairBadge,
    string SourceTag,
    string ApproxSizeText,
    PresetDictionaryFormat Format,
    string DownloadUrl,
    string? FallbackUrl = null);

public sealed record DictionaryDownloadProgress(
    string PresetId,
    bool IsIndexing,
    long BytesReceived,
    long? TotalBytes,
    double? Percentage);

public sealed record TranslationUpdate(
    bool IsStreaming,
    bool IsError,
    bool IsDictionary,
    string? Headword,
    string? Phonetic,
    string BodyText,
    string? BadgeText = null,
    string? SourceText = null,
    bool IsSynonyms = false);

public sealed record PinnedTranslationData(
    string SourceText,
    string TranslatedText,
    bool IsDictionary,
    string? Headword,
    string? Phonetic,
    double InitialLeft,
    double InitialTop,
    double FontSize,
    bool IsSynonyms = false);
