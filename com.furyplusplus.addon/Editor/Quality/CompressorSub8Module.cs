using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using HarmonyLib;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDKBase;
using DriverEntry = VRC.SDKBase.VRC_AvatarParameterDriver.Parameter;

namespace FuryPlusPlus {
    /**
     * Packs two listed float params into one 8-bit int sync lane at 4-bit precision each.
     *
     * Send: an always-on direct blendtree quantizes both floats through plateau step trees
     * that sum into one AAP (hi*16 + lo); the batch's send driver copies that AAP into the
     * int slot instead of the stock full-precision value.
     * Receive: a 256-child decode tree in a layer BEFORE the compressor layer splits the slot
     * into two decoded AAPs; a one-frame interstitial state after the batch's receive state
     * copies them onto the originals (the extra frame lets the decode tree see the new slot).
     *
     * Deliberate exception to fail-open: once GetBatches has reserved a shared lane, failed
     * surgery would upload params that never sync, so it fails the build instead
     * (validate-then-mutate makes that effectively unreachable).
     *
     * Known deltas: packed params send live values instead of latched ones, and received
     * values apply at their batch instead of at cycle end.
     */
    internal sealed class CompressorSub8Module : Module<CompressorSub8Module> {
        internal static readonly ModuleListOption PrecisionList = new ModuleListOption(
            "precisionList", "Precision list (float params to 4-bit pack)",
            "Semicolon-separated wildcard patterns of float parameters to pack in pairs at " +
            "4-bit precision. 16 steps is visible on radials — list only params where that's " +
            "acceptable.");

        private static readonly ModuleListOption[] AllListOptions = { PrecisionList };

        internal override string Id => "compressorSub8";
        internal override string DisplayName => "Compressor: 4-bit float pairs (opt-in list)";
        internal override ModuleKind Kind => ModuleKind.Quality;
        internal override string SettingsGroup => "Parameter compressor (sync bits)";
        internal override string Description =>
            "Packs pairs of listed float parameters into one int sync lane at 4-bit precision " +
            "each (16 steps — visible on radials, so list only params where that's acceptable). " +
            "Inert until the precision list below is filled. Quest uploads of the same avatar " +
            "need FuryPlusPlus with the same list.";

        internal override IReadOnlyList<ModuleListOption> ListOptions => AllListOptions;

        internal override (string Text, string Tooltip)? ReportGain(Estimators.Result? analysis) {
            return CompressorScope.ReportedSub8Pairs > 0
                ? ($"{CompressorScope.ReportedSub8Pairs} float pairs → 4 bits last bake", CompressorScope.Sub8Stats)
                : ((string, string)?)null;
        }

        internal override string ReportStats() => CompressorScope.Sub8Stats;
        internal override void ResetStats() => CompressorScope.ResetStats();

        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            CompressorScope.EnsureInstalled(harmony);
            Sub8Surgery.Resolve();
            harmony.Patch(
                CompressorCompat.LayerBuildLayer,
                postfix: new HarmonyMethod(typeof(CompressorSub8Module), nameof(BuildLayerPostfix))
            );
        }

        // No try/catch: a surgery failure must fail the build (see the class comment).
        private static void BuildLayerPostfix(object __0, object __1) {
            if (!CompressorScope.RunActive || !CompressorScope.Sub8Active) return;
            Sub8Surgery.Run(__0, __1);
        }
    }

    internal static class Sub8Surgery {
        private static System.Reflection.MethodInfo driverBehavioursAdd;
        private static System.Reflection.MethodInfo driverBehavioursGet;

        internal static void Resolve() {
            CompressorCompat.DemandCore();
            ReflectionUtils.Demand(CompressorCompat.LayerBuildLayer,
                "ParameterCompressorLayerService.BuildLayer(decision, controller)");
            ReflectionUtils.Demand(CompressorCompat.AvatarControllerType, "VF.Utils.VFAvatarController");
            ReflectionUtils.Demand(CompressorCompat.DecisionGetIndexBitCount, "OptimizationDecision.GetIndexBitCount()");
            ReflectionUtils.Demand(CompressorCompat.CreateUniqueFloat,
                "VFAvatarController.CreateUniqueFloat(string, FloatOrBool)");

            ToggleTreeCompat.EnsureResolved();
            ReflectionUtils.Demand(ToggleTreeCompat.GetLayers, "VFController.GetLayers()");
            ReflectionUtils.Demand(ToggleTreeCompat.NewLayer, "VFAvatarController.NewLayer(string, int)");
            ReflectionUtils.Demand(ToggleTreeCompat.ControllerOne, "VFAvatarController.One()");
            ReflectionUtils.Demand(ToggleTreeCompat.ControllerGetOrCreateFloat,
                "VFController.GetOrCreateFloat(string, FloatOrBool)");
            ToggleTreeCompat.DemandDetachedParam();
            ReflectionUtils.Demand(ToggleTreeCompat.NewState, "VFLayer.NewState(string)");
            ReflectionUtils.Demand(ToggleTreeCompat.StateWithAnimation, "VFState.WithAnimation(VFMotion)");
            ReflectionUtils.Demand(ToggleTreeCompat.LayerStateMachine, "VFLayer.stateMachine");
            ReflectionUtils.Demand(ToggleTreeCompat.LayerName, "VFLayer.name");
            ReflectionUtils.Demand(ToggleTreeCompat.LayerGetId, "VFLayer.GetLayerId()");
            ReflectionUtils.Demand(ToggleTreeCompat.SmStates, "VFStateMachine.states");
            ReflectionUtils.Demand(ToggleTreeCompat.StateName, "VFState.name");
            ReflectionUtils.Demand(ToggleTreeCompat.StateBehaviours, "VFState.behaviours");
            ReflectionUtils.Demand(ToggleTreeCompat.StateTransitions, "VFState.transitions");
            ReflectionUtils.Demand(ToggleTreeCompat.StateWriteDefaults, "VFState.writeDefaultValues");
            ReflectionUtils.Demand(ToggleTreeCompat.TransitionType, "VF.Utils.Controller.VFTransition");
            ReflectionUtils.Demand(ToggleTreeCompat.TrConditions, "VFTransitionBase.conditions");
            ReflectionUtils.Demand(ToggleTreeCompat.TrDestinationState, "VFTransitionBase.destinationState");
            ReflectionUtils.Demand(ToggleTreeCompat.TrHasExitTime, "VFTransition.hasExitTime");
            ReflectionUtils.Demand(ToggleTreeCompat.TrDuration, "VFTransition.duration");
            ReflectionUtils.Demand(ToggleTreeCompat.TrHasFixedDuration, "VFTransition.hasFixedDuration");
            ReflectionUtils.Demand(ToggleTreeCompat.BehavioursAdd, "VFBehaviourContainer.AddBehaviour<T>()");
            ReflectionUtils.Demand(ToggleTreeCompat.BehavioursGet, "VFBehaviourContainer.GetBehaviours<T>()");
            ReflectionUtils.Demand(ToggleTreeCompat.TreeCreate, "VFTree.Create(name, type, param, paramY)");
            ReflectionUtils.Demand(ToggleTreeCompat.TreeChildType, "VF.Utils.Controller.VFTreeChild");
            ReflectionUtils.Demand(ToggleTreeCompat.TreeAddChild, "VFTree.AddChild(child)");
            ReflectionUtils.Demand(ToggleTreeCompat.ChildMotion, "VFTreeChild.motion");
            ReflectionUtils.Demand(ToggleTreeCompat.ChildThreshold, "VFTreeChild.threshold");
            ReflectionUtils.Demand(ToggleTreeCompat.ChildDirectBlendParameter, "VFTreeChild.directBlendParameter");
            driverBehavioursAdd = ToggleTreeCompat.CloseBehavioursAdd(typeof(VRCAvatarParameterDriver));
            driverBehavioursGet = ToggleTreeCompat.CloseBehavioursGet(typeof(VRCAvatarParameterDriver));
            ReflectionUtils.Demand(CompressorCompat.ClipSetAap, "VFClip.SetAap(name, curve)");
            ReflectionUtils.Demand(CompressorCompat.FloatToCurve, "FloatOrObjectCurve.op_Implicit(float)");
        }

        private static Exception Fail(string message) {
            return new Exception("FuryPlusPlus sub-8-bit packing: " + message);
        }

        private sealed class PairPlan {
            internal VRCExpressionParameters.Parameter Rep;
            internal VRCExpressionParameters.Parameter Partner;
            internal int BatchNum;
            internal VRCAvatarParameterDriver SendDriver;
            internal DriverEntry SendEntry;
            // Copies rep into a rounding scratch just for SendEntry (batch 0 on newer releases); else empty.
            internal List<DriverEntry> SendPrelude;
            internal object ReceiveState;
            internal VRCAvatarParameterDriver ReceiveDriver;
            internal List<DriverEntry> ReceiveChain;
            internal VRCAvatarParameterDriver UnlatchDriver;   // null when rep is in the last batch
            internal List<DriverEntry> UnlatchChain;
            internal string SlotParamName;
            internal string PackedAap;
            internal string HiOutAap;
            internal string LoOutAap;
        }

        internal static void Run(object decision, object controller) {
            var pairs = CompressorScope.ComputeSub8Pairs(
                (IList<VRCExpressionParameters.Parameter>)CompressorCompat.DecisionCompress.GetValue(decision));
            if (pairs.Count == 0) return;
            if (CompressorCompat.UsesLegacyLayer(decision)) return;

            // Gather everything first; throw (failing the build) before any mutation.
            var batches = CompressorCompat.DecisionGetBatches.Invoke(decision, null);
            var numberBatches = (List<List<VRCExpressionParameters.Parameter>>)
                CompressorCompat.BatchesItem1.GetValue(batches);
            var boolBatches = (List<List<VRCExpressionParameters.Parameter>>)
                CompressorCompat.BatchesItem2.GetValue(batches);
            var batchCount = Math.Max(numberBatches.Count, boolBatches.Count);
            var indexBitCount = (int)CompressorCompat.DecisionGetIndexBitCount.Invoke(decision, null);

            var (compressorLayer, compressorMachine) = FindCompressorLayer(controller);

            var plans = new List<PairPlan>();
            foreach (var (rep, partner) in pairs) {
                var batchNum = numberBatches.FindIndex(batch => batch.Contains(rep));
                if (batchNum < 0) {
                    throw Fail($"'{rep.name}' not found in any compressor batch. " +
                               "Remove it from the precision list or disable the module.");
                }
                plans.Add(BuildPlan(compressorMachine, rep, partner, batchNum,
                    numberBatches[batchNum].IndexOf(rep), batchCount, indexBitCount));
            }

            foreach (var plan in plans) {
                plan.PackedAap = MakeAap(controller, $"FPP/Sub8/{plan.Rep.name}+{plan.Partner.name}",
                    QuantizeIndex(plan.Rep.defaultValue) * 16 + QuantizeIndex(plan.Partner.defaultValue));
                plan.HiOutAap = MakeAap(controller, $"FPP/Sub8/{plan.Rep.name}/decoded",
                    DecodeValue(QuantizeIndex(plan.Rep.defaultValue)));
                plan.LoOutAap = MakeAap(controller, $"FPP/Sub8/{plan.Partner.name}/decoded",
                    DecodeValue(QuantizeIndex(plan.Partner.defaultValue)));

                // Send the packed AAP into the same slot; the interstitial state replaces the stock receive.
                plan.SendEntry.source = plan.PackedAap;
                plan.SendEntry.convertRange = false;
                RemoveEntries(plan.SendDriver, plan.SendPrelude);
                RemoveEntries(plan.ReceiveDriver, plan.ReceiveChain);
                if (plan.UnlatchDriver != null) RemoveEntries(plan.UnlatchDriver, plan.UnlatchChain);
            }

            // VFAvatarController.One(): a never-driven float defaulting to 1. It is both the
            // direct-tree weight and, as `One > 0`, VRCFury's Always() condition.
            var oneParam = ToggleTreeCompat.ParamName(
                ReflectionUtils.InvokeUnwrapped(ToggleTreeCompat.ControllerOne, controller, null));
            InsertDecodeStates(compressorLayer, plans, oneParam);

            DeclareTreeInputs(controller, plans.SelectMany(plan => new[] {
                (plan.Rep.name, plan.Rep.defaultValue),
                (plan.Partner.name, plan.Partner.defaultValue),
                (plan.SlotParamName, 0f)
            }));
            BuildEncodeLayer(controller, plans, oneParam);
            BuildDecodeLayer(controller, compressorLayer, plans, oneParam);
        }

        /**
         * Declares the encode/decode tree inputs (originals and the int slot) as floats on the
         * compressor's controller: an undeclared blend tree parameter reads 0 in game, and stock
         * declares none of them there. An existing declaration keeps its default; an int or bool
         * one becomes a float, as VRCFury's own type repair would make it.
         */
        internal static void DeclareTreeInputs(object controller, IEnumerable<(string Name, float Default)> inputs) {
            foreach (var (name, def) in inputs) {
                ReflectionUtils.InvokeUnwrapped(ToggleTreeCompat.ControllerGetOrCreateFloat, controller,
                    new[] { name, ToggleTreeCompat.FloatOrBool(def) });
            }
        }

        private static PairPlan BuildPlan(object machine, VRCExpressionParameters.Parameter rep,
            VRCExpressionParameters.Parameter partner, int batchNum, int slotNum, int batchCount, int indexBitCount) {
            var titleId = TitleId(batchNum, indexBitCount);
            var sendState = FindState(machine, titleId, receive: false);
            var receiveState = FindState(machine, titleId, receive: true);
            var where = $"'{rep.name}' (batch {batchNum}, slot {slotNum})";
            var lastBatch = batchNum == batchCount - 1;
            var plan = LocateEntries(SingleDriver(sendState), SingleDriver(receiveState),
                rep.name, slotNum, batchNum == 0, lastBatch, where);
            plan.Rep = rep;
            plan.Partner = partner;
            plan.BatchNum = batchNum;
            plan.ReceiveState = receiveState;
            if (!lastBatch) {
                // The receive wrote a latch that the last batch's receive state copies onto the
                // original; that copy must go too, or it would overwrite the decoded value.
                var unlatchState = FindState(machine, TitleId(batchCount - 1, indexBitCount), receive: true);
                plan.UnlatchDriver = SingleDriver(unlatchState);
                plan.UnlatchChain = CopyChain(plan.UnlatchDriver, plan.ReceiveChain[0].name, rep.name,
                    $"unlatch of {where}");
            }
            return plan;
        }

        /**
         * Finds the stock driver entries for one compressed float by name, not position: newer
         * releases write one to three entries per parameter depending on its network encoding.
         */
        private static PairPlan LocateEntries(VRCAvatarParameterDriver sendDriver, VRCAvatarParameterDriver receiveDriver,
            string repName, int slotNum, bool firstBatch, bool lastBatch, string where) {
            var sendEntry = SingleCopy(sendDriver, entry => IsNumberSlot(entry.name, slotNum),
                $"send copy into the slot for {where}");
            var slotName = sendEntry.name;
            var sendPrelude = new List<DriverEntry>();
            if (sendEntry.source != repName) {
                // Batch 0 of newer releases: rep -> rounding scratch -> slot. Later batches send
                // a latch the first send state filled; that latch stays.
                var index = sendDriver.parameters.IndexOf(sendEntry);
                var previous = index > 0 ? sendDriver.parameters[index - 1] : null;
                if (previous != null && previous.type == VRC_AvatarParameterDriver.ChangeType.Copy
                    && previous.source == repName && previous.name == sendEntry.source) {
                    sendPrelude.Add(previous);
                } else if (firstBatch) {
                    throw Fail($"send copy for {where} does not match the expected layout.");
                }
            }

            return new PairPlan {
                SendDriver = sendDriver,
                SendEntry = sendEntry,
                SendPrelude = sendPrelude,
                ReceiveDriver = receiveDriver,
                SlotParamName = slotName,
                ReceiveChain = lastBatch
                    ? CopyChain(receiveDriver, slotName, repName, $"final-batch receive of {where}")
                    : new List<DriverEntry> {
                        SingleCopy(receiveDriver, entry => entry.source == slotName, $"receive copy for {where}")
                    }
            };
        }

        /** Test entry point for the entry lookup on a single batch that both sends and unlatches. */
        internal static (DriverEntry Send, List<DriverEntry> SendPrelude, List<DriverEntry> Receive) LocateForTest(
            VRCAvatarParameterDriver sendDriver, VRCAvatarParameterDriver receiveDriver, string repName, int slotNum) {
            var plan = LocateEntries(sendDriver, receiveDriver, repName, slotNum, true, true, repName);
            return (plan.SendEntry, plan.SendPrelude, plan.ReceiveChain);
        }

        /** VRCFury's int slot names end in SyncDataNum{n} (VF{feature}_ or VF_{hash}_ prefixed). */
        internal static bool IsNumberSlot(string name, int slotNum) {
            return name != null && Regex.IsMatch(name, $"(^|_)SyncDataNum{slotNum}$");
        }

        private static DriverEntry SingleCopy(VRCAvatarParameterDriver driver, Func<DriverEntry, bool> match,
            string what) {
            var found = driver.parameters
                .Where(entry => entry.type == VRC_AvatarParameterDriver.ChangeType.Copy && match(entry))
                .ToList();
            if (found.Count != 1) throw Fail($"expected one {what}, found {found.Count}.");
            return found[0];
        }

        /**
         * The consecutive copies that carry one value from `source` to `destination`: a single
         * copy, or VRCFury's decode/re-encode/decode chain through shared scratch values when
         * the local declaration differs from the desktop wire format.
         */
        internal static List<DriverEntry> CopyChain(VRCAvatarParameterDriver driver, string source, string destination,
            string what) {
            var entries = driver.parameters;
            var chain = new List<DriverEntry> { SingleCopy(driver, entry => entry.source == source, what) };
            var index = entries.IndexOf(chain[0]);
            while (chain[chain.Count - 1].name != destination) {
                index++;
                var next = index < entries.Count ? entries[index] : null;
                if (next == null || chain.Count >= 3
                    || next.type != VRC_AvatarParameterDriver.ChangeType.Copy
                    || next.source != chain[chain.Count - 1].name) {
                    throw Fail($"{what} does not end in '{destination}' as expected.");
                }
                chain.Add(next);
            }
            return chain;
        }

        // ---- compressor layer surgery ----

        /** The compressor's VFLayer and its state machine; the last match wins. */
        private static (object Layer, object Machine) FindCompressorLayer(object controller) {
            (object, object) found = (null, null);
            foreach (var layer in (IEnumerable)ToggleTreeCompat.GetLayers.Invoke(controller, null)) {
                var name = (string)ToggleTreeCompat.LayerName.GetValue(layer);
                if (name == null || !name.EndsWith("Parameter Compressor")) continue;
                var machine = ToggleTreeCompat.LayerStateMachine.GetValue(layer);
                if (machine != null) found = (layer, machine);
            }
            if (found.Item1 == null) throw Fail("Parameter Compressor layer not found.");
            return found;
        }

        private static string TitleId(int batchNum, int indexBitCount) {
            var syncId = batchNum + 1;
            return string.Concat(Enumerable.Range(0, indexBitCount)
                .Select(i => (syncId & (1 << (indexBitCount - 1 - i))) > 0 ? "1" : "0"));
        }

        private static string StateName(object state) => (string)ToggleTreeCompat.StateName.GetValue(state);

        private static object FindState(object machine, string titleId, bool receive) {
            var marker = $"({titleId}):";
            var matches = ToggleConversionRuntime.StatesOf(machine)
                .Where(state => state != null && StateName(state) is string name
                                && name.Contains(marker)
                                && (receive ? name.StartsWith("Receive") : name.Contains("Send"))
                                && !name.StartsWith("FPP"))
                .ToList();
            if (matches.Count != 1) {
                throw Fail($"expected exactly one {(receive ? "receive" : "send")} state for sync id " +
                           $"{titleId}, found {matches.Count}.");
            }
            return matches[0];
        }

        /**
         * The parameter drivers in a VFBehaviourContainer. It holds VFBehaviour wrappers, so an
         * OfType over the container would silently match nothing. Each driver is the wrapper's
         * own instance, which Save clones, so mutating it reaches the built controller.
         */
        private static List<VRCAvatarParameterDriver> Drivers(object container) {
            return ((IEnumerable)driverBehavioursGet.Invoke(container, null)).Cast<VRCAvatarParameterDriver>().ToList();
        }

        private static VRCAvatarParameterDriver SingleDriver(object state) {
            var drivers = Drivers(ToggleTreeCompat.StateBehaviours.GetValue(state));
            if (drivers.Count != 1) {
                throw Fail($"expected one parameter driver on '{StateName(state)}', found {drivers.Count}.");
            }
            return drivers[0];
        }

        private static void RemoveEntries(VRCAvatarParameterDriver driver, ICollection<DriverEntry> remove) {
            if (remove.Count == 0) return;
            driver.parameters = driver.parameters.Where(existing => !remove.Contains(existing)).ToList();
        }

        /**
         * Adds one interstitial state after each affected batch's receive state: the receive
         * state's outgoing transitions move onto it, and the receive state advances there
         * unconditionally after one frame, by which time the decode layer has seen the slot.
         */
        private static void InsertDecodeStates(object compressorLayer, List<PairPlan> plans, string oneParam) {
            foreach (var group in plans.GroupBy(plan => plan.BatchNum)) {
                var receiveState = group.First().ReceiveState;
                var decodeState = ReflectionUtils.InvokeUnwrapped(
                    ToggleTreeCompat.NewState, compressorLayer, new object[] { $"FPP Apply ({group.Key})" });
                ToggleTreeCompat.StateWriteDefaults.SetValue(
                    decodeState, ToggleTreeCompat.StateWriteDefaults.GetValue(receiveState));

                var decodeContainer = ToggleTreeCompat.StateBehaviours.GetValue(decodeState);
                ReflectionUtils.InvokeUnwrapped(driverBehavioursAdd, decodeContainer, new object[] { null });
                var driver = Drivers(decodeContainer).Single();
                driver.localOnly = false;
                foreach (var plan in group) {
                    driver.parameters.Add(new DriverEntry {
                        type = VRC_AvatarParameterDriver.ChangeType.Copy, source = plan.HiOutAap, name = plan.Rep.name
                    });
                    driver.parameters.Add(new DriverEntry {
                        type = VRC_AvatarParameterDriver.ChangeType.Copy, source = plan.LoOutAap, name = plan.Partner.name
                    });
                }

                // Both transition lists are live, so edit in place.
                var receiveTransitions = (IList)ToggleTreeCompat.StateTransitions.GetValue(receiveState);
                var decodeTransitions = (IList)ToggleTreeCompat.StateTransitions.GetValue(decodeState);
                var moved = receiveTransitions.Cast<object>().ToList();
                receiveTransitions.Clear();
                foreach (var transition in moved) decodeTransitions.Add(transition);

                var advance = ToggleTreeCompat.NewTransition();
                ToggleTreeCompat.TrHasFixedDuration.SetValue(advance, true);
                ToggleTreeCompat.TrDestinationState.SetValue(advance, decodeState);
                ToggleTreeCompat.TrHasExitTime.SetValue(advance, false);
                ToggleTreeCompat.TrDuration.SetValue(advance, 0f);
                ToggleTreeCompat.TrConditions.SetValue(advance, new[] {
                    new AnimatorCondition { mode = AnimatorConditionMode.Greater, threshold = 0, parameter = oneParam }
                });
                receiveTransitions.Add(advance);
            }
        }

        // ---- quantization: 16 plateaus across -1..1 ----

        /** Where the quantized index switches to k. */
        private static float Boundary(int k) {
            return (k - 0.5f) / 7.5f - 1f;
        }

        internal static int QuantizeIndex(float value) {
            var index = (int)Math.Round((Mathf.Clamp(value, -1f, 1f) + 1f) / 2f * 15f, MidpointRounding.AwayFromZero);
            return Mathf.Clamp(index, 0, 15);
        }

        internal static float DecodeValue(int index) {
            return index / 15f * 2f - 1f;
        }

        // ---- encode / decode layers ----

        private static string MakeAap(object controller, string name, float def) {
            return ToggleTreeCompat.ParamName(ReflectionUtils.InvokeUnwrapped(CompressorCompat.CreateUniqueFloat,
                controller, new[] { name, ToggleTreeCompat.FloatOrBool(def) }));
        }

        /** An in-memory VFClip writing AAPs at constant values. */
        private static object AapClip(string name, params (string Param, float Value)[] curves) {
            var clip = ToggleTreeCompat.NewEmptyClip(name);
            foreach (var (param, value) in curves) {
                var curve = CompressorCompat.FloatToCurve.Invoke(null, new object[] { value });
                ReflectionUtils.InvokeUnwrapped(CompressorCompat.ClipSetAap, clip, new object[] { param, curve });
            }
            return clip;
        }

        /** VFTree.Create already turns off automatic thresholds and normalized blend values. */
        private static object NewTree(string name, BlendTreeType type, string blendParam) {
            return ToggleTreeCompat.TreeCreate.Invoke(null, new object[] { name, type, blendParam, null });
        }

        private static void AddChild(object tree, object motion, float threshold, string directParam = null) {
            var child = ToggleTreeCompat.NewTreeChild();
            ToggleTreeCompat.ChildMotion.SetValue(child, motion);
            ToggleTreeCompat.ChildThreshold.SetValue(child, threshold);
            if (directParam != null) ToggleTreeCompat.ChildDirectBlendParameter.SetValue(child, directParam);
            ReflectionUtils.InvokeUnwrapped(ToggleTreeCompat.TreeAddChild, tree, new[] { child });
        }

        /** 32-child plateau step tree: quantizes source into contribution*index on the AAP. */
        private static object StepTree(string sourceParam, string aap, float contributionPerIndex) {
            var tree = NewTree($"FPP Sub8 quantize {sourceParam}", BlendTreeType.Simple1D, sourceParam);
            const float epsilon = 1e-4f;
            for (var k = 0; k <= 15; k++) {
                var clip = AapClip($"{aap} = {k}", (aap, k * contributionPerIndex));
                AddChild(tree, clip, k == 0 ? -1f : Boundary(k));
                AddChild(tree, clip, k == 15 ? 1f : Boundary(k + 1) - epsilon);
            }
            return tree;
        }

        private static object NewDbtLayer(object controller, string name, int insertAt) {
            var layer = ReflectionUtils.InvokeUnwrapped(ToggleTreeCompat.NewLayer, controller, new object[] { name, insertAt });
            var state = ReflectionUtils.InvokeUnwrapped(ToggleTreeCompat.NewState, layer, new object[] { "DBT" });
            var root = NewTree("DBT", BlendTreeType.Direct, null);
            ReflectionUtils.InvokeUnwrapped(ToggleTreeCompat.StateWithAnimation, state, new[] { root });
            return root;
        }

        private static void BuildEncodeLayer(object controller, List<PairPlan> plans, string oneParam) {
            var root = NewDbtLayer(controller, "FuryPlusPlus Sub8 Encode", -1);
            foreach (var plan in plans) {
                // Two step trees summing into the packed AAP: hi*16 + lo.
                AddChild(root, StepTree(plan.Rep.name, plan.PackedAap, 16f), 0, oneParam);
                AddChild(root, StepTree(plan.Partner.name, plan.PackedAap, 1f), 0, oneParam);
            }
        }

        private static void BuildDecodeLayer(object controller, object compressorLayer, List<PairPlan> plans, string oneParam) {
            // Inserted at the compressor's index, so it evaluates before it and the decoded AAPs
            // are fresh when the interstitial driver fires.
            var compressorIndex = (int)ReflectionUtils.InvokeUnwrapped(ToggleTreeCompat.LayerGetId, compressorLayer, null);
            var root = NewDbtLayer(controller, "FuryPlusPlus Sub8 Decode", Math.Max(compressorIndex, -1));
            foreach (var plan in plans) {
                var decode = NewTree($"FPP Sub8 decode {plan.SlotParamName}", BlendTreeType.Simple1D, plan.SlotParamName);
                for (var value = 0; value <= 255; value++) {
                    var clip = AapClip($"decode {value}",
                        (plan.HiOutAap, DecodeValue(value >> 4)),
                        (plan.LoOutAap, DecodeValue(value & 15)));
                    AddChild(decode, clip, value);
                }
                AddChild(root, decode, 0, oneParam);
            }
        }
    }
}
