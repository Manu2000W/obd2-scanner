using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace OBD2Scanner
{
    public sealed class UpdateInfo
    {
        public Version Version { get; set; }
        public string Tag { get; set; }
        public string Name { get; set; }
        public string Notes { get; set; }
        public string HtmlUrl { get; set; }
        public string AssetApiUrl { get; set; }
        public long Size { get; set; }
        /// <summary>SHA-256 volgens GitHub (hex), indien beschikbaar.</summary>
        public string Sha256 { get; set; }
    }

    /// <summary>
    /// Zoekt via de GitHub-API naar een nieuwere release en vervangt alleen OBD2Scanner.exe.
    /// Gegevens (garage, instellingen, profielen) staan elders en blijven ongemoeid.
    /// Werkwijze: nieuwe exe downloaden → controleren → huidige exe hernoemen naar .old
    /// (dat mag bij een draaiend programma) → nieuwe op zijn plek → herstarten → .old opruimen.
    /// </summary>
    public static class Updater
    {
        public const string DefaultRepo = "Manu2000W/obd2-scanner";
        public const string AssetName = "OBD2Scanner.exe";

        private static string DataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OBD2Scanner");
        private static string TokenFile => Path.Combine(DataDir, "update-token.bin");

        public static Version CurrentVersion
        {
            get { var v = Assembly.GetExecutingAssembly().GetName().Version; return new Version(v.Major, v.Minor, Math.Max(0, v.Build)); }
        }

        // ---------- Token (alleen nodig voor een privé-repository), versleuteld met Windows (DPAPI) ----------
        public static string LoadToken()
        {
            try
            {
                if (!File.Exists(TokenFile)) return null;
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(TokenFile), null, DataProtectionScope.CurrentUser));
            }
            catch { return null; }
        }

        public static void SaveToken(string token)
        {
            Directory.CreateDirectory(DataDir);
            if (string.IsNullOrWhiteSpace(token)) { if (File.Exists(TokenFile)) File.Delete(TokenFile); return; }
            File.WriteAllBytes(TokenFile, ProtectedData.Protect(Encoding.UTF8.GetBytes(token.Trim()), null, DataProtectionScope.CurrentUser));
        }

        private static HttpClient Client(string token, bool followRedirects = true)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = followRedirects }) { Timeout = TimeSpan.FromMinutes(2) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("OBD2Scanner-Updater");
            http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
            if (!string.IsNullOrWhiteSpace(token)) http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
            return http;
        }

        public static Version ParseTag(string tag)
        {
            string t = (tag ?? "").Trim().TrimStart('v', 'V');
            int cut = t.IndexOfAny(new[] { '-', '+', ' ' });
            if (cut > 0) t = t.Substring(0, cut);
            if (!Version.TryParse(t.Contains(".") ? t : t + ".0", out var v)) return null;
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }

        /// <summary>Haalt de nieuwste release op. Geeft null als er geen nieuwere versie is.</summary>
        public static async Task<UpdateInfo> CheckAsync(string repo, string token, CancellationToken ct = default)
        {
            repo = (repo ?? DefaultRepo).Trim().Trim('/');
            using (var http = Client(token))
            {
                http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
                var resp = await http.GetAsync($"https://api.github.com/repos/{repo}/releases/latest", ct).ConfigureAwait(false);
                if (resp.StatusCode == HttpStatusCode.NotFound)
                    throw new InvalidOperationException(string.IsNullOrWhiteSpace(token)
                        ? $"Repository '{repo}' niet gevonden. Is hij privé? Vul dan een token in, of maak de repository openbaar."
                        : $"Repository '{repo}' of een release daarin niet gevonden (of het token heeft geen toegang).");
                if (resp.StatusCode == HttpStatusCode.Unauthorized)
                    throw new InvalidOperationException("Het token wordt door GitHub geweigerd (verlopen of ongeldig).");
                if ((int)resp.StatusCode == 403 || (int)resp.StatusCode == 429)
                    throw new InvalidOperationException("GitHub weigert tijdelijk (te veel verzoeken). Probeer het later nog eens.");
                resp.EnsureSuccessStatusCode();

                var d = new JavaScriptSerializer().DeserializeObject(await resp.Content.ReadAsStringAsync().ConfigureAwait(false)) as Dictionary<string, object>;
                if (d == null) throw new InvalidOperationException("Onverwacht antwoord van GitHub.");
                var info = ParseRelease(d);
                if (info.Version == null) throw new InvalidOperationException($"Versienummer '{info.Tag}' van de release is niet te lezen.");
                return info.Version > CurrentVersion ? info : null;
            }
        }

        public static UpdateInfo ParseRelease(Dictionary<string, object> d)
        {
            string S(Dictionary<string, object> o, string k) => o.TryGetValue(k, out var v) && v != null ? Convert.ToString(v) : null;
            var info = new UpdateInfo { Tag = S(d, "tag_name"), Name = S(d, "name"), Notes = S(d, "body") ?? "", HtmlUrl = S(d, "html_url") };
            info.Version = ParseTag(info.Tag);
            if (d.TryGetValue("assets", out var a) && a is object[] assets)
            {
                var asset = assets.OfType<Dictionary<string, object>>()
                    .FirstOrDefault(x => string.Equals(S(x, "name"), AssetName, StringComparison.OrdinalIgnoreCase))
                    ?? assets.OfType<Dictionary<string, object>>().FirstOrDefault(x => (S(x, "name") ?? "").EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
                if (asset != null)
                {
                    info.AssetApiUrl = S(asset, "url");
                    info.Size = long.TryParse(S(asset, "size"), out long sz) ? sz : 0;
                    string digest = S(asset, "digest");
                    if (digest != null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) info.Sha256 = digest.Substring(7).ToLowerInvariant();
                }
            }
            return info;
        }

        /// <summary>Kan de map van de exe beschreven worden? (Niet in bv. Program Files.)</summary>
        public static bool CanWriteExeFolder()
        {
            try
            {
                string test = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), ".update-test");
                File.WriteAllText(test, "");
                File.Delete(test);
                return true;
            }
            catch { return false; }
        }

        /// <summary>Downloadt de nieuwe exe naast de huidige (OBD2Scanner.exe.new) en controleert hem.</summary>
        public static async Task<string> DownloadAsync(UpdateInfo u, string token, IProgress<int> progress, CancellationToken ct = default)
        {
            if (u.AssetApiUrl == null) throw new InvalidOperationException($"De release {u.Tag} bevat geen {AssetName}.");
            string target = Application.ExecutablePath + ".new";

            // Eerst zonder automatisch doorsturen: de API stuurt door naar een opslagserver die géén token mag krijgen.
            Uri downloadUri;
            using (var http = Client(token, followRedirects: false))
            {
                http.DefaultRequestHeaders.Accept.ParseAdd("application/octet-stream");
                var first = await http.GetAsync(u.AssetApiUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if ((int)first.StatusCode >= 300 && (int)first.StatusCode < 400 && first.Headers.Location != null)
                    downloadUri = first.Headers.Location;
                else if (first.IsSuccessStatusCode)
                {
                    await SaveAsync(first, target, u.Size, progress, ct).ConfigureAwait(false);
                    Verify(target, u);
                    return target;
                }
                else throw new InvalidOperationException($"Downloaden mislukt (HTTP {(int)first.StatusCode}).");
            }
            using (var http = Client(null))
            {
                var resp = await http.GetAsync(downloadUri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                await SaveAsync(resp, target, u.Size, progress, ct).ConfigureAwait(false);
            }
            Verify(target, u);
            return target;
        }

        private static async Task SaveAsync(HttpResponseMessage resp, string target, long expected, IProgress<int> progress, CancellationToken ct)
        {
            long total = resp.Content.Headers.ContentLength ?? expected;
            using (var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
            using (var dst = File.Create(target))
            {
                var buf = new byte[65536];
                long done = 0;
                int n;
                while ((n = await src.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buf, 0, n, ct).ConfigureAwait(false);
                    done += n;
                    if (total > 0) progress?.Report((int)(done * 100 / total));
                }
            }
        }

        /// <summary>Controleert grootte, SHA-256 (indien bekend) en of het een Windows-programma is.</summary>
        public static void Verify(string file, UpdateInfo u)
        {
            var fi = new FileInfo(file);
            void Fail(string why) { try { File.Delete(file); } catch { } throw new InvalidOperationException("Gedownload bestand afgekeurd: " + why); }
            if (fi.Length < 10_000) Fail("te klein");
            if (u.Size > 0 && fi.Length != u.Size) Fail($"grootte klopt niet ({fi.Length} i.p.v. {u.Size} bytes)");
            bool isExe;
            string hash;
            using (var fs = File.OpenRead(file))
            using (var sha = SHA256.Create())
            {
                isExe = fs.ReadByte() == 'M' && fs.ReadByte() == 'Z';
                fs.Position = 0;
                hash = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
            }
            if (!isExe) Fail("geen Windows-programma");
            if (u.Sha256 != null && hash != u.Sha256) Fail("controlegetal (SHA-256) klopt niet");
        }

        /// <summary>Maakt een reservekopie van de garage (database) vóór de update.</summary>
        public static string BackupData()
        {
            string garage = Path.Combine(DataDir, "garage.json");
            if (!File.Exists(garage)) return null;
            string backup = Path.Combine(DataDir, $"garage-voor-update-{CurrentVersion}.json");
            File.Copy(garage, backup, true);
            return backup;
        }

        /// <summary>Wisselt de exe om en start de nieuwe versie. Het huidige programma moet daarna afsluiten.</summary>
        public static void InstallAndRestart(string newFile)
        {
            string exe = Application.ExecutablePath;
            string old = exe + ".old";
            if (File.Exists(old)) File.Delete(old);
            File.Move(exe, old);                       // mag terwijl het programma draait
            try { File.Move(newFile, exe); }
            catch { File.Move(old, exe); throw; }      // terugzetten als het misgaat
            Process.Start(new ProcessStartInfo(exe, "--na-update") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) });
        }

        /// <summary>Bij het opstarten: oude exe en half gedownloade bestanden opruimen.</summary>
        public static void CleanupAfterUpdate()
        {
            string exe = Application.ExecutablePath;
            Task.Run(async () =>
            {
                for (int i = 0; i < 20; i++)
                {
                    try
                    {
                        if (File.Exists(exe + ".old")) File.Delete(exe + ".old");
                        if (File.Exists(exe + ".new")) File.Delete(exe + ".new");
                        return;
                    }
                    catch { await Task.Delay(500).ConfigureAwait(false); }   // oude proces is nog aan het afsluiten
                }
            });
        }
    }
}
