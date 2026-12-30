// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;

namespace DwarfMapper
{
    /// <summary>
    ///     Lightweight context object threaded through recursion-capable auto-synthesized mappers.
    ///     Carries the <see cref="MaxDepth" /> limit used by depth-guarded private methods and,
    ///     when preserve mode is active, a reference-identity dictionary for full object-graph
    ///     reconstruction.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <b>Design (depth-safety):</b> depth is tracked as an immutable <c>int depth</c>
    ///         parameter incremented on each recursive call. No shared mutable state is needed, so there
    ///         is no finally-pairing bug: siblings at the same level all see the same <c>depth</c> argument
    ///         and do not accumulate each other's depth into a shared counter.
    ///     </para>
    ///     <para>
    ///         <b>Reference-identity map (Preserve mode):</b> when <c>preserve: true</c> is passed
    ///         to the constructor, a dictionary keyed by the source INSTANCE (compared by reference, NOT with its own
    ///         equality — CRITICAL to prevent value-equal records from collapsing into one target instance) and by the
    ///         target type its map declares is allocated. Only reference-type source objects are tracked. A source mapped
    ///         to two target types keeps a target of each.
    ///     </para>
    ///     <para>
    ///         When <c>preserve: false</c> (None mode, the default), the dictionary is never allocated —
    ///         zero overhead.
    ///     </para>
    /// </remarks>
    /// <remarks>
    ///     INFRASTRUCTURE, not consumer API. This type is public because GENERATED code in other assemblies
    ///     must construct and thread it; nothing else does. Verified round 27: the only construction sites are
    ///     in the generator's own emitter, which writes <c>new global::DwarfMapper.DwarfRefContext(…)</c> into
    ///     your assembly.
    ///     <para>
    ///         Marked <c>EditorBrowsableState.Never</c> so it stays out of completion lists, and marked
    ///         BEFORE the public surface was promoted to <c>PublicAPI.Shipped.txt</c> — after promotion its
    ///         members become a frozen contract, and freezing one unlabelled would have committed us to an API
    ///         nobody designed as one, on a type whose whole job is cycle bookkeeping for the emitter.
    ///     </para>
    ///     <para>
    ///         The attribute changes no signature: the surface stays exactly as large. What changes is that it
    ///         is now labelled for what it is.
    ///     </para>
    /// </remarks>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public sealed class DwarfRefContext
    {
        /// <summary>
        ///     The absolute hard cap. No <c>MaxDepth</c> value can exceed this, regardless of
        ///     the <c>[DwarfMapper(MaxDepth = N)]</c> attribute.
        /// </summary>
        public const int AbsoluteMaxDepth = DwarfLimits.AbsoluteMaxDepth;

        // ── Identity map for Preserve mode ───────────────────────────────────────────
        private readonly IdentityMap? _identity;

        // ── On-stack guard for OnCycle = SetNull (None mode) ─────────────────────────
        // Tracks the source objects currently being populated on the active mapping stack.
        // A node is added on the way down (TryEnterNode) and removed on the way up (ExitNode,
        // in a finally). When a member points back to a node already on the stack, the mapper
        // returns null instead of recursing → the re-entrant back-edge is broken with null,
        // matching System.Text.Json ReferenceHandler.IgnoreCycles.
        //
        // CRITICAL: as in the identity map a node is an INSTANCE, so this MUST use ReferenceEqualityComparer.Instance —
        // value-equal records are distinct nodes and must NOT collide on the stack.
        //
        // This is a stack-scoped set (not a persistent identity map): a shared but acyclic node
        // (a diamond) leaves the stack before its second parent is visited, so it is mapped again
        // (duplicated) rather than nulled — only true ancestor cycles are broken.
        private readonly HashSet<object>? _onStack;

        /// <summary>
        ///     Initializes a new <see cref="DwarfRefContext" /> with the specified depth limit.
        /// </summary>
        /// <param name="maxDepth">The maximum allowed depth. Clamped to [1, 1000].</param>
        /// <param name="preserve">
        ///     When <c>true</c> (Preserve mode), allocates a reference-identity dictionary
        ///     for full topology reconstruction. When <c>false</c> (None mode, default),
        ///     no dictionary is allocated.
        /// </param>
        /// <param name="setNull">
        ///     When <c>true</c> (None mode with <see cref="OnCycleStrategy.SetNull" />), allocates the
        ///     on-stack guard set used to break reference cycles by nulling the back-edge. Mutually
        ///     exclusive with <paramref name="preserve" /> in practice (Preserve ignores OnCycle).
        /// </param>
        /// <remarks>
        ///     <paramref name="preserve" /> and <paramref name="setNull" /> are adjacent same-typed booleans,
        ///     which is the shape ISSUE-043 and ISSUE-044 were both instances of: a transposed pair compiles
        ///     clean and changes behaviour silently. They are kept optional because the emitter's common case
        ///     passes neither, but round 27 made every emitted call site that DOES pass one pass it BY NAME —
        ///     28 sites read `new DwarfRefContext(10, true)`, which does not say true *what*.
        ///     <para>
        ///         Pinned by <c>RecursionBoundTests</c> and by the generator's own optional-parameter ban
        ///         (<c>ResolverParameterDisciplineTests</c>), which forbids exactly this shape in new code.
        ///     </para>
        /// </remarks>
        public DwarfRefContext(int maxDepth, bool preserve = false, bool setNull = false)
        {
            // Clamp: min 1 (a mapper that immediately throws is not useful), max AbsoluteMaxDepth
            MaxDepth = maxDepth < DwarfLimits.MinMaxDepth ? DwarfLimits.MinMaxDepth
                : maxDepth > DwarfLimits.AbsoluteMaxDepth ? DwarfLimits.AbsoluteMaxDepth
                : maxDepth;
            // In Preserve mode, allocate the identity map upfront so it is ready on first use.
            // Allocating eagerly here lets TryGetReference/SetReference do a single null check
            // instead of a lazy-init branch.
            if (preserve)
            {
                _identity = new IdentityMap();
            }
            // In SetNull mode, allocate the on-stack guard. Preserve takes precedence (cycles are
            // reconstructed, so OnCycle is ignored) — never allocate both.
            else if (setNull)
            {
                _onStack = new HashSet<object>(
                    ReferenceEqualityComparer.Instance);
            }
        }

        /// <summary>
        ///     The configured maximum recursion depth for this mapper invocation.
        ///     Clamped to [1, <see cref="AbsoluteMaxDepth" />].
        /// </summary>
        public int MaxDepth { get; }

        // ── Reference-identity API ────────────────────────────────────────────────────

        /// <summary>
        ///     Attempts to retrieve the target last registered for the given source reference with
        ///     <see cref="SetReference" />, whatever its type. Returns <c>false</c> in None mode (identity map not active)
        ///     or if the source has not been mapped yet.
        /// </summary>
        /// <param name="src">The source object reference. Must not be <c>null</c>.</param>
        /// <param name="existing">When found, the previously registered target object; otherwise <c>null</c>.</param>
        /// <returns><c>true</c> if the source was already mapped; <c>false</c> otherwise.</returns>
        /// <remarks>
        ///     Kept for code generated by earlier versions, which registers a target without its type and casts what it finds
        ///     to its own. Code generated since round 36 calls <see cref="TryGetReference{TTarget}" />, which finds the
        ///     right target when one source was mapped to several types.
        /// </remarks>
        public bool TryGetReference(object src, [NotNullWhen(true)] out object? existing)
        {
            return TryGetReference<object>(src, out existing);
        }

        /// <summary>
        ///     Attempts to retrieve the target registered for the given source reference as a
        ///     <typeparamref name="TTarget" />. Returns <c>false</c> in None mode (identity map not active), or if no map of
        ///     the source to exactly that type has registered one yet.
        /// </summary>
        /// <typeparam name="TTarget">The target type the caller's map declares.</typeparam>
        /// <param name="src">The source object reference. Must not be <c>null</c>.</param>
        /// <param name="existing">When found, the previously registered target; otherwise the default.</param>
        /// <returns><c>true</c> if the source was already mapped to a <typeparamref name="TTarget" />; <c>false</c> otherwise.</returns>
        /// <remarks>
        ///     The type is matched exactly. A target of a type DERIVED from <typeparamref name="TTarget" /> was made by the
        ///     map of another pair, with that pair's configuration and hooks: handing it out made the result depend on which of
        ///     the two members came first, and gave a member what its own map leaves out (round 37, E-12). The type compared is
        ///     the one the registering map declares, not the run-time type of the object, which a factory or a hook may
        ///     have derived from it.
        /// </remarks>
        public bool TryGetReference<TTarget>(object src, [MaybeNullWhen(false)] out TTarget existing)
        {
            if (_identity is not null && _identity.TryGet(src, TypeNumber<TTarget>.Value, out var found))
            {
                existing = (TTarget)found;
                return true;
            }

            existing = default;
            return false;
        }

        /// <summary>
        ///     Registers a (source → target) mapping in the identity map, under no type of its own.
        ///     Must be called BEFORE populating the target's members to break cycles
        ///     (the register-before-populate algorithm).
        ///     A no-op in None mode. Null <paramref name="src" /> or <paramref name="tgt" /> is never inserted.
        /// </summary>
        /// <param name="src">The source object reference. Must not be <c>null</c>.</param>
        /// <param name="tgt">The newly constructed target object (not yet fully populated).</param>
        /// <remarks>
        ///     Kept for code generated by earlier versions, with the lookup that takes no type. Code generated since round 37
        ///     calls <see cref="SetReferenceAs{TTarget}" />. That one has a name of its own because an overload would be
        ///     chosen for the calls of the earlier code when it is compiled again, and its lookups would find nothing.
        /// </remarks>
        public void SetReference(object src, object tgt)
        {
            SetReferenceAs(src, tgt);
        }

        /// <summary>
        ///     Registers <paramref name="tgt" /> as the <typeparamref name="TTarget" /> that <paramref name="src" /> is mapped
        ///     to. An object is registered BEFORE its members are populated, which is what closes a cycle; a struct once it is
        ///     complete, because the map keeps a copy of it.
        ///     A no-op in None mode. Null <paramref name="src" /> or <paramref name="tgt" /> is never inserted.
        /// </summary>
        /// <typeparam name="TTarget">The target type the registering map declares.</typeparam>
        /// <param name="src">The source object reference. Must not be <c>null</c>.</param>
        /// <param name="tgt">The target.</param>
        /// <remarks>
        ///     A source has one target of each type: registering another replaces it, which is how a hook that puts another
        ///     object in the target's place makes every later reference get that one.
        /// </remarks>
        public void SetReferenceAs<TTarget>(object src, TTarget tgt)
        {
            // public surface: a caller compiled without nullable annotations can still hand either of these null,
            // and the documented contract is "never inserted".
            if (_identity is null || src is null || tgt is null)
            {
                return;
            }

            _identity.Set(src, TypeNumber<TTarget>.Value, tgt);
        }

        // ── On-stack guard API (OnCycle = SetNull) ────────────────────────────────────

        /// <summary>
        ///     Marks <paramref name="src" /> as being populated on the active mapping stack.
        ///     Returns <c>false</c> if it is already on the stack — that is a re-entrant back-edge
        ///     (a cycle), and the caller must break it by returning <c>null</c> WITHOUT pushing or
        ///     later popping. Returns <c>true</c> when the node was freshly pushed; the caller must
        ///     pair every <c>true</c> with exactly one <see cref="ExitNode" /> (use a <c>finally</c>).
        ///     A no-op returning <c>true</c> in non-SetNull modes (the guard set is not allocated),
        ///     so it never changes behaviour outside SetNull.
        /// </summary>
        /// <param name="src">
        ///     The source object about to be mapped. Must not be <c>null</c>
        ///     (the caller's null-guard runs first).
        /// </param>
        /// <returns>
        ///     <c>true</c> if freshly entered (proceed + pair with <see cref="ExitNode" />);
        ///     <c>false</c> if already on the stack (break the cycle with <c>null</c>).
        /// </returns>
        public bool TryEnterNode(object src)
        {
            if (_onStack is null)
            {
                return true;
            }

            // HashSet.Add returns false if the element was already present → cycle detected.
            return _onStack.Add(src);
        }

        /// <summary>
        ///     Removes <paramref name="src" /> from the active mapping stack. Must be called in a
        ///     <c>finally</c> paired with a <see cref="TryEnterNode" /> that returned <c>true</c>, so
        ///     the node leaves the stack even if mapping throws. A no-op in non-SetNull modes.
        /// </summary>
        /// <param name="src">The source object whose mapping has completed.</param>
        public void ExitNode(object src)
        {
            _onStack?.Remove(src);
        }

        // ── The identity map itself ───────────────────────────────────────────────────

        private static int _typeNumbers;

        /// <summary>The number that stands for <typeparamref name="TTarget" /> in the identity map, one for the whole process.</summary>
        private static class TypeNumber<TTarget>
        {
            internal static readonly int Value = Interlocked.Increment(ref _typeNumbers);
        }

        /// <summary>
        ///     The targets of one call by what they are registered under: the source instance, and the target type its map
        ///     declares.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         CRITICAL: the source is compared by REFERENCE, never with its own equality, which would silently merge two
        ///         distinct-but-value-equal records (e.g. two distinct <c>record Point(int X, int Y)</c> instances with the same
        ///         values) into a single target instance — topology-corrupting, silent, and very hard to debug. The hash leaves
        ///         the type out: one source is mapped to few types, and they are told apart by the comparison.
        ///     </para>
        ///     <para>
        ///         <b>Why not a <see cref="Dictionary{TKey,TValue}" />.</b> With the type in the key, an entry of one takes 32
        ///         bytes where it took 24 with the source alone, and every object of a graph pays for that. Here a number
        ///         stands for the type, in the room a dictionary gives to the hash code, which an object has in its header:
        ///         24 bytes. And the entries stand in blocks that stay where they are, each as long as all before it together,
        ///         where a dictionary copies its entries into a longer array each time it grows.
        ///     </para>
        /// </remarks>
        private sealed class IdentityMap
        {
            // The first block holds four entries, and a graph that small has no list of further blocks. Those begin at the powers
            // of two from there on: 4 to 7, 8 to 15, 16 to 31 ...
            private const int FirstPower = 2;
            private const int FirstBlock = 1 << FirstPower;

            private readonly Entry[] _first = new Entry[FirstBlock];

            private Entry[][] _further = [];

            // Where a chain of entries begins: a place, counted from one, or zero for none. A power of two of them, and as many as
            // there is room for entries.
            private int[] _buckets = new int[FirstBlock];

            private int _count;

            internal bool TryGet(object source, int type, [NotNullWhen(true)] out object? target)
            {
                Find(source, HashOf(source), type, out target);
                return target is not null;
            }

            internal void Set(object source, int type, object target)
            {
                var hash = HashOf(source);
                var place = Find(source, hash, type, out _);
                if (place != 0)
                {
                    At(place).Target = target;
                    return;
                }

                if (_count == _buckets.Length)
                {
                    Grow();
                }

                ref var bucket = ref Bucket(hash);
                _count++;
                At(_count) = new Entry { Source = source, Target = target, Type = type, Next = bucket };
                bucket = _count;
            }

            // The place of an entry, or zero; and its target, because going back to the place for it took a tenth of a map's time.
            private int Find(object source, uint hash, int type, out object? target)
            {
                var place = Bucket(hash);
                while (place != 0)
                {
                    ref var entry = ref At(place);
                    if (ReferenceEquals(entry.Source, source) && entry.Type == type)
                    {
                        target = entry.Target;
                        return place;
                    }

                    place = entry.Next;
                }

                target = null;
                return 0;
            }

            private ref Entry At(int place)
            {
                var index = place - 1;
                if (index < FirstBlock)
                {
                    return ref _first[index];
                }

                var power = BitOperations.Log2((uint)index);
                return ref _further[power - FirstPower][index - (1 << power)];
            }

            // Every block is full. The entries stay in theirs, linked to twice as many buckets, and a block as long as all of them
            // together is added.
            private void Grow()
            {
                _buckets = new int[_count * 2];
                var place = 0;
                Link(_first, ref place);
                foreach (var block in _further)
                {
                    Link(block, ref place);
                }

                Array.Resize(ref _further, _further.Length + 1);
                _further[^1] = new Entry[_count];
            }

            private void Link(Entry[] block, ref int place)
            {
                foreach (ref var entry in block.AsSpan())
                {
                    ref var bucket = ref Bucket(HashOf(entry.Source));
                    entry.Next = bucket;
                    place++;
                    bucket = place;
                }
            }

            private ref int Bucket(uint hash)
            {
                return ref _buckets[hash & (uint)(_buckets.Length - 1)];
            }

            // Four bits go from the lower end to the upper one. CoreCLR draws an identity hash code at random, and any of its bits
            // would do. Mono computes it from the address, where objects of one size made one after another have the lowest bits
            // in common: a lookup among objects of fourteen references went through eight entries, and goes through 1.4 this way
            // (Mono 8.0.0).
            private static uint HashOf(object source)
            {
                return BitOperations.RotateRight((uint)RuntimeHelpers.GetHashCode(source), 4);
            }

            private struct Entry
            {
                public object Source;
                public object Target;
                public int Type;

                // The place of the next entry of the same chain, or zero.
                public int Next;
            }
        }
    }
}
