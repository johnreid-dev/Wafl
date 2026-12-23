using Wafl.Audio;
using Wafl.Clips;
using Wafl.Injection;
using Wafl.Input;
using Wafl.Pipeline;
using Wafl.Settings;
using Wafl.Suggestions;
using Wafl.Transcription;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Wafl.Tests.Pipeline;

public class DictationPipelineTests
{
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int VK_RWIN = 0x5C;
    private const int VK_ESCAPE = 0x1B;

    // Discord mode disabled — the default for every test that isn't exercising the transform.
    private static readonly Func<bool> DiscordModeOff = () => false;

    // Discord is the foreground window — the default so the toggle alone decides in transform tests.
    private static readonly Func<bool> DiscordForeground = () => true;

    [Fact]
    public void Toggle_StopsOnSecondPress_EvenWhenPressedQuickly()
    {
        var capture = new FakeCapture();
        var clock = new ManualClock();
        var transcription = new FakeTranscription { IsReady = true };
        using var pipeline = new DictationPipeline(capture, transcription, new FakeInjector(), DiscordModeOff, DiscordForeground, clock: clock);
        var hook = new PushToTalkHook();
        pipeline.Attach(hook, toggleDictation: true);

        hook.ProcessKey(WM_KEYDOWN, VK_RWIN);
        hook.ProcessKey(WM_KEYDOWN, VK_RWIN); // auto-repeat
        hook.ProcessKey(WM_KEYUP, VK_RWIN);
        clock.Advance(DictationToggle.BounceWindow);
        hook.ProcessKey(WM_KEYDOWN, VK_RWIN);

        capture.WaitForStop().Should().BeTrue();
        hook.ProcessKey(WM_KEYUP, VK_RWIN);
        clock.Advance(DictationToggle.BounceWindow);
        hook.ProcessKey(WM_KEYDOWN, VK_RWIN);
        hook.ProcessKey(WM_KEYDOWN, VK_ESCAPE);
        capture.WaitForCancel(TimeSpan.FromSeconds(2)).Should().BeTrue();
        capture.StartCount.Should().Be(2);
        capture.StopCount.Should().Be(1);
    }

    [Fact]
    public void Toggle_MouseReleaseKeepsRecording_EscapeCancelsAndNextPressStartsAgain()
    {
        var capture = new FakeCapture();
        var clock = new ManualClock();
        var transcription = new FakeTranscription { IsReady = true };
        using var pipeline = new DictationPipeline(capture, transcription, new FakeInjector(), DiscordModeOff, DiscordForeground, clock: clock);
        var button = PttMouseButton.Middle;
        var hook = new MousePushToTalkHook(button);
        pipeline.Attach(hook, toggleDictation: true);

        hook.ProcessMouse(button.DownMessage, 0);
        hook.ProcessMouse(button.UpMessage, 0);
        hook.ProcessKey(WM_KEYDOWN, VK_ESCAPE).Should().BeTrue();
        hook.ProcessKey(WM_KEYUP, VK_ESCAPE).Should().BeTrue();
        capture.WaitForCancel(TimeSpan.FromSeconds(2)).Should().BeTrue();
        capture.StopCount.Should().Be(0);

        hook.ProcessKey(WM_KEYDOWN, VK_ESCAPE).Should().BeFalse();
        clock.Advance(DictationToggle.BounceWindow);
        hook.ProcessMouse(button.DownMessage, 0);
        hook.ProcessMouse(button.UpMessage, 0);
        clock.Advance(DictationToggle.BounceWindow);
        hook.ProcessMouse(button.DownMessage, 0);
        capture.WaitForStop().Should().BeTrue();
        capture.StartCount.Should().Be(2);
    }

    [Fact]
    public void Toggle_ActiveWhileStarting_ResetsAfterAutomaticStopOrFailedStart()
    {
        var capture = new FakeCapture();
        var toggle = new DictationToggle(capture);
        toggle.RequestStart();
        toggle.IsActive().Should().BeTrue();
        capture.IsRecording = true;
        toggle.StartHandled();
        toggle.IsActive().Should().BeTrue();

        capture.IsRecording = false;
        toggle.IsActive().Should().BeFalse();
        toggle.RequestStart();
        toggle.StartHandled(); // no microphone
        toggle.IsActive().Should().BeFalse();
    }

    [Fact]
    public void Toggle_PressJustAfterAutomaticStop_IsSwallowedOnce_ThenTheNextStarts()
    {
        var capture = new FakeCapture();
        var clock = new ManualClock();
        var transcription = new FakeTranscription { IsReady = true };
        using var pipeline = new DictationPipeline(capture, transcription, new FakeInjector(), DiscordModeOff, DiscordForeground, clock: clock);
        var toggleHook = new PushToTalkHook();
        pipeline.Attach(toggleHook, toggleDictation: true);
        toggleHook.ProcessKey(WM_KEYDOWN, VK_RWIN);
        toggleHook.ProcessKey(WM_KEYUP, VK_RWIN);
        capture.WaitForStart().Should().BeTrue();

        capture.SinceStoppedByItself = TimeSpan.FromSeconds(1);
        capture.IsRecording = false;

        clock.Advance(DictationToggle.BounceWindow);
        toggleHook.ProcessKey(WM_KEYDOWN, VK_RWIN); // meant to stop
        toggleHook.ProcessKey(WM_KEYUP, VK_RWIN);
        toggleHook.CanCancel!().Should().BeFalse();

        clock.Advance(DictationToggle.BounceWindow);
        toggleHook.ProcessKey(WM_KEYDOWN, VK_RWIN);
        capture.WaitForStart().Should().BeTrue();
        capture.StartCount.Should().Be(2);
    }

    [Fact]
    public void Toggle_BouncingButton_CountsAsOnePress()
    {
        var capture = new FakeCapture();
        var clock = new ManualClock();
        var transcription = new FakeTranscription { IsReady = true };
        using var pipeline = new DictationPipeline(capture, transcription, new FakeInjector(), DiscordModeOff, DiscordForeground, clock: clock);
        var button = PttMouseButton.Middle;
        var hook = new MousePushToTalkHook(button);
        pipeline.Attach(hook, toggleDictation: true);

        // Each click arrives as three, the last one further from the first than the window is long.
        void BouncingClick()
        {
            for (int i = 0; i < 3; i++)
            {
                hook.ProcessMouse(button.DownMessage, 0).Should().BeTrue();
                clock.Advance(TimeSpan.FromMilliseconds(30));
                hook.ProcessMouse(button.UpMessage, 0).Should().BeTrue();
                clock.Advance(DictationToggle.BounceWindow - TimeSpan.FromMilliseconds(1));
            }
        }

        BouncingClick();
        capture.WaitForStart().Should().BeTrue();
        hook.CanCancel!().Should().BeTrue();

        clock.Advance(TimeSpan.FromSeconds(3));
        BouncingClick();
        capture.WaitForStop().Should().BeTrue();
        hook.CanCancel!().Should().BeFalse();

        pipeline.Dispose(); // drains the queue, so a stray start or stop would be counted
        capture.StartCount.Should().Be(1);
        capture.StopCount.Should().Be(1);
    }

    [Fact]
    public void HoldToTalk_PressSoonAfterARelease_StillStarts()
    {
        var capture = new FakeCapture();
        var transcription = new FakeTranscription { IsReady = true };
        using var pipeline = new DictationPipeline(
            capture, transcription, new FakeInjector(), DiscordModeOff, DiscordForeground, clock: new ManualClock());
        var hook = new PushToTalkHook();
        pipeline.Attach(hook);

        hook.ProcessKey(WM_KEYDOWN, VK_RWIN);
        hook.ProcessKey(WM_KEYUP, VK_RWIN);
        hook.ProcessKey(WM_KEYDOWN, VK_RWIN);

        pipeline.Dispose();
        capture.StartCount.Should().Be(2);
    }

    [Fact]
    public void Toggle_TakesALateStop_OnlySoonAfterAnAutomaticStop()
    {
        var capture = new FakeCapture();
        var toggle = new DictationToggle(capture);
        toggle.RequestStart();
        toggle.StartHandled();

        toggle.TakeLateStop().Should().BeFalse(); // the microphone never opened: a retry must start

        capture.SinceStoppedByItself = DictationToggle.LateStopWindow + TimeSpan.FromMilliseconds(1);
        toggle.TakeLateStop().Should().BeFalse();

        capture.SinceStoppedByItself = DictationToggle.LateStopWindow;
        toggle.TakeLateStop().Should().BeTrue();
        toggle.TakeLateStop().Should().BeFalse();
    }

    [Fact]
    public void PttPressed_WhenTranscriptionReady_StartsCapture()
    {
        var capture = new FakeCapture();
        var transcription = new FakeTranscription { IsReady = true };
        using var pipeline = new DictationPipeline(capture, transcription, new FakeInjector(), DiscordModeOff, DiscordForeground);
        var hook = new PushToTalkHook();
        pipeline.Attach(hook);

        hook.ProcessKey(WM_KEYDOWN, VK_RWIN);

        // Start now runs on the pipeline's background worker, so wait for it to drain the press.
        capture.WaitForStart().Should().BeTrue();
        capture.StartCount.Should().Be(1);
    }

    [Fact]
    public void PttPressed_WhenTranscriptionNotReady_DoesNotStartCapture()
    {
        var capture = new FakeCapture();
        var transcription = new FakeTranscription { IsReady = false };
        using var pipeline = new DictationPipeline(capture, transcription, new FakeInjector(), DiscordModeOff, DiscordForeground);
        var hook = new PushToTalkHook();
        pipeline.Attach(hook);

        // The release enqueues a Stop even when the press enqueued nothing; the queue is ordered and
        // single-reader, so once Stop has been drained any Start that would have preceded it has too.
        hook.ProcessKey(WM_KEYDOWN, VK_RWIN);
        hook.ProcessKey(WM_KEYUP, VK_RWIN);

        capture.WaitForStop().Should().BeTrue();
        capture.StartCount.Should().Be(0);
    }

    [Fact]
    public void PttReleased_StopsCapture()
    {
        var capture = new FakeCapture();
        var transcription = new FakeTranscription { IsReady = true };
        using var pipeline = new DictationPipeline(capture, transcription, new FakeInjector(), DiscordModeOff, DiscordForeground);
        var hook = new PushToTalkHook();
        pipeline.Attach(hook);

        hook.ProcessKey(WM_KEYDOWN, VK_RWIN);
        hook.ProcessKey(WM_KEYUP, VK_RWIN);

        capture.WaitForStop().Should().BeTrue();
        capture.StopCount.Should().Be(1);
    }

    [Fact]
    public void EscWhileHeld_CancelsCapture_AndTheReleaseStillStops()
    {
        var capture = new FakeCapture();
        var transcription = new FakeTranscription { IsReady = true };
        using var pipeline = new DictationPipeline(capture, transcription, new FakeInjector(), DiscordModeOff, DiscordForeground);
        var hook = new PushToTalkHook();
        pipeline.Attach(hook);

        hook.ProcessKey(WM_KEYDOWN, VK_RWIN);
        hook.ProcessKey(WM_KEYDOWN, VK_ESCAPE);
        hook.ProcessKey(WM_KEYUP, VK_RWIN);

        // The queue is ordered, so once Stop has drained, Start and Cancel have too. Stopping an
        // already-cancelled capture is the capture service's no-op.
        capture.WaitForStop().Should().BeTrue();
        capture.StartCount.Should().Be(1);
        capture.CancelCount.Should().Be(1);
    }

    [Fact]
    public void Detach_StopsRespondingToCancel()
    {
        var capture = new FakeCapture();
        var transcription = new FakeTranscription { IsReady = true };
        using var pipeline = new DictationPipeline(capture, transcription, new FakeInjector(), DiscordModeOff, DiscordForeground);
        var hook = new PushToTalkHook();
        pipeline.Attach(hook);
        hook.ProcessKey(WM_KEYDOWN, VK_RWIN);
        capture.WaitForStart().Should().BeTrue();

        pipeline.Detach();
        hook.ProcessKey(WM_KEYDOWN, VK_ESCAPE);

        capture.WaitForCancel(TimeSpan.FromMilliseconds(200)).Should().BeFalse();
    }

    [Fact]
    public async Task ProcessCapture_AppliesReplacementsBeforeDiscordMode_AndSavesTheRawText()
    {
        var transcription = new FakeTranscription { IsReady = true, Result = "Moving to Waffle." };
        var injector = new FakeInjector();
        var clips = new FakeClipRecorder(injector);
        var replacer = new TranscriptReplacer([new ReplacementRule("waffle", "Wafl")]);
        using var pipeline = new DictationPipeline(
            new FakeCapture(), transcription, injector, () => true, DiscordForeground, clips, () => replacer);

        await pipeline.ProcessCaptureAsync([1, 2, 3], discordForeground: true);

        // Discord mode lowercases the replacement's output too, and drops the final full stop.
        Assert.Single(injector.Injected).Should().Be("moving to wafl");
        (pipeline.History.Latest?.Text).Should().Be("moving to wafl");
        (pipeline.History.Latest?.Raw).Should().Be("Moving to Waffle.");
        clips.Transcript.Should().Be("Moving to Waffle.");
    }

    [Theory]
    [InlineData("Slash home.", "/home.", true)]
    [InlineData("GPU slash CPU.", "GPU/CPU.", false)]
    public async Task ProcessCapture_TellsTheInjectorWhenTheTextJoinsThePrevious(string result, string pasted, bool joins)
    {
        var transcription = new FakeTranscription { IsReady = true, Result = result };
        var injector = new FakeInjector();
        var replacer = new TranscriptReplacer([new ReplacementRule("slash", "/", Join: true)]);
        using var pipeline = new DictationPipeline(
            new FakeCapture(), transcription, injector, DiscordModeOff, DiscordForeground, replacements: () => replacer);

        await pipeline.ProcessCaptureAsync([1, 2, 3], discordForeground: false);

        injector.Injected.Should().Equal(pasted);
        injector.JoinsPrevious.Should().Equal(joins);
    }

    [Fact]
    public async Task ProcessCapture_RecordsUnsureWordsAfterThePaste_ReadingThemOnlyInTheRecorder()
    {
        ScoredWord[] words = [new("UberP", 0.4)];
        var transcription = new FakeTranscription { IsReady = true, Result = "UberP inbox.", LastWords = words };
        var injector = new FakeInjector();
        var recorder = new FakeUnsureWordRecorder(injector, transcription);
        using var pipeline = new DictationPipeline(
            new FakeCapture(), transcription, injector, DiscordModeOff, DiscordForeground, unsureWords: recorder);

        await pipeline.ProcessCaptureAsync([1, 2, 3], discordForeground: false);

        recorder.InjectedBeforeRecording.Should().BeTrue();
        // The pipeline passes the reader along rather than reading the words itself before the paste.
        recorder.ReadBeforeRecordAsync.Should().BeFalse();
        recorder.Recorded.Should().BeSameAs(words);
    }

    [Theory]
    [InlineData(false, "text")]
    [InlineData(true, null)]
    public async Task ProcessCapture_SkipsUnsureWords_WhenOffOrNothingWasTranscribed(bool enabled, string? result)
    {
        var transcription = new FakeTranscription { IsReady = true, Result = result };
        var injector = new FakeInjector();
        var recorder = new FakeUnsureWordRecorder(injector, transcription) { IsEnabled = enabled };
        using var pipeline = new DictationPipeline(
            new FakeCapture(), transcription, injector, DiscordModeOff, DiscordForeground, unsureWords: recorder);

        await pipeline.ProcessCaptureAsync([1, 2, 3], discordForeground: false);

        recorder.Recorded.Should().BeNull();
        transcription.TakeLastWordsCalls.Should().Be(0);
    }

    [Fact]
    public async Task ProcessCapture_TranscribesThenInjects()
    {
        var capture = new FakeCapture();
        var transcription = new FakeTranscription { IsReady = true, Result = "hello world" };
        var injector = new FakeInjector();
        using var pipeline = new DictationPipeline(capture, transcription, injector, DiscordModeOff, DiscordForeground);
        byte[] wav = [1, 2, 3];

        await pipeline.ProcessCaptureAsync(wav, discordForeground: true);

        Assert.Single(transcription.Received).Should().Equal(wav);
        Assert.Single(injector.Injected).Should().Be("hello world");
    }

    [Fact]
    public async Task ProcessCapture_WhenDiscordModeOnAndDiscordForeground_InjectsTransformedTranscript()
    {
        var capture = new FakeCapture();
        var transcription = new FakeTranscription
        {
            IsReady = true,
            Result = "I'll meet John at 3.5 today, see you.",
        };
        var injector = new FakeInjector();
        using var pipeline = new DictationPipeline(capture, transcription, injector, () => true, DiscordForeground);

        await pipeline.ProcessCaptureAsync([1, 2, 3], discordForeground: true);

        Assert.Single(injector.Injected).Should().Be("i'll meet john at 3.5 today, see you");
    }

    [Fact]
    public async Task ProcessCapture_WhenDiscordModeOnButNotDiscordForeground_InjectsTranscriptUnchanged()
    {
        var capture = new FakeCapture();
        var transcription = new FakeTranscription { IsReady = true, Result = "Hello, World." };
        var injector = new FakeInjector();
        // Toggle on, but a non-Discord app is foreground, so the transform must not fire.
        using var pipeline = new DictationPipeline(capture, transcription, injector, () => true, () => false);

        await pipeline.ProcessCaptureAsync([1, 2, 3], discordForeground: false);

        Assert.Single(injector.Injected).Should().Be("Hello, World.");
    }

    [Fact]
    public async Task ProcessCapture_RecordsTheClipWithTheModelsOwnText_AfterInjecting()
    {
        var transcription = new FakeTranscription { IsReady = true, Result = "Hello, World." };
        var injector = new FakeInjector();
        var recorder = new FakeClipRecorder(injector);
        // Discord mode reformats the injected text; the saved clip keeps what the model produced.
        using var pipeline = new DictationPipeline(
            new FakeCapture(), transcription, injector, () => true, DiscordForeground, recorder);

        await pipeline.ProcessCaptureAsync([1, 2, 3], discordForeground: true);

        recorder.Wav.Should().Equal(1, 2, 3);
        recorder.Transcript.Should().Be("Hello, World.");
        recorder.InjectedBeforeRecording.Should().BeTrue();
        recorder.TranscribeTime.Should().BeGreaterThanOrEqualTo(TimeSpan.Zero);
    }

    [Fact]
    public async Task ProcessCapture_StoresInjectedTranscriptAsLastTranscription_AndRaisesUpdated()
    {
        var capture = new FakeCapture();
        var transcription = new FakeTranscription { IsReady = true, Result = "hello world" };
        using var pipeline = new DictationPipeline(capture, transcription, new FakeInjector(), DiscordModeOff, DiscordForeground);
        int updates = 0;
        pipeline.History.Changed += (_, _) => updates++;

        await pipeline.ProcessCaptureAsync([1, 2, 3], discordForeground: true);

        (pipeline.History.Latest?.Text).Should().Be("hello world");
        updates.Should().Be(1);
    }

    [Fact]
    public void LastTranscription_BeforeAnyDictation_IsNull()
    {
        var capture = new FakeCapture();
        var transcription = new FakeTranscription { IsReady = true };
        using var pipeline = new DictationPipeline(capture, transcription, new FakeInjector(), DiscordModeOff, DiscordForeground);

        (pipeline.History.Latest?.Text).Should().BeNull();
        (pipeline.History.Latest?.Raw).Should().BeNull();
    }

    [Fact]
    public async Task ProcessCapture_WhenDiscordModeOn_StoresTransformedTranscript_NotRawOutput()
    {
        var capture = new FakeCapture();
        var transcription = new FakeTranscription
        {
            IsReady = true,
            Result = "I'll meet John at 3.5 today, see you.",
        };
        using var pipeline = new DictationPipeline(capture, transcription, new FakeInjector(), () => true, DiscordForeground);

        await pipeline.ProcessCaptureAsync([1, 2, 3], discordForeground: true);

        // The recalled text must match what was injected (the Discord-formatted form), not Whisper's raw output.
        (pipeline.History.Latest?.Text).Should().Be("i'll meet john at 3.5 today, see you");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ProcessCapture_WhenTranscriptBlank_LeavesPreviousLastTranscriptionIntact(string? blank)
    {
        var capture = new FakeCapture();
        var transcription = new FakeTranscription { IsReady = true, Result = "keep me" };
        using var pipeline = new DictationPipeline(capture, transcription, new FakeInjector(), DiscordModeOff, DiscordForeground);
        int updates = 0;
        pipeline.History.Changed += (_, _) => updates++;

        // First a good transcript populates the slot, then a blank/failed one must not wipe it.
        await pipeline.ProcessCaptureAsync([1, 2, 3], discordForeground: true);
        transcription.Result = blank;
        await pipeline.ProcessCaptureAsync([4, 5, 6], discordForeground: true);

        (pipeline.History.Latest?.Text).Should().Be("keep me");
        (pipeline.History.Latest?.Raw).Should().Be("keep me");
        updates.Should().Be(1);
    }

    [Fact]
    public async Task ProcessCapture_WhenDiscordModeOff_InjectsTranscriptUnchanged()
    {
        var capture = new FakeCapture();
        var transcription = new FakeTranscription { IsReady = true, Result = "Hello, World." };
        var injector = new FakeInjector();
        using var pipeline = new DictationPipeline(capture, transcription, injector, DiscordModeOff, DiscordForeground);

        await pipeline.ProcessCaptureAsync([1, 2, 3], discordForeground: true);

        Assert.Single(injector.Injected).Should().Be("Hello, World.");
    }

    [Fact]
    public async Task ProcessCapture_WhenDiscordModeOnAndTranscriptNull_InjectsNullWithoutThrowing()
    {
        var capture = new FakeCapture();
        var transcription = new FakeTranscription { IsReady = true, Result = null };
        var injector = new FakeInjector();
        using var pipeline = new DictationPipeline(capture, transcription, injector, () => true, DiscordForeground);

        await pipeline.ProcessCaptureAsync([1, 2, 3], discordForeground: true);

        Assert.Single(injector.Injected).Should().BeNull();
    }

    [Fact]
    public async Task ProcessCapture_LogsFinalPostTransformTranscript_AtDebugOnly()
    {
        var capture = new FakeCapture();
        var transcription = new FakeTranscription
        {
            IsReady = true,
            Result = "I'll meet John at 3.5 today, see you.",
        };
        var injector = new FakeInjector();
        // Discord mode on so the injected text is the transformed form — proves the log captures the
        // final, post-transform text rather than the raw transcript.
        using var pipeline = new DictationPipeline(capture, transcription, injector, () => true, DiscordForeground);
        const string expected = "i'll meet john at 3.5 today, see you";

        var sink = new CapturingSink();
        ILogger previous = Log.Logger;
        Log.Logger = new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(sink).CreateLogger();
        try
        {
            await pipeline.ProcessCaptureAsync([1, 2, 3], discordForeground: true);
        }
        finally
        {
            Log.CloseAndFlush();
            Log.Logger = previous;
        }

        // The final injected text must be available at Debug for chasing transform bugs...
        sink.Events.Should().Contain(e => e.Level == LogEventLevel.Debug && Transcript(e) == expected);
        // ...but never at Information or above, where it would reach the on-disk file sink (CWE-532).
        sink.Events.Where(e => e.Level >= LogEventLevel.Information)
            .Should().NotContain(e => Transcript(e) == expected);
    }

    // Pulls the {Transcript} structured property off a log event, or null when the event doesn't carry
    // one — lets the assertions match on the transcript text without depending on message rendering.
    private static string? Transcript(LogEvent e) =>
        e.Properties.TryGetValue("Transcript", out LogEventPropertyValue? value)
        && value is ScalarValue { Value: string s }
            ? s
            : null;

    private sealed class CapturingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }

    [Fact]
    public void CaptureCompleted_DrivesTranscribeAndInject()
    {
        var capture = new FakeCapture();
        var transcription = new FakeTranscription { IsReady = true, Result = "captured text" };
        var injector = new FakeInjector();
        using var pipeline = new DictationPipeline(capture, transcription, injector, DiscordModeOff, DiscordForeground);

        // The fake transcriber completes synchronously, so the fire-and-forget handler runs to
        // completion before the event raise returns.
        capture.RaiseCaptureCompleted([4, 5, 6]);

        Assert.Single(injector.Injected).Should().Be("captured text");
    }

    [Fact]
    public void Dictation_WhenDiscordForegroundAtPress_ButFocusLeavesBeforeCompletion_StillFormatsForDiscord()
    {
        var capture = new FakeCapture();
        var transcription = new FakeTranscription { IsReady = true, Result = "Hello, World." };
        var injector = new FakeInjector();
        // Discord mode on; the foreground getter starts true (Discord) and flips false mid-dictation.
        bool discordForeground = true;
        using var pipeline = new DictationPipeline(capture, transcription, injector, () => true, () => discordForeground);
        var hook = new PushToTalkHook();
        pipeline.Attach(hook);

        // Press while Discord is foreground — the pipeline snapshots the Discord target now.
        hook.ProcessKey(WM_KEYDOWN, VK_RWIN);
        capture.WaitForStart().Should().BeTrue();

        // Focus leaves Discord during the transcription gap, then the capture completes.
        discordForeground = false;
        capture.RaiseCaptureCompleted([1, 2, 3]);

        // The press-time snapshot decides, so Discord formatting still applies despite the focus change.
        Assert.Single(injector.Injected).Should().Be("hello, world");
    }

    [Fact]
    public void Dictation_WhenNonDiscordForegroundAtPress_ButFocusMovesToDiscordBeforeCompletion_DoesNotFormat()
    {
        var capture = new FakeCapture();
        var transcription = new FakeTranscription { IsReady = true, Result = "Hello, World." };
        var injector = new FakeInjector();
        // Discord mode on; the foreground getter starts false (non-Discord app) and flips true mid-dictation.
        bool discordForeground = false;
        using var pipeline = new DictationPipeline(capture, transcription, injector, () => true, () => discordForeground);
        var hook = new PushToTalkHook();
        pipeline.Attach(hook);

        // Press while a non-Discord app is foreground — the snapshot records "not Discord".
        hook.ProcessKey(WM_KEYDOWN, VK_RWIN);
        capture.WaitForStart().Should().BeTrue();

        // Focus moves to Discord during the transcription gap, then the capture completes.
        discordForeground = true;
        capture.RaiseCaptureCompleted([1, 2, 3]);

        // The press-time snapshot decides, so the text stays unformatted despite Discord now being foreground.
        Assert.Single(injector.Injected).Should().Be("Hello, World.");
    }

    [Fact]
    public void Press_WhenDiscordModeOff_DoesNotQueryForegroundWindow()
    {
        var capture = new FakeCapture();
        var transcription = new FakeTranscription { IsReady = true, Result = "text" };
        int foregroundQueries = 0;
        using var pipeline = new DictationPipeline(
            capture, transcription, new FakeInjector(), DiscordModeOff, () => ++foregroundQueries > 0);
        var hook = new PushToTalkHook();
        pipeline.Attach(hook);

        // The press runs inside the keyboard-hook callback, so the (process-lookup) foreground query
        // must be skipped when Discord mode can't use it.
        hook.ProcessKey(WM_KEYDOWN, VK_RWIN);
        capture.WaitForStart().Should().BeTrue();

        foregroundQueries.Should().Be(0);
    }

    [Fact]
    public async Task Dispose_DrainsInFlightTranscription_BeforeReturning()
    {
        var capture = new FakeCapture();
        using var gate = new ManualResetEventSlim(false);
        var transcription = new FakeTranscription { IsReady = true, Result = "drained", Gate = gate };
        var injector = new FakeInjector();
        var pipeline = new DictationPipeline(capture, transcription, injector, DiscordModeOff, DiscordForeground);

        // A completed capture starts a fire-and-forget transcription that blocks inside TranscribeAsync.
        capture.RaiseCaptureCompleted([1, 2, 3]);
        transcription.Entered.Wait(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken).Should().BeTrue();

        // Dispose must wait for that in-flight transcription, so run it off-thread and confirm it does
        // not return while the transcription is still gated.
        Task dispose = Task.Run(pipeline.Dispose, TestContext.Current.CancellationToken);
        // Kept byte-identical to its slopwatch baseline entry (the delay is the point of the check), so
        // the token xUnit1051 asks for is waived here rather than changing the baselined call.
#pragma warning disable xUnit1051
        Task settled = await Task.WhenAny(dispose, Task.Delay(TimeSpan.FromMilliseconds(300)));
#pragma warning restore xUnit1051
        settled.Should().NotBeSameAs(dispose);

        // Releasing the gate lets the transcription finish; Dispose then drains it and returns, and the
        // result reached the injector before teardown.
        gate.Set();
        await dispose.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.Single(injector.Injected).Should().Be("drained");
    }

    [Fact]
    public void Detach_StopsRespondingToHookEvents()
    {
        var capture = new FakeCapture();
        var transcription = new FakeTranscription { IsReady = true };
        using var pipeline = new DictationPipeline(capture, transcription, new FakeInjector(), DiscordModeOff, DiscordForeground);
        var hook = new PushToTalkHook();
        pipeline.Attach(hook);

        pipeline.Detach();
        hook.ProcessKey(WM_KEYDOWN, VK_RWIN);

        // Detach unsubscribes the handler, so the press enqueues nothing — there is no worker activity
        // to wait on and StartCount stays at zero.
        capture.WaitForStart(TimeSpan.FromMilliseconds(200)).Should().BeFalse();
        capture.StartCount.Should().Be(0);
    }

    [Fact]
    public void Detach_StopsRespondingToHookRelease()
    {
        var capture = new FakeCapture();
        var transcription = new FakeTranscription { IsReady = true };
        using var pipeline = new DictationPipeline(capture, transcription, new FakeInjector(), DiscordModeOff, DiscordForeground);
        var hook = new PushToTalkHook();
        pipeline.Attach(hook);

        // Press while attached so a Start is queued and drained, then detach before the release. The
        // channel is still open here (the pipeline isn't disposed), so a release that reached the
        // handler would enqueue a Stop the worker actually processes.
        hook.ProcessKey(WM_KEYDOWN, VK_RWIN);
        capture.WaitForStart().Should().BeTrue();

        pipeline.Detach();
        hook.ProcessKey(WM_KEYUP, VK_RWIN);

        // Detach unsubscribed the release handler, so the WM_KEYUP enqueues no Stop.
        capture.WaitForStop(TimeSpan.FromMilliseconds(200)).Should().BeFalse();
        capture.StopCount.Should().Be(0);
    }

    [Fact]
    public void Dispose_DetachesHook_SoLaterPressesAreIgnored()
    {
        var capture = new FakeCapture();
        var transcription = new FakeTranscription { IsReady = true };
        var pipeline = new DictationPipeline(capture, transcription, new FakeInjector(), DiscordModeOff, DiscordForeground);
        var hook = new PushToTalkHook();
        pipeline.Attach(hook);

        pipeline.Dispose();
        hook.ProcessKey(WM_KEYDOWN, VK_RWIN);

        // Dispose detaches the hook, so the press never reaches the pressed handler. Once disposed the
        // signal channel is completed, so StartCount can't rise either way — the observable difference is
        // whether the handler ran at all, which it betrays by reading transcription readiness.
        transcription.IsReadyReads.Should().Be(0);
        capture.StartCount.Should().Be(0);
    }

    [Fact]
    public void Dispose_UnsubscribesFromCapture_SoLaterCompletionsAreIgnored()
    {
        var capture = new FakeCapture();
        var transcription = new FakeTranscription { IsReady = true, Result = "late" };
        var injector = new FakeInjector();
        var pipeline = new DictationPipeline(capture, transcription, injector, DiscordModeOff, DiscordForeground);

        pipeline.Dispose();
        capture.RaiseCaptureCompleted([7, 8, 9]);

        // Dispose unsubscribed OnCaptureCompleted, so a late capture completion drives no transcription
        // or injection.
        injector.Injected.Should().BeEmpty();
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _ticks = TimeSpan.TicksPerDay;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public void Advance(TimeSpan by) => _ticks += by.Ticks;
    }

    private sealed class FakeCapture : IAudioCaptureService
    {
        // Start/Stop run on the pipeline's worker thread, so the counts are read across threads and the
        // semaphores let a test block until the worker has actually processed a signal.
        private readonly SemaphoreSlim _started = new(0);
        private readonly SemaphoreSlim _stopped = new(0);
        private readonly SemaphoreSlim _cancelled = new(0);

        private int _startCount;
        private int _stopCount;
        private int _cancelCount;

        public bool IsRecording { get; set; }

        public TimeSpan? SinceStoppedByItself { get; set; }

        public int StartCount => Volatile.Read(ref _startCount);

        public int StopCount => Volatile.Read(ref _stopCount);

        public int CancelCount => Volatile.Read(ref _cancelCount);

        public event EventHandler<byte[]>? CaptureCompleted;

        public void Start()
        {
            IsRecording = true;
            Interlocked.Increment(ref _startCount);
            _started.Release();
        }

        public void Stop()
        {
            IsRecording = false;
            Interlocked.Increment(ref _stopCount);
            _stopped.Release();
        }

        public void Cancel()
        {
            IsRecording = false;
            Interlocked.Increment(ref _cancelCount);
            _cancelled.Release();
        }

        public bool WaitForCancel(TimeSpan timeout) => _cancelled.Wait(timeout);

        public bool WaitForStart() => WaitForStart(TimeSpan.FromSeconds(2));

        public bool WaitForStart(TimeSpan timeout) => _started.Wait(timeout);

        public bool WaitForStop() => WaitForStop(TimeSpan.FromSeconds(2));

        public bool WaitForStop(TimeSpan timeout) => _stopped.Wait(timeout);

        public void RaiseCaptureCompleted(byte[] wav) => CaptureCompleted?.Invoke(this, wav);
    }

    private sealed class FakeTranscription : ITranscriptionService
    {
        private bool _isReady;
        private int _isReadyReads;

        // Reading readiness is the only observable side effect of OnPttPressed running, so a test can
        // assert the pressed handler never fired (e.g. after Detach/Dispose) by checking this stayed at
        // zero — without inspecting the hook's subscriber list.
        public bool IsReady
        {
            get
            {
                Interlocked.Increment(ref _isReadyReads);
                return _isReady;
            }
            set => _isReady = value;
        }

        public int IsReadyReads => Volatile.Read(ref _isReadyReads);

        public string? Result { get; set; }
        public List<byte[]> Received { get; } = [];

        // When set, TranscribeAsync blocks until the gate is released, so a test can hold a
        // transcription "in flight" and assert Dispose drains it before returning.
        public ManualResetEventSlim? Gate { get; set; }

        // Released the moment TranscribeAsync is entered, so a test can wait for the in-flight
        // transcription to be running before it acts.
        public SemaphoreSlim Entered { get; } = new(0);

#pragma warning disable CS0067 // ModelReady is part of the seam but not exercised by these tests.
        public event EventHandler? ModelReady;
#pragma warning restore CS0067

        public async Task<string?> TranscribeAsync(byte[] wav)
        {
            Received.Add(wav);
            if (Gate is not null)
            {
                Entered.Release();
                await Task.Run(() => Gate.Wait());
            }

            return Result;
        }

        // What TakeLastWords hands over, and how many times it was asked.
        public IReadOnlyList<ScoredWord>? LastWords { get; set; }

        public int TakeLastWordsCalls { get; private set; }

        public IReadOnlyList<ScoredWord>? TakeLastWords()
        {
            TakeLastWordsCalls++;
            return LastWords;
        }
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

    private sealed class FakeUnsureWordRecorder(FakeInjector injector, FakeTranscription transcription) : IUnsureWordRecorder
    {
        public bool IsEnabled { get; set; } = true;

        public IReadOnlyList<ScoredWord>? Recorded { get; private set; }

        public bool InjectedBeforeRecording { get; private set; }

        public bool ReadBeforeRecordAsync { get; private set; }

        public Task RecordAsync(Func<IReadOnlyList<ScoredWord>?> readWords)
        {
            ReadBeforeRecordAsync = transcription.TakeLastWordsCalls > 0;
            InjectedBeforeRecording = injector.Injected.Count == 1;
            Recorded = readWords();
            return Task.CompletedTask;
        }
    }

    private sealed class FakeClipRecorder(FakeInjector injector) : IClipRecorder
    {
        public byte[]? Wav { get; private set; }

        public string? Transcript { get; private set; }

        public TimeSpan TranscribeTime { get; private set; }

        public bool InjectedBeforeRecording { get; private set; }

        public Task RecordAsync(byte[] wav, string? transcript, TimeSpan transcribeTime)
        {
            Wav = wav;
            Transcript = transcript;
            TranscribeTime = transcribeTime;
            InjectedBeforeRecording = injector.Injected.Count == 1;
            return Task.CompletedTask;
        }
    }
}
