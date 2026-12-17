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
        bool forceDetailedDictionary = false)
    {
        string targetName = plan.TargetLanguage.ToPromptName();
        string myLangName = settings.MyLanguage.ToPromptName();

        if (plan.Mode == QueryMode.MyLanguageWordSynonyms)
        {
            string sys =
                $"You are a concise bilingual lexicographer. The user gives a single word or short idiom in {myLangName}. " +
                $"Provide 3 to 5 accurate and natural {targetName} words/expressions for it, and briefly explain the nuance/usage difference between them in {myLangName}. " +
                "Format EVERY line strictly as:\n- <word>：<concise meaning and nuance in " + myLangName + ">\n" +
                "Output ONLY the bullet lines. No introduction, no conclusion, no markdown headers.";
            return (sys, plan.SourceText);
        }

        if (plan.Mode == QueryMode.SecondLanguageWordDict || forceDetailedDictionary)
        {
            string sys =
                $"You are a concise bilingual dictionary. Define the given word in {targetName}. " +
                "Include phonetic/pinyin on the first line if applicable, followed by part-of-speech and concise meanings (max 4 short lines). " +
                "Do not add conversational filler.";
            return (sys, plan.SourceText);
        }

        string sentenceSys =
            $"You are a fast, accurate translator. Translate the user's text naturally into {targetName}. " +
            "Preserve original meaning, tone, and line breaks. Output ONLY the translated text with no quotes, notes, or explanations.";
        return (sentenceSys, plan.SourceText);
    }

    public async Task<string> StreamTranslateAsync(
        TranslationPlan plan,
        AppSettings settings,
        Action<string> onPartialText,
        bool forceDetailedDictionary,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(settings.ApiBaseUrl) || string.IsNullOrWhiteSpace(settings.ModelName))
            throw new InvalidOperationException(LocalizationService.Get("Str_ErrMissingUrlOrModel"));

        if (string.IsNullOrWhiteSpace(settings.ApiKey))
            throw new InvalidOperationException(LocalizationService.Get("Str_ErrMissingApiKey"));

        string endpoint = BuildCompletionsEndpoint(settings.ApiBaseUrl);
        var (sysPrompt, userPrompt) = BuildPrompts(plan, settings, forceDetailedDictionary);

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
        while (!reader.EndOfStream)
        {
            ct.ThrowIfCancellationRequested();
            string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null)
                break;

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
