// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     <b>DWARF118: a <c>[FlattenGraph]</c> method on a recursion cycle through one of its own node leaves is
    ///     refused</b> (round 35, T17).
    ///     <para>
    ///         The walk tracks the nodes it has visited and nothing else. A node member that is not an edge is a leaf,
    ///         converted by an ordinary call; when that call leads back to the flatten method, the walk is entered
    ///         again from inside itself. Measured, one process per case: a node holding a reference to the object
    ///         that holds the graph ended in a stack overflow without reference handling, under Preserve and under
    ///         SetNull. Without reference handling that is older than this round; under the other two it became
    ///         reachable when T15 let the nested flatten pair build.
    ///     </para>
    /// </summary>
    public class FlattenGraphLeafLeadsBackTests
    {
        /// <summary><paramref name="leaf" /> is a member of the node and of its DTO, as <c>(source, destination)</c>.</summary>
        private static string Source(string mode, (string Source, string Destination) leaf, string extraMethods = "")
        {
            return $$"""
                     using DwarfMapper;
                     using System.Collections.Generic;
                     namespace Demo;
                     public class Tag { public string Text { get; set; } = ""; }
                     public class TagDto { public string Text { get; set; } = ""; }
                     public class Node { public int Id { get; set; } public Node? Next { get; set; } {{leaf.Source}} }
                     public class NodeDto { public int Id { get; set; } public int? NextId { get; set; } {{leaf.Destination}} }
                     public class G    { public Node? Entry { get; set; } }
                     public class GDto { public List<NodeDto> Nodes { get; set; } = new(); }
                     public class Outer    { public G Inner { get; set; } = new(); }
                     public class OuterDto { public GDto Inner { get; set; } = new(); }
                     {{mode}}
                     public partial class M
                     {
                         [FlattenGraph(nameof(G.Entry), nameof(GDto.Nodes))]
                         public partial GDto MapG(G g);
                         public partial OuterDto Map(Outer o);
                         {{extraMethods}}
                     }
                     """;
        }

        private static readonly (string, string) OwnerLeaf = ("public Outer? Owner { get; set; }", "public OuterDto? Owner { get; set; }");

        [Theory]
        [InlineData(DispatchPairUnderReferenceHandlingTests.None)]
        [InlineData(DispatchPairUnderReferenceHandlingTests.Preserve)]
        [InlineData(DispatchPairUnderReferenceHandlingTests.SetNull)]
        public void A_node_member_that_leads_back_to_the_flatten_method_is_refused_in_every_mode(string mode)
        {
            var diagnostics = GeneratorTestHarness.Run(Source(mode, OwnerLeaf)).Diagnostics;

            var refusal = Assert.Single(diagnostics, d => d.Id == "DWARF118");
            Assert.Equal(DiagnosticSeverity.Error, refusal.Severity);
            var message = refusal.GetMessage(CultureInfo.InvariantCulture);
            Assert.StartsWith("[FlattenGraph] on 'MapG': the node member 'Owner' is converted by 'Map', which leads back to 'MapG'", message, StringComparison.Ordinal);
            // On the flatten method's own line.
            Assert.Equal(15, refusal.Location.GetLineSpan().StartLinePosition.Line);
        }

        // A leaf that leads somewhere else is flattened as it always was - through a declared method too.
        [Theory]
        [InlineData(DispatchPairUnderReferenceHandlingTests.None)]
        [InlineData(DispatchPairUnderReferenceHandlingTests.SetNull)]
        public void A_node_member_that_does_not_lead_back_is_flattened(string mode)
        {
            var source = Source(mode, ("public Tag? Label { get; set; }", "public TagDto? Label { get; set; }"), "public partial TagDto MapTag(Tag t);");
            var (diagnostics, generated) = GeneratorTestHarness.Run(source);

            Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            GeneratorAssert.EmitsCompilableCode(source);
            Assert.Contains("MapTag(n.Label)", generated, StringComparison.Ordinal);
        }

        // A second map of the same types that walks no graph. A leaf that leads there does not enter the walk again.
        [Fact]
        public void A_node_member_that_leads_to_another_map_of_the_flattened_type_is_flattened()
        {
            var source = Source(DispatchPairUnderReferenceHandlingTests.None, OwnerLeaf, "[MapIgnore(nameof(GDto.Nodes))] public partial GDto Bare(G g);")
                .Replace("public partial OuterDto Map(Outer o);",
                    "[MapProperty(nameof(Outer.Inner), nameof(OuterDto.Inner), Use = nameof(Bare))] public partial OuterDto Map(Outer o);", StringComparison.Ordinal);

            Assert.Contains("Map(n.Owner)", GeneratorAssert.EmitsCompilableCode(source), StringComparison.Ordinal);
        }

        // The direct case: the leaf is the flattened type itself, converted by the flatten method.
        [Fact]
        public void A_node_member_converted_by_the_flatten_method_itself_is_refused()
        {
            var diagnostics = GeneratorTestHarness.Run(Source(DispatchPairUnderReferenceHandlingTests.None,
                ("public G? Sub { get; set; }", "public GDto? Sub { get; set; }"))).Diagnostics;

            var refusal = Assert.Single(diagnostics, d => d.Id == "DWARF118");
            Assert.Contains("the node member 'Sub' is converted by 'MapG'", refusal.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        // A leaf that leads back THROUGH A COLLECTION. A collection helper's call to its element is an edge of the call
        // graph like any other, and so is an outer helper's call to the helper nested in it - but only the helpers
        // recorded for re-synthesis had their element edges in the graph, and a helper whose element is another helper
        // never was one. So a node member holding a list of lists that leads back went unrefused without reference
        // handling and under SetNull, and the walk could be entered again from inside itself. The plain list, the list
        // of a type that leads back and the dictionary were refused already; they stay as controls.
        [Theory]
        [InlineData(DispatchPairUnderReferenceHandlingTests.None, "list")]
        [InlineData(DispatchPairUnderReferenceHandlingTests.SetNull, "list")]
        [InlineData(DispatchPairUnderReferenceHandlingTests.None, "nested list")]
        [InlineData(DispatchPairUnderReferenceHandlingTests.SetNull, "nested list")]
        [InlineData(DispatchPairUnderReferenceHandlingTests.None, "holder list")]
        [InlineData(DispatchPairUnderReferenceHandlingTests.SetNull, "holder list")]
        [InlineData(DispatchPairUnderReferenceHandlingTests.None, "dictionary")]
        [InlineData(DispatchPairUnderReferenceHandlingTests.SetNull, "dictionary")]
        public void A_node_member_that_leads_back_through_a_collection_is_refused(string mode, string leaf)
        {
            var diagnostics = GeneratorTestHarness.Run(CollectionLeafSource(mode, leaf)).Diagnostics;

            var refusal = Assert.Single(diagnostics, d => d.Id == "DWARF118");
            Assert.Equal(DiagnosticSeverity.Error, refusal.Severity);
            Assert.StartsWith("[FlattenGraph] on 'MapG': the node member 'Owners' is converted by '", refusal.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        // Under Preserve a collection leaf is not flattened at all - DWARF075 says so - so nothing converts it and nothing
        // can lead back through it: no refusal.
        [Theory]
        [InlineData("list")]
        [InlineData("nested list")]
        [InlineData("holder list")]
        [InlineData("dictionary")]
        public void Under_Preserve_a_collection_leaf_is_reported_unflattened_and_not_refused(string leaf)
        {
            var diagnostics = GeneratorTestHarness.Run(CollectionLeafSource(DispatchPairUnderReferenceHandlingTests.Preserve, leaf)).Diagnostics;

            Assert.DoesNotContain(diagnostics, d => d.Id == "DWARF118");
            var unflattened = Assert.Single(diagnostics, d => d.Id == "DWARF075");
            Assert.Contains("'Owners'", unflattened.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        // The helper of a node belongs to every walk over such nodes, and it was asked for its members when the first walk was worked
        // out. So of two methods that walk the same nodes only the first one was judged (round 37, FG-12).
        [Theory]
        [InlineData(DispatchPairUnderReferenceHandlingTests.None, false, "MapH")]
        [InlineData(DispatchPairUnderReferenceHandlingTests.None, false, "MapG, MapH")]
        [InlineData(DispatchPairUnderReferenceHandlingTests.None, false, "MapH, MapG")]
        [InlineData(DispatchPairUnderReferenceHandlingTests.None, true, "MapH")]
        [InlineData(DispatchPairUnderReferenceHandlingTests.None, true, "MapG, MapH")]
        [InlineData(DispatchPairUnderReferenceHandlingTests.None, true, "MapH, MapG")]
        [InlineData(DispatchPairUnderReferenceHandlingTests.SetNull, false, "MapG, MapH")]
        [InlineData(DispatchPairUnderReferenceHandlingTests.SetNull, true, "MapG, MapH")]
        [InlineData(DispatchPairUnderReferenceHandlingTests.Preserve, false, "MapG, MapH")]
        [InlineData(DispatchPairUnderReferenceHandlingTests.Preserve, true, "MapG, MapH")]
        public void A_node_member_that_leads_back_is_refused_for_each_method_that_walks_such_nodes(string mode, bool derived, string methods)
        {
            var refusal = Assert.Single(GeneratorAssert.Reports(TwoWalks(mode, derived, methods), "DWARF118"));

            Assert.StartsWith("[FlattenGraph] on 'MapH': the node member 'Owner' is converted by 'Map', which leads back to 'MapH'", refusal.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        // Two walks of one method over such nodes are one complaint. A walk of other nodes is none, whatever another method of the
        // same pair walks: the member leads to it, and it leads nowhere.
        [Theory]
        [InlineData("[FlattenGraph(nameof(H.Entry), nameof(HDto.Nodes))] [FlattenGraph(nameof(H.More), nameof(HDto.Others))] public partial HDto MapH(H h);", 1)]
        [InlineData("[FlattenGraph(nameof(H.Entry), nameof(HDto.Nodes))] [MapIgnore(nameof(HDto.Others))] public partial HDto First(H h); [MapIgnore(nameof(HDto.Nodes))] [MapIgnore(nameof(HDto.Others))] [FlattenGraph(nameof(H.Plain), nameof(HDto.Plains))] public partial HDto MapH(H h);", 0)]
        public void A_method_answers_for_the_walks_it_makes(string methods, int refusals)
        {
            var source = TwoWalks(DispatchPairUnderReferenceHandlingTests.None, false, methods);

            Assert.Equal(refusals, GeneratorTestHarness.Run(source).Diagnostics.Count(d => d.Id == "DWARF118"));
        }

        // What a walk calls was no edge of the call graph, so the way from one walk back to it ended at the next (round 37, FG-13).
        [Theory]
        [InlineData(DispatchPairUnderReferenceHandlingTests.None, "public partial OuterDto MapOuter(Outer o); public partial BackDto MapBack(Back b);")]
        [InlineData(DispatchPairUnderReferenceHandlingTests.SetNull, "public partial OuterDto MapOuter(Outer o); public partial BackDto MapBack(Back b);")]
        [InlineData(DispatchPairUnderReferenceHandlingTests.Preserve, "public partial OuterDto MapOuter(Outer o); public partial BackDto MapBack(Back b);")]
        [InlineData(DispatchPairUnderReferenceHandlingTests.None, "")]
        [InlineData(DispatchPairUnderReferenceHandlingTests.SetNull, "")]
        [InlineData("[GenerateMap<Back, BackDto>] [MapConstructor<Back, BackDto>(nameof(Make))] " + DispatchPairUnderReferenceHandlingTests.None, "public partial BackDto Make(Back b);")]
        public void Two_walks_that_lead_to_each_other_are_refused(string mode, string between)
        {
            var source = $$"""
                           using DwarfMapper;
                           using System.Collections.Generic;
                           namespace Demo;
                           public class Leaf    { public int Id { get; set; } public Outer? Owner { get; set; } }
                           public class LeafDto { public int Id { get; set; } public OuterDto? Owner { get; set; } }
                           public class Twig    { public int Id { get; set; } public Back? Holder { get; set; } }
                           public class TwigDto { public int Id { get; set; } public BackDto? Holder { get; set; } }
                           public class H    { public Leaf? Entry { get; set; } }
                           public class HDto { public List<LeafDto> Nodes { get; set; } = new(); }
                           public class K    { public Twig[]? Entry { get; set; } }
                           public class KDto { public TwigDto[]? Nodes { get; set; } }
                           public class Outer    { public K? Inner { get; set; } }
                           public class OuterDto { public KDto? Inner { get; set; } }
                           public class Back    { public H? Inner { get; set; } }
                           public class BackDto { public HDto? Inner { get; set; } }
                           {{mode}}
                           public partial class M
                           {
                               [FlattenGraph(nameof(H.Entry), nameof(HDto.Nodes))] public partial HDto MapH(H h);
                               [FlattenGraph(nameof(K.Entry), nameof(KDto.Nodes))] public partial KDto MapK(K k);
                               {{between}}
                           }
                           """;

            var refusals = GeneratorTestHarness.Run(source).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error && d.Id != "DWARF078").Select(d => d.Id + ' ' + d.GetMessage(CultureInfo.InvariantCulture)).ToList();

            Assert.Equal(2, refusals.Count);
            Assert.StartsWith("DWARF118 [FlattenGraph] on 'MapH': the node member 'Owner' is converted by '", refusals[0], StringComparison.Ordinal);
            Assert.StartsWith("DWARF118 [FlattenGraph] on 'MapK': the node member 'Holder' is converted by '", refusals[1], StringComparison.Ordinal);
        }

        /// <summary>
        ///     Two holders of the same nodes, whose <c>Owner</c> leads back to the one <c>MapH</c> maps. That one leads back to itself
        ///     through a plain member as well, so it has a second form that counts the levels, and is to be named once all the same.
        /// </summary>
        private static string TwoWalks(string mode, bool derived, string methods)
        {
            var arms = derived ? "[MapDerivedType<Leaf, LeafDto>] " : "";
            var g = $"[FlattenGraph(nameof(G.Entry), nameof(GDto.Nodes))] {arms}public partial GDto MapG(G g);";
            var h = $"[FlattenGraph(nameof(H.Entry), nameof(HDto.Nodes))] [MapIgnore(nameof(HDto.Others))] {arms}public partial HDto MapH(H h);";
            var declared = methods switch { "MapH" => h, "MapG, MapH" => g + "\n" + h, "MapH, MapG" => h + "\n" + g, _ => methods };
            var use = methods.Contains("First", StringComparison.Ordinal) ? "[MapProperty(nameof(Outer.Inner), nameof(OuterDto.Inner), Use = nameof(MapH))] " : "";
            var (node, dto) = derived ? ("Node", "NodeDto") : ("Leaf", "LeafDto");
            return $$"""
                     using DwarfMapper;
                     using System.Collections.Generic;
                     namespace Demo;
                     public abstract class Node { public int Id { get; set; } }
                     public abstract class NodeDto { public int Id { get; set; } }
                     public class Leaf : Node { public Outer? Owner { get; set; } }
                     public class LeafDto : NodeDto { public OuterDto? Owner { get; set; } }
                     public class Plain { public int Id { get; set; } }
                     public class PlainDto { public int Id { get; set; } }
                     public class G    { public {{node}}? Entry { get; set; } }
                     public class GDto { public List<{{dto}}> Nodes { get; set; } = new(); }
                     public class H    { public {{node}}? Entry { get; set; } public List<{{node}}> More { get; set; } = new(); public Plain? Plain { get; set; } public List<PlainDto> Plains { get; set; } = new(); public Outer? Back { get; set; } }
                     public class HDto { public List<{{dto}}> Nodes { get; set; } = new(); public List<{{dto}}> Others { get; set; } = new(); public List<PlainDto> Plains { get; set; } = new(); public OuterDto? Back { get; set; } }
                     public class Outer    { public H? Inner { get; set; } }
                     public class OuterDto { public HDto? Inner { get; set; } }
                     {{mode}}
                     public partial class M
                     {
                         {{declared}}
                         {{use}}public partial OuterDto Map(Outer o);
                     }
                     """;
        }

        /// <summary>The graph with an <c>Owners</c> node member of the shape <paramref name="leaf" />, every one leading back to <c>Outer</c>.</summary>
        private static string CollectionLeafSource(string mode, string leaf)
        {
            var member = leaf switch
            {
                "list" => ("public List<Outer> Owners { get; set; } = new();", "public List<OuterDto> Owners { get; set; } = new();"),
                "nested list" => ("public List<List<Outer>> Owners { get; set; } = new();", "public List<List<OuterDto>> Owners { get; set; } = new();"),
                "holder list" => ("public List<Holder> Owners { get; set; } = new();", "public List<HolderDto> Owners { get; set; } = new();"),
                "dictionary" => ("public Dictionary<string, Outer> Owners { get; set; } = new();", "public Dictionary<string, OuterDto> Owners { get; set; } = new();"),
                _ => throw new ArgumentOutOfRangeException(nameof(leaf), leaf, null)
            };
            return Source(mode, member).Replace("public class Outer ",
                "public class Holder { public Outer? Back { get; set; } }\npublic class HolderDto { public OuterDto? Back { get; set; } }\npublic class Outer ", StringComparison.Ordinal);
        }
    }
}
