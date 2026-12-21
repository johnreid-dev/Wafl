using System.IO;
using Wafl.Audio;
using Wafl.Status;
using NAudio.Wave;

namespace Wafl.Tests.Audio;

public class AudioCaptureServiceTests
{
    [Fact]
    public void CaptureFormat_IsWhisperNative_16kMono16Bit()
    {
        AudioCaptureService.CaptureFormat.SampleRate.Should().Be(16000);
        AudioCaptureService.CaptureFormat.Channels.Should().Be(1);
        AudioCaptureService.CaptureFormat.BitsPerSample.Should().Be(16);
    }

    [Fact]
    public void MinimumClipDuration_Is300Milliseconds()
    {
        AudioCaptureService.MinimumClipDuration.TotalMilliseconds.Should().Be(300);
    }

    [Fact]
    public void Start_NoDevices_RaisesMicrophoneUnavailableWithoutRecording()
    {
        var status = new RecordingStatusReporter();
        var factory = new FakeCaptureDeviceFactory(new FakeCaptureDevice(), deviceCount: 0);
        using var service = new AudioCaptureService(status, factory);
        bool unavailable = false;
        service.MicrophoneUnavailable += (_, _) => unavailable = true;

        service.Start();

        service.IsRecording.Should().BeFalse();
        unavailable.Should().BeTrue();
        factory.CreateCount.Should().Be(0);
        status.Reported.Should().NotContain(AppStatus.Recording);
    }

    [Fact]
    public void Start_ResolvesSavedDeviceName_AndReportsRecording()
    {
        var status = new RecordingStatusReporter();
        var device = new FakeCaptureDevice();
        var factory = new FakeCaptureDeviceFactory(device, deviceNames: ["Mic A", "Mic B"]);
        using var service = new AudioCaptureService(status, factory, audioDeviceProvider: () => "Mic B");

        service.Start();

        service.IsRecording.Should().BeTrue();
        factory.RequestedDeviceNumber.Should().Be(1); // "Mic B" is index 1
        device.Started.Should().BeTrue();
        Assert.Single(status.Reported).Should().Be(AppStatus.Recording);
    }

    [Fact]
    public void Start_NullDeviceProvider_ResolvesToDeviceZero()
    {
        var device = new FakeCaptureDevice();
        var factory = new FakeCaptureDeviceFactory(device, deviceNames: ["Mic A", "Mic B"]);
        using var service = new AudioCaptureService(new RecordingStatusReporter(), factory);

        service.Start();

        factory.RequestedDeviceNumber.Should().Be(0);
    }

    [Fact]
    public void Start_WhenAlreadyRecording_IsNoOp()
    {
        var factory = new FakeCaptureDeviceFactory(new FakeCaptureDevice());
        using var service = new AudioCaptureService(new RecordingStatusReporter(), factory);

        service.Start();
        service.Start();

        factory.CreateCount.Should().Be(1);
    }

    [Fact]
    public void Start_AfterDispose_IsNoOp()
    {
        var factory = new FakeCaptureDeviceFactory(new FakeCaptureDevice());
        var service = new AudioCaptureService(new RecordingStatusReporter(), factory);
        bool unavailable = false;
        service.MicrophoneUnavailable += (_, _) => unavailable = true;

        service.Dispose();
        service.Start();

        factory.CreateCount.Should().Be(0);
        unavailable.Should().BeFalse();
    }

    [Fact]
    public void Start_WhenDeviceFailsToStart_RaisesMicrophoneUnavailableAndTearsDown()
    {
        var status = new RecordingStatusReporter();
        var device = new FakeCaptureDevice { StartException = new InvalidOperationException("boom") };
        var factory = new FakeCaptureDeviceFactory(device);
        using var service = new AudioCaptureService(status, factory);
        bool unavailable = false;
        service.MicrophoneUnavailable += (_, _) => unavailable = true;

        service.Start();

        service.IsRecording.Should().BeFalse();
        unavailable.Should().BeTrue();
        device.Disposed.Should().BeTrue();
        status.Reported.Should().NotContain(AppStatus.Recording);
    }

    [Fact]
    public void RecordingStopped_AboveMinDuration_RaisesCaptureCompletedWithWavAndReturnsToIdle()
    {
        var status = new RecordingStatusReporter();
        var device = new FakeCaptureDevice();
        var factory = new FakeCaptureDeviceFactory(device);
        using var service = new AudioCaptureService(status, factory);
        byte[]? completed = null;
        service.CaptureCompleted += (_, wav) => completed = wav;

        service.Start();
        device.EmitData(Speech(32000)); // one second — well above the 300 ms gate
        device.CompleteRecording();

        completed.Should().NotBeNull();
        using var reader = new WaveFileReader(new MemoryStream(completed!));
        reader.Length.Should().Be(32000 + (2 * 6_400)); // padded with 200 ms of silence either side
        device.Disposed.Should().BeTrue();
        status.Reported[^1].Should().Be(AppStatus.Idle);
    }

    [Fact]
    public void RecordingStopped_BelowMinDuration_DropsClipButReturnsToIdle()
    {
        var status = new RecordingStatusReporter();
        var device = new FakeCaptureDevice();
        using var service = new AudioCaptureService(status, new FakeCaptureDeviceFactory(device));
        bool raised = false;
        service.CaptureCompleted += (_, _) => raised = true;

        service.Start();
        device.EmitData(new byte[100]); // a tap — under the 300 ms / 9600-byte gate
        device.CompleteRecording();

        raised.Should().BeFalse();
        status.Reported[^1].Should().Be(AppStatus.Idle);
    }

    [Fact]
    public void RecordingStopped_WithError_DropsClipButReturnsToIdle()
    {
        var status = new RecordingStatusReporter();
        var device = new FakeCaptureDevice();
        using var service = new AudioCaptureService(status, new FakeCaptureDeviceFactory(device));
        bool raised = false;
        service.CaptureCompleted += (_, _) => raised = true;

        service.Start();
        device.EmitData(new byte[32000]);
        device.CompleteRecording(new InvalidOperationException("device fault"));

        raised.Should().BeFalse();
        status.Reported[^1].Should().Be(AppStatus.Idle);
    }

    [Fact]
    public void DataAvailable_AccumulatesChunksAcrossCallbacks()
    {
        var device = new FakeCaptureDevice();
        using var service = new AudioCaptureService(new RecordingStatusReporter(), new FakeCaptureDeviceFactory(device));
        byte[]? completed = null;
        service.CaptureCompleted += (_, wav) => completed = wav;

        service.Start();
        device.EmitData(Speech(20000));
        device.EmitData(Speech(20000));
        device.CompleteRecording();

        using var reader = new WaveFileReader(new MemoryStream(completed!));
        reader.Length.Should().Be(40000 + (2 * 6_400));
    }

    [Fact]
    public void RecordingStopped_CustomMinDuration_HonoursOverrideBelowDefaultGate()
    {
        var device = new FakeCaptureDevice();
        using var service = new AudioCaptureService(
            new RecordingStatusReporter(),
            new FakeCaptureDeviceFactory(device),
            minimumClipDuration: TimeSpan.FromMilliseconds(50));
        byte[]? completed = null;
        service.CaptureCompleted += (_, wav) => completed = wav;

        service.Start();
        device.EmitData(Speech(2000)); // ~62 ms: above the 50 ms override, below the 300 ms default gate
        device.CompleteRecording();

        completed.Should().NotBeNull(); // only passes if the custom duration replaced the 300 ms default
    }

    [Fact]
    public void SecondCaptureCycle_OnSameDevice_DoesNotLeakDeviceSubscriptions()
    {
        var status = new RecordingStatusReporter();
        var device = new FakeCaptureDevice();
        using var service = new AudioCaptureService(status, new FakeCaptureDeviceFactory(device));
        byte[]? completed = null;
        service.CaptureCompleted += (_, wav) => completed = wav;

        service.Start();
        device.EmitData(Speech(32000));
        device.CompleteRecording();

        service.Start();
        device.EmitData(Speech(32000));
        device.CompleteRecording();

        // A leaked/duplicated handler would re-write the chunk and re-report Idle: assert on the
        // outcome (one cycle's bytes, one Idle per cycle), not on whether teardown called -=.
        using var reader = new WaveFileReader(new MemoryStream(completed!));
        reader.Length.Should().Be(32000 + (2 * 6_400));
        status.Reported.Count(s => s == AppStatus.Idle).Should().Be(2);
    }

    [Fact]
    public void Stop_ForwardsToTheDevice()
    {
        var device = new FakeCaptureDevice();
        using var service = new AudioCaptureService(new RecordingStatusReporter(), new FakeCaptureDeviceFactory(device));

        service.Start();
        service.Stop();

        device.Stopped.Should().BeTrue();
    }

    [Fact]
    public void SinceStoppedByItself_IsSetByTheLimitOrAFault_AndClearedByTheNextStart()
    {
        var device = new FakeCaptureDevice();
        using var service = new AudioCaptureService(
            new RecordingStatusReporter(),
            new FakeCaptureDeviceFactory(device),
            maximumClipDuration: TimeSpan.FromMilliseconds(100));

        service.Start();
        device.EmitData(new byte[4_000]);
        service.SinceStoppedByItself.Should().NotBeNull();
        device.CompleteRecording();
        service.SinceStoppedByItself.Should().NotBeNull();

        service.Start();
        service.SinceStoppedByItself.Should().BeNull();
        device.CompleteRecording(new InvalidOperationException("device fault"));
        service.SinceStoppedByItself.Should().NotBeNull();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SinceStoppedByItself_IsNullWhenAskedToStop(bool cancel)
    {
        var device = new FakeCaptureDevice();
        using var service = new AudioCaptureService(new RecordingStatusReporter(), new FakeCaptureDeviceFactory(device));

        service.Start();
        if (cancel)
        {
            service.Cancel();
        }
        else
        {
            service.Stop();
        }

        device.CompleteRecording();

        service.SinceStoppedByItself.Should().BeNull();
    }

    [Fact]
    public void Stop_WhenNotRecording_IsNoOp()
    {
        using var service = new AudioCaptureService(new RecordingStatusReporter(), new FakeCaptureDeviceFactory(new FakeCaptureDevice()));

        service.Stop(); // must not throw with no active device
    }

    [Fact]
    public void Dispose_TearsDownTheActiveDevice()
    {
        var device = new FakeCaptureDevice();
        var service = new AudioCaptureService(new RecordingStatusReporter(), new FakeCaptureDeviceFactory(device));

        service.Start();
        service.Dispose();

        device.Disposed.Should().BeTrue();
    }

    private sealed class RecordingStatusReporter : IStatusReporter
    {
        public List<AppStatus> Reported { get; } = [];

        public void Report(AppStatus state) => Reported.Add(state);
    }

    [Fact]
    public void DataAvailable_ReachingMaximumDuration_StopsDeviceAndRaisesOnce()
    {
        var device = new FakeCaptureDevice();
        // 100 ms at 16 kHz 16-bit mono = 3,200 bytes.
        using var service = new AudioCaptureService(
            new RecordingStatusReporter(),
            new FakeCaptureDeviceFactory(device),
            maximumClipDuration: TimeSpan.FromMilliseconds(100));
        int reached = 0;
        service.MaximumDurationReached += (_, _) => reached++;
        service.Start();

        device.EmitData(new byte[3_000]);
        device.Stopped.Should().BeFalse();

        device.EmitData(new byte[3_000]);
        device.EmitData(new byte[3_000]);

        device.Stopped.Should().BeTrue();
        service.IsRecording.Should().BeFalse();
        reached.Should().Be(1);
    }

    [Fact]
    public void MaximumDuration_CapturedAudioIsStillTranscribed_AndLaterChunksAreDropped()
    {
        var device = new FakeCaptureDevice();
        using var service = new AudioCaptureService(
            new RecordingStatusReporter(),
            new FakeCaptureDeviceFactory(device),
            minimumClipDuration: TimeSpan.Zero,
            maximumClipDuration: TimeSpan.FromMilliseconds(100));
        byte[]? wav = null;
        service.CaptureCompleted += (_, w) => wav = w;
        service.Start();

        // Loud enough to be speech, so the silence trim leaves it whole.
        byte[] speech = Enumerable.Range(0, 4_000).Select(i => (byte)(i % 2 == 0 ? 0x00 : 0x40)).ToArray();
        device.EmitData(speech);
        device.EmitData(speech); // arrives after the stop request; must not be buffered
        device.CompleteRecording();

        wav.Should().NotBeNull();
        // The first chunk only, plus the 200 ms of padding either side (6,400 bytes each).
        using var reader = new NAudio.Wave.WaveFileReader(new MemoryStream(wav!));
        reader.Length.Should().Be(4_000 + (2 * 6_400));
    }

    [Fact]
    public void MaximumDuration_ResetsForTheNextRecording()
    {
        var device = new FakeCaptureDevice();
        var factory = new FakeCaptureDeviceFactory(device);
        using var service = new AudioCaptureService(
            new RecordingStatusReporter(), factory, maximumClipDuration: TimeSpan.FromMilliseconds(100));
        int reached = 0;
        service.MaximumDurationReached += (_, _) => reached++;

        service.Start();
        device.EmitData(new byte[4_000]);
        device.CompleteRecording();

        device.Stopped = false;
        service.Start();
        device.EmitData(new byte[4_000]);

        reached.Should().Be(2);
        device.Stopped.Should().BeTrue();
    }

    [Fact]
    public void RecordingStopped_WhenSilent_RaisesSilentRecordingInsteadOfCaptureCompleted()
    {
        var status = new RecordingStatusReporter();
        var device = new FakeCaptureDevice();
        using var service = new AudioCaptureService(status, new FakeCaptureDeviceFactory(device));
        bool completed = false;
        int silent = 0;
        service.CaptureCompleted += (_, _) => completed = true;
        service.SilentRecording += (_, _) => silent++;

        service.Start();
        device.EmitData(new byte[32000]); // a second of digital silence: a muted mic
        device.CompleteRecording();

        completed.Should().BeFalse();
        silent.Should().Be(1);
        status.Reported[^1].Should().Be(AppStatus.Idle);
    }

    [Fact]
    public void RecordingStopped_BelowMinDuration_IsNotReportedAsSilent()
    {
        var device = new FakeCaptureDevice();
        using var service = new AudioCaptureService(new RecordingStatusReporter(), new FakeCaptureDeviceFactory(device));
        bool silent = false;
        service.SilentRecording += (_, _) => silent = true;

        service.Start();
        device.EmitData(new byte[100]); // a tap: dropped for being short, not blamed on the mic
        device.CompleteRecording();

        silent.Should().BeFalse();
    }

    [Fact]
    public void Cancel_StopsTheDevice_AndDiscardsTheRecording()
    {
        var status = new RecordingStatusReporter();
        var device = new FakeCaptureDevice();
        using var service = new AudioCaptureService(status, new FakeCaptureDeviceFactory(device));
        bool completed = false;
        bool silent = false;
        service.CaptureCompleted += (_, _) => completed = true;
        service.SilentRecording += (_, _) => silent = true;

        service.Start();
        device.EmitData(Speech(32000));
        service.Cancel();
        device.CompleteRecording();

        device.Stopped.Should().BeTrue();
        completed.Should().BeFalse();
        silent.Should().BeFalse();
        device.Disposed.Should().BeTrue();
        status.Reported[^1].Should().Be(AppStatus.Idle);
    }

    [Fact]
    public void Cancel_WhenNotRecording_IsNoOp()
    {
        var device = new FakeCaptureDevice();
        using var service = new AudioCaptureService(new RecordingStatusReporter(), new FakeCaptureDeviceFactory(device));

        service.Cancel();

        device.Stopped.Should().BeFalse();
    }

    [Fact]
    public void Cancel_DoesNotCarryOverToTheNextRecording()
    {
        var device = new FakeCaptureDevice();
        using var service = new AudioCaptureService(new RecordingStatusReporter(), new FakeCaptureDeviceFactory(device));
        int completed = 0;
        service.CaptureCompleted += (_, _) => completed++;

        service.Start();
        service.Cancel();
        device.CompleteRecording();

        service.Start();
        device.EmitData(Speech(32000));
        device.CompleteRecording();

        completed.Should().Be(1);
    }

    /// <summary>
    /// <paramref name="bytes"/> of 16-bit mono PCM held at an amplitude well over the silence threshold,
    /// so the clip counts as speech. All-zero buffers are silence, which is dropped.
    /// </summary>
    private static byte[] Speech(int bytes)
    {
        const short loud = 5000;
        byte[] pcm = new byte[bytes];
        for (int offset = 0; offset + 2 <= bytes; offset += 2)
        {
            pcm[offset] = (byte)(loud & 0xFF);
            pcm[offset + 1] = (byte)((loud >> 8) & 0xFF);
        }

        return pcm;
    }

    // 100 ms chunks, as the real device delivers them; 2 s is 20 of them.
    private const int ChunkBytes = 3_200;

    [Fact]
    public void NotHearing_RaisedOnceTwoSecondsInWithoutSpeech_AndClearedWhenSpeechArrives()
    {
        var device = new FakeCaptureDevice();
        using var service = new AudioCaptureService(new RecordingStatusReporter(), new FakeCaptureDeviceFactory(device));
        var changes = new List<bool>();
        service.NotHearingChanged += (_, notHearing) => changes.Add(notHearing);
        service.Start();

        for (int i = 0; i < 19; i++)
        {
            device.EmitData(new byte[ChunkBytes]);
        }

        changes.Should().BeEmpty(); // 1.9 s: a pause before speaking is normal

        device.EmitData(new byte[ChunkBytes]);
        device.EmitData(new byte[ChunkBytes]);
        changes.Should().Equal(true); // at 2 s, once

        device.EmitData(Speech(ChunkBytes));
        changes.Should().Equal(true, false);
    }

    [Fact]
    public void SilentRecording_IsNotRaisedWhenTheLiveWarningAlreadyFlaggedIt()
    {
        var device = new FakeCaptureDevice();
        using var service = new AudioCaptureService(new RecordingStatusReporter(), new FakeCaptureDeviceFactory(device));
        int silent = 0;
        int warnings = 0;
        service.SilentRecording += (_, _) => silent++;
        service.NotHearingChanged += (_, notHearing) => warnings += notHearing ? 1 : 0;

        service.Start();
        device.EmitData(new byte[ChunkBytes * 25]); // 2.5 s of silence
        device.CompleteRecording();

        warnings.Should().Be(1);
        silent.Should().Be(0);
    }

    [Fact]
    public void NotHearing_IsNeverRaisedAfterSpeech_EvenThroughALongPause()
    {
        var device = new FakeCaptureDevice();
        using var service = new AudioCaptureService(new RecordingStatusReporter(), new FakeCaptureDeviceFactory(device));
        int changes = 0;
        service.NotHearingChanged += (_, _) => changes++;
        service.Start();

        device.EmitData(Speech(ChunkBytes));
        for (int i = 0; i < 40; i++)
        {
            device.EmitData(new byte[ChunkBytes]);
        }

        changes.Should().Be(0);
    }

    [Fact]
    public void NotHearing_IsClearedWhenTheRecordingEnds_AndRearmsForTheNext()
    {
        var device = new FakeCaptureDevice();
        using var service = new AudioCaptureService(new RecordingStatusReporter(), new FakeCaptureDeviceFactory(device));
        var changes = new List<bool>();
        service.NotHearingChanged += (_, notHearing) => changes.Add(notHearing);

        service.Start();
        device.EmitData(new byte[ChunkBytes * 20]);
        device.CompleteRecording();
        changes.Should().Equal(true, false);

        service.Start();
        device.EmitData(new byte[ChunkBytes * 20]);
        changes.Should().Equal(true, false, true);
    }

    private sealed class FakeCaptureDevice : ICaptureDevice
    {
        public event Action<byte[]>? DataAvailable;
        public event Action<Exception?>? RecordingStopped;

        public bool Started { get; private set; }
        public bool Stopped { get; set; }
        public bool Disposed { get; private set; }

        /// <summary>When set, <see cref="Start"/> throws it — mirrors a device that won't open.</summary>
        public Exception? StartException { get; set; }

        public void Start()
        {
            if (StartException is not null)
            {
                throw StartException;
            }

            Started = true;
        }

        public void Stop() => Stopped = true;

        public void EmitData(byte[] chunk) => DataAvailable?.Invoke(chunk);

        public void CompleteRecording(Exception? error = null) => RecordingStopped?.Invoke(error);

        public void Dispose() => Disposed = true;
    }

    private sealed class FakeCaptureDeviceFactory : ICaptureDeviceFactory
    {
        private readonly IReadOnlyList<string> _deviceNames;
        private readonly ICaptureDevice _device;

        public FakeCaptureDeviceFactory(
            FakeCaptureDevice device,
            IReadOnlyList<string>? deviceNames = null,
            int? deviceCount = null)
        {
            _device = device;
            _deviceNames = deviceNames ?? ["Default Mic"];
            DeviceCount = deviceCount ?? _deviceNames.Count;
        }

        public int DeviceCount { get; }

        public int CreateCount { get; private set; }

        public int RequestedDeviceNumber { get; private set; } = -1;

        public IReadOnlyList<string> DeviceNames() => _deviceNames;

        public ICaptureDevice Create(int deviceNumber)
        {
            RequestedDeviceNumber = deviceNumber;
            CreateCount++;
            return _device;
        }
    }
}
