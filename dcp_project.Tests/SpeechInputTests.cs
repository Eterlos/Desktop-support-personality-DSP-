using System.IO;
using dcp_project.Speech;
using NAudio.Wave;

namespace dcp_project.Tests;

public sealed class SpeechInputTests
{
    [Fact]
    public async Task RecorderFinalizesWavBeforeRecognitionAndDeletesItAfterwards()
    {
        var device = new FakeMicrophone();
        var recorder = new MicrophoneRecorder(device);
        var path = recorder.FilePath;
        try
        {
            recorder.Start();
            device.Emit(new byte[32000]);
            await recorder.StopAsync();
            using var wav = new WaveFileReader(path);
            Assert.Equal(16000, wav.WaveFormat.SampleRate);
            Assert.Equal(1, wav.WaveFormat.Channels);
            Assert.Equal(16, wav.WaveFormat.BitsPerSample);
            Assert.Equal(32000, wav.Length);
        }
        finally { await recorder.DisposeAsync(); }
        Assert.False(File.Exists(path));
        Assert.True(device.Disposed);
    }

    [Fact]
    public async Task MissingModelAndCancellationDoNotStartRecognitionOrDownload()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dsp-missing-{Guid.NewGuid():N}", "model.bin");
        var service = new SpeechRecognitionService(path);
        Assert.False(service.IsInstalled);
        await Assert.ThrowsAsync<FileNotFoundException>(() => service.RecognizeAsync("missing.wav", CancellationToken.None));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.InstallAsync(new Progress<string>(), cancellation.Token));
        Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
    }

    private sealed class FakeMicrophone : IWaveIn
    {
        public WaveFormat WaveFormat { get; set; } = new(16000, 16, 1);
        public event EventHandler<WaveInEventArgs>? DataAvailable;
        public event EventHandler<StoppedEventArgs>? RecordingStopped;
        public bool Disposed { get; private set; }
        public void StartRecording() { }
        public void StopRecording() => RecordingStopped?.Invoke(this, new StoppedEventArgs());
        public void Emit(byte[] bytes) => DataAvailable?.Invoke(this, new WaveInEventArgs(bytes, bytes.Length));
        public void Dispose() => Disposed = true;
    }
}
