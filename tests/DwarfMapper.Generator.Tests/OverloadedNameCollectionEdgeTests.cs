// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

// A collection or dictionary element whose mapping method shares its NAME with another method of the mapper must be
// treated exactly like a uniquely named one. [GenerateMap<S, T>] names every pair it generates `Map`, so any mapper
// with two pairs has that overloaded name - and the element edges of a list, a dictionary value and a dictionary key
// were keyed by the bare name, which cannot say which overload it meant. The member, constructor-argument and unflatten
// edges already record the overload resolution adopted (OverloadedSelfMapDepthGuardTests); these are the element edges.
//
// Every probe below is bounded twice over: an acyclic chain of 20 nodes against MaxDepth = 4, and a two-node cycle
// whose source getter throws a Tripwire after 200 reads - so a missing bound is a failed assertion, never a lost
// test host.
namespace DwarfMapper.Generator.Tests
{
    public class OverloadedNameCollectionEdgeTests
    {
        private const string None = "[DwarfMapper(MaxDepth = 4)]";
        private const string Preserve = "[DwarfMapper(MaxDepth = 4, ReferenceHandling = ReferenceHandlingStrategy.Preserve)]";
        private const string SetNull = "[DwarfMapper(MaxDepth = 4, OnCycle = OnCycleStrategy.SetNull)]";

        // The mapper, four ways: two whose `Map` is overloaded, and their uniquely named controls.
        private static string Mapper(string door, string mode)
        {
            return door switch
            {
                "pairs" => mode + "\n[GenerateMap<Node, NodeDto>]\n[GenerateMap<Other, OtherDto>]\npublic partial class M { }\n",
                "pair" => mode + "\n[GenerateMap<Node, NodeDto>]\npublic partial class M { }\n",
                "overloads" => mode + "\npublic partial class M\n{\n    public partial NodeDto Map(Node n);\n    public partial OtherDto Map(Other o);\n}\n",
                "distinct" => mode + "\npublic partial class M\n{\n    public partial NodeDto Map(Node n);\n    public partial OtherDto Convert(Other o);\n}\n",
                _ => throw new ArgumentOutOfRangeException(nameof(door), door, null)
            };
        }

        // The recursive edge: what Node holds more Nodes in, how a probe links one node to the next, and how the probe
        // steps from a mapped node to the node it links to.
        private static (string Source, string Target, string Link, string Next, string Element) Edge(string edge)
        {
            return edge switch
            {
                "list" => ("List<Node>", "List<NodeDto>", "_kids.Add(next)", "d is null || d.Kids.Count == 0 ? null : d.Kids[0]", "__item"),
                "value" => ("Dictionary<string, Node>", "Dictionary<string, NodeDto>", "_kids[\"k\"] = next", "d is not null && d.Kids.TryGetValue(\"k\", out var n) ? n : null", "__kv.Value"),
                "key" => ("Dictionary<Node, int>", "Dictionary<NodeDto, int>", "_kids[next] = 1", "d is null || d.Kids.Count == 0 ? null : System.Linq.Enumerable.First(d.Kids.Keys)", "__kv.Key"),
                _ => throw new ArgumentOutOfRangeException(nameof(edge), edge, null)
            };
        }

        private static string Source(string door, string edge, string mode, bool nullable)
        {
            var (source, target, link, next, _) = Edge(edge);
            return (nullable ? "#nullable enable\n" : "#nullable disable\n") + $$"""
                using System.Collections.Generic;
                using DwarfMapper;
                namespace Demo;
                public sealed class Tripwire : System.Exception { }
                public class Node
                {
                    private {{source}} _kids = new();
                    public int V { get; set; }
                    public {{source}} Kids { get { if (++Probe.Reads > 200) throw new Tripwire(); return _kids; } set { _kids = value; } }
                    public Other Extra { get; set; } = new();
                    public void Link(Node next) { {{link}}; }
                }
                public class NodeDto
                {
                    public int V { get; set; }
                    public {{target}} Kids { get; set; } = new();
                    public OtherDto Extra { get; set; } = new();
                }
                public class Other { public int B { get; set; } }
                public class OtherDto { public int B { get; set; } }
                {{Mapper(door, mode)}}
                #nullable disable
                public static class Probe
                {
                    public static int Reads;

                    public static string Chain()
                    {
                        var root = new Node { V = 0 };
                        var at = root;
                        for (var i = 1; i < 20; i++)
                        {
                            var node = new Node { V = i, Extra = new Other { B = i } };
                            at.Link(node);
                            at = node;
                        }

                        return Run(root, _ => "mapped");
                    }

                    public static string Cycle()
                    {
                        var a = new Node { V = 1, Extra = new Other { B = 7 } };
                        var b = new Node { V = 2 };
                        a.Link(b);
                        b.Link(a);
                        return Run(a, dto => "mapped, same=" + ReferenceEquals(Next(Next(dto)), dto) + ", extra=" + dto.Extra.B);
                    }

                    private static string Run(Node root, System.Func<NodeDto, string> describe)
                    {
                        Reads = 0;
                        try
                        {
                            return describe(new M().Map(root));
                        }
                        catch (DwarfMappingDepthException)
                        {
                            return "depth-guarded";
                        }
                        catch (Tripwire)
                        {
                            return "tripped";
                        }
                    }

                    private static NodeDto Next(NodeDto d) => {{next}};
                }
                """;
        }

        public static TheoryData<string, string, bool> EveryDoorAndEdge()
        {
            var data = new TheoryData<string, string, bool>();
            foreach (var door in new[] { "pairs", "pair", "overloads", "distinct" })
            foreach (var edge in new[] { "list", "value", "key" })
            foreach (var nullable in new[] { false, true })
            {
                data.Add(door, edge, nullable);
            }

            return data;
        }

        // A chain deeper than MaxDepth throws the catchable depth exception, through every edge and door.
        [Theory]
        [MemberData(nameof(EveryDoorAndEdge))]
        public void A_chain_through_an_element_edge_stops_at_the_depth_bound(string door, string edge, bool nullable)
        {
            Assert.Equal("depth-guarded", RunProbe(Source(door, edge, None, nullable), "Chain"));
        }

        // A cycle through the element edge meets the same bound, long before the source has been read 200 times.
        [Theory]
        [MemberData(nameof(EveryDoorAndEdge))]
        public void A_cycle_through_an_element_edge_stops_at_the_depth_bound(string door, string edge, bool nullable)
        {
            Assert.Equal("depth-guarded", RunProbe(Source(door, edge, None, nullable), "Cycle"));
        }

        // The element is mapped through the context-taking companion, with the context and the next depth; the public
        // method, which opens a context of its own, is not called per element.
        [Theory]
        [InlineData("pairs", "list")]
        [InlineData("pairs", "value")]
        [InlineData("pairs", "key")]
        [InlineData("overloads", "list")]
        [InlineData("overloads", "value")]
        [InlineData("overloads", "key")]
        public void The_element_helper_calls_the_companion_of_the_overload_it_resolved(string door, string edge)
        {
            var element = Edge(edge).Element;
            var generated = GeneratorAssert.CompilesClean(Source(door, edge, None, true));

            Assert.Contains("__DwarfMap_Depth_Map(" + element + ", ctx, depth + 1)", generated, StringComparison.Ordinal);
            Assert.DoesNotMatch(new Regex(@"(?<![\w.])Map\(" + Regex.Escape(element) + @"\)", RegexOptions.CultureInvariant), generated);
        }

        // Under Preserve a cycle through the element edge is reconstructed, the same with an overloaded name as with a
        // unique one; under SetNull it is cut the same way.
        [Theory]
        [InlineData("pairs", "list")]
        [InlineData("pair", "list")]
        [InlineData("overloads", "list")]
        [InlineData("distinct", "list")]
        [InlineData("pairs", "value")]
        [InlineData("pair", "value")]
        [InlineData("overloads", "value")]
        [InlineData("distinct", "value")]
        public void Under_Preserve_a_cycle_through_an_element_edge_keeps_its_identity(string door, string edge)
        {
            Assert.Equal("mapped, same=True, extra=7", RunProbe(Source(door, edge, Preserve, true), "Cycle"));
        }

        [Theory]
        [InlineData("pairs", "list")]
        [InlineData("pair", "list")]
        [InlineData("overloads", "list")]
        [InlineData("distinct", "list")]
        [InlineData("pairs", "value")]
        [InlineData("pair", "value")]
        [InlineData("overloads", "value")]
        [InlineData("distinct", "value")]
        public void Under_SetNull_a_cycle_through_an_element_edge_is_cut_the_same_way_for_every_name(string door, string edge)
        {
            var source = Source(door, edge, SetNull, true);
            var control = Source(door is "pairs" or "pair" ? "pair" : "distinct", edge, SetNull, true);

            var outcome = RunProbe(source, "Cycle");
            Assert.StartsWith("mapped", outcome, StringComparison.Ordinal);
            Assert.Equal(RunProbe(control, "Cycle"), outcome);
        }

        // One recursive overload does not make its flat namesake recursive: `Map(Node)` gets its companion, while
        // `Map(Other)` opens no context and has none, and the recursive map calls it as the plain public method it is.
        [Theory]
        [InlineData("pairs", "src")]
        [InlineData("overloads", "o")]
        public void A_flat_overload_beside_a_recursive_one_takes_no_context(string door, string parameter)
        {
            var generated = GeneratorAssert.CompilesClean(Source(door, "list", None, true));

            Assert.Contains("__DwarfMap_Depth_Map(global::Demo.Node ", generated, StringComparison.Ordinal);
            Assert.DoesNotContain("DwarfRefContext(", Body(generated, "Map(global::Demo.Other " + parameter + ")"), StringComparison.Ordinal);
            Assert.DoesNotContain("__DwarfMap_Depth_Map(global::Demo.Other ", generated, StringComparison.Ordinal);
            Assert.Matches(new Regex(@"(?<![\w.])Map\(\w+\.Extra\)", RegexOptions.CultureInvariant), generated);
            Assert.DoesNotMatch(new Regex(@"__DwarfMap_Depth_Map\(\w+\.Extra\b", RegexOptions.CultureInvariant), generated);
        }

        // A dictionary whose key resolves to the flat overload and whose value resolves to the recursive one: each side
        // is routed by the overload it resolved, not by the name they share.
        [Theory]
        [InlineData("pairs")]
        [InlineData("overloads")]
        public void A_dictionary_routes_its_key_and_its_value_by_their_own_overloads(string door)
        {
            var source = Source(door, "list", None, true)
                .Replace("public Other Extra { get; set; } = new();", "public Other Extra { get; set; } = new();\n    public Dictionary<Other, Node> Index { get; set; } = new();", StringComparison.Ordinal)
                .Replace("public OtherDto Extra { get; set; } = new();", "public OtherDto Extra { get; set; } = new();\n    public Dictionary<OtherDto, NodeDto> Index { get; set; } = new();", StringComparison.Ordinal);

            var generated = GeneratorAssert.CompilesClean(source);

            Assert.Contains("__DwarfMap_Depth_Map(__kv.Value, ctx, depth + 1)", generated, StringComparison.Ordinal);
            Assert.Matches(new Regex(@"(?<![\w.])Map\(__kv\.Key\)", RegexOptions.CultureInvariant), generated);
            Assert.Equal("depth-guarded", RunProbe(source, "Chain"));
        }

        // A [MapDerivedType] dispatch whose name the zoo's own method also carries, under Preserve: the list of animals
        // inside a dog shares the one context, so a cycle comes back as the same object and a chain meets MaxDepth.
        private static string Dispatch(string zooMethod)
        {
            return $$"""
                     #nullable enable
                     using System.Collections.Generic;
                     using DwarfMapper;
                     namespace Demo;
                     public sealed class Tripwire : System.Exception { }
                     public abstract class Animal { public int V { get; set; } }
                     public class Dog : Animal
                     {
                         private readonly List<Animal> _pack = new();
                         public List<Animal> Pack { get { if (++Probe.Reads > 200) throw new Tripwire(); return _pack; } }
                         public void Link(Animal next) { _pack.Add(next); }
                     }
                     public abstract class AnimalDto { public int V { get; set; } }
                     public class DogDto : AnimalDto { public List<AnimalDto> Pack { get; set; } = new(); }
                     public class Zoo { public Animal? Star { get; set; } }
                     public class ZooDto { public AnimalDto? Star { get; set; } }
                     {{Preserve}}
                     public partial class M
                     {
                         [MapDerivedType<Dog, DogDto>]
                         public partial AnimalDto Map(Animal a);
                         public partial ZooDto {{zooMethod}}(Zoo z);
                     }
                     #nullable disable
                     public static class Probe
                     {
                         public static int Reads;

                         public static string Chain()
                         {
                             var root = new Dog { V = 0 };
                             var at = root;
                             for (var i = 1; i < 20; i++)
                             {
                                 var next = new Dog { V = i };
                                 at.Link(next);
                                 at = next;
                             }

                             return Run(root, _ => "mapped");
                         }

                         public static string Cycle()
                         {
                             var a = new Dog { V = 1 };
                             var b = new Dog { V = 2 };
                             a.Link(b);
                             b.Link(a);
                             return Run(a, d => "mapped, same=" + ReferenceEquals(d, ((DogDto)((DogDto)d).Pack[0]).Pack[0]));
                         }

                         private static string Run(Dog root, System.Func<AnimalDto, string> describe)
                         {
                             Reads = 0;
                             try
                             {
                                 return describe(new M().Map((Animal)root));
                             }
                             catch (DwarfMappingDepthException)
                             {
                                 return "depth-guarded";
                             }
                             catch (Tripwire)
                             {
                                 return "tripped";
                             }
                         }
                     }
                     """;
        }

        [Theory]
        [InlineData("MapZoo", "Cycle", "mapped, same=True")]
        [InlineData("Map", "Cycle", "mapped, same=True")]
        [InlineData("MapZoo", "Chain", "depth-guarded")]
        [InlineData("Map", "Chain", "depth-guarded")]
        public void Under_Preserve_a_dispatch_element_shares_the_context_whatever_its_name(string zooMethod, string probe, string expected)
        {
            Assert.Equal(expected, RunProbe(Dispatch(zooMethod), probe));
        }

        // Under Preserve an element that keeps its declared route - a [MapDerivedType] dispatch - is mapped through the
        // method's companion, with the one context, also where the destination is not filled in place. A list or an
        // array threads the context for its own registration anyway; an immutable collection threads it only because
        // the element asked for it. No cycle here, so nothing later repairs a call that went out without it: two
        // references to one source element come back as one object only when the context was passed.
        private static string SharedDispatchElement(string zooMethod, string source, string target, string fill, string first, string second)
        {
            return $$"""
                     #nullable enable
                     using System.Collections.Immutable;
                     using DwarfMapper;
                     namespace Demo;
                     public abstract class Animal { public int V { get; set; } }
                     public class Dog : Animal { }
                     public abstract class AnimalDto { public int V { get; set; } }
                     public class DogDto : AnimalDto { }
                     public class Zoo { public {{source}} Items { get; set; } = {{source}}.Empty; }
                     public class ZooDto { public {{target}} Items { get; set; } = {{target}}.Empty; }
                     {{Preserve}}
                     public partial class M
                     {
                         [MapDerivedType<Dog, DogDto>]
                         public partial AnimalDto Map(Animal a);
                         public partial ZooDto {{zooMethod}}(Zoo z);
                     }
                     public static class Probe
                     {
                         public static string Run()
                         {
                             Animal shared = new Dog { V = 7 };
                             var dto = new M().{{zooMethod}}(new Zoo { Items = {{fill}} });
                             return "same=" + ReferenceEquals({{first}}, {{second}}) + ", " + {{first}}.GetType().Name + " " + {{first}}.V;
                         }
                     }
                     """;
        }

        [Theory]
        [InlineData("Map")]
        [InlineData("MapZoo")]
        public void Under_Preserve_an_immutable_list_of_a_dispatch_element_shares_the_context(string zooMethod)
        {
            var source = SharedDispatchElement(zooMethod, "ImmutableList<Animal>", "ImmutableList<AnimalDto>",
                "ImmutableList.Create(shared, shared)", "dto.Items[0]", "dto.Items[1]");
            Assert.Equal("same=True, DogDto 7", RunProbe(source, "Run"));
        }

        [Theory]
        [InlineData("Map")]
        [InlineData("MapZoo")]
        public void Under_Preserve_an_immutable_dictionary_of_a_dispatch_value_shares_the_context(string zooMethod)
        {
            var source = SharedDispatchElement(zooMethod, "ImmutableDictionary<string, Animal>", "ImmutableDictionary<string, AnimalDto>",
                "ImmutableDictionary<string, Animal>.Empty.Add(\"a\", shared).Add(\"b\", shared)", "dto.Items[\"a\"]", "dto.Items[\"b\"]");
            Assert.Equal("same=True, DogDto 7", RunProbe(source, "Run"));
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

        /// <summary>The body of the generated method whose declaration ends with <paramref name="signature" />.</summary>
        internal static string Body(string generated, string signature)
        {
            var at = generated.IndexOf(signature, StringComparison.Ordinal);
            Assert.True(at >= 0, "no method " + signature + " in:\n" + generated);
            var open = generated.IndexOf('{', at);
            var depth = 0;
            for (var i = open; i < generated.Length; i++)
            {
                depth += generated[i] switch
                {
                    '{' => 1,
                    '}' => -1,
                    _ => 0
                };
                if (depth == 0)
                {
                    return generated.Substring(open, i - open + 1);
                }
            }

            return generated.Substring(open);
        }
    }
}
