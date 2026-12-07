using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using System;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;

namespace Game_Clipping
{
    // Looks at your GitHub releases once a day; if there's a newer version, shows a notification
    public static class UpdateChecker
    {
        // GitHub "owner/repository" (from the repo's URL)
        public const string Repo = "dannyb500/Game-Clipping";

        public static Version Current => Normalize(Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(1, 0, 0));

        // 1.2 / 1.2.0 / 1.2.0.0 all become 1.2.0 so comparisons are predictable
        private static Version Normalize(Version v) => new Version(v.Major, v.Minor, Math.Max(v.Build, 0));

        public static async Task CheckAsync(bool force = false)
        {
            var st = ClipperState.Settings;
            if (!force && DateTime.UtcNow - st.LastUpdateCheck < TimeSpan.FromDays(1)) return;

            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("GameClipping");   // GitHub requires one
                http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

                using var response = await http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest");

                // 404 just means "no releases published yet": a valid check, nothing to report
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    MarkChecked(st);
                    return;
                }
                response.EnsureSuccessStatusCode();

                string json = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                string tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
                string url = doc.RootElement.GetProperty("html_url").GetString() ?? "";
                if (!url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
                    url = $"https://github.com/{Repo}/releases";

                MarkChecked(st);

                // "v1.2.0" → 1.2.0
                if (Version.TryParse(tag.TrimStart('v', 'V'), out var parsed) && Normalize(parsed) > Current)
                {
                    AppNotificationManager.Default.Show(new AppNotificationBuilder()
                        .AddText("Update available")
                        .AddText($"Game Clipping {tag} is out (you have {Current.ToString(3)}).")
                        .AddButton(new AppNotificationButton("Download").SetInvokeUri(new Uri(url)))
                        .BuildNotification());
                }
            }
            catch { /* offline, rate-limited or GitHub unavailable: try again next time */ }
        }

        private static void MarkChecked(dynamic st)
        {
            st.LastUpdateCheck = DateTime.UtcNow;
            st.Save();
        }
    }
}