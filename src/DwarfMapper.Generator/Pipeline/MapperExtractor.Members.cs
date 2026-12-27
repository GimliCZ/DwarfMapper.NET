// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using DwarfMapper.Generator.Core;
using DwarfMapper.Generator.Diagnostics;
using DwarfMapper.Generator.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DwarfMapper.Generator.Pipeline
{
    internal static partial class MapperExtractor
    {
        /// <summary>
        ///     The declaration headers of every type the mapper is nested inside, OUTERMOST FIRST — the chain the
        ///     emitter has to reproduce so the generated half lands in the same containing type as the user's half.
        ///     <para>
        ///         Each containing type must itself be <c>partial</c>: C# only lets a partial type be completed inside
        ///         a partial containing type. That is precisely what DWARF002 already says, so a non-partial outer type
        ///         reports DWARF002 against the outer type — an actionable error instead of the CS0759/CS8795 pair that
        ///         the compiler would otherwise raise from inside generated code.
        ///     </para>
        /// </summary>
        private static List<string> ContainingTypeDeclarations(
            INamedTypeSymbol classSymbol,
            TypeDeclarationSyntax classSyntax,
            List<DiagnosticInfo> diagnostics)
        {
            var chain = new List<string>();

            for (var outer = classSymbol.ContainingType; outer is not null; outer = outer.ContainingType)
            {
                var isPartial = outer.DeclaringSyntaxReferences
                    .Select(r => r.GetSyntax())
                    .OfType<TypeDeclarationSyntax>()
                    .Any(t => t.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword)));

                if (!isPartial)
                {
                    diagnostics.Add(new DiagnosticInfo(
                        DiagnosticDescriptors.MapperNotPartial,
                        LocationInfo.From(classSyntax.Identifier.GetLocation()),
                        outer.Name));
                    return new List<string>();
                }

                // The reopened partial declaration must use the SAME type keyword as the original, otherwise the
                // compiler rejects it with CS0261 ("partial declarations must be all classes, all record classes,
                // all structs, all record structs, or all interfaces"). This used to collapse everything that was
                // not a struct to "class", so a mapper nested in a record — or in an interface — emitted
                // `partial class Outer` over a `record Outer` and the generated file simply did not compile.
                var keyword = outer switch
                {
                    { TypeKind: TypeKind.Interface } => "interface",
                    { IsRecord: true, TypeKind: TypeKind.Struct } => "record struct",
                    { IsRecord: true } => "record",
                    { TypeKind: TypeKind.Struct } => "struct",
                    _ => "class"
                };
                var accessibility = SyntaxFacts.GetText(outer.DeclaredAccessibility);
                chain.Add($"{accessibility} partial {keyword} {outer.Name}");
            }

            chain.Reverse(); // ContainingType walks inner -> outer; the emitter opens outer -> inner.
            return chain;
        }

        /// <summary>
        ///     Whether the member <paramref name="memberName" /> is declared <c>required</c> anywhere in the target's
        ///     hierarchy.
        /// </summary>
        private static bool IsRequiredMember(INamedTypeSymbol targetType, string memberName)
        {
            foreach (var current in MemberFacts.TypeAndBasesBelowObject(targetType))
                foreach (var member in current.GetMembers(memberName))
                    if (member is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true })
                    {
                        return true;
                    }

            return false;
        }

        private static List<MemberMap> ResolveMembers(
            ITypeSymbol sourceType,
            INamedTypeSymbol targetType,
            // One value for everything that is said of the pair, so that a kind of map cannot leave a part of it out unnoticed.
            PairDirectives said,
            ResolutionSettings settings,
            LocationInfo? location,
            List<DiagnosticInfo> diagnostics,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> allMethods,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> autoCandidates,
            Dictionary<string, SynthesizedMethod> synthesized,
            // REQUIRED, because every caller has one to pass and always did: as optional
            // parameters their `null` defaults were never taken, and each carried a null branch no input reached
            // (ISSUE-044's reason, the other way round — a default nobody uses is a guard nobody tests).
            SetWhileBuilding? building,
            NestedMappingRegistry nestedRegistry,
            // REQUIRED for the same reason: every caller passes the mapper's parameterless providers, never null.
            IReadOnlyList<(string Name, ITypeSymbol ReturnType)> valueProviders,
            IReadOnlyList<(string Name, ITypeSymbol Type)>? extraParams = null,
            // True when every `required` destination member is already satisfied without the object initializer
            // having to assign it, so omitting one cannot produce CS9035. Two distinct situations qualify:
            //
            //   * the chosen constructor carries [SetsRequiredMembers]; or
            //   * there is no construction at all — UPDATE-INTO writes into an instance the caller already built,
            //     and `required` only ever constrains construction.
            //
            // Named for the fact rather than for the constructor, because the update-into case has no constructor
            // and reading it as "the ctor sets them" would be nonsense at that call site.
            bool requiredMembersAlreadySatisfied = false,
            // Whether a [MapConstructor] FACTORY builds the target. The members in building.Names are then those
            // the factory owns, which the generator does not assign. A constructor PARAMETER carries a mapped source
            // value, whereas such a member carries whatever the factory chose and drops the source value silently.
            // Only the second is a data-loss hazard, so only the second raises DWARF080.
            bool builtByFactory = false)
        {
            // The settings' values under the names this body has always used (round 31 T08).
            var compilation = settings.Compilation;
            var enumPolicy = settings.EnumPolicy;
            var nullStrategy = settings.NullStrategy;
            var options = settings.Options;

            // IgnoreObsoleteMembers: drop [Obsolete] destination members from mapping by folding them into the
            // ignore set — every downstream check (auto-match, read-only-loss, explicit-target validation) already
            // honours `ignores`, so this one addition covers them all. An obsolete member that IS explicitly
            // targeted (by [MapProperty]/[MapValue]) is left OUT of the ignore set, so the developer can opt a
            // specific one back in without tripping the ignore-vs-explicit conflict (DWARF012).
            var ignores = new HashSet<string>(said.Ignored, IgnoreNameComparer);
            ignores.UnionWith(RetiredMembers(options.IgnoreObsolete, NamedOrHidden(targetType, compilation, options.AllowNonPublic), said.Named, said.Values));

            var extrasByTarget = ExtrasByTarget(said.Extras);

            var comparer = options.CaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            // NameConvention.Flexible: match on a normalized key (strip '_', lowercase) so PascalCase/camelCase/
            // snake_case/UPPER_CASE are interchangeable. Auto-match only; explicit/flatten paths stay exact.
            var flexible = options.NameConvention == 1;

            var sourceGroups = flexible
                ? ReadableMembers(sourceType, compilation, options.AllowNonPublic)
                    .GroupBy(m => NormalizeName(m.Name), StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal)
                : ReadableMembers(sourceType, compilation, options.AllowNonPublic)
                    .GroupBy(m => m.Name, comparer)
                    .ToDictionary(g => g.Key, g => g.ToList(), comparer);

            var writableByName = new Dictionary<string, ITypeSymbol>(StringComparer.Ordinal);
            foreach (var m in WritableMembers(targetType, compilation, options.AllowNonPublic)) writableByName[m.Name] = m.Type;

            var result = new List<MemberMap>();
            var handledTargets = new HashSet<string>(StringComparer.Ordinal);
            // Phase 5: which additional parameters were consumed by a destination (the rest → DWARF047).
            var consumedExtraParams = new HashSet<string>(comparer);

            // Shared with the projection resolver — see ResolveFlattenInfos for why the two must not each keep
            // their own copy of this walk.
            var flattenInfos = ResolveFlattenInfos(said.FlattenRoots,
                sourceType,
                comparer,
                compilation,
                options.AllowNonPublic,
                true,
                location,
                diagnostics);
            // B26: which roots a destination member actually pulled a leaf up from. DWARF044 is reported off this
            // set at the end of the walk, never off the root merely resolving — see ResolveFlattenInfos' returns.
            var consumedFlattenRoots = new HashSet<string>(StringComparer.Ordinal);

            // EXPLICIT: [MapProperty] pairs take precedence and are matched by exact name.
            // Where THIS call's diagnostics start. `diagnostics` is the mapper CLASS's list and every method on
            // the class appends to it, so the pass that takes reports back (RetractGuardedConverterArgReports) must
            // not see another method's entries. A member named on two methods is two independent questions.
            var diagnosticsStart = diagnostics.Count;

            var denseEnumDirectives = DenseOffsets(said.Dense, location, diagnostics);

            // Three bundles over the parameters and locals above -- NOT copies of them: every field below is the
            // same instance this method keeps using, so a pass that mutates through a bundle is doing exactly what
            // it did when it was inline. The split is request / derived / filled, and which side a name falls on
            // was settled by grepping its write-sites rather than by how it reads; see MemberRequest.
            var req = new MemberRequest(sourceType,
                targetType,
                ignores,
                compilation,
                location,
                options,
                said.Named,
                allMethods,
                autoCandidates,
                enumPolicy,
                nullStrategy,
                new HashSet<string>(said.Reinterpreted, StringComparer.Ordinal),
                new HashSet<string>(said.Shared, StringComparer.Ordinal),
                denseEnumDirectives,
                building?.Names,
                building?.MustInitialize,
                nestedRegistry,
                said.Values,
                valueProviders,
                extraParams,
                said.Formats,
                requiredMembersAlreadySatisfied,
                builtByFactory,
                said.IgnoredSources,
                settings.ReservedConverters) { Map = said.Map, OfTheSource = building?.OfTheSource ?? [] };
            var lookups = new MemberLookups(comparer,
                flexible,
                writableByName,
                sourceGroups,
                flattenInfos,
                extrasByTarget);
            var acc = new MemberAccumulators(result,
                diagnostics,
                synthesized,
                handledTargets,
                consumedExtraParams,
                consumedFlattenRoots);

            ResolveExplicitMaps(req, lookups, acc);

            // MAPVALUE: constant / computed values assigned to a destination member (no source). Processed
            // after [MapProperty] (so conflicts are caught) and before AUTO matching. A [MapValue]'d target
            // counts as mapped, suppressing DWARF001. The projection resolver reads the directive in the SAME
            // position for the same reason, through the SAME validation below.
            ResolveMapValues(req, lookups, acc);

            // AUTO: remaining writable targets matched by name under the comparer.
            ResolveAutoMatchedMembers(req, lookups, acc);

            // A name that an interface inherits twice can be set, by a name that the generated code does not have. It is reported
            // without a matching source too, as every member is that a map would have to assign.
            var inheritedTwice = new HashSet<string>(MemberFacts.InheritedTwice(targetType, compilation, options.AllowNonPublic).Select(m => m.Name), StringComparer.Ordinal);

            // READ-ONLY destinations with a matching source (silent-loss guard).
            // A read-only member satisfied via a constructor parameter is already mapped — no diagnostic. One that a factory
            // has set is not: nothing hands the factory the source's value, so it is lost as an init-only member's is (DWARF080).
            foreach (var readOnly in ReadOnlyMembers(targetType, compilation, options.AllowNonPublic)
                         .OrderBy(m => m.Name, StringComparer.Ordinal))
            {
                if (handledTargets.Contains(readOnly.Name) || ignores.Contains(readOnly.Name))
                {
                    continue;
                }

                // Satisfied via ctor param → not a silent loss.
                var setWhileBuilding = building is not null && building.Names.Contains(readOnly.Name);
                if (setWhileBuilding && !builtByFactory)
                {
                    continue;
                }

                // sourceGroups is keyed by NormalizeName under flexible mode (Ordinal comparer), so the lookup must
                // normalize too — every other sourceGroups lookup does (mvTgt, auto-match). Without this the read-only
                // silent-loss guard NEVER fires under flexible, dropping source data into a get-only destination with
                // no diagnostic (a "never silent" violation). Audit R7.
                var lost = sourceGroups.ContainsKey(flexible ? NormalizeName(readOnly.Name) : readOnly.Name);
                if (setWhileBuilding && lost)
                {
                    diagnostics.Add(FactoryOwns(readOnly.Name, "the matching source value", null, location));
                }
                else if (!setWhileBuilding && (lost || inheritedTwice.Contains(readOnly.Name)))
                {
                    diagnostics.Add(NotAssignable(readOnly.Name, req.Home, compilation, options.AllowNonPublic, location));
                }
            }

            ReportCopiesOfNothing(req, lookups, acc);

            // Phase 5: an additional parameter that matched no destination member is a suggestion (DWARF047).
            if (extraParams is not null)
            {
                foreach (var ep in extraParams)
                    if (!consumedExtraParams.Contains(ep.Name))
                    {
                        diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.UnusedMappingParameter,
                            location,
                            $"mapping parameter '{ep.Name}' matched no destination member"));
                    }
            }

            // [DwarfMapper(SkipNullSourceMembers = true)]: a null source member must keep the destination's
            // default rather than overwrite it. Mark each simple, nullable-source, post-construction-settable
            // member so the emitter guards it with `if (src.X is not null) dst.X = …;`. Non-nullable value-type
            // sources (never null) and init-only/read-only targets (cannot be deferred) are left as-is, and so is a
            // required one where the object initializer has to set it.
            ApplySkipNullSourceMembers(req, lookups, acc);

            // A converter-argument DWARF070 (ForgiveNestedNullableArg) is reported where the conversion is chosen -
            // before the pass above decides whether SkipNullSourceMembers / [MapNullSkip] guards the member. Inside
            // `if (src.X is not null) dst.X = Conv(src.X);` no null reaches the converter, so that report is a false
            // positive with no per-site answer: AllowNull is, correctly, stale on a guarded member (found migrating
            // a consumer application - SkipGuardedConverterArgTests). Taken back here, matched by the label it was made with and
            // only within this call's own window, so a constructor argument's report for the same source member,
            // made before this call, is never touched.
            RetractGuardedConverterArgReports(result, diagnostics, diagnosticsStart);

            // DWARF070: a nullable reference source raw-assigned into a non-nullable reference target. Reported
            // here, once, after every other pass has had its chance to handle the null (NullSubstitute, a
            // converter, SkipNullSourceMembers), so the diagnostic only fires when the null genuinely survives to
            // the destination. Ordered by target name to keep generator output deterministic.
            // SourceAccessExpression first: a Phase 5 extra parameter has no SourceName (it is not a member of
            // the source type), and reporting an empty '{0}' would name nothing at all. It also decides WHICH
            // noun the message uses, and so which remedies it offers — see NullSourceLabel.
            // A member whose [MapProperty] says AllowNull = true has its null DECLARED rather than overlooked: the
            // report is dropped and nothing else is - the emitter's '!' is driven by NullRefIntoNonNullable, left
            // exactly as resolved, so the generated assignment is the same with or without the statement.
            var allowNull = AllowNullTargets(said.Named);
            // MemberName names the destination the report is about - the one AllowNull would be written for - on this
            // endpoint, the constructor's and the projection's alike.
            foreach (var m in result.Where(m => m.NullRefIntoNonNullable && !allowNull.Contains(m.TargetName))
                         .OrderBy(m => m.TargetName, StringComparer.Ordinal))
                diagnostics.Add(new DiagnosticInfo(
                    DiagnosticDescriptors.NullableRefSourceToNonNullableTarget,
                    location,
                    NullSourceLabel(m.SourceAccessExpression ?? m.SourceName,
                        m.SourceAccessExpression is not null ? NullSourceKind.MappingParameter : NullSourceKind.SourceMember),
                    MemberName: m.TargetName));

            // ...and one that resolution left nothing to accept is reported (DWARF116) - after every pass above has
            // had its chance to handle the null, since SkipNullSourceMembers, a NullSubstitute or a converter is
            // exactly what makes it dead. A target a constructor parameter took was judged in
            // ResolveConstructorArguments; one that resolved to nothing already carries the diagnostic saying why.
            foreach (var m in result.Where(m => !m.NullRefIntoNonNullable &&
                                                allowNull.Contains(m.TargetName) &&
                                                building?.Names.Contains(m.TargetName) != true)
                         .OrderBy(m => m.TargetName, StringComparer.Ordinal))
                diagnostics.Add(StaleAllowNull(m, location));

            ReportUnguardedFlattenHops(flattenInfos, consumedFlattenRoots, location, diagnostics);

            // Last, over the finished list, so every member however it was resolved is classified once.
            MarkInitializerOnlyMembers(result, sourceType, targetType, compilation, options.AllowNonPublic, options.IsPreserve);

            return result;
        }

        /// <summary>
        ///     Marks every resolved member whose destination is <c>init</c>-only or <c>required</c> — see
        ///     <see cref="MemberMap.MustInitialize" /> — and, under Preserve from a reference-type source, whether its
        ///     source member's type can lead back to the source type, the fact DWARF030 reads for a self-map.
        /// </summary>
        private static void MarkInitializerOnlyMembers(List<MemberMap> members, ITypeSymbol sourceType, INamedTypeSymbol targetType, Compilation compilation, bool allowNonPublic, bool isPreserve)
        {
            for (var i = 0; i < members.Count; i++)
            {
                var member = members[i];
                // A dotted target is an unflatten leaf, assigned post-construction on the member it names.
                if (member.TargetName.IndexOf('.') >= 0 || !IsInitializerOnlyMember(targetType, member.TargetName))
                {
                    continue;
                }

                // A member with no source name ([MapValue], an extra parameter) copies nothing out of the source graph.
                var reaches = isPreserve &&
                              sourceType.IsReferenceType &&
                              member.SourceName.Length > 0 &&
                              TryResolveSourcePath(sourceType, member.SourceName, compilation, allowNonPublic, out var sourceMemberType, out _, out _) &&
                              SourceMemberReachesType(sourceMemberType, sourceType, compilation, allowNonPublic);
                members[i] = member with
                {
                    MustInitialize = true,
                    SourceReachesSourceType = reaches
                };
            }
        }

        /// <summary>
        ///     Whether C# lets <paramref name="memberName" /> be assigned only inside an object initializer: an
        ///     <c>init</c> accessor, or a <c>required</c> property or field, declared anywhere in the target's hierarchy.
        /// </summary>
        internal static bool IsInitializerOnlyMember(INamedTypeSymbol targetType, string memberName)
        {
            for (var current = (ITypeSymbol?)targetType; current is not null; current = current.BaseType)
                foreach (var member in current.GetMembers(memberName))
                    switch (member)
                    {
                        case IPropertySymbol property:
                            return property.IsRequired || property.SetMethod is { IsInitOnly: true };
                        case IFieldSymbol field:
                            return field.IsRequired;
                    }

            return false;
        }

        /// <summary>
        ///     Everything true of a <c>[MapValue]</c> target regardless of which endpoint reads the directive:
        ///     it may not collide with another mapping, be ignored, name a constructor parameter, carry a dotted
        ///     path, or name something the destination cannot be written through — and if it shadows a source
        ///     member that would have auto-matched, that is <c>DWARF064</c>. On success the target is marked
        ///     handled and its type is returned, and the caller supplies the value (a rendered constant, a
        ///     <c>Use=</c> provider call, or a refusal for a <c>Use=</c> the endpoint cannot translate).
        ///     <para>
        ///         ONE statement of the sequence, called by <see cref="ResolveMembers" /> and by
        ///         <c>ResolveProjectionMembers</c>. It was written inline on the create-map path and had no copy
        ///         at the projection one, which is precisely why the directive was SILENT there (finding
        ///         <c>D9</c>); a second copy bolted on to close that finding would have fixed the instance and
        ///         left the shape — the recurring defect of this round, and the reason <c>ResolveFlattenInfos</c>
        ///         exists in the same form one file over.
        ///     </para>
        ///     <para>
        ///         The two endpoints differ in what they can SEE, not in what the rule is, so the differences are
        ///         parameters rather than branches: the projection passes its public-only writable set, its
        ///         projection source lookup, and the chosen projection constructor's parameter names.
        ///     </para>
        /// </summary>
        /// <param name="target">The destination member the directive names.</param>
        /// <param name="handledTargets">Targets already claimed by an earlier mapping; the target is ADDED here.</param>
        /// <param name="ignores">The effective ignore set, with whichever comparer the caller built it under.</param>
        /// <param name="isConstructorParameter">Whether the name is a parameter of the constructor in force.</param>
        /// <param name="writableByName">The destination members this endpoint can write, by name.</param>
        /// <param name="shadowedSourceMember">
        ///     The REAL name of the source member that would have auto-matched this target and that the mapper has
        ///     not disowned with <c>[MapIgnoreSource]</c>; <see langword="null" /> when there is none. A name rather
        ///     than a flag because the DWARF064 remedy must spell the source member as source coverage spells it —
        ///     under <c>CaseInsensitive</c> or <c>NameConvention.Flexible</c> that is not the target's spelling.
        /// </param>
        /// <param name="location">The declaration site every refusal raised here is reported at.</param>
        /// <param name="diagnostics">
        ///     Diagnostic sink; a failing rule appends one entry naming it — <c>MapValueInvalid</c> for the
        ///     placement rules, <c>MapValueShadowsSource</c> for the auto-match one.
        /// </param>
        /// <returns>
        ///     The destination member's type — what the caller renders or converts the value against — or
        ///     <see langword="null" /> when a rule refused the target (its diagnostic is already in
        ///     <paramref name="diagnostics" />). Nullable rather than a <c>bool</c> with an <c>out</c> so the
        ///     compiler, not a comment, keeps a refused target's type from being read.
        /// </returns>
        private static ITypeSymbol? ValidateMapValueTarget(
            string target,
            HashSet<string> handledTargets,
            HashSet<string> ignores,
            Func<string, bool> isConstructorParameter,
            Dictionary<string, ITypeSymbol> writableByName,
            Func<string, string?> shadowedSourceMember,
            LocationInfo? location,
            List<DiagnosticInfo> diagnostics)
        {
            if (!handledTargets.Add(target))
            {
                diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.MapValueInvalid,
                    location,
                    $"[MapValue] target '{target}' conflicts with another mapping for the same member"));
                return null;
            }

            if (ignores.Contains(target))
            {
                diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.MapValueInvalid,
                    location,
                    $"[MapValue] target '{target}' is also [MapIgnore]d"));
                return null;
            }

            if (isConstructorParameter(target))
            {
                diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.MapValueInvalid,
                    location,
                    $"[MapValue] cannot target constructor parameter '{target}' yet (object-initialized members only)"));
                return null;
            }

            if (target.IndexOf('.') >= 0)
            {
                diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.MapValueInvalid,
                    location,
                    $"[MapValue] does not support a dotted target path '{target}'; assign the leaf member directly or use [MapProperty] for unflattening"));
                return null;
            }

            if (!writableByName.TryGetValue(target, out var targetType))
            {
                diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.MapValueInvalid,
                    location,
                    $"[MapValue] target '{target}' is not a writable destination member"));
                return null;
            }

            // Item 12 (DWARF064): the [MapValue] shadows a real source member that would have auto-matched.
            // The constant/provider silently masks the source data — usually a leftover stub from before the
            // source member existed (DWARF039 source-coverage does not fire here). Reported, not refused: the
            // directive still applies. The message names the shadowed member by its real spelling, because
            // that is the spelling [MapIgnoreSource] must carry to disown it — for this rule and for source
            // coverage alike.
            var shadowed = shadowedSourceMember(target);
            if (shadowed is not null)
            {
                diagnostics.Add(new DiagnosticInfo(
                    DiagnosticDescriptors.MapValueShadowsSource,
                    location,
                    target,
                    MessageArg2: shadowed));
            }

            return targetType;
        }

        /// <summary>
        ///     For each constructor parameter, find a matching source member and resolve the conversion.
        ///     Every parameter is mandatory — if any fails, DWARF024 is reported and the method returns false. The parameter
        ///     of an ignored or retired member has no source: it is left to its default, or reported (DWARF079) when it has none.
        /// </summary>
        private static bool ResolveConstructorArguments(
            IMethodSymbol ctor,
            ITypeSymbol sourceType,
            ResolutionSettings settings,
            LocationInfo? location,
            List<DiagnosticInfo> diagnostics,
            ConstructorDirectives directives,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> allMethods,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> autoCandidates,
            Dictionary<string, SynthesizedMethod> synthesized,
            NestedMappingRegistry nestedRegistry,
            out MemberMap[] ctorArgs)
        {
            // The settings' values under the names this body has always used (round 31 T08).
            var compilation = settings.Compilation;
            var isPreserve = settings.Options.IsPreserve;
            var allowNonPublic = settings.Options.AllowNonPublic;
            settings = settings with { Place = PairPlace.Member };
            // Constructor parameters are matched case-insensitively by default. C# convention is camelCase
            // parameters (`name`) binding PascalCase source/target members (`Name`) — the dominant record /
            // primary-constructor shape — so case-sensitive binding would fail the most common ctor mapping.
            // The class-level CaseInsensitive flag governs property-to-property matching; ctor binding is always
            // insensitive (a genuine case-only collision still surfaces as DWARF010 AmbiguousMatch below) - which is
            // why the settings' CaseInsensitive is deliberately not read here.
            var comparer = StringComparer.OrdinalIgnoreCase;

            // The [MapProperty] for each parameter, by the parameter's name. Two can reach one parameter under two names, its
            // own and its member's. The member pass sees two targets in them, so the second is reported here; a second one of
            // the SAME name is reported there.
            var explicitForParams = new Dictionary<string, (string Source, string Target, string? Use, bool AllowNull)>(StringComparer.Ordinal);
            foreach (var map in directives.Maps)
            {
                if (directives.ParameterNamed(ctor, map.Target) is not { } named)
                {
                    continue;
                }

                if (!explicitForParams.TryGetValue(named.Name, out var first))
                {
                    explicitForParams.Add(named.Name, map);
                }
                else if (!StringComparer.Ordinal.Equals(first.Target, map.Target))
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.DuplicateMapProperty, location, map.Target));
                }
            }

            var readableByName = ReadableMembers(sourceType, compilation, allowNonPublic)
                .GroupBy(m => m.Name, comparer)
                .ToDictionary(g => g.Key, g => g.ToList(), comparer);

            var args = new List<MemberMap>();
            var allOk = true;
            var copies = new CopyRequest(directives.Reinterpreted, directives.Shared, directives.Dense, settings, allMethods, autoCandidates, nestedRegistry, location, synthesized, diagnostics);

            foreach (var param in ctor.Parameters)
            {
                var ignored = directives.IgnoredMember(param);

                // 1. Check for an explicit [MapProperty] override.
                if (explicitForParams.TryGetValue(param.Name, out var explicitInfo))
                {
                    // Contradictory, as for a member the initializer sets.
                    if (ignored is not null)
                    {
                        diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.IgnoreExplicitConflict, location, ignored,
                            MessageArg2: "[MapProperty]"));
                        allOk = false;
                        continue;
                    }

                    // A dotted source path resolves hop-by-hop, exactly as it does for a member target — the leaf
                    // type drives the conversion and the dotted name is emitted verbatim as `s.Window.Start`.
                    // R18-31: this branch used to do a FLAT name lookup, so `[MapProperty("Window.Start", "start")]`
                    // reported DWARF009 "source member does not exist or is not readable" about a member that did
                    // exist and was readable — and mapped fine one line up, into a property instead of a parameter.
                    ITypeSymbol? srcType;
                    if (explicitInfo.Source.IndexOf('.') >= 0)
                    {
                        if (!TryResolveSourcePath(sourceType,
                                explicitInfo.Source,
                                compilation,
                                allowNonPublic,
                                out srcType,
                                out var ctorNullableHop,
                                out var ctorBadSegment))
                        {
                            diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.PathSegmentNotFound,
                                location,
                                $"[MapProperty] source path '{explicitInfo.Source}' has no member '{ctorBadSegment}'"));
                            allOk = false;
                            continue;
                        }

                        if (ctorNullableHop)
                        {
                            diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.PathNullableHop,
                                location,
                                $"[MapProperty] source path '{explicitInfo.Source}' traverses a nullable member; " +
                                "a null interior value throws at runtime"));
                        }
                    }
                    else
                    {
                        srcType = ReadableMembers(sourceType, compilation, allowNonPublic)
                            .Where(m => StringComparer.Ordinal.Equals(m.Name, explicitInfo.Source))
                            .Select(m => (ITypeSymbol?)m.Type)
                            .FirstOrDefault();
                    }

                    if (srcType is null)
                    {
                        diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.MapPropertyUnknownSource,
                            location,
                            explicitInfo.Source));
                        allOk = false;
                        continue;
                    }

                    directives.Extras.TryGetValue(explicitInfo.Target, out var extras);
                    if (extras.When is { } predicate)
                    {
                        diagnostics.Add(GuardWhileBuilding(explicitInfo.Target, predicate, $"the constructor parameter '{param.Name}' sets it", location));
                        allOk = false;
                        continue;
                    }

                    var value = new DirectedValue(explicitInfo.Target, srcType, param.Type, explicitInfo.Use, extras, FormatOf(directives.Formats, explicitInfo.Target, synthesized), location);
                    if (IsSettledByItsCopy(explicitInfo.Source, srcType, param, ModifierOf(value)))
                    {
                        continue;
                    }

                    if (TryResolveConversion(settings with { NullIsReplaced = extras.HasNullSub },
                            srcType,
                            param.Type,
                            explicitInfo.Use,
                            allMethods,
                            autoCandidates,
                            synthesized,
                            location,
                            param.Name,
                            diagnostics,
                            out var eConv,
                            out var eNull,
                            out var eNeedsCtx,
                            out var eConvParameter,
                            nestedRegistry))
                    {
                        var converter = (Method: eConv, Parameter: eConvParameter);
                        if (!TryApplyModifiers(value, ref converter, out var substitute, synthesized, nestedRegistry.Place, diagnostics))
                        {
                            allOk = false;
                            continue;
                        }

                        args.Add(new MemberMap(param.Name,
                            explicitInfo.Source,
                            converter.Method,
                            eNull,
                            eNeedsCtx,
                            SourceMayBeNullRef(srcType),
                            ConverterParameter: converter.Parameter,
                            LiftTargetFqn: LiftTarget(param.Type),
                            SourceReachesSourceType: LeadsBack(srcType),
                            NullSubstituteLiteral: substitute,
                            // Same raw-assign rule as the member path: a nullable reference bound bare to a
                            // non-nullable parameter is null-forgiven by the emitter and reported as DWARF070
                            // below. It used to be set on members only, so `Alias = s.Alias!` and
                            // `alias: s.Alias` (CS8604, unsuppressible in a .g.cs) came out of ONE method.
                            // A substitute has answered the null, there as here.
                            NullRefIntoNonNullable: substitute is null && IsDirectNullRefAssign(converter.Method, eNull, srcType, param.Type),
                            ConverterParamIsNonNullableRef: ForgiveNestedNullableArg(converter,
                                srcType,
                                param.Type,
                                autoCandidates,
                                allMethods,
                                explicitInfo.Source,
                                location,
                                diagnostics),
                            // Round 29 T2.9: the converter's RETURN annotation, on the constructor-argument
                            // path too — `new Dst(inner: ToDto(s.Inner))` is CS8604 when ToDto returns
                            // ChildDto? and the parameter is ChildDto.
                            ConverterReturnIsNullableRef: ForgiveConverterNullableReturn(converter,
                                param.Type,
                                autoCandidates,
                                allMethods,
                                param.Name,
                                location,
                                diagnostics)));
                    }
                    else
                    {
                        allOk = false;
                    }

                    continue;
                }

                // 2. Auto-match by name under the configured comparer.
                var retired = directives.RetiredMember(param);
                if (ignored is not null || retired is not null || !readableByName.TryGetValue(param.Name, out var matches) || matches.Count == 0)
                {
                    // No source member for it. If the parameter is OPTIONAL (author-declared default)
                    // or a params array, omit it from the emitted call so C# supplies the default /
                    // empty array. That honors the type author's intent and is not data loss — only a
                    // MANDATORY unmatched parameter breaks completeness (DWARF024).
                    if (param.HasExplicitDefaultValue || param.IsParams)
                    {
                        // Do NOT add it to args — the emitted call omits it so C# supplies the declared default /
                        // empty params array. It sets its member all the same (positional record params also surface
                        // as init/get properties), which stays out of the object-initializer AND of the completeness
                        // diagnostics (ConstructorDirectives.NamesOf).
                        if (directives.CopiedMember(param) is { } uncopied)
                        {
                            copies.RefuseAll(uncopied, $"is left to the default of the constructor's parameter '{param.Name}', because no source member matches it, so there is nothing to copy — remove the directive");
                        }

                        continue;
                    }

                    diagnostics.Add(ignored is not null ? IgnoredParameter(param, ignored, location, "Give the parameter a default, map it")
                        : retired is not null ? RetiredParameter(param, retired, location, "Give the parameter a default, name the member in a [MapProperty] to map it all the same")
                        : new DiagnosticInfo(DiagnosticDescriptors.ConstructorParameterUnmapped, location, param.Name));
                    allOk = false;
                    continue;
                }

                if (matches.Count > 1)
                {
                    // Ambiguous under case-insensitive matching — report as AmbiguousMatch.
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.AmbiguousMatch, location, param.Name));
                    allOk = false;
                    continue;
                }

                var srcMember = matches[0];
                if (settings.Options.ExplicitOnly)
                {
                    // As for a member that the initializer sets (RefusesAMatchByName).
                    var member = directives.MemberSetBy(param);
                    if (member is null || !directives.Reinterpreted.Contains(member))
                    {
                        diagnostics.Add(MatchedByName(srcMember.Name,
                            param,
                            member,
                            !param.HasExplicitDefaultValue && !param.IsParams,
                            new DirectiveHome(sourceType, ctor.ContainingType, directives.Map is not null),
                            location));
                        allOk = false;
                        continue;
                    }
                }

                if (IsSettledByItsCopy(srcMember.Name, srcMember.Type, param, null))
                {
                    continue;
                }

                if (TryResolveConversion(settings,
                        srcMember.Type,
                        param.Type,
                        null,
                        allMethods,
                        autoCandidates,
                        synthesized,
                        location,
                        param.Name,
                        diagnostics,
                        out var conv,
                        out var nullH,
                        out var needsCtx,
                        out var convParameter,
                        nestedRegistry))
                {
                    args.Add(new MemberMap(param.Name,
                        srcMember.Name,
                        conv,
                        nullH,
                        needsCtx,
                        SourceMayBeNullRef(srcMember.Type),
                        ConverterParameter: convParameter,
                        LiftTargetFqn: LiftTarget(param.Type),
                        SourceReachesSourceType: LeadsBack(srcMember.Type),
                        NullRefIntoNonNullable: IsDirectNullRefAssign(conv, nullH, srcMember.Type, param.Type),
                        ConverterParamIsNonNullableRef: ForgiveNestedNullableArg((conv, convParameter),
                            srcMember.Type,
                            param.Type,
                            autoCandidates,
                            allMethods,
                            srcMember.Name,
                            location,
                            diagnostics),
                        ConverterReturnIsNullableRef: ForgiveConverterNullableReturn((conv, convParameter),
                            param.Type,
                            autoCandidates,
                            allMethods,
                            param.Name,
                            location,
                            diagnostics)));
                }
                else
                {
                    allOk = false;
                }
            }

            // DWARF070 for constructor arguments — the signal the member path has always given. Reported here
            // because constructor arguments never enter ResolveMembers' list, which is where the member-side
            // report lives; ordered by parameter name so generator output stays deterministic.
            // A parameter whose [MapProperty] says AllowNull = true has its null DECLARED rather than overlooked,
            // so the report is dropped - and only the report: the '!' the emitter writes is driven by
            // NullRefIntoNonNullable, which stays exactly as resolved. Keyed by the parameter name, the key
            // explicitForParams bound the argument with; an auto-matched argument has no entry and is never accepted.
            foreach (var a in args.Where(a => a.NullRefIntoNonNullable).OrderBy(a => a.TargetName, StringComparer.Ordinal))
            {
                if (explicitForParams.TryGetValue(a.TargetName, out var e) && e.AllowNull)
                {
                    continue;
                }

                diagnostics.Add(new DiagnosticInfo(
                    DiagnosticDescriptors.NullableRefSourceToNonNullableTarget,
                    location,
                    NullSourceLabel(a.SourceName),
                    MemberName: a.TargetName));
            }

            // ...and an AllowNull the resolved argument gives nothing to accept is reported (DWARF116). A parameter
            // that failed to resolve is not judged: it already carries the diagnostic that says why.
            foreach (var a in args.Where(a => !a.NullRefIntoNonNullable).OrderBy(a => a.TargetName, StringComparer.Ordinal))
                if (explicitForParams.TryGetValue(a.TargetName, out var e) && e.AllowNull)
                {
                    diagnostics.Add(StaleAllowNull(a, location));
                }

            ctorArgs = allOk ? ArgumentsOfTheCall(ctor, args, nestedRegistry.Place) : [];
            return allOk;

            // Whether what an argument reads can hold the source again. Only an object that one call keeps can come back (DWARF030).
            bool LeadsBack(ITypeSymbol from) => isPreserve && sourceType.IsReferenceType && SourceMemberReachesType(from, sourceType, compilation, allowNonPublic);

            // Whether an argument takes no conversion: a directive says how it is copied, or it is shared because it is proven
            // immutable. A refusal ends it as well. The initializer may name the member too (`required`), and would be told the same
            // again.
            bool IsSettledByItsCopy(string source, ITypeSymbol from, IParameterSymbol parameter, string? modifier)
            {
                var reported = diagnostics.Count;
                TryCopyAsDirected(copies, new MemberMap(directives.CopiedMember(parameter) ?? parameter.Name, source), from, parameter.Type, modifier, out var copied);
                if (copied is null)
                {
                    var refused = diagnostics.Count > reported;
                    allOk &= !refused;
                    return refused;
                }

                args.Add(copied with
                {
                    TargetName = parameter.Name,
                    SourceReachesSourceType = LeadsBack(from)
                });
                return true;
            }
        }

        /// <summary>
        ///     What the call of <paramref name="ctor" /> is written with: the arguments that are <paramref name="given" />, and the
        ///     defaults of the other parameters where another constructor could take the call without them.
        /// </summary>
        /// <remarks>
        ///     Round 37 (C-40). C# chooses a constructor for the call that is left, and one that takes no more than what is given comes
        ///     before the one that the map has chosen; beside one that would do as well there is no choice at all (CS0121). The names of
        ///     its parameters decide whether another could: a default that is written means the same as one that is left out. One that
        ///     does not (<see cref="DiffersWhenItIsWritten" />) is written only where another would be called for the rest.
        /// </remarks>
        private static MemberMap[] ArgumentsOfTheCall(IMethodSymbol ctor, List<MemberMap> given, CodePlace place)
        {
            var others = ctor.ContainingType.InstanceConstructors.Where(other => !SymbolEqualityComparer.Default.Equals(other, ctor)).ToList();
            if (!others.Exists(other => Takes(other, given)))
            {
                return given.ToArray();
            }

            var call = CallWith(p => !DiffersWhenItIsWritten(p));
            return (others.Exists(other => Takes(other, call) && IsAsClose(other, call)) ? CallWith(_ => true) : call).ToArray();

            List<MemberMap> CallWith(Func<IParameterSymbol, bool> isWritten)
            {
                return ctor.Parameters
                    .Where(p => ArgumentFor(p, given) is not null || isWritten(p))
                    .Select(p => ArgumentFor(p, given) ?? new MemberMap(p.Name, "", ValueExpression: DefaultOf(p)))
                    .ToList();
            }

            static bool Takes(IMethodSymbol other, List<MemberMap> arguments)
            {
                return arguments.TrueForAll(argument => other.Parameters.Any(p => IsFor(argument, p))) &&
                       other.Parameters.All(p => p.IsOptional || p.IsParams || ArgumentFor(p, arguments) is not null);
            }

            // Of two parameters that take the same value, C# prefers the one whose type converts to the other's.
            bool IsAsClose(IMethodSymbol other, List<MemberMap> arguments)
            {
                return place.Reaches(other) &&
                       arguments.TrueForAll(argument =>
                       {
                           var parameter = other.Parameters.First(p => IsFor(argument, p));
                           return parameter.RefKind is not (RefKind.Ref or RefKind.Out) &&
                                  HasImplicitConversion(place.File.Compilation, parameter.Type, ctor.Parameters.First(p => IsFor(argument, p)).Type);
                       });
            }

            static MemberMap? ArgumentFor(IParameterSymbol parameter, List<MemberMap> arguments) => arguments.Find(argument => IsFor(argument, parameter));

            static bool IsFor(MemberMap argument, IParameterSymbol parameter) => StringComparer.Ordinal.Equals(argument.TargetName, parameter.Name);
        }

        /// <summary>
        ///     Whether the default of <paramref name="parameter" /> is not the same when it is written: the compiler fills in one that
        ///     tells who calls, and wants a variable for a <c>ref readonly</c> one (CS9193).
        /// </summary>
        private static bool DiffersWhenItIsWritten(IParameterSymbol parameter)
        {
            return parameter.RefKind == RefKind.RefReadOnlyParameter ||
                   parameter.GetAttributes().Any(a => CallerInfoAttributes.Contains(KnownNames.AttributeClassName(a.AttributeClass), StringComparer.Ordinal));
        }

        /// <summary>The default of a parameter that has one, or is an array of its own (<c>params</c>), as an expression of the parameter's type.</summary>
        private static string DefaultOf(IParameterSymbol parameter)
        {
            if (parameter.IsParams)
            {
                return parameter.Type is IArrayTypeSymbol array ? $"global::System.Array.Empty<{TypeNames.Declared(array.ElementType)}>()" : "[]";
            }

            var type = TypeNames.Emitted(parameter.Type);
            return parameter.ExplicitDefaultValue is { } value ? $"({type})({Literal(value)})" : $"default({type})!";
        }

        /// <summary>
        ///     Removes, for each member the skip pass guards, the one converter-argument DWARF070 its resolution made -
        ///     the first DWARF070 from <paramref name="start" /> on with the member's source label. One per member, so a
        ///     source member feeding two destinations through two converters loses exactly the reports its guarded members
        ///     made.
        /// </summary>
        /// <remarks>
        ///     Descriptor and label are the whole match because the window holds nothing else to confuse: every entry in
        ///     it was made by this call (ResolveMembers never runs inside itself, and constructor arguments are resolved
        ///     before it starts), all at this call's location, and the DWARF070s that name a destination member are made
        ///     after this pass. Matching on <see cref="Diagnostics.DiagnosticInfo.MemberName" /> or the location as well added two
        ///     conditions no input could make false - removed under the full-coverage ruling, the window's contents pinned
        ///     by SkipGuardedConverterArgTests instead.
        /// </remarks>
        private static void RetractGuardedConverterArgReports(List<MemberMap> result, List<DiagnosticInfo> diagnostics, int start)
        {
            foreach (var m in result)
            {
                if (!m.SkipIfSourceNull || !m.ConverterParamIsNonNullableRef)
                {
                    continue;
                }

                var label = NullSourceLabel(m.SourceName);
                for (var i = start; i < diagnostics.Count; i++)
                    if (ReferenceEquals(diagnostics[i].Descriptor, DiagnosticDescriptors.NullableRefSourceToNonNullableTarget) &&
                        diagnostics[i].MessageArg == label)
                    {
                        diagnostics.RemoveAt(i);
                        break;
                    }
            }
        }

        /// <summary>
        ///     The destinations whose <c>[MapProperty]</c> states <c>AllowNull = true</c>. The FIRST entry per target
        ///     decides, because the first is the one member resolution binds (a second is DWARF011); a method-level
        ///     entry already outranks a pair-scoped one for the same target, which is merged in only to fill gaps.
        /// </summary>
        private static HashSet<string> AllowNullTargets(IReadOnlyList<(string Source, string Target, string? Use, bool AllowNull)> explicitMaps)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var targets = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in explicitMaps)
                if (seen.Add(e.Target) && e.AllowNull)
                {
                    targets.Add(e.Target);
                }

            return targets;
        }

        /// <summary>
        ///     Where a directive about a pair of types is written: on the method that maps the pair, where it is about that pair alone, or for
        ///     any other pair on the mapper class, with the types of the pair.
        /// </summary>
        /// <param name="Source">The type that is mapped.</param>
        /// <param name="Target">The type that is made of it.</param>
        /// <param name="IsTheMethod">Whether it is the method.</param>
        /// <param name="Path">
        ///     The way from the object that a query gives to the one a report is about, with a dot behind it. A directive names the
        ///     member alone.
        /// </param>
        private sealed record DirectiveHome(ITypeSymbol Source, ITypeSymbol Target, bool IsTheMethod, string Path = "")
        {
            /// <summary>What follows the directives in a sentence that advises them.</summary>
            public string Place => IsTheMethod ? "" : ", on the mapper class";

            /// <summary>
            ///     What a sentence puts before a directive that names the type that is made and not what it is made of: a class can have more maps into
            ///     that type, and the directive holds for each.
            /// </summary>
            public string InEveryMap => IsTheMethod ? "" : $"in {EveryMap} ";

            private string EveryMap => $"every map into '{TypeNames.PairInAMessage(Source, Target).Target}'";

            /// <summary>The <paramref name="member" /> as a report names it: with its type, unless that is the one the method makes.</summary>
            public string Named(string member)
            {
                return $"'{Path}{member}'" + (IsTheMethod ? "" : $" of '{TypeNames.PairInAMessage(Source, Target).Target}'");
            }

            /// <summary>How a sentence tells its reader to write such a <paramref name="directive" />.</summary>
            public string ToWrite(string directive)
            {
                return IsTheMethod ? $"annotate the method with {directive}" : $"write {directive} on the mapper class, where it holds for {EveryMap}";
            }

            /// <summary>The directive that maps <paramref name="member" /> from <paramref name="source" />, as a report shows it and as a code fix writes it.</summary>
            public (string Shown, string Written) MapFrom(string source, string member)
            {
                return Directive("MapProperty", true, $"\"{source}\", \"{member}\"");
            }

            /// <summary>The same with a converter, as a report shows it. Which converter is for the reader to say.</summary>
            public string Convert(string source, string member)
            {
                return Directive("MapProperty", true, $"\"{source}\", \"{member}\", Use = …").Shown;
            }

            /// <summary>The same for the directive that leaves <paramref name="member" /> out.</summary>
            public (string Shown, string Written) LeaveOut(string member)
            {
                return Directive("MapIgnore", false, $"\"{member}\"");
            }

            /// <summary>The directive that gives <paramref name="member" /> a value, as a report shows it. Which value is for the reader to say.</summary>
            public string Give(string member)
            {
                return Directive("MapValue", false, $"\"{member}\", …").Shown;
            }

            private (string Shown, string Written) Directive(string name, bool namesTheSource, string members)
            {
                return ($"[{Spelled(TypeNames.PairInAnAttribute(Source, Target))}]",
                    "global::DwarfMapper." + Spelled((TypeNames.InAnAttributeInFull(Source), TypeNames.InAnAttributeInFull(Target))));

                string Spelled((string Source, string Target) pair) =>
                    name + (IsTheMethod ? "" : $"<{(namesTheSource ? pair.Source + ", " : "")}{pair.Target}>") + $"({members})";
            }
        }

        /// <summary>What a member can be told instead of what it is mapped from.</summary>
        private enum InsteadOfAMap
        {
            /// <summary>That it is left out.</summary>
            AnIgnore,

            /// <summary>Its value. It is <c>required</c>, and the initializer that sets it cannot leave it out (CS9035).</summary>
            AValue,

            /// <summary>Nothing: it is <c>required</c> as well, and no <c>[MapValue]</c> is followed for it.</summary>
            Nothing
        }

        /// <summary>DWARF001 for a <paramref name="member" /> that nothing is mapped to.</summary>
        private static DiagnosticInfo NothingIsMappedTo(string member, InsteadOfAMap instead, DirectiveHome home, LocationInfo? location)
        {
            (string Shown, string Written)? leaveOut = instead is InsteadOfAMap.AnIgnore ? home.LeaveOut(member) : null;
            var directive = leaveOut?.Shown ?? home.Give(member);
            return new DiagnosticInfo(
                DiagnosticDescriptors.UnmappedMember,
                location,
                home.Named(member),
                MemberName: member,
                MessageArg2: instead is InsteadOfAMap.Nothing
                    ? "drop `required` from the member"
                    : home.ToWrite(directive) + (leaveOut is null ? "; it is `required`, so it cannot be left out" : ""),
                LeaveOutWith: leaveOut?.Written);
        }

        /// <summary>
        ///     DWARF072 for a <paramref name="member" /> that nothing but its name maps from <paramref name="source" />, which is a member of the
        ///     source or the path to one.
        /// </summary>
        private static DiagnosticInfo MatchedByName(string source, string member, InsteadOfAMap instead, DirectiveHome home, LocationInfo? location)
        {
            var map = home.MapFrom(source, member);
            (string Shown, string Written)? leaveOut = instead is InsteadOfAMap.AnIgnore ? home.LeaveOut(member) : null;
            return new DiagnosticInfo(
                DiagnosticDescriptors.AutoMatchDisabled,
                location,
                "Destination member " + home.Named(member),
                MemberName: member,
                MessageArg2: $"Map it deliberately with {map.Shown}" +
                             (leaveOut is { } ignore
                                 ? $" or skip it {home.InEveryMap}with {ignore.Shown}{home.Place}."
                                 : (instead is InsteadOfAMap.AValue ? $" or give it a value {home.InEveryMap}with {home.Give(member)}" : "") + $"{home.Place}; it is `required`, so it cannot be skipped."),
                MapWith: map.Written,
                LeaveOutWith: leaveOut?.Written);
        }

        /// <summary>
        ///     The same for a constructor's <paramref name="parameter" />. A directive names the <paramref name="member" /> that the parameter
        ///     sets, or the parameter where it sets none, and no ignore can name that. One that <paramref name="hasToBeGiven" /> cannot be
        ///     skipped at all, and neither can a <c>required</c> member, unless the constructor says that it sets those.
        /// </summary>
        private static DiagnosticInfo MatchedByName(string source, IParameterSymbol parameter, string? member, bool hasToBeGiven, DirectiveHome home, LocationInfo? location)
        {
            if (member is not null && !hasToBeGiven)
            {
                var isRequired = IsRequiredMember(parameter.ContainingType, member) && !CtorSetsRequiredMembers((IMethodSymbol)parameter.ContainingSymbol);
                return MatchedByName(source, member, isRequired ? InsteadOfAMap.Nothing : InsteadOfAMap.AnIgnore, home, location);
            }

            var name = member ?? parameter.Name;
            var map = home.MapFrom(source, name);
            return new DiagnosticInfo(
                DiagnosticDescriptors.AutoMatchDisabled,
                location,
                (member is null ? "Constructor parameter " : "Destination member ") + home.Named(name),
                MemberName: name,
                MessageArg2: $"Map it deliberately with {map.Shown}{home.Place}; " +
                             (hasToBeGiven
                                 ? $"the constructor has to be given its parameter '{parameter.Name}', so it cannot be skipped."
                                 : "it sets no member, so no [MapIgnore] can name it."),
                MapWith: map.Written);
        }

        /// <summary>DWARF079 for an ignored member that is <c>required</c> and that the constructor leaves to the initializer.</summary>
        private static DiagnosticInfo IgnoredRequired(string member, InsteadOfAMap instead, DirectiveHome home, LocationInfo? location)
        {
            return new DiagnosticInfo(
                DiagnosticDescriptors.IgnoredRequiredMember,
                location,
                member,
                MemberName: member,
                MessageArg2: "it is `required`, so an object initializer that omits it does not compile (CS9035). " +
                             (instead is InsteadOfAMap.AValue ? $"Supply a placeholder {home.InEveryMap}with {home.Give(member)}{(home.IsTheMethod ? "" : " on the mapper class")}, map it" : "Map it") +
                             ", or drop `required` from the member");
        }

        /// <summary>
        ///     DWARF079 for an ignored member that a constructor's <paramref name="parameter" /> sets. C# has no call that leaves
        ///     out a parameter without a default, and a value made up for it would be a mapping nobody wrote. The other ways out differ
        ///     by where the call stands (<paramref name="ways" />).
        /// </summary>
        private static DiagnosticInfo IgnoredParameter(IParameterSymbol parameter, string member, LocationInfo? location, string ways)
        {
            return new DiagnosticInfo(
                DiagnosticDescriptors.IgnoredRequiredMember,
                location,
                member,
                MemberName: member,
                MessageArg2: $"the constructor of '{parameter.ContainingType.ToDisplayString()}' has to be given its parameter '{parameter.Name}'. {ways} " +
                             "from another source member with [MapProperty], or mark a constructor without it " +
                             "[DwarfMapperConstructor]; an ignore meant for another map belongs on the method of that map, or in " +
                             $"[MapIgnore<TTarget>(\"{member}\")]");
        }

        /// <summary>
        ///     DWARF079 for a member that <c>IgnoreObsoleteMembers</c> leaves out and that a constructor's
        ///     <paramref name="parameter" /> sets. The other ways out differ by where the call stands (<paramref name="ways" />).
        /// </summary>
        private static DiagnosticInfo RetiredParameter(IParameterSymbol parameter, string member, LocationInfo? location, string ways)
        {
            return new DiagnosticInfo(
                DiagnosticDescriptors.IgnoredRequiredMember,
                location,
                member,
                MemberName: member,
                MessageArg2: $"IgnoreObsoleteMembers leaves it out, being [Obsolete], and the constructor of '{parameter.ContainingType.ToDisplayString()}' " +
                             $"has to be given its parameter '{parameter.Name}'. {ways}, or mark a constructor without it [DwarfMapperConstructor]");
        }

        /// <summary>
        ///     DWARF116 for a <c>[MapProperty(AllowNull = true)]</c> whose member, once resolved, has no null to accept.
        ///     The reason is part of the message because "remove it" is only actionable when the reader can see why the
        ///     statement is dead - and one reason (a converter whose own parameter refuses the null) means a DWARF070
        ///     is still standing beside this one, about something AllowNull was never going to reach.
        /// </summary>
        private static DiagnosticInfo StaleAllowNull(MemberMap m, LocationInfo? location)
        {
            string reason;
            if (m.SkipIfSourceNull)
            {
                reason = "[DwarfMapper(SkipNullSourceMembers = true)] already keeps the destination's value when the source is null";
            }
            else if (m.NullSubstituteLiteral is not null)
            {
                reason = "its NullSubstitute already replaces the null";
            }
            else if (m.ConverterMethod is { } converter)
            {
                // ANY generated helper, collection and dictionary converters included - IsSynthesized deliberately
                // leaves those two out (it drives the '!'), and a helper's name means nothing to the reader.
                var method = Identifiers.MethodOf(converter);
                reason = GeneratedNames.IsAnySynthesized(converter)
                    ? "its value goes through a generated conversion, which handles a null value itself - a DWARF070 " +
                      "that remains is about a null INSIDE it (an element or a value), which a statement about the " +
                      "member does not reach"
                    : m.ConverterParamIsNonNullableRef
                        ? $"its value goes through '{method}', whose parameter is what refuses the null - the DWARF070 " +
                          $"that remains is about that parameter: declare it nullable if '{method}' can take a null"
                        : $"its value goes through '{method}', which decides what a null becomes";
            }
            else if (m.ShareEmptyFallback is not null)
            {
                reason = "it is shared, and a null becomes an empty collection";
            }
            else
            {
                reason = m.SourceIsNullableRef ? "its destination accepts null" : "its source is not a nullable reference";
            }

            return IntentMatchesNothing(m.TargetName, reason, location);
        }

        /// <summary>
        ///     The <c>StringFormat</c> the directive for <paramref name="target" /> carries, with the helpers there are before its
        ///     conversion is resolved, or <see langword="null" /> when it has none.
        /// </summary>
        private static (string Format, IReadOnlyList<string> HelpersBefore)? FormatOf(
            IReadOnlyDictionary<string, string>? formats,
            string target,
            Dictionary<string, SynthesizedMethod> synthesized)
        {
            return formats is not null && formats.TryGetValue(target, out var format) ? (format, synthesized.Keys.ToList()) : null;
        }

        /// <summary>
        ///     Applies what a <c>[MapProperty]</c> says about the value it moves to the conversion found for it: a
        ///     <c>StringFormat</c> takes the place of <paramref name="converter" />, and a <c>NullSubstitute</c> is the
        ///     <paramref name="substitute" /> written for a null. One rule for a member that is assigned and for the argument of a
        ///     constructor (round 37, M-01: the argument dropped both).
        /// </summary>
        /// <returns>
        ///     False when one of them does not fit, which is reported (<c>DWARF073</c>, <c>DWARF049</c>). The converter is left as it
        ///     was found: no map is generated, and a member without a conversion would be reported a second time.
        /// </returns>
        private static bool TryApplyModifiers(
            DirectedValue value,
            ref (string? Method, ConverterParameter? Parameter) converter,
            out string? substitute,
            Dictionary<string, SynthesizedMethod> synthesized,
            CodePlace place,
            List<DiagnosticInfo> diagnostics)
        {
            var fits = true;
            substitute = null;
            if (value.Format is { } formatted)
            {
                if (WhyNoFormat(value, formatted.Format) is { } refusal)
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.StringFormatInvalid, value.Location, refusal));
                    fits = false;
                }
                else
                {
                    // B17: the helpers the resolution made for this value are taken back, because the format has replaced them and
                    // nothing would call them. Only what it ADDED: a helper an earlier member needed stays, and a later member
                    // that needs one of these makes it again.
                    var format = ParsableConverter.AddFormattedToString(place, synthesized, value.SourceType, formatted.Format);
                    converter = (format, null);
                    foreach (var orphan in synthesized.Keys.Except(formatted.HelpersBefore.Append(format), StringComparer.Ordinal).ToList())
                        synthesized.Remove(orphan);
                }
            }

            if (value.Extras.HasNullSub)
            {
                string? refusal = null;
                if (converter.Method is not null)
                {
                    refusal = " is not supported together with a converter (Use=)";
                }
                else if (value.SourceType is { IsValueType: true, OriginalDefinition.SpecialType: not SpecialType.System_Nullable_T })
                {
                    // `s.Number ?? 5` is CS0019, in a file whose reader cannot change it.
                    refusal = $" has nothing to replace: '{value.SourceType.ToDisplayString()}' is never null";
                }
                else if (value.Extras.NullSubLiteral is not null)
                {
                    substitute = value.Extras.NullSubLiteral;
                }
                else if (TryFormatConstant(value.Extras.NullSub, value.TargetType, place.File.Compilation, out var literal, out var why))
                {
                    substitute = literal;
                }
                else
                {
                    refusal = ": " + why;
                }

                if (refusal is not null)
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.NullSubstituteInvalid,
                        value.Location,
                        $"[MapProperty(NullSubstitute=)] for '{value.Target}'{refusal}"));
                    fits = false;
                }
            }

            return fits;
        }

        /// <summary>
        ///     Why a value cannot be written with <paramref name="format" />, or <see langword="null" /> when it can: it has to be an
        ///     <see cref="IFormattable" /> that becomes a string, and no <c>Use</c> may own the conversion already.
        /// </summary>
        private static string? WhyNoFormat(DirectedValue value, string format)
        {
            if (value.TargetType.SpecialType != SpecialType.System_String)
            {
                return $"[MapProperty(StringFormat=\"{format}\")] for '{value.Target}' needs a string destination, but it is '{value.TargetType.ToDisplayString()}'";
            }

            if (value.Use is not null)
            {
                return $"[MapProperty(StringFormat=…)] for '{value.Target}' cannot be combined with Use= — the converter already produces the value";
            }

            return ParsableConverter.SupportsStringFormat(value.SourceType)
                ? null
                : $"[MapProperty(StringFormat=…)] for '{value.Target}' needs a source that takes a format (IFormattable); '{value.SourceType.ToDisplayString()}' does not";
        }

        /// <summary>
        ///     DWARF050 for a <c>When</c> guard on a member that is set while the object is built, by the way <paramref name="how" />
        ///     says. A guard leaves an assignment out, and there is none to leave out: C# has no call without one of its arguments
        ///     and no object initializer without one of its members.
        /// </summary>
        private static DiagnosticInfo GuardWhileBuilding(string target, string predicate, string how, LocationInfo? location)
        {
            return new DiagnosticInfo(DiagnosticDescriptors.WhenPredicateInvalid,
                location,
                $"[MapProperty(When = \"{predicate}\")] for '{target}' cannot be applied: {how}, so it is set while the object is built, and a guard " +
                "can only leave out what is assigned afterwards. Remove the guard, or make the member one with an ordinary setter " +
                "that is not required and that no constructor sets");
        }

        /// <summary>
        ///     What makes the object initializer the only place to set <paramref name="target" />, in the words of
        ///     <see cref="GuardWhileBuilding" />, or <see langword="null" /> when it can be assigned afterwards. An update builds
        ///     nothing, and reports its <c>init</c>-only members itself (<c>DWARF007</c>).
        /// </summary>
        private static string? WhyOnlyInitialized(MemberRequest req, string target)
        {
            if (req.ConsumedCtorParams is null)
            {
                return null;
            }

            if (IsInitOnly(req, req.TargetType, target))
            {
                return "it is init-only";
            }

            return !req.RequiredMembersAlreadySatisfied && IsRequiredMember(req.TargetType, target) ? "it is required" : null;
        }

        /// <summary>Whether the writable member <paramref name="name" /> of <paramref name="type" /> is a property with an <c>init</c> accessor.</summary>
        private static bool IsInitOnly(MemberRequest req, INamedTypeSymbol type, string name)
        {
            return MemberFacts.Writable(type, req.Compilation, req.Options.AllowNonPublic)
                .Any(m => StringComparer.Ordinal.Equals(m.Name, name) && m.Symbol is IPropertySymbol { SetMethod.IsInitOnly: true });
        }

        /// <summary>
        ///     What a <c>[MapProperty]</c> does to the value or to the assignment beyond saying where the value comes from, as it is
        ///     written there, or <see langword="null" />.
        /// </summary>
        /// <remarks>
        ///     ALL of them, not only the two that transform the value: with those alone,
        ///     <c>[MapProperty("Items", "Items", When = nameof(P))]</c> on a member that could be shared became an unconditional
        ///     assignment, and the predicate vanished.
        /// </remarks>
        private static string? ModifierOf(DirectedValue value)
        {
            return value.Use is not null ? "Use=" :
                value.Extras.When is not null ? "When=" :
                value.Extras.HasNullSub ? "NullSubstitute=" :
                value.Format is not null ? "StringFormat=" : null;
        }

        /// <summary>
        ///     DWARF080 for a member a <c>[MapConstructor]</c> factory has set: <paramref name="unused" /> says whose value does not
        ///     reach it, a source member's (a hint, because the factory may mean its own) or a directive's (a warning).
        /// </summary>
        private static DiagnosticInfo FactoryOwns(string member, string unused, DiagnosticSeverity? severity, LocationInfo? location)
        {
            return new DiagnosticInfo(DiagnosticDescriptors.FactoryDropsMember,
                location,
                member,
                severity,
                MemberName: member,
                MessageArg2: unused);
        }

        /// <summary>Why a <c>KeepDefault</c> without a <c>When</c> has nothing to accept.</summary>
        private const string NothingLeavesItUnassigned = "there is no When guard on it, so nothing leaves it unassigned";

        /// <summary>DWARF116's text for a <c>KeepDefault</c> with no unset default to accept.</summary>
        private static DiagnosticInfo KeepDefaultMatchesNothing(string target, string reason, LocationInfo? location)
        {
            return new DiagnosticInfo(DiagnosticDescriptors.IntentMatchesNothing,
                location,
                $"[MapProperty(KeepDefault = true)] on '{target}' accepts an unset default that is not there: {reason}. " +
                "Remove KeepDefault - left in place, it would silently accept a null default introduced here later, one " +
                "nobody has reviewed.");
        }

        /// <summary>DWARF116's text for an <c>AllowNull</c>, shared by every endpoint that judges one.</summary>
        internal static DiagnosticInfo IntentMatchesNothing(string target, string reason, LocationInfo? location)
        {
            return new DiagnosticInfo(DiagnosticDescriptors.IntentMatchesNothing,
                location,
                $"[MapProperty(AllowNull = true)] on '{target}' accepts a null that cannot reach it: {reason}. Remove " +
                "AllowNull - left in place, it would silently accept a null introduced here later, one nobody has reviewed.");
        }

        /// <summary>
        ///     Can a value of <paramref name="memberType" /> hold a reference that leads back to
        ///     <paramref name="sourceType" />? Follows readable members, array elements and generic type arguments
        ///     (which covers <c>Nullable&lt;T&gt;</c>, every collection element and both dictionary halves); stops at
        ///     special types, enums, delegates and type parameters. DWARF030's oracle for a constructor argument copied
        ///     by reference in a self-map — see <see cref="MemberMap.SourceReachesSourceType" />.
        /// </summary>
        /// <remarks>
        ///     Members are only descended in types declared in <paramref name="sourceType" />'s own assembly or in the
        ///     compilation: a type compiled elsewhere can only name this one through a generic argument, which is
        ///     always followed. Without that bound a member typed <c>CultureInfo</c> would walk half the BCL.
        ///     A <c>[MapIgnore]</c>d member still counts as an edge — the question is what the copied reference can
        ///     reach, and an ignored member is still reachable through it.
        /// </remarks>
        internal static bool SourceMemberReachesType(ITypeSymbol memberType, ITypeSymbol sourceType, Compilation compilation, bool allowNonPublic)
        {
            var sourceAssembly = sourceType.ContainingAssembly;
            var visited = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
            var pending = new Stack<ITypeSymbol>();
            pending.Push(memberType);
            while (pending.Count > 0)
            {
                var type = pending.Pop();
                if (SymbolEqualityComparer.Default.Equals(type, sourceType))
                {
                    return true;
                }

                // The nesting bound is what makes the walk finite: a visited set alone never closes on a type that grows
                // with every hop (`class Rec<T> { Rec<Rec<T>>? X }` is a new constructed symbol each time), and below
                // the bound only finitely many types can be built from the program's definitions.
                if (!visited.Add(type) || GenericNesting(type) > MaxWalkGenericNesting)
                {
                    continue;
                }

                if (type is IArrayTypeSymbol array)
                {
                    pending.Push(array.ElementType);
                    continue;
                }

                if (type is not INamedTypeSymbol named || named.TypeKind == TypeKind.Delegate)
                {
                    continue;
                }

                foreach (var typeArgument in named.TypeArguments)
                    pending.Push(typeArgument);

                if (named.SpecialType != SpecialType.None ||
                    named.TypeKind is not (TypeKind.Class or TypeKind.Struct) ||
                    !(SymbolEqualityComparer.Default.Equals(named.ContainingAssembly, sourceAssembly) || named.Locations.Any(l => l.IsInSource)))
                {
                    continue;
                }

                foreach (var (_, readableType) in ReadableMembers(named, compilation, allowNonPublic))
                    pending.Push(readableType);
            }

            return false;
        }

        // Deeper than any hand-written member type (`Dictionary<string, List<Node[]>>` is 3) and far short of a runaway.
        private const int MaxWalkGenericNesting = 8;

        // How deeply generic arguments and array elements nest: `Node` 0, `List<Node>` and `Node[]` 1, `List<Node[]>` 2.
        private static int GenericNesting(ITypeSymbol type)
        {
            return type switch
            {
                IArrayTypeSymbol array => 1 + GenericNesting(array.ElementType),
                INamedTypeSymbol { TypeArguments.Length: > 0 } named => 1 + named.TypeArguments.Max(GenericNesting),
                _ => 0
            };
        }

        /// <summary>
        ///     Reads [MapDerivedType&lt;TSource,TTarget&gt;] (generic) and
        ///     [MapDerivedType(typeof(TSource),typeof(TTarget))] (non-generic) annotations from a method.
        ///     Returns raw pairs of (srcType, tgtType) INamedTypeSymbol — not yet validated.
        ///     <para>
        ///         <c>WrittenGeneric</c> records WHICH of the two forms the caller typed. Resolution has no use
        ///         for it — the two forms mean the same thing — but <c>DWARF092</c> quotes the directive back at
        ///         the caller, and quoting a form they did not write is the defect A8's <c>[MapValue]</c> arm
        ///         records. Carried on the one reader rather than recovered by a second pass over the attributes,
        ///         because a second reader of these same attributes is how this branch has shipped two generator
        ///         crashes.
        ///     </para>
        /// </summary>
        private static List<(INamedTypeSymbol Src, INamedTypeSymbol Tgt, bool WrittenGeneric)>
            ReadDerivedTypeAttributes(IMethodSymbol method)
        {
            var result = new List<(INamedTypeSymbol, INamedTypeSymbol, bool)>();
            foreach (var (attr, cls) in WithNonNullKey(method.GetAttributes(), a => a.AttributeClass))
            {
                // Generic form: MapDerivedTypeAttribute<TSource, TTarget>
                if (cls.IsGenericType &&
                    cls.ConstructedFrom.ToDisplayString().StartsWith(
                        "DwarfMapper.MapDerivedTypeAttribute<",
                        StringComparison.Ordinal) &&
                    cls.TypeArguments.Length == 2 &&
                    cls.TypeArguments[0] is INamedTypeSymbol gSrc &&
                    cls.TypeArguments[1] is INamedTypeSymbol gTgt)
                {
                    result.Add((gSrc, gTgt, true));
                    continue;
                }

                // Non-generic form: [MapDerivedType(typeof(TSource), typeof(TTarget))]
                var fqn = cls.ToDisplayString();
                if (fqn == KnownNames.MapDerivedTypeFqn && attr.ConstructorArguments.Length == 2 && attr.ConstructorArguments[0].Value is INamedTypeSymbol nSrc && attr.ConstructorArguments[1].Value is INamedTypeSymbol nTgt)
                {
                    result.Add((nSrc, nTgt, false));
                }
            }

            return result;
        }

        /// <summary>
        ///     Each item paired with its key, skipping items whose key is null — for walks that need a nullable
        ///     property narrowed before the loop body can use it.
        /// </summary>
        /// <remarks>
        ///     Extracted from ReadDerivedTypeAttributes' <c>if (attr.AttributeClass is null) continue;</c> and tested
        ///     directly (per-branch rule): Roslyn gives every AttributeData a class, so that skip was a branch no input
        ///     could take, and an AttributeData without one cannot be constructed to test it.
        /// </remarks>
        internal static IEnumerable<(TItem Item, TKey Key)> WithNonNullKey<TItem, TKey>(IEnumerable<TItem> items, Func<TItem, TKey?> key)
            where TKey : class
        {
            foreach (var item in items)
                if (key(item) is { } k)
                {
                    yield return (item, k);
                }
        }

        /// <summary>
        ///     Returns the inheritance depth of <paramref name="type" /> (number of base classes between
        ///     it and System.Object). Interfaces return depth 0.
        /// </summary>
        private static int InheritanceDepth(ITypeSymbol type)
        {
            var depth = 0;
            var current = type.BaseType;
            while (current is not null && current.SpecialType != SpecialType.System_Object)
            {
                depth++;
                current = current.BaseType;
            }

            return depth;
        }

        /// <summary>
        ///     Sorts derived-type arms so that more-derived (more-specific) types appear before
        ///     less-derived ones (most-derived-first).  For class hierarchies, uses
        ///     <see cref="InheritanceDepth" />.  For interface hierarchies (where all depths are 0),
        ///     uses pairwise <see cref="HasImplicitConversion" /> assignability:
        ///     if A is assignable to B (A is more derived / more specific than B), A comes first.
        ///     Stable for unrelated/equal pairs (preserves declaration order).
        /// </summary>
        private static List<(INamedTypeSymbol Src, INamedTypeSymbol Tgt, string ConverterMethod, bool NeedsCtx)>
            SortArmsMostDerivedFirst(
                List<(INamedTypeSymbol Src, INamedTypeSymbol Tgt, string ConverterMethod, bool NeedsCtx)> arms,
                Compilation compilation)
        {
            // Assign a derived-order score per pair: a type that is pairwise more specific
            // than every other type gets a higher score.  We use an O(n^2) insertion-sort-style
            // comparison since arm lists are small (typically ≤ 10).
            var indexed = arms.Select((arm, idx) => (arm, idx)).ToList();
            indexed.Sort((a, b) =>
            {
                // Primary sort: pairwise assignability (A more derived than B → A before B)
                var aToB = HasImplicitConversion(compilation, a.arm.Src, b.arm.Src); // A assignable to B
                var bToA = HasImplicitConversion(compilation, b.arm.Src, a.arm.Src); // B assignable to A
                if (aToB && !bToA)
                {
                    return -1; // A is more derived than B → A first
                }

                if (bToA && !aToB)
                {
                    return 1; // B is more derived than A → B first
                }

                // Neither or both assignable: fall back to class-hierarchy depth, then declaration order.
                var depthDiff = InheritanceDepth(b.arm.Src) - InheritanceDepth(a.arm.Src);
                if (depthDiff != 0)
                {
                    return depthDiff;
                }

                return a.idx - b.idx; // stable: preserve original declaration order
            });
            return indexed.Select(x => x.arm).ToList();
        }

        /// <summary>
        ///     DWARF036: detects mutually-unorderable interface or abstract source arms.
        ///     Two arm source types A and B are "ambiguous" when:
        ///     1. Neither HasImplicitConversion(A,B) nor HasImplicitConversion(B,A) — they are unorderable.
        ///     2. At least one of A or B is an interface or abstract class — meaning a concrete type
        ///     could simultaneously satisfy both arms (e.g. class C : IFoo, IBar).
        ///     Rationale: if both types are concrete (non-abstract classes), a concrete runtime instance
        ///     can match at most ONE arm by TypeKind/IsAbstract rules (its exact runtime type is one class),
        ///     so unrelated concrete-vs-concrete arms are not ambiguous in practice.
        ///     Fires per-pair so multiple ambiguous pairings each produce a separate diagnostic.
        /// </summary>
        private static void DetectAmbiguousInterfaceArms(
            List<(INamedTypeSymbol Src, INamedTypeSymbol Tgt, string ConverterMethod, bool NeedsCtx)> arms,
            Compilation compilation,
            LocationInfo? location,
            List<DiagnosticInfo> diagnostics)
        {
            for (var i = 0; i < arms.Count; i++)
            for (var j = i + 1; j < arms.Count; j++)
            {
                var a = arms[i].Src;
                var b = arms[j].Src;

                // Check orderability: if either is assignable to the other the sort gives a stable order.
                var aToB = HasImplicitConversion(compilation, a, b);
                var bToA = HasImplicitConversion(compilation, b, a);
                if (aToB || bToA)
                {
                    continue; // orderable → not ambiguous
                }

                // Check if at least one is an interface or abstract class.
                // A concrete class (TypeKind=Class, IsAbstract=false) can't be implemented/inherited
                // by another independent type at runtime, so two concrete unrelated classes are safe.
                var aIsAbstractOrInterface = a.TypeKind == TypeKind.Interface || a.IsAbstract;
                var bIsAbstractOrInterface = b.TypeKind == TypeKind.Interface || b.IsAbstract;

                if (!aIsAbstractOrInterface && !bIsAbstractOrInterface)
                {
                    continue; // both concrete → safe
                }

                var aFqn = TypeNames.Identity(a);
                var bFqn = TypeNames.Identity(b);

                diagnostics.Add(new DiagnosticInfo(
                    DiagnosticDescriptors.AmbiguousDerivedType,
                    location,
                    $"[MapDerivedType] source types '{aFqn}' and '{bFqn}' are both interfaces or abstract types that are mutually unorderable (neither inherits from the other); any concrete type implementing both would dispatch ambiguously to whichever arm appears first. Make one a subtype of the other, remove one, or change both to concrete types."));
            }
        }
    }
}
