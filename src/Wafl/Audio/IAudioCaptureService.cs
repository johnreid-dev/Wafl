namespace Wafl.Audio;

/// <summary>
/// Captures the microphone between a push-to-talk press and release and, on release, raises
/// <see cref="CaptureCompleted"/> with an in-memory WAV. The seam the dictation pipeline depends
/// on, so the orchestration can be exercised with a fake capture source and no real device.
/// </summary>
internal interface IAudioCaptureService
{
    /// <summary>Raised on release with an in-memory WAV (capture-format header) ready to transcribe.</summary>
    event EventHandler<byte[]>? CaptureCompleted;

    /// <summary>True while the microphone is recording, including between toggle presses.</summary>
    bool IsRecording { get; }

    /// <summary>
    /// How long ago the last recording ended without a <see cref="Stop"/> or <see cref="Cancel"/> (the time
    /// limit, or the microphone failing), or <c>null</c> if it didn't. Cleared by the next <see cref="Start"/>.
    /// </summary>
    TimeSpan? SinceStoppedByItself { get; }

    /// <summary>Begins capturing. A no-op if already recording.</summary>
    void Start();

    /// <summary>Stops capturing; the buffered audio is finalized and raised via <see cref="CaptureCompleted"/>.</summary>
    void Stop();

    /// <summary>Stops capturing and discards the recording. A no-op if not recording.</summary>
    void Cancel();
}
