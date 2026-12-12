using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AstroHybrid.App.Services
{
    // Both launchers use the API normally. A shared-IP API quota must not prevent updates:
    // use GitHub's stable-release redirect and its public asset list, with a mandatory checksum.
    internal static class GitHubReleaseFeed
    {
        internal static async Task<string> HistoryAsync(HttpClient http, string repository, CancellationToken token = default)
        {
            var rows = new System.Collections.Generic.List<JsonElement>();
            for (int page = 1; page <= 10; page++) {
                using (var response = await http.GetAsync("https://api.github.com/repos/" + repository + "/releases?per_page=100&page=" + page, token)) {
                    response.EnsureSuccessStatusCode();
                    var json = await response.Content.ReadAsStringAsync();
                    if (json.Length > 16 * 1024 * 1024) throw new InvalidOperationException("Release history is too large");
                    using (var document = JsonDocument.Parse(json)) {
                        foreach (var release in document.RootElement.EnumerateArray()) {
                            if (release.TryGetProperty("draft", out var draft) && draft.GetBoolean()) continue;
                            rows.Add(release.Clone());
                        }
                        if (document.RootElement.GetArrayLength() < 100) break;
                    }
                }
            }
            return JsonSerializer.Serialize(rows);
        }

        internal static async Task<string> FetchAsync(HttpClient http, string repository, bool linux, CancellationToken token = default)
        {
            using (var response = await http.GetAsync("https://api.github.com/repos/" + repository + "/releases", token))
            {
                if (response.StatusCode != HttpStatusCode.Forbidden && (int)response.StatusCode != 429)
                {
                    response.EnsureSuccessStatusCode();
                    return await response.Content.ReadAsStringAsync();
                }
            }
            var web = "https://github.com/" + repository;
            Uri releaseUri;
            using (var request = new HttpRequestMessage(HttpMethod.Get, web + "/releases/latest"))
            {
                request.Headers.Accept.ParseAdd("text/html");
                using (var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token))
                {
                    response.EnsureSuccessStatusCode();
                    releaseUri = response.RequestMessage?.RequestUri ?? throw new InvalidOperationException("Missing stable release location");
                }
            }
            var tagPrefix = "/" + repository + "/releases/tag/";
            if (releaseUri.Scheme != "https" || releaseUri.Host != "github.com" || !releaseUri.AbsolutePath.StartsWith(tagPrefix, StringComparison.Ordinal))
                throw new InvalidOperationException("GitHub did not identify a stable release");
            var tag = Uri.UnescapeDataString(releaseUri.AbsolutePath.Substring(tagPrefix.Length));
            if (!Regex.IsMatch(tag, @"^v?\d+\.\d+\.\d+(\.\d+)?$"))
                throw new InvalidOperationException("Unsupported stable release tag");
            string html;
            using (var request = new HttpRequestMessage(HttpMethod.Get, web + "/releases/expanded_assets/" + Uri.EscapeDataString(tag)))
            {
                request.Headers.Accept.ParseAdd("text/html");
                using (var response = await http.SendAsync(request, token))
                {
                    response.EnsureSuccessStatusCode();
                    html = await response.Content.ReadAsStringAsync();
                    if (html.Length > 2 * 1024 * 1024) throw new InvalidOperationException("Release asset list is too large");
                }
            }
            var prefix = "/" + repository + "/releases/download/" + Uri.EscapeDataString(tag) + "/";
            string assetPath = null;
            foreach (Match match in Regex.Matches(html, "href=\"([^\"]+)\""))
            {
                var path = WebUtility.HtmlDecode(match.Groups[1].Value);
                if (!path.StartsWith(prefix, StringComparison.Ordinal)) continue;
                var name = Uri.UnescapeDataString(path.Substring(prefix.Length));
                if (!Regex.IsMatch(name, @"^[A-Za-z0-9_.-]+$") || name.IndexOf("astrohybrid", StringComparison.OrdinalIgnoreCase) < 0) continue;
                var lower = name.ToLowerInvariant();
                if (linux ? lower.Contains("linux") && (lower.EndsWith(".tar.gz") || lower.EndsWith(".zip"))
                          : !lower.Contains("linux") && lower.EndsWith(".zip")) { assetPath = path; break; }
            }
            if (assetPath == null) throw new InvalidOperationException("Stable release has no package for this platform");
            var url = "https://github.com" + assetPath;
            var filename = Uri.UnescapeDataString(assetPath.Substring(prefix.Length));
            long size;
            using (var request = new HttpRequestMessage(HttpMethod.Head, url))
            using (var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token))
            {
                response.EnsureSuccessStatusCode();
                size = response.Content.Headers.ContentLength ?? 0;
                if (size <= 0 || size >= 2L * 1024 * 1024 * 1024) throw new InvalidOperationException("Invalid release package size");
            }
            string checksum;
            using (var response = await http.GetAsync(url + ".sha256", token))
            {
                response.EnsureSuccessStatusCode();
                checksum = await response.Content.ReadAsStringAsync();
            }
            var fields = checksum.Trim().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (checksum.Length > 4096 || fields.Length != 2 || !Regex.IsMatch(fields[0], @"^[a-fA-F0-9]{64}$") || fields[1].TrimStart('*') != filename)
                throw new InvalidOperationException("Release checksum does not match the selected package");
            return JsonSerializer.Serialize(new[] { new {
                tag_name = tag, name = "AstroHybrid " + tag, prerelease = false,
                body = "Release notes: " + web + "/releases/tag/" + Uri.EscapeDataString(tag),
                assets = new[] { new { name = filename, browser_download_url = url, size, digest = "sha256:" + fields[0].ToLowerInvariant() } }
            }});
        }

        internal static string Digest(string value)
        {
            return value != null && Regex.IsMatch(value, @"^sha256:[a-fA-F0-9]{64}$") ? value.Substring(7).ToLowerInvariant() : "";
        }
    }
}
