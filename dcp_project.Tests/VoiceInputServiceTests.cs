using dcp_project.Speech;

namespace dcp_project.Tests;

public sealed class VoiceInputServiceTests
{
    [StaFact]
    public async Task RecordingTimeoutWorksEvenWhenUiSynchronizationContextIsNotPumped()
    {
        SynchronizationContext? captured = SynchronizationContext.Current;
        var recorder = new FakeRecorder();
        await using var voice = new VoiceInputService(new FakeSpeech(), _ =>
        { captured = SynchronizationContext.Current; return recorder; }, TimeSpan.FromMilliseconds(20));
        var task = voice.CaptureAsync(-1, new InlineProgress<VoiceStage>(_ => { }), default);
        Assert.True(task.Wait(TimeSpan.FromSeconds(5)), "Capture depended on the blocked UI thread.");
        await task;
        Assert.Null(captured); Assert.True(recorder.Disposed);
    }

    [Fact]
    public async Task RecordingLimitStopsWithoutAnyWindowOrUiTimer()
    {
        var recorder = new FakeRecorder(); var speech = new FakeSpeech();
        await using var voice = new VoiceInputService(speech, _ => recorder, TimeSpan.FromMilliseconds(20));
        var stages = new List<VoiceStage>();
        var text = await voice.CaptureAsync(2, new InlineProgress<VoiceStage>(stages.Add), default).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Распознанный текст", text);
        Assert.Equal(new[] { VoiceStage.Recording, VoiceStage.Transcribing }, stages);
        Assert.Equal(1, recorder.Stops); Assert.True(recorder.Disposed); Assert.Equal(1, speech.Calls);
    }

    [Fact]
    public async Task ManualFinishFinalizesRecordingBeforeRecognition()
    {
        var recorder = new FakeRecorder(); var speech = new FakeSpeech();
        await using var voice = new VoiceInputService(speech, _ => recorder);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var capture = voice.CaptureAsync(-1, new InlineProgress<VoiceStage>(stage => { if (stage == VoiceStage.Recording) started.SetResult(); }), default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await voice.FinishRecordingAsync();
        await capture;
        Assert.Equal(1, recorder.Stops); Assert.True(recorder.Disposed); Assert.Equal(1, speech.Calls);
    }

    [Fact]
    public async Task CancellationStopsDeviceAndSkipsRecognition()
    {
        var recorder = new FakeRecorder(); var speech = new FakeSpeech();
        await using var voice = new VoiceInputService(speech, _ => recorder);
        using var cancellation = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var capture = voice.CaptureAsync(-1, new InlineProgress<VoiceStage>(_ => started.TrySetResult()), cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5)); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => capture);
        Assert.True(recorder.Disposed); Assert.Equal(0, speech.Calls);
    }

    [Fact]
    public async Task CancellationDuringRecognitionStillDisposesRecording()
    {
        var recorder = new FakeRecorder(); var speech = new FakeSpeech { Block = true };
        await using var voice = new VoiceInputService(speech, _ => recorder, TimeSpan.FromMilliseconds(10));
        using var cancellation = new CancellationTokenSource();
        var capture = voice.CaptureAsync(-1, new InlineProgress<VoiceStage>(_ => { }), cancellation.Token);
        await speech.Started.Task.WaitAsync(TimeSpan.FromSeconds(5)); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => capture);
        Assert.True(recorder.Disposed);
    }

    [Fact]
    public async Task PreCancellationDoesNotCreateDevice()
    {
        var calls = 0;
        await using var voice = new VoiceInputService(new FakeSpeech(), _ => { calls++; return new FakeRecorder(); });
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => voice.CaptureAsync(-1, new InlineProgress<VoiceStage>(_ => { }), cancellation.Token));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task DisposeReleasesSpeechEngineAndRejectsFutureRecording()
    {
        var speech = new FakeSpeech(); var voice = new VoiceInputService(speech);
        await voice.DisposeAsync(); await voice.DisposeAsync();
        Assert.True(speech.Disposed);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => voice.CaptureAsync(-1, new InlineProgress<VoiceStage>(_ => { }), default));
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T> { public void Report(T value) => report(value); }
    private sealed class FakeRecorder : IAudioRecorder
    {
        public string FilePath => "fake.wav";
        private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Completion => _completion.Task;
        public int Stops { get; private set; }
        public bool Disposed { get; private set; }
        public void Start() { }
        public Task StopAsync() { if (Stops == 0) Stops++; _completion.TrySetResult(); return Completion; }
        public async ValueTask DisposeAsync() { await StopAsync(); Disposed = true; }
    }
    private sealed class FakeSpeech : ISpeechRecognitionService
    {
        public bool IsInstalled => true;
        public bool Block { get; init; }
        public int Calls { get; private set; }
        public bool Disposed { get; private set; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task InstallAsync(IProgress<string> progress, CancellationToken ct) => Task.CompletedTask;
        public async Task<string> RecognizeAsync(string path, CancellationToken ct)
        { Calls++; Started.TrySetResult(); if (Block) await Task.Delay(Timeout.Infinite, ct); return "Распознанный текст"; }
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }
}
