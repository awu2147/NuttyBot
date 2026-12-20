namespace NuttyBot;

internal sealed record ImageAttachmentSource(string Url, string FileName, int Size, string? ContentType = null)
{
    public bool IsImage => ContentType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true ||
        Path.GetExtension(FileName).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif";
}

internal sealed class ImageAttachmentException(string message) : Exception(message);

internal sealed class ImageAttachmentClient : IDisposable
{
    public const int MaxImages = 2;
    public const int MaxBytes = 8 * 1024 * 1024;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public ImageAttachmentClient(HttpClient? http = null)
    {
        _ownsHttp = http is null;
        // Attachment requests must not follow redirects or carry the OpenAI key.
        _http = http ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
    }

    public async Task<IReadOnlyList<ChatImageInput>> ReadAsync(IReadOnlyList<ImageAttachmentSource> sources, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        try { return await ReadCoreAsync(sources, deadline.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new ImageAttachmentException("Downloading the image took too long. Upload it again and retry."); }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        { throw new ImageAttachmentException("I couldn't download that Discord attachment. Upload it again and retry."); }
    }

    private async Task<IReadOnlyList<ChatImageInput>> ReadCoreAsync(IReadOnlyList<ImageAttachmentSource> sources, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (sources.Count > MaxImages) throw new ImageAttachmentException("Attach at most two images per request.");
        foreach (var source in sources)
        {
            if (Path.GetExtension(source.FileName).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".webp"))
                throw new ImageAttachmentException("Please attach a PNG, JPEG or WebP image. GIF inputs aren't supported yet.");
            if (source.Size is <= 0 or > MaxBytes)
                throw new ImageAttachmentException("Each attached image must be under 8 MiB.");
            if (!Uri.TryCreate(source.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Port != 443 ||
                uri.UserInfo.Length != 0 || uri.Host is not ("cdn.discordapp.com" or "media.discordapp.net") ||
                !uri.AbsolutePath.StartsWith("/attachments/", StringComparison.Ordinal))
                throw new ImageAttachmentException("Please upload the image directly to Discord as an attachment.");
        }
        var images = new List<ChatImageInput>();
        foreach (var source in sources)
        {
            using var response = await _http.GetAsync(source.Url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
                throw new ImageAttachmentException("I couldn't download that Discord attachment. Upload it again and retry.");
            if (response.Content.Headers.ContentLength > MaxBytes)
                throw new ImageAttachmentException("Each attached image must be under 8 MiB.");
            using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var bytes = new MemoryStream();
            byte[] buffer = new byte[81920];
            int count;
            while ((count = await stream.ReadAsync(buffer, ct)) > 0)
            {
                if (bytes.Length + count > MaxBytes)
                    throw new ImageAttachmentException("Each attached image must be under 8 MiB.");
                bytes.Write(buffer, 0, count);
            }
            byte[] data = bytes.ToArray();
            string? type = DetectMediaType(data);
            if (type is null) throw new ImageAttachmentException("That attachment isn't a supported PNG, JPEG or WebP image.");
            images.Add(new ChatImageInput(type, data));
        }
        return images;
    }

    private static string? DetectMediaType(byte[] data)
    {
        if (data.Length >= 8 && data.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return "image/png";
        if (data.Length >= 3 && data[0] == 255 && data[1] == 216 && data[2] == 255) return "image/jpeg";
        if (data.Length >= 12 && data.AsSpan(0, 4).SequenceEqual("RIFF"u8) && data.AsSpan(8, 4).SequenceEqual("WEBP"u8)) return "image/webp";
        return null;
    }

    public void Dispose() { if (_ownsHttp) _http.Dispose(); }
}
