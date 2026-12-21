// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Xunit;

// A recursive type whose recursion runs through a collection NESTED in another: a list of lists, a dictionary of lists,
// an array of lists, a list of arrays, a list of dictionaries, a dictionary of dictionaries. The outer helper calls the
// inner helper, and the inner helper calls the element map - so the outer helper has to take the depth context and hand
// it on exactly when the inner one does.
//
// Without reference handling it did not. The call from the outer helper to the inner one was no edge of the cycle graph,
// so a self-map, a [GenerateMap] pair or a [MapDerivedType] dispatch recursing through the nesting was never found on a
// cycle: a cyclic graph recursed with no bound at all, and a chain deeper than MaxDepth was mapped in full. Where another
// cycle did give the element map the context - a Tree pointing back at the Holder of a declared map - the outer helper
// went on calling the upgraded inner one with one argument: CS7036 in the generated file.
//
// Under SetNull the [MapDerivedType] dispatch was not cut either. The inner helper called the public dispatch method,
// and a public method opens a fresh context - so the cycle it was part of was never seen, and never cut.
// Preserve reconstructed every one of these shapes already; it stays pinned here as the control.
//
// Every probe is bounded twice over: MaxDepth = 8, and a source getter that throws a Tripwire after 200 reads - so a
// missing bound is a failed assertion, never a lost test host.
namespace DwarfMapper.Generator.Tests
{
    public class NestedCollectionCycleTests
    {
        // The nesting: the source and target member types with their initial values, how a probe makes `t` hold `next`,
        // and how it reads the first mapped node back from `dto`.
        private static (string Source, string SourceInit, string Target, string TargetInit, string Link, string First) Edge(string edge)
        {
            return edge switch
            {
                "nested list" => ("List<List<Tree>>", "new()", "List<List<TreeDto>>", "new()", "t.Kids.Add(new List<Tree> { next })", "dto.Kids[0][0]"),
                "list value" => ("Dictionary<string, List<Tree>>", "new()", "Dictionary<string, List<TreeDto>>", "new()",
                    "t.Kids[\"k\"] = new List<Tree> { next }", "dto.Kids[\"k\"][0]"),
                "array of lists" => ("List<Tree>[]", "System.Array.Empty<List<Tree>>()", "List<TreeDto>[]", "System.Array.Empty<List<TreeDto>>()",
                    "t.Kids = new[] { new List<Tree> { next } }", "dto.Kids[0][0]"),
                "list of arrays" => ("List<Tree[]>", "new()", "List<TreeDto[]>", "new()", "t.Kids.Add(new[] { next })", "dto.Kids[0][0]"),
                "list of dictionaries" => ("List<Dictionary<string, Tree>>", "new()", "List<Dictionary<string, TreeDto>>", "new()",
                    "t.Kids.Add(new Dictionary<string, Tree> { [\"k\"] = next })", "dto.Kids[0][\"k\"]"),
                "dictionary of dictionaries" => ("Dictionary<string, Dictionary<string, Tree>>", "new()", "Dictionary<string, Dictionary<string, TreeDto>>", "new()",
                    "t.Kids[\"a\"] = new Dictionary<string, Tree> { [\"k\"] = next }", "dto.Kids[\"a\"][\"k\"]"),
                _ => throw new ArgumentOutOfRangeException(nameof(edge), edge, null)
            };
        }

        private static string Mode(string mode)
        {
            return mode switch
            {
                "none" => "[DwarfMapper(MaxDepth = 8)]",
                "preserve" => "[DwarfMapper(MaxDepth = 8, ReferenceHandling = ReferenceHandlingStrategy.Preserve)]",
                "setnull" => "[DwarfMapper(MaxDepth = 8, OnCycle = OnCycleStrategy.SetNull)]",
                _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null)
            };
        }

        // The mapper four ways: a declared self-map; a [GenerateMap] pair; a declared map of a Holder whose synthesized
        // Tree points back at it; a [MapDerivedType] dispatch over an abstract Tree.
        private static string Mapper(string door)
        {
            return door switch
            {
                "self" => "public partial class M { public partial TreeDto Map(Tree t); }",
                "pair" => "[GenerateMap<Tree, TreeDto>]\npublic partial class M { }",
                "parent" => "public partial class M { public partial HolderDto Map(Holder h); }",
                "dispatch" => "public partial class M\n{\n    [MapDerivedType<Branch, BranchDto>]\n    public partial TreeDto Map(Tree t);\n}",
                _ => throw new ArgumentOutOfRangeException(nameof(door), door, null)
            };
        }

        private static string Source(string mode, string door, string edge)
        {
            var (source, sourceInit, target, targetInit, link, first) = Edge(edge);
            var isAbstract = door == "dispatch" ? "abstract " : "";
            var node = door == "dispatch" ? "Branch" : "Tree";
            // Only the dispatch needs a derived type; anywhere else one would only add DWARF071 to every report.
            var derived = door == "dispatch" ? "public class Branch : Tree { }" : "";
            var derivedDto = door == "dispatch" ? "public class BranchDto : TreeDto { }" : "";
            var back = door == "parent" ? "public Holder? Back { get; set; }" : "";
            var backDto = door == "parent" ? "public HolderDto? Back { get; set; }" : "";
            // "parent": the probe maps the Holder, and reads the Tree back out of it; only the cycle probe points the Tree
            // back at its Holder.
            var map = door == "parent" ? "var h = new Holder { Root = root }; if (cyclic) root.Back = h; var dto = new M().Map(h).Root!;" : "var dto = new M().Map(root);";
            return $$"""
                     #nullable enable
                     using System.Collections.Generic;
                     using DwarfMapper;
                     namespace Demo;
                     public sealed class Tripwire : System.Exception { }
                     public {{isAbstract}}class Tree
                     {
                         private {{source}} _kids = {{sourceInit}};
                         public int V { get; set; }
                         public {{source}} Kids { get { if (++Probe.Reads > 200) throw new Tripwire(); return _kids; } set { _kids = value; } }
                         {{back}}
                     }
                     {{derived}}
                     public {{isAbstract}}class TreeDto
                     {
                         public int V { get; set; }
                         public {{target}} Kids { get; set; } = {{targetInit}};
                         {{backDto}}
                     }
                     {{derivedDto}}
                     public class Holder { public Tree? Root { get; set; } }
                     public class HolderDto { public TreeDto? Root { get; set; } }
                     {{Mode(mode)}}
                     {{Mapper(door)}}
                     public static class Probe
                     {
                         public static int Reads;

                         // A node that holds itself.
                         public static string Cycle()
                         {
                             var root = new {{node}} { V = 1 };
                             Tree t = root;
                             Tree next = root;
                             {{link}};
                             return Run(root, true);
                         }

                         // Twenty nodes, each holding the next: deeper than MaxDepth, and no cycle anywhere.
                         public static string Chain()
                         {
                             var root = new {{node}} { V = 0 };
                             var t = (Tree)root;
                             for (var i = 1; i < 20; i++)
                             {
                                 Tree next = new {{node}} { V = i };
                                 {{link}};
                                 t = next;
                             }

                             return Run(root, false);
                         }

                         // Two nodes, the first holding the second.
                         public static string Shallow()
                         {
                             var root = new {{node}} { V = 0 };
                             var t = (Tree)root;
                             Tree next = new {{node}} { V = 1 };
                             {{link}};
                             return Run(root, false);
                         }

                         private static string Run({{node}} root, bool cyclic)
                         {
                             Reads = 0;
                             try
                             {
                                 {{map}}
                                 var e = {{first}};
                                 return e is null ? "null" : ReferenceEquals(e, dto) ? "same" : "copy " + e.V;
                             }
                             catch (DwarfMappingDepthException)
                             {
                                 return "depth";
                             }
                             catch (Tripwire)
                             {
                                 return "tripped";
                             }
                         }
                     }
                     """;
        }

        private static readonly string[] Doors = ["self", "pair", "parent", "dispatch"];

        private static readonly string[] Edges = ["nested list", "list value", "array of lists", "list of arrays", "list of dictionaries", "dictionary of dictionaries"];

        public static TheoryData<string, string> EveryShape()
        {
            var data = new TheoryData<string, string>();
            foreach (var door in Doors)
            foreach (var edge in Edges)
                data.Add(door, edge);
            return data;
        }

        [Theory]
        [MemberData(nameof(EveryShape))]
        public void In_the_default_mode_a_cycle_through_a_nested_collection_meets_the_depth_bound(string door, string edge)
        {
            Assert.Equal("depth", RunProbe(Source("none", door, edge), "Cycle"));
        }

        [Theory]
        [MemberData(nameof(EveryShape))]
        public void In_the_default_mode_a_chain_through_a_nested_collection_deeper_than_MaxDepth_meets_the_bound(string door, string edge)
        {
            Assert.Equal("depth", RunProbe(Source("none", door, edge), "Chain"));
        }

        [Theory]
        [MemberData(nameof(EveryShape))]
        public void In_the_default_mode_a_shallow_graph_through_a_nested_collection_maps(string door, string edge)
        {
            Assert.Equal("copy 1", RunProbe(Source("none", door, edge), "Shallow"));
        }

        // The reference-handling modes reconstructed and cut these shapes before: the same probe, as controls.
        [Theory]
        [MemberData(nameof(EveryShape))]
        public void Under_Preserve_a_cycle_through_a_nested_collection_is_the_same_object(string door, string edge)
        {
            Assert.Equal("same", RunProbe(Source("preserve", door, edge), "Cycle"));
        }

        [Theory]
        [MemberData(nameof(EveryShape))]
        public void Under_SetNull_a_cycle_through_a_nested_collection_is_cut(string door, string edge)
        {
            Assert.Equal("null", RunProbe(Source("setnull", door, edge), "Cycle"));
        }

        /// <summary>Compiles the source with the generator, runs <c>Demo.Probe.&lt;method&gt;()</c> and returns its report.</summary>
        private static string RunProbe(string source, string method)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.True(assembly is not null,
                "did not emit: " + string.Join(", ", diagnostics.Concat(errors).Select(e => e.Id + " " + e.GetMessage(CultureInfo.InvariantCulture))));
            var probe = assembly.GetType("Demo.Probe");
            Assert.NotNull(probe);
            var run = probe.GetMethod(method);
            Assert.NotNull(run);
            return Assert.IsType<string>(run.Invoke(null, null));
        }
    }
}
