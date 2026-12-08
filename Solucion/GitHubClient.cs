using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Caching.Memory;

namespace GitHubMonitor;

public sealed class GitHubApiException(HttpStatusCode status, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
}

/// <summary>Cliente mínimo de la GitHub REST API. El token nunca sale del servidor.</summary>
public sealed class GitHubClient
{
    private readonly HttpClient _http;
    private readonly IMemoryCache _cache;
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(60);

    public int? RateRemaining { get; private set; }
    public int? RateLimit { get; private set; }

    public GitHubClient(HttpClient http, IMemoryCache cache, IConfiguration cfg)
    {
        _http = http;
        _cache = cache;
        _http.BaseAddress = new Uri("https://api.github.com/");
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("GitHubActivityMonitor/1.0");
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        _http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");

        var token = cfg["GitHub:Token"];
        if (string.IsNullOrWhiteSpace(token)) token = Environment.GetEnvironmentVariable("GITHUB_TOKEN");
        if (!string.IsNullOrWhiteSpace(token))
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HasToken = !string.IsNullOrWhiteSpace(token);
    }

    public bool HasToken { get; }

    public async Task<JsonNode> GetAsync(string path, CancellationToken ct = default)
    {
        if (_cache.TryGetValue(path, out JsonNode? hit) && hit is not null) return hit;

        using var resp = await _http.GetAsync(path, ct);
        if (resp.Headers.TryGetValues("X-RateLimit-Remaining", out var rem) && int.TryParse(rem.First(), out var r)) RateRemaining = r;
        if (resp.Headers.TryGetValues("X-RateLimit-Limit", out var lim) && int.TryParse(lim.First(), out var l)) RateLimit = l;

        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            var msg = JsonNode.Parse(body)?["message"]?.GetValue<string>() ?? resp.ReasonPhrase ?? "Error";
            throw new GitHubApiException(resp.StatusCode, msg);
        }
        var node = JsonNode.Parse(body)!;
        _cache.Set(path, node, Ttl);
        return node;
    }

    public static string Esc(string s) => Uri.EscapeDataString(s);
}
