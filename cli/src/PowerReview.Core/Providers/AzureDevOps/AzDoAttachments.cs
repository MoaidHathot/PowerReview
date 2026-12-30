using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using PowerReview.Core.Models;

namespace PowerReview.Core.Providers.AzureDevOps;

public sealed partial class AzDoProvider
{
    private static string AttachmentPath(int prId, string name) => $"/pullrequests/{prId}/attachments/{Uri.EscapeDataString(name)}";

    /// <summary>Files attached to the pull request, newest first.</summary>
    public async Task<List<PullRequestAttachment>> GetAttachmentsAsync(int prId, CancellationToken ct = default)
    {
        var found = await GetAsync<JsonElement>($"/pullrequests/{prId}/attachments", ct: ct);
        return [.. (Field(found, "value") is { ValueKind: JsonValueKind.Array } items ? items.EnumerateArray().ToArray() : [])
            .Select(ReadAttachment).OrderByDescending(a => a.CreatedAt, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Attaches a file and returns its address. The name says what is in it, so a file that is already there is
    /// from an earlier attempt and gets used.
    /// </summary>
    public async Task<string> UploadAttachmentAsync(int prId, string name, byte[] data, CancellationToken ct = default)
    {
        using var content = new ByteArrayContent(data);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var response = await _http.PostAsync(BuildUrl(AttachmentPath(prId, name)), content, ct);
        if (response.IsSuccessStatusCode)
            return ReadAttachment(await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions, ct)).Url is { Length: > 0 } url ? url
                : throw new InvalidDataException("Azure DevOps didn't say where it put the file.");
        var reason = await response.Content.ReadAsStringAsync(ct);
        if ((int)response.StatusCode is 400 or 409 &&
            (await GetAttachmentsAsync(prId, ct)).FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { Url.Length: > 0 } same)
            return same.Url;
        throw new HttpRequestException($"Azure DevOps didn't take {name}: {Explain(reason) ?? $"HTTP {(int)response.StatusCode}"}", null, response.StatusCode);
    }

    public async Task<byte[]> DownloadAttachmentAsync(int prId, string name, int limit, CancellationToken ct = default)
    {
        using var response = await _http.GetAsync(BuildUrl(AttachmentPath(prId, name)), HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException($"{name} is too large to show here.");
        await response.Content.LoadIntoBufferAsync(limit, ct);
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    /// <summary>
    /// The pull request and the name behind an attachment's address, or nothing if it is something else or
    /// belongs to another organization. Nothing is ever requested from the address itself.
    /// </summary>
    public (int PullRequest, string Name)? FindAttachment(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || !Uri.TryCreate(_collection + "/", UriKind.Absolute, out var mine)) return null;
        var old = uri.Host.Equals(_org + ".visualstudio.com", StringComparison.OrdinalIgnoreCase) && mine.Host.Equals("dev.azure.com", StringComparison.OrdinalIgnoreCase);
        if (uri.Scheme != mine.Scheme || !old && (!uri.Authority.Equals(mine.Authority, StringComparison.OrdinalIgnoreCase) ||
            !uri.AbsolutePath.StartsWith(mine.AbsolutePath, StringComparison.OrdinalIgnoreCase))) return null;
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
        return parts is [.., "_apis", "git", "repositories", _, var kind, var number, "attachments", var name] &&
            kind.Equals("pullRequests", StringComparison.OrdinalIgnoreCase) && int.TryParse(number, out var pr) && pr > 0 && name is not ("." or "..") ? (pr, name) : null;
    }

    private static PullRequestAttachment ReadAttachment(JsonElement a) => new(Text(a, "displayName"), Text(a, "url"), Text(a, "createdDate"),
        Text(Field(a, "author"), "displayName"), Text(Field(a, "author"), "id"));

    private static string? Explain(string body)
    {
        try { return Text(JsonDocument.Parse(body).RootElement, "message") is { Length: > 0 } message ? message : null; }
        catch (JsonException) { return null; }
    }
}
