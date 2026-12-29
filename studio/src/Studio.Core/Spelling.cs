using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;

namespace PowerReviewer.Studio;

/// <param name="Repeated">The word is right, but it is there twice.</param>
/// <param name="Suggestions">What it was probably meant to be, the best guess first.</param>
public sealed record Misspelling(int Start, int Length, bool Repeated, string[] Suggestions);

/// <summary>Finds typos in what people write about code, with the checkers Windows has for its installed languages.
/// Nothing leaves this computer. What looks like code isn't prose, so it is never questioned.</summary>
public static partial class Spelling
{
    [GeneratedRegex("""
        ```.*?(?:```|\z) | ~~~.*?(?:~~~|\z)         # blocks of code
        | `[^`\n]*`                                 # code in a sentence
        | @<[^>\n]*> | @\[[^\]\n]*\]                # people
        | </?[A-Za-z][^<>\n]*> | &\w+;              # HTML
        | \]\([^)\n]*\)                             # where a link leads
        | \b(?:https?://|www\.)\S+
        | [\w-]+(?:[./\\:@]+[\w-]+)+(?:\(\))?       # Checkout.cs, src/Orders, System.Text, and/or
        | \w+\(\)                                   # Load()
        | (?<!\S)--?\w[\w-]*                        # --no-build
        | \#\d+
        """, RegexOptions.Singleline | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Code();
    // GetBlobsAsync, _count, HTTP and x64 are names, whatever a dictionary says.
    [GeneratedRegex(@"\d|_|\p{Ll}\p{Lu}|\p{Lu}{2}|^\p{Lu}+s?$")]
    private static partial Regex Named();

    // A capital in the middle of a sentence is somebody's or something's name.
    private static bool IsName(string text, int start, string word)
    {
        if (Named().IsMatch(word)) return true;
        if (!char.IsUpper(word[0])) return false;
        var before = text.AsSpan(0, start).TrimEnd(" \t*_\"'(“‘>");
        return before.Length > 0 && !".!?:;\n\r-•#".Contains(before[^1]);
    }

    // What developers write every day and the dictionaries of Windows don't know.
    private static readonly HashSet<string> Trade = new(("allowlist api apis appender arg args arity assembler authn authz autoscale awaitable backoff boolean booleans builtin " +
        "builtins callsite callsites changelog cherrypick codegen codepath codepaths combobox compat concat concurrency config configs const cron csproj ctor ctors cts debuggable denylist deref " +
        "deserialize deserialized deserializer deserialization devs denormalize diff diffs dll dlls dns enum enums enumerables eof eol etag etags etcd eventhub falsy fallthrough filename filenames filepath func funcs " +
        "gitignore globals grpc gui guid guids gzip hashable hashcode hashset heapify href iface impl impls inlined inlining init ints ioc iterable iterables json jsonc jwt keyspace kube kubernetes kusto lexer lgtm linq linter linux " +
        "lockfile lodash lru lsp macos memcpy memoization memoize memoized memoizes middleware middlewares millis mixin mixins monorepo mutex mutexes namespace namespaces nit nits noop npm nuget nullable nullables nullness oauth oom openapi opentelemetry " +
        "overallocate overfetch param params parens perf performant polyfill polyfills postgres powershell preallocate preallocated prod protobuf pubsub pwsh queryable querystring quickfix readonly realloc redis refactor refactored refactoring refactorings refcount regex regexes " +
        "regexp repo repos repro repros retryable roslyn rowset sdk sdks semver serializer sharding sln src stacktrace stacktraces stdout stderr stdin stringify stringified stringly struct structs sudo symlink symlinks syscall syscalls threadpool trie tuple tuples typecheck " +
        "typesafe typings ui uint unawaited uncached unescape unicode unix unmarshal unminified unref unserializable upsert upserts uri uris url urls utc utf util utils uuid uuids vararg varargs vnet vnets vtable websocket websockets " +
        "winforms worktree worktrees wpf xaml xunit yaml yml zlib").Split(' '), StringComparer.OrdinalIgnoreCase);

    private static readonly Lock Gate = new();
    private static ISpellCheckerFactory? _factory;
    private static string[]? _installed;
    private static readonly Dictionary<string, ISpellChecker?> Checkers = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string[]> Known = [];

    /// <summary>The languages Windows can check here. Empty without Windows.</summary>
    public static string[] Languages => OperatingSystem.IsWindows() ? WindowsLanguages() : [];

    [SupportedOSPlatform("windows")]
    private static string[] WindowsLanguages() { lock (Gate) return Installed(); }

    /// <summary>The languages to check in: the chosen ones, or the language of Windows and one for each other writing system.</summary>
    public static string[] Active(string[]? chosen)
    {
        var installed = Languages;
        if (chosen is { Length: > 0 } && installed.Intersect(chosen, StringComparer.OrdinalIgnoreCase).ToArray() is { Length: > 0 } known) return known;
        string? Best(string tag) => installed.FirstOrDefault(l => l.Equals(tag, StringComparison.OrdinalIgnoreCase)) ??
            installed.Where(l => l.Split('-')[0].Equals(tag.Split('-')[0], StringComparison.OrdinalIgnoreCase)).OrderBy(l => l != "en-US" && l != "en-GB").FirstOrDefault();
        var first = Best(CultureInfo.CurrentUICulture.Name) ?? Best("en-US") ?? installed.FirstOrDefault();
        // Reviews are in English more often than Windows is.
        return new[] { first, Best("en-US") }.Concat(installed.Where(l => ScriptOf(l) != 'L')).OfType<string>()
            .DistinctBy(l => ScriptOf(l) == 'L' ? l.Split('-')[0] : ScriptOf(l).ToString()).ToArray();
    }

    private static char ScriptOf(string language) => language.Split('-')[0].ToLowerInvariant() switch
    {
        "he" or "yi" => 'H', "ar" or "fa" or "ur" => 'A', "ru" or "uk" or "be" or "bg" or "mk" or "sr" => 'C', "el" => 'G',
        "zh" or "ja" or "ko" => 'E', "hi" or "mr" or "ne" => 'D', _ => 'L'
    };
    private static char ScriptOf(char c) => c switch
    {
        >= '\u0590' and <= '\u05ff' => 'H', >= '\u0600' and <= '\u06ff' => 'A', >= '\u0400' and <= '\u04ff' => 'C', >= '\u0370' and <= '\u03ff' => 'G',
        >= '\u0900' and <= '\u097f' => 'D', >= '\u3040' => 'E', _ => 'L'
    };

    public static Misspelling[] Check(string text, string[]? languages, IReadOnlySet<string> words)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(text) || text.Length > 40000) return [];
        var active = Active(languages);
        if (active.Length == 0) return [];
        // A digit in place of every hidden character keeps the positions. It also keeps "the `x` the" from looking like a repeated word.
        var prose = Code().Replace(text, m => new string('0', m.Length));
        lock (Gate) return Find(prose, active, words);
    }

    [SupportedOSPlatform("windows")]
    private static Misspelling[] Find(string prose, string[] chosen, IReadOnlySet<string> words)
    {
        string[] active = [.. chosen.Where(language => Checker(language) != null)];
        var found = new Dictionary<(int, int), Misspelling>();
        foreach (var language in active)
        {
            var script = ScriptOf(language);
            foreach (var (start, length, action) in Errors(language, prose))
            {
                var word = prose.Substring(start, length);
                if (found.ContainsKey((start, length)) || word.Length < 2 || ScriptOf(word[0]) != script) continue;
                if (action == Delete) { found.Add((start, length), new(start, length, true, [])); continue; }
                if (IsName(prose, start, word) || Trade.Contains(word) || words.Contains(word)) continue;
                // Another language may know it. A word is wrong only if it is wrong in all of them.
                if (active.Any(other => other != language && ScriptOf(other) == script && !Errors(other, word).Any())) continue;
                found.Add((start, length), new(start, length, false, Suggest(word, active.Where(l => ScriptOf(l) == script))));
            }
        }
        return [.. found.Values.OrderBy(m => m.Start)];
    }

    [SupportedOSPlatform("windows")]
    private static string[] Suggest(string word, IEnumerable<string> among)
    {
        var languages = among.ToArray();
        var key = string.Join(' ', languages.Append(word));
        if (Known.TryGetValue(key, out var known)) return known;
        var result = new List<string>();
        foreach (var language in languages)
        {
            Checker(language)!.Suggest(word, out var list);
            var one = new string[1];
            while (result.Count < 6 && list.Next(1, one, 0) == 0) if (!result.Contains(one[0])) result.Add(one[0]);
        }
        if (Known.Count > 2000) Known.Clear();
        return Known[key] = [.. result];
    }

    private const int Delete = 3;

    [SupportedOSPlatform("windows")]
    private static List<(int Start, int Length, int Action)> Errors(string language, string text)
    {
        var result = new List<(int, int, int)>();
        Checker(language)!.Check(text, out var errors);
        while (errors.Next(out var error) == 0)
        {
            error.StartIndex(out var start);
            error.Length(out var length);
            error.CorrectiveAction(out var action);
            if (start + length <= text.Length) result.Add(((int)start, (int)length, action));
        }
        return result;
    }

    // Asking Windows takes a moment, so it happens once. Its languages only change when somebody installs one.
    [SupportedOSPlatform("windows")]
    private static string[] Installed()
    {
        if (_installed != null) return _installed;
        var found = new List<string>();
        try
        {
            _factory = (ISpellCheckerFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(new("7AB36653-1796-484B-BDFA-E74F1DB7C1DC"), throwOnError: true)!)!;
            _factory.SupportedLanguages(out var languages);
            var one = new string[1];
            while (languages.Next(1, one, 0) == 0) found.Add(one[0]);
        }
        // Some editions of Windows come without it. Writing works all the same.
        catch (Exception e) when (e is COMException or InvalidCastException or TypeLoadException or FileNotFoundException) { }
        return _installed = [.. found.Order(StringComparer.OrdinalIgnoreCase)];
    }

    // Each dictionary takes time to load, so only those in use are. One that doesn't load doesn't take the others along.
    [SupportedOSPlatform("windows")]
    private static ISpellChecker? Checker(string language)
    {
        if (Checkers.TryGetValue(language, out var checker)) return checker;
        try { _factory!.CreateSpellChecker(language, out checker); }
        catch (Exception e) when (e is COMException or ArgumentException) { checker = null; }
        return Checkers[language] = checker;
    }

    // spellcheck.h. Only what is called here: the methods before it have to be listed, those after it don't.
    [ComImport, Guid("8E018A9D-2415-4677-BF08-794EA61F94BB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellCheckerFactory
    {
        void SupportedLanguages(out IEnumString value);
        void IsSupported([MarshalAs(UnmanagedType.LPWStr)] string language, [MarshalAs(UnmanagedType.Bool)] out bool value);
        void CreateSpellChecker([MarshalAs(UnmanagedType.LPWStr)] string language, out ISpellChecker value);
    }
    [ComImport, Guid("B6FD0B71-E2BC-4653-8D05-F197E412770B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellChecker
    {
        void LanguageTag([MarshalAs(UnmanagedType.LPWStr)] out string value);
        void Check([MarshalAs(UnmanagedType.LPWStr)] string text, out IEnumSpellingError value);
        void Suggest([MarshalAs(UnmanagedType.LPWStr)] string word, out IEnumString value);
    }
    [ComImport, Guid("803E3BD4-2828-4410-8290-418D1D73C762"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumSpellingError
    {
        [PreserveSig] int Next(out ISpellingError value);
    }
    [ComImport, Guid("B7C82D61-FBE8-4B47-9B27-6C0D2E0DE0A3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellingError
    {
        void StartIndex(out uint value);
        void Length(out uint value);
        void CorrectiveAction(out int value);
    }
}
