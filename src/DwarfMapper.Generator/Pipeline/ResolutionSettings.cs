// SPDX-License-Identifier: GPL-2.0-only

using System.Collections.Generic;
using Microsoft.CodeAnalysis;

namespace DwarfMapper.Generator.Pipeline
{
    internal static partial class MapperExtractor
    {
        /// <summary>
        ///     The mapper-wide, read-only facts a resolution runs under: the compilation, the enum and null policies, and
        ///     the option flags (<see cref="MapperOptions" />). Round 31 T08, under the owner's ruling to extend
        ///     ae9c7ea's bundles rather than build one context object: this is the POLICY half of that split, and it is
        ///     what TryResolveConversion, ResolveUnflattenTarget and ResolveConstructorArguments used to take as eight to
        ///     ten loose parameters at 24 call sites — five same-typed bools among them, where a transposed pair
        ///     compiles clean.
        /// </summary>
        /// <remarks>
        ///     A value type: building one per call costs nothing, and <c>with</c> expresses a deliberate deviation at the
        ///     call site (<see cref="ConversionRequest.UnwrappedSettings" />, <see cref="ForElementEndpoint" />) instead of an
        ///     omitted optional argument silently taking its default — which is how two sites came to ignore
        ///     <c>ImplicitConversions</c> unnoticed. <paramref name="ReservedConverters" /> was such an argument too: three sites
        ///     that left it out were found one at a time, and round 37 found the last four.
        /// </remarks>
        /// <param name="Compilation">The compilation the types belong to.</param>
        /// <param name="EnumPolicy">How an enum is converted.</param>
        /// <param name="NullStrategy">What a null does where the destination cannot hold one.</param>
        /// <param name="Options">The option flags.</param>
        /// <param name="ReservedConverters">
        ///     The methods the mapper names with <c>Use</c> or as a <c>[MapConstructor]</c> factory, each by its name and the type it
        ///     takes (<see cref="CollectReservedConverters" />). Each is for what names it: it converts nothing else, however well
        ///     its signature fits.
        /// </param>
        private readonly record struct ResolutionSettings(
            Compilation Compilation,
            EnumPolicy EnumPolicy,
            NullStrategy NullStrategy,
            MapperOptions Options,
            HashSet<(string Name, string ParameterType)> ReservedConverters)
        {
            /// <summary>Where the pair stands. What a pair holds is resolved under settings of its own, and stands inside.</summary>
            public PairPlace Place { get; init; }

            /// <summary>The request for the pair as it is written, when this one is for what its <c>Nullable&lt;T&gt;</c> holds.</summary>
            public ConversionRequest? WrittenAs { get; init; }

            /// <summary>Whether the member says itself what becomes of its null (<c>NullSubstitute</c>), so that no method is asked.</summary>
            public bool NullIsReplaced { get; init; }

            /// <summary>
            ///     An ELEMENT resolution at the span-map or async-stream endpoint: the mapper's ImplicitConversions (and
            ///     auto-nest) apply, while NullAsNull, Preserve and SetNull stay off - those loops thread no reference
            ///     context and build no nested collection of their own. Until round 31 these call sites passed every
            ///     optional flag at its DEFAULT, so ImplicitConversions was always true there and a lossy element went
            ///     through strict mode silently (ElementEndpointStrictConversionTests).
            /// </summary>
            public ResolutionSettings ForElementEndpoint()
            {
                return this with { Options = Options with { NullAsNull = false, IsPreserve = false, IsSetNull = false } };
            }
        }

        /// <summary>Where a pair of types stands, which decides what can be advised about it.</summary>
        private enum PairPlace
        {
            /// <summary>
            ///     Inside something: an element, a key, a value, an arm, a mapping parameter, a leaf of a flattened node. No
            ///     converter can be named for it.
            /// </summary>
            Inside,

            /// <summary>A member or a constructor's argument, for which a <c>[MapProperty]</c> can name one.</summary>
            Member,

            /// <summary>What a mapping method or a <c>[GenerateMap]</c> is declared for.</summary>
            Whole
        }

        /// <summary>The mapper policy's settings for one resolution, with the method- or pair-level auto-nest decision.</summary>
        private static ResolutionSettings PolicySettings(MapperPolicy policy, MapperDeclarations decls, Compilation compilation, bool autoNest)
        {
            return new ResolutionSettings(compilation,
                policy.EnumPolicy,
                policy.NullStrategy,
                new MapperOptions(
                    CaseInsensitive: policy.CaseInsensitive,
                    AutoNest: autoNest,
                    NullAsNull: policy.NullCollections == NullCollectionsBehavior.AsNull,
                    IsPreserve: policy.IsPreserveMode,
                    IsSetNull: policy.IsSetNullMode,
                    ImplicitConversions: policy.ImplicitConversions,
                    NameConvention: policy.NameConvention,
                    SkipNullSourceMembers: policy.SkipNullSrc,
                    AllowNonPublic: policy.AllowNonPublic,
                    ExplicitOnly: policy.ExplicitOnly,
                    IgnoreObsolete: policy.IgnoreObsolete),
                decls.MapperReservedConverters);
        }
    }
}
