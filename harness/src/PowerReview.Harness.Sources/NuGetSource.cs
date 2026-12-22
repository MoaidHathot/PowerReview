using System.IO.Compression;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;
using NuGet.Versioning;

namespace PowerReview.Harness.Sources;

/// <summary>Trusted feed selection; agents select exact versions and archive entries only.</summary>
public sealed record NuGetSettings(string[] Packages, string? Directory = null, string? ServiceIndex = null,
    bool Private = true, string[]? Roles = null);

public sealed class NuGetSource(NuGetSettings settings, HttpClient http) : IContextProvider
{
    private const int MaxBytes = 32 * 1024 * 1024;
    private readonly SemaphoreSlim _download = new(1);
    private readonly Dictionary<string, byte[]> _packages = new();

    public Task<IReadOnlyList<ReviewTool>> ToolsAsync(string runId, Subject subject, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ReviewTool>>([new("nuget_inspect",
            "Static package inspection. {package, version, entry?, type?, query?, offset?}. Omit entry for archive list. " +
            "Choose README, XML docs, source or lib/<tfm>/X.dll. For a DLL omit type to list types or give a fully qualified type to decompile. " +
            "query filters output lines; offset is zero-based lines. Allowed packages: " + string.Join(", ", settings.Packages),
            InspectAsync, Roles: settings.Roles)]);

    private async Task<byte[]> PackageAsync(string id, string version, CancellationToken ct)
    {
        var fileName = $"{id}.{version}.nupkg";
        await _download.WaitAsync(ct);
        try
        {
            if (_packages.TryGetValue(fileName, out var cached)) return cached;
            var root = settings.Directory ?? Environment.GetEnvironmentVariable("NUGET_PACKAGES") ??
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
            var path = Path.Combine(root, id, version, fileName);
            if (!File.Exists(path)) path = Path.Combine(root, fileName);
            byte[] bytes;
            if (File.Exists(path))
            {
                if (new FileInfo(path).Length > MaxBytes) throw new InvalidDataException("Package too large.");
                bytes = await File.ReadAllBytesAsync(path, ct);
            }
            else
            {
                if (settings.ServiceIndex == null) throw new FileNotFoundException("Package not cached and no feed configured.");
                var index = new Uri(settings.ServiceIndex);
                if (index.Scheme != "https") throw new ArgumentException("NuGet service index must use HTTPS.");
                using var service = await http.GetAsync(index, HttpCompletionOption.ResponseHeadersRead, ct);
                service.EnsureSuccessStatusCode();
                await service.Content.LoadIntoBufferAsync(1024 * 1024, ct);
                using var json = JsonDocument.Parse(await service.Content.ReadAsStreamAsync(ct));
                var baseAddress = json.RootElement.GetProperty("resources").EnumerateArray()
                    .First(r => r.GetProperty("@type").ValueEquals("PackageBaseAddress/3.0.0")).Required("@id");
                var package = new Uri($"{baseAddress.TrimEnd('/')}/{id}/{version}/{fileName}");
                if (package.Scheme != "https") throw new InvalidOperationException("Invalid NuGet base address.");
                using var response = await http.GetAsync(package, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                await response.Content.LoadIntoBufferAsync(MaxBytes, ct);
                bytes = await response.Content.ReadAsByteArrayAsync(ct);
            }
            if (_packages.Values.Sum(p => p.Length) + bytes.Length > 4 * MaxBytes)
                throw new ReviewLimitException("NuGet source memory budget exceeded.");
            return _packages[fileName] = bytes;
        }
        finally { _download.Release(); }
    }

    public async Task<ToolResult> InspectAsync(JsonElement input, CancellationToken ct)
    {
        var id = input.Required("package").ToLowerInvariant();
        if (!Regex.IsMatch(id, @"\A[a-z0-9_][a-z0-9_.-]{0,99}\z") || id.EndsWith('.') ||
            !settings.Packages.Contains(id, StringComparer.OrdinalIgnoreCase)) throw new ArgumentException("Package is not configured.");
        var parsed = NuGetVersion.Parse(input.Required("version"));
        var version = parsed.ToNormalizedString().ToLowerInvariant();
        var data = await PackageAsync(id, version, ct);
        var digest = Convert.ToHexStringLower(SHA256.HashData(data));
        using var archive = new ZipArchive(new MemoryStream(data, false), ZipArchiveMode.Read);
        var name = input.Optional("entry");
        string content;
        if (name == null) content = string.Join('\n', archive.Entries.Select(e => e.FullName));
        else
        {
            var entry = archive.GetEntry(name) ?? throw new ArgumentException("Archive entry not found.");
            if (entry.Length > MaxBytes) throw new InvalidDataException("Archive entry too large.");
            await using var stream = await entry.OpenAsync(ct);
            if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                using var buffer = new MemoryStream((int)entry.Length);
                await stream.CopyToAsync(buffer, ct);
                buffer.Position = 0;
                using var pe = new PEFile(name, buffer, PEStreamOptions.PrefetchEntireImage);
                var decompiler = new CSharpDecompiler(pe, new NoReferences(), new DecompilerSettings { ThrowOnAssemblyResolveErrors = false })
                { CancellationToken = ct };
                content = input.Optional("type") is { } type
                    ? decompiler.DecompileTypeAsString(new FullTypeName(type))
                    : string.Join('\n', decompiler.TypeSystem.MainModule.TypeDefinitions.Select(t => t.FullName));
            }
            else
            {
                if (Path.GetExtension(name).ToLowerInvariant() is not (".md" or ".txt" or ".cs" or ".xml" or ".nuspec" or ".fs" or ".vb"))
                    throw new ArgumentException("Select managed DLLs, source, metadata or documentation.");
                using var reader = new StreamReader(stream);
                content = await reader.ReadToEndAsync(ct);
            }
        }
        var query = input.Optional("query");
        var offset = input.TryGetProperty("offset", out var o) ? Math.Max(0, o.GetInt32()) : 0;
        var page = content.Split('\n').Where(l => query == null || l.Contains(query, StringComparison.OrdinalIgnoreCase)).Skip(offset).Take(300);
        return new($"nuget:{id}/{version}/{name}", string.Join('\n', page), digest, settings.Private);
    }

    // Decompile metadata only; never load package code or resolve adjacent assemblies from the host.
    private sealed class NoReferences : IAssemblyResolver
    {
        public MetadataFile? Resolve(IAssemblyReference reference) => null;
        public MetadataFile? ResolveModule(MetadataFile mainModule, string moduleName) => null;
        public Task<MetadataFile?> ResolveAsync(IAssemblyReference reference) => Task.FromResult<MetadataFile?>(null);
        public Task<MetadataFile?> ResolveModuleAsync(MetadataFile mainModule, string moduleName) => Task.FromResult<MetadataFile?>(null);
    }
}
