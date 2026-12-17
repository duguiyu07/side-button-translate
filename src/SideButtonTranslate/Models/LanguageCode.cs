namespace SideButtonTranslate.Models;

public enum LanguageCode
{
    En,
    ZhHans,
    ZhHant,
    Ja,
    Es,
    Fr,
    De,
    Other
}

public static class LanguageCodeExtensions
{
    public static LanguageCode[] SupportedTargetLanguages { get; } =
    {
        LanguageCode.ZhHans,
        LanguageCode.ZhHant,
        LanguageCode.En,
        LanguageCode.Ja,
        LanguageCode.Es,
        LanguageCode.Fr,
        LanguageCode.De
    };

    public static bool IsChinese(this LanguageCode lang) =>
        lang is LanguageCode.ZhHans or LanguageCode.ZhHant;

    public static bool IsLatinScript(this LanguageCode lang) =>
        lang is LanguageCode.En or LanguageCode.Es or LanguageCode.Fr or LanguageCode.De;

    public static string ToDisplayName(this LanguageCode lang) => lang switch
    {
        LanguageCode.ZhHans => "简体中文",
        LanguageCode.ZhHant => "繁體中文",
        LanguageCode.En => "English",
        LanguageCode.Ja => "日本語",
        LanguageCode.Es => "Español",
        LanguageCode.Fr => "Français",
        LanguageCode.De => "Deutsch",
        _ => "Other"
    };

    public static string ToPromptName(this LanguageCode lang) => lang switch
    {
        LanguageCode.En => "English",
        LanguageCode.ZhHans => "Simplified Chinese",
        LanguageCode.ZhHant => "Traditional Chinese",
        LanguageCode.Ja => "Japanese",
        LanguageCode.Es => "Spanish",
        LanguageCode.Fr => "French",
        LanguageCode.De => "German",
        _ => "Simplified Chinese"
    };
}
