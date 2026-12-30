// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     <b>What a mapper says about a pair of types holds in a query as well, or the query is refused</b> (round 37, item D).
    ///     A query read what stands on its own method and nothing else: what the class says of its pair was reported as matching no
    ///     pair, and an object inside it was mapped by its names alone, whatever its own map or the class says.
    ///     <para>
    ///         That a query follows what it can is a row of <see cref="DirectivesOfAPairTests" />. Here is what it cannot follow,
    ///         whose word holds where several speak, and how a report names what it is about.
    ///     </para>
    /// </summary>
    public class DirectivesInAQueryTests
    {
        private const string Usings = """
                                      #nullable enable
                                      using DwarfMapper;
                                      using System;
                                      using System.Collections.Generic;
                                      using System.Linq;
                                      namespace Demo;

                                      """;

        private const string Boxed = """
                                     public class Box { public Item One { get; set; } = new(); }
                                     public class BoxDto { public ItemDto One { get; set; } = null!; }

                                     """;

        private const string Head = Usings + Boxed + """
                                                     public class Part { public int Code { get; set; } = 9; }
                                                     public class Item { public int Id { get; set; } = 1; public int Number { get; set; } = 5; public int Other { get; set; } = 7; public string? Text { get; set; } public Part Inner => new(); }
                                                     public class ItemDto { public int Id { get; set; } public int Number { get; set; } public string? Text { get; set; } }

                                                     """;

        private const string Paired = """
                                      public class Pair { public Item One { get; set; } = new(); public Item Two { get; set; } = new(); }
                                      public class PairDto { public ItemDto One { get; set; } = null!; public ItemDto Two { get; set; } = null!; }

                                      """;

        /// <summary>The query over the object that holds the pair, over one that holds it twice, the pair's own, and the pair's map.</summary>
        private const string Boxes = " public partial IQueryable<BoxDto> Project(IQueryable<Box> q); ";
        private const string Pairs = " public partial IQueryable<PairDto> Project(IQueryable<Pair> q); ";
        private const string Items = " public partial IQueryable<ItemDto> Items(IQueryable<Item> q); ";
        private const string Map = " public partial ItemDto Map(Item i); ";

        private const string ByHand = " private static int Twice(int n) => 2 * n; private static bool Never(Item i) => false; private static int Give() => 4; ";

        /// <summary>What a map does and an expression tree has no way to say.</summary>
        private static readonly Dictionary<string, (string Kind, string Arguments, string Member, string Reason)> Untranslatable = new(StringComparer.Ordinal)
        {
            ["converted"] = ("MapProperty", "\"Number\", \"Number\", Use = \"Twice\"", "Number",
                "custom converter (Use=) is not translatable in projection; remove Use= or map at runtime"),
            ["guarded"] = ("MapProperty", "\"Number\", \"Number\", When = \"Never\"", "Number",
                "When= is not translatable in projection (the predicate cannot run inside an expression tree, so the member would always be assigned); remove it or map this member at runtime"),
            ["replaced where it is null"] = ("MapProperty", "\"Text\", \"Text\", NullSubstitute = \"none\"", "Text",
                "NullSubstitute is not translatable in projection (the substitution would be silently dropped and a null stored instead); remove it or map this member at runtime"),
            ["given by a method"] = ("MapValue", "\"Number\", Use = \"Give\"", "Number",
                "[MapValue(Use = ...)] is not translatable in projection (a query provider cannot call a method inside an expression tree); assign a constant instead, or map this member at runtime"),
        };

        private const string OwnPair = "the class, of the query's own pair";
        private const string TheClass = "the class";
        private const string TheMap = "the pair's map";
        private const string TheQuery = "the pair's query";
        private const string TheMapBesideAQuery = "the pair's map, beside a query that says nothing of the member";
        private const string TheQueryBesideAMap = "the pair's query, beside a map";

        public static TheoryData<string, string> Refusals()
        {
            var rows = new TheoryData<string, string>();
            foreach (var directive in Untranslatable.Keys)
                foreach (var saidBy in new[] { OwnPair, TheClass, TheMap, TheQuery, TheMapBesideAQuery, TheQueryBesideAMap })
                    rows.Add(directive, saidBy);

            return rows;
        }

        /// <summary>The query is refused by the name of the member, and the mapper's maps are none the worse for it.</summary>
        [Theory]
        [MemberData(nameof(Refusals))]
        public void What_a_query_cannot_do_for_a_member_is_refused(string directive, string saidBy)
        {
            ArgumentNullException.ThrowIfNull(directive);
            var (kind, arguments, member, reason) = Untranslatable[directive];
            var ofThePair = $"[{kind}<{(kind == "MapValue" ? "ItemDto" : "Item, ItemDto")}>({arguments})]";
            var (onClass, declared) = saidBy switch
            {
                OwnPair => (ofThePair, Items),
                TheClass => (ofThePair, Boxes),
                TheMap => ("", $"[{kind}({arguments})]" + Map + Boxes),
                TheMapBesideAQuery => ("", $"[{kind}({arguments})]" + Map + "[MapIgnore(\"Id\")]" + Items + Boxes),
                TheQueryBesideAMap => ("", Map + $"[{kind}({arguments})]" + Items + Boxes),
                _ => ("", $"[{kind}({arguments})]" + Items + Boxes)
            };

            var (diagnostics, generated) = GeneratorTestHarness.Run(Head + $"[DwarfMapper] {onClass} public partial class M {{ {declared} public partial BoxDto MapBox(Box b); {ByHand} }}");

            // Where a query says so itself, it is the one to change.
            var elsewhere = $", or write a [{kind}] for the member on a query for its pair, which goes before what a map or the class says";
            string Refused(string path, string why) => $"Projection member '{path}{member}' cannot be translated to SQL: {reason}{why}.";
            string[] expected = saidBy switch
            {
                OwnPair => [Refused("", elsewhere)],
                TheQuery or TheQueryBesideAMap => [Refused("", ""), Refused("One.", "")],
                _ => [Refused("One.", elsewhere)]
            };
            Assert.Equal(expected, diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.GetMessage(null)));
            Assert.DoesNotContain(diagnostics, d => d.Id == "DWARF056");
            Assert.Contains("BoxDto MapBox(", generated, StringComparison.Ordinal);
            Assert.DoesNotContain(" Project(", generated, StringComparison.Ordinal);
        }

        /// <summary>The way out the report names: what a query for the pair says of a member goes before the map and the class.</summary>
        [Theory]
        [InlineData("[MapProperty<Item, ItemDto>(\"Number\", \"Number\", Use = \"Twice\")]", "", "[MapProperty(\"Number\", \"Number\")]", "5 10")]
        [InlineData("", "[MapProperty(\"Number\", \"Number\", Use = \"Twice\")]", "[MapProperty(\"Number\", \"Number\")]", "5 10")]
        [InlineData("[MapValue<ItemDto>(\"Number\", Use = \"Give\")]", "", "[MapValue(\"Number\", 3)]", "3 4")]
        [InlineData("[MapNullSkip<Item, ItemDto>]", "", "[MapNullSkip(false)]", "5 5")]
        [InlineData("", "[MapNullSkip]", "[MapNullSkip(false)]", "5 5")]
        [InlineData("", "[MapValue(\"Number\", Use = \"Give\")]", "[MapProperty(\"Number\", \"Number\")]", "5 4")]
        // The guard goes with the directive it stands in.
        [InlineData("", "[MapProperty(\"Number\", \"Number\", When = \"Never\")]", "[MapProperty(\"Number\", \"Number\")]", "5 0")]
        public void A_query_for_the_pair_says_what_holds_in_a_query(string ofTheClass, string ofTheMap, string ofTheQuery, string expected)
        {
            Assert.Equal(expected, Run(ofTheClass, ofTheMap + Map + ofTheQuery + Items));
        }

        /// <summary>
        ///     An object inside a query goes by what the pair's query says of a member, else by what the pair's map says of it. Member by
        ///     member: a query that says how one is filled has not said that another, which the map leaves out, is to be filled.
        /// </summary>
        [Theory]
        [InlineData("[MapIgnore(\"Number\")]" + Map + "[MapProperty(\"Other\", \"Number\")]" + Items, 7)]
        [InlineData("[MapIgnore(\"Number\")]" + Map + "[MapValue(\"Number\", 3)]" + Items, 3)]
        [InlineData("[MapProperty(\"Other\", \"Number\")]" + Map + "[MapIgnore(\"Number\")]" + Items, 0)]
        [InlineData("[MapValue(\"Number\", 3)]" + Map + "[MapIgnore(\"Number\")]" + Items, 0)]
        [InlineData("[MapIgnore(\"Number\")]" + Map + "[MapProperty(\"Other\", \"Id\")]" + Items, 0)]
        [InlineData("[MapIgnore(\"Number\")]" + Map + "[MapValue(\"Id\", 3)]" + Items, 0)]
        [InlineData("[MapIgnore(\"Number\")]" + Map + "[MapIgnore(\"Id\")]" + Items, 0)]
        [InlineData("[MapIgnore(\"Number\")]" + Map + "[MapNullSkip(false)]" + Items, 0)]
        [InlineData("[MapProperty(\"Other\", \"Number\")]" + Map + "[MapIgnore(\"Id\")]" + Items, 7)]
        [InlineData("[MapValue(\"Number\", 3)]" + Map + "[MapIgnore(\"Id\")]" + Items, 3)]
        // Neither that nor the option of a query says anything of a member.
        [InlineData("[MapIgnore(\"Number\")]" + Map + "[MapIgnoreSource(\"Other\")]" + Items, 0)]
        [InlineData("[MapIgnore(\"Number\")]" + Map + "[AutoNest(false)]" + Items, 0)]
        // A rename that a [ReverseMap] brings is the map's.
        [InlineData("[ReverseMap] [MapProperty(\"Number\", \"Other\")] [MapIgnore(\"Number\")] public partial Item Back(ItemDto d);" + Map, 7)]
        // Two that say the same, in whatever order.
        [InlineData("[MapIgnore(\"Number\")] [MapProperty(\"Other\", \"Id\")]" + Items + "[MapProperty(\"Other\", \"Id\")] [MapIgnore(\"Number\")] public partial IQueryable<ItemDto> Again(IQueryable<Item> q);", 0)]
        [InlineData("[MapIgnore(\"Number\")]" + Map + "[MapIgnore(\"Number\")] [MapIgnoreSource(\"Other\")] public partial ItemDto Again(Item i);", 0)]
        // None of these is the pair's map.
        [InlineData("[MapIgnore(\"Number\")] public partial ItemDto With(Item i, int id);", 5)]
        [InlineData("[MapIgnore(\"Number\")] public partial void Put(Item i, ItemDto into);", 5)]
        [InlineData("[MapIgnore(\"Number\")] public partial ItemDto Special(Item i); public class Crate { public Item One { get; set; } = new(); } " +
                    "[MapProperty(\"One\", \"One\", Use = \"Special\")] public partial BoxDto Unpack(Crate c);", 5)]
        // And none of these its query.
        [InlineData("public class Thing { public int Id { get; set; } public int Number { get; set; } public string? Text { get; set; } } [MapIgnore(\"Number\")] public partial IQueryable<ItemDto> Things(IQueryable<Thing> q);", 5)]
        [InlineData("public class Short { public int Id { get; set; } public int Number { get; set; } } [MapIgnore(\"Number\")] public partial IQueryable<Short> Shorts(IQueryable<Item> q);", 5)]
        [InlineData("[MapIgnore(\"Number\")] public IQueryable<ItemDto> Own(IQueryable<Item> q) => q.Select(i => new ItemDto());", 5)]
        public void An_object_inside_goes_by_the_query_of_its_pair_then_by_its_map(string declared, int expected)
        {
            Assert.Equal(expected.ToString(System.Globalization.CultureInfo.InvariantCulture), Run("", declared, false));
        }

        /// <summary>
        ///     Where the pair's query flattens an object, that is where its members without a source of their own come from. What the map
        ///     flattens for them is no second candidate. A member the map leaves out by its name, the query has not named.
        /// </summary>
        [Theory]
        [InlineData("[Flatten(\"A\")]", "[Flatten(\"B\")]", "1 2 2")]
        [InlineData("[Flatten(\"A\")]", "[Flatten(\"A\")]", "1 1 1")]
        [InlineData("[MapIgnore(\"Code\")]", "[Flatten(\"B\")]", "0 2 0")]
        [InlineData("[Flatten(\"A\")]", "[MapProperty(\"B.Code\", \"Code\")]", "1 2 2")]
        public void An_object_that_a_query_flattens_goes_before_one_that_a_map_does(string ofTheMap, string ofTheQuery, string expected)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(Flattened + $$"""
                [DwarfMapper] public partial class M { {{ofTheMap}} {{Map}} {{ofTheQuery}} {{Items}} {{Boxes}} }
                public static class Probe
                {
                    public static string Run() => new M().Map(new Item()).Code + " " + new M().Items(new[] { new Item() }.AsQueryable()).First().Code + " " + new M().Project(new[] { new Box() }.AsQueryable()).First().One.Code;
                }
                """);

            Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.Empty(errors);
            Assert.Equal(expected, assembly!.GetType("Demo.Probe")!.GetMethod("Run")!.Invoke(null, null));
        }

        /// <summary>Where the query flattens nothing, the map's word holds. That the query itself lacks the member is said of the query.</summary>
        [Fact]
        public void An_object_that_only_the_map_flattens_is_flattened_inside_a_query()
        {
            var (diagnostics, generated) = GeneratorTestHarness.Run(Flattened + $"[DwarfMapper] public partial class M {{ [Flatten(\"A\")] {Map} {Items} {Boxes} }}");

            Assert.StartsWith("Destination member 'Code' has no matching source member", Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error).GetMessage(null), StringComparison.Ordinal);
            Assert.Contains(" Project(", generated, StringComparison.Ordinal);
            Assert.DoesNotContain(" Items(", generated, StringComparison.Ordinal);
        }

        private const string Flattened = Usings + Boxed + """
                                                          public class Part { public int Code { get; set; } }
                                                          public class Item { public int Id { get; set; } public Part A { get; set; } = new() { Code = 1 }; public Part B { get; set; } = new() { Code = 2 }; }
                                                          public class ItemDto { public int Id { get; set; } public int Code { get; set; } }

                                                          """;

        /// <summary>A constant in the place of a source is no oversight where the source is passed over on purpose, whichever of the two says so.</summary>
        [Theory]
        [InlineData("[MapValue(\"Number\", 3)]" + Map + "[MapIgnore(\"Id\")]" + Items, 2)]
        [InlineData("[MapValue(\"Number\", 3)] [MapIgnoreSource(\"Number\")]" + Map + "[MapIgnore(\"Id\")]" + Items, 0)]
        [InlineData(Map + "[MapValue(\"Number\", 3)]" + Items, 2)]
        [InlineData(Map + "[MapValue(\"Number\", 3)] [MapIgnoreSource(\"Number\")]" + Items, 0)]
        public void A_source_that_is_passed_over_on_purpose_is_not_reported(string declared, int reported)
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(Head + $"[DwarfMapper] public partial class M {{ {declared} {Boxes} }}");

            Assert.Equal(reported, diagnostics.Count(d => d.Id == "DWARF064"));
        }

        /// <summary>A query takes the objects of one type and nothing else, and gives those of another. What only looks like one speaks for no pair.</summary>
        [Theory]
        [InlineData("public partial IQueryable<ItemDto> With(IQueryable<Item> q, int id);", "DWARF026")]
        [InlineData("public partial IQueryable<ItemDto> Of(List<Item> items);", "DWARF026")]
        [InlineData("public partial List<ItemDto> Read(IQueryable<Item> q);", "")]
        public void A_method_that_only_looks_like_a_query_is_none(string declared, string refused)
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(Head + $"[DwarfMapper] public partial class M {{ [MapIgnore(\"Number\")] {declared} {Items} {Boxes} }}");

            Assert.Equal(refused, string.Join(" ", diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id)));
        }

        /// <summary>Of two that say different things neither is the pair's, and to take the first would be to drop what the other says.</summary>
        [Theory]
        [InlineData("[MapIgnore(\"Number\")]" + Items + " public partial IQueryable<ItemDto> Again(IQueryable<Item> q);",
            "projected by 'Items' and 'Again', which say different things about its members; give them the same directives, or move one to another mapper")]
        [InlineData("[MapIgnore(\"Number\")]" + Map + " public partial ItemDto Again(Item i);",
            "mapped by 'Map' and 'Again', which say different things about its members; give them the same directives, or move one to another mapper")]
        [InlineData("[MapNullSkip]" + Map + " public partial ItemDto Again(Item i);",
            "mapped by 'Map' and 'Again', which say different things about its members; give them the same directives, or move one to another mapper")]
        [InlineData("[MapValue(\"Number\", 3)]" + Map + " [MapValue(\"Number\", 4)] public partial ItemDto Again(Item i);",
            "mapped by 'Map' and 'Again', which say different things about its members; give them the same directives, or move one to another mapper")]
        [InlineData("[MapProperty(\"Other\", \"Number\")]" + Map + " public partial ItemDto Again(Item i);",
            "mapped by 'Map' and 'Again', which say different things about its members; give them the same directives, or move one to another mapper")]
        [InlineData("[Flatten(\"Inner\")]" + Map + " public partial ItemDto Again(Item i);",
            "mapped by 'Map' and 'Again', which say different things about its members; give them the same directives, or move one to another mapper")]
        // Three, of which the first two agree; and a query says nothing of what the two leave open.
        [InlineData("[MapIgnore(\"Number\")]" + Map + "[MapIgnore(\"Number\")] public partial ItemDto Again(Item i); public partial ItemDto Third(Item i); [MapProperty(\"Other\", \"Id\")]" + Items,
            "mapped by 'Map' and 'Third', which say different things about its members; give them the same directives, or move one to another mapper")]
        public void Two_that_say_different_things_of_the_pair_are_refused(string declared, string why)
        {
            // Said where the pair is met first, and once.
            var (diagnostics, _) = GeneratorTestHarness.Run(Head + Paired + $"[DwarfMapper] public partial class M {{ {declared} {Pairs} }}");

            Assert.Equal($"Projection member 'One' cannot be translated to SQL: 'Item' to 'ItemDto' is {why}.",
                Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error).GetMessage(null));
        }

        /// <summary>
        ///     What a map follows and a query cannot is the query's to refuse. Each of these was called a mistake in the directive, an
        ///     error for the whole mapper: a name that does not exist, though the map beside it is given the value.
        /// </summary>
        [Theory]
        [InlineData("[MapProperty(\"Number\", \"Inner.Code\")]", "public class ItemDto { public Part Inner { get; set; } = new(); }", "Inner.Code",
            "a [MapProperty] into an object inside the destination is not supported in projection; map 'Inner' as a whole, or map this member at runtime")]
        [InlineData("[MapProperty(\"Hidden\", \"Number\")]", "public class ItemDto { public int Number { get; set; } }", "Number",
            "the source member 'Hidden' is non-public and AllowNonPublic is not honoured by projection (an expression tree is built from the public surface); map this member at runtime, or make the source member public")]
        [InlineData("[MapProperty(\"Kept.Code\", \"Number\")]", "public class ItemDto { public int Number { get; set; } }", "Number",
            "the source member 'Kept.Code' is non-public and AllowNonPublic is not honoured by projection (an expression tree is built from the public surface); map this member at runtime, or make the source member public")]
        [InlineData("[MapProperty(\"Number\", \"Secluded\")]", "public class ItemDto { public int Number { get; set; } internal int Secluded { get; set; } }", "Secluded",
            "it is non-public and AllowNonPublic is not honoured by projection (an expression tree is built from the public surface); map this member at runtime, or make it public")]
        [InlineData("[MapValue(\"Secluded\", 3)]", "public class ItemDto { public int Number { get; set; } internal int Secluded { get; set; } }", "Secluded",
            "it is non-public and AllowNonPublic is not honoured by projection (an expression tree is built from the public surface); map this member at runtime, or make it public")]
        [InlineData("[Flatten(\"Kept\")]", "public class ItemDto { public int Code { get; set; } }", "Code",
            "the matching source member is non-public and AllowNonPublic is not honoured by projection (an expression tree is built from the public surface); map this member at runtime, or make the source member public")]
        public void What_only_a_map_can_follow_is_refused_for_the_query(string directive, string itemDto, string member, string reason)
        {
            ArgumentNullException.ThrowIfNull(reason);
            var types = Usings + Boxed + $$"""
                public class Part { public int Code { get; set; } }
                public class Item { public int Number { get; set; } = 5; internal int Hidden { get; set; } = 7; internal Part Kept { get; set; } = new(); }
                {{itemDto}}

                """;

            // Another source is a way out that a query for the pair can take. What none can set, it can only leave out.
            var elsewhere = reason.StartsWith("the source member", StringComparison.Ordinal)
                ? ", or write a [MapProperty] for the member on a query for its pair, which goes before what a map or the class says"
                : "";
            foreach (var (declared, refused) in new[]
                     {
                         (directive + Items, $"Projection member '{member}' cannot be translated to SQL: {reason}."),
                         (directive + Map + Boxes, $"Projection member 'One.{member}' cannot be translated to SQL: {reason}{elsewhere}.")
                     })
            {
                var (diagnostics, generated) = GeneratorTestHarness.Run(types + $"[DwarfMapper(AllowNonPublic = true)] public partial class M {{ {declared} [MapIgnore(\"One\")] public partial BoxDto MapBox(Box b); }}");

                Assert.Equal(refused, Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error).GetMessage(null));
                Assert.Contains("BoxDto MapBox(", generated, StringComparison.Ordinal);
            }
        }

        /// <summary>And a query for the pair can say otherwise, also of the whole object that a path leads into. The map stays as it is.</summary>
        [Theory]
        [InlineData("[MapProperty(\"Number\", \"Inner.Code\")]", "public Part Inner { get; set; } = new(); public int Read => Inner.Code;", "[MapIgnore(\"Inner\")]", "5 9")]
        [InlineData("[MapProperty(\"Hidden\", \"Read\")]", "public int Read { get; set; }", "[MapProperty(\"Number\", \"Read\")]", "7 5")]
        [InlineData("[MapProperty(\"Kept.Code\", \"Read\")]", "public int Read { get; set; }", "[MapValue(\"Read\", 4)]", "9 4")]
        [InlineData("[MapProperty(\"Number\", \"Secluded\")]", "public int Number { get; set; } internal int Secluded { get; set; } public int Read => Secluded;", "[MapIgnore(\"Secluded\")]", "5 0")]
        [InlineData("[MapValue(\"Secluded\", 3)]", "public int Number { get; set; } internal int Secluded { get; set; } public int Read => Secluded;", "[MapIgnore(\"Secluded\")]", "3 0")]
        [InlineData("[Flatten(\"Kept\")]", "public int Code { get; set; } public int Read => Code;", "[MapProperty(\"Number\", \"Code\")]", "9 5")]
        public void What_only_a_map_can_follow_can_be_said_otherwise_on_a_query(string ofTheMap, string itemDto, string ofTheQuery, string expected)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(Usings + Boxed + $$"""
                public class Part { public int Code { get; set; } = 9; }
                public class Item { public int Number { get; set; } = 5; internal int Hidden { get; set; } = 7; internal Part Kept { get; set; } = new(); }
                public class ItemDto { {{itemDto}} }
                [DwarfMapper(AllowNonPublic = true)] public partial class M { {{ofTheMap}} {{Map}} {{ofTheQuery}} {{Items}} {{Boxes}} public partial BoxDto MapBox(Box b); }
                public static class Probe { public static string Run() => new M().MapBox(new Box()).One.Read + " " + new M().Project(new[] { new Box() }.AsQueryable()).First().One.Read; }
                """);

            Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.Empty(errors);
            Assert.Equal(expected, assembly!.GetType("Demo.Probe")!.GetMethod("Run")!.Invoke(null, null));
        }

        /// <summary>Without the option the name is as unknown to a map, and is reported as that.</summary>
        [Theory]
        [InlineData("[MapProperty(\"Hidden\", \"Number\")]", "DWARF009")]
        [InlineData("[MapProperty(\"Number\", \"Secluded\")]", "DWARF008")]
        [InlineData("[MapValue(\"Secluded\", 3)]", "DWARF042")]
        [InlineData("[Flatten(\"Kept\")]", "DWARF016")]
        public void A_name_that_no_map_could_follow_is_called_unknown(string directive, string id)
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(Usings + """
                public class Part { public int Code { get; set; } }
                public class Item { public int Number { get; set; } internal int Hidden { get; set; } internal Part Kept { get; set; } = new(); }
                public class ItemDto { public int Number { get; set; } internal int Secluded { get; set; } }

                """ + $"[DwarfMapper] public partial class M {{ {directive} {Items} }}");

            Assert.Single(diagnostics, d => d.Id == id);
            Assert.DoesNotContain(diagnostics, d => d.Id == "DWARF028");
        }

        /// <summary>A report about a directive quotes it as it is written, wherever the pair is met.</summary>
        [Theory]
        [InlineData("[MapProperty<Item, ItemDto>(\"Nope\", \"Number\")]", "DWARF009", "[MapProperty] source member 'Nope' does not exist or is not readable")]
        [InlineData("[MapProperty<Item, ItemDto>(\"Other\", \"Nope\")]", "DWARF008", "[MapProperty] destination member 'Nope' does not exist or is not writable")]
        [InlineData("[MapProperty<Item, ItemDto>(\"Other\", \"Number\")] [MapProperty<Item, ItemDto>(\"Id\", \"Number\")]", "DWARF011", "Destination member 'Number' has more than one [MapProperty] mapping; keep only one")]
        [InlineData("[MapIgnore<ItemDto>(\"Number\")] [MapProperty<Item, ItemDto>(\"Other\", \"Number\")]", "DWARF012", "Destination member 'Number' is both ignored via [MapIgnore] and mapped via [MapProperty]; remove one")]
        [InlineData("[MapValue<ItemDto>(\"Nope\", 3)]", "DWARF042", "[MapValue] target 'Nope' is not a writable destination member")]
        [InlineData("[MapValue<ItemDto>(\"Number\")]", "DWARF042", "[MapValue] for 'Number' provides neither a constant value nor Use=")]
        [InlineData("[MapValue<ItemDto>(\"Number\", 3)]", "DWARF064", "[MapValue] for 'Number' overrides the source member 'Number' that would have auto-matched it")]
        [InlineData("[MapProperty<Item, ItemDto>(\"Number\", \"Number\", KeepDefault = true)]", "DWARF116", "[MapProperty(KeepDefault = true)] on 'Number' accepts an unset default that is not there")]
        [InlineData("[MapIgnore<ItemDto>(\"Nope\")]", "DWARF095", "[MapIgnore<ItemDto>(\"Nope\")]")]
        public void A_report_about_a_directive_quotes_it(string directives, string id, string text)
        {
            // Two members hold the pair: what is said of a directive is said once.
            foreach (var declared in new[] { Items, Boxes, Pairs })
            {
                var (diagnostics, _) = GeneratorTestHarness.Run(Head + Paired + $"[DwarfMapper] {directives} public partial class M {{ {declared} }}");

                Assert.Contains(text, Assert.Single(diagnostics, d => d.Id == id).GetMessage(null), StringComparison.Ordinal);
                Assert.DoesNotContain(diagnostics, d => d.Id == "DWARF056");
            }
        }

        /// <summary>A report about a member of an object inside names the way to it. A code fix could write nothing of it on the query's method.</summary>
        [Theory]
        [InlineData("public class Item { public int Id { get; set; } } public record ItemDto(int Id, int absent);", "[DwarfMapper]", "DWARF024", "Constructor parameter 'One.absent' has no mappable source member")]
        [InlineData("public class Item { public string Id { get; set; } = \"\"; } public record ItemDto(int Id);", "[DwarfMapper]", "DWARF028", "Projection member 'One.Id' cannot be translated to SQL: string parse/format")]
        [InlineData("public class Item { public int Code { get; set; } public int code { get; set; } } public class ItemDto { public int Code { get; set; } }", "[DwarfMapper(CaseInsensitive = true)]", "DWARF010",
            "Destination member 'One.Code' matches more than one source member")]
        [InlineData("public class Item { public int Code { get; set; } public int code { get; set; } } public record ItemDto(int CODE);", "[DwarfMapper]", "DWARF010", "Destination member 'One.CODE' matches more than one source member")]
        [InlineData("public class Item { internal int Hidden { get; set; } } public class ItemDto { public int Hidden { get; set; } }", "[DwarfMapper(AllowNonPublic = true)]", "DWARF028",
            "Projection member 'One.Hidden' cannot be translated to SQL: the matching source member is non-public and AllowNonPublic is not honoured by projection")]
        [InlineData("public class Item { public int Id { get; set; } } public class ItemDto { public required int Id { get; set; } }", "[DwarfMapper] [MapIgnore<ItemDto>(\"Id\")]", "DWARF079",
            "Destination member 'One.Id' cannot be ignored: it is `required`, so an object initializer that omits it does not compile (CS9035). Supply a placeholder in every map into 'ItemDto' with [MapValue<ItemDto>(\"Id\", …)] on the mapper class, map it, or drop")]
        public void A_report_about_a_member_names_the_way_to_it(string types, string mapper, string id, string text)
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(Usings + Boxed + $"{types}\n{mapper} public partial class M {{ {Boxes} }}");

            var report = Assert.Single(diagnostics, d => d.Id == id);
            Assert.StartsWith(text, report.GetMessage(null), StringComparison.Ordinal);
            Assert.DoesNotContain("Member", report.Properties);
        }

        /// <summary>The same for a member two flattened objects could give, which the pair's map reports for itself.</summary>
        [Fact]
        public void A_member_two_flattened_objects_have_is_named_with_the_way_to_it()
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(Usings + Boxed + $$"""
                public class Part { public int Code { get; set; } } public class Item { public Part A { get; set; } = new(); public Part B { get; set; } = new(); } public class ItemDto { public int Code { get; set; } }
                [DwarfMapper] public partial class M { [Flatten("A")] [Flatten("B")] {{Map}} {{Boxes}} }
                """);

            Assert.Equal(["Destination member 'Code' is flattened from more than one source member; use [MapProperty] to disambiguate",
                    "Destination member 'One.Code' is flattened from more than one source member; use [MapProperty] to disambiguate"],
                diagnostics.Where(d => d.Id == "DWARF017").Select(d => d.GetMessage(null)));
        }

        /// <summary>
        ///     A null that a <c>[MapProperty]</c> accepts is accepted for the member it names, in the object it is written for. The
        ///     item's <c>Text</c> comes from its <c>Text</c>, the box's from its <c>Note</c>.
        /// </summary>
        [Theory]
        [InlineData("", "", "", "Note Text")]
        [InlineData("[MapProperty<Item, ItemDto>(\"Text\", \"Text\", AllowNull = true)]", "", "", "Note")]
        [InlineData("", "[MapProperty(\"Text\", \"Text\", AllowNull = true)]", "", "Note")]
        [InlineData("", "", ", AllowNull = true", "Text")]
        [InlineData("[MapProperty<Item, ItemDto>(\"Text\", \"Text\", AllowNull = true)]", "", ", AllowNull = true", "")]
        public void A_null_is_accepted_for_the_member_it_is_accepted_for(string ofTheClass, string ofTheMap, string ofTheQuery, string reported)
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(Usings + $$"""
                public class Item { public string? Text { get; set; } } public class ItemDto { public string Text { get; set; } = ""; }
                public class Box { public Item One { get; set; } = new(); public string? Note { get; set; } }
                public class BoxDto { public ItemDto One { get; set; } = null!; public string Text { get; set; } = ""; }
                [DwarfMapper] {{ofTheClass}} public partial class M { {{(string.IsNullOrEmpty(ofTheMap) ? "" : ofTheMap + Map)}} [MapProperty("Note", "Text"{{ofTheQuery}})] {{Boxes}} }
                """);

            var nulls = diagnostics.Where(d => d.Id == "DWARF070").ToDictionary(d => d.GetMessage(null).Split('\'')[1], d => d.Properties.GetValueOrDefault("Member"), StringComparer.Ordinal);
            Assert.Equal(reported, string.Join(" ", nulls.Keys));
            // The member that a directive on the query's method would name is one of its own.
            Assert.All(nulls, report => Assert.Equal(report.Key == "Note" ? "Text" : null, report.Value));
            Assert.DoesNotContain(diagnostics, d => d.Id is "DWARF056" or "DWARF116" || d.Severity == DiagnosticSeverity.Error);
        }

        /// <summary>
        ///     Whether an accepted null is there to accept is asked where the statement stands. What the class says of the pair is
        ///     for its maps as well, and there it may be.
        /// </summary>
        [Fact]
        public void A_statement_of_the_class_is_not_called_stale_by_a_query()
        {
            int Stale(string onClass, string declared) => GeneratorTestHarness.Run(Head + $"[DwarfMapper] {onClass} public partial class M {{ {declared} }}").Diagnostics.Count(d => d.Id == "DWARF116");

            Assert.Equal(1, Stale("", "[MapProperty(\"Number\", \"Number\", AllowNull = true)]" + Items));
            Assert.Equal(0, Stale("[MapProperty<Item, ItemDto>(\"Number\", \"Number\", AllowNull = true)]", Items + Boxes));
            // One that is refused has said why, and nobody knows what would have come.
            Assert.Equal(0, Stale("", "[MapProperty(\"Number\", \"Number\", AllowNull = true)] [MapProperty(\"Text\", \"Text\", NullSubstitute = \"none\")]" + Items));
        }

        /// <summary>The null that is accepted is the member's own. One among what the member holds is not.</summary>
        [Theory]
        [InlineData("")]
        [InlineData("[MapProperty(\"Texts\", \"Texts\", AllowNull = true)]")]
        public void A_null_among_the_elements_is_reported_whatever_the_member_accepts(string directive)
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(Usings + $$"""
                public class Page { public List<string?> Texts { get; set; } = []; } public class PageDto { public List<string> Texts { get; set; } = []; }
                [DwarfMapper] public partial class M { {{directive}} public partial IQueryable<PageDto> Project(IQueryable<Page> q); }
                """);

            Assert.DoesNotContain("Member", Assert.Single(diagnostics, d => d.Id == "DWARF070").Properties);
        }

        private static string Skipped(string path, bool saidByTheQuery) =>
            $"Projection member '{path}Text' cannot be translated to SQL: SkipNullSourceMembers is not translatable in projection (an object initializer always assigns, so a null source would overwrite the " +
            "target's default instead of keeping it); map this member at runtime, or drop the option for this mapper" +
            (saidByTheQuery ? "" : ", or write [MapNullSkip(false)] on a query for its pair, which goes before what a map or the class says") + ".";

        /// <summary>A null that a map of the pair skips would be written by a query, over the default the member has.</summary>
        [Theory]
        [InlineData("[DwarfMapper] [MapNullSkip<Item, ItemDto>]", "")]
        [InlineData("[DwarfMapper]", "[MapNullSkip]" + Map)]
        // For the box itself the option has nothing to skip: a constructor's argument is always given.
        [InlineData("[DwarfMapper(SkipNullSourceMembers = true)]", "")]
        public void A_null_that_the_pair_skips_is_refused_inside_a_query(string mapper, string declared)
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(Head.Replace("public class BoxDto { public ItemDto One { get; set; } = null!; }", "public record BoxDto(ItemDto One);", StringComparison.Ordinal) +
                $"{mapper} public partial class M {{ {declared} {Boxes} }}");

            Assert.Equal(Skipped("One.", false), Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error).GetMessage(null));
        }

        /// <summary>The way out is on the pair's query, so it is no way out where that query is what skips the null.</summary>
        [Theory]
        [InlineData("[DwarfMapper]", "[MapNullSkip]", true)]
        [InlineData("[DwarfMapper(SkipNullSourceMembers = true)]", "", false)]
        [InlineData("[DwarfMapper(SkipNullSourceMembers = true)]", "[MapNullSkip]", true)]
        public void A_query_that_skips_a_null_is_the_one_to_change(string mapper, string ofTheQuery, bool saidByTheQuery)
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(Head.Replace("public class BoxDto { public ItemDto One { get; set; } = null!; }", "public record BoxDto(ItemDto One);", StringComparison.Ordinal) +
                $"{mapper} public partial class M {{ {ofTheQuery} {Items} {Boxes} }}");

            Assert.Equal([Skipped("", saidByTheQuery), Skipped("One.", saidByTheQuery)], diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.GetMessage(null)));
        }

        /// <summary>The number an item has inside a query, and where <paramref name="mapped" /> inside a map as well.</summary>
        private static string Run(string onClass, string declared, bool mapped = true)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(Head + $$"""
                [DwarfMapper] {{onClass}} public partial class M { {{declared}} {{Boxes}} {{(mapped ? "public partial BoxDto MapBox(Box b);" : "")}} {{ByHand}} }
                public static class Probe
                {
                    public static string Run() => new M().Project(new[] { new Box() }.AsQueryable()).First().One.Number{{(mapped ? " + \" \" + new M().MapBox(new Box()).One.Number" : ".ToString()")}};
                }
                """);
            Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.Empty(errors);
            return (string)assembly!.GetType("Demo.Probe")!.GetMethod("Run")!.Invoke(null, null)!;
        }
    }
}
