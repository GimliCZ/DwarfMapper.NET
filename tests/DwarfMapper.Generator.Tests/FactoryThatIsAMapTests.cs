// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     A <c>[MapConstructor]</c> factory constructs the target; the map that calls it sets the members. A factory can also be a
    ///     mapping method of the same mapper, which sets them too. Where one of them leads back to the pair, each object is then
    ///     mapped twice for every time the one above it is, and the map the factory runs counts its depth from zero (round 37, M-19).
    /// </summary>
    public class FactoryThatIsAMapTests
    {
        private const string Node = """
            public class Node { public int Id { get; set; } public Node? Next { get; set; } }
            public class NodeDto { public int Id { get; set; } public NodeDto? Next { get; set; } }
            """;

        private const string Pair = "[GenerateMap<Node, NodeDto>] [MapConstructor<Node, NodeDto>(nameof(Make))]";

        private const string Other = " public class Other { public int Id { get; set; } public Node? Next { get; set; } }";

        private const string OtherPair = " [GenerateMap<Other, NodeDto>] [MapConstructor<Other, NodeDto>(nameof(Make))]";

        private const string Animals = """
            public class Animal { public Animal? Friend { get; set; } }
            public class Dog : Animal { }
            public class AnimalDto { public AnimalDto? Friend { get; set; } }
            public class DogDto : AnimalDto { }
            """;

        private const string Linked = """
            public class Node { public Link? Link { get; set; } }
            public class Link { public Node? Node { get; set; } }
            public class NodeDto { public LinkDto? Link { get; set; } }
            public class LinkDto { public NodeDto? Node { get; set; } }
            """;

        private const string Held = """
            public class Node { public int Id { get; set; } public List<Node> Links { get; set; } = new(); public Holder? Owner { get; set; } }
            public class NodeDto { public int Id { get; set; } public HolderDto? Owner { get; set; } }
            public class Holder { public Node? Root { get; set; } }
            public class HolderDto { public List<NodeDto> All { get; set; } = new(); }
            """;

        private static readonly string[] Options = ["", "OnCycle = OnCycleStrategy.SetNull", "ReferenceHandling = ReferenceHandlingStrategy.Preserve"];

        private static string Source(string types, string onClass, string methods, string options = "", string run = "return null;")
        {
            return $$"""
                     #nullable enable
                     using System;
                     using System.Collections.Generic;
                     using DwarfMapper;
                     namespace Demo;
                     {{types}}
                     [DwarfMapper({{options}})]
                     {{onClass}}
                     public partial class M { {{methods}} }
                     public static class Probe { public static object? Run() { {{run}} } }
                     """;
        }

        private static object? Run(string source)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.True(assembly is not null, string.Join("\n", diagnostics.Concat(errors)));
            return assembly.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null);
        }

        public static TheoryData<string, string, string, string, int> LeadingBack()
        {
            var shapes = new (string Types, string OnClass, string Methods, int Reports)[]
            {
                (Node, Pair, "public partial NodeDto Make(Node n);", 1),
                (Node.Replace("Node? Next", "List<Node> Next", StringComparison.Ordinal).Replace("NodeDto? Next", "List<NodeDto> Next", StringComparison.Ordinal)
                        .Replace("{ get; set; } }", "{ get; set; } = new(); }", StringComparison.Ordinal),
                    Pair, "public partial NodeDto Make(Node n);", 1),
                (Node.Replace("Node? Next", "Dictionary<string, Node> Next", StringComparison.Ordinal).Replace("NodeDto? Next", "Dictionary<string, NodeDto> Next", StringComparison.Ordinal)
                        .Replace("{ get; set; } }", "{ get; set; } = new(); }", StringComparison.Ordinal),
                    Pair, "public partial NodeDto Make(Node n);", 1),
                // Through the map of another type, which is not on the mapper.
                (Linked, Pair, "public partial NodeDto Make(Node n);", 1),
                // Each factory leads to the pair of the other.
                (Linked, Pair + " [GenerateMap<Link, LinkDto>] [MapConstructor<Link, LinkDto>(nameof(MakeLink))]",
                    "public partial NodeDto Make(Node n); public partial LinkDto MakeLink(Link l);", 2),
                // The map of a Link leaves its Node to the factory, which alone can set it.
                (Linked.Replace("NodeDto? Node { get; set; }", "NodeDto? Node { get; init; }", StringComparison.Ordinal),
                    Pair + " [GenerateMap<Link, LinkDto>] [MapConstructor<Link, LinkDto>(nameof(MakeLink))]",
                    "public partial NodeDto Make(Node n); public partial LinkDto MakeLink(Link l);", 2),
                // One factory that leads back, and one that does not.
                (Node + " public class Leaf { public int Id { get; set; } } public class LeafDto { public int Id { get; set; } }",
                    Pair + " [GenerateMap<Leaf, LeafDto>] [MapConstructor<Leaf, LeafDto>(nameof(MakeLeaf))]",
                    "public partial NodeDto Make(Node n); public partial LeafDto MakeLeaf(Leaf l);", 1),
                // The second directive of a pair is not read (DWARF056).
                (Node, Pair + " [MapConstructor<Node, NodeDto>(nameof(ByHand))]",
                    "public partial NodeDto Make(Node n); private static NodeDto ByHand(Node n) => new();", 1),
                // A factory for every Base: what it maps goes to the pair's own map.
                ("public class Base { public Node? Next { get; set; } } public class Node : Base { } public class NodeDto { public NodeDto? Next { get; set; } }",
                    Pair, "public partial NodeDto Make(Base b); private static NodeDto Make(string s) => new();", 1),
                // A dispatch, whose arms are the ones that lead back.
                (Animals, "[GenerateMap<Animal, AnimalDto>] [MapConstructor<Animal, AnimalDto>(nameof(Make))]",
                    "[MapDerivedType<Dog, DogDto>] [MapDerivedType<Animal, AnimalDto>] public partial AnimalDto Make(Animal a);", 1),
                (Node, "[GenerateMap<Node, NodeDto>]",
                    "public partial NodeDto Make(Node n); private static void Configure(MapConfig<Node, NodeDto> c) => c.Construct(Make);", 1),
                // C# calls the closest overload, wherever it is declared. The other one is the factory of another pair.
                (Node + Other, Pair + OtherPair, "private static NodeDto Make(object o) => new(); public partial NodeDto Make(Node n);", 1),
                (Node + Other, Pair + OtherPair, "public partial NodeDto Make(Node n); private static NodeDto Make(object o) => new();", 1),
            };
            var data = new TheoryData<string, string, string, string, int>();
            foreach (var options in Options)
            foreach (var (types, onClass, methods, reports) in shapes)
                data.Add(options, types, onClass, methods, reports);
            return data;
        }

        [Theory]
        [MemberData(nameof(LeadingBack))]
        public void A_factory_that_leads_back_to_its_pair_is_refused(string options, string types, string onClass, string methods, int reports)
        {
            var reported = GeneratorTestHarness.Run(Source(types, onClass, methods, options)).Diagnostics.Where(d => d.Id == "DWARF059").ToList();
            Assert.Equal(reports, reported.Count);
            Assert.All(reported, d => Assert.Matches(
                @"^\[MapConstructor<(.+), (.+)>\(""(\w+)""\)\]: the factory is itself a mapping method, and what it maps leads back to '\1' → '\2'\. Both the factory and the map that calls it map the " +
                @"members, so every level down would be mapped twice as often as the one above it\. Let the factory only construct the target, or remove the \[MapConstructor\] and the pair's " +
                @"\[GenerateMap\] and let '\3' map the pair$",
                d.GetMessage(CultureInfo.InvariantCulture)));
        }

        /// <summary>The leaf of a flattened node is converted by a pair whose factory flattens the graph again.</summary>
        [Fact]
        public void A_factory_is_followed_from_the_leaf_of_a_flattened_node()
        {
            var source = Source(Held,
                "[GenerateMap<Holder, HolderDto>] [MapConstructor<Holder, HolderDto>(nameof(Make))] [MapIgnore<HolderDto>(\"All\")]",
                "[FlattenGraph(\"Root\", \"All\")] public partial HolderDto Make(Holder h);");
            Assert.Contains(GeneratorTestHarness.Run(source).Diagnostics, d => d.Id == "DWARF118");
        }

        /// <summary>A factory may be a mapping method where nothing it maps leads back, whatever else is recursive below it.</summary>
        [Theory]
        [InlineData("")]
        [InlineData("OnCycle = OnCycleStrategy.SetNull")]
        [InlineData("ReferenceHandling = ReferenceHandlingStrategy.Preserve")]
        public void A_factory_that_maps_something_else_is_kept(string options)
        {
            const string types = Node + """
                public class Tree { public string Name { get; set; } = ""; public Node? Root { get; set; } }
                public class TreeDto { public string Name { get; init; } = ""; public NodeDto? Root { get; set; } }
                """;
            Assert.Equal("oak 1 2",
                Run(Source(types,
                    "[GenerateMap<Tree, TreeDto>] [MapConstructor<Tree, TreeDto>(nameof(Make))]",
                    "public partial TreeDto Make(Tree t);",
                    options,
                    """
                    var d = new M().Map(new Tree { Name = "oak", Root = new Node { Id = 1, Next = new Node { Id = 2 } } });
                    return d.Name + " " + d.Root?.Id + " " + d.Root?.Next?.Id;
                    """)));
        }

        /// <summary>A factory written by hand constructs what it likes in a recursive pair.</summary>
        [Theory]
        [InlineData("")]
        [InlineData("OnCycle = OnCycleStrategy.SetNull")]
        [InlineData("ReferenceHandling = ReferenceHandlingStrategy.Preserve")]
        public void A_factory_written_by_hand_is_kept(string options)
        {
            Assert.Equal("1 2 made",
                Run(Source(Node.Replace("class NodeDto {", "class NodeDto { public string By = \"\";", StringComparison.Ordinal),
                    Pair + " [MapIgnore<NodeDto>(\"By\")]",
                    "private static NodeDto Make(Node n) => new() { By = \"made\" };",
                    options,
                    """
                    var d = new M().Map(new Node { Id = 1, Next = new Node { Id = 2 } });
                    return d.Id + " " + d.Next?.Id + " " + d.Next?.By;
                    """)));
        }

        /// <summary>The factory of a pair is the overload that is called for a source of it.</summary>
        [Theory]
        [InlineData("private static NodeDto Make(object o) => new() { Id = 1 }; private static NodeDto Make(Node n) => new() { Id = 2 };", 2)]
        [InlineData("private static NodeDto Make(Node n) => new() { Id = 2 }; private static NodeDto Make(object o) => new() { Id = 1 };", 2)]
        [InlineData("private static NodeDto Make(object o) => new() { Id = 1 }; private static NodeDto Make(string s) => new() { Id = 2 };", 1)]
        public void A_factory_is_the_overload_that_is_called(string overloads, int expected)
        {
            Assert.Equal(expected,
                Run(Source(Node, Pair + " [MapIgnore<NodeDto>(\"Id\")] [MapIgnore<NodeDto>(\"Next\")]", overloads, run: "return new M().Map(new Node()).Id;")));
        }

        /// <summary>The overload that is called gives something else, which was CS1061 or CS0029 in the generated file.</summary>
        [Theory]
        [InlineData("private static NodeDto Make(object o) => new(); private static string Make(Node n) => \"\";")]
        [InlineData("private static string Make(Node n) => \"\"; private static NodeDto Make(object o) => new();")]
        public void A_factory_whose_closest_overload_gives_something_else_is_refused(string overloads)
        {
            Assert.Single(GeneratorTestHarness.Run(Source(Node, Pair, overloads)).Diagnostics, d => d.Id == "DWARF059");
        }
    }
}
