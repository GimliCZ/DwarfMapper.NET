// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;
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
        ///     construction time and are therefore the factory's responsibility. Walks the inheritance chain.
        /// </summary>
        private static HashSet<string> CollectFactoryExcludedMembers(INamedTypeSymbol target)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            for (ITypeSymbol? t = target; t is not null && t.SpecialType != SpecialType.System_Object; t = t.BaseType)
                foreach (var m in t.GetMembers())
                    if (m is IPropertySymbol p && !p.IsIndexer)
                    {
                        // Keep only plain settable properties; exclude required, get-only, and init-only.
                        if (p.IsRequired || p.SetMethod is null || p.SetMethod.IsInitOnly)
                        {
                            result.Add(p.Name);
                        }
                    }
                    else if (m is IFieldSymbol f && !f.IsImplicitlyDeclared)
                    {
                        if (f.IsRequired || f.IsReadOnly || f.IsConst)
                        {
                            result.Add(f.Name);
                        }
                    }

            return result;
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
            return SymbolEqualityComparer.Default.Equals(p.Source, src) && SymbolEqualityComparer.Default.Equals(p.Target, tgt);
        }

        /// <summary>True when a pair-scoped <c>[MapIgnore&lt;T&gt;]</c>/<c>[MapValue&lt;T&gt;]</c> targets exactly <c>tgt</c>.</summary>
        private static bool IsPairTargetMatch(ITypeSymbol candidateTarget, ITypeSymbol tgt)
        {
            return SymbolEqualityComparer.Default.Equals(candidateTarget, tgt);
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
        ///     <see cref="MatchPairProps" />. For a caller deciding whether to REFUSE a fast path because a directive customizes
        ///     the pair (round 29 T0.2 fix-round-2). It follows nothing, and must not say so: a directive that nothing else
        ///     applies would vanish from the DWARF056 "matched no pair" sweep instead of being flagged.
        /// </summary>
        private static bool AnyPairProp(List<PairProp> all, ITypeSymbol src, ITypeSymbol tgt)
        {
            foreach (var p in all)
                if (IsPairPropMatch(p, src, tgt))
                {
                    return true;
                }

            return false;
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
        /// <param name="named">The <c>[MapProperty]</c> directives of the method, with those it inherits.</param>
        /// <param name="source">The pair's source.</param>
        /// <param name="target">The pair's destination.</param>
        /// <remarks>
        ///     Every kind of map asks here. Each collected these by itself, and a directive that one of them did not read was lost
        ///     there without a word (round 37, item D).
        /// </remarks>
        private static PairDirectives DirectivesOf(
            MapperDeclarations decls,
            IMethodSymbol? method,
            List<(string Source, string Target, string? Use, bool AllowNull)> named,
            ITypeSymbol source,
            ITypeSymbol target)
        {
            MarkFollowed(decls, source, target);
            return WithThoseOfTheClass(decls, method is null ? null : DirectivesOn(method, named), source, target);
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
        /// <remarks>
        ///     Member by member. What a query cannot do is refused, and the way out is to say on a query for the pair what holds in one.
        ///     Were that said in place of everything the map says, a directive about one member would fill another that the map leaves out.
        /// </remarks>
        private static PairDirectives DirectivesInAQuery(MapperDeclarations decls, IMethodSymbol? query, IMethodSymbol? map, ITypeSymbol source, ITypeSymbol target)
        {
            var own = map is null ? null : DirectivesOn(map, NamedOn(decls, map, source, target));
            if (query is not null)
            {
                var first = DirectivesOn(query, ReadExplicitMaps(query));
                own = own is null ? first : Over(first, own);
            }

            MarkFollowed(decls, source, target);
            return WithThoseOfTheClass(decls, own, source, target);
        }

        /// <summary>What <paramref name="upper" /> says, and what <paramref name="lower" /> says of the members that it does not speak of.</summary>
        private static PairDirectives Over(PairDirectives upper, PairDirectives lower)
        {
            var spokenOf = new HashSet<string>(upper.Ignored, StringComparer.Ordinal);
            spokenOf.UnionWith(upper.Named.Select(map => map.Target));
            spokenOf.UnionWith(upper.Values.Select(value => value.Target));

            // To speak of an object is to speak of what a path leads to inside it.
            bool IsLeft(string target) => !spokenOf.Contains(target.Split('.')[0]);

            return lower with
            {
                Named = [.. upper.Named, .. lower.Named.Where(map => IsLeft(map.Target))],
                Extras = [.. upper.Extras, .. lower.Extras.Where(extra => IsLeft(extra.Target))],
                Ignored = new HashSet<string>(upper.Ignored.Concat(lower.Ignored.Where(IsLeft)), IgnoreNameComparer),
                Values = [.. upper.Values, .. lower.Values.Where(value => IsLeft(value.Target))],

                // For a member that both could give, the object the first one flattens is asked, and the other is no second candidate.
                FlattenRoots = upper.FlattenRoots.Count > 0 ? upper.FlattenRoots : lower.FlattenRoots,
                IgnoredSources = new HashSet<string>(upper.IgnoredSources.Concat(lower.IgnoredSources), StringComparer.Ordinal)
            };
        }

        /// <summary>
        ///     The <c>[MapProperty]</c> directives of a declared map, with those a <c>[ReverseMap]</c> brings. What these have to
        ///     report is reported at the method.
        /// </summary>
        private static List<(string Source, string Target, string? Use, bool AllowNull)> NamedOn(MapperDeclarations decls, IMethodSymbol map, ITypeSymbol source, ITypeSymbol target)
        {
            var named = ReadExplicitMaps(map);
            named.AddRange(CollectReverseRenames(decls.ClassSymbol, map, source, target, named, new List<DiagnosticInfo>(), null));
            return named;
        }

        /// <summary>What stands on a method, whose <c>[MapProperty]</c> directives are <paramref name="named" />.</summary>
        private static PairDirectives DirectivesOn(IMethodSymbol method, List<(string Source, string Target, string? Use, bool AllowNull)> named)
        {
            return new PairDirectives(named,
                ReadMapPropertyExtras(method),
                ReadStringFormats(method),
                new HashSet<string>(ReadIgnores(method), IgnoreNameComparer),
                ReadMapValues(method),
                ReadFlattenRoots(method),
                ReadReinterpretMembers(method),
                ReadShareMembers(method),
                ReadDenseEnumKeys(method),
                new HashSet<string>(ReadIgnoreSources(method), StringComparer.Ordinal));
        }

        /// <summary>
        ///     What the methods of a pair say (<paramref name="own" />, <see langword="null" /> when it has none), and what the class says of
        ///     the pair where they are silent about a member.
        /// </summary>
        private static PairDirectives WithThoseOfTheClass(MapperDeclarations decls, PairDirectives? own, ITypeSymbol source, ITypeSymbol target)
        {
            var (pairNamed, pairExtras) = MatchPairProps(decls.PairProps, source, target);
            var ignored = MatchPairIgnores(decls.PairIgnores, target);
            var pairValues = MatchPairValues(decls.PairValues, target);
            if (ClassIgnoresSpeakOf(decls, source, target))
            {
                ignored.UnionWith(decls.ClassIgnores);
            }

            var ignoredSources = new HashSet<string>(decls.ClassIgnoreSources, StringComparer.Ordinal);
            if (own is null)
            {
                return new PairDirectives(pairNamed, pairExtras, null, ignored, pairValues, [], [], [], [], ignoredSources);
            }

            ignored.UnionWith(own.Ignored);
            ignoredSources.UnionWith(own.IgnoredSources);

            // A guard and a substitute go with the directive they stand in, so with those of the class that the method leaves.
            var ofTheMethod = new HashSet<string>(own.Named.Select(map => map.Target), StringComparer.Ordinal);
            return own with
            {
                Named = WithThoseOfThePair(own.Named, pairNamed, map => map.Target),
                Extras = [.. own.Extras, .. pairExtras.Where(extra => !ofTheMethod.Contains(extra.Target))],
                Ignored = ignored,
                Values = WithThoseOfThePair(own.Values, pairValues, value => value.Target),
                IgnoredSources = ignoredSources
            };
        }

        /// <summary>The <paramref name="own" /> directives of a method, and those <paramref name="ofThePair" /> for a member it does not name.</summary>
        private static List<T> WithThoseOfThePair<T>(List<T> own, List<T> ofThePair, Func<T, string> target)
        {
            var named = new HashSet<string>(own.Select(target), StringComparer.Ordinal);
            return [.. own, .. ofThePair.Where(directive => !named.Contains(target(directive)))];
        }

        /// <summary>What the mapper says about one pair of types, for one map of it (<see cref="DirectivesOf" />).</summary>
        /// <param name="Named">The <c>[MapProperty]</c> directives, those a <c>[ReverseMap]</c> brings included.</param>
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
            HashSet<string> IgnoredSources);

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
