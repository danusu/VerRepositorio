using System.Text.Json.Nodes;
using GitHubMonitor;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddMemoryCache();
builder.Services.AddHttpClient<GitHubClient>();
var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

// Convierte errores de GitHub en respuestas JSON legibles para la UI.
app.Use(async (ctx, next) =>
{
    try { await next(); }
    catch (GitHubApiException ex)
    {
        ctx.Response.StatusCode = (int)ex.Status;
        await ctx.Response.WriteAsJsonAsync(new { error = ex.Message });
    }
});

var api = app.MapGroup("/api");
var E = GitHubClient.Esc;

// Estado: ¿hay token?, límite de API restante.
api.MapGet("/status", (GitHubClient gh, IConfiguration cfg) => new
{
    hasToken = gh.HasToken,
    defaultOwner = cfg["GitHub:DefaultOwner"],
    rateRemaining = gh.RateRemaining,
    rateLimit = gh.RateLimit
});

// Repositorios: del usuario autenticado, o de un owner (usuario u organización).
api.MapGet("/repos", async (GitHubClient gh, string? owner) =>
{
    JsonNode data;
    if (string.IsNullOrWhiteSpace(owner))
        data = await gh.GetAsync("user/repos?per_page=100&sort=pushed&affiliation=owner,collaborator,organization_member");
    else
    {
        try { data = await gh.GetAsync($"users/{E(owner)}/repos?per_page=100&sort=pushed"); }
        catch (GitHubApiException) { data = await gh.GetAsync($"orgs/{E(owner)}/repos?per_page=100&sort=pushed"); }
    }
    return data.AsArray().Select(r => new
    {
        fullName = (string?)r!["full_name"],
        owner = (string?)r["owner"]?["login"],
        name = (string?)r["name"],
        isPrivate = (bool?)r["private"] ?? false,
        defaultBranch = (string?)r["default_branch"],
        pushedAt = (string?)r["pushed_at"],
        description = (string?)r["description"]
    });
});

// Ramas con último commit y commits aún no integrados en la rama por defecto.
api.MapGet("/repos/{owner}/{repo}/branches", async (GitHubClient gh, string owner, string repo) =>
{
    var repoInfo = await gh.GetAsync($"repos/{E(owner)}/{E(repo)}");
    var def = (string)repoInfo["default_branch"]!;
    var branches = (await gh.GetAsync($"repos/{E(owner)}/{E(repo)}/branches?per_page=100")).AsArray();

    using var gate = new SemaphoreSlim(5);
    var rows = await Task.WhenAll(branches.Select(async b =>
    {
        var name = (string)b!["name"]!;
        var sha = (string)b["commit"]!["sha"]!;
        await gate.WaitAsync();
        try
        {
            var commit = await gh.GetAsync($"repos/{E(owner)}/{E(repo)}/commits/{sha}");
            int? ahead = null, behind = null;
            if (name != def)
            {
                try
                {
                    var cmp = await gh.GetAsync($"repos/{E(owner)}/{E(repo)}/compare/{E(def)}...{E(name)}?per_page=1");
                    ahead = (int?)cmp["ahead_by"]; behind = (int?)cmp["behind_by"];
                }
                catch (GitHubApiException) { }
            }
            return new
            {
                name,
                isDefault = name == def,
                isProtected = (bool?)b["protected"] ?? false,
                sha,
                lastDate = (string?)commit["commit"]?["committer"]?["date"],
                lastAuthor = (string?)commit["commit"]?["author"]?["name"],
                lastMessage = ((string?)commit["commit"]?["message"])?.Split('\n')[0],
                ahead,
                behind
            };
        }
        finally { gate.Release(); }
    }));
    return new { defaultBranch = def, branches = rows.OrderByDescending(r => r.lastDate) };
});

// Historial de commits de una rama (paginado).
api.MapGet("/repos/{owner}/{repo}/commits", async (GitHubClient gh, string owner, string repo,
    string branch, int? page, string? author, string? since) =>
{
    var q = $"sha={E(branch)}&per_page=30&page={page ?? 1}";
    if (!string.IsNullOrWhiteSpace(author)) q += $"&author={E(author)}";
    if (!string.IsNullOrWhiteSpace(since)) q += $"&since={E(since)}";
    var data = await gh.GetAsync($"repos/{E(owner)}/{E(repo)}/commits?{q}");
    return data.AsArray().Select(c => new
    {
        sha = (string?)c!["sha"],
        date = (string?)c["commit"]?["author"]?["date"],
        author = (string?)c["commit"]?["author"]?["name"],
        login = (string?)c["author"]?["login"],
        email = (string?)c["commit"]?["author"]?["email"],
        message = (string?)c["commit"]?["message"],
        url = (string?)c["html_url"]
    });
});

// Detalle de un commit: archivos, estadísticas y PR asociados.
api.MapGet("/repos/{owner}/{repo}/commit/{sha}", async (GitHubClient gh, string owner, string repo, string sha) =>
{
    var c = await gh.GetAsync($"repos/{E(owner)}/{E(repo)}/commits/{E(sha)}");
    JsonArray? prs = null;
    try { prs = (await gh.GetAsync($"repos/{E(owner)}/{E(repo)}/commits/{E(sha)}/pulls")).AsArray(); } catch (GitHubApiException) { }
    return new
    {
        sha = (string?)c["sha"],
        message = (string?)c["commit"]?["message"],
        author = (string?)c["commit"]?["author"]?["name"],
        email = (string?)c["commit"]?["author"]?["email"],
        date = (string?)c["commit"]?["author"]?["date"],
        additions = (int?)c["stats"]?["additions"],
        deletions = (int?)c["stats"]?["deletions"],
        url = (string?)c["html_url"],
        files = c["files"]?.AsArray().Select(f => new
        {
            filename = (string?)f!["filename"],
            status = (string?)f["status"],
            additions = (int?)f["additions"],
            deletions = (int?)f["deletions"]
        }),
        pulls = prs?.Select(p => new { number = (int?)p!["number"], title = (string?)p["title"], url = (string?)p["html_url"], state = (string?)p["state"] })
    };
});

// Comparación entre dos ramas/commits.
api.MapGet("/repos/{owner}/{repo}/compare", async (GitHubClient gh, string owner, string repo, string @base, string head) =>
{
    var c = await gh.GetAsync($"repos/{E(owner)}/{E(repo)}/compare/{E(@base)}...{E(head)}");
    return new
    {
        status = (string?)c["status"],
        aheadBy = (int?)c["ahead_by"],
        behindBy = (int?)c["behind_by"],
        totalCommits = (int?)c["total_commits"],
        url = (string?)c["html_url"],
        commits = c["commits"]?.AsArray().Select(x => new
        {
            sha = (string?)x!["sha"],
            date = (string?)x["commit"]?["author"]?["date"],
            author = (string?)x["commit"]?["author"]?["name"],
            message = ((string?)x["commit"]?["message"])?.Split('\n')[0]
        }),
        files = c["files"]?.AsArray().Select(f => new
        {
            filename = (string?)f!["filename"],
            status = (string?)f["status"],
            additions = (int?)f["additions"],
            deletions = (int?)f["deletions"]
        })
    };
});

app.Run();
