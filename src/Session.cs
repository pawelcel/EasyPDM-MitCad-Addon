using System.Net;
using static EasyPDM.MitCad.Texts;

namespace EasyPDM.MitCad;

static class Session
{
    const string Client = "EasyPDM for MitCad";

    // Signing in is approved in the browser, where the person is logged in to EasyPDM; this
    // program gets a token of its own and never sees the password.
    public static async Task<string> Login(string server, Action<string>? showCode = null, bool openBrowser = true)
    {
        server = Api.NormalizeServer(server);
        var api = new Api(server, null);
        var start = await api.Send(HttpMethod.Post, "/auth/device/start", new { client = Client }) ?? throw new UserException("no answer to the sign-in");
        var url = server + start["verificationPath"];
        showCode?.Invoke(start["userCode"]!.ToString());
        if (openBrowser) Browser.Open(url); else Console.WriteLine($"open in the browser: {url}");
        for (var deadline = DateTime.UtcNow.AddSeconds(start["expiresIn"]?.GetValue<int>() ?? 600); DateTime.UtcNow < deadline;)
        {
            await Task.Delay(2000);
            var (code, body) = await api.PostRaw("/auth/device/token", new { deviceCode = start["deviceCode"]!.ToString() });
            if (code == HttpStatusCode.Accepted) continue;
            if (code != HttpStatusCode.OK)
                throw new UserException(T("The sign-in was refused or has expired.", "Logowanie odrzucono albo wygasło.", "Die Anmeldung wurde abgelehnt oder ist abgelaufen."));
            Config.Change(c =>
            {
                c.Server = server;
                c.Token = body!["sessionToken"]!.ToString();
                c.DisplayName = body["displayName"]?.ToString() ?? body["username"]?.ToString();
            });
            return T($"Logged in to {server} as {Config.Load().DisplayName}.", $"Zalogowano do {server} jako {Config.Load().DisplayName}.", $"Bei {server} als {Config.Load().DisplayName} angemeldet.");
        }
        throw new UserException(T("The sign-in was not approved in time.", "Logowania nie zatwierdzono na czas.", "Die Anmeldung wurde nicht rechtzeitig bestätigt."));
    }

    public static async Task<string> Logout()
    {
        var c = Config.Load();
        if (c.Server is not null && c.Token is not null)
            try { await new Api(c.Server, c.Token).Send(HttpMethod.Post, "/auth/logout", null); } catch { /* signed out here anyway */ }
        Config.Change(x => { x.Token = null; x.DisplayName = null; });
        return T("Logged out.", "Wylogowano.", "Abgemeldet.");
    }
}
