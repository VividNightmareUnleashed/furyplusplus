using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace FuryPlusPlus {
    /**
     * Opt-in GitHub checks, once per Editor session: the VRCFury blocklist and the newest Fury++
     * release. One consent covers both. Requests carry no avatar data or version information.
     */
    internal static class OnlineChecks {
        internal const string ListingUrl = "https://vividnightmareunleashed.github.io/furyplusplus/index.json";
        internal const string ReleasesUrl = "https://github.com/VividNightmareUnleashed/furyplusplus/releases";
        private const string PackageName = "com.furyplusplus.addon";
        private const string CheckedKey = "FuryPlusPlus.OnlineChecked";
        private const string NewerReleaseKey = "FuryPlusPlus.NewerRelease";

        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) {
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = 1024 * 1024
        };

        private static CancellationTokenSource request;

        internal static bool IsChecking => request != null;
        internal static string Status { get; private set; } = "Not checked this session.";

        /** A blocklist change downloaded this session; it applies at the next script reload. */
        internal static string PendingChange { get; private set; }

        /** Newest stable Fury++ release above the installed one, or null. */
        internal static string NewerRelease {
            get {
                var value = SessionState.GetString(NewerReleaseKey, "");
                return value.Length > 0 ? value : null;
            }
        }

        internal static void Initialize() {
            if (Application.isBatchMode || SessionState.GetBool(CheckedKey, false)) return;
            AssemblyReloadEvents.beforeAssemblyReload += Cancel;
            EditorApplication.delayCall += () => {
                if (Settings.MasterEnabled && AskConsent()) CheckNow();
            };
        }

        private static bool AskConsent() {
            if (!Settings.OnlineChecks.HasValue) {
                Settings.OnlineChecks = LegacyConsent() ?? EditorUtility.DisplayDialog(
                    "Fury++ online checks",
                    "Check GitHub once per Unity session for Fury++ updates and for VRCFury versions known to "
                    + "break Fury++?\n\nGitHub sees a normal web request from your IP address. No avatar data or "
                    + "version information is sent. You can change this in Tools > FuryPlusPlus > Settings.",
                    "Allow", "No thanks");
            }
            return Settings.OnlineChecks.Value;
        }

        /** Reuses the answer from 1.3.x when its two separate prompts (compatibility, updates) got the same one. */
        private static bool? LegacyConsent() {
            const string compatibility = Settings.KeyPrefix + "compatibility.automaticChecks";
            const string updates = Settings.KeyPrefix + "updates.automaticChecks";
            if (!EditorPrefs.HasKey(compatibility) || !EditorPrefs.HasKey(updates)) return null;
            var answer = EditorPrefs.GetBool(compatibility);
            return answer == EditorPrefs.GetBool(updates) ? answer : (bool?)null;
        }

        internal static async void CheckNow() {
            if (IsChecking) return;
            var pending = request = new CancellationTokenSource();
            SessionState.SetBool(CheckedKey, true);
            Status = "Checking GitHub…";
            // The two checks are independent: a missing blocklist must not hide an update, or vice versa.
            string updates, blocklist;
            try {
                try {
                    var newer = FindNewerRelease(await GetText(ListingUrl, 1024 * 1024, pending.Token), Versions.FuryPlusPlus);
                    SessionState.SetString(NewerReleaseKey, newer ?? "");
                    updates = newer == null ? "Fury++ is up to date." : $"Fury++ {newer} is available in the Creator Companion.";
                    if (newer != null) Log.Info($"Fury++ {newer} is available. Update it from the VRChat Creator Companion.");
                } catch (Exception e) when (!(e is OperationCanceledException)) {
                    updates = "Could not check for updates: " + e.Message;
                }
                try {
                    ApplyBlocklist(await GetText(Blocklist.Url, Blocklist.MaxBytes, pending.Token));
                    blocklist = "";
                } catch (Exception e) when (!(e is OperationCanceledException)) {
                    blocklist = " Could not read the VRCFury blocklist: " + e.Message;
                }
                Status = updates + blocklist;
            } catch (OperationCanceledException) {
                Status = "Check cancelled.";
            } finally {
                request = null;
                pending.Dispose();
            }
        }

        private static void Cancel() => request?.Cancel();

        private static void ApplyBlocklist(string json) {
            if (!Blocklist.TryParse(json, out var downloaded)) throw new InvalidDataException("The blocklist is invalid.");
            Blocklist.SaveCache(json);

            var compat = Bootstrap.Compat;
            if (compat == null) return;
            var vrcfury = compat.PackageVersion;
            var next = VrcfuryCompat.BlockReasonFor(vrcfury, downloaded);
            if (next == compat.BlockReason) return;
            if (next == null) {
                PendingChange = $"VRCFury {vrcfury} is no longer blocked. Optimizations turn on after scripts reload.";
                Log.Info(PendingChange);
                return;
            }
            PendingChange = $"VRCFury {vrcfury} has a known problem with Fury++: {next}\nOptimizations turn off after scripts reload.";
            Log.Warn(PendingChange);
            if (!EditorApplication.isPlayingOrWillChangePlaymode
                && EditorUtility.DisplayDialog("Fury++: known VRCFury problem", PendingChange, "Reload scripts", "Later")) {
                EditorUtility.RequestScriptReload();
            }
        }

        /** Newest stable version in the VPM listing that is above `installed`, or null. */
        internal static string FindNewerRelease(string listingJson, string installed) {
            if (!Versions.TryParse(installed, out var current)) return null;
            var versions = JObject.Parse(listingJson)["packages"]?[PackageName]?["versions"] as JObject;
            if (versions == null) throw new InvalidDataException("The package listing has no Fury++ releases.");
            return versions.Properties()
                .Select(entry => Versions.TryParse(entry.Name, out var version) ? version : null)
                .Where(version => version != null && version > current)
                .OrderByDescending(version => version)
                .FirstOrDefault()?.ToString(3);
        }

        private static async Task<string> GetText(string url, int maxBytes, CancellationToken cancellation) {
            using (var response = await Client.GetAsync(url, cancellation)) {
                if (response.StatusCode != HttpStatusCode.OK) {
                    throw new IOException($"{new Uri(url).Host} returned HTTP {(int)response.StatusCode}.");
                }
                var bytes = await response.Content.ReadAsByteArrayAsync();
                if (bytes.Length > maxBytes) throw new IOException("The response is too large.");
                return new UTF8Encoding(false, true).GetString(bytes);
            }
        }
    }
}
