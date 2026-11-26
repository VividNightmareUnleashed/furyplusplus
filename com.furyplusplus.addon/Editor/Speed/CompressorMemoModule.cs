using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using VRC.SDK3.Avatars.ScriptableObjects;
using ControlType = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control.ControlType;

namespace FuryPlusPlus {
    /**
     * GetParamsUsedInMenu re-walks the whole menu tree ~9× per solve. Its name→menuType map
     * does not depend on the filter argument, so one walk per ParameterCompressorService.Apply
     * run plus per-call filtering is result-identical.
     */
    internal sealed class CompressorMemoModule : Module<CompressorMemoModule> {
        internal override string Id => "compressorMemo";
        internal override string DisplayName => "Cache compressor menu walks";
        internal override ModuleKind Kind => ModuleKind.Speed;
        internal override string SettingsGroup => "Controllers & animation";
        internal override string Description =>
            "Caches the compressor's repeated menu walks within one solve.";

        private sealed class Context {
            internal Dictionary<string, ControlType> MenuMap;
        }

        [ThreadStatic] private static Context active;

        // ParameterCompressorSolverService.MenuTypePriority; later entries win ties.
        private static readonly ControlType[] MenuTypePriority = {
            ControlType.RadialPuppet,
            ControlType.Toggle,
            ControlType.TwoAxisPuppet,
            ControlType.FourAxisPuppet,
            ControlType.Button,
            ControlType.SubMenu,
        };

        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            CompressorCompat.EnsureResolved();
            var apply = ReflectionUtils.Demand(CompressorCompat.CompressorApply, "ParameterCompressorService.Apply()");
            var getParamsUsedInMenu = ReflectionUtils.Demand(CompressorCompat.SolverGetParamsUsedInMenu,
                "ParameterCompressorSolverService.GetParamsUsedInMenu(...)");
            ReflectionUtils.Demand(CompressorCompat.SolverMenuService, "ParameterCompressorSolverService.menuService");
            ReflectionUtils.Demand(CompressorCompat.MenuGetReadOnly, "MenuService.GetReadOnlyMenu()");

            harmony.Patch(
                apply,
                prefix: new HarmonyMethod(typeof(CompressorMemoModule), nameof(Begin)),
                finalizer: new HarmonyMethod(typeof(CompressorMemoModule), nameof(End))
            );
            harmony.Patch(
                getParamsUsedInMenu,
                prefix: new HarmonyMethod(typeof(CompressorMemoModule), nameof(GetParamsUsedInMenuPrefix))
            );
        }

        private static void Begin() {
            active = Instance?.Enabled == true ? new Context() : null;
        }

        private static Exception End(Exception __exception) {
            active = null;
            return __exception;
        }

        private static bool GetParamsUsedInMenuPrefix(
            object __instance,
            ISet<ControlType> allowedMenuTypes,
            ref ISet<string> __result
        ) {
            var context = active;
            if (context == null) return true;
            try {
                if (context.MenuMap == null) {
                    var menuService = CompressorCompat.SolverMenuService.GetValue(__instance);
                    context.MenuMap = BuildMenuMap(
                        CompressorCompat.MenuGetReadOnly.Invoke(menuService, null) as VRCExpressionsMenu);
                }
                // Stock returns an ImmutableHashSet; every consumer only uses it as an unordered ISet.
                __result = new HashSet<string>(context.MenuMap
                    .Where(pair => allowedMenuTypes == null || allowedMenuTypes.Contains(pair.Value))
                    .Select(pair => pair.Key));
                return false;
            } catch (Exception e) {
                active = null;
                Log.Warn("Compressor memoization fell back to VRCFury: " + e.Message);
                return true;
            }
        }

        /** Replicates the stock walk: AttemptToAdd plus the per-control-type mapping. */
        private static Dictionary<string, ControlType> BuildMenuMap(VRCExpressionsMenu rootMenu) {
            var map = new Dictionary<string, ControlType>();

            void AttemptToAdd(VRCExpressionsMenu.Control.Parameter param, ControlType menuType) {
                if (string.IsNullOrEmpty(param?.name)) return;
                if (map.TryGetValue(param.name, out var oldMenuType)
                    && Array.IndexOf(MenuTypePriority, menuType) < Array.IndexOf(MenuTypePriority, oldMenuType)) {
                    return;
                }
                map[param.name] = menuType;
            }

            var visited = new HashSet<VRCExpressionsMenu>();
            void Walk(VRCExpressionsMenu menu) {
                if (menu == null || !visited.Add(menu) || menu.controls == null) return;
                foreach (var control in menu.controls) {
                    if (control == null) continue;
                    switch (control.type) {
                        case ControlType.Button:
                        case ControlType.Toggle:
                            AttemptToAdd(control.parameter, control.type);
                            break;
                        case ControlType.SubMenu:
                            AttemptToAdd(control.parameter, ControlType.SubMenu);
                            Walk(control.subMenu);
                            break;
                        case ControlType.RadialPuppet:
                        case ControlType.TwoAxisPuppet:
                        case ControlType.FourAxisPuppet:
                            AttemptToAdd(control.parameter, ControlType.SubMenu);
                            var subCount = control.type == ControlType.RadialPuppet ? 1
                                : control.type == ControlType.TwoAxisPuppet ? 2 : 4;
                            for (var i = 0; i < subCount; i++) {
                                var subs = control.subParameters;
                                AttemptToAdd(subs != null && i < subs.Length ? subs[i] : null, control.type);
                            }
                            break;
                    }
                }
            }
            Walk(rootMenu);
            return map;
        }
    }
}
