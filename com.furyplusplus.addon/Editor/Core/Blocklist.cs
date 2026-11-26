using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace FuryPlusPlus {
    /**
     * VRCFury releases known to break Fury++, published as blocklist.json on GitHub. A download
     * is cached in Library and takes effect at the next script reload, so patches never change
     * during a bake. Without a list nothing is blocked.
     */
    internal sealed class Blocklist {
        internal const string Url =
            "https://raw.githubusercontent.com/VividNightmareUnleashed/furyplusplus/master/blocklist.json";
        internal const int MaxBytes = 64 * 1024;
        private static readonly string CachePath = Path.Combine("Library", "FuryPlusPlus", "blocklist.json");

        [Serializable]
        private sealed class Document {
            public int schemaVersion;
            public Entry[] blocked;
        }

        [Serializable]
        private sealed class Entry {
            public string vrcfuryFrom;
            public string vrcfuryBefore;
            public string furyPlusPlusBefore;
            public string reason;
        }

        private readonly struct Rule {
            internal readonly Version VrcfuryFrom;
            internal readonly Version VrcfuryBefore;
            internal readonly Version FuryPlusPlusBefore;
            internal readonly string Reason;

            internal Rule(Version vrcfuryFrom, Version vrcfuryBefore, Version furyPlusPlusBefore, string reason) {
                VrcfuryFrom = vrcfuryFrom;
                VrcfuryBefore = vrcfuryBefore;
                FuryPlusPlusBefore = furyPlusPlusBefore;
                Reason = reason;
            }
        }

        private readonly List<Rule> rules;

        private Blocklist(List<Rule> rules) {
            this.rules = rules;
        }

        private static Blocklist cached;

        /** The list cached when this script domain loaded. */
        internal static Blocklist Cached => cached ?? (cached = LoadCache());

        /**
         * Blocked when vrcfuryFrom &lt;= VRCFury &lt; vrcfuryBefore and Fury++ &lt; furyPlusPlusBefore.
         * An empty bound is open. Returns the published reason, or null when the pair may run.
         */
        internal string ReasonFor(string furyPlusPlus, string vrcfury) {
            if (!Versions.TryParse(vrcfury, out var vf) || !Versions.TryParse(furyPlusPlus, out var fpp)) return null;
            foreach (var rule in rules) {
                if (vf < rule.VrcfuryFrom) continue;
                if (rule.VrcfuryBefore != null && vf >= rule.VrcfuryBefore) continue;
                if (rule.FuryPlusPlusBefore != null && fpp >= rule.FuryPlusPlusBefore) continue;
                return rule.Reason;
            }
            return null;
        }

        internal static bool TryParse(string json, out Blocklist list) {
            list = null;
            if (string.IsNullOrWhiteSpace(json) || json.Length > MaxBytes) return false;
            try {
                var document = JsonUtility.FromJson<Document>(json);
                if (document == null || document.schemaVersion != 1 || document.blocked == null) return false;
                var rules = new List<Rule>();
                foreach (var entry in document.blocked) {
                    if (entry == null || string.IsNullOrWhiteSpace(entry.reason)
                        || !Versions.TryParse(entry.vrcfuryFrom, out var from)
                        || !TryParseOptional(entry.vrcfuryBefore, out var before)
                        || !TryParseOptional(entry.furyPlusPlusBefore, out var fixedIn)) return false;
                    rules.Add(new Rule(from, before, fixedIn, entry.reason.Trim()));
                }
                list = new Blocklist(rules);
                return true;
            } catch (Exception) {
                return false;
            }
        }

        private static bool TryParseOptional(string value, out Version version) {
            version = null;
            return string.IsNullOrEmpty(value) || Versions.TryParse(value, out version);
        }

        internal static void SaveCache(string json) {
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath));
            var temporary = CachePath + ".tmp";
            File.WriteAllText(temporary, json);
            if (File.Exists(CachePath)) File.Replace(temporary, CachePath, null);
            else File.Move(temporary, CachePath);
        }

        private static Blocklist LoadCache() {
            try {
                if (File.Exists(CachePath) && TryParse(File.ReadAllText(CachePath), out var list)) return list;
            } catch (Exception e) {
                Log.Warn("Could not read the cached VRCFury blocklist: " + e.Message);
            }
            return new Blocklist(new List<Rule>());
        }
    }
}
