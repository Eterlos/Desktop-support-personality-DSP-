namespace dcp_project.Speech;

public enum VoiceStage { Recording, Transcribing }

public interface IAudioRecorder : IAsyncDisposable
{
    string FilePath { get; }
    Task Completion { get; }
    void Start();
    Task StopAsync();
}

public interface ISpeechRecognitionService : IAsyncDisposable
{
    bool IsInstalled { get; }
    Task InstallAsync(IProgress<string> progress, CancellationToken ct);
    Task<string> RecognizeAsync(string wavPath, CancellationToken ct);
}

/// <summary>One recording at a time; the duration limit is independent of the UI timer.</summary>
public sealed class VoiceInputService(ISpeechRecognitionService speech,
    Func<int, IAudioRecorder>? recorderFactory = null, TimeSpan? recordingLimit = null) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IAudioRecorder? _recorder;
    private bool _disposed;
    public bool IsInstalled => speech.IsInstalled;
    public Task InstallAsync(IProgress<string> progress, CancellationToken ct) => speech.InstallAsync(progress, ct);

    public async Task<string> CaptureAsync(int deviceNumber, IProgress<VoiceStage> progress, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ct.ThrowIfCancellationRequested();
            // WaveIn captures the current SynchronizationContext. Create/start it off the UI
            // thread so neither audio callbacks nor the timeout depend on dispatcher pumping.
            await using var recorder = await Task.Run(async () =>
            {
                var device = (recorderFactory ?? (id => new MicrophoneRecorder(deviceNumber: id)))(deviceNumber);
                try { device.Start(); return device; }
                catch { await device.DisposeAsync().ConfigureAwait(false); throw; }
            }, ct).ConfigureAwait(false);
            _recorder = recorder;
            progress.Report(VoiceStage.Recording);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var delay = Task.Delay(recordingLimit ?? TimeSpan.FromSeconds(60), timeout.Token);
            try
            {
                var finished = await Task.WhenAny(recorder.Completion, delay).WaitAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (finished == delay) await recorder.StopAsync().WaitAsync(ct).ConfigureAwait(false);
                await recorder.Completion.WaitAsync(ct).ConfigureAwait(false);
            }
            finally { timeout.Cancel(); }
            ct.ThrowIfCancellationRequested();
            progress.Report(VoiceStage.Transcribing);
            return await speech.RecognizeAsync(recorder.FilePath, ct).ConfigureAwait(false);
        }
        finally { _recorder = null; _gate.Release(); }
    }

    public Task FinishRecordingAsync() => Volatile.Read(ref _recorder)?.StopAsync() ?? Task.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _gate.WaitAsync();
        try { await speech.DisposeAsync(); }
        finally { _gate.Release(); }
    }
}
