using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Mcc.GitHub;

/// <summary>A GitHub repository as <c>owner/name</c>.</summary>
public sealed partial record GitHubRepository(string Owner, string Name)
{
    public static bool TryParse(string? value, out GitHubRepository repository)
    {
        var match = RepositoryRegex().Match(value?.Trim() ?? "");
        repository = match.Success ? new GitHubRepository(match.Groups[1].Value, match.Groups[2].Value) : new GitHubRepository("", "");
        return match.Success;
    }

    public override string ToString() => $"{Owner}/{Name}";

    [GeneratedRegex(@"^([A-Za-z0-9](?:[A-Za-z0-9-]{0,38}))/([A-Za-z0-9._-]{1,100})$")]
    private static partial Regex RepositoryRegex();
}

/// <summary>One file to write, as raw bytes. Text is committed with LF line endings.</summary>
public sealed record RepositoryFile(string Path, byte[] Content);

/// <summary>
/// A change to propose as a pull request.
/// </summary>
/// <param name="Branch">The branch to commit to. Reused (force-updated) on later proposals, so one PR follows one subject.</param>
/// <param name="Files">Files to create or overwrite, by path from the repository root.</param>
/// <param name="ReplaceDirectory">
/// When set, files under this directory that aren't in <paramref name="Files"/> are deleted, as long as
/// <paramref name="IsManaged"/> says they belong to the content being replaced.
/// </param>
/// <param name="IsManaged">Given a path relative to <paramref name="ReplaceDirectory"/>, whether it may be deleted. Null: every file.</param>
public sealed record ProposedChange(
    string Branch,
    string CommitMessage,
    string Title,
    string Body,
    IReadOnlyList<RepositoryFile> Files,
    string? ReplaceDirectory = null,
    Func<string, bool>? IsManaged = null);

/// <summary>The pull request that carries a change, or <see cref="NoChanges"/> when the base branch already has it.</summary>
public sealed record ProposedPullRequest(int Number, string Url, bool Reused)
{
    public static readonly ProposedPullRequest NoChanges = new(0, "", false);

    public bool IsNoChanges => Number == 0;
}

/// <summary>
/// Proposes changes to a repository as pull requests, entirely through GitHub's REST API (no clone): one commit on
/// top of the base branch, on a branch MCC owns, with one PR per branch.
/// </summary>
public sealed class GitHubRepositoryWriter(HttpClient http, Uri apiUrl, string token)
{
    private const string FileMode = "100644";

    private const string PermissionHint = "check the token has Contents and Pull requests read & write on this repository";

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // Not ignoring nulls: deleting a file in a tree means sending "sha": null.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private readonly Uri _api = apiUrl.AbsoluteUri.EndsWith('/') ? apiUrl : new Uri(apiUrl.AbsoluteUri + "/");

    public static readonly Uri PublicApi = new("https://api.github.com/");

    /// <summary>The repository's default branch, e.g. <c>main</c>.</summary>
    public async Task<string> GetDefaultBranchAsync(GitHubRepository repo, CancellationToken ct = default)
    {
        var info = await SendAsync(HttpMethod.Get, $"repos/{Uri.EscapeDataString(repo.Owner)}/{Uri.EscapeDataString(repo.Name)}", null, ct);
        return info.GetProperty("default_branch").GetString()!;
    }

    public async Task<ProposedPullRequest> ProposeAsync(GitHubRepository repo, string baseBranch, ProposedChange change, CancellationToken ct = default)
    {
        var root = $"repos/{Uri.EscapeDataString(repo.Owner)}/{Uri.EscapeDataString(repo.Name)}";

        // 1. Where the base branch is.
        var baseRef = await SendAsync(HttpMethod.Get, $"{root}/git/ref/heads/{RefPath(baseBranch)}", null, ct);
        var baseSha = baseRef.GetProperty("object").GetProperty("sha").GetString()!;
        var baseCommit = await SendAsync(HttpMethod.Get, $"{root}/git/commits/{baseSha}", null, ct);
        var baseTree = baseCommit.GetProperty("tree").GetProperty("sha").GetString()!;

        // 2. The new tree: written files, plus deletions of files no longer in the replaced directory.
        var entries = new List<Dictionary<string, object?>>();
        var written = new HashSet<string>(StringComparer.Ordinal);
        var existingModes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (change.ReplaceDirectory is { } directory)
        {
            var prefix = directory.TrimEnd('/') + "/";
            var tree = await SendAsync(HttpMethod.Get, $"{root}/git/trees/{baseTree}?recursive=1", null, ct);
            if (tree.TryGetProperty("truncated", out var truncated) && truncated.GetBoolean())
            {
                throw new GitHubApiException(HttpStatusCode.UnprocessableEntity, $"{repo} is too large to list in one request; can't replace {directory}");
            }

            foreach (var item in tree.GetProperty("tree").EnumerateArray())
            {
                var path = item.GetProperty("path").GetString()!;
                if (item.GetProperty("type").GetString() == "blob" && path.StartsWith(prefix, StringComparison.Ordinal))
                {
                    existingModes[path] = item.GetProperty("mode").GetString()!;
                }
            }
        }

        foreach (var file in change.Files)
        {
            written.Add(file.Path);
            var mode = existingModes.GetValueOrDefault(file.Path, FileMode);
            var text = TryDecodeText(file.Content);
            if (text is not null)
            {
                entries.Add(new() { ["path"] = file.Path, ["mode"] = mode, ["type"] = "blob", ["content"] = text });
            }
            else
            {
                var blob = await SendAsync(HttpMethod.Post, $"{root}/git/blobs",
                    new { content = Convert.ToBase64String(file.Content), encoding = "base64" }, ct);
                entries.Add(new() { ["path"] = file.Path, ["mode"] = mode, ["type"] = "blob", ["sha"] = blob.GetProperty("sha").GetString() });
            }
        }

        if (change.ReplaceDirectory is { } replaced)
        {
            var prefix = replaced.TrimEnd('/') + "/";
            foreach (var (path, mode) in existingModes)
            {
                if (!written.Contains(path) && (change.IsManaged?.Invoke(path[prefix.Length..]) ?? true))
                {
                    entries.Add(new() { ["path"] = path, ["mode"] = mode, ["type"] = "blob", ["sha"] = null });
                }
            }
        }

        var newTree = (await SendAsync(HttpMethod.Post, $"{root}/git/trees", new { base_tree = baseTree, tree = entries }, ct))
            .GetProperty("sha").GetString()!;
        if (newTree == baseTree)
        {
            return ProposedPullRequest.NoChanges;
        }

        // 3. One commit on top of the base branch, on MCC's branch.
        var commit = await SendAsync(HttpMethod.Post, $"{root}/git/commits",
            new { message = change.CommitMessage, tree = newTree, parents = new[] { baseSha } }, ct);
        var commitSha = commit.GetProperty("sha").GetString()!;
        try
        {
            await SendAsync(HttpMethod.Post, $"{root}/git/refs", new { @ref = $"refs/heads/{change.Branch}", sha = commitSha }, ct);
        }
        catch (GitHubApiException ex) when (ex.Status == HttpStatusCode.UnprocessableEntity)
        {
            // The branch exists from an earlier proposal: point it at the new commit.
            await SendAsync(HttpMethod.Patch, $"{root}/git/refs/heads/{RefPath(change.Branch)}", new { sha = commitSha, force = true }, ct);
        }

        // 4. The pull request: the open one for this branch, or a new one.
        var open = await SendAsync(HttpMethod.Get,
            $"{root}/pulls?state=open&head={Uri.EscapeDataString($"{repo.Owner}:{change.Branch}")}&base={Uri.EscapeDataString(baseBranch)}", null, ct);
        if (open.ValueKind == JsonValueKind.Array && open.GetArrayLength() > 0)
        {
            var existing = open[0];
            return new ProposedPullRequest(existing.GetProperty("number").GetInt32(), existing.GetProperty("html_url").GetString()!, Reused: true);
        }

        var created = await SendAsync(HttpMethod.Post, $"{root}/pulls",
            new { title = change.Title, head = change.Branch, @base = baseBranch, body = change.Body }, ct);
        return new ProposedPullRequest(created.GetProperty("number").GetInt32(), created.GetProperty("html_url").GetString()!, Reused: false);
    }

    /// <summary>A branch name in a URL path: each segment escaped, slashes kept.</summary>
    private static string RefPath(string branch) => string.Join('/', branch.Split('/').Select(Uri.EscapeDataString));

    /// <summary>The file as LF-normalized text, or null if it's binary.</summary>
    private static string? TryDecodeText(byte[] content)
    {
        if (Array.IndexOf(content, (byte)0) >= 0)
        {
            return null;
        }

        try
        {
            var text = StrictUtf8.GetString(content);
            return (text.StartsWith('﻿') ? text[1..] : text).Replace("\r\n", "\n", StringComparison.Ordinal);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = GitHubRest.Request(method, new Uri(_api, path), token);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: Json);
        }

        using var response = await http.SendAsync(request, ct);
        await GitHubRest.EnsureSuccessAsync(response, PermissionHint, ct);
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
    }
}
