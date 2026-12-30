// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using DwarfMapper.Generator.Core;
using DwarfMapper.Generator.Diagnostics;
using Microsoft.CodeAnalysis;

namespace DwarfMapper.Generator.Pipeline
{
    internal static partial class MapperExtractor
    {
        private static List<PairConstructor> ReadPairConstructors(INamedTypeSymbol classSymbol)
        {
            var result = new List<PairConstructor>();
            foreach (var attr in classSymbol.GetAttributes())
            {
                var ac = attr.AttributeClass;
                if (ac is null || ac.Name != KnownNames.MapConstructor || ac.TypeArguments.Length != 2 || !KnownNames.IsNamespace(ac.ContainingNamespace, KnownNames.Ns))
                {
                    continue;
                }

                if (attr.ConstructorArguments.Length != 1)
                {
                    continue;
                }

                // A null factory name names no method, exactly as a name matching none does. It is kept, so the pair
                // reports DWARF059 (or DWARF056 when no pair matches) instead of the directive vanishing silently.
                var method = attr.ConstructorArguments[0].Value as string ?? string.Empty;

                result.Add(new PairConstructor
                {
                    Source = ac.TypeArguments[0],
                    Target = ac.TypeArguments[1],
                    Method = method,
                    Loc = LocationInfo.FromReference(attr.ApplicationSyntaxReference)
                });
            }

            return result;
        }

        /// <summary>
        ///     Names of the destination members the generator must <b>not</b> assign when a factory constructs the
        ///     target (<c>[MapConstructor]</c>): everything except a plain post-construction-settable member. That is,
        ///     <c>init</c>-only, <c>required</c>, and get-only/read-only members — all of which can only be set at
        ///     construction time and are therefore the factory's responsibility. Of members of one name, the one that the name
        ///     means decides.
        /// </summary>
        private static HashSet<string> CollectFactoryExcludedMembers(INamedTypeSymbol target, Compilation compilation, bool allowNonPublic)
        {
            return new HashSet<string>(MemberFacts.Named(target, compilation, allowNonPublic)
                .Where(m => m is IPropertySymbol { IsRequired: true } or IPropertySymbol { SetMethod: null or { IsInitOnly: true } } or IFieldSymbol { IsRequired: true } or IFieldSymbol { IsReadOnly: true })
                .Select(m => m.Name), StringComparer.Ordinal);
        }

        private static List<PairProp> ReadPairMapProperties(INamedTypeSymbol classSymbol)
        {
            var result = new List<PairProp>();
            foreach (var attr in classSymbol.GetAttributes())
            {
                var ac = attr.AttributeClass;
                if (ac is null || ac.Name != KnownNames.MapProperty || ac.TypeArguments.Length != 2 || !KnownNames.IsNamespace(ac.ContainingNamespace, KnownNames.Ns))
                {
                    continue;
                }

                if (attr.ConstructorArguments.Length != 2)
                {
                    continue;
                }

                // A null member name names no member, exactly as a name matching none does. It is kept, so the pair
                // reports DWARF009 / DWARF008 instead of the directive vanishing silently.
                var src = attr.ConstructorArguments[0].Value as string ?? string.Empty;
                var tgt = attr.ConstructorArguments[1].Value as string ?? string.Empty;

                string? use = null;
                var hasNull = false;
                TypedConstant nullSub = default;
                string? when = null;
                var allowNull = false;
                var keepDefault = false;
                foreach (var na in attr.NamedArguments)
                    if (na.Key == "Use" && na.Value.Value is string u)
                    {
                        use = u;
                    }
                    else if (na.Key == "NullSubstitute")
                    {
                        hasNull = true;
                        nullSub = na.Value;
                    }
                    else if (na.Key == "When" && na.Value.Value is string w)
                    {
                        when = w;
                    }
                    else if (na.Key == "AllowNull" && na.Value.Value is true)
                    {
                        allowNull = true;
                    }
                    else if (na.Key == "KeepDefault" && na.Value.Value is true)
                    {
                        keepDefault = true;
                    }

                result.Add(new PairProp
                {
                    Source = ac.TypeArguments[0],
                    Target = ac.TypeArguments[1],
                    SrcMember = src,
                    TgtMember = tgt,
                    Use = use,
                    HasNullSub = hasNull,
                    NullSub = nullSub,
                    When = when,
                    AllowNull = allowNull,
                    KeepDefault = keepDefault,
                    Loc = LocationInfo.FromReference(attr.ApplicationSyntaxReference)
                });
            }

            return result;
        }

        private static List<PairIgnore> ReadPairIgnores(INamedTypeSymbol classSymbol)
        {
            var result = new List<PairIgnore>();
            foreach (var attr in classSymbol.GetAttributes())
            {
                var ac = attr.AttributeClass;
                if (ac is null || ac.Name != KnownNames.MapIgnore || ac.TypeArguments.Length != 1 || !KnownNames.IsNamespace(ac.ContainingNamespace, KnownNames.Ns))
                {
                    continue;
                }

                if (attr.ConstructorArguments.Length != 1)
                {
                    continue;
                }

                // A null member name names no member, exactly as a name matching none does. It is kept, so the pair
                // reports DWARF095 (or DWARF056 when no pair matches) instead of the directive vanishing silently.
                var member = attr.ConstructorArguments[0].Value as string ?? string.Empty;

                result.Add(new PairIgnore
                {
                    Target = ac.TypeArguments[0],
                    Member = member,
                    Loc = LocationInfo.FromReference(attr.ApplicationSyntaxReference)
                });
            }

            return result;
        }

        /// <summary>
        ///     True when a pair-scoped <c>[MapConstructor&lt;S,T&gt;]</c> names exactly <c>(src, tgt)</c>.
        /// </summary>
        private static bool IsPairCtorMatch(PairConstructor pc, ITypeSymbol src, ITypeSymbol tgt)
        {
            return SymbolEqualityComparer.Default.Equals(pc.Source, src) && SymbolEqualityComparer.Default.Equals(pc.Target, tgt);
        }

        /// <summary>
        ///     Non-mutating query form of the <c>[MapConstructor&lt;S,T&gt;]</c> lookup — see
        ///     <see cref="AnyPairProp" />'s remarks for why asking must not mark anything <c>Consumed</c>.
        /// </summary>
        /// <remarks>
        ///     Round 29 T0.2c review fix 1. The blit gate needs this because a factory is baked into whichever
        ///     route the element pair takes, and under Preserve/SetNull that route is the SYNTHESIZED helper
        ///     rather than the declared method — so the "did the user declare a conversion?" question answers no
        ///     and the pair still is not blittable. Callers must scope the question to pairs some
        ///     <c>[GenerateMap&lt;S,T&gt;]</c> declares, which is the same scoping
        ///     <c>DrainNestedMappingQueue</c>'s factory wiring applies: a <c>[MapConstructor]</c> naming an
        ///     undeclared pair is honoured by nobody and reported by DWARF056.
        /// </remarks>
        private static bool AnyPairConstructor(List<PairConstructor> all, ITypeSymbol src, ITypeSymbol tgt)
        {
            foreach (var pc in all)
                if (IsPairCtorMatch(pc, src, tgt))
                {
                    return true;
                }

            return false;
        }

        /// <summary>
        ///     The method a <c>[MapConstructor]</c> names: the overload that is called for a source of its pair, when it gives the
        ///     pair's target. Its <c>Name</c> is <see langword="null" /> when there is none.
        /// </summary>
        /// <remarks>
        ///     The first overload declared that fits was taken for it, while C# calls the closest one, as for a <c>Use</c>
        ///     (<see cref="OverloadsTaking" />).
        /// </remarks>
        private static (string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType) FactoryCalled(
            Compilation compilation,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> methods,
            PairConstructor directive)
        {
            return OverloadsTaking(compilation, methods, directive.Method, directive.Source)
                .FirstOrDefault(m => HasImplicitConversion(compilation, m.ReturnType, directive.Target));
        }

        /// <summary>True when a pair-scoped <c>[MapProperty&lt;S,T&gt;]</c> targets exactly <c>(src, tgt)</c>.</summary>
        private static bool IsPairPropMatch(PairProp p, ITypeSymbol src, ITypeSymbol tgt)
        {
            return TypeFacts.IsNamedBy(src, p.Source) && TypeFacts.IsNamedBy(tgt, p.Target);
        }

        /// <summary>True when a pair-scoped <c>[MapIgnore&lt;T&gt;]</c>/<c>[MapValue&lt;T&gt;]</c> targets exactly <c>tgt</c>.</summary>
        private static bool IsPairTargetMatch(ITypeSymbol candidateTarget, ITypeSymbol tgt)
        {
            return TypeFacts.IsNamedBy(tgt, candidateTarget);
        }

        /// <summary>
        ///     Returns the pair-scoped explicit renames and NullSubstitute/When extras for the <c>(src → tgt)</c> pair. Who maps
        ///     by them marks them as followed (<see cref="MarkFollowed" />); to read them does not.
        /// </summary>
        private static (List<(string Source, string Target, string? Use, bool AllowNull)> Explicit,
            List<(string Target, bool HasNullSub, TypedConstant NullSub, string? When, string? NullSubLiteral, bool KeepDefault)> Extras)
            MatchPairProps(List<PairProp> all, ITypeSymbol src, ITypeSymbol tgt)
        {
            var ex = new List<(string Source, string Target, string? Use, bool AllowNull)>();
            var extras = new List<(string Target, bool HasNullSub, TypedConstant NullSub, string? When, string? NullSubLiteral, bool KeepDefault)>();
            foreach (var p in all)
            {
                if (!IsPairPropMatch(p, src, tgt))
                {
                    continue;
                }

                ex.Add((p.SrcMember, p.TgtMember, p.Use, p.AllowNull));
                if (p.HasNullSub || p.When is not null || p.KeepDefault)
                {
                    extras.Add((p.TgtMember, p.HasNullSub, p.NullSub, p.When, p.NullSubLiteral, p.KeepDefault));
                }
            }

            return (ex, extras);
        }

        /// <summary>
        ///     True when some pair-scoped <c>[MapProperty&lt;S,T&gt;]</c> targets exactly <c>(src, tgt)</c>, by the rule of
        ///     <see cref="MatchPairProps" />, and asks for more than a copy of the memory gives. For a caller deciding whether to
        ///     REFUSE a fast path because a directive customizes the pair (round 29 T0.2 fix-round-2). It follows nothing, and must not say
        ///     so: a directive that nothing else applies would vanish from the DWARF056 "matched no pair" sweep instead of being flagged.
        /// </summary>
        /// <remarks>
        ///     That a member is given what the copy gives it can be said to answer a report, and then nothing is to change by it. Said twice
        ///     of one member it is refused (DWARF011), by the map that is made for the pair.
        /// </remarks>
        private static bool AnyPairProp(List<PairProp> all, ITypeSymbol src, ITypeSymbol tgt)
        {
            var named = new HashSet<string>(StringComparer.Ordinal);
            return all.Exists(p => IsPairPropMatch(p, src, tgt) &&
                                   (!named.Add(p.TgtMember) ||
                                    !BlittableProof.SameBytesIgnoringNames(src, tgt) ||
                                    !CopiedStructs(src, tgt).Take(1).Any(copied => IsDoneAnyway(p, copied.Given))));
        }

        /// <summary>Whether <paramref name="directive" /> says no more than that a member is given what it is <paramref name="given" /> without it.</summary>
        private static bool IsDoneAnyway(PairProp directive, IReadOnlyList<(string Member, string? Source)> given)
        {
            return directive is { Use: null, When: null, HasNullSub: false, AllowNull: false, KeepDefault: false } && given.Contains((directive.TgtMember, directive.SrcMember));
        }

        private static HashSet<string> MatchPairIgnores(List<PairIgnore> all, ITypeSymbol tgt)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var ig in all)
                if (IsPairTargetMatch(ig.Target, tgt))
                {
                    set.Add(ig.Member);
                }

            return set;
        }

        /// <summary>Whether <see cref="MatchPairIgnores" /> would find one — see <see cref="AnyPairProp" />.</summary>
        private static bool AnyPairIgnore(List<PairIgnore> all, ITypeSymbol tgt)
        {
            foreach (var ig in all)
                if (IsPairTargetMatch(ig.Target, tgt))
                {
                    return true;
                }

            return false;
        }

        private static List<PairValue> ReadPairMapValues(INamedTypeSymbol classSymbol)
        {
            var result = new List<PairValue>();
            foreach (var attr in classSymbol.GetAttributes())
            {
                var ac = attr.AttributeClass;
                if (ac is null || ac.Name != KnownNames.MapValue || ac.TypeArguments.Length != 1 || !KnownNames.IsNamespace(ac.ContainingNamespace, KnownNames.Ns))
                {
                    continue;
                }

                if (attr.ConstructorArguments.Length == 0)
                {
                    continue;
                }

                // A null target name names no member, exactly as a name matching none does. It is kept, so the pair
                // reports DWARF042 instead of the directive vanishing silently.
                var target = attr.ConstructorArguments[0].Value as string ?? string.Empty;

                var use = TryGetNamedArgument(attr.NamedArguments, "Use", out var u) ? u.Value as string : null;

                // Two-arg ctor → constant value in [1]; one-arg ctor → Use-driven (mirrors ReadMapValues).
                var isConstant = attr.ConstructorArguments.Length == 2 && use is null;
                var value = attr.ConstructorArguments.Length == 2 ? attr.ConstructorArguments[1] : default;
                result.Add(new PairValue
                {
                    Target = ac.TypeArguments[0],
                    Member = target,
                    IsConstant = isConstant,
                    Value = value,
                    Use = use,
                    Loc = LocationInfo.FromReference(attr.ApplicationSyntaxReference)
                });
            }

            return result;
        }

        private static List<(string Target, bool IsConstant, TypedConstant Value, string? Use, string? ConstLiteral)>
            MatchPairValues(List<PairValue> all, ITypeSymbol tgt)
        {
            var result = new List<(string Target, bool IsConstant, TypedConstant Value, string? Use, string? ConstLiteral)>();
            foreach (var v in all)
                if (IsPairTargetMatch(v.Target, tgt))
                {
                    result.Add((v.Member, v.IsConstant, v.Value, v.Use, v.ConstLiteral));
                }

            return result;
        }

        /// <summary>Whether <see cref="MatchPairValues" /> would find one — see <see cref="AnyPairProp" />.</summary>
        private static bool AnyPairValue(List<PairValue> all, ITypeSymbol tgt)
        {
            foreach (var v in all)
                if (IsPairTargetMatch(v.Target, tgt))
                {
                    return true;
                }

            return false;
        }

        /// <summary>
        ///     What the mapper says about <paramref name="source" /> → <paramref name="target" />, for the map of the pair that
        ///     follows <paramref name="method" />: what that method says, then what the class says of the pair where the method is
        ///     silent about a member, and the class's own <c>[MapIgnore]</c>s when it declares the pair.
        /// </summary>
        /// <param name="decls">What the class declares.</param>
        /// <param name="method">The method, or <see langword="null" /> for a pair none is declared for.</param>
        /// <param name="inherited">The renames that a <c>[ReverseMap]</c> brings to the method.</param>
        /// <param name="source">The pair's source.</param>
        /// <param name="target">The pair's destination.</param>
        /// <param name="allowNonPublic">Whether a directive can name a member that is not public.</param>
        /// <remarks>
        ///     Every kind of map asks here. Each collected these by itself, and a directive that one of them did not read was lost
        ///     there without a word (round 37, item D).
        /// </remarks>
        private static PairDirectives DirectivesOf(
            MapperDeclarations decls,
            IMethodSymbol? method,
            List<(string Source, string Target, string? Use, bool AllowNull)> inherited,
            ITypeSymbol source,
            ITypeSymbol target,
            bool allowNonPublic)
        {
            MarkFollowed(decls, source, target);
            return WithThoseOfTheClass(decls, method is null ? null : DirectivesOn(method, inherited), source, target, allowNonPublic);
        }

        /// <summary>
        ///     Marks what the class says of the pair as followed. What nothing follows is reported as matching no pair (DWARF056).
        /// </summary>
        /// <remarks>
        ///     Apart from reading it, since not everything that reads follows: a node of a flattened graph leaves out what is
        ///     ignored for its pair (<see cref="MarkIgnoresFollowed" />), and takes nothing else of what is said of it.
        /// </remarks>
        private static void MarkFollowed(MapperDeclarations decls, ITypeSymbol source, ITypeSymbol target)
        {
            foreach (var p in decls.PairProps)
                p.Consumed |= IsPairPropMatch(p, source, target);
            foreach (var v in decls.PairValues)
                v.Consumed |= IsPairTargetMatch(v.Target, target);
            MarkIgnoresFollowed(decls, target);
            MarkNullSkipsFollowed(decls, source, target);
        }

        /// <summary>
        ///     Marks the <c>[MapNullSkip&lt;TSource, TTarget&gt;]</c>s about the pair as followed. One that a method answers for itself
        ///     (<see cref="ResolveNullSkip" />) is about a pair that is mapped all the same.
        /// </summary>
        private static void MarkNullSkipsFollowed(MapperDeclarations decls, ITypeSymbol source, ITypeSymbol target)
        {
            foreach (var skip in decls.PairNullSkips)
                skip.Consumed |= IsAboutPair(skip, source, target);
        }

        private static bool IsAboutPair(PairNullSkip skip, ITypeSymbol source, ITypeSymbol target)
        {
            return TypeFacts.IsNamedBy(source, skip.Source) && TypeFacts.IsNamedBy(target, skip.Target);
        }

        /// <summary>Marks the <c>[MapIgnore&lt;TTarget&gt;]</c>s about <paramref name="target" /> as followed.</summary>
        private static void MarkIgnoresFollowed(MapperDeclarations decls, ITypeSymbol target)
        {
            foreach (var ig in decls.PairIgnores)
                ig.Consumed |= IsPairTargetMatch(ig.Target, target);
        }

        /// <summary>
        ///     The same for an object of the pair inside a query: what a query for the pair says of a member, else what the pair's map says
        ///     of it, else the class.
        /// </summary>
        /// <param name="decls">What the class declares.</param>
        /// <param name="query">A query for the pair, or <see langword="null" /> when the mapper has none.</param>
        /// <param name="map">The pair's map, or <see langword="null" /> when none is declared.</param>
        /// <param name="source">The pair's source.</param>
        /// <param name="target">The pair's destination.</param>
        /// <param name="allowNonPublic">Whether a directive can name a member that is not public.</param>
        /// <remarks>
        ///     Member by member. What a query cannot do is refused, and the way out is to say on a query for the pair what holds in one.
        ///     Were that said in place of everything the map says, a directive about one member would fill another that the map leaves out.
        /// </remarks>
        private static PairDirectives DirectivesInAQuery(
            MapperDeclarations decls,
            IMethodSymbol? query,
            IMethodSymbol? map,
            ITypeSymbol source,
            ITypeSymbol target,
            bool allowNonPublic)
        {
            var own = map is null ? null : DirectivesOn(map, InheritedBy(decls, map, source, target));
            if (query is not null)
            {
                var first = DirectivesOn(query, []);
                own = own is null
                    ? first
                    : Over(first, own, LeftBy(first, MemberNamedIn(target, decls.Own.Compilation, allowNonPublic))) with
                    {
                        // For a member that both could give, the object the first one flattens is asked, and the other is no second candidate.
                        FlattenRoots = first.FlattenRoots.Count > 0 ? first.FlattenRoots : own.FlattenRoots,
                        Inherited = own.Inherited
                    };
            }

            MarkFollowed(decls, source, target);
            return WithThoseOfTheClass(decls, own, source, target, allowNonPublic);
        }

        /// <summary>
        ///     What <paramref name="upper" /> says, and what <paramref name="lower" /> says of the members that are left to it. A guard, a
        ///     substitute and a format go with the directive they stand in.
        /// </summary>
        private static PairDirectives Over(PairDirectives upper, PairDirectives lower, Func<string, bool> isLeft)
        {
            return upper with
            {
                Named = [.. upper.Named, .. lower.Named.Where(map => isLeft(map.Target))],
                Extras = [.. upper.Extras, .. lower.Extras.Where(extra => isLeft(extra.Target))],
                Formats = lower.Formats is null
                    ? upper.Formats
                    : lower.Formats.Where(format => isLeft(format.Key))
                           .Concat(upper.Formats ?? new Dictionary<string, string>(StringComparer.Ordinal))
                           .ToDictionary(format => format.Key, format => format.Value, StringComparer.Ordinal),
                Ignored = new HashSet<string>(upper.Ignored.Concat(lower.Ignored.Where(isLeft)), IgnoreNameComparer),
                Values = [.. upper.Values, .. lower.Values.Where(value => isLeft(value.Target))],
                IgnoredSources = new HashSet<string>(upper.IgnoredSources.Concat(lower.IgnoredSources), StringComparer.Ordinal)
            };
        }

        /// <summary>
        ///     Whether <paramref name="said" /> leaves to others the member that a directive names: it says nothing of it, whatever the directive,
        ///     and nothing of the object that a path leads into. To speak of one thing inside an object is not to speak of another, nor of the
        ///     whole.
        /// </summary>
        private static Func<string, bool> LeftBy(PairDirectives said, Func<string, string> memberNamed)
        {
            var spokenOf = new Lazy<HashSet<string>>(() => new HashSet<string>(said.Named.Select(map => map.Target)
                .Concat(said.Values.Select(value => value.Target))
                .Concat(said.Ignored)
                .Select(memberNamed), StringComparer.Ordinal));
            return target => !spokenOf.Value.Contains(target) && !spokenOf.Value.Contains(memberNamed(target.Split('.')[0]));
        }

        /// <summary>
        ///     The member that a directive's name is for: the one of <paramref name="target" /> that is spelled so, or else the one that a
        ///     constructor's parameter of that name sets. A name that is neither stays as it is written.
        /// </summary>
        private static Func<string, string> MemberNamedIn(ITypeSymbol target, Compilation compilation, bool allowNonPublic)
        {
            var members = new Lazy<Dictionary<string, ISymbol>>(() =>
                IgnorableMembers(target, compilation, allowNonPublic, new Dictionary<ITypeSymbol, Dictionary<string, ISymbol>>(SymbolEqualityComparer.Default)));
            return name => members.Value.ContainsKey(name) || !HasAParameterNamed(target, name)
                ? name
                : members.Value.Keys.FirstOrDefault(member => StringComparer.OrdinalIgnoreCase.Equals(member, name)) ?? name;
        }

        /// <summary>Whether a constructor of <paramref name="target" /> has a parameter that is spelled so.</summary>
        private static bool HasAParameterNamed(ITypeSymbol target, string name)
        {
            return ConstructorParametersOf(target).Any(p => p.Name == name);
        }

        /// <summary>The parameters of <paramref name="target" />'s constructors that set <paramref name="member" />, which goes by the name.</summary>
        private static IEnumerable<IParameterSymbol> ParametersThatSet(ITypeSymbol target, string member)
        {
            return ConstructorParametersOf(target).Where(p => StringComparer.OrdinalIgnoreCase.Equals(p.Name, member));
        }

        private static IEnumerable<IParameterSymbol> ConstructorParametersOf(ITypeSymbol target)
        {
            return target.GetMembers(WellKnownMemberNames.InstanceConstructorName).OfType<IMethodSymbol>().SelectMany(ctor => ctor.Parameters);
        }

        /// <summary>
        ///     What is <paramref name="said" /> of a pair, for an update of it. A directive of the class is for every map of the pair, so it
        ///     can name the parameter of a constructor. An update calls none, and there it is for the member that the parameter sets.
        /// </summary>
        /// <param name="said">What is said of the pair.</param>
        /// <param name="own">The names that stand on the update itself. A parameter's is that of no member there.</param>
        /// <param name="memberNamed">The member that a name is for (<see cref="MemberNamedIn" />).</param>
        private static PairDirectives ForAnUpdate(PairDirectives said, HashSet<string> own, Func<string, string> memberNamed)
        {
            string Member(string name) => own.Contains(name) ? name : memberNamed(name);
            return said with
            {
                Named = [.. said.Named.Select(map => map with { Target = Member(map.Target) })],
                Extras = [.. said.Extras.Select(extra => extra with { Target = Member(extra.Target) })],
                Values = [.. said.Values.Select(value => value with { Target = Member(value.Target) })]
            };
        }

        /// <summary>The renames that a <c>[ReverseMap]</c> brings to a declared map. What these have to report is reported at the method.</summary>
        private static List<(string Source, string Target, string? Use, bool AllowNull)> InheritedBy(MapperDeclarations decls, IMethodSymbol map, ITypeSymbol source, ITypeSymbol target)
        {
            return CollectReverseRenames(decls.ClassSymbol, map, source, target, new List<DiagnosticInfo>(), null);
        }

        /// <summary>What stands on a method, and the renames it has <paramref name="inherited" />.</summary>
        private static PairDirectives DirectivesOn(IMethodSymbol method, List<(string Source, string Target, string? Use, bool AllowNull)> inherited)
        {
            return DirectivesIn(method.GetAttributes(), inherited) with { Map = method };
        }

        /// <summary>What <paramref name="attributes" /> say of a pair, together with the renames it has <paramref name="inherited" />.</summary>
        private static PairDirectives DirectivesIn(ImmutableArray<AttributeData> attributes, List<(string Source, string Target, string? Use, bool AllowNull)> inherited)
        {
            return new PairDirectives(ReadExplicitMaps(attributes),
                ReadMapPropertyExtras(attributes),
                ReadStringFormats(attributes),
                new HashSet<string>(ReadIgnores(attributes), IgnoreNameComparer),
                ReadMapValues(attributes),
                ReadFlattenRoots(attributes),
                ReadReinterpretMembers(attributes),
                ReadShareMembers(attributes),
                ReadDenseEnumKeys(attributes),
                new HashSet<string>(ReadIgnoreSources(attributes), StringComparer.Ordinal),
                inherited);
        }

        /// <summary>
        ///     What the methods of a pair say (<paramref name="own" />, <see langword="null" /> when it has none), what the class says of
        ///     the pair where they are silent about a member, and the renames they inherit where the class is as well.
        /// </summary>
        /// <remarks>
        ///     An ignore of the class holds for every map, so a method that maps the member all the same is refused where the directive is
        ///     followed. Nothing else would say that the class is not.
        /// </remarks>
        private static PairDirectives WithThoseOfTheClass(MapperDeclarations decls, PairDirectives? own, ITypeSymbol source, ITypeSymbol target, bool allowNonPublic)
        {
            var (pairNamed, pairExtras) = MatchPairProps(decls.PairProps, source, target);
            var ignored = MatchPairIgnores(decls.PairIgnores, target);
            if (ClassIgnoresSpeakOf(decls, source, target))
            {
                ignored.UnionWith(decls.ClassIgnores);
            }

            var ofTheClass = new PairDirectives(pairNamed, pairExtras, null, ignored, MatchPairValues(decls.PairValues, target), [], [], [], [],
                new HashSet<string>(decls.ClassIgnoreSources, StringComparer.Ordinal), []);
            if (own is null)
            {
                return ofTheClass;
            }

            var memberNamed = MemberNamedIn(target, decls.Own.Compilation, allowNonPublic);
            var said = Over(own, ofTheClass, LeftBy(own, memberNamed));
            said.Ignored.UnionWith(ignored);

            var isLeft = LeftBy(said, memberNamed);
            return said with { Named = [.. said.Named, .. own.Inherited.Where(map => isLeft(map.Target))] };
        }

        /// <summary>What the mapper says about one pair of types, for one map of it (<see cref="DirectivesOf" />).</summary>
        /// <param name="Named">The <c>[MapProperty]</c> directives.</param>
        /// <param name="Extras">What they say about a null and a guard, by the name each gives its target.</param>
        /// <param name="Formats">Their <c>StringFormat</c>s, by the same name; <see langword="null" /> where no method or member could state one.</param>
        /// <param name="Ignored">The destination's members that are left out.</param>
        /// <param name="Values">The <c>[MapValue]</c> directives.</param>
        /// <param name="FlattenRoots">The source members a <c>[Flatten]</c> names.</param>
        /// <param name="Reinterpreted">The members a <c>[Reinterpret]</c> names.</param>
        /// <param name="Shared">The members a <c>[MapShare]</c> names.</param>
        /// <param name="Dense">The members a <c>[MapDenseEnumKeys]</c> names, each with the offset it states.</param>
        /// <param name="IgnoredSources">
        ///     The source members a <c>[MapIgnoreSource]</c> disowns. One rule reads them: DWARF064, whose message offers that
        ///     attribute as the way to say that a value shadows a source member on purpose.
        /// </param>
        /// <param name="Inherited">
        ///     The renames that a <c>[ReverseMap]</c> brings to the method. Those for a member that nothing speaks of are among
        ///     <paramref name="Named" /> once everything that is said is put together (<see cref="WithThoseOfTheClass" />).
        /// </param>
        private sealed record PairDirectives(
            List<(string Source, string Target, string? Use, bool AllowNull)> Named,
            List<(string Target, bool HasNullSub, TypedConstant NullSub, string? When, string? NullSubLiteral, bool KeepDefault)> Extras,
            Dictionary<string, string>? Formats,
            HashSet<string> Ignored,
            List<(string Target, bool IsConstant, TypedConstant Value, string? Use, string? ConstLiteral)> Values,
            List<string> FlattenRoots,
            List<string> Reinterpreted,
            List<string> Shared,
            List<(string Member, int Offset)> Dense,
            HashSet<string> IgnoredSources,
            List<(string Source, string Target, string? Use, bool AllowNull)> Inherited)
        {
            /// <summary>
            ///     The method that maps the pair, on which a directive is about it without naming its types, or <see langword="null" /> where
            ///     only the class speaks of the pair.
            /// </summary>
            public IMethodSymbol? Map { get; init; }
        }

        // ── Pair-scoped member config: [MapProperty<S,T>] / [MapIgnore<T>] declared on the class ──────────────
        // These give a [GenerateMap] pair (or an auto-synthesized nested pair) member config without a partial
        // method. The non-generic readers above match on the exact display string KnownNames.MapPropertyFqn
        // etc., so they never pick up these generic variants; these readers match by name + type-argument arity.

        private sealed class PairProp
        {
            public bool AllowNull;
            public bool Consumed;
            public bool KeepDefault;
            public bool HasNullSub;
            public LocationInfo? Loc;
            public TypedConstant NullSub;
            public string? NullSubLiteral; // pre-rendered literal when the null-substitute came from MapConfig
            public required ITypeSymbol Source;
            public required string SrcMember;
            public required ITypeSymbol Target;
            public required string TgtMember;
            public string? Use;
            public string? When;
        }

        private sealed class PairIgnore
        {
            public bool Consumed;
            public LocationInfo? Loc;
            public required string Member;
            public required ITypeSymbol Target;
        }

        private sealed class PairConstructor
        {
            public bool Consumed;
            public LocationInfo? Loc;
            public required string Method;
            public required ITypeSymbol Source;
            public required ITypeSymbol Target;
        }

        private sealed class PairNullSkip
        {
            public bool Consumed;
            public required bool Enabled;
            public LocationInfo? Loc;
            public required ITypeSymbol Source;
            public required ITypeSymbol Target;
        }

        private sealed class PairValue
        {
            public string? ConstLiteral; // pre-rendered literal when the value came from MapConfig
            public bool Consumed;
            public bool IsConstant;
            public LocationInfo? Loc;
            public required string Member;
            public required ITypeSymbol Target;
            public string? Use;
            public TypedConstant Value;
        }
    }
}
