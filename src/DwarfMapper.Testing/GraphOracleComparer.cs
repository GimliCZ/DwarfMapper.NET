// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace DwarfMapper.Testing
{
    /// <summary>
    ///     Plan 19 Part E — graph-aware oracle comparer.
    ///     Two modes:
    ///     (a) Value compare: deep, MaxDepth-guarded, deterministic ordering for sets/dicts so
    ///     HashSet/Dictionary compare stably.
    ///     (b) Topology compare: asserts the target graph's sharing/cycle pattern matches the source's —
    ///     a shared source node produces the same target instance; a cycle is closed. Uses a
    ///     reference-identity visited map so the oracle itself never infinite-loops on cycles.
    /// </summary>
    public static class GraphOracleComparer
    {
        private const int MaxValueDepth = 16;
        private const double FloatEpsilon = 1e-9;

        // ─────────────────────────────────────────────────────────────────────────────
        // (a) VALUE COMPARE
        // ─────────────────────────────────────────────────────────────────────────────

        /// <summary>
        ///     Deep value comparison between two object graphs.
        ///     Sets / dictionaries are compared in deterministic (sorted) order.
        ///     Returns every difference with its member path.
        /// </summary>
        public static IReadOnlyList<string> ValueDiff(object? expected, object? actual, string rootPath = "root")
        {
            var diffs = new List<string>();
            var visited = NewVisitedPairs();
            ValueCompare(rootPath, expected, actual, diffs, 0, visited);
            return diffs;
        }

        /// <summary>Returns true when two graphs are value-equal; false otherwise.</summary>
        public static bool ValueEqual(object? expected, object? actual)
        {
            return ValueDiff(expected, actual).Count == 0;
        }

        /// <summary>Render value diffs as a readable string.</summary>
        public static string RenderValueDiff(IReadOnlyList<string> diffs)
        {
            ArgumentNullException.ThrowIfNull(diffs);

            var sb = new StringBuilder();
            foreach (var d in diffs)
                sb.AppendLine("  " + d);
            return sb.ToString();
        }

        // ─────────────────────────────────────────────────────────────────────────────
        // (b) TOPOLOGY COMPARE
        // ─────────────────────────────────────────────────────────────────────────────

        /// <summary>
        ///     Topology comparison: assert that each distinct source reference maps to exactly
        ///     one target reference (sharing preserved), and that cycles are closed.
        ///     <para>
        ///         The oracle walks the source graph and target graph in lock-step. On revisiting a
        ///         source node that was already seen, it asserts the corresponding target node is the
        ///         same instance as last time (ReferenceEquals). This catches both
        ///         sharing (shared source node → same target instance) and cycles (back-edge returns
        ///         to the already-registered target).
        ///     </para>
        ///     Returns a list of topology violations; empty list = topology preserved.
        /// </summary>
        public static IReadOnlyList<string> TopologyDiff(object? srcRoot, object? tgtRoot, string rootPath = "root")
        {
            var violations = new List<string>();
            // src_id → target object (reference equality on keys)
            var srcToTgt = new Dictionary<object, object>(ReferenceEqualityComparer.Instance);
            TopologyCompare(rootPath, srcRoot, tgtRoot, srcToTgt, violations, 0);
            return violations;
        }

        /// <summary>Returns true when topology is preserved; false otherwise.</summary>
        public static bool TopologyPreserved(object? srcRoot, object? tgtRoot)
        {
            return TopologyDiff(srcRoot, tgtRoot).Count == 0;
        }

        /// <summary>Render topology diffs as a readable string.</summary>
        public static string RenderTopologyDiff(IReadOnlyList<string> violations)
        {
            ArgumentNullException.ThrowIfNull(violations);

            var sb = new StringBuilder();
            foreach (var v in violations)
                sb.AppendLine("  TOPOLOGY: " + v);
            return sb.ToString();
        }

        // ─────────────────────────────────────────────────────────────────────────────
        // Cross-type value compare (for src/dst with different but structurally-identical types)
        // ─────────────────────────────────────────────────────────────────────────────

        /// <summary>
        ///     Value diff between two objects of potentially-different runtime types.
        ///     Compares scalar and collection members by name; handles type divergence
        ///     (e.g. int→long widening) by comparing the numeric underlying value.
        /// </summary>
        public static IReadOnlyList<string> CrossTypeDiff(
            object? expected,
            object? actual,
            Type? expectedType = null,
            Type? actualType = null,
            string rootPath = "root")
        {
            var diffs = new List<string>();
            CrossTypeCompare(rootPath,
                expected,
                expectedType,
                actual,
                actualType,
                diffs,
                0,
                NewVisitedPairs());
            return diffs;
        }

        // ─────────────────────────────────────────────────────────────────────────────
        // (c) FLATTEN-GRAPH ORACLE
        // ─────────────────────────────────────────────────────────────────────────────

        /// <summary>
        ///     Oracle for [FlattenGraph] mappers. Given the source entry node and the
        ///     flat result list, verifies:
        ///     (a) result count == BFS-reachable node count from srcEntry (reference equality),
        ///     (b) every result node's properties that ARE navigation edges (reference to same
        ///     node type or assignable) are null (topology degraded).
        ///     Returns a list of violation strings; empty = oracle passes.
        ///     <paramref name="srcEntry" /> — the entry node of the source graph.
        ///     <paramref name="resultNodes" /> — the flat result collection (IEnumerable).
        ///     <paramref name="nodeBaseType" /> — the common base type of source nodes.
        ///     <paramref name="dtoBaseType" /> — the common base type of result DTOs.
        /// </summary>
        public static IReadOnlyList<string> FlattenGraphDiff(
            object? srcEntry,
            IEnumerable? resultNodes,
            Type nodeBaseType,
            Type dtoBaseType)
        {
            ArgumentNullException.ThrowIfNull(nodeBaseType);

            ArgumentNullException.ThrowIfNull(dtoBaseType);

            var violations = new List<string>();

            // (a) Compute BFS-reachable set from srcEntry (reference equality)
            var reachable = new HashSet<object>(ReferenceEqualityComparer.Instance);
            if (srcEntry is not null)
            {
                var queue = new Queue<object>();
                queue.Enqueue(srcEntry);
                while (queue.Count > 0)
                {
                    var current = queue.Dequeue();
                    if (!reachable.Add(current))
                    {
                        continue; // already visited
                    }

                    // Enqueue all properties that are node-typed edges
                    foreach (var p in current.GetType().GetProperties(
                                 BindingFlags.Public | BindingFlags.Instance))
                    {
                        if (!p.CanRead || p.GetIndexParameters().Length != 0)
                        {
                            continue;
                        }

                        var val = p.GetValue(current);
                        if (val is null)
                        {
                            continue;
                        }

                        EnqueueEdgeValue(val, p.PropertyType, nodeBaseType, queue, reachable);
                    }
                }
            }

            var resultList = new List<object>();
            if (resultNodes is not null)
            {
                foreach (var item in resultNodes)
                    if (item is not null)
                    {
                        resultList.Add(item);
                    }
            }

            // (a) Count check
            if (resultList.Count != reachable.Count)
            {
                violations.Add(
                    $"FlattenGraph count mismatch: BFS-reachable={reachable.Count}, result.Count={resultList.Count}");
            }

            // (b) Edge-null check: every result DTO's navigation properties must be null
            foreach (var dto in resultList)
            foreach (var p in dto.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!p.CanRead || p.GetIndexParameters().Length != 0)
                {
                    continue;
                }

                if (!IsNavigationProperty(p.PropertyType, dtoBaseType))
                {
                    continue;
                }

                var val = p.GetValue(dto);
                if (val is not null)
                {
                    violations.Add(
                        $"FlattenGraph edge not degraded: {dto.GetType().Name}.{p.Name} = {val} (expected null)");
                }
            }

            return violations;
        }

        /// <summary>Render FlattenGraphDiff violations as a readable string.</summary>
        public static string RenderFlattenGraphDiff(IReadOnlyList<string> violations)
        {
            ArgumentNullException.ThrowIfNull(violations);

            var sb = new StringBuilder();
            foreach (var v in violations)
                sb.AppendLine("  FLATGRAPH: " + v);
            return sb.ToString();
        }

        // ── FlattenGraph oracle helpers ───────────────────────────────────────────────

        private static void EnqueueEdgeValue(
            object val,
            Type propType,
            Type nodeBaseType,
            Queue<object> queue,
            HashSet<object> visited)
        {
            // Single-reference edge
            if (nodeBaseType.IsAssignableFrom(propType) || propType.IsAssignableFrom(nodeBaseType))
            {
                if (!visited.Contains(val))
                {
                    queue.Enqueue(val);
                }

                return;
            }

            // Collection edge: IEnumerable — enumerate and enqueue node-typed elements
            if (val is IEnumerable enumerable && val is not string)
            {
                foreach (var item in enumerable)
                {
                    if (item is null)
                    {
                        continue;
                    }

                    var itemType = item.GetType();
                    if (nodeBaseType.IsAssignableFrom(itemType) || itemType.IsAssignableFrom(nodeBaseType))
                    {
                        if (!visited.Contains(item))
                        {
                            queue.Enqueue(item);
                        }
                    }
                }

                // Dictionary values — try to get Values property
                var valuesProp = val.GetType().GetProperty("Values");
                if (valuesProp is not null)
                {
                    var values = valuesProp.GetValue(val) as IEnumerable;
                    if (values is not null)
                    {
                        foreach (var v2 in values)
                        {
                            if (v2 is null)
                            {
                                continue;
                            }

                            var vt = v2.GetType();
                            if (nodeBaseType.IsAssignableFrom(vt) || vt.IsAssignableFrom(nodeBaseType))
                            {
                                if (!visited.Contains(v2))
                                {
                                    queue.Enqueue(v2);
                                }
                            }
                        }
                    }
                }
            }
        }

        private static bool IsNavigationProperty(Type propType, Type dtoBaseType)
        {
            // Single-ref navigation
            if (dtoBaseType.IsAssignableFrom(propType) || propType.IsAssignableFrom(dtoBaseType))
            {
                return true;
            }

            // Array navigation
            if (propType.IsArray)
            {
                var elem = propType.GetElementType()!;
                return dtoBaseType.IsAssignableFrom(elem) || elem.IsAssignableFrom(dtoBaseType);
            }

            // Generic collection navigation (e.g. List<DtoBase>)
            if (propType.IsGenericType)
            {
                var args = propType.GetGenericArguments();
                foreach (var arg in args)
                    if (dtoBaseType.IsAssignableFrom(arg) || arg.IsAssignableFrom(dtoBaseType))
                    {
                        return true;
                    }
            }

            return false;
        }

        // ─────────────────────────────────────────────────────────────────────────────
        // Implementation — value compare
        // ─────────────────────────────────────────────────────────────────────────────

        private static void ValueCompare(
            string path,
            object? expected,
            object? actual,
            List<string> diffs,
            int depth,
            Dictionary<object, HashSet<object>> visited)
        {
            if (depth > MaxValueDepth)
            {
                return;
            }

            if (expected is null && actual is null)
            {
                return;
            }

            if (expected is null || actual is null)
            {
                diffs.Add(path + ": expected " + Fmt(expected) + ", actual " + Fmt(actual));
                return;
            }

            var type = expected.GetType();

            if (IsScalar(type))
            {
                if (!ScalarEquals(expected, actual))
                {
                    diffs.Add(path + ": expected " + Fmt(expected) + ", actual " + Fmt(actual));
                }

                return;
            }

            // Cycle guard for reference types
            if (!type.IsValueType && !FirstVisit(visited, expected, actual))
            {
                return; // already compared this pair
            }

            // IEnumerable (including arrays, lists, sets, dicts)
            if (expected is IEnumerable ee && actual is IEnumerable ae)
            {
                // Order matters only when BOTH sides are ordered; if either is a set/dict its iteration order is
                // unspecified, so both get sorted (see ToComparableList).
                var unordered = IsUnorderedCollection(ee) || IsUnorderedCollection(ae);
                var el = ToComparableList(ee, unordered);
                var al = ToComparableList(ae, unordered);
                if (el.Count != al.Count)
                {
                    diffs.Add(path +
                              ".Count: expected " +
                              el.Count.ToString(CultureInfo.InvariantCulture) +
                              ", actual " +
                              al.Count.ToString(CultureInfo.InvariantCulture));
                }

                var n = Math.Min(el.Count, al.Count);
                for (var i = 0; i < n; i++)
                    ValueCompare(path + "[" + i.ToString(CultureInfo.InvariantCulture) + "]",
                        el[i],
                        al[i],
                        diffs,
                        depth + 1,
                        visited);
                return;
            }

            // Object / struct / record: compare all public properties + fields
            foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!p.CanRead || p.GetIndexParameters().Length != 0)
                {
                    continue;
                }

                ValueCompare(path + "." + p.Name,
                    p.GetValue(expected),
                    p.GetValue(actual),
                    diffs,
                    depth + 1,
                    visited);
            }

            foreach (var f in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
                ValueCompare(path + "." + f.Name,
                    f.GetValue(expected),
                    f.GetValue(actual),
                    diffs,
                    depth + 1,
                    visited);
        }

        // ─────────────────────────────────────────────────────────────────────────────
        // Implementation — topology compare
        // ─────────────────────────────────────────────────────────────────────────────

        private static void TopologyCompare(
            string path,
            object? src,
            object? tgt,
            Dictionary<object, object> srcToTgt,
            List<string> violations,
            int depth)
        {
            const int MaxTopoDepth = 64;
            if (depth > MaxTopoDepth)
            {
                return;
            }

            if (src is null && tgt is null)
            {
                return;
            }

            if (src is null || tgt is null)
                // null mismatch is a value issue not a topology issue; skip
            {
                return;
            }

            var srcType = src.GetType();

            // Scalars carry no topology.
            if (IsScalar(srcType))
            {
                return;
            }

            // Value-type structs are not reference-identity tracked (they have value identity), but they can
            // CARRY reference edges — a user struct wrapper around a node, or the KeyValuePair<,> yielded when a
            // dictionary edge is enumerated below. Recurse into their members so cycles/sharing routed through a
            // struct or a dictionary value are still verified (item 17), WITHOUT registering the struct.
            if (srcType.IsValueType)
            {
                TopologyWalkMembers(path, src, srcType, tgt, srcToTgt, violations, depth);
                return;
            }

            // Have we seen this source object before?
            if (srcToTgt.TryGetValue(src, out var registeredTgt))
            {
                // The target must be the SAME instance we registered earlier
                if (!ReferenceEquals(registeredTgt, tgt))
                {
                    violations.Add(
                        $"{path}: shared source node (#{RuntimeHelpers.GetHashCode(src)}) should map to " +
                        $"the same target instance (#{RuntimeHelpers.GetHashCode(registeredTgt)}) " +
                        $"but got a different instance (#{RuntimeHelpers.GetHashCode(tgt)})");
                }

                // Either way, stop recursing — we've already walked this pair
                return;
            }

            // First encounter: register and recurse
            srcToTgt[src] = tgt;

            // Walk IEnumerable members (lists, arrays, sets, and dictionaries — a dictionary yields KeyValuePair
            // structs whose Value edge is reached by the value-type recursion above).
            if (src is IEnumerable se && tgt is IEnumerable te)
            {
                var sl = ToOrderedList(se);
                var tl = ToOrderedList(te);
                var n = Math.Min(sl.Count, tl.Count);
                for (var i = 0; i < n; i++)
                    TopologyCompare(
                        path + "[" + i.ToString(CultureInfo.InvariantCulture) + "]",
                        sl[i],
                        tl[i],
                        srcToTgt,
                        violations,
                        depth + 1);
                return;
            }

            TopologyWalkMembers(path, src, srcType, tgt, srcToTgt, violations, depth);
        }

        /// <summary>
        ///     Walks the public properties + fields of <paramref name="src" />, recursing into each via the
        ///     same-named member on <paramref name="tgt" />. Shared by the reference-node and value-type-struct paths.
        /// </summary>
        private static void TopologyWalkMembers(
            string path,
            object src,
            Type srcType,
            object tgt,
            Dictionary<object, object> srcToTgt,
            List<string> violations,
            int depth)
        {
            foreach (var p in srcType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!p.CanRead || p.GetIndexParameters().Length != 0)
                {
                    continue;
                }

                var sv = p.GetValue(src);
                var tp = tgt.GetType().GetProperty(p.Name, BindingFlags.Public | BindingFlags.Instance);
                var tv = tp is not null && tp.CanRead ? tp.GetValue(tgt) : null;
                TopologyCompare(path + "." + p.Name, sv, tv, srcToTgt, violations, depth + 1);
            }

            foreach (var f in srcType.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                var sv = f.GetValue(src);
                var tf = tgt.GetType().GetField(f.Name, BindingFlags.Public | BindingFlags.Instance);
                var tv = tf is not null ? tf.GetValue(tgt) : null;
                TopologyCompare(path + "." + f.Name, sv, tv, srcToTgt, violations, depth + 1);
            }
        }

        // ─────────────────────────────────────────────────────────────────────────────
        // Implementation — cross-type compare
        // ─────────────────────────────────────────────────────────────────────────────

        /// <summary>True for an enumerable with no elements (a string is a value, not an empty collection).</summary>
        private static bool IsEmptyEnumerable(IEnumerable e)
        {
            if (e is string)
            {
                return false;
            }

            if (e is ICollection c)
            {
                return c.Count == 0;
            }

            var it = e.GetEnumerator();
            try
            {
                return !it.MoveNext();
            }
            finally
            {
                (it as IDisposable)?.Dispose();
            }
        }

        private static void CrossTypeCompare(
            string path,
            object? expected,
            Type? expectedType,
            object? actual,
            Type? actualType,
            List<string> diffs,
            int depth,
            Dictionary<object, HashSet<object>> visited)
        {
            if (depth > MaxValueDepth)
            {
                return;
            }

            if (expected is null && actual is null)
            {
                return;
            }

            // A NULL source collection maps to an EMPTY destination collection: that is DwarfMapper's documented
            // default (NullCollections = NullCollectionStrategy.AsEmpty), not a value-preservation failure. The
            // oracle has to model it, because until the fuzzers generated nulls at all this pair was unreachable and
            // the rule never had to be encoded. (Under an explicit NullCollections = AsNull the mapper yields null,
            // which the null==null case above already accepts — so this is correct for both settings; what it cannot
            // catch is an AsNull mapper wrongly producing empty. Noted deliberately: the alternative is not fuzzing
            // null collections at all, which is strictly worse.)
            if (expected is null && actual is IEnumerable emptyCandidate && IsEmptyEnumerable(emptyCandidate))
            {
                return;
            }

            if (expected is null || actual is null)
            {
                diffs.Add(path + ": expected " + Fmt(expected) + ", actual " + Fmt(actual));
                return;
            }

            // A root call without declared types gets them from its values here; every recursive call passes them.
            expectedType ??= expected.GetType();
            actualType ??= actual.GetType();

            if (IsScalar(expectedType) || IsScalar(actualType))
            {
                // Numeric widening: compare by rounding to the lower-precision type.
                // E.g. float→double: compare (double)(float)actual vs (float)expected — float
                // represents the exact source value; widening to double changes the bit pattern
                // but not the logical value as seen from the float perspective.
                if (IsNumeric(expectedType) && IsNumeric(actualType))
                {
                    try
                    {
                        // Strategy: convert both to the higher-precision type (double) then
                        // round-trip through the SOURCE type's precision for comparison.
                        var srcIsFloat = expectedType == typeof(float);
                        var dstIsDouble = actualType == typeof(double);
                        if (srcIsFloat && dstIsDouble)
                        {
                            // float→double widening: cast actual back to float for comparison
                            var fExpected =
                                (float)Convert.ChangeType(expected, typeof(float), CultureInfo.InvariantCulture);
                            var fActual = (float)Convert.ChangeType(actual, typeof(float), CultureInfo.InvariantCulture);
                            if (Math.Abs(fExpected - fActual) >= 1e-6f)
                            {
                                diffs.Add(path + ": expected " + Fmt(expected) + ", actual " + Fmt(actual));
                            }

                            return;
                        }

                        var ev = Convert.ToDecimal(expected, CultureInfo.InvariantCulture);
                        var av = Convert.ToDecimal(actual, CultureInfo.InvariantCulture);
                        if (ev != av)
                        {
                            diffs.Add(path + ": expected " + Fmt(expected) + ", actual " + Fmt(actual));
                        }
                    }
                    // Not swallowed: a value outside decimal's range (a double infinity or NaN, or a magnitude past
                    // 7.9e28) cannot take the decimal route, so it is compared as the scalar it is, and a difference
                    // is still recorded below.
                    catch (OverflowException)
                    {
                        if (!ScalarEquals(expected, actual))
                        {
                            diffs.Add(path + ": expected " + Fmt(expected) + ", actual " + Fmt(actual));
                        }
                    }

                    return;
                }

                if (expectedType.IsEnum && actualType.IsEnum)
                {
                    var ev = Convert.ToInt64(expected, CultureInfo.InvariantCulture);
                    var av = Convert.ToInt64(actual, CultureInfo.InvariantCulture);
                    if (ev != av)
                    {
                        diffs.Add(path + ": expected " + Fmt(expected) + ", actual " + Fmt(actual));
                    }

                    return;
                }

                if (!ScalarEquals(expected, actual))
                {
                    diffs.Add(path + ": expected " + Fmt(expected) + ", actual " + Fmt(actual));
                }

                return;
            }

            // Cycle guard
            if (!expectedType.IsValueType && !FirstVisit(visited, expected, actual))
            {
                return;
            }

            // Collections
            if (expected is IEnumerable ee && actual is IEnumerable ae)
            {
                // Order matters only when BOTH sides are ordered; if either is a set/dict its iteration order is
                // unspecified, so both get sorted (see ToComparableList).
                var unordered = IsUnorderedCollection(ee) || IsUnorderedCollection(ae);
                var el = ToComparableList(ee, unordered);
                var al = ToComparableList(ae, unordered);
                if (el.Count != al.Count)
                {
                    diffs.Add(path +
                              ".Count: expected " +
                              el.Count.ToString(CultureInfo.InvariantCulture) +
                              ", actual " +
                              al.Count.ToString(CultureInfo.InvariantCulture));
                }

                var n = Math.Min(el.Count, al.Count);
                for (var i = 0; i < n; i++)
                    CrossTypeCompare(path + "[" + i.ToString(CultureInfo.InvariantCulture) + "]",
                        el[i],
                        el[i]?.GetType(),
                        al[i],
                        al[i]?.GetType(),
                        diffs,
                        depth + 1,
                        visited);
                return;
            }

            // Compare properties by name
            foreach (var sp in expectedType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!sp.CanRead || sp.GetIndexParameters().Length != 0)
                {
                    continue;
                }

                var dp = actualType.GetProperty(sp.Name, BindingFlags.Public | BindingFlags.Instance);
                if (dp is null || !dp.CanRead)
                {
                    continue;
                }

                var sv = sp.GetValue(expected);
                var dv = dp.GetValue(actual);
                CrossTypeCompare(path + "." + sp.Name,
                    sv,
                    sv?.GetType(),
                    dv,
                    dv?.GetType(),
                    diffs,
                    depth + 1,
                    visited);
            }

            foreach (var sf in expectedType.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                var df = actualType.GetField(sf.Name, BindingFlags.Public | BindingFlags.Instance);
                if (df is null)
                {
                    continue;
                }

                var sv = sf.GetValue(expected);
                var dv = df.GetValue(actual);
                CrossTypeCompare(path + "." + sf.Name,
                    sv,
                    sv?.GetType(),
                    dv,
                    dv?.GetType(),
                    diffs,
                    depth + 1,
                    visited);
            }
        }

        // ─────────────────────────────────────────────────────────────────────────────
        // Helpers
        // ─────────────────────────────────────────────────────────────────────────────

        private static bool IsScalar(Type t)
        {
            return t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal) || t == typeof(Guid) || t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(TimeSpan);
        }

        private static bool IsNumeric(Type t)
        {
            return t == typeof(byte) || t == typeof(sbyte) || t == typeof(short) || t == typeof(ushort) || t == typeof(int) || t == typeof(uint) || t == typeof(long) || t == typeof(ulong) || t == typeof(float) || t == typeof(double) || t == typeof(decimal);
        }

        private static bool ScalarEquals(object a, object b)
        {
            if (a is double da && b is double db)
            {
                return Math.Abs(da - db) < FloatEpsilon;
            }

            if (a is float fa && b is float fb)
            {
                return Math.Abs(fa - fb) < 1e-6f;
            }

            if (a.GetType().IsEnum && b.GetType().IsEnum)
            {
                return Convert.ToInt64(a, CultureInfo.InvariantCulture) == Convert.ToInt64(b, CultureInfo.InvariantCulture);
            }

            return Equals(a, b);
        }

        /// <summary>
        ///     True when the collection's iteration order is genuinely unspecified (a set or a dictionary), so two
        ///     equal instances may enumerate differently and comparing positionally would be wrong.
        /// </summary>
        private static bool IsUnorderedCollection(object e)
        {
            if (e is IDictionary)
            {
                return true;
            }

            foreach (var i in e.GetType().GetInterfaces())
            {
                if (!i.IsGenericType)
                {
                    continue;
                }

                var gtd = i.GetGenericTypeDefinition();
                if (gtd == typeof(ISet<>) || gtd == typeof(IReadOnlySet<>) || gtd == typeof(IImmutableSet<>) || gtd == typeof(IDictionary<,>) || gtd == typeof(IReadOnlyDictionary<,>) || gtd == typeof(IImmutableDictionary<,>))
                {
                    return true;
                }
            }

            return false;
        }

        // Convert IEnumerable to a list for comparison, sorting ONLY when order is not part of the contract.
        //
        // This used to sort whenever the first element was scalar, which applied SET semantics to every
        // scalar-element collection — including ordered List<T>/T[]. The oracle therefore could not tell a
        // List<int> from a HashSet<int>, so a generator regression that REORDERED a scalar list during mapping
        // still compared equal and the whole fuzz/property suite stayed green. Order preservation for List<T> is a
        // real mapping contract, so "all tests pass" did not imply it held.
        //
        // The ordered/unordered decision must be made JOINTLY by the caller for both sides: mapping a
        // HashSet<int> source to a List<int> destination has an unspecified source order, so both sides must be
        // sorted or the comparison is meaningless. Only when BOTH sides are ordered is position significant.
        //
        // C9: use a structural key for sorting that is float-precision stable — for floats/doubles,
        // format with a high-precision round-trip format ("R") rather than default ToString().
        private static List<object?> ToComparableList(IEnumerable e, bool unordered)
        {
            var list = new List<object?>();
            foreach (var item in e)
                list.Add(item);

            // Sort scalars for stable set comparison — unordered collections only.
            if (unordered && list.Count > 0 && list[0] is not null && IsScalar(list[0]!.GetType()))
            {
                list.Sort((x, y) =>
                {
                    if (x is null && y is null)
                    {
                        return 0;
                    }

                    if (x is null)
                    {
                        return -1;
                    }

                    if (y is null)
                    {
                        return 1;
                    }

                    try
                    {
                        // C9: use a stable sort key — for float/double use "R" (round-trip) format;
                        // for other scalars use InvariantCulture formatting for deterministic order.
                        var xKey = x is float fx ? fx.ToString("R", CultureInfo.InvariantCulture)
                            : x is double dx ? dx.ToString("R", CultureInfo.InvariantCulture)
                            : x is IFormattable fi ? fi.ToString(null, CultureInfo.InvariantCulture)
                            : x.ToString() ?? "";
                        var yKey = y is float fy ? fy.ToString("R", CultureInfo.InvariantCulture)
                            : y is double dy ? dy.ToString("R", CultureInfo.InvariantCulture)
                            : y is IFormattable gi ? gi.ToString(null, CultureInfo.InvariantCulture)
                            : y.ToString() ?? "";
                        return StringComparer.Ordinal.Compare(xKey, yKey);
                    }
                    // A consumer's ToString that throws gives the element no sort key, so it ranks as equal and keeps
                    // its place; the two sides are then compared element by element. That can report a difference
                    // that a successful sort would have avoided, which fails loudly, but it can never pass two
                    // collections that differ.
                    catch (InvalidOperationException)
                    {
                        return 0;
                    }
                    catch (ArgumentException)
                    {
                        return 0;
                    }
                });
            }

            return list;
        }

        // For topology, preserve insertion order (no sorting)
        private static List<object?> ToOrderedList(IEnumerable e)
        {
            var list = new List<object?>();
            foreach (var item in e)
                list.Add(item);
            return list;
        }

        private static string? Fmt(object? o)
        {
            return o switch
            {
                null => "<null>",
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                _ => o.ToString()
            };
        }

        // ─────────────────────────────────────────────────────────────────────────────
        // The cycle guard's visited set: which EXPECTED reference has already been compared with which
        // ACTUAL reference. Both levels compare by reference through the BCL's ReferenceEqualityComparer,
        // so the oracles carry no hand-written equality of their own.
        //
        // This replaced a wrapper struct keyed by RuntimeHelpers.GetHashCode plus a comparer over pairs of
        // it (owner ruling 2026-09-15, T-Q3: "restructurize"). Two of that shape's members could not be
        // reached by any test: the struct's Equals(object) override, which only analyzer rule CA1067
        // required and which the pair comparer never called, and the second half of that comparer's `&&`,
        // which needs two keys sharing one combined hash but differing in their first object - an identity
        // hash collision no test can construct deterministically.
        // ─────────────────────────────────────────────────────────────────────────────

        private static Dictionary<object, HashSet<object>> NewVisitedPairs()
        {
            return new Dictionary<object, HashSet<object>>(ReferenceEqualityComparer.Instance);
        }

        /// <summary>
        ///     Records that <paramref name="expected" /> is being compared with <paramref name="actual" />, and
        ///     reports whether that pair of references is new. A repeat is a cycle, and the caller returns.
        /// </summary>
        private static bool FirstVisit(Dictionary<object, HashSet<object>> visited, object expected, object actual)
        {
            if (!visited.TryGetValue(expected, out var partners))
            {
                partners = new HashSet<object>(ReferenceEqualityComparer.Instance);
                visited.Add(expected, partners);
            }

            return partners.Add(actual);
        }
    }
}
