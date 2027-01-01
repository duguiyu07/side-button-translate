using System.Text;
using System.Text.RegularExpressions;

namespace SideButtonTranslate.Services;

internal abstract record MdBlock;
internal sealed record MdParagraph(IReadOnlyList<MdInline> Inlines) : MdBlock;
internal sealed record MdHeading(int Level, IReadOnlyList<MdInline> Inlines) : MdBlock;
internal sealed record MdCodeBlock(string Language, string Code) : MdBlock;
internal sealed record MdMathBlock(string Latex) : MdBlock;
internal sealed record MdBlockquote(IReadOnlyList<MdBlock> Blocks) : MdBlock;
internal sealed record MdList(bool Ordered, int StartNumber, IReadOnlyList<IReadOnlyList<MdInline>> Items) : MdBlock;
internal sealed record MdHorizontalRule() : MdBlock;
internal sealed record MdTable(IReadOnlyList<IReadOnlyList<MdInline>> Headers, IReadOnlyList<IReadOnlyList<IReadOnlyList<MdInline>>> Rows) : MdBlock;

internal abstract record MdInline;
internal sealed record MdText(string Text) : MdInline;
internal sealed record MdBold(IReadOnlyList<MdInline> Children) : MdInline;
internal sealed record MdItalic(IReadOnlyList<MdInline> Children) : MdInline;
internal sealed record MdBoldItalic(IReadOnlyList<MdInline> Children) : MdInline;
internal sealed record MdStrikethrough(IReadOnlyList<MdInline> Children) : MdInline;
internal sealed record MdInlineCode(string Code) : MdInline;
internal sealed record MdInlineMath(string Latex) : MdInline;
internal sealed record MdLink(string Label, string Url) : MdInline;
internal sealed record MdLineBreak() : MdInline;

internal sealed record SynonymEntry(
    string Word,
    string? Tag,
    string Explanation,
    bool IsFallbackLine = false);

internal static partial class MarkdownParser
{
    [GeneratedRegex(@"^(#{1,4})\s+(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"^(\s*)(?:[-*+]\s+)(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex BulletListRegex();

    [GeneratedRegex(@"^(\s*)(\d+)\.\s+(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex OrderedListRegex();

    [GeneratedRegex(@"^\s*(?:---+|\*\*\*+|___+)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex HorizontalRuleRegex();

    [GeneratedRegex(@"^\s*\|?\s*:?-{2,}:?\s*(?:\|\s*:?-{2,}:?\s*)*\|?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex TableSeparatorRegex();

    [GeneratedRegex(@"^(?:[-*•]\s*|\d+\.\s*)(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex SynonymBulletPrefixRegex();

    [GeneratedRegex(@"^(?<word>.+?)\s*(?:\[(?<tag>[^\]]{1,16})\]|\((?<ptag>[^)]{1,16})\)|（(?<ftag>[^）]{1,16})）)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex SynonymWordAndTagRegex();

    private static readonly HashSet<string> ShortMathKeywords = new(StringComparer.Ordinal)
    {
        "sin", "cos", "tan", "cot", "sec", "csc", "log", "ln", "exp", "lim",
        "max", "min", "sup", "inf", "arg", "det", "dim", "mod", "dx", "dy", "dt", "dz", "dθ"
    };

    /// <summary>
    /// Reassembles math formulas fragmented one symbol per line when copied from
    /// webpage KaTeX/MathJax DOM or PDFs (e.g. "∇\nL\n(\nθ\n)\n=\n∂\nL\n/\n∂\nθ\ni" -> "∇L(θ) = ∂L/∂θi").
    /// Leaves normal multi-line prose, lists, and code completely untouched.
    /// </summary>
    public static string NormalizeBrokenMathLines(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains('\n'))
            return text;

        string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        if (lines.Length < 3)
            return text;

        bool changed = false;
        var output = new List<string>(lines.Length);
        int i = 0;

        while (i < lines.Length)
        {
            if (IsShortMathTokenLine(lines[i]))
            {
                int start = i;
                bool hasMathMarker = false;
                while (i < lines.Length && IsShortMathTokenLine(lines[i]))
                {
                    if (ContainsStrongMathMarker(lines[i].Trim()))
                        hasMathMarker = true;
                    i++;
                }

                int runLen = i - start;
                if (runLen >= 3 && hasMathMarker)
                {
                    string joined = JoinMathTokens(lines, start, runLen);
                    changed = true;

                    // Deduplicate KaTeX double-copy (when preceding line already ends with the same formula)
                    string joinedCompact = RemoveWhitespace(joined);
                    if (output.Count > 0 && joinedCompact.Length >= 4 &&
                        RemoveWhitespace(output[^1]).EndsWith(joinedCompact, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    // Attach inline to preceding incomplete prose line if applicable
                    if (output.Count > 0 && !string.IsNullOrWhiteSpace(output[^1]) && !EndsWithSentenceTerminator(output[^1]))
                    {
                        output[^1] = output[^1].TrimEnd() + " " + joined;
                    }
                    else
                    {
                        output.Add(joined);
                    }

                    // Attach immediately following continuation prose line (e.g. lowercase word or CJK continuation)
                    if (i < lines.Length && IsInlineMathContinuation(lines[i]))
                    {
                        output[^1] = output[^1] + " " + lines[i].TrimStart();
                        i++;
                    }
                    continue;
                }

                for (int k = start; k < i; k++)
                    output.Add(lines[k]);
                continue;
            }

            output.Add(lines[i]);
            i++;
        }

        return changed ? string.Join("\n", output) : text;
    }

    private static bool IsShortMathTokenLine(string rawLine)
    {
        string s = rawLine.Trim();
        if (s.Length == 0 || s.Length > 4)
            return false;

        // Ignore markdown headings / blockquotes / horizontal rules (allow bare +/-/* operators inside math runs)
        if (s is ">" or "#" or "##" or "---" or "***")
            return false;

        if (ShortMathKeywords.Contains(s))
            return true;

        int codePoints = 0;
        for (int idx = 0; idx < s.Length; idx++)
        {
            char ch = s[idx];
            if (char.IsWhiteSpace(ch))
                return false;

            if (char.IsHighSurrogate(ch) && idx + 1 < s.Length && char.IsLowSurrogate(s[idx + 1]))
            {
                int cp = char.ConvertToUtf32(ch, s[idx + 1]);
                // Unicode Mathematical Alphanumeric Symbols (U+1D400..U+1D7FF)
                if (cp is < 0x1D400 or > 0x1D7FF)
                    return false;
                idx++;
                codePoints++;
                continue;
            }

            if (!IsMathTokenChar(ch))
                return false;
            codePoints++;
        }

        return codePoints is >= 1 and <= 3;
    }

    private static bool IsMathTokenChar(char ch) =>
        ch is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9')
           or '(' or ')' or '[' or ']' or '{' or '}' or '|' or '/' or '\\' or ',' or '.' or '\'' or '′' or '^' or '_' or '!'
           or '=' or '+' or '-' or '−' or '*' or '∗' or '×' or '÷' or '±' or '∓' or '·' or '<' or '>'
           or '≤' or '≥' or '≠' or '≈' or '≡' or '∼' or '∝' or '∈' or '∉' or '⊂' or '⊃' or '⊆' or '⊇'
           or '∪' or '∩' or '∧' or '∨' or '¬' or '∀' or '∃' or '∅' or '∞' or '∂' or '∇' or '∑' or '∏' or '∫' or '√'
           or '→' or '←' or '↔' or '⇒' or '⇐' or '⇔' or '↦' or '⟨' or '⟩' or '‖' or '⊥' or '∥'
           or (>= '\u0391' and <= '\u03C9') // Greek letters
           or (>= '\u2100' and <= '\u214F'); // Letterlike symbols (ℒ, ℝ, ℂ, ℕ, ℤ, etc.)

    private static bool ContainsStrongMathMarker(string token)
    {
        for (int idx = 0; idx < token.Length; idx++)
        {
            char ch = token[idx];
            if (char.IsHighSurrogate(ch) && idx + 1 < token.Length && char.IsLowSurrogate(token[idx + 1]))
            {
                int cp = char.ConvertToUtf32(ch, token[idx + 1]);
                if (cp is >= 0x1D400 and <= 0x1D7FF)
                    return true;
                idx++;
                continue;
            }

            if (ch is '=' or '+' or '−' or '/' or '×' or '÷' or '±' or '·' or '<' or '>'
                   or '≤' or '≥' or '≠' or '≈' or '≡' or '∈' or '∉' or '⊂' or '⊆' or '∞'
                   or '∂' or '∇' or '∑' or '∏' or '∫' or '√' or '→' or '⇒' or '⇔' or '^' or '_'
                   or '(' or ')' or '[' or ']' or '⟨' or '⟩'
                   or (>= '\u0391' and <= '\u03C9')
                   or (>= '\u2100' and <= '\u214F'))
            {
                return true;
            }
        }
        return false;
    }

    private static string JoinMathTokens(string[] lines, int start, int count)
    {
        var sb = new StringBuilder(count * 2);
        for (int k = 0; k < count; k++)
        {
            string tok = lines[start + k].Trim();
            bool isRelation = tok is "=" or "≤" or "≥" or "≠" or "≈" or "≡" or "∈" or "∉" or "→" or "⇒" or "⇔" or "<" or ">";
            bool isSpacedBinary = tok is "+" or "-" or "−" or "±";

            if (isRelation || (isSpacedBinary && k > 0 && lines[start + k - 1].Trim() is not ("(" or "[" or "{" or "=" or ",")))
            {
                if (sb.Length > 0 && sb[^1] != ' ')
                    sb.Append(' ');
                sb.Append(tok);
                sb.Append(' ');
            }
            else if (tok == ",")
            {
                sb.Append(", ");
            }
            else
            {
                sb.Append(tok);
            }
        }
        return sb.ToString().Trim();
    }

    private static bool EndsWithSentenceTerminator(string line)
    {
        string t = line.TrimEnd();
        if (t.Length == 0)
            return true;
        return t[^1] is '.' or '!' or '?' or '。' or '！' or '？' or ';' or '；' or ':' or '：';
    }

    private static bool IsInlineMathContinuation(string line)
    {
        string t = line.TrimStart();
        if (t.Length == 0)
            return false;
        char first = t[0];
        return char.IsLower(first) || first is ',' or '.' or ';' or ':' or '，' or '。' || LanguageDetector.IsCjkIdeograph(first);
    }

    private static string RemoveWhitespace(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (!char.IsWhiteSpace(c))
                sb.Append(c);
        }
        return sb.ToString();
    }

    public static bool HasRichFormatting(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        // Fast block/delimiter scans
        if (text.Contains("```", StringComparison.Ordinal) ||
            text.Contains("$$", StringComparison.Ordinal) ||
            text.Contains("\\(", StringComparison.Ordinal) ||
            text.Contains("\\[", StringComparison.Ordinal) ||
            text.Contains("**", StringComparison.Ordinal) ||
            text.Contains("~~", StringComparison.Ordinal) ||
            text.Contains('`'))
        {
            return true;
        }

        // Check inline $...$ math (currency-safe)
        if (ContainsInlineDollarMath(text))
            return true;

        // Check Markdown link [text](url)
        int lb = text.IndexOf('[');
        while (lb >= 0)
        {
            int rb = text.IndexOf("](", lb + 1, StringComparison.Ordinal);
            if (rb > lb + 1 && text.IndexOf(')', rb + 2) > rb + 2)
                return true;
            lb = text.IndexOf('[', lb + 1);
        }

        // Check single *italic* (avoiding arithmetic like "2 * 3 * 4")
        if (ContainsItalicAsterisk(text))
            return true;

        // Check block-level markers at line starts
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (HeadingRegex().IsMatch(line) ||
                line.TrimStart().StartsWith("> ", StringComparison.Ordinal) ||
                BulletListRegex().IsMatch(line) ||
                OrderedListRegex().IsMatch(line) ||
                HorizontalRuleRegex().IsMatch(line))
            {
                return true;
            }

            if (i + 1 < lines.Length &&
                line.Contains('|') &&
                TableSeparatorRegex().IsMatch(lines[i + 1]))
            {
                return true;
            }
        }

        return false;
    }

    public static IReadOnlyList<MdBlock> ParseBlocks(string text)
    {
        if (string.IsNullOrEmpty(text))
            return [];

        string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        var blocks = new List<MdBlock>();
        int i = 0;

        while (i < lines.Length)
        {
            string line = lines[i];
            string trimmed = line.Trim();

            if (string.IsNullOrEmpty(trimmed))
            {
                i++;
                continue;
            }

            // 1. Fenced code block ```
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                string lang = trimmed[3..].Trim();
                i++;
                var codeLines = new List<string>();
                while (i < lines.Length && !lines[i].Trim().StartsWith("```", StringComparison.Ordinal))
                {
                    codeLines.Add(lines[i]);
                    i++;
                }
                if (i < lines.Length)
                    i++; // consume closing ```
                blocks.Add(new MdCodeBlock(lang, string.Join("\n", codeLines)));
                continue;
            }

            // 2. Display math block $$ ... $$
            if (trimmed.StartsWith("$$", StringComparison.Ordinal))
            {
                if (trimmed.Length > 4 && trimmed.EndsWith("$$", StringComparison.Ordinal))
                {
                    string latex = trimmed[2..^2].Trim();
                    blocks.Add(new MdMathBlock(latex));
                    i++;
                    continue;
                }

                var mathLines = new List<string>();
                string firstRest = trimmed[2..].Trim();
                if (!string.IsNullOrEmpty(firstRest))
                    mathLines.Add(firstRest);
                i++;

                while (i < lines.Length)
                {
                    string cur = lines[i].Trim();
                    int endIdx = cur.IndexOf("$$", StringComparison.Ordinal);
                    if (endIdx >= 0)
                    {
                        string before = cur[..endIdx].Trim();
                        if (!string.IsNullOrEmpty(before))
                            mathLines.Add(before);
                        i++;
                        break;
                    }
                    mathLines.Add(lines[i]);
                    i++;
                }

                blocks.Add(new MdMathBlock(string.Join("\n", mathLines).Trim()));
                continue;
            }

            // 3. Display math block \[ ... \]
            if (trimmed.StartsWith("\\[", StringComparison.Ordinal))
            {
                if (trimmed.Length > 4 && trimmed.EndsWith("\\]", StringComparison.Ordinal))
                {
                    string latex = trimmed[2..^2].Trim();
                    blocks.Add(new MdMathBlock(latex));
                    i++;
                    continue;
                }

                var mathLines = new List<string>();
                string firstRest = trimmed[2..].Trim();
                if (!string.IsNullOrEmpty(firstRest))
                    mathLines.Add(firstRest);
                i++;

                while (i < lines.Length)
                {
                    string cur = lines[i].Trim();
                    int endIdx = cur.IndexOf("\\]", StringComparison.Ordinal);
                    if (endIdx >= 0)
                    {
                        string before = cur[..endIdx].Trim();
                        if (!string.IsNullOrEmpty(before))
                            mathLines.Add(before);
                        i++;
                        break;
                    }
                    mathLines.Add(lines[i]);
                    i++;
                }

                blocks.Add(new MdMathBlock(string.Join("\n", mathLines).Trim()));
                continue;
            }

            // 4. Horizontal rule
            if (HorizontalRuleRegex().IsMatch(trimmed))
            {
                blocks.Add(new MdHorizontalRule());
                i++;
                continue;
            }

            // 5. Heading
            Match headingMatch = HeadingRegex().Match(trimmed);
            if (headingMatch.Success)
            {
                int level = headingMatch.Groups[1].Value.Length;
                string content = headingMatch.Groups[2].Value.Trim();
                blocks.Add(new MdHeading(level, ParseInlines(content)));
                i++;
                continue;
            }

            // 6. Blockquote
            if (trimmed.StartsWith('>'))
            {
                var quoteLines = new List<string>();
                while (i < lines.Length && lines[i].TrimStart().StartsWith('>'))
                {
                    string ql = lines[i].TrimStart()[1..];
                    if (ql.StartsWith(' '))
                        ql = ql[1..];
                    quoteLines.Add(ql);
                    i++;
                }
                blocks.Add(new MdBlockquote(ParseBlocks(string.Join("\n", quoteLines))));
                continue;
            }

            // 7. GFM Pipe Table
            if (line.Contains('|') && i + 1 < lines.Length && TableSeparatorRegex().IsMatch(lines[i + 1]))
            {
                var headers = SplitTableRow(line).Select(cell => ParseInlines(cell)).ToList();
                i += 2; // skip header + separator
                var rows = new List<IReadOnlyList<IReadOnlyList<MdInline>>>();
                while (i < lines.Length && !string.IsNullOrWhiteSpace(lines[i]) && lines[i].Contains('|'))
                {
                    rows.Add(SplitTableRow(lines[i]).Select(cell => ParseInlines(cell)).ToList());
                    i++;
                }
                blocks.Add(new MdTable(headers, rows));
                continue;
            }

            // 8. Unordered list
            if (BulletListRegex().IsMatch(line))
            {
                var items = new List<IReadOnlyList<MdInline>>();
                while (i < lines.Length)
                {
                    Match m = BulletListRegex().Match(lines[i]);
                    if (!m.Success)
                        break;
                    items.Add(ParseInlines(m.Groups[2].Value.Trim()));
                    i++;
                }
                blocks.Add(new MdList(Ordered: false, StartNumber: 1, items));
                continue;
            }

            // 9. Ordered list
            Match ordFirst = OrderedListRegex().Match(line);
            if (ordFirst.Success)
            {
                int startNum = int.TryParse(ordFirst.Groups[2].Value, out int n) ? n : 1;
                var items = new List<IReadOnlyList<MdInline>>();
                while (i < lines.Length)
                {
                    Match m = OrderedListRegex().Match(lines[i]);
                    if (!m.Success)
                        break;
                    items.Add(ParseInlines(m.Groups[3].Value.Trim()));
                    i++;
                }
                blocks.Add(new MdList(Ordered: true, StartNumber: startNum, items));
                continue;
            }

            // 10. Paragraph (collect contiguous non-block lines)
            var paraLines = new List<string>();
            while (i < lines.Length)
            {
                string cur = lines[i];
                string curTrim = cur.Trim();
                if (string.IsNullOrEmpty(curTrim))
                    break;
                if (paraLines.Count > 0 && IsBlockStart(lines, i))
                    break;
                paraLines.Add(cur);
                i++;
            }

            var paraInlines = new List<MdInline>();
            for (int p = 0; p < paraLines.Count; p++)
            {
                if (p > 0)
                    paraInlines.Add(new MdLineBreak());
                paraInlines.AddRange(ParseInlines(paraLines[p]));
            }
            blocks.Add(new MdParagraph(paraInlines));
        }

        return blocks;
    }

    public static IReadOnlyList<MdInline> ParseInlines(string text)
    {
        if (string.IsNullOrEmpty(text))
            return [];

        var result = new List<MdInline>();
        var plain = new StringBuilder();
        int i = 0;

        void FlushPlain()
        {
            if (plain.Length > 0)
            {
                result.Add(new MdText(plain.ToString()));
                plain.Clear();
            }
        }

        while (i < text.Length)
        {
            char c = text[i];

            // Inline \( ... \) LaTeX math
            if (c == '\\' && i + 1 < text.Length && text[i + 1] == '(')
            {
                int close = text.IndexOf("\\)", i + 2, StringComparison.Ordinal);
                if (close > i + 2)
                {
                    FlushPlain();
                    result.Add(new MdInlineMath(text[(i + 2)..close].Trim()));
                    i = close + 2;
                    continue;
                }
            }

            // Inline \[ ... \] embedded mid-line
            if (c == '\\' && i + 1 < text.Length && text[i + 1] == '[')
            {
                int close = text.IndexOf("\\]", i + 2, StringComparison.Ordinal);
                if (close > i + 2)
                {
                    FlushPlain();
                    result.Add(new MdInlineMath(text[(i + 2)..close].Trim()));
                    i = close + 2;
                    continue;
                }
            }

            // Backslash escape for Markdown punctuation
            if (c == '\\' && i + 1 < text.Length && text[i + 1] is '*' or '_' or '`' or '$' or '~' or '[' or ']' or '\\')
            {
                plain.Append(text[i + 1]);
                i += 2;
                continue;
            }

            // Inline $$ ... $$ embedded mid-line
            if (c == '$' && i + 1 < text.Length && text[i + 1] == '$')
            {
                int close = text.IndexOf("$$", i + 2, StringComparison.Ordinal);
                if (close > i + 2)
                {
                    FlushPlain();
                    result.Add(new MdInlineMath(text[(i + 2)..close].Trim()));
                    i = close + 2;
                    continue;
                }
            }

            // Inline $ ... $ math (currency-safe)
            if (c == '$' && TryFindInlineDollarMathEnd(text, i, out int mathEnd))
            {
                FlushPlain();
                result.Add(new MdInlineMath(text[(i + 1)..mathEnd].Trim()));
                i = mathEnd + 1;
                continue;
            }

            // Inline code ` ... `
            if (c == '`')
            {
                int close = text.IndexOf('`', i + 1);
                if (close > i + 1)
                {
                    FlushPlain();
                    result.Add(new MdInlineCode(text[(i + 1)..close]));
                    i = close + 1;
                    continue;
                }
            }

            // Bold+Italic *** ... ***
            if (c == '*' && i + 2 < text.Length && text[i + 1] == '*' && text[i + 2] == '*')
            {
                int close = text.IndexOf("***", i + 3, StringComparison.Ordinal);
                if (close > i + 3)
                {
                    FlushPlain();
                    result.Add(new MdBoldItalic(ParseInlines(text[(i + 3)..close])));
                    i = close + 3;
                    continue;
                }
            }

            // Bold ** ... **
            if (c == '*' && i + 1 < text.Length && text[i + 1] == '*')
            {
                int close = text.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (close > i + 2)
                {
                    FlushPlain();
                    result.Add(new MdBold(ParseInlines(text[(i + 2)..close])));
                    i = close + 2;
                    continue;
                }
            }

            // Bold __ ... __ (word boundary)
            if (c == '_' && i + 1 < text.Length && text[i + 1] == '_' &&
                (i == 0 || !char.IsLetterOrDigit(text[i - 1])))
            {
                int close = text.IndexOf("__", i + 2, StringComparison.Ordinal);
                if (close > i + 2 && (close + 2 >= text.Length || !char.IsLetterOrDigit(text[close + 2])))
                {
                    FlushPlain();
                    result.Add(new MdBold(ParseInlines(text[(i + 2)..close])));
                    i = close + 2;
                    continue;
                }
            }

            // Strikethrough ~~ ... ~~
            if (c == '~' && i + 1 < text.Length && text[i + 1] == '~')
            {
                int close = text.IndexOf("~~", i + 2, StringComparison.Ordinal);
                if (close > i + 2)
                {
                    FlushPlain();
                    result.Add(new MdStrikethrough(ParseInlines(text[(i + 2)..close])));
                    i = close + 2;
                    continue;
                }
            }

            // Italic * ... * (not followed by space, closing not preceded by space)
            if (c == '*' && i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]) && text[i + 1] != '*')
            {
                int close = FindSingleAsteriskClose(text, i + 1);
                if (close > i + 1)
                {
                    FlushPlain();
                    result.Add(new MdItalic(ParseInlines(text[(i + 1)..close])));
                    i = close + 1;
                    continue;
                }
            }

            // Link [label](url)
            if (c == '[')
            {
                int closeBracket = text.IndexOf(']', i + 1);
                if (closeBracket > i + 1 && closeBracket + 1 < text.Length && text[closeBracket + 1] == '(')
                {
                    int closeParen = text.IndexOf(')', closeBracket + 2);
                    if (closeParen > closeBracket + 2)
                    {
                        string label = text[(i + 1)..closeBracket];
                        string url = text[(closeBracket + 2)..closeParen].Trim();
                        FlushPlain();
                        result.Add(new MdLink(label, url));
                        i = closeParen + 1;
                        continue;
                    }
                }
            }

            plain.Append(c);
            i++;
        }

        FlushPlain();
        return result;
    }

    public static IReadOnlyList<SynonymEntry> ParseSynonyms(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];

        string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var entries = new List<SynonymEntry>();

        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (string.IsNullOrEmpty(line))
                continue;

            Match bulletMatch = SynonymBulletPrefixRegex().Match(line);
            string body = bulletMatch.Success ? bulletMatch.Groups[1].Value.Trim() : line;

            // Split on full-width colon '：', ASCII colon ':', or separator '—' / '·' / '|'
            int sepIdx = FindSynonymSeparator(body);
            if (sepIdx > 0)
            {
                string left = body[..sepIdx].Trim();
                string explanation = body[(sepIdx + 1)..].Trim().TrimStart('—', '-', '·', ' ');
                // Strip trailing period for crisp presentation
                if (explanation.EndsWith('。') && explanation.IndexOf('。') == explanation.Length - 1)
                    explanation = explanation[..^1];

                (string word, string? tag) = ExtractWordAndTag(left);
                if (!string.IsNullOrEmpty(word))
                {
                    entries.Add(new SynonymEntry(word, tag, explanation));
                    continue;
                }
            }

            // Streaming partial line like "- **landsc" or "- **landscape** [常"
            if (bulletMatch.Success && body.StartsWith("**", StringComparison.Ordinal))
            {
                string partial = StripMarkdownBoldMarkers(body);
                (string word, string? tag) = ExtractWordAndTag(partial);
                if (!string.IsNullOrEmpty(word))
                {
                    entries.Add(new SynonymEntry(word, tag, string.Empty));
                    continue;
                }
            }

            entries.Add(new SynonymEntry(string.Empty, null, line, IsFallbackLine: true));
        }

        return entries;
    }

    private static int FindSynonymSeparator(string body)
    {
        int fullColon = body.IndexOf('：');
        int asciiColon = body.IndexOf(':');
        if (fullColon > 0 && (asciiColon < 0 || fullColon < asciiColon))
            return fullColon;
        if (asciiColon > 0)
            return asciiColon;

        int emDash = body.IndexOf('—');
        if (emDash > 0)
            return emDash;

        int pipe = body.IndexOf('|');
        if (pipe > 0)
            return pipe;

        return -1;
    }

    private static (string Word, string? Tag) ExtractWordAndTag(string rawLeft)
    {
        string cleaned = StripMarkdownBoldMarkers(rawLeft).Trim();
        // Handle incomplete streaming bracket like "landscape [常"
        int openBracket = cleaned.IndexOf('[');
        if (openBracket > 0 && cleaned.IndexOf(']', openBracket) < 0)
        {
            string w = cleaned[..openBracket].Trim();
            string partialTag = cleaned[(openBracket + 1)..].Trim();
            return (w, string.IsNullOrEmpty(partialTag) ? null : partialTag);
        }

        Match m = SynonymWordAndTagRegex().Match(cleaned);
        if (m.Success)
        {
            string word = m.Groups["word"].Value.Trim();
            string tag = m.Groups["tag"].Success
                ? m.Groups["tag"].Value.Trim()
                : (m.Groups["ptag"].Success ? m.Groups["ptag"].Value.Trim() : m.Groups["ftag"].Value.Trim());
            return (word, string.IsNullOrEmpty(tag) ? null : tag);
        }

        return (cleaned, null);
    }

    private static string StripMarkdownBoldMarkers(string text) =>
        text.Replace("**", string.Empty, StringComparison.Ordinal)
            .Replace("__", string.Empty, StringComparison.Ordinal)
            .Trim('`', ' ');

    private static bool IsBlockStart(string[] lines, int index)
    {
        string line = lines[index];
        string trimmed = line.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal) ||
            trimmed.StartsWith("$$", StringComparison.Ordinal) ||
            trimmed.StartsWith("\\[", StringComparison.Ordinal) ||
            trimmed.StartsWith('>') ||
            HeadingRegex().IsMatch(trimmed) ||
            HorizontalRuleRegex().IsMatch(trimmed) ||
            BulletListRegex().IsMatch(line) ||
            OrderedListRegex().IsMatch(line))
        {
            return true;
        }

        return line.Contains('|') &&
               index + 1 < lines.Length &&
               TableSeparatorRegex().IsMatch(lines[index + 1]);
    }

    private static List<string> SplitTableRow(string line)
    {
        string trimmed = line.Trim();
        if (trimmed.StartsWith('|'))
            trimmed = trimmed[1..];
        if (trimmed.EndsWith('|'))
            trimmed = trimmed[..^1];

        return trimmed.Split('|').Select(c => c.Trim()).ToList();
    }

    private static bool ContainsInlineDollarMath(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length)
            {
                i++;
                continue;
            }
            if (text[i] == '$' && TryFindInlineDollarMathEnd(text, i, out _))
                return true;
        }
        return false;
    }

    private static bool TryFindInlineDollarMathEnd(string text, int openIndex, out int closeIndex)
    {
        closeIndex = -1;
        if (openIndex >= text.Length || text[openIndex] != '$')
            return false;
        if (openIndex > 0 && text[openIndex - 1] == '\\')
            return false;
        if (openIndex + 1 >= text.Length || text[openIndex + 1] == '$' || char.IsWhiteSpace(text[openIndex + 1]))
            return false;

        for (int j = openIndex + 1; j < text.Length; j++)
        {
            if (text[j] == '\n')
                return false;
            if (text[j] == '\\' && j + 1 < text.Length)
            {
                j++;
                continue;
            }
            if (text[j] == '$')
            {
                if (j == openIndex + 1 || char.IsWhiteSpace(text[j - 1]))
                    return false;
                // Avoid matching currency like "$5 and $10" where closing '$' is immediately followed by a digit
                if (j + 1 < text.Length && char.IsDigit(text[j + 1]))
                    return false;
                closeIndex = j;
                return true;
            }
        }
        return false;
    }

    private static bool ContainsItalicAsterisk(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '*' &&
                (i == 0 || text[i - 1] != '*') &&
                i + 1 < text.Length &&
                text[i + 1] != '*' &&
                !char.IsWhiteSpace(text[i + 1]))
            {
                if (FindSingleAsteriskClose(text, i + 1) > i + 1)
                    return true;
            }
        }
        return false;
    }

    private static int FindSingleAsteriskClose(string text, int startAfterOpen)
    {
        for (int j = startAfterOpen; j < text.Length; j++)
        {
            if (text[j] == '\\' && j + 1 < text.Length)
            {
                j++;
                continue;
            }
            if (text[j] == '\n')
                return -1;
            if (text[j] == '*')
            {
                if (j + 1 < text.Length && text[j + 1] == '*')
                {
                    j++;
                    continue;
                }
                if (j > startAfterOpen && !char.IsWhiteSpace(text[j - 1]))
                    return j;
            }
        }
        return -1;
    }
}
