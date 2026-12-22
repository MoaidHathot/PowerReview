namespace PowerReview.Harness;

public static class ReferenceTools
{
    public static IEnumerable<ReviewTool> For(Subject subject)
    {
        var references = subject.References.ToDictionary(r => r.Name);
        yield return new("part_list", "Discover review parts beyond the overview. {offset?:0}. Returns up to 30 IDs and locations.", (input, _) =>
        {
            int first = input.TryGetProperty("offset", out var start) ? Math.Max(0, start.GetInt32()) : 0;
            var page = subject.Parts.Skip(first).Take(30).Select(p => new { p.Id, p.Location, p.Topic, p.Unavailable, p.Excluded });
            return Task.FromResult(new ToolResult("parts", ReviewJson.Write(new { total = subject.Parts.Length, page }), subject.Snapshot));
        });
        yield return new("part_read", "Read a review part by id. Input: {id}.", (input, _) =>
        {
            var id = input.Required("id");
            var part = subject.Parts.FirstOrDefault(p => p.Id == id && p.Unavailable == null)
                ?? throw new ArgumentException("Unknown or unavailable part.");
            return Task.FromResult(new ToolResult(id, ReviewJson.Write(part), subject.Snapshot));
        });
        yield return new("context_list", "List named context references. Input: {}.", (_, _) => Task.FromResult(
            new ToolResult("references", ReviewJson.Write(references.Keys), subject.Snapshot)));
        yield return new("context_read", "Read context by name. Input: {name, offset?} (zero-based character offset).", (input, _) =>
        {
            if (!references.TryGetValue(input.Required("name"), out var item)) throw new ArgumentException("Unknown reference.");
            var offset = input.TryGetProperty("offset", out var start) ? start.GetInt32() : 0;
            if (offset < 0 || offset > item.Content.Length) throw new ArgumentException("Invalid offset.");
            return Task.FromResult(new ToolResult(item.Source, item.Content[offset..], ReviewJson.Hash(item.Content), item.Private));
        });
        yield return new("context_search", "Find references containing literal text. Input: {query}.", (input, _) =>
        {
            var query = input.Required("query");
            var matches = references.Values.Where(r => r.Content.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            return Task.FromResult(new ToolResult("references", ReviewJson.Write(matches.Select(m => m.Name)), subject.Snapshot,
                matches.Any(m => m.Private)));
        });
    }
}
