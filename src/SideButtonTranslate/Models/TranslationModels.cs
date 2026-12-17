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

public sealed record TranslationUpdate(
    bool IsStreaming,
    bool IsError,
    bool IsDictionary,
    string? Headword,
    string? Phonetic,
    string BodyText,
    string? BadgeText = null);
