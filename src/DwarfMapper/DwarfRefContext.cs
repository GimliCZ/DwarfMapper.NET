// SPDX-License-Identifier: GPL-2.0-only

using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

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
    ///         to the constructor, a <see cref="Dictionary{TKey,TValue}" /> keyed
    ///         by <c>System.Collections.Generic.ReferenceEqualityComparer.Instance</c> (NOT the default
    ///         comparer — CRITICAL to prevent value-equal records from collapsing into one target instance)
    ///         is allocated. Only reference-type source objects are tracked. Every target registered for a source is
    ///         kept and a typed lookup returns the latest one of the asked type, so a source mapped to two target
    ///         types keeps both.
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
        // CRITICAL: Must use ReferenceEqualityComparer.Instance, never the default comparer.
        // Using the default comparer would silently merge two distinct-but-value-equal records
        // (e.g. two distinct `record Point(int X, int Y)` instances with the same values)
        // into a single target instance — topology-corrupting, silent, and very hard to debug.
        //
        // A value is the target registered LAST for its source, exactly what the map held before round 36. The targets
        // registered before it, when a source has several (an Order whose Buyer and Payer are one Customer, mapped to a
        // CustomerDto and a CustomerRef), wait in _earlier.
        // Round 36 B4: the map held ONE target per source, every emitted lookup cast it to its own type, and the
        // second type threw InvalidCastException.
        private readonly Dictionary<object, object>? _identity;

        // The earlier targets of a source registered with more than one, oldest first. Allocated on the first such
        // source, so a graph that maps every source to one target type pays nothing for it. Same comparer, same reason.
        private Dictionary<object, List<object>>? _earlier;

        // ── On-stack guard for OnCycle = SetNull (None mode) ─────────────────────────
        // Tracks the source objects currently being populated on the active mapping stack.
        // A node is added on the way down (TryEnterNode) and removed on the way up (ExitNode,
        // in a finally). When a member points back to a node already on the stack, the mapper
        // returns null instead of recursing → the re-entrant back-edge is broken with null,
        // matching System.Text.Json ReferenceHandler.IgnoreCycles.
        //
        // CRITICAL: same as the identity map, this MUST use ReferenceEqualityComparer.Instance —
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
                _identity = new Dictionary<object, object>(
                    ReferenceEqualityComparer.Instance);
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
        ///     Attempts to retrieve the target most recently registered for the given source reference, whatever
        ///     its type. Returns <c>false</c> in None mode (identity map not active) or if the source has not been
        ///     mapped yet.
        /// </summary>
        /// <param name="src">The source object reference. Must not be <c>null</c>.</param>
        /// <param name="existing">When found, the previously registered target object; otherwise <c>null</c>.</param>
        /// <returns><c>true</c> if the source was already mapped; <c>false</c> otherwise.</returns>
        /// <remarks>
        ///     Kept for code generated by earlier versions, which casts the result to its own target type. Code
        ///     generated since round 36 calls <see cref="TryGetReference{TTarget}" />, which asks for one type and
        ///     so finds the right target when one source was mapped to several.
        /// </remarks>
        public bool TryGetReference(object src, [NotNullWhen(true)] out object? existing)
        {
            if (_identity is null)
            {
                existing = null;
                return false;
            }

            return _identity.TryGetValue(src, out existing);
        }

        /// <summary>
        ///     Attempts to retrieve the <typeparamref name="TTarget" /> already mapped from the given source
        ///     reference. Returns <c>false</c> in None mode (identity map not active), if the source has not been
        ///     mapped yet, or if it was mapped only to targets that are not a <typeparamref name="TTarget" />.
        /// </summary>
        /// <typeparam name="TTarget">The target type the caller maps to.</typeparam>
        /// <param name="src">The source object reference. Must not be <c>null</c>.</param>
        /// <param name="existing">When found, the previously registered target; otherwise the default.</param>
        /// <returns><c>true</c> if the source was already mapped to a <typeparamref name="TTarget" />; <c>false</c> otherwise.</returns>
        /// <remarks>
        ///     The target registered LAST among those that are a <typeparamref name="TTarget" /> is returned. Where
        ///     the untyped lookup's cast succeeded, that is the very target it returned, so no graph that mapped before
        ///     round 36 maps differently; and assignability is what keeps a polymorphic dispatch sharing its targets:
        ///     it asks for the base type and finds the derived target its arm registered. A type test, not
        ///     reflection: the runtime's zero-reflection claim (BannedSymbols.txt) holds.
        /// </remarks>
        public bool TryGetReference<TTarget>(object src, [MaybeNullWhen(false)] out TTarget existing)
        {
            if (_identity is not null && _identity.TryGetValue(src, out var latest))
            {
                if (latest is TTarget target)
                {
                    existing = target;
                    return true;
                }

                if (_earlier is not null && _earlier.TryGetValue(src, out var earlier))
                {
                    for (var i = earlier.Count - 1; i >= 0; i--)
                    {
                        if (earlier[i] is TTarget found)
                        {
                            existing = found;
                            return true;
                        }
                    }
                }
            }

            existing = default;
            return false;
        }

        /// <summary>
        ///     Registers a (source → target) mapping in the identity map.
        ///     Must be called BEFORE populating the target's members to break cycles
        ///     (the register-before-populate algorithm).
        ///     A no-op in None mode. Null <paramref name="src" /> or <paramref name="tgt" /> is never inserted.
        /// </summary>
        /// <param name="src">The source object reference. Must not be <c>null</c>.</param>
        /// <param name="tgt">The newly constructed target object (not yet fully populated).</param>
        /// <remarks>
        ///     A later target is kept beside the earlier ones and becomes the latest, so a lookup for any type finds
        ///     the last target of that type; registering a target that is already registered only makes it the latest,
        ///     and registering the latest again allocates nothing.
        /// </remarks>
        public void SetReference(object src, object tgt)
        {
            // public surface: a caller compiled without nullable annotations can still hand either of these null,
            // and the documented contract is "never inserted".
            if (_identity is null || src is null || tgt is null)
            {
                return;
            }

            // One hash operation, as the plain indexer write before round 36: the slot is null exactly when the key
            // was just added, because a null target is never stored. A dispatch wrapper registers the target its arm
            // registered a moment before; that is the latest already, and changes nothing.
            ref var latest = ref CollectionsMarshal.GetValueRefOrAddDefault(_identity, src, out _);
            if (latest is not null && !ReferenceEquals(latest, tgt))
            {
                _earlier ??= new Dictionary<object, List<object>>(ReferenceEqualityComparer.Instance);
                ref var earlier = ref CollectionsMarshal.GetValueRefOrAddDefault(_earlier, src, out _);
                (earlier ??= new List<object>(1)).Add(latest);
            }

            latest = tgt;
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
    }
}
