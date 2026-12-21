using Wafl.Audio;
using Wafl.Injection;
using Wafl.Input;
using Wafl.Startup;
using Wafl.Transcription;

namespace Wafl.Tests.Startup;

public class AppBootstrapperTests
{
    private const int WM_KEYDOWN = 0x0100;
    private const int VK_RWIN = 0x5C;

    private static readonly Func<bool> DiscordModeOff = () => false;
    private static readonly Func<bool> DiscordForeground = () => true;

    // Smoke test: the composition root assembles a working dictation graph from the seam interfaces
    // alone — no WPF, no real audio device, no Whisper model. A completed capture must flow through
    // transcription into the injector, proving capture, transcription and injection are wired together.
    [Fact]
    public void AssemblePipeline_WiresCaptureThroughTranscriptionToInjector()
    {
        var capture = new FakeCapture();
        var transcription = new FakeTranscription { Result = "wired transcript" };
        var injector = new FakeInjector();

        using var pipeline = AppBootstrapper.AssemblePipeline(
            capture, transcription, injector, DiscordModeOff, DiscordForeground);

        // The fake transcriber completes synchronously, so the fire-and-forget handler runs to
        // completion before the raise returns.
        capture.RaiseCaptureCompleted([1, 2, 3]);

        Assert.Single(transcription.Received).Should().Equal([1, 2, 3]);
        Assert.Single(injector.Injected).Should().Be("wired transcript");
    }

    [Fact]
    public void AssemblePipeline_AppliesDiscordFormattingWhenModeOnAndDiscordForeground()
    {
        var capture = new FakeCapture();
        var transcription = new FakeTranscription { Result = "Hello, World." };
        var injector = new FakeInjector();

        using var pipeline = AppBootstrapper.AssemblePipeline(
            capture, transcription, injector, () => true, () => true);
        var hook = new PushToTalkHook();
        pipeline.Attach(hook);

        // The foreground target is snapshotted at PTT press, so a press must precede the capture
        // completion for the Discord-mode decision to see "Discord is foreground".
        hook.ProcessKey(WM_KEYDOWN, VK_RWIN);
        capture.RaiseCaptureCompleted([1, 2, 3]);

        Assert.Single(injector.Injected).Should().Be("hello, world");
    }

    private sealed class FakeCapture : IAudioCaptureService
    {
        public event EventHandler<byte[]>? CaptureCompleted;

        public bool IsRecording => false;

        public TimeSpan? SinceStoppedByItself => null;

        public void Start()
        {
        }

        public void Stop()
        {
        }

        public void Cancel()
        {
        }

        public void RaiseCaptureCompleted(byte[] wav) => CaptureCompleted?.Invoke(this, wav);
    }

    private sealed class FakeTranscription : ITranscriptionService
    {
        public bool IsReady { get; set; } = true;
        public string? Result { get; set; }
        public List<byte[]> Received { get; } = [];

#pragma warning disable CS0067 // ModelReady is part of the seam but not exercised by these tests.
        public event EventHandler? ModelReady;
#pragma warning restore CS0067

        public Task<string?> TranscribeAsync(byte[] wav)
        {
            Received.Add(wav);
            return Task.FromResult(Result);
        }

        public IReadOnlyList<ScoredWord>? TakeLastWords() => null;
    }

    private sealed class FakeInjector : ITextInjector
    {
        public List<string?> Injected { get; } = [];

        public List<bool> JoinsPrevious { get; } = [];

        public void Inject(string? text, bool joinsPrevious = false)
        {
            Injected.Add(text);
            JoinsPrevious.Add(joinsPrevious);
        }
    }
}
