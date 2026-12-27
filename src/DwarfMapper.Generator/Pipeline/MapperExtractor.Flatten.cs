// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text;
using DwarfMapper.Generator.Core;
using DwarfMapper.Generator.Diagnostics;
using DwarfMapper.Generator.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace DwarfMapper.Generator.Pipeline
{
    internal static partial class MapperExtractor
    {
        /// <summary>
        ///     Resolves every <c>[Flatten("Root")]</c> directive to the root member and the leaves it pulls up,
        ///     reporting <c>DWARF016</c> for a root that names nothing, names a scalar, or has no readable members.
        ///     <para>
        ///         Shared by the runtime resolver (<c>ResolveMembers</c>) and the projection resolver
        ///         (<c>ResolveProjectionMembers</c>). It was inline in the first of those and the second had no copy
        ///         at all, which is exactly the divergence recorded as <c>D10</c>: the directive resolved at
        ///         create-map and update-into and was discarded without a word at projection. One walk rather than
        ///         two, so a root the runtime path refuses cannot be silently accepted by the other.
        ///     </para>
        /// </summary>
        /// <param name="flattenRoots">
        ///     The root names, already read through <see cref="ReadFlattenRoots" /> — which drops an absent or
        ///     non-string argument, so a malformed directive reaches neither the model nor a message.
        /// </param>
        /// <param name="sourceType">The mapping's source type, whose members the roots name.</param>
        /// <param name="comparer">The mapper's member-name comparer, so <c>CaseInsensitive</c> reaches roots too.</param>
        /// <param name="allowNonPublic">
        ///     Whether non-public members are readable. Deliberately a parameter: the projection resolver passes
        ///     <c>ProjectionPublicOnly</c> because an expression tree cannot read a non-public member, and inheriting
        ///     the mapper's value here would resolve a leaf the provider cannot translate.
        /// </param>
        /// <param name="warnNullableHop">
        ///     Whether a nullable-reference root is ELIGIBLE for <c>DWARF044</c>. True for the runtime path, where
        ///     the emitted <c>src.Root.Leaf</c> throws on a null root; FALSE for projection, where the provider
        ///     translates the path to a join that yields null — the same choice the dotted <c>[MapProperty]</c>
        ///     source path already makes at that endpoint, and stating it as a parameter keeps the two from
        ///     drifting apart. Eligibility is not the report: see <c>NullableHop</c> on the returned tuple.
        /// </param>
        /// <param name="location">Where to report.</param>
        /// <param name="diagnostics">The collector.</param>
        /// <returns>
        ///     One entry per resolved root: its name, its readable leaves, and whether a leaf actually pulled up
        ///     from it would dereference a nullable reference —
        ///     <b>the caller reports <c>DWARF044</c>, and only for
        ///         a root some destination member really consumed</b>
        ///     (B26, round 22 W2). This walk used to report it
        ///     the moment the root resolved, so a <c>[Flatten]</c> whose leaves landed nowhere still warned that
        ///     "a null value throws at runtime when its flattened members are read" — about members nobody reads.
        ///     Harmless as advice, corrosive as evidence: it is exactly what made <c>D10</c> read <c>Refused</c> at
        ///     CreateMap and UpdateInto for four rounds while the emitted output was byte-identical, letting the
        ///     finding claim the directive was honoured there. A diagnostic that fires on a directive with no
        ///     effect is a cell that looks measured and is not.
        /// </returns>
        /// <param name="compilation">The compilation the root's member walk runs against.</param>
        private static List<(string Root, IReadOnlyList<(string Name, ITypeSymbol Type)> Leaves, bool NullableHop)>
            ResolveFlattenInfos(
                IReadOnlyList<string> flattenRoots,
                ITypeSymbol sourceType,
                StringComparer comparer,
                Compilation compilation,
                bool allowNonPublic,
                bool warnNullableHop,
                LocationInfo? location,
                List<DiagnosticInfo> diagnostics)
        {
            var flattenInfos =
                new List<(string Root, IReadOnlyList<(string Name, ITypeSymbol Type)> Leaves, bool NullableHop)>();
            foreach (var root in flattenRoots)
            {
                var match = ReadableMembers(sourceType, compilation, allowNonPublic)
                    .Where(m => comparer.Equals(m.Name, root))
                    .Select(m => ((string Name, ITypeSymbol Type)?)m)
                    .FirstOrDefault();
                if (match is null)
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.FlattenRootInvalid, location, root));
                    continue;
                }

                var rootType = match.Value.Type;
                // Scalars (string, primitives, enums) are not flattenable roots — flattening their
                // BCL members (e.g. string.Length) is never intended and must not happen silently.
                if (rootType.SpecialType != SpecialType.None || rootType.TypeKind == TypeKind.Enum)
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.FlattenRootInvalid, location, root));
                    continue;
                }

                var leaves = ReadableMembers(rootType, compilation, allowNonPublic).ToList();
                if (leaves.Count == 0)
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.FlattenRootInvalid, location, root));
                    continue;
                }

                // A [Flatten] over a nullable-reference root emits unguarded `src.Root.Leaf` accesses that NRE
                // at runtime if the root is null. The dotted [MapProperty] path warns DWARF044 for the same
                // hazard; the [Flatten] path must be consistent (loud, never silent) — but only once an access
                // actually exists to be unguarded. The verdict is carried out; the report is the caller's
                // (ReportUnguardedFlattenHops), which knows which roots a destination member consumed.
                flattenInfos.Add((match.Value.Name, leaves, warnNullableHop && SourceMayBeNullRef(rootType)));
            }

            return flattenInfos;
        }

        /// <summary>
        ///     Reports <c>DWARF044</c> for every <c>[Flatten]</c> root that is a nullable reference AND that some
        ///     destination member actually pulled a leaf up from — the unguarded <c>src.Root.Leaf</c> the warning
        ///     is about (B26, round 22 W2).
        ///     <para>
        ///         Deliberately a separate step, called once at the end of the resolver's walk, for the reason
        ///         <c>DWARF070</c> is: the answer is only knowable after every pass has had its chance to consume —
        ///         or refuse — a leaf. Reporting it at resolution time made the warning fire on a directive with no
        ///         effect, which is a cell that looks measured and is not.
        ///     </para>
        ///     <para>
        ///         Ordered by root name so generator output stays deterministic, and reported once per root even
        ///         when several destination members read leaves from it: the hazard is the one null dereference,
        ///         not one per member.
        ///     </para>
        /// </summary>
        private static void ReportUnguardedFlattenHops(
            List<(string Root, IReadOnlyList<(string Name, ITypeSymbol Type)> Leaves, bool NullableHop)> flattenInfos,
            HashSet<string> consumedRoots,
            LocationInfo? location,
            List<DiagnosticInfo> diagnostics)
        {
            foreach (var fi in flattenInfos
                         .Where(fi => fi.NullableHop && consumedRoots.Contains(fi.Root))
                         .OrderBy(fi => fi.Root, StringComparer.Ordinal))
                diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.PathNullableHop,
                    location,
                    $"[Flatten] source '{fi.Root}' is a nullable reference; a null value throws at runtime when its flattened members are read"));
        }

        /// <summary>
        ///     The extractor's name for <see cref="MemberFacts.TryResolvePath" />. The walk itself is shared because
        ///     <c>ConstructorSelector</c> has to answer the same question when it scores which parameters have a
        ///     source, and a second copy is how the two came to disagree (R18-31).
        /// </summary>
        private static bool TryResolveSourcePath(
            ITypeSymbol root,
            string dottedPath,
            Compilation compilation,
            bool allowNonPublic,
            [NotNullWhen(true)] out ITypeSymbol? leafType,
            out bool nullableHop,
            out string badSegment)
        {
            return MemberFacts.TryResolvePath(root,
                dottedPath,
                compilation,
                allowNonPublic,
                out leafType,
                out nullableHop,
                out badSegment);
        }

        /// <summary>
        ///     Resolves an unflatten target path (single level, e.g. <c>"Address.City"</c>): the intermediate root
        ///     must be a writable destination member whose type is a class with a public parameterless constructor;
        ///     the leaf must be a writable member of that type. On success appends a <see cref="MemberMap" /> whose
        ///     <see cref="MemberMap.UnflattenIntermediateFqn" /> drives post-construction instantiation, and marks
        ///     the root handled (suppressing DWARF001 and blocking auto-match). Emits DWARF045 (invalid path /
        ///     non-constructible intermediate / deeper-than-one-level) or DWARF046 (root already mapped directly). A root that
        ///     is mapped after the path is judged there, and one that a constructor sets by the caller (<c>PathIntoTheSource</c>).
        /// </summary>
        private static void ResolveUnflattenTarget(
            ITypeSymbol sourceType,
            string srcName,
            string tgtName,
            string? useMethod,
            ResolutionSettings settings,
            LocationInfo? location,
            List<DiagnosticInfo> diagnostics,
            HashSet<string> handledTargets,
            HashSet<string> unflattenRoots,
            Dictionary<string, ITypeSymbol> writableByName,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> allMethods,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> autoCandidates,
            Dictionary<string, SynthesizedMethod> synthesized,
            NestedMappingRegistry nestedRegistry,
            List<MemberMap> result)
        {
            // The settings' values under the names this body has always used (round 31 T08).
            var compilation = settings.Compilation;
            var allowNonPublic = settings.Options.AllowNonPublic;
            // Resolve the source (simple or dotted) to its leaf type.
            ITypeSymbol? uSrc;
            if (srcName.IndexOf('.') >= 0)
            {
                if (!TryResolveSourcePath(sourceType,
                        srcName,
                        compilation,
                        allowNonPublic,
                        out uSrc,
                        out _,
                        out var uBad))
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.PathSegmentNotFound,
                        location,
                        $"[MapProperty] source path '{srcName}' has no member '{uBad}'"));
                    return;
                }
            }
            else
            {
                uSrc = ReadableMembers(sourceType, compilation, allowNonPublic)
                    .Where(m => StringComparer.Ordinal.Equals(m.Name, srcName))
                    .Select(m => (ITypeSymbol?)m.Type)
                    .FirstOrDefault();
                if (uSrc is null)
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.MapPropertyUnknownSource, location, srcName));
                    return;
                }
            }

            var segs = tgtName.Split('.');
            if (segs.Length != 2)
            {
                diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.UnflattenInvalid,
                    location,
                    $"unflatten target '{tgtName}' must have exactly one intermediate (e.g. \"Address.City\"); deeper paths are not yet supported"));
                return;
            }

            var rootName = segs[0];
            var leafName = segs[1];

            // Conflict only when the root is mapped DIRECTLY; a prior unflatten leaf into the same root is fine.
            if (handledTargets.Contains(rootName) && !unflattenRoots.Contains(rootName))
            {
                diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.UnflattenConflict,
                    location,
                    $"unflatten target '{tgtName}' conflicts with a direct mapping of intermediate '{rootName}'"));
                return;
            }

            if (!writableByName.TryGetValue(rootName, out var rootType))
            {
                diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.UnflattenInvalid,
                    location,
                    $"unflatten intermediate '{rootName}' is not a writable destination member"));
                return;
            }

            if (rootType is not INamedTypeSymbol rootNamed ||
                !rootType.IsReferenceType ||
                rootType.TypeKind != TypeKind.Class ||
                // InstanceConstructors never holds the static constructor, so no IsStatic test is needed here.
                !rootNamed.InstanceConstructors.Any(c =>
                    c.DeclaredAccessibility == Accessibility.Public && c.Parameters.Length == 0))
            {
                diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.UnflattenInvalid,
                    location,
                    $"unflatten intermediate '{rootName}' (type '{rootType.ToDisplayString()}') must be a class with a public parameterless constructor"));
                return;
            }

            var leafType = WritableMembers(rootType, compilation, allowNonPublic)
                .Where(m => StringComparer.Ordinal.Equals(m.Name, leafName))
                .Select(m => (ITypeSymbol?)m.Type)
                .FirstOrDefault();
            if (leafType is null)
            {
                diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.UnflattenInvalid,
                    location,
                    $"unflatten intermediate '{rootName}' (type '{rootType.ToDisplayString()}') has no writable member '{leafName}'"));
                return;
            }

            if (TryResolveConversion(settings,
                    uSrc,
                    leafType,
                    useMethod,
                    allMethods,
                    autoCandidates,
                    synthesized,
                    location,
                    tgtName,
                    diagnostics,
                    out var uConv,
                    out var uNullH,
                    out var uNeedsCtx,
                    out var uConvParameter,
                    nestedRegistry))
            {
                var rootFqn = TypeNames.Identity(rootType);
                result.Add(new MemberMap(tgtName,
                    srcName,
                    uConv,
                    uNullH,
                    uNeedsCtx,
                    SourceMayBeNullRef(uSrc),
                    UnflattenIntermediateFqn: rootFqn,
                    // The call-graph edge's overload disambiguator, as on every other member site: without it a leaf
                    // converted by an overloaded `Map` that IS the caller fanned out to every overload but the caller,
                    // so the cycle through the leaf was invisible and got no depth guard.
                    ConverterParameter: uConvParameter,
                    LiftTargetFqn: LiftTarget(leafType),
                    // The three null questions of every other member edge: an assignment as it is, the converter's
                    // argument and its result (round 29 T2.9 brought the last; the first two were left unasked until
                    // round 37, CS8601/CS8604 in the generated file and no report).
                    NullRefIntoNonNullable: IsDirectNullRefAssign(uConv, uNullH, uSrc, leafType),
                    ConverterReturnIsNullableRef: ForgiveConverterNullableReturn((uConv, uConvParameter),
                        leafType,
                        autoCandidates,
                        allMethods,
                        tgtName,
                        location,
                        diagnostics),
                    ConverterParamIsNonNullableRef: ForgiveNestedNullableArg((uConv, uConvParameter),
                        uSrc,
                        leafType,
                        autoCandidates,
                        allMethods,
                        srcName,
                        location,
                        diagnostics)));
                handledTargets.Add(rootName);
                unflattenRoots.Add(rootName);
            }
        }

        /// <summary>
        ///     Where a directive for the member <paramref name="into" /> is written when paths lead into it: where they are. On the method, it would
        ///     take the member from the class, and the paths of the class with it.
        /// </summary>
        private static DirectiveHome HomeOfThePathsInto(MemberRequest req, string into)
        {
            return req.Home with
            {
                IsTheMethod = req.Map is { } map && ReadExplicitMaps(map.GetAttributes()).Exists(written => written.Target.StartsWith(into + ".", StringComparison.Ordinal))
            };
        }

        /// <summary>
        ///     DWARF124 for the member <paramref name="into" /> that paths lead into, when the source has one of its name that would have been mapped
        ///     to it without them: the rest of that one goes nowhere. <see langword="null" /> when it is mapped as well, or no rest is left.
        /// </summary>
        private static DiagnosticInfo? RestThatIsNotMapped(MemberRequest req, MemberLookups lookups, string into)
        {
            var root = (INamedTypeSymbol)lookups.WritableByName[into];
            if (ShadowedSourceMember(req, lookups, into) is not { } source ||
                req.ConsumedCtorParams?.Contains(into) == true ||
                req.ExplicitMaps.Any(map => StringComparer.Ordinal.Equals(map.Target, into)) ||
                WritableMembers(root, req.Compilation, req.Options.AllowNonPublic)
                    .All(member => req.ExplicitMaps.Any(map => StringComparer.Ordinal.Equals(map.Target, into + "." + member.Name))))
            {
                return null;
            }

            var type = Unwrapped(lookups.SourceGroups[SourceGroupKey(lookups, into)].First(member => StringComparer.Ordinal.Equals(member.Name, source)).Type);
            var isItself = HasImplicitConversion(req.Compilation, type, root);
            var isMappedByMembers = !isItself && req.Options.AutoNest && IsMappableObjectPair(req.Compilation, type, root);
            if (!isItself &&
                !isMappedByMembers &&
                req.Compilation.ClassifyConversion(type, root) is not { IsUserDefined: true } &&
                !req.AllMethods.Concat(req.AutoCandidates).Any(method => HasImplicitConversion(req.Compilation, type, method.ParamType) && HasImplicitConversion(req.Compilation, method.ReturnType, root)))
            {
                return null;
            }

            // A path from the one member into the other renames a member inside. There is a directive for that, and the rest goes by its names with it.
            var home = HomeOfThePathsInto(req, into);
            var paths = req.ExplicitMaps.Where(map => map.Target.StartsWith(into + ".", StringComparison.Ordinal)).ToList();
            var inside = new DirectiveHome(type, root, false);
            var wayOut = isMappedByMembers && paths.All(map => map.Use is null && map.Source.StartsWith(source + ".", StringComparison.Ordinal))
                ? "To rename a member inside, write " +
                  string.Join(" ", paths.Select(map => inside.MapFrom(map.Source.Substring(source.Length + 1), map.Target.Substring(into.Length + 1)).Shown)) +
                  " on the mapper class instead of the path, "
                : $"Map it as well, behind the path, with {(isItself ? home.Convert(source, into) : home.MapFrom(source, into).Shown)}, ";
            return new DiagnosticInfo(DiagnosticDescriptors.RestOfTheObjectNotMapped,
                req.Location,
                $"'{into}' gets what a path gives it and nothing else: the rest of the source's '{source}' is not mapped. {wayOut}" +
                $"or say that the path alone is meant with [MapIgnoreSource(\"{source}\")]{home.Place}");
        }

        /// <summary>
        ///     Why a <paramref name="path" /> is not written into the object that the map finds in the member it leads into, which is a
        ///     <paramref name="root" />, or <see langword="null" /> when it is.
        /// </summary>
        /// <remarks>
        ///     Round 37. M-57 (DWARF045): C# lets one of the members be set only while its object is built, and the generated file did not compile.
        ///     M-58 (DWARF046): a constructor sets the member, and was given the source's own object.
        /// </remarks>
        private static DiagnosticInfo? WhyNotWrittenInto(MemberRequest req, (string Source, string Target) path, INamedTypeSymbol root)
        {
            var into = path.Target.Substring(0, path.Target.IndexOf('.'));
            var leaf = path.Target.Substring(into.Length + 1);
            var home = HomeOfThePathsInto(req, into);

            if (IsInitOnly(req, req.TargetType, into))
            {
                return TooLate(into, "init-only",
                    req.BuiltByFactory ? "the factory builds it, so set the member there, and leave the path out"
                    : req.ConsumedCtorParams is null ? "an update builds none, so leave the path out"
                    : GivenWhole());
            }

            // A required member has its value where a directive behind the path gives it one.
            if (!req.BuiltByFactory && WhyOnlyInitialized(req, into) is not null && !req.ExplicitMaps.Any(map => StringComparer.Ordinal.Equals(map.Target, into)))
            {
                return TooLate(into, "required", GivenWhole());
            }

            if (IsInitOnly(req, root, leaf))
            {
                return TooLate(leaf, "init-only", GivenWhole());
            }

            // Where the member holds no object the path makes one, and `new` sets nothing.
            if (!IsMadeWithItsRequiredMembers(root, req.NestedRegistry.Place) &&
                MemberFacts.Named(root, req.Compilation, req.Options.AllowNonPublic)
                    .Where(member => IsRequiredMember(root, member.Name))
                    .Select(member => member.Name)
                    .OrderBy(name => name, StringComparer.Ordinal)
                    .FirstOrDefault() is { } required)
            {
                return TooLate(required, "required", GivenWhole());
            }

            return req.OfTheSource.FirstOrDefault(o => StringComparer.Ordinal.Equals(o.Member, into)) is not { } own ? null
                : own.ByName ? PathIntoTheSource(path.Target, own, home, req.Location)
                : PathIntoTheSource(path.Target, into, req.Location);

            string GivenWhole()
            {
                return $"map '{into}' whole instead, with a converter that makes it: {home.Convert(path.Source, into)}{home.Place}";
            }

            DiagnosticInfo TooLate(string member, string how, string wayOut)
            {
                return new DiagnosticInfo(DiagnosticDescriptors.UnflattenInvalid,
                    req.Location,
                    $"unflatten target '{path.Target}' is written into an object that is there, and '{member}' can be set only while its object is built " +
                    $"(it is {how}); {wayOut}");
            }
        }

        /// <summary>
        ///     DWARF046 as a warning for the member <paramref name="into" /> that paths lead into, when an object of the source can be in it and the
        ///     map cannot see that: a factory puts there what it likes, and so does a constructor with what it is given for a parameter that no
        ///     member goes by.
        /// </summary>
        private static IEnumerable<DiagnosticInfo> CouldBeWrittenIntoTheSource(MemberRequest req, MemberLookups lookups, string into)
        {
            // Mapped whole behind the path, the member has another object by the time the path is written.
            if (req.ExplicitMaps.Any(map => StringComparer.Ordinal.Equals(map.Target, into)))
            {
                yield break;
            }

            var root = lookups.WritableByName[into];
            var said = $"the paths into '{into}' are written into the object that the ";
            var objects = string.Join("' or '", MemberFacts.Readable(req.SourceType, req.Compilation, req.Options.AllowNonPublic)
                .Where(member => HasImplicitConversion(req.Compilation, member.Type, root))
                .Select(member => member.Name));
            if (req.BuiltByFactory && objects.Length > 0)
            {
                yield return MightWrite($"{said}factory puts there, and that could be the source's own '{objects}'; set in the factory what they are for, and leave them out");
            }

            foreach (var given in req.OfTheSource.Where(given => given.Member is null && HasImplicitConversion(req.Compilation, given.Type, root)))
            {
                var home = HomeOfThePathsInto(req, into);
                yield return MightWrite($"{said}constructor puts there, and the source's own '{given.Source}' is what it takes for its parameter '{given.Parameter}'; " +
                                        $"give it an object of its own with a converter: {home.Convert(given.Source, given.Parameter)}{home.Place}");
            }

            DiagnosticInfo MightWrite(string message)
            {
                return new DiagnosticInfo(DiagnosticDescriptors.UnflattenConflict, req.Location, message, DiagnosticSeverity.Warning);
            }
        }

        /// <summary>
        ///     A path into a member that is assigned the source's own object (DWARF046): what the path writes would be written into the
        ///     source. Into an object that the map makes for the member it is followed.
        /// </summary>
        private static DiagnosticInfo PathIntoTheSource(string path, string member, LocationInfo? location)
        {
            return new DiagnosticInfo(DiagnosticDescriptors.UnflattenConflict,
                location,
                $"unflatten target '{path}' would write into the source, whose own object is assigned to '{member}'; keep one of the two, " +
                $"or give '{member}' an object of its own with a converter (Use)");
        }

        /// <summary>The same where no directive gives the object to the constructor, so that the one to write is the way out.</summary>
        private static DiagnosticInfo PathIntoTheSource(string path, HandedOver taken, DirectiveHome home, LocationInfo? location)
        {
            return new DiagnosticInfo(DiagnosticDescriptors.UnflattenConflict,
                location,
                $"unflatten target '{path}' would write into the source, whose own object the constructor's parameter '{taken.Parameter}' takes; " +
                $"give it an object of its own with a converter: {home.Convert(taken.Source, taken.Parameter)}{home.Place}");
        }

        /// <summary>
        ///     Reads the optional <c>NullSubstitute</c> / <c>When</c> named arguments of <c>[MapProperty]</c>
        ///     (Phase 8), keyed by destination target. Separate from <see cref="ReadExplicitMaps" /> so the shared
        ///     (Source, Target, Use) tuple — also consumed by constructor-argument resolution — is unchanged.
        /// </summary>
        private static List<(string Target, bool HasNullSub, TypedConstant NullSub, string? When, string? NullSubLiteral, bool KeepDefault)>
            ReadMapPropertyExtras(ImmutableArray<AttributeData> attributes)
        {
            var result = new List<(string, bool, TypedConstant, string?, string?, bool)>();
            foreach (var attr in attributes)
            {
                if (!KnownNames.IsAttributeClass(attr.AttributeClass, KnownNames.MapPropertyFqn) || attr.ConstructorArguments.Length < 2 || attr.ConstructorArguments[1].Value is not string target)
                {
                    continue;
                }

                var hasNullSub = false;
                TypedConstant nullSub = default;
                string? when = null;
                var keepDefault = false;
                foreach (var na in attr.NamedArguments)
                    if (na.Key == "NullSubstitute")
                    {
                        hasNullSub = true;
                        nullSub = na.Value;
                    }
                    else if (na.Key == "When" && na.Value.Value is string w)
                    {
                        when = w;
                    }
                    else if (na.Key == "KeepDefault" && na.Value.Value is true)
                    {
                        keepDefault = true;
                    }

                // KeepDefault alone is kept too: a statement with no When beside it accepts nothing, and the member
                // pass can only report that if the entry reaches it.
                if (hasNullSub || when is not null || keepDefault)
                {
                    result.Add((target, hasNullSub, nullSub, when, null, keepDefault));
                }
            }

            return result;
        }

        /// <summary>
        ///     Applies <c>[MapCollectionKey]</c> to the update-into member list: converts a matched
        ///     <c>List&lt;T&gt;</c> member from whole-collection replacement into a key-based in-place upsert.
        ///     v1 scope — <c>List&lt;T&gt;</c> with the SAME element type on both sides and a readable key member;
        ///     anything else is refused with DWARF074 rather than silently ignored.
        /// </summary>
        private static void ApplyCollectionKeyUpserts(
            IMethodSymbol method,
            ITypeSymbol srcType,
            INamedTypeSymbol tgtType,
            Compilation compilation,
            bool allowNonPublic,
            LocationInfo? location,
            List<DiagnosticInfo> diagnostics,
            List<MemberMap> members)
        {
            // Read through ReadCollectionKeys, which is also what the endpoints that DISCARD this directive
            // report through — so a refusal names exactly the applications this apply path would have acted on.
            foreach (var (collectionMember, keyMember) in ReadCollectionKeys(method))
            {
                // The RAW name, not EmitTargetName: `collectionMember` is the string the consumer wrote in the
                // attribute, so it is `event` and never `@event`. Matching the escaped form made
                // [MapCollectionKey("event", …)] report DWARF074 "is not a mapped destination member" against a
                // member that plainly was one — the mirror image of the emission defect, an escape leaking into
                // a COMPARISON, and reachable only for a keyword-named member (every other name is identity).
                var idx = members.FindIndex(m => StringComparer.Ordinal.Equals(m.TargetName, collectionMember));
                if (idx < 0)
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.CollectionKeyInvalid,
                        location,
                        $"[MapCollectionKey] target '{collectionMember}' is not a mapped destination member of this update-into method"));
                    continue;
                }

                var tgtMemberType = MemberTypeByName(tgtType, collectionMember);
                var srcMemberType = MemberTypeByName(srcType, members[idx].SourceName);

                if (!IsListOfT(tgtMemberType, out var tgtElem) || !IsListOfT(srcMemberType, out var srcElem))
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.CollectionKeyInvalid,
                        location,
                        $"[MapCollectionKey] member '{collectionMember}' must be a List<T> on both source and destination (v1)"));
                    continue;
                }

                if (!SymbolEqualityComparer.Default.Equals(srcElem, tgtElem))
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.CollectionKeyInvalid,
                        location,
                        $"[MapCollectionKey] member '{collectionMember}' requires the same element type on source and destination (v1); got '{srcElem.ToDisplayString()}' and '{tgtElem.ToDisplayString()}'"));
                    continue;
                }

                var keyType = ReadableMembers(tgtElem, compilation, allowNonPublic)
                    .Where(m => StringComparer.Ordinal.Equals(m.Name, keyMember))
                    .Select(m => (ITypeSymbol?)m.Type)
                    .FirstOrDefault();
                if (keyType is null)
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.CollectionKeyInvalid,
                        location,
                        $"[MapCollectionKey] key '{keyMember}' is not a readable member of element type '{tgtElem.ToDisplayString()}'"));
                    continue;
                }

                members[idx] = members[idx] with
                {
                    UpsertKeyMember = keyMember,
                    UpsertKeyTypeFqn = TypeNames.Identity(keyType)
                };
            }
        }

        private static ITypeSymbol? MemberTypeByName(ITypeSymbol type, string name)
        {
            foreach (var t in MemberFacts.TypeAndBasesBelowObject(type))
            foreach (var m in t.GetMembers(name))
                switch (m)
                {
                    case IPropertySymbol p: return p.Type;

                    case IFieldSymbol f: return f.Type;
                }

            return null;
        }

        private static bool IsListOfT(ITypeSymbol? type, [NotNullWhen(true)] out ITypeSymbol? element)
        {
            if (type is INamedTypeSymbol { Name: "List", TypeArguments.Length: 1 } nt && KnownNames.IsNamespace(nt.ContainingNamespace, "System.Collections.Generic"))
            {
                element = nt.TypeArguments[0];
                return true;
            }

            element = null;
            return false;
        }

        /// <summary>
        ///     Reads <c>[MapProperty("src", "tgt", StringFormat = "…")]</c> named arguments into a
        ///     target-name → format-string map. Kept separate from <see cref="ReadMapPropertyExtras" /> because a
        ///     StringFormat can appear with no NullSubstitute/When, which that reader would drop.
        /// </summary>
        private static Dictionary<string, string> ReadStringFormats(ImmutableArray<AttributeData> attributes)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var attr in attributes)
            {
                if (!KnownNames.IsAttributeClass(attr.AttributeClass, KnownNames.MapPropertyFqn) || attr.ConstructorArguments.Length < 2 || attr.ConstructorArguments[1].Value is not string target)
                {
                    continue;
                }

                foreach (var na in attr.NamedArguments)
                    if (na.Key == "StringFormat" && na.Value.Value is string fmt)
                    {
                        result[target] = fmt;
                    }
            }

            return result;
        }

        private static bool HasReverseMap(IMethodSymbol m)
        {
            return m.GetAttributes().Any(a => KnownNames.IsAttributeClass(a.AttributeClass, KnownNames.ReverseMapFqn));
        }

        /// <summary>
        ///     If <paramref name="method" /> is the inverse of some forward <c>[ReverseMap]</c> method
        ///     (forward source == this target, forward target == this source), returns the inverted simple renames
        ///     (<c>A→B</c> ⇒ <c>B→A</c>) to inherit. Forward renames that cannot be auto-inverted — a <c>Use=</c>
        ///     converter, a dotted path, or a <c>NullSubstitute</c>/<c>When</c> — are reported as DWARF051 and
        ///     skipped (declare those reverse renames explicitly). Which of them the method follows is settled with everything else that is
        ///     said of its pair (<see cref="WithThoseOfTheClass" />).
        /// </summary>
        private static List<(string Source, string Target, string? Use, bool AllowNull)> CollectReverseRenames(
            INamedTypeSymbol classSymbol,
            IMethodSymbol method,
            ITypeSymbol sourceType,
            ITypeSymbol targetType,
            List<DiagnosticInfo> diagnostics,
            LocationInfo? location)
        {
            var added = new List<(string Source, string Target, string? Use, bool AllowNull)>();
            IMethodSymbol? forward = null;
            foreach (var f in classSymbol.GetMembers().OfType<IMethodSymbol>())
                if (!SymbolEqualityComparer.Default.Equals(f, method) &&
                    HasReverseMap(f) &&
                    f.Parameters.Length == 1 &&
                    SymbolEqualityComparer.Default.Equals(
                        f.Parameters[0].Type,
                        targetType) &&
                    SymbolEqualityComparer.Default.Equals(f.ReturnType,
                        sourceType))
                {
                    forward = f;
                    break;
                }

            if (forward is null)
            {
                return added;
            }

            var fwdExtraTargets =
                new HashSet<string>(ReadMapPropertyExtras(forward.GetAttributes()).Select(e => e.Target), StringComparer.Ordinal);
            foreach (var (a, b, use, _) in ReadExplicitMaps(forward.GetAttributes()))
            {
                var invertible = use is null && a.IndexOf('.') < 0 && b.IndexOf('.') < 0 && !fwdExtraTargets.Contains(b);
                if (!invertible)
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.ReverseMapNonInvertible,
                        location,
                        $"[ReverseMap]: forward mapping '{a}' → '{b}' cannot be auto-inverted; declare the reverse on '{method.Name}' explicitly"));
                    continue;
                }

                // AllowNull is never inverted: the forward's statement is about the FORWARD destination accepting
                // a null, and says nothing about whether the reverse one may - that is the reverse's own decision.
                added.Add((b, a, null, false));
            }

            return added;
        }

        private static List<string> ReadFlattenRoots(ImmutableArray<AttributeData> attributes)
        {
            var roots = new List<string>();
            foreach (var attr in attributes)
                if (KnownNames.IsAttributeClass(attr.AttributeClass, KnownNames.FlattenFqn) && attr.ConstructorArguments.Length == 1)
                {
                    // A null root names no member, exactly as a name matching none does. It is kept, so the method
                    // reports DWARF016 (DWARF090 at an element-wise endpoint) instead of the directive vanishing.
                    roots.Add(attr.ConstructorArguments[0].Value as string ?? string.Empty);
                }

            return roots;
        }

        // ── Plan 20: [FlattenGraph] ───────────────────────────────────────────────

        /// <summary>
        ///     Reads raw [FlattenGraph(srcNav, tgtColl)] annotation pairs from a method symbol.
        /// </summary>
        private static List<(string SourceNavigation, string TargetCollection)> ReadFlattenGraphAttributes(ISymbol method)
        {
            var result = new List<(string, string)>();
            foreach (var attr in method.GetAttributes())
                if (KnownNames.IsAttributeClass(attr.AttributeClass, KnownNames.FlattenGraphFqn) && attr.ConstructorArguments.Length == 2)
                {
                    // A null navigation or collection name names nothing, exactly as a name matching none does. It is
                    // kept, so the method reports DWARF034 instead of the directive vanishing silently.
                    result.Add((attr.ConstructorArguments[0].Value as string ?? string.Empty,
                        attr.ConstructorArguments[1].Value as string ?? string.Empty));
                }

            return result;
        }

        /// <summary>
        ///     Checks whether <paramref name="t" /> is a named generic type with the given
        ///     <paramref name="name" /> and <paramref name="ns" /> with exactly <paramref name="arity" />
        ///     type arguments. Returns the first type argument via <paramref name="firstArg" /> if matched.
        /// </summary>
        private static bool IsExactNamedTypeHelper(
            ITypeSymbol t,
            string name,
            string ns,
            int arity,
            [NotNullWhen(true)] out ITypeSymbol? firstArg)
        {
            firstArg = null;
            if (t is INamedTypeSymbol n && n.Name == name && n.TypeArguments.Length == arity && KnownNames.IsNamespace(n.ContainingNamespace, ns))
            {
                firstArg = n.TypeArguments[0];
                return true;
            }

            return false;
        }

        /// <summary>
        ///     Resolves and validates [FlattenGraph] directives for a single method, synthesizes
        ///     the required BFS traversal and flat-node helpers, and returns the MemberMap entries to inject into
        ///     the method's normal member list - one per directive that resolved.
        ///     <para>
        ///         Mutates: <paramref name="synthesized" /> (adds helpers), <paramref name="consumedTargets" />
        ///         (adds target collection member names so ResolveMembers skips them).
        ///     </para>
        /// </summary>
        private static List<MemberMap> ResolveFlattenGraphDirectives(
                IReadOnlyList<(string SourceNavigation, string TargetCollection)> rawDirectives,
                FlattenGraphRequest req,
                List<DiagnosticInfo> diagnostics,
                Dictionary<string, SynthesizedMethod> synthesized,
                HashSet<string> consumedTargets)
        {
            var injected = new List<MemberMap>();

            // DWARF087: one destination collection, one directive. Both branches below end in `injected.Add`
            // keyed by tgtCollName, and `injected` is a list — so a second directive naming the same collection
            // used to append a SECOND initializer for it and the emission became `new Dst { Flat = …, Flat = … }`,
            // i.e. CS1912, reported against the generated file the consumer never wrote. The check is here rather
            // than inside either branch precisely because both of them reach that Add, and it keys on the TARGET
            // rather than on the pair, because ("Entry","Nodes") beside ("Other","Nodes") emitted the same CS1912
            // from two directives that are not duplicates of each other.
            //
            // Report-and-skip, like every other per-directive check in this loop: the remaining directives are
            // still validated in the same pass, so a method with two mistakes reports both. The skip is not what
            // makes the build legible — an Error suppresses the whole emission anyway, and the ordinary
            // CS8795/DWARF078 refusal cascade follows exactly as it does for DWARF008 or DWARF011. It is what
            // guarantees the duplicate initializer cannot be emitted at all, including if this id's effective
            // severity is ever configured below Error.
            var seenTargets = new HashSet<string>(StringComparer.Ordinal);

            // Every directive is resolved against the same request (built by the caller) and writes into the same
            // five collections. Which side a name falls on was measured -- see FlattenGraphRequest.
            var acc = new FlattenGraphAccumulators(injected,
                diagnostics,
                synthesized,
                consumedTargets,
                seenTargets);

            foreach (var (srcNavName, tgtCollName) in rawDirectives)
            {
                ResolveOneFlattenGraphDirective(req, acc, srcNavName, tgtCollName);
            }

            return injected;
        }

        /// <summary>
        ///     True when the object initializer a flattened graph builds each node with can give
        ///     <paramref name="nodeDtoType" /> nothing: a number, an enum or another built-in value, or a struct without a
        ///     writable member. Asked without regard to its constructors, which the walk does not call.
        /// </summary>
        private static bool FlatNodeIsAlwaysDefault(ITypeSymbol nodeDtoType, FlattenGraphRequest req)
        {
            return IsValueLikeDestination(nodeDtoType) || MemberFacts.IsUnwritableStruct(nodeDtoType, req.Compilation, req.Policy.AllowNonPublic);
        }

        /// <summary>
        ///     Appends a member-access value expression to <paramref name="sb" /> for use inside
        ///     a <c>__DwarfMap_FlatNode_*</c> helper, whose parameter is always named <c>n</c>. Does NOT append
        ///     trailing comma or newline.
        /// </summary>
        private static void AppendFlatNodeMemberExpr(
            StringBuilder sb,
            string memberName,
            ConverterCall? conv,
            NullHandling nh,
            string? liftTarget,
            bool needsBang)
        {
            // Escaped HERE, once, rather than at each of this helper's call sites: `memberName` is a member of
            // the consumer's NODE type, and it is written into the synthesized flat-node helper verbatim.
            var access = "n." + Identifiers.EscapePath(memberName);
            // The member path's rule and its reason: MemberMap.LiftTargetFqn.
            var cast = liftTarget is null ? "" : "(" + liftTarget + ")";
            if (conv is not null)
            {
                // The null handling must reach the flat-node emitter too: a converter does NOT make it moot
                // (the third site of the same defect — see CollectionConverter.ElementExpr and
                // DictionaryConverter.Expr; TASKS.md I5/I7, round 23 N1/N2). Reaching either lift here needs a
                // nullable-capable DTO member, which the leaf resolver only produces for a nullable leaf — so
                // this is a guard-inheritance fix rather than a measured repro, and it costs nothing to keep
                // all four consumers of NullHandling saying the same thing.
                switch (nh)
                {
                    case NullHandling.NullableProject:
                        sb.Append(access).Append(".HasValue ? ").Append(cast).Append(conv.EmitFor(access + ".Value", "")).Append(" : null");
                        return;

                    case NullHandling.NullableProjectRef:
                        sb.Append(access).Append(" is null ? null : ").Append(cast).Append(conv.EmitFor(access, ""));
                        return;

                    // Same lift, null-forgiven: the destination member's annotation forbids the preserved null,
                    // and the plain form would be CS8601 inside the generated file.
                    case NullHandling.NullableProjectRefForgiving:
                        sb.Append(access).Append(" is null ? null! : ").Append(conv.EmitFor(access, ""));
                        return;

                    case NullHandling.ThrowIfNull:
                        sb.Append(conv.EmitFor(access + " ?? throw new global::System.InvalidOperationException(\"Source member '" + memberName + "' was null\")", ""));
                        return;

                    case NullHandling.ValueOrDefault:
                        sb.Append(conv.EmitFor(access + ".GetValueOrDefault()", ""));
                        return;
                }

                sb.Append(conv.EmitFor(access + (needsBang ? "!" : ""), ""));
            }
            else
            {
                switch (nh)
                {
                    case NullHandling.ThrowIfNull:
                        sb.Append(access)
                            .Append(" ?? throw new global::System.InvalidOperationException(\"Source member '")
                            .Append(memberName).Append("' was null\")");
                        break;

                    case NullHandling.ValueOrDefault:
                        sb.Append(access).Append(".GetValueOrDefault()");
                        break;

                    default:
                        // Direct assignment of a nullable-ref leaf into a non-nullable DTO member emits CS8601 from
                        // inside the generated (#nullable enable) file — an unfixable warning that TreatWarningsAsErrors
                        // turns into a hard build break, exactly like the main emitter's NullRefIntoNonNullable path.
                        // Null-forgive it (audit R7). needsBang was computed by the caller from leaf/DTO nullability.
                        sb.Append(access).Append(needsBang ? "!" : "");
                        break;
                }
            }
        }

        /// <summary>
        ///     Whether a flat-node leaf value must be null-forgiven — the flatten-path analogue of the main emitter's
        ///     needsBang. For a DIRECT assignment (<paramref name="conv" /> null): forgive a nullable-ref leaf going
        ///     into a non-nullable DTO member (CS8601). For a CONVERTER: forgive a synthesized converter's argument
        ///     (which null-guards internally), OR a nullable-ref leaf into a USER-declared converter with a
        ///     non-nullable ref parameter (CS8604) — recovering, via <see cref="ConverterParamIsNonNullableRef" />,
        ///     the fact the bare <c>IsSynthesized</c> proxy discarded. A null-tolerant user converter (nullable
        ///     parameter) is not forgiven and keeps its null.
        ///     <para>
        ///         Round 29 T2.9: the user-declared arm FORGAVE and said nothing, which is the one thing the
        ///         coupling contract on <see cref="ForgiveNestedNullableArg" /> forbids — a null the DTO member's
        ///         annotation forbids was silenced inside a <c>__DwarfMap_FlatNode_*</c> helper with no signal
        ///         anywhere. DWARF070 is reported here, on the same annotation-strict gate every other edge uses
        ///         (<see cref="NullRefTheDestinationCannotHold" />), so the EMITTED text is unchanged and only the
        ///         signal is added. The <c>IsSynthesized</c> arm keeps its long-standing silence deliberately: that
        ///         helper is null-TOLERANT (<c>if (s is null) return null!;</c>), so the null is preserved rather
        ///         than smuggled past a converter that would reject it — the class-wide exception recorded by
        ///         T2.6/T2.7/T2.8 and carried into this task's report rather than changed underneath it.
        ///     </para>
        /// </summary>
        private static bool FlatLeafNeedsBang(
            (string? Name, ConverterParameter? Parameter) conv,
            ITypeSymbol leafType,
            ITypeSymbol dtoMemberType,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> autoCandidates,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> allMethods,
            string leafName,
            LocationInfo? location,
            List<DiagnosticInfo> diagnostics)
        {
            if (conv.Name is null)
            {
                // Round 29 T2.9 audit: the DIRECT-assign arm forgave and said nothing too — `Name = n.Name!`
                // for a `string?` leaf into a non-nullable DTO member, since audit R7 (4190ace, 2026-07-25)
                // introduced the '!'.
                // Same shape, same gate and same report as the member path's own raw-assign
                // (MemberMap.NullRefIntoNonNullable / MapperExtractor.Members' DWARF070 loop).
                if (NullRefIntoNonNullableRef(leafType, dtoMemberType))
                {
                    diagnostics.Add(new DiagnosticInfo(
                        DiagnosticDescriptors.NullableRefSourceToNonNullableTarget,
                        location,
                        NullSourceLabel(leafName)));
                    return true;
                }

                return false;
            }

            if (NullRefTheDestinationCannotHold(leafType, dtoMemberType) && ConverterParamIsNonNullableRef(conv, autoCandidates, allMethods))
            {
                diagnostics.Add(new DiagnosticInfo(
                    DiagnosticDescriptors.NullableRefSourceToNonNullableTarget,
                    location,
                    NullSourceLabel(leafName)));
            }

            return GeneratedNames.IsSynthesized(conv.Name) || (SourceMayBeNullRef(leafType) && ConverterParamIsNonNullableRef(conv, autoCandidates, allMethods));
        }

        /// <summary>
        ///     The RETURN-side twin of <see cref="FlatLeafNeedsBang" />: whether the flat-node leaf's converter is
        ///     declared to hand back a nullable reference the DTO member cannot hold. Reports DWARF107 when it
        ///     does, through the one shared decision, so the [FlattenGraph] path cannot answer this differently
        ///     from the member and element paths.
        /// </summary>
        private static bool FlatLeafResultNeedsBang(
            (string? Name, ConverterParameter? Parameter) conv,
            ITypeSymbol dtoMemberType,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> autoCandidates,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> allMethods,
            string dtoMemberName,
            LocationInfo? location,
            List<DiagnosticInfo> diagnostics)
        {
            return ForgiveConverterNullableReturn(conv,
                dtoMemberType,
                autoCandidates,
                allMethods,
                dtoMemberName,
                location,
                diagnostics);
        }
    }
}
