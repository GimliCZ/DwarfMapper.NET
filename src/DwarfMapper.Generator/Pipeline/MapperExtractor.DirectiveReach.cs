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
        ///     collection, of a value and of a union (round 37, M-34).
        /// </summary>
        private static void ReportDirectivesOfASingleObject(IMethodSymbol method, List<DiagnosticInfo> diagnostics)
        {
            foreach (var (directive, place) in WrittenOn(method))
                if (KnownNames.IsOurs(directive.AttributeClass) &&
                    KnownNames.AttributeSimpleName(directive.AttributeClass) is KnownNames.FlattenGraph or KnownNames.MapDenseEnumKeys or KnownNames.ReverseMap)
                {
                    diagnostics.Add(new DiagnosticInfo(
                        DiagnosticDescriptors.DirectiveNotReadAtThisEndpoint,
                        LocationInfo.FromReference(place),
                        $"{AsWritten(place.GetSyntax())} on '{method.Name}' is not read: it is about the map of one object, and '{method.Name}' maps none itself. " +
                        "Put it on the map it is meant for."));
                }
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
            LocationInfo? Location);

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
        /// <param name="Model">What it came to; <see langword="null" /> when it was refused, and for a copy of memory.</param>
        private sealed record ReachedMap(string Name, ITypeSymbol Source, ITypeSymbol Target, IMethodSymbol? Inside, MapMethodModel? Model)
        {
            /// <summary>Whether it is a map of the class, by a method or by a pair that the class names, and not a helper.</summary>
            public bool IsOfTheClass { get; init; }

            /// <summary>Whether it copies the memory that the objects lie in.</summary>
            public bool IsBlockCopy { get; init; }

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
                yield return new ReachedMap(name, copied.Source, copied.Target, null, null) { IsBlockCopy = true };
            }
            else
            {
                foreach (var (_, source, target) in built.Decls.MapperMethods.Where(map => map.Name == name && (takes is null || TypeNames.Identity(map.ParamType) == takes)))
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
        /// </remarks>
        private static void ReportSourceCoverageOwed(HandOver owed, MapperPolicy policy, BuiltMaps built)
        {
            var decls = built.Decls;
            var ignoreSources = owed.Method is null ? [] : ReadIgnoreSources(owed.Method.GetAttributes()).ToList();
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

        /// <summary>A directive about members, as it stands on a map.</summary>
        /// <param name="Attribute">The name of its class (<see cref="KnownNames" />).</param>
        /// <param name="Member">The member it names: one of the source for <c>[Flatten]</c>, none for <c>[MapNullSkip]</c>, else one of the target or a path into it.</param>
        /// <param name="Place">Where it is written.</param>
        private sealed record MethodDirective(string Attribute, string Member, SyntaxReference Place)
        {
            /// <summary>What a <c>[MapProperty]</c> maps the member from.</summary>
            public string? Source { get; init; }

            /// <summary>Whether a <c>[MapProperty]</c> says nothing else.</summary>
            public bool IsPlain { get; init; }

            /// <summary>Whether a <c>[MapProperty]</c> gives a <c>StringFormat</c>, which the form for a pair has none of.</summary>
            public bool HasFormat { get; init; }

            /// <summary>Whether a <c>[MapNullSkip]</c> asks for the skip.</summary>
            public bool Skips { get; init; }

            /// <summary>The directive as its author wrote it.</summary>
            public string Written => AsWritten(Place.GetSyntax());
        }

        /// <summary>
        ///     The directives on <paramref name="method" /> that are about members, each read alone by the readers that the maps are made
        ///     with: what they do not take for a directive is none here either.
        /// </summary>
        private static IEnumerable<MethodDirective> DirectivesWrittenOn(IMethodSymbol method)
        {
            foreach (var (attribute, place) in WrittenOn(method))
            {
                ImmutableArray<AttributeData> alone = [attribute];
                var said = DirectivesIn(alone, []);
                var formats = ReadStringFormats(alone);
                foreach (var (source, target, use, allowNull) in said.Named)
                    yield return new MethodDirective(KnownNames.MapProperty, target, place)
                    {
                        Source = source,
                        HasFormat = formats.Count > 0,
                        IsPlain = use is null && !allowNull && said.Extras.Count == 0 && formats.Count == 0
                    };

                foreach (var ignored in said.Ignored)
                    yield return new MethodDirective(KnownNames.MapIgnore, ignored, place);

                foreach (var value in said.Values)
                    yield return new MethodDirective(KnownNames.MapValue, value.Target, place);

                foreach (var root in said.FlattenRoots)
                    yield return new MethodDirective(KnownNames.Flatten, root, place);

                foreach (var shared in said.Shared)
                    yield return new MethodDirective(KnownNames.MapShare, shared, place);

                foreach (var copied in said.Reinterpreted)
                    yield return new MethodDirective(KnownNames.Reinterpret, copied, place);

                if (ReadMapNullSkip(alone) is { } skips)
                {
                    yield return new MethodDirective(KnownNames.MapNullSkip, "", place) { Skips = skips };
                }
            }
        }

        /// <summary>A map that objects are handed to, and what a directive is judged by there.</summary>
        /// <param name="Map">The map.</param>
        /// <param name="Followed">The declared map whose directives it goes by; <see langword="null" /> when only the class speaks of its pair.</param>
        /// <param name="MemberNamed">Gives the member that a directive's name is for.</param>
        /// <param name="IsLeft">Tells whether nothing is said there of what a member is mapped from.</param>
        /// <param name="IsCopied">Tells whether it is said there how a member is copied. A plain rename can be said beside that, and nothing else.</param>
        /// <param name="IsGathered">Tells whether a <c>[FlattenGraph]</c> fills a member there. Nothing can be said beside that.</param>
        /// <param name="Members">What a <c>[MapIgnore]</c> can name there.</param>
        /// <param name="Mapped">What the map gives its members and its constructor; <see langword="null" /> when it was refused.</param>
        private sealed record JudgedMap(
            ReachedMap Map,
            IMethodSymbol? Followed,
            Func<string, string> MemberNamed,
            Func<string, bool> IsLeft,
            Func<string, bool> IsCopied,
            Func<string, bool> IsGathered,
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
        private sealed record Fate(string? Instead = null, string? Meant = null);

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
            foreach (var directive in DirectivesWrittenOn(method))
            {
                var isRead = handOver.Updated is not null || behind.Value.Followers.Exists(map => FateOf(directive, map, policy, built) is not null);
                var isNowhere = !isRead && behind.Value.AreAll;
                foreach (var map in behind.Value.Others)
                    if (FateOf(directive, map, policy, built) is { } fate)
                    {
                        isNowhere = false;
                        if (fate.Instead is not null)
                        {
                            diagnostics.Add(NotReached(directive, method, map, fate, isRead));
                        }
                    }

                if (isNowhere)
                {
                    ReportADirectiveForNothing(directive, method, behind.Value, diagnostics);
                }
            }
        }

        private static JudgedMaps MapsJudgedBehind(IMethodSymbol method, HandOver handOver, MapperPolicy policy, BuiltMaps built)
        {
            var maps = handOver.Updated is { } pair ? MapsOfThePairBehind(pair, handOver.Calls, built) : MapsBehind(handOver.Calls, false, static _ => false, built);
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
            var followed = DeclaredMapFollowed(decls, map.Inside, map.Source, map.Target);
            var said = WithThoseOfTheClass(decls,
                followed is null ? null : DirectivesOn(followed, InheritedBy(decls, followed, map.Source, map.Target)),
                map.Source,
                map.Target,
                policy.AllowNonPublic);
            var memberNamed = MemberNamedIn(map.Target, compilation, policy.AllowNonPublic);
            var mapped = map.IsBlockCopy
                ? MemberFacts.Writable(map.Target, compilation, policy.AllowNonPublic).Select(member => new MemberMap(member.Name, member.Name)).ToList()
                : map.Model?.Members.Concat(map.Model.ConstructorArguments).ToList();
            return new JudgedMap(map,
                followed,
                memberNamed,
                LeftBy(said, memberNamed),
                IsOneOf(said.Shared.Concat(said.Reinterpreted).Concat(said.Dense.Select(dense => dense.Member))),
                IsOneOf(followed is null ? [] : ReadFlattenGraphAttributes(followed).Select(graph => graph.TargetCollection)),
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
        private static Fate? FateOf(MethodDirective directive, JudgedMap map, MapperPolicy policy, BuiltMaps built)
        {
            return directive.Attribute switch
            {
                KnownNames.Flatten => FateOfAFlatten(directive, map, policy, built.Decls.Own.Compilation),
                KnownNames.MapNullSkip => FateOfANullSkip(directive, map, policy, built.Decls),
                _ => FateOfAMember(directive, map, policy, built.Decls.Own.Compilation)
            };
        }

        private static Fate? FateOfAMember(MethodDirective directive, JudgedMap map, MapperPolicy policy, Compilation compilation)
        {
            // An ignore is matched with the members alone. Everything else can name a parameter of the constructor too.
            var named = directive.Member.Split('.')[0];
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
                mapped?.TargetName.IndexOf('.') >= 0 ||
                HoldsAnyway(directive, member, mapped, map, policy, compilation))
            {
                return new Fate();
            }

            return mapped is { SourceName: { Length: > 0 } from }
                ? new Fate($"'{member}' is mapped from '{from}' as if nothing were said of it", $"[MapProperty<{PairOf(map)}>(\"{from}\", \"{member}\")]")
                : new Fate($"nothing is said of '{member}'");
        }

        /// <summary>Whether a map does with <paramref name="member" /> what <paramref name="directive" /> says, though it does not know of it.</summary>
        private static bool HoldsAnyway(MethodDirective directive, string member, MemberMap? mapped, JudgedMap map, MapperPolicy policy, Compilation compilation)
        {
            return directive.Attribute switch
            {
                KnownNames.MapIgnore => mapped is null && map.Mapped is not null && IsLeftOutAnyway(member, map, policy, compilation),
                KnownNames.MapProperty => directive.IsPlain && mapped?.SourceName == directive.Source,
                KnownNames.MapShare => mapped is { ConverterMethod: null },
                KnownNames.Reinterpret => mapped is not null && (mapped.ConverterMethod is null || GeneratedNames.CopiesABlock(mapped.ConverterMethod)),
                _ => false
            };
        }

        /// <summary>
        ///     Whether a member that a map gives nothing is left out by rule: an obsolete one under <c>IgnoreObsoleteMembers</c>, and one that
        ///     the source does not have, when it cannot be set or its parameter has a default. Any other was reported, and an ignore would answer that.
        /// </summary>
        private static bool IsLeftOutAnyway(string member, JudgedMap map, MapperPolicy policy, Compilation compilation)
        {
            return (policy.IgnoreObsolete && IsObsolete(map.Members[member])) ||
                   (!HasAReadable(map, member, NamesComparedBy(policy), policy, compilation) &&
                    (!MemberFacts.Writable(map.Map.Target, compilation, policy.AllowNonPublic).Any(m => m.Name == member) ||
                     ConstructorParametersOf(map.Map.Target).Any(p => p.IsOptional && StringComparer.OrdinalIgnoreCase.Equals(p.Name, member))));
        }

        private static Fate? FateOfAFlatten(MethodDirective directive, JudgedMap map, MapperPolicy policy, Compilation compilation)
        {
            // What it has to say of its root is said on the map that goes by it.
            var comparer = NamesComparedBy(policy);
            var leaves = ResolveFlattenInfos([directive.Member], map.Map.Source, comparer, compilation, policy.AllowNonPublic, false, null, new List<DiagnosticInfo>())
                         .SelectMany(root => root.Leaves)
                         .Select(leaf => leaf.Name)
                         .ToList();
            var taken = map.Members.Keys.Where(member => leaves.Contains(member, comparer)).ToList();
            if (taken.Count == 0)
            {
                return null;
            }

            return taken.Exists(member => map.IsLeft(member) &&
                                          !HasAReadable(map, member, comparer, policy, compilation) &&
                                          map.Mapped?.Any(m => map.MemberNamed(m.TargetName) == member) != true)
                ? new Fate($"nothing is taken out of '{directive.Member}'")
                : new Fate();
        }

        private static Fate FateOfANullSkip(MethodDirective directive, JudgedMap map, MapperPolicy policy, MapperDeclarations decls)
        {
            // Asked with both answers of the mapper, one that is said of the pair itself is the same. And a struct whose memory is copied
            // begins with the null that it would keep: it has no constructor of its own.
            if (policy.SkipNullSrc == directive.Skips || Skips(true) == Skips(false) || map.Map.Model is not { } model)
            {
                return new Fate();
            }

            var sourceWhoseNullIsSkipped = SourceWhoseNullIsSkipped((map.Map.Source, map.Map.Target), decls.Own.Compilation, policy.AllowNonPublic, NamesComparedBy(policy), false);
            return model.Members.Any(member => !map.IsGathered(member.TargetName) && sourceWhoseNullIsSkipped(member) is { } type && (!type.IsReferenceType || SourceMayBeNullRef(type)))
                ? new Fate($"a member whose source is null {(directive.Skips ? "takes the null" : "keeps its value")} as if nothing were said of it", $"[MapNullSkip<{PairOf(map)}>({BoolLiteral(!directive.Skips)})]")
                : new Fate();

            bool Skips(bool byDefault)
            {
                return ResolveNullSkip(decls.PairNullSkips, map.Followed, map.Map.Source, map.Map.Target, byDefault);
            }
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
            return TypeNames.InAnAttribute(map.Map.Source) + ", " + TypeNames.InAnAttribute(map.Map.Target);
        }

        /// <summary>The report (DWARF090) that <paramref name="directive" /> does not hold in <paramref name="map" />.</summary>
        /// <param name="directive">The directive.</param>
        /// <param name="method">The map it stands on.</param>
        /// <param name="map">The one it does not reach.</param>
        /// <param name="fate">What becomes of it there.</param>
        /// <param name="isRead">Whether another map, or the update itself, goes by it.</param>
        private static DiagnosticInfo NotReached(MethodDirective directive, IMethodSymbol method, JudgedMap map, Fate fate, bool isRead)
        {
            var from = TypeNames.InAMessage(map.Map.Source);
            var to = TypeNames.InAMessage(map.Map.Target);
            var inside = UpdatedTarget(method) is null ? "" : " inside the object that it updates";
            var through = map.Followed is null
                ? "the map of that pair, which is shared by every route to it and takes its configuration only from directives that name the pair"
                : $"'{map.Followed.Name}({from})', which takes its configuration from what stands on it and from directives that name the pair";
            return new DiagnosticInfo(
                DiagnosticDescriptors.DirectiveDoesNotReach,
                LocationInfo.FromReference(directive.Place),
                $"{directive.Written} on '{method.Name}' does not reach a '{from}'{inside}: it becomes a '{to}' through {through}. There {fate.Instead}. {RemedyFor(directive, map, fate, isRead)}");
        }

        /// <summary>What to write for <paramref name="directive" /> to hold in <paramref name="map" /> too, or where it is meant for nothing else, instead.</summary>
        private static string RemedyFor(MethodDirective directive, JudgedMap map, Fate fate, bool isRead)
        {
            if (directive.Attribute == KnownNames.Flatten)
            {
                return $"Write [MapProperty<{PairOf(map)}>(\"{directive.Member}.<leaf>\", \"<leaf>\")] on the mapper class, one for each leaf.";
            }

            var name = directive.Attribute.Substring(0, directive.Attribute.Length - nameof(Attribute).Length);
            if (directive.HasFormat || directive.Attribute is KnownNames.MapShare or KnownNames.Reinterpret)
            {
                var from = TypeNames.InAMessage(map.Map.Source);
                var where = map.Followed is null ? $"a declared map of the pair, 'partial {TypeNames.InAMessage(map.Map.Target)} <Name>({from} source)'," : $"'{map.Followed.Name}({from})'";
                return $"[{name}]{(directive.HasFormat ? " with a StringFormat" : "")} cannot name a pair: put it on {where} " +
                       (!isRead ? "instead." : fate.Meant is null ? "as well." : $"as well, or write {fate.Meant} on the mapper class to say that it is meant.");
            }

            var arguments = directive.Written.IndexOf('(') is >= 0 and var start ? directive.Written.Substring(start, directive.Written.Length - start - 1) : "";
            var pair = directive.Attribute is KnownNames.MapIgnore or KnownNames.MapValue ? TypeNames.InAnAttribute(map.Map.Target) : PairOf(map);
            return $"Write [{name}<{pair}>{arguments}] on the mapper class " +
                   (!isRead ? "instead." : fate.Meant is null ? "for it to hold there too." : $"for it to hold there too, or {fate.Meant} to say that it is meant.");
        }

        /// <summary>
        ///     Reports a directive that no map goes by, nor could go by. Where the arm of a dispatch's own pair goes by what stands on the
        ///     method, it has reported it already, but for a <c>[MapIgnore]</c> (DWARF095).
        /// </summary>
        private static void ReportADirectiveForNothing(MethodDirective directive, IMethodSymbol method, JudgedMaps behind, List<DiagnosticInfo> diagnostics)
        {
            var place = LocationInfo.FromReference(directive.Place);
            if (behind.Followers.Count == 0)
            {
                diagnostics.Add(new DiagnosticInfo(
                    DiagnosticDescriptors.DirectiveDoesNotReach,
                    place,
                    $"{directive.Written} on '{method.Name}' does not reach anything: " +
                    (behind.Others.Count == 0 ? "no object is mapped there by its members. Remove it." : "no object that is mapped there has what it names. Fix the name or remove it.")));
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
    }
}
