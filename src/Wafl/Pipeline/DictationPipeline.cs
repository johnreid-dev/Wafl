using System.Diagnostics;
using System.Threading.Channels;
using Wafl.Audio;
using Wafl.Clips;
using Wafl.Injection;
using Wafl.Input;
using Wafl.Suggestions;
using Wafl.Transcription;
using Serilog;

namespace Wafl.Pipeline;

/// <summary>
/// Owns the push-to-talk dictation flow, wiring the three services together so <see cref="App"/>
/// only has to construct them: a PTT press starts capture, and a completed capture is transcribed
/// and injected into the focused field. Holding the wiring here (rather than in the WPF
/// <see cref="System.Windows.Application"/> host) keeps the orchestration unit-testable with fake
/// capture/transcription/injection seams.
/// </summary>
/// <remarks>
/// <para>
/// The pipeline subscribes to <see cref="IAudioCaptureService.CaptureCompleted"/> for its lifetime.
/// The push-to-talk hook is attached separately via <see cref="Attach"/> / <see cref="Detach"/>
/// because the hook is installed and torn down on the WPF UI thread by the host.
/// </para>
/// <para>
/// <see cref="PushToTalkHook"/> raises its press/release events on the WPF UI thread itself. Doing the
/// capture start/stop work there (device enumeration, <c>WaveInEvent</c> init, tray transition) blocks
/// the keyboard system long enough that Windows times the hook out and delivers the PTT key
/// un-swallowed, leaving it logically stuck. So the press/release handlers only enqueue onto an ordered
/// queue drained on a dedicated background worker, where <see cref="IAudioCaptureService.Start"/> /
/// <see cref="IAudioCaptureService.Stop"/> actually run. Enqueuing is non-blocking so the hook returns
/// at once; one reader keeps Start-before-Stop ordering under fast taps. Posting to the UI thread
/// (<c>Dispatcher.BeginInvoke</c>) instead would not help, since the work would still land on the very
/// thread the hook is starving.
/// </para>
/// </remarks>
internal sealed class DictationPipeline : IDisposable
{
    private readonly IAudioCaptureService _capture;
    private readonly ITranscriptionService _transcription;
    private readonly ITextInjector _injector;
    private readonly Func<bool> _isDiscordModeEnabled;
    private readonly Func<bool> _isDiscordForeground;
    private readonly IClipRecorder? _clipRecorder;
    private readonly IUnsureWordRecorder? _unsureWords;
    private readonly TimeProvider? _clock;

    // Read on each dictation, so a tray toggle or a Settings save applies to the next one. Returns
    // TranscriptReplacer.None while replacements are switched off.
    private readonly Func<TranscriptReplacer> _replacements;

    private readonly Channel<PttSignal> _signals =
        // Stryker disable once all : SingleReader is a fast-path hint; one reader either way (equivalent mutant)
        Channel.CreateUnbounded<PttSignal>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Task _worker;

    private IPushToTalkHook? _hook;
    private DictationToggle? _toggle;
    private bool _disposed;

    // Whether Discord was the foreground window at the moment the last capture started (PTT press),
    // snapshotted so the Discord-mode decision reflects the app the user aimed at when they began
    // dictating — not whatever happens to be focused after the multi-second transcription gap, which
    // could be an unrelated app. A single slot is enough: only one capture is
    // ever in flight. Volatile because it is written on the hook thread and read on the capture thread.
    private volatile bool _discordForegroundAtCaptureStart;

    public TranscriptionHistory History { get; } = new();

    // The last fire-and-forget transcription, tracked so Dispose can drain it before returning: once
    // Dispose returns, App.OnExit disposes the transcription service, and disposing it while native
    // inference is still in flight risks an AccessViolation/ObjectDisposedException (most
    // likely on a fast GPU that finishes capture and starts inference right as the user exits).
    // Guarded by its own lock because OnCaptureCompleted runs on the capture thread and Dispose on
    // the UI thread.
    private readonly object _inFlightLock = new();
    private Task _inFlight = Task.CompletedTask;

    internal DictationPipeline(
        IAudioCaptureService capture,
        ITranscriptionService transcription,
        ITextInjector injector,
        Func<bool> isDiscordModeEnabled,
        Func<bool> isDiscordForeground,
        IClipRecorder? clipRecorder = null,
        Func<TranscriptReplacer>? replacements = null,
        IUnsureWordRecorder? unsureWords = null,
        TimeProvider? clock = null)
    {
        _clock = clock;
        _capture = capture;
        _unsureWords = unsureWords;
        _replacements = replacements ?? (static () => TranscriptReplacer.None);
        _clipRecorder = clipRecorder;
        _transcription = transcription;
        _injector = injector;
        // Getters rather than captured bools so both the tray's live toggle and the current foreground
        // window are read at injection time, matching how the device provider closes over the current
        // settings. The formatter only fires when Discord mode is on AND Discord is foreground.
        _isDiscordModeEnabled = isDiscordModeEnabled;
        _isDiscordForeground = isDiscordForeground;
        _capture.CaptureCompleted += OnCaptureCompleted;
        _worker = Task.Run(DrainSignalsAsync);
    }

    /// <summary>
    /// Wires the push-to-talk hook so a press starts capture, a release (or second press) stops it and Esc
    /// throws it away. Takes the
    /// <see cref="IPushToTalkHook"/> contract so a keyboard or mouse hook attaches identically. The hook
    /// is not installed here — the host owns that — only its events are subscribed.
    /// </summary>
    public void Attach(IPushToTalkHook hook, bool toggleDictation = false)
    {
        _hook = hook;
        _toggle = toggleDictation ? new DictationToggle(_capture, _clock) : null;
        hook.CanCancel = _toggle is null ? null : _toggle.IsActive;
        hook.PttPressed += OnPttPressed;
        hook.PttReleased += OnPttReleased;
        hook.PttCancelled += OnPttCancelled;
    }

    /// <summary>Unsubscribes from the attached hook. A no-op when nothing is attached.</summary>
    public void Detach()
    {
        if (_hook is null)
        {
            return;
        }

        _hook.PttPressed -= OnPttPressed;
        _hook.PttReleased -= OnPttReleased;
        _hook.PttCancelled -= OnPttCancelled;
        _hook.CanCancel = null;
        _toggle?.End();
        _hook = null;
    }

    private void OnPttPressed(object? sender, EventArgs e)
    {
        // Before anything else: a bounce would otherwise undo the press it follows, closing a microphone
        // that has just opened or opening one that has just closed.
        if (_toggle?.IsBounce() == true)
        {
            _signals.Writer.TryWrite(PttSignal.Bounce);
            return;
        }

        if (_toggle?.IsActive() == true)
        {
            _toggle?.End();
            _signals.Writer.TryWrite(PttSignal.Stop);
            return;
        }

        if (_toggle?.TakeLateStop() == true)
        {
            return;
        }

        // Until the model is warm, a press does nothing — there is nothing to transcribe into. Both the
        // readiness check and the enqueue are non-blocking, so the hook thread returns immediately and
        // the actual _capture.Start() runs on the worker.
        if (_transcription.IsReady)
        {
            // Snapshot the foreground target now, at capture-start, so the Discord-mode decision made
            // after transcription can't be swayed by a focus change during the transcription gap. This
            // runs inside the keyboard-hook callback, so the foreground lookup is skipped entirely
            // while Discord mode is off: the hook must return in well under Windows' timeout.
            _discordForegroundAtCaptureStart = _isDiscordModeEnabled() && _isDiscordForeground();
            _toggle?.RequestStart();
            _signals.Writer.TryWrite(PttSignal.Start);
        }
    }

    private void OnPttReleased(object? sender, EventArgs e)
    {
        if (_toggle is null)
        {
            _signals.Writer.TryWrite(PttSignal.Stop);
            return;
        }

        _toggle.Released();
    }

    // Queued like press and release, so a cancel lands after the Start it cancels; the release that
    // follows then finds nothing recording.
    private void OnPttCancelled(object? sender, EventArgs e)
    {
        _toggle?.End();
        _signals.Writer.TryWrite(PttSignal.Cancel);
    }

    // Drains press/release signals in order on a dedicated background thread, so the capture start/stop
    // work never runs on the keyboard-hook (UI) thread. A faulting Start/Stop is logged and the worker
    // keeps draining — one bad capture must not wedge every later press.
    private async Task DrainSignalsAsync()
    {
        await foreach (PttSignal signal in _signals.Reader.ReadAllAsync())
        {
            try
            {
                switch (signal)
                {
                    case PttSignal.Start:
                        try
                        {
                            _capture.Start();
                        }
                        finally
                        {
                            _toggle?.StartHandled();
                        }
                        break;
                    case PttSignal.Stop:
                        _capture.Stop();
                        break;
                    case PttSignal.Bounce:
                        // Logged here rather than in the hook callback, which mustn't wait on the disk.
                        Log.Information(
                            "Ignored a toggle press within {WindowMs:F0} ms of the last release (button bounce)",
                            DictationToggle.BounceWindow.TotalMilliseconds);
                        break;
                    default:
                        _capture.Cancel();
                        break;
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "PTT {Signal} handling failed", signal);
            }
        }
    }

    // Event handlers can't be awaited, so we fire the pipeline and observe its Task rather than
    // letting it run as async void — an unobserved fault on this path (native inference crash, OOM)
    // would otherwise reach the Dispatcher and terminate the process with no log. This is the
    // hottest path in the app: it runs on every key release.
    private void OnCaptureCompleted(object? sender, byte[] wav)
    {
        Task capture = ProcessCaptureAsync(wav, _discordForegroundAtCaptureStart);

        // Record it so Dispose can wait for an in-flight transcription before the host tears down the
        // transcription service underneath it.
        lock (_inFlightLock)
        {
            _inFlight = capture;
        }

        _ = capture.ContinueWith(
            t => Log.Error(t.Exception, "Capture pipeline failed"),
            TaskContinuationOptions.OnlyOnFaulted);
    }

    /// <summary>
    /// The golden path: transcribe the captured WAV and inject the result into the focused field.
    /// Exposed internally so it can be awaited directly in tests without racing the fire-and-forget
    /// event handler.
    /// </summary>
    /// <param name="wav">The captured audio to transcribe.</param>
    /// <param name="discordForeground">
    /// Whether Discord was the foreground window when this capture started (snapshotted at PTT press),
    /// used for the Discord-mode decision instead of re-querying the live foreground window — which may
    /// have changed during the transcription gap. The Discord-mode toggle is still read live.
    /// </param>
    internal async Task ProcessCaptureAsync(byte[] wav, bool discordForeground)
    {
        long started = Stopwatch.GetTimestamp();
        string? raw = await _transcription.TranscribeAsync(wav);
        TimeSpan transcribeTime = Stopwatch.GetElapsedTime(started);

        // Replacements first, so Discord mode's lowercasing applies to their output too.
        string? transcript = _replacements().Apply(raw, out bool joinsPrevious);
        if (transcript is not null && _isDiscordModeEnabled() && discordForeground)
        {
            transcript = DiscordModeFormatter.Apply(transcript);
        }

        // Debug-only: the final post-transform text about to be injected. Paired with the raw
        // transcript logged by the transcription service, this makes a text-transformation bug
        // (Discord/moron mode, punctuation, glossary) chaseable by flipping the level — while
        // keeping both halves out of the default Information file sink (CWE-532).
        Log.Debug("Final injected transcript: {Transcript}", transcript);

        // Stash the exact injected text for tray recall, before injection so the slot is warm the moment
        // the paste lands. Only non-empty transcripts update it, so a blank/failed transcription can't
        // wipe the last recoverable text (and the injector no-ops on those anyway).
        if (!string.IsNullOrWhiteSpace(transcript))
        {
            History.Add(transcript, raw!);
        }

        _injector.Inject(transcript, joinsPrevious);

        // Saved after the paste so it never adds to dictation latency, and with the model's own text
        // (before replacements and Discord-mode formatting), since the clip is for measuring the model.
        if (_clipRecorder is not null)
        {
            await _clipRecorder.RecordAsync(wav, raw, transcribeTime);
        }

        // Also after the paste: the words the model was unsure of, for replacement suggestions. Even
        // reading its confidence happens on the recorder's background thread, never before the paste.
        if (raw is not null && _unsureWords is { IsEnabled: true })
        {
            await _unsureWords.RecordAsync(_transcription.TakeLastWords);
        }
    }

    /// <summary>
    /// Unsubscribes from the hook and capture, then completes and drains the worker and any in-flight
    /// transcription. Each wait is bounded so a wedged capture or transcription can't hang shutdown;
    /// a timed-out wait is logged rather than swallowed. Draining the in-flight transcription lets the
    /// host safely dispose the transcription service afterwards without racing native inference.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Detach();
        _capture.CaptureCompleted -= OnCaptureCompleted;
        _signals.Writer.TryComplete();

        if (!_worker.Wait(TimeSpan.FromSeconds(2)))
        {
            Log.Warning("Dictation worker did not drain within 2s on shutdown; abandoning the wait");
        }

        Task inFlight;
        lock (_inFlightLock)
        {
            inFlight = _inFlight;
        }

        try
        {
            if (!inFlight.Wait(TimeSpan.FromSeconds(2)))
            {
                Log.Warning("In-flight transcription did not complete within 2s on shutdown; abandoning the wait");
            }
        }
        catch (AggregateException ex)
        {
            // A faulted in-flight transcription is already logged by OnCaptureCompleted's continuation;
            // swallow the rethrow here so a failed capture can't derail shutdown.
            Log.Debug(ex, "In-flight transcription faulted during shutdown drain");
        }
    }

    // Press and release share one ordered queue rather than firing on the thread pool, so a Start is
    // always processed before its matching Stop even when the user taps faster than capture can spin up.
    private enum PttSignal
    {
        Start,
        Stop,
        Cancel,
        Bounce,
    }
}
