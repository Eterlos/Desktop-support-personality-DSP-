using System.IO;
using System.Text;
using System.Text.Json;

namespace dcp_project;

public sealed record ModelInputCapabilities(bool Text, bool Vision)
{
    public static ModelInputCapabilities Parse(JsonElement model)
    {
        if (!model.TryGetProperty("capabilities", out var values) || values.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("Ollama не сообщила возможности модели. Обновите Ollama и список моделей.");
        var names = values.EnumerateArray().Select(value => value.GetString()).ToArray();
        return new(names.Contains("completion"), names.Contains("vision"));
    }
}

public sealed record ChatAttachment(string Name, string? Text, string? Image)
{
    public const int MaxTextCharacters = 12000;
    public static readonly string[] TextExtensions = [".txt", ".md", ".json", ".csv", ".tsv", ".cs", ".xaml", ".xml", ".yaml", ".yml", ".log", ".py", ".js", ".ts", ".html", ".css"];

    public static string VisibleText(Dsp.Chatbot.ChatMessage message)
    {
        if (message.DisplayText is not null) return message.DisplayText;
        const string marker = Dsp.Chatbot.ChatRequest.AttachmentMarker;
        var index = message.Content.IndexOf(marker, StringComparison.Ordinal);
        return index < 0 ? message.Content : message.Content[..index] + "\n\n📎 Прикреплённые файлы";
    }

    public static bool SupportsFormat(string path, ModelInputCapabilities capabilities)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        return extension is ".png" or ".jpg" or ".jpeg"
            ? capabilities.Vision : capabilities.Text && TextExtensions.Contains(extension);
    }

    public static ChatAttachment FromClipboardImage(System.Windows.Media.Imaging.BitmapSource image, ModelInputCapabilities capabilities)
    {
        if (!capabilities.Vision) throw new InvalidOperationException("Эта модель не поддерживает изображения. Выберите vision-модель.");
        if ((long)image.PixelWidth * image.PixelHeight > 16000000)
            throw new InvalidOperationException("Изображение слишком большое: максимум 16 миллионов пикселей.");
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        if (stream.Length > 4 * 1024 * 1024) throw new InvalidOperationException("Изображение превышает лимит 4 МиБ.");
        return new($"Изображение {DateTime.Now:HH-mm-ss}.png", null, "data:image/png;base64," + Convert.ToBase64String(stream.ToArray()));
    }

    public static async Task<ChatAttachment> ReadAsync(string path, ModelInputCapabilities capabilities, CancellationToken ct)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var image = extension is ".png" or ".jpg" or ".jpeg";
        if (image && !capabilities.Vision) throw new InvalidOperationException("Выбранная модель не поддерживает изображения.");
        if (!image && (!capabilities.Text || !TextExtensions.Contains(extension)))
            throw new InvalidOperationException("Этот формат не поддерживается. Доступны текстовые файлы; PNG/JPEG — только для vision-моделей. PDF, DOCX, архивы и аудио пока недоступны.");
        var limit = image ? 4 * 1024 * 1024 : 256 * 1024;
        await using var stream = File.OpenRead(path);
        if (stream.Length > limit) throw new InvalidOperationException($"Файл {Path.GetFileName(path)} слишком большой. Лимит: {(image ? "4 МБ" : "256 КБ")}.");
        using var buffer = new MemoryStream();
        var bytes = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(bytes, ct)) > 0)
        {
            if (buffer.Length + count > limit) throw new InvalidOperationException("Файл вырос во время чтения и превышает лимит.");
            buffer.Write(bytes, 0, count);
        }
        var content = buffer.ToArray();
        var name = Path.GetFileName(path).Replace('\n', ' ').Replace('\r', ' ');
        if (image)
        {
            var png = content.Length >= 8 && content.AsSpan(0, 8).SequenceEqual(new byte[] {137,80,78,71,13,10,26,10});
            var jpeg = content.Length >= 3 && content[0] == 255 && content[1] == 216 && content[2] == 255;
            if ((!png && !jpeg) || (extension == ".png" && !png) || (extension != ".png" && !jpeg))
                throw new InvalidOperationException("Содержимое файла не соответствует PNG/JPEG.");
            try
            {
                using var imageStream = new MemoryStream(content);
                var decoder = System.Windows.Media.Imaging.BitmapDecoder.Create(imageStream,
                    System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation,
                    System.Windows.Media.Imaging.BitmapCacheOption.None);
                if (decoder.Frames.Count == 0 || (long)decoder.Frames[0].PixelWidth * decoder.Frames[0].PixelHeight > 16000000)
                    throw new InvalidOperationException("Изображение слишком большое: максимум 16 миллионов пикселей.");
            }
            catch (Exception error) when (error is System.IO.IOException or NotSupportedException or System.Runtime.InteropServices.COMException)
            { throw new InvalidOperationException("Не удалось прочитать изображение PNG/JPEG.", error); }
            return new(name, null, $"data:image/{(png ? "png" : "jpeg")};base64,{Convert.ToBase64String(content)}");
        }
        string text;
        try
        {
            using var reader = new StreamReader(new MemoryStream(content), new UTF8Encoding(false, true), true);
            text = await reader.ReadToEndAsync(ct);
        }
        catch (DecoderFallbackException) { throw new InvalidOperationException("Не удалось прочитать текст. Сохраните файл в UTF-8."); }
        if (text.Contains('\0')) throw new InvalidOperationException("Это двоичный файл, а не текст.");
        if (text.Length > MaxTextCharacters) throw new InvalidOperationException("Файл содержит больше 12 000 символов. Прикрепите меньший фрагмент.");
        return new(name, text, null);
    }
}
