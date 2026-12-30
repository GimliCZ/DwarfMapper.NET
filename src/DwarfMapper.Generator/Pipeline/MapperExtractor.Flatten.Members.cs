// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using DwarfMapper.Generator.Core;
using DwarfMapper.Generator.Diagnostics;
using DwarfMapper.Generator.Model;
using Microsoft.CodeAnalysis;

namespace DwarfMapper.Generator.Pipeline
{
    internal static partial class MapperExtractor
    {
        /// <summary>One kind of node that a walk meets, and the helper that makes its DTO (<see cref="WriteFlatNode" />).</summary>
        /// <param name="Helper">The helper's name.</param>
        /// <param name="Source">The node's type.</param>
        /// <param name="Target">The DTO's type.</param>
        /// <param name="TakesNull">Whether the helper's parameter may be null, as it may where no <c>[MapDerivedType]</c> arm chooses the helper.</param>
        /// <param name="Leaves">The node's members that hold values.</param>
        /// <param name="Edges">The names of those that lead to other nodes.</param>
        private sealed record FlatNode(string Helper, ITypeSymbol Source, ITypeSymbol Target, bool TakesNull, List<(string Name, ITypeSymbol Type)> Leaves, IEnumerable<string> Edges);

        /// <summary>One that says what a node leaves out and what it is given.</summary>
        /// <param name="Name">What a report calls it.</param>
        /// <param name="Said">What it says, with what the class says where it is silent, and with what <c>IgnoreObsoleteMembers</c> leaves out.</param>
        /// <param name="Map">The map, where it is one of the node's own pair.</param>
        private sealed record NodeSpeaker(string Name, PairDirectives Said, IMethodSymbol? Map);

        /// <summary>
        ///     Writes the helper that makes one node, unless another walk has: each value that the DTO has a member for, converted, and
        ///     <see langword="null" /> for what leads to other nodes, which is what <c>[FlattenGraph]</c> gives up. A member that is
        ///     left out is neither: the DTO keeps what it starts out with. The walk goes on through it all the same.
        /// </summary>
        /// <remarks>
        ///     For a walk over one type and for each <c>[MapDerivedType]</c> arm. Each had a writer of its own until round 37, and what was
        ///     put right in one of them stayed wrong in the other (ISSUE-001).
        /// </remarks>
        private static void WriteFlatNode(FlattenGraphRequest req, FlattenGraphAccumulators acc, FlatNode node)
        {
            // Asked first: the helper can be there from a walk that stands on a map of the pair, and has no other to follow.
            var members = WritableMembers(node.Target, req.Compilation, req.Policy.AllowNonPublic).ToList();
            var speakers = SpeakersForTheNode(req, node);
            var leftOut = LeftOutOfTheNode(req, acc.Diagnostics, node, speakers, members);
            if (acc.Synthesized.ContainsKey(node.Helper))
            {
                return;
            }

            var writable = new Dictionary<string, ITypeSymbol>(StringComparer.Ordinal);
            foreach (var m in members)
                if (!leftOut.Contains(m.Name))
                {
                    writable[m.Name] = m.Type;
                }
                else if (InsteadOfALeaf(req, node, m.Name) is var instead and not InsteadOfAMap.AnIgnore)
                {
                    acc.Diagnostics.Add(IgnoredRequired(m.Name, instead, new DirectiveHome(node.Source, node.Target, false), req.Location));
                }

            var dto = TypeNames.Identity(node.Target);
            var given = new List<(string Member, string? Source)>();
            var sb = new StringBuilder();
            sb.Append("    private ").Append(dto).Append(' ').Append(node.Helper).Append('(').Append(TypeNames.Identity(node.Source))
                .AppendLine(node.TakesNull ? "? n)" : " n)");
            sb.AppendLine("    {");
            if (node.TakesNull)
            {
                // A struct node DTO cannot be null, and DWARF034 accepts one. The traversal only ever passes a
                // dequeued non-null node, so the guard's answer is never observed — it only has to compile.
                sb.AppendLine(node.Target.IsValueType
                    ? "        if (n is null) return default;"
                    : "        if (n is null) return null!;");
            }

            sb.Append("        return new ").Append(dto).AppendLine();
            sb.AppendLine("        {");

            foreach (var leaf in node.Leaves)
            {
                if (!writable.TryGetValue(leaf.Name, out var dtoMemberType))
                {
                    continue;
                }

                if (RefusesALeafMatchedByName(req, acc.Diagnostics, node, speakers, leaf.Name))
                {
                    given.Add((leaf.Name, null));
                    continue;
                }

                // Into helpers of its own: those of a leaf that is left out after all must not be registered, since Preserve could mark
                // them recursion-capable later, with three parameters (MF-D). What there is to say of the leaf is said either way: why it
                // cannot be converted, or what its conversion loses (round 31).
                var leafHelpers = new Dictionary<string, SynthesizedMethod>(StringComparer.Ordinal);
                if (!TryResolveConversion(req.LeafSettings,
                        leaf.Type,
                        dtoMemberType,
                        null,
                        req.Decls.AllMethods,
                        req.Decls.MapperMethods,
                        leafHelpers,
                        req.Location,
                        leaf.Name,
                        acc.Diagnostics,
                        out var leafConv,
                        out var leafNull,
                        out _,
                        out var leafParameter,
                        req.NestedRegistry) ||
                    FlatLeafBlockedUnderPreserve(req, acc, node, leaf, leafConv))
                {
                    continue;
                }

                req.NestedRegistry.RecordFlattenLeafCall(node.Helper, leaf.Name, leafConv, leafParameter?.TypeFqn);
                foreach (var helper in leafHelpers)
                    if (!acc.Synthesized.ContainsKey(helper.Key))
                    {
                        acc.Synthesized[helper.Key] = helper.Value;
                    }

                var converter = (leafConv, leafParameter);
                var needsBang = FlatLeafNeedsBang(converter, leaf.Type, dtoMemberType, req.Decls.MapperMethods, req.Decls.AllMethods, leaf.Name, req.Location, acc.Diagnostics);
                var resultNeedsBang = FlatLeafResultNeedsBang(converter, dtoMemberType, req.Decls.MapperMethods, req.Decls.AllMethods, leaf.Name, req.Location, acc.Diagnostics);
                sb.Append("            ").Append(Identifiers.Escape(leaf.Name)).Append(" = ");
                AppendFlatNodeMemberExpr(sb,
                    leaf.Name,
                    ConverterCall.To(leafConv, leafParameter, false, false, resultNeedsBang),
                    leafNull,
                    LiftTarget(dtoMemberType),
                    needsBang);
                sb.AppendLine(",");
                given.Add((leaf.Name, leaf.Name));
            }

            foreach (var edge in node.Edges)
                if (writable.ContainsKey(edge))
                {
                    sb.Append("            ").Append(Identifiers.Escape(edge)).AppendLine(" = null,");
                    given.Add((edge, null));
                }

            sb.AppendLine("        };");
            sb.AppendLine("    }");
            acc.Synthesized[node.Helper] = new SynthesizedMethod(node.Helper, sb.ToString());
            req.NestedRegistry.RecordMadeInPlace(node.Source, node.Target, given);
        }

        /// <summary>
        ///     Those who say what a node leaves out and what it is given. A walk that stands on a map of the pair goes by that map, and any
        ///     other by the maps of the pair, of which there can be two. A pair without one goes by those that take such an object
        ///     (<see cref="OtherPairsTaking" />), and where there is none of these either, the class speaks alone.
        /// </summary>
        private static List<NodeSpeaker> SpeakersForTheNode(FlattenGraphRequest req, FlatNode node)
        {
            var maps = (SymbolEqualityComparer.Default.Equals(req.SourceType, node.Source) && SymbolEqualityComparer.Default.Equals(req.TargetType, node.Target) &&
                        DeclaredMapFollowed(req.Decls, req.NestedRegistry.Inside, node.Source, node.Target) is { } itself
                    ? [itself]
                    : DeclaredMapsFor(req.Decls, node.Source, node.Target))
                .Select(map => new NodeSpeaker(map.Name, SaidOfANode(req, map, node.Source, node.Target), map))
                .ToList();
            if (maps.Count == 0)
            {
                foreach (var (source, target) in OtherPairsTaking(req.Decls, node.Source, node.Target, false))
                foreach (var map in DeclaredMapsFor(req.Decls, source, target).DefaultIfEmpty())
                    maps.Add(new NodeSpeaker($"{map?.Name ?? GeneratedNames.PairMap}({TypeNames.InAMessage(source)})", SaidOfANode(req, map, source, target), null));
            }

            return maps.Count > 0 ? maps : [new NodeSpeaker(req.Decls.ClassSymbol.Name, SaidOfANode(req, null, node.Source, node.Target), null)];
        }

        /// <summary>
        ///     The members a node of a flattened graph leaves out, by name: those that an object of its pair leaves out anywhere else,
        ///     by what the pair's map and the class say, and by <c>IgnoreObsoleteMembers</c>.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Nothing else that is said of the pair reaches a node, so nothing else is marked as followed: a <c>[MapProperty]</c> or a
        ///         <c>[MapValue]</c> that only a node could follow stays reported.
        ///     </para>
        ///     <para>
        ///         Where one of two maps gives a value that the other leaves out, a node cannot follow both (DWARF034). What leads to other
        ///         nodes neither of them gives to a node, so there one ignore is enough.
        ///     </para>
        /// </remarks>
        private static HashSet<string> LeftOutOfTheNode(
            FlattenGraphRequest req,
            List<DiagnosticInfo> diagnostics,
            FlatNode node,
            List<NodeSpeaker> speakers,
            List<(string Name, ITypeSymbol Type)> members)
        {
            MarkIgnoresFollowed(req.Decls, node.Target);
            var start = diagnostics.Count;
            foreach (var (name, _) in node.Leaves.Where(leaf => members.Exists(member => member.Name == leaf.Name)))
                if (speakers.Find(map => map.Said.Ignored.Contains(name))?.Name is { } without && speakers.Find(map => !map.Said.Ignored.Contains(name))?.Name is { } with)
                {
                    var (source, target) = TypeNames.PairInAMessage(node.Source, node.Target);
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.InvalidFlattenGraph,
                        req.Location,
                        $"[FlattenGraph] makes {TypeNames.One(target)} of each '{source}', for which the mapper has two maps that differ: '{without}' leaves out '{name}' and '{with}' does not; " +
                        $"let the two agree on it, or flatten the graph in a mapper of its own, with [MapIgnore<{TypeNames.PairInAnAttribute(node.Source, node.Target).Target}>(\"{name}\")] if its nodes are to leave it out"));
                }

            DiagnosticInfo.DropRepeats(diagnostics, start);
            return new HashSet<string>(speakers.SelectMany(map => map.Said.Ignored).Concat(MatchPairIgnores(req.Decls.PairIgnores, node.Target)), IgnoreNameComparer);
        }

        /// <summary>
        ///     Whether <c>AutoMatchMembers = false</c> keeps a node from being given its <paramref name="leaf" />, which is reported (DWARF072). A
        ///     node writes a member from the one of the same name and does nothing else, so a directive has to say just that of it.
        /// </summary>
        private static bool RefusesALeafMatchedByName(FlattenGraphRequest req, List<DiagnosticInfo> diagnostics, FlatNode node, List<NodeSpeaker> speakers, string leaf)
        {
            // What a map says of a member hides what the class says of it, so the class is asked for itself too.
            if (!req.Policy.ExplicitOnly ||
                speakers.Exists(speaker => MapsAsItIs(speaker.Said, leaf)) ||
                MapsAsItIs(WithThoseOfTheClass(req.Decls, null, node.Source, node.Target, req.Policy.AllowNonPublic), leaf))
            {
                return false;
            }

            // A map of the pair that says nothing of the member either is reported for it. This is the same thing, and is said in the same words.
            var silent = speakers.Find(speaker => speaker.Map is not null && LeftBy(speaker.Said, MemberNamedIn(node.Target, req.Compilation, req.Policy.AllowNonPublic))(leaf))?.Map;
            var instead = InsteadOfALeaf(req, node, leaf);
            diagnostics.Add(MatchedByName(leaf,
                leaf,
                silent is not null && instead is InsteadOfAMap.Nothing ? InsteadOfAMap.AValue : instead,
                new DirectiveHome(node.Source, node.Target, silent is not null),
                silent is not null ? LocationInfo.FromFirst(silent.Locations)
                : IsGeneratedPair(req.Decls, node.Source, node.Target) ? req.Decls.Location
                : req.Location));
            return true;
        }

        /// <summary>What a node can be told of its <paramref name="member" /> instead of a mapping: at most an ignore, since a <c>[MapValue]</c> is not followed there.</summary>
        private static InsteadOfAMap InsteadOfALeaf(FlattenGraphRequest req, FlatNode node, string member)
        {
            return node.Target is INamedTypeSymbol named && IsRequiredMember(named, member) && !IsMadeWithItsRequiredMembers(named, req.NestedRegistry.Place) ? InsteadOfAMap.Nothing : InsteadOfAMap.AnIgnore;
        }

        /// <summary>Whether a directive maps <paramref name="member" /> from the one of the same name and asks for nothing else.</summary>
        private static bool MapsAsItIs(PairDirectives said, string member)
        {
            return said.Named.Exists(map => map is { Use: null, AllowNull: false } && map.Source == member && map.Target == member) &&
                   !said.Extras.Exists(extra => extra.Target == member) &&
                   said.Formats?.ContainsKey(member) is not true;
        }

        /// <summary>What <paramref name="map" /> says of a pair, or the class alone where it has none (<see langword="null" />).</summary>
        private static PairDirectives SaidOfANode(FlattenGraphRequest req, IMethodSymbol? map, ITypeSymbol source, ITypeSymbol target)
        {
            var said = WithThoseOfTheClass(req.Decls,
                map is null ? null : DirectivesOn(map, InheritedBy(req.Decls, map, source, target)),
                source,
                target,
                req.Policy.AllowNonPublic);
            said.Ignored.UnionWith(RetiredMembers(req.Policy.IgnoreObsolete, NamedOrHidden(target, req.Compilation, req.Policy.AllowNonPublic), said.Named, said.Values));
            return said;
        }

        /// <summary>
        ///     Whether the constructor that <c>new T { … }</c> calls says that it sets the <c>required</c> members of
        ///     <paramref name="type" />. C# calls the one without parameters. Where there is none that it could call from here, it calls
        ///     one that has a default for each, and after that one that takes any number of values (<c>params</c>).
        /// </summary>
        private static bool IsMadeWithItsRequiredMembers(INamedTypeSymbol type, CodePlace place)
        {
            return type.InstanceConstructors
                .Where(ctor => ctor.Parameters.All(p => p.IsOptional || p.IsParams) && place.Reaches(ctor))
                .OrderBy(ctor => ctor.Parameters.Any(p => p.IsParams))
                .ThenBy(ctor => ctor.Parameters.Length)
                .Take(1)
                .Any(CtorSetsRequiredMembers);
        }

        /// <summary>
        ///     Splits a node type's readable members into EDGES -- the ones that walk further into the graph --
        ///     and LEAVES, the scalar values copied straight across.
        /// </summary>
        /// <remarks>
        ///     Fills the two lists rather than returning them: both outlive this step and several later ones read
        ///     them, so handing them in keeps the caller's ownership visible instead of hiding it behind a tuple
        ///     the caller would immediately destructure back into the same two names.
        /// </remarks>
        private static void PartitionNodeMembers(
            FlattenGraphRequest req,
            FlattenNavShape nav,
            IReadOnlyList<(string Name, ITypeSymbol Type)> nodeMembers,
            ITypeSymbol nodeTypeNoAnnotation,
            List<(string Name, bool IsCollection, bool IsDictValue, bool NeedsNodeCast)> edgeMembers,
            List<(string Name, ITypeSymbol Type)> leafMembers)
        {
            foreach (var nm in nodeMembers)
            {
                var memberTypeNoAnnotation = nm.Type.WithNullableAnnotation(NullableAnnotation.None);

                // SF-F4 fix: Direct node reference — recognise as a graph edge if:
                //   (a) memberType is assignable to nav.NodeType (e.g. a derived subtype field), OR
                //   (b) nav.NodeType is assignable to memberType (e.g. edge typed as an interface/base
                //       that the node implements/derives — "INode? Link" where node is a class : INode).
                // Was: exact equality only — missed interface-typed and base-typed edges.
                var directToNode = HasImplicitConversion(req.Compilation, memberTypeNoAnnotation, nav.NodeType);
                var nodeToMember = !directToNode &&
                                   HasImplicitConversion(req.Compilation, nodeTypeNoAnnotation, memberTypeNoAnnotation);
                if (directToNode || nodeToMember)
                {
                    // NeedsNodeCast: when the member type is a base/interface (reverse direction), we
                    // must cast via `is TNode __var` before enqueuing so the Queue<TNode> accepts it.
                    edgeMembers.Add((nm.Name, false, false, nodeToMember));
                    continue;
                }

                // There was a Nullable<TNode> branch here, for a member typed `T?` where T is a struct that
                // converts to or from the node type. It was REMOVED in round 27 because it could never fire,
                // and the proof is worth keeping so it is not re-added:
                //
                //   * Reaching this method means the node type is a REFERENCE type (every branch that assigns
                //     nodeType above requires IsReferenceType; anything else is refused with DWARF034) and is
                //     neither abstract nor an interface (those route to the heterogeneous path instead).
                //   * T is a struct, because Nullable<T> constrains it to one.
                //   * HasImplicitConversion is `IsImplicit && !IsUserDefined`, so only a BUILT-IN conversion
                //     counts. The built-in implicit conversions out of a struct are boxing — to object,
                //     ValueType, Enum, or an interface T implements — and there is no built-in implicit
                //     conversion INTO a struct from a reference type at all. ValueType and Enum are abstract
                //     and interfaces are excluded, so the only surviving candidate is `object`.
                //   * `object` declares no properties or fields, so ReadableMembers returns nothing for it and
                //     this loop has no iterations when the node type is object.
                //
                // Confirmed empirically before removal: replacing the branch body with a throw and running the
                // whole suite raised nothing across 8,259 tests, and the golden manifest is byte-identical with
                // the branch gone. The heterogeneous twin of this branch is NOT dead — a node base may be an
                // interface there, which makes boxing a built-in conversion to it — and it stays.

                // SF-F3 fix: Dictionary<K,V> where V is assignable to nav.NodeType → dict-value edge.
                // Only V assignable to nav.NodeType qualifies; keys are not traversed (v1: values only).
                if (DictionaryConverter.TryGetDictionaryValueType(nm.Type, out var dictValType) &&
                    HasImplicitConversion(req.Compilation,
                        dictValType.WithNullableAnnotation(NullableAnnotation.None),
                        nav.NodeType))
                {
                    edgeMembers.Add((nm.Name, false, true, false)); // IsDictValue=true, no cast needed
                    continue;
                }

                // Collection of TNode (SF-F4 fix: use bidirectional assignability for element type)
                var isEdgeColl = false;
                var collNeedsCast = false;
                if (nm.Type is IArrayTypeSymbol arrEdge && arrEdge.Rank == 1)
                {
                    var arrElemNoAnnot = arrEdge.ElementType.WithNullableAnnotation(NullableAnnotation.None);
                    if (HasImplicitConversion(req.Compilation, arrElemNoAnnot, nav.NodeType))
                    {
                        isEdgeColl = true;
                    }
                    else if (HasImplicitConversion(req.Compilation, nodeTypeNoAnnotation, arrElemNoAnnot))
                    {
                        isEdgeColl = true;
                        collNeedsCast = true;
                    }
                }
                else if (CollectionConverter.TryGetEnumerableElement(nm.Type, out var edgeElem, out _))
                {
                    var edgeElemNoAnnot = edgeElem.WithNullableAnnotation(NullableAnnotation.None);
                    if (HasImplicitConversion(req.Compilation, edgeElemNoAnnot, nav.NodeType))
                    {
                        isEdgeColl = true;
                    }
                    else if (HasImplicitConversion(req.Compilation, nodeTypeNoAnnotation, edgeElemNoAnnot))
                    {
                        isEdgeColl = true;
                        collNeedsCast = true;
                    }
                }

                if (isEdgeColl)
                {
                    edgeMembers.Add((nm.Name, true, false, collNeedsCast));
                }
                else
                {
                    leafMembers.Add((nm.Name, nm.Type));
                }
            }
        }
    }
}
