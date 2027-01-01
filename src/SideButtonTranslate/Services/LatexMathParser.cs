using System.Text;

namespace SideButtonTranslate.Services;

internal abstract record MathNode;

internal sealed record MathSequence(IReadOnlyList<MathNode> Items) : MathNode;
internal sealed record MathIdentifier(string Text, bool Italic = true) : MathNode;
internal sealed record MathNumber(string Value) : MathNode;
internal sealed record MathOperator(string Symbol, bool IsBigOperator = false, bool PreferLimitsAboveBelow = false) : MathNode;
internal sealed record MathText(string Text, MathFontStyle Style = MathFontStyle.Roman) : MathNode;
internal sealed record MathSpace(double EmWidth) : MathNode;
internal sealed record MathFraction(MathNode Numerator, MathNode Denominator, bool ShowBar = true, bool IsDisplayStyle = false) : MathNode;
internal sealed record MathSqrt(MathNode Radicand, MathNode? Index = null) : MathNode;
internal sealed record MathScript(MathNode Base, MathNode? Subscript, MathNode? Superscript, bool ForceLimits = false, bool ForceNoLimits = false) : MathNode;
internal sealed record MathAccent(MathNode Base, MathAccentKind Kind) : MathNode;
internal sealed record MathDelimited(string Left, MathNode Content, string Right) : MathNode;
internal sealed record MathMatrix(string Environment, IReadOnlyList<IReadOnlyList<MathNode>> Rows) : MathNode;
internal sealed record MathStyled(MathNode Content, MathFontStyle Style) : MathNode;

internal enum MathFontStyle
{
    Default,
    Roman,
    Bold,
    Italic,
    Blackboard,
    Calligraphic,
    Monospace
}

internal enum MathAccentKind
{
    Hat,
    Tilde,
    Bar,
    Overline,
    Underline,
    Vec,
    Dot,
    DDot,
    Overbrace,
    Underbrace
}

internal static class LatexMathParser
{
    private static readonly Dictionary<string, string> Symbols = new(StringComparer.Ordinal)
    {
        // Lowercase Greek
        ["alpha"] = "α", ["beta"] = "β", ["gamma"] = "γ", ["delta"] = "δ",
        ["epsilon"] = "ϵ", ["varepsilon"] = "ε", ["zeta"] = "ζ", ["eta"] = "η",
        ["theta"] = "θ", ["vartheta"] = "ϑ", ["iota"] = "ι", ["kappa"] = "κ",
        ["lambda"] = "λ", ["mu"] = "μ", ["nu"] = "ν", ["xi"] = "ξ",
        ["omicron"] = "ο", ["pi"] = "π", ["varpi"] = "ϖ", ["rho"] = "ρ",
        ["varrho"] = "ϱ", ["sigma"] = "σ", ["varsigma"] = "ς", ["tau"] = "τ",
        ["upsilon"] = "υ", ["phi"] = "ϕ", ["varphi"] = "φ", ["chi"] = "χ",
        ["psi"] = "ψ", ["omega"] = "ω",

        // Uppercase Greek
        ["Gamma"] = "Γ", ["Delta"] = "Δ", ["Theta"] = "Θ", ["Lambda"] = "Λ",
        ["Xi"] = "Ξ", ["Pi"] = "Π", ["Sigma"] = "Σ", ["Upsilon"] = "Υ",
        ["Phi"] = "Φ", ["Psi"] = "Ψ", ["Omega"] = "Ω",

        // Relations & comparisons
        ["le"] = "≤", ["leq"] = "≤", ["leqslant"] = "⩽",
        ["ge"] = "≥", ["geq"] = "≥", ["geqslant"] = "⩾",
        ["ne"] = "≠", ["neq"] = "≠",
        ["approx"] = "≈", ["equiv"] = "≡", ["sim"] = "∼", ["simeq"] = "≃",
        ["cong"] = "≅", ["propto"] = "∝", ["doteq"] = "≐", ["triangleq"] = "≜",
        ["ll"] = "≪", ["gg"] = "≫", ["prec"] = "≺", ["succ"] = "≻",
        ["preceq"] = "⪯", ["succeq"] = "⪰",
        ["in"] = "∈", ["notin"] = "∉", ["ni"] = "∋",
        ["subset"] = "⊂", ["supset"] = "⊃", ["subseteq"] = "⊆", ["supseteq"] = "⊇",
        ["nsubseteq"] = "⊈", ["nsupseteq"] = "⊉", ["subsetneq"] = "⊊",
        ["perp"] = "⊥", ["parallel"] = "∥", ["mid"] = "∣", ["nmid"] = "∤",
        ["vdash"] = "⊢", ["dashv"] = "⊣", ["models"] = "⊨", ["bowtie"] = "⋈",

        // Binary operators
        ["pm"] = "±", ["mp"] = "∓", ["times"] = "×", ["div"] = "÷",
        ["cdot"] = "·", ["ast"] = "∗", ["star"] = "⋆", ["circ"] = "∘", ["bullet"] = "•",
        ["oplus"] = "⊕", ["ominus"] = "⊖", ["otimes"] = "⊗", ["oslash"] = "⊘", ["odot"] = "⊙",
        ["cup"] = "∪", ["cap"] = "∩", ["setminus"] = "∖", ["uplus"] = "⊎", ["sqcap"] = "⊓", ["sqcup"] = "⊔",
        ["wedge"] = "∧", ["land"] = "∧", ["vee"] = "∨", ["lor"] = "∨",
        ["neg"] = "¬", ["lnot"] = "¬", ["triangleleft"] = "◁", ["triangleright"] = "▷",

        // Dots & punctuation
        ["cdots"] = "⋯", ["ldots"] = "…", ["dots"] = "…", ["vdots"] = "⋮", ["ddots"] = "⋱",
        ["colon"] = ":",

        // Logic, sets & calculus symbols
        ["forall"] = "∀", ["exists"] = "∃", ["nexists"] = "∄",
        ["emptyset"] = "∅", ["varnothing"] = "∅",
        ["infty"] = "∞", ["partial"] = "∂", ["nabla"] = "∇",
        ["hbar"] = "ℏ", ["ell"] = "ℓ", ["wp"] = "℘",
        ["Re"] = "ℜ", ["Im"] = "ℑ", ["aleph"] = "ℵ",
        ["angle"] = "∠", ["measuredangle"] = "∡", ["triangle"] = "△",
        ["square"] = "□", ["diamond"] = "◇", ["clubsuit"] = "♣", ["spadesuit"] = "♠",
        ["heartsuit"] = "♡", ["diamondsuit"] = "♢",
        ["dagger"] = "†", ["ddagger"] = "‡", ["prime"] = "′",
        ["degree"] = "°", ["checkmark"] = "✓", ["therefore"] = "∴", ["because"] = "∵",
        ["top"] = "⊤", ["bot"] = "⊥",

        // Arrows
        ["to"] = "→", ["rightarrow"] = "→", ["leftarrow"] = "←", ["gets"] = "←",
        ["leftrightarrow"] = "↔", ["uparrow"] = "↑", ["downarrow"] = "↓", ["updownarrow"] = "↕",
        ["Rightarrow"] = "⇒", ["implies"] = "⇒", ["Leftarrow"] = "⇐",
        ["Leftrightarrow"] = "⇔", ["iff"] = "⇔", ["Uparrow"] = "⇑", ["Downarrow"] = "⇓",
        ["longrightarrow"] = "⟶", ["longleftarrow"] = "⟵", ["longleftrightarrow"] = "⟷",
        ["Longrightarrow"] = "⟹", ["Longleftarrow"] = "⟸", ["Longleftrightarrow"] = "⟺",
        ["mapsto"] = "↦", ["longmapsto"] = "⟼",
        ["nearrow"] = "↗", ["searrow"] = "↘", ["swarrow"] = "↙", ["nwarrow"] = "↖",
        ["hookrightarrow"] = "↪", ["hookleftarrow"] = "↩", ["rightharpoonup"] = "⇀",

        // Delimiters
        ["langle"] = "⟨", ["rangle"] = "⟩",
        ["lfloor"] = "⌊", ["rfloor"] = "⌋",
        ["lceil"] = "⌈", ["rceil"] = "⌉",
        ["lbrace"] = "{", ["rbrace"] = "}",
        ["lbrack"] = "[", ["rbrack"] = "]",
        ["lvert"] = "|", ["rvert"] = "|", ["vert"] = "|",
        ["lVert"] = "‖", ["rVert"] = "‖", ["Vert"] = "‖",
        ["backslash"] = "\\",

        // Escaped literal punctuation
        ["{"] = "{", ["}"] = "}", ["%"] = "%", ["_"] = "_",
        ["&"] = "&", ["#"] = "#", ["$"] = "$"
    };

    private static readonly Dictionary<string, (string Symbol, bool LimitsAboveBelow)> BigOperators = new(StringComparer.Ordinal)
    {
        ["sum"] = ("∑", true),
        ["prod"] = ("∏", true),
        ["coprod"] = ("∐", true),
        ["bigcup"] = ("⋃", true),
        ["bigcap"] = ("⋂", true),
        ["bigoplus"] = ("⨁", true),
        ["bigotimes"] = ("⨂", true),
        ["bigvee"] = ("⋁", true),
        ["bigwedge"] = ("⋀", true),
        ["biguplus"] = ("⨄", true),
        ["int"] = ("∫", false),
        ["iint"] = ("∬", false),
        ["iiint"] = ("∭", false),
        ["oint"] = ("∮", false)
    };

    private static readonly HashSet<string> UprightFunctions = new(StringComparer.Ordinal)
    {
        "sin", "cos", "tan", "cot", "sec", "csc",
        "arcsin", "arccos", "arctan", "sinh", "cosh", "tanh", "coth",
        "log", "ln", "lg", "exp", "det", "dim", "ker", "gcd", "lcm",
        "Pr", "deg", "hom", "arg", "mod", "bmod", "pmod", "sgn", "rank", "tr", "diag", "var", "cov", "softmax"
    };

    private static readonly HashSet<string> LimitFunctions = new(StringComparer.Ordinal)
    {
        "lim", "limsup", "liminf", "max", "min", "sup", "inf", "argmax", "argmin"
    };

    private static readonly HashSet<string> RelationOrBinarySet =
    [
        "=", "+", "-", "<", ">", "≤", "≥", "≠", "≈", "≡", "∼", "≃", "≅", "∝",
        "∈", "∉", "⊂", "⊃", "⊆", "⊇", "±", "∓", "×", "÷", "·", "⊕", "⊗", "∪", "∩",
        "∧", "∨", "→", "←", "↔", "⇒", "⇐", "⇔", "↦", "⟶", "⟹", "⟺", "≜", "≪", "≫"
    ];

    public static MathNode Parse(string latex)
    {
        if (string.IsNullOrWhiteSpace(latex))
            return new MathSequence([]);

        var parser = new ParserState(latex.Trim());
        return parser.ParseSequence(stopAtCloseBrace: false, stopAtRight: false, stopAtEndEnv: null);
    }

    public static string ToBlackboardChar(char ch) => ch switch
    {
        'C' => "ℂ",
        'H' => "ℍ",
        'N' => "ℕ",
        'P' => "ℙ",
        'Q' => "ℚ",
        'R' => "ℝ",
        'Z' => "ℤ",
        'A' => "𝔸",
        'B' => "𝔹",
        'D' => "𝔻",
        'E' => "𝔼",
        'F' => "𝔽",
        'G' => "𝔾",
        'I' => "𝕀",
        'J' => "𝕁",
        'K' => "𝕂",
        'L' => "𝕃",
        'M' => "𝕄",
        'O' => "𝕆",
        'S' => "𝕊",
        'T' => "𝕋",
        'U' => "𝕌",
        'V' => "𝕍",
        'W' => "𝕎",
        'X' => "𝕏",
        'Y' => "𝕐",
        '1' => "𝟙",
        _ => ch.ToString()
    };

    public static string ToCalligraphicChar(char ch) => ch switch
    {
        'A' => "𝒜", 'B' => "ℬ", 'C' => "𝒞", 'D' => "𝒟", 'E' => "ℰ",
        'F' => "ℱ", 'G' => "𝒢", 'H' => "ℋ", 'I' => "ℐ", 'J' => "𝒥",
        'K' => "𝒦", 'L' => "ℒ", 'M' => "ℳ", 'N' => "𝒩", 'O' => "𝒪",
        'P' => "𝒫", 'Q' => "𝒬", 'R' => "ℛ", 'S' => "𝒮", 'T' => "𝒯",
        'U' => "𝒰", 'V' => "𝒱", 'W' => "𝒲", 'X' => "𝒳", 'Y' => "𝒴", 'Z' => "𝒵",
        _ => ch.ToString()
    };

    private sealed class ParserState(string src)
    {
        private int _pos;

        public MathNode ParseSequence(bool stopAtCloseBrace, bool stopAtRight, string? stopAtEndEnv)
        {
            var items = new List<MathNode>();

            while (_pos < src.Length)
            {
                SkipWhitespace();
                if (_pos >= src.Length)
                    break;

                char ch = src[_pos];
                if (stopAtCloseBrace && ch == '}')
                {
                    _pos++;
                    break;
                }

                if (stopAtRight && PeekCommand("right"))
                    break;

                if (stopAtEndEnv is not null && PeekEndEnvironment(stopAtEndEnv))
                    break;

                if (stopAtEndEnv is not null && (ch == '&' || PeekLineBreak()))
                    break;

                MathNode? atom = ParseAtom();
                if (atom is null)
                    continue;

                atom = AttachScripts(atom);
                items.Add(atom);
            }

            return items.Count == 1 ? items[0] : new MathSequence(items);
        }

        private MathNode AttachScripts(MathNode baseNode)
        {
            MathNode? sub = null;
            MathNode? sup = null;
            bool forceLimits = false;
            bool forceNoLimits = false;

            while (_pos < src.Length)
            {
                SkipWhitespace();
                if (_pos >= src.Length)
                    break;

                if (PeekCommand("limits"))
                {
                    ConsumeCommand();
                    forceLimits = true;
                    continue;
                }

                if (PeekCommand("nolimits"))
                {
                    ConsumeCommand();
                    forceNoLimits = true;
                    continue;
                }

                char c = src[_pos];
                if (c == '\'')
                {
                    int primes = 0;
                    while (_pos < src.Length && src[_pos] == '\'')
                    {
                        primes++;
                        _pos++;
                    }
                    string primeStr = new string('′', primes);
                    sup = sup is null
                        ? new MathIdentifier(primeStr, Italic: false)
                        : new MathSequence([sup, new MathIdentifier(primeStr, Italic: false)]);
                    continue;
                }

                if (c == '_')
                {
                    _pos++;
                    MathNode arg = ParseRequiredArg();
                    sub = sub is null ? arg : new MathSequence([sub, arg]);
                    continue;
                }

                if (c == '^')
                {
                    _pos++;
                    MathNode arg = ParseRequiredArg();
                    sup = sup is null ? arg : new MathSequence([sup, arg]);
                    continue;
                }

                break;
            }

            if (sub is null && sup is null)
                return baseNode;

            return new MathScript(baseNode, sub, sup, forceLimits, forceNoLimits);
        }

        private MathNode? ParseAtom()
        {
            SkipWhitespace();
            if (_pos >= src.Length)
                return null;

            char ch = src[_pos];

            if (ch == '{')
            {
                _pos++;
                return ParseSequence(stopAtCloseBrace: true, stopAtRight: false, stopAtEndEnv: null);
            }

            if (ch == '}')
            {
                _pos++;
                return null;
            }

            if (ch == '\\')
            {
                return ParseCommand();
            }

            if (char.IsDigit(ch))
            {
                int start = _pos;
                while (_pos < src.Length && (char.IsDigit(src[_pos]) || (src[_pos] == '.' && _pos + 1 < src.Length && char.IsDigit(src[_pos + 1]))))
                    _pos++;
                return new MathNumber(src[start.._pos]);
            }

            if (char.IsHighSurrogate(ch) && _pos + 1 < src.Length && char.IsLowSurrogate(src[_pos + 1]))
            {
                string pair = src.Substring(_pos, 2);
                _pos += 2;
                return new MathIdentifier(pair, Italic: false);
            }

            if (ch is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z'))
            {
                _pos++;
                return new MathIdentifier(ch.ToString(), Italic: true);
            }

            if (ch is (>= '\u03B1' and <= '\u03C9') or '\u03F5' or '\u03D1' or '\u03D5' or '\u03D6' or '\u03F1')
            {
                _pos++;
                return new MathIdentifier(ch.ToString(), Italic: true);
            }

            if (ch == '-')
            {
                _pos++;
                return new MathOperator("−");
            }

            if (ch == '*')
            {
                _pos++;
                return new MathOperator("∗");
            }

            if (ch is '+' or '=' or '<' or '>' || RelationOrBinarySet.Contains(ch.ToString()))
            {
                _pos++;
                return new MathOperator(ch.ToString());
            }

            if (ch is '∑' or '∏' or '∐' or '⋃' or '⋂')
            {
                _pos++;
                return new MathOperator(ch.ToString(), IsBigOperator: true, PreferLimitsAboveBelow: true);
            }

            if (ch is '∫' or '∬' or '∭' or '∮')
            {
                _pos++;
                return new MathOperator(ch.ToString(), IsBigOperator: true, PreferLimitsAboveBelow: false);
            }

            if (ch == '~')
            {
                _pos++;
                return new MathSpace(0.3);
            }

            _pos++;
            return new MathIdentifier(ch.ToString(), Italic: false);
        }

        private MathNode? ParseCommand()
        {
            string cmd = ConsumeCommand();
            if (cmd.Length == 0)
                return null;

            switch (cmd)
            {
                case ",": return new MathSpace(0.16);
                case ":":
                case ">": return new MathSpace(0.22);
                case ";": return new MathSpace(0.28);
                case "!": return new MathSpace(-0.12);
                case " ": return new MathSpace(0.28);
                case "quad": return new MathSpace(0.85);
                case "qquad": return new MathSpace(1.6);
                case "\\": return new MathSpace(0.5);

                // Display/style hints ignored gracefully
                case "displaystyle":
                case "textstyle":
                case "scriptstyle":
                case "scriptscriptstyle":
                case "big":
                case "Big":
                case "bigg":
                case "Bigg":
                case "bigl":
                case "bigr":
                case "Bigl":
                case "Bigr":
                case "biggl":
                case "biggr":
                case "Biggl":
                case "Biggr":
                case "middle":
                    return null;

                case "frac":
                case "dfrac":
                case "tfrac":
                case "cfrac":
                {
                    MathNode num = ParseRequiredArg();
                    MathNode den = ParseRequiredArg();
                    return new MathFraction(num, den, ShowBar: true, IsDisplayStyle: cmd is "dfrac" or "cfrac");
                }

                case "binom":
                case "dbinom":
                case "tbinom":
                {
                    MathNode top = ParseRequiredArg();
                    MathNode bot = ParseRequiredArg();
                    return new MathDelimited("(", new MathFraction(top, bot, ShowBar: false, IsDisplayStyle: cmd == "dbinom"), ")");
                }

                case "sqrt":
                {
                    SkipWhitespace();
                    MathNode? index = null;
                    if (_pos < src.Length && src[_pos] == '[')
                    {
                        index = ParseBracketArg();
                    }
                    MathNode body = ParseRequiredArg();
                    return new MathSqrt(body, index);
                }

                case "left":
                {
                    string leftDelim = ParseDelimiterToken();
                    MathNode content = ParseSequence(stopAtCloseBrace: false, stopAtRight: true, stopAtEndEnv: null);
                    string rightDelim = ".";
                    if (PeekCommand("right"))
                    {
                        ConsumeCommand();
                        rightDelim = ParseDelimiterToken();
                    }
                    return new MathDelimited(leftDelim, content, rightDelim);
                }

                case "right":
                {
                    _ = ParseDelimiterToken();
                    return null;
                }

                case "begin":
                {
                    string env = ParseRawBracedText().Trim();
                    return ParseEnvironment(env);
                }

                case "text":
                case "textrm":
                case "mbox":
                case "hbox":
                    return new MathText(ParseRawBracedText(), MathFontStyle.Roman);

                case "textbf":
                    return new MathText(ParseRawBracedText(), MathFontStyle.Bold);

                case "textit":
                    return new MathText(ParseRawBracedText(), MathFontStyle.Italic);

                case "texttt":
                    return new MathText(ParseRawBracedText(), MathFontStyle.Monospace);

                case "mathrm":
                case "operatorname":
                    return new MathStyled(ParseRequiredArg(), MathFontStyle.Roman);

                case "mathbf":
                case "boldsymbol":
                case "bm":
                case "bf":
                    return new MathStyled(ParseRequiredArg(), MathFontStyle.Bold);

                case "mathit":
                    return new MathStyled(ParseRequiredArg(), MathFontStyle.Italic);

                case "mathbb":
                    return new MathStyled(ParseRequiredArg(), MathFontStyle.Blackboard);

                case "mathcal":
                case "mathscr":
                    return new MathStyled(ParseRequiredArg(), MathFontStyle.Calligraphic);

                case "mathtt":
                    return new MathStyled(ParseRequiredArg(), MathFontStyle.Monospace);

                case "hat":
                case "widehat":
                    return new MathAccent(ParseRequiredArg(), MathAccentKind.Hat);
                case "tilde":
                case "widetilde":
                    return new MathAccent(ParseRequiredArg(), MathAccentKind.Tilde);
                case "bar":
                    return new MathAccent(ParseRequiredArg(), MathAccentKind.Bar);
                case "overline":
                    return new MathAccent(ParseRequiredArg(), MathAccentKind.Overline);
                case "underline":
                    return new MathAccent(ParseRequiredArg(), MathAccentKind.Underline);
                case "vec":
                case "overrightarrow":
                    return new MathAccent(ParseRequiredArg(), MathAccentKind.Vec);
                case "dot":
                    return new MathAccent(ParseRequiredArg(), MathAccentKind.Dot);
                case "ddot":
                    return new MathAccent(ParseRequiredArg(), MathAccentKind.DDot);
                case "overbrace":
                    return new MathAccent(ParseRequiredArg(), MathAccentKind.Overbrace);
                case "underbrace":
                    return new MathAccent(ParseRequiredArg(), MathAccentKind.Underbrace);

                case "not":
                {
                    MathNode? next = ParseAtom();
                    if (next is MathOperator op)
                    {
                        string negated = op.Symbol switch
                        {
                            "=" => "≠",
                            "∈" => "∉",
                            "⊂" => "⊄",
                            "⊆" => "⊈",
                            "≡" => "≢",
                            "≈" => "≉",
                            _ => op.Symbol + "\u0338"
                        };
                        return new MathOperator(negated);
                    }
                    return next;
                }

                case "color":
                case "textcolor":
                {
                    _ = ParseRawBracedText(); // discard color name safely
                    return cmd == "textcolor" ? ParseRequiredArg() : null;
                }
            }

            if (BigOperators.TryGetValue(cmd, out var bigOp))
                return new MathOperator(bigOp.Symbol, IsBigOperator: true, PreferLimitsAboveBelow: bigOp.LimitsAboveBelow);

            if (LimitFunctions.Contains(cmd))
            {
                string display = cmd switch
                {
                    "limsup" => "lim sup",
                    "liminf" => "lim inf",
                    "argmax" => "arg max",
                    "argmin" => "arg min",
                    _ => cmd
                };
                return new MathOperator(display, IsBigOperator: true, PreferLimitsAboveBelow: true);
            }

            if (UprightFunctions.Contains(cmd))
            {
                if (cmd == "pmod")
                {
                    MathNode modArg = ParseRequiredArg();
                    return new MathSequence([new MathSpace(0.35), new MathDelimited("(", new MathSequence([new MathText("mod ", MathFontStyle.Roman), modArg]), ")")]);
                }
                string fnName = cmd == "bmod" ? "mod" : cmd;
                return new MathText(fnName, MathFontStyle.Roman);
            }

            if (Symbols.TryGetValue(cmd, out string? sym))
            {
                if (RelationOrBinarySet.Contains(sym))
                    return new MathOperator(sym);

                bool isLowerGreek = cmd.Length > 0 && char.IsLower(cmd[0]) && sym.Length == 1 && sym[0] is >= '\u03B1' and <= '\u03F5';
                return new MathIdentifier(sym, Italic: isLowerGreek);
            }

            // Unknown command fallback: render command name cleanly as upright text
            return new MathText(cmd, MathFontStyle.Roman);
        }

        private MathNode ParseEnvironment(string env)
        {
            if (env == "array")
            {
                SkipWhitespace();
                if (_pos < src.Length && src[_pos] == '{')
                    _ = ParseRawBracedText(); // column spec like {cc}
            }

            var rows = new List<IReadOnlyList<MathNode>>();
            var currentRow = new List<MathNode>();

            while (_pos < src.Length)
            {
                SkipWhitespace();
                if (_pos >= src.Length || PeekEndEnvironment(env))
                    break;

                MathNode cell = ParseSequence(stopAtCloseBrace: false, stopAtRight: false, stopAtEndEnv: env);
                currentRow.Add(cell);

                SkipWhitespace();
                if (_pos < src.Length && src[_pos] == '&')
                {
                    _pos++;
                    continue;
                }

                if (PeekLineBreak())
                {
                    _pos += 2;
                    SkipOptionalRowSpacing();
                    rows.Add(currentRow);
                    currentRow = [];
                    continue;
                }

                if (PeekEndEnvironment(env))
                    break;
            }

            if (currentRow.Count > 0)
                rows.Add(currentRow);

            if (PeekEndEnvironment(env))
            {
                ConsumeCommand(); // \end
                _ = ParseRawBracedText();
            }

            return new MathMatrix(env, rows);
        }

        private void SkipOptionalRowSpacing()
        {
            SkipWhitespace();
            if (_pos < src.Length && src[_pos] == '[')
            {
                _ = ParseBracketArg();
            }
        }

        private MathNode ParseRequiredArg()
        {
            SkipWhitespace();
            if (_pos >= src.Length)
                return new MathSequence([]);

            if (src[_pos] == '{')
            {
                _pos++;
                return ParseSequence(stopAtCloseBrace: true, stopAtRight: false, stopAtEndEnv: null);
            }

            return ParseAtom() ?? new MathSequence([]);
        }

        private MathNode ParseBracketArg()
        {
            if (_pos >= src.Length || src[_pos] != '[')
                return new MathSequence([]);

            _pos++;
            int start = _pos;
            int depth = 1;
            while (_pos < src.Length && depth > 0)
            {
                if (src[_pos] == '[') depth++;
                else if (src[_pos] == ']') depth--;
                if (depth > 0) _pos++;
            }
            string inner = src[start.._pos];
            if (_pos < src.Length && src[_pos] == ']')
                _pos++;
            return Parse(inner);
        }

        private string ParseRawBracedText()
        {
            SkipWhitespace();
            if (_pos >= src.Length)
                return string.Empty;

            if (src[_pos] != '{')
            {
                char single = src[_pos++];
                return single.ToString();
            }

            _pos++;
            int depth = 1;
            var sb = new StringBuilder();
            while (_pos < src.Length && depth > 0)
            {
                char c = src[_pos++];
                if (c == '\\' && _pos < src.Length && src[_pos] is '{' or '}' or '%' or '_' or '&' or '#' or '$')
                {
                    sb.Append(src[_pos++]);
                    continue;
                }
                if (c == '{')
                {
                    depth++;
                    sb.Append(c);
                }
                else if (c == '}')
                {
                    depth--;
                    if (depth > 0)
                        sb.Append(c);
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        private string ParseDelimiterToken()
        {
            SkipWhitespace();
            if (_pos >= src.Length)
                return ".";

            if (src[_pos] == '\\')
            {
                string cmd = ConsumeCommand();
                return cmd switch
                {
                    "{" or "lbrace" => "{",
                    "}" or "rbrace" => "}",
                    "|" or "Vert" or "lVert" or "rVert" => "‖",
                    "vert" or "lvert" or "rvert" => "|",
                    "langle" => "⟨",
                    "rangle" => "⟩",
                    "lfloor" => "⌊",
                    "rfloor" => "⌋",
                    "lceil" => "⌈",
                    "rceil" => "⌉",
                    "backslash" => "\\",
                    _ => Symbols.TryGetValue(cmd, out string? s) ? s : "."
                };
            }

            char ch = src[_pos++];
            return ch.ToString();
        }

        private string ConsumeCommand()
        {
            if (_pos >= src.Length || src[_pos] != '\\')
                return string.Empty;

            _pos++;
            if (_pos >= src.Length)
                return string.Empty;

            if (!char.IsLetter(src[_pos]))
                return src[_pos++].ToString();

            int start = _pos;
            while (_pos < src.Length && char.IsLetter(src[_pos]))
                _pos++;
            return src[start.._pos];
        }

        private bool PeekCommand(string name)
        {
            if (_pos >= src.Length || src[_pos] != '\\')
                return false;

            int start = _pos + 1;
            if (start + name.Length > src.Length)
                return false;

            for (int i = 0; i < name.Length; i++)
            {
                if (src[start + i] != name[i])
                    return false;
            }

            int after = start + name.Length;
            return after >= src.Length || !char.IsLetter(src[after]);
        }

        private bool PeekEndEnvironment(string env)
        {
            if (!PeekCommand("end"))
                return false;

            int saved = _pos;
            ConsumeCommand();
            string found = ParseRawBracedText().Trim();
            _pos = saved;
            return string.Equals(found, env, StringComparison.Ordinal);
        }

        private bool PeekLineBreak() =>
            _pos + 1 < src.Length && src[_pos] == '\\' && src[_pos + 1] == '\\';

        private void SkipWhitespace()
        {
            while (_pos < src.Length && char.IsWhiteSpace(src[_pos]))
                _pos++;
        }
    }
}
