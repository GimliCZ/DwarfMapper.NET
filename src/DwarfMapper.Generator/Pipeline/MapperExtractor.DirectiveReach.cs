// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using DwarfMapper.Generator.Core;
using DwarfMapper.Generator.Diagnostics;
using DwarfMapper.Generator.Model;
using Microsoft.CodeAnalysis;

namespace DwarfMapper.Generator.Pipeline
{
    // What is said of a directive that does not reach every map one would expect it to.
    internal static partial class MapperExtractor
    {
        /// <summary>
        ///     Reports each directive on a method of <paramref name="classSymbol" /> that is written by hand: it is about a map that is
        ///     generated, and none is generated there (round 37, M-34).
        /// </summary>
        private static void ReportDirectivesOnMethodsWrittenByHand(INamedTypeSymbol classSymbol, List<DiagnosticInfo> diagnostics)
        {
            foreach (var method in classSymbol.GetMembers().OfType<IMethodSymbol>().Where(IsWrittenByHand))
                foreach (var (directive, place) in WrittenOn(method))
                    if (KnownNames.IsOurs(directive.AttributeClass) && !IsReadThere(KnownNames.AttributeSimpleName(directive.AttributeClass), method))
                    {
                        diagnostics.Add(new DiagnosticInfo(
                            DiagnosticDescriptors.DirectiveNotReadAtThisEndpoint,
                            LocationInfo.FromReference(place),
                            $"{AsWritten(place.GetSyntax())} on '{method.Name}' is not read: it is about a map that is generated, and '{method.Name}' is written by hand. " +
                            "Put it on the map it is meant for, or do in the body what it says."));
                    }

            // The two halves of a round trip are declared, whoever writes their bodies.
            static bool IsReadThere(string? directive, IMethodSymbol method)
            {
                return directive is KnownNames.BeforeMap or KnownNames.AfterMap or KnownNames.ProvidesMap || (directive == KnownNames.RoundTrip && method.IsPartialDefinition);
            }
        }

        /// <summary>
        ///     Reports each directive about the map of one object that stands on a map which hands on whatever it is given: the map of a
        ///     collection, of a value and of a union (round 37, M-34), and a query over them (P-14).
        /// </summary>
        private static void ReportDirectivesOfASingleObject(IMethodSymbol method, List<DiagnosticInfo> diagnostics)
        {
            var isAQuery = IsQuery(method, out _, out _);
            foreach (var (directive, place) in WrittenOn(method))
                if (KnownNames.IsOurs(directive.AttributeClass) && IsOfASingleObject(KnownNames.AttributeSimpleName(directive.AttributeClass)))
                {
                    diagnostics.Add(new DiagnosticInfo(
                        DiagnosticDescriptors.DirectiveNotReadAtThisEndpoint,
                        LocationInfo.FromReference(place),
                        $"{AsWritten(place.GetSyntax())} on '{method.Name}' is not read: it is about the map of one object, and '{method.Name}' maps none itself. " +
                        "Put it on the map it is meant for."));
                }

            bool IsOfASingleObject(string? directive)
            {
                return directive is KnownNames.FlattenGraph or KnownNames.MapDenseEnumKeys or KnownNames.ReverseMap ||
                       (isAQuery && (directive is KnownNames.MapDerivedType or KnownNames.MapCollectionKey || SaysHowAMemberIsCopied(directive)));
            }
        }

        /// <summary>Whether a <paramref name="directive" /> says how a member is copied, which no query does, whatever its pair.</summary>
        private static bool SaysHowAMemberIsCopied(string? directive)
        {
            return directive is KnownNames.MapShare or KnownNames.Reinterpret;
        }

        /// <summary>The attributes of <paramref name="symbol" /> that are written in the code being compiled, and where.</summary>
        private static IEnumerable<(AttributeData Attribute, SyntaxReference Place)> WrittenOn(ISymbol symbol)
        {
            return symbol.GetAttributes()
                         .SelectMany(attribute => new[] { attribute.ApplicationSyntaxReference }.OfType<SyntaxReference>(), (attribute, place) => (attribute, place));
        }

        /// <summary>An attribute as its author wrote it, but on one line and without comments: <c>[MapIgnore("Number")]</c>.</summary>
        private static string AsWritten(SyntaxNode attribute)
        {
            return "[" + attribute.ReplaceTrivia(attribute.DescendantTrivia(), static (_, _) => default).NormalizeWhitespace() + "]";
        }

        // ── Maps that hand objects on ─────────────────────────────────────────────────────────────────────────────
        // What stands on a method is about the object it maps. The map of a collection maps none itself, a dispatch at most the one of its own pair,
        // and an update makes the objects inside the one it is given anew. So each of them is noted when it is worked out, and what
        // does not hold behind it is said once every map there is built: by what those maps came to, not by a copy of their rules.

        /// <summary>A map that leaves objects to other maps.</summary>
        /// <param name="Method">The method; <see langword="null" /> for a pair of <c>[GenerateMap]</c>, on which nothing can stand.</param>
        /// <param name="Updated">The pair of an update, which maps the object it is given itself.</param>
        /// <param name="Calls">The maps it calls by name, and the type each one takes where that is known.</param>
        /// <param name="Location">Where to report what they leave unread of their source.</param>
        private sealed record HandOver(
            IMethodSymbol? Method,
            (ITypeSymbol Source, INamedTypeSymbol Target)? Updated,
            IReadOnlyList<(string Name, string? Takes)> Calls,
            LocationInfo? Location)
        {
            /// <summary>The object in each row that a query converts whole, if there is one: it calls no map for that, but writes it out itself.</summary>
            public ReachedMap? WrittenOut { get; init; }
        }

        /// <summary>Notes that the map being worked out leaves objects to what its <paramref name="converters" /> are; one without a name converts nothing.</summary>
        private static void NoteHandOver(
            MapperAccumulators acc,
            IMethodSymbol? method,
            IEnumerable<(string? Name, ConverterParameter? Parameter)> converters,
            LocationInfo? location,
            (ITypeSymbol Source, INamedTypeSymbol Target)? updated = null)
        {
            var calls = new List<(string Name, string? Takes)>();
            foreach (var (name, parameter) in converters)
                if (name is not null)
                {
                    calls.Add((name, parameter?.TypeFqn));
                }

            acc.HandOvers.Add(new HandOver(method, updated, calls, location));
        }

        /// <summary>The maps of a mapper, once each is built, and what they call.</summary>
        /// <param name="Decls">What the class declares.</param>
        /// <param name="Acc">The maps it declares, and what is reported of them.</param>
        /// <param name="Pairs">The pair of each helper that maps an object, and the declared map it was made inside of when that one has helpers of its own.</param>
        /// <param name="Helpers">What those helpers came to. One that was refused is missing.</param>
        /// <param name="Elements">What the helper of a collection calls for each element.</param>
        private sealed record BuiltMaps(
            MapperDeclarations Decls,
            MapperAccumulators Acc,
            Dictionary<string, (ITypeSymbol Source, INamedTypeSymbol Target, IMethodSymbol? Inside)> Pairs,
            Dictionary<string, MapMethodModel> Helpers,
            ILookup<string, (string Name, string? Takes)> Elements);

        /// <summary>A map that another one hands objects to.</summary>
        /// <param name="Name">The name it is called by.</param>
        /// <param name="Source">The type it takes.</param>
        /// <param name="Target">The type it makes.</param>
        /// <param name="Inside">The declared map that it is or was made inside of, if any.</param>
        /// <param name="Model">What it came to; <see langword="null" /> when it was refused, and where there is no map (<see cref="Given" />).</param>
        private sealed record ReachedMap(string Name, ITypeSymbol Source, ITypeSymbol Target, IMethodSymbol? Inside, MapMethodModel? Model)
        {
            /// <summary>Whether it is a map of the class, by a method or by a pair that the class names, and not a helper.</summary>
            public bool IsOfTheClass { get; init; }

            /// <summary>
            ///     What each member is given where the objects are made in place or their memory is copied, and no map of the pair is there to
            ///     be asked, else <see langword="null" />.
            /// </summary>
            public IReadOnlyList<(string Member, string? Source)>? Given { get; init; }

            /// <summary>Whether it is an object that a query writes out, which goes by a query for its pair as well.</summary>
            public bool IsInAQuery { get; init; }

            /// <summary>
            ///     Whether what it maps cannot be told: a map of the class that was refused, which has said why, and a query, which maps
            ///     nothing by calling a map.
            /// </summary>
            public bool IsUnknown => IsOfTheClass && Model is null or { IsProjection: true };

            /// <summary>Whether it maps an object member by member, and does not hand it on itself.</summary>
            public bool MapsMembers => !IsUnknown && (Model is null || (Model.DerivedTypeArms.Count == 0 && Model.Members.All(member => member.TargetName.Length > 0)));
        }

        /// <summary>
        ///     The maps that <paramref name="calls" /> lead to: a collection to the map of its elements, a dispatch to those of its arms, and
        ///     so on to the maps that map members.
        /// </summary>
        /// <param name="calls">Where to begin.</param>
        /// <param name="throughMembers">Whether to go on from an object to the maps of its members.</param>
        /// <param name="isAnswered">Which maps to leave out, with everything behind them.</param>
        /// <param name="built">The maps of the mapper.</param>
        private static List<ReachedMap> MapsBehind(IEnumerable<(string Name, string? Takes)> calls, bool throughMembers, Func<ReachedMap, bool> isAnswered, BuiltMaps built)
        {
            var reached = new List<ReachedMap>();
            var met = new HashSet<(string Name, string? Takes)>();
            var open = new Queue<(string Name, string? Takes)>(calls);
            while (open.Count > 0)
            {
                var call = open.Dequeue();
                if (!met.Add(call))
                {
                    continue;
                }

                foreach (var element in built.Elements[call.Name])
                    open.Enqueue(element);

                foreach (var (_, converter, takes) in built.Acc.NestedRegistry.FlattenLeafCallsOf(call.Name))
                    open.Enqueue((converter, takes));

                foreach (var map in MapsCalled(call.Name, call.Takes, built).Where(map => !isAnswered(map)))
                {
                    reached.Add(map);
                    if (map.Model is { } model)
                    {
                        foreach (var next in CallsOf(model, throughMembers))
                            open.Enqueue(next);
                    }
                }
            }

            return reached;
        }

        /// <summary>
        ///     The maps that <paramref name="name" /> can mean to a caller which hands over what <paramref name="takes" /> names. A name that is
        ///     none of a map is that of a method written by hand or of a conversion, and no object is mapped there.
        /// </summary>
        private static IEnumerable<ReachedMap> MapsCalled(string name, string? takes, BuiltMaps built)
        {
            if (built.Pairs.TryGetValue(name, out var pair))
            {
                yield return new ReachedMap(name, pair.Source, pair.Target, pair.Inside, built.Helpers.TryGetValue(name, out var helper) ? helper : null);
            }
            else if (built.Acc.NestedRegistry.BlockCopyOf(name) is { } copied)
            {
                foreach (var (source, target, given) in CopiedStructs(copied.Source, copied.Target).Take(1))
                    yield return new ReachedMap(name, source, target, null, null) { Given = given };
            }
            else
            {
                foreach (var (_, source, target) in built.Decls.MapperMethods.Where(map => map.Name == name && TypeNames.Identity(map.ParamType) == takes))
                    yield return new ReachedMap(name, source, target, DeclaredMaps(built.Decls.ClassSymbol, name, source).FirstOrDefault(), MapCalled(built.Acc.Methods, name, TypeNames.Identity(source)))
                    {
                        IsOfTheClass = true
                    };
            }
        }

        /// <summary>What a map calls for its arms and for the one thing it converts whole, and <paramref name="forMembers" /> for its members as well.</summary>
        private static IEnumerable<(string Name, string? Takes)> CallsOf(MapMethodModel map, bool forMembers)
        {
            foreach (var arm in map.DerivedTypeArms)
                yield return (arm.ConverterMethod, arm.ConverterParameter?.TypeFqn);

            foreach (var member in map.Members.Concat(map.ConstructorArguments))
                if (member.ConverterMethod is { } converter && (forMembers || member.TargetName.Length == 0))
                {
                    yield return (converter, member.ConverterParameter?.TypeFqn);
                }
        }

        /// <summary>
        ///     Says of each map that leaves objects to others what does not hold for those: which members of their source nothing reads
        ///     (<c>RequiredMapping = Both</c>), and which directives do not reach them.
        /// </summary>
        private static void JudgeHandOvers(MapperPolicy policy, BuiltMaps built)
        {
            foreach (var handOver in built.Acc.HandOvers)
            {
                if (policy.RequiredMapping == 1 && handOver.Updated is null) // RequiredMappingStrategy.Both
                {
                    ReportSourceCoverageOwed(handOver, policy, built);
                }

                if (handOver.Method is { } method)
                {
                    ReportDirectivesThatDoNotReach(method, handOver, policy, built);
                }
            }
        }

        /// <summary>
        ///     <c>RequiredMapping = Both</c>: a map that hands its elements or arms to other maps answers for what those leave
        ///     unread of their source (DWARF039), at any depth of collections and unions.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Not where the pair has a map of its own, declared or generated: the helper maps as that one does, so what it
        ///         leaves unread was reported there, or accepted. A dispatch is no such map for the arm of its own pair: it
        ///         reads no member itself.
        ///     </para>
        ///     <para>
        ///         Nor for an object that a member holds: it is asked about where a map is declared for it. Each map that owes
        ///         an answer gives its own: another one accepting a member unread says nothing about this one.
        ///     </para>
        ///     <para>
        ///         A query over collections writes the object in them out by what a query for its pair says too, and that one answers then.
        ///     </para>
        /// </remarks>
        private static void ReportSourceCoverageOwed(HandOver owed, MapperPolicy policy, BuiltMaps built)
        {
            var decls = built.Decls;
            var ignoreSources = owed.Method is null ? [] : ReadIgnoreSources(owed.Method.GetAttributes()).ToList();
            if (owed.WrittenOut is { Given: { } given } row && !HasAMapOfItsOwn(row) && !QueriesFor(decls, row.Source, row.Target).Any())
            {
                EmitSourceCoverageFromConsumed(row.Source,
                    MembersRead(given),
                    decls.ClassIgnoreSources,
                    ignoreSources,
                    policy,
                    decls.Own.Compilation,
                    owed.Location,
                    built.Acc.Diagnostics);
            }

            foreach (var map in MapsBehind(owed.Calls, false, HasAMapOfItsOwn, built))
                if (map.Model is { DerivedTypeArms.Count: 0 } helper)
                {
                    EmitSourceCoverage(map.Source,
                        helper.Members,
                        helper.ConstructorArguments,
                        decls.ClassIgnoreSources,
                        ignoreSources,
                        policy,
                        decls.Own.Compilation,
                        owed.Location,
                        built.Acc.Diagnostics);
                }

            bool HasAMapOfItsOwn(ReachedMap map)
            {
                return map.IsOfTheClass ||
                       IsGeneratedPair(decls, map.Source, map.Target) ||
                       (DeclaredPartialFor(decls, map.Source, map.Target) is { } declared && DispatchArms(decls.ClassSymbol, declared.Name, map.Source).Count == 0);
            }
        }

        // ── The directives on them ────────────────────────────────────────────────────────────────────────────────

        /// <summary>A directive about members, as it stands on a map or on the class.</summary>
        /// <param name="Attribute">The name of its class (<see cref="KnownNames" />).</param>
        /// <param name="Member">The member it names: one of the source for <c>[Flatten]</c>, none for <c>[MapNullSkip]</c>, else one of the target or a path into it.</param>
        /// <param name="Place">Where it is written.</param>
        private sealed record WrittenDirective(string Attribute, string Member, SyntaxReference Place)
        {
            /// <summary>What a <c>[MapProperty]</c> maps the member from.</summary>
            public string? Source { get; init; }

            /// <summary>Whether a <c>[MapProperty]</c> says nothing else.</summary>
            public bool IsPlain { get; init; }

            /// <summary>Whether a <c>[MapProperty]</c> gives a <c>StringFormat</c>, which the form for a pair has none of.</summary>
            public bool HasFormat { get; init; }

            /// <summary>Whether a <c>[MapNullSkip]</c> asks for the skip.</summary>
            public bool Skips { get; init; }

            /// <summary>Whether it asks for what no query can do, so that it is refused there (DWARF028) in each form.</summary>
            public bool IsForMapsAlone { get; init; }

            /// <summary>The directive as its author wrote it.</summary>
            public string Written => AsWritten(Place.GetSyntax());
        }

        /// <summary>
        ///     The directives on <paramref name="method" /> that are about members, each read alone by the readers that the maps are made
        ///     with: what they do not take for a directive is none here either.
        /// </summary>
        private static IEnumerable<WrittenDirective> DirectivesWrittenOn(IMethodSymbol method)
        {
            foreach (var (attribute, place) in WrittenOn(method))
            {
                ImmutableArray<AttributeData> alone = [attribute];
                var said = DirectivesIn(alone, []);
                var formats = ReadStringFormats(alone);
                foreach (var (source, target, use, allowNull) in said.Named)
                    yield return new WrittenDirective(KnownNames.MapProperty, target, place)
                    {
                        Source = source,
                        HasFormat = formats.Count > 0,
                        IsPlain = use is null && !allowNull && said.Extras.Count == 0 && formats.Count == 0,
                        IsForMapsAlone = use is not null || formats.Count > 0 || target.IndexOf('.') >= 0 || said.Extras.Any(extra => extra.HasNullSub || extra.When is not null)
                    };

                foreach (var ignored in said.Ignored)
                    yield return new WrittenDirective(KnownNames.MapIgnore, ignored, place);

                foreach (var value in said.Values)
                    yield return new WrittenDirective(KnownNames.MapValue, value.Target, place) { IsForMapsAlone = value.Use is not null };

                foreach (var root in said.FlattenRoots)
                    yield return new WrittenDirective(KnownNames.Flatten, root, place);

                foreach (var shared in said.Shared)
                    yield return new WrittenDirective(KnownNames.MapShare, shared, place);

                foreach (var copied in said.Reinterpreted)
                    yield return new WrittenDirective(KnownNames.Reinterpret, copied, place);

                if (ReadMapNullSkip(alone) is { } skips)
                {
                    yield return new WrittenDirective(KnownNames.MapNullSkip, "", place) { Skips = skips, IsForMapsAlone = skips };
                }
            }
        }

        /// <summary>A map that objects are handed to, and what a directive is judged by there.</summary>
        /// <param name="Map">The map.</param>
        /// <param name="Followed">The declared map whose directives it goes by, if there is one. What a query writes out goes by a query for its pair before that.</param>
        /// <param name="MemberNamed">Gives the member that a directive's name is for.</param>
        /// <param name="IsLeft">Tells whether nothing is said there of what a member is mapped from.</param>
        /// <param name="IsCopied">Tells whether it is said there how a member is copied. A plain rename can be said beside that, and nothing else.</param>
        /// <param name="IsGathered">Tells whether a <c>[FlattenGraph]</c> fills a member there. Nothing can be said beside that.</param>
        /// <param name="SkipsNulls">Tells whether a member keeps its value there when its source is null, given what the mapper says of that.</param>
        /// <param name="Members">What a <c>[MapIgnore]</c> can name there.</param>
        /// <param name="Mapped">What the map gives its members and its constructor; <see langword="null" /> when it was refused.</param>
        private sealed record JudgedMap(
            ReachedMap Map,
            IMethodSymbol? Followed,
            Func<string, string> MemberNamed,
            Func<string, bool> IsLeft,
            Func<string, bool> IsCopied,
            Func<string, bool> IsGathered,
            Func<bool, bool> SkipsNulls,
            Dictionary<string, ISymbol> Members,
            IReadOnlyList<MemberMap>? Mapped);

        /// <summary>The maps behind one that hands objects on.</summary>
        /// <param name="Followers">Those that go by the directives on it: the arm of a dispatch's own pair.</param>
        /// <param name="Others">Those that do not.</param>
        /// <param name="AreAll">Whether there are no more, for all that can be told.</param>
        private sealed record JudgedMaps(List<JudgedMap> Followers, List<JudgedMap> Others, bool AreAll);

        /// <summary>What becomes of a directive in a map that it could be meant for.</summary>
        /// <param name="Instead">What holds there instead; <see langword="null" /> when the directive holds as well, or something is said of the pair itself.</param>
        /// <param name="Meant">What to write to say that this is meant, when there is such a thing.</param>
        /// <param name="From">What the member is mapped from there, when it is.</param>
        private sealed record Fate(string? Instead = null, string? Meant = null, string? From = null);

        /// <summary>
        ///     Reports each directive on <paramref name="method" /> for each pair of types that objects are mapped by behind it and that the
        ///     directive does not reach, though it could be meant for it, and each one that nothing there goes by (round 37, M-31, M-34 and M-42).
        /// </summary>
        /// <param name="method">The map the directives stand on.</param>
        /// <param name="handOver">What it leaves to other maps.</param>
        /// <param name="policy">The mapper's options.</param>
        /// <param name="built">The maps of the mapper.</param>
        private static void ReportDirectivesThatDoNotReach(IMethodSymbol method, HandOver handOver, MapperPolicy policy, BuiltMaps built)
        {
            var diagnostics = built.Acc.Diagnostics;
            var behind = new Lazy<JudgedMaps>(() => MapsJudgedBehind(method, handOver, policy, built));
            var isAQuery = IsQuery(method, out _, out _);
            foreach (var directive in DirectivesWrittenOn(method).Where(directive => !isAQuery || !SaysHowAMemberIsCopied(directive.Attribute)))
            {
                var followers = behind.Value.Followers.Where(map => FateOf(directive, map, policy, built) is not null).ToList();
                var isRead = handOver.Updated is not null || followers.Count > 0;
                var isNowhere = !isRead && behind.Value.AreAll;
                foreach (var map in behind.Value.Others)
                    if (FateOf(directive, map, policy, built) is { } fate)
                    {
                        isNowhere = false;
                        if (fate.Instead is not null)
                        {
                            diagnostics.Add(NotReached(directive, method, map, fate, isRead) with { SeverityOverride = IsOnlyToBeHadThere(fate, followers, policy, built) ? DiagnosticSeverity.Info : null });
                        }
                    }

                if (isNowhere)
                {
                    ReportADirectiveForNothing(directive, method, behind.Value, diagnostics);
                }
            }
        }

        /// <summary>
        ///     Whether an arm maps a member from what the object of the method's own pair does not have. Then the directive holds nothing back: it says what
        ///     becomes of a member that this object has nothing for, as DWARF119 advises, and that the other arm has something is no loss.
        /// </summary>
        private static bool IsOnlyToBeHadThere(Fate fate, List<JudgedMap> followers, MapperPolicy policy, BuiltMaps built)
        {
            return fate.From is { } from &&
                   followers.Count > 0 &&
                   !followers.Exists(own => HasAReadable(own, from.Split('.')[0], StringComparer.Ordinal, policy, built.Decls.Own.Compilation));
        }

        private static JudgedMaps MapsJudgedBehind(IMethodSymbol method, HandOver handOver, MapperPolicy policy, BuiltMaps built)
        {
            var maps = handOver.Updated is { } pair ? MapsOfThePairBehind(pair, handOver.Calls, built) : MapsBehind(handOver.Calls, false, static _ => false, built);
            if (handOver.WrittenOut is { } row)
            {
                maps.Add(row);
            }

            var judged = maps.Where(map => map.MapsMembers)
                             .Select(map => Judged(map, policy, built))
                             .ToLookup(map => SymbolEqualityComparer.Default.Equals(map.Followed, method));
            return new JudgedMaps(judged[true].ToList(), judged[false].ToList(), !maps.Exists(map => map.IsUnknown));
        }

        /// <summary>
        ///     The helpers for the pair of an update that its members lead back to. None when the class has a map for the pair: that is where
        ///     what holds for those objects is said.
        /// </summary>
        private static List<ReachedMap> MapsOfThePairBehind((ITypeSymbol Source, INamedTypeSymbol Target) pair, IReadOnlyList<(string Name, string? Takes)> calls, BuiltMaps built)
        {
            if (IsGeneratedPair(built.Decls, pair.Source, pair.Target) || DeclaredPartialFor(built.Decls, pair.Source, pair.Target) is not null)
            {
                return [];
            }

            var behind = new Lazy<HashSet<string>>(() => new HashSet<string>(MapsBehind(calls, true, static _ => false, built).Select(map => map.Name), StringComparer.Ordinal));
            return built.Pairs.Where(helper => SymbolEqualityComparer.Default.Equals(helper.Value.Source, pair.Source) &&
                                               SymbolEqualityComparer.Default.Equals(helper.Value.Target, pair.Target) &&
                                               behind.Value.Contains(helper.Key))
                        .SelectMany(helper => MapsCalled(helper.Key, null, built))
                        .ToList();
        }

        private static JudgedMap Judged(ReachedMap map, MapperPolicy policy, BuiltMaps built)
        {
            var decls = built.Decls;
            var compilation = decls.Own.Compilation;
            var declared = DeclaredMapFollowed(decls, map.Inside, map.Source, map.Target);
            var ofTheMap = declared is null ? null : DirectivesOn(declared, InheritedBy(decls, declared, map.Source, map.Target));
            var query = map.IsInAQuery ? QueriesFor(decls, map.Source, map.Target).FirstOrDefault() : null;
            var said = map.IsInAQuery
                ? DirectivesInAQuery(decls, query, declared, map.Source, map.Target, policy.AllowNonPublic)
                : WithThoseOfTheClass(decls, ofTheMap, map.Source, map.Target, policy.AllowNonPublic);
            var memberNamed = MemberNamedIn(map.Target, compilation, policy.AllowNonPublic);
            // An argument without a source is the parameter's own default, written where another constructor would take the call without it.
            var mapped = map.Model is { } model
                ? model.Members.Concat(model.ConstructorArguments.Where(argument => argument.SourceName.Length > 0)).ToList()
                : map.Given?.Select(given => new MemberMap(given.Member, given.Source ?? "")).ToList();
            return new JudgedMap(map,
                declared,
                memberNamed,
                LeftBy(said, memberNamed),
                IsOneOf(ofTheMap is null ? [] : ofTheMap.Shared.Concat(ofTheMap.Reinterpreted).Concat(ofTheMap.Dense.Select(dense => dense.Member))),
                IsOneOf(declared is null ? [] : ReadFlattenGraphAttributes(declared).Select(graph => graph.TargetCollection)),
                byDefault => ResolveNullSkipInAQuery(decls, query, declared, map.Source, map.Target, byDefault),
                IgnorableMembers(map.Target, compilation, policy.AllowNonPublic, built.Acc.IgnorableMembersMemo),
                mapped);

            Func<string, bool> IsOneOf(IEnumerable<string> names)
            {
                return new HashSet<string>(names.Select(memberNamed), StringComparer.Ordinal).Contains;
            }
        }

        /// <summary>
        ///     What becomes of <paramref name="directive" /> in <paramref name="map" />, or <see langword="null" /> when the objects there have
        ///     nothing that it names.
        /// </summary>
        private static Fate? FateOf(WrittenDirective directive, JudgedMap map, MapperPolicy policy, BuiltMaps built)
        {
            return directive.Attribute switch
            {
                KnownNames.Flatten => FateOfAFlatten(directive, map, policy, built.Decls.Own.Compilation),
                KnownNames.MapNullSkip => FateOfANullSkip(directive, map, policy, built.Decls.Own.Compilation),
                _ => FateOfAMember(directive, map, policy, built.Decls.Own.Compilation)
            };
        }

        private static Fate? FateOfAMember(WrittenDirective directive, JudgedMap map, MapperPolicy policy, Compilation compilation)
        {
            // An ignore names a member, and no path into one. Everything else can name a parameter of the constructor too.
            var named = directive.Attribute == KnownNames.MapIgnore ? directive.Member : directive.Member.Split('.')[0];
            if (!map.Members.ContainsKey(named) && (directive.Attribute == KnownNames.MapIgnore || !HasAParameterNamed(map.Map.Target, named)))
            {
                return null;
            }

            if (directive.Source is { } source && !HasAReadable(map, source.Split('.')[0], StringComparer.Ordinal, policy, compilation))
            {
                return null;
            }

            var member = map.MemberNamed(named);
            var mapped = map.Mapped?.FirstOrDefault(m => map.MemberNamed(m.TargetName.Split('.')[0]) == member);
            if (!map.IsLeft(directive.Member) ||
                map.IsGathered(member) ||
                (map.IsCopied(member) && !directive.IsPlain) ||
                mapped?.TargetName.Split('.').Length > 1 ||
                HoldsAnyway(directive, member, mapped, map, policy, compilation))
            {
                return new Fate();
            }

            return mapped is { SourceName: { Length: > 0 } from }
                ? new Fate($"'{member}' is mapped from '{from}' as if nothing were said of it", $"[MapProperty<{PairOf(map)}>(\"{from}\", \"{member}\")]", from)
                : new Fate($"nothing is said of '{member}'");
        }

        /// <summary>Whether a map does with <paramref name="member" /> what <paramref name="directive" /> says, though it does not know of it.</summary>
        private static bool HoldsAnyway(WrittenDirective directive, string member, MemberMap? mapped, JudgedMap map, MapperPolicy policy, Compilation compilation)
        {
            return directive.Attribute switch
            {
                KnownNames.MapIgnore => mapped is null && (map.Map.Given is not null || (map.Mapped is not null && IsLeftOutAnyway(member, map, policy, compilation))),
                KnownNames.MapProperty => directive.IsPlain && mapped?.SourceName == directive.Source,
                KnownNames.MapShare => mapped is { ConverterMethod: null },
                KnownNames.Reinterpret => mapped is { ConverterMethod: var converter } && (converter is null || GeneratedNames.CopiesABlock(converter)),
                _ => false
            };
        }

        /// <summary>
        ///     Whether a member that a map gives nothing is left out by rule: an obsolete one under <c>IgnoreObsoleteMembers</c>, and one that
        ///     the source does not have, when it cannot be set or its parameter has a default. Any other was reported, and an ignore would answer that.
        /// </summary>
        private static bool IsLeftOutAnyway(string member, JudgedMap map, MapperPolicy policy, Compilation compilation)
        {
            return IsLeftOutAsObsolete(member, map, policy) ||
                   (!HasAReadable(map, member, NamesComparedBy(policy), policy, compilation) &&
                    (!IsWritable(member, map, policy, compilation) || ParametersThatSet(map.Map.Target, member).Any(p => p.IsOptional)));
        }

        private static bool IsLeftOutAsObsolete(string member, JudgedMap map, MapperPolicy policy)
        {
            return policy.IgnoreObsolete && IsObsolete(map.Members[member]);
        }

        private static bool IsWritable(string member, JudgedMap map, MapperPolicy policy, Compilation compilation)
        {
            return MemberFacts.Writable(map.Map.Target, compilation, policy.AllowNonPublic).Any(m => m.Name == member);
        }

        private static Fate? FateOfAFlatten(WrittenDirective directive, JudgedMap map, MapperPolicy policy, Compilation compilation)
        {
            // What it has to say of its root is said on the map that goes by it.
            var comparer = NamesComparedBy(policy);
            var leaves = ResolveFlattenInfos([directive.Member], map.Map.Source, comparer, compilation, policy.AllowNonPublic, false, null, new List<DiagnosticInfo>())
                         .SelectMany(root => root.Leaves)
                         .Select(leaf => leaf.Name)
                         .ToList();
            var named = map.Members.Keys.Where(member => leaves.Contains(member, comparer)).ToList();
            if (named.Count == 0)
            {
                return null;
            }

            // A query says of each member without a source that it has none, where a map leaves it out.
            return named.Exists(member => map.IsLeft(member) && WouldTakeOne(member) && map.Mapped?.Any(m => map.MemberNamed(m.TargetName) == member && m.SourceName.Length > 0) != true)
                ? new Fate($"nothing is taken out of '{directive.Member}'")
                : new Fate();

            // One that the source has itself goes by that. What is left out as an obsolete one, and what nothing can set, takes none.
            bool WouldTakeOne(string member)
            {
                return !HasAReadable(map, member, comparer, policy, compilation) &&
                       !IsLeftOutAsObsolete(member, map, policy) &&
                       (IsWritable(member, map, policy, compilation) || ParametersThatSet(map.Map.Target, member).Any());
            }
        }

        private static Fate FateOfANullSkip(WrittenDirective directive, JudgedMap map, MapperPolicy policy, Compilation compilation)
        {
            // Asked with both answers of the mapper, one that is said of the pair itself is the same.
            if (policy.SkipNullSrc == directive.Skips || map.SkipsNulls(true) == map.SkipsNulls(false))
            {
                return new Fate();
            }

            // A struct whose memory is copied begins with the null that it would keep: it has no constructor of its own. Of an object in a query that is
            // refused no more is known than the names of its members.
            var members = map.Map.IsInAQuery ? map.Mapped ?? map.Members.Keys.Select(member => new MemberMap(member, member)) : map.Map.Model?.Members;
            var sourceWhoseNullIsSkipped = SourceWhoseNullIsSkipped((map.Map.Source, map.Map.Target), compilation, policy.AllowNonPublic, NamesComparedBy(policy), false);
            return members?.Any(member => !map.IsGathered(member.TargetName) && sourceWhoseNullIsSkipped(member) is { } type && (!type.IsReferenceType || SourceMayBeNullRef(type))) == true
                ? new Fate($"a member whose source is null {(directive.Skips ? "is assigned" : "keeps its value")} as if nothing were said of it", $"[MapNullSkip<{PairOf(map)}>({BoolLiteral(!directive.Skips)})]")
                : new Fate();
        }

        private static bool HasAReadable(JudgedMap map, string name, StringComparer comparer, MapperPolicy policy, Compilation compilation)
        {
            return MemberFacts.Readable(map.Map.Source, compilation, policy.AllowNonPublic).Any(member => comparer.Equals(member.Name, name));
        }

        private static StringComparer NamesComparedBy(MapperPolicy policy)
        {
            return policy.CaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        }

        /// <summary>The types of a map as the type arguments of a directive for its pair.</summary>
        private static string PairOf(JudgedMap map)
        {
            var (source, target) = TypeNames.PairInAnAttribute(map.Map.Source, map.Map.Target);
            return $"{source}, {target}";
        }

        /// <summary>The report (DWARF090) that <paramref name="directive" /> does not hold in <paramref name="map" />.</summary>
        /// <param name="directive">The directive.</param>
        /// <param name="method">The map it stands on.</param>
        /// <param name="map">The one it does not reach.</param>
        /// <param name="fate">What becomes of it there.</param>
        /// <param name="isRead">Whether another map, or the update itself, goes by it.</param>
        private static DiagnosticInfo NotReached(WrittenDirective directive, IMethodSymbol method, JudgedMap map, Fate fate, bool isRead)
        {
            var (from, to) = TypeNames.PairInAMessage(map.Map.Source, map.Map.Target);
            var inside = UpdatedTarget(method) is null ? "" : " inside the object that it updates";
            var through = map.Map.IsInAQuery
                ? "inside the query, where an object goes by the query or the map of its pair and by directives that name the pair"
                : map.Followed is null
                    ? "through the map of that pair, which is shared by every route to it and takes its configuration only from directives that name the pair"
                    : $"through '{map.Followed.Name}({from})', which takes its configuration from what stands on it and from directives that name the pair";
            return new DiagnosticInfo(
                DiagnosticDescriptors.DirectiveDoesNotReach,
                LocationInfo.FromReference(directive.Place),
                $"{directive.Written} on '{method.Name}' does not reach {TypeNames.One(from)}{inside}: it becomes {TypeNames.One(to)} {through}. There {fate.Instead}. {RemedyFor(directive, map, fate, isRead)}");
        }

        /// <summary>
        ///     What to write for <paramref name="directive" /> to hold in <paramref name="map" /> too, or where it is meant for nothing else, instead.
        ///     One that names the type that is made alone holds for every map into it, which can be more than the reader has in mind.
        /// </summary>
        private static string RemedyFor(WrittenDirective directive, JudgedMap map, Fate fate, bool isRead)
        {
            if (map.Map.IsInAQuery && directive.IsForMapsAlone)
            {
                return "A query cannot do that for any pair (DWARF028): remove it, or map at runtime.";
            }

            if (directive.Attribute == KnownNames.Flatten)
            {
                return $"Write [MapProperty<{PairOf(map)}>(\"{directive.Member}.<leaf>\", \"<leaf>\")] on the mapper class, one for each leaf.";
            }

            var name = directive.Attribute.Substring(0, directive.Attribute.Length - nameof(Attribute).Length);
            var (from, to) = TypeNames.PairInAMessage(map.Map.Source, map.Map.Target);
            if (directive.HasFormat || directive.Attribute is KnownNames.MapShare or KnownNames.Reinterpret)
            {
                var where = map.Followed is null ? $"a declared map of the pair, 'partial {to} <Name>({from} source)'," : $"'{map.Followed.Name}({from})'";
                return $"[{name}]{(directive.HasFormat ? " with a StringFormat" : "")} cannot name a pair: put it on {where} " +
                       (!isRead ? "instead." : fate.Meant is null ? "as well." : $"as well, or write {fate.Meant} on the mapper class to say that it is meant.");
            }

            var namesTheSource = directive.Attribute is not (KnownNames.MapIgnore or KnownNames.MapValue);
            var types = namesTheSource ? PairOf(map) : TypeNames.PairInAnAttribute(map.Map.Source, map.Map.Target).Target;
            var afterItsName = directive.Written.Substring(directive.Written.IndexOfAny(['(', ']']));
            return $"Write [{name}<{types}>{afterItsName} on the mapper class" +
                   (!isRead ? " instead" : namesTheSource ? " for it to hold there too" : "") +
                   (namesTheSource ? "" : $", where it holds for every map into '{to}'") +
                   (isRead && fate.Meant is not null ? $", or {fate.Meant} to say that it is meant." : ".");
        }

        /// <summary>
        ///     Reports a directive that no map goes by, nor could go by. Where the arm of a dispatch's own pair goes by what stands on the
        ///     method, it has reported it already, but for a <c>[MapIgnore]</c> (DWARF095).
        /// </summary>
        private static void ReportADirectiveForNothing(WrittenDirective directive, IMethodSymbol method, JudgedMaps behind, List<DiagnosticInfo> diagnostics)
        {
            var place = LocationInfo.FromReference(directive.Place);
            if (behind.Followers.Count == 0)
            {
                diagnostics.Add(new DiagnosticInfo(
                    DiagnosticDescriptors.DirectiveDoesNotReach,
                    place,
                    $"{directive.Written} on '{method.Name}' does not reach anything: no object " +
                    (behind.Others.Count == 0
                        ? "is mapped there by its members. Remove it."
                        : $"that is mapped there {(directive.Attribute == KnownNames.Flatten ? $"takes anything out of '{directive.Member}'" : "has what it names")}. Fix the name or remove it.")));
            }
            else if (directive.Attribute == KnownNames.MapIgnore)
            {
                diagnostics.Add(new DiagnosticInfo(
                    DiagnosticDescriptors.UnscopedIgnoreNoMatch,
                    place,
                    $"{directive.Written} on '{method.Name}' names no destination member of any object that is mapped there — it excludes nothing " +
                    "(directive names match exactly, including case); fix the name or remove the attribute"));
            }
        }

        // ── What stands on the class ──────────────────────────────────────────────────────────────────────────────

        /// <summary>
        ///     Reports each <c>[MapIgnore]</c> on the class for each pair of types that the class does not declare and that a member, an element or
        ///     an arm leads to, where the ignore could be meant for it and does not hold (DWARF090), and each one that names nothing (DWARF095)
        ///     (round 37, M-42).
        /// </summary>
        /// <remarks>
        ///     It holds for the pairs that the class declares, wherever an object of one is met. For any other it was dropped without a word where a
        ///     declared pair has the member too, and called one that names nothing where none has.
        /// </remarks>
        private static void JudgeIgnoresOfTheClass(MapperPolicy policy, BuiltMaps built)
        {
            var diagnostics = built.Acc.Diagnostics;

            // What a map that was refused would have led to is not known, and the name can be for that.
            var isAllKnown = !diagnostics.Exists(report => report.IsError && !IsAnsweredByAnIgnore(report));
            var maps = new Lazy<List<IGrouping<(string, string), JudgedMap>>>(() => MapsByPair(policy, built));
            var judged = new HashSet<string>(IgnoreNameComparer);
            foreach (var (attribute, place) in WrittenOn(built.Decls.ClassSymbol))
                foreach (var name in ReadIgnores([attribute]).Where(judged.Add))
                {
                    var directive = new WrittenDirective(KnownNames.MapIgnore, name, place);
                    var isRead = IsForADeclaredPair(name, policy, built);
                    var missed = maps.Value
                                     .Select(ofThePair => ofThePair.Select(map => NotReachedFromTheClass(directive, map, isRead, policy, built)).FirstOrDefault(report => report is not null))
                                     .OfType<DiagnosticInfo>()
                                     .ToList();
                    diagnostics.AddRange(missed);
                    if (!isRead && missed.Count == 0 && isAllKnown)
                    {
                        diagnostics.Add(new DiagnosticInfo(
                            DiagnosticDescriptors.UnscopedIgnoreNoMatch,
                            LocationInfo.FromReference(place),
                            $"{directive.Written} on mapper '{built.Decls.ClassSymbol.Name}' names no destination member of any pair that this mapper declares — it excludes nothing " +
                            "(directive names match exactly, including case); fix the name or remove the attribute"));
                    }
                }
        }

        /// <summary>Whether a pair that the class declares, or a query of it, makes or fills an object with a member of the <paramref name="name" />.</summary>
        private static bool IsForADeclaredPair(string name, MapperPolicy policy, BuiltMaps built)
        {
            var decls = built.Decls;
            return DeclaredPairs(decls).Where(pair => !IsConvertedWhole(decls, policy, pair.Source, pair.Target))
                                       .Select(pair => pair.Target)
                                       .Concat(Queries(decls).Select(query => MadeByItsMembers(query.Made)).OfType<ITypeSymbol>())
                                       .Any(target => IgnorableMembers(target, decls.Own.Compilation, policy.AllowNonPublic, built.Acc.IgnorableMembersMemo).ContainsKey(name));
        }

        /// <summary>
        ///     Whether an ignore of the member is one way to answer <paramref name="report" />: then one with a wrong name can be why it comes, and
        ///     the map was worked out all the same.
        /// </summary>
        private static bool IsAnsweredByAnIgnore(DiagnosticInfo report)
        {
            return ReferenceEquals(report.Descriptor, DiagnosticDescriptors.UnmappedMember) ||
                   ReferenceEquals(report.Descriptor, DiagnosticDescriptors.ReadOnlyDestinationMember) ||
                   ReferenceEquals(report.Descriptor, DiagnosticDescriptors.AutoMatchDisabled);
        }

        /// <summary>
        ///     The helpers that map an object member by member, and the objects that are made without one, by the pair. Those of a pair that the
        ///     class declares go by its ignores, so there is nothing to report of them.
        /// </summary>
        private static List<IGrouping<(string, string), JudgedMap>> MapsByPair(MapperPolicy policy, BuiltMaps built)
        {
            var registry = built.Acc.NestedRegistry;
            return built.Pairs.Keys.SelectMany(helper => MapsCalled(helper, null, built))
                        .Concat(registry.MadeInPlace.Concat(StructsCopied(registry)).Select(made => new ReachedMap("", made.Source, made.Target, null, null) { Given = made.Given }))
                        .Where(map => map.MapsMembers)
                        .Select(map => Judged(map, policy, built))
                        .GroupBy(map => (TypeNames.Identity(map.Map.Source), TypeNames.Identity(map.Map.Target)))
                        .ToList();
        }

        private static IEnumerable<(ITypeSymbol Source, ITypeSymbol Target, IReadOnlyList<(string Member, string? Source)> Given)> StructsCopied(NestedMappingRegistry registry)
        {
            return registry.Copied.SelectMany(copied => CopiedStructs(copied.Source, copied.Target));
        }

        /// <summary>The report (DWARF090) that an ignore on the class does not hold in <paramref name="map" />, or <see langword="null" /> where there is none to make.</summary>
        private static DiagnosticInfo? NotReachedFromTheClass(WrittenDirective directive, JudgedMap map, bool isRead, MapperPolicy policy, BuiltMaps built)
        {
            if (FateOf(directive, map, policy, built) is not { Instead: { } instead } fate)
            {
                return null;
            }

            var (from, to) = TypeNames.PairInAMessage(map.Map.Source, map.Map.Target);
            return new DiagnosticInfo(
                DiagnosticDescriptors.DirectiveDoesNotReach,
                LocationInfo.FromReference(directive.Place),
                $"{directive.Written} on '{built.Decls.ClassSymbol.Name}' does not reach {TypeNames.One(from)} that becomes {TypeNames.One(to)}: " +
                "it holds for the pairs of types that the class declares, by a mapping method, a query or a [GenerateMap], and this is none of them. " +
                $"There {instead}. {RemedyFor(directive, map, fate, isRead)}");
        }

        /// <summary>
        ///     Marks as followed what the class says of a pair and what is done anyway where no map of the pair is there to follow it: that a member
        ///     is given what it is given, and of a struct whose memory is copied that a null leaves a member as it is, since that begins
        ///     with the null. Anything else that is said of such a pair is not done there, and stays reported (DWARF056).
        /// </summary>
        private static void FollowWhatIsDoneInPlace(MapperDeclarations decls, NestedMappingRegistry registry)
        {
            foreach (var (source, target, given) in registry.MadeInPlace.Concat(StructsCopied(registry)))
                foreach (var directive in decls.PairProps.Where(p => IsPairPropMatch(p, source, target)))
                    directive.Consumed |= IsDoneAnyway(directive, given);

            foreach (var (source, target, _) in StructsCopied(registry))
                MarkNullSkipsFollowed(decls, source, target);
        }
    }
}
