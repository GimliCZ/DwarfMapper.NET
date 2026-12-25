// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     Round 37, M-09. A declared map on a recursion cycle is called through a companion that takes the context. Only a map
    ///     the generator writes and another map calls with its source alone has one: a map that updates an object or takes
    ///     parameters of its own shares the name and the source type of one that does, and a stream map runs when it is read.
    /// </summary>
    public class CompanionOfADeclaredMapTests
    {
        private const string Types = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Threading.Tasks;
            using DwarfMapper;
            namespace Demo;
            public class Node { public int V { get; set; } public Node? Next { get; set; } }
            public class NodeDto { public int V { get; set; } public NodeDto? Next { get; set; } }
            public class Tree { public int V { get; set; } public List<Tree> Kids { get; set; } = new(); }
            public class TreeDto { public int V { get; set; } public List<TreeDto> Kids { get; set; } = new(); }
            public class Tagged { public int V { get; set; } public int Tag { get; set; } public Tagged? Next { get; set; } }
            public class Lazy { public int V { get; set; } public IAsyncEnumerable<Lazy>? Kids { get; set; } }
            public class LazyDto { public int V { get; set; } public IAsyncEnumerable<LazyDto>? Kids { get; set; } }
            public class Lines { public List<IAsyncEnumerable<Leaf>> L { get; set; } = new(); }
            public class LinesDto { public List<IAsyncEnumerable<LeafDto>> L { get; set; } = new(); }
            public class Leaf { public int V { get; set; } }
            public class LeafDto { public int V { get; set; } }

            """;

        /// <summary>The two maps that share a name, and what the probe does with them.</summary>
        private static readonly Dictionary<string, (string Maps, string Run)> Pairs = new()
        {
            ["an update beside it"] = ("public partial NodeDto Map(Node n); public partial void Map(Node n, NodeDto t);",
                "var d = new NodeDto(); m.Map(Line(), d); var e = new NodeDto(); return Walk(m.Map(Line())) + \"|\" + Walk(d) + \"|\" + Try(() => m.Map(Ring())) + \"|\" + Try(() => { m.Map(Ring(), e); return e; });"),
            ["an update that returns beside it"] = ("public partial NodeDto Map(Node n); public partial NodeDto Map(Node n, NodeDto t);",
                "return Walk(m.Map(Line())) + \"|\" + Walk(m.Map(Line(), new NodeDto())) + \"|\" + Try(() => m.Map(Ring())) + \"|\" + Try(() => m.Map(Ring(), new NodeDto()));"),
            ["an update beside it, through a list"] = ("public partial TreeDto Map(Tree n); public partial void Map(Tree n, TreeDto t);",
                "var n = new Tree { V = 1, Kids = { new Tree { V = 2, Kids = { new Tree { V = 3 } } } } }; var t = new TreeDto(); m.Map(n, t); return Climb(m.Map(n)) + \"|\" + Climb(t);"),
            ["a map with a parameter beside it"] = ("[MapIgnore(nameof(Tagged.Tag))] public partial Tagged Map(Node n); public partial Tagged Map(Node n, int tag);",
                "var n = Line(); var d = m.Map(n, 7); return m.Map(n).Next!.Next!.V + \" \" + d.Tag + d.V + d.Next!.V + d.Next.Tag;"),
            ["a stream it holds"] = ("public partial LazyDto Map(Lazy n); public partial IAsyncEnumerable<LazyDto> Map(IAsyncEnumerable<Lazy> n);",
                "var d = m.Map(new Lazy { V = 1, Kids = Of(new Lazy { V = 2, Kids = Of(new Lazy { V = 3 }) }) }); var e = d.Kids!.ToBlockingEnumerable().Single(); return d.V + \" \" + e.V + \" \" + e.Kids!.ToBlockingEnumerable().Single().V;"),
            ["a list of streams"] = ("public partial LinesDto Map(Lines n); public partial LeafDto Map(Leaf n); public partial IAsyncEnumerable<LeafDto> Map(IAsyncEnumerable<Leaf> n);",
                "return m.Map(new Lines { L = { Of(new Leaf { V = 1 }), Of(new Leaf { V = 2 }) } }).L[1].ToBlockingEnumerable().Single().V.ToString();"),
        };

        public static TheoryData<string, string, string> Shared() => new()
        {
            { "an update beside it", "", "1 2 3|1 2 3|deep|deep" },
            { "an update beside it", "OnCycle = OnCycleStrategy.SetNull", "1 2 3|1 2 3|1 2|1 2" },
            { "an update beside it", "ReferenceHandling = ReferenceHandlingStrategy.Preserve, AutoNest = false", "1 2 3|1 2 3|1 2 1 2 1|1 2 1 2 1" },
            { "an update that returns beside it", "", "1 2 3|1 2 3|deep|deep" },
            { "an update that returns beside it", "OnCycle = OnCycleStrategy.SetNull", "1 2 3|1 2 3|1 2|1 2" },
            { "an update that returns beside it", "ReferenceHandling = ReferenceHandlingStrategy.Preserve, AutoNest = false", "1 2 3|1 2 3|1 2 1 2 1|1 2 1 2 1" },
            { "an update beside it, through a list", "", "1 2 3|1 2 3" },
            { "an update beside it, through a list", "OnCycle = OnCycleStrategy.SetNull", "1 2 3|1 2 3" },
            { "an update beside it, through a list", "ReferenceHandling = ReferenceHandlingStrategy.Preserve, AutoNest = false", "1 2 3|1 2 3" },
            { "a map with a parameter beside it", "", "3 7120" },
            { "a map with a parameter beside it", "OnCycle = OnCycleStrategy.SetNull", "3 7120" },
            { "a map with a parameter beside it", "ReferenceHandling = ReferenceHandlingStrategy.Preserve, AutoNest = false", "3 7120" },
            { "a stream it holds", "", "1 2 3" },
            { "a stream it holds", "OnCycle = OnCycleStrategy.SetNull", "1 2 3" },
            { "a stream it holds", "ReferenceHandling = ReferenceHandlingStrategy.Preserve, AutoNest = false", "1 2 3" },
            { "a list of streams", "", "2" },
            { "a list of streams", "OnCycle = OnCycleStrategy.SetNull", "2" },
            { "a list of streams", "ReferenceHandling = ReferenceHandlingStrategy.Preserve, AutoNest = false", "2" },
        };

        [Theory]
        [MemberData(nameof(Shared))]
        public void A_map_that_shares_its_name_keeps_its_own_call(string beside, string options, string expected)
        {
            var (maps, run) = Pairs[beside];
            var source = Types + $$"""
                [DwarfMapper({{options}})]
                public partial class M { {{maps}} }
                public static class Probe
                {
                    private static Node Line() => new Node { V = 1, Next = new Node { V = 2, Next = new Node { V = 3 } } };
                    private static Node Ring() { var a = new Node { V = 1, Next = new Node { V = 2 } }; a.Next.Next = a; return a; }
                    private static string Walk(NodeDto? d) { var seen = new List<int>(); for (; d is not null && seen.Count < 5; d = d.Next) seen.Add(d.V); return string.Join(" ", seen); }
                    private static string Climb(TreeDto t) => string.Join(" ", new[] { t.V }.Concat(t.Kids.Select(k => k.V)).Concat(t.Kids.SelectMany(k => k.Kids).Select(k => k.V)));
                    private static string Try(Func<NodeDto> map) { try { return Walk(map()); } catch (DwarfMappingDepthException) { return "deep"; } }
                    private static async IAsyncEnumerable<T> Of<T>(T one) { await Task.Yield(); yield return one; }
                    public static string Run() { var m = new M(); {{run}} }
                }
                """;

            Assert.Equal((beside, options, expected), (beside, options, Run(source)));
        }

        [Theory]
        [InlineData("public partial void Map(Node n, NodeDto t);")]
        [InlineData("[MapIgnore(nameof(NodeDto.V))] public partial NodeDto Map(Node n, int extra);")]
        public void A_map_that_takes_more_than_its_source_does_not_put_its_namesake_on_a_cycle(string beside)
        {
            var generated = GeneratorTestHarness.Run(Types + $$"""
                [DwarfMapper]
                public partial class M { [MapIgnore(nameof(NodeDto.Next))] public partial NodeDto Map(Node n); {{beside}} }
                """, Microsoft.CodeAnalysis.NullableContextOptions.Enable).GeneratedSource;

            Assert.Contains(" = n.Next is null ? null : Map(n.Next)", generated, StringComparison.Ordinal);
            Assert.DoesNotContain("__DwarfMap_Depth_", generated, StringComparison.Ordinal);
        }

        [Fact]
        public void A_stream_of_an_object_that_leads_nowhere_back_is_on_no_cycle()
        {
            var generated = GeneratorTestHarness.Run(Types + """
                [DwarfMapper]
                public partial class M { public partial LinesDto Map(Lines n); public partial LeafDto Map(Leaf n); public partial IAsyncEnumerable<LeafDto> Map(IAsyncEnumerable<Leaf> n); }
                """, Microsoft.CodeAnalysis.NullableContextOptions.Enable).GeneratedSource;

            Assert.Contains("Map(__item)", generated, StringComparison.Ordinal);
            Assert.DoesNotContain("__DwarfMap_Depth_", generated, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("public partial void Map(ReadOnlySpan<Node> s, Span<NodeDto> t);", "t[__i] = ")]
        [InlineData("public partial IAsyncEnumerable<NodeDto> Map(IAsyncEnumerable<Node> s);", "yield return ")]
        public void The_elements_of_one_call_take_its_context(string over, string gives)
        {
            var generated = GeneratorTestHarness.Run(Types + $$"""
                [DwarfMapper]
                public partial class M { public partial NodeDto Map(Node n); {{over}} }
                """, Microsoft.CodeAnalysis.NullableContextOptions.Enable).GeneratedSource;

            Assert.Contains(gives + "(__item is null ? null! : (global::Demo.NodeDto)__DwarfMap_Depth_Map(__item, __dwarf_ctx, 0));", generated, StringComparison.Ordinal);
        }

        [Fact]
        public void A_refused_map_is_called_by_its_own_name()
        {
            var (diagnostics, generated, _, errors) = GeneratorTestHarness.RunAndEmit(Types + """
                public class Odd { public int V { get; set; } public Odd? Next { get; set; } }
                public class OddDto { public int V { get; set; } public OddDto? Next { get; set; } public int Unknown { get; set; } }
                public class Holder { public Odd? A { get; set; } }
                public class HolderDto { public OddDto? A { get; set; } }
                [DwarfMapper]
                public partial class M { public partial HolderDto Map(Holder h); public partial OddDto Map(Odd o); }
                """);

            Assert.Contains(diagnostics, d => string.Equals(d.Id, "DWARF001", StringComparison.Ordinal));
            Assert.Contains("A = h.A is null ? null : Map(h.A)", generated, StringComparison.Ordinal);
            Assert.All(errors, e => Assert.Equal("CS8795", e.Id));
        }

        private static string Run(string source)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);

            var problems = diagnostics.Select(d => d.ToString()).Concat(errors.Select(e => e.ToString()));
            Assert.True(assembly is not null, string.Join(Environment.NewLine, problems));
            return Assert.IsType<string>(assembly.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null));
        }
    }
}
