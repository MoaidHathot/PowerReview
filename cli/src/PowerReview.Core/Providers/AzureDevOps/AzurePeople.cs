using System.Buffers.Binary;
using System.Net;

namespace PowerReview.Core.Providers.AzureDevOps;

public sealed partial class AzDoProvider
{
    /// <summary>The 44px profile photo of a known author or reviewer, or null when they have none.</summary>
    public async Task<byte[]?> PhotoAsync(string personId, CancellationToken ct)
    {
        if (!Guid.TryParse(personId, out var id)) return null;
        using var response = await _http.GetAsync($"{_collection}/_api/_common/identityImage?id={id}", HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(1_000_000, ct);
        var image = await response.Content.ReadAsByteArrayAsync(ct);
        // An expired sign-in answers 200 with an HTML page. That says nothing
        // about whether this person has a photo.
        if (ImageType(image) == null) throw new InvalidDataException("Azure DevOps did not return an image.");
        return IsPortrait(image) ? image : null;
    }

    public static string? ImageType(ReadOnlySpan<byte> image) =>
        image.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47]) ? "image/png" :
        image.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? "image/jpeg" :
        image.StartsWith("GIF8"u8) ? "image/gif" : null;

    // Azure draws a flat tile with initials for people without a photo. Such a
    // tile compresses to well under one byte per pixel; a photograph cannot.
    internal static bool IsPortrait(ReadOnlySpan<byte> image)
    {
        if (ImageType(image) != "image/png" || image.Length < 24) return true;
        long pixels = (long)BinaryPrimitives.ReadUInt32BigEndian(image[16..]) * BinaryPrimitives.ReadUInt32BigEndian(image[20..]);
        return pixels > 0 && image.Length > pixels * 1.2;
    }
}
