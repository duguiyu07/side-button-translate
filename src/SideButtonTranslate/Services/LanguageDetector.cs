using System.Text.RegularExpressions;
using SideButtonTranslate.Models;
using SideButtonTranslate.Native;

namespace SideButtonTranslate.Services;

internal sealed partial class LanguageDetector
{
    private readonly Func<string, string> _toSimplified;
    private readonly Func<string, string> _toTraditional;

    [GeneratedRegex(@"^[\p{L}]+([-'][\p{L}]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex LatinWordRegex();

    [GeneratedRegex(@"[\p{L}']+", RegexOptions.CultureInvariant)]
    private static partial Regex LatinTokenRegex();

    private static readonly HashSet<string> EnStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "is", "are", "was", "were", "be", "been", "have", "has", "had",
        "this", "that", "these", "those", "with", "from", "for", "not", "but", "you",
        "your", "they", "their", "which", "what", "when", "where", "who", "how", "can",
        "will", "would", "could", "should", "into", "about", "there", "here", "just",
        "hello", "thanks", "world", "please", "because", "between", "through", "before"
    };

    private static readonly HashSet<string> EsStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "el", "la", "los", "las", "un", "una", "unos", "unas", "y", "o", "pero", "que",
        "de", "del", "en", "con", "por", "para", "sin", "sobre", "entre", "es", "son",
        "está", "están", "ser", "estar", "fue", "muy", "más", "como", "cuando", "donde",
        "hola", "gracias", "buenos", "buenas", "mundo", "tiempo", "trabajo", "casa", "amigo",
        "esto", "esta", "este", "ese", "esa", "todo", "todos", "porque", "también", "sí"
    };

    private static readonly HashSet<string> FrStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "le", "la", "les", "un", "une", "des", "du", "et", "ou", "mais", "donc", "que",
        "qui", "dans", "avec", "pour", "par", "sur", "sans", "sous", "entre", "est", "sont",
        "être", "avoir", "fait", "très", "plus", "comme", "quand", "où", "ce", "cette", "ces",
        "bonjour", "merci", "salut", "monde", "toujours", "jamais", "temps", "travail", "maison",
        "tout", "tous", "nous", "vous", "ils", "elles", "je", "tu", "il", "elle", "aussi", "oui"
    };

    private static readonly HashSet<string> DeStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "der", "die", "das", "ein", "eine", "einen", "einem", "einer", "und", "oder", "aber",
        "ist", "sind", "war", "waren", "sein", "haben", "hat", "mit", "für", "auf", "aus",
        "bei", "nach", "von", "zu", "zum", "zur", "über", "unter", "nicht", "kein", "keine",
        "wie", "was", "wer", "wo", "wann", "wenn", "weil", "dass", "ich", "du", "wir", "ihr",
        "sie", "es", "hallo", "danke", "bitte", "welt", "zeit", "arbeit", "haus", "gut", "sehr"
    };

    public LanguageDetector(
        Func<string, string>? toSimplified = null,
        Func<string, string>? toTraditional = null)
    {
        _toSimplified = toSimplified ?? Win32Methods.ToSimplifiedChinese;
        _toTraditional = toTraditional ?? Win32Methods.ToTraditionalChinese;
    }

    public LanguageCode DetectLanguage(string text, LanguageCode myLang, LanguageCode secondLang)
    {
        if (string.IsNullOrWhiteSpace(text))
            return LanguageCode.Other;

        int cjkCount = 0;
        int kanaCount = 0;
        int hangulCount = 0;
        int otherScriptCount = 0;
        int asciiLatinCount = 0;
        int diacriticLatinCount = 0;

        foreach (char ch in text)
        {
            if (char.IsWhiteSpace(ch) || char.IsDigit(ch) || char.IsPunctuation(ch) || char.IsSymbol(ch))
                continue;

            if (IsCjkIdeograph(ch))
                cjkCount++;
            else if (IsKana(ch))
                kanaCount++;
            else if (ch is >= '\uAC00' and <= '\uD7AF' or >= '\u1100' and <= '\u11FF')
                hangulCount++;
            else if (ch is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z'))
                asciiLatinCount++;
            else if (ch is >= '\u00C0' and <= '\u024F')
                diacriticLatinCount++;
            else if (char.IsLetter(ch))
                otherScriptCount++;
        }

        // Japanese Kana (with or without Kanji)
        if (kanaCount > 0)
            return LanguageCode.Ja;

        // Korean Hangul
        if (hangulCount > 0)
            return LanguageCode.Other;

        int totalLetters = cjkCount + asciiLatinCount + diacriticLatinCount + otherScriptCount;
        if (totalLetters == 0)
            return LanguageCode.Other;

        if (otherScriptCount > 0 && otherScriptCount * 4 >= totalLetters)
            return LanguageCode.Other;

        if (cjkCount > 0 && cjkCount >= asciiLatinCount)
        {
            // Pure Kanji/Hanzi without Kana: if Japanese is configured and neither A nor B is Chinese, treat as Japanese
            bool anyChineseConfigured = myLang.IsChinese() || secondLang.IsChinese();
            bool jaConfigured = myLang == LanguageCode.Ja || secondLang == LanguageCode.Ja;
            if (jaConfigured && !anyChineseConfigured)
                return LanguageCode.Ja;

            return DetectChineseVariant(text, myLang, secondLang);
        }

        int latinTotal = asciiLatinCount + diacriticLatinCount;
        if (latinTotal > 0)
        {
            return DetectLatinLanguage(text, myLang, secondLang);
        }

        return LanguageCode.Other;
    }

    private static LanguageCode DetectLatinLanguage(string text, LanguageCode myLang, LanguageCode secondLang)
    {
        // Characters strongly outside En/Es/Fr/De (Polish, Nordic, Czech, Turkish, etc.)
        if (text.IndexOfAny(['ł', 'Ł', 'ø', 'Ø', 'å', 'Å', 'ğ', 'ş', 'ž', 'č', 'ř', 'ę', 'ą']) >= 0)
            return LanguageCode.Other;

        int enScore = 0;
        int esScore = 0;
        int frScore = 0;
        int deScore = 0;

        foreach (char ch in text)
        {
            switch (ch)
            {
                case 'ß':
                    deScore += 6;
                    break;
                case 'ä' or 'ö' or 'ü' or 'Ä' or 'Ö' or 'Ü':
                    deScore += 3;
                    break;
                case 'ñ' or 'Ñ' or '¿' or '¡':
                    esScore += 6;
                    break;
                case 'á' or 'í' or 'ó' or 'ú' or 'Á' or 'Í' or 'Ó' or 'Ú':
                    esScore += 2;
                    break;
                case 'ç' or 'Ç' or 'œ' or 'Œ' or 'ê' or 'è' or 'ë' or 'î' or 'ï' or 'ô' or 'ù' or 'û' or 'à' or 'â' or 'Ê' or 'È' or 'À' or 'Â':
                    frScore += 3;
                    break;
                case 'é' or 'É':
                    frScore += 1;
                    esScore += 1;
                    break;
            }
        }

        string lower = text.ToLowerInvariant();
        if (lower.Contains("l'", StringComparison.Ordinal) ||
            lower.Contains("d'", StringComparison.Ordinal) ||
            lower.Contains("c'", StringComparison.Ordinal) ||
            lower.Contains("j'", StringComparison.Ordinal) ||
            lower.Contains("n'", StringComparison.Ordinal) ||
            lower.Contains("qu'", StringComparison.Ordinal) ||
            lower.Contains("s'", StringComparison.Ordinal))
        {
            frScore += 3;
        }

        foreach (Match m in LatinTokenRegex().Matches(lower))
        {
            string tok = m.Value;
            if (tok.Length < 2)
                continue;

            if (EnStopWords.Contains(tok)) enScore += 3;
            if (EsStopWords.Contains(tok)) esScore += 3;
            if (FrStopWords.Contains(tok)) frScore += 3;
            if (DeStopWords.Contains(tok)) deScore += 3;

            if (tok.EndsWith("ung", StringComparison.Ordinal) ||
                tok.EndsWith("heit", StringComparison.Ordinal) ||
                tok.EndsWith("keit", StringComparison.Ordinal) ||
                tok.EndsWith("schaft", StringComparison.Ordinal))
                deScore += 2;

            if (tok.EndsWith("ción", StringComparison.Ordinal) ||
                tok.EndsWith("sión", StringComparison.Ordinal) ||
                tok.EndsWith("iendo", StringComparison.Ordinal) ||
                tok.EndsWith("ando", StringComparison.Ordinal))
                esScore += 2;

            if (tok.EndsWith("eux", StringComparison.Ordinal) ||
                tok.EndsWith("euse", StringComparison.Ordinal) ||
                tok.EndsWith("ement", StringComparison.Ordinal))
                frScore += 1;
        }

        var scores = new (LanguageCode Lang, int Score)[]
        {
            (LanguageCode.En, enScore),
            (LanguageCode.Es, esScore),
            (LanguageCode.Fr, frScore),
            (LanguageCode.De, deScore)
        };

        var best = scores.OrderByDescending(x => x.Score).ToArray();
        if (best[0].Score > 0 && best[0].Score > best[1].Score)
            return best[0].Lang;

        // Ambiguous / neutral single Latin word (e.g. "scrutiny", "cafe", "hotel")
        if (myLang == LanguageCode.En || secondLang == LanguageCode.En)
            return LanguageCode.En;

        bool myLatin = myLang.IsLatinScript();
        bool secondLatin = secondLang.IsLatinScript();
        if (myLatin && !secondLatin) return myLang;
        if (!myLatin && secondLatin) return secondLang;
        if (best[0].Score > 0) return best[0].Lang;

        return LanguageCode.En;
    }

    private LanguageCode DetectChineseVariant(string text, LanguageCode myLang, LanguageCode secondLang)
    {
        string simp = _toSimplified(text);
        string trad = _toTraditional(text);

        int diffFromSimp = CountCharDiff(text, simp);
        int diffFromTrad = CountCharDiff(text, trad);

        if (diffFromSimp > diffFromTrad)
            return LanguageCode.ZhHant;
        if (diffFromTrad > diffFromSimp)
            return LanguageCode.ZhHans;

        if (myLang.IsChinese() && !secondLang.IsChinese())
            return myLang;
        if (!myLang.IsChinese() && secondLang.IsChinese())
            return secondLang;
        if (myLang.IsChinese())
            return myLang;

        return LanguageCode.ZhHans;
    }

    public bool IsSingleWord(string text, LanguageCode detectedLang)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        string trimmed = text.Trim();
        if (trimmed.Contains('\r') || trimmed.Contains('\n'))
            return false;

        if (detectedLang.IsLatinScript())
        {
            return trimmed.Length <= 45 && LatinWordRegex().IsMatch(trimmed);
        }

        if (detectedLang.IsChinese())
        {
            if (trimmed.Length is < 1 or > 4)
                return false;

            foreach (char ch in trimmed)
            {
                if (!IsCjkIdeograph(ch))
                    return false;
            }
            return true;
        }

        if (detectedLang == LanguageCode.Ja)
        {
            if (trimmed.Length is < 1 or > 12)
                return false;

            foreach (char ch in trimmed)
            {
                if (!IsCjkIdeograph(ch) && !IsKana(ch) && ch != 'ー' && ch != '々')
                    return false;
            }
            return true;
        }

        return false;
    }

    public TranslationPlan PlanQuery(string rawText, LanguageCode myLang, LanguageCode secondLang)
    {
        string clean = MarkdownParser.NormalizeBrokenMathLines(rawText.Trim());
        LanguageCode detected = DetectLanguage(clean, myLang, secondLang);

        LanguageCode target;
        QueryMode mode;

        if (detected == myLang)
        {
            target = secondLang;
            mode = IsSingleWord(clean, detected)
                ? QueryMode.MyLanguageWordSynonyms
                : QueryMode.SentenceLlmTranslation;
        }
        else if (detected == secondLang)
        {
            target = myLang;
            mode = IsSingleWord(clean, detected)
                ? QueryMode.SecondLanguageWordDict
                : QueryMode.SentenceLlmTranslation;
        }
        else
        {
            // Language outside A and B -> always translate to My Language (A)
            target = myLang;
            mode = QueryMode.SentenceLlmTranslation;
        }

        return new TranslationPlan(clean, detected, target, mode);
    }

    private static int CountCharDiff(string a, string b)
    {
        int len = Math.Min(a.Length, b.Length);
        int diff = Math.Abs(a.Length - b.Length);
        for (int i = 0; i < len; i++)
        {
            if (a[i] != b[i])
                diff++;
        }
        return diff;
    }

    public static bool IsCjkIdeograph(char ch) =>
        ch is (>= '\u4E00' and <= '\u9FFF') or (>= '\u3400' and <= '\u4DBF');

    public static bool IsKana(char ch) =>
        ch is (>= '\u3040' and <= '\u30FF') or (>= '\u31F0' and <= '\u31FF') or (>= '\uFF65' and <= '\uFF9F');
}
