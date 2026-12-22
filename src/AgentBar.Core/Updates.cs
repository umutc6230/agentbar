using System.Net.Http.Json;
using System.Text.Json;

namespace AgentBar;

/// Looks up the newest release on GitHub. Only when the user clicks: AgentBar never calls home by itself.
public static class Updates
{
    public const string ReleasesPage = "https://github.com/umutc6230/agentbar/releases/latest";

    public static async Task<(bool Newer, string Text)> Check(string current, HttpMessageHandler? handler = null)
    {
        try
        {
            using var http = handler == null ? new HttpClient() : new HttpClient(handler);
            http.Timeout = TimeSpan.FromSeconds(10);
            http.DefaultRequestHeaders.UserAgent.ParseAdd("AgentBar");
            var release = await http.GetFromJsonAsync<JsonElement>("https://api.github.com/repos/umutc6230/agentbar/releases/latest");
            var latest = Version.Parse(release.GetProperty("tag_name").GetString()!.TrimStart('v'));
            return latest > Version.Parse(current)
                ? (true, L.T($"Yeni sürüm var: {latest}", $"New version available: {latest}"))
                : (false, L.T("Güncel sürümü kullanıyorsun.", "You have the latest version."));
        }
        catch (Exception e)
        {
            return (false, L.T("Denetlenemedi: ", "Could not check: ") + e.Message);
        }
    }
}
