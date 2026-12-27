// SPDX-License-Identifier: GPL-2.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DwarfMapper.Generator.Diagnostics;
using DwarfMapper.Generator.Model;
using Microsoft.CodeAnalysis;

namespace DwarfMapper.Generator.Pipeline
{
    internal static partial class MapperExtractor
    {
        /// <summary>
        ///     What member resolution was ASKED to do: the two types, the directives read off the attributes, and
        ///     the surrounding facts a pass needs to judge a member. No pass reassigns any of it, and only
        ///     <see cref="NestedRegistry" /> is mutated at all -- see the remarks, which say how and why.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Three bundles, matching <see cref="MapperDeclarations" /> / <see cref="MapperAccumulators" />
        ///         rather than inventing a shape: this one is the request, <see cref="MemberLookups" /> is what the
        ///         prologue derives from it, and <see cref="MemberAccumulators" /> is what the passes fill.
        ///     </para>
        ///     <para>
        ///         The split was measured, not chosen. Every parameter of <c>ResolveMembers</c> was checked for
        ///         write-sites inside the body: <c>diagnostics</c> and <c>synthesized</c> are written by the passes
        ///         and are therefore accumulators, not request fields, however much they read like inputs.
        ///         <c>ignores</c> IS written — but only in the prologue, folding in the obsolete members — so by the
        ///         time this record is built it is settled, and it belongs here.
        ///     </para>
        ///     <para>
        ///         <b><see cref="NestedRegistry" /> is the exception, and is named rather than glossed.</b> A
        ///         write-site grep over this method's own text reports it read-only, which is true and misleading:
        ///         the passes hand it to helpers that register nested maps into it, so it IS mutated, just not
        ///         here. It stays in the request because the passes' relationship to it is ask-and-register — a
        ///         collaborator they consult and extend — rather than an output channel they fill for the caller to
        ///         drain, which is what the accumulators are. The general lesson is worth more than the placement:
        ///         a textual write-site scan cannot see mutation through a callee, so for anything with mutating
        ///         members the argument positions have to be checked too.
        ///     </para>
        ///     <para>
        ///         What is said of the pair comes as one value (<see cref="PairDirectives" />) and stands here in the parts that a
        ///         pass reads. Two are deliberately absent: <see cref="PairDirectives.FlattenRoots" /> and
        ///         <see cref="PairDirectives.Extras" /> are consumed by the prologue to build <see cref="MemberLookups" /> and no
        ///         pass reads them again. A bundle that carries fields nobody reads teaches a reader the wrong thing
        ///         about what resolution depends on.
        ///     </para>
        ///     <para>
        ///         This is NOT <c>ResolveMembers</c>' own signature refactored -- that method still takes the rest of its
        ///         parameters one by one. This record is built from them in the
        ///         prologue, purely so a pass can be lifted out without acquiring twenty parameters. Collapsing what is left
        ///         of the signature is a separate change with a much wider blast radius; see
        ///         <c>Issues/round27/SEAM-STAGE.md</c>.
        ///     </para>
        /// </remarks>
        private sealed record MemberRequest(
            ITypeSymbol SourceType,
            INamedTypeSymbol TargetType,
            HashSet<string> Ignores,
            Compilation Compilation,
            LocationInfo? Location,
            MapperOptions Options,
            IReadOnlyList<(string Source, string Target, string? Use, bool AllowNull)> ExplicitMaps,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> AllMethods,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> AutoCandidates,
            EnumPolicy EnumPolicy,
            NullStrategy NullStrategy,
            // Destination members carrying a [Reinterpret], each once however often it is named.
            HashSet<string> ReinterpretMembers,
            // Destination members carrying an explicit [MapShare]. Empty, never null: "the caller forced nothing"
            // is a real answer every pass reads the same way, and a nullable set here would put a `?? false` at
            // each of them.
            HashSet<string> ShareMembers,
            // Destination members carrying a [MapDenseEnumKeys], mapped to the Offset each one declared. Empty,
            // never null, for ShareMembers' reason; a DICTIONARY rather than a set because the directive carries
            // a value the emitted arithmetic depends on, and validation has already refused two applications
            // naming one member.
            Dictionary<string, int> DenseEnumMembers,
            HashSet<string>? ConsumedCtorParams,
            HashSet<string>? RequiredMustInitialize,
            NestedMappingRegistry NestedRegistry,
            // Never null: a pair that has none has an empty list.
            IReadOnlyList<(string Target, bool IsConstant, TypedConstant Value, string? Use, string? ConstLiteral)>
                MapValues,
            IReadOnlyList<(string Name, ITypeSymbol ReturnType)> ValueProviders,
            IReadOnlyList<(string Name, ITypeSymbol Type)>? ExtraParams,
            Dictionary<string, string>? StringFormats,
            bool RequiredMembersAlreadySatisfied,
            bool BuiltByFactory,
            // Source members disowned by [MapIgnoreSource]; read only by the DWARF064 shadow rule. Empty, never null.
            HashSet<string> IgnoredSourceMembers,
            HashSet<(string Name, string ParameterType)> ReservedConverters)
        {
            /// <summary>The method that maps the pair, or <see langword="null" /> where only the class speaks of it.</summary>
            public IMethodSymbol? Map { get; init; }

            /// <summary>The objects of the source that the constructor is given.</summary>
            public IReadOnlyList<HandedOver> OfTheSource { get; init; } = [];

            /// <summary>Where a directive about one of the members is written.</summary>
            public DirectiveHome Home => new(SourceType, TargetType, Map is not null);

            /// <summary>
            ///     What <paramref name="member" /> can be told instead of what it is mapped from. One that a parameter of the constructor sets as well takes
            ///     no <c>[MapValue]</c>. An update calls no constructor, and there any member can be left as it is.
            /// </summary>
            public InsteadOfAMap Instead(string member)
            {
                return ConsumedCtorParams is not { } given || RequiredMembersAlreadySatisfied || !IsRequiredMember(TargetType, member) ? InsteadOfAMap.AnIgnore
                    : given.Contains(member) ? InsteadOfAMap.Nothing
                    : InsteadOfAMap.AValue;
            }

            /// <summary>This resolution's policy half, for the conversion resolvers (round 31 T08).</summary>
            public ResolutionSettings Settings => new(Compilation, EnumPolicy, NullStrategy, Options, ReservedConverters) { Place = PairPlace.Member };

            /// <summary>What it says about how a member is copied, reporting into <paramref name="acc" />.</summary>
            public CopyRequest Copies(MemberAccumulators acc)
            {
                return new CopyRequest(ReinterpretMembers, ShareMembers, DenseEnumMembers, Settings, AllMethods, AutoCandidates, NestedRegistry, Location, acc.Synthesized, acc.Diagnostics);
            }
        }

        /// <summary>An object of the source that a constructor is given as it is.</summary>
        /// <param name="Member">The member that the parameter sets, or <see langword="null" /> where no member goes by its name.</param>
        /// <param name="Parameter">The parameter.</param>
        /// <param name="Type">The type of the parameter.</param>
        /// <param name="Source">The member of the source, or the path to it, that the object is read from.</param>
        /// <param name="ByName">Whether no directive gives it to the parameter: their names agree.</param>
        private sealed record HandedOver(string? Member, string Parameter, ITypeSymbol Type, string Source, bool ByName);

        /// <summary>What building the target does to its members. The passes over the members leave them to it.</summary>
        /// <param name="Names">What the parameters of a constructor go by, or the members that a factory owns.</param>
        /// <param name="MustInitialize">Of these, what the object initializer sets all the same (<see cref="ComputeRequiredMustInitialize" />).</param>
        private sealed record SetWhileBuilding(HashSet<string> Names, HashSet<string> MustInitialize)
        {
            /// <summary>The objects of the source that a constructor is given.</summary>
            public IReadOnlyList<HandedOver> OfTheSource { get; private init; } = [];

            /// <summary>By a constructor without parameters.</summary>
            public static SetWhileBuilding Nothing => ByAFactory(new HashSet<string>(StringComparer.Ordinal));

            /// <summary>By a factory, which owns the members <paramref name="owned" />.</summary>
            public static SetWhileBuilding ByAFactory(HashSet<string> owned)
            {
                return new SetWhileBuilding(owned, new HashSet<string>(StringComparer.Ordinal));
            }

            /// <summary>By <paramref name="ctor" />, called with <paramref name="arguments" />.</summary>
            public static SetWhileBuilding ByAConstructor(IMethodSymbol ctor, INamedTypeSymbol target, ConstructorDirectives directives, MemberMap[] arguments)
            {
                var ofTheSource = new List<HandedOver>();
                foreach (var parameter in ctor.Parameters)
                {
                    // Nothing converts what is read from the source, so the member holds that very object.
                    if (arguments.FirstOrDefault(a => StringComparer.Ordinal.Equals(a.TargetName, parameter.Name)) is { ConverterMethod: null, SourceName: { Length: > 0 } source })
                    {
                        ofTheSource.Add(new HandedOver(directives.MemberSetBy(parameter),
                            parameter.Name,
                            parameter.Type,
                            source,
                            !directives.Maps.Any(map => SymbolEqualityComparer.Default.Equals(directives.ParameterNamed(ctor, map.Target), parameter))));
                    }
                }

                return new SetWhileBuilding(directives.NamesOf(ctor), ComputeRequiredMustInitialize(ctor, target, directives)) { OfTheSource = ofTheSource };
            }
        }

        /// <summary>
        ///     What the directives of a map say about how a value is copied, and what it takes to judge and to follow them: one
        ///     value for a member and for a constructor's argument (<see cref="TryCopyAsDirected" />).
        /// </summary>
        /// <param name="Reinterpreted">The members a <c>[Reinterpret]</c> names.</param>
        /// <param name="Shared">The members a <c>[MapShare]</c> names.</param>
        /// <param name="Dense">The members a <c>[MapDenseEnumKeys]</c> names, with the offset each one states.</param>
        /// <param name="Settings">The policy the element conversions are resolved under.</param>
        /// <param name="AllMethods">The methods an element could be converted by.</param>
        /// <param name="AutoCandidates">Those of them the generator writes.</param>
        /// <param name="NestedRegistry">What is known of the pair of the elements.</param>
        /// <param name="Location">Where to report.</param>
        /// <param name="Synthesized">Takes the helper that copies.</param>
        /// <param name="Diagnostics">Takes what there is to report.</param>
        private sealed record CopyRequest(
            HashSet<string> Reinterpreted,
            HashSet<string> Shared,
            Dictionary<string, int> Dense,
            ResolutionSettings Settings,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> AllMethods,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> AutoCandidates,
            NestedMappingRegistry NestedRegistry,
            LocationInfo? Location,
            Dictionary<string, SynthesizedMethod> Synthesized,
            List<DiagnosticInfo> Diagnostics)
        {
            /// <summary>The directives that name <paramref name="member" />, each with its id and with what it does to a value.</summary>
            public IEnumerable<(DiagnosticDescriptor Descriptor, string Directive, string Nature)> Naming(string member)
            {
                if (Reinterpreted.Contains(member))
                {
                    yield return (DiagnosticDescriptors.ReinterpretInvalid, "[Reinterpret]", "the block copy hands over the bytes of the array and calls nothing");
                }

                if (Dense.ContainsKey(member))
                {
                    yield return (DiagnosticDescriptors.DenseEnumInvalid, "[MapDenseEnumKeys]", "the dense fill writes each dictionary value straight into its slot and calls nothing");
                }

                if (Shared.Contains(member))
                {
                    yield return (DiagnosticDescriptors.ShareInvalid, "[MapShare]", "a share assigns the source reference and nothing else");
                }
            }

            /// <summary>Reports each directive that names <paramref name="member" />, for the one reason that nothing is copied into it.</summary>
            public void RefuseAll(string member, string why)
            {
                foreach (var (descriptor, directive, _) in Naming(member)) Refuse(descriptor, directive, member, why);
            }

            /// <summary>Reports the one <paramref name="directive" /> that cannot be followed for <paramref name="member" />.</summary>
            public void Refuse(DiagnosticDescriptor descriptor, string directive, string member, string why)
            {
                Diagnostics.Add(new DiagnosticInfo(descriptor, Location, $"{directive} member '{member}' {why}", MemberName: member));
            }
        }

        /// <summary>
        ///     A value a <c>[MapProperty]</c> moves and what the directive says about it, for the one rule a member and a
        ///     constructor's argument share (<see cref="TryApplyModifiers" />).
        /// </summary>
        /// <param name="Target">The name the directive gives the target.</param>
        /// <param name="SourceType">The type of the source member.</param>
        /// <param name="TargetType">The type of the member or of the parameter that takes the value.</param>
        /// <param name="Use">The converter the directive names.</param>
        /// <param name="Extras">What a null becomes, and the guard.</param>
        /// <param name="Format">Its <c>StringFormat</c>, with the helpers there were before the conversion was resolved.</param>
        /// <param name="Location">Where to report.</param>
        private sealed record DirectedValue(
            string Target,
            ITypeSymbol SourceType,
            ITypeSymbol TargetType,
            string? Use,
            (bool HasNullSub, TypedConstant NullSub, string? When, string? NullSubLiteral, bool KeepDefault) Extras,
            (string Format, IReadOnlyList<string> HelpersBefore)? Format,
            LocationInfo? Location);

        /// <summary>
        ///     The name lookups the prologue derives from a <see cref="MemberRequest" /> and every pass then reads.
        ///     Nothing writes to these after construction.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         A BUNDLE OVER THE CALLER'S OWN INSTANCES, not a copy. <c>ResolveMembers</c> keeps using its
        ///         locals directly and hands the passes this view of them; the collections are the same objects,
        ///         which is what lets a pass be lifted out without disturbing the code left behind.
        ///     </para>
        /// </remarks>
        private sealed record MemberLookups(
            StringComparer Comparer,
            bool Flexible,
            Dictionary<string, ITypeSymbol> WritableByName,
            Dictionary<string, List<(string Name, ITypeSymbol Type)>> SourceGroups,
            List<(string Root, IReadOnlyList<(string Name, ITypeSymbol Type)> Leaves, bool NullableHop)> FlattenInfos,
            Dictionary<string, (bool HasNullSub, TypedConstant NullSub, string? When, string? NullSubLiteral, bool KeepDefault)>
                ExtrasByTarget);

        /// <summary>
        ///     What the passes FILL: the member list being built, the diagnostics they raise, the helpers they
        ///     synthesize, and the three sets recording what has already been claimed -- so a later pass does not
        ///     claim it twice and the leftovers can be reported.
        /// </summary>
        /// <remarks>
        ///     Membership here is by MEASURED write-site, not by how a name reads. <c>Diagnostics</c> and
        ///     <c>Synthesized</c> arrive as parameters of <c>ResolveMembers</c> and look like inputs; the passes
        ///     write to both, so they are outputs. <c>ExtractCore</c>'s bundles draw the same line for the same
        ///     two names.
        /// </remarks>
        private sealed record MemberAccumulators(
            List<MemberMap> Result,
            List<DiagnosticInfo> Diagnostics,
            Dictionary<string, SynthesizedMethod> Synthesized,
            HashSet<string> HandledTargets,
            HashSet<string> ConsumedExtraParams,
            HashSet<string> ConsumedFlattenRoots);
    }
}
