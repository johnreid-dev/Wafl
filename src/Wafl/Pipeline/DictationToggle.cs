using Wafl.Audio;

namespace Wafl.Pipeline;

/// <summary>
/// Tracks the interval between two presses on the hook thread. A second press or Esc can
/// arrive before the worker opens the mic, even with several quick presses queued. Once
/// the worker catches up, capture tells us if starting failed or recording ended by itself.
/// </summary>
internal sealed class DictationToggle(IAudioCaptureService capture)
{
    /// <summary>How soon after a recording ends by itself a press is taken as meant to stop it.</summary>
    internal static readonly TimeSpan LateStopWindow = TimeSpan.FromSeconds(2);

    private bool _requested;
    private int _pendingStarts;

    public bool IsActive() =>
        _requested && (Volatile.Read(ref _pendingStarts) > 0 || capture.IsRecording);

    /// <summary>
    /// Whether this press was meant to stop a recording that has just ended by itself, so it mustn't open
    /// the microphone again. Only the first such press counts: the next one starts a dictation.
    /// </summary>
    public bool TakeLateStop()
    {
        if (!_requested || IsActive() || capture.SinceStoppedByItself is not { } since || since > LateStopWindow)
        {
            return false;
        }

        End();
        return true;
    }

    public void RequestStart()
    {
        _requested = true;
        Interlocked.Increment(ref _pendingStarts);
    }

    // Only this method runs on the capture worker.
    public void StartHandled() => Interlocked.Decrement(ref _pendingStarts);

    public void End() => _requested = false;
}
