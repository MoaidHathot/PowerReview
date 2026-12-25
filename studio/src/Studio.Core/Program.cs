namespace PowerReviewer.Studio;

// The same typed operations used by the native message bridge, available to
// integration tests and local automation over stdin without a listening socket.
public static class Bridge
{
    public static async Task<string> DispatchAsync(StudioDesk desk, string message, CancellationToken ct = default)
    {
        int id = 0;
        try
        {
            using var doc = JsonDocument.Parse(message);
            id = doc.RootElement.GetProperty("id").GetInt32();
            var data = await desk.DispatchAsync(doc.RootElement.Required("method"), doc.RootElement.GetProperty("params"), ct);
            return ReviewJson.Write(new { id, data });
        }
        catch (Exception ex) { return ReviewJson.Write(new { id, error = ex.Message }); }
    }

    public static async Task Main(string[] args)
    {
        Console.InputEncoding = Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        SearchPath.Refresh();
        await using var desk = new StudioDesk(new(args.FirstOrDefault()));
        var tasks = new List<Task>();
        while (await Console.In.ReadLineAsync() is { } line)
        {
            tasks.RemoveAll(t => t.IsCompleted);
            string request = line;
            tasks.Add(Task.Run(async () => Console.WriteLine(await DispatchAsync(desk, request))));
        }
        await Task.WhenAll(tasks);
    }
}
