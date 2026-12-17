using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using SideButtonTranslate.Models;
using SideButtonTranslate.Native;

namespace SideButtonTranslate.Services;

internal sealed class TranslationCoordinator : IDisposable
{
    private const long StreamUiThrottleMs = 35;

    private readonly SettingsService _settingsService;
    private readonly SelectionCaptureService _captureService;
    private readonly LanguageDetector _languageDetector;
    private readonly DictionaryService _dictionaryService;
    private readonly LlmTranslationService _llmService;
    private readonly Dispatcher _uiDispatcher;
    private readonly string _llmCachePath;
    private readonly ConcurrentDictionary<string, string> _llmCache = new(StringComparer.Ordinal);
    private readonly object _llmCacheLock = new();

    private CancellationTokenSource? _activeCts;
    private TranslationPlan? _lastPlan;
    private bool _lastWasDictionary;
    private long _lastUiPushTick;

    public event Action<CapturedSelection, TranslationPlan>? PopupOpenRequested;
    public event Action<TranslationUpdate>? UpdatePublished;

    public TranslationCoordinator(
        SettingsService settingsService,
        SelectionCaptureService captureService,
        LanguageDetector languageDetector,
        DictionaryService dictionaryService,
        LlmTranslationService llmService,
        Dispatcher uiDispatcher)
    {
        _settingsService = settingsService;
        _captureService = captureService;
        _languageDetector = languageDetector;
        _dictionaryService = dictionaryService;
        _llmService = llmService;
        _uiDispatcher = uiDispatcher;
        _llmCachePath = Path.Combine(settingsService.DataDirectory, "llm_word_cache.json");
        LoadLlmCache();
    }

    public async Task HandleSideButtonTriggerAsync(int physX, int physY)
    {
        CancelCurrent();
        var cts = new CancellationTokenSource();
        _activeCts = cts;
        CancellationToken ct = cts.Token;

        try
        {
            var settings = _settingsService.Current;
            var selection = await _captureService.CaptureAsync(physX, physY, ct).ConfigureAwait(false);

            if (!selection.HasText)
            {
                if (settings.SmartIntercept)
                {
                    GlobalMouseHook.ReplaySideButtonClick(settings.TriggerButton);
                }
                return;
            }

            var plan = _languageDetector.PlanQuery(selection.Text, settings.MyLanguage, settings.SecondLanguage);
            _lastPlan = plan;
            _lastWasDictionary = false;

            await _uiDispatcher.InvokeAsync(() => PopupOpenRequested?.Invoke(selection, plan)).Task.ConfigureAwait(false);

            await ExecutePlanAsync(plan, settings, bypassCache: false, escalateToLlm: false, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Replaced by a newer trigger.
        }
        catch (Exception ex)
        {
            PublishError(ex.Message);
        }
    }

    public async Task RetryLastAsync()
    {
        if (_lastPlan is null)
            return;

        CancelCurrent();
        var cts = new CancellationTokenSource();
        _activeCts = cts;
        CancellationToken ct = cts.Token;

        var plan = _lastPlan;
        var settings = _settingsService.Current;
        bool escalate = _lastWasDictionary;

        PublishImmediate(new TranslationUpdate(true, false, false, null, null, string.Empty));

        try
        {
            await ExecutePlanAsync(plan, settings, bypassCache: true, escalateToLlm: escalate, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Replaced.
        }
        catch (Exception ex)
        {
            PublishError(ex.Message);
        }
    }

    public void CancelCurrent()
    {
        try
        {
            _activeCts?.Cancel();
            _activeCts?.Dispose();
        }
        catch
        {
            // Ignore disposal races.
        }
        _activeCts = null;
    }

    private async Task ExecutePlanAsync(
        TranslationPlan plan,
        AppSettings settings,
        bool bypassCache,
        bool escalateToLlm,
        CancellationToken ct)
    {
        if (plan.Mode == QueryMode.SecondLanguageWordDict && !escalateToLlm)
        {
            var dictHit = await _dictionaryService.LookupAsync(
                plan.SourceText,
                plan.DetectedLanguage,
                plan.TargetLanguage,
                settings.UseOfflineDictionary,
                ct).ConfigureAwait(false);

            if (dictHit is not null)
            {
                _lastWasDictionary = true;
                PublishImmediate(new TranslationUpdate(
                    IsStreaming: false,
                    IsError: false,
                    IsDictionary: true,
                    Headword: dictHit.Headword,
                    Phonetic: dictHit.Phonetic,
                    BodyText: dictHit.Definition,
                    BadgeText: dictHit.SourceName));
                return;
            }
        }

        string cacheKey = $"{plan.Mode}:{plan.DetectedLanguage}->{plan.TargetLanguage}:{plan.SourceText}";
        if (!bypassCache && plan.Mode == QueryMode.MyLanguageWordSynonyms && _llmCache.TryGetValue(cacheKey, out string? cachedSynonyms))
        {
            _lastWasDictionary = false;
            PublishImmediate(new TranslationUpdate(false, false, false, null, null, cachedSynonyms));
            return;
        }

        Interlocked.Exchange(ref _lastUiPushTick, 0);

        string finalText = await _llmService.StreamTranslateAsync(
            plan,
            settings,
            partial => PublishThrottled(new TranslationUpdate(true, false, false, null, null, partial)),
            forceDetailedDictionary: escalateToLlm,
            ct).ConfigureAwait(false);

        _lastWasDictionary = false;
        PublishImmediate(new TranslationUpdate(false, false, false, null, null, finalText));

        if (plan.Mode == QueryMode.MyLanguageWordSynonyms)
        {
            _llmCache[cacheKey] = finalText;
            PersistLlmCacheAsync();
        }
    }

    private void PublishThrottled(TranslationUpdate update)
    {
        long now = Environment.TickCount64;
        long prev = Interlocked.Read(ref _lastUiPushTick);
        if (now - prev < StreamUiThrottleMs)
            return;

        if (Interlocked.CompareExchange(ref _lastUiPushTick, now, prev) == prev)
        {
            _uiDispatcher.BeginInvoke(DispatcherPriority.Background, () => UpdatePublished?.Invoke(update));
        }
    }

    private void PublishImmediate(TranslationUpdate update)
    {
        _uiDispatcher.BeginInvoke(() => UpdatePublished?.Invoke(update));
    }

    private void PublishError(string message)
    {
        PublishImmediate(new TranslationUpdate(false, true, false, null, null, message));
    }

    private void LoadLlmCache()
    {
        try
        {
            if (!File.Exists(_llmCachePath))
                return;
            string json = File.ReadAllText(_llmCachePath);
            var data = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            if (data is null)
                return;
            foreach (var kv in data)
                _llmCache[kv.Key] = kv.Value;
        }
        catch
        {
            // Ignore cache read error.
        }
    }

    private void PersistLlmCacheAsync()
    {
        _ = Task.Run(() =>
        {
            lock (_llmCacheLock)
            {
                try
                {
                    var snap = _llmCache.Take(500).ToDictionary(k => k.Key, v => v.Value);
                    File.WriteAllText(_llmCachePath, JsonSerializer.Serialize(snap));
                }
                catch
                {
                    // Non-fatal.
                }
            }
        });
    }

    public void Dispose()
    {
        CancelCurrent();
        _dictionaryService.Dispose();
        _llmService.Dispose();
    }
}
