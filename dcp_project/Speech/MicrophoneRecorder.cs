using System.IO;
using NAudio.Wave;

namespace dcp_project.Speech;

/// <summary>One recording, default Windows input, PCM 16 kHz/16 bit/mono.</summary>
public sealed class MicrophoneRecorder : IAudioRecorder
{
    private readonly IWaveIn input;
    private readonly WaveFileWriter writer;
    private readonly TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int stopRequested;
    private int disposed;
    private Exception? recordingError;
    public string FilePath { get; }
    public Task Completion => stopped.Task;

    public MicrophoneRecorder(IWaveIn? device = null, int deviceNumber = -1)
    {
        if (device is null && WaveInEvent.DeviceCount == 0)
            throw new InvalidOperationException("Микрофон не найден. Подключите устройство записи.");
        FilePath = Path.Combine(Path.GetTempPath(), $"dsp-speech-{Guid.NewGuid():N}.wav");
        input = device ?? new WaveInEvent { DeviceNumber = deviceNumber };
        input.WaveFormat = new WaveFormat(16000, 16, 1);
        try { writer = new WaveFileWriter(FilePath, input.WaveFormat); }
        catch { input.Dispose(); throw; }
        input.DataAvailable += (_, e) =>
        {
            try { writer.Write(e.Buffer, 0, e.BytesRecorded); }
            catch (Exception exception) { recordingError = exception; input.StopRecording(); }
        };
        input.RecordingStopped += (_, e) =>
        {
            try
            {
                writer.Dispose();
                if ((recordingError ?? e.Exception) is { } error) stopped.TrySetException(error);
                else stopped.TrySetResult();
            }
            catch (Exception exception) { stopped.TrySetException(exception); }
        };
    }

    public void Start()
    {
        try { input.StartRecording(); }
        catch
        {
            Interlocked.Exchange(ref stopRequested, 1);
            Interlocked.Exchange(ref disposed, 1);
            stopped.TrySetResult();
            writer.Dispose(); input.Dispose(); TryDelete(); throw;
        }
    }

    public async Task StopAsync()
    {
        if (Interlocked.Exchange(ref stopRequested, 1) == 0)
        {
            try { input.StopRecording(); }
            catch (Exception error) { stopped.TrySetException(error); }
        }
        await stopped.Task;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        try { await StopAsync(); }
        finally { input.Dispose(); writer.Dispose(); TryDelete(); }
    }

    private void TryDelete()
    {
        try { File.Delete(FilePath); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
