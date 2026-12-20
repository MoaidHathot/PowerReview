using System.CommandLine;
using System.Text.Json;
using PowerReview.Core.Models;
using PowerReview.Core.Services;
using PowerReview.Core.Store;

namespace PowerReview.Cli.Commands;

internal static partial class CommandBuilder
{
    private static void AddWork(RootCommand root, ServiceFactory services)
    {
        var work = new Command("work", "Optional host-local coordination. Keys, scheduling and outcomes belong to callers.");
        root.Add(work);
        foreach (var action in new[] { "acquire", "heartbeat", "release", "complete", "status", "history", "evidence", "list" })
        {
            var url = PrUrlOption();
            var scope = new Option<string>("--scope") { Required = true };
            var key = new Option<string>("--key") { Required = action != "list" };
            var revision = new Option<string?>("--revision") { Description = "Pinned comparison ID (defaults to the current comparison)" };
            var evt = new Option<string?>("--event-key");
            var owner = new Option<string>("--owner") { Required = action is "acquire" or "heartbeat" or "release" or "complete" };
            var lease = new Option<string?>("--lease-id") { Required = action is "heartbeat" or "release" or "complete" };
            var ttl = new Option<int?>("--minutes");
            var retry = new Option<int?>("--retry-minutes");
            var result = new Option<bool>("--result-stdin") { Description = "Attach caller-defined JSON to a completion receipt" };
            var command = new Command(action, $"Work unit: {action}") { url, scope };
            if (action != "list") { command.Add(key); command.Add(revision); command.Add(evt); }
            if (owner.Required) command.Add(owner);
            if (lease.Required) command.Add(lease);
            if (action is "acquire" or "heartbeat") command.Add(ttl);
            if (action == "release") command.Add(retry);
            if (action == "complete") command.Add(result);
            command.SetAction(async (p, ct) =>
            {
                var store = new DiscoveryStore(services.Config);
                var pr = p.GetValue(url)!;
                var resource = ResolveSessionId(services, pr);
                var ns = p.GetValue(scope)!;
                if (action == "list") { CliOutput.WriteJson(store.ListWork(resource, ns)); return; }
                JsonElement? body = null;
                if (action == "complete" && p.GetValue(result))
                    body = JsonSerializer.Deserialize<JsonElement>(await CliOutput.Input.ReadToEndAsync(ct));
                using var gate = action is "acquire" or "complete" or "heartbeat" ? services.Store.AcquireLock(resource) : null;
                var session = services.Store.Load(resource);
                var current = session == null ? null : ReviewService.ComparisonId(session);
                var requested = p.GetValue(revision) ?? current ?? throw new ArgumentException("Open this review or supply a comparison ID.");
                var identity = new WorkIdentity(resource, ns, requested, p.GetValue(key)!, p.GetValue(evt));
                if (action == "history") { CliOutput.WriteJson(store.WorkHistory(identity)); return; }
                if (action == "evidence") { CliOutput.WriteJson(new { store.GetWork(identity).Receipt }); return; }
                if (action != "release" && requested != current)
                {
                    CliOutput.WriteJson(new WorkStatus(identity, "superseded", store.GetWork(identity).Attempt));
                    return;
                }
                var status = action == "status" ? store.GetWork(identity) : store.UpdateWork(identity, action, p.GetValue(owner)!,
                    lease.Required ? p.GetValue(lease) : null, action is "acquire" or "heartbeat" ? p.GetValue(ttl) ?? 60 : 60,
                    action == "release" ? p.GetValue(retry) ?? 0 : 0, body);
                CliOutput.WriteJson(status);
            });
            work.Add(command);
        }
    }
}
