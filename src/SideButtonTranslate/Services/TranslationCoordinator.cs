using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using SideButtonTranslate.Models;
using SideButtonTranslate.Native;
using Drawing = System.Drawing;

namespace SideButtonTranslate.Services;

internal sealed class TranslationUpdateGate
{
    private readonly long _throttleMs;
    private readonly Action<Action> _enqueueUi;
    private readonly Action<TranslationUpdate> _publish;
    private readonly Func<long> _clockMs;
    private readonly object _streamLock = new();

    private long _generation;
    private long _finalizedGeneration = -1;
    private long _lastPushTick;
    private TranslationUpdate? _pendingStreamUpdate;
    private long _pendingStreamGeneration = -1;
    private bool _streamDispatchScheduled;

    public long CurrentGeneration => Volatile.Read(ref _generation);

    public TranslationUpdateGate(
        long throttleMs,
        Action<Action> enqueueUi,
        Action<TranslationUpdate> publish,
        Func<long>? clockMs = null)
    {
        _throttleMs = throttleMs;
        _enqueueUi = enqueueUi;
        _publish = publish;
        _clockMs = clockMs ?? (() => Environment.TickCount64);
    }

    public long BeginRequest()
    {
        long gen = Interlocked.Increment(ref _generation);
        lock (_streamLock)
        {
            _pendingStreamUpdate = null;
            _pendingStreamGeneration = -1;
            _lastPushTick = 0;
        }
        return gen;
    }

    public void CancelCurrent()
    {
        Interlocked.Increment(ref _generation);
        lock (_streamLock)
        {
            _pendingStreamUpdate = null;
            _pendingStreamGeneration = -1;
        }
    }

    public void PublishThrottled(long requestId, TranslationUpdate update)
    {
        if (Volatile.Read(ref _generation) != requestId ||
            Volatile.Read(ref _finalizedGeneration) == requestId)
        {
            return;
        }

        bool shouldSchedule = false;
        lock (_streamLock)
        {
            if (Volatile.Read(ref _generation) != requestId ||
                Volatile.Read(ref _finalizedGeneration) == requestId)
            {
                return;
            }

            _pendingStreamUpdate = update;
            _pendingStreamGeneration = requestId;

            if (!_streamDispatchScheduled)
            {
                long now = _clockMs();
                if (_lastPushTick == 0 || now - _lastPushTick >= _throttleMs)
                {
                    _lastPushTick = now;
                    _streamDispatchScheduled = true;
                    shouldSchedule = true;
                }
            }
        }

        if (shouldSchedule)
        {
            _enqueueUi(FlushPendingStreamUpdate);
        }
    }

    public void PublishImmediate(long requestId, TranslationUpdate update)
    {
        if (!update.IsStreaming)
        {
            Interlocked.Exchange(ref _finalizedGeneration, requestId);
            lock (_streamLock)
            {
                _pendingStreamUpdate = null;
                _pendingStreamGeneration = -1;
            }
        }

        _enqueueUi(() =>
        {
            if (Volatile.Read(ref _generation) != requestId)
                return;
            _publish(update);
        });
    }

    public void DispatchIfCurrent(long requestId, Action action)
    {
        _enqueueUi(() =>
        {
            if (Volatile.Read(ref _generation) != requestId)
                return;
            action();
        });
    }

    private void FlushPendingStreamUpdate()
    {
        TranslationUpdate? capturedUpdate;
        long capturedGen;

        lock (_streamLock)
        {
            capturedUpdate = _pendingStreamUpdate;
            capturedGen = _pendingStreamGeneration;
            _pendingStreamUpdate = null;
            _pendingStreamGeneration = -1;
            _streamDispatchScheduled = false;
        }

        if (capturedUpdate is null)
            return;

        if (Volatile.Read(ref _generation) != capturedGen ||
            Volatile.Read(ref _finalizedGeneration) == capturedGen)
        {
            return;
        }

        _publish(capturedUpdate);
    }
}

internal sealed class TranslationCoordinator : IDisposable
{
    private const long StreamUiThrottleMs = 35;

    private readonly SettingsService _settingsService;
    private readonly SelectionCaptureService _captureService;
    private readonly LanguageDetector _languageDetector;
    private readonly DictionaryService _dictionaryService;
    private readonly LlmTranslationService _llmService;
    private readonly WindowsOcrService _ocrService;
    private readonly Dispatcher _uiDispatcher;
    private readonly TranslationUpdateGate _updateGate;
    private readonly string _llmCachePath;
    private readonly ConcurrentDictionary<string, string> _llmCache = new(StringComparer.Ordinal);
    private readonly object _llmCacheLock = new();
    private readonly object _stateLock = new();

    private CancellationTokenSource? _activeCts;
    private TranslationPlan? _lastPlan;
    private bool _lastWasDictionary;
    private bool _lastWasOcr;

    public event Action<CapturedSelection, TranslationPlan>? PopupOpenRequested;
    public event Action<TranslationUpdate>? UpdatePublished;

    public TranslationCoordinator(
        SettingsService settingsService,
        SelectionCaptureService captureService,
        LanguageDetector languageDetector,
        DictionaryService dictionaryService,
        LlmTranslationService llmService,
        WindowsOcrService ocrService,
        Dispatcher uiDispatcher)
    {
        _settingsService = settingsService;
        _captureService = captureService;
        _languageDetector = languageDetector;
        _dictionaryService = dictionaryService;
        _llmService = llmService;
        _ocrService = ocrService;
        _uiDispatcher = uiDispatcher;
        _updateGate = new TranslationUpdateGate(
            StreamUiThrottleMs,
            action => _uiDispatcher.BeginInvoke(DispatcherPriority.Normal, action),
            update => UpdatePublished?.Invoke(update));
        _llmCachePath = Path.Combine(settingsService.DataDirectory, "llm_word_cache.json");
        LoadLlmCache();
    }

    public async Task HandleSideButtonTriggerAsync(int physX, int physY)
    {
        long requestId = BeginNewRequest(out CancellationTokenSource cts);
        CancellationToken ct = cts.Token;

        try
        {
            var settings = _settingsService.Current;
            var selection = await _captureService.CaptureAsync(physX, physY, ct).ConfigureAwait(false);

            if (!selection.HasText)
            {
                GlobalMouseHook.ReplaySideButtonClick(settings.TriggerButton);
                return;
            }

            var plan = _languageDetector.PlanQuery(selection.Text, settings.MyLanguage, settings.SecondLanguage);
            _lastPlan = plan;
            _lastWasDictionary = false;
            _lastWasOcr = false;

            await RequestPopupOpenAsync(requestId, selection, plan, ct).ConfigureAwait(false);

            await ExecutePlanAsync(requestId, plan, settings, bypassCache: false, escalateToLlm: false, isFromOcr: false, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Replaced by a newer trigger.
        }
        catch (Exception ex)
        {
            PublishError(requestId, ex.Message);
        }
        finally
        {
            ReleaseRequestCts(cts);
        }
    }

    public async Task HandleHotkeyTriggerAsync()
    {
        var settings = _settingsService.Current;
        if (ForegroundAppGuard.ShouldBypassCurrentForeground(settings))
            return;

        long requestId = BeginNewRequest(out CancellationTokenSource cts);
        CancellationToken ct = cts.Token;

        try
        {
            Win32Methods.GetCursorPos(out var pt);
            var selection = await _captureService
                .CaptureAsync(pt.X, pt.Y, ct, releaseModifiersForClipboard: true)
                .ConfigureAwait(false);

            if (!selection.HasText)
                return;

            var plan = _languageDetector.PlanQuery(selection.Text, settings.MyLanguage, settings.SecondLanguage);
            _lastPlan = plan;
            _lastWasDictionary = false;
            _lastWasOcr = false;

            await RequestPopupOpenAsync(requestId, selection, plan, ct).ConfigureAwait(false);

            await ExecutePlanAsync(requestId, plan, settings, bypassCache: false, escalateToLlm: false, isFromOcr: false, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Replaced by a newer trigger.
        }
        catch (Exception ex)
        {
            PublishError(requestId, ex.Message);
        }
        finally
        {
            ReleaseRequestCts(cts);
        }
    }

    public async Task HandleOcrRegionAsync(Rect physicalRect)
    {
        if (physicalRect.IsEmpty ||
            physicalRect.Width < ScreenCaptureService.MinCaptureDimensionPx ||
            physicalRect.Height < ScreenCaptureService.MinCaptureDimensionPx)
        {
            return;
        }

        long requestId = BeginNewRequest(out CancellationTokenSource cts);
        CancellationToken ct = cts.Token;

        try
        {
            // Allow DWM to finish hiding the selection overlay before capturing the screen pixels
            await Task.Delay(20, ct).ConfigureAwait(false);

            using Drawing.Bitmap? bitmap = ScreenCaptureService.CapturePhysicalRect(physicalRect);
            if (bitmap is null)
                return;

            var settings = _settingsService.Current;
            var selection = new CapturedSelection(
                string.Empty,
                physicalRect,
                new Point(physicalRect.Right, physicalRect.Bottom),
                HasText: false);
            var placeholderPlan = new TranslationPlan(
                string.Empty,
                LanguageCode.Other,
                settings.MyLanguage,
                QueryMode.SentenceLlmTranslation);

            _lastPlan = null;
            _lastWasDictionary = false;

            await RequestPopupOpenAsync(requestId, selection, placeholderPlan, ct).ConfigureAwait(false);

            if (_ocrService.GetAvailableLanguages().Count == 0)
            {
                PublishError(requestId, LocalizationService.Get("Str_OcrNoLanguagePack"));
                return;
            }

            string ocrText = await _ocrService.RecognizeBitmapAsync(bitmap, settings, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(ocrText))
            {
                PublishError(requestId, LocalizationService.Get("Str_OcrNoTextFound"));
                return;
            }

            var plan = _languageDetector.PlanQuery(ocrText, settings.MyLanguage, settings.SecondLanguage);
            _lastPlan = plan;
            _lastWasDictionary = false;
            _lastWasOcr = true;

            await ExecutePlanAsync(requestId, plan, settings, bypassCache: false, escalateToLlm: false, isFromOcr: true, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Replaced by a newer trigger.
        }
        catch (Exception ex)
        {
            PublishError(requestId, ex.Message);
        }
        finally
        {
            ReleaseRequestCts(cts);
        }
    }

    public async Task RetryLastAsync()
    {
        if (_lastPlan is null)
            return;

        long requestId = BeginNewRequest(out CancellationTokenSource cts);
        CancellationToken ct = cts.Token;

        var plan = _lastPlan;
        var settings = _settingsService.Current;
        bool escalate = _lastWasDictionary;
        bool isFromOcr = _lastWasOcr;

        PublishImmediate(requestId, new TranslationUpdate(true, false, false, null, null, string.Empty, SourceText: plan.SourceText));

        try
        {
            await ExecutePlanAsync(requestId, plan, settings, bypassCache: true, escalateToLlm: escalate, isFromOcr: isFromOcr, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Replaced.
        }
        catch (Exception ex)
        {
            PublishError(requestId, ex.Message);
        }
        finally
        {
            ReleaseRequestCts(cts);
        }
    }

    public void CancelCurrent()
    {
        CancellationTokenSource? toCancel;
        lock (_stateLock)
        {
            _updateGate.CancelCurrent();
            toCancel = _activeCts;
            _activeCts = null;
        }

        try
        {
            toCancel?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already finished and disposed by its owning task.
        }
    }

    private long BeginNewRequest(out CancellationTokenSource cts)
    {
        CancellationTokenSource? previous;
        long requestId;
        cts = new CancellationTokenSource();

        lock (_stateLock)
        {
            requestId = _updateGate.BeginRequest();
            previous = _activeCts;
            _activeCts = cts;
        }

        try
        {
            previous?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already finished and disposed by its owning task.
        }

        return requestId;
    }

    private void ReleaseRequestCts(CancellationTokenSource cts)
    {
        lock (_stateLock)
        {
            if (ReferenceEquals(_activeCts, cts))
            {
                _activeCts = null;
            }
        }

        cts.Dispose();
    }

    private async Task RequestPopupOpenAsync(
        long requestId,
        CapturedSelection selection,
        TranslationPlan plan,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await _uiDispatcher.InvokeAsync(() =>
        {
            if (_updateGate.CurrentGeneration != requestId)
                return;
            PopupOpenRequested?.Invoke(selection, plan);
        }, DispatcherPriority.Normal).Task.ConfigureAwait(false);
    }

    private async Task ExecutePlanAsync(
        long requestId,
        TranslationPlan plan,
        AppSettings settings,
        bool bypassCache,
        bool escalateToLlm,
        bool isFromOcr,
        CancellationToken ct)
    {
        if (plan.Mode == QueryMode.SecondLanguageWordDict && !escalateToLlm)
        {
            var dictHit = await _dictionaryService.LookupAsync(
                plan.SourceText,
                plan.DetectedLanguage,
                plan.TargetLanguage,
                useOfflineDict: true,
                ct).ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();

            if (dictHit is not null)
            {
                _lastWasDictionary = true;
                PublishImmediate(requestId, new TranslationUpdate(
                    IsStreaming: false,
                    IsError: false,
                    IsDictionary: true,
                    Headword: dictHit.Headword,
                    Phonetic: dictHit.Phonetic,
                    BodyText: dictHit.Definition,
                    BadgeText: dictHit.SourceName,
                    SourceText: plan.SourceText));
                return;
            }
        }

        bool isSynonyms = plan.Mode == QueryMode.MyLanguageWordSynonyms;
        string cacheKey = $"v2:{plan.Mode}:{plan.DetectedLanguage}->{plan.TargetLanguage}:{plan.SourceText}";
        if (!bypassCache && isSynonyms && _llmCache.TryGetValue(cacheKey, out string? cachedSynonyms))
        {
            _lastWasDictionary = false;
            PublishImmediate(requestId, new TranslationUpdate(false, false, false, null, null, cachedSynonyms, SourceText: plan.SourceText, IsSynonyms: true));
            return;
        }

        string finalText = await _llmService.StreamTranslateAsync(
            plan,
            settings,
            partial => PublishThrottled(requestId, new TranslationUpdate(true, false, false, null, null, partial, SourceText: plan.SourceText, IsSynonyms: isSynonyms)),
            forceDetailedDictionary: escalateToLlm,
            ct,
            isFromOcr: isFromOcr).ConfigureAwait(false);

        ct.ThrowIfCancellationRequested();

        _lastWasDictionary = false;
        PublishImmediate(requestId, new TranslationUpdate(false, false, false, null, null, finalText, SourceText: plan.SourceText, IsSynonyms: isSynonyms));

        if (isSynonyms)
        {
            _llmCache[cacheKey] = finalText;
            PersistLlmCacheAsync();
        }
    }

    private void PublishThrottled(long requestId, TranslationUpdate update)
    {
        _updateGate.PublishThrottled(requestId, update);
    }

    private void PublishImmediate(long requestId, TranslationUpdate update)
    {
        _updateGate.PublishImmediate(requestId, update);
    }

    private void PublishError(long requestId, string message)
    {
        PublishImmediate(requestId, new TranslationUpdate(false, true, false, null, null, message));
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
