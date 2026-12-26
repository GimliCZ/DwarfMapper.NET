// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using DwarfMapper.Generator.Core;
using DwarfMapper.Generator.Diagnostics;
using Microsoft.CodeAnalysis;

namespace DwarfMapper.Generator.Pipeline
{
    /// <summary>
    ///     Memoized find-or-build registry for auto-synthesized nested object mapper methods.
    ///     Keyed by (srcFqn, tgtFqn) string pairs, spelled by <see cref="TypeNames.Emitted(ITypeSymbol)" />, and the declared
    ///     map the helper belongs to, when it is one map's own (<see cref="Inside" />) — no ISymbol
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

        private readonly Queue<((ITypeSymbol Src, INamedTypeSymbol Tgt, string Name, bool AutoNest, LocationInfo? Origin) Pair, IMethodSymbol? Inside)> _buildQueue = new();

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

        private readonly Dictionary<(string Src, string Tgt, string Ending), string> _reserved = new();

        // The pairs of _reserved: what MaxPairs is about. A second helper for a pair leads to no pair the first one does not.
        private readonly HashSet<(string Src, string Tgt)> _pairs = new();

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

        private Func<string, bool> _sharesItsName = static _ => false;

        private Func<ITypeSymbol, ITypeSymbol, bool> _objectMapSetsNothing = static (_, _) => false;

        private Func<string, ITypeSymbol?, List<DiagnosticInfo>, string>? _call;

        // Unwired, no block copy is vouched for: the element loop is the map the copy stands in for, so declining
        // costs a fast path and never a value.
        private Func<ITypeSymbol, ITypeSymbol, bool> _elementMapIsAFieldCopy = static (_, _) => false;

        private Func<ITypeSymbol, ITypeSymbol, (string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType), List<DiagnosticInfo>> _hooksPassedOver = static (_, _, _) => [];

        private readonly List<(string NodeHelper, string LeafName, string Converter, string? ConverterParamTypeFqn)> _flattenLeafCalls = new();

        // The pair of each helper that copies a collection of structs as one block of memory: no map of the pair stands behind it.
        private readonly Dictionary<string, (ITypeSymbol Source, ITypeSymbol Target)> _blockCopies = new(StringComparer.Ordinal);

        private readonly List<(ITypeSymbol Source, ITypeSymbol Target)> _copied = new();

        private readonly List<(ITypeSymbol Source, ITypeSymbol Target, IReadOnlyList<(string Member, string? Source)> Given)> _madeInPlace = new();

        // The flat-node helpers of each [FlattenGraph] walk.
        private readonly Dictionary<string, IReadOnlyList<string>> _nodeHelpersOfWalk = new(StringComparer.Ordinal);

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
        ///     The declared map that is being worked out, or that the helper being built belongs to, when that map has helpers
        ///     of its own (<c>MapperExtractor.HasHelpersOfItsOwn</c>), else <see langword="null" />.
        /// </summary>
        /// <remarks>
        ///     A pair had one helper for the whole mapper. So what a map says about its own pair could hold for the objects it
        ///     leads to only by holding for those of every other map, and once a member named it with <c>Use</c> it held for
        ///     neither. For a map that takes a parameter more it never held (round 37, M-12, M-39 and M-42).
        /// </remarks>
        public IMethodSymbol? Inside { get; set; }

        /// <summary>
        ///     Where the code of the mapper will stand. Travels on the registry for the reason
        ///     <see cref="SetPairCustomizationRule" /> does.
        /// </summary>
        public CodePlace Place { get; init; }

        /// <summary>
        ///     Whether a member is mapped only where something says so (<c>AutoMatchMembers = false</c>). Travels on the registry for the same
        ///     reason.
        /// </summary>
        public bool IsExplicitOnly { get; init; }

        /// <summary>What tells the helpers of <see cref="Inside" /> from those of the mapper: the ending of their names.</summary>
        public string Ending => Inside is null ? "" : EndingFor(Inside);

        /// <summary>
        ///     Returns true when there are pending (src, tgt) pairs whose bodies need to be built.
        /// </summary>
        public bool HasPending => _buildQueue.Count > 0;

        /// <summary>The recorded ctx-upgrade candidates (see <see cref="RecordCtxUpgradeCandidate" />).</summary>
        public IReadOnlyList<(string HelperName, (string Method, string? ParamTypeFqn)[] Elements, Action<Func<string, string?, (string Call, bool TakesContext)>> ReSynth)>
            CtxUpgradeCandidates
            => _ctxUpgradeCandidates;

        /// <summary>The recorded helper → element-method edges (see <see cref="RecordHelperElementEdge" />).</summary>
        public IReadOnlyList<(string HelperName, string ElemMethod, string? ElemParamTypeFqn)> HelperElementEdges => _helperElementEdges;

        /// <summary>The <c>[FlattenGraph]</c> walks of the mapper, by the names their members call them by.</summary>
        public IReadOnlyCollection<string> FlattenWalks => _nodeHelpersOfWalk.Keys;

        /// <summary>
        ///     What the nodes that <paramref name="walk" /> visits are converted with, member by member
        ///     (<see cref="RecordFlattenLeafCall" />); nothing when it is not the name of a <c>[FlattenGraph]</c> walk.
        /// </summary>
        /// <remarks>
        ///     Asked by the walk a method calls. They were once kept by the types of the method the helper was built for, but
        ///     that is the first of several over such nodes, and not the only one of its types (round 37, FG-12).
        /// </remarks>
        public IEnumerable<(string LeafName, string Converter, string? ConverterParamTypeFqn)> FlattenLeafCallsOf(string? walk)
        {
            return walk is not null && _nodeHelpersOfWalk.TryGetValue(walk, out var helpers)
                ? _flattenLeafCalls.Where(leaf => helpers.Contains(leaf.NodeHelper, StringComparer.Ordinal)).Select(leaf => (leaf.LeafName, leaf.Converter, leaf.ConverterParamTypeFqn))
                : [];
        }

        /// <summary>
        ///     Records that the flat-node helper <paramref name="nodeHelper" /> converts the node member
        ///     <paramref name="leafName" /> by calling <paramref name="converter" />, or assigns it when that is null. The helper
        ///     is emitted as text and is no node of the call graph - so, like a collection helper's element call, its call has to
        ///     be recorded to be seen (DWARF118 asks whether it leads back to the method that walks).
        /// </summary>
        public void RecordFlattenLeafCall(string nodeHelper, string leafName, string? converter, string? converterParamTypeFqn)
        {
            if (converter is not null)
            {
                _flattenLeafCalls.Add((nodeHelper, leafName, converter, converterParamTypeFqn));
            }
        }

        /// <summary>Records that the walk a member is mapped with, <paramref name="walk" />, builds its nodes with <paramref name="nodeHelpers" />.</summary>
        public void RecordFlattenWalk(string walk, IReadOnlyList<string> nodeHelpers)
        {
            _nodeHelpersOfWalk[walk] = nodeHelpers;
        }

        /// <summary>
        ///     Dequeues the next pending (src, tgt, methodName, autoNest, origin) to build, <see cref="Inside" /> the map it
        ///     was reserved for.
        ///     autoNest is the per-method value that triggered the enqueue (C1 fix); origin is the location the
        ///     first requester of the pair was resolving at — the declared method whose member reached it, or,
        ///     for a deeper pair, the anchor its requesting pair was itself built under.
        /// </summary>
        public (ITypeSymbol Src, INamedTypeSymbol Tgt, string Name, bool AutoNest, LocationInfo? Origin) Dequeue()
        {
            var (pair, inside) = _buildQueue.Dequeue();
            Inside = inside;
            return pair;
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
        ///     Installs the rule that names the hooks for an object of a pair that a map of other types, which takes the object, does
        ///     not run (DWARF123). Travels on the registry for the reason <see cref="SetPairCustomizationRule" /> does.
        /// </summary>
        public void SetHooksPassedOverRule(Func<ITypeSymbol, ITypeSymbol, (string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType), List<DiagnosticInfo>> rule)
        {
            _hooksPassedOver = rule;
        }

        /// <summary>
        ///     The reports about the hooks for <paramref name="src" />→<paramref name="tgt" /> that <paramref name="map" /> does not
        ///     run. None until <see cref="SetHooksPassedOverRule" /> installs a rule.
        /// </summary>
        public List<DiagnosticInfo> HooksPassedOver(ITypeSymbol src, ITypeSymbol tgt, (string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType) map)
        {
            return _hooksPassedOver(src, tgt, map);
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
        ///     Installs how the generated code calls a method of the type that declares the maps, for a type that hosts them:
        ///     its mapper is another class. Travels on the registry for the reason <see cref="SetPairCustomizationRule" /> does.
        /// </summary>
        public void SetCallRule(Func<string, ITypeSymbol?, List<DiagnosticInfo>, string> rule)
        {
            _call = rule;
        }

        /// <summary>
        ///     Whether the maps are methods of another class than the type that declares them. True once
        ///     <see cref="SetCallRule" /> has installed a rule.
        /// </summary>
        public bool CallsAnotherType => _call is not null;

        /// <summary>
        ///     The text that calls the method <paramref name="name" /> of the type that declares the maps, by which everything
        ///     it is chosen for knows it: its name, until <see cref="SetCallRule" /> installs a rule. A method that cannot be
        ///     called is reported to <paramref name="diagnostics" />.
        /// </summary>
        /// <param name="name">The method's name.</param>
        /// <param name="parameter">What its one parameter is, or <see langword="null" /> for a method that takes nothing.</param>
        /// <param name="diagnostics">The sink of the resolution that chose it.</param>
        public string CallTo(string name, ITypeSymbol? parameter, List<DiagnosticInfo> diagnostics)
        {
            return _call is null ? name : _call(name, parameter, diagnostics);
        }

        /// <summary>
        ///     Installs the rule that answers "could a call of the method of that name reach another one?". Travels on the
        ///     registry for the reason <see cref="SetPairCustomizationRule" /> does.
        /// </summary>
        public void SetSharedNameRule(Func<string, bool> rule)
        {
            _sharesItsName = rule;
        }

        /// <summary>
        ///     True when <paramref name="name" /> is the name of more methods than one, so that a call by the name alone goes to
        ///     the one C# finds closest. False until <see cref="SetSharedNameRule" /> installs a rule.
        /// </summary>
        public bool SharesItsName(string name)
        {
            return _sharesItsName(name);
        }

        /// <summary>
        ///     True when nested uses of the declared method <paramref name="name" /> taking
        ///     <paramref name="paramType" /> must call it (through its context-taking companion) instead of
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
        /// <param name="isDeclared">
        ///     Whether a declared map of the pair is on offer and stands aside for this one. Where nothing has to be shared that
        ///     map is called, and knows nothing of where it is called from: so the helper is the mapper's, <see cref="Inside" />
        ///     or not.
        /// </param>
        public string? GetOrReserve(ITypeSymbol src, INamedTypeSymbol tgt, LocationInfo? location, bool autoNest, bool isDeclared)
        {
            // Annotations of type arguments included: Holder<string?> -> Dto stores a null that Holder<string> -> Dto
            // never meets, so they are two maps, and a member passed to the other one's is CS8620 in the generated file.
            var srcFqn = TypeNames.Emitted(src);
            var tgtFqn = TypeNames.Emitted(tgt);
            var (inside, ending) = isDeclared ? (null, "") : (Inside, Ending);
            var key = (srcFqn, tgtFqn, ending);

            string methodName;

            if (_reserved.TryGetValue(key, out var existing))
            {
                methodName = existing;
                // Record the dependency edge: current pair → this pair (even if already registered).
                RecordEdge(methodName);
                return existing;
            }

            if (_pairs.Count >= MaxPairs && !_pairs.Contains((srcFqn, tgtFqn)))
            {
                CapExceeded = true;
                if (string.IsNullOrEmpty(CapTriggerType))
                {
                    CapTriggerType = $"{TypeNames.Identity(src)} → {TypeNames.Identity(tgt)}";
                }

                return null;
            }

            methodName = BuildMethodName(srcFqn, tgtFqn) + ending;
            _reserved[key] = methodName;
            _pairs.Add((srcFqn, tgtFqn));
            _buildQueue.Enqueue(((src, tgt, methodName, autoNest, location), inside));

            // Record the dependency edge: current pair → new pair.
            RecordEdge(methodName);

            return methodName;
        }

        /// <summary>
        ///     The helper that <paramref name="map" /> has for objects of its own pair, <see langword="null" /> when it leads to
        ///     none, and the helpers that pair has besides.
        /// </summary>
        public (string? Its, List<string> Others) HelpersOf(IMethodSymbol map)
        {
            var (src, tgt) = (TypeNames.Emitted(map.Parameters[0].Type), TypeNames.Emitted(map.ReturnType));
            _reserved.TryGetValue((src, tgt, EndingFor(map)), out var its);
            return (its, _reserved.Where(helper => (helper.Key.Src, helper.Key.Tgt) == (src, tgt) && helper.Value != its)
                                  .Select(helper => helper.Value)
                                  .ToList());
        }

        // By all it takes: its overloads can have the first parameter in common.
        private static string EndingFor(IMethodSymbol map)
        {
            return GeneratedNames.EndingFor(map.ToDisplayString());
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
        ///     element method is a user-declared one (see <c>ConverterParameter.TypeFqn</c>).
        /// </summary>
        public void RecordHelperElementEdge(string helperName, string elemMethod, string? elemParamTypeFqn)
        {
            _helperElementEdges.Add((helperName, elemMethod, elemParamTypeFqn));
        }

        /// <summary>
        ///     Records that the elements which <paramref name="helperName" /> hands over are objects, a <paramref name="target" /> for each
        ///     <paramref name="source" />, though it calls nothing for them: it copies the block of memory they lie in. The body of a declared
        ///     map can do so itself, and is no helper (<see langword="null" />).
        /// </summary>
        public void RecordBlockCopy(string? helperName, ITypeSymbol source, ITypeSymbol target)
        {
            _copied.Add((source, target));
            if (helperName is not null)
            {
                _blockCopies[helperName] = (source, target);
            }
        }

        /// <summary>The pairs of the structs whose memory is copied (<see cref="RecordBlockCopy" />).</summary>
        public IReadOnlyList<(ITypeSymbol Source, ITypeSymbol Target)> Copied => _copied;

        /// <summary>
        ///     Records that a <paramref name="target" /> is made of a <paramref name="source" /> where it is needed, and by no map of the pair:
        ///     the node of a flattened graph, and an object inside a query.
        /// </summary>
        /// <param name="source">The type that is read.</param>
        /// <param name="target">The type that is made.</param>
        /// <param name="given">
        ///     The members that something is written to, or was to be, each with what of the source it is given; <see langword="null" /> for
        ///     one that it gives nothing to.
        /// </param>
        public void RecordMadeInPlace(ITypeSymbol source, ITypeSymbol target, IReadOnlyList<(string Member, string? Source)> given)
        {
            _madeInPlace.Add((source, target, given));
        }

        /// <summary>The objects that no map of their pair makes (<see cref="RecordMadeInPlace" />).</summary>
        public IReadOnlyList<(ITypeSymbol Source, ITypeSymbol Target, IReadOnlyList<(string Member, string? Source)> Given)> MadeInPlace => _madeInPlace;

        /// <summary>The pair of the elements that <paramref name="helperName" /> copies as a block (<see cref="RecordBlockCopy" />), if it does.</summary>
        public (ITypeSymbol Source, ITypeSymbol Target)? BlockCopyOf(string helperName)
        {
            return _blockCopies.TryGetValue(helperName, out var pair) ? pair : null;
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
        ///                 The primary deduplication key in <see cref="_reserved" /> holds the <c>(srcFqn, tgtFqn)</c>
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
