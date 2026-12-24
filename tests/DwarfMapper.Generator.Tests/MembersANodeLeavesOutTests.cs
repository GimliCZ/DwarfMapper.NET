// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     <b>A node of a flattened graph leaves out what an object of its pair leaves out anywhere else</b> (round 37, item D).
    ///     <para>
    ///         The walk of a <c>[FlattenGraph]</c> fills a node with every member the two types share. What the mapper says of the
    ///         pair was not asked: a <c>[MapIgnore]</c> for the node's destination was reported as matching no pair, and one on the
    ///         pair's own method was passed over without a word. <see cref="DirectivesOfAPairTests" /> has the forms such a
    ///         directive can take; here is what only a node has: members that lead to other nodes, and reports whose way out is to
    ///         leave the member out.
    ///     </para>
    /// </summary>
    public class MembersANodeLeavesOutTests
    {
        private const string Head = """
                                    #nullable enable
                                    using DwarfMapper;
                                    using System;
                                    using System.Collections.Generic;
                                    using System.Diagnostics.CodeAnalysis;
                                    using System.Linq;
                                    namespace Demo;

                                    """;

        /// <summary>A graph of two nodes, 1 and 2, whose DTO starts out with a number and a list of its own.</summary>
        private const string Graph = Head + """
                                            public class Part { public int Code { get; set; } = 9; }
                                            public class PartDto { public int Code { get; set; } }
                                            public class Node
                                            {
                                                public int Id { get; set; } = 1;
                                                public int Number { get; set; } = 5;
                                                public Part Part { get; set; } = new();
                                                public List<Node> Others { get; set; } = new();
                                            }
                                            public class NodeDto
                                            {
                                                public int Id { get; set; }
                                                public int Number { get; set; } = -1;
                                                public PartDto? Part { get; set; }
                                                public List<NodeDto?>? Others { get; set; } = new() { null };
                                            }
                                            public class Root { public Node Entry { get; set; } = new() { Others = { new() { Id = 2 } } }; }
                                            public class RootDto { public List<NodeDto> All { get; set; } = new(); }
                                            public static class Probe
                                            {
                                                public static string Run() => string.Join(" ", new M().Map(new Root()).All.Select(n =>
                                                    n.Id + "/" + n.Number + "/" + (n.Part is null ? "no part" : "part " + n.Part.Code) + "/" + (n.Others is null ? "none" : n.Others.Count + " of its own")));
                                            }

                                            """;

        private const string Walk = " public partial class M { [FlattenGraph(\"Entry\", \"All\")] public partial RootDto Map(Root r); }";
        private const string Preserve = "[DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]";

        /// <summary>
        ///     What leads to other nodes is not mapped, but set to null. Left out, it keeps what the DTO starts out with, and the
        ///     walk goes on through it all the same: both nodes are there in every row.
        /// </summary>
        [Theory]
        [InlineData("", "1/5/part 9/none 2/5/part 9/none")]
        [InlineData("[MapIgnore<NodeDto>(\"Number\")]", "1/-1/part 9/none 2/-1/part 9/none")]
        [InlineData("[MapIgnore<NodeDto>(\"Part\")]", "1/5/no part/none 2/5/no part/none")]
        [InlineData("[MapIgnore<NodeDto>(\"Others\")]", "1/5/part 9/1 of its own 2/5/part 9/1 of its own")]
        [InlineData("[MapIgnore<NodeDto>(\"Number\")] [MapIgnore<NodeDto>(\"Part\")] [MapIgnore<NodeDto>(\"Others\")]", "1/-1/no part/1 of its own 2/-1/no part/1 of its own")]
        public void A_node_leaves_out_what_is_ignored_for_its_pair(string ignored, string expected)
        {
            Assert.Equal(expected, Run(Graph + "[DwarfMapper] " + ignored + Walk));
        }

        /// <summary>
        ///     A member that cannot be converted, one that Preserve does not flatten, and one that leads back to the method are
        ///     reported, and to leave the member out is a way out of each. The last report names it, and it did not help.
        /// </summary>
        [Theory]
        [InlineData("DWARF005", "[DwarfMapper]", "Part Extra", "string Extra")]
        [InlineData("DWARF075", Preserve, "Part Extra", "PartDto Extra")]
        [InlineData("DWARF075", Preserve, "List<int> Extra", "List<int> Extra")]
        [InlineData("DWARF118", "[DwarfMapper]", "Root Extra", "RootDto Extra")]
        public void A_member_a_node_cannot_take_can_be_left_out(string report, string mapper, string from, string to)
        {
            string[] Reported(string ignored)
            {
                var (diagnostics, _, _, errors) = GeneratorTestHarness.RunAndEmit(Head + $$"""
                    public class Part { public int Code { get; set; } } public class PartDto { public int Code { get; set; } }
                    public class Node { public int Id { get; set; } public {{from}} { get; set; } = null!; }
                    public class NodeDto { public int Id { get; set; } public {{to}} { get; set; } = null!; }
                    public class Root { public Node Entry { get; set; } = new(); } public class RootDto { public List<NodeDto> All { get; set; } = new(); }
                    {{mapper}} {{ignored}} {{Walk}}
                    """);
                Assert.True(ignored.Length == 0 || errors.Length == 0, string.Join("\n", errors));
                return [.. diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning && d.Id != "DWARF078").Select(d => d.Id)];
            }

            Assert.Equal([report], Reported(""));
            Assert.Empty(Reported("[MapIgnore<NodeDto>(\"Extra\")]"));
        }

        /// <summary>
        ///     The method that flattens can map the nodes' own pair. What stands on it then holds for its nodes, whatever another map of
        ///     the pair says and whichever of the two comes first.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void What_the_method_says_of_its_own_pair_holds_for_the_nodes(bool isFirst)
        {
            const string flat = "[MapIgnore(\"Number\")] [MapIgnore(\"Next\")] [FlattenGraph(\"Next\", \"All\")] public partial NodeDto Flat(Node n);";
            const string other = "[MapIgnore(\"All\")] [MapIgnore(\"Next\")] public partial NodeDto One(Node n);";
            Assert.Equal("1/0 2/0 3/0", Run(Head + $$"""
                public class Node { public int Id { get; set; } = 1; public int Number { get; set; } = 5; public Node? Next { get; set; } }
                public class NodeDto { public int Id { get; set; } public int Number { get; set; } public NodeDto? Next { get; set; } public List<NodeDto> All { get; set; } = new(); }
                [DwarfMapper] public partial class M { {{(isFirst ? flat + other : other + flat)}} }
                public static class Probe
                {
                    private static string Text(NodeDto n) => n.Id + "/" + n.Number;
                    public static string Run()
                    {
                        var own = new M().Flat(new Node { Next = new() { Id = 2, Next = new() { Id = 3 } } });
                        return Text(own) + " " + string.Join(" ", own.All.Select(Text));
                    }
                }
                """));
        }

        /// <summary>Two maps of one pair, <c>A</c> and <c>B</c>, and a walk over the nodes. <c>Extra</c> is a member that the nodes' source has not, and <c>Code</c> one that only it has.</summary>
        private const string Pair = Head + """
                                           #pragma warning disable CS0612
                                           public class Node { public int Id { get; set; } = 1; public int Number { get; set; } = 5; public int Other { get; set; } = 6; public int Code { get; set; } public List<Node> Under { get; set; } = new(); }
                                           public class NodeDto { public int Id { get; set; } public int Number { get; set; } = -1; public int Other { get; set; } = -2; public int Extra { get; set; } = -3; public List<NodeDto>? Under { get; set; } = new(); }
                                           public class Root { public Node Entry { get; set; } = new(); public Node Second { get; set; } = new(); }
                                           public class RootDto { public List<NodeDto> All { get; set; } = new(); public List<NodeDto> Others { get; set; } = new(); }
                                           public static class Probe { public static string Run() { var n = new F().Map(new Root()).All[0]; return n.Number + "/" + n.Other + "/" + n.Extra + "/" + (n.Under is null ? "none" : "its own"); } }

                                           """;

        private const string FlattenOnce = "[FlattenGraph(\"Entry\", \"All\")] [MapIgnore(\"Others\")] public partial RootDto Map(Root r);";

        /// <summary>The two maps in both orders, each with what it has to say of the two members that this is not about.</summary>
        private static IEnumerable<string> InBothOrders(string a, string b)
        {
            static string Map(string name, string says) =>
                says + (says.Contains("Extra", StringComparison.Ordinal) ? "" : " [MapIgnore(\"Extra\")]") + (says.Contains("Under", StringComparison.Ordinal) ? "" : " [MapIgnore(\"Under\")]") + $" public partial NodeDto {name}(Node n); ";

            return [Map("A", a) + Map("B", b), Map("B", b) + Map("A", a)];
        }

        /// <summary>
        ///     Where two maps of the pair agree about what a node could take, there is nothing to choose. A node follows no rename and no value,
        ///     and what leads to other nodes is mapped by neither for it, so one ignore is enough for that.
        /// </summary>
        [Theory]
        [InlineData("", "", "", "5/6/-3/its own")]
        [InlineData("", "[MapIgnore(\"Number\")]", "[MapIgnore(\"Number\")]", "-1/6/-3/its own")]
        [InlineData("", "[MapIgnore(\"Number\")]", "[MapIgnore(\"Number\")] [MapProperty(\"Number\", \"Other\")]", "-1/6/-3/its own")]
        [InlineData("", "[MapProperty(\"Other\", \"Number\")]", "", "5/6/-3/its own")]
        [InlineData("", "[MapIgnore(\"Extra\")]", "[MapValue(\"Extra\", 3)]", "5/6/-3/its own")]
        [InlineData("", "[MapIgnore(\"Code\")]", "", "5/6/-3/its own")]
        [InlineData("[MapIgnore<NodeDto>(\"Number\")]", "[MapIgnore(\"Number\")]", "", "-1/6/-3/its own")]
        [InlineData("", "[MapIgnore(\"Under\")]", "[MapProperty(\"Under\", \"Under\", Use = nameof(Deep))]", "5/6/-3/its own")]
        [InlineData("", "[MapProperty(\"Under\", \"Under\", Use = nameof(Deep))]", "[MapProperty(\"Under\", \"Under\", Use = nameof(Deep))]", "5/6/-3/none")]
        public void Two_maps_of_the_pair_that_agree_are_followed(string onClass, string a, string b, string expected)
        {
            foreach (var maps in InBothOrders(a, b))
            {
                Assert.Equal(expected, Run(Pair + $"[DwarfMapper] {onClass} public partial class F {{ {maps} {FlattenOnce} private static List<NodeDto> Deep(List<Node> nodes) => new(); }}"));
            }
        }

        /// <summary>
        ///     Where one gives a value that the other leaves out, a node can follow only one of the two. It followed the one that is declared
        ///     first, and nothing said so. Said once for each member, however many walks meet the pair.
        /// </summary>
        [Theory]
        [InlineData("", "[MapIgnore(\"Number\")]", "", "Number")]
        [InlineData("", "[MapIgnore(\"Number\")]", "[MapProperty(\"Other\", \"Number\")]", "Number")]
        [InlineData("", "[MapIgnore(\"Number\")] [MapIgnore(\"Other\")]", "", "Number Other")]
        [InlineData("(IgnoreObsoleteMembers = true)", "", "[MapProperty(\"Number\", \"Number\")]", "Number")]
        public void Two_maps_of_the_pair_that_leave_out_different_members_are_refused(string options, string a, string b, string members)
        {
            ArgumentNullException.ThrowIfNull(options);
            ArgumentNullException.ThrowIfNull(members);
            var source = options.Length == 0 ? Pair : Pair.Replace("public int Number { get; set; } = -1;", "[Obsolete] public int Number { get; set; } = -1;", StringComparison.Ordinal);
            foreach (var maps in InBothOrders(a, b))
            foreach (var flatten in new[] { FlattenOnce, "[FlattenGraph(\"Entry\", \"All\")] [FlattenGraph(\"Second\", \"Others\")] public partial RootDto Map(Root r);" })
            {
                Assert.Equal(members.Split(' ').Select(member =>
                        $"DWARF034: [FlattenGraph] makes a 'NodeDto' of each 'Node', for which the mapper has two maps that differ: 'A' leaves out '{member}' and 'B' does not; let the two " +
                        $"agree on it, or flatten the graph in a mapper of its own, with [MapIgnore<NodeDto>(\"{member}\")] if its nodes are to leave it out"),
                    Refused(source + $"[DwarfMapper{options}] public partial class F {{ {maps} {flatten} }}"));
            }
        }

        /// <summary>The ways out that the report names, each taken as it says.</summary>
        [Theory]
        [InlineData("[MapIgnore(\"Number\")]", "", false, "-1/6/-3/its own")]
        [InlineData("", "[MapIgnore<NodeDto>(\"Number\")]", true, "-1/6/-3/none")]
        [InlineData("", "", true, "5/6/-3/none")]
        public void Either_way_out_of_two_maps_can_be_taken(string alsoOnB, string onTheOther, bool inAMapperOfItsOwn, string expected)
        {
            foreach (var maps in InBothOrders("[MapIgnore(\"Number\")]", alsoOnB))
            {
                Assert.Equal(expected, Run(Pair + $"[DwarfMapper] {onTheOther} public partial class F {{ {(inAMapperOfItsOwn ? "" : maps)} {FlattenOnce} }} [DwarfMapper] public partial class N {{ {(inAMapperOfItsOwn ? maps : "")} }}"));
            }
        }

        /// <summary>
        ///     A walk that stands on a map of the pair goes by that map, and one that stands on another map has the two to choose from. That is
        ///     another map, too, which only takes what the nodes are made of, or only gives what they become.
        /// </summary>
        [Theory]
        [InlineData("[FlattenGraph(\"Entry\", \"All\")] public partial RootDto Map(Root r);")]
        [InlineData("[FlattenGraph(\"Next\", \"All\")] public partial RootDto Map(Node n);")]
        [InlineData("[FlattenGraph(\"Entry\", \"All\")] [MapIgnore(\"Number\")] [MapIgnore(\"Id\")] [MapIgnore(\"Next\")] public partial NodeDto Map(Root r);")]
        public void Only_the_walk_that_has_two_maps_to_choose_from_is_refused(string walk)
        {
            var refused = Refused(Head + $$"""
                public class Node { public int Id { get; set; } public int Number { get; set; } public Node? Next { get; set; } }
                public class NodeDto { public int Id { get; set; } public int Number { get; set; } public NodeDto? Next { get; set; } public List<NodeDto> All { get; set; } = new(); }
                public class Root { public Node? Entry { get; set; } } public class RootDto { public List<NodeDto?> All { get; set; } = new(); }
                [DwarfMapper] public partial class F
                {
                    [MapIgnore("Number")] [MapIgnore("Next")] [FlattenGraph("Next", "All")] public partial NodeDto Flat(Node n);
                    [MapIgnore("All")] [MapIgnore("Next")] public partial NodeDto One(Node n);
                    {{walk}}
                }
                """);

            Assert.Contains("makes a 'NodeDto' of each 'Node', for which the mapper has two maps that differ: 'Flat' leaves out 'Number' and 'One' does not", Assert.Single(refused), StringComparison.Ordinal);
            Assert.Contains("[MapIgnore<NodeDto>(\"Number\")]", refused[0], StringComparison.Ordinal);
        }

        /// <summary>The arm of a mixed graph has a pair of its own, and so its own two maps.</summary>
        [Fact]
        public void An_arm_whose_pair_has_two_maps_is_refused_as_well()
        {
            var refused = Refused(Head + """
                public abstract class Node { public int Id { get; set; } } public class Leaf : Node { public int Number { get; set; } }
                public abstract class NodeDto { public int Id { get; set; } } public class LeafDto : NodeDto { public int Number { get; set; } }
                public class Root { public Node Entry { get; set; } = new Leaf(); } public class RootDto { public List<NodeDto> All { get; set; } = new(); }
                [DwarfMapper] public partial class F
                {
                    public partial LeafDto Full(Leaf l);
                    [MapIgnore("Number")] public partial LeafDto Short(Leaf l);
                    [FlattenGraph("Entry", "All")] [MapDerivedType<Leaf, LeafDto>] public partial RootDto Map(Root r);
                }
                """);

            Assert.Contains("makes a 'LeafDto' of each 'Leaf', for which the mapper has two maps that differ: 'Short' leaves out 'Number' and 'Full' does not", Assert.Single(refused), StringComparison.Ordinal);
        }

        /// <summary>Each type of node goes by what is said of its own pair: the number is left out of one, what leads on out of the other.</summary>
        [Theory]
        [InlineData("[MapIgnore<LeafDto>(\"Number\")] [MapIgnore<ForkDto>(\"Under\")]", "", "fork 6, 2 of its own; leaf 0")]
        [InlineData("[MapIgnore(\"Number\")]", "public partial LeafDto One(Leaf l);", "fork 6, none; leaf 0")]
        [InlineData("", "[MapIgnore(\"Number\")] public partial LeafDto One(Leaf l);", "fork 6, none; leaf 0")]
        public void An_arm_leaves_out_what_is_ignored_for_its_pair(string onClass, string declared, string expected)
        {
            Assert.Equal(expected, Run(Head + $$"""
                public abstract class Node { public int Id { get; set; } } public class Leaf : Node { public int Number { get; set; } = 5; }
                public class Fork : Node { public int Number { get; set; } = 6; public List<Node> Under { get; set; } = new() { new Leaf() }; }
                public abstract class NodeDto { public int Id { get; set; } } public class LeafDto : NodeDto { public int Number { get; set; } }
                public class ForkDto : NodeDto { public int Number { get; set; } public List<NodeDto?>? Under { get; set; } = new() { null, null }; }
                public class Root { public Node Entry { get; set; } = new Fork(); } public class RootDto { public List<NodeDto> All { get; set; } = new(); }
                [DwarfMapper] {{onClass}} public partial class M
                {
                    {{declared}}
                    [FlattenGraph("Entry", "All")] [MapDerivedType<Leaf, LeafDto>] [MapDerivedType<Fork, ForkDto>] public partial RootDto Map(Root r);
                }
                public static class Probe
                {
                    public static string Run() => string.Join("; ", new M().Map(new Root()).All.Select(n => n switch
                    {
                        LeafDto l => "leaf " + l.Number, ForkDto f => "fork " + f.Number + ", " + (f.Under is null ? "none" : f.Under.Count + " of its own"), _ => "?",
                    }));
                }
                """));
        }

        /// <summary>
        ///     C# wants a <c>required</c> member in the initializer that makes the node, unless the constructor says that it sets it.
        ///     Said once, however many walks meet the node. A <c>[MapValue]</c>, which the report offers elsewhere, reaches no node.
        /// </summary>
        [Theory]
        [InlineData("", 1)]
        [InlineData("[SetsRequiredMembers] public NodeDto() { Number = 3; }", 0)]
        [InlineData("[SetsRequiredMembers] public NodeDto(int number = 3) { Number = number; }", 0)]
        [InlineData("[SetsRequiredMembers] public NodeDto(params int[] numbers) { Number = numbers.Length; }", 0)]
        [InlineData("[SetsRequiredMembers] public NodeDto(int number) { Number = number; }", 1)]
        [InlineData("public NodeDto() { } [SetsRequiredMembers] public NodeDto(int number) { Number = number; }", 1)]
        // The one without parameters is called, wherever it stands and whoever else may not call it.
        [InlineData("public NodeDto() { } [SetsRequiredMembers] public NodeDto(int number = 3) { Number = number; }", 1)]
        [InlineData("[SetsRequiredMembers] public NodeDto(int number = 3) { Number = number; } public NodeDto() { }", 1)]
        [InlineData("internal NodeDto() { } [SetsRequiredMembers] public NodeDto(int number = 3) { Number = number; }", 1)]
        [InlineData("public NodeDto(int number = 3) { } [SetsRequiredMembers] public NodeDto() { Number = 3; }", 0)]
        [InlineData("[SetsRequiredMembers] public NodeDto(int number) { Number = number; } public NodeDto(int number = 3, int more = 4) { Number = number + more; }", 1)]
        // One that takes any number of values comes after one that has a default for each, and before one that has both.
        [InlineData("public NodeDto(params int[] numbers) { } [SetsRequiredMembers] public NodeDto(int number = 3, int more = 4) { Number = number + more; }", 0)]
        [InlineData("[SetsRequiredMembers] public NodeDto(params int[] numbers) { Number = numbers.Length; } public NodeDto(int number = 3, int more = 4) { }", 1)]
        [InlineData("public NodeDto(string text = \"\", params int[] numbers) { } [SetsRequiredMembers] public NodeDto(params int[] numbers) { Number = numbers.Length; }", 0)]
        [InlineData("[SetsRequiredMembers] public NodeDto(string text = \"\", params int[] numbers) { Number = numbers.Length; } public NodeDto(params int[] numbers) { }", 1)]
        // One that nobody can call from here is no constructor to the call.
        [InlineData("private NodeDto() { } [SetsRequiredMembers] public NodeDto(int number = 3) { Number = number; }", 0)]
        [InlineData("[SetsRequiredMembers] public NodeDto(int number = 3) { Number = number; }", 1, "struct")]
        [InlineData("[SetsRequiredMembers] public NodeDto() { Number = 3; }", 0, "struct")]
        public void A_required_member_cannot_be_left_out(string constructor, int reported, string kind = "class")
        {
            var (diagnostics, _, _, errors) = GeneratorTestHarness.RunAndEmit(Head + $$"""
                public class Node { public int Id { get; set; } public int Number { get; set; } }
                public {{kind}} NodeDto { public int Id { get; set; } public required int Number { get; set; } {{constructor}} }
                public class Root { public Node Entry { get; set; } = new(); public Node Second { get; set; } = new(); }
                public class RootDto { public List<NodeDto> All { get; set; } = new(); public NodeDto[] Others { get; set; } = []; }
                [DwarfMapper] [MapIgnore<NodeDto>("Number")] public partial class M
                {
                    [FlattenGraph("Entry", "All")] [FlattenGraph("Second", "Others")] public partial RootDto Map(Root r);
                }
                """);

            Assert.Equal(reported, diagnostics.Count(d => d.Id == "DWARF079"));
            Assert.All(diagnostics.Where(d => d.Id == "DWARF079"), d => Assert.Equal(
                "Destination member 'Number' cannot be ignored: it is `required`, so an object initializer that omits it does not compile (CS9035). Map it, or drop `required` from the member",
                d.GetMessage(CultureInfo.InvariantCulture)));
            Assert.Equal(reported == 0, errors.Length == 0);
        }

        /// <summary>The constructor of a node that only the mapper sees is one that the mapper calls. It was taken for one that nobody can.</summary>
        [Theory]
        [InlineData("private")]
        [InlineData("protected")]
        public void The_constructor_of_a_hidden_node_sets_them_too(string hidden)
        {
            Assert.Equal("3", GeneratorTestHarness.RunProbe(Head + $$"""
                public partial class Probe
                {
                    {{hidden}} class Node { public int Id { get; set; } public int Number { get; set; } = 5; }
                    {{hidden}} class NodeDto { public int Id { get; set; } public required int Number { get; set; } [SetsRequiredMembers] public NodeDto() { Number = 3; } }
                    {{hidden}} class Root { public Node Entry { get; set; } = new(); }
                    {{hidden}} class RootDto { public List<NodeDto> All { get; set; } = new(); }
                    [DwarfMapper] [MapIgnore<NodeDto>("Number")] private partial class M { [FlattenGraph("Entry", "All")] public partial RootDto Map(Root r); }
                    public static string Run() => new M().Map(new Root()).All.Single().Number.ToString();
                }
                """));
        }

        /// <summary><c>IgnoreObsoleteMembers</c> retires a node's member as it does any other, unless a directive for the pair names it.</summary>
        [Theory]
        [InlineData("", "", "", "5, none")]
        [InlineData("(IgnoreObsoleteMembers = true)", "", "", "0, 1 of its own")]
        [InlineData("(IgnoreObsoleteMembers = true)", "[MapProperty<Node, NodeDto>(\"Number\", \"Number\")]", "", "5, 1 of its own")]
        [InlineData("(IgnoreObsoleteMembers = true)", "[MapValue<NodeDto>(\"Number\", 3)]", "", "5, 1 of its own")]
        [InlineData("(IgnoreObsoleteMembers = true)", "", "[MapProperty(\"Number\", \"Number\")] public partial NodeDto One(Node n);", "5, 1 of its own")]
        [InlineData("(IgnoreObsoleteMembers = true)", "", "public partial NodeDto One(Node n);", "0, 1 of its own")]
        [InlineData("(IgnoreObsoleteMembers = true)", "", "public partial NodeDto One(Node n); [ReverseMap] [MapProperty(\"Number\", \"Number\")] [MapIgnore(\"Others\")] public partial Node Back(NodeDto d);", "5, 1 of its own")]
        public void An_obsolete_member_is_left_out_with_the_option(string options, string onClass, string declared, string expected)
        {
            Assert.Equal(expected, Run(Head + $$"""
                #pragma warning disable CS0612
                public class Node { public int Id { get; set; } public int Number { get; set; } = 5; public List<Node> Others { get; set; } = new(); }
                public class NodeDto { public int Id { get; set; } [Obsolete] public int Number { get; set; } [Obsolete] public List<NodeDto?>? Others { get; set; } = new() { null }; }
                public class Root { public Node Entry { get; set; } = new(); } public class RootDto { public List<NodeDto> All { get; set; } = new(); }
                [DwarfMapper{{options}}] {{onClass}} public partial class M { {{declared}} [FlattenGraph("Entry", "All")] public partial RootDto Map(Root r); }
                public static class Probe
                {
                    public static string Run() { var n = new M().Map(new Root()).All[0]; return n.Number + ", " + (n.Others is null ? "none" : n.Others.Count + " of its own"); }
                }
                """));
        }

        /// <summary>
        ///     A name means the member that the DTO's own type declares last, and under <c>AllowNonPublic</c> one that is not public as
        ///     well. The obsolete one that a get-only member hides could be assigned by neither name (CS0200), so it is left alone.
        /// </summary>
        [Theory]
        [InlineData("AllowNonPublic = true", "public class NodeDto { public int Id { get; set; } [Obsolete] internal int Number { get; set; } = 3; }", "5")]
        [InlineData("AllowNonPublic = true, IgnoreObsoleteMembers = true", "public class NodeDto { public int Id { get; set; } [Obsolete] internal int Number { get; set; } = 3; }", "3")]
        [InlineData("IgnoreObsoleteMembers = true", "public class NodeDto : Old { public int Id { get; set; } public new int Number { get; set; } = 3; }", "5")]
        [InlineData("IgnoreObsoleteMembers = true", "public class NodeDto : Old { public int Id { get; set; } public new int Number { get; } = 3; }", "3")]
        public void The_member_that_a_name_means_is_the_one_that_is_asked(string options, string nodeDto, string expected)
        {
            Assert.Equal(expected, Run(Head + $$"""
                #pragma warning disable CS0612
                public class Node { public int Id { get; set; } public int Number { get; set; } = 5; }
                public class Old { [Obsolete] public int Number { get; set; } = 2; }
                {{nodeDto}}
                public class Root { public Node Entry { get; set; } = new(); } public class RootDto { public List<NodeDto> All { get; set; } = new(); }
                [DwarfMapper({{options}})] {{Walk}}
                public static class Probe { public static string Run() => new M().Map(new Root()).All[0].Number.ToString(System.Globalization.CultureInfo.InvariantCulture); }
                """));
        }

        /// <summary>What the report about a member under Preserve says to write can be written as it stands, and does what it says.</summary>
        [Theory]
        [InlineData("List<NodeDto>")]
        [InlineData("List<NodeDto?>")]
        [InlineData("NodeDto?[]")]
        public void The_directive_that_a_report_names_can_be_taken_as_it_stands(string all)
        {
            (string? Report, string Errors) With(string directive)
            {
                var (diagnostics, _, _, errors) = GeneratorTestHarness.RunAndEmit(Head + $$"""
                    public class Node { public int Id { get; set; } public List<int> Extra { get; set; } = new(); }
                    public class NodeDto { public int Id { get; set; } public List<int> Extra { get; set; } = new(); }
                    public class Root { public Node Entry { get; set; } = new(); } public class RootDto { public {{all}} All { get; set; } = null!; }
                    {{Preserve}} {{directive}} {{Walk}}
                    """);
                return (diagnostics.SingleOrDefault(d => d.Id == "DWARF075")?.GetMessage(CultureInfo.InvariantCulture), string.Join("\n", errors));
            }

            var named = Regex.Match(With("").Report ?? "", @"\[MapIgnore<.*?>\(.*?\)\]").Value;

            Assert.Equal("[MapIgnore<NodeDto>(\"Extra\")]", named);
            Assert.Equal((null, ""), With(named));
        }

        /// <summary>
        ///     A name that is no member of the node's destination is reported as that, not as an ignore without a pair. What a node
        ///     does not follow is still said to match nothing, and an ignore on the class is about the pairs that the class declares.
        /// </summary>
        [Theory]
        [InlineData("[MapIgnore<NodeDto>(\"Number\")]", "", "")]
        [InlineData("[MapIgnore<NodeDto>(\"Nothing\")]", "", "DWARF095")]
        [InlineData("[MapProperty<Node, NodeDto>(\"Id\", \"Number\")]", "", "DWARF056")]
        [InlineData("[MapValue<NodeDto>(\"Number\", 3)]", "", "DWARF056")]
        [InlineData("[MapIgnore(\"Number\")]", "", "DWARF095")]
        [InlineData("[MapIgnore(\"Number\")]", "public partial NodeDto One(Node n);", "")]
        public void What_a_node_does_not_follow_is_reported(string onClass, string declared, string reported)
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(Graph + $$"""
                [DwarfMapper] {{onClass}} public partial class M { {{declared}} [FlattenGraph("Entry", "All")] public partial RootDto Map(Root r); }
                """, NullableContextOptions.Enable);

            Assert.Equal(reported, string.Join(" ", diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning).Select(d => d.Id)));
        }

        /// <summary>What leads to other nodes is set to null, which a list that is never null cannot take. Left out, it is no longer assigned.</summary>
        [Fact]
        public void The_generated_code_is_free_of_warnings_when_what_leads_on_is_left_out()
        {
            const string graph = Head + """
                public class Node { public int Id { get; set; } public List<Node> Others { get; set; } = new(); }
                public class NodeDto { public int Id { get; set; } public List<NodeDto> Others { get; set; } = new(); }
                public class Root { public Node Entry { get; set; } = new(); } public class RootDto { public List<NodeDto> All { get; set; } = new(); }
                [DwarfMapper] [MapIgnore<NodeDto>("Others")]
                """;

            Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(graph + Walk));
        }

        private static string[] Refused(string source)
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(source, NullableContextOptions.Enable);
            return [.. diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id + ": " + d.GetMessage(CultureInfo.InvariantCulture))];
        }

        private static string Run(string source)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.Empty(errors);
            return (string)assembly!.GetType("Demo.Probe")!.GetMethod("Run")!.Invoke(null, null)!;
        }
    }
}
