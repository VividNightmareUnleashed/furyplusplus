using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;

namespace FuryPlusPlus {
    internal enum ModuleKind {
        /** Speeds up the bake without changing its output. */
        Speed,
        /** Changes the bake output on purpose (fewer layers, clips or sync bits). */
        Quality,
        /** Standalone SDK preprocessor pass; derives from GuardedPreprocessorPass. */
        Pass,
        /** Editor visuals and diagnostics. Never affects output, so it also runs on blocked VRCFury versions. */
        Cosmetic
    }

    internal abstract class Module {
        /** Stable id: the EditorPrefs key stem. Lowercase camelCase, no dots. Never rename. */
        internal abstract string Id { get; }
        internal abstract string DisplayName { get; }
        internal abstract ModuleKind Kind { get; }
        /** One or two sentences, shown under the module's name. */
        internal virtual string Description => "";
        /** Longer detail for the row's tooltip, or null. */
        internal virtual string Details => null;
        internal virtual bool DefaultEnabled => true;
        /** Shown with an Experimental badge; such modules default off. */
        internal virtual bool Experimental => false;
        /** Group title inside the module's settings tab; null lands in "Other". */
        internal virtual string SettingsGroup => null;

        internal virtual IReadOnlyList<ModuleOption> Options => Array.Empty<ModuleOption>();
        /** Wildcard-list settings (see Globs). They always affect bake output. */
        internal virtual IReadOnlyList<ModuleListOption> ListOptions => Array.Empty<ModuleListOption>();

        /**
         * Master switch plus this module's pref. Read it at phase boundaries (Begin-style
         * prefixes), never in hot inner calls.
         */
        internal bool Enabled => Settings.IsModuleEnabled(this);

        internal bool IsOn(ModuleOption option) => Settings.IsOptionEnabled(this, option);

        private string prefKey;
        internal string PrefKey => prefKey ?? (prefKey = Settings.KeyPrefix + "module." + Id);

        /**
         * Resolve every reflection target and patch. Throw (MissingMemberException) on anything
         * unresolved; the registry then disables just this module.
         */
        internal abstract void Install(Harmony harmony, VrcfuryCompat compat);

        /** One line for the profiler report footer, or null. */
        internal virtual string ReportStats() => null;

        /** Clears last-bake numbers when a VRCFury build starts, so chips never show an older bake. */
        internal virtual void ResetStats() { }

        /**
         * Green chip on the module's settings row. Only measured numbers or per-avatar
         * projections from `analysis`; null means no chip.
         */
        internal virtual (string Text, string Tooltip)? ReportGain(Estimators.Result? analysis) => null;

        /** Buttons shown under the settings row while the module is installed. */
        internal virtual IReadOnlyList<(string Label, string Tooltip, Action Run)> Actions =>
            Array.Empty<(string, string, Action)>();

        protected static string N(int value) => value.ToString("N0", CultureInfo.InvariantCulture);

        /** "1 clip", "3 clips". */
        protected static string Count(int value, string noun, string plural = null) =>
            N(value) + " " + (value == 1 ? noun : plural ?? noun + "s");
    }

    /** A module with a registry-created singleton, reachable from its patch classes as TSelf.Instance. */
    internal abstract class Module<TSelf> : Module where TSelf : Module<TSelf> {
        internal static TSelf Instance { get; private set; }

        protected Module() {
            Instance = (TSelf)this;
        }

        /** A Harmony patch method declared on the module class itself. */
        protected static HarmonyMethod Hook(string methodName) => new HarmonyMethod(typeof(TSelf), methodName);
    }
}
