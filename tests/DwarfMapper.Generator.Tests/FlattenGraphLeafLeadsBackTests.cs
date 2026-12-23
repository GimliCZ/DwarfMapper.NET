// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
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
