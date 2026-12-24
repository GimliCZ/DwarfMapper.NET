// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;
using DwarfMapper.Generator.Core;
using DwarfMapper.Generator.Diagnostics;
using DwarfMapper.Generator.Model;
using Microsoft.CodeAnalysis;

namespace DwarfMapper.Generator.Pipeline
{
    internal static partial class MapperExtractor
    {
        /// <summary>
        ///     <c>DWARF084</c> / <c>DWARF085</c> — checks each <c>[RestatesBase&lt;S,T&gt;]</c> pair against the base
        ///     pair it restates.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         DwarfMapper deliberately has no <c>IncludeBase</c>: every pair's configuration stays literally
        ///         visible at its own declaration. The cost is restatement, and that cost has two halves — typing
        ///         it, which is mechanical and over once, and drifting from the base later, which is silent and
        ///         only ever drifts toward wrong data. This closes the second half without introducing override
        ///         semantics that would have to interact with pair-scoped attributes, <c>[MapDerivedType]</c> and
        ///         the policy layer. See <c>Issues/round18/Decisions.md</c> §D4.
        ///     </para>
        ///     <para>
        ///         The comparison is on RESOLVED mappings, not on attribute text. A restatement that is present but
        ///         no longer does the same thing — the base gained a <c>Use=</c> converter, the derived one kept
        ///         mapping the raw value — is exactly the failure worth catching, and it is invisible to any check
        ///         that counts attributes or reads marker comments.
        ///     </para>
        ///     <para>
        ///         And on every member the base pair settles, whoever sets it. It read the list of assigned members alone
        ///         (round 37, M-06): a pair of positional records passed whatever it did, a member the base assigned and the
        ///         derived target took through its constructor was "not mapped", and an ignore was forgotten in silence.
        ///     </para>
        /// </remarks>
        private static void CheckRestatedBases(
            Compilation compilation,
            MapperDeclarations decls,
            MapperPolicy policy,
            MapperAccumulators acc,
            LocationInfo? classLocation)
        {
            foreach (var (source, target, overrides, location) in ReadRestatesBase(decls.ClassSymbol, classLocation))
            {
                if (!TryFindBasePair(decls, acc.Methods, source, target, out var above, out var refusal))
                {
                    Refuse(refusal);
                    continue;
                }

                var derived = Compared(source, target);
                var basePair = Compared(above.Source, above.Target);
                if (basePair.Maps.Count == 0)
                {
                    continue; // Refused, each with an error of its own: there is nothing to compare with until one of them is a map.
                }

                var restated = derived.Maps.Select(map => (Map: map, Base: MapsMostLike(map, basePair.Maps))).ToList();
                if (restated.Find(pair => pair.Base.Count > 1) is { Base: { } alike } unclear)
                {
                    Refuse($"finds more than one map of the base pair '{Written(above.Source, above.Target)}' that '{unclear.Map.MethodName}' could " +
                           $"restate ({string.Join(", ", alike.Select(map => map.MethodName))}). Give the map and the one it restates one name, or drop the attribute.");
                    continue;
                }

                ReportDrift(derived, basePair, restated.ConvertAll(pair => (pair.Map, pair.Base[0])), overrides, location, acc.Diagnostics);

                void Refuse(string reason) => acc.Diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.RestatesBaseUnresolved,
                    location,
                    $"[RestatesBase<{source.ToDisplayString()}, {target.ToDisplayString()}>] {reason}"));
            }

            ComparedPair Compared(ITypeSymbol source, ITypeSymbol target)
            {
                var declared = MapsOf(acc.Methods, source, target).FindAll(map => !GeneratedNames.IsAnySynthesized(map.MethodName));
                var mapping = MapsOf(acc.Methods, source, target).FindAll(map => map.DerivedTypeArms.Count == 0);
                var said = declared.FindAll(map => map.DerivedTypeArms.Count == 0);
                if (said.Count == 0)
                {
                    // A dispatch leads the objects of its own pair to a map that has its directives, and is what they are compared
                    // as. Other maps of the pair, for members, need not have them.
                    said.AddRange(declared.SelectMany(dispatch => dispatch.DerivedTypeArms.Select(arm => MapCalled(mapping, arm))
                                                                          .OfType<MapMethodModel>()
                                                                          .Select(map => map with { MethodName = dispatch.MethodName })));
                }

                return new ComparedPair(target,
                    IgnorableMembers(target, compilation, policy.AllowNonPublic, acc.IgnorableMembersMemo),
                    said);
            }
        }

        /// <summary>One of the two pairs of a comparison.</summary>
        /// <param name="Target">What its maps make or fill.</param>
        /// <param name="Members">The members of it that a directive can name.</param>
        /// <param name="Maps">Its maps that map members: none when each of them was refused.</param>
        private sealed record ComparedPair(ITypeSymbol Target, Dictionary<string, ISymbol> Members, List<MapMethodModel> Maps);

        /// <summary>
        ///     Of the maps of a base pair the one that <paramref name="map" /> restates, since each of them has directives of its
        ///     own: an update for an update, then the one that takes the same beside its source, then the one of the same name.
        ///     More than one when nothing tells them apart.
        /// </summary>
        private static List<MapMethodModel> MapsMostLike(MapMethodModel map, List<MapMethodModel> ofTheBase)
        {
            var closest = ofTheBase.Max(Likeness);
            return ofTheBase.FindAll(restated => Likeness(restated) == closest);

            int Likeness(MapMethodModel restated) =>
                (restated.IsUpdateInto == map.IsUpdateInto ? 4 : 0) +
                (restated.ExtraParameters == map.ExtraParameters ? 2 : 0) +
                (string.Equals(restated.MethodName, map.MethodName, StringComparison.Ordinal) ? 1 : 0);
        }

        private static string Written(ITypeSymbol source, ITypeSymbol target)
        {
            return source.ToDisplayString() + " -> " + target.ToDisplayString();
        }

        /// <summary>
        ///     The declared pair nearest above <paramref name="source" />/<paramref name="target" /> that maps members, or in
        ///     <paramref name="refusal" /> why there is nothing to compare.
        /// </summary>
        /// <remarks>
        ///     Only base CLASSES are walked, deliberately. An interface base has no single distance, so "the
        ///     nearest one" would be a coin toss dressed up as a rule — and a coin toss deciding which
        ///     configuration a drift check compares against is worse than refusing.
        /// </remarks>
        private static bool TryFindBasePair(
            MapperDeclarations decls,
            List<MapMethodModel> methods,
            ITypeSymbol source,
            ITypeSymbol target,
            out (ITypeSymbol Source, ITypeSymbol Target) basePair,
            out string refusal)
        {
            basePair = default;
            refusal = "";
            if (!Declares(decls, source, target))
            {
                refusal = "names a pair this mapper does not declare. Add the pair it is about " +
                          $"([GenerateMap<{source.ToDisplayString()}, {target.ToDisplayString()}>] or a partial method for it), or fix the type arguments.";
                return false;
            }

            if (OnlyDispatches(methods, source, target))
            {
                refusal = "names a pair that only hands its objects on to other maps and maps no member itself, so there is " +
                          "nothing of it to compare. Put the attribute on the pairs its arms lead to, or remove it.";
                return false;
            }

            var above = BaseClasses(source)
                .SelectMany((s, up) => BaseClasses(target).Select((t, across) => (Source: s, Target: t, Distance: up + across)))
                .Where(pair => Declares(decls, pair.Source, pair.Target))
                .OrderBy(pair => pair.Distance)
                .ToList();
            var mapping = above.Where(pair => !OnlyDispatches(methods, pair.Source, pair.Target)).ToList();
            var nearest = mapping.Where(pair => pair.Distance == mapping[0].Distance).ToList();

            if (nearest.Count > 1)
            {
                refusal = $"finds more than one equally-close base pair ({string.Join(", ", nearest.Select(pair => Written(pair.Source, pair.Target)))}). " +
                          "Only base CLASSES are walked, so this means two candidates sit at the same depth; declare the pair you mean and " +
                          "remove the other, or drop the attribute.";
            }
            else if (nearest.Count == 1)
            {
                basePair = (nearest[0].Source, nearest[0].Target);
                return true;
            }
            else if (above.Count > 0)
            {
                refusal = $"finds no base pair to restate on this mapper. '{Written(above[0].Source, above[0].Target)}' only hands its objects on to " +
                          "other maps and maps no member itself, so there is nothing to compare with. Declare a pair of base types that " +
                          "maps members, or remove the attribute.";
            }
            else
            {
                refusal = "finds no base pair to restate on this mapper. A base pair is one whose SOURCE is a " +
                          $"base class of '{source.ToDisplayString()}' and whose TARGET is a base class of " +
                          $"'{target.ToDisplayString()}', declared on this same mapper. Declare it, or " +
                          "remove the attribute — there is nothing for it to check.";
            }

            return false;
        }

        /// <summary>
        ///     Every map from <paramref name="source" /> to <paramref name="target" /> that was built, written for members of
        ///     that pair included.
        /// </summary>
        private static List<MapMethodModel> MapsOf(List<MapMethodModel> methods, ITypeSymbol source, ITypeSymbol target)
        {
            var from = TypeNames.Identity(source);
            var to = TypeNames.Identity(target);
            return methods.FindAll(map => string.Equals(map.ParameterTypeFullName, from, StringComparison.Ordinal) &&
                                          string.Equals(map.ReturnTypeFullName, to, StringComparison.Ordinal));
        }

        /// <summary>Whether the pair is a <c>[MapDerivedType]</c> dispatch without a map of its own behind it.</summary>
        private static bool OnlyDispatches(List<MapMethodModel> methods, ITypeSymbol source, ITypeSymbol target)
        {
            var maps = MapsOf(methods, source, target);
            return maps.Count > 0 && maps.TrueForAll(map => map.DerivedTypeArms.Count > 0);
        }

        /// <summary>The base classes of <paramref name="type" />, the nearest first.</summary>
        private static IEnumerable<ITypeSymbol> BaseClasses(ITypeSymbol type)
        {
            for (var t = type.BaseType; t is not null; t = t.BaseType) yield return t;
        }

        private static void ReportDrift(
            ComparedPair derived,
            ComparedPair basePair,
            List<(MapMethodModel Map, MapMethodModel Base)> restated,
            HashSet<string> overrides,
            LocationInfo? location,
            List<DiagnosticInfo> diagnostics)
        {
            var drifted = new List<string>();
            var dropped = new List<string>();
            var admitted = new List<string>();

            foreach (var (map, ofTheBase) in restated)
            {
                var values = ValuesByMember(map, derived.Members).ToDictionary(given => given.Member, given => given.Value, StringComparer.Ordinal);
                foreach (var (member, value) in ValuesByMember(ofTheBase, basePair.Members))
                    if (!values.TryGetValue(member, out var own))
                    {
                        // Mapped in the base, unmapped here. Usually an [MapIgnore] the base does not have — the
                        // shape that quietly stops carrying a value.
                        Add(dropped, member);
                    }
                    // Record equality catches everything the mapping actually does: the converter, the null
                    // substitute, the When predicate, the source path. Comparing attribute text would not.
                    else if (own != value)
                    {
                        Add(drifted, member);
                    }

                foreach (var member in ofTheBase.IgnoredMembers.Where(values.ContainsKey))
                    Add(admitted, member);
            }

            var parts = new List<string>();
            if (drifted.Count > 0)
            {
                parts.Add("maps " + Join(drifted) + " differently from the base pair");
            }

            if (dropped.Count > 0)
            {
                parts.Add("does not map " + Join(dropped) + ", which the base pair maps");
            }

            if (admitted.Count > 0)
            {
                parts.Add("maps " + Join(admitted) + ", which the base pair ignores");
            }

            if (parts.Count == 0)
            {
                return;
            }

            var first = drifted.Concat(dropped).Concat(admitted).First();
            var (here, there) = restated[0];

            diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.RestatedBaseDrift,
                location,
                $"'{here.ParameterTypeFullName}' -> '{here.ReturnTypeFullName}' declares [RestatesBase] but " +
                string.Join(", and it ", parts) +
                $". The base pair is '{there.ParameterTypeFullName}' -> '{there.ReturnTypeFullName}'. " +
                "Restate the base configuration here, or — if the difference is intended — say so with " +
                "[RestatesBase(Overrides = new[] { \"" +
                first +
                "\" })], which exempts that member and leaves every other one guarded.",
                MemberName: first,
                // Handed to the code fix so it copies from the pair the GENERATOR chose, rather than re-deriving
                // the base-pair rule in a second place that is free to disagree.
                SourcePair: there.ParameterTypeFullName + "|" + there.ReturnTypeFullName));

            void Add(List<string> names, string member)
            {
                // Each member once, though two maps of the pair can drift in it, and each in a way of its own. A member the
                // derived target REDECLARES (a `new` member of a different type) is a different member wearing the same name;
                // comparing their mappings would be comparing two unrelated things.
                if (!overrides.Contains(member) &&
                    !drifted.Concat(dropped).Concat(admitted).Contains(member, StringComparer.Ordinal) &&
                    SameMemberType(basePair.Target, derived.Target, member))
                {
                    names.Add(member);
                }
            }
        }

        /// <summary>
        ///     What <paramref name="map" /> gives each member of its target, in the order it does: through the constructor, under
        ///     the name of the member the parameter sets, and then by itself - which stays, where it gives a member both. A default that
        ///     the call names (<see cref="ArgumentsOfTheCall" />) is the constructor's, not the map's.
        /// </summary>
        private static IEnumerable<(string Member, MemberMap Value)> ValuesByMember(MapMethodModel map, Dictionary<string, ISymbol> members)
        {
            return map.ConstructorArguments.Where(argument => argument.ValueExpression is null).Select(argument => (Member: SetBy(argument.TargetName), Value: argument))
                .Concat(map.Members.Select(member => (Member: member.TargetName, Value: member)))
                .GroupBy(given => given.Member, StringComparer.Ordinal)
                .Select(given => (given.Key, ByWhatItMakes(given.Last().Value) with { TargetName = given.Key }));

            // As the map itself has it (ConstructorDirectives.ParameterNamed): the member spelled like the parameter comes first, but
            // no field comes before a property.
            string SetBy(string parameter) => members
                .Where(member => StringComparer.OrdinalIgnoreCase.Equals(member.Key, parameter))
                .OrderByDescending(member => member.Value is IPropertySymbol)
                .ThenByDescending(member => StringComparer.Ordinal.Equals(member.Key, parameter))
                .Select(member => member.Key)
                .FirstOrDefault() ?? parameter;
        }

        /// <summary>
        ///     What <paramref name="value" /> gives its member, without what only says WHERE the value goes: that is a matter of the
        ///     target's shape, and two targets of one hierarchy differ in it without a difference in the mapping. And without what
        ///     only says how a call is written - the ending of a helper that the map has for itself, the cast that tells an overload
        ///     from a closer one: the member is mapped as the other one's is.
        /// </summary>
        private static MemberMap ByWhatItMakes(MemberMap value)
        {
            return value with
            {
                ConverterMethod = GeneratedNames.WithoutEnding(value.ConverterMethod),
                ConverterParameter = value.ConverterParameter is { } parameter ? parameter with { ArgumentCast = null } : null,
                MustInitialize = false,
                SourceReachesSourceType = false
            };
        }

        private static string Join(List<string> names)
        {
            return names.Count <= 3
                ? string.Join(", ", names)
                : string.Join(", ", names.Take(3)) + $" (and {names.Count - 3} more)";
        }

        /// <summary>
        ///     Whether both targets expose a member of that name with the SAME type.
        /// </summary>
        /// <remarks>
        ///     False for a <c>new</c>-hidden member whose type changed — two different members that happen to share
        ///     a name. Their mappings are supposed to differ, and reporting that would be the check crying wolf on
        ///     the one shape where divergence is the whole point.
        /// </remarks>
        internal static bool SameMemberType(ITypeSymbol baseTgt, ITypeSymbol derivedTgt, string memberName)
        {
            return TypesOf(baseTgt, memberName).Intersect(TypesOf(derivedTgt, memberName), SymbolEqualityComparer.Default).Any();
        }

        /// <summary>
        ///     The type of the member <paramref name="memberName" /> stands for: of a dotted name the one it begins with, which
        ///     is put together from such names. For a constructor parameter that sets no member of its name, its own type, in
        ///     each constructor that has one.
        /// </summary>
        private static IEnumerable<ITypeSymbol> TypesOf(ITypeSymbol type, string memberName)
        {
            var name = memberName.Split('.')[0];
            for (var t = type; t is not null; t = t.BaseType)
                foreach (var m in t.GetMembers(name))
                    switch (m)
                    {
                        case IPropertySymbol p: return [p.Type];

                        case IFieldSymbol f: return [f.Type];
                    }

            return type.GetMembers(WellKnownMemberNames.InstanceConstructorName)
                .OfType<IMethodSymbol>()
                .SelectMany(ctor => ctor.Parameters)
                .Where(parameter => string.Equals(parameter.Name, name, StringComparison.Ordinal))
                .Select(parameter => parameter.Type);
        }

        private static List<(ITypeSymbol Src, ITypeSymbol Tgt, HashSet<string> Overrides, LocationInfo? Loc)>
            ReadRestatesBase(INamedTypeSymbol classSymbol, LocationInfo? classLocation)
        {
            var result = new List<(ITypeSymbol, ITypeSymbol, HashSet<string>, LocationInfo?)>();

            foreach (var attr in classSymbol.GetAttributes())
            {
                if (attr.AttributeClass is not { Name: KnownNames.RestatesBase } ac || ac.TypeArguments.Length != 2 || !KnownNames.IsNamespace(ac.ContainingNamespace, KnownNames.Ns))
                {
                    continue;
                }

                var overrides = new HashSet<string>(StringComparer.Ordinal);
                if (TryGetNamedArgument(attr.NamedArguments, "Overrides", out var named))
                {
                    foreach (var v in named.Values)
                        if (v.Value is string s && s.Length > 0)
                        {
                            overrides.Add(s);
                        }
                }

                // Anchored at the attribute, or at the mapper class when the attribute has no position of its own.
                var loc = LocationInfo.FromReference(attr.ApplicationSyntaxReference, classLocation);

                result.Add((ac.TypeArguments[0], ac.TypeArguments[1], overrides, loc));
            }

            return result;
        }
    }
}
