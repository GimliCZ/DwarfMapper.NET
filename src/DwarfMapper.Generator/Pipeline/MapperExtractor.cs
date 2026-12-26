// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using DwarfMapper.Generator.Collections;
using DwarfMapper.Generator.Core;
using DwarfMapper.Generator.Diagnostics;
using DwarfMapper.Generator.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DwarfMapper.Generator.Pipeline
{
    internal enum NullStrategy
    {
        Throw = 0,
        SetDefault = 1
    }

    internal enum NullCollectionsBehavior
    {
        AsEmpty = 0,
        AsNull = 1
    }

    internal static partial class MapperExtractor
    {
        private const string SetsRequiredMembersAttribute = "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute";

        /// <summary>The attributes of a parameter that the compiler gives a value of the place that calls, when the call has none.</summary>
        private static readonly string[] CallerInfoAttributes =
        [
            "System.Runtime.CompilerServices.CallerArgumentExpressionAttribute",
            "System.Runtime.CompilerServices.CallerFilePathAttribute",
            "System.Runtime.CompilerServices.CallerLineNumberAttribute",
            "System.Runtime.CompilerServices.CallerMemberNameAttribute"
        ];

        // ── Plan 19D: max depth for projection recursion ─────────────────────────
        // Beyond this depth, DWARF028 is emitted instead of recursing further.
        // Keeps generated lambda bodies finite and prevents stack-overflow in the generator.
        // A type that leads back to itself is refused before (ResolveProjectionNestedObjectExpr); what gets here
        // grows as it goes, as a Node<T> that holds a Node<List<T>>.
        private const int ProjectionMaxDepth = 32;

        /// <summary>
        ///     The tail of <c>DWARF090</c>'s message for the two member directives: where the unscoped form DOES
        ///     act, which is what makes its silence element-wise worth saying out loud.
        ///     <para>
        ///         Parametrized rather than baked into the message because it is a per-directive claim and this
        ///         repository verifies claims in both directions. <c>[MapNullSkip]</c>'s method form is REFUSED at
        ///         projection rather than honoured there, so the sentence below would have been false for it — and a
        ///         diagnostic that misstates where a directive works sends the reader to the wrong endpoint.
        ///     </para>
        /// </summary>
        private const string MemberDirectiveElsewhere =
            "The unscoped form is honoured at the create-map, update-into and projection endpoints, which is why " + "its silence here is worth saying out loud.";

        /// <summary>
        ///     The comparer every <c>[MapIgnore]</c> destination-name set uses, declared once.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         <b>Ordinal — an ignore name must match the member's casing exactly.</b> It was already ordinal
        ///         at every site (the default comparer for <c>string</c> is, and <c>ResolveMembers</c> /
        ///         <c>ResolveProjectionMembers</c> additionally restate it), but it was ordinal by four separate
        ///         coincidences rather than by one decision. Naming it is what stops the next reader of the set from
        ///         picking a different comparer and being right locally and wrong overall.
        ///     </para>
        ///     <para>
        ///         Hoisted because a consumer got it wrong immediately. <c>DWARF090</c>'s member-existence filter
        ///         was written with <c>OrdinalIgnoreCase</c>, reasoning that a case-differing member is one the
        ///         caller plausibly meant and so is worth reporting. That is backwards: the ignore set is ordinal,
        ///         so <c>[MapIgnore("id")]</c> against a property <c>Id</c> excludes nothing at the create map
        ///         either — there is no element-wise GAP, and reporting one told the caller to switch to a
        ///         pair-scoped form that would not work at all. A diagnostic that decides whether a directive was
        ///         DROPPED has to ask the question with the same comparer the thing that drops it uses.
        ///     </para>
        ///     <para>
        ///         <c>B20</c> and <c>B21</c> are settled (round 22 W1). B20: a name matching nothing is no longer
        ///         inert in silence — it reports <c>DWARF095</c> (see <see cref="JudgeUnscopedIgnores" />). B21:
        ///         the comparer stays ORDINAL even under <c>[DwarfMapper(CaseInsensitive = true)]</c>, because a
        ///         directive names a member exactly — the same rule every other directive name in the model
        ///         follows (<c>[MapProperty]</c> source and target names are ordinal at resolution:
        ///         <c>writableByName</c> and the explicit source lookup in <c>ResolveMembers</c> both are, under
        ///         every option). <c>CaseInsensitive</c> fuzzes AUTO-MATCHING between source and destination
        ///         names, never the binding of a name the caller wrote. What B20 changes is that the mismatch is
        ///         now loud: <c>[MapIgnore("id")]</c> against a property <c>Id</c> reports <c>DWARF095</c>
        ///         instead of silently excluding nothing — pinned in both directions in
        ///         <c>UnscopedIgnoreNoMatchTests</c>.
        ///     </para>
        /// </remarks>
        private static readonly StringComparer IgnoreNameComparer = StringComparer.Ordinal;

        public static MapperClassModel Extract(GeneratorAttributeSyntaxContext ctx, CancellationToken ct)
        {
            return ExtractCore(ctx, false, ct);
        }

        /// <summary>
        ///     Entry for a class that carries <c>[GenerateMap&lt;&gt;]</c> but is NOT a <c>[DwarfMapper]</c> mapper —
        ///     the host (e.g. a DTO) declares its mapping co-located. The mapping is emitted into a SEPARATE generated
        ///     mapper type (<c>&lt;Host&gt;Mapper</c>), so the host needs neither <c>partial</c> nor <c>[DwarfMapper]</c>;
        ///     it is consumed via the generated extension methods / DI like any other mapper. Returns <c>null</c> when
        ///     the class is also a <c>[DwarfMapper]</c> (the primary pipeline owns it). Generic hosts and
        ///     <c>&lt;Host&gt;Mapper</c> name collisions are surfaced as diagnostics (DWARF054/DWARF057) by ExtractCore.
        /// </summary>
        public static MapperClassModel? ExtractGenerateMapHost(GeneratorAttributeSyntaxContext ctx, CancellationToken ct)
        {
            var classSymbol = (INamedTypeSymbol)ctx.TargetSymbol;
            if (classSymbol.GetAttributes().Any(a =>
                    KnownNames.IsAttributeClass(a.AttributeClass, KnownNames.DwarfMapperFqn)))
            {
                return null; // a [DwarfMapper] class — the primary pipeline emits into it directly
            }

            // Generic hosts (DWARF054) and <Host>Mapper name collisions (DWARF057) are reported loudly inside
            // ExtractCore rather than silently skipped here — see the never-silent design tenet.
            return ExtractCore(ctx, true, ct);
        }

        private static MapperClassModel ExtractCore(
            GeneratorAttributeSyntaxContext ctx,
            bool separateEmit,
            CancellationToken ct)
        {
            var classSymbol = (INamedTypeSymbol)ctx.TargetSymbol;
            var classSyntax = (ClassDeclarationSyntax)ctx.TargetNode;
            var diagnostics = new List<DiagnosticInfo>();

            // separateEmit: the mapping goes to a standalone generated `<Host>Mapper` (the host needs no partial /
            // [DwarfMapper]). Otherwise it is emitted into the [DwarfMapper] partial class itself.
            var emitClassName = separateEmit ? classSymbol.Name + "Mapper" : classSymbol.Name;
            var emitAccessibility = separateEmit ? "internal" : AccessibilityText(classSymbol.DeclaredAccessibility);

            var isPartial = classSyntax.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword));
            if (!isPartial && !separateEmit)
            {
                diagnostics.Add(new DiagnosticInfo(
                    DiagnosticDescriptors.MapperNotPartial,
                    LocationInfo.From(classSyntax.Identifier.GetLocation()),
                    classSymbol.Name));
            }

            var mapperNamespace = classSymbol.ContainingNamespace.IsGlobalNamespace
                ? ""
                : classSymbol.ContainingNamespace.ToDisplayString();

            // A generic mapper class would get a generated `partial class Foo` with no `<T>` — which is NOT a
            // partial of the user's `Foo<T>` and does not compile. Refuse loudly (DWARF054) and skip generation
            // entirely rather than emitting a broken, type-parameter-less partial. (Covers a generic [DwarfMapper]
            // class AND a generic co-located [GenerateMap<>] host.)
            if (classSymbol.IsGenericType || classSymbol.TypeParameters.Length > 0)
            {
                diagnostics.Add(new DiagnosticInfo(
                    DiagnosticDescriptors.GenericMapperClassUnsupported,
                    LocationInfo.From(classSyntax.Identifier.GetLocation()),
                    classSymbol.Name));

                return new MapperClassModel(mapperNamespace,
                    emitClassName,
                    emitAccessibility,
                    EquatableArray.From(new List<MapMethodModel>()),
                    EquatableArray.From(diagnostics),
                    EquatableArray.From(new List<SynthesizedMethod>()),
                    EquatableArray.From(new List<RoundTripPair>()));
            }

            // Co-located emit (separateEmit) is the ONLY path that introduces a new type name. If a type named
            // <Host>Mapper already exists — a hand-written mapper, or a same-named [DwarfMapper] class whose
            // generated hint name would clash and abort ALL generation — report DWARF057 (blocking) and emit nothing
            // rather than producing an opaque downstream failure.
            if (separateEmit)
            {
                var fqMapper = mapperNamespace.Length == 0 ? emitClassName : mapperNamespace + "." + emitClassName;
                if (ctx.SemanticModel.Compilation.GetTypeByMetadataName(fqMapper) is not null)
                {
                    diagnostics.Add(new DiagnosticInfo(
                        DiagnosticDescriptors.CoLocatedMapperNameCollision,
                        LocationInfo.From(classSyntax.Identifier.GetLocation()),
                        $"the co-located mapping on '{classSymbol.Name}' would generate a mapper named '{fqMapper}', but a type with that name already exists — rename the existing type, or declare a [DwarfMapper] mapper class instead"));

                    return new MapperClassModel(mapperNamespace,
                        emitClassName,
                        emitAccessibility,
                        EquatableArray.From(new List<MapMethodModel>()),
                        EquatableArray.From(diagnostics),
                        EquatableArray.From(new List<SynthesizedMethod>()),
                        EquatableArray.From(new List<RoundTripPair>()));
                }
            }

            var classIgnores = ReadIgnores(classSymbol).ToList();
            var classIgnoreSources = ReadIgnoreSources(classSymbol).ToList();
            // DWARF095 (B20) bookkeeping: which CLASS-level unscoped ignore names matched a destination member of
            // at least one pair this class maps (see JudgeUnscopedIgnores), and whether the class carries an
            // endpoint whose consumption this walk cannot see — in which case the class-site verdict stands down
            // rather than guess (a false "names nothing" would break a working suppression, B19's exact genre).
            var liveClassIgnores = new HashSet<string>(IgnoreNameComparer);
            var ignorableMembersMemo = new Dictionary<ITypeSymbol, Dictionary<string, ISymbol>>(SymbolEqualityComparer.Default);
            var classIgnoreLivenessBlinded = false;

            // ReadIgnores above accepts the one-argument [MapIgnore("Member")] and drops everything else. What it
            // drops is the no-argument MEMBER form, which named nothing here and left the caller believing they
            // had excluded a member. Checked at the class symbol for the class site; the method loop below does
            // the same for each mapping method.
            ReportMemberFormDirectives(classSymbol,
                "mapper class",
                LocationInfo.From(classSyntax.Identifier.GetLocation()),
                diagnostics);

            // B18: the third placement, and the one left silent. DWARF088 was raised off the class symbol and off
            // each mapping method, never off a MEMBER of the mapper — so a [MapProperty] or [MapIgnore] written on
            // the mapper's own property or field was read by nothing and said nothing. Not on the separate-emit
            // path: there the annotated type IS a mapped type and ReadCoLocatedHostDirectives reads its members
            // (A4), which is a different question with a different answer.
            if (!separateEmit)
            {
                ReportDirectivesOnMapperMembers(classSymbol, diagnostics);
            }

            ReportDirectivesOnMethodsWrittenByHand(classSymbol, diagnostics);

            // Assembly-wide default options ([assembly: DwarfMapperDefaults(...)]) layer UNDER the mapper's own
            // options. Every option reader returns the first matching named argument across the attribute list, so
            // appending the assembly-defaults attribute AFTER the class's [DwarfMapper] attribute gives exactly the
            // precedence we want — mapper > assembly defaults > built-in default — with no reader changes. Options
            // not present on DwarfMapperDefaults (MaxDepth, ReferenceHandling, OnCycle, GenerateExtensions) simply
            // never match there and stay per-mapper.
            // The LOOKUP is AssemblyConfiguration's, shared with the [MapTo] registry front door, which had no
            // sight of assembly-level configuration at all until it called the same reader.
            var asmDefaults = AssemblyConfiguration.Defaults(ctx.SemanticModel.Compilation);
            var opts = asmDefaults is null ? ctx.Attributes : ctx.Attributes.Add(asmDefaults);

            var requiredMapping = ReadRequiredMapping(opts); // 0 = Target (default), 1 = Both
            var nameConvention = ReadNameConvention(opts); // 0 = Exact (default), 1 = Flexible
            var caseInsensitive = ReadCaseInsensitive(opts);
            var generateExtensions = ReadGenerateExtensions(opts); // default true (opt-out)
            var registerCollectionShapes = ReadRegisterCollectionShapes(opts); // default true (opt-out)
            var own = new OwnMethods(classSymbol, separateEmit ? emitClassName : null, ctx.SemanticModel.Compilation);
            var handWrittenProvides = CollectHandWrittenProvides(own, diagnostics);
            // The convenience facade caches a `new()` mapper singleton, so it can only be emitted for a mapper
            // that has an accessible parameterless constructor (the implicit one counts).
            // For separateEmit the cached facade singleton is `new <Host>Mapper()` — the generated mapper always
            // has an implicit parameterless constructor, regardless of the host type's own constructors.
            var hasParameterlessCtor = separateEmit ||
                                       classSymbol.InstanceConstructors.Any(c =>
                                           !c.IsStatic &&
                                           c.Parameters.Length == 0 &&
                                           c.DeclaredAccessibility != Accessibility.Private &&
                                           c.DeclaredAccessibility != Accessibility.Protected &&
                                           c.DeclaredAccessibility != Accessibility.ProtectedAndInternal);
            // Pair-scoped member config declared on the class ([MapProperty<S,T>] / [MapIgnore<T>] / [MapValue<T>]).
            // It is applied to [GenerateMap] pairs AND auto-synthesized nested pairs alike, so a pair can be configured without a
            // partial method. The mutable Consumed flags drive the DWARF056 "matched nothing" check at the end.
            var pairProps = ReadPairMapProperties(classSymbol);
            var pairIgnores = ReadPairIgnores(classSymbol);
            var pairValues = ReadPairMapValues(classSymbol);
            var pairConstructors = ReadPairConstructors(classSymbol);
            // Type-safe alternative front-end: MapConfig<S,T> convention methods, read syntactically (never executed).
            var mapConfig = ReadMapConfig(classSymbol, ctx.SemanticModel.Compilation, diagnostics);
            ReportMapConfigConflicts(pairProps, pairValues, mapConfig, diagnostics);
            pairProps.AddRange(mapConfig.Props);
            pairIgnores.AddRange(mapConfig.Ignores);
            pairValues.AddRange(mapConfig.Values);
            pairConstructors.AddRange(mapConfig.Constructors);
            classIgnoreSources.AddRange(mapConfig.IgnoreSources);
            var enumPolicy = new EnumPolicy(ReadEnumStrategy(opts), ReadEnumStringSource(opts));
            var nullStrategy = ReadNullStrategy(opts);
            var classAutoNest = ReadAutoNest(opts);
            var explicitOnly = !ReadAutoMatchMembers(opts); // trust-boundary guard (DWARF072)
            var ignoreObsolete = ReadIgnoreObsoleteMembers(opts);
            var skipNullSrc = ReadSkipNullSourceMembers(opts);

            // Pair- and method-scoped overrides of the class-level null-skip policy. AutoMapper's ForAllMembers
            // was configured PER MAP, so a profile mixing patch-merge maps with ordinary ones cannot translate
            // to one class-level boolean — it had to be split across two mapper classes, and that split then
            // synthesized the same nested pair twice with opposite null semantics. See MapNullSkipAttribute.
            //
            // Read ONCE here and handed to ResolveNullSkip at every endpoint, which is the whole fix for D6/D7:
            // this list used to be consulted only by the [GenerateMap] and synthesized-pair paths, so the two
            // documented scopes of one option each reached about half the endpoints and said nothing at the other
            // half. ResolveNullSkip is the single reader; do not add a second one.
            var pairNullSkips = ReadPairNullSkips(classSymbol,
                LocationInfo.From(classSyntax.Identifier.GetLocation()),
                diagnostics);
            var allowNonPublic = ReadAllowNonPublic(opts);
            var nullCollections = ReadNullCollections(opts);
            var maxDepth = ReadMaxDepth(opts);
            var referenceHandling = ReadReferenceHandling(opts);
            var isPreserveMode = referenceHandling == 1; // 1 = ReferenceHandlingStrategy.Preserve
            var onCycle = ReadOnCycle(opts); // 0 = Throw, 1 = SetNull
            var implicitConversions = ReadImplicitConversions(opts); // default true (permissive)
            // SetNull is only meaningful in None mode; under Preserve, cycles are reconstructed and
            // OnCycle is ignored → DWARF037 (loud, not a silent no-op).
            var isSetNullMode = onCycle == 1 && !isPreserveMode;
            if (onCycle == 1 && isPreserveMode)
            {
                diagnostics.Add(new DiagnosticInfo(
                    DiagnosticDescriptors.OnCycleIgnoredUnderPreserve,
                    LocationInfo.From(classSyntax.Identifier.GetLocation()),
                    classSymbol.Name));
            }

            var synthesized = new Dictionary<string, SynthesizedMethod>(StringComparer.Ordinal);
            var allMethods = CollectMethods(classSymbol);
            var mapperMethods = CollectMapperMethods(own);

            // ── [GenerateMap<S,T>] pairs, collected HERE rather than at their emission loop far below ──────────
            // Collect every (source, target) pair to emit: the [GenerateMap<S,T>] attributes, then — for each
            // [GenerateWrapperMap(typeof(W<>))] — the closed wrapper instantiation W<S> -> W<T> per declared pair
            // (item 20). Open generics are never emitted; only the closed instantiations actually declared.
            var genComp = ctx.SemanticModel.Compilation;
            var genLoc = LocationInfo.From(classSyntax.Identifier.GetLocation());
            var genPairs = DeclaredPairs(classSymbol);

            // Member-level directives written on the CO-LOCATED HOST itself, read before the wrapper expansion
            // appends synthetic pairs: a host member says something about the pairs the host DECLARED, and a
            // wrapper instantiation W<S> -> W<T> has neither the host's members nor a position a stacked
            // directive could bind to.
            var hostDirectives = separateEmit
                ? ReadCoLocatedHostDirectives(classSymbol, genPairs, genComp, allowNonPublic, genLoc, diagnostics)
                : EmptyHostDirectives;
            own.AddMethodsNamedBy(hostDirectives.Values, allMethods);
            var mapperReservedConverters = CollectReservedConverters(
                MethodsNamedForOneUse(classSymbol, pairProps, pairConstructors, genPairs, hostDirectives), allMethods, ctx.SemanticModel.Compilation, allowNonPublic);

            ExpandWrapperMaps(classSymbol, genPairs, diagnostics, genLoc);

            // A [GenerateMap<S,T>] emits a `public T Map(S)` overload that is, to every caller, indistinguishable
            // from a declared partial mapper — so resolution must be able to FIND it. It could not: mapperMethods
            // held partial METHODS only, and a class-level pair is not one.
            //
            // The consequence was silent and specific. Given [GenerateMap<Item, ItemDto>] carrying a
            // [MapConstructor] factory AND [GenerateMap<List<Item>, List<ItemDto>>], the collection pair could not
            // see the element pair, so it synthesized a FRESH element mapper — which constructs ItemDto directly
            // and never calls the factory. One class, one pair of types, two different mappings, no diagnostic:
            // `Map(item)` used the factory and `Map(list)[0]` did not.
            //
            // In the migration that surfaced it the same gap presented as a catch-22 instead of a divergence: the
            // synthesized element mapper failed DWARF024 on an unbound constructor parameter, while binding that
            // parameter on the factory-bearing declared pair was rejected by DWARF008 because there the factory
            // owns construction — "the element pair is simultaneously 'has a factory' and 'must construct itself',
            // and no attribute satisfies both" (Issues/Rount18, ImplementationRecord.txt:8421).
            mapperMethods.AddRange(GeneratedPairCandidates(genPairs, mapperMethods));

            var valueProviders = CollectValueProviders(classSymbol); // parameterless methods for [MapValue(Use=)]
            var (beforeHookDefs, afterHookDefs) = CollectHooks(classSymbol, diagnostics);
            var methods = new List<MapMethodModel>();

            // I17: the index into `diagnostics` at which the method currently being resolved began reporting.
            // Everything from here on belongs to ONE method, which is what makes a completeness refusal
            // ATTRIBUTABLE to it rather than to the class — the same positional attribution I14 built for the
            // projection endpoint (TryScopeMethodRefusal). Reset at the top of every iteration.
            //
            // Deliberately NOT a post-loop pass over recorded ranges, which would have been one insertion
            // instead of six: `publicMethodLocs` below is keyed by INDEX INTO `methods`, so removing a model
            // after the fact would silently re-point every later method's location. The method is never added
            // instead.

            // I17's verdict for the method (or [GenerateMap] pair) being resolved: recorded on the model
            // rather than acted on with a `continue`, so `methods` keeps every DECLARED mapping and only
            // emission is affected. Declared once at this scope because the eight decision sites sit in
            // sibling blocks and C# will not let the same name be introduced twice in one method.

            // Best-effort source location per public map method (by index into `methods`), used only by the
            // DWARF060 same-source/multi-target collision pass below. The model itself carries no location.
            var publicMethodLocs = new Dictionary<int, LocationInfo?>();

            // NestedMappingRegistry: local to this Extract call (contains ISymbol — never stored in model).
            var nestedRegistry = new NestedMappingRegistry { Place = separateEmit ? CodePlace.Beside(ctx.SemanticModel) : CodePlace.In(ctx.SemanticModel, classSyntax) };

            // A map of a collection, and one that dispatches, resolves no member itself: its elements and arms go to
            // helpers, and a helper does not answer for its source. So RequiredMapping = Both said nothing at these. They are
            // noted here and judged once the helpers are built, by the real resolution instead of a copy of its rules.
            var sourceCoverageOwed =
                new List<(List<string> Converters, LocationInfo? Loc, List<string> IgnoreSources)>();

            // The three bundles the per-method loop threads. Built ONCE, here, so every value is decided at
            // a single site — the property that made required parameters the right answer to ISSUE-044, kept
            // while the parameter list that answer cost us goes away.
            var decls = new MapperDeclarations(own, allMethods, mapperMethods, classIgnores,
                classIgnoreSources, mapperReservedConverters, valueProviders, pairProps, pairIgnores,
                pairValues, pairConstructors, pairNullSkips, beforeHookDefs, afterHookDefs, genPairs);

            // Round 29 T0.2c: the array/list blit decision lives inside TryResolveConversion, which is handed a
            // pair of types and never sees `decls` — so the ONE question "does a pair-scoped directive or hook
            // customize this element pair?" travels to it on the registry, which is the collaborator both sides
            // already share and is scoped to exactly this extraction. Wired here, next to `decls`, because this
            // is the single site where every value it reads is decided.
            nestedRegistry.SetPairCustomizationRule((s, t) => DescribeElementPairCustomization(decls, genComp, s, t));
            nestedRegistry.SetDeclaredRouteRule((name, paramType) => IsDeclaredDispatchOrFlattenMethod(classSymbol, name, paramType));
            nestedRegistry.SetSharedNameRule(name => SharesItsName(decls, name));
            nestedRegistry.SetHooksPassedOverRule((s, t, map) => HooksPassedOver(decls, s, t, map));
            if (separateEmit)
            {
                nestedRegistry.SetCallRule(own.Call);
            }

            var policy = new MapperPolicy(allowNonPublic, caseInsensitive, classAutoNest, explicitOnly,
                ignoreObsolete, implicitConversions, isPreserveMode, isSetNullMode, skipNullSrc, maxDepth,
                nameConvention, referenceHandling, requiredMapping, nullCollections, nullStrategy, enumPolicy);

            // Round 37 P-01: whether a block copy gives each element what the synthesized element map gives it. Same
            // channel as the customization rule above; wired after `policy`, whose member-matching flags it reads.
            nestedRegistry.SetBlockCopyRule((s, t) => ElementMapIsAFieldCopy(decls, policy, genComp, nestedRegistry, s, t));

            // Round 37 C-27: whether the map of a member or an element could give its struct anything.
            nestedRegistry.SetNothingToSetRule((s, t) => OnlyDefaultCanBeBuilt(genComp, policy.AllowNonPublic, s, t) &&
                                                         !HasDeclaredFactory(decls, s, t) &&
                                                         !AfterHookFills(decls, genComp, s, t));

            var acc = new MapperAccumulators(methods, diagnostics, synthesized, nestedRegistry,
                publicMethodLocs, liveClassIgnores, sourceCoverageOwed, ignorableMembersMemo);

            foreach (var method in classSymbol.GetMembers().OfType<IMethodSymbol>().Where(own.IsMap))
            {
                nestedRegistry.Inside = HasHelpersOfItsOwn(decls, method) ? method : null;
                ProcessDeclaredMethod(method, ctx, decls, policy, acc, ref classIgnoreLivenessBlinded, ct);
            }

            nestedRegistry.Inside = null;

            // ── [GenerateMap<TSrc, TTgt>] — low-ceremony attribute-declared mappers ──────
            ExtractGenerateMapPairs(ctx, decls, policy, acc, genPairs, genComp, genLoc, hostDirectives);
            // ── Drain the NestedMappingRegistry queue ────────────────────────────────
            var pendingNestedModels = new List<(MapMethodModel Model, string MethodName, LocationInfo? Origin)>();
            DrainNestedMappingQueue(ctx, decls, policy, acc, pendingNestedModels, ct);
            // ── Recursion-capability analysis ────────────────────────────────────────
            // Now that the full dependency graph is known, compute which pairs are on cycles.
            nestedRegistry.ComputeRecursionCapability();

            // ── Plan 19 C2 fix: Preserve-mode universal ctx threading ───────────────
            // Under ReferenceHandling=Preserve, EVERY auto-synthesized object mapper
            // (__DwarfMap_Obj_*) must receive and thread ctx/depth — not just those that are
            // recursion-capable (on a type-graph cycle). Rationale: a shared (diamond) instance
            // has no back-edge and thus is NOT recursion-capable, yet its mapper must still
            // register-before-populate in the identity map so that two references to the same
            // source object deduplicate to ONE target instance (Assert.Same). Restricting ctx
            // to "recursion-capable" pairs leaves non-cyclic shared objects untracked → two
            // distinct target copies → CS7036 when their callers lack ctx (the root bug).
            // Fix: force-mark ALL __DwarfMap_Obj_* pairs as recursion-capable so they all get
            // the (s, ctx, depth) signature and the register-before-populate emission path.
            // None mode is unaffected: isPreserveMode=false skips this block.
            if (isPreserveMode)
            {
                foreach (var (_, name, _) in pendingNestedModels)
                    // Only object-mapper pairs (__DwarfMap_Obj_* prefix). Collection helpers
                    // (__DwarfMapColl_*) and dict helpers (__DwarfMapDict_*) already receive
                    // the preserve treatment via isPreserve=true in CollectionConverter/DictionaryConverter.
                    if (GeneratedNames.IsObjectMap(name))
                    {
                        nestedRegistry.ForceRecursionCapable(name);
                    }

                // Re-run to incorporate the newly forced entries.
                nestedRegistry.ComputeRecursionCapability();
            }

            // Build a set of method names that are recursion-capable (for the public method check).
            var recursionCapableNames = new HashSet<string>(StringComparer.Ordinal);

            foreach (var (model, name, _) in pendingNestedModels)
            {
                var isRecursionCapable = nestedRegistry.IsRecursionCapable(name);
                if (isRecursionCapable)
                {
                    recursionCapableNames.Add(name);
                }

                // Rebuild the model with the correct IsRecursionCapable flag.
                methods.Add(model with
                {
                    IsRecursionCapable = isRecursionCapable
                });
            }

            // ── A hook a dispatch shares with the map of its arm runs there, once for the object ──
            LeaveHooksToTheMapsOfTheArms(methods);
            // ── DWARF076: declared create-map whose source and target are the same type ──
            ReportSelfMapWithoutConfiguration(methods, publicMethodLocs, diagnostics, classSymbol);
            // ── DWARF060: same-source / multiple-target signature collision ──────────
            ReportSameSourceSignatureCollisions(methods, publicMethodLocs, diagnostics);
            // ── Also detect declared public methods on a recursion cycle ────────────
            // Owned here because later phases read them; the phase below is what fills them.
            var declaredNameCount = CountHandWrittenConverters(classSymbol);
            var allCallGraph = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            // The declared maps called through a depth companion: those on a cycle and, under Preserve, those that share the
            // identity map of their caller. Keyed like the call graph's nodes (DeclKey), one entry per overload.
            var selfRecursivePublicMethods = new HashSet<string>(StringComparer.Ordinal);

            DetectDeclaredMethodsOnRecursionCycle(methods, nestedRegistry, pendingNestedModels, declaredNameCount, selfRecursivePublicMethods, allCallGraph);
            // ── Preserve: a declared map that another map calls keeps identity in the caller's map ──
            if (isPreserveMode)
            {
                RefuseTwoWaysToMapOneObject(decls, nestedRegistry, methods, allCallGraph, diagnostics);
                KeepMapsNamedByUseApart(methods, mapperReservedConverters);
                ShareTheIdentityMapWithDeclaredMaps(methods, declaredNameCount, selfRecursivePublicMethods, allCallGraph);
            }

            // ── DWARF030: while converter names are still the call graph's own node names ──
            ReportCyclicConstructorParameters(methods, allCallGraph, publicMethodLocs, pendingNestedModels, diagnostics, isPreserveMode, declaredNameCount);
            // ── DWARF059: a factory that is a mapping method itself, and leads back to its pair ──
            ReportFactoriesLeadingBack(methods, allCallGraph, pairConstructors, diagnostics, declaredNameCount);
            // ── DWARF118: a [FlattenGraph] method on a cycle through its own node leaves ──
            ReportFlattenLeavesLeadingBack(methods, allCallGraph, nestedRegistry, publicMethodLocs, diagnostics, declaredNameCount);
            // ── Mark public methods, synthesized methods and collection/dict helpers that call recursion-capable pairs ─
            // This is also how a synthesized method on a cycle through a declared method takes the context: the
            // cycle's call into the declared method goes through its depth companion, and the context propagates
            // back along the cycle from there.
            MarkRecursionCapableCallers(methods, nestedRegistry, recursionCapableNames, selfRecursivePublicMethods, maxDepth, declaredNameCount);
            // ── Preserve-mode second pass: propagate ctx to public methods whose synthesized callees
            PropagateContextToPublicMethodsSecondPass(methods, recursionCapableNames, selfRecursivePublicMethods, maxDepth, isPreserveMode, declaredNameCount);
            // ── Plan 19 C2: Preserve mode post-processing ───────────────────────────
            MarkPreserveModeMethods(methods, isPreserveMode);
            // ── OnCycle = SetNull post-processing (None mode) ────────────────────────
            ApplySetNullPostPass(methods, isSetNullMode, diagnostics, genLoc, classSymbol);

            // Report DWARF031 if the registry cap was exceeded.
            if (nestedRegistry.CapExceeded)
                // Use a null location — the cap is a generator-level limit, not method-specific.
            {
                diagnostics.Add(new DiagnosticInfo(
                    DiagnosticDescriptors.DeepNestingLimit,
                    null,
                    nestedRegistry.CapTriggerType));
            }

            // CollectRoundTrips must be called before capturing diagnostics so that DWARF020/021 are included.
            var roundTrips = CollectRoundTrips(classSymbol, ctx.SemanticModel.Compilation, diagnostics);

            // DWARF055 (Info): a single mapper resolving a very large number of members. All extraction runs in
            // the syntax transform, so an enormous mapper can add IDE/compile latency. High threshold → only
            // genuine god-mappers trip it; suppressible. Heads-up, never a build break.
            const int LargeMapperMemberThreshold = 300;
            var mappedMemberCount = methods.Sum(m => m.Members.Count + m.ConstructorArguments.Count);
            if (mappedMemberCount > LargeMapperMemberThreshold)
            {
                diagnostics.Add(new DiagnosticInfo(
                    DiagnosticDescriptors.MapperTooLarge,
                    LocationInfo.From(classSyntax.Identifier.GetLocation()),
                    $"mapper '{classSymbol.Name}' resolves {mappedMemberCount} mapped members across its methods " +
                    $"(> {LargeMapperMemberThreshold}); a mapper this large can add IDE/compile latency — " +
                    "consider splitting it into smaller mappers"));
            }

            // DWARF095 (B20): the class-site verdict for unscoped [MapIgnore] names, delivered only after every
            // endpoint has had its chance to mark a name live — a class-wide ignore is judged against every pair
            // the class maps, exactly as its tolerance-where-it-matches-nothing contract says (see
            // ReportElementWiseDirectiveGaps). Reported once per distinct dead name; stands down entirely when an
            // endpoint this walk cannot see is present (see classIgnoreLivenessBlinded).
            if (!classIgnoreLivenessBlinded)
            {
                var deadClassIgnores = new HashSet<string>(IgnoreNameComparer);
                foreach (var n in classIgnores)
                    if (!liveClassIgnores.Contains(n) && deadClassIgnores.Add(n))
                    {
                        diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.UnscopedIgnoreNoMatch,
                            LocationInfo.From(classSyntax.Identifier.GetLocation()),
                            $"[MapIgnore(\"{n}\")] on mapper '{classSymbol.Name}' names no destination member of " + "any pair this mapper maps — it excludes nothing (directive names match exactly, " + "including case); fix the name or remove the attribute"));
                    }
            }

            // DWARF056: a pair-scoped attribute that matched no mapped pair (top-level or nested) silently does
            // nothing — surface it (usually a typo'd type argument or a missing [GenerateMap]).
            foreach (var pp in pairProps)
                if (!pp.Consumed)
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.PairScopedNoMatch,
                        pp.Loc,
                        $"[MapProperty<{pp.Source.ToDisplayString()}, {pp.Target.ToDisplayString()}>(\"{pp.SrcMember}\", \"{pp.TgtMember}\")] matches no mapped pair; add [GenerateMap<{pp.Source.ToDisplayString()}, {pp.Target.ToDisplayString()}>] (or a mapping that nests it), or fix the type arguments"));
                }

            foreach (var pi in pairIgnores)
                if (!pi.Consumed)
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.PairScopedNoMatch,
                        pi.Loc,
                        $"[MapIgnore<{pi.Target.ToDisplayString()}>(\"{pi.Member}\")] matches no mapped pair targeting {pi.Target.ToDisplayString()}"));
                }
                // DWARF095, pair-scoped: the type argument matched a pair, so DWARF056 stays quiet, but the name
                // matches no member of that type — consumed, yet excluding nothing. Judged against the type alone
                // (not an endpoint walk), so no liveness blinding applies.
                else if (!IgnorableMembers(pi.Target, ctx.SemanticModel.Compilation, allowNonPublic, ignorableMembersMemo)
                             .ContainsKey(pi.Member))
                {
                    var target = pi.Target.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.UnscopedIgnoreNoMatch,
                        pi.Loc,
                        $"[MapIgnore<{target}>(\"{pi.Member}\")] on mapper '{classSymbol.Name}' names no destination member of " + $"'{target}' — it excludes nothing (directive names match exactly, " + "including case); fix the name or remove the attribute"));
                }

            foreach (var pv in pairValues)
                if (!pv.Consumed)
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.PairScopedNoMatch,
                        pv.Loc,
                        $"[MapValue<{pv.Target.ToDisplayString()}>(\"{pv.Member}\")] matches no mapped pair targeting {pv.Target.ToDisplayString()}"));
                }

            foreach (var pc in pairConstructors)
                if (!pc.Consumed)
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.PairScopedNoMatch,
                        pc.Loc,
                        $"[MapConstructor<{pc.Source.ToDisplayString()}, {pc.Target.ToDisplayString()}>(\"{pc.Method}\")] matches no [GenerateMap<{pc.Source.ToDisplayString()}, {pc.Target.ToDisplayString()}>] pair"));
                }

            foreach (var skip in pairNullSkips)
                if (!skip.Consumed)
                {
                    var pair = skip.Source.ToDisplayString() + ", " + skip.Target.ToDisplayString();
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.PairScopedNoMatch,
                        skip.Loc,
                        $"[MapNullSkip<{pair}>({BoolLiteral(skip.Enabled)})] matches no mapped pair; add [GenerateMap<{pair}>] (or a mapping that nests it), or fix the type arguments"));
                }

            // DWARF084/085: [RestatesBase] pairs, checked against the base pair they name. Runs here because it
            // needs the RESOLVED mappings — the point is to catch a restatement that is present but no longer does
            // the same thing, which no count of attributes could see.
            CheckRestatedBases(ctx.SemanticModel.Compilation,
                decls,
                policy,
                acc,
                LocationInfo.From(classSyntax.Identifier.GetLocation()));

            // A mapper nested inside another type (e.g. inside the service that owns it) must have its generated
            // half re-declared inside that same containing type. Skipped for the co-located ([GenerateMap]) form,
            // whose emitted mapper is a brand-new class rather than the other half of the user's partial.
            var containingTypes = separateEmit
                ? new List<string>()
                : ContainingTypeDeclarations(classSymbol, classSyntax, diagnostics);

            // nameof-reference the MapConfig convention methods so a consumer's IDE0051-as-error build does not flag
            // its own compile-time config as an unused private member. Emitted in a generated static constructor —
            // so only when the class declares no static constructor of its own (that slot must be free), and not for
            // the co-located form (a brand-new emitted class, not the other half of the user's partial).
            var conventionRefs =
                !separateEmit && !classSymbol.StaticConstructors.Any(c => !c.IsImplicitlyDeclared)
                    ? mapConfig.ConventionMethodNames.Distinct(StringComparer.Ordinal)
                        .OrderBy(n => n, StringComparer.Ordinal).ToList()
                    : new List<string>();

            // A co-located mapper is a new top-level internal class, so the assembly can always name it. Any other
            // mapper hidden inside a private / protected / private protected type is left out of the aggregates
            // (they cannot reference it) — and told so, rather than silently (DWARF110).
            var hidingLink = separateEmit ? null : FirstUnnameableLink(classSymbol);
            if (hidingLink is not null)
            {
                diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.MapperLeftOutOfAggregates,
                    LocationInfo.From(classSyntax.Identifier.GetLocation()),
                    classSymbol.ToDisplayString(NestedTypeNameFormat),
                    MessageArg2: $"'{hidingLink.ToDisplayString(NestedTypeNameFormat)}' is " +
                                 AccessibilityText(hidingLink.DeclaredAccessibility)));
            }

            // Round 35 T20: user-written code on the mapper can call a mapping method again, and that loop is one
            // the depth guard never counts. Every declared mapping method of such a mapper checks the stack on entry.
            var emittedMethods = HoldsUserWrittenCode(classSymbol)
                ? methods.Select(m => m.IsPartial ? m with { ChecksStack = true } : m).ToList()
                : methods;

            return new MapperClassModel(
                classSymbol.ContainingNamespace.IsGlobalNamespace ? "" : classSymbol.ContainingNamespace.ToDisplayString(),
                emitClassName,
                emitAccessibility,
                EquatableArray.From(emittedMethods),
                EquatableArray.From(diagnostics),
                EquatableArray.From(synthesized.Values.OrderBy(m => m.Name, StringComparer.Ordinal)),
                EquatableArray.From(roundTrips),
                generateExtensions,
                hasParameterlessCtor,
                EquatableArray.From(containingTypes),
                EquatableArray.From(conventionRefs),
                registerCollectionShapes,
                EquatableArray.From(handWrittenProvides),
                hidingLink is null);
        }

        /// <summary>
        ///     True when the mapper class, or a class it derives from, declares a method with a body the user wrote.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Round 35 T20. Everything a mapper can be told to call is a method on the mapper: a
        ///         <c>[MapProperty(Use = ...)]</c> converter, a method adopted by its signature, a
        ///         <c>[MapConstructor]</c> factory, a <c>When</c> predicate, a <c>[MapValue(Use = ...)]</c> source, a
        ///         <c>[BeforeMap]</c> or <c>[AfterMap]</c> hook. Any of them can call a mapping method again - directly,
        ///         through the ambient facade, through another mapper - and the generator's cycle analysis sees only
        ///         the calls it emits. Measured, one process per case, on a chain 200,000 levels deep: a member
        ///         converter, an adopted method, an after-hook in each mode, an update-into converter, a converter
        ///         calling <c>Dwarf.Map</c> and a span map's element converter each ended in a stack overflow, which
        ///         cannot be caught.
        ///     </para>
        ///     <para>
        ///         Asked of the class rather than of what a given method binds, on purpose: the set of ways a method
        ///         comes to be called is long and grows, and one missed kind is a process death. A mapper with no
        ///         method of its own - the <c>[GenerateMap]</c> form, or partial declarations only - is not asked to
        ///         pay for the check (about 1 ns a call, measured), which is what keeps a plain map at its cost.
        ///         Code that reaches a mapper from OUTSIDE it (a property getter or a conversion operator on a mapped
        ///         type that holds a mapper of its own) is beyond this rule, and the docs say so.
        ///     </para>
        /// </remarks>
        private static bool HoldsUserWrittenCode(INamedTypeSymbol mapper)
        {
            for (var type = mapper; type is not null && type.SpecialType != SpecialType.System_Object; type = type.BaseType)
                foreach (var member in type.GetMembers())
                    if (member is IMethodSymbol { MethodKind: MethodKind.Ordinary, IsAbstract: false } method && IsWrittenByHand(method))
                    {
                        return true;
                    }

            return false;
        }

        /// <summary>
        ///     Whether <paramref name="method" /> is its author's own, body and all. The other kind is a partial declaration
        ///     nobody has implemented, which asks for a body: a map. Of a partial method that is implemented both halves are
        ///     its author's, and a second body beside theirs is <c>CS0757</c> (round 37, E-19).
        /// </summary>
        private static bool IsWrittenByHand(IMethodSymbol method)
        {
            return !method.IsPartialDefinition || method.PartialImplementationPart is not null;
        }

        /// <summary>
        ///     The mapper's hand-written one-parameter methods, counted by name: the converters a <c>Use=</c> names and
        ///     type matching adopts (<c>CollectMethods</c>), less the partial declarations the generator implements. The
        ///     recursion tables key a declared map by its bare name unless the name is overloaded, and they are seeded
        ///     with this count so that a hand-written method sharing the name is an overload too.
        /// </summary>
        /// <remarks>
        ///     Without it a hand-written <c>Tag Map(int v)</c> beside the one declared <c>partial BarDto Map(Bar b)</c>
        ///     had the declared map's key: the call to it read as <c>Map(Bar)</c> calling itself, so the hand-written
        ///     call was routed to <c>Map(Bar)</c>'s depth companion (CS1503 in the generated file), and under Preserve a
        ///     constructor argument it filled was refused as cyclic (DWARF030) - with or without a cycle in the graph.
        /// </remarks>
        private static Dictionary<string, int> CountHandWrittenConverters(INamedTypeSymbol classSymbol)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var m in classSymbol.GetMembers().OfType<IMethodSymbol>())
                if (m is { MethodKind: MethodKind.Ordinary, ReturnsVoid: false, Parameters.Length: 1 } && IsWrittenByHand(m))
                {
                    counts.TryGetValue(m.Name, out var prev);
                    counts[m.Name] = prev + 1;
                }

            return counts;
        }

        /// <summary>
        ///     A nested type's name qualified by its CONTAINING types and nothing else — <c>Outer.Inner.M</c> — which is
        ///     how a reader finds it in their own file. <see cref="SymbolDisplayFormat.MinimallyQualifiedFormat" />
        ///     prints a nested type as its bare name, which names the wrong thing when two types nest an <c>M</c>.
        /// </summary>
        private static readonly SymbolDisplayFormat NestedTypeNameFormat = new(
            typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
            genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters);

        /// <summary>
        ///     The type that stops code at namespace scope in the same assembly from naming <paramref name="type" />:
        ///     the first of <paramref name="type" /> and the types it is nested in, innermost first, whose
        ///     accessibility is not <c>public</c>, <c>internal</c> or <c>protected internal</c>. <see langword="null" />
        ///     when every link is reachable, so the assembly's top-level generated classes can name it.
        /// </summary>
        internal static INamedTypeSymbol? FirstUnnameableLink(INamedTypeSymbol type)
        {
            for (var current = type; current is not null; current = current.ContainingType)
            {
                if (current.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal))
                {
                    return current;
                }
            }

            return null;
        }

        // ISSUE-044: required for the same reason as ReadableMembers/WritableMembers — the walk composes both, so a
        // defaulted call here drops the mapper's AllowNonPublic opt-in just as silently.
        private static IEnumerable<(string Name, ITypeSymbol Type)> ReadOnlyMembers(
            ITypeSymbol type,
            Compilation? compilation,
            bool allowNonPublic)
        {
            return MemberFacts.ReadOnly(type, compilation, allowNonPublic).Select(m => (m.Name, m.Type));
        }

        /// <summary>
        ///     <c>DWARF007</c> for a member of <paramref name="target" /> that the generated code cannot assign. Of one that an
        ///     interface inherits twice it says so: that one is read-only in neither, and it is reported without a value for it too.
        /// </summary>
        private static DiagnosticInfo NotAssignable(string name, ITypeSymbol target, Compilation compilation, bool allowNonPublic, LocationInfo? location)
        {
            return new DiagnosticInfo(DiagnosticDescriptors.ReadOnlyDestinationMember,
                location,
                name,
                MessageArg2: MemberFacts.InheritedTwice(target, compilation, allowNonPublic).Any(m => StringComparer.Ordinal.Equals(m.Name, name))
                    ? "is inherited from more than one interface, and C# cannot tell which is meant, so nothing can assign it; declare it on the interface itself"
                    : "is read-only; a matching source value cannot be assigned and would be lost");
        }

        /// <summary>
        ///     Whether the chosen constructor carries <c>[SetsRequiredMembers]</c>, which makes C# treat every
        ///     <c>required</c> member as already satisfied.
        /// </summary>
        /// <remarks>
        ///     Split out of <see cref="ComputeRequiredMustInitialize" /> because DWARF079 needs the same fact for a
        ///     different question: that method answers "which required members must ALSO appear in the
        ///     initializer", while DWARF079 asks "would omitting this required member actually break the build".
        ///     Under <c>[SetsRequiredMembers]</c> the answer to the second is no, and ignoring the member is
        ///     legitimate.
        /// </remarks>
        private static bool CtorSetsRequiredMembers(IMethodSymbol ctor)
        {
            return ctor.GetAttributes()
                .Any(a => KnownNames.IsAttributeClass(a.AttributeClass, SetsRequiredMembersAttribute));
        }

        /// <summary>
        ///     Hand-written methods marked <c>[ProvidesMap]</c>, validated to the shape the ambient registry can
        ///     hold: one parameter in, one value out, publicly nameable on both sides.
        /// </summary>
        /// <remarks>
        ///     Silently skipping a mis-shaped method would be the wrong trade — the author asked for a
        ///     registration and would get none, with no indication why. The shape is checked here and refused with
        ///     DWARF082 rather than dropped.
        /// </remarks>
        private static List<HandWrittenProvide> CollectHandWrittenProvides(OwnMethods own, List<DiagnosticInfo> diagnostics)
        {
            var result = new List<HandWrittenProvide>();

            foreach (var member in own.Declaring.GetMembers())
            {
                if (member is not IMethodSymbol method)
                {
                    continue;
                }

                var marked = method.GetAttributes().Any(a =>
                    KnownNames.IsAttributeNamed(a.AttributeClass, KnownNames.ProvidesMap, KnownNames.Ns));

                if (!marked)
                {
                    continue;
                }

                var shapeOk = method.Parameters.Length == 1 && !method.ReturnsVoid && method.DeclaredAccessibility == Accessibility.Public && IsEffectivelyPublic(method.Parameters[0].Type) && IsEffectivelyPublic(method.ReturnType);

                if (!shapeOk)
                {
                    diagnostics.Add(new DiagnosticInfo(
                        DiagnosticDescriptors.ProvidesMapInvalidShape,
                        LocationInfo.FromFirst(method.Locations),
                        method.Name));
                    continue;
                }

                if (own.CanCall(method, diagnostics))
                {
                    result.Add(new HandWrittenProvide(
                        method.Name,
                        TypeNames.Identity(method.Parameters[0].Type),
                        TypeNames.Identity(method.ReturnType),
                        method.IsStatic,
                        own.Through));
                }
            }

            return result;
        }

        /// <summary>
        ///     Of the names that the parameters of <paramref name="ctor" /> go by (<see cref="ConstructorDirectives.NamesOf(IMethodSymbol)" />), those
        ///     of one that sets a <c>required</c> member: C# wants that member in the object initializer as well (CS9035), unless the
        ///     constructor says <c>[SetsRequiredMembers]</c>.
        /// </summary>
        private static HashSet<string> ComputeRequiredMustInitialize(
            IMethodSymbol ctor,
            INamedTypeSymbol targetType,
            ConstructorDirectives directives)
        {
            // If the chosen ctor is annotated [SetsRequiredMembers], C# considers all required members
            // satisfied — no double-set needed.
            var ctorHasSetsRequired = ctor.GetAttributes()
                .Any(a => KnownNames.IsAttributeClass(a.AttributeClass, SetsRequiredMembersAttribute));

            if (ctorHasSetsRequired)
            {
                return new HashSet<string>(StringComparer.Ordinal);
            }

            // The parameters that set a required member, from the target type hierarchy.
            var required = new HashSet<string>(StringComparer.Ordinal);
            foreach (var current in MemberFacts.TypeAndBasesBelowObject(targetType))
                foreach (var member in current.GetMembers())
                    if (member is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true } && directives.ParameterNamed(ctor, member.Name) is { } parameter)
                    {
                        required.Add(parameter.Name);
                    }

            return directives.NamesOf(ctor, parameter => required.Contains(parameter.Name));
        }

        /// <summary>
        ///     The destination members an unscoped <c>[MapIgnore]</c> can legitimately name on a target, by name:
        ///     WRITABLE members (excluded from mapping) plus READ-ONLY members (an ignore there suppresses the
        ///     silent-loss warning — see the read-only guard in <c>ResolveMembers</c>). Derived from the same two
        ///     member walks resolution consults, with the set's own comparer, so the question asked is "could real
        ///     resolution have read this name?" rather than a re-guess of what resolution does.
        /// </summary>
        private static Dictionary<string, ISymbol> IgnorableMembers(
            ITypeSymbol target,
            Compilation compilation,
            bool allowNonPublic,
            Dictionary<ITypeSymbol, Dictionary<string, ISymbol>> memo)
        {
            if (memo.TryGetValue(target, out var cached))
            {
                return cached;
            }

            var members = new Dictionary<string, ISymbol>(IgnoreNameComparer);
            foreach (var m in MemberFacts.Writable(target, compilation, allowNonPublic)) members[m.Name] = m.Symbol;
            foreach (var m in MemberFacts.ReadOnly(target, compilation, allowNonPublic)) members[m.Name] = m.Symbol;
            memo[target] = members;
            return members;
        }

        /// <summary>
        ///     The directives of a map as its target's constructor reads them. Of the ignores, those that name one of
        ///     <paramref name="members" /> (<see cref="IgnorableMembers" />): any other excludes nothing, and is reported
        ///     for it (<c>DWARF095</c>). A copy, because <c>[FlattenGraph]</c> later adds the members it fills to
        ///     them, and a parameter that sets one of those is given its value as ever. Of the
        ///     <paramref name="retired" /> members (<see cref="RetiredMembers" />) as well: a private field can bear a parameter's name.
        /// </summary>
        private static ConstructorDirectives DirectivesForTheConstructor(PairDirectives said, Dictionary<string, ISymbol> members, List<string> retired)
        {
            return new ConstructorDirectives(members,
                said.Named,
                said.Ignored.Where(members.ContainsKey).OrderBy(name => name, StringComparer.Ordinal).ToList(),
                ExtrasByTarget(said.Extras),
                said.Formats,
                retired.Where(members.ContainsKey).ToList())
                .Copying(said.Reinterpreted, said.Shared, said.Dense);
        }

        /// <summary>
        ///     What the <c>[MapProperty]</c> directives of a map say beyond their two names, by the name each gives its target. Of
        ///     several for one target the last is kept; the second is reported whatever it says (<c>DWARF011</c>).
        /// </summary>
        private static Dictionary<string, (bool HasNullSub, TypedConstant NullSub, string? When, string? NullSubLiteral, bool KeepDefault)> ExtrasByTarget(
            IReadOnlyList<(string Target, bool HasNullSub, TypedConstant NullSub, string? When, string? NullSubLiteral, bool KeepDefault)>? extras)
        {
            var byTarget = new Dictionary<string, (bool HasNullSub, TypedConstant NullSub, string? When, string? NullSubLiteral, bool KeepDefault)>(StringComparer.Ordinal);
            foreach (var e in extras ?? [])
                byTarget[e.Target] = (e.HasNullSub, e.NullSub, e.When, e.NullSubLiteral, e.KeepDefault);
            return byTarget;
        }

        /// <summary>
        ///     The per-endpoint half of the <c>DWARF095</c> "names no destination member" check (B20). Marks
        ///     which CLASS-level unscoped ignore names are live against <paramref name="targetType" /> (the
        ///     class-wide verdict is delivered once, after every endpoint has been seen), and — when
        ///     <paramref name="method" /> is given — reports each METHOD-level name that matches nothing on that
        ///     method's own destination. Span and async-stream methods pass <c>null</c>: every method-site
        ///     directive there is already <c>DWARF090</c>'s to report, matched or not, and two ids about one
        ///     attribute would send the caller in two directions.
        /// </summary>
        private static void JudgeUnscopedIgnores(
            List<string> classIgnores,
            HashSet<string> liveClassIgnores,
            IMethodSymbol? method,
            ITypeSymbol targetType,
            Compilation compilation,
            bool allowNonPublic,
            LocationInfo? methodLocation,
            List<DiagnosticInfo> diagnostics,
            Dictionary<ITypeSymbol, Dictionary<string, ISymbol>> memo)
        {
            var members = IgnorableMembers(targetType, compilation, allowNonPublic, memo);
            foreach (var n in classIgnores)
                if (members.ContainsKey(n))
                {
                    liveClassIgnores.Add(n);
                }

            if (method is null)
            {
                return;
            }

            foreach (var n in ReadIgnores(method))
                if (!members.ContainsKey(n))
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.UnscopedIgnoreNoMatch,
                        methodLocation,
                        $"[MapIgnore(\"{n}\")] on '{method.Name}' names no destination member of " + $"'{targetType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' — it " + "excludes nothing (directive names match exactly, including case); fix the name or " + "remove the attribute"));
                }
        }

        private static IEnumerable<string> ReadIgnores(ISymbol symbol)
        {
            return symbol.GetAttributes()
                .Where(a => KnownNames.IsAttributeClass(a.AttributeClass, KnownNames.MapIgnoreFqn))
                .Select(a => a.ConstructorArguments.Length == 1 ? a.ConstructorArguments[0].Value : null)
                .OfType<string>();
        }

        /// <summary>
        ///     Reads <c>[MapIgnoreSource("Member")]</c> names — the source-side mirror of <see cref="ReadIgnores" />.
        ///     Used to suppress the DWARF039 source-coverage suggestion for specific source members.
        /// </summary>
        private static IEnumerable<string> ReadIgnoreSources(ISymbol symbol)
        {
            return symbol.GetAttributes()
                .Where(a => KnownNames.IsAttributeClass(a.AttributeClass, KnownNames.MapIgnoreSourceFqn))
                .Select(a => a.ConstructorArguments.Length == 1 ? a.ConstructorArguments[0].Value : null)
                .OfType<string>();
        }

        /// <summary>
        ///     The one gate both ELEMENT-WISE endpoints pass through: everything declared on a span or
        ///     async-stream method — or on its class — that cannot reach the auto-synthesized ELEMENT mapper.
        ///     <para>
        ///         Hoisted rather than duplicated. The <c>DWARF077</c> explicit-only check was written twice, once
        ///         in each branch, and the surface matrix then found ten more directives with the same silence at
        ///         the same two endpoints: a second copy of the reasoning is how the next one gets added to one
        ///         branch and forgotten in the other. Whatever else turns out to be dropped element-wise belongs
        ///         here, next to the two cases measured so far, not in a third place.
        ///     </para>
        ///     <para>
        ///         The readers are the SAME ones resolution uses — <see cref="ReadIgnores" /> and
        ///         <see cref="ReadExplicitMaps" /> — so this reports exactly the applications that would have been
        ///         honoured at a create map and nothing else. Re-parsing the attributes here would drift from what
        ///         is actually dropped, and would re-open the malformed-argument hole those two readers close (a
        ///         <c>[MapIgnore(null)]</c> yields no name and must reach neither the model nor a message).
        ///         The overloads they skip are already <c>DWARF088</c>'s, so nothing is reported twice.
        ///     </para>
        ///     <para>
        ///         A CLASS-scoped directive is additionally required to NAME A MEMBER of the element pair's target.
        ///         Class-wide directives are meant to be tolerated where they match nothing — a mapper declaring a
        ///         create map over one pair and a span map over an unrelated one carries an ignore that is about the
        ///         first pair only — so without that filter the gate reported a pair the caller never wrote about
        ///         and prescribed a remedy naming a member the type does not have. The method site is deliberately
        ///         NOT filtered: a directive written on the span method is about that method and nothing else, so a
        ///         name matching no member there is a mistake worth stating rather than another pair's business.
        ///     </para>
        /// </summary>
        /// <param name="method">The span or async-stream mapping method.</param>
        /// <param name="decls">What its mapper class declares, and says of a pair that it declares no map of.</param>
        /// <param name="srcElement">The element pair's source type, named in the remedy.</param>
        /// <param name="tgtElement">
        ///     The element pair's target type. Named in the remedy, and — for the CLASS site — the type whose
        ///     writable members decide whether there is anything here to report at all.
        /// </param>
        /// <param name="policy">
        ///     The mapper's policy: <c>ExplicitOnly</c> (<c>[DwarfMapper(AutoMatchMembers = false)]</c> is in force)
        ///     and <c>AllowNonPublic</c> (<c>[DwarfMapper(AllowNonPublic = true)]</c>, widening the enumeration below —
        ///     so a class-scoped <c>[MapIgnore]</c> naming a non-public destination member is still recognised as one
        ///     this gate has something to say about). One argument rather than two adjacent bools a transposed call
        ///     would compile clean with (round 31 T08).
        /// </param>
        /// <param name="compilation">
        ///     The compilation the element target's writable members are enumerated against, for the class-site
        ///     filter described above.
        /// </param>
        /// <param name="location">The declaration site every report made here is anchored to.</param>
        /// <param name="diagnostics">Diagnostic sink; one entry per directive that cannot reach the element pair.</param>
        /// <returns>
        ///     <c>true</c> when the method must not be emitted at all. Only the explicit-only refusal returns it:
        ///     a trust boundary that cannot be enforced must not be half-applied, whereas a dropped
        ///     <c>[MapIgnore]</c> leaves a mapper that still works — and a blocking error there would strand every
        ///     partial method on the class behind <c>CS8795</c>, hiding the very refusal it was raised to deliver.
        /// </returns>
        private static bool ReportElementWiseDirectiveGaps(
            IMethodSymbol method,
            MapperDeclarations decls,
            ITypeSymbol srcElement,
            ITypeSymbol tgtElement,
            MapperPolicy policy,
            Compilation compilation,
            LocationInfo? location,
            List<DiagnosticInfo> diagnostics)
        {
            if (policy.ExplicitOnly)
            {
                diagnostics.Add(new DiagnosticInfo(
                    DiagnosticDescriptors.ExplicitOnlyNotElementWise,
                    location,
                    method.Name));
                return true;
            }

            var src = srcElement.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            var tgt = tgtElement.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

            // The destination members the element pair actually has. [MapIgnore] names a DESTINATION member, so
            // this is the same set resolution consults when deciding what an ignore excludes. Built lazily
            // because the overwhelmingly common case is a class with no unscoped [MapIgnore] at all.
            HashSet<string>? elementTargetMembers = null;

            foreach (var (symbol, site) in new[]
                     {
                         ((ISymbol)method, "mapping method"), (decls.ClassSymbol, "mapper class")
                     })
            {
                var isClassSite = !ReferenceEquals(symbol, method);

                // What the class leaves out of a pair that it declares is left out of the elements as well.
                if (isClassSite && ClassIgnoresSpeakOf(decls, srcElement, tgtElement))
                {
                    continue;
                }

                foreach (var ignored in ReadIgnores(symbol))
                {
                    // A class-level [MapIgnore] is class-WIDE, and being tolerated where it matches nothing is how
                    // it is meant to work: a mapper declaring a create map over (Src, Dst) and a span map over an
                    // unrelated (Foo, Bar) legitimately carries an ignore that is about Dst alone. Reported
                    // unfiltered, this named a pair the caller never wrote about and prescribed
                    // [MapIgnore<Bar>("Id")] for a type with no Id — as a warning this repository escalates to an
                    // error. That is the objection the [MapProperty] exclusion below already makes; it belongs to
                    // both attributes, and applying it to one was the defect.
                    //
                    // Matched with IgnoreNameComparer — the comparer the ignore set resolution consults is built
                    // with — rather than a comparer chosen here. This asks "would real resolution have honoured
                    // this name?", and only the set's own comparer can answer it. Written case-INSENSITIVE first,
                    // on the reasoning that a member differing only in case is one the caller plausibly meant:
                    // backwards, because the set is ordinal, so [MapIgnore("id")] against a property Id excludes
                    // nothing at the create map either. There is no element-wise gap to report, and reporting one
                    // prescribed a pair-scoped form that would not work at all.
                    if (isClassSite)
                    {
                        elementTargetMembers ??= new HashSet<string>(
                            MemberFacts.Writable(tgtElement, compilation, policy.AllowNonPublic).Select(m => m.Name),
                            IgnoreNameComparer);
                        if (!elementTargetMembers.Contains(ignored))
                        {
                            continue;
                        }
                    }

                    Report($"[MapIgnore(\"{ignored}\")] on this {site}",
                        $"[MapIgnore<{tgt}>(\"{ignored}\")]",
                        MemberDirectiveElsewhere);
                }

                // Only the method site: the pair-scoped [MapProperty<S,T>] IS the class form, and the class's
                // unscoped applications belong to whatever [GenerateMap] pair the class declares rather than to a
                // method — reporting them here would name a pair the caller never wrote about.
                if (isClassSite)
                {
                    continue;
                }

                foreach (var (source, target, _, _) in ReadExplicitMaps(symbol))
                    Report($"[MapProperty(\"{source}\", \"{target}\")] on this {site}",
                        $"[MapProperty<{src}, {tgt}>(\"{source}\", \"{target}\")]",
                        MemberDirectiveElsewhere);
            }

            // The METHOD-scoped [MapNullSkip], for the same reason and with the same remedy — the element pair takes
            // its null-skip policy from ResolveNullSkip, which has no method to consult for a pair reached
            // element-wise. Read through the same reader resolution uses, so the malformed-argument fallback is one
            // rule rather than two, and reported whatever the value is: a discarded [MapNullSkip(false)] on a class
            // that enables skipping is exactly as silent as a discarded `true`.
            //
            // The VALUE is rendered explicitly on both halves even when the caller wrote the bare form. A remedy of
            // [MapNullSkip<Src, Dst>] copied out in answer to a written [MapNullSkip(false)] would invert the
            // semantics the caller asked for, which is a worse outcome than quoting them a form they did not type.
            //
            // Only the method site: the arity-0 form is AttributeTargets.Method by AttributeUsage, and the class's
            // own [DwarfMapper(SkipNullSourceMembers = …)] does reach the element pair (as classDefault), so there
            // is nothing dropped at the class site to report.
            if (ReadMapNullSkip(method) is { } nullSkip)
            {
                var arg = nullSkip ? "true" : "false";
                // The tail states only what was MEASURED, and it has been wrong in both directions once already.
                // An early draft claimed the method form was "refused at projection" while the projection resolver
                // was deliberately not fed the scoped forms, so it was SILENT there; that was corrected to
                // "silent", and the correction went stale the moment the scoped forms were threaded. It is now
                // refused there — the resolver reports DWARF028 per affected member, because an object initializer
                // constructs the destination and "keep its current value" has no current value to keep. Pinned in
                // both directions in MapNullSkipScopeTests; do not edit this sentence without re-measuring.
                Report($"[MapNullSkip({arg})] on this mapping method",
                    $"[MapNullSkip<{src}, {tgt}>({arg})]",
                    "The method form is honoured at the create-map and update-into endpoints, and refused at " +
                    "projection (DWARF028 — an object initializer constructs the destination, so \"keep its " +
                    "current value\" has nothing to keep). " +
                    "[DwarfMapper(SkipNullSourceMembers = " +
                    arg +
                    ")] reaches the element pair too, if the " +
                    "policy is meant to be the whole mapper's.");
            }

            // The METHOD-scoped [MapValue]. Read through ReadMapValues — the reader resolution itself uses — so an
            // application whose target is absent or not a string is dropped by one rule rather than two, and never
            // reaches a message with the word "null" in it. Reported for EVERY application, malformed included: a
            // [MapValue] naming no writable member is refused as DWARF042 at the create map and refused as nothing
            // at all here, so "it does not reach the element pair" is the true statement in both cases.
            //
            // The written form is echoed faithfully — constant, Use=, or neither — for the reason the [MapNullSkip]
            // arm above records: a remedy that quietly changes what the caller asked for is worse advice than none.
            // The pair-scoped remedy was MEASURED before it was prescribed: [MapValue<Dst>("Name", "x")] on the
            // mapper class reads Honoured at SpanMap and at AsyncStream, output differing by the assigned constant.
            foreach (var mv in ReadMapValues(method))
            {
                // A constant this library does not render (an array, a typeof, an error constant) falls back to
                // the BARE form rather than to a quoted "null": the target is still named and the value is simply
                // left out, which is honest, where printing a constant the caller did not write is not.
                var constant = mv.IsConstant ? FormatWrittenConstant(mv.Value) : null;
                var written = mv.Use is not null
                    ? $"[MapValue(\"{mv.Target}\", Use = \"{mv.Use}\")]"
                    : constant is not null
                        ? $"[MapValue(\"{mv.Target}\", {constant})]"
                        : $"[MapValue(\"{mv.Target}\")]";
                var remedy = "[MapValue<" + tgt + ">" + written.Substring("[MapValue".Length);
                // The tail says "reaches", not "is honoured": a well-formed [MapValue] is assigned at those
                // endpoints, a malformed one is refused there, and both are cases of the directive ARRIVING.
                // Projection is now one of them (D9 closed) — a constant becomes a literal in the SELECT, and the
                // Use= form alone is refused there as DWARF028. The sentence is pinned in both directions,
                // because it has been wrong in both: it claimed projection while the resolver never saw the
                // directive, and then claimed silence after the threading landed.
                Report(written + " on this mapping method",
                    remedy,
                    "The unscoped form reaches the create-map, update-into and projection endpoints — the " + "constant is assigned there, and a malformed one is refused there (at projection a " + "Use= value provider is refused too, as DWARF028: a query provider cannot call a method).");
            }

            // The METHOD-scoped [Flatten]. No pair-scoped twin exists, so the remedy is the dotted source path on
            // [MapProperty<Src, Dst>], one per pulled-up leaf — measured Honoured at SpanMap and AsyncStream
            // before being prescribed, because a remedy nobody ran is how a diagnostic sends a caller in a circle.
            // Read through ReadFlattenRoots, which already drops an absent or non-string argument.
            foreach (var root in ReadFlattenRoots(method))
                Report($"[Flatten(\"{root}\")] on this mapping method",
                    $"[MapProperty<{src}, {tgt}>(\"{root}.<leaf>\", \"<leaf>\")], one per pulled-up leaf",
                    "The directive is honoured at the create-map, update-into and projection endpoints, which is " + "why its silence here is worth saying out loud.");

            // The METHOD-scoped [Reinterpret], through ReadReinterpretMembers — the reader both the create-map and
            // the update-into branches resolve with, so an application whose single argument is not a string yields
            // no directive and reaches neither the model nor a message.
            //
            // This one takes ReportWithFix rather than Report, and the reason is worth stating rather than
            // inferring: [Reinterpret] has NO pair-scoped twin, so "write it pair-scoped on the mapper class" —
            // the sentence every other arm here ends with — would name a form that does not exist. The remedy is a
            // DECLARED create map, MEASURED before it was prescribed: with [Reinterpret("Data")] on a
            // `partial Dst Map(Src s)` beside the span method, the emitted loop is `d[__i] = Map(s[__i]);` and the
            // member is assigned through __DwarfBlit_… (MemoryMarshal.Cast), where without it the same member goes
            // through a per-element numeric conversion helper. Same reading at the async stream
            // (`yield return Map(…)`). A remedy nobody ran is how a diagnostic sends a caller in a circle.
            //
            // The tail names the create map and the update-into and stops there. PROJECTION is deliberately absent:
            // it is not read there either — a blit reinterprets one array's memory as another, and only two
            // branches call this reader — and a message that claims an endpoint honours a directive it discards is
            // the exact defect this gate exists to remove.
            foreach (var member in ReadReinterpretMembers(method))
                ReportWithFix($"[Reinterpret(\"{member}\")] on this mapping method",
                    "[Reinterpret] has no pair-scoped form, so the remedy is a DECLARED create map rather than a " +
                    $"re-scoped attribute: put [Reinterpret(\"{member}\")] on a `partial {tgt} <Name>({src} s)` " +
                    "on this mapper class. An element-wise map resolves its element pair through a declared " +
                    "mapping method where one exists rather than synthesizing one, so that create map is what " +
                    "this method's loop calls and the forced blit runs per element through it.",
                    "The directive is honoured at the create-map and update-into endpoints, which is why its " + "silence here is worth saying out loud — and the create map also VALIDATES it (DWARF022 for " + "a member that is not an unmanaged array on both sides, or names no writable destination " + "member at all); nothing validated it here either.");

            // The METHOD-scoped [MapShare], through ReadShareMembers -- the reader the create-map and
            // update-into branches resolve with, so an application whose single argument is not a string yields
            // no directive and reaches neither the model nor a message.
            //
            // ADDED 2026-09-10, and the gap it closes is exactly its sibling's. Round 29 shipped [MapShare] and
            // [Reinterpret] together and gave this gate an arm for ONE of them; a [MapShare] on a span or
            // async-stream map was discarded IN SILENCE -- verified by probe before this was written, the
            // generator reported nothing at all. The member was COPIED instead of shared, which is correct code
            // and not the aliasing the caller asked for: nothing fails, and their assumption about reference
            // identity is simply false. That is the worst shape of silence this gate exists to remove.
            //
            // ReportWithFix rather than Report, for [Reinterpret]'s reason: [MapShare] has no pair-scoped twin,
            // so "write it pair-scoped on the mapper class" would name a form that does not exist.
            foreach (var member in ReadShareMembers(method))
                ReportWithFix($"[MapShare(\"{member}\")] on this mapping method",
                    "[MapShare] has no pair-scoped form, so the remedy is a DECLARED create map rather than a " +
                    $"re-scoped attribute: put [MapShare(\"{member}\")] on a `partial {tgt} <Name>({src} s)` " +
                    "on this mapper class. An element-wise map resolves its element pair through a declared " +
                    "mapping method where one exists rather than synthesizing one, so that create map is what " +
                    "this method's loop calls and the share happens per element through it.",
                    "The directive is honoured at the create-map and update-into endpoints, which is why its " +
                    "silence here is worth saying out loud -- and those endpoints also PROVE it (DWARF104 for a " +
                    "member whose reachable graph is provably mutable, which no assertion may override); " +
                    "nothing proved it here either.");

            return false;

            void Report(string written, string remedy, string elsewhere)
            {
                ReportWithFix(written,
                    $"Write it PAIR-SCOPED on the mapper class — {remedy} — which does apply here.",
                    elsewhere);
            }

            void ReportWithFix(string written, string fix, string elsewhere)
            {
                diagnostics.Add(new DiagnosticInfo(
                    DiagnosticDescriptors.DirectiveNotAppliedElementWise,
                    location,
                    $"{written} does not reach '{method.Name}'. An element-wise map resolves no members itself: it " + $"maps each '{src}' to a '{tgt}' through an auto-synthesized mapper, which is shared by every " + "route to that pair and therefore takes its configuration only from directives that name the " + $"pair. {fix} " + elsewhere));
            }
        }

        /// <summary>
        ///     The one gate every mapping method passes through: a directive the generator reads at ONE endpoint
        ///     only, written at one of the other four, where it is discarded without a word.
        ///     <para>
        ///         Hoisted from the start rather than written per endpoint, which is the shape this branch has
        ///         had to unpick seven times. The silence is not element-wise — it also covers update-into,
        ///         projection and the create map, so <see cref="ReportElementWiseDirectiveGaps" /> is the wrong
        ///         home for it — and it is not one directive: the surface matrix recorded the identical finding
        ///         for <c>[FlattenGraph]</c>, <c>[MapDerivedType]</c> and <c>[ReverseMap]</c> (D11, D8, D13),
        ///         whose home is the CREATE MAP, and then again for <c>[MapCollectionKey]</c> (D14), whose home
        ///         is the UPDATE-INTO. Five call sites of one function, so a sixth endpoint inherits the check
        ///         instead of having to be taught it.
        ///     </para>
        ///     <para>
        ///         Each arm names its own home endpoint and is skipped there. That is what makes this one gate
        ///         rather than two mirror-image ones: "read at exactly one endpoint" is the shape, and which
        ///         endpoint that is belongs to the directive, not to the gate.
        ///     </para>
        ///     <para>
        ///         The readers are the SAME ones the honouring branch resolves with, so this reports exactly the
        ///         applications that would have been read there and nothing else. Re-parsing the attributes here
        ///         would drift from what is actually dropped and would re-open the malformed-argument hole those
        ///         readers close — <c>[FlattenGraph(null, null)]</c> and <c>[MapCollectionKey(null, null)]</c>
        ///         yield no directive and must reach neither the model nor a message.
        ///     </para>
        ///     <para>
        ///         Reported per APPLICATION, malformed applications included, for the reason A8's
        ///         <c>[MapValue]</c> arm gives: a <c>[FlattenGraph]</c> naming members that do not exist is
        ///         refused as <c>DWARF034</c> at the create map and refused as nothing at all here, so "it does
        ///         not reach this endpoint" is the true statement in both cases. That asymmetry is half of what
        ///         makes the silence worth a diagnostic — at its home endpoint even nonsense is validated.
        ///     </para>
        /// </summary>
        /// <param name="method">The create-map, update-into, projection, span or async-stream method.</param>
        /// <param name="srcType">The pair's source type — the element type at the two element-wise endpoints.</param>
        /// <param name="tgtType">The pair's target type — the element type at the two element-wise endpoints.</param>
        /// <param name="endpoint">
        ///     Which endpoint this method is. The reader-facing endpoint name and the adoption claim are both
        ///     DERIVED from it here rather than passed: a span or async-stream map resolves its element pair
        ///     through <see cref="TryResolveConversion" />, which adopts a DECLARED mapping method for that pair
        ///     before synthesizing one, so a create map carrying the directive is what the emitted loop calls
        ///     (<c>d[__i] = Map(s[__i]);</c>) and the directive genuinely arrives. MEASURED at both of them
        ///     before the message said it. Update-into, projection and the create map resolve their own members
        ///     and never call a sibling, so there the message claims only that the home endpoint honours the
        ///     directive — A8's revert is the standing proof that a prescribed remedy nobody ran is worse than
        ///     none. The adoption is of a CREATE map specifically, so it is claimed only by arms whose home is
        ///     the create map: nothing adopts a sibling update-into.
        /// </param>
        /// <param name="location">Where to report, or null.</param>
        /// <param name="diagnostics">The list every arm appends to.</param>
        private static void ReportDirectivesNotReadHere(
            IMethodSymbol method,
            ITypeSymbol srcType,
            ITypeSymbol tgtType,
            MapEndpointKind endpoint,
            LocationInfo? location,
            List<DiagnosticInfo> diagnostics)
        {
            var src = srcType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            var tgt = tgtType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            var endpointName = endpoint switch
            {
                MapEndpointKind.CreateMap => "create-map",
                MapEndpointKind.UpdateInto => "update-into",
                MapEndpointKind.Projection => "projection",
                MapEndpointKind.SpanMap => "span-map",
                _ => "async-stream"
            };
            var adoptsACreateMap = endpoint is MapEndpointKind.SpanMap or MapEndpointKind.AsyncStream;

            // ── Arms whose home is the CREATE MAP, skipped there ──────────────────────────────────────────────
            if (endpoint != MapEndpointKind.CreateMap)
            {
                // [FlattenGraph], read through the reader the create-map branch reads with, which already drops an
                // application whose two arguments are not both strings.
                foreach (var (navigation, collection) in ReadFlattenGraphAttributes(method))
                    Report($"[FlattenGraph(\"{navigation}\", \"{collection}\")]",
                        $"A graph flatten replaces the source of the destination collection '{collection}' with a " +
                        $"breadth-first walk of '{navigation}', and only the create map resolves one. Here the " +
                        $"directive is discarded and '{collection}' is filled by ordinary direct mapping instead, " +
                        "so the same declaration produces a walked graph on one overload of this mapper and a " +
                        "shallow copy on this one.",
                        MapEndpointKind.CreateMap);

                // [MapDerivedType], in BOTH of its forms, through the reader the create-map branch reads with —
                // which is also where the WRITTEN form comes from, so the message quotes the syntax the caller
                // typed rather than normalizing one into the other. The one reader is reused rather than a
                // second reader written, because a second reader of these attributes is precisely the shape that
                // has shipped two generator crashes on this branch.
                foreach (var (derivedSrc, derivedTgt, writtenGeneric) in
                         ReadDerivedTypeAttributes(method))
                {
                    var dSrc = derivedSrc.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                    var dTgt = derivedTgt.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                    Report(
                        writtenGeneric
                            ? $"[MapDerivedType<{dSrc}, {dTgt}>]"
                            : $"[MapDerivedType(typeof({dSrc}), typeof({dTgt}))]",
                        $"A dispatch arm decides which destination TYPE to construct — a '{dSrc}' becomes a " +
                        $"'{dTgt}' rather than a '{tgt}' — from the source's RUNTIME type, and only the create " +
                        $"map constructs one. Here the directive is discarded and a '{dSrc}' is mapped as a " +
                        $"'{src}', so every member '{dTgt}' declares beyond '{tgt}' is dropped. The create map " +
                        "also VALIDATES these arms (DWARF035 for a type that is not assignable, a duplicate " +
                        "source type, or a pair that is not mappable); nothing validated them here either.",
                        MapEndpointKind.CreateMap);
                }

                // [ReverseMap], through HasReverseMap — the same predicate CollectReverseRenames and the DWARF052
                // check both consult, so this reports exactly the methods a create map would have treated as
                // forward ones. AllowMultiple is false on this attribute, so there is one application or none.
                //
                // carriedByTheAdoptedSibling is FALSE here even at the element-wise endpoints, and that is the
                // point of the flag. The adoption sentence is true of a directive that changes what the create map
                // EMITS, because that emission is what the loop calls. [ReverseMap] changes nothing about the
                // method it sits on: it makes a SEPARATE, separately-declared inverse method inherit this one's
                // renames, inverted. Appending the sentence would have told a caller their inverse reaches the
                // span map, which is not a claim about anything.
                if (HasReverseMap(method))
                {
                    Report("[ReverseMap]",
                        $"[ReverseMap] makes a separately-declared inverse method — '{src} <Name>({tgt} t)' — " +
                        "inherit this one's simple renames with their ends swapped, and only the create map " +
                        "looks for one. The match is by signature: a forward " +
                        $"'{tgt} <Name>({src} s)' against an inverse " +
                        $"'{src} <Name>({tgt} t)', both one-parameter create maps, which no other endpoint's " +
                        "signature is. Here nothing looks for an inverse and nothing inherits a rename — and no " +
                        "DWARF052 is raised either, because that check lives on the same create-map path.",
                        MapEndpointKind.CreateMap,
                        false);
                }
            }

            // ── Arms whose home is the UPDATE-INTO, skipped there ─────────────────────────────────────────────
            //
            // [MapCollectionKey], read through ReadCollectionKeys — the reader ApplyCollectionKeyUpserts itself
            // reads with, so this reports exactly the applications the upsert path would have acted on and an
            // application whose two arguments are not both strings reaches neither.
            //
            // carriedByTheAdoptedSibling is FALSE even at the element-wise endpoints, and for a sharper reason
            // than [ReverseMap]'s: what a span or async-stream loop adopts is a declared CREATE map for the
            // element pair, and a declared update-into is not one. There is no sibling here whose emission this
            // method's loop calls, so claiming the directive arrives through one would be false.
            if (endpoint != MapEndpointKind.UpdateInto)
            {
                foreach (var (collection, key) in ReadCollectionKeys(method))
                    Report($"[MapCollectionKey(\"{collection}\", \"{key}\")]",
                        $"A key-based upsert MERGES the source elements into the '{collection}' list the " +
                        "destination already holds — matching on '" +
                        key +
                        "', replacing what matches and " +
                        "appending what does not, so untouched elements survive. That needs an existing " +
                        $"destination to merge into, and the {endpointName} endpoint builds a fresh one. Here " +
                        $"the directive is discarded and '{collection}' is built by whole-collection " +
                        "replacement, which is what it would have been without it. The update-into also " +
                        "VALIDATES this directive (DWARF074 for a member that is not mapped, is not a " +
                        "List<T> on both sides, has differing element types, or names a key the element type " +
                        "does not have); nothing validated it here either.",
                        MapEndpointKind.UpdateInto);
            }

            // ── An arm whose home is BOTH member-resolving endpoints, skipped at the other three ─────────────
            //
            // [MapDenseEnumKeys] fills a destination member with a LOOP that indexes a fixed-size inline array,
            // and only the create map and the update-into resolve destination members one at a time. Read
            // through ReadDenseEnumKeys — the reader both of those branches read with — so this reports exactly
            // the applications they would have acted on.
            //
            // carriedByTheAdoptedSibling is FALSE at the element-wise endpoints, on [MapCollectionKey]'s
            // reasoning rather than [FlattenGraph]'s: what a span or async-stream loop adopts is a mapping for
            // the ELEMENT pair, and this directive configures a member of the pair the method itself names. The
            // adopted sibling's own [MapDenseEnumKeys] would arrive; this method's does not, and saying it did
            // would prescribe a remedy that changes nothing.
            if (endpoint is not (MapEndpointKind.CreateMap or MapEndpointKind.UpdateInto))
            {
                foreach (var (denseMember, denseOffset) in ReadDenseEnumKeys(method))
                    Report(
                        denseOffset == 0
                            ? $"[MapDenseEnumKeys(\"{denseMember}\")]"
                            : $"[MapDenseEnumKeys(\"{denseMember}\", Offset = {denseOffset})]",
                        $"A dense fill writes an enum-keyed dictionary into the [InlineArray] member " +
                        $"'{denseMember}' by INDEXING it — a loop, one entry at a time — and only an endpoint " +
                        "that resolves destination members one at a time emits one. A projection is translated " +
                        "into an expression tree, which has no statement for a loop to live in; a span map and " +
                        "an async stream map each element through a mapper for the element pair and read no " +
                        "per-member directive at all. Here the directive is discarded and the member is " +
                        "resolved as if it had never been written — and a dictionary into an inline array is " +
                        "no conversion at all, so what the caller actually gets is the ordinary refusal for a " +
                        "member that cannot be mapped. The home endpoints also PROVE this directive (DWARF105 " +
                        "for an enum member that would index outside the array); nothing proved it here " +
                        "either.",
                        MapEndpointKind.CreateMap,
                        false);
            }

            // ── Two arms about a copy, which every endpoint makes but the query ───────────────────────────────
            // [MapShare] leaves out a copy and [Reinterpret] makes one in a block. The element-wise endpoints report
            // them with the other member directives (DWARF090).
            if (endpoint == MapEndpointKind.Projection)
            {
                foreach (var shared in ReadShareMembers(method))
                    Report($"[MapShare(\"{shared}\")]",
                        $"A query is an expression that its provider runs, and it makes each collection anew from what the provider reads, so '{shared}' is not shared with the source here.",
                        MapEndpointKind.CreateMap);

                foreach (var reinterpreted in ReadReinterpretMembers(method))
                    Report($"[Reinterpret(\"{reinterpreted}\")]",
                        $"A query is an expression that its provider runs, and a copy of memory cannot be part of one, so '{reinterpreted}' is mapped as it is without the directive.",
                        MapEndpointKind.CreateMap);
            }

            void Report(
                string written,
                string what,
                MapEndpointKind home,
                bool carriedByTheAdoptedSibling = true)
            {
                diagnostics.Add(new DiagnosticInfo(
                    DiagnosticDescriptors.DirectiveNotReadAtThisEndpoint,
                    location,
                    $"{written} on '{method.Name}' is not read at the {endpointName} endpoint. {what} " +
                    (home == MapEndpointKind.CreateMap
                        ? $"Declare it on a create map over the same pair — {written} on a " + $"`partial {tgt} <Name>({src} s)` on this mapper class — which does honour it."
                        : $"Declare it on an update-into over the same pair — {written} on a " + $"`partial void <Name>({src} s, {tgt} d)` on this mapper class — which does honour " + "it.") +
                    (adoptsACreateMap && carriedByTheAdoptedSibling && home == MapEndpointKind.CreateMap
                        ? $" An element-wise map resolves its element pair through a declared '{src}' to '{tgt}' " + "mapping method where one exists, so that create map is what this method's loop " + "calls and the directive reaches this endpoint through it."
                        : string.Empty)));
            }
        }

        /// <summary>
        ///     Whether a <c>[MapValue]</c> constant is one this library can spell at all — the ONE statement of
        ///     that rule, consulted by both readers of these attributes.
        ///     <para>
        ///         It is a shared predicate rather than a check in each place because
        ///         <see cref="TypedConstant.Value" /> <b>throws</b> <see cref="InvalidOperationException" /> for an
        ///         array kind, and <c>[MapValue("Name", new[] { 1 })]</c> is legal C# — the constructor's parameter
        ///         is <c>object?</c>. <c>TryFormatConstant</c> had guarded that since it was written; the
        ///         element-wise gate was added later, read <c>.Value</c> directly, and crashed the whole generator.
        ///         A second copy of the guard would have fixed the instance and left the shape, which on this
        ///         branch is how the same defect has arrived seven times.
        ///     </para>
        ///     <para>
        ///         <c>Type</c> (a <c>typeof(X)</c> argument) is excluded for a quieter reason: it does not throw,
        ///         it answers an <see cref="ITypeSymbol" /> that <see cref="SymbolDisplay.FormatPrimitive" /> then
        ///         declines to render — so the caller's <c>typeof</c> came back as the word <c>null</c>, which is
        ///         a different constant from the one they wrote.
        ///     </para>
        /// </summary>
        private static bool IsRenderableConstant(TypedConstant tc)
        {
            return tc.Kind is not (TypedConstantKind.Array or TypedConstantKind.Type or TypedConstantKind.Error);
        }

        /// <summary>
        ///     A <c>[MapValue]</c> constant as it should appear back in a diagnostic's quoted source — quoted for a
        ///     string, bare for a number, <c>null</c> for a written <c>null</c> — or <c>null</c> when the value is
        ///     not one this library renders, so the caller sees the bare <c>[MapValue("Target")]</c> form instead
        ///     of an invented constant.
        ///     <para>
        ///         Separate from <c>RenderConstantLiteral</c> on purpose: that one renders a literal to be COMPILED
        ///         into the generated mapper and therefore needs the destination type to cast against. This one
        ///         renders text a human reads and copies back into their own source, where no destination type is
        ///         in hand and a cast would be noise. They share <see cref="IsRenderableConstant" />, which is the
        ///         part that must not differ.
        ///     </para>
        /// </summary>
        private static string? FormatWrittenConstant(TypedConstant value)
        {
            return !IsRenderableConstant(value)
                ? null
                : value.Value is null
                    ? "null"
                    : SymbolDisplay.FormatPrimitive(value.Value, true, false);
        }

        /// <summary>
        ///     Reports <c>DWARF088</c> for every MEMBER-placement <c>[MapProperty]</c> / <c>[MapIgnore]</c> found
        ///     on a mapper class or a mapping method — the overloads <see cref="ReadExplicitMaps" /> and
        ///     <see cref="ReadIgnores" /> skip, and skipped in silence until this check existed.
        ///     <para>
        ///         ONE check for both attributes and both sites, because it is one mistake: the caller reached for
        ///         the placement that belongs on a member of a type that declares its own mapping. Splitting it
        ///         per attribute would have produced two ids saying the same sentence, and splitting it per site
        ///         would have left whichever site was written second silent — the shape the surface matrix found
        ///         it in.
        ///     </para>
        ///     <para>
        ///         Reported per APPLICATION rather than per symbol: both attributes are <c>AllowMultiple</c>, and
        ///         two wrong ones are two mistakes to fix.
        ///     </para>
        /// </summary>
        /// <param name="symbol">The mapper class, or one partial mapping method on it.</param>
        /// <param name="site">
        ///     How the message names the place — "mapper class" or "mapping method". Passed in rather than
        ///     derived from <paramref name="symbol" /> so the two call sites read as the two cases they are.
        /// </param>
        /// <param name="location">The declaration site every <c>DWARF088</c> raised here is reported at.</param>
        /// <param name="diagnostics">Diagnostic sink; one entry per misplaced attribute APPLICATION.</param>
        private static void ReportMemberFormDirectives(
            ISymbol symbol,
            string site,
            LocationInfo? location,
            List<DiagnosticInfo> diagnostics)
        {
            foreach (var attr in symbol.GetAttributes())
            {
                var cls = KnownNames.AttributeClassName(attr.AttributeClass);
                string message;

                if (cls == KnownNames.MapPropertyFqn && attr.ConstructorArguments.Length == 1)
                {
                    // The name is a string by construction (both constructors take strings only), but a
                    // half-typed application in the IDE can hand us an error constant; fall back rather than
                    // reporting a message with the word "null" in it.
                    var name = attr.ConstructorArguments[0].Value as string ?? "…";
                    message =
                        $"[MapProperty(\"{name}\")] on this {site} uses the MEMBER-placement overload, which names " +
                        "the destination THE ANNOTATED MEMBER supplies — it is the form for a member of a " +
                        "[MapTo] source or a [GenerateMap] host, where the annotated type declares the mapping. " +
                        $"Here it binds '{name}' to itself, which is what auto-matching already does, and any " +
                        "Use / When / NullSubstitute / StringFormat written beside it is discarded with it " +
                        "(they are named arguments on this same overload). Supply both names: " +
                        $"[MapProperty(\"{name}\", \"<destination>\")].";
                }
                else if (cls == KnownNames.MapIgnoreFqn && attr.ConstructorArguments.Length == 0)
                {
                    message =
                        $"[MapIgnore] with no argument on this {site} uses the MEMBER-placement overload, where " +
                        "THE ANNOTATED MEMBER is the thing ignored — it is the form for a member of a [MapTo] " +
                        $"source or a [GenerateMap] host. On a {site} it names nothing and excludes nothing, so " +
                        "the completeness gate goes on demanding the member you meant to exclude. Name it: " +
                        "[MapIgnore(\"<destination>\")].";
                }
                else
                {
                    continue;
                }

                diagnostics.Add(new DiagnosticInfo(
                    DiagnosticDescriptors.MemberFormDirectiveOnMapper,
                    location,
                    message));
            }
        }

        /// <summary>
        ///     <c>DWARF088</c> for a <c>[MapProperty]</c> or <c>[MapIgnore]</c> written on a MEMBER of a
        ///     <c>[DwarfMapper]</c> class (TASKS.md <c>B18</c>). Every form is reported, not just the
        ///     member-placement overloads, because at this placement every form is inert: the mapper's own
        ///     property or field belongs to neither type of any mapped pair, so there is nothing for the directive
        ///     to bind to and nothing downstream ever asks.
        ///     <para>
        ///         The remedy DIFFERS by form and is stated per form. A member-placement overload was aimed at the
        ///         wrong KIND of type — it belongs on a member of a <c>[MapTo]</c> source or a <c>[GenerateMap]</c>
        ///         host, where the annotated type declares its own mapping. A class- or method-placement overload
        ///         was aimed at the right kind of type and the wrong SYMBOL — it belongs on the mapper class or on
        ///         one of its mapping methods, both of which read it.
        ///     </para>
        ///     <para>
        ///         Not called on the separate-emit path. There the annotated type is a mapped type, its members
        ///         ARE read (<c>ReadCoLocatedHostDirectives</c>, A4), and misplacement there is <c>DWARF089</c>'s
        ///         question rather than this one. Reporting both would name one mistake twice.
        ///     </para>
        /// </summary>
        private static void ReportDirectivesOnMapperMembers(
            INamedTypeSymbol classSymbol,
            List<DiagnosticInfo> diagnostics)
        {
            foreach (var member in classSymbol.GetMembers())
            {
                if (member is not IPropertySymbol { IsIndexer: false } && member is not IFieldSymbol { IsImplicitlyDeclared: false })
                {
                    continue;
                }

                foreach (var attr in member.GetAttributes())
                {
                    var cls = KnownNames.AttributeClassName(attr.AttributeClass);
                    var isProperty = cls == KnownNames.MapPropertyFqn;
                    var isIgnore = cls == KnownNames.MapIgnoreFqn;
                    if (!isProperty && !isIgnore)
                    {
                        continue;
                    }

                    // The member-placement overloads are [MapProperty("source")] (arity 1) and [MapIgnore] (arity
                    // 0); everything else on these two attributes is a class/method form.
                    var memberForm = isProperty
                        ? attr.ConstructorArguments.Length == 1
                        : attr.ConstructorArguments.Length == 0;
                    var written = isProperty ? "[MapProperty]" : "[MapIgnore]";

                    var message =
                        $"{written} on '{classSymbol.Name}.{member.Name}' is read by nothing. This member belongs " +
                        "to the MAPPER, not to either type of any pair it maps, so no resolution step ever looks " +
                        "at it — the directive is inert and the mapping is exactly what it would be without it. " +
                        (memberForm
                            ? "This is the MEMBER-placement overload, where THE ANNOTATED MEMBER is the thing " +
                              "named: it belongs on a member of a [MapTo] source or a [GenerateMap] host, where " +
                              "the annotated type declares its own mapping. To say it here, name the " +
                              "destination and move it to the mapper class or to a mapping method: " +
                              (isProperty
                                  ? "[MapProperty(\"<source>\", \"<destination>\")]."
                                  : "[MapIgnore(\"<destination>\")].")
                            : "This overload IS the one the mapper reads — but only from the mapper CLASS or from " + "one of its mapping METHODS. Move it to either.");

                    diagnostics.Add(new DiagnosticInfo(
                        DiagnosticDescriptors.MemberFormDirectiveOnMapper,
                        LocationInfo.FromFirst(member.Locations),
                        message));
                }
            }
        }

        private static List<(string Source, string Target, string? Use, bool AllowNull)> ReadExplicitMaps(ISymbol method)
        {
            var maps = new List<(string Source, string Target, string? Use, bool AllowNull)>();
            foreach (var attr in method.GetAttributes())
            {
                if (!KnownNames.IsAttributeClass(attr.AttributeClass, KnownNames.MapPropertyFqn))
                {
                    continue;
                }

                if (attr.ConstructorArguments.Length == 2 && attr.ConstructorArguments[0].Value is string s && attr.ConstructorArguments[1].Value is string t)
                {
                    string? use = null;
                    var allowNull = false;
                    foreach (var na in attr.NamedArguments)
                        if (na.Key == "Use" && na.Value.Value is string u)
                        {
                            use = u;
                        }
                        else if (na.Key == "AllowNull" && na.Value.Value is true)
                        {
                            allowNull = true;
                        }

                    maps.Add((s, t, use, allowNull));
                }
            }

            return maps;
        }

        /// <summary>
        ///     Reads <c>[MapValue]</c> annotations. A two-argument form (<c>IsConstant = true</c>) carries a
        ///     constant <c>Value</c>; the one-argument form carries a <c>Use</c> provider-method name. The
        ///     <c>Use</c> named argument is also honoured on the two-argument form (Use wins).
        /// </summary>
        private static List<(string Target, bool IsConstant, TypedConstant Value, string? Use, string? ConstLiteral)>
            ReadMapValues(ISymbol method)
        {
            var result = new List<(string, bool, TypedConstant, string?, string?)>();
            foreach (var attr in method.GetAttributes())
            {
                if (!KnownNames.IsAttributeClass(attr.AttributeClass, KnownNames.MapValueFqn))
                {
                    continue;
                }

                if (attr.ConstructorArguments.Length == 0)
                {
                    continue;
                }

                // A null target names no member, exactly as a name matching none does. It is kept, so the method reports
                // DWARF042 (DWARF090 at an element-wise endpoint) instead of the directive vanishing silently.
                var target = attr.ConstructorArguments[0].Value as string ?? string.Empty;

                var use = TryGetNamedArgument(attr.NamedArguments, "Use", out var u) ? u.Value as string : null;

                // Two-arg ctor → constant value in [1]; one-arg ctor → Use-driven.
                var isConstant = attr.ConstructorArguments.Length == 2 && use is null;
                var value = attr.ConstructorArguments.Length == 2 ? attr.ConstructorArguments[1] : default;
                result.Add((target, isConstant, value, use, null));
            }

            return result;
        }

        /// <summary>
        ///     Formats a <c>[MapValue]</c> constant as a C# literal assignable to <paramref name="targetType" />,
        ///     or fails with a reason. Only attribute-legal constants are supported (string, bool, char, numeric,
        ///     enum, null); arrays/typeof and non-assignable values fail (the caller emits DWARF040). Floating/
        ///     decimal targets are cast to the target type so an un-suffixed literal (e.g. <c>1.5</c>) compiles.
        /// </summary>
        /// <summary>
        ///     Renders a non-failing constant as a C# literal. Callers that can fail on assignability must
        ///     validate BEFORE calling (the MapConfig path is pre-validated by the compiler via the generic member type).
        /// </summary>
        internal static string RenderConstantLiteral(object? value, ITypeSymbol? valueType, ITypeSymbol targetType)
        {
            if (value is null)
            {
                return "null";
            }

            if (valueType is { TypeKind: TypeKind.Enum })
            {
                return $"({TypeNames.Identity(valueType)})({Literal(value)})";
            }

            return targetType.SpecialType is SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal
                ? $"({TypeNames.Identity(targetType)})({Literal(value)})"
                : Literal(value);
        }

        /// <summary>
        ///     A constant as C# writes it. Its type need not be the constant's own: a <c>byte</c> is written like an <c>int</c>, an
        ///     enum's value as the number behind it.
        /// </summary>
        private static string Literal(object value)
        {
            // Roslyn 5.0 annotated SymbolDisplay.FormatPrimitive as returning string? - it answers null for a value it does not
            // recognise as a primitive, and there is none left. Falling back to the `null` literal keeps the emitted code compilable;
            // callers that can FAIL on assignability validate before they ask for a literal.
            return value switch
            {
                // These have a name and no digits.
                double.NaN => "double.NaN",
                double.PositiveInfinity => "double.PositiveInfinity",
                double.NegativeInfinity => "double.NegativeInfinity",
                float.NaN => "float.NaN",
                float.PositiveInfinity => "float.PositiveInfinity",
                float.NegativeInfinity => "float.NegativeInfinity",
                // Written like an int, a zero has no sign.
                double number when number == 0 && 1 / number < 0 => "-0.0",
                float number when number == 0 && 1 / number < 0 => "-0f",
                // Without its suffix it would be a double, which has fewer digits.
                decimal number => number.ToString(CultureInfo.InvariantCulture) + "m",
                // A parameter can have one, by [DateTimeConstant].
                DateTime time => $"new global::System.DateTime({time.Ticks.ToString(CultureInfo.InvariantCulture)})",
                _ => SymbolDisplay.FormatPrimitive(value, true, false) ?? "null"
            };
        }

        /// <summary>
        ///     The C# literal a constant <c>[MapValue]</c> assigns: <paramref name="constLiteral" /> when the value arrived
        ///     pre-rendered (a <c>MapConfig</c> convention method), otherwise <see cref="TryFormatConstant" />'s rendering of
        ///     the attribute's <paramref name="value" /> for <paramref name="targetType" />.
        /// </summary>
        /// <remarks>
        ///     Shared by the create map and the projection. They differ only in what they can receive: the projection reads
        ///     method-level <c>[MapValue]</c> alone, which never arrives pre-rendered, so an inline "pre-rendered?" test there
        ///     had an outcome no mapper reaches. Asked here, both answers are reached, the pre-rendered one through the
        ///     create map's <c>MapConfig</c> path.
        /// </remarks>
        internal static bool TryRenderMapValueConstant(
            string? constLiteral,
            TypedConstant value,
            ITypeSymbol targetType,
            Compilation compilation,
            out string literal,
            out string why)
        {
            if (constLiteral is not null)
            {
                literal = constLiteral;
                why = "";
                return true;
            }

            if (TryFormatConstant(value, targetType, compilation, out literal, out why))
            {
                return true;
            }

            why = "[MapValue] " + why;
            return false;
        }

        /// <summary>
        ///     The C# literal of an attribute's constant, for a <c>[MapValue]</c> or a <c>NullSubstitute</c>. <paramref name="why" />
        ///     there is none leaves out which of the two it was: the caller says so.
        /// </summary>
        private static bool TryFormatConstant(
            TypedConstant tc,
            ITypeSymbol targetType,
            Compilation compilation,
            out string literal,
            out string why)
        {
            literal = "";
            why = "";
            if (!IsRenderableConstant(tc))
            {
                why =
                    $"constant for '{targetType.ToDisplayString()}' must be a string, bool, char, numeric, enum, or null";
                return false;
            }

            if (tc.IsNull)
            {
                var acceptsNull = targetType.IsReferenceType ||
                                  (targetType is INamedTypeSymbol nt &&
                                   nt.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T);
                if (!acceptsNull)
                {
                    why = $"cannot assign null to non-nullable type '{targetType.ToDisplayString()}'";
                    return false;
                }

                literal = "null";
                return true;
            }

            // Enum or primitive (string/bool/char/numeric): one assignability rule, worded per kind.
            var refusal = ConstantAssignmentRefusal(tc.Type, tc.Kind == TypedConstantKind.Enum, targetType, compilation);
            if (refusal is not null)
            {
                why = refusal;
                return false;
            }

            // Floating/decimal targets need an explicit cast — an un-suffixed literal like "1.5" is a double
            // and would not compile when assigned to float/decimal.
            literal = RenderConstantLiteral(tc.Value, tc.Type, targetType);
            return true;
        }

        /// <summary>
        ///     Why a non-null constant of <paramref name="constantType" /> cannot be assigned to
        ///     <paramref name="targetType" />, or <see langword="null" /> when it can.
        /// </summary>
        /// <remarks>
        ///     Roslyn gives every non-null enum or primitive constant its type, so a missing
        ///     <paramref name="constantType" /> is an outcome no attribute application produces. The enum and primitive
        ///     arms each tested for it, and answered it in opposite ways. Asked once here, where a unit test can pass no
        ///     type at all, it is refused: an assignment that cannot be shown to convert is not rendered.
        /// </remarks>
        internal static string? ConstantAssignmentRefusal(ITypeSymbol? constantType, bool isEnum, ITypeSymbol targetType, Compilation compilation)
        {
            if (constantType is not null && HasImplicitConversion(compilation, constantType, targetType))
            {
                return null;
            }

            return $"{(isEnum ? "enum constant" : "constant")} of type '{constantType?.ToDisplayString()}' is not assignable to '{targetType.ToDisplayString()}'";
        }

        /// <summary>
        ///     The source side of the completeness gate (<c>RequiredMapping = Both</c>): every readable source
        ///     member must be read by something, or it surfaces DWARF039.
        ///     <para>
        ///         Extracted so update-into can share it. It lived inline in the create-map branch, which meant
        ///         `RequiredMapping = Both` reported unconsumed source members through .Map and silently reported
        ///         nothing through .Update on the same mapper — the option was accepted and discarded.
        ///     </para>
        /// </summary>
        /// <summary>
        ///     Decide whether the method (or <c>[GenerateMap]</c> pair) that has just been resolved must be
        ///     WITHHELD, and confine its refusal to itself when it can be confined. The Map-endpoint twin of
        ///     <c>TryScopeProjectionRefusalToItsMethod</c>, sharing its machinery.
        /// </summary>
        /// <returns>True when the caller must NOT add this method's model.</returns>
        /// <remarks>
        ///     <para>
        ///         <b>Ruling (TASKS.md I17): DWARF001 is PER-METHOD.</b> Completeness is evaluated over one
        ///         (source, target) pair and one method-level <c>[MapIgnore]</c> set, and the diagnostic's own
        ///         remedy names the method — <i>"annotate the method with [MapIgnore(…)]"</i>. Its unit of
        ///         evaluation and its unit of remedy are both the method, so an unmapped destination member on
        ///         <c>MapBad</c> is not a statement about <c>MapGood</c> beside it. That is exactly the test I14
        ///         used the other way round to keep DWARF010 and DWARF008 class-level: those describe the SOURCE
        ///         MODEL and are equally true of every method over the same pair.
        ///     </para>
        ///     <para>
        ///         Only DWARF001 is scoped here, and only when it is the <em>sole</em> kind of error the method
        ///         raised — a range that also holds a DWARF010 keeps the whole-class kill it has always had.
        ///     </para>
        ///     <para>
        ///         <b>A synthesized pair's incompleteness stays class-level, and not by accident of indices.</b>
        ///         Nested and element pairs are resolved in the drain AFTER this loop, so their DWARF001 falls
        ///         outside every method range and is never scoped. That is also the right answer on the merits,
        ///         for the reason DWARF090 already records: a synthesized mapper is SHARED by every route that
        ///         reaches the pair, so its incompleteness is true of each of them and attributing it to one
        ///         method would be wrong rather than merely difficult. A span map and an async-stream map map
        ///         their element pair that way, which is why an incomplete element pair kills their class.
        ///     </para>
        /// </remarks>
        private static bool TryScopeCompletenessRefusalToItsMethod(
            List<DiagnosticInfo> diagnostics,
            int start,
            string methodName,
            LocationInfo? location)
        {
            return TryScopeMethodRefusal(
                diagnostics,
                start,
                methodName,
                location,
                DiagnosticDescriptors.MappingMethodNotGenerated,
                DiagnosticDescriptors.UnmappedMember);
        }

        /// <summary>
        ///     The machinery both scopers share: confine one method's errors to that method when every error it
        ///     raised is of a kind that describes the METHOD rather than the mapper, and signpost the single
        ///     <c>CS8795</c> that follows.
        /// </summary>
        /// <param name="diagnostics">
        ///     The class's diagnostic list; entries from <paramref name="start" /> on
        ///     belong to this one method.
        /// </param>
        /// <param name="start">The list's length when this method's resolution began.</param>
        /// <param name="methodName">
        ///     The mapping method's name — the one argument <paramref name="signpost" />'s message carries.
        /// </param>
        /// <param name="location">The method's own declaration site, where that signpost is reported.</param>
        /// <param name="signpost">The per-method twin of DWARF078 to report (a Warning).</param>
        /// <param name="scopable">
        ///     The error kinds that may be confined. Every error in the range must be one
        ///     of them, or the range is left alone and the class dies as before.
        /// </param>
        /// <returns>True when the caller must NOT add this method's model.</returns>
        /// <remarks>
        ///     The method is withheld either way. A method whose members did not all resolve has no honest
        ///     body: emitting it with the members that DID resolve would silently drop the rest, which is the
        ///     failure mode the completeness gate exists to refuse.
        /// </remarks>
        private static bool TryScopeMethodRefusal(
            List<DiagnosticInfo> diagnostics,
            int start,
            string methodName,
            LocationInfo? location,
            DiagnosticDescriptor signpost,
            params DiagnosticDescriptor[] scopable)
        {
            var sawError = false;
            var allAreScopable = true;

            for (var i = start; i < diagnostics.Count; i++)
            {
                var d = diagnostics[i];
                if (!d.IsError || d.ScopedToMethod)
                {
                    continue;
                }

                sawError = true;

                var isScopable = false;
                foreach (var s in scopable)
                    if (ReferenceEquals(d.Descriptor, s))
                    {
                        isScopable = true;
                        break;
                    }

                if (!isScopable)
                {
                    allAreScopable = false;
                }
            }

            if (!sawError)
            {
                return false;
            }

            if (!allAreScopable)
            {
                return true; // withheld, but the class still dies on the other error
            }

            for (var i = start; i < diagnostics.Count; i++)
                if (diagnostics[i].IsError)
                {
                    diagnostics[i] = diagnostics[i] with
                    {
                        ScopedToMethod = true
                    };
                }

            // The per-method twin of DWARF078, at the method's own location: exactly one CS8795 follows, and it
            // needs the same "this is a cascade, not a missing analyzer reference" signpost the class-wide wall
            // has always had.
            diagnostics.Add(new DiagnosticInfo(signpost, location, methodName));
            return true;
        }

        private static void EmitSourceCoverage(
            ITypeSymbol sourceType,
            IEnumerable<MemberMap> members,
            IEnumerable<MemberMap>? ctorArgs,
            IEnumerable<string> classIgnoreSources,
            IEnumerable<string> methodIgnoreSources,
            MapperPolicy policy,
            Compilation compilation,
            LocationInfo? location,
            List<DiagnosticInfo> diagnostics)
        {
            var ignoreSources = new HashSet<string>(classIgnoreSources, StringComparer.Ordinal);
            foreach (var s in methodIgnoreSources)
                ignoreSources.Add(s);
            // IgnoreObsoleteMembers, source side: an obsolete source member need not be consumed — you are
            // retiring it, not required to keep reading it — so it does not surface DWARF039.
            if (policy.IgnoreObsolete)
            {
                foreach (var s in ObsoleteMemberNames(sourceType, compilation, policy.AllowNonPublic))
                    ignoreSources.Add(s);
            }

            var consumed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var m in members)
                AddConsumed(consumed, m.SourceName);
            if (ctorArgs is not null)
            {
                foreach (var m in ctorArgs)
                    AddConsumed(consumed, m.SourceName);
            }

            ReportUnconsumed(sourceType, consumed, ignoreSources, compilation, policy.AllowNonPublic, location, diagnostics);
        }

        /// <summary>
        ///     Same gate, for a caller that already knows which source members it read. Projection resolves
        ///     expressions rather than <see cref="MemberMap" />s, so it tracks the names directly.
        /// </summary>
        private static void EmitSourceCoverageFromConsumed(
            ITypeSymbol sourceType,
            HashSet<string> consumed,
            IEnumerable<string> classIgnoreSources,
            IEnumerable<string> methodIgnoreSources,
            MapperPolicy policy,
            Compilation compilation,
            LocationInfo? location,
            List<DiagnosticInfo> diagnostics)
        {
            var ignoreSources = new HashSet<string>(classIgnoreSources, StringComparer.Ordinal);
            foreach (var s in methodIgnoreSources)
                ignoreSources.Add(s);
            if (policy.IgnoreObsolete)
            {
                foreach (var s in ObsoleteMemberNames(sourceType, compilation, policy.AllowNonPublic))
                    ignoreSources.Add(s);
            }

            ReportUnconsumed(sourceType, consumed, ignoreSources, compilation, policy.AllowNonPublic, location, diagnostics);
        }

        private static void ReportUnconsumed(
            ITypeSymbol sourceType,
            HashSet<string> consumed,
            HashSet<string> ignoreSources,
            Compilation compilation,
            bool allowNonPublic,
            LocationInfo? location,
            List<DiagnosticInfo> diagnostics)
        {
            foreach (var (name, _) in ReadableMembers(sourceType, compilation, allowNonPublic))
                if (!consumed.Contains(name) && !ignoreSources.Contains(name))
                {
                    diagnostics.Add(new DiagnosticInfo(
                        DiagnosticDescriptors.UnconsumedSourceMember,
                        location,
                        name,
                        MessageArg2: sourceType.ToDisplayString()));
                }
        }

        /// <summary>
        ///     Which of the five mapping endpoints a gate is speaking about.
        ///     <para>
        ///         Introduced so <see cref="ReportDirectivesNotReadHere" /> can be called from ALL FIVE branches
        ///         and decide for itself what each one is: the endpoint's reader-facing name and whether it
        ///         adopts a sibling create map were two separate parameters passed by hand at every call site,
        ///         and both are functions of the endpoint alone. A per-call-site copy of a derivable fact is how
        ///         a sixth endpoint gets one of the two wrong.
        ///     </para>
        /// </summary>
        private enum MapEndpointKind
        {
            CreateMap,
            UpdateInto,
            Projection,
            SpanMap,
            AsyncStream
        }
    }
}
