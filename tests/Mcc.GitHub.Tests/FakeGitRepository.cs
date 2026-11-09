using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Mcc.GitHub.Tests;

/// <summary>
/// An in-memory repository behind the GitHub git data and pulls endpoints: refs, commits, trees, blobs, and pull
/// requests. Trees are content-addressed like git's, so writing the same files twice gives the same tree.
/// </summary>
internal sealed class FakeGitRepository : HttpMessageHandler
{
    public const string Owner = "octo";
    public const string Name = "tools-repo";

    private readonly Dictionary<string, Dictionary<string, (string Mode, string Blob)>> _trees = [];
    private readonly Dictionary<string, (string Tree, string[] Parents, string Message)> _commits = [];
    private readonly Dictionary<string, byte[]> _blobs = [];

    public Dictionary<string, string> Refs { get; } = [];

    public List<(int Number, string Head, string Base, string Title, string Body)> Pulls { get; } = [];

    public List<(string Method, string Path)> Calls { get; } = [];

    public string DefaultBranch { get; set; } = "main";

    /// <summary>Make requests whose path contains a key fail with that status.</summary>
    public Dictionary<string, HttpStatusCode> Failures { get; } = [];

    public FakeGitRepository(IReadOnlyDictionary<string, string> mainFiles)
    {
        var tree = mainFiles.ToDictionary(f => f.Key, f => ("100644", PutBlob(Encoding.UTF8.GetBytes(f.Value))), StringComparer.Ordinal);
        Refs["main"] = PutCommit(PutTree(tree), [], "initial");
    }

    /// <summary>The files on a branch, as text.</summary>
    public Dictionary<string, string> Files(string branch) =>
        _trees[_commits[Refs[branch]].Tree].ToDictionary(e => e.Key, e => Encoding.UTF8.GetString(_blobs[e.Value.Blob]), StringComparer.Ordinal);

    public byte[] FileBytes(string branch, string path) => _blobs[_trees[_commits[Refs[branch]].Tree][path].Blob];

    public string Mode(string branch, string path) => _trees[_commits[Refs[branch]].Tree][path].Mode;

    public (string[] Parents, string Message) Commit(string branch) => (_commits[Refs[branch]].Parents, _commits[Refs[branch]].Message);

    public void SetMode(string branch, string path, string mode)
    {
        var commit = _commits[Refs[branch]];
        var tree = new Dictionary<string, (string Mode, string Blob)>(_trees[commit.Tree], StringComparer.Ordinal);
        tree[path] = (mode, tree[path].Blob);
        Refs[branch] = PutCommit(PutTree(tree), [Refs[branch]], "chmod");
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var prefix = $"/repos/{Owner}/{Name}/";
        var path = request.RequestUri!.AbsolutePath;
        Calls.Add((request.Method.Method, path));
        foreach (var (part, status) in Failures)
        {
            if (path.Contains(part, StringComparison.Ordinal))
            {
                return Json(status, new { message = $"simulated {(int)status}" });
            }
        }

        if (request.Method == HttpMethod.Get && path == prefix.TrimEnd('/'))
        {
            return Json(HttpStatusCode.OK, new { full_name = $"{Owner}/{Name}", default_branch = DefaultBranch });
        }

        if (!path.StartsWith(prefix, StringComparison.Ordinal))
        {
            return Json(HttpStatusCode.NotFound, new { message = "Not Found" });
        }

        var route = Uri.UnescapeDataString(path[prefix.Length..]);
        var body = request.Content is null ? default : JsonDocument.Parse(await request.Content.ReadAsStringAsync(cancellationToken)).RootElement;
        var method = request.Method.Method;

        if (method == "GET" && route.StartsWith("git/ref/heads/", StringComparison.Ordinal))
        {
            var branch = route["git/ref/heads/".Length..];
            return Refs.TryGetValue(branch, out var sha)
                ? Json(HttpStatusCode.OK, new { @ref = $"refs/heads/{branch}", @object = new { sha } })
                : Json(HttpStatusCode.NotFound, new { message = "Not Found" });
        }

        if (method == "GET" && route.StartsWith("git/commits/", StringComparison.Ordinal))
        {
            var commit = _commits[route["git/commits/".Length..]];
            return Json(HttpStatusCode.OK, new { tree = new { sha = commit.Tree } });
        }

        if (method == "GET" && route.StartsWith("git/trees/", StringComparison.Ordinal))
        {
            var tree = _trees[route["git/trees/".Length..]];
            return Json(HttpStatusCode.OK, new
            {
                truncated = false,
                tree = tree.Select(e => new { path = e.Key, mode = e.Value.Mode, type = "blob", sha = e.Value.Blob }),
            });
        }

        if (method == "POST" && route == "git/blobs")
        {
            Assert.Equal("base64", body.GetProperty("encoding").GetString());
            return Json(HttpStatusCode.Created, new { sha = PutBlob(Convert.FromBase64String(body.GetProperty("content").GetString()!)) });
        }

        if (method == "POST" && route == "git/trees")
        {
            var tree = new Dictionary<string, (string Mode, string Blob)>(_trees[body.GetProperty("base_tree").GetString()!], StringComparer.Ordinal);
            foreach (var entry in body.GetProperty("tree").EnumerateArray())
            {
                var entryPath = entry.GetProperty("path").GetString()!;
                var mode = entry.GetProperty("mode").GetString()!;
                if (entry.TryGetProperty("content", out var content))
                {
                    tree[entryPath] = (mode, PutBlob(Encoding.UTF8.GetBytes(content.GetString()!)));
                }
                else if (entry.GetProperty("sha").ValueKind == JsonValueKind.Null)
                {
                    tree.Remove(entryPath);
                }
                else
                {
                    tree[entryPath] = (mode, entry.GetProperty("sha").GetString()!);
                }
            }

            return Json(HttpStatusCode.Created, new { sha = PutTree(tree) });
        }

        if (method == "POST" && route == "git/commits")
        {
            var parents = body.GetProperty("parents").EnumerateArray().Select(p => p.GetString()!).ToArray();
            return Json(HttpStatusCode.Created, new { sha = PutCommit(body.GetProperty("tree").GetString()!, parents, body.GetProperty("message").GetString()!) });
        }

        if (method == "POST" && route == "git/refs")
        {
            var branch = body.GetProperty("ref").GetString()!["refs/heads/".Length..];
            if (Refs.ContainsKey(branch))
            {
                return Json(HttpStatusCode.UnprocessableEntity, new { message = "Reference already exists" });
            }

            Refs[branch] = body.GetProperty("sha").GetString()!;
            return Json(HttpStatusCode.Created, new { @ref = $"refs/heads/{branch}" });
        }

        if (method == "PATCH" && route.StartsWith("git/refs/heads/", StringComparison.Ordinal))
        {
            Assert.True(body.GetProperty("force").GetBoolean());
            Refs[route["git/refs/heads/".Length..]] = body.GetProperty("sha").GetString()!;
            return Json(HttpStatusCode.OK, new { });
        }

        if (method == "GET" && route == "pulls")
        {
            var head = Query(request.RequestUri, "head")!;
            var open = Pulls.Where(p => $"{Owner}:{p.Head}" == head).Select(p => new { number = p.Number, html_url = Url(p.Number) });
            return Json(HttpStatusCode.OK, open);
        }

        if (method == "POST" && route == "pulls")
        {
            var number = Pulls.Count + 1;
            Pulls.Add((number, body.GetProperty("head").GetString()!, body.GetProperty("base").GetString()!,
                body.GetProperty("title").GetString()!, body.GetProperty("body").GetString()!));
            return Json(HttpStatusCode.Created, new { number, html_url = Url(number) });
        }

        return Json(HttpStatusCode.NotFound, new { message = $"fake has no route for {method} {route}" });
    }

    private static string Url(int number) => $"https://github.com/{Owner}/{Name}/pull/{number}";

    private string PutBlob(byte[] content)
    {
        var sha = Sha(content);
        _blobs[sha] = content;
        return sha;
    }

    private string PutTree(Dictionary<string, (string Mode, string Blob)> tree)
    {
        var sha = Sha(Encoding.UTF8.GetBytes(string.Join('\n', tree.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => $"{e.Value.Mode} {e.Key} {e.Value.Blob}"))));
        _trees[sha] = tree;
        return sha;
    }

    private string PutCommit(string tree, string[] parents, string message)
    {
        var sha = Sha(Encoding.UTF8.GetBytes($"{tree}|{string.Join(',', parents)}|{message}|{_commits.Count}"));
        _commits[sha] = (tree, parents, message);
        return sha;
    }

    private static string Sha(byte[] data) => Convert.ToHexStringLower(SHA1.HashData(data));

    private static HttpResponseMessage Json(HttpStatusCode status, object body) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    private static string? Query(Uri uri, string key) =>
        uri.Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).FirstOrDefault(p => p[0] == key) is { Length: 2 } kv
            ? Uri.UnescapeDataString(kv[1])
            : null;
}
