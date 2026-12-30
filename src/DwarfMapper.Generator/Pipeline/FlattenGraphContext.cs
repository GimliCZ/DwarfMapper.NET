// SPDX-License-Identifier: GPL-2.0-only

using System.Collections.Generic;
using DwarfMapper.Generator.Core;
using DwarfMapper.Generator.Diagnostics;
using DwarfMapper.Generator.Model;
using Microsoft.CodeAnalysis;

namespace DwarfMapper.Generator.Pipeline
{
    internal static partial class MapperExtractor
    {
        /// <summary>
        ///     The fixed context every <c>[FlattenGraph]</c> directive is resolved against: the two types and the
        ///     surrounding configuration. Identical for every directive in a method, which is why it is built once
        ///     outside the loop.
        /// </summary>
        /// <remarks>
        ///     Built by the CALLER since round 31 (T08), so <c>ResolveFlattenGraphDirectives</c> takes it instead of the
        ///     eleven values it holds. Two of that method's former parameters are deliberately absent. <c>rawDirectives</c>
        ///     is the loop's own sequence, and <c>nullAsNull</c> is read nowhere in the loop body -- measured, not
        ///     assumed. Carrying either would suggest a per-directive dependency that does not exist.
        /// </remarks>
        private sealed record FlattenGraphRequest(
            ITypeSymbol SourceType,
            INamedTypeSymbol TargetType,
            Compilation Compilation,
            LocationInfo? Location,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> AllMethods,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> AutoCandidates,
            EnumPolicy EnumPolicy,
            NullStrategy NullStrategy,
            bool AutoNest,
            NestedMappingRegistry NestedRegistry,
            bool IsPreserve,
            // Round 31: the mapper's ImplicitConversions setting, which never reached this path - the leaf resolutions
            // ran with the default (true), so a lossy leaf refused as DWARF038 in a plain map was converted silently
            // inside a flattened graph. See FlattenGraphLeafConversionTests.
            bool ImplicitConversions,
            bool AllowNonPublic,
            IReadOnlyList<(INamedTypeSymbol Src, INamedTypeSymbol Tgt, bool WrittenGeneric)> RawDerivedPairs,
            HashSet<(string Name, string ParameterType)> ReservedConverters)
        {
            /// <summary>
            ///     What a flat-node LEAF is resolved under (round 31 T08): this request's auto-nest and implicit-conversion
            ///     settings, with NullAsNull, Preserve and SetNull off - a leaf is resolved into a throw-away helper set
            ///     and a complex helper is refused under Preserve separately (FlatLeafBlockedUnderPreserve).
            /// </summary>
            public ResolutionSettings LeafSettings => new(Compilation,
                EnumPolicy,
                NullStrategy,
                default(MapperOptions) with { AutoNest = AutoNest, ImplicitConversions = ImplicitConversions },
                ReservedConverters);
        }


        /// <summary>
        ///     What the source navigation member RESOLVED TO -- the answer the first third of
        ///     <c>ResolveOneFlattenGraphDirective</c> exists to compute, snapshotted at the moment it is complete.
        /// </summary>
        /// <remarks>
        ///     A snapshot is only sound because all seven are settled before the branch that consumes them: each is
        ///     assigned in the resolution section above and NONE is assigned afterwards. That was checked, not
        ///     assumed -- a record built from locals that are still being written would go stale silently, and
        ///     nothing downstream would notice.
        /// </remarks>
        private sealed record FlattenNavShape(
            ITypeSymbol SrcNavType,
            ITypeSymbol NodeType,
            ITypeSymbol NodeDtoType,
            bool SrcNavIsCollection,
            bool SrcNavIsArray,
            bool SrcNavIsDict,
            bool NeedsToArray)
        {
            /// <summary>
            ///     The type the walk's helpers take the navigation as: an array and a dictionary as they are declared, any
            ///     other collection as <c>IEnumerable&lt;TNode&gt;</c> (a <c>List</c>, a <c>HashSet</c> and an
            ///     <c>IReadOnlyList</c> all convert to it), and a single reference as the node. Each is nullable; a null
            ///     navigation is an empty walk.
            /// </summary>
            /// <remarks>
            ///     In one place because two helpers must agree on it: the walk, and the <c>ToArray</c> wrapper an array
            ///     destination calls, which hands its own parameter on. Each spelled it out, in both the plain and the
            ///     derived-node path, and the wrapper's two copies had no dictionary form.
            /// </remarks>
            public string EntryType
            {
                get
                {
                    var node = TypeNames.Identity(NodeType);
                    if (SrcNavIsArray)
                    {
                        return node + "[]?";
                    }

                    if (SrcNavIsDict)
                    {
                        return TypeNames.Identity(SrcNavType) + "?";
                    }

                    return SrcNavIsCollection
                        ? "global::System.Collections.Generic.IEnumerable<" + node + ">?"
                        : node + "?";
                }
            }
        }

        /// <summary>
        ///     Everything resolving a directive writes into. Four of the five outlive the call and are what the
        ///     method ultimately returns or hands back to its caller; <see cref="SeenTargets" /> exists only to let
        ///     one directive see what an earlier one already claimed.
        /// </summary>
        /// <remarks>
        ///     <see cref="Synthesized" /> and <see cref="ConsumedTargets" /> were already documented as mutated on
        ///     <c>ResolveFlattenGraphDirectives</c> itself -- the summary there names them explicitly. This record
        ///     puts that in the type system rather than in prose a reader has to find.
        /// </remarks>
        private sealed record FlattenGraphAccumulators(
            List<MemberMap> Injected,
            List<DiagnosticInfo> Diagnostics,
            Dictionary<string, SynthesizedMethod> Synthesized,
            HashSet<string> ConsumedTargets,
            HashSet<string> SeenTargets);
    }
}
