using System;
using System.Collections;
using System.IO;
using System.IO.Compression;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

namespace IronManGame
{
    /// <summary>
    /// In-game auto-updater. v0.1.2: title screen checks
    /// updates/latest.json in the GitHub repo on launch, UPDATE
    /// button installs. v0.1.6: FULLY AUTOMATIC — if a newer
    /// version is found on the title screen it downloads and
    /// installs itself with no clicks (Tucker's long-standing
    /// request), showing progress in the status line. Safeguards:
    /// offline/failed checks never block START (play the old
    /// version), auto-install only happens on the title screen
    /// (never mid-gameplay — if he starts before the check lands,
    /// it waits for the next title visit), START is blocked only
    /// during the actual download/install, and any failure falls
    /// back to the manual UPDATE button for retry. Cache lag (the
    /// v0.1.5 and v0.1.7 "up to date" incidents — raw.
    /// githubusercontent sits behind a CDN that kept serving the
    /// old manifest despite GUID cache-busting) is fought by
    /// fetching the manifest through the GitHub API first, which
    /// doesn't CDN-cache like raw; the raw URL with cache-bust
    /// remains as fallback if the API fails for any reason. One
    /// silent re-check ~25 s after an "up to date" answer stays
    /// as belt-and-braces.
    ///
    /// Install backs up every overwritten file to update-backup/
    /// and only ever overwrites, never deletes — so the local
    /// colormap.png (absent from the GitHub zip, which carries the
    /// base64 copy instead) survives every update. Editor only for
    /// the actual install: a standalone build can't reliably
    /// overwrite itself while running, so there UPDATE just opens
    /// the download page in the browser.
    /// </summary>
    public partial class IronManGame
    {
        // Primary manifest source: GitHub API contents endpoint.
        // Unlike raw.githubusercontent (CDN, max-age=300, stale
        // edges that hid v0.1.5 and v0.1.7), the API serves the
        // current file. Unauthenticated rate limit is 60/hr per
        // IP — plenty for title-screen checks; a 403/429 just
        // falls through to the raw fallback below.
        private const string UpdateManifestApiUrl =
            "https://api.github.com/repos/Darkskull2071/" +
            "Iron-Man-Game-Unity/contents/updates/latest.json" +
            "?ref=main";
        // Fallback manifest source: raw file, cache-busted.
        private const string UpdateManifestUrl =
            "https://raw.githubusercontent.com/Darkskull2071/" +
            "Iron-Man-Game-Unity/main/updates/latest.json";
        private const long MaxZipBytes = 50L * 1024 * 1024;
        private const long MaxExtractedBytes = 200L * 1024 * 1024;

        [Serializable]
        private class UpdateManifest
        {
            public string version;
            public string url;
            public string notes;
        }

        // GitHub API contents response: file body in "content",
        // base64-encoded (with embedded newlines) per "encoding".
        [Serializable]
        private class GitHubContents
        {
            public string content;
            public string encoding;
        }

        private Text _updateStatus;
        private GameObject _updateButton;
        private GameObject _laterButton;
        private UpdateManifest _pendingUpdate;
        private bool _updateBusy;
        private bool _installing;      // download/install in flight
        private bool _updateInstalled; // installed this session
        private bool _recheckDone;     // one silent re-check only

        private void SetUpdateStatus(string text)
        {
            if (_updateStatus != null) _updateStatus.text = text;
        }

        private void ShowUpdateButtons(bool show)
        {
            if (_updateButton != null) _updateButton.SetActive(show);
            if (_laterButton != null) _laterButton.SetActive(show);
        }

        private void OnCheckForUpdates()
        {
            if (!_updateBusy) StartCoroutine(CheckForUpdates(manual: true));
        }

        private void OnLaterClicked()
        {
            ShowUpdateButtons(false);
            SetUpdateStatus("Update v" + _pendingUpdate.version +
                " skipped — press CHECK FOR UPDATES any time.");
        }

        private IEnumerator CheckForUpdates(bool manual)
        {
            if (_updateBusy) yield break;
            _updateBusy = true;
            SetUpdateStatus("Checking for updates...");
            UpdateManifest manifest = null;
            yield return FetchManifest(m => manifest = m);
            if (manifest == null)
            {
                // Both the API and the raw fallback failed.
                // Auto-check fails silently; a manual press explains.
                SetUpdateStatus(manual
                    ? "Update check failed — no connection?"
                    : "");
                _updateBusy = false;
                yield break;
            }
            if (CompareVersions(manifest.version, Version) > 0)
            {
                _pendingUpdate = manifest;
                string notes = string.IsNullOrEmpty(manifest.notes)
                    ? "" : " — " + manifest.notes;
                if (_updateInstalled)
                {
                    // Already installed this session; the running
                    // code still reports the old Version const.
                    // Don't reinstall in a loop.
                    ShowUpdateButtons(false);
                    SetUpdateStatus("Update v" + manifest.version +
                        " installed! Stop Play, then press Play again.");
                }
                else if (!Application.isEditor)
                {
                    // Standalone: no self-patch; offer the page.
                    SetUpdateStatus("Update v" + manifest.version +
                        " available!" + notes);
                    ShowUpdateButtons(true);
                }
                else if (_state != State.Title)
                {
                    // He started playing before the check landed.
                    // Never overwrite files mid-gameplay; the
                    // next title visit (scene reload) auto-runs.
                    SetUpdateStatus("Update v" + manifest.version +
                        " ready — it will install itself next " +
                        "time you're on the title screen.");
                    ShowUpdateButtons(false);
                }
                else
                {
                    // Fully automatic (v0.1.6): no click needed.
                    SetUpdateStatus("Updating to v" +
                        manifest.version + " automatically..." + notes);
                    ShowUpdateButtons(false);
                    _updateBusy = false;
                    StartCoroutine(DownloadAndInstall(manifest));
                    yield break;
                }
            }
            else
            {
                _pendingUpdate = null;
                ShowUpdateButtons(false);
                // Show both versions so a stale-manifest incident
                // is self-explaining ("latest" older than reality
                // = cache; equal = genuinely current).
                SetUpdateStatus("Up to date (v" + Version +
                    ", latest v" + manifest.version + ")");
                // One silent re-check ~25 s later: belt-and-braces
                // in case that answer came from a stale cache.
                if (!manual && !_recheckDone && !_updateInstalled)
                {
                    _recheckDone = true;
                    StartCoroutine(RecheckLater());
                }
            }
            _updateBusy = false;
        }

        // Fetch + parse the manifest, API first, raw as fallback.
        // Calls done(null) only if BOTH sources fail.
        private IEnumerator FetchManifest(Action<UpdateManifest> done)
        {
            UpdateManifest manifest = null;
            yield return FetchManifestFromApi(m => manifest = m);
            if (manifest == null)
                yield return FetchManifestFromRaw(m => manifest = m);
            done(manifest);
        }

        private IEnumerator FetchManifestFromApi(
            Action<UpdateManifest> done)
        {
            using (var req = UnityWebRequest.Get(UpdateManifestApiUrl))
            {
                req.SetRequestHeader("Accept",
                    "application/vnd.github+json");
                req.SetRequestHeader("X-GitHub-Api-Version",
                    "2022-11-28");
                // GitHub API rejects requests without a User-Agent.
                req.SetRequestHeader("User-Agent",
                    "IronManGame-Updater");
                req.timeout = 6;
                yield return req.SendWebRequest();
                if (req.result != UnityWebRequest.Result.Success)
                {
                    // Offline, rate-limited (403/429), etc. —
                    // caller falls back to raw.
                    done(null);
                    yield break;
                }
                done(ParseApiManifest(req.downloadHandler.text));
            }
        }

        private IEnumerator FetchManifestFromRaw(
            Action<UpdateManifest> done)
        {
            // Strong cache-bust: millisecond timestamp + GUID,
            // plus no-cache headers. GitHub raw sits behind a
            // CDN with max-age=300 and stale edges hid updates
            // twice (v0.1.5, v0.1.7) — hence API-first above.
            string url = UpdateManifestUrl + "?t=" +
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() +
                "&r=" + Guid.NewGuid().ToString("N");
            using (var req = UnityWebRequest.Get(url))
            {
                req.SetRequestHeader("Cache-Control", "no-cache");
                req.SetRequestHeader("Pragma", "no-cache");
                req.timeout = 6;
                yield return req.SendWebRequest();
                if (req.result != UnityWebRequest.Result.Success)
                {
                    done(null);
                    yield break;
                }
                done(ParseManifestJson(req.downloadHandler.text));
            }
        }

        // API response -> manifest: unwrap base64 "content".
        private static UpdateManifest ParseApiManifest(string json)
        {
            try
            {
                var contents = JsonUtility.FromJson<GitHubContents>(json);
                if (contents == null ||
                    string.IsNullOrEmpty(contents.content))
                    return null;
                if (!string.IsNullOrEmpty(contents.encoding) &&
                    !string.Equals(contents.encoding, "base64",
                        StringComparison.OrdinalIgnoreCase))
                    return null;
                // Base64 body contains embedded newlines.
                string b64 = contents.content
                    .Replace("\n", "").Replace("\r", "")
                    .Replace(" ", "").Replace("\t", "");
                string text = Encoding.UTF8.GetString(
                    Convert.FromBase64String(b64));
                return ParseManifestJson(text);
            }
            catch (Exception) { return null; }
        }

        private static UpdateManifest ParseManifestJson(string json)
        {
            try
            {
                var manifest =
                    JsonUtility.FromJson<UpdateManifest>(json);
                if (manifest == null ||
                    string.IsNullOrEmpty(manifest.version) ||
                    string.IsNullOrEmpty(manifest.url) ||
                    !manifest.url.StartsWith("https://",
                        StringComparison.OrdinalIgnoreCase))
                    return null;
                return manifest;
            }
            catch (Exception) { return null; }
        }

        private IEnumerator RecheckLater()
        {
            yield return new WaitForSecondsRealtime(25f);
            if (_state == State.Title && !_updateBusy && !_installing
                && !_updateInstalled)
                StartCoroutine(CheckForUpdates(manual: false));
        }

        // Numeric compare so 0.1.10 > 0.1.9. Returns >0 if a is newer.
        private static int CompareVersions(string a, string b)
        {
            string[] pa = (a ?? "").Split('.');
            string[] pb = (b ?? "").Split('.');
            int n = Math.Max(pa.Length, pb.Length);
            for (int i = 0; i < n; i++)
            {
                int va = 0, vb = 0;
                if (i < pa.Length) int.TryParse(pa[i], out va);
                if (i < pb.Length) int.TryParse(pb[i], out vb);
                if (va != vb) return va > vb ? 1 : -1;
            }
            return 0;
        }

        private void OnUpdateClicked()
        {
            if (_updateBusy || _pendingUpdate == null) return;
            if (!Application.isEditor)
            {
                // Standalone build: can't self-patch while running.
                SetUpdateStatus("Opening the download page in your browser...");
                Application.OpenURL(_pendingUpdate.url);
                return;
            }
            StartCoroutine(DownloadAndInstall(_pendingUpdate));
        }

        private IEnumerator DownloadAndInstall(UpdateManifest manifest)
        {
            _updateBusy = true;
            _installing = true;
            ShowUpdateButtons(false);
            byte[] zip = null;
            using (var req = UnityWebRequest.Get(manifest.url))
            {
                req.timeout = 120;
                var op = req.SendWebRequest();
                while (!op.isDone)
                {
                    SetUpdateStatus("Downloading update v" + manifest.version +
                        "... " + Mathf.RoundToInt(req.downloadProgress * 100f) +
                        "%");
                    yield return null;
                }
                if (req.result != UnityWebRequest.Result.Success)
                {
                    SetUpdateStatus("Download failed — press UPDATE to retry.");
                    ShowUpdateButtons(true);
                    _updateBusy = false;
                    _installing = false;
                    yield break;
                }
                zip = req.downloadHandler.data;
            }
            if (zip == null || zip.Length == 0 || zip.Length > MaxZipBytes)
            {
                SetUpdateStatus("Download looks wrong — press UPDATE to retry.");
                ShowUpdateButtons(true);
                _updateBusy = false;
                _installing = false;
                yield break;
            }
            SetUpdateStatus("Installing update v" + manifest.version + "...");
            yield return null; // let the status paint before the sync work
            try
            {
                int count = InstallZip(zip);
                _pendingUpdate = null;
                _updateInstalled = true;
                SetUpdateStatus("Update v" + manifest.version + " installed (" +
                    count + " files)! Stop Play, then press Play again.");
#if UNITY_EDITOR
                UnityEditor.AssetDatabase.Refresh();
#endif
            }
            catch (Exception e)
            {
                Debug.LogError("Update install failed: " + e);
                SetUpdateStatus("Install failed — old files backed up in " +
                    "update-backup/. Press UPDATE to retry.");
                ShowUpdateButtons(true);
            }
            _updateBusy = false;
            _installing = false;
        }

        // ------------------------------------------------------ zip install
        // Minimal ZIP reader (stored + raw deflate), enough for GitHub
        // branch archives. No external libraries: DeflateStream in
        // System.IO.Compression handles zip method 8 directly, since
        // zip deflate is raw RFC1951 with no zlib wrapper.

        private static ushort ReadU16(byte[] b, int o)
        {
            return (ushort)(b[o] | (b[o + 1] << 8));
        }

        private static uint ReadU32(byte[] b, int o)
        {
            return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) |
                (b[o + 3] << 24));
        }

        private int InstallZip(byte[] zip)
        {
            // Find the End Of Central Directory record (scan the tail;
            // the comment field can push it up to 64 KB from the end).
            int eocd = -1;
            int scanFrom = Math.Max(0, zip.Length - 65557);
            for (int i = zip.Length - 22; i >= scanFrom; i--)
            {
                if (ReadU32(zip, i) == 0x06054b50u) { eocd = i; break; }
            }
            if (eocd < 0) throw new InvalidDataException("Not a zip file.");
            int entries = ReadU16(zip, eocd + 10);
            int cd = (int)ReadU32(zip, eocd + 16);

            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            string backupRoot = Path.Combine(projectRoot, "update-backup");
            long extractedTotal = 0;
            int installed = 0;

            for (int n = 0; n < entries; n++)
            {
                if (cd + 46 > zip.Length || ReadU32(zip, cd) != 0x02014b50u)
                    throw new InvalidDataException("Corrupt zip directory.");
                int method = ReadU16(zip, cd + 10);
                long compSize = ReadU32(zip, cd + 20);
                long uncompSize = ReadU32(zip, cd + 24);
                int nameLen = ReadU16(zip, cd + 28);
                int extraLen = ReadU16(zip, cd + 30);
                int commentLen = ReadU16(zip, cd + 32);
                int localOffset = (int)ReadU32(zip, cd + 42);
                string name = Encoding.UTF8.GetString(zip, cd + 46, nameLen);
                cd += 46 + nameLen + extraLen + commentLen;

                if (name.EndsWith("/")) continue; // directory entry
                // GitHub archives wrap everything in "<repo>-main/".
                int slash = name.IndexOf('/');
                string rel = slash >= 0 ? name.Substring(slash + 1) : name;
                if (rel.Length == 0) continue;
                if (!IsSafeRelativePath(rel)) continue;
                if (rel.StartsWith("Library/") || rel.StartsWith("Temp/") ||
                    rel.StartsWith(".git/") ||
                    rel.StartsWith("update-backup/")) continue;
                // v0.1.22: never overwrite live project settings.
                // Unity holds PlayerSettings/InputManager in
                // memory while the editor runs and saves them
                // back on exit, clobbering whatever the updater
                // wrote (this reverted Active Input Handling to
                // Input System package after every update).
                // The editor guard enforces Linear + Both in
                // memory instead; complete settings files ship
                // in the zip for fresh installs.
                if (rel == "ProjectSettings/ProjectSettings.asset" ||
                    rel == "ProjectSettings/InputManager.asset" ||
                    rel == "ProjectSettings/ProjectVersion.txt")
                    continue;

                // Local header: data follows name + extra fields, whose
                // lengths can differ from the central directory copy.
                if (localOffset + 30 > zip.Length ||
                    ReadU32(zip, localOffset) != 0x04034b50u)
                    throw new InvalidDataException("Corrupt zip entry: " + name);
                int dataStart = localOffset + 30 +
                    ReadU16(zip, localOffset + 26) +
                    ReadU16(zip, localOffset + 28);
                if (dataStart + compSize > zip.Length)
                    throw new InvalidDataException("Truncated zip entry: " + name);

                extractedTotal += uncompSize;
                if (extractedTotal > MaxExtractedBytes)
                    throw new InvalidDataException("Update too large.");

                byte[] data = ExtractEntry(zip, dataStart, (int)compSize,
                    method, uncompSize);

                string dest = Path.Combine(projectRoot,
                    rel.Replace('/', Path.DirectorySeparatorChar));
                string destDir = Path.GetDirectoryName(dest);
                if (!string.IsNullOrEmpty(destDir))
                    Directory.CreateDirectory(destDir);
                if (File.Exists(dest))
                {
                    string backup = Path.Combine(backupRoot,
                        rel.Replace('/', Path.DirectorySeparatorChar));
                    string backupDir = Path.GetDirectoryName(backup);
                    if (!string.IsNullOrEmpty(backupDir))
                        Directory.CreateDirectory(backupDir);
                    File.Copy(dest, backup, overwrite: true);
                }
                // Overwrite only — never delete. Local files missing
                // from the zip (colormap.png) are left untouched.
                File.WriteAllBytes(dest, data);
                installed++;
            }
            if (installed == 0)
                throw new InvalidDataException("Zip contained no files.");
            return installed;
        }

        private static bool IsSafeRelativePath(string rel)
        {
            if (rel.StartsWith("/") || rel.StartsWith("\\")) return false;
            if (rel.Length >= 2 && rel[1] == ':') return false; // drive
            string[] parts = rel.Split('/');
            for (int i = 0; i < parts.Length; i++)
                if (parts[i] == ".." || parts[i].Length == 0) return false;
            return true;
        }

        private static byte[] ExtractEntry(byte[] zip, int start, int compSize,
            int method, long uncompSize)
        {
            if (method == 0) // stored
            {
                var copy = new byte[compSize];
                Array.Copy(zip, start, copy, 0, compSize);
                return copy;
            }
            if (method != 8)
                throw new InvalidDataException(
                    "Unsupported zip method " + method + ".");
            using (var input = new MemoryStream(zip, start, compSize))
            using (var deflate = new DeflateStream(input,
                CompressionMode.Decompress))
            using (var output = new MemoryStream())
            {
                var buffer = new byte[65536];
                int read;
                while ((read = deflate.Read(buffer, 0, buffer.Length)) > 0)
                {
                    output.Write(buffer, 0, read);
                    if (output.Length > MaxExtractedBytes)
                        throw new InvalidDataException("Update too large.");
                }
                byte[] data = output.ToArray();
                if (uncompSize > 0 && data.Length != uncompSize)
                    throw new InvalidDataException("Zip entry size mismatch.");
                return data;
            }
        }
    }
}
