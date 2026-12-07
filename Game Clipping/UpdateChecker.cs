using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using System;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;

namespace Game_Clipping
{
    // Looks at your GitHub releases once a day; if there's a newer version, shows a notification
    public static class UpdateChecker
    {
        // ▼ Put your GitHub "owner/repository" here (from the repo's URL), e.g. "danny/Game-Clipping"
        public const string Repo = "YOUR-GITHUB-NAME/Game-Clipping";

        public static Version Current => Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(1, 0, 0);

        public static async Task CheckAsync(bool force = false)
        {
            if (Repo.StartsWith("YOUR-")) return;   // not set up yet
            var st = ClipperState.Settings;
            if (!force && DateTime.UtcNow - st.LastUpdateCheck < TimeSpan.FromDays(1)) return;

            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("GameClipping");   // GitHub requires one
                string json = await http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest");
                using var doc = JsonDocument.Parse(json);
                string tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
                string url = doc.RootElement.GetProperty("html_url").GetString() ?? $"https://github.com/{Repo}/releases";

                st.LastUpdateCheck = DateTime.UtcNow;
                st.Save();

                // "v1.2.0" → 1.2.0
                if (Version.TryParse(tag.TrimStart('v', 'V'), out var latest) && latest > Current)
                {
                    AppNotificationManager.Default.Show(new AppNotificationBuilder()
                        .AddText("Update available")
                        .AddText($"Game Clipping {tag} is out (you have {Current.ToString(3)}).")
                        .AddButton(new AppNotificationButton("Download").SetInvokeUri(new Uri(url)))
                        .BuildNotification());
                }
            }
            catch { /* offline or GitHub unavailable: try again next time */ }
        }
    }
}
