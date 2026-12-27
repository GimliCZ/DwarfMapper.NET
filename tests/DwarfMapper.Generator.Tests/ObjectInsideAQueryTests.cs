// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using DwarfMapper.Generator.Diagnostics;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     <b>An object inside a query is filled by the rules of the query's own</b> (round 37, item D). It had a matcher of its
    ///     own, a shorter one, and the two had drifted apart: the longer left a <c>required</c> member out of the initializer
    ///     when a constructor's parameter is spelled as it is. Where the two still differ on purpose, a row says how.
    /// </summary>
    public class ObjectInsideAQueryTests
    {
        private const string Head = """
                                    #nullable enable
                                    using DwarfMapper;
                                    using System;
                                    using System.Collections.Generic;
                                    using System.Linq;
                                    namespace Demo;
                                    public class Item { public int Id { get; set; } = 1; public int Number { get; set; } = 5; public List<Item2> More { get; set; } = [new()]; }
                                    public class Item2 { public int Id { get; set; } = 2; }
                                    public record Item2Dto(int Id);
                                    public class Box { public Item One { get; set; } = new(); }

                                    """;

        /// <summary>The query over the pair itself, and one over an object that holds it.</summary>
        private const string Itself = "public partial IQueryable<ItemDto> Project(IQueryable<Item> q);";
        private const string Inside = "public partial IQueryable<BoxDto> Project(IQueryable<Box> q);";
        private const string BoxDto = "public class BoxDto { public ItemDto One { get; set; } = null!; }\n";

        [Theory]
        [InlineData(Itself, "new M().Project(new[] { new Item() }.AsQueryable()).First()")]
        [InlineData(Inside, "new M().Project(new[] { new Box() }.AsQueryable()).First().One")]
        [InlineData("public partial ItemDto Map(Item i);", "new M().Map(new Item())")]
        public void A_required_member_is_set_beside_the_parameter_that_is_spelled_as_it_is(string declared, string mapped)
        {
            Assert.Equal("5", Run(BoxDto + $$"""
                public class ItemDto { public ItemDto(int Number) { this.Number = -Number; } public required int Number { get; set; } }
                [DwarfMapper] public partial class M { {{declared}} }
                public static class Probe { public static string Run() => {{mapped}}.Number.ToString(); }
                """));
        }

        /// <summary>
        ///     The whole of what is written for one: the constructor's call, the rest beside it, a list by its elements. Each level
        ///     has a parameter of its own.
        /// </summary>
        [Fact]
        public void An_object_inside_is_written_out_with_its_call_and_the_rest_beside_it()
        {
            var generated = GeneratorAssert.CompilesClean(Head + BoxDto + $$"""
                public record ItemDto(int Id, List<Item2Dto> More) { public int Number { get; set; } }
                [DwarfMapper] public partial class M { {{Inside}} }
                """);

            Assert.Contains("One = new global::Demo.ItemDto(__s.One.Id, " +
                            "global::System.Linq.Enumerable.ToList<global::Demo.Item2Dto>(global::System.Linq.Enumerable.Select<global::Demo.Item2, global::Demo.Item2Dto>(" +
                            "__s.One.More, __i1 => new global::Demo.Item2Dto(__i1.Id)))) " +
                            "{ Number = __s.One.Number },", generated, StringComparison.Ordinal);
        }

        /// <summary>A report names a member inside with the way to it and with its type. The directive that leaves it out names the member alone.</summary>
        [Theory]
        [InlineData(Itself, "'Absent'", "MapIgnore(\"Absent\")")]
        [InlineData(Inside, "'One.Absent' of 'ItemDto'", "MapIgnore<global::Demo.ItemDto>(\"Absent\")")]
        public void A_member_without_a_source_is_named_with_the_way_to_it(string declared, string named, string forTheFix)
        {
            var report = Assert.Single(Reports(BoxDto + $$"""
                public class ItemDto { public int Id { get; set; } public int Absent { get; set; } }
                [DwarfMapper] public partial class M { {{declared}} }
                """), d => d.Id == "DWARF001");

            Assert.StartsWith($"Destination member {named} has no matching source member", report.GetMessage(null), StringComparison.Ordinal);
            Assert.Equal("Absent", report.Properties.GetValueOrDefault(DiagnosticInfo.MemberPropertyKey));
            Assert.Equal("global::DwarfMapper." + forTheFix, report.Properties.GetValueOrDefault(DiagnosticInfo.LeaveOutWithPropertyKey));
        }

        [Fact]
        public void A_type_inside_that_nothing_can_be_set_of_is_refused_by_the_name_of_its_member()
        {
            var report = Assert.Single(Reports(BoxDto + $$"""
                public class ItemDto { }
                [DwarfMapper] public partial class M { {{Inside}} }
                """), d => d.Severity == DiagnosticSeverity.Error);

            Assert.Equal("Projection member 'One' cannot be translated to SQL: nested type 'global::Demo.ItemDto' has no writable members and no usable constructor.",
                report.GetMessage(null));
        }

        /// <summary>
        ///     Under <c>AutoMatchMembers = false</c> an object inside is matched by name in neither, and what the class says of its pair
        ///     is said for both.
        /// </summary>
        [Fact]
        public void An_object_inside_is_matched_by_name_where_the_map_matches_it()
        {
            static string Explicit(string ofThePair) => BoxDto + $$"""
                public class ItemDto { public int Number { get; set; } }
                [DwarfMapper(AutoMatchMembers = false)] {{ofThePair}} public partial class M
                {
                    [MapProperty("One", "One")] public partial BoxDto Map(Box b);
                    [MapProperty("One", "One")] {{Inside}}
                }
                public static class Probe
                {
                    public static string Run() => $"map {new M().Map(new Box()).One.Number} query {new M().Project(new[] { new Box() }.AsQueryable()).First().One.Number}";
                }
                """;

            Assert.Equal(["'Number' of 'ItemDto'", "'One.Number' of 'ItemDto'"],
                Reports(Explicit("")).Where(d => d.Id == "DWARF072").Select(d => d.GetMessage(null).Split(" has a same-named")[0].Replace("Destination member ", "", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
            Assert.Equal("map 5 query 5", Run(Explicit("[MapProperty<Item, ItemDto>(\"Number\", \"Number\")]")));
        }

        /// <summary>What is wrong inside is said, and nothing more about the object it is wrong in.</summary>
        [Fact]
        public void An_object_that_cannot_be_filled_is_not_judged_further()
        {
            var report = Assert.Single(Reports($$"""
                public class Hall { public Item? One { get; set; } }
                public struct ItemDto { public int Absent { get; set; } }
                public class HallDto { public ItemDto One { get; set; } }
                [DwarfMapper] public partial class M { public partial IQueryable<HallDto> Project(IQueryable<Hall> q); }
                """), d => d.Severity == DiagnosticSeverity.Error);

            Assert.Equal("DWARF001", report.Id);
        }

        /// <summary>A refusal is the method's it was made for. The query after it has every member, also two of one type.</summary>
        [Fact]
        public void A_refused_map_takes_nothing_from_the_query_beside_it()
        {
            var (diagnostics, generated) = GeneratorTestHarness.Run(Head + """
                public class ItemDto { public int Id { get; set; } public int Number { get; set; } }
                public class Pair { public Item One { get; set; } = new(); public Item Two { get; set; } = new(); }
                public class PairDto { public ItemDto One { get; set; } = null!; public ItemDto Two { get; set; } = null!; }
                public class Other { public int Absent { get; set; } }
                [DwarfMapper] public partial class M { public partial Other Map(Item i); public partial IQueryable<PairDto> Project(IQueryable<Pair> q); }
                """);

            Assert.Equal(["DWARF001", "DWARF097"], diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal));
            foreach (var member in new[] { "One", "Two" })
            {
                Assert.Contains($"{member} = new global::Demo.ItemDto {{ Id = __s.{member}.Id, Number = __s.{member}.Number }},", generated, StringComparison.Ordinal);
            }
        }

        /// <summary>Types that lead back to themselves: what they are, the query, the member that leads back and to what.</summary>
        private static readonly Dictionary<string, (string Types, string Query, string Member, string Back)> Rounds = new(StringComparer.Ordinal)
        {
            ["a node that holds one"] = ("public class Node { public int Id { get; set; } public Node? Next { get; set; } } public class NodeDto { public int Id { get; set; } public NodeDto? Next { get; set; } }",
                "IQueryable<NodeDto> Project(IQueryable<Node> q)", "Next", "NodeDto"),
            ["a node that holds a list of them"] = ("public class Node { public List<Node> Kids { get; set; } = []; } public class NodeDto { public List<NodeDto> Kids { get; set; } = []; }",
                "IQueryable<NodeDto> Project(IQueryable<Node> q)", "Kids", "NodeDto"),
            ["a record that takes one"] = ("public record Node(int Id, Node? Next); public record NodeDto(int Id, NodeDto? Next);",
                "IQueryable<NodeDto> Project(IQueryable<Node> q)", "Next", "NodeDto"),
            ["two that hold each other"] = ("public class Order { public Buyer By { get; set; } = null!; } public class Buyer { public List<Order> Orders { get; set; } = []; } " +
                                            "public class OrderDto { public BuyerDto By { get; set; } = null!; } public class BuyerDto { public List<OrderDto> Orders { get; set; } = []; }",
                "IQueryable<OrderDto> Project(IQueryable<Order> q)", "By.Orders", "OrderDto"),
            ["a node inside another object"] = ("public class Node { public Node? Next { get; set; } } public class NodeDto { public NodeDto? Next { get; set; } } " +
                                                "public class Tree { public Node Root { get; set; } = new(); } public class TreeDto { public NodeDto Root { get; set; } = null!; }",
                "IQueryable<TreeDto> Project(IQueryable<Tree> q)", "Root.Next", "NodeDto"),
            ["a node that need not be there"] = ("public struct Node { public List<Node> Kids { get; set; } } public struct NodeDto { public List<NodeDto> Kids { get; set; } }",
                "IQueryable<NodeDto?> Project(IQueryable<Node?> q)", "Kids", "NodeDto"),
        };

        public static TheoryData<string> Shapes()
        {
            var rows = new TheoryData<string>();
            foreach (var shape in Rounds.Keys)
                rows.Add(shape);

            return rows;
        }

        /// <summary>
        ///     A query is written out in full, so one that comes back to a type it is building has no end. It went on for 32 levels
        ///     and named the member by all of them. A type that leads back in <b>two</b> members made it twice the work at every
        ///     level: the generator never ended, and took memory for as long as it was left to. No row has one: on code that lost
        ///     the rule it would take the test run with it.
        /// </summary>
        [Theory]
        [MemberData(nameof(Shapes))]
        public void A_query_over_a_type_that_leads_back_to_itself_is_refused_where_it_does(string shape)
        {
            ArgumentNullException.ThrowIfNull(shape);
            var (types, query, member, back) = Rounds[shape];

            var report = Assert.Single(Reports($"{types}\n[DwarfMapper] public partial class M {{ public partial {query}; }}"), d => d.Severity == DiagnosticSeverity.Error);
            Assert.Equal($"Projection member '{member}' cannot be translated to SQL: it leads back to '{back}', which is being built already, and a query is " +
                         "written out in full, so this one would have no end; leave the member out with [MapIgnore], or map at runtime.", report.GetMessage(null));
        }

        /// <summary>One side alone may come back: where the other goes on to a type of its own, or takes the object as it is, there is an end.</summary>
        [Theory]
        [InlineData("public class Node { public int Id { get; set; } = 1; public Node? Next { get; set; } }",
            "public class NodeDto { public int Id { get; set; } public LastDto? Next { get; set; } } public class LastDto { public int Id { get; set; } }",
            "new() { Next = new() { Id = 2, Next = new() } }")]
        [InlineData("public class Node { public int Id { get; set; } = 1; public Last Next { get; set; } = new(); } public class Last { public int Id { get; set; } = 2; public NodeDto? Next { get; set; } }",
            "public class NodeDto { public int Id { get; set; } public NodeDto? Next { get; set; } }",
            "new() { Next = new() }")]
        public void A_chain_that_ends_on_one_side_is_written_out(string from, string to, string node)
        {
            Assert.Equal("1 2", Run($$"""
                {{from}} {{to}}
                [DwarfMapper] public partial class M { public partial IQueryable<NodeDto> Project(IQueryable<Node> q); }
                public static class Probe
                {
                    public static string Run() { var first = new M().Project(new Node[] { {{node}} }.AsQueryable()).First(); return $"{first.Id} {first.Next!.Id}"; }
                }
                """));
        }

        /// <summary>
        ///     What is wrong with a type is said at the first member that holds it. The query is refused by then, and is not worked
        ///     out again for every other way there is to it: over eight types that each hold the next one twice, there are 256.
        /// </summary>
        [Fact]
        public void A_type_is_judged_once_in_a_query_that_is_refused()
        {
            var types = string.Concat(Enumerable.Range(0, 8).Select(i =>
                $"public class T{i} {{ public T{i + 1} A {{ get; set; }} = null!; public T{i + 1} B {{ get; set; }} = null!; }} " +
                $"public class D{i} {{ public D{i + 1} A {{ get; set; }} = null!; public D{i + 1} B {{ get; set; }} = null!; }}\n"));

            var report = Assert.Single(Reports(types + """
                public class T8 { public int Id { get; set; } } public class D8 { public int Absent { get; set; } }
                [DwarfMapper] public partial class M { public partial IQueryable<D0> Project(IQueryable<T0> q); }
                """), d => d.Severity == DiagnosticSeverity.Error);

            Assert.StartsWith("Destination member 'A.A.A.A.A.A.A.A.Absent' of 'D8' has no matching source member", report.GetMessage(null), StringComparison.Ordinal);
        }

        /// <summary>Objects are written out up to 32 inside one another, and no further.</summary>
        [Theory]
        [InlineData(32, "")]
        [InlineData(33, "projection nesting depth exceeded 32; split into a runtime mapper.")]
        public void Objects_are_written_out_up_to_a_depth(int depth, string refused)
        {
            var types = string.Concat(Enumerable.Range(0, depth).Select(i => $"public class T{i} {{ public T{i + 1} In {{ get; set; }} = null!; }} public class D{i} {{ public D{i + 1} In {{ get; set; }} = null!; }}\n"));
            var errors = Reports(types + $$"""
                public class T{{depth}} { public int Id { get; set; } } public class D{{depth}} { public int Id { get; set; } }
                [DwarfMapper] public partial class M { public partial IQueryable<D0> Project(IQueryable<T0> q); }
                """).Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.GetMessage(null).Split(": ").Last());

            Assert.Equal((depth, refused), (depth, string.Join("; ", errors)));
        }

        /// <summary>A struct that may be missing becomes an object that may be: the null beside it needs no type named.</summary>
        [Fact]
        public void An_optional_struct_becomes_an_object_or_none()
        {
            Assert.Contains("One = __s.One.HasValue ? new global::Demo.SpotDto { X = __s.One.Value.X } : null,", GeneratorAssert.CompilesClean(Head + """
                public struct Spot { public int X { get; set; } } public class SpotDto { public int X { get; set; } }
                public class Row { public Spot? One { get; set; } } public class RowDto { public SpotDto? One { get; set; } }
                [DwarfMapper] public partial class M { public partial IQueryable<RowDto> Project(IQueryable<Row> q); }
                """), StringComparison.Ordinal);
        }

        /// <summary>A type that grows as it goes comes back to nothing, and still has no end. The depth is what stops it.</summary>
        [Fact]
        public void A_query_over_a_type_that_grows_without_end_is_refused_by_its_depth()
        {
            var report = Assert.Single(Reports("""
                public class Node<T> { public Node<List<T>>? Next { get; set; } } public class NodeDto<T> { public NodeDto<List<T>>? Next { get; set; } }
                [DwarfMapper] public partial class M { public partial IQueryable<NodeDto<int>> Project(IQueryable<Node<int>> q); }
                """), d => d.Severity == DiagnosticSeverity.Error);

            Assert.EndsWith(".Next' cannot be translated to SQL: projection nesting depth exceeded 32; split into a runtime mapper.", report.GetMessage(null), StringComparison.Ordinal);
        }

        private static Diagnostic[] Reports(string source)
        {
            return [.. GeneratorTestHarness.Run(Head + source).Diagnostics];
        }

        private static string Run(string source)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(Head + source);
            Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.Empty(errors);
            return (string)assembly!.GetType("Demo.Probe")!.GetMethod("Run")!.Invoke(null, null)!;
        }
    }
}
