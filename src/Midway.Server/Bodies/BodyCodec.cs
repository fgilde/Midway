using System.IO.Compression;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using Midway.Client;

namespace Midway.Server.Bodies;

/// <summary>Turns stored body bytes into something people can read.</summary>
public static class BodyCodec
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Inflates gzip, deflate and brotli; anything else, or a broken stream, comes back as it was.</summary>
    public static byte[] Decode(byte[] data, string? encoding, out bool decoded)
    {
        decoded = false;
        if (data.Length == 0 || string.IsNullOrWhiteSpace(encoding)) return data;

        try
        {
            using var input = new MemoryStream(data);
            using Stream? inflater = encoding.Trim().ToLowerInvariant() switch
            {
                "gzip" or "x-gzip" => new GZipStream(input, CompressionMode.Decompress),
                "deflate" => new ZLibStream(input, CompressionMode.Decompress),
                "br" => new BrotliStream(input, CompressionMode.Decompress),
                _ => null,
            };
            if (inflater is null) return data;

            using var output = new MemoryStream();
            inflater.CopyTo(output);
            decoded = true;
            return output.ToArray();
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            return data;
        }
    }

    /// <summary>The body as text when it is text, null when it is binary or empty.</summary>
    public static string? Text(byte[] data, string? encoding, bool truncated)
    {
        var plain = Decode(data, encoding, out _);
        return TryText(plain, truncated);
    }

    private static string? TryText(byte[] data, bool truncated)
    {
        if (data.Length == 0) return null;

        // A body cut at the storage limit may end in the middle of a character; drop that tail.
        for (var cut = 0; cut <= (truncated ? 3 : 0) && cut < data.Length; cut++)
        {
            try
            {
                var text = StrictUtf8.GetString(data, 0, data.Length - cut);
                return text.Contains('\0') ? null : text;
            }
            catch (DecoderFallbackException)
            {
            }
        }

        return null;
    }

    public static Body ToBody(byte[] stored, long size, bool truncated, string? contentType, string? encoding)
    {
        var body = new Body { Size = size, ContentType = contentType, Encoding = encoding, Truncated = truncated };
        if (stored.Length == 0) return body;

        var plain = Decode(stored, encoding, out var decoded);
        body.Decoded = decoded;
        body.Text = TryText(plain, truncated);
        if (body.Text is null) body.Base64 = Convert.ToBase64String(plain);
        if (!truncated) body.Parts = Multipart(plain, contentType);
        return body;
    }

    private static List<BodyPart>? Multipart(byte[] data, string? contentType)
    {
        if (contentType is null || !contentType.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase)) return null;
        if (!MediaTypeHeaderValue.TryParse(contentType, out var media)) return null;
        var boundary = HeaderUtilities.RemoveQuotes(media.Boundary).Value;
        if (string.IsNullOrEmpty(boundary)) return null;

        var parts = new List<BodyPart>();
        try
        {
            var reader = new MultipartReader(boundary, new MemoryStream(data)) { BodyLengthLimit = null };
            while (reader.ReadNextSectionAsync().GetAwaiter().GetResult() is { } section)
            {
                using var buffer = new MemoryStream();
                section.Body.CopyTo(buffer);
                var bytes = buffer.ToArray();
                ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition);
                var text = TryText(bytes, false);
                parts.Add(new BodyPart
                {
                    Name = HeaderUtilities.RemoveQuotes(disposition?.Name ?? default).Value,
                    FileName = HeaderUtilities.RemoveQuotes(disposition?.FileNameStar.HasValue == true ? disposition.FileNameStar : disposition?.FileName ?? default).Value,
                    ContentType = section.ContentType,
                    Size = bytes.Length,
                    Headers = section.Headers?.SelectMany(h => h.Value.Select(v => new[] { h.Key, v ?? "" })).ToList() ?? [],
                    Text = text,
                    Base64 = text is null ? Convert.ToBase64String(bytes) : null,
                });
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            return parts.Count > 0 ? parts : null;
        }

        return parts;
    }
}
