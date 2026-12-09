using System.IO;
using System.Net.Http;
using System.Text;
using Whisper.net;

namespace dcp_project.Speech;

public sealed class SpeechRecognitionService : ISpeechRecognitionService
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private WhisperFactory? _factory;
    private bool _disposed;
    public SpeechRecognitionService(string? modelPath = null) => ModelPath = modelPath ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DesktopSupportPersonality", "Speech", "ggml-base.bin");
    public string ModelPath { get; }
    public bool IsInstalled => File.Exists(ModelPath);

    public async Task InstallAsync(IProgress<string> progress, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsInstalled) return;
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(ModelPath)!);
        var partial = ModelPath + "." + Guid.NewGuid().ToString("N") + ".download";
        try
        {
            using var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            using var response = await client.GetAsync(
                "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.bin",
                HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength;
            await using (var source = await response.Content.ReadAsStreamAsync(ct))
            await using (var target = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                long received = 0;
                int count;
                var lastMegabyte = -1L;
                while ((count = await source.ReadAsync(buffer, ct)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, count), ct);
                    received += count;
                    var mb = received / (1024 * 1024);
                    if (mb != lastMegabyte)
                    {
                        lastMegabyte = mb;
                        progress.Report(total is > 0 ? $"Модель речи: {received * 100 / total}% ({mb} МБ)" : $"Модель речи: {mb} МБ");
                    }
                }
                if (received < 1024 * 1024 || (total.HasValue && received != total))
                    throw new IOException("Модель речи загрузилась не полностью. Повторите установку.");
            }
            ct.ThrowIfCancellationRequested();
            File.Move(partial, ModelPath, overwrite: true);
        }
        finally { if (File.Exists(partial)) File.Delete(partial); }
    }

    public Task<string> RecognizeAsync(string wavPath, CancellationToken ct) => Task.Run(async () =>
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ct.ThrowIfCancellationRequested();
            if (!IsInstalled) throw new FileNotFoundException("Сначала установите модель речи.", ModelPath);
            // Managed file I/O also supports Cyrillic Windows user/profile paths.
            if (_factory is null)
            {
                var model = await File.ReadAllBytesAsync(ModelPath, ct);
                ct.ThrowIfCancellationRequested();
                _factory = WhisperFactory.FromBuffer(model);
            }
            using var processor = _factory.CreateBuilder().WithLanguage("ru").Build();
            await using var audio = File.OpenRead(wavPath);
            var text = new StringBuilder();
            await foreach (var segment in processor.ProcessAsync(audio, ct))
            {
                if (text.Length > 0) text.Append(' ');
                text.Append(segment.Text.Trim());
            }
            return text.ToString().Trim();
        }
        finally { _gate.Release(); }
    }, ct);

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _gate.WaitAsync();
        try { _factory?.Dispose(); _factory = null; }
        finally { _gate.Release(); }
    }
}
