using System;
using System.Collections.Generic;
using UnityEditor;
using Object = UnityEngine.Object;

namespace FuryPlusPlus {
    /**
     * Serialized-reference graph helpers for bake-cache snapshots: find the transient closure of an
     * object graph (Walk), copy it (CloneAll), and point references at the copies (Remap).
     * Object.Instantiate copies an object but shares its references, hence the separate passes.
     * Free of VRCFury/NDMF types so tests can drive it with synthetic objects.
     */
    internal static class ObjectGraphCloner {
        internal enum RefKind {
            /** Keep the reference: a persisted asset, an object inside the prefab. */
            AsIs,
            /** Transient: joins the closure, is cloned and traversed. */
            Clone,
            /** Disqualifying, such as an external scene object. */
            Reject
        }

        internal sealed class WalkResult {
            /** In stable discovery order. */
            internal readonly List<Object> ToClone = new List<Object>();
            internal readonly List<Object> Rejected = new List<Object>();
            internal bool HasRejections => Rejected.Count > 0;
        }

        /**
         * Breadth-first over serialized references from the roots, which are traversed but never
         * classified. Each reference is classified once and only Clone objects are traversed
         * further, so persisted assets never pull in their own dependencies. When `inspect`
         * returns false the object's properties are not read (SerializedObject would visit every
         * vertex and keyframe), but it is still classified.
         */
        internal static WalkResult Walk(IEnumerable<Object> roots, Func<Object, RefKind> classify,
            Func<Object, bool> inspect = null) {
            var result = new WalkResult();
            var seen = new HashSet<Object>();
            var queue = new Queue<Object>();
            foreach (var root in roots) {
                if (root != null) queue.Enqueue(root);
            }
            while (queue.Count > 0) {
                var current = queue.Dequeue();
                if (inspect != null && !inspect(current)) continue;
                using (var serialized = new SerializedObject(current)) {
                    foreach (var property in ObjectReferences(serialized)) {
                        var reference = property.objectReferenceValue;
                        if (reference == null || !seen.Add(reference)) continue;
                        switch (classify(reference)) {
                            case RefKind.Clone:
                                result.ToClone.Add(reference);
                                queue.Enqueue(reference);
                                break;
                            case RefKind.Reject:
                                result.Rejected.Add(reference);
                                break;
                        }
                    }
                }
            }
            return result;
        }

        /**
         * Object.Instantiate each entry, keeping its name (no "(Clone)": snapshot asset names must
         * be stable). Never pass GameObjects: that would clone a whole hierarchy.
         */
        internal static Dictionary<Object, Object> CloneAll(IReadOnlyList<Object> toClone) {
            var map = new Dictionary<Object, Object>();
            foreach (var original in toClone) {
                var copy = Object.Instantiate(original);
                copy.name = original.name;
                map[original] = copy;
            }
            return map;
        }

        /**
         * Rewrite every serialized reference on the targets through the map. Include the copies
         * themselves: they still point at the originals until this runs. m_Script is left alone.
         */
        internal static void Remap(IEnumerable<Object> targets, IReadOnlyDictionary<Object, Object> map,
            Func<Object, bool> inspect = null) {
            foreach (var target in targets) {
                if (target == null || (inspect != null && !inspect(target))) continue;
                using (var serialized = new SerializedObject(target)) {
                    var dirty = false;
                    foreach (var property in ObjectReferences(serialized)) {
                        if (property.propertyPath == "m_Script") continue;
                        var value = property.objectReferenceValue;
                        if (value != null && map.TryGetValue(value, out var replacement)) {
                            property.objectReferenceValue = replacement;
                            dirty = true;
                        }
                    }
                    if (dirty) serialized.ApplyModifiedPropertiesWithoutUndo();
                }
            }
        }

        /** Every object-reference property, as the one shared iterator (do not hold on to it). */
        private static IEnumerable<SerializedProperty> ObjectReferences(SerializedObject serialized) {
            var iterator = serialized.GetIterator();
            var enterChildren = true;
            while (iterator.Next(enterChildren)) {
                enterChildren = EnterChildren(iterator);
                if (iterator.propertyType == SerializedPropertyType.ObjectReference) yield return iterator;
            }
        }

        /** Visiting every element of a primitive or string array is where graph passes burn their time. */
        private static readonly HashSet<string> PrimitiveArrayElements = new HashSet<string> {
            "bool", "byte", "sbyte", "char", "short", "ushort", "int", "uint",
            "long", "ulong", "float", "double", "string",
        };

        private static bool EnterChildren(SerializedProperty property) {
            if (property.propertyType == SerializedPropertyType.ObjectReference) return false;
            if (property.propertyType == SerializedPropertyType.String) return false;
            return !(property.isArray && PrimitiveArrayElements.Contains(property.arrayElementType));
        }
    }
}
