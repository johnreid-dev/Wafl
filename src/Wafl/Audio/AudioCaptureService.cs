using System.Diagnostics;
using System.IO;
using Wafl.Status;
using NAudio.Wave;
using Serilog;

namespace Wafl.Audio;

/// <summary>
/// Captures the microphone between a push-to-talk press and release in the speech model's native
/// format (16 kHz, mono, 16-bit PCM), buffers it, and on release builds an in-memory WAV and
/// raises <see cref="CaptureCompleted"/>. Keeping the clip in memory avoids a disk round-trip
/// on the latency-sensitive path. It reports <see cref="AppStatus.Recording"/> while recording and
/// <see cref="AppStatus.Idle"/> after.
/// </summary>
/// <remarks>
/// <para>
/// A min-duration gate discards clips shorter than <see cref="MinimumClipDuration"/>: a key
/// tap leaves nothing for the rest of the pipeline, so it is logged and dropped rather than
/// transcribed. Duration is preferred over a silence/amplitude gate because it is
/// deterministic and needs no second, easily-mis-set threshold.
/// </para>
/// <para>
/// <see cref="Start"/> and <see cref="Stop"/> are invoked on the dictation pipeline's dedicated
/// background worker, never the keyboard-hook UI thread, so the device enumeration and recorder
/// init can't stall the hook. <see cref="WaveInEvent"/> is therefore created off the UI thread and
/// raises its <c>DataAvailable</c> / <c>RecordingStopped</c> callbacks on its own thread; the tray
/// transitions consequently run off the UI thread and the tray subscribers marshal them back
/// themselves, while the completion event is consumed asynchronously by the pipeline.
/// </para>
/// </remarks>
internal sealed class AudioCaptureService : IAudioCaptureService, IDisposable
{
    /// <summary>The speech model's native capture format: 16 kHz, 16-bit, mono PCM.</summary>
    internal static readonly WaveFormat CaptureFormat = new(16000, 16, 1);

    /// <summary>Default minimum clip duration; captures shorter than this are treated as taps.</summary>
    internal static readonly TimeSpan MinimumClipDuration = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// The longest a single recording runs before it is stopped and transcribed. A guard against a
    /// stuck key or button (or a dictation left running): the buffer would otherwise grow by ~115 MB an
    /// hour, and one huge clip would tie up the transcriber for a long time.
    /// </summary>
    internal static readonly TimeSpan MaximumClipDuration = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How far into a recording, with nothing yet over the speech threshold, Wafl says it can't hear
    /// you. People start talking within about a second of pressing, so this flags a muted mic early
    /// rather than at the end of a long dictation. Only the start of a recording is watched: thinking
    /// pauses mid-dictation are normal. Measured in audio received, not wall-clock time.
    /// </summary>
    internal static readonly TimeSpan NoSpeechWarningAfter = TimeSpan.FromSeconds(2);

    private readonly IStatusReporter _status;
    private readonly ICaptureDeviceFactory _deviceFactory;
    private readonly TimeSpan _minimumClipDuration;
    private readonly Func<string>? _audioDeviceProvider;
    private readonly long _maximumClipBytes;

    private ICaptureDevice? _device;
    private volatile bool _recording;

    // Stopwatch timestamp of the last recording ending by itself, or 0. Written before _recording is
    // cleared, so the hook thread never sees a finished recording without it.
    private long _stoppedByItselfAt;

    private MemoryStream? _buffer;
    private bool _limitReached;
    private bool _disposed;

    // Set by Cancel on the pipeline's worker and read in OnRecordingStopped on the capture thread, so
    // the clip the device flushes after a cancel is thrown away instead of transcribed.
    private volatile bool _cancelled;

    // Speech-level sound has arrived in this recording, so it stops being watched; and whether the
    // can't-hear-you warning is currently raised, and whether it was raised at all this recording.
    // All touched only on the capture thread.
    private bool _heardSpeech;
    private bool _notHearing;
    private bool _warnedThisRecording;

    /// <summary>Raised on release with an in-memory WAV (capture-format header) ready to transcribe.</summary>
    public event EventHandler<byte[]>? CaptureCompleted;

    public bool IsRecording => _recording;

    public TimeSpan? SinceStoppedByItself =>
        Interlocked.Read(ref _stoppedByItselfAt) is not 0 and var at ? Stopwatch.GetElapsedTime(at) : null;

    /// <summary>Raised when no microphone is available — a blocking failure for capture.</summary>
    public event EventHandler? MicrophoneUnavailable;

    /// <summary>
    /// Raised, on the capture thread, when a recording long enough to keep held nothing over the speech
    /// threshold (a muted or dead microphone, most likely). The clip is not transcribed. Not raised for
    /// a recording that already raised <see cref="NotHearingChanged"/>, so each silent recording is
    /// flagged once: while it runs if it reaches <see cref="NoSpeechWarningAfter"/>, at the end if not.
    /// </summary>
    public event EventHandler? SilentRecording;

    /// <summary>
    /// Raised, on the capture thread, with <c>true</c> when a recording reaches
    /// <see cref="NoSpeechWarningAfter"/> without any speech-level sound, and with <c>false</c> when
    /// sound then arrives or the recording ends. Lets the indicator say it can't hear you while you're
    /// still talking.
    /// </summary>
    public event EventHandler<bool>? NotHearingChanged;

    /// <summary>
    /// Raised, on the capture thread, when a recording hits <see cref="MaximumClipDuration"/> and is
    /// stopped. What was captured is still transcribed.
    /// </summary>
    public event EventHandler? MaximumDurationReached;

    /// <summary>
    /// Creates the capture service. <paramref name="minimumClipDuration"/> overrides the
    /// tap-discard gate (<see cref="MinimumClipDuration"/> when not supplied).
    /// <paramref name="audioDeviceProvider"/> supplies the saved device name to capture from, read
    /// fresh on each <see cref="Start"/> so settings changes apply on the next recording without a
    /// restart; when null or empty/unresolved, capture uses device 0 (the prior behaviour).
    /// </summary>
    public AudioCaptureService(
        IStatusReporter status,
        TimeSpan? minimumClipDuration = null,
        Func<string>? audioDeviceProvider = null)
        : this(status, new WaveInCaptureDeviceFactory(), minimumClipDuration, audioDeviceProvider)
    {
    }

    /// <summary>
    /// Test seam: as the public constructor, but with the capture device behind
    /// <paramref name="deviceFactory"/> so the start/stop/finalize orchestration runs against a fake
    /// device with no real microphone. <paramref name="maximumClipDuration"/> overrides
    /// <see cref="MaximumClipDuration"/> so tests needn't stream minutes of audio.
    /// </summary>
    internal AudioCaptureService(
        IStatusReporter status,
        ICaptureDeviceFactory deviceFactory,
        TimeSpan? minimumClipDuration = null,
        Func<string>? audioDeviceProvider = null,
        TimeSpan? maximumClipDuration = null)
    {
        _status = status;
        _deviceFactory = deviceFactory;
        _minimumClipDuration = minimumClipDuration ?? MinimumClipDuration;
        _audioDeviceProvider = audioDeviceProvider;
        _maximumClipBytes = (long)((maximumClipDuration ?? MaximumClipDuration).TotalSeconds
            * CaptureFormat.AverageBytesPerSecond);
    }

    /// <summary>
    /// Begins capturing. A no-op if already recording. With no input device, logs the
    /// blocking failure and raises <see cref="MicrophoneUnavailable"/> without recording.
    /// </summary>
    public void Start()
    {
        if (_disposed || _device is not null)
        {
            return;
        }

        if (_deviceFactory.DeviceCount == 0)
        {
            Log.Error("No microphone available; cannot capture audio");
            RaiseMicrophoneUnavailable();
            return;
        }

        // Resolve the saved device name → index fresh per capture: indices shift on plug/unplug, and
        // re-reading here means a settings change (or a reconnected mic) takes effect on the next press.
        int deviceNumber = AudioDeviceEnumerator.ResolveDeviceNumber(
            _audioDeviceProvider, _deviceFactory.DeviceNames());

        _buffer = new MemoryStream();
        _limitReached = false;
        _cancelled = false;
        _heardSpeech = false;
        _notHearing = false;
        _warnedThisRecording = false;
        Interlocked.Exchange(ref _stoppedByItselfAt, 0);
        _device = _deviceFactory.Create(deviceNumber);
        _device.DataAvailable += OnDataAvailable;
        _device.RecordingStopped += OnRecordingStopped;

        try
        {
            _recording = true;
            _device.Start();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to start microphone capture");
            TeardownRecorder();
            RaiseMicrophoneUnavailable();
            return;
        }

        _status.Report(AppStatus.Recording);
        Log.Information("Recording started");
    }

    private void RaiseMicrophoneUnavailable() => MicrophoneUnavailable?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Stops capturing. The buffered audio is finalized in <see cref="OnRecordingStopped"/>
    /// once the device flushes. A no-op if not currently recording.
    /// </summary>
    public void Stop()
    {
        _recording = false;
        _device?.Stop();
    }

    /// <summary>
    /// Stops capturing and throws the recording away: nothing is transcribed or pasted. A no-op if not
    /// currently recording, so the push-to-talk release that follows a cancel does nothing.
    /// </summary>
    public void Cancel()
    {
        if (_device is not { } device)
        {
            return;
        }

        _recording = false;
        _cancelled = true;
        device.Stop();
    }

    private void OnDataAvailable(byte[] chunk)
    {
        if (_buffer is not { } buffer || _limitReached)
        {
            return;
        }

        buffer.Write(chunk, 0, chunk.Length);
        WatchForSpeech(chunk, buffer.Length);
        if (buffer.Length < _maximumClipBytes)
        {
            return;
        }

        // Stop here, on the capture thread: the push-to-talk release may never come (a stuck key).
        // The device flushes and raises RecordingStopped, which transcribes what was captured; the
        // eventual release finds no recorder and is a no-op.
        Interlocked.Exchange(ref _stoppedByItselfAt, Stopwatch.GetTimestamp());
        _recording = false;
        _limitReached = true;
        Log.Warning(
            "Recording reached the {Minutes:F0}-minute limit; stopping and transcribing it",
            DurationOf(buffer.Length).TotalMinutes);
        MaximumDurationReached?.Invoke(this, EventArgs.Empty);
        _device?.Stop();
    }

    private static TimeSpan DurationOf(long bytes) => CaptureClip.DurationOf(bytes);

    // Until the first speech-level chunk: one pass over the chunk's samples (~1,600 per 100 ms), then
    // nothing for the rest of the recording.
    private void WatchForSpeech(byte[] chunk, long recordedBytes)
    {
        if (_heardSpeech)
        {
            return;
        }

        if (!CaptureClip.IsSilent(chunk))
        {
            _heardSpeech = true;
            SetNotHearing(false);
        }
        else if (DurationOf(recordedBytes) >= NoSpeechWarningAfter)
        {
            SetNotHearing(true);
        }
    }

    private void SetNotHearing(bool notHearing)
    {
        if (_notHearing == notHearing)
        {
            return;
        }

        _notHearing = notHearing;
        _warnedThisRecording |= notHearing;
        Log.Information(notHearing ? "No speech heard yet; warning" : "Speech heard; warning cleared");
        NotHearingChanged?.Invoke(this, notHearing);
    }

    private void OnRecordingStopped(Exception? error)
    {
        byte[] pcm = _buffer is { } buffer ? buffer.ToArray() : [];
        SetNotHearing(false);
        if (_recording)
        {
            // Nobody asked it to stop: the microphone failed or was unplugged.
            Interlocked.Exchange(ref _stoppedByItselfAt, Stopwatch.GetTimestamp());
        }

        TeardownRecorder();
        _status.Report(AppStatus.Idle);

        if (_cancelled)
        {
            Log.Information("Recording cancelled ({Milliseconds:F0} ms discarded)", DurationOf(pcm.LongLength).TotalMilliseconds);
            return;
        }

        CaptureOutcome outcome = CaptureClip.FromRecording(pcm, error, _minimumClipDuration);
        if (outcome.Wav is { } wav)
        {
            CaptureCompleted?.Invoke(this, wav);
        }
        // A silent recording long enough to have raised NotHearingChanged was already flagged while it
        // ran; only a shorter one (a muted "yes") still needs telling.
        else if (outcome.Silent && !_warnedThisRecording)
        {
            SilentRecording?.Invoke(this, EventArgs.Empty);
        }
    }

    private void TeardownRecorder()
    {
        _recording = false;
        if (_device is not null)
        {
            _device.DataAvailable -= OnDataAvailable;
            _device.RecordingStopped -= OnRecordingStopped;
            _device.Dispose();
            _device = null;
        }

        // Stryker disable once all : _buffer is nulled next line and holds no unmanaged resource (equivalent mutant)
        _buffer?.Dispose();
        _buffer = null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        TeardownRecorder();
    }
}
