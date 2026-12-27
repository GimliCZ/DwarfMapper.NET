// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using DwarfMapper.Generator.Collections;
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
        ///     Projection enumerates PUBLIC members only, and this constant is the single place that says so.
        ///     <para>
        ///         <c>AllowNonPublic</c> is honoured by the runtime path and deliberately refused here: a
        ///         projection becomes an expression tree that a query provider translates, and it cannot read a
        ///         non-public member. Accepting the option and quietly resolving the member anyway would produce
        ///         silently wrong data — so an unmatched non-public member is reported as DWARF028 naming the real
        ///         reason (see <c>ResolveProjectionMembers</c>), not resolved.
        ///     </para>
        ///     <para>
        ///         ISSUE-044 made <c>compilation</c>/<c>allowNonPublic</c> required on the member-lookup wrappers
        ///         precisely so a site like this states its choice instead of inheriting a default. Threading the
        ///         mapper's real <c>allowNonPublic</c> in here compiles fine and breaks the contract —
        ///         <c>OptionContractTests</c> and <c>ProjectionRuntimeParityTests</c> catch it.
        ///     </para>
        /// </summary>
        private const bool ProjectionPublicOnly = false;

        /// <summary>
        ///     Decide whether the projection method that has just been resolved must be DROPPED, and confine its
        ///     refusal to itself when it can be confined.
        /// </summary>
        /// <param name="diagnostics">
        ///     The class's diagnostic list; entries from <paramref name="start" /> on
        ///     belong to this one method.
        /// </param>
        /// <param name="start">The list's length when this method's resolution began.</param>
        /// <param name="methodName">The projection method's name, carried in the per-method signpost's message.</param>
        /// <param name="location">The method's own declaration site, where that signpost is reported.</param>
        /// <returns>True when the caller must NOT add this method's model.</returns>
        /// <remarks>
        ///     <para>
        ///         DWARF028 is an Error and an error suppressed the entire class, so a mapper declaring a
        ///         <c>Map</c> and a <c>Project</c> over the same pair generated <b>nothing at all</b> the moment
        ///         one projected member was untranslatable — and DWARF078 said so, accurately and unhelpfully.
        ///         The <c>Map</c> methods were collateral: nothing about them is translated, so nothing about
        ///         them can fail to translate (TASKS.md I14). This scopes the refusal to what was actually
        ///         refused.
        ///     </para>
        ///     <para>
        ///         Two errors are scopable here, and only when EVERY error this method raised is one of them:
        ///         DWARF028 (untranslatable — a property of the endpoint, not of the mapping) and, since I17,
        ///         DWARF001 (an unmapped destination member — a property of THIS method's pair and THIS
        ///         method's <c>[MapIgnore]</c> set). Every other error a projection method can collect — an
        ///         ambiguous member name (DWARF010), an unknown destination (DWARF008), a duplicate
        ///         <c>[MapProperty]</c> — describes the SOURCE MODEL, is equally true of the <c>Map</c> methods
        ///         over the same pair, and keeps the whole-class suppression it has always had.
        ///     </para>
        ///     <para>
        ///         The method is dropped either way. A projection whose members did not all resolve has no
        ///         honest body: emitting it with the members that DID resolve would silently drop the rest,
        ///         which is the failure mode this whole endpoint is written to refuse.
        ///     </para>
        /// </remarks>
        private static bool TryScopeProjectionRefusalToItsMethod(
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
                DiagnosticDescriptors.ProjectionMethodNotGenerated,
                DiagnosticDescriptors.ProjectionNotTranslatable,
                // I17: completeness is per METHOD at every endpoint, this one included. A projection resolves
                // its own members and those of the objects inside, all within
                // this method's diagnostic range, and its method-level [MapIgnore] set is its own — so a
                // destination member this projection does not map says nothing about the Map methods beside it.
                // Reading it as class-level here and per-method everywhere else would make the SAME error
                // proportional at four endpoints and not at the fifth.
                DiagnosticDescriptors.UnmappedMember);
        }

        /// <summary>
        ///     Works out a query (<see cref="IsQuery" />): what it makes of each row, as an expression that a provider can translate. A query that
        ///     something was refused of is not written at all: <see cref="TryScopeProjectionRefusalToItsMethod" />.
        /// </summary>
        /// <remarks>
        ///     Objects are made member by member (<see cref="MadeByItsMembers" />), by what stands on the method. Any other row is converted whole, as a
        ///     member of its type is, and what stands on the method is about none of the objects in it (round 37, P-14: the members of a number, a
        ///     text and a list were asked for instead, and where none of them needed a source every row came out as zero or empty, without a word).
        /// </remarks>
        private static void ExtractQuery(
            IMethodSymbol method,
            ITypeSymbol source,
            ITypeSymbol target,
            MapperDeclarations decls,
            MapperPolicy policy,
            MapperAccumulators acc)
        {
            var compilation = decls.Own.Compilation;
            var location = LocationInfo.FromFirst(method.Locations);
            var made = MadeByItsMembers(target);
            // An object made of one that is always there is laid out member by member where the query is written. One that need not be there, on either
            // side, is one expression, with the null beside it.
            var needNotBeThere = TryGetNullableCapableTarget(source, out var read) || IsNullableValue(target, out _);

            // Everything this projection method reports lands at or after this index, and that is what
            // makes a refusal ATTRIBUTABLE to one method rather than to the class (TASKS.md I14 — see
            // TryScopeProjectionRefusalToItsMethod).
            var projDiagStart = acc.Diagnostics.Count;

            // DWARF113, as for a member: a union was taken for an object with a Value.
            if (UnionRefusal(source, target, method.Name, compilation, true) is { } unionMessage)
            {
                acc.Diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.UnionTypeNotMapped, location, unionMessage));
                return;
            }

            // Before the DWARF028 early exit below, which used to add the method with empty projection
            // members and continue: a directive dropped here is dropped whether or not reference
            // handling also refuses the endpoint.
            if (made is null)
            {
                ReportDirectivesOfASingleObject(method, acc.Diagnostics);
            }
            else
            {
                ReportDirectivesNotReadHere(method,
                    read,
                    made,
                    MapEndpointKind.Projection,
                    location,
                    acc.Diagnostics);

                ReportIgnoresOfNothing(method, made, decls, policy, location, acc);

                // DWARF121: the projection builds the destination member by member, as an object map (round 37 P-03).
                // Not scoped to the method like a DWARF028: the pair is as wrong for a .Map method over it.
                if (InlineArrayRefusal(read, made, method.Name, InlineArrayProjectionRemedy) is { } projInlineArrayMessage)
                {
                    acc.Diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.InlineArrayNotMapped, location, projInlineArrayMessage));
                    return;
                }
            }

            // Plan 19D: DWARF028 — ReferenceHandling != None is incompatible with projection
            // (a stateful identity map cannot live inside an expression tree).
            if (policy.ReferenceHandling != 0)
            {
                EmitDwarf028(acc.Diagnostics,
                    location,
                    method.Name,
                    "reference handling is not supported in projection (stateful identity map cannot live in an expression tree); use ReferenceHandling=None or map at runtime");
                // The method used to be added with EMPTY projection members "so no further cascades" —
                // which only ever worked because the DWARF028 above suppressed the whole class, so the
                // empty model was never emitted. Now that a projection refusal is scoped to its own
                // method, emitting it would produce `Select(q, __s => new D { })`: a projection that
                // silently drops every member. Dropped, like every other refused projection.
                TryScopeProjectionRefusalToItsMethod(acc.Diagnostics,
                    projDiagStart,
                    method.Name,
                    location);
                return;
            }

            // Per-method [AutoNest] override, matching every other endpoint (C1). Projection ignored
            // the option entirely before this.
            var projAutoNest = ReadMethodAutoNest(method, policy.ClassAutoNest);
            var projRequest = new ProjectionRequest(new ResolutionSettings(compilation, policy.EnumPolicy, policy.NullStrategy, new MapperOptions(
                    CaseInsensitive: policy.CaseInsensitive,
                    AutoNest: projAutoNest,
                    // I19: the FIFTH reader of NullCollections, and the endpoint that never read it.
                    // Same value, same shape as the four .Map call sites — a null source collection
                    // materialises the documented AsEmpty default through .Project too.
                    NullAsNull: policy.NullCollections == NullCollectionsBehavior.AsNull,
                    // Projection has no reference-tracking context: it builds an expression tree, and
                    // Preserve/SetNull are runtime graph behaviours with nothing to thread them onto.
                    // False rather than omitted, because the bundle admits no defaults.
                    IsPreserve: false,
                    IsSetNull: false,
                    // I20: the SIXTH reader of ImplicitConversions, and the endpoint that never read
                    // it. Same value the five .Map call sites get — a lossy cross-category conversion
                    // reports at .Project too, and breaks the build at both endpoints or at neither.
                    ImplicitConversions: policy.ImplicitConversions,
                    NameConvention: policy.NameConvention,
                    // The FOURTH call site of the one reader, and the last: projection used to pass the
                    // bare class value, which made it the third partial reader of an option written at
                    // four scopes (D6/D7). It now sees the method form and the pair-scoped form like
                    // every other endpoint.
                    //
                    // The refusal it feeds is not new: ResolveProjectionMembers already refuses an
                    // untranslatable null-skip per affected member with DWARF028, which is what
                    // [DwarfMapper(SkipNullSourceMembers = true)] and its assembly-level twin have
                    // always got here. Threading the scoped forms simply lets them reach it.
                    //
                    // This one line was built and reverted once (A6): DWARF028 is an Error, a blocking
                    // error suppresses the class's emission, the partial projection method is left
                    // unimplemented, and SurfaceProbe read the resulting CS8795 as "the compiler
                    // rejected the placement" — so landing it would have raised
                    // NotCompilableCellCeiling rather than closing anything. That was the R4 ordering
                    // defect in the instrument, not a fact about this option, and it is fixed: a
                    // CS8795 behind a blocking DWARF error now reads Refused.
                    SkipNullSourceMembers: ResolveNullSkip(decls.PairNullSkips, method, read, WithoutItsNull(target), policy.SkipNullSrc),
                    AllowNonPublic: policy.AllowNonPublic,
                    ExplicitOnly: policy.ExplicitOnly,
                    IgnoreObsolete: policy.IgnoreObsolete), decls.MapperReservedConverters),
                decls,
                acc.NestedRegistry,
                method.Name,
                policy.SkipNullSrc,
                location,
                projDiagStart,
                new ProjectionPlace(IsNullableValue(source, out _) ? "__s.Value" : "__s", null, "", 0),
                method);
            if (made is not null && !RefuseWhatEveryMapRuns(read, made, method.Name, projRequest, acc.Diagnostics))
            {
                TryScopeProjectionRefusalToItsMethod(acc.Diagnostics, projDiagStart, method.Name, location);
                return;
            }

            var row = new ProjectionPlace("__s", null, method.Name, 0) { IsOfARow = true };
            var projDiagnosticsStart = acc.Diagnostics.Count;
            List<ProjectionMemberMap> projMembers;
            if (made is null)
            {
                projMembers = Alone(ResolveProjectionExpr(source, target, row, projRequest, acc.Diagnostics));
            }
            else
            {
                projRequest.Pairs[PairOf(read, made)] = true;
                var members = ResolveProjectionMembers(
                    read,
                    made,
                    // What the class says of the pair as well: a query read what stands on its own method and nothing else (round 37,
                    // item D). What a provider cannot take of it is refused member by member, never dropped.
                    DirectivesOf(decls, method, [], read, made, policy.AllowNonPublic),
                    projRequest,
                    acc.Diagnostics);
                projMembers = needNotBeThere
                    ? Alone(Guarded(AroundItsNull(source, target, row, projRequest, acc.Diagnostics), members is null ? null : ObjectOf(made, members)))
                    : members ?? [];
            }

            foreach (var (innerSource, innerTarget, given) in projRequest.Inside)
                acc.NestedRegistry.RecordMadeInPlace(innerSource, innerTarget, given);

            // Here rather than inside the resolver, which has several exits: every one of them leaves its DWARF070
            // reports in this window, and this is the one place they all pass through.
            SettleProjectionNullReports(made is null ? [] : ReadExplicitMaps(method.GetAttributes()), projRequest.AllowedNulls, acc.Diagnostics, projDiagnosticsStart, location);

            if (made is null)
            {
                // What stands on the method is judged by what the object in the rows came to. A refusal can keep it from being met, and it cannot be told
                // what the others are given of an object that a member was refused of.
                var isRefused = acc.Diagnostics.Skip(projDiagStart).Any(report => report.IsError && !IsAnsweredByAnIgnore(report));
                if (!isRefused || projRequest.Inside.Count > 0)
                {
                    acc.HandOvers.Add(new HandOver(method, null, [], location)
                    {
                        WrittenOut = projRequest.Inside.Select(inside => new ReachedMap("", inside.Source, inside.Target, null, null) { Given = isRefused ? null : inside.Given, IsInAQuery = true })
                                                .FirstOrDefault()
                    });
                }
            }
            else if (policy.RequiredMapping == 1) // RequiredMappingStrategy.Both
            {
                // Source-side completeness for projection. The resolver already knows which source members it
                // read, so this needed tracking rather than new analysis — it was simply never asked.
                EmitSourceCoverageFromConsumed(
                    read,
                    MembersRead(projRequest.Given),
                    decls.ClassIgnoreSources,
                    ReadIgnoreSources(method.GetAttributes()),
                    policy,
                    compilation,
                    location,
                    acc.Diagnostics);
            }

            // A refused projection member means this method has no honest body — half a projection is
            // silently wrong data, which is worse than none. Drop the METHOD; the mapper's Map acc.Methods
            // are untouched by anything a query provider cannot translate and are still emitted.
            if (TryScopeProjectionRefusalToItsMethod(acc.Diagnostics,
                    projDiagStart,
                    method.Name,
                    location))
            {
                return;
            }

            acc.Methods.Add(new MapMethodModel(
                method.Name,
                AccessibilityText(method.DeclaredAccessibility),
                TypeNames.Identity(method.ReturnType),
                TypeNames.Identity(method.Parameters[0].Type),
                method.Parameters[0].Name,
                true,
                EquatableArray.From(Array.Empty<MemberMap>()),
                EquatableArray.From(Array.Empty<HookCall>()),
                EquatableArray.From(Array.Empty<HookCall>()),
                true,
                needNotBeThere ? TypeNames.Declared(target) : TypeNames.Emitted(target),
                ProjectionMembers: EquatableArray.From(projMembers),
                ParameterTypeSignature: TypeNames.Declared(method.Parameters[0].Type),
                ReturnTypeSignature: DeclaredReturnSignature(method),
                ReturnIsNullableRef: DeclaresNullableRefReturn(method),
                ProjectionSourceElementFullName: TypeNames.Declared(source),
                ProjectionExpressionName: ProjectionExpressionNameFor(method, location, acc.Diagnostics)));

            // One expression for the whole row, or none when it was refused.
            static List<ProjectionMemberMap> Alone(string? expression)
            {
                return expression is null ? [] : [new ProjectionMemberMap("", expression)];
            }
        }

        /// <summary>The members of its source that an object is <paramref name="given" /> something of. Of a path the first is read.</summary>
        private static HashSet<string> MembersRead(IEnumerable<(string Member, string? Source)> given)
        {
            return new HashSet<string>(given.Select(member => member.Source).OfType<string>().Select(source => source.Split('.')[0]), StringComparer.Ordinal);
        }

        /// <summary>
        ///     The <c>{Method}Expression</c> property name for a projection, or <see langword="null" /> with DWARF112 when
        ///     it cannot be emitted: two projections of one name would claim the same property (CS0102), and a member of
        ///     that name on the mapper or a base would be duplicated or hidden (CS0102 / CS0108 in the .g.cs). The RAW
        ///     method name, as for the tree field: the suffix makes an escaped name like <c>@class</c> a plain identifier.
        /// </summary>
        private static string? ProjectionExpressionNameFor(IMethodSymbol method, LocationInfo? location, List<DiagnosticInfo> diagnostics)
        {
            var name = method.Name + "Expression";
            string? reason = null;
            var projectionsOfThisName = 0;
            foreach (var m in method.ContainingType.GetMembers(method.Name))
                if (m is IMethodSymbol candidate && IsQuery(candidate, out _, out _))
                {
                    projectionsOfThisName++;
                }

            if (projectionsOfThisName > 1)
            {
                reason = $"{projectionsOfThisName.ToString(System.Globalization.CultureInfo.InvariantCulture)} projections are named '{method.Name}', and each would claim it";
            }
            else
            {
                for (ITypeSymbol? t = method.ContainingType; t is not null && reason is null; t = t.BaseType)
                    if (!t.GetMembers(name).IsEmpty)
                    {
                        reason = $"'{t.Name}' already declares a member of that name";
                    }
            }

            if (reason is null)
            {
                return name;
            }

            diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.ProjectionExpressionNotExposed,
                location,
                $"The expression property '{name}' was not generated for projection '{method.Name}': {reason}. Rename the member or the method to get it"));
            return null;
        }

        /// <summary>
        ///     Settles a projection method's DWARF070 reports once the method is resolved - the method's own window of
        ///     the class-wide list, from <paramref name="start" />. They are kept ONE PER SOURCE MEMBER, the first, so the
        ///     initializer and constructor bindings of one member - or a rename beside the auto-match - say it once. One that a
        ///     <c>[MapProperty(AllowNull = true)]</c> accepts was not reported (<see cref="ProjectionRequest.AllowedNulls" />),
        ///     so none stands in for another that nobody accepted.
        /// </summary>
        /// <param name="ownMaps">The <c>[MapProperty]</c> directives of the method itself.</param>
        /// <param name="allowedNulls">The members whose null is accepted, each with whether one came.</param>
        /// <param name="diagnostics">The class's reports.</param>
        /// <param name="start">Where those about the members of this method begin.</param>
        /// <param name="location">The method's declaration.</param>
        /// <remarks>
        ///     An <c>AllowNull</c> no null came for is DWARF116 - but only when the method resolved without an error,
        ///     which is what proves every explicit binding was made. A binding that failed already has the error that
        ///     says so, and a stale-statement warning on top of it would be about a member that was never mapped. And only
        ///     one that stands on this method: what the class or a map says of the pair is for its maps, where a null may come.
        /// </remarks>
        private static void SettleProjectionNullReports(
            IReadOnlyList<(string Source, string Target, string? Use, bool AllowNull)> ownMaps,
            Dictionary<string, bool> allowedNulls,
            List<DiagnosticInfo> diagnostics,
            int start,
            LocationInfo? location)
        {
            for (var i = start; i < diagnostics.Count; i++)
            {
                var d = diagnostics[i];
                if (!ReferenceEquals(d.Descriptor, DiagnosticDescriptors.NullableRefSourceToNonNullableTarget))
                {
                    continue;
                }

                // Earlier anywhere in the list, as the probe scanned it: another method's report differs by location.
                for (var j = 0; j < i; j++)
                    if (ReferenceEquals(diagnostics[j].Descriptor, d.Descriptor) &&
                        diagnostics[j].MessageArg == d.MessageArg &&
                        Equals(diagnostics[j].Location, d.Location))
                    {
                        diagnostics.RemoveAt(i--);
                        break;
                    }
            }

            if (HasErrorSince(diagnostics, start))
            {
                return;
            }

            var ownStatements = AllowNullTargets(ownMaps);
            foreach (var target in allowedNulls.Where(allowed => !allowed.Value && ownStatements.Contains(allowed.Key)).Select(allowed => allowed.Key).OrderBy(t => t, StringComparer.Ordinal))
                diagnostics.Add(IntentMatchesNothing(target, "nothing in this projection writes a nullable reference straight into it", location));
        }

        /// <summary>
        ///     The read-only half of a projection method's resolution: what ResolveProjectionExpr and its nested-object and
        ///     constructor siblings used to take as seven loose parameters at every one of their eleven call sites, all of
        ///     them pure pass-through (round 31 T08). A REQUEST, in the lifetime-and-direction split ae9c7ea chose over a
        ///     single context object: facts computed once per projection method and never written. The diagnostics list
        ///     stays a separate parameter because it is a SINK, exactly as MemberResolutionContext keeps it out.
        /// </summary>
        /// <param name="Settings">The mapper's policy, as every other kind of map is given it.</param>
        /// <param name="Decls">What the mapper declares, where each pair that the projection meets is looked up.</param>
        /// <param name="Registry">What a map asks of a method that could take one (<see cref="IsForAMethod" />).</param>
        /// <param name="Name">The projection method's name, for what is reported elsewhere than there.</param>
        /// <param name="SkipsNulls">The mapper's <c>SkipNullSourceMembers</c>, for a pair of which nothing else is said.</param>
        /// <param name="Location">The declaration site every diagnostic raised here is reported at.</param>
        /// <param name="Since">Where the projection's reports begin in the sink.</param>
        /// <param name="Place">Where the object stands whose members are resolved.</param>
        /// <param name="Query">
        ///     The query that speaks for that object: the projection method for the projected one, and for one inside it the mapper's
        ///     query for its pair, or <see langword="null" /> when there is none.
        /// </param>
        private sealed record ProjectionRequest(
            ResolutionSettings Settings,
            MapperDeclarations Decls,
            NestedMappingRegistry Registry,
            string Name,
            bool SkipsNulls,
            LocationInfo? Location,
            int Since,
            ProjectionPlace Place,
            IMethodSymbol? Query)
        {
            /// <summary>
            ///     The pairs of objects the projection has met (<see cref="PairOf(ITypeSymbol, ITypeSymbol)" />), each with whether it is being written still.
            ///     This and the three after it grow, one of each for the whole projection.
            /// </summary>
            public Dictionary<string, bool> Pairs { get; } = new(StringComparer.Ordinal);

            /// <summary>The pairs that a map hands to a method, for which the projection is refused, once each.</summary>
            public HashSet<string> HandedOver { get; } = new(StringComparer.Ordinal);

            /// <summary>The hooks that the projection is refused for, once each.</summary>
            public HashSet<HookDeclaration> HooksMet { get; } = [];

            /// <summary>
            ///     The members whose <c>[MapProperty]</c> states <c>AllowNull = true</c>, by the way to each
            ///     (<see cref="ProjectionPlace.Path" />), with whether a null has come for it.
            /// </summary>
            public Dictionary<string, bool> AllowedNulls { get; } = new(StringComparer.Ordinal);

            /// <summary>
            ///     The members of the object that something is read for, each with the member or the path of the source that it is, or
            ///     <see langword="null" /> where the source has none for it. It grows, anew for each object.
            /// </summary>
            public List<(string Member, string? Source)> Given { get; private init; } = [];

            /// <summary>The objects inside the projected one, each with what its members are given. It grows, one for the whole projection.</summary>
            public List<(ITypeSymbol Source, ITypeSymbol Target, List<(string Member, string? Source)> Given)> Inside { get; } = [];

            /// <summary>
            ///     The compilation every type question is asked against — implicit conversions,
            ///     <c>IParsable</c>/<c>IFormattable</c>, member accessibility.
            /// </summary>
            public Compilation Compilation => Settings.Compilation;

            /// <summary>
            ///     The mapper's <c>EnumStrategy</c>. <c>ByName</c> is refused: it compiles to a switch, and a switch is
            ///     not something a query provider can translate.
            /// </summary>
            public EnumPolicy EnumPolicy => Settings.EnumPolicy;

            /// <summary>
            ///     The mapper's options. What they mean here is what they mean for every other map, with these differences:
            ///     <c>SkipNullSourceMembers</c> is refused per AFFECTED member (an object initializer always assigns);
            ///     <c>AllowNonPublic</c> sharpens a refusal rather than widening what is read; <c>IsPreserve</c> and
            ///     <c>IsSetNull</c> are never set, because the call site refuses every mode but <c>None</c> first (a stateful
            ///     identity map cannot live inside an expression tree).
            /// </summary>
            public MapperOptions Options => Settings.Options;

            /// <summary>
            ///     The member-name comparer in force, for the objects at every depth (C4). <c>NameConvention.Flexible</c> (1) must
            ///     reach the projection too, or the SAME mapper resolves members one way through .Map and another through .Project.
            /// </summary>
            public StringComparer Comparer => Options.NameConvention == 1 ? FlexibleNameComparer.Instance
                : Options.CaseInsensitive ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;

            /// <summary>For the object at <paramref name="place" />, inside the projected one.</summary>
            public ProjectionRequest At(ProjectionPlace place, IMethodSymbol? query, bool skipsNulls)
            {
                return this with
                {
                    Place = place,
                    Query = query,
                    Given = [],
                    Settings = Settings with { Options = Options with { SkipNullSourceMembers = skipsNulls } }
                };
            }
        }

        /// <summary>Where in a projection an object, or any other value, is built.</summary>
        /// <param name="Source">
        ///     The C# expression that reads its source: the lambda's parameter for the projected object itself, and for one inside
        ///     it <c>__s.Order</c> or the parameter of a <c>.Select</c>, such as <c>__i0</c>. Every deeper access is appended to it,
        ///     so the whole projection is one expression rooted here.
        /// </param>
        /// <param name="Read">
        ///     The name of the member of the source that this is, the last one of a path. An element of a collection has none, and
        ///     neither has the projected object itself.
        /// </param>
        /// <param name="Member">
        ///     The member it fills, with the way to that (<c>Order.Buyer</c>); empty for the projected object itself. For a row that is no
        ///     such object, and for an element of one, the name of the query (<see cref="IsOfARow" />).
        /// </param>
        /// <param name="Depth">
        ///     How many nesting levels down it stands. It bounds the recursion (<c>ProjectionMaxDepth</c>) and names the element
        ///     lambda parameter, so nested <c>.Select</c>s do not shadow one another.
        /// </param>
        private readonly record struct ProjectionPlace(string Source, string? Read, string Member, int Depth)
        {
            /// <summary>Whether it is anything but the projected object itself.</summary>
            public bool IsInside => Member.Length > 0;

            /// <summary>Whether it is a whole row, or an element of one, and part of no other object.</summary>
            public bool IsOfARow { get; init; }

            /// <summary>What a report puts in front of the name of a member of it.</summary>
            public string Path => IsInside && !IsOfARow ? Member + "." : "";

            /// <summary>The level its members are read at. The projected object itself is none.</summary>
            private int OfMembers => IsInside ? Depth + 1 : 0;

            /// <summary>
            ///     That of its member <paramref name="member" />, which is given what <paramref name="source" /> says: a member of its
            ///     source, or a path from it.
            /// </summary>
            public ProjectionPlace OfMember(string member, string source)
            {
                return new ProjectionPlace(Source + "." + Identifiers.EscapePath(source), source.Substring(source.LastIndexOf('.') + 1), Path + member, OfMembers);
            }

            /// <summary>That of an element of the collection it is, inside a <c>.Select</c> whose lambda's parameter reads that.</summary>
            public ProjectionPlace OfElement()
            {
                return this with { Source = $"__i{Depth}", Read = null, Depth = Depth + 1 };
            }

            /// <summary>
            ///     A report about one of its members, by the way to that. What a code fix writes, it writes on the method, so it is
            ///     given only what is the method's own.
            /// </summary>
            public DiagnosticInfo Report(DiagnosticInfo report)
            {
                return IsInside ? report with { MessageArg = Path + report.MessageArg, MemberName = null } : report;
            }
        }

        /// <summary>
        ///     Whether <paramref name="method" /> is a query: it takes the objects of one type and nothing else, and gives those of
        ///     another.
        /// </summary>
        private static bool IsQuery(IMethodSymbol method, out ITypeSymbol source, out ITypeSymbol target)
        {
            source = method.ReturnType;
            return IsQueryable(method.ReturnType, out target) && method.Parameters.Length == 1 && IsQueryable(method.Parameters[0].Type, out source);
        }

        private static bool IsQueryable(ITypeSymbol type, out ITypeSymbol element)
        {
            element = type;
            if (type is INamedTypeSymbol n && n.Name == "IQueryable" && n.TypeArguments.Length == 1 && KnownNames.IsNamespace(n.ContainingNamespace, "System.Linq"))
            {
                element = n.TypeArguments[0];
                return true;
            }

            return false;
        }

        /// <summary>
        ///     Emits DWARF028 (ProjectionNotTranslatable) with a fully-formatted single-arg message.
        ///     The descriptor uses "{0}" so both member name and reason are concatenated here.
        /// </summary>
        private static void EmitDwarf028(
            List<DiagnosticInfo> diagnostics,
            LocationInfo? location,
            string memberName,
            string reason)
        {
            var msg = $"Projection member '{memberName}' cannot be translated to SQL: {reason}.";
            diagnostics.Add(new DiagnosticInfo(
                DiagnosticDescriptors.ProjectionNotTranslatable,
                location,
                msg));
        }

        private static Dictionary<string, (string Name, ITypeSymbol Type)> BuildProjectionSourceLookup(
            ITypeSymbol sourceType,
            ProjectionRequest req,
            List<DiagnosticInfo> diagnostics)
        {
            var sources = new Dictionary<string, (string Name, ITypeSymbol Type)>(req.Comparer);
            // PUBLIC ONLY, deliberately — see ProjectionPublicOnly. Naming the choice at the site rather than
            // inheriting a default is the point of ISSUE-044.
            foreach (var group in ReadableMembers(sourceType, req.Compilation, ProjectionPublicOnly)
                         .GroupBy(m => m.Name, req.Comparer))
            {
                var members = group.ToList();
                if (members.Count > 1)
                {
                    diagnostics.Add(req.Place.Report(new DiagnosticInfo(DiagnosticDescriptors.AmbiguousMatch, req.Location, group.Key)));
                    continue;
                }

                sources[group.Key] = members[0];
            }

            return sources;
        }

        /// <summary>
        ///     How a projection fills the members of one object: the projected object itself, or one inside it. The list has
        ///     <see cref="ProjectionMemberMap" />s with inline expression fragments (no helper calls); a first one without a name is
        ///     the constructor's call. <see langword="null" /> when a member has been refused.
        ///     Projection translatability: every non-translatable projection member is reported as
        ///     DWARF028 (ProjectionNotTranslatable) with a specific reason — including the
        ///     [MapProperty(Use=)] attribute-conflict case and all type-conversion unsafety
        ///     (narrowing numeric, parsable string↔T, enum by-name, non-translatable collections,
        ///     reference handling, and the "no translatable conversion found" fallback).
        ///     (DWARF019/NotProjectable was retired in favour of DWARF028's reason-carrying messages.)
        /// </summary>
        /// <remarks>
        ///     Round 37: an object inside had a second, shorter matcher of its own, and the two had drifted apart. It knew no
        ///     directives, and this one left out a <c>required</c> member whose constructor parameter is spelled as it is.
        /// </remarks>
        /// <param name="sourceType">
        ///     The type being projected FROM. Enumerated PUBLIC-ONLY (see <c>ProjectionPublicOnly</c>): a member a
        ///     query provider cannot read is not one this endpoint can project.
        /// </param>
        /// <param name="targetType">
        ///     The type being projected INTO — the destination whose members must all be accounted for before the
        ///     method is emitted at all.
        /// </param>
        /// <param name="said">
        ///     What the mapper says about the pair. This resolver is a SECOND translator, not a caller of the first, and used to be
        ///     given less of it (<c>[Flatten]</c> was discarded without a word, recorded as <c>D10</c>). What an expression tree
        ///     cannot express is refused rather than dropped. Of the sources disowned by <c>[MapIgnoreSource]</c> the DWARF064
        ///     shadow rule is told, which this endpoint shares with the create map.
        /// </param>
        /// <param name="req">The projection method's read-only facts, and where the object is built.</param>
        /// <param name="diagnostics">
        ///     Diagnostic sink. An untranslatable member appends <c>DWARF028</c> naming the member and the reason;
        ///     the method is then dropped rather than emitted half-filled.
        /// </param>
        private static List<ProjectionMemberMap>? ResolveProjectionMembers(
            ITypeSymbol sourceType,
            INamedTypeSymbol targetType,
            PairDirectives said,
            ProjectionRequest req,
            List<DiagnosticInfo> diagnostics)
        {
            var start = diagnostics.Count;
            var place = req.Place;
            var compilation = req.Compilation;
            var location = req.Location;
            var options = req.Options;
            var comparer = req.Comparer;

            // What stands on the method is about the projected object. One inside is another pair's.
            var home = new DirectiveHome(sourceType, targetType, !place.IsInside, place.Path);
            var ctorDirectives = DirectivesForTheConstructor(said,
                IgnorableMembers(targetType, compilation, options.AllowNonPublic, new Dictionary<ITypeSymbol, Dictionary<string, ISymbol>>(SymbolEqualityComparer.Default)),
                RetiredMembers(options.IgnoreObsolete, MemberFacts.Named(targetType, compilation, ProjectionPublicOnly), said.Named, said.Values)) with { Convention = comparer };

            // IgnoreObsoleteMembers, target side: fold obsolete destination members into the ignore set,
            // exactly as ResolveMembers does, so every downstream check honours it through one addition.
            var ignores = new HashSet<string>(said.Ignored, IgnoreNameComparer);
            ignores.UnionWith(RetiredMembers(options.IgnoreObsolete, NamedOrHidden(targetType, compilation, ProjectionPublicOnly), said.Named, said.Values));

            // Targets the runtime COULD have deferred under SkipNullSourceMembers (settable, not init-only, not
            // required). Mirrors ResolveMembers' rule so the projection diagnostic fires on exactly the members the
            // option would have changed — no more, no less.
            var deferrableTargets = new HashSet<string>(StringComparer.Ordinal);
            if (options.SkipNullSourceMembers)
            {
                foreach (var t in MemberFacts.TypeAndBasesBelowObject(targetType))
                    foreach (var tm in t.GetMembers())
                        if (tm is IPropertySymbol p && p.SetMethod is { IsInitOnly: false } && !p.IsRequired)
                        {
                            deferrableTargets.Add(p.Name);
                        }
                        else if (tm is IFieldSymbol f && !f.IsReadOnly && !f.IsConst && !f.IsRequired)
                        {
                            deferrableTargets.Add(f.Name);
                        }
            }

            // Per-member [MapProperty] modifiers, keyed by target — checked against the translatable set below.
            var extrasByTarget =
                new Dictionary<string, (bool HasNullSub, string? When)>(StringComparer.Ordinal);
            // KeepDefault with no When beside it accepts nothing at any endpoint; beside When the member is refused
            // as untranslatable anyway (DWARF028), so only the lone statement is judged here.
            var keepDefaultAlone = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in said.Extras)
            {
                extrasByTarget[e.Target] = (e.HasNullSub, e.When);
                if (e.KeepDefault && e.When is null)
                {
                    keepDefaultAlone.Add(e.Target);
                }
            }

            var sources = BuildProjectionSourceLookup(sourceType, req, diagnostics);

            // [Flatten] roots, through the SAME walk the runtime resolver uses — one refusal of an invalid root
            // rather than two that can disagree. With what AllowNonPublic lets a map read, so a root that the map beside this
            // one follows is not called a mistake; a leaf that only a map can read is refused at the member it would fill.
            // warnNullableHop: false because DWARF044
            // describes a null dereference in emitted C#, which a translated path does not perform (the dotted
            // [MapProperty] source below already makes that call, in the same words).
            var flattenInfos = ResolveFlattenInfos(said.FlattenRoots,
                sourceType,
                comparer,
                compilation,
                options.AllowNonPublic,
                false,
                location,
                diagnostics);

            // C4: pass comparer to nested resolvers so CaseInsensitive propagates into nested objects.
            var writableByName = new Dictionary<string, ITypeSymbol>(StringComparer.Ordinal);
            foreach (var m in WritableMembers(targetType, compilation, ProjectionPublicOnly))
                writableByName[m.Name] = m.Type;

            var writableMembers = WritableMembers(targetType, compilation, ProjectionPublicOnly)
                .OrderBy(m => m.Name, StringComparer.Ordinal)
                .ToList();

            // A member that AllowNonPublic lets a map set, and that no expression tree can.
            bool IsSetByMapsAlone(string name)
            {
                return options.AllowNonPublic && !writableByName.ContainsKey(name) &&
                       WritableMembers(targetType, compilation, true).Any(m => StringComparer.Ordinal.Equals(m.Name, name));
            }

            const string setByMapsAlone = "it is non-public and AllowNonPublic is not honoured by projection (an expression tree is built from " +
                                          "the public surface); map this member at runtime, or make it public";

            // What the query that speaks for the object says itself. That is the thing to change when it asks for more than an expression
            // tree can do; what a map or the class asks for may be right for every map, and a query for the pair can say otherwise.
            var ofTheQuery = new HashSet<string>(StringComparer.Ordinal);
            if (req.Query is { } query)
            {
                ofTheQuery.UnionWith(ReadExplicitMaps(query.GetAttributes()).Select(map => map.Target));
                ofTheQuery.UnionWith(ReadMapValues(query.GetAttributes()).Select(value => value.Target));
            }

            void RefuseWhatIsAsked(string member, string reason, string directive)
            {
                EmitDwarf028(diagnostics, location, place.Path + member, reason + OrOnAQuery(ofTheQuery.Contains(member), $"a [{directive}] for the member"));
            }

            // The constructor this projection will actually call, decided BEFORE the explicit maps are read
            // because a [MapProperty] may target one of its parameters. R18-32: the parameters used to bind by
            // NAME only, so an explicit map aimed at one was ignored — and then DWARF024 recommended
            // `[MapProperty(src, "<paramName>")]`, which is what the author had just written.
            var (ctorDecided, usesCtorProjection, projectionCtor) = ChooseProjectionConstructor(
                targetType,
                sourceType,
                writableMembers.Count,
                req,
                diagnostics,
                ctorDirectives);
            // Selection reported a BLOCKING DWARF025/DWARF026 and has no constructor to offer. Resolving members
            // on top of that would append a second, contradictory complaint to a build that already fails; the
            // create-map path does the same thing (`if (ctor is null) continue;`).
            if (!ctorDecided)
            {
                return null;
            }

            // The parameters' names, empty when the target will be built by member-init: a map naming a parameter stays
            // DWARF008 (unknown destination) there — the constructor is not used, so there is nothing for it to bind to.
            var ctorParams = new HashSet<string>(StringComparer.Ordinal);
            var requiredMustInitialize = new HashSet<string>(StringComparer.Ordinal);
            var setsRequiredMembers = false;
            if (projectionCtor is not null)
            {
                ctorParams.UnionWith(projectionCtor.Parameters.Select(p => p.Name));
                requiredMustInitialize = ComputeRequiredMustInitialize(projectionCtor, targetType, ctorDirectives);
                setsRequiredMembers = CtorSetsRequiredMembers(projectionCtor);
            }

            var result = new List<ProjectionMemberMap>();
            var handled = new HashSet<string>(StringComparer.Ordinal);
            var explicitSeen = new HashSet<string>(StringComparer.Ordinal);

            // Explicit maps aimed at a constructor parameter: the resolved argument expression, and (separately)
            // every such target that was SEEN, so a parameter whose map failed to resolve fails quietly instead
            // of collecting a second, contradictory DWARF024 on top of the diagnostic that already explained it.
            var ctorArgExprs = new Dictionary<string, string>(StringComparer.Ordinal);
            var ctorArgTargets = new HashSet<string>(StringComparer.Ordinal);

            // ── Explicit maps ([MapProperty]) ────────────────────────────────────
            foreach (var (srcName, tgtName, use, allowNull) in said.Named)
            {
                if (!explicitSeen.Add(tgtName))
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.DuplicateMapProperty, location, tgtName));
                    continue;
                }

                handled.Add(tgtName);
                req.Given.Add((tgtName, srcName));

                // A constructor parameter is a legitimate target, under its own name or the name of the member it sets: a
                // positional record's parameter also surfaces as an init property, but a ctor-only type's parameter
                // surfaces as nothing writable at all — and used to be refused as an unknown target for that reason.
                var ctorParam = projectionCtor is null ? null : ctorDirectives.ParameterNamed(projectionCtor, tgtName);
                if (ctorParam is not null && !ctorArgTargets.Add(ctorParam.Name))
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.DuplicateMapProperty, location, tgtName));
                    continue;
                }

                // The two can name one member differently: the ignore by its own name, the map by its parameter's.
                var ignored = ctorParam is null ? null : ctorDirectives.IgnoredMember(ctorParam);
                if (ignored is not null || ignores.Contains(tgtName))
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.IgnoreExplicitConflict, location, ignored ?? tgtName,
                        MessageArg2: "[MapProperty]"));
                    continue;
                }

                // A map builds the object inside first and sets its member then. Here each object is written out in one go.
                if (tgtName.IndexOf('.') > 0)
                {
                    var whole = tgtName.Substring(0, tgtName.IndexOf('.'));
                    handled.Add(whole);
                    EmitDwarf028(diagnostics,
                        location,
                        place.Path + tgtName,
                        $"a [MapProperty] into an object inside the destination is not supported in projection; map '{whole}' as a whole, or map this member at runtime");
                    continue;
                }

                // A member C# requires in the initializer beside its parameter is named by its own name alone, as it is for
                // .Map: the parameter's would leave the initializer to the member of the same name on the source.
                var isInitialized = ctorParam is null || requiredMustInitialize.Contains(tgtName);
                if (!writableByName.TryGetValue(tgtName, out var tgtType) && isInitialized)
                {
                    if (IsSetByMapsAlone(tgtName))
                    {
                        EmitDwarf028(diagnostics, location, place.Path + tgtName, setByMapsAlone);
                    }
                    else
                    {
                        diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.MapPropertyUnknownTarget, location, tgtName));
                    }

                    continue;
                }

                // A custom converter (Use=) cannot run inside a provider-translated projection.
                if (use is not null)
                {
                    RefuseWhatIsAsked(tgtName, "custom converter (Use=) is not translatable in projection; remove Use= or map at runtime", "MapProperty");
                    continue;
                }

                // The OTHER [MapProperty] per-member modifiers are equally untranslatable, and were previously
                // dropped in silence: the rename still bound, so completeness was satisfied and nothing was
                // reported, while .Map applied the modifier and .Project did not — the same mapper yielding
                // different data depending on which method you called. Same rule as Use= above.
                if (UntranslatableModifierReason(extrasByTarget, tgtName) is { } modifierReason)
                {
                    RefuseWhatIsAsked(tgtName, modifierReason, "MapProperty");
                    continue;
                }

                if (keepDefaultAlone.Contains(tgtName))
                {
                    diagnostics.Add(KeepDefaultMatchesNothing(tgtName, NothingLeavesItUnassigned, location));
                }

                // Resolve the source, supporting a dotted path (e.g. "Colour.Code") for value-object /
                // nested-scalar flattening — matching the class-model [MapProperty] dotted-path feature.
                // The projection accessor "__s.Colour.Code" is built verbatim below; the walk is only here to
                // find the leaf type and validate each hop is a readable member.
                //
                // The nullable-hop answer is deliberately NOT taken: DWARF044 warns that dereferencing a null
                // interior throws, which is true in emitted C# and false here — the provider translates the path
                // to a join that yields null. Same walk, different consequence.
                MemberFacts.TryResolvePath(sourceType,
                    srcName,
                    compilation,
                    ProjectionPublicOnly,
                    out var sm,
                    out _,
                    out _);

                if (sm is null)
                {
                    if (MemberFacts.TryResolvePath(sourceType, srcName, compilation, options.AllowNonPublic, out _, out _, out _))
                    {
                        RefuseWhatIsAsked(tgtName,
                            $"the source member '{srcName}' is non-public and AllowNonPublic is not honoured by projection (an expression tree is built " +
                            "from the public surface); map this member at runtime, or make the source member public",
                            "MapProperty");
                    }
                    else
                    {
                        diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.MapPropertyUnknownSource, location, srcName));
                    }

                    continue;
                }

                if (allowNull)
                {
                    req.AllowedNulls[place.Path + tgtName] = false;
                }

                string? Read(ITypeSymbol type)
                {
                    return ResolveProjectionExpr(sm, type, place.OfMember(tgtName, srcName), req, diagnostics);
                }

                // A parameter's expression goes into the constructor CALL, never into an initializer beside it:
                // an init-only member cannot be assigned after the constructor that already set it, and emitting
                // both produced `new T(x) { Same = x }`. The exception is a member C# requires there.
                if (ctorParam is not null && Read(ctorParam.Type) is { } argument)
                {
                    ctorArgExprs[ctorParam.Name] = argument;
                }

                if (isInitialized && Read(tgtType) is { } value)
                {
                    result.Add(new ProjectionMemberMap(tgtName, value));
                }
            }

            // ── [MapValue] ───────────────────────────────────────────────────────
            // After the explicit maps and before AUTO matching, which is where ResolveMembers reads it, and the
            // position is part of the contract rather than a convenience: a [MapValue]'d target counts as mapped
            // and suppresses DWARF001 at both endpoints, and a [MapValue] that outranked a [MapProperty] at one
            // endpoint and not the other would make .Project disagree with .Map about which directive wins.
            //
            // The validation is the create map's own, hoisted rather than copied — see ValidateMapValueTarget.
            // What differs here is only what this endpoint can SEE: the public-only writable set, the projection
            // source lookup, and the constructor the projection actually calls.
            foreach (var mv in said.Values)
            {
                if (IsSetByMapsAlone(mv.Target))
                {
                    EmitDwarf028(diagnostics, location, place.Path + mv.Target, setByMapsAlone);
                    continue;
                }

                if (ValidateMapValueTarget(mv.Target,
                        handled,
                        ignores,
                        ctorParams.Contains,
                        writableByName,
                        // The projection lookup is already keyed the way this pair matches and carries the real
                        // source name — the spelling [MapIgnoreSource] is read under, here and for source coverage.
                        // Under AutoMatchMembers = false a name matches nothing, so there is none.
                        name => !options.ExplicitOnly
                                && sources.TryGetValue(name, out var shadowed)
                                && !said.IgnoredSources.Contains(shadowed.Name)
                            ? shadowed.Name
                            : null,
                        location,
                        diagnostics) is not { } mvTgtType)
                {
                    continue;
                }

                if (mv.IsConstant)
                {
                    if (!TryRenderMapValueConstant(mv.ConstLiteral, mv.Value, mvTgtType, compilation, out var literal, out var why))
                    {
                        diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.MapValueTypeMismatch,
                            location,
                            why));
                        continue;
                    }

                    // A constant is the one thing every query provider translates without help: it becomes a
                    // literal in the SELECT. Nothing is read from the destination, so the object-initializer
                    // argument that makes SkipNullSourceMembers untranslatable here does not reach it.
                    result.Add(new ProjectionMemberMap(mv.Target, literal));
                }
                else if (mv.Use is not null)
                {
                    // Refused, not dropped, and for the reason every other Use= at this endpoint is refused: a
                    // provider translates an expression tree into a query and cannot call back into managed code
                    // to ask what the value should be. Same wording shape as the [MapProperty(Use=)] refusal
                    // twenty lines up, so a caller who hits both is not told two different stories.
                    RefuseWhatIsAsked(mv.Target,
                        "[MapValue(Use = ...)] is not translatable in projection (a query provider cannot call a " + "method inside an expression tree); assign a constant instead, or map this member at " + "runtime",
                        "MapValue");
                }
                else
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.MapValueInvalid,
                        location,
                        $"[MapValue] for '{mv.Target}' provides neither a constant value nor Use="));
                }
            }

            // ── Constructor projection ───────────────────────────────────────────

            if (usesCtorProjection)
            {
                // ConstructorSelector ran ONCE, at the decision above, and its answer IS `projectionCtor`. It
                // used to be called a second time here with its return value DISCARDED, beside a local
                // widest-wins pick — so [DwarfMapperConstructor] was consulted, answered, and thrown away, and
                // the only thing the call still did was raise DWARF025/DWARF026 for a shape the emitter then
                // ignored. Two decisions that had to agree became one that cannot disagree.
                if (projectionCtor is null)
                {
                    // Round 37 C-27: the initializer below would be empty, so a struct that holds something would be
                    // projected as its default for every row. An object inside is refused in any case.
                    if (!place.IsInside && !MemberFacts.IsUnwritableStruct(targetType, compilation, ProjectionPublicOnly))
                    {
                        return result;
                    }

                    EmitDwarf028(diagnostics,
                        location,
                        place.IsInside ? place.Member : targetType.Name,
                        $"{(place.IsInside ? "nested" : "destination")} type '{TypeNames.Identity(targetType)}' has no writable members and no usable constructor");
                    return null;
                }

                RefuseLeftOutArguments(projectionCtor, ctorDirectives, ctorArgTargets, req, diagnostics);
                if (options.ExplicitOnly)
                {
                    // As below for a member. A call in an expression tree is given every argument, so none can be skipped.
                    foreach (var parameter in projectionCtor.Parameters)
                        if (!ctorArgTargets.Contains(parameter.Name) && SourcesOfAParameter(parameter.Name, sources) is { Count: 1 } matched)
                        {
                            ctorArgTargets.Add(parameter.Name);
                            req.Given.Add((parameter.Name, null));
                            diagnostics.Add(MatchedByName(matched[0].Name, parameter, ctorDirectives.MemberSetBy(parameter), true, home, location));
                        }
                }

                var ctorExpr = ResolveProjectionCtorExpr(
                    projectionCtor,
                    sources,
                    req,
                    diagnostics,
                    ctorArgExprs,
                    ctorArgTargets);
                if (ctorExpr is null)
                {
                    return null;
                }

                // The constructor call leads; anything the constructor did not take follows it as an object
                // initializer, which the emitter appends. R18-32: this used to RETURN here, so an init-only
                // member outside the parameter list was dropped without a word — assigned through .Map, absent
                // through .Project, no diagnostic either way.
                result.Insert(0, new ProjectionMemberMap("", ctorExpr));
                // What the constructor set, the member loop below must not assign a second time: a record's positional parameter
                // also surfaces as an init PROPERTY. Only a member C# requires in the initializer as well is left to it.
                handled.UnionWith(ctorDirectives.NamesOf(projectionCtor).Except(requiredMustInitialize, StringComparer.Ordinal));
            }

            foreach (var target in writableMembers)
            {
                if (handled.Contains(target.Name))
                {
                    continue;
                }

                if (ignores.Contains(target.Name))
                {
                    // CS9035 in the generated file, as it would be for .Map (ResolveAutoMatchedMembers).
                    if (Instead(target.Name) is var instead and not InsteadOfAMap.AnIgnore)
                    {
                        diagnostics.Add(place.Report(IgnoredRequired(target.Name, instead, home, location)));
                    }

                    continue;
                }

                if (!sources.TryGetValue(target.Name, out var src))
                {
                    // A source member MAY exist and simply be non-public. The runtime path would bind it under
                    // [DwarfMapper(AllowNonPublic = true)]; projection enumerates public members only, so the
                    // generic "no matching source member" would send the reader hunting for a member that is
                    // plainly there. Name the real reason instead.
                    const string readByMapsAlone = "the matching source member is non-public and AllowNonPublic is not honoured by projection (an " +
                                                   "expression tree is built from the public surface); map this member at runtime, or make the source member public";
                    if (options.AllowNonPublic && ReadableMembers(sourceType, compilation, true).Any(m => comparer.Equals(m.Name, target.Name)))
                    {
                        EmitDwarf028(diagnostics, location, place.Path + target.Name, readByMapsAlone);
                        continue;
                    }

                    // A [Flatten]ed leaf, in exactly the position ResolveMembers consults one: AFTER a direct
                    // source member of the same name and BEFORE the unmapped-member report. The precedence is
                    // not a choice made here — a flatten that outranked a direct member would make .Project
                    // disagree with .Map about which source wins, which is the class of defect this whole
                    // resolver's comments are about.
                    var flatMatches = new List<(string Root, string Leaf, ITypeSymbol LeafType)>();
                    var isFlattenedByMapsAlone = false;
                    foreach (var fi in flattenInfos)
                    foreach (var leaf in fi.Leaves.Where(leaf => comparer.Equals(leaf.Name, target.Name)))
                        if (MemberFacts.TryResolvePath(sourceType, fi.Root + "." + leaf.Name, compilation, ProjectionPublicOnly, out var leafType, out _, out _))
                        {
                            flatMatches.Add((fi.Root, leaf.Name, leafType));
                        }
                        else
                        {
                            isFlattenedByMapsAlone = true;
                        }

                    if (flatMatches.Count > 1)
                    {
                        diagnostics.Add(place.Report(new DiagnosticInfo(DiagnosticDescriptors.AmbiguousFlatten,
                            location,
                            target.Name)));
                        continue;
                    }

                    if (flatMatches.Count == 1)
                    {
                        var fm = flatMatches[0];
                        if (IsRefusedAsAMatchByName(fm.Root + "." + fm.Leaf, target.Name))
                        {
                            continue;
                        }

                        // The root counts as READ, as that of a dotted [MapProperty] does: a flattened
                        // member is the root's data arriving under another name, so source-coverage must not
                        // then report the root as consumed by nothing.
                        req.Given.Add((target.Name, fm.Root + "." + fm.Leaf));
                        var flatExpr = ResolveProjectionExpr(fm.LeafType, target.Type, place.OfMember(target.Name, fm.Root + "." + fm.Leaf), req, diagnostics);
                        if (flatExpr is not null)
                        {
                            result.Add(new ProjectionMemberMap(target.Name, flatExpr));
                        }

                        continue;
                    }

                    if (isFlattenedByMapsAlone)
                    {
                        EmitDwarf028(diagnostics, location, place.Path + target.Name, readByMapsAlone);
                        continue;
                    }

                    req.Given.Add((target.Name, null));
                    diagnostics.Add(NothingIsMappedTo(target.Name, Instead(target.Name), home, location));
                    continue;
                }

                // [DwarfMapper(AutoMatchMembers = false)] is a TRUST BOUNDARY, not a convenience toggle: it is
                // the anti-over-posting guard (OWASP API6). It was honoured by the runtime resolver and ignored
                // here, so the same mapper refused the implicit wire through .Map and performed it through
                // .Project — a security control that silently did not apply at one endpoint. Explicit
                // [MapProperty]/[MapValue]/[MapIgnore] have already been handled above; only the implicit
                // by-name wire is blocked, matching ResolveMembers exactly.
                if (IsRefusedAsAMatchByName(src.Name, target.Name))
                {
                    continue;
                }

                // [DwarfMapper(SkipNullSourceMembers = true)] cannot be honoured inside an expression tree: the
                // runtime emitter guards the assignment with `if (src.X is not null) …` so the target keeps its own
                // default, which a projection's object initializer has no way to express — it always assigns, so a
                // null source would overwrite that default with null. Reported PER AFFECTED MEMBER, using the same
                // eligibility the runtime uses (nullable source + a target it could actually have deferred), so
                // members the option never touched stay quiet.
                if (options.SkipNullSourceMembers && (src.Type.IsReferenceType || IsNullableValue(src.Type, out _)) && deferrableTargets.Contains(target.Name))
                {
                    EmitDwarf028(diagnostics,
                        location,
                        place.Path + target.Name,
                        "SkipNullSourceMembers is not translatable in projection (an object initializer always " + "assigns, so a null source would overwrite the target's default instead of keeping it); " +
                        "map this member at runtime, or drop the option for this mapper" + OrOnAQuery(req.Query is { } speaker && ReadMapNullSkip(speaker.GetAttributes()) is not null, "[MapNullSkip(false)]"));
                    continue;
                }

                req.Given.Add((target.Name, src.Name));
                var inlineExpr = ResolveProjectionExpr(src.Type, target.Type, place.OfMember(target.Name, src.Name), req, diagnostics);
                if (inlineExpr is not null)
                {
                    result.Add(new ProjectionMemberMap(target.Name, inlineExpr));
                }
            }

            return HasErrorSince(diagnostics, start) ? null : result;

            bool IsRefusedAsAMatchByName(string source, string member)
            {
                if (!options.ExplicitOnly)
                {
                    return false;
                }

                req.Given.Add((member, null));
                diagnostics.Add(MatchedByName(source, member, Instead(member), home, location));
                return true;
            }

            // One that a parameter sets has been given its argument by then, or the object is refused.
            InsteadOfAMap Instead(string member)
            {
                return !setsRequiredMembers && IsRequiredMember(targetType, member) ? InsteadOfAMap.AValue : InsteadOfAMap.AnIgnore;
            }
        }

        private static bool HasErrorSince(List<DiagnosticInfo> diagnostics, int start)
        {
            return diagnostics.Skip(start).Any(d => d.IsError);
        }

        private static string PairOf(ITypeSymbol source, ITypeSymbol target)
        {
            return TypeNames.Identity(source) + " -> " + TypeNames.Identity(target);
        }

        /// <summary>
        ///     Resolve a single inline projection expression for a source→target type pair.
        ///     Returns the inline C# expression string (pure, no helper calls), or null when
        ///     DWARF028 has been emitted (unsafe construct).
        ///     SAFE:
        ///     1. Direct-assignable (implicit conversion incl. widening numeric).
        ///     2. Enum by-value cast: (TgtEnum)srcExpr.
        ///     3. Nested named object: new TgtType { M1 = ..., M2 = ... } (recursive).
        ///     4. Collection (projection-translatable): .Select(...).ToList()/.ToArray()/lazy.
        ///     UNSAFE → DWARF028:
        ///     - Narrowing numeric (CreateChecked path).
        ///     - String↔T parsable (IParsable/IFormattable path).
        ///     - Enum by-name (switch path).
        ///     - Non-translatable collection target (HashSet/ISet/immutable/dict).
        ///     - Depth > ProjectionMaxDepth.
        ///     - No translatable conversion found.
        /// </summary>
        /// <param name="srcType">The source type of this leg of the projection.</param>
        /// <param name="tgtType">The destination type this expression must produce.</param>
        /// <param name="place">
        ///     Where the value stands: what reads its source, and the member that it fills. That is quoted by every <c>DWARF028</c>
        ///     raised beneath it, so a refusal deep inside a collection still names the member the reader actually wrote.
        /// </param>
        /// <param name="req">
        ///     The projection method's read-only facts, as <see cref="ProjectionRequest" /> documents them. This is the method that passes it
        ///     down: every nested-object and constructor resolver it reaches receives the same instance.
        /// </param>
        /// <param name="diagnostics">
        ///     Diagnostic sink. A construct no query provider can translate appends <c>DWARF028</c> with the
        ///     specific reason and returns <see langword="null" />; the caller then drops the whole method rather
        ///     than emit a projection missing a member.
        /// </param>
        private static string? ResolveProjectionExpr(
            ITypeSymbol srcType,
            ITypeSymbol tgtType,
            ProjectionPlace place,
            ProjectionRequest req,
            List<DiagnosticInfo> diagnostics)
        {
            // ── Depth guard ───────────────────────────────────────────────────────
            if (place.Depth > ProjectionMaxDepth)
            {
                EmitDwarf028(diagnostics,
                    req.Location,
                    place.Member,
                    $"projection nesting depth exceeded {ProjectionMaxDepth}; split into a runtime mapper");
                return null;
            }

            // ── DWARF113: a union on either side of a differing pair, before any path treats it as a struct ──
            if (UnionRefusal(srcType, tgtType, place.Member, req.Compilation, true) is { } unionMessage)
            {
                diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.UnionTypeNotMapped, req.Location, unionMessage));
                return null;
            }

            // ── Pre-check: collection/dictionary targets BEFORE implicit-conversion ──
            // EF Core cannot translate HashSet/Dictionary/immutable collection projections even
            // when source==target (same type is directly assignable but NOT SQL-translatable).
            // We must check collection-shaped types BEFORE the HasImplicitConversion fast-path.
            //
            // A struct is a collection with a '?' too, as it is for .Map: left to the paths below, its null became a null by
            // the rule for nullable values, or was boxed into an interface that promises there is none (round 37 C-35).
            var srcCollection = CollectionIn(srcType, tgtType);
            if (CollectionConverter.TryResolve(srcCollection,
                    tgtType,
                    out var srcElem,
                    out var tgtElem,
                    out var shape))
            {
                if (!CollectionConverter.IsTargetKindTranslatable(shape.Target))
                {
                    var tgtTypeName = tgtType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                    EmitDwarf028(diagnostics,
                        req.Location,
                        place.Member,
                        $"collection type '{tgtTypeName}' is not translatable in projection (HashSet/ISet/immutable/Dictionary targets are not supported by EF Core)");
                    return null;
                }

                // Translatable collection: emit .Select(...).ToList()/.ToArray()/lazy
                var element = place.OfElement();
                // C4: propagate comparer into element expression resolver.
                var elemExpr = ResolveProjectionExpr(srcElem, tgtElem, element, req, diagnostics);
                if (elemExpr is null)
                {
                    return null; // DWARF028 already emitted
                }

                // Use fully-qualified Enumerable.Select to avoid needing 'using System.Linq' in generated code.
                var srcElemFqn = TypeNames.Declared(srcElem);
                var tgtElemFqn = TypeNames.Declared(tgtElem);
                var srcItems = IsNullableValue(srcType, out _) ? place.Source + ".Value" : place.Source;
                var selectCall =
                    $"global::System.Linq.Enumerable.Select<{srcElemFqn}, {tgtElemFqn}>({srcItems}, {element.Source} => {elemExpr})";
                var collectionExpr = shape.Target switch
                {
                    CollectionConverter.TargetKind.Array =>
                        $"global::System.Linq.Enumerable.ToArray<{tgtElemFqn}>({selectCall})",
                    CollectionConverter.TargetKind.IEnumerable =>
                        selectCall, // lazy, no terminal
                    _ =>
                        $"global::System.Linq.Enumerable.ToList<{tgtElemFqn}>({selectCall})"
                };
                // Guard the source collection with a null-conditional ternary ONLY when it may actually be
                // null (nullable-annotated, nullable-oblivious or a Nullable<T>). A non-nullable source needs no guard —
                // guarding it would assign null to a non-nullable target (CS8601). EF translates the ternary.
                if (!ProjectionSourceMayBeNull(srcType))
                {
                    return collectionExpr;
                }

                // I19: WHICH VALUE the guard's null arm yields is NullCollections, and this endpoint used to
                // answer it without asking — always `null`, whatever the mapper had configured. The effective
                // rule is the SAME LINE the runtime endpoint computes (MapperExtractor.Conversions, the
                // `nullAsNull && IsNullableReferenceType(tgtType)` gate): AsNull propagates the null only when
                // the target member can HOLD it, and degrades to AsEmpty when it cannot. Reading the option
                // here is what makes the two endpoints agree; computing it the same way is what keeps them
                // agreeing in an oblivious (`#nullable disable`) context, where BOTH degrade.
                if (req.Options.NullAsNull && IsNullableReferenceType(tgtType))
                {
                    return $"{NullGuardOperand(place.Source, srcType)} == null ? null : {collectionExpr}";
                }

                // AsEmpty — the documented default (docs/options.md, `NullCollections`: "Null source collection
                // → AsEmpty (never throws)"). The empty arm is chosen per target kind so the two arms have the
                // SAME static type and the conditional needs no cast: `List<T>` both sides, `T[]` both sides,
                // `IEnumerable<T>` both sides. No new construct class enters the tree beyond an empty
                // materialisation — the ternary itself is the one this endpoint already emitted here.
                var emptyExpr = shape.Target switch
                {
                    CollectionConverter.TargetKind.Array =>
                        $"global::System.Array.Empty<{tgtElemFqn}>()",
                    CollectionConverter.TargetKind.IEnumerable =>
                        $"global::System.Linq.Enumerable.Empty<{tgtElemFqn}>()",
                    _ =>
                        $"new global::System.Collections.Generic.List<{tgtElemFqn}>()"
                };
                return $"{NullGuardOperand(place.Source, srcType)} == null ? {emptyExpr} : {collectionExpr}";
            }

            // ── Pre-check: Dictionary targets (always non-translatable in projection) ──
            // Check before HasImplicitConversion to catch same-type dictionary members.
            if (DictionaryConverter.TryResolve(srcCollection,
                    tgtType,
                    out _,
                    out _,
                    out _,
                    out _,
                    out _,
                    out _))
            {
                EmitDwarf028(diagnostics,
                    req.Location,
                    place.Member,
                    "Dictionary targets are not translatable in projection; map at runtime");
                return null;
            }

            // ── 1. Direct-assignable (implicit — covers widening numeric, same-type, etc.) ──
            if (HasImplicitConversion(req.Compilation, srcType, tgtType))
            {
                if (IsConvertedElementByElement(req.Compilation, srcType, tgtType))
                {
                    EmitDwarf028(diagnostics,
                        req.Location,
                        place.Member,
                        "a tuple is converted element by element, which an expression tree cannot express; give both sides the same element types, or map at runtime");
                    return null;
                }

                // ...but "C# will assign it" is not "the product has no opinion about it". Cross-category numeric
                // (long → double, int → float) is implicit in C# and LOSSY, and it is the one lossy kind that
                // reaches this line: narrowing and parse/format have no implicit conversion, so they fall through
                // to the DWARF028 refusals below. The .Map endpoint has always reported it here — a Warning by
                // default, an Error under ImplicitConversions = false — and this endpoint reported nothing at
                // either severity (TASKS.md I20).
                //
                // The remedy is the SAME emitter the runtime endpoint calls, not a projection-flavoured one:
                // the endpoints have to agree on WHETHER THE BUILD BREAKS, which is the whole content of the
                // option, and two emitters are two things that can disagree. Deliberately NOT a DWARF028: that
                // id means "a query provider cannot translate this", which is FALSE here — a widening cast is
                // the most translatable thing there is — and refusing under the permissive default would be a
                // capability regression at one endpoint, which is the branch I19 rejected for NullCollections.
                //
                // Deliberately NOT scoped to the method either (no DiagnosticInfo.ScopedToMethod, no DWARF096).
                // I14's rule: a DWARF028 describes THIS endpoint's translatability and is confined to the
                // projection, while every other error describes the SOURCE MODEL and is equally true of the .Map
                // methods over the same pair. A lossy type pair is the second kind — the class dies, exactly as
                // it already does when a .Map method sits beside the projection over that pair.
                if (NumericConverter.IsCrossCategoryLossy(srcType, tgtType))
                {
                    EmitImplicitConversionDiag(diagnostics,
                        req.Location,
                        place.Member,
                        srcType,
                        tgtType,
                        "cross-category numeric",
                        req.Options.ImplicitConversions,
                        true);
                }

                if (NullRefIntoNonNullableRef(srcType, tgtType))
                {
                    // Same rule as the class endpoint (MemberMap.NullRefIntoNonNullable): a bare nullable access
                    // into a non-nullable member or constructor parameter is CS8601/CS8604 from inside the
                    // generated file, in an expression tree the consumer can edit even less than a method body.
                    // Null-forgiven here, and DWARF070 carries the signal against the DTO — once per source
                    // member per method, whichever binding (initializer or constructor) reached it first.
                    ReportForbiddenNull(place, req, diagnostics);
                    return place.Source + "!";
                }

                return place.Source;
            }

            // ── Anything else into a Nullable<U> ──────────────────────────────────
            // What is there becomes a U, which widens to the target by itself. Asked before the enums, whose rules are about
            // the U: a class into a struct and only that was lifted, at the end (round 37 P-14).
            // `S1? M` → `D1? M` where S1 is a class and D1 a struct is the re-kinded pair, the other way round: .Map lifts it (I7's
            // reverse genre, the NullableProjectRef handling). The lift is a CALL-SITE question at both endpoints, because a
            // value-typed inner expression has no way to answer null; here the call site is this ternary.
            if (!IsNullableValue(srcType, out _) && IsNullableValue(tgtType, out var liftedUnderlying))
            {
                // The annotation is STRIPPED for the recursion on purpose. The inner question is only "how does
                // an S1 become a D1", and the nested-object resolver adds its OWN null guard for a nullable
                // reference source — which, with a VALUE-type target below it, would produce
                // `x == null ? null : new D1 { … }`: two arms with no best common type (CS0173), nested inside
                // the guard this branch is about to add anyway. One guard, and it is this one.
                //
                // A method that gives the U? itself is one a map calls (round 37, V-08), so that is asked for where the query has a way of its own.
                var lifted = Guarded(AroundItsNull(srcType, tgtType, place, req, diagnostics),
                    ResolveProjectionExpr(srcType.WithNullableAnnotation(NullableAnnotation.NotAnnotated), liftedUnderlying, place, req, diagnostics));
                return lifted is null || IsForAMethod(srcType, tgtType, place, req, diagnostics) ? null : lifted;
            }

            // ── 2. Enum by-value cast (enum→enum) ─────────────────────────────────
            if (srcType.TypeKind == TypeKind.Enum && tgtType.TypeKind == TypeKind.Enum && req.EnumPolicy.Strategy == EnumStrategy.ByValue)
            {
                return Cast(srcType, tgtType, place, req, diagnostics);
            }

            // ── C6: enum↔integral inline cast (SQL-translatable as a direct cast) ──
            // enum→integral (e.g. Status→int): cast to the integral type.
            // integral→enum (e.g. int→Status): cast to the enum type.
            // Only emit when the conversion is widening or same-width (safe). Narrowing (enum:long→int)
            // would need CreateChecked — fall through to DWARF028 for that case.
            if (srcType.TypeKind == TypeKind.Enum && TypeInterfaces.IsIntegral(tgtType))
            {
                // Width-safety check on the enum's underlying integral type.
                if (EnumFitsIntegral(srcType, tgtType))
                {
                    return Cast(srcType, tgtType, place, req, diagnostics);
                }

                // Narrowing / lossy (e.g. enum:long→int, or unsigned-underlying enum:uint→int) — the source
                // underlying does not fit the target range and a projection can't do a checked cast.
                EmitDwarf028(diagnostics,
                    req.Location,
                    place.Member,
                    "enum→integral conversion is narrowing (the enum's underlying type does not fit the target integral type) and cannot be range-checked in a projection; map it at runtime");
                return null;
            }

            if (TypeInterfaces.IsIntegral(srcType) && tgtType.TypeKind == TypeKind.Enum)
            {
                // integral→enum: safe when source integral width ≤ enum underlying width.
                if (IntegralFitsEnum(srcType, tgtType))
                {
                    return Cast(srcType, tgtType, place, req, diagnostics);
                }

                // Narrowing / lossy (e.g. long→enum:int, or int→enum:uint sign change) — the source does not
                // fit the enum's underlying range and a projection can't do a checked cast.
                EmitDwarf028(diagnostics,
                    req.Location,
                    place.Member,
                    "integral→enum conversion is narrowing (the source does not fit the enum's underlying type) and cannot be range-checked in a projection; map it at runtime");
                return null;
            }

            // ── UNSAFE: enum by-name (enumPolicy == ByName, different enum types) ──
            // One enum that may be missing on the side of the source has no name to look for, only a null (asked about below).
            if ((srcType.TypeKind == TypeKind.Enum || tgtType.TypeKind == TypeKind.Enum) && !SymbolEqualityComparer.Default.Equals(Unwrapped(srcType), tgtType) && req.EnumPolicy.Strategy == EnumStrategy.ByName)
            {
                EmitDwarf028(diagnostics,
                    req.Location,
                    place.Member,
                    "enum by-name mapping is not translatable in projection; use EnumStrategy.ByValue or map at runtime");
                return null;
            }

            // ── UNSAFE: numeric narrowing (NumericConverter would fire: both integral, no implicit) ──
            if (TypeInterfaces.IsIntegral(srcType) && TypeInterfaces.IsIntegral(tgtType))
            {
                EmitDwarf028(diagnostics,
                    req.Location,
                    place.Member,
                    "narrowing numeric conversion is not SQL-translatable (would need CreateChecked); map at runtime or use a widening target type");
                return null;
            }

            // ── UNSAFE: string↔T parsable (ParsableConverter would fire) ─────────
            if ((srcType.SpecialType == SpecialType.System_String && tgtType.TypeKind != TypeKind.Enum && TypeInterfaces.ImplementsIParsable(req.Compilation, tgtType)) ||
                (tgtType.SpecialType == SpecialType.System_String && srcType.SpecialType != SpecialType.System_String && srcType.TypeKind != TypeKind.Enum && IsStringFormattable(srcType)))
            {
                EmitDwarf028(diagnostics,
                    req.Location,
                    place.Member,
                    "string parse/format is not translatable in projection (IParsable/IFormattable); map at runtime");
                return null;
            }

            // ── 3. Nested named object (recursive) ───────────────────────────────
            if (srcType is INamedTypeSymbol namedSrc && tgtType is INamedTypeSymbol namedTgt && IsMappableObjectPair(req.Compilation, srcType, namedTgt))
            {
                // [DwarfMapper(AutoNest = false)] means "do not synthesize nested pairs I did not ask for". The
                // runtime resolver refuses with DWARF005; projection auto-nested regardless, so the two endpoints
                // disagreed about whether a nested member was mapped at all. Report the same diagnostic the
                // runtime reports, so turning auto-nesting off means the same thing everywhere.
                if (!req.Options.AutoNest)
                {
                    diagnostics.Add(new DiagnosticInfo(
                        DiagnosticDescriptors.NoImplicitConversion,
                        req.Location,
                        place.Member));
                    return null;
                }

                // DWARF121, as the runtime resolver's auto-nest arm: an [InlineArray] struct built member by member keeps
                // element 0 at most (round 37 P-03). One inline array type on both sides was assigned at step 1.
                if (InlineArrayRefusal(namedSrc, namedTgt, place.Member, InlineArrayProjectionRemedy) is { } inlineArrayMessage)
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.InlineArrayNotMapped, req.Location, inlineArrayMessage));
                    return null;
                }

                return ResolveProjectionNestedObjectExpr(namedSrc, namedTgt, place, req, diagnostics);
            }

            // ── Nullable-value source T? → a target that CAN hold null, or one that cannot ───────────────────────
            // The null is asked about first: where it is refused, nothing is said of the value. A map can hand the null on to a method as well
            // (round 37, V-01), so that is asked for where the query has a way of its own: of the two types as they are written, so of a target that
            // is a Nullable<U> no more than the U is asked for here.
            if (IsNullableValue(srcType, out var srcUnderlying))
            {
                return AroundItsNull(srcType, tgtType, place, req, diagnostics) is { } guard &&
                       ResolveProjectionExpr(srcUnderlying, Unwrapped(tgtType), place with { Source = place.Source + ".Value" }, req, diagnostics) is { } value &&
                       !IsForAMethod(srcType, tgtType, place, req, diagnostics)
                    ? Guarded(guard, value)
                    : null;
            }

            // ── Fallback: no translatable conversion found ────────────────────────
            EmitDwarf028(diagnostics,
                req.Location,
                place.Member,
                "no translatable conversion found; map at runtime instead");
            return null;
        }

        /// <summary>
        ///     The value at <paramref name="place" /> as the <paramref name="target" /> that has its number, or <see langword="null" /> where a map
        ///     hands it to a method instead.
        /// </summary>
        private static string? Cast(ITypeSymbol source, ITypeSymbol target, ProjectionPlace place, ProjectionRequest req, List<DiagnosticInfo> diagnostics)
        {
            return IsForAMethod(source, target, place, req, diagnostics) ? null : $"({TypeNames.Emitted(target)}){place.Source}";
        }

        /// <summary>
        ///     C6 helper: returns true when a cast from <paramref name="src" /> to <paramref name="tgt" /> is
        ///     widening or same-width (thus safe as a direct inline cast in SQL projection).
        ///     Both must be integral types.
        /// </summary>
        internal static bool IsWideningOrSameWidth(ITypeSymbol src, ITypeSymbol tgt)
        {
            // (bit width, isSigned) per integral type. Honours the enum's ACTUAL underlying type
            // (byte/short/uint/long/…), not a fixed int assumption.
            static bool IntegralInfo(ITypeSymbol t, out int width, out bool signed)
            {
                switch (t.SpecialType)
                {
                    case SpecialType.System_Byte:
                        width = 8;
                        signed = false;
                        return true;

                    case SpecialType.System_SByte:
                        width = 8;
                        signed = true;
                        return true;

                    case SpecialType.System_UInt16:
                        width = 16;
                        signed = false;
                        return true;

                    case SpecialType.System_Int16:
                        width = 16;
                        signed = true;
                        return true;

                    case SpecialType.System_UInt32:
                        width = 32;
                        signed = false;
                        return true;

                    case SpecialType.System_Int32:
                        width = 32;
                        signed = true;
                        return true;

                    case SpecialType.System_UInt64:
                        width = 64;
                        signed = false;
                        return true;

                    case SpecialType.System_Int64:
                        width = 64;
                        signed = true;
                        return true;

                    default:
                        width = 0;
                        signed = false;
                        return false;
                }
            }

            if (!IntegralInfo(src, out var sw, out var ss))
            {
                return false;
            }

            if (!IntegralInfo(tgt, out var tw, out var ts))
            {
                return false;
            }

            // A plain (unchecked) cast src→tgt is lossless — safe to inline in a projection that can't do a
            // checked conversion — ONLY when the target's representable range fully contains the source's:
            //   • same signedness    → target width must be ≥ source width  (short→int, uint→ulong)
            //   • unsigned → signed  → target needs a strictly wider type for the sign bit  (byte→short, uint→long)
            //   • signed → unsigned  → never lossless (source may be negative)
            // Anything else (e.g. uint→int, ushort→short, long→int) is narrowing and falls through to DWARF028.
            if (ss == ts)
            {
                return tw >= sw;
            }

            if (!ss && ts)
            {
                return tw > sw;
            }

            return false;
        }

        /// <summary>
        ///     How a projected target is BUILT: by member initializer, or by a constructor call — and if so
        ///     which constructor. The ONE answer, for the top-level projection and for every nested one.
        ///     <para>
        ///         It runs <see cref="ConstructorSelector" />, the same policy the create map, the span map, the
        ///         async stream and the co-located host all run, which is what makes
        ///         <c>[DwarfMapperConstructor]</c> mean the same thing at this endpoint as at those. Before this
        ///         existed the projection had TWO hand-written constructor picks — one at the top level, one for
        ///         nested objects, each a widest-arity <c>FirstOrDefault</c> — and neither asked the selector,
        ///         so the directive was accepted, ignored and unreported at both. The top-level site did call
        ///         <c>Select</c>, and DISCARDED its return value, which is the same defect wearing the answer.
        ///     </para>
        ///     <para>
        ///         Member-init is preferred exactly where it is expressible: the target must have members to set
        ///         (<paramref name="writableMemberCount" />) AND a public parameterless constructor for EF Core
        ///         to materialise through. Positional records and other constructor-only types have neither, and
        ///         must project through a constructor whatever the selector's default preference is — which is
        ///         why a parameterless answer from the selector is not the end of the question here. That
        ///         fallback is the widest public constructor, i.e. exactly what this endpoint did before, kept so
        ///         that a target the selector answers "parameterless" for still projects the way it always has.
        ///     </para>
        ///     <para>
        ///         Public-only (<see cref="ProjectionPublicOnly" />), matching this file's member enumeration: a
        ///         constructor the query provider cannot call is not one this endpoint can project through.
        ///     </para>
        /// </summary>
        /// <param name="targetType">The type being projected INTO — the one whose construction is decided here.</param>
        /// <param name="sourceType">
        ///     The projection's source type, handed to the selector so its satisfiability narrowing can ask whether
        ///     a candidate's parameters have anywhere to come from.
        /// </param>
        /// <param name="writableMemberCount">
        ///     How many members of the target member-init could set. Zero means member-init cannot express the
        ///     mapping at all, however the target is constructed.
        /// </param>
        /// <param name="req">
        ///     The projection method's read-only facts: the compilation the selector's accessibility checks run against, and the
        ///     declaration site its <c>DWARF025</c> / <c>DWARF026</c> are reported at.
        /// </param>
        /// <param name="diagnostics">
        ///     Diagnostic sink, passed straight through to the selector — this function raises nothing of its own.
        /// </param>
        /// <param name="directives">
        ///     What is said about constructor parameters, so selection scores one fed only by a rename as
        ///     satisfiable and one whose member is ignored or retired as not.
        /// </param>
        /// <returns>
        ///     <c>Ok</c> is <see langword="false" /> when selection reported a blocking <c>DWARF025</c> /
        ///     <c>DWARF026</c> and has no constructor to offer; the caller must stop rather than resolve members
        ///     on top of it. <c>Ctor</c> is the parameterless one when <c>UsesCtorProjection</c> is
        ///     <see langword="false" />, and may be <see langword="null" /> WITH it, for a constructor-only target that has no
        ///     usable constructor — the caller reports that in its own words.
        /// </returns>
        private static (bool Ok, bool UsesCtorProjection, IMethodSymbol? Ctor) ChooseProjectionConstructor(
            INamedTypeSymbol targetType,
            ITypeSymbol sourceType,
            int writableMemberCount,
            ProjectionRequest req,
            List<DiagnosticInfo> diagnostics,
            ConstructorDirectives directives)
        {
            var hasParameterlessCtor = targetType.InstanceConstructors.Any(c =>
                c.DeclaredAccessibility == Accessibility.Public && !c.IsStatic && c.Parameters.Length == 0);
            var memberInitIsExpressible = writableMemberCount > 0 && hasParameterlessCtor;

            var selected = ConstructorSelector.Select(req.Compilation,
                targetType,
                diagnostics,
                req.Location,
                out _,
                ProjectionPublicOnly,
                sourceType,
                directives);
            if (selected is null)
            {
                return (false, false, null);
            }

            // The selector's answer is a parameterless constructor and this target can be built by one, so
            // member-init it is. Asked of the constructor's ARITY rather than of the selector's
            // useObjectInitializerOnly flag, which is false for an ANNOTATED parameterless constructor: reading
            // the flag there sent the projection down the constructor path and it then fell through to the
            // widest overload, so [DwarfMapperConstructor] on `Dst()` projected as `new Dst(id, name)` while the
            // create map over the same pair mapped by initializer. The annotation cannot name one constructor
            // and get another.
            if (selected.Parameters.Length == 0 && memberInitIsExpressible)
            {
                return (true, false, selected);
            }

            // The selector named a constructor — because the target has no parameterless one, or because
            // [DwarfMapperConstructor] overrode the preference. Either way it is the answer.
            if (selected.Parameters.Length > 0)
            {
                return (true, true, selected);
            }

            // The selector's answer is a parameterless constructor, and member-init cannot carry this target.
            // Its answer is therefore not one this endpoint can use, so fall back to the widest public
            // constructor — what this endpoint chose here before, unchanged.
            return (true, true, targetType.InstanceConstructors
                .Where(c => c.DeclaredAccessibility == Accessibility.Public &&
                            !c.IsStatic &&
                            c.Parameters.Length > 0)
                .OrderByDescending(c => c.Parameters.Length)
                .FirstOrDefault());
        }

        /// <summary>
        ///     Whether every value of the enum <paramref name="enumType" /> survives a plain cast to
        ///     <paramref name="integral" />: its underlying type is the same width as the target or widens to it. False for
        ///     a type with no underlying type.
        /// </summary>
        /// <remarks>
        ///     The projection asks it only about real enums, which always have an underlying type, so "no underlying type"
        ///     is answered here once, where the unit test asks it, instead of as an inline null test at each cast that no
        ///     mapper can fail.
        /// </remarks>
        internal static bool EnumFitsIntegral(ITypeSymbol enumType, ITypeSymbol integral)
        {
            return enumType is INamedTypeSymbol { EnumUnderlyingType: { } underlying } && IsWideningOrSameWidth(underlying, integral);
        }

        /// <summary>The integral-to-enum twin of <see cref="EnumFitsIntegral" />.</summary>
        internal static bool IntegralFitsEnum(ITypeSymbol integral, ITypeSymbol enumType)
        {
            return enumType is INamedTypeSymbol { EnumUnderlyingType: { } underlying } && IsWideningOrSameWidth(integral, underlying);
        }

        /// <summary>
        ///     Whether C# hands a tuple over by converting its elements, each into its own type. No expression tree can hold that: the
        ///     compiler refuses it (CS8144), or lets it pass where both tuples are optional, and the tree throws when it is built (round 37 P-16).
        /// </summary>
        private static bool IsConvertedElementByElement(Compilation compilation, ITypeSymbol source, ITypeSymbol target)
        {
            return ((CSharpCompilation)compilation).ClassifyConversion(Unwrapped(source), Unwrapped(target)).IsTupleConversion;
        }

        /// <summary>
        ///     Reports that the null of <paramref name="place" /> goes where its type forbids one (DWARF070), unless a
        ///     <c>[MapProperty(AllowNull = true)]</c> accepts it for the member it names - for the member's OWN value, because an
        ///     element or nested-object access reuses the member's name on its way down, and a statement about the member must
        ///     never accept a null inside it.
        /// </summary>
        private static void ReportForbiddenNull(ProjectionPlace place, ProjectionRequest req, List<DiagnosticInfo> diagnostics)
        {
            if (place.Read is not null && req.AllowedNulls.ContainsKey(place.Member))
            {
                req.AllowedNulls[place.Member] = true;
                return;
            }

            diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.NullableRefSourceToNonNullableTarget,
                req.Location,
                place.Read is { } read ? NullSourceLabel(read) : NullSourceLabel(place.Member, NullSourceKind.CollectionElement),
                MemberName: place is { Read: not null, Depth: 0 } ? place.Member : null));
        }

        /// <summary>
        ///     What to write around the expression for a value that is there, for a null to stay one where the value can be missing: in front of it and
        ///     behind it, both empty where it cannot. <see langword="null" /> where the target has no place for the null, which is reported then.
        /// </summary>
        /// <param name="source">The type of the value.</param>
        /// <param name="target">What it becomes.</param>
        /// <param name="place">Where it stands.</param>
        /// <param name="req">Where to report.</param>
        /// <param name="diagnostics">What is reported.</param>
        private static (string Before, string After)? AroundItsNull(
            ITypeSymbol source,
            ITypeSymbol target,
            ProjectionPlace place,
            ProjectionRequest req,
            List<DiagnosticInfo> diagnostics)
        {
            // C5: a null-preserving HasValue ternary (SQL-translatable) instead of .Value, which throws on null.
            //
            // The gate asks TryGetNullableCapableTarget — CAN the destination store the null? — not
            // IsNullableValue, which asks the destination's KIND. Asking the kind is what made `S1? M` →
            // `D1? M` project when D1 happened to be a struct and be REFUSED with DWARF028 when D1 was a class
            // or a record, while .Map on the same mapper lifted all of them (TASKS.md I14; the runtime half of
            // the same confusion is I7). One question, one answer, at both endpoints.
            if (IsNullableValue(source, out _))
            {
                if (!TryGetNullableCapableTarget(target, out _))
                {
                    // int?→long (non-nullable target): REFUSED. This link needs a null decision, and NullStrategy —
                    // the option that makes it — never reaches the projection engine, so the emitted `.Value` ignored
                    // it: a mapper configured NullStrategy.SetDefault returned 0 from .Map and threw
                    // InvalidOperationException from .Project for the same input. Emitting `.Value` also pushes the
                    // failure to runtime inside a provider-translated query, where NULL semantics are the provider's,
                    // not ours. Refusing at build time keeps the null decision explicit and the two paths honest.
                    // Deliberately annotation-strict on the reference side, exactly as TryGetNullableCapableTarget
                    // is for .Map: an un-annotated (or oblivious) reference target is a promise that it holds no
                    // null, so the documented NullStrategy contract keeps governing it — and NullStrategy is the
                    // one thing this endpoint cannot express.
                    EmitDwarf028(diagnostics,
                        req.Location,
                        place.Member,
                        "a nullable source mapped to a target that cannot hold null needs a null decision, and " + "NullStrategy is not translatable in projection; make the target nullable, or map this " + "member at runtime");
                    return null;
                }

                // The cast is carried ONLY for a Nullable<U> target, where the two arms (U and the null
                // literal) have no best common type and CS0173 would follow. For a nullable-ANNOTATED
                // REFERENCE target the inner expression already has the target's own type and the null
                // literal converts to it, so the conditional's natural type IS the target.
                return ($"{place.Source}.HasValue ? " + (IsNullableValue(target, out _) ? $"({TypeNames.Emitted(target)})" : ""), " : null");
            }

            // A null-navigation ternary ONLY when the source may actually be null (nullable-
            // annotated or nullable-oblivious). A non-nullable source needs no guard (guarding it would
            // assign null to a non-nullable target — CS8603).
            if (!ProjectionSourceMayBeNull(source))
            {
                return ("", "");
            }

            var whenMissing = $"{NullGuardOperand(place.Source, source)} == null ? null";
            if (IsNullableValue(target, out _))
            {
                // The cast is required here: null and U have no best common type (CS0173).
                return ($"{whenMissing} : ({TypeNames.Emitted(target)})(", ")");
            }

            // ... and only when the TARGET slot can hold the null. A VALUE-type target cannot: the two arms
            // would be `null` and a struct, which has no best common type, and the generated file failed to
            // compile with CS0037 — silently, because the resolver reported nothing. The same
            // kind-instead-of-capability confusion I14/I7 name. Found by the I14
            // sibling hunt (round 23), not by sampling: this cell is `class Src { Nested? N }` →
            // `class Dst { NestedStruct N }`, which the type-graph generators mirror kinds across and so
            // never build. The honest answer is the refusal a nullable-VALUE source into a null-incapable
            // target already gets: .Map answers it by throwing per NullStrategy from inside the synthesized
            // helper, and NullStrategy is precisely what a provider-translated expression cannot express.
            // A nullable-ANNOTATED REFERENCE target keeps the long-standing ternary — it can hold the null.
            if (target.IsValueType)
            {
                EmitDwarf028(diagnostics,
                    req.Location,
                    place.Member,
                    $"a nullable source mapped to the value-type target '{TypeNames.Identity(target)}' needs a null decision, and " + "NullStrategy is not translatable in projection; make the target nullable, or map this " + "member at runtime");
                return null;
            }

            // A null where the type forbids one is reported, as that of a text is, when the source says that it can come. One that says
            // nothing of nulls promises nothing. Either way it is the null written here that the compiler would warn of (CS8601, CS8603, CS8604),
            // in a file that nobody can edit.
            if (NullRefIntoNonNullableRef(source, target))
            {
                ReportForbiddenNull(place, req, diagnostics);
            }

            return ($"{whenMissing}{(target.NullableAnnotation == NullableAnnotation.NotAnnotated ? "!" : "")} : ", "");
        }

        /// <summary>The expression for a value that is there with what <see cref="AroundItsNull" /> puts around it, or none when either was refused.</summary>
        private static string? Guarded((string Before, string After)? guard, string? value)
        {
            return guard is { } around && value is not null ? around.Before + value + around.After : null;
        }

        /// <summary>
        ///     Operand for a null guard inside a projection tree. Reference-typed operands are cast to object so the
        ///     guard is plain reference equality - never a call to a user-defined <c>operator ==</c>. Two distinct
        ///     failures follow from emitting the bare comparison:
        ///     <list type="bullet">
        ///         <item>
        ///             a record (or any type with one <c>operator ==</c>) compiles to
        ///             <c>Equal(method: op_Equality)</c> in an expression tree, so the guard becomes a USER METHOD CALL
        ///             that LINQ-to-objects executes and a SQL provider must recognise or fail to translate. Records
        ///             are the default shape for DTOs and EF complex types, so this sat in most generated projections;
        ///         </item>
        ///         <item>
        ///             a type declaring SEVERAL <c>operator ==</c> overloads has no unique best candidate against
        ///             <c>null</c>, and the generated projection then does not compile at all - CS0034, with no
        ///             DwarfMapper diagnostic to say why. Measured on round 30, pinned by ProjectionNullGuardTests.
        ///         </item>
        ///     </list>
        ///     Value-typed operands (<c>Nullable&lt;T&gt;</c>) keep <c>== null</c>, which is already a HasValue test and
        ///     has no user operator to bind to. <c>is null</c> is not an option here: pattern matching is illegal in
        ///     expression trees. The cast is to <c>object?</c>: the guard stands where a null can come, and a cast that promises
        ///     there is none is CS8600 in a file the consumer cannot edit.
        /// </summary>
        private static string NullGuardOperand(string expr, ITypeSymbol type)
        {
            return type.IsReferenceType ? "(object?)(" + expr + ")" : expr;
        }

        /// <summary>
        ///     Whether a projection source expression needs a null-navigation guard. A reference type needs one
        ///     only when it is nullable-annotated (<c>T?</c>) or nullable-oblivious (compiled with
        ///     <c>#nullable disable</c>). A NON-nullable-annotated reference is guaranteed non-null, so guarding it
        ///     would assign <c>null</c> to a (possibly non-nullable) target — a false CS8601/CS8603 in strict-
        ///     nullable hosts. This honours the consumer's own nullable annotations instead of guarding blindly.
        /// </summary>
        private static bool ProjectionSourceMayBeNull(ITypeSymbol type)
        {
            return type.IsReferenceType ? type.NullableAnnotation != NullableAnnotation.NotAnnotated : IsNullableValue(type, out _);
        }

        /// <summary>
        ///     Build an inline member-init expression for a nested object target.
        ///     For nullable reference source: emits null-navigation ternary.
        ///     For non-null / value-type source: emits plain member-init.
        /// </summary>
        /// <param name="srcType">The nested source object being read.</param>
        /// <param name="tgtType">
        ///     The nested destination object being built — by member initializer, or through a constructor when
        ///     <c>ChooseProjectionConstructor</c> says the target cannot be member-initialized.
        /// </param>
        /// <param name="place">Where it is built.</param>
        /// <param name="req">
        ///     The projection method's read-only facts, as <see cref="ProjectionRequest" /> documents them, still for the object that
        ///     holds this one.
        /// </param>
        /// <param name="diagnostics">
        ///     Diagnostic sink. A construct no query provider can translate appends <c>DWARF028</c> with the
        ///     specific reason and returns <see langword="null" />; the caller then drops the whole method rather
        ///     than emit a projection missing a member.
        /// </param>
        private static string? ResolveProjectionNestedObjectExpr(
            INamedTypeSymbol srcType,
            INamedTypeSymbol tgtType,
            ProjectionPlace place,
            ProjectionRequest req,
            List<DiagnosticInfo> diagnostics)
        {
            if (IsForAMethod(srcType, tgtType, place, req, diagnostics))
            {
                return null;
            }

            // A .Map gives the object to the map that takes it, be that one for a base type of it, so that one says what is written here.
            var others = OtherPairsTaking(req.Decls, srcType, tgtType, true);
            if (others.Count > 1)
            {
                EmitDwarf028(diagnostics,
                    req.Location,
                    place.Member,
                    $"{Named(srcType, tgtType)} has no map of its own, and more than one takes it: " +
                    string.Join(" and ", others.Select(other => Named(other.Source, other.Target))) +
                    "; declare a query or a map for exactly these types");
                return null;
            }

            if (others.Count == 1)
            {
                // Read as that map reads it, whose members the type can hide or implement out of sight, and given as the type asked for: a
                // constructor that takes the narrower type is another one.
                var (source, target) = others[0];
                ReportHooksPassedOver(srcType, tgtType, others[0], req, diagnostics);
                // Whether it may be missing is asked of what stands here, on either side.
                var made = ResolveProjectionNestedObjectExpr(
                    (INamedTypeSymbol)source.WithNullableAnnotation(srcType.NullableAnnotation),
                    (INamedTypeSymbol)target.WithNullableAnnotation(tgtType.NullableAnnotation),
                    place with { Source = $"(({TypeNames.Emitted(source)}){place.Source}!)" },
                    req,
                    diagnostics);
                return made is { } narrower && !SymbolEqualityComparer.Default.Equals(target, tgtType)
                    ? $"({TypeNames.Emitted(tgtType)}{(ProjectionSourceMayBeNull(srcType) && tgtType.NullableAnnotation != NullableAnnotation.NotAnnotated ? "?" : "")})({narrower})"
                    : made;
            }

            // A query has no calls: every object in it is written out, inside the one that holds it. One that leads back to its own
            // pair has no end, and one that does so in two members took twice the work at every level down.
            var pair = PairOf(srcType, tgtType);
            var hasBeenMet = req.Pairs.TryGetValue(pair, out var isBeingWritten);
            if (isBeingWritten)
            {
                EmitDwarf028(diagnostics,
                    req.Location,
                    place.Member,
                    $"it leads back to '{TypeNames.InAMessage(tgtType)}', which is being built already, and a query is " +
                    "written out in full, so this one would have no end; leave the member out with [MapIgnore], or map at runtime");
                return null;
            }

            // Nothing is written of a query that is refused, and what is wrong with this pair was said where it was met first.
            if (hasBeenMet && HasErrorSince(diagnostics, req.Since))
            {
                return null;
            }

            if (!RefuseWhatEveryMapRuns(srcType, tgtType, place.Member, req, diagnostics))
            {
                req.Pairs[pair] = false;
                return null;
            }

            // The object is written out here, so what the methods that map its pair say has to be followed here.
            var queries = QueriesFor(req.Decls, srcType, tgtType).ToList();
            var maps = DeclaredMapsFor(req.Decls, srcType, tgtType).ToList();
            if ((WhyNoneSpeaksForThePair(queries, "projected") ?? WhyNoneSpeaksForThePair(maps, "mapped")) is { } contradiction)
            {
                req.Pairs[pair] = false;
                EmitDwarf028(diagnostics, req.Location, place.Member, $"{Named(srcType, tgtType)} is {contradiction}");
                return null;
            }

            var query = queries.FirstOrDefault();
            var map = maps.FirstOrDefault();
            var skipsNulls = ResolveNullSkipInAQuery(req.Decls, query, map, srcType, tgtType, req.SkipsNulls);

            req.Pairs[pair] = true;
            var start = diagnostics.Count;
            var inner = req.At(place, query, skipsNulls);
            req.Inside.Add((srcType, tgtType, inner.Given));
            var members = ResolveProjectionMembers(srcType,
                tgtType,
                DirectivesInAQuery(req.Decls, query, map, srcType, tgtType, req.Options.AllowNonPublic),
                inner,
                diagnostics);
            req.Pairs[pair] = false;

            // What is said of the pair is as wrong here as where the pair was met before; what is wrong with a member differs by the way to it.
            if (hasBeenMet)
            {
                DiagnosticInfo.DropRepeats(diagnostics, start);
            }

            if (members is null)
            {
                return null;
            }

            return Guarded(AroundItsNull(srcType, tgtType, place, req, diagnostics), ObjectOf(tgtType, members));

            static string Named(ITypeSymbol source, ITypeSymbol target)
            {
                var (from, to) = TypeNames.PairInAMessage(source, target);
                return $"'{from}' to '{to}'";
            }
        }

        /// <summary>
        ///     A new object of the <paramref name="type" /> with what its <paramref name="members" /> are given: the constructor's call, or
        ///     <c>new T</c>, and what is assigned beside it.
        /// </summary>
        private static string ObjectOf(INamedTypeSymbol type, List<ProjectionMemberMap> members)
        {
            var call = members.Count > 0 && members[0].TargetName.Length == 0 ? members[0].InlineExpr : null;
            var assigned = string.Join(", ", members.Where(m => m.TargetName.Length > 0).Select(m => $"{m.EmitTargetName} = {m.InlineExpr}"));
            return call is null ? $"new {TypeNames.Emitted(type)} {{ {assigned} }}" : assigned.Length == 0 ? call : $"{call} {{ {assigned} }}";
        }

        /// <summary>
        ///     Reports every parameter of <paramref name="ctor" /> whose member the projection leaves out, unless
        ///     <paramref name="settled" /> has it, and adds it there. One without a default is missing from the call as it is for
        ///     <c>.Map</c> (DWARF079). One with a default is as well (DWARF028): an expression tree cannot leave an argument out.
        /// </summary>
        /// <param name="ctor">The constructor the projection calls.</param>
        /// <param name="directives">What leaves a member out: a <c>[MapIgnore]</c>, or <c>IgnoreObsoleteMembers</c>.</param>
        /// <param name="settled">The parameters a <c>[MapProperty]</c> names.</param>
        /// <param name="req">Where the object is built, and where to report.</param>
        /// <param name="diagnostics">What is reported.</param>
        private static void RefuseLeftOutArguments(
            IMethodSymbol ctor,
            ConstructorDirectives directives,
            HashSet<string> settled,
            ProjectionRequest req,
            List<DiagnosticInfo> diagnostics)
        {
            foreach (var p in ctor.Parameters)
            {
                var ignored = directives.IgnoredMember(p);
                if ((ignored ?? directives.RetiredMember(p)) is not { } member || !settled.Add(p.Name))
                {
                    continue;
                }

                if (p.HasExplicitDefaultValue || p.IsParams)
                {
                    EmitDwarf028(diagnostics,
                        req.Location,
                        req.Place.Path + member,
                        $"{(ignored is null ? "IgnoreObsoleteMembers" : "[MapIgnore]")} would leave the constructor's parameter '{p.Name}' to its " +
                        "default, and an expression tree cannot leave an argument out (CS0854); map this type at runtime, or mark a constructor " +
                        "without the parameter [DwarfMapperConstructor]");
                }
                else
                {
                    // A default would not help: see above.
                    diagnostics.Add(req.Place.Report(ignored is null
                        ? RetiredParameter(p, member, req.Location, "Name the member in a [MapProperty] to map it all the same")
                        : IgnoredParameter(p, member, req.Location, "Map it")));
                }
            }
        }

        /// <summary>
        ///     Build an inline constructor-call expression for targets with only ctor params (records etc.).
        ///     e.g. "new global::D.DstRec(x: __s.X, y: __s.Y)"
        /// </summary>
        /// <param name="ctor">
        ///     The constructor to call. Already chosen by <c>ChooseProjectionConstructor</c>, so this function only
        ///     binds its parameters and renders the <c>new</c> expression.
        /// </param>
        /// <param name="sources">The members of the source object, by the name each is matched under.</param>
        /// <param name="req">
        ///     The projection method's read-only facts, as <see cref="ProjectionRequest" /> documents them, and where the object is
        ///     built: its source is what each argument is read from.
        /// </param>
        /// <param name="diagnostics">
        ///     Diagnostic sink. A construct no query provider can translate appends <c>DWARF028</c> with the
        ///     specific reason and returns <see langword="null" />; the caller then drops the whole method rather
        ///     than emit a projection missing a member.
        /// </param>
        /// <param name="explicitArgExprs">
        ///     Argument expressions already resolved from a <c>[MapProperty]</c> whose target names a parameter,
        ///     keyed by parameter name (ordinal, matching <c>ResolveConstructorArguments</c>).
        /// </param>
        /// <param name="explicitArgTargets">
        ///     Every parameter an explicit map NAMED, including ones whose resolution failed. A parameter in here
        ///     but not in <paramref name="explicitArgExprs" /> already has a diagnostic explaining why; DWARF024
        ///     on top of it would recommend the attribute the author has just written.
        /// </param>
        private static string? ResolveProjectionCtorExpr(
            IMethodSymbol ctor,
            Dictionary<string, (string Name, ITypeSymbol Type)> sources,
            ProjectionRequest req,
            List<DiagnosticInfo> diagnostics,
            Dictionary<string, string> explicitArgExprs,
            HashSet<string> explicitArgTargets)
        {
            var argParts = new List<string>();
            var anyFailed = false;

            foreach (var param in ctor.Parameters)
            {
                // An explicit [MapProperty] naming this parameter wins over the by-name match, exactly as it does
                // in ResolveConstructorArguments. Its expression was resolved by the caller against the
                // parameter's type, so it is used verbatim here.
                if (explicitArgExprs.TryGetValue(param.Name, out var explicitArg))
                {
                    argParts.Add(explicitArg);
                    continue;
                }

                if (explicitArgTargets.Contains(param.Name))
                {
                    anyFailed = true;
                    continue;
                }

                if (!TryBindProjectionCtorParam(param.Name,
                        sources,
                        req,
                        diagnostics,
                        out var srcMember))
                {
                    req.Given.Add((param.Name, null));
                    anyFailed = true;
                    continue;
                }

                req.Given.Add((param.Name, srcMember.Name));
                var paramInlineExpr = ResolveProjectionExpr(
                    srcMember.Type,
                    param.Type,
                    req.Place.OfMember(param.Name, srcMember.Name),
                    req,
                    diagnostics);

                if (paramInlineExpr is null)
                {
                    anyFailed = true;
                    continue;
                }

                // Expression trees do not allow named arguments (CS0853): emit positional args.
                argParts.Add(paramInlineExpr);
            }

            if (anyFailed)
            {
                return null;
            }

            return $"new {TypeNames.Emitted(ctor.ContainingType)}({string.Join(", ", argParts)})";
        }

        /// <summary>
        ///     Binds one constructor parameter to a source member, first under the mapper's configured comparer
        ///     and then — failing that — case-insensitively, reporting DWARF024 when neither finds anything.
        /// </summary>
        /// <remarks>
        ///     The insensitive second pass is not a convenience: <c>ResolveConstructorArguments</c> matches ctor
        ///     parameters case-insensitively ALWAYS, deliberately, because C# convention is a camelCase parameter
        ///     (<c>id</c>) binding a PascalCase member (<c>Id</c>) — the dominant record / primary-constructor
        ///     shape. Projection matched them under the class comparer, which is Ordinal by default, so
        ///     <c>Dst(int id, int code)</c> bound its parameters through <c>.Map</c> and reported DWARF024 for the
        ///     same pair through <c>.Project</c>. One more member of the divergence family
        ///     <c>ProjectionRuntimeParityTests</c> exists to catch.
        ///     <para>
        ///         A genuine case-only collision is DWARF010 rather than an arbitrary pick, which is the same
        ///         promise <see cref="BuildProjectionSourceLookup" /> makes for member binding.
        ///     </para>
        /// </remarks>
        private static bool TryBindProjectionCtorParam(
            string paramName,
            Dictionary<string, (string Name, ITypeSymbol Type)> srcReadable,
            ProjectionRequest req,
            List<DiagnosticInfo> diagnostics,
            out (string Name, ITypeSymbol Type) srcMember)
        {
            var matched = SourcesOfAParameter(paramName, srcReadable);
            if (matched.Count == 1)
            {
                srcMember = matched[0];
                return true;
            }

            diagnostics.Add(req.Place.Report(new DiagnosticInfo(
                matched.Count == 0 ? DiagnosticDescriptors.ConstructorParameterUnmapped : DiagnosticDescriptors.AmbiguousMatch,
                req.Location,
                paramName)));
            srcMember = default;
            return false;
        }

        /// <summary>
        ///     The members of the source that go by the name of a constructor's parameter: the one that has it as the mapper compares names, or
        ///     else each that has it but for its case.
        /// </summary>
        private static List<(string Name, ITypeSymbol Type)> SourcesOfAParameter(string paramName, Dictionary<string, (string Name, ITypeSymbol Type)> sources)
        {
            return sources.TryGetValue(paramName, out var exact)
                ? [exact]
                : sources.Where(kv => StringComparer.OrdinalIgnoreCase.Equals(kv.Key, paramName)).Select(kv => kv.Value).ToList();
        }

        /// <summary>
        ///     How the refusal of something that a query cannot do ends: with the way out that a query for the pair is, unless it
        ///     is that query that asks for it.
        /// </summary>
        private static string OrOnAQuery(bool isAskedByTheQuery, string directive)
        {
            return isAskedByTheQuery ? "" : $", or write {directive} on a query for its pair, which goes before what a map or the class says";
        }

        /// <summary>
        ///     Why the <c>[MapProperty]</c> modifier recorded for <paramref name="target" /> cannot be carried into a
        ///     projection, or <see langword="null" /> when the target has no modifier to refuse.
        /// </summary>
        /// <remarks>
        ///     <c>ReadMapPropertyExtras</c> records a target that carries <c>NullSubstitute</c>, <c>When</c> or (since round
        ///     32) <c>KeepDefault</c>, so an entry with neither of the first two DOES reach the projection now - one
        ///     carrying <c>KeepDefault</c> alone, which changes nothing a provider translates and is judged by the caller
        ///     instead. Answering it here states that case once. NullSubstitute is named first when both are present,
        ///     as the inline checks this replaced did.
        /// </remarks>
        internal static string? UntranslatableModifierReason(IReadOnlyDictionary<string, (bool HasNullSub, string? When)> extrasByTarget, string target)
        {
            if (!extrasByTarget.TryGetValue(target, out var extra))
            {
                return null;
            }

            if (extra.HasNullSub)
            {
                return "NullSubstitute is not translatable in projection (the substitution would be silently " + "dropped and a null stored instead); remove it or map this member at runtime";
            }

            return extra.When is not null
                ? "When= is not translatable in projection (the predicate cannot run inside an expression " + "tree, so the member would always be assigned); remove it or map this member at runtime"
                : null;
        }

        // The comparer already collapsed case when it is OrdinalIgnoreCase or Flexible, so the second pass can
        // only ever add matches the first pass could not see — never override one it did.

        /// <summary>
        ///     DFS reachability: can we reach <paramref name="target" /> starting from <paramref name="start" />
        ///     by following edges in the call graph? Used to detect recursive method cycles.
        /// </summary>
        private static bool CanReach(
            Dictionary<string, HashSet<string>> graph,
            string start,
            string target)
        {
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var stack = new Stack<string>();
            if (!graph.TryGetValue(start, out var startDeps))
            {
                return false;
            }

            foreach (var dep in startDeps)
                stack.Push(dep);

            while (stack.Count > 0)
            {
                var current = stack.Pop();
                if (string.Equals(current, target, StringComparison.Ordinal))
                {
                    return true;
                }

                if (!visited.Add(current))
                {
                    continue;
                }

                if (graph.TryGetValue(current, out var deps))
                {
                    foreach (var dep in deps)
                        stack.Push(dep);
                }
            }

            return false;
        }

        /// <summary>
        ///     Whether turning <paramref name="source" /> into a string goes through a formatting call a query provider
        ///     cannot translate: an <c>IFormattable</c> type, or <c>bool</c> / <c>char</c>, whose <c>ToString</c> the
        ///     runtime resolver calls too.
        /// </summary>
        /// <remarks>
        ///     <c>char</c> is named explicitly because a core library need not declare it <c>IFormattable</c>. The modern
        ///     BCL does, so through a real compilation the interface test always answers first; the unit test builds a
        ///     core library that does not.
        /// </remarks>
        internal static bool IsStringFormattable(ITypeSymbol source)
        {
            return TypeInterfaces.ImplementsIFormattable(source) || source.SpecialType is SpecialType.System_Boolean or SpecialType.System_Char;
        }

        /// <summary>
        ///     Recognises <c>System.Span&lt;T&gt;</c> / <c>System.ReadOnlySpan&lt;T&gt;</c>, returning the element
        ///     type and whether it is the read-only form. Used to detect zero-alloc span map methods.
        /// </summary>
        private static bool TryGetSpanElement(ITypeSymbol t, [NotNullWhen(true)] out ITypeSymbol? element, out bool isReadOnly)
        {
            element = null;
            isReadOnly = false;
            if (t is INamedTypeSymbol n && n.TypeArguments.Length == 1 && KnownNames.IsNamespace(n.ContainingNamespace, "System") && (string.Equals(n.Name, "Span", StringComparison.Ordinal) || string.Equals(n.Name, "ReadOnlySpan", StringComparison.Ordinal)))
            {
                element = n.TypeArguments[0];
                isReadOnly = string.Equals(n.Name, "ReadOnlySpan", StringComparison.Ordinal);
                return true;
            }

            return false;
        }

        /// <summary>
        ///     Recognises <c>System.Collections.Generic.IAsyncEnumerable&lt;T&gt;</c>, returning the element type.
        ///     Used to detect async streaming map methods.
        /// </summary>
        private static bool TryGetAsyncEnumerableElement(ITypeSymbol t, [NotNullWhen(true)] out ITypeSymbol? element)
        {
            element = null;
            if (t is INamedTypeSymbol n && n.TypeArguments.Length == 1 && string.Equals(n.Name, "IAsyncEnumerable", StringComparison.Ordinal) && n.ContainingNamespace is { Name: "Generic" } g && g.ContainingNamespace is { Name: "Collections" } c && c.ContainingNamespace is { Name: "System" } s && s.ContainingNamespace.IsGlobalNamespace)
            {
                element = n.TypeArguments[0];
                return true;
            }

            return false;
        }

        /// <summary>
        ///     Emits DWARF038 for a non-lossless implicit basic-type conversion: an Info-level suggestion when
        ///     <c>ImplicitConversions</c> is true (permissive — the conversion is still applied), or a
        ///     build Error when false (strict — the user must opt in via <c>[MapProperty(Use = …)]</c>).
        /// </summary>
        /// <summary>
        ///     True when one type is integer-kind and the other is floating/decimal-kind (e.g. int↔double,
        ///     long↔float, int↔decimal) — a cross-category numeric conversion. Same-category pairs (int↔long,
        ///     float↔double) return false.
        /// </summary>
        /// <summary>True for <c>System.Threading.CancellationToken</c>.</summary>
        private static bool IsCancellationToken(ITypeSymbol t)
        {
            return t is INamedTypeSymbol { Name: "CancellationToken" } n && KnownNames.IsNamespace(n.ContainingNamespace, "System.Threading");
        }

        /// <summary>
        ///     Source-member lookup shared by all three projection resolvers.
        ///     <para>
        ///         Was <c>GroupBy(name, comparer).ToDictionary(g =&gt; g.Key, g =&gt; g.First())</c>, which under
        ///         <c>CaseInsensitive = true</c> SILENTLY first-picked one of two members differing only in case
        ///         (<c>Foo</c> / <c>foo</c> are distinct symbols and <c>ReadableMembers</c> de-duplicates by Ordinal, so
        ///         both reach the group). Three defects in one: it was silent (the library's "never silent" tenet), it
        ///         disagreed with the runtime map path — which reports <see cref="DiagnosticDescriptors.AmbiguousMatch" />
        ///         for the very same input, so the answer depended on whether you called <c>.Map</c> or the projection —
        ///         and the winner was whichever member <c>GetMembers()</c> yielded first, which for a partial source type
        ///         split across files is not stable, so two builds could emit different expression trees (H1).
        ///     </para>
        ///     Reports DWARF010 and binds NOTHING for an ambiguous group, exactly like the runtime path.
        /// </summary>
        /// <summary>
        ///     Name comparer for <c>NameConvention.Flexible</c>: two names are equal when their normalized
        ///     forms are (<c>NormalizeName</c> strips <c>_</c> and lowercases), so <c>user_id</c> and <c>UserId</c>
        ///     match.
        ///     <para>
        ///         Projection resolution already threads a <see cref="StringComparer" /> through every nested and
        ///         constructor resolver (the C4 case-insensitivity fix), so expressing Flexible AS a comparer makes
        ///         it propagate everywhere that case-insensitivity already does — including the DWARF010 ambiguity
        ///         grouping, which then reports two source members that collide only after normalization, exactly
        ///         as the runtime path does.
        ///     </para>
        /// </summary>
        internal sealed class FlexibleNameComparer : StringComparer
        {
            public static readonly FlexibleNameComparer Instance = new();

            public override int Compare(string? x, string? y)
            {
                return string.CompareOrdinal(x is null ? null : NormalizeName(x), y is null ? null : NormalizeName(y));
            }

            public override bool Equals(string? x, string? y)
            {
                if (ReferenceEquals(x, y))
                {
                    return true;
                }

                if (x is null || y is null)
                {
                    return false;
                }

                return string.Equals(NormalizeName(x), NormalizeName(y), StringComparison.Ordinal);
            }

            public override int GetHashCode(string obj)
            {
                return Ordinal.GetHashCode(NormalizeName(obj));
            }
        }
    }
}
