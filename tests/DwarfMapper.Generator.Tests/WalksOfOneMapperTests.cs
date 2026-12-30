// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     <b>Each <c>[FlattenGraph]</c> walk of a mapper is the one its own directive asks for</b> (round 37, FG-10 and FG-11).
    ///     <para>
    ///         The walk and the helper that tells derived nodes apart were named by the node and its DTO alone, so two walks over
    ///         the same nodes were one: of whatever root the first one takes, with the first one's <c>[MapDerivedType]</c> arms, and
    ///         with the first one's view of what a node is.
    ///     </para>
    /// </summary>
    public class WalksOfOneMapperTests
    {
        private const string Head = "#nullable enable\nusing System; using System.Linq; using System.Collections.Generic; using DwarfMapper; namespace Demo;\n";

        private const string Derived =
            "public interface INode { int Id { get; } } public abstract class Node : INode { public int Id { get; set; } } public class Tag : INode { public int Id { get; set; } }\n" +
            "public class Leaf : Node { public Node? Next { get; set; } public Tag? Mark { get; set; } } public class Twig : Node { }\n" +
            "public interface INodeDto { int Id { get; } } public abstract class NodeDto : INodeDto { public int Id { get; set; } } public class TagDto : INodeDto { public int Id { get; set; } }\n" +
            "public class LeafDto : NodeDto { public Tag? Mark { get; set; } } public class OtherDto : NodeDto { } public class TwigDto : NodeDto { }\n" +
            "public class Src { public Node? Root { get; set; } public INode? Any { get; set; } }\n" +
            "public class One { public List<NodeDto> All { get; set; } = new(); } public class Two { public List<NodeDto> All { get; set; } = new(); } public class Wide { public List<INodeDto> All { get; set; } = new(); }\n";

        private const string Show =
            "private static string Of(Func<IEnumerable<INodeDto>> map) { try { return string.Join(\",\", map().Select(n => n.GetType().Name + n.Id + (n is LeafDto { Mark: { } mark } ? \"(mark \" + mark.Id + \")\" : \"\"))); } catch (ArgumentException) { return \"no arm\"; } }";

        /// <summary>A root of every shape: its type, and a value of it that holds the node <c>n</c>.</summary>
        private static readonly (string Type, string Value)[] Roots =
        [
            ("Node?", "n"), ("List<Node>", "new List<Node> { n }"), ("Node[]", "new Node[] { n }"), ("HashSet<Node>", "new HashSet<Node> { n }"), ("IReadOnlyList<Node>?", "new List<Node> { n }"),
            ("Dictionary<string, Node>", "new Dictionary<string, Node> { [\"n\"] = n }"), ("Dictionary<int, Node>", "new Dictionary<int, Node> { [1] = n }")
        ];

        private static string Run(string source)
        {
            var (_, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.True(assembly is not null, string.Join("\n", errors));

            return (string)(assembly.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null) ?? "");
        }

        [Theory]
        [InlineData(false, "List<NodeDto>")]
        [InlineData(false, "NodeDto[]")]
        [InlineData(true, "List<NodeDto>")]
        [InlineData(true, "NodeDto[]")]
        public void Walks_from_roots_of_every_shape_stand_side_by_side(bool derived, string held)
        {
            var types = derived
                ? "public abstract class Node { public int Id { get; set; } } public class Leaf : Node { public Node? Next { get; set; } } public abstract class NodeDto { public int Id { get; set; } } public class LeafDto : NodeDto { }\n"
                : "public class Node { public int Id { get; set; } public Node? Next { get; set; } } public class NodeDto { public int Id { get; set; } }\n";
            var node = derived ? "Leaf" : "Node";
            var source = Head + types +
                         $"public class Src {{ {string.Concat(Roots.Select((r, i) => $"public {r.Type} R{i} {{ get; set; }} = default!; "))}}} public class Dst {{ {string.Concat(Roots.Select((_, i) => $"public {held} D{i} {{ get; set; }} = default!; "))}}}\n" +
                         $"[DwarfMapper] public partial class M {{ {string.Concat(Roots.Select((_, i) => $"[FlattenGraph(\"R{i}\", \"D{i}\")] "))}{(derived ? "[MapDerivedType<Leaf, LeafDto>] " : "")}public partial Dst Map(Src s); }}\n" +
                         $"public static class Probe {{ public static string Run() {{ Node n = new {node} {{ Id = 1, Next = new {node} {{ Id = 2 }} }}; var d = new M().Map(new Src {{ {string.Join(", ", Roots.Select((r, i) => $"R{i} = {r.Value}"))} }}); " +
                         $"return string.Join(\" \", new IEnumerable<NodeDto>[] {{ {string.Join(", ", Roots.Select((_, i) => $"d.D{i}"))} }}.Select(all => string.Join(\",\", all.Select(x => x.Id)))); }} }}";

            Assert.Equal(string.Join(" ", Roots.Select(_ => "1,2")), Run(source));
            // Roots that are enumerated alike share one walk: the list, the set and the read-only list.
            Assert.Equal(Roots.Length - 2, GeneratorTestHarness.Run(source).GeneratedSource.Split('\n').Count(line => line.Contains("private global::System.Collections.Generic.List<", StringComparison.Ordinal) && line.Contains(" entry)", StringComparison.Ordinal)));
        }

        // One walk has an arm the other has not, or leads the same node to another DTO. Whichever is declared first.
        [Theory]
        [InlineData("[MapDerivedType<Leaf, LeafDto>] [MapDerivedType<Twig, TwigDto>]", "[MapDerivedType<Leaf, OtherDto>] [MapDerivedType<Twig, TwigDto>]", "LeafDto1,TwigDto2", "OtherDto1,TwigDto2")]
        [InlineData("[MapDerivedType<Leaf, OtherDto>] [MapDerivedType<Twig, TwigDto>]", "[MapDerivedType<Leaf, LeafDto>] [MapDerivedType<Twig, TwigDto>]", "OtherDto1,TwigDto2", "LeafDto1,TwigDto2")]
        [InlineData("[MapDerivedType<Leaf, LeafDto>]", "[MapDerivedType<Leaf, LeafDto>] [MapDerivedType<Twig, TwigDto>]", "no arm", "LeafDto1,TwigDto2")]
        [InlineData("[MapDerivedType<Leaf, LeafDto>] [MapDerivedType<Twig, TwigDto>]", "[MapDerivedType<Leaf, LeafDto>]", "LeafDto1,TwigDto2", "no arm")]
        public void A_walk_goes_by_the_arms_of_its_own_method(string armsOfOne, string armsOfTwo, string one, string two)
        {
            Assert.Equal($"{one} / {two}", Run(Head + Derived +
                $"[DwarfMapper] public partial class M {{ [FlattenGraph(\"Root\", \"All\")] {armsOfOne} public partial One ToOne(Src s); [FlattenGraph(\"Root\", \"All\")] {armsOfTwo} public partial Two ToTwo(Src s); }}\n" +
                $"public static class Probe {{ {Show} public static string Run() {{ var s = new Src {{ Root = new Leaf {{ Id = 1, Next = new Twig {{ Id = 2 }} }} }}; return Of(() => new M().ToOne(s).All) + \" / \" + Of(() => new M().ToTwo(s).All); }} }}"));
        }

        // To a walk over the class a Tag is a value the node holds, to one over the interface it is a node of its own.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void What_counts_as_a_node_is_settled_for_each_walk(bool wideFirst)
        {
            const string narrow = "[FlattenGraph(\"Root\", \"All\")] [MapDerivedType<Leaf, LeafDto>] public partial One ToOne(Src s);";
            const string wide = "[FlattenGraph(\"Any\", \"All\")] [MapDerivedType<Leaf, LeafDto>] [MapDerivedType<Tag, TagDto>] public partial Wide ToWide(Src s);";

            Assert.Equal("LeafDto1(mark 7) / LeafDto1,TagDto7", Run(Head + Derived +
                $"[DwarfMapper] public partial class M {{ {(wideFirst ? wide + " " + narrow : narrow + " " + wide)} }}\n" +
                $"public static class Probe {{ {Show} public static string Run() {{ var leaf = new Leaf {{ Id = 1, Mark = new Tag {{ Id = 7 }} }}; var s = new Src {{ Root = leaf, Any = leaf }}; return Of(() => new M().ToOne(s).All) + \" / \" + Of(() => new M().ToWide(s).All); }} }}"));
        }
    }
}
