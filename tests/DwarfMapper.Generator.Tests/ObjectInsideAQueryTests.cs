// SPDX-License-Identifier: GPL-2.0-only

using System;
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

        /// <summary>A report names a member inside with the way to it. No code fix can write that name, so none is offered.</summary>
        [Theory]
        [InlineData(Itself, "Absent", "Absent")]
        [InlineData(Inside, "One.Absent", null)]
        public void A_member_without_a_source_is_named_with_the_way_to_it(string declared, string named, string? forTheFix)
        {
            var report = Assert.Single(Reports(BoxDto + $$"""
                public class ItemDto { public int Id { get; set; } public int Absent { get; set; } }
                [DwarfMapper] public partial class M { {{declared}} }
                """), d => d.Id == "DWARF001");

            Assert.StartsWith($"Destination member '{named}' has no matching source member", report.GetMessage(null), StringComparison.Ordinal);
            Assert.Equal(forTheFix, report.Properties.GetValueOrDefault(DiagnosticInfo.MemberPropertyKey));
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
        ///     <c>AutoMatchMembers = false</c> is about the pair a method is declared for. Whatever it means for an object inside, it
        ///     means the same in a query as in a map.
        /// </summary>
        [Fact]
        public void An_object_inside_is_matched_by_name_where_the_map_matches_it()
        {
            Assert.Equal("map 5 query 5", Run(BoxDto + $$"""
                public class ItemDto { public int Number { get; set; } }
                [DwarfMapper(AutoMatchMembers = false)] public partial class M
                {
                    [MapProperty("One", "One")] public partial BoxDto Map(Box b);
                    [MapProperty("One", "One")] {{Inside}}
                }
                public static class Probe
                {
                    public static string Run() => $"map {new M().Map(new Box()).One.Number} query {new M().Project(new[] { new Box() }.AsQueryable()).First().One.Number}";
                }
                """));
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

        /// <summary>A refusal is the method's it was made for. The query after it has every member.</summary>
        [Fact]
        public void A_refused_map_takes_nothing_from_the_query_beside_it()
        {
            var (diagnostics, generated) = GeneratorTestHarness.Run(Head + BoxDto + $$"""
                public class ItemDto { public int Id { get; set; } public int Number { get; set; } }
                public class Other { public int Absent { get; set; } }
                [DwarfMapper] public partial class M { public partial Other Map(Item i); {{Inside}} }
                """);

            Assert.Equal(["DWARF001", "DWARF097"], diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal));
            Assert.Contains("One = new global::Demo.ItemDto { Id = __s.One.Id, Number = __s.One.Number },", generated, StringComparison.Ordinal);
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
