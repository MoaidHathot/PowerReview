namespace PowerReview.Harness.Articles;

/// <summary>Plain text, Markdown and static page source. No checkout, agent or platform required.</summary>
public sealed class ArticleModule(HttpClient? web = null) : IReviewModule
{
    public string Name => "article";
    private const int Limit = 4_000_000;

    public async Task<Subject> CaptureAsync(ReviewTarget target, CancellationToken ct)
    {
        var address = target.Address;
        string content;
        if (Uri.TryCreate(address, UriKind.Absolute, out var uri) && !uri.IsFile)
        {
            if (web == null || uri.Scheme != "https") throw new ArgumentException("Expected a local article or an HTTPS URL.");
            using var response = await web.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(Limit, ct);
            content = await response.Content.ReadAsStringAsync(ct);
        }
        else
        {
            if (new FileInfo(address).Length > Limit) throw new InvalidDataException("Article exceeds 4 MB.");
            content = await File.ReadAllTextAsync(address, ct);
        }
        var captured = Capture(address, content);
        if (target.Snapshot != null && target.Snapshot != captured.Snapshot)
            throw new InvalidOperationException("Article changed since capture.");
        return captured;
    }

    public static Subject Capture(string resource, string content)
    {
        var version = ReviewJson.Hash(content);
        var lines = content.ReplaceLineEndings("\n").Split('\n');
        var parts = new List<ReviewPart>();
        var heading = "Introduction";
        int start = 0, size = 0;
        bool code = false;
        void Flush(int stop)
        {
            if (stop <= start) return;
            var text = string.Join('\n', lines[start..stop]);
            if (!string.IsNullOrWhiteSpace(text))
                parts.Add(new($"section{parts.Count + 1}", new(resource, start + 1, stop, "text"), text, Topic: heading));
            start = stop;
            size = 0;
        }
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.StartsWith("```", StringComparison.Ordinal)) code = !code;
            if (!code && line.StartsWith('#'))
            {
                Flush(i);
                heading = line.TrimStart('#', ' ');
            }
            if (size + line.Length > 6000) Flush(i);
            size += line.Length + 1;
        }
        Flush(lines.Length);
        return new(version, version, resource, "Check the argument, clarity, factual claims, citations and consistency across sections.",
            parts.ToArray(), [], new() { ["kind"] = "article" });
    }
}
