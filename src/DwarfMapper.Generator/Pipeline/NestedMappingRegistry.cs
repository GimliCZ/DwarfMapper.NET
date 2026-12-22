// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Text;
using DwarfMapper.Generator.Core;
using DwarfMapper.Generator.Diagnostics;
using Microsoft.CodeAnalysis;

namespace DwarfMapper.Generator.Pipeline
{
    /// <summary>
    ///     Memoized find-or-build registry for auto-synthesized nested object mapper methods.
    ///     Keyed by (srcFqn, tgtFqn) string pairs, spelled by <see cref="TypeNames.Emitted(ITypeSymbol)" /> — no ISymbol
    ///     stored (value-equatable safe).
    ///     The register-before-build contract guarantees the generator never infinite-loops on
    ///     recursive types: the key is inserted BEFORE the body is built, so a re-entrant pair
    ///     hits the "already registered" path and returns the reserved method name immediately.
    ///     <para>
    ///         <b>Recursion-capability analysis (Plan 19 C1):</b> while draining the build queue,
    ///         the registry tracks a directed graph of which synthesized method calls which others.
    ///         After the drain, <see cref="IsRecursionCapable" /> identifies methods on a cycle in
    ///         that graph — only those get the depth-guarded signature.
    ///     </para>
    /// </summary>
    internal sealed class NestedMappingRegistry
    {
        private const int MaxPairs = 512;

        private readonly Queue<(ITypeSymbol Src, INamedTypeSymbol Tgt, string Name, bool AutoNest, LocationInfo? Origin)> _buildQueue = new();

        // ── Collection/dict ctx-upgrade candidates ──────────────────────────────────
        // A collection/dict helper is built before the recursion phases know which of its elements will take the
        // depth context. An element/key/value that resolves to a PUBLIC declared method (e.g. a self-map `Map`) is
        // called as that public entry, which allocates a fresh DwarfRefContext per element, resetting the depth
        // guard; a synthesized object map or an inner collection/dict helper is called with one argument. We record
        // a re-synthesis closure; the propagation fixed point upgrades a helper as soon as one of its elements takes
        // the context, and never touches the others, keeping non-recursive collections zero-overhead. Closures
        // capture ITypeSymbols — safe because the registry is Extract-scoped.
        //
        // An element is its method AND the parameter type of the overload resolution adopted (null for a synthesized
        // method, whose name is unique). The name alone cannot say which overload it meant, and [GenerateMap] names
        // every pair it generates `Map`: keyed by name, an overloaded element method was never upgraded at all.
        private readonly List<(string HelperName, (string Method, string? ParamTypeFqn)[] Elements, Action<Func<string, string?, (string Call, bool TakesContext)>> ReSynth)>
            _ctxUpgradeCandidates =
                new();

        // ── Collection/dict helper → element-method edges, every mode ──────────────
        // A helper is not a method model, so its call to its element/key/value method is invisible to the
        // declared call graph. Every one is an edge of it: a cycle through a collection, nested in another or not,
        // is a cycle (`Map(Tree)` → helper → helper → `Map(Tree)`), and DWARF030 needs the edge to see a constructor
        // argument whose cycle runs through a collection (`TreeDto(List<TreeDto> kids)`).
        private readonly List<(string HelperName, string ElemMethod, string? ElemParamTypeFqn)> _helperElementEdges = new();

        // ── Recursion-capability analysis ────────────────────────────────────────────
        // Directed graph: _edges[method] = set of methods that 'method' calls.
        // Built during the drain loop (via SetCurrentPair + GetOrReserve).
        private readonly Dictionary<string, HashSet<string>> _edges = new(StringComparer.Ordinal);

        // ── Force-mark as recursion-capable ─────────────────────────────────────────
        // Used by Preserve-mode collection helpers: when an object mapper is used as an element
        // converter inside a Preserve collection, it MUST get the (ctx, depth) signature so the
        // collection helper can thread ctx to it. We force-mark it before ComputeRecursionCapability
        // so that the post-analysis patching includes it.
        private readonly HashSet<string> _forcedRecursionCapable = new(StringComparer.Ordinal);

        private readonly Dictionary<(string, string), string> _reserved = new();

        // The method name currently being body-resolved (set by SetCurrentPair).
        private string? _currentPair;

        // ── Is this pair CUSTOMIZED? (round 29, T0.2c) ──────────────────────────────
        // The rule lives in MapperExtractor (it reads the mapper's pair-scoped attributes, whose types are
        // private to it); the registry carries it because the registry is the thing that NAMES a pair's helper,
        // and "customized" is precisely what gets baked into the body behind that name. Extract-scoped, like the
        // closures in _ctxUpgradeCandidates, so capturing ITypeSymbols is safe. Null until wired, and then the
        // answer is "no" — the same verdict a mapper with no pair-scoped attributes produces.
        private Func<ITypeSymbol, ITypeSymbol, (string What, string Verb)?>? _pairIsCustomized;

        private Func<string, ITypeSymbol, bool> _keepsDeclaredRoute = static (_, _) => false;

        private Func<ITypeSymbol, ITypeSymbol, bool> _objectMapSetsNothing = static (_, _) => false;

        // Unwired, no block copy is vouched for: the element loop is the map the copy stands in for, so declining
        // costs a fast path and never a value.
        private Func<ITypeSymbol, ITypeSymbol, bool> _elementMapIsAFieldCopy = static (_, _) => false;

        // A declared method by its name and parameter type: one overload of a name can need its companion while another
        // does not.
        private readonly HashSet<(string Method, string? ParamTypeFqn)> _requiredDepthCompanions = new();

        private readonly List<(string FlattenSourceFqn, string FlattenTargetFqn, string LeafName, string Converter, string? ConverterParamTypeFqn)> _flattenLeafCalls = new();

        // Cached result; empty until ComputeRecursionCapability() replaces it.
        private HashSet<string> _recursionCapable = new(StringComparer.Ordinal);

        /// <summary>
        ///     Whether the depth cap was exceeded. When true a DWARF031 was already scheduled.
        /// </summary>
        public bool CapExceeded { get; private set; }

        /// <summary>
        ///     The fully-qualified name of the first type that triggered the cap, for diagnostics.
        /// </summary>
        public string CapTriggerType { get; private set; } = "";

        /// <summary>
        ///     Returns true when there are pending (src, tgt) pairs whose bodies need to be built.
        /// </summary>
        public bool HasPending => _buildQueue.Count > 0;

        /// <summary>The recorded ctx-upgrade candidates (see <see cref="RecordCtxUpgradeCandidate" />).</summary>
        public IReadOnlyList<(string HelperName, (string Method, string? ParamTypeFqn)[] Elements, Action<Func<string, string?, (string Call, bool TakesContext)>> ReSynth)>
            CtxUpgradeCandidates
            => _ctxUpgradeCandidates;

        /// <summary>
        ///     True for the declared mapper method <paramref name="methodName" /> taking
        ///     <paramref name="parameterTypeFqn" /> when its context-taking depth companion must be emitted although
        ///     nothing found it on a recursion cycle: under Preserve a collection or dictionary helper calls the
        ///     companion from the start (see <see cref="RequireDepthCompanion" />).
        /// </summary>
        public bool RequiresDepthCompanion(string methodName, string parameterTypeFqn)
        {
            return _requiredDepthCompanions.Contains((methodName, parameterTypeFqn));
        }

        /// <summary>
        ///     Records that the overload of the declared method <paramref name="methodName" /> taking
        ///     <paramref name="parameterTypeFqn" /> is called by a helper through its depth companion, and returns that
        ///     companion's name. Round 35 T12: under Preserve an element that resolves to a declared mapper method (a
        ///     <c>[MapDerivedType]</c> dispatch, a map from an abstract source) was called as the PUBLIC method, each
        ///     call on a fresh context - two references to one element became two objects, and a cycle through the
        ///     collection never met itself. Companions overload on the parameter type exactly as their public methods
        ///     do, so the call binds to the companion of the overload it resolved.
        /// </summary>
        public string RequireDepthCompanion(string methodName, string? parameterTypeFqn)
        {
            _requiredDepthCompanions.Add((methodName, parameterTypeFqn));
            return GeneratedNames.Depth + methodName;
        }

        /// <summary>The recorded helper → element-method edges (see <see cref="RecordHelperElementEdge" />).</summary>
        public IReadOnlyList<(string HelperName, string ElemMethod, string? ElemParamTypeFqn)> HelperElementEdges => _helperElementEdges;

        /// <summary>The recorded flat-node leaf conversions (see <see cref="RecordFlattenLeafCall" />).</summary>
        public IReadOnlyList<(string FlattenSourceFqn, string FlattenTargetFqn, string LeafName, string Converter, string? ConverterParamTypeFqn)> FlattenLeafCalls => _flattenLeafCalls;

        /// <summary>
        ///     Records that the <c>[FlattenGraph]</c> method mapping <paramref name="flattenSourceFqn" /> to
        ///     <paramref name="flattenTargetFqn" /> converts the node member <paramref name="leafName" /> by calling
        ///     <paramref name="converter" />. The call is made from inside a flat-node helper, which is emitted as text
        ///     and is no node of the call graph - so, like a collection helper's element call, it has to be recorded to
        ///     be seen (DWARF118 asks whether it leads back to the method).
        /// </summary>
        public void RecordFlattenLeafCall(string flattenSourceFqn, string flattenTargetFqn, string leafName, string converter, string? converterParamTypeFqn)
        {
            _flattenLeafCalls.Add((flattenSourceFqn, flattenTargetFqn, leafName, converter, converterParamTypeFqn));
        }

        /// <summary>
        ///     Dequeues the next pending (src, tgt, methodName, autoNest, origin) to build.
        ///     autoNest is the per-method value that triggered the enqueue (C1 fix); origin is the location the
        ///     first requester of the pair was resolving at — the declared method whose member reached it, or,
        ///     for a deeper pair, the anchor its requesting pair was itself built under.
        /// </summary>
        public (ITypeSymbol Src, INamedTypeSymbol Tgt, string Name, bool AutoNest, LocationInfo? Origin) Dequeue()
        {
            return _buildQueue.Dequeue();
        }

        /// <summary>
        ///     Informs the registry that the body of <paramref name="methodName" /> is now being resolved.
        ///     Any subsequent <see cref="GetOrReserve" /> call (from member resolution of this pair)
        ///     will be recorded as a dependency edge.
        /// </summary>
        public void SetCurrentPair(string methodName)
        {
            _currentPair = methodName;
            // Ensure a node exists for this method even if it calls nothing.
            if (!_edges.ContainsKey(methodName))
            {
                _edges[methodName] = new HashSet<string>(StringComparer.Ordinal);
            }
        }

        /// <summary>
        ///     Clears the current-pair context (call after body resolution is complete).
        /// </summary>
        public void ClearCurrentPair()
        {
            _currentPair = null;
        }

        /// <summary>
        ///     Teaches the registry which (src, tgt) pairs the mapper CUSTOMIZES — a pair-scoped
        ///     <c>[MapIgnore&lt;T&gt;]</c>/<c>[MapProperty&lt;S,T&gt;]</c>/<c>[MapValue&lt;T&gt;]</c>, or a
        ///     <c>[BeforeMap]</c>/<c>[AfterMap]</c> hook matching the pair. Wired once per extraction, from the
        ///     one site where the mapper's declarations are known.
        /// </summary>
        public void SetPairCustomizationRule(Func<ITypeSymbol, ITypeSymbol, (string What, string Verb)?> rule)
        {
            _pairIsCustomized = rule;
        }

        /// <summary>
        ///     Installs the rule that answers "is the declared method <c>name(paramType)</c> one whose nested uses must
        ///     stay calls of that method?" - a <c>[MapDerivedType]</c> dispatch, which decides the destination TYPE
        ///     from the source's runtime type, or a <c>[FlattenGraph]</c> method, which fills a collection from a
        ///     walk. Under Preserve and SetNull a declared pair otherwise yields to a synthesized object map built
        ///     from the declared types' members, which can do neither: a derived instance came out as the base type,
        ///     its own members dropped, and the flattened collection was reported unmapped (round 35 T13, T15). Travels on the
        ///     registry for the reason <see cref="SetPairCustomizationRule" /> does: the conversion resolver is handed
        ///     types and names, never the mapper's declarations.
        /// </summary>
        public void SetDeclaredRouteRule(Func<string, ITypeSymbol, bool> rule)
        {
            _keepsDeclaredRoute = rule;
        }

        /// <summary>
        ///     Installs the rule that answers "does the helper for (src, tgt) write every destination field from the
        ///     same-named source field and do nothing else?" - the condition under which a block copy of a collection of
        ///     the pair gives each element what that helper gives it (round 37, P-01). Travels on the registry for the
        ///     reason <see cref="SetPairCustomizationRule" /> does.
        /// </summary>
        public void SetBlockCopyRule(Func<ITypeSymbol, ITypeSymbol, bool> rule)
        {
            _elementMapIsAFieldCopy = rule;
        }

        /// <summary>
        ///     True when a block copy may stand in for the helper this registry hands out for
        ///     <paramref name="src" />→<paramref name="tgt" />. False until <see cref="SetBlockCopyRule" /> installs a
        ///     rule.
        /// </summary>
        public bool ElementMapIsAFieldCopy(ITypeSymbol src, ITypeSymbol tgt)
        {
            return _elementMapIsAFieldCopy(src, tgt);
        }

        /// <summary>
        ///     Installs the rule that answers "could the helper for (src, tgt) give anything but tgt's default?" with no: a
        ///     struct that holds something and that nothing can be set of, which is a value to convert and not an object to
        ///     build (round 37, C-27). Travels on the registry for the reason <see cref="SetPairCustomizationRule" /> does.
        /// </summary>
        public void SetNothingToSetRule(Func<ITypeSymbol, ITypeSymbol, bool> rule)
        {
            _objectMapSetsNothing = rule;
        }

        /// <summary>
        ///     True when the helper this registry would hand out for <paramref name="src" />→<paramref name="tgt" /> could
        ///     only return the default of <paramref name="tgt" />. False until <see cref="SetNothingToSetRule" /> installs a
        ///     rule.
        /// </summary>
        public bool ObjectMapSetsNothing(ITypeSymbol src, ITypeSymbol tgt)
        {
            return _objectMapSetsNothing(src, tgt);
        }

        /// <summary>
        ///     True when nested uses of the declared method <paramref name="name" /> taking
        ///     <paramref name="paramType" /> must call it (through its context-taking companion or wrapper) instead of
        ///     a synthesized object map. False until <see cref="SetDeclaredRouteRule" /> installs a rule.
        /// </summary>
        public bool KeepsDeclaredRoute(string name, ITypeSymbol paramType)
        {
            return _keepsDeclaredRoute(name, paramType);
        }

        /// <summary>
        ///     True when the helper this registry would hand out for <paramref name="src" />→<paramref name="tgt" />
        ///     carries customization, so no fast path may bypass it. See <see cref="SetPairCustomizationRule" />.
        /// </summary>
        public bool PairIsCustomized(ITypeSymbol src, ITypeSymbol tgt)
        {
            return PairCustomization(src, tgt) is not null;
        }

        /// <summary>
        ///     How to NAME the directive or hook that customizes <paramref name="src" />→<paramref name="tgt" /> —
        ///     a complete noun phrase (<c>"the pair-scoped [MapIgnore&lt;T&gt;] declared for 'A' → 'B'"</c>,
        ///     <c>"the [AfterMap] hook matching 'A' → 'B'"</c>) and the gerund that reads correctly for it — or
        ///     <see langword="null" /> when nothing does. Round 29 T0.2d: DWARF106 has to name what
        ///     <c>[Reinterpret]</c> is overriding, and the answer must be the one this registry's own gate uses —
        ///     so the rule yields the phrase and <see cref="PairIsCustomized" /> is the boolean derived from it,
        ///     rather than a second predicate that could drift from the first.
        /// </summary>
        public (string What, string Verb)? PairCustomization(ITypeSymbol src, ITypeSymbol tgt)
        {
            return _pairIsCustomized?.Invoke(src, tgt);
        }

        /// <summary>
        ///     If a method for <paramref name="src" />→<paramref name="tgt" /> is already registered,
        ///     returns its method name without enqueuing a new build. Otherwise reserves a unique
        ///     FNV-1a-hashed name, enqueues the pair for body-building, and returns the name.
        ///     <para>
        ///         CRITICAL: the key is recorded BEFORE the body is built, so recursive types
        ///         (e.g. <c>Tree { List&lt;Tree&gt; Children }</c>) hit the "already registered" branch
        ///         on the second encounter and return the reserved name — terminating the generator-time
        ///         recursion without needing a separate depth counter.
        ///     </para>
        /// </summary>
        /// <param name="src">
        ///     The nested pair's source type; its fully-qualified name, with the annotations of its type arguments, is half
        ///     the registry key. Its own annotation is not part of it: the map takes a null either way.
        /// </param>
        /// <param name="tgt">The nested pair's destination type; its name, spelled the same way, is the other half.</param>
        /// <param name="location">
        ///     The site the caller is resolving at. Stored with the enqueued pair and handed back by
        ///     <see cref="Dequeue" /> as the anchor for every diagnostic the pair's own resolution reports:
        ///     a synthesized pair has no declaration of its own, and without this its DWARF001/005/025/… carried
        ///     <c>Location.None</c> — no file, no line, and in Rider the generic "failed to generate sources" title.
        ///     The one refusal here — the <c>MaxPairs</c> cap — records the triggering pair on the registry and
        ///     returns <see langword="null" />, leaving the caller to report at the location it already holds.
        /// </param>
        /// <param name="autoNest">
        ///     C1 fix: the per-method autoNest value that triggered this enqueue.
        ///     Stored alongside the pair so the drain loop uses THIS value (not the class-level default)
        ///     when resolving the pair's body, propagating the override to depth-2+ nested members.
        /// </param>
        public string? GetOrReserve(ITypeSymbol src, INamedTypeSymbol tgt, LocationInfo? location, bool autoNest = true)
        {
            // Annotations of type arguments included: Holder<string?> -> Dto stores a null that Holder<string> -> Dto
            // never meets, so they are two maps, and a member passed to the other one's is CS8620 in the generated file.
            var srcFqn = TypeNames.Emitted(src);
            var tgtFqn = TypeNames.Emitted(tgt);
            var key = (srcFqn, tgtFqn);

            string methodName;

            if (_reserved.TryGetValue(key, out var existing))
            {
                methodName = existing;
                // Record the dependency edge: current pair → this pair (even if already registered).
                RecordEdge(methodName);
                return existing;
            }

            if (_reserved.Count >= MaxPairs)
            {
                CapExceeded = true;
                if (string.IsNullOrEmpty(CapTriggerType))
                {
                    CapTriggerType = $"{TypeNames.Identity(src)} → {TypeNames.Identity(tgt)}";
                }

                return null;
            }

            methodName = BuildMethodName(srcFqn, tgtFqn);
            _reserved[key] = methodName;
            _buildQueue.Enqueue((src, tgt, methodName, autoNest, location));

            // Record the dependency edge: current pair → new pair.
            RecordEdge(methodName);

            return methodName;
        }

        private void RecordEdge(string calleeName)
        {
            if (_currentPair is null)
            {
                return;
            }

            // SetCurrentPair created this node before _currentPair could name it, and no entry is ever removed.
            _edges[_currentPair].Add(calleeName);
        }

        // ── Recursion-capability analysis ────────────────────────────────────────────

        /// <summary>
        ///     Computes which synthesized methods are "recursion-capable" — i.e. the method can
        ///     transitively call itself (directly or indirectly). Must be called AFTER the build
        ///     queue is fully drained.
        /// </summary>
        /// <remarks>
        ///     Method M is recursion-capable when M can reach M in the directed call graph — equivalently, when M
        ///     lies on a cycle. ISSUE-023: that used to be answered by a fresh DFS per node, O(V·(V+E)); a single
        ///     Tarjan SCC pass answers it for every node in O(V+E). Same set, one traversal.
        /// </remarks>
        public void ComputeRecursionCapability()
        {
            _recursionCapable = StronglyConnected.NodesOnACycle(_edges);

            // Also include any method that was force-marked as recursion-capable
            // (e.g. object mappers that serve as element converters in Preserve collections).
            foreach (var forced in _forcedRecursionCapable)
                _recursionCapable.Add(forced);
        }

        /// <summary>
        ///     Returns true when the given synthesized method name is recursion-capable.
        ///     <see cref="ComputeRecursionCapability" /> must be called first.
        /// </summary>
        public bool IsRecursionCapable(string methodName)
        {
            return _recursionCapable.Contains(methodName);
        }

        /// <summary>
        ///     Marks <paramref name="methodName" /> as recursion-capable unconditionally.
        ///     Call before <see cref="ComputeRecursionCapability" /> for the flag to take effect.
        ///     Used by Preserve-mode collection helpers that thread ctx to object-mapper elements.
        /// </summary>
        public void ForceRecursionCapable(string methodName)
        {
            _forcedRecursionCapable.Add(methodName);
        }

        /// <summary>
        ///     Records a collection/dict helper that must thread the context once one of <paramref name="elements" />
        ///     takes it. <paramref name="reSynth" /> receives a resolver - the method and the parameter type of the
        ///     overload it resolved → the name to call it by (a self-recursive public method's depth companion, else the
        ///     method itself) and whether that call takes the context - and rewrites the helper body in place.
        /// </summary>
        public void RecordCtxUpgradeCandidate(string helperName, (string Method, string? ParamTypeFqn)[] elements, Action<Func<string, string?, (string Call, bool TakesContext)>> reSynth)
        {
            _ctxUpgradeCandidates.Add((helperName, elements, reSynth));
        }

        /// <summary>
        ///     Records that collection/dict helper <paramref name="helperName" /> calls <paramref name="elemMethod" />
        ///     for each element; <paramref name="elemParamTypeFqn" /> is the adopted overload's parameter type when the
        ///     element method is a user-declared one (see <c>MemberMap.ConverterParamTypeFqn</c>).
        /// </summary>
        public void RecordHelperElementEdge(string helperName, string elemMethod, string? elemParamTypeFqn)
        {
            _helperElementEdges.Add((helperName, elemMethod, elemParamTypeFqn));
        }

        // ── Name synthesis ────────────────────────────────────────────────────────

        /// <summary>
        ///     Produces a deterministic, collision-resistant private method name for the given pair.
        ///     Format: __DwarfMap_Obj_{SanitizedSrc}_{SanitizedTgt}_{Fnv1aHash}
        ///     <para>
        ///         <b>Collision analysis (Item 3 audit finding)</b>: two distinct (srcFqn, tgtFqn) pairs
        ///         could theoretically produce the same 32-bit hash, yielding the same method name. A collision
        ///         guard is intentionally omitted because:
        ///         <list type="bullet">
        ///             <item>
        ///                 The primary deduplication key in <see cref="_reserved" /> is the <c>(srcFqn, tgtFqn)</c>
        ///                 string TUPLE — not the hash. So two distinct pairs never overwrite each other's registry entry.
        ///             </item>
        ///             <item>
        ///                 A hash collision would produce two distinct pairs registered under different keys but with
        ///                 the same method name. This would cause a C# compiler error (duplicate method) in the generated
        ///                 output — making the collision loudly visible rather than silent.
        ///             </item>
        ///             <item>
        ///                 32-bit FNV over fully-qualified C# type names: collision probability is ~1 in 4 billion
        ///                 per distinct pair. Typical mappers have fewer than 50 type pairs — astronomically unlikely.
        ///             </item>
        ///         </list>
        ///         If a collision ever surfaces, the generated code will fail to compile (CS0111 duplicate member),
        ///         which is a loud, actionable signal. At that point, widening to 64-bit or adding a suffix counter
        ///         would be the appropriate fix.
        ///     </para>
        /// </summary>
        private static string BuildMethodName(string srcFqn, string tgtFqn)
        {
            var srcSan = Sanitize(srcFqn);
            var tgtSan = Sanitize(tgtFqn);
            // Uppercased to match the historical "{hash:X8}" formatting of the uint this once was —
            // StableHash.Fnv1aPerByte returns lowercase, and changing case here would rename every
            // generated helper (and move the golden fingerprint) for zero behavioural benefit.
            var hash = StableHash.Fnv1aPerByte(srcFqn + "\x00" + tgtFqn).ToUpperInvariant();
            return $"{GeneratedNames.ObjectMap}{srcSan}_{tgtSan}_{hash}";
        }

        /// <summary>
        ///     Produces a deterministic private name for a Preserve-mode dispatch wrapper for the given
        ///     (source, target) pair. Uses prefix <c>__DwarfMap_Disp_</c> to distinguish it from the
        ///     regular auto-nest <c>__DwarfMap_Obj_</c> helpers.
        ///     Called by MapperExtractor after the MF-A fix to synthesize ctx-threading wrappers for
        ///     [MapDerivedType] dispatch methods under ReferenceHandling=Preserve.
        /// </summary>
        internal static string BuildDispatchWrapperName(string srcFqn, string tgtFqn)
        {
            var srcSan = Sanitize(srcFqn);
            var tgtSan = Sanitize(tgtFqn);
            // Uppercased — see BuildMethodName's remarks: this is the historical "{hash:X8}" case, preserved.
            var hash = StableHash.Fnv1aPerByte(srcFqn + "\x00" + tgtFqn).ToUpperInvariant();
            return $"{GeneratedNames.Dispatch}{srcSan}_{tgtSan}_{hash}";
        }

        /// <summary>Strips non-identifier characters, keeping only letters, digits, underscores.</summary>
        private static string Sanitize(string fqn)
        {
            var sb = new StringBuilder(fqn.Length);
            foreach (var c in fqn)
                if (char.IsLetterOrDigit(c))
                {
                    sb.Append(c);
                }
                else if (c == '.' || c == ':' || c == '<' || c == '>' || c == ',')
                {
                    sb.Append('_');
                }

            // Cap length so generated identifiers stay manageable
            const int max = 48;
            if (sb.Length > max)
            {
                sb.Length = max;
            }

            return sb.ToString();
        }
    }
}
