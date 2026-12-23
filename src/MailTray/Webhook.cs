using System.Text.Json;

namespace MailTray;

/// <summary>
/// Envoie les compteurs à une adresse choisie dans les paramètres (par exemple un webhook Home Assistant),
/// en POST JSON, à chaque changement et au moins toutes les 5 minutes. Rien n'est envoyé si l'adresse est vide.
/// </summary>
internal sealed class Webhook
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly TimeSpan Heartbeat = TimeSpan.FromMinutes(5);

    private string _lastBody = "";
    private DateTime _lastSent = DateTime.MinValue;
    private volatile bool _busy;
    private DateTime _failedAt = DateTime.MinValue;

    public string Status { get; private set; } = "désactivé";

    public void Publish(string url, IReadOnlyList<AccountWatcher> watchers)
    {
        url = url.Trim();
        if (url == "") { Status = "désactivé"; _lastBody = ""; return; }
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            Status = "adresse invalide";
            return;
        }

        watchers = watchers.Where(w => w.Cfg.DansWebhook).ToList();

        var payload = new
        {
            source = "mailtray",
            machine = Environment.MachineName,
            mails = watchers.Sum(w => w.MailCount),
            chat = watchers.Sum(w => w.ChatCount),
            connecte = watchers.Count > 0 && watchers.Any(w => !w.Disconnected),
            comptes = watchers.Select(w => new { nom = w.Cfg.Nom, mails = w.MailCount, chat = w.ChatCount, connecte = !w.Disconnected })
        };
        string body = JsonSerializer.Serialize(payload);
        // L'adresse fait partie de la clé : une nouvelle adresse reçoit tout de suite l'état.
        string key = url + "\n" + body;
        if (_busy || (key == _lastBody && DateTime.Now - _lastSent < Heartbeat)) return;
        if (DateTime.Now - _failedAt < TimeSpan.FromSeconds(30)) return; // après un échec, on laisse respirer

        _busy = true;
        _lastBody = key;
        _lastSent = DateTime.Now;
        _ = SendAsync(uri, body);
    }

    private async Task SendAsync(Uri uri, string body)
    {
        try
        {
            using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync(uri, content).ConfigureAwait(false);
            Status = resp.IsSuccessStatusCode
                ? $"OK ({DateTime.Now:HH:mm:ss})"
                : $"HTTP {(int)resp.StatusCode} ({DateTime.Now:HH:mm:ss})";
            if (!resp.IsSuccessStatusCode) { _lastBody = ""; _failedAt = DateTime.Now; } // nouvel essai 30 s plus tard
        }
        catch (Exception ex)
        {
            Status = $"échec : {ex.Message} ({DateTime.Now:HH:mm:ss})";
            _lastBody = "";
            _failedAt = DateTime.Now;
        }
        finally
        {
            _busy = false;
        }
    }
}
