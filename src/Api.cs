using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using static EasyPDM.MitCad.Texts;

namespace EasyPDM.MitCad;

// The EasyPDM server's API (from EasyPDM-SolidCraft-Addon).
sealed class Api
{
    public const string SessionCookie = "pdm_session";
    readonly HttpClient _http;
    public string Base { get; }

    public Api(string server, string? token)
    {
        Base = server.TrimEnd('/') + "/api";
        _http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        if (token is not null)
            _http.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie}={token}");
    }

    // The address as people type it: the Log in box and --server take what is in the
    // address bar, which is often "192.168.1.10:5000" without the scheme. EasyPDM serves plain
    // HTTP unless a reverse proxy adds TLS, so a missing scheme means http. Anything that still
    // is not an absolute http(s) address is refused here, with a message, instead of reaching
    // HttpClient as a relative URI and failing there with an exception nobody can act on.
    public static string NormalizeServer(string server)
    {
        var s = server.Trim().TrimEnd('/');
        if (!s.Contains("://")) s = "http://" + s;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https") || uri.Host == "")
            throw new UserException(T($"\"{server.Trim()}\" is not a server address; give it like http://192.168.1.10:5000",
                $"„{server.Trim()}” nie jest adresem serwera; podaj go np. tak: http://192.168.1.10:5000",
                $"„{server.Trim()}“ ist keine Serveradresse; geben Sie sie so an: http://192.168.1.10:5000"));
        return s;
    }

    public static Api FromConfig()
    {
        var c = Config.Load();
        if (c.Server is null || c.Token is null) throw NotLoggedIn();
        return new Api(c.Server, c.Token);
    }

    static UserException NotLoggedIn() => new(T("Not logged in to EasyPDM, or the login has expired. Choose Log in.",
        "Brak logowania do EasyPDM albo logowanie wygasło. Wybierz Zaloguj.",
        "Nicht bei EasyPDM angemeldet, oder die Anmeldung ist abgelaufen. Wählen Sie Anmelden."));

    static async Task<HttpResponseMessage> Check(HttpResponseMessage r, string what)
    {
        if (r.IsSuccessStatusCode) return r;
        var body = await r.Content.ReadAsStringAsync();
        if (r.StatusCode == HttpStatusCode.Unauthorized)
            throw NotLoggedIn();
        throw new UserException($"{what}: {(int)r.StatusCode} {body.Trim()}");
    }

    public async Task<JsonNode?> Get(string path) =>
        JsonNode.Parse(await (await Check(await _http.GetAsync(Base + path), "GET " + path)).Content.ReadAsStringAsync());

    public async Task<(HttpStatusCode, JsonNode?)> GetRaw(string path)
    {
        var r = await _http.GetAsync(Base + path);
        var text = await r.Content.ReadAsStringAsync();
        // An error's text is not JSON ("Not logged in."): the status is the answer then.
        JsonNode? node = null;
        try { node = text.Length > 0 ? JsonNode.Parse(text) : null; } catch (JsonException) { }
        return (r.StatusCode, node);
    }

    public async Task<(HttpStatusCode, JsonNode?)> PostRaw(string path, object body)
    {
        var r = await _http.PostAsJsonAsync(Base + path, body);
        var text = await r.Content.ReadAsStringAsync();
        JsonNode? node = null;
        try { node = text.Length > 0 ? JsonNode.Parse(text) : null; } catch (JsonException) { }
        return (r.StatusCode, node);
    }

    public async Task<JsonNode?> Send(HttpMethod method, string path, object? body)
    {
        var req = new HttpRequestMessage(method, Base + path);
        if (body is not null) req.Content = JsonContent.Create(body);
        var text = await (await Check(await _http.SendAsync(req), $"{method} {path}")).Content.ReadAsStringAsync();
        return text.Length > 0 ? JsonNode.Parse(text) : null;
    }

    public async Task DownloadTo(string path, string target)
    {
        var r = await Check(await _http.GetAsync(Base + path, HttpCompletionOption.ResponseHeadersRead), "GET " + path);
        var temp = target + ".part";
        await using (var f = File.Create(temp))
            await r.Content.CopyToAsync(f);
        File.Move(temp, target, overwrite: true);
    }

    public async Task Upload(string path, string file, string fileName, IDictionary<string, string> fields)
    {
        using var form = new MultipartFormDataContent();
        foreach (var (k, v) in fields) form.Add(new StringContent(v), k);
        var content = new StreamContent(File.OpenRead(file));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(content, "file", fileName);
        await Check(await _http.PostAsync(Base + path, form), "upload " + fileName);
    }
}

// The transfer panel in the web app (TransferProgressEndpoints.cs): the whole list first, then
// each file's state, then finished. A side line of information: a failed call is ignored, and a
// server without the endpoint simply shows nothing.
sealed class Progress
{
    public static readonly Progress None = new(null);
    readonly Api? api;
    string? current;

    public Progress(Api? api) => this.api = api;

    async Task Send(HttpMethod method, string path, object body)
    {
        if (api is null) return;
        try { await api.Send(method, path, body); } catch { /* information only */ }
    }

    public Task Start(string kind, IEnumerable<(string Key, string Label)> entries, IEnumerable<(string Parent, string Child)>? edges = null) =>
        Send(HttpMethod.Put, "/progress", new
        {
            kind,
            entries = entries.Select(e => new { key = e.Key, label = e.Label }).ToArray(),
            edges = edges?.Select(e => new { parent = e.Parent, child = e.Child }).ToArray(),
        });

    public Task Mark(string key, string status)
    {
        current = status == "active" ? key : current == key ? null : current;
        return Send(HttpMethod.Patch, "/progress", new { key, status });
    }

    // The file that was going when the run broke off.
    public Task FailCurrent() => current is { } key ? Mark(key, "failed") : Task.CompletedTask;

    // The Cancel button of the web app's transfer panel, for the run this program started.
    public async Task<bool> Cancelled()
    {
        if (api is null) return false;
        try { return (await api.GetRaw("/progress/cancelled")).Item2?["cancelled"]?.GetValue<int>() == 1; }
        catch { return false; }   // the panel is information: a failed question stops nothing
    }

    public Task Finish() => Send(HttpMethod.Post, "/progress/finish", new { });
}
