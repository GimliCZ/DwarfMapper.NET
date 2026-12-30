// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     <b>What a mapper says about a pair of types holds in every map that maps the pair</b> (round 37, item D).
    ///     <para>
    ///         A directive can be written for the pair on the mapper class (<c>[MapIgnore&lt;TTarget&gt;]</c>,
    ///         <c>[MapProperty&lt;TSource, TTarget&gt;]</c>, <c>[MapValue&lt;TTarget&gt;]</c>), for the whole mapper
    ///         (<c>[MapIgnore]</c> on the class), or on the pair's own mapping method. Each kind of map collected what
    ///         concerns it by itself, and some collected less than others: an update left out what is written for its pair on
    ///         the class, and said that the directive matches no pair.
    ///     </para>
    ///     <para>
    ///         A row is one kind of map and one kind of destination. In it every form of a directive has a mapper of its
    ///         own, and the row tells what the member they all speak of holds in the end.
    ///     </para>
    /// </summary>
    public class DirectivesOfAPairTests
    {
        private const string Default = "[DwarfMapper]";
        private const string SetNull = "[DwarfMapper(OnCycle = OnCycleStrategy.SetNull)]";
        private const string Preserve = "[DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]";

        private const string Head = """
                                    using DwarfMapper;
                                    using System;
                                    using System.Collections.Generic;
                                    using System.Collections.Immutable;
                                    using System.Linq;
                                    using System.Threading.Tasks;
                                    namespace Demo;
                                    public class Item { public int Id { get; set; } = 1; public int Number { get; set; } = 5; public int Other { get; set; } = 7; }
                                    public class ItemDto { public int Id { get; set; } public int Number { get; set; } }
                                    public record ItemRecord(int Id, int Number = 0);
                                    public struct ItemStruct { public int Id { get; set; } public int Number { get; set; } }
                                    public static class Read
                                    {
                                        public static string Number(Func<object?> map) => map() switch
                                        {
                                            ItemDto d => d.Number.ToString(), ItemRecord r => r.Number.ToString(), ItemStruct s => s.Number.ToString(), _ => "nothing",
                                        };
                                        public static async IAsyncEnumerable<Item> Stream() { await Task.Yield(); yield return new(); }
                                        public static async Task<object?> First<T>(IAsyncEnumerable<T> all) { await foreach (var one in all) return one; return null; }
                                    }

                                    """;

        /// <summary>
        ///     The kinds of map: the types one needs besides, what the mapper carries and declares for it, and how <c>Mapper</c>
        ///     maps an item with it. <c>Dst</c> stands for the item's destination.
        /// </summary>
        private static readonly Dictionary<string, (string Types, string OnClass, string Declared, string Mapped)> Maps = new(StringComparer.Ordinal)
        {
            ["a member"] = Holding("Item", "new()", "Dst", ""),
            ["a member that may be null"] = Holding("Item?", "new()", "Dst?", ""),
            ["a member of a member"] = ("public class H { public In P { get; set; } = new(); } public class HDto { public InDto P { get; set; } = default!; } " +
                                        "public class In { public Item Q { get; set; } = new(); } public class InDto { public Dst Q { get; set; } = default!; }",
                "", "public partial HDto MapH(H h);", "new Mapper().MapH(new H()).P.Q"),
            ["a constructor's argument"] = ("public class H { public Item P { get; set; } = new(); } public record HDto(Dst P);", "", "public partial HDto MapH(H h);", "new Mapper().MapH(new H()).P"),
            ["an element of a list"] = Holding("List<Item>", "[new()]", "List<Dst>", "[0]"),
            ["an element of an array"] = Holding("Item[]", "[new()]", "Dst[]", "[0]"),
            ["an element of a set"] = Holding("List<Item>", "[new()]", "HashSet<Dst>", ".First()"),
            ["an element of an immutable array"] = Holding("List<Item>", "[new()]", "ImmutableArray<Dst>", "[0]"),
            ["an element of a list in a list"] = Holding("List<List<Item>>", "[[new()]]", "List<List<Dst>>", "[0][0]"),
            ["a dictionary's value"] = Holding("Dictionary<string, Item>", "new() { [\"a\"] = new() }", "Dictionary<string, Dst>", "[\"a\"]"),
            ["a dictionary's key"] = Holding("Dictionary<Item, string>", "new() { [new()] = \"a\" }", "Dictionary<Dst, string>", ".Keys.First()"),
            ["a member of a generated pair"] = ("public class H { public Item P { get; set; } = new(); } public class HDto { public Dst P { get; set; } = default!; }",
                "[GenerateMap<H, HDto>]", "", "new Mapper().Map(new H()).P"),
            ["the content of a wrapper"] = ("public class W<TIn> { public TIn P { get; set; } = default!; }",
                "[GenerateMap<Item, Dst>] [GenerateWrapperMap(typeof(W<>))]", "", "new Mapper().Map(new W<Item> { P = new() }).P"),
            ["a member of an updated object"] = ("public class H { public Item P { get; set; } = new(); } public class HDto { public Dst P { get; set; } = default!; }",
                "", "public partial void Put(H h, HDto into);", "{ var into = new HDto(); new Mapper().Put(new H(), into); return into.P; }"),
            ["a member beside a further parameter"] = ("public class H { public Item P { get; set; } = new(); } public class HDto { public Dst P { get; set; } = default!; public int More { get; set; } }",
                "", "public partial HDto MapH(H h, int more);", "new Mapper().MapH(new H(), 3).P"),
            ["the pair, with a further parameter"] = ("", "", "public partial Dst MapX(Item i, int id);", "new Mapper().MapX(new Item(), 3)"),
            ["the pair, into an object"] = ("", "", "public partial void Put(Item i, Dst into);", "{ var into = new Dst(); new Mapper().Put(new Item(), into); return into; }"),
            ["a map of a list"] = ("", "", "public partial List<Dst> MapL(List<Item> l);", "new Mapper().MapL([new()])[0]"),
            ["a map of a span"] = ("", "", "public partial void MapS(ReadOnlySpan<Item> s, Span<Dst> d);", "{ var into = new Dst[1]; new Mapper().MapS(new Item[] { new() }, into); return into[0]; }"),
            ["a map of a stream"] = ("", "", "public partial IAsyncEnumerable<Dst> MapA(IAsyncEnumerable<Item> s);", "Read.First(new Mapper().MapA(Read.Stream())).GetAwaiter().GetResult()"),
            ["an arm of a dispatch"] = ("", "", "[MapDerivedType(typeof(Item), typeof(Dst))] public partial object MapO(Item i);", "new Mapper().MapO(new Item())"),
            [ANode] = Flattened(""),
            [ANode + ", with an arm for it"] = Flattened("[MapDerivedType(typeof(Item), typeof(Dst))]"),
            ["the pair, in a query"] = ("", "", "public partial IQueryable<Dst> MapQ(IQueryable<Item> q);", "new Mapper().MapQ(new[] { new Item() }.AsQueryable()).First()"),
            ["a member, in a query"] = InAQuery(Holding("Item", "new()", "Dst", "")),
            ["a member that may be null, in a query"] = InAQuery(Holding("Item?", "new()", "Dst?", "")),
            ["a member of a member, in a query"] = InAQuery(("public class H { public In P { get; set; } = new(); } public class HDto { public InDto P { get; set; } = default!; } " +
                                                             "public class In { public Item Q { get; set; } = new(); } public class InDto { public Dst Q { get; set; } = default!; }",
                "", Whole, "new Mapper().MapH(new H()).P.Q")),
            ["a constructor's argument, in a query"] = InAQuery(("public class H { public Item P { get; set; } = new(); } public record HDto(Dst P);", "", Whole, "new Mapper().MapH(new H()).P")),
            ["an element of a list, in a query"] = InAQuery(Holding("List<Item>", "[new()]", "List<Dst>", "[0]")),
        };

        private const string Whole = "public partial HDto MapH(H h);";
        private const string ANode = "a node of a flattened graph";

        private static (string Types, string OnClass, string Declared, string Mapped) Flattened(string arm)
        {
            return ("public class H { public Item P { get; set; } = new(); } public class HDto { public List<Dst> All { get; set; } = default!; }",
                "", "[FlattenGraph(\"P\", \"All\")] " + arm + " " + Whole, "new Mapper().MapH(new H()).All[0]");
        }

        /// <summary>The same kind of place, in a query over the object that holds it.</summary>
        private static (string Types, string OnClass, string Declared, string Mapped) InAQuery((string Types, string OnClass, string Declared, string Mapped) map)
        {
            return (map.Types, map.OnClass, map.Declared.Replace(Whole, "public partial IQueryable<HDto> MapQ(IQueryable<H> q);", StringComparison.Ordinal),
                map.Mapped.Replace("MapH(new H())", "MapQ(new[] { new H() }.AsQueryable()).First()", StringComparison.Ordinal));
        }

        private static bool IsInAQuery(string map)
        {
            return map.EndsWith(", in a query", StringComparison.Ordinal);
        }

        /// <summary>
        ///     The forms of a directive about <c>Number</c>, which holds 5 where none is followed: what stands on the mapper class,
        ///     what inside it, and what the member has to hold.
        /// </summary>
        private static readonly (string Form, string OnClass, string Declared, int Number)[] Forms =
        [
            ("ignored for the pair", "[MapIgnore<Dst>(\"Number\")]", "", 0),
            ("ignored for the pair a method declares", "[MapIgnore<Dst>(\"Number\")]", "public partial Dst One(Item i);", 0),
            ("ignored on the mapper, a method declares the pair", "[MapIgnore(\"Number\")]", "public partial Dst One(Item i);", 0),
            ("ignored on the mapper, an attribute declares the pair", "[MapIgnore(\"Number\")] [GenerateMap<Item, Dst>]", "", 0),
            (ByItsMethod + "ignored", "", "[MapIgnore(\"Number\")] public partial Dst One(Item i);", 0),
            ("named for the pair", "[MapProperty<Item, Dst>(\"Other\", \"Number\")]", "", 7),
            ("named for the pair a method declares", "[MapProperty<Item, Dst>(\"Other\", \"Number\")]", "public partial Dst One(Item i);", 7),
            (ByItsMethod + "named", "", "[MapProperty(\"Other\", \"Number\")] public partial Dst One(Item i);", 7),
            ("given a value for the pair", Value, "", 3),
            ("given a value for the pair a method declares", Value, "public partial Dst One(Item i);", 3),
            (ByItsMethod + "given a value", "", "[MapValue(\"Number\", 3)] public partial Dst One(Item i);", 3),
            ("converted for the pair", "[MapProperty<Item, Dst>(\"Number\", \"Number\", Use = \"Twice\")]", Twice, 10),
            ("converted for the pair a method declares", "[MapProperty<Item, Dst>(\"Number\", \"Number\", Use = \"Twice\")]", "public partial Dst One(Item i);" + Twice, 10),
            (ByItsMethod + "converted", "", "[MapProperty(\"Number\", \"Number\", Use = \"Twice\")] public partial Dst One(Item i);" + Twice, 10),
            ("guarded for the pair", "[MapProperty<Item, Dst>(\"Number\", \"Number\", When = \"Never\")]", Never, 0),
            ("guarded for the pair a method declares", "[MapProperty<Item, Dst>(\"Number\", \"Number\", When = \"Never\")]", "public partial Dst One(Item i);" + Never, 0),
            (ByItsMethod + "guarded", "", "[MapProperty(\"Number\", \"Number\", When = \"Never\")] public partial Dst One(Item i);" + Never, 0),
            ("ignored for the pair a query declares", "[MapIgnore<Dst>(\"Number\")]", Query, 0),
            ("ignored on the mapper, a query declares the pair", "[MapIgnore(\"Number\")]", Query, 0),
            ("named for the pair a query declares", "[MapProperty<Item, Dst>(\"Other\", \"Number\")]", Query, 7),
            (ByItsMethod + "ignored, and a query says nothing", "", "[MapIgnore(\"Number\")] public partial Dst One(Item i); " + Query, 0),
            (ByItsQuery + "ignored", "", "[MapIgnore(\"Number\")] " + Query, 0),
            (ByItsQuery + "named", "", "[MapProperty(\"Other\", \"Number\")] " + Query, 7),
            (ByItsQuery + "given a value", "", "[MapValue(\"Number\", 3)] " + Query, 3),
        ];

        /// <summary>What a constructor's parameter does not take: a value (DWARF042) and a guard (DWARF050).</summary>
        private static readonly string[] OnlyForSettable = ["a value", "guarded"];

        private const string ByItsMethod = "by the pair's method: ";
        private const string ByItsQuery = "by the pair's query: ";
        private const string Query = "public partial IQueryable<Dst> Query(IQueryable<Item> q);";
        private const string Value = "[MapValue<Dst>(\"Number\", 3)]";
        private const string Twice = " private static int Twice(int n) => 2 * n;";
        private const string Never = " private static bool Never(Item i) => false;";

        private static (string Types, string OnClass, string Declared, string Mapped) Holding(string source, string value, string destination, string read)
        {
            return ($"public class H {{ public {source} P {{ get; set; }} = {value}; }} public class HDto {{ public {destination} P {{ get; set; }} = default!; }}",
                "", "public partial HDto MapH(H h);", "new Mapper().MapH(new H()).P" + read);
        }

        public static TheoryData<string, string, string> Rows()
        {
            var rows = new TheoryData<string, string, string>();
            foreach (var map in Maps.Keys)
            {
                rows.Add(map, "ItemDto", Default);

                // A query keeps no track of the objects it makes, and is refused in a mapper that does.
                if (!IsInAQuery(map))
                {
                    rows.Add(map, "ItemDto", SetNull);
                    rows.Add(map, "ItemDto", Preserve);
                }

                // Only a class can be written into, member by member, and no constructor makes a node.
                if (map != "the pair, into an object" && !map.StartsWith(ANode, StringComparison.Ordinal))
                {
                    rows.Add(map, "ItemRecord", Default);
                }

                if (map != "the pair, into an object")
                {
                    rows.Add(map, "ItemStruct", Default);
                }
            }

            return rows;
        }

        [Theory]
        [MemberData(nameof(Rows))]
        public void What_is_said_of_a_pair_holds_in_this_map_of_it(string map, string destination, string mode)
        {
            ArgumentNullException.ThrowIfNull(map);
            var (types, onClass, declared, mapped) = Maps[map];

            var forms = Forms.Where(form => CanBeFollowed(form.Form, map, destination, mode)).ToArray();
            var mappers = forms.Select((form, i) =>
                // The wrapper's map declares the pair by itself, and an attribute may do that once.
                $"{mode} {onClass} {(onClass.Length > 0 && onClass.Contains("<Item, Dst>", StringComparison.Ordinal) ? form.OnClass.Replace("[GenerateMap<Item, Dst>]", "", StringComparison.Ordinal) : form.OnClass)}\n" +
                $"public partial class M{Text(i)} {{ {declared} {form.Declared} }}\n");
            var reads = forms.Select((form, i) => $"\"{form.Form}: \" + Read.Number(() => {mapped.Replace("Mapper", "M" + Text(i), StringComparison.Ordinal)})");
            // A query asks for a decision about each reference that may be null, so there the types say which are not.
            var source = (IsInAQuery(map) ? "#nullable enable\n" : "") + Head + (types + "\n" + string.Concat(mappers) + "public static class Probe { public static string Run() => string.Join(\"\\n\", " + string.Join(",\n", reads) + "); }")
                .Replace("Dst", destination, StringComparison.Ordinal);

            // The method of a pair speaks for its own map. Another map of the pair has attributes of its own.
            var itsOwn = map.StartsWith("the pair, ", StringComparison.Ordinal);
            var expected = forms.Select(form =>
            {
                var isOfAnother = (itsOwn && form.Form.StartsWith(ByItsMethod, StringComparison.Ordinal)) ||
                                  // Only a query goes by what a query says.
                                  ((itsOwn || !IsInAQuery(map)) && form.Form.StartsWith(ByItsQuery, StringComparison.Ordinal));
                return $"{form.Form}: {Text(isOfAnother ? 5 : form.Number)}";
            });

            Assert.Equal(string.Join("\n", expected), Run(source));
        }

        /// <summary>Whether a form has a meaning there. One that has none is refused, which other rows are about.</summary>
        private static bool CanBeFollowed(string form, string map, string destination, string mode)
        {
            bool Says(string what) => form.Contains(what, StringComparison.Ordinal);

            // A node takes the members the two types share, save those left out. What gives a member another value does not reach it.
            if (map.StartsWith(ANode, StringComparison.Ordinal) && !Says("ignored"))
            {
                return false;
            }

            if (destination == "ItemRecord" && OnlyForSettable.Any(Says))
            {
                return false;
            }

            // An expression tree calls no method of ours, and cannot leave an argument out.
            if (IsInAQuery(map) && (Says("converted") || Says("guarded")))
            {
                return false;
            }

            return !(destination == "ItemRecord" && Says("ignored") && (IsInAQuery(map) || Says("query"))) &&
                   (mode == Default || !Says("query"));
        }

        public static TheoryData<string, string, string> Wholes()
        {
            var rows = new TheoryData<string, string, string>();
            foreach (var (from, to) in new[] { ("List<Item>", "List<ItemDto>"), ("Item[]", "ItemDto[]"), ("Dictionary<int, Item>", "Dictionary<int, ItemDto>"), ("From", "To"), ("long", "int") })
            {
                rows.Add($"[GenerateMap<{from}, {to}>]", from, to);
                rows.Add("", from, to);
            }

            return rows;
        }

        /// <summary>
        ///     A collection is mapped by its elements and a value is converted: neither has members a directive could mean, and the
        ///     directive is reported. For a pair that a <c>[GenerateMap]</c> declares, two of the three were taken for followed.
        /// </summary>
        [Theory]
        [MemberData(nameof(Wholes))]
        public void What_is_said_of_a_pair_that_is_not_mapped_by_its_members_is_reported(string generated, string from, string to)
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(Head + $$"""
                public enum From { One } public enum To { One }
                [DwarfMapper] {{generated}} [MapIgnore<{{to}}>("Number")] [MapProperty<{{from}}, {{to}}>("Other", "Number")] [MapValue<{{to}}>("Number", 3)]
                public partial class M { {{(string.IsNullOrEmpty(generated) ? $"public partial {to} One({from} whole);" : "")}} }
                """);

            Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.Equal(3, diagnostics.Count(d => d.Id == "DWARF056"));
        }

        /// <summary>
        ///     Of two directives on the class for one member of a pair one can hold. Beside a method that maps the pair the second
        ///     was left out without a word: it was taken for one that the method overrides.
        /// </summary>
        [Theory]
        [InlineData("[GenerateMap<Item, ItemDto>]", "")]
        [InlineData("", "public partial ItemDto One(Item i);")]
        [InlineData("", "public partial void Put(Item i, ItemDto into);")]
        [InlineData("", "public partial Dictionary<int, ItemDto> All(Dictionary<int, Item> d);")]
        public void Two_directives_of_the_class_for_one_member_are_reported(string onClass, string declared)
        {
            string[] Reported(string directives) =>
            [
                .. GeneratorTestHarness.Run(Head + $$"""
                    [DwarfMapper] {{directives}} {{onClass}} public partial class M { {{declared}} }
                    """).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error && d.Id != "DWARF078").Select(d => d.Id).Distinct()
            ];

            Assert.Equal(["DWARF011"], Reported("""[MapProperty<Item, ItemDto>("Number", "Number")] [MapProperty<Item, ItemDto>("Other", "Number")]"""));
            Assert.Equal(["DWARF042"], Reported("""[MapValue<ItemDto>("Number", 3)] [MapValue<ItemDto>("Number", 4)]"""));
        }

        /// <summary>A value beside a source member of the same name is reported once, and not where the class disowns that member.</summary>
        [Theory]
        [InlineData("[GenerateMap<Item, ItemDto>]", "")]
        [InlineData("", "public partial ItemDto One(Item i);")]
        [InlineData("", "public partial void Put(Item i, ItemDto into);")]
        [InlineData("", "public partial List<ItemDto> All(List<Item> l);")]
        public void A_value_shadows_no_source_member_that_the_class_disowns(string onClass, string declared)
        {
            int Shadowed(string disowned) => GeneratorTestHarness.Run(Head + $$"""
                [DwarfMapper] {{disowned}} {{onClass}} [MapValue<ItemDto>("Number", 3)] public partial class M { {{declared}} }
                """).Diagnostics.Count(d => d.Id == "DWARF064");

            Assert.Equal(1, Shadowed(""));
            Assert.Equal(0, Shadowed("[MapIgnoreSource(\"Number\")]"));
        }

        /// <summary>
        ///     An ignore of the class names no source. It is for every map into its type, also for one whose source has the member. One
        ///     that is meant for a single source stands on the method of that map. A list of that source leaves the member out by it,
        ///     and a map of another source goes on taking the member by its name.
        /// </summary>
        [Theory]
        [InlineData("public partial ItemDto One(Item i);", "return new M().One(new Item()).Number;", "0 0")]
        [InlineData("public partial void Put(Item i, ItemDto into);", "var into = new ItemDto { Number = 2 }; new M().Put(new Item(), into); return into.Number;", "2 0")]
        [InlineData("public partial IQueryable<ItemDto> Query(IQueryable<Item> i);", "return new M().Query(new[] { new Item() }.AsQueryable()).First().Number;", "0 0")]
        public void An_ignore_for_one_source_stands_on_the_map_of_that_source(string map, string call, string ignoredForAll)
        {
            string Numbers(string onClass, string ofTheRow) => Run(Head + $$"""
                public class Row { public int Id { get; set; } = 3; }
                [DwarfMapper] {{onClass}} public partial class M { {{map}} {{ofTheRow}} public partial List<ItemDto> All(List<Row> rows); }
                public static class Probe
                {
                    public static string Run() => Taken() + " " + new M().All(new List<Row> { new() })[0].Number;
                    private static int Taken() { {{call}} }
                }
                """);

            Assert.Equal(ignoredForAll, Numbers("""[GenerateMap<Row, ItemDto>] [MapIgnore<ItemDto>("Number")]""", ""));
            Assert.Equal("5 0", Numbers("", """[MapIgnore("Number")] private partial ItemDto FromRow(Row r);"""));
        }

        private static string Text(int number)
        {
            return number.ToString(CultureInfo.InvariantCulture);
        }

        private static string Run(string source)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.Empty(errors);

            // Neither may say of a directive that is followed that it matches nothing.
            Assert.DoesNotContain(diagnostics, d => d.Id is "DWARF056" or "DWARF095");
            return (string)assembly!.GetType("Demo.Probe")!.GetMethod("Run")!.Invoke(null, null)!;
        }
    }
}
