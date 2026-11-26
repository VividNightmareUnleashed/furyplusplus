using System;
using System.Linq;
using System.Reflection;
using VRC.SDK3.Avatars.ScriptableObjects;

namespace FuryPlusPlus {
    /**
     * VF.Service.Compressor members shared by the compressor modules. Resolved lazily once;
     * each consuming module Demands what it needs in Install() (fail-closed).
     */
    internal static class CompressorCompat {
        private static bool resolved;

        internal static Type DecisionType;                    // OptimizationDecision
        internal static FieldInfo DecisionNumberSlots;
        internal static FieldInfo DecisionBoolSlots;
        internal static FieldInfo DecisionUseBadPriority;     // null on releases without the legacy layer
        internal static FieldInfo DecisionCompress;           // IList<Parameter>
        internal static MethodInfo DecisionGetBatches;        // () → (List<List<P>> numbers, List<List<P>> bools)
        internal static MethodInfo DecisionGetBatchCount;
        internal static MethodInfo DecisionGetFinalCost;      // (int originalCost) → int
        internal static MethodInfo DecisionGetIndexBitCount;
        internal static MethodInfo DecisionOptimize;          // (int originalCost)
        internal static FieldInfo BatchesItem1;
        internal static FieldInfo BatchesItem2;

        internal static MethodInfo SolverPublicSolve;         // GetParamsToOptimize()
        /** GetParamsToOptimize(paramz, types, addDriven, cost[, useBadPriorityMethod on legacy-layer releases]). */
        internal static MethodInfo SolverPrivateSolve;
        internal static MethodInfo SolverGetParamsUsedInMenu; // (ISet<ControlType>) → ISet<string>
        /** Parameters whose bit width or signedness the compressor can't keep; null on releases without it. */
        internal static MethodInfo HasStandardNetworkEncoding;
        internal static FieldInfo SolverExpressionParams;
        internal static FieldInfo SolverControllers;
        internal static FieldInfo SolverMenuService;

        internal static Type SolverOutputType;                // ParameterCompressorSolverOutput
        internal static FieldInfo OutputDecision;
        internal static FieldInfo OutputOptions;
        internal static Type SelectionOptionsType;            // ParamSelectionOptions
        internal static FieldInfo OptionsAllowedMenuTypes;

        internal static MethodInfo CompressorApply;           // ParameterCompressorService.Apply()
        internal static Type AvatarControllerType;            // VF.Utils.VFAvatarController
        internal static MethodInfo LayerBuildLayer;           // BuildLayer(OptimizationDecision, VFAvatarController)

        internal static MethodInfo ExpressionParamsSnapshot;  // ExpressionParamsService.GetSnapshot() → Parameter[]
        internal static MethodInfo ExpressionParamsTotalCost; // ExpressionParamsService.CalcTotalCost()
        internal static MethodInfo GetMaxCost;                // static ExpressionParamsService.GetMaxCost()

        internal static MethodInfo ControllersGetAll;         // ControllersService.GetAllUsedControllers()
        internal static MethodInfo MenuGetReadOnly;
        internal static PropertyInfo ControllerLayers;
        internal static MethodInfo LayerGetDrivers;           // VFLayer.GetBehaviours<VRCAvatarParameterDriver>()

        internal static MethodInfo CompressorMenuItemGet;     // CompressorMenuItem.Get()

        internal static MethodInfo ClipSetAap;                // VFClip.SetAap(string, FloatOrObjectCurve)
        internal static MethodInfo FloatToCurve;              // FloatOrObjectCurve.op_Implicit(float)
        internal static MethodInfo CreateUniqueFloat;         // VFAvatarController.CreateUniqueFloat(string, FloatOrBool)

        internal static void EnsureResolved() {
            if (resolved) return;
            resolved = true;

            const BindingFlags any = BindingFlags.Instance | BindingFlags.Static |
                                     BindingFlags.Public | BindingFlags.NonPublic;
            MethodInfo Unique(Type type, string name, Func<MethodInfo, bool> predicate) =>
                ReflectionUtils.FindUniqueMethod(type, name, predicate);
            Func<MethodInfo, bool> Args(int count) => method => method.GetParameters().Length == count;

            DecisionType = ReflectionUtils.FindType("VF.Service.Compressor.OptimizationDecision");
            if (DecisionType != null) {
                DecisionNumberSlots = DecisionType.GetField("numberSlots", any);
                DecisionBoolSlots = DecisionType.GetField("boolSlots", any);
                DecisionUseBadPriority = DecisionType.GetField("useBadPriorityMethod", any);
                DecisionCompress = DecisionType.GetField("compress", any);
                DecisionGetBatches = Unique(DecisionType, "GetBatches", Args(0));
                DecisionGetBatchCount = Unique(DecisionType, "GetBatchCount", Args(0));
                DecisionGetFinalCost = Unique(DecisionType, "GetFinalCost", Args(1));
                DecisionGetIndexBitCount = Unique(DecisionType, "GetIndexBitCount",
                    method => !method.IsStatic && method.GetParameters().Length == 0);
                DecisionOptimize = Unique(DecisionType, "Optimize", Args(1));
                BatchesItem1 = DecisionGetBatches?.ReturnType.GetField("Item1");
                BatchesItem2 = DecisionGetBatches?.ReturnType.GetField("Item2");
            }

            var solverType = ReflectionUtils.FindType("VF.Service.Compressor.ParameterCompressorSolverService");
            if (solverType != null) {
                SolverPublicSolve = Unique(solverType, "GetParamsToOptimize", Args(0));
                SolverPrivateSolve = Unique(solverType, "GetParamsToOptimize",
                    method => method.GetParameters().Length == 4 || method.GetParameters().Length == 5);
                SolverGetParamsUsedInMenu = Unique(solverType, "GetParamsUsedInMenu", Args(1));
                SolverExpressionParams = solverType.GetField("expressionParams", any);
                SolverControllers = solverType.GetField("controllers", any);
                SolverMenuService = solverType.GetField("menuService", any);
            }

            SolverOutputType = ReflectionUtils.FindType("VF.Service.Compressor.ParameterCompressorSolverOutput");
            OutputDecision = SolverOutputType?.GetField("decision", any);
            OutputOptions = SolverOutputType?.GetField("options", any);
            SelectionOptionsType = ReflectionUtils.FindType(
                "VF.Service.Compressor.ParameterCompressorSolverService+ParamSelectionOptions");
            OptionsAllowedMenuTypes = SelectionOptionsType?.GetField("allowedMenuTypes", any);

            CompressorApply = Unique(ReflectionUtils.FindType("VF.Service.Compressor.ParameterCompressorService"),
                "Apply", Args(0));
            AvatarControllerType = ReflectionUtils.FindType("VF.Utils.VFAvatarController");
            if (AvatarControllerType != null) {
                LayerBuildLayer = Unique(ReflectionUtils.FindType("VF.Service.Compressor.ParameterCompressorLayerService"),
                    "BuildLayer", method => {
                        var parameters = method.GetParameters();
                        return parameters.Length == 2
                               && parameters[0].ParameterType == DecisionType
                               && parameters[1].ParameterType == AvatarControllerType;
                    });
            }

            HasStandardNetworkEncoding = ReflectionUtils.FindMethodWithSignature(
                ReflectionUtils.FindType("VF.Utils.VRCExpressionParameterExtensions"),
                "HasStandardNetworkEncoding", typeof(bool), typeof(VRCExpressionParameters.Parameter));

            var expressionParamsType = ReflectionUtils.FindType("VF.Service.ExpressionParamsService");
            if (expressionParamsType != null) {
                ExpressionParamsSnapshot = ReflectionUtils.FindMethodWithSignature(
                    expressionParamsType, "GetSnapshot", typeof(VRCExpressionParameters.Parameter[]));
                ExpressionParamsTotalCost = ReflectionUtils.FindMethodWithSignature(
                    expressionParamsType, "CalcTotalCost", typeof(int));
                GetMaxCost = Unique(expressionParamsType, "GetMaxCost",
                    method => method.IsStatic && method.GetParameters().Length == 0
                              && method.ReturnType == typeof(int));
            }
            if (SolverExpressionParams != null && SolverExpressionParams.FieldType != expressionParamsType) {
                SolverExpressionParams = null;
            }

            ControllersGetAll = Unique(ReflectionUtils.FindType("VF.Service.ControllersService"),
                "GetAllUsedControllers", Args(0));
            MenuGetReadOnly = Unique(ReflectionUtils.FindType("VF.Service.MenuService"), "GetReadOnlyMenu", Args(0));
            ControllerLayers = ReflectionUtils.FindType("VF.Utils.Controller.VFController")?.GetProperty("layers", any);
            LayerGetDrivers = ReflectionUtils.FindUniqueMethod(
                ReflectionUtils.FindType("VF.Utils.Controller.VFLayer"),
                "GetBehaviours",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly,
                method => method.IsGenericMethodDefinition && method.GetParameters().Length == 0
            )?.MakeGenericMethod(typeof(VRC.SDK3.Avatars.Components.VRCAvatarParameterDriver));

            CompressorMenuItemGet = Unique(ReflectionUtils.FindType("VF.Menu.CompressorMenuItem"), "Get", Args(0));

            ClipSetAap = Unique(ReflectionUtils.FindType("VF.Utils.Controller.VFClip"), "SetAap",
                method => method.GetParameters().Length == 2
                          && method.GetParameters()[0].ParameterType == typeof(string));
            FloatToCurve = ReflectionUtils.FindType("VF.Utils.FloatOrObjectCurve")?
                .GetMethods(BindingFlags.Static | BindingFlags.Public)
                .SingleOrDefault(method => method.Name == "op_Implicit"
                                           && method.GetParameters().Length == 1
                                           && method.GetParameters()[0].ParameterType == typeof(float));
            var floatOrBoolType = ReflectionUtils.FindType("VF.Utils.FloatOrBool");
            CreateUniqueFloat = AvatarControllerType == null || floatOrBoolType == null
                ? null
                : ReflectionUtils.FindMethodWithSignature(AvatarControllerType, "CreateUniqueFloat",
                    ReflectionUtils.FindType("VF.Utils.Controller.VFAParam"), typeof(string), floatOrBoolType);
        }

        /** Members every compressor module needs; call from Install(). */
        internal static void DemandCore() {
            EnsureResolved();
            ReflectionUtils.Demand(DecisionType, "VF.Service.Compressor.OptimizationDecision");
            ReflectionUtils.Demand(DecisionNumberSlots, "OptimizationDecision.numberSlots");
            ReflectionUtils.Demand(DecisionBoolSlots, "OptimizationDecision.boolSlots");
            ReflectionUtils.Demand(DecisionCompress, "OptimizationDecision.compress");
            ReflectionUtils.Demand(DecisionGetBatches, "OptimizationDecision.GetBatches()");
            ReflectionUtils.Demand(DecisionGetBatchCount, "OptimizationDecision.GetBatchCount()");
            ReflectionUtils.Demand(DecisionGetFinalCost, "OptimizationDecision.GetFinalCost(int)");
            ReflectionUtils.Demand(DecisionOptimize, "OptimizationDecision.Optimize(int)");
            ReflectionUtils.Demand(BatchesItem1, "GetBatches return tuple Item1");
            ReflectionUtils.Demand(BatchesItem2, "GetBatches return tuple Item2");
            ReflectionUtils.Demand(CompressorApply, "ParameterCompressorService.Apply()");
        }

        /** Whether the decision opted into VRCFury's legacy layer; always false once it was removed. */
        internal static bool UsesLegacyLayer(object decision) {
            return DecisionUseBadPriority != null && (bool)DecisionUseBadPriority.GetValue(decision);
        }

        /** Arguments for the private solve, with the legacy flag off where the release still takes it. */
        internal static object[] PrivateSolveArgs(object paramz, object allowedTypes, object addDriven, int originalCost) {
            return SolverPrivateSolve.GetParameters().Length == 5
                ? new[] { paramz, allowedTypes, addDriven, originalCost, (object)false }
                : new[] { paramz, allowedTypes, addDriven, (object)originalCost };
        }

        /** Stock's encoding check, or true on VRCFury releases without one. */
        internal static bool CanCompressEncoding(VRCExpressionParameters.Parameter parameter) {
            return HasStandardNetworkEncoding == null
                   || (bool)ReflectionUtils.InvokeUnwrapped(HasStandardNetworkEncoding, null, new object[] { parameter });
        }

        internal static object NewSolverOutput() => Activator.CreateInstance(SolverOutputType);

        internal static object NewSelectionOptions() => Activator.CreateInstance(SelectionOptionsType);
    }
}
