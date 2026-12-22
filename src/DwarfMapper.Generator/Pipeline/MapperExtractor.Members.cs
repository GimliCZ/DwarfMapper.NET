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
        ///     Whether <paramref name="memberName" /> is declared <c>required</c> anywhere in the target's
        ///     hierarchy. Matched ordinal-ignore-case to line up with the rest of the required-member handling,
        ///     which uses that comparer throughout.
        /// </summary>
        private static bool IsRequiredMember(INamedTypeSymbol targetType, string memberName)
        {
            foreach (var current in TypeAndBasesBelowObject(targetType))
                foreach (var member in current.GetMembers())
                {
                    if (!StringComparer.OrdinalIgnoreCase.Equals(member.Name, memberName))
                    {
                        continue;
                    }

                    switch (member)
                    {
                        case IPropertySymbol { IsRequired: true }:
                        case IFieldSymbol { IsRequired: true }:
                            return true;
                    }
                }

            return false;
        }

        private static List<MemberMap> ResolveMembers(
            ITypeSymbol sourceType,
            INamedTypeSymbol targetType,
            HashSet<string> ignores,
            ResolutionSettings settings,
            LocationInfo? location,
            List<DiagnosticInfo> diagnostics,
            IReadOnlyList<(string Source, string Target, string? Use, bool AllowNull)> explicitMaps,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> allMethods,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> autoCandidates,
            Dictionary<string, SynthesizedMethod> synthesized,
            IReadOnlyList<string> flattenRoots,
            List<string> reinterpretMembers,
            // REQUIRED, like mapValues below, because every caller has one to pass and always did: as optional
            // parameters their `null` defaults were never taken, and each carried a null branch no input reached
            // (ISSUE-044's reason, the other way round — a default nobody uses is a guard nobody tests).
            IReadOnlyCollection<string> mapperReservedConverters,
            HashSet<string>? consumedCtorParams,
            HashSet<string>? requiredMustInitialize,
            NestedMappingRegistry nestedRegistry,
            IReadOnlyList<(string Target, bool IsConstant, TypedConstant Value, string? Use, string? ConstLiteral)> mapValues,
            // REQUIRED for mapValues' reason: every caller passes the mapper's parameterless providers, never null.
            IReadOnlyList<(string Name, ITypeSymbol ReturnType)> valueProviders,
            // SOURCE members the mapper explicitly disowns via [MapIgnoreSource]. Read by exactly one rule:
            // DWARF064, whose message tells the reader to write [MapIgnoreSource("X")] "if the shadow is
            // intentional". Until this was threaded through, that remedy did nothing — the check consulted
            // only whether a same-named source member existed, never whether the mapper had disowned it — so
            // a consumer who followed the message watched the diagnostic survive. Distinct from `ignores`,
            // which is the DESTINATION set. REQUIRED and never null, for mapValues' reason: every caller passes
            // a set (IgnoredSourcesFor or ClassIgnoredSources), empty when nothing is disowned.
            HashSet<string> ignoredSourceMembers,
            IReadOnlyList<(string Name, ITypeSymbol Type)>? extraParams = null,
            IReadOnlyList<(string Target, bool HasNullSub, TypedConstant NullSub, string? When, string? NullSubLiteral, bool KeepDefault)>? mapPropertyExtras = null,
            Dictionary<string, string>? stringFormats = null,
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
            // Destination members a [MapConstructor] FACTORY owns, and which the generator therefore does not
            // assign. Distinct from consumedCtorParams, which those members also appear in: a constructor
            // PARAMETER carries a mapped source value, whereas a factory-excluded member carries whatever the
            // factory chose and drops the source value silently. Only the second is a data-loss hazard, so only
            // the second raises DWARF080. Null when no factory is in force.
            IReadOnlyCollection<string>? factoryExcludedMembers = null,
            // Destination members the caller asked to SHARE with [MapShare], read by TryPlanShare. Optional, and
            // an absent list means "the caller forced nothing" rather than "no share at all": the AUTOMATIC share
            // is a property of the TYPES and needs no directive, exactly as the blit needs no [Reinterpret].
            List<string>? shareMembers = null,
            // Destination members the caller asked to fill densely with [MapDenseEnumKeys], each with its
            // Offset, read by TryPlanDense. Optional, and an absent list means "the caller asked for nothing":
            // unlike the share there is NO automatic path here, because whether a member should BE an inline
            // array is a declaration the consumer writes, not a fact the generator can prove.
            List<(string Member, int Offset)>? denseEnumMembers = null)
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
            if (options.IgnoreObsolete)
            {
                var explicitTargets = new HashSet<string>(StringComparer.Ordinal);
                foreach (var em in explicitMaps) explicitTargets.Add(em.Target);
                foreach (var mv in mapValues) explicitTargets.Add(mv.Target);

                ignores = new HashSet<string>(ignores, IgnoreNameComparer);
                foreach (var name in ObsoleteMemberNames(targetType))
                    if (!explicitTargets.Contains(name))
                    {
                        ignores.Add(name);
                    }
            }

            var extrasByTarget =
                new Dictionary<string, (bool HasNullSub, TypedConstant NullSub, string? When, string? NullSubLiteral, bool KeepDefault)>(
                    StringComparer.Ordinal);
            if (mapPropertyExtras is not null)
            {
                foreach (var e in mapPropertyExtras)
                    extrasByTarget[e.Target] = (e.HasNullSub, e.NullSub, e.When, e.NullSubLiteral, e.KeepDefault);
            }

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
            var flattenInfos = ResolveFlattenInfos(flattenRoots,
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
            // Methods dedicated to one member by [MapProperty(Use = …)] / [MapValue(Use = …)]. They are
            // withheld from signature-based auto-adoption: naming a converter for a specific member says it
            // belongs to that member, not that it is a general-purpose converter for those types. Without
            // this, such a method is silently reused for every member whose types happen to line up.
            // Seeded with the mapper-wide set so a helper dedicated on ANOTHER method is withheld here too,
            // then topped up from this method's own attributes.
            var reservedConverters = new HashSet<string>(mapperReservedConverters, StringComparer.Ordinal);
            foreach (var em in explicitMaps)
                if (em.Use is not null)
                {
                    reservedConverters.Add(em.Use);
                }

            foreach (var mv in mapValues)
                if (mv.Use is not null)
                {
                    reservedConverters.Add(mv.Use);
                }

            // Where THIS call's diagnostics start. `diagnostics` is the mapper CLASS's list and every method on
            // the class appends to it, so the dense post-pass — which reads the list back to avoid reporting a
            // second, vaguer refusal about a member it already refused precisely — must not see another
            // method's entries. A member named on two methods is two independent questions.
            var diagnosticsStart = diagnostics.Count;

            // Validated BEFORE resolution, like its [Reinterpret] and [MapShare] twins: a name matching no
            // writable member, a name already claimed by [MapIgnore] or [MapValue], and two applications naming
            // one member are all refusals that must not wait for a member match that will never happen.
            var denseEnumDirectives = ValidateDenseEnumDirectives(denseEnumMembers ?? [],
                targetType,
                settings,
                ignores,
                mapValues,
                location,
                diagnostics);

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
                explicitMaps,
                allMethods,
                autoCandidates,
                enumPolicy,
                nullStrategy,
                reinterpretMembers,
                new HashSet<string>(shareMembers ?? [], StringComparer.Ordinal),
                denseEnumDirectives,
                consumedCtorParams,
                requiredMustInitialize,
                nestedRegistry,
                mapValues,
                valueProviders,
                extraParams,
                stringFormats,
                requiredMembersAlreadySatisfied,
                factoryExcludedMembers,
                ignoredSourceMembers);
            var lookups = new MemberLookups(comparer,
                flexible,
                writableByName,
                sourceGroups,
                flattenInfos,
                reservedConverters,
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

            // READ-ONLY destinations with a matching source (silent-loss guard).
            // A read-only member satisfied via a constructor parameter is already mapped — no diagnostic.
            foreach (var readOnly in ReadOnlyMembers(targetType, compilation, options.AllowNonPublic)
                         .OrderBy(m => m.Name, StringComparer.Ordinal))
            {
                if (handledTargets.Contains(readOnly.Name) || ignores.Contains(readOnly.Name))
                {
                    continue;
                }

                // Satisfied via ctor param → not a silent loss.
                if (consumedCtorParams is not null && consumedCtorParams.Contains(readOnly.Name))
                {
                    continue;
                }

                // sourceGroups is keyed by NormalizeName under flexible mode (Ordinal comparer), so the lookup must
                // normalize too — every other sourceGroups lookup does (mvTgt, auto-match). Without this the read-only
                // silent-loss guard NEVER fires under flexible, dropping source data into a get-only destination with
                // no diagnostic (a "never silent" violation). Audit R7.
                if (sourceGroups.ContainsKey(flexible ? NormalizeName(readOnly.Name) : readOnly.Name))
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.ReadOnlyDestinationMember,
                        location,
                        readOnly.Name));
                }
            }

            // A [Reinterpret] name that matches no writable destination member is a typo — never silently ignore it.
            // A [Reinterpret] member that is ALSO in [MapIgnore] is a contradiction — report DWARF012.
            if (reinterpretMembers.Count > 0)
            {
                var writableNames =
                    new HashSet<string>(WritableMembers(targetType, compilation, options.AllowNonPublic).Select(m => m.Name),
                        StringComparer.Ordinal);
                foreach (var rm in reinterpretMembers)
                    if (ignores.Contains(rm))
                    {
                        diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.IgnoreExplicitConflict, location, rm,
                            MessageArg2: "[Reinterpret]"));
                    }
                    else if (!writableNames.Contains(rm))
                    {
                        diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.ReinterpretInvalid, location, rm));
                    }
            }

            // The same rule for [MapShare], and for the same reason: a directive naming a member that does not
            // exist is a typo, and a typo that copies silently is exactly the "accepted it, changed nothing, said
            // nothing" shape. Kept beside its [Reinterpret] twin rather than in TryPlanShare, because TryPlanShare
            // is only ever called for a member that WAS matched — a name matching nothing never reaches it.
            if (shareMembers is not null && shareMembers.Count > 0)
            {
                var shareWritable =
                    new HashSet<string>(WritableMembers(targetType, compilation, options.AllowNonPublic).Select(m => m.Name),
                        StringComparer.Ordinal);
                foreach (var sm in shareMembers)
                    if (ignores.Contains(sm))
                    {
                        diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.IgnoreExplicitConflict, location, sm,
                            MessageArg2: "[MapShare]"));
                    }
                    else if (mapValues.Any(v => StringComparer.Ordinal.Equals(v.Target, sm)))
                    {
                        // [MapValue] claims the member before auto-matching ever looks at it, so the share would
                        // never be consulted — and the member IS writable, so the name check below would pass it
                        // in silence. Named here because "the caller wrote a directive that did nothing" is the
                        // failure this id exists for, not merely the mutable-shape one.
                        diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.ShareInvalid,
                            location,
                            $"[MapShare] member '{sm}' is also assigned by [MapValue], which supplies the value " +
                            "outright; there is no source reference left to share — remove one of them",
                            MemberName: sm));
                    }
                    else if (!shareWritable.Contains(sm))
                    {
                        diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.ShareInvalid,
                            location,
                            $"[MapShare] member '{sm}' does not name a writable destination member of " +
                            $"'{targetType.ToDisplayString()}'",
                            MemberName: sm));
                    }
            }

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
            // sources (never null) and required/init-only/read-only targets (cannot be deferred) are left as-is.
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
            var allowNull = AllowNullTargets(explicitMaps);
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
                                                consumedCtorParams?.Contains(m.TargetName) != true)
                         .OrderBy(m => m.TargetName, StringComparer.Ordinal))
                diagnostics.Add(StaleAllowNull(m, location));

            ReportUnguardedFlattenHops(flattenInfos, consumedFlattenRoots, location, diagnostics);

            // A directive that named a real member which resolution never offered it. Last, so that every pass
            // has had its chance to fire the directive before it is reported as having done nothing.
            ReportUnappliedDenseEnumDirectives(denseEnumDirectives, result, location, diagnostics, diagnosticsStart);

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
        ///     Every parameter is mandatory — if any fails, DWARF024 is reported and the method returns false.
        /// </summary>
        private static bool ResolveConstructorArguments(
            IMethodSymbol ctor,
            ITypeSymbol sourceType,
            ResolutionSettings settings,
            LocationInfo? location,
            List<DiagnosticInfo> diagnostics,
            IReadOnlyList<(string Source, string Target, string? Use, bool AllowNull)> explicitMaps,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> allMethods,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> autoCandidates,
            Dictionary<string, SynthesizedMethod> synthesized,
            NestedMappingRegistry nestedRegistry,
            out MemberMap[] ctorArgs,
            out HashSet<string> consumedParams)
        {
            // The settings' values under the names this body has always used (round 31 T08).
            var compilation = settings.Compilation;
            var isPreserve = settings.Options.IsPreserve;
            var allowNonPublic = settings.Options.AllowNonPublic;
            // Constructor parameters are matched case-insensitively by default. C# convention is camelCase
            // parameters (`name`) binding PascalCase source/target members (`Name`) — the dominant record /
            // primary-constructor shape — so case-sensitive binding would fail the most common ctor mapping.
            // The class-level CaseInsensitive flag governs property-to-property matching; ctor binding is always
            // insensitive (a genuine case-only collision still surfaces as DWARF010 AmbiguousMatch below) - which is
            // why the settings' CaseInsensitive is deliberately not read here.
            var comparer = StringComparer.OrdinalIgnoreCase;

            // Build explicit-maps index: target (param) name → source name (exact match).
            var explicitForParams = new Dictionary<string, (string Source, string? Use, bool AllowNull)>(StringComparer.Ordinal);
            foreach (var (srcName, tgtName, use, allowNull) in explicitMaps) explicitForParams[tgtName] = (srcName, use, allowNull);

            // Same reservation rule as ResolveMembers: a converter named for one constructor parameter is
            // not offered up for signature-based auto-adoption by the others.
            var reservedConverters = new HashSet<string>(StringComparer.Ordinal);
            foreach (var em in explicitMaps)
                if (em.Use is not null)
                {
                    reservedConverters.Add(em.Use);
                }

            var readableByName = ReadableMembers(sourceType, compilation, allowNonPublic)
                .GroupBy(m => m.Name, comparer)
                .ToDictionary(g => g.Key, g => g.ToList(), comparer);

            var args = new List<MemberMap>();
            // Case-insensitive set for deduplication (positional record param names can differ in case).
            consumedParams = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var allOk = true;

            foreach (var param in ctor.Parameters)
            {
                // 1. Check for an explicit [MapProperty(src, paramName)] override.
                if (explicitForParams.TryGetValue(param.Name, out var explicitInfo))
                {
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

                    if (TryResolveConversion(settings,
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
                            out var eConvParamType,
                            nestedRegistry,
                            reservedConverters: reservedConverters))
                    {
                        args.Add(new MemberMap(param.Name,
                            explicitInfo.Source,
                            eConv,
                            eNull,
                            eNeedsCtx,
                            SourceMayBeNullRef(srcType),
                            ConverterParamTypeFqn: eConvParamType,
                            LiftTargetFqn: LiftTarget(param.Type),
                            SourceReachesSourceType: isPreserve && sourceType.IsReferenceType && SourceMemberReachesType(srcType, sourceType, compilation, allowNonPublic),
                            // Same raw-assign rule as the member path: a nullable reference bound bare to a
                            // non-nullable parameter is null-forgiven by the emitter and reported as DWARF070
                            // below. It used to be set on members only, so `Alias = s.Alias!` and
                            // `alias: s.Alias` (CS8604, unsuppressible in a .g.cs) came out of ONE method.
                            NullRefIntoNonNullable: IsDirectNullRefAssign(eConv, eNull, srcType, param.Type),
                            ConverterParamIsNonNullableRef: ForgiveNestedNullableArg((eConv, eConvParamType),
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
                            ConverterReturnIsNullableRef: ForgiveConverterNullableReturn((eConv, eConvParamType),
                                param.Type,
                                autoCandidates,
                                allMethods,
                                param.Name,
                                location,
                                diagnostics)));
                        consumedParams.Add(param.Name);
                    }
                    else
                    {
                        allOk = false;
                    }

                    continue;
                }

                // 2. Auto-match by name under the configured comparer.
                if (!readableByName.TryGetValue(param.Name, out var matches) || matches.Count == 0)
                {
                    // No matching source member. If the parameter is OPTIONAL (author-declared default)
                    // or a params array, omit it from the emitted call so C# supplies the default /
                    // empty array. That honors the type author's intent and is not data loss — only a
                    // MANDATORY unmatched parameter breaks completeness (DWARF024).
                    if (param.HasExplicitDefaultValue || param.IsParams)
                    {
                        // Account for it (positional record params also surface as init/get properties;
                        // marking consumed excludes the matching property from the object-initializer AND
                        // from completeness diagnostics) but do NOT add it to args — the emitted call omits
                        // it so C# supplies the declared default / empty params array.
                        consumedParams.Add(param.Name);
                        continue;
                    }

                    diagnostics.Add(new DiagnosticInfo(
                        DiagnosticDescriptors.ConstructorParameterUnmapped,
                        location,
                        param.Name));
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
                        out var convParamType,
                        nestedRegistry))
                {
                    args.Add(new MemberMap(param.Name,
                        srcMember.Name,
                        conv,
                        nullH,
                        needsCtx,
                        SourceMayBeNullRef(srcMember.Type),
                        ConverterParamTypeFqn: convParamType,
                        LiftTargetFqn: LiftTarget(param.Type),
                        SourceReachesSourceType: isPreserve && sourceType.IsReferenceType && SourceMemberReachesType(srcMember.Type, sourceType, compilation, allowNonPublic),
                        NullRefIntoNonNullable: IsDirectNullRefAssign(conv, nullH, srcMember.Type, param.Type),
                        ConverterParamIsNonNullableRef: ForgiveNestedNullableArg((conv, convParamType),
                            srcMember.Type,
                            param.Type,
                            autoCandidates,
                            allMethods,
                            srcMember.Name,
                            location,
                            diagnostics),
                        ConverterReturnIsNullableRef: ForgiveConverterNullableReturn((conv, convParamType),
                            param.Type,
                            autoCandidates,
                            allMethods,
                            param.Name,
                            location,
                            diagnostics)));
                    consumedParams.Add(param.Name);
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

            ctorArgs = args.ToArray();
            return allOk;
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
                reason = GeneratedNames.IsAnySynthesized(converter)
                    ? "its value goes through a generated conversion, which handles a null value itself - a DWARF070 " +
                      "that remains is about a null INSIDE it (an element or a value), which a statement about the " +
                      "member does not reach"
                    : m.ConverterParamIsNonNullableRef
                        ? $"its value goes through '{converter}', whose parameter is what refuses the null - the DWARF070 " +
                          $"that remains is about that parameter: declare it nullable if '{converter}' can take a null"
                        : $"its value goes through '{converter}', which decides what a null becomes";
            }
            else
            {
                reason = m.SourceIsNullableRef ? "its destination accepts null" : "its source is not a nullable reference";
            }

            return IntentMatchesNothing(m.TargetName, reason, location);
        }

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

        /// <summary>
        ///     Synthesizes the source code for a Preserve-mode dispatch wrapper that accepts a shared
        ///     <c>DwarfRefContext</c> and threads it to arm converters.
        ///     The wrapper does the identity-map TryGetReference/SetReferenceAs dance around the dispatch switch
        ///     so that when a container helper (e.g. <c>__DwarfMap_Obj_Container_*</c>) calls the wrapper
        ///     twice with the SAME source reference, the second call returns the already-mapped target — i.e.
        ///     <c>Assert.Same</c> topology fidelity under <c>ReferenceHandling = Preserve</c>.
        ///     Pattern (for src=PsvAnimal, tgt=PsvAnimalDto):
        ///     <code>
        ///   private PsvAnimalDto __DwarfMap_Disp_...(PsvAnimal a, DwarfRefContext ctx, int depth)
        ///   {
        ///       if (a is null) return null!;
        ///       if (ctx.TryGetReference&lt;PsvAnimalDto&gt;(a, out var __dwarf_cached)) return __dwarf_cached;
        ///       if (depth >= ctx.MaxDepth) throw new DwarfMappingDepthException(...);
        ///       var __dwarf_t = a switch { PsvDog __s => __DwarfMap_Obj_PsvDog_PsvDogDto_*(ctx,depth+1), ... };
        ///       ctx.SetReferenceAs&lt;PsvAnimalDto&gt;(a, __dwarf_t);
        ///       return __dwarf_t;
        ///   }
        /// </code>
        /// </summary>
        private static string BuildDispatchWrapperCode(MapMethodModel dispatchMethod, string wrapperName)
        {
            var sb = new StringBuilder();
            var p = dispatchMethod.EmitParameterName;
            var src = dispatchMethod.EmitParameterType;
            var tgt = dispatchMethod.EmitReturnType;
            var arms = dispatchMethod.DerivedTypeArms;

            sb.Append("    private ").Append(tgt).Append(' ').Append(wrapperName)
                .Append('(').Append(src).Append(' ').Append(p)
                .AppendLine(", global::DwarfMapper.DwarfRefContext ctx, int depth)");
            sb.AppendLine("    {");

            // Round 35 T23: a union is a VALUE. There is no identity of its own to keep - its case values keep theirs, in
            // the helpers the arms call - so a union dispatch's wrapper only threads the context into its arms.
            var isUnion = dispatchMethod.UnionEmpty != UnionEmptyArm.NotUnion;
            if (dispatchMethod.ParameterIsReferenceType && !isUnion)
            {
                sb.Append("        if (").Append(p).AppendLine(" is null) return null!;");
            }

            if (!isUnion)
            {
                // Asks for the dispatch's base target type; the derived target an arm registered is assignable to it.
                sb.Append("        if (ctx.TryGetReference<").Append(tgt).Append(">(").Append(p)
                    .AppendLine(", out var __dwarf_cached)) return __dwarf_cached;");
            }

            sb.AppendLine("        if (depth >= ctx.MaxDepth)");
            sb.AppendLine("            throw new global::DwarfMapper.DwarfMappingDepthException(ctx.MaxDepth, depth);");
            sb.Append(isUnion ? "        return " : "        var __dwarf_t = ").Append(p).AppendLine(" switch");
            sb.AppendLine("        {");
            foreach (var arm in arms)
            {
                sb.Append("            ").Append(arm.SrcFqn).Append(" __s => ");
                MapEmitter.AppendArmValue(sb, arm, "ctx", "depth + 1");
                sb.AppendLine(",");
            }

            // The public dispatch method's own tail: its wildcard throw, or a union's empty arm.
            MapEmitter.AppendDispatchTail(sb, "            ", dispatchMethod, p);
            sb.AppendLine("        };");
            if (!isUnion)
            {
                sb.Append("        ctx.SetReferenceAs<").Append(tgt).Append(">(").Append(p).AppendLine(", __dwarf_t);");
                sb.AppendLine("        return __dwarf_t;");
            }

            sb.AppendLine("    }");
            return sb.ToString();
        }
    }
}
