// SPDX-License-Identifier: GPL-2.0-only

using System.Globalization;
using System.Linq;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     Audit R7 (Critical): the synthesized <c>__DwarfMap_FlatNode_*</c> helper assigned a nullable-reference
    ///     leaf into a non-nullable DTO member without the null-forgiving <c>!</c>, emitting CS8601 from inside the
    ///     always-<c>#nullable enable</c> generated file — a hard build break under TreatWarningsAsErrors, in code
    ///     the user cannot edit. Same class as the nested-nullable CS8604 bug, in the [FlattenGraph] path, and a
    ///     corpus hole (existing FlattenGraph tests use non-nullable <c>string Name = ""</c> leaves).
    /// </summary>
    public class FlattenNullableLeafTests
    {
        private const string NullableLeaf = """
                                            using DwarfMapper;
                                            using System.Collections.Generic;
                                            namespace Demo;
                                            public class Node    { public string? Name { get; set; } public Node? Next { get; set; } }
                                            public class NodeDto { public string Name { get; set; } = ""; public NodeDto? Next { get; set; } }
                                            public class Root    { public IReadOnlyList<Node> Entries { get; set; } = new List<Node>(); }
                                            public class RootDto { public List<NodeDto> Nodes { get; set; } = new(); }
                                            [DwarfMapper]
                                            public partial class M
                                            {
                                                [FlattenGraph("Entries", "Nodes")]
                                                public partial RootDto Map(Root r);
                                            }
                                            """;

        [Fact]
        public void FlattenGraph_nullable_ref_leaf_into_non_nullable_dto_member_emits_no_CS8601()
        {
            var warnings = GeneratorTestHarness.GeneratedCodeWarnings(NullableLeaf);

            Assert.DoesNotContain(warnings, d => d.Id == "CS8601");
        }

        private static string ConverterLeaf(string leaf, string dtoLeaf, string members)
        {
            return $$"""
                     #nullable enable
                     using DwarfMapper;
                     using System.Collections.Generic;
                     namespace Demo;
                     public class Inner    { public int V { get; set; } }
                     public class InnerDto { public int V { get; set; } }
                     public class Node    { public {{leaf}} Leaf { get; set; } public Node? Next { get; set; } }
                     public class NodeDto { public {{dtoLeaf}} Leaf { get; set; } = default!; public NodeDto? Next { get; set; } }
                     public class Root    { public IReadOnlyList<Node> Entries { get; set; } = new List<Node>(); }
                     public class RootDto { public List<NodeDto> Nodes { get; set; } = new(); }
                     [DwarfMapper]
                     public partial class M
                     {
                         [FlattenGraph("Entries", "Nodes")]
                         public partial RootDto Map(Root r);
                         {{members}}
                     }
                     """;
        }

        // The converter arm of the same helper: a nullable-reference leaf handed to a converter whose parameter is a
        // non-nullable reference - a synthesized object map (null-tolerant inside), a hand-written converter, a declared
        // map. The helper null-forgives the argument (FlatLeafNeedsBang); without it the generated file warns CS8604.
        // Every other [FlattenGraph] test feeds a converter a non-nullable leaf, where the `!` changes nothing.
        [Theory]
        [InlineData("synthesized object map", "Inner?", "InnerDto", "")]
        [InlineData("synthesized object map into a nullable member", "Inner?", "InnerDto?", "")]
        [InlineData("hand-written converter", "string?", "int", "private static int Len(string s) => s.Length;")]
        [InlineData("declared map", "Inner?", "InnerDto", "public partial InnerDto MapInner(Inner i);")]
        public void FlattenGraph_nullable_ref_leaf_through_a_converter_emits_warning_free_code(string converter, string leaf, string dtoLeaf, string members)
        {
            var warnings = GeneratorTestHarness.GeneratedCodeWarnings(ConverterLeaf(leaf, dtoLeaf, members));

            Assert.True(warnings.Length == 0,
                "a [FlattenGraph] leaf through a " + converter + " warns: " +
                string.Join("; ", warnings.Select(d => d.Id + " " + d.GetMessage(CultureInfo.InvariantCulture))));
        }
    }
}
