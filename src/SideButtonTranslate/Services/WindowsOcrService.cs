using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using SideButtonTranslate.Models;
using Drawing = System.Drawing;
using Imaging = System.Drawing.Imaging;

namespace SideButtonTranslate.Services;

public sealed record OcrLanguageOption(string LanguageTag, string DisplayName);

internal sealed partial class WindowsOcrService
{
    private const uint RoInitMultiThreaded = 1;
    private const int RpcEChangedMode = unchecked((int)0x80010106);

    private const int BitmapPixelFormatBgra8 = 87;
    private const int BitmapAlphaModePremultiplied = 0;

    private const int AsyncStatusStarted = 0;
    private const int AsyncStatusCompleted = 1;
    private const int AsyncStatusCanceled = 2;

    private static readonly Guid IidBufferFactory = new("71af914d-c10f-484b-bc50-14bc623b3a27");
    private static readonly Guid IidBuffer = new("905a0fe0-bc53-11df-8c49-001e4fc686da");
    private static readonly Guid IidBufferByteAccess = new("905a0fef-bc53-11df-8c49-001e4fc686da");
    private static readonly Guid IidSoftwareBitmapStatics = new("df0385db-672f-4a9d-806e-c2442f343e86");
    private static readonly Guid IidClosable = new("30d5a829-7fa4-4026-83bb-d75bae4ea99e");
    private static readonly Guid IidLanguageFactory = new("9b0252ac-0c27-44f8-b792-9793fb66c63e");
    private static readonly Guid IidOcrEngineStatics = new("5bffa85a-3384-3540-9940-699120d428a8");
    private static readonly Guid IidAsyncInfo = new("00000036-0000-0000-C000-000000000046");

    private const string BufferClassName = "Windows.Storage.Streams.Buffer";
    private const string SoftwareBitmapClassName = "Windows.Graphics.Imaging.SoftwareBitmap";
    private const string LanguageClassName = "Windows.Globalization.Language";
    private const string OcrEngineClassName = "Windows.Media.Ocr.OcrEngine";

    private readonly object _cacheLock = new();
    private IReadOnlyList<OcrLanguageOption>? _cachedLanguages;
    private uint? _cachedMaxDimension;

    [GeneratedRegex(@"(?<=[\u4E00-\u9FFF\u3400-\u4DBF\u3040-\u30FF\u3000-\u303F\uFF00-\uFFEF\u2014\u2018-\u201F])[ \t]+(?=[\u4E00-\u9FFF\u3400-\u4DBF\u3040-\u30FF\u3000-\u303F\uFF00-\uFFEF\u2014\u2018-\u201F])", RegexOptions.CultureInvariant)]
    private static partial Regex CjkInnerSpaceRegex();

    #region COM / WinRT delegates

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateBufferDelegate(IntPtr self, uint capacity, out IntPtr buffer);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int PutLengthDelegate(IntPtr self, uint value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int BufferByteAccessDelegate(IntPtr self, out IntPtr value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateCopyWithAlphaFromBufferDelegate(
        IntPtr self,
        IntPtr sourceBuffer,
        int pixelFormat,
        int width,
        int height,
        int alphaMode,
        out IntPtr softwareBitmap);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CloseDelegate(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateLanguageDelegate(IntPtr self, IntPtr hLanguageTag, out IntPtr language);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetHStringDelegate(IntPtr self, out IntPtr value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetUInt32Delegate(IntPtr self, out uint value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetInt32Delegate(IntPtr self, out int value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetPtrDelegate(IntPtr self, out IntPtr value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetAtDelegate(IntPtr self, uint index, out IntPtr item);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int TryCreateFromLanguageDelegate(IntPtr self, IntPtr language, out IntPtr ocrEngine);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int RecognizeAsyncDelegate(IntPtr self, IntPtr softwareBitmap, out IntPtr asyncOp);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int VoidDelegate(IntPtr self);

    #endregion

    #region combase.dll P/Invoke

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int RoInitialize(uint initType);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [DllImport("combase.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int WindowsCreateString(string sourceString, int length, out IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);

    #endregion

    public IReadOnlyList<OcrLanguageOption> GetAvailableLanguages()
    {
        lock (_cacheLock)
        {
            if (_cachedLanguages is not null)
                return _cachedLanguages;
        }

        var list = QueryAvailableLanguagesOnMta();
        lock (_cacheLock)
        {
            _cachedLanguages = list;
        }
        return list;
    }

    public uint GetMaxImageDimension()
    {
        lock (_cacheLock)
        {
            if (_cachedMaxDimension.HasValue)
                return _cachedMaxDimension.Value;
        }

        uint dim = 2600;
        try
        {
            dim = Task.Run(() =>
            {
                EnsureRoInitialized();
                IntPtr statics = IntPtr.Zero;
                try
                {
                    statics = GetActivationFactory(OcrEngineClassName, IidOcrEngineStatics);
                    if (statics == IntPtr.Zero)
                        return 2600u;

                    var getMax = GetVtblDelegate<GetUInt32Delegate>(statics, 6);
                    if (getMax(statics, out uint maxDim) >= 0 && maxDim >= 256)
                        return maxDim;
                    return 2600u;
                }
                finally
                {
                    SafeRelease(statics);
                }
            }).GetAwaiter().GetResult();
        }
        catch
        {
            dim = 2600;
        }

        lock (_cacheLock)
        {
            _cachedMaxDimension = dim;
        }
        return dim;
    }

    public Task<string> RecognizeBitmapAsync(Drawing.Bitmap bitmap, AppSettings settings, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            EnsureRoInitialized();

            var available = GetAvailableLanguages();
            if (available.Count == 0)
                return string.Empty;

            uint maxDim = GetMaxImageDimension();
            bool wasDark = ScreenCaptureService.IsDarkBackground(ScreenCaptureService.SampleBorderAverageColor(bitmap));

            // Pass 1: grayscale luminance + dark-mode inversion + percentile contrast stretch + unsharp mask
            string pass1;
            using (var enhanced = ScreenCaptureService.PrepareEnhancedForOcr(bitmap, maxDim, forceInvert: wasDark))
            {
                byte[] bgra = ExtractPArgbBytes(enhanced, out int width, out int height);
                pass1 = RecognizePreparedBitmap(bgra, width, height, settings, available, ct);
            }

            if (!string.IsNullOrWhiteSpace(pass1) && !IsWeakOcrResult(pass1))
                return pass1;

            // Pass 2: plain high-quality upscaled bitmap (rescues colored/gradient text or thin anti-aliased glyphs)
            string best = pass1;
            double bestScore = ScoreOcrText(pass1);
            using (var upscaled = ScreenCaptureService.PrepareUpscaledForOcr(bitmap, maxDim))
            {
                byte[] bgra = ExtractPArgbBytes(upscaled, out int width, out int height);
                string pass2 = RecognizePreparedBitmap(bgra, width, height, settings, available, ct);
                double score2 = ScoreOcrText(pass2);
                if (score2 > bestScore)
                {
                    best = pass2;
                    bestScore = score2;
                }
            }

            if (!string.IsNullOrWhiteSpace(best))
                return best;

            // Pass 3: inverted polarity (rescues white-on-dark buttons embedded inside light-bordered captures)
            using (var inverted = ScreenCaptureService.PrepareEnhancedForOcr(bitmap, maxDim, forceInvert: !wasDark))
            {
                byte[] bgra = ExtractPArgbBytes(inverted, out int width, out int height);
                string pass3 = RecognizePreparedBitmap(bgra, width, height, settings, available, ct);
                if (!string.IsNullOrWhiteSpace(pass3))
                    return pass3;
            }

            return string.Empty;
        }, ct);
    }

    private static string RecognizePreparedBitmap(
        byte[] bgraBytes,
        int width,
        int height,
        AppSettings settings,
        IReadOnlyList<OcrLanguageOption> available,
        CancellationToken ct)
    {
        string preferredTag = string.IsNullOrWhiteSpace(settings.OcrLanguageTag)
            ? "auto"
            : settings.OcrLanguageTag.Trim();

        if (!string.Equals(preferredTag, "auto", StringComparison.OrdinalIgnoreCase))
        {
            string? exactMatch = available
                .FirstOrDefault(l => string.Equals(l.LanguageTag, preferredTag, StringComparison.OrdinalIgnoreCase))
                ?.LanguageTag;

            return RecognizeBytesWithTag(bgraBytes, width, height, exactMatch, ct);
        }

        // Smart auto language routing based on MyLanguage (A) and SecondLanguage (B)
        string? myTag = FindMatchingInstalledTag(settings.MyLanguage, available);
        string? secondTag = FindMatchingInstalledTag(settings.SecondLanguage, available);

        bool secondIsCjk = settings.SecondLanguage is LanguageCode.Ja or LanguageCode.ZhHans or LanguageCode.ZhHant;
        bool myIsCjk = settings.MyLanguage is LanguageCode.ZhHans or LanguageCode.ZhHant or LanguageCode.Ja;

        if (secondIsCjk && myIsCjk && !string.IsNullOrEmpty(secondTag))
        {
            string first = RecognizeBytesWithTag(bgraBytes, width, height, secondTag, ct);
            if (!string.IsNullOrWhiteSpace(first) && ContainsKana(first))
                return first;

            if (!string.IsNullOrEmpty(myTag) && !string.Equals(myTag, secondTag, StringComparison.OrdinalIgnoreCase))
            {
                string second = RecognizeBytesWithTag(bgraBytes, width, height, myTag, ct);
                if (string.IsNullOrWhiteSpace(first))
                    return second;
                if (string.IsNullOrWhiteSpace(second))
                    return first;

                return ScoreOcrText(second) >= ScoreOcrText(first) ? second : first;
            }

            return first;
        }

        if (secondIsCjk && !string.IsNullOrEmpty(secondTag))
        {
            string first = RecognizeBytesWithTag(bgraBytes, width, height, secondTag, ct);
            if (!string.IsNullOrEmpty(myTag) &&
                !string.Equals(myTag, secondTag, StringComparison.OrdinalIgnoreCase) &&
                ShouldQueryLatinFallback(first))
            {
                string second = RecognizeBytesWithTag(bgraBytes, width, height, myTag, ct);
                return SelectBestAutoCandidate(first, secondTag, second, myTag);
            }

            return first;
        }

        if (myIsCjk && !string.IsNullOrEmpty(myTag))
        {
            string first = RecognizeBytesWithTag(bgraBytes, width, height, myTag, ct);
            if (!string.IsNullOrEmpty(secondTag) &&
                !string.Equals(secondTag, myTag, StringComparison.OrdinalIgnoreCase) &&
                ShouldQueryLatinFallback(first))
            {
                string second = RecognizeBytesWithTag(bgraBytes, width, height, secondTag, ct);
                return SelectBestAutoCandidate(first, myTag, second, secondTag);
            }

            return first;
        }

        string? chosenTag = secondTag ?? myTag;
        string result = RecognizeBytesWithTag(bgraBytes, width, height, chosenTag, ct);
        if (!string.IsNullOrWhiteSpace(result))
            return result;

        if (!string.IsNullOrEmpty(myTag) && !string.Equals(myTag, chosenTag, StringComparison.OrdinalIgnoreCase))
        {
            result = RecognizeBytesWithTag(bgraBytes, width, height, myTag, ct);
            if (!string.IsNullOrWhiteSpace(result))
                return result;
        }

        return RecognizeBytesWithTag(bgraBytes, width, height, available[0].LanguageTag, ct);
    }

    private static bool ShouldQueryLatinFallback(string cjkEngineText)
    {
        if (string.IsNullOrWhiteSpace(cjkEngineText))
            return true;

        var (cjkCount, latinCount, _, _) = CountScriptStats(cjkEngineText);
        if (latinCount == 0)
            return false;

        return cjkCount == 0 || cjkCount * 3 <= latinCount || !HasContiguousCjkRun(cjkEngineText, 2);
    }

    private static bool IsWeakOcrResult(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return true;

        int lettersAndCjk = 0;
        int noise = 0;
        foreach (char ch in text)
        {
            if (char.IsWhiteSpace(ch))
                continue;
            if (LanguageDetector.IsCjkIdeograph(ch) || LanguageDetector.IsKana(ch) || char.IsLetterOrDigit(ch))
                lettersAndCjk++;
            else if (!IsCommonPunctuation(ch))
                noise++;
        }

        if (lettersAndCjk == 0)
            return true;

        return lettersAndCjk <= 2 && noise >= lettersAndCjk;
    }

    internal static string SelectBestAutoCandidate(string firstText, string? firstTag, string secondText, string? secondTag)
    {
        bool firstEmpty = string.IsNullOrWhiteSpace(firstText);
        bool secondEmpty = string.IsNullOrWhiteSpace(secondText);
        if (firstEmpty && secondEmpty)
            return string.Empty;
        if (firstEmpty)
            return secondText;
        if (secondEmpty)
            return firstText;

        bool firstIsCjk = IsCjkLanguageTag(firstTag);
        bool secondIsCjk = IsCjkLanguageTag(secondTag);
        if (firstIsCjk != secondIsCjk)
        {
            string cjkText = firstIsCjk ? firstText : secondText;
            string latinText = firstIsCjk ? secondText : firstText;
            var (cjkCount, latinCount, _, _) = CountScriptStats(cjkText);

            // Preserve mixed CJK + English when CJK engine output has genuine CJK runs
            if (HasContiguousCjkRun(cjkText, 2) || (cjkCount >= 2 && cjkCount * 2 >= latinCount))
                return cjkText;

            // Otherwise prefer native Latin engine unless CJK engine clearly beat it
            double cjkScore = ScoreOcrText(cjkText);
            double latinScore = ScoreOcrText(latinText) + 1.5;
            return latinScore >= cjkScore ? latinText : cjkText;
        }

        return ScoreOcrText(secondText) > ScoreOcrText(firstText) ? secondText : firstText;
    }

    internal static double ScoreOcrText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return 0;

        var (cjkCount, latinCount, digitCount, noiseCount) = CountScriptStats(text);
        int letterRunBonus = 0;
        int currentRun = 0;
        int wordCount = 0;
        bool inWord = false;

        foreach (char ch in text)
        {
            if (ch is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') || LanguageDetector.IsCjkIdeograph(ch) || LanguageDetector.IsKana(ch))
            {
                currentRun++;
                if (!inWord)
                {
                    inWord = true;
                    wordCount++;
                }
            }
            else
            {
                if (currentRun >= 2)
                    letterRunBonus += Math.Min(currentRun, 12);
                currentRun = 0;
                inWord = false;
            }
        }
        if (currentRun >= 2)
            letterRunBonus += Math.Min(currentRun, 12);

        return cjkCount * 1.4 + latinCount * 1.0 + digitCount * 0.4 + letterRunBonus * 0.35 + wordCount * 0.5 - noiseCount * 1.8;
    }

    internal static bool HasContiguousCjkRun(string text, int minRunLength)
    {
        if (string.IsNullOrEmpty(text) || minRunLength <= 0)
            return false;

        int run = 0;
        foreach (char ch in text)
        {
            if (LanguageDetector.IsCjkIdeograph(ch) || LanguageDetector.IsKana(ch))
            {
                run++;
                if (run >= minRunLength)
                    return true;
            }
            else
            {
                run = 0;
            }
        }
        return false;
    }

    private static (int CjkCount, int LatinCount, int DigitCount, int NoiseCount) CountScriptStats(string text)
    {
        int cjk = 0, latin = 0, digits = 0, noise = 0;
        foreach (char ch in text)
        {
            if (char.IsWhiteSpace(ch))
                continue;
            if (LanguageDetector.IsCjkIdeograph(ch) || LanguageDetector.IsKana(ch))
                cjk++;
            else if (ch is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') || (ch is >= '\u00C0' and <= '\u024F'))
                latin++;
            else if (char.IsDigit(ch))
                digits++;
            else if (!IsCommonPunctuation(ch))
                noise++;
        }
        return (cjk, latin, digits, noise);
    }

    private static bool IsCommonPunctuation(char ch) =>
        ch is '.' or ',' or '!' or '?' or ':' or ';' or '-' or '–' or '—' or '\'' or '"' or '`' or '(' or ')' or '[' or ']' or '{' or '}' or '/' or '\\' or '&' or '+' or '=' or '%' or '@' or '#' or '$'
           or '。' or '，' or '！' or '？' or '：' or '；' or '、' or '“' or '”' or '‘' or '’' or '（' or '）' or '【' or '】' or '《' or '》' or '「' or '」' or '『' or '』' or '・';

    private static bool IsCjkLanguageTag(string? tag) =>
        !string.IsNullOrWhiteSpace(tag) &&
        (tag.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ||
         tag.StartsWith("ja", StringComparison.OrdinalIgnoreCase));

    private static bool ContainsKana(string text)
    {
        foreach (char ch in text)
        {
            if (LanguageDetector.IsKana(ch))
                return true;
        }
        return false;
    }

    internal static string? FindMatchingInstalledTag(LanguageCode lang, IReadOnlyList<OcrLanguageOption> available)
    {
        if (available.Count == 0)
            return null;

        string[] prefixes = lang switch
        {
            LanguageCode.ZhHans => ["zh-hans", "zh-cn", "zh-sg"],
            LanguageCode.ZhHant => ["zh-hant", "zh-tw", "zh-hk", "zh-mo"],
            LanguageCode.En => ["en"],
            LanguageCode.Ja => ["ja"],
            LanguageCode.Es => ["es"],
            LanguageCode.Fr => ["fr"],
            LanguageCode.De => ["de"],
            _ => []
        };

        foreach (string prefix in prefixes)
        {
            foreach (var opt in available)
            {
                if (opt.LanguageTag.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return opt.LanguageTag;
            }
        }

        return null;
    }

    internal static string NormalizeOcrLines(IReadOnlyList<string> lines)
    {
        if (lines.Count == 0)
            return string.Empty;

        var cleaned = new List<string>(lines.Count);
        for (int i = 0; i < lines.Count; i++)
        {
            string raw = lines[i];
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            string compacted = CjkInnerSpaceRegex().Replace(raw.Trim(), string.Empty);
            if (compacted.Length == 0)
                continue;

            // Rejoin hyphenated line-wrapped Latin words (e.g. "transla-" + "tion" -> "translation")
            if (cleaned.Count > 0 && ShouldJoinHyphenatedWrap(cleaned[^1], compacted))
            {
                cleaned[^1] = cleaned[^1][..^1] + compacted;
            }
            else
            {
                cleaned.Add(compacted);
            }
        }

        return string.Join("\n", cleaned);
    }

    private static bool ShouldJoinHyphenatedWrap(string prevLine, string curLine)
    {
        if (prevLine.Length < 2 || curLine.Length < 1)
            return false;
        if (prevLine[^1] != '-')
            return false;
        if (prevLine[^2] is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z')))
            return false;
        return curLine[0] is >= 'a' and <= 'z';
    }

    private static IReadOnlyList<OcrLanguageOption> QueryAvailableLanguagesOnMta()
    {
        try
        {
            return Task.Run<IReadOnlyList<OcrLanguageOption>>(() =>
            {
                EnsureRoInitialized();
                IntPtr statics = IntPtr.Zero;
                IntPtr vectorView = IntPtr.Zero;
                var results = new List<OcrLanguageOption>();
                try
                {
                    statics = GetActivationFactory(OcrEngineClassName, IidOcrEngineStatics);
                    if (statics == IntPtr.Zero)
                        return results;

                    var getLangs = GetVtblDelegate<GetPtrDelegate>(statics, 7);
                    int hr = getLangs(statics, out vectorView);
                    if (hr < 0 || vectorView == IntPtr.Zero)
                        return results;

                    var getSize = GetVtblDelegate<GetUInt32Delegate>(vectorView, 7);
                    if (getSize(vectorView, out uint count) < 0 || count == 0)
                        return results;

                    var getAt = GetVtblDelegate<GetAtDelegate>(vectorView, 6);
                    for (uint i = 0; i < count; i++)
                    {
                        IntPtr langPtr = IntPtr.Zero;
                        try
                        {
                            if (getAt(vectorView, i, out langPtr) < 0 || langPtr == IntPtr.Zero)
                                continue;

                            string tag = ReadHStringProperty(langPtr, 6);
                            string display = ReadHStringProperty(langPtr, 7);
                            if (!string.IsNullOrWhiteSpace(tag))
                            {
                                results.Add(new OcrLanguageOption(
                                    tag,
                                    string.IsNullOrWhiteSpace(display) ? tag : display));
                            }
                        }
                        finally
                        {
                            SafeRelease(langPtr);
                        }
                    }

                    results.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.DisplayName, b.DisplayName));
                    return results;
                }
                finally
                {
                    SafeRelease(vectorView);
                    SafeRelease(statics);
                }
            }).GetAwaiter().GetResult();
        }
        catch
        {
            return [];
        }
    }

    private static string RecognizeBytesWithTag(byte[] bgraBytes, int width, int height, string? languageTag, CancellationToken ct)
    {
        IntPtr buffer = IntPtr.Zero;
        IntPtr softwareBitmap = IntPtr.Zero;
        IntPtr ocrEngine = IntPtr.Zero;
        IntPtr asyncOp = IntPtr.Zero;
        IntPtr asyncInfo = IntPtr.Zero;
        IntPtr ocrResult = IntPtr.Zero;
        IntPtr linesView = IntPtr.Zero;

        try
        {
            buffer = CreateWinRtBuffer(bgraBytes);
            if (buffer == IntPtr.Zero)
                return string.Empty;

            softwareBitmap = CreateSoftwareBitmapFromBuffer(buffer, width, height);
            if (softwareBitmap == IntPtr.Zero)
                return string.Empty;

            ocrEngine = CreateOcrEngine(languageTag);
            if (ocrEngine == IntPtr.Zero)
                return string.Empty;

            ct.ThrowIfCancellationRequested();

            var recognizeAsync = GetVtblDelegate<RecognizeAsyncDelegate>(ocrEngine, 6);
            int hr = recognizeAsync(ocrEngine, softwareBitmap, out asyncOp);
            if (hr < 0 || asyncOp == IntPtr.Zero)
                return string.Empty;

            Guid iidInfo = IidAsyncInfo;
            hr = Marshal.QueryInterface(asyncOp, ref iidInfo, out asyncInfo);
            if (hr < 0 || asyncInfo == IntPtr.Zero)
                return string.Empty;

            var getStatus = GetVtblDelegate<GetInt32Delegate>(asyncInfo, 7);
            var cancelAsync = GetVtblDelegate<VoidDelegate>(asyncInfo, 9);

            int status = AsyncStatusStarted;
            long startTick = Environment.TickCount64;
            while (status == AsyncStatusStarted)
            {
                if (ct.IsCancellationRequested)
                {
                    cancelAsync(asyncInfo);
                    ct.ThrowIfCancellationRequested();
                }

                if (Environment.TickCount64 - startTick > 10_000)
                {
                    cancelAsync(asyncInfo);
                    return string.Empty;
                }

                Thread.Sleep(5);
                hr = getStatus(asyncInfo, out status);
                if (hr < 0)
                    return string.Empty;
            }

            if (status == AsyncStatusCanceled)
                throw new OperationCanceledException(ct);

            if (status != AsyncStatusCompleted)
                return string.Empty;

            var getResults = GetVtblDelegate<GetPtrDelegate>(asyncOp, 8);
            hr = getResults(asyncOp, out ocrResult);
            if (hr < 0 || ocrResult == IntPtr.Zero)
                return string.Empty;

            var getLines = GetVtblDelegate<GetPtrDelegate>(ocrResult, 6);
            if (getLines(ocrResult, out linesView) >= 0 && linesView != IntPtr.Zero)
            {
                var getSize = GetVtblDelegate<GetUInt32Delegate>(linesView, 7);
                if (getSize(linesView, out uint count) >= 0 && count > 0)
                {
                    var getAt = GetVtblDelegate<GetAtDelegate>(linesView, 6);
                    var lines = new List<string>((int)count);
                    for (uint i = 0; i < count; i++)
                    {
                        IntPtr linePtr = IntPtr.Zero;
                        try
                        {
                            if (getAt(linesView, i, out linePtr) >= 0 && linePtr != IntPtr.Zero)
                            {
                                lines.Add(ReadHStringProperty(linePtr, 7));
                            }
                        }
                        finally
                        {
                            SafeRelease(linePtr);
                        }
                    }
                    return NormalizeOcrLines(lines);
                }
            }

            string fallback = ReadHStringProperty(ocrResult, 8);
            return string.IsNullOrWhiteSpace(fallback) ? string.Empty : NormalizeOcrLines([fallback]);
        }
        finally
        {
            SafeRelease(linesView);
            SafeRelease(ocrResult);

            if (asyncInfo != IntPtr.Zero)
            {
                try { GetVtblDelegate<VoidDelegate>(asyncInfo, 10)(asyncInfo); } catch { }
                SafeRelease(asyncInfo);
            }

            SafeRelease(asyncOp);
            SafeRelease(ocrEngine);
            CloseAndRelease(softwareBitmap);
            SafeRelease(buffer);
        }
    }

    private static IntPtr CreateWinRtBuffer(byte[] data)
    {
        IntPtr factory = IntPtr.Zero;
        IntPtr buffer = IntPtr.Zero;
        IntPtr byteAccess = IntPtr.Zero;
        try
        {
            factory = GetActivationFactory(BufferClassName, IidBufferFactory);
            if (factory == IntPtr.Zero)
                return IntPtr.Zero;

            uint capacity = (uint)data.Length;
            var create = GetVtblDelegate<CreateBufferDelegate>(factory, 6);
            int hr = create(factory, capacity, out buffer);
            if (hr < 0 || buffer == IntPtr.Zero)
                return IntPtr.Zero;

            var putLength = GetVtblDelegate<PutLengthDelegate>(buffer, 8);
            hr = putLength(buffer, capacity);
            if (hr < 0)
            {
                SafeRelease(buffer);
                return IntPtr.Zero;
            }

            Guid iidByteAccess = IidBufferByteAccess;
            hr = Marshal.QueryInterface(buffer, ref iidByteAccess, out byteAccess);
            if (hr < 0 || byteAccess == IntPtr.Zero)
            {
                SafeRelease(buffer);
                return IntPtr.Zero;
            }

            var getRawPtr = GetVtblDelegate<BufferByteAccessDelegate>(byteAccess, 3);
            hr = getRawPtr(byteAccess, out IntPtr rawPtr);
            if (hr < 0 || rawPtr == IntPtr.Zero)
            {
                SafeRelease(buffer);
                return IntPtr.Zero;
            }

            Marshal.Copy(data, 0, rawPtr, data.Length);
            IntPtr result = buffer;
            buffer = IntPtr.Zero;
            return result;
        }
        finally
        {
            SafeRelease(byteAccess);
            SafeRelease(buffer);
            SafeRelease(factory);
        }
    }

    private static IntPtr CreateSoftwareBitmapFromBuffer(IntPtr buffer, int width, int height)
    {
        IntPtr statics = IntPtr.Zero;
        try
        {
            statics = GetActivationFactory(SoftwareBitmapClassName, IidSoftwareBitmapStatics);
            if (statics == IntPtr.Zero)
                return IntPtr.Zero;

            var create = GetVtblDelegate<CreateCopyWithAlphaFromBufferDelegate>(statics, 10);
            int hr = create(statics, buffer, BitmapPixelFormatBgra8, width, height, BitmapAlphaModePremultiplied, out IntPtr bmp);
            if (hr < 0)
            {
                SafeRelease(bmp);
                return IntPtr.Zero;
            }
            return bmp;
        }
        finally
        {
            SafeRelease(statics);
        }
    }

    private static IntPtr CreateOcrEngine(string? languageTag)
    {
        IntPtr ocrStatics = IntPtr.Zero;
        IntPtr langFactory = IntPtr.Zero;
        IntPtr language = IntPtr.Zero;
        IntPtr hTag = IntPtr.Zero;
        try
        {
            ocrStatics = GetActivationFactory(OcrEngineClassName, IidOcrEngineStatics);
            if (ocrStatics == IntPtr.Zero)
                return IntPtr.Zero;

            if (!string.IsNullOrWhiteSpace(languageTag))
            {
                langFactory = GetActivationFactory(LanguageClassName, IidLanguageFactory);
                if (langFactory != IntPtr.Zero &&
                    WindowsCreateString(languageTag, languageTag.Length, out hTag) >= 0)
                {
                    var createLang = GetVtblDelegate<CreateLanguageDelegate>(langFactory, 6);
                    if (createLang(langFactory, hTag, out language) >= 0 && language != IntPtr.Zero)
                    {
                        var tryCreateFromLang = GetVtblDelegate<TryCreateFromLanguageDelegate>(ocrStatics, 9);
                        if (tryCreateFromLang(ocrStatics, language, out IntPtr engine) >= 0 && engine != IntPtr.Zero)
                            return engine;
                    }
                }
            }

            var tryCreateUserProfile = GetVtblDelegate<GetPtrDelegate>(ocrStatics, 10);
            if (tryCreateUserProfile(ocrStatics, out IntPtr fallbackEngine) >= 0 && fallbackEngine != IntPtr.Zero)
                return fallbackEngine;

            return IntPtr.Zero;
        }
        finally
        {
            if (hTag != IntPtr.Zero)
                WindowsDeleteString(hTag);
            SafeRelease(language);
            SafeRelease(langFactory);
            SafeRelease(ocrStatics);
        }
    }

    private static byte[] ExtractPArgbBytes(Drawing.Bitmap bitmap, out int width, out int height)
    {
        width = bitmap.Width;
        height = bitmap.Height;
        var rect = new Drawing.Rectangle(0, 0, width, height);
        Imaging.BitmapData data = bitmap.LockBits(rect, Imaging.ImageLockMode.ReadOnly, Imaging.PixelFormat.Format32bppPArgb);
        try
        {
            int rowBytes = width * 4;
            byte[] buffer = new byte[rowBytes * height];
            if (data.Stride == rowBytes)
            {
                Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);
            }
            else
            {
                for (int y = 0; y < height; y++)
                {
                    Marshal.Copy(data.Scan0 + y * data.Stride, buffer, y * rowBytes, rowBytes);
                }
            }
            return buffer;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    [ThreadStatic]
    private static bool s_roInitialized;

    private static void EnsureRoInitialized()
    {
        if (s_roInitialized)
            return;

        int hr = RoInitialize(RoInitMultiThreaded);
        if (hr >= 0 || hr == RpcEChangedMode)
        {
            s_roInitialized = true;
        }
    }

    private static IntPtr GetActivationFactory(string className, Guid iid)
    {
        IntPtr hClass = IntPtr.Zero;
        try
        {
            int hr = WindowsCreateString(className, className.Length, out hClass);
            if (hr < 0 || hClass == IntPtr.Zero)
                return IntPtr.Zero;

            Guid localIid = iid;
            hr = RoGetActivationFactory(hClass, ref localIid, out IntPtr factory);
            return hr >= 0 ? factory : IntPtr.Zero;
        }
        finally
        {
            if (hClass != IntPtr.Zero)
                WindowsDeleteString(hClass);
        }
    }

    private static string ReadHStringProperty(IntPtr comObject, int vtableSlot)
    {
        IntPtr hStr = IntPtr.Zero;
        try
        {
            var getter = GetVtblDelegate<GetHStringDelegate>(comObject, vtableSlot);
            if (getter(comObject, out hStr) < 0 || hStr == IntPtr.Zero)
                return string.Empty;

            IntPtr raw = WindowsGetStringRawBuffer(hStr, out uint len);
            if (raw == IntPtr.Zero || len == 0)
                return string.Empty;

            return Marshal.PtrToStringUni(raw, (int)len) ?? string.Empty;
        }
        finally
        {
            if (hStr != IntPtr.Zero)
                WindowsDeleteString(hStr);
        }
    }

    private static T GetVtblDelegate<T>(IntPtr comObject, int slot) where T : Delegate
    {
        IntPtr vtbl = Marshal.ReadIntPtr(comObject);
        IntPtr fnPtr = Marshal.ReadIntPtr(vtbl, slot * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer<T>(fnPtr);
    }

    private static void CloseAndRelease(IntPtr comObject)
    {
        if (comObject == IntPtr.Zero)
            return;

        IntPtr closable = IntPtr.Zero;
        try
        {
            Guid iidClosable = IidClosable;
            if (Marshal.QueryInterface(comObject, ref iidClosable, out closable) >= 0 && closable != IntPtr.Zero)
            {
                GetVtblDelegate<CloseDelegate>(closable, 6)(closable);
            }
        }
        catch
        {
            // Ignore close errors.
        }
        finally
        {
            SafeRelease(closable);
            SafeRelease(comObject);
        }
    }

    private static void SafeRelease(IntPtr comObject)
    {
        if (comObject != IntPtr.Zero)
            Marshal.Release(comObject);
    }
}
