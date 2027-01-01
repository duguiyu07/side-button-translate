using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using SideButtonTranslate.Models;

namespace SideButtonTranslate.Services;

internal static class LlmStreamParser
{
    public static bool TryParseSseLine(string line, out string? delta, out bool isDone)
    {
        delta = null;
        isDone = false;

        if (string.IsNullOrWhiteSpace(line))
            return false;

        string trimmed = line.Trim();
        if (!trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return false;

        string payload = trimmed[5..].Trim();
        if (string.Equals(payload, "[DONE]", StringComparison.Ordinal))
        {
            isDone = true;
            return true;
        }

        try
        {
            using var doc = JsonDocument.Parse(payload);
            if (doc.RootElement.TryGetProperty("choices", out var choices) &&
                choices.ValueKind == JsonValueKind.Array &&
                choices.GetArrayLength() > 0)
            {
                var first = choices[0];
                if (first.TryGetProperty("delta", out var deltaObj) &&
                    deltaObj.TryGetProperty("content", out var contentProp) &&
                    contentProp.ValueKind == JsonValueKind.String)
                {
                    delta = contentProp.GetString();
                    return true;
                }

                if (first.TryGetProperty("message", out var msgObj) &&
                    msgObj.TryGetProperty("content", out var msgContent) &&
                    msgContent.ValueKind == JsonValueKind.String)
                {
                    delta = msgContent.GetString();
                    return true;
                }
            }
        }
        catch
        {
            return false;
        }

        return false;
    }
}

internal sealed class LlmTranslationService : IDisposable
{
    private readonly HttpClient _http;

    public LlmTranslationService(HttpClient? httpClient = null)
    {
        _http = httpClient ?? new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        })
        {
            Timeout = TimeSpan.FromSeconds(45)
        };
    }

    public static (string SystemPrompt, string UserPrompt) BuildPrompts(
        TranslationPlan plan,
        AppSettings settings,
        bool forceDetailedDictionary = false,
        bool isFromOcr = false)
    {
        string targetName = plan.TargetLanguage.ToPromptName();
        string myLangName = settings.MyLanguage.ToPromptName();
        bool useOcrCorrection = isFromOcr && settings.EnableOcrAiCorrection;

        if (plan.Mode == QueryMode.MyLanguageWordSynonyms)
        {
            string sys =
                $"You are a concise bilingual lexicographer. The user gives a single word or short idiom in {myLangName}. " +
                (useOcrCorrection
                    ? "Note: the input comes from screen OCR and may contain minor visually similar character misreads; silently infer the intended word from context before answering. "
                    : string.Empty) +
                $"Provide 3 to 4 most accurate and natural {targetName} equivalents, ordered from most common to more specific. " +
                "Format EVERY line strictly as:\n" +
                $"- **<word>** [<optional 2-4 char usage/register tag in {myLangName}>]：<ultra-concise core distinction in {myLangName}, max 12 chars, no period>\n" +
                "Example style (Chinese -> English):\n" +
                "- **landscape** [常用]：自然或人工整体景色\n" +
                "- **scenery** [不可数]：侧重自然风光\n" +
                "- **vista** [书面]：开阔壮丽的远景\n" +
                "Keep each explanation crisp, direct, and under one short clause. Output ONLY the bullet lines with no introduction, conclusion, or extra commentary.";
            return (sys, plan.SourceText);
        }

        if (plan.Mode == QueryMode.SecondLanguageWordDict || forceDetailedDictionary)
        {
            string sys = useOcrCorrection
                ? $"You are a concise bilingual dictionary. The user's input comes from screen OCR and may contain minor character typos or visually similar misreads (e.g., l/I/1, 0/O, rn/m). " +
                  $"If there is an obvious OCR typo, infer the intended word and show the corrected word followed by its phonetic/pinyin on the first line; otherwise show phonetic/pinyin on the first line if applicable, followed by part-of-speech and concise meanings in {targetName} (max 4 short lines). Do not add conversational filler."
                : $"You are a concise bilingual dictionary. Define the given word in {targetName}. " +
                  "Include phonetic/pinyin on the first line if applicable, followed by part-of-speech and concise meanings (max 4 short lines). " +
                  "Do not add conversational filler.";
            return (sys, plan.SourceText);
        }

        string sentenceSys = useOcrCorrection
            ? $"You are a fast, accurate translator. The user's text comes from screen OCR and may contain visually similar character errors (e.g., l/I/1, 0/O, rn/m, misread CJK/Kana characters), stray symbols, or broken line wraps. " +
              $"Silently infer and correct obvious OCR mistakes from context, then translate the text naturally into {targetName}. " +
              "Preserve original meaning, tone, logical paragraph breaks, Markdown formatting, and LaTeX math formulas ($...$, $$...$$, \\(...\\), \\[...\\]) intact. " +
              "Keep inline math ($...$) on the same line as surrounding text; NEVER insert line breaks between symbols of a formula. If a formula in the input is fragmented across lines or written as plain Unicode math, reconstruct it cleanly as valid inline LaTeX ($...$, or $$...$$ only for standalone equations). " +
              "Output ONLY the translated text without mentioning OCR errors, quotes, notes, or explanations."
            : $"You are a fast, accurate translator. Translate the user's text naturally into {targetName}. " +
              "Preserve original meaning, tone, logical paragraph breaks, Markdown formatting, and LaTeX math formulas ($...$, $$...$$, \\(...\\), \\[...\\]) intact. " +
              "Keep inline math ($...$) on the same line as surrounding text; NEVER insert line breaks between symbols of a formula. If a formula in the input is fragmented across lines (e.g., copied from a webpage or PDF) or written as plain Unicode math, reconstruct it cleanly as valid inline LaTeX ($...$, or $$...$$ only for standalone equations). " +
              "Output ONLY the translated text with no quotes, notes, or explanations.";
        return (sentenceSys, plan.SourceText);
    }

    public async Task<string> StreamTranslateAsync(
        TranslationPlan plan,
        AppSettings settings,
        Action<string> onPartialText,
        bool forceDetailedDictionary,
        CancellationToken ct,
        bool isFromOcr = false)
    {
        if (string.IsNullOrWhiteSpace(settings.ApiBaseUrl) || string.IsNullOrWhiteSpace(settings.ModelName))
            throw new InvalidOperationException(LocalizationService.Get("Str_ErrMissingUrlOrModel"));

        if (string.IsNullOrWhiteSpace(settings.ApiKey))
            throw new InvalidOperationException(LocalizationService.Get("Str_ErrMissingApiKey"));

        string endpoint = BuildCompletionsEndpoint(settings.ApiBaseUrl);
        var (sysPrompt, userPrompt) = BuildPrompts(plan, settings, forceDetailedDictionary, isFromOcr);

        var requestBody = new
        {
            model = settings.ModelName.Trim(),
            stream = true,
            temperature = 0.2,
            messages = new[]
            {
                new { role = "system", content = sysPrompt },
                new { role = "user", content = userPrompt }
            }
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey.Trim());
        req.Content = new StringContent(JsonSerializer.Serialize(requestBody), Encoding.UTF8, "application/json");

        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            string errBody = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw new HttpRequestException(LocalizationService.Format("Str_ErrApiRequestFmt", (int)resp.StatusCode, ExtractErrorMessage(errBody)));
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var accumulated = new StringBuilder();
        string? line;
        while ((line = await reader.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
        {
            ct.ThrowIfCancellationRequested();

            if (LlmStreamParser.TryParseSseLine(line, out string? delta, out bool isDone))
            {
                if (isDone)
                    break;

                if (!string.IsNullOrEmpty(delta))
                {
                    accumulated.Append(delta);
                    onPartialText(accumulated.ToString());
                }
            }
        }

        string result = accumulated.ToString().Trim();
        if (string.IsNullOrEmpty(result))
            throw new InvalidOperationException(LocalizationService.Get("Str_ErrEmptyModelResponse"));

        return result;
    }

    public async Task<(bool Success, string Message, long LatencyMs)> TestConnectionAsync(
        AppSettings settings,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(settings.ApiBaseUrl) ||
            string.IsNullOrWhiteSpace(settings.ModelName) ||
            string.IsNullOrWhiteSpace(settings.ApiKey))
        {
            return (false, LocalizationService.Get("Str_TestMissingFields"), 0);
        }

        var sw = Stopwatch.StartNew();
        try
        {
            string endpoint = BuildCompletionsEndpoint(settings.ApiBaseUrl);
            var body = new
            {
                model = settings.ModelName.Trim(),
                stream = false,
                max_tokens = 8,
                messages = new[]
                {
                    new { role = "user", content = "Reply with OK" }
                }
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey.Trim());
            req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            sw.Stop();

            if (!resp.IsSuccessStatusCode)
            {
                string err = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                return (false, $"HTTP {(int)resp.StatusCode}: {ExtractErrorMessage(err)}", sw.ElapsedMilliseconds);
            }

            return (true, LocalizationService.Format("Str_TestSuccessFmt", sw.ElapsedMilliseconds), sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return (false, ex.Message, sw.ElapsedMilliseconds);
        }
    }

    public static string BuildCompletionsEndpoint(string baseUrl)
    {
        string trimmed = baseUrl.Trim().TrimEnd('/');
        if (trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            return trimmed;
        return $"{trimmed}/chat/completions";
    }

    private static string ExtractErrorMessage(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return LocalizationService.Get("Str_ErrUnknown");

        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("error", out var err) &&
                err.TryGetProperty("message", out var msg))
            {
                return msg.GetString() ?? raw;
            }
        }
        catch
        {
            // Return truncated raw text.
        }

        return raw.Length > 140 ? raw[..140] + "..." : raw;
    }

    public void Dispose() => _http.Dispose();
}
