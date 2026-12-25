// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Roslyn512.Tests.Unions
{
    /// <summary>
    ///     An arm of the dispatch synthesized for a union member calls the map of its case, as a member calls the map of its
    ///     type. The generator followed the calls of every other map, and not these: a graph that leads back to a declared map
    ///     through such an arm was not seen to lead back (round 37, UN-03).
    /// </summary>
    public sealed class UnionArmCallTests
    {
        private const string Overloads = "public partial NodeDto Map(Node n); public partial LeafDto Map(Leaf l);";
        private const string OneNameEach = "public partial NodeDto ToNode(Node n); public partial LeafDto ToLeaf(Leaf l);";
        private const string UnionDeclaredToo = "public partial NodeDto Map(Node n); public partial LeafDto Map(Leaf l); public partial TreeDto Map(Tree t);";

        private static string Source(string options, string maps, string type, string wrapped, string inside) => $$"""
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using DwarfMapper;
            namespace Demo;
            public class Leaf { public int X { get; set; } }
            public class LeafDto { public int X { get; set; } }
            public class Node { public int X { get; set; } public {{type}} Next { get; set; } {{(type.Contains('<', StringComparison.Ordinal) ? "= new();" : "")}} }
            public class NodeDto { public int X { get; set; } public {{type.Replace("Tree", "TreeDto", StringComparison.Ordinal)}} Next { get; set; } {{(type.Contains('<', StringComparison.Ordinal) ? "= new();" : "")}} }
            public union Tree(Node, Leaf);
            public union TreeDto(NodeDto, LeafDto);
            [DwarfMapper({{options}})]
            public partial class M { {{maps}} }
            public static class Probe
            {
                public static string Run()
                {
                    var node = new Node { X = 10 };
                    for (var i = 9; i > 0; i--) { Tree inner = node; node = new Node { X = i, Next = {{wrapped}} }; }
                    try
                    {
                        var seen = "";
                        for (var next = (NodeDto?)new M().{{(maps.Contains("ToNode", StringComparison.Ordinal) ? "ToNode" : "Map")}}(node); next is not null; next = {{inside}} as NodeDto) seen += next.X + " ";
                        return seen;
                    }
                    catch (DwarfMappingDepthException) { return "too deep"; }
                }
            }
            """;

        /// <summary>The mapper of a type that hosts its map is another class, and calls the type's own map of a case through the type.</summary>
        [Theory]
        [InlineData("public static", "seven 7")]
        [InlineData("public", "DWARF122")]
        public void The_map_of_a_case_may_be_a_method_of_a_type_that_hosts_its_map(string modifiers, string expected)
        {
            var run = Roslyn512Harness.Run($$"""
                #nullable enable
                using DwarfMapper;
                namespace Demo;
                public class Leaf { public int X { get; set; } }
                public union Tree(Leaf, int);
                public union TreeDto(string, int);
                public class Src { public Tree Of { get; set; } = new Leaf { X = 7 }; public Tree As { get; set; } = 7; }
                [GenerateMap<Src, Dst>]
                public class Dst { public TreeDto Of { get; set; } public TreeDto As { get; set; } {{modifiers}} string Word(Leaf l) => l.X == 7 ? "seven" : "?"; }
                public static class Probe { public static string Run() { var d = new DstMapper().Map(new Src()); return d.Of.Value + " " + d.As.Value; } }
                """);
            var refused = run.GeneratorDiagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error && d.Id != "DWARF078");

            Assert.Equal(expected, refused?.Id ?? Roslyn512Harness.Invoke(run, "Demo.Probe", "Run"));
        }

        [Theory]
        [InlineData("a member", Overloads, "Tree", "inner", "next.Next.Value")]
        [InlineData("a member, one name each", OneNameEach, "Tree", "inner", "next.Next.Value")]
        [InlineData("a member, the union declared too", UnionDeclaredToo, "Tree", "inner", "next.Next.Value")]
        [InlineData("a nullable member", Overloads, "Tree?", "inner", "next.Next?.Value")]
        [InlineData("a list", Overloads, "List<Tree>", "new() { inner }", "next.Next.FirstOrDefault().Value")]
        [InlineData("a list of lists", Overloads, "List<List<Tree>>", "new() { new() { inner } }", "next.Next.FirstOrDefault()?[0].Value")]
        [InlineData("a dictionary", Overloads, "Dictionary<string, Tree>", "new() { [\"k\"] = inner }", "next.Next.Values.FirstOrDefault().Value")]
        public void A_graph_that_leads_back_through_an_arm_stops_at_the_depth_it_is_given(string through, string maps, string type, string wrapped, string inside)
        {
            ArgumentNullException.ThrowIfNull(maps);
            ArgumentNullException.ThrowIfNull(type);
            foreach (var mode in new[] { "", ", OnCycle = OnCycleStrategy.SetNull", ", ReferenceHandling = ReferenceHandlingStrategy.Preserve" })
            {
                Assert.Equal((through, mode, "too deep"), (through, mode, Run(Source("MaxDepth = 4" + mode, maps, type, wrapped, inside))));
                Assert.Equal((through, mode, "1 2 3 4 5 6 7 8 9 10 "), (through, mode, Run(Source("MaxDepth = 64" + mode, maps, type, wrapped, inside))));
            }
        }

        /// <summary>An arm leads to the map it calls. Another map of that name, which holds the union, makes no way back.</summary>
        [Fact]
        public void A_map_that_shares_the_name_of_the_map_of_a_case_is_not_led_back_to()
        {
            var run = Roslyn512Harness.CompilesClean("""
                #nullable enable
                using DwarfMapper;
                namespace Demo;
                public class Leaf { public int X { get; set; } }
                public class LeafDto { public int X { get; set; } }
                public union Tree(Leaf, int);
                public union TreeDto(LeafDto, int);
                public class Src { public Tree Of { get; set; } }
                public class Dst { public TreeDto Of { get; set; } }
                [DwarfMapper]
                public partial class M { public partial Dst Map(Src s); public partial LeafDto Map(Leaf l); }
                """);

            Assert.DoesNotContain("DwarfRefContext", run.Generated, StringComparison.Ordinal);
        }

        /// <summary>A case that is a list goes by its elements, as a list does everywhere, also when it is a method for the whole list that pairs it.</summary>
        [Theory]
        [InlineData("public partial Target Map(Source a);", "new M().Map((Source)new List<int> { 1, 2 })")]
        [InlineData("public partial Holder Map(Held a);", "new M().Map(new Held { V = new List<int> { 1, 2 } }).V")]
        public void A_method_for_the_whole_list_of_a_case_is_named_and_not_called(string map, string read)
        {
            var run = Roslyn512Harness.Run($$"""
                #nullable enable
                using System.Collections.Generic;
                using DwarfMapper;
                namespace Demo;
                public union Source(List<int>, string);
                public union Target(List<string>, string);
                public class Held { public Source V { get; set; } }
                public class Holder { public Target V { get; set; } }
                [DwarfMapper]
                public partial class M
                {
                    {{map}}
                    private static List<string> Conv(List<int> all) => new() { "whole" };
                }
                public static class Probe { public static string Run() => string.Join(",", (List<string>){{read}}.Value!); }
                """);

            Assert.Equal("1,2", Roslyn512Harness.Invoke(run, "Demo.Probe", "Run"));
            Assert.Equal(["A collection is mapped element by element, so 'Conv', which converts 'List<int>' to 'List<string>' as a whole, is not called for 'global::System.Collections.Generic.List<int>'"],
                run.GeneratorDiagnostics.Where(d => d.Id == "DWARF106").Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)));
        }

        /// <summary>The method that is chosen for an arm is the one it calls, whatever else has its name (round 37, C-29).</summary>
        [Fact]
        public void An_arm_calls_the_method_that_is_chosen_for_it()
        {
            Assert.Equal("-1 7", Run("""
                #nullable enable
                using DwarfMapper;
                namespace Demo;
                public class Grown { public int X { get; set; } = 7; }
                public class Leaf : Grown { }
                public class LeafDto { public int X { get; set; } }
                public union Tree(Leaf, int);
                public union TreeDto(LeafDto, int);
                public class Held { public Leaf First { get; set; } = new(); }
                public class Own { public LeafDto First { get; set; } = new(); }
                [DwarfMapper]
                public partial class M
                {
                    [MapProperty(nameof(Held.First), nameof(Own.First), Use = nameof(Conv))] public partial Own Dedicated(Held h);
                    [MapDerivedType<Leaf, LeafDto>] public partial TreeDto Map(Tree t);
                    private static LeafDto Conv(Leaf l) => new() { X = -1 };
                    private static LeafDto Conv(Grown g) => new() { X = g.X };
                }
                public static class Probe { public static string Run() { var m = new M(); return m.Dedicated(new Held()).First.X + " " + ((LeafDto)m.Map((Tree)new Leaf()).Value!).X; } }
                """));
        }

        /// <summary>An object that needs itself to be constructed is refused when the way back is an arm, as when it is a member.</summary>
        [Fact]
        public void A_constructor_that_needs_its_own_object_through_an_arm_is_refused()
        {
            var run = Roslyn512Harness.Run("""
                #nullable enable
                using DwarfMapper;
                namespace Demo;
                public class Leaf { public int X { get; set; } }
                public class LeafDto { public int X { get; set; } }
                public class Node { public int X { get; set; } public Tree Next { get; set; } }
                public record NodeDto(int X, TreeDto Next);
                public union Tree(Node, Leaf);
                public union TreeDto(NodeDto, LeafDto);
                [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]
                public partial class M { public partial NodeDto Map(Node n); public partial LeafDto Map(Leaf l); }
                """);

            Assert.Contains(run.GeneratorDiagnostics, d => string.Equals(d.Id, "DWARF030", StringComparison.Ordinal));
        }

        private static string Run(string source)
        {
            return (string)Roslyn512Harness.Invoke(Roslyn512Harness.CompilesClean(source), "Demo.Probe", "Run")!;
        }
    }
}
