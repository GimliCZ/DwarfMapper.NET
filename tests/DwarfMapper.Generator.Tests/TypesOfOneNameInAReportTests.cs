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
    ///     Where the two types of a pair have one name, <c>Api.Person</c> and <c>Domain.Person</c>, a report that writes <c>'Person'</c> for
    ///     both does not say which it means, and the directive that it advises, <c>[MapIgnore&lt;Person&gt;("Rest")]</c>, does not compile or
    ///     names the wrong one of them (round 37). They are written as far as it takes to tell them apart.
    /// </summary>
    public class TypesOfOneNameInAReportTests
    {
        private const string Types = """
                                     #nullable enable
                                     using System;
                                     using System.Collections.Generic;
                                     using System.Linq;
                                     using DwarfMapper;
                                     namespace Api
                                     {
                                         public class Being { public int Number { get; set; } = 7; public int Rest { get; set; } = 8; }
                                         public class Person : Being { }
                                         public class Home { public Person Who { get; set; } = new(); }
                                         public class Node { public int Number { get; set; } = 7; public List<Node> Kids { get; set; } = new(); }
                                         public class Tree { public Node Root { get; set; } = new(); }
                                     }
                                     namespace Domain
                                     {
                                         public class Person { public int Number { get; set; } public int Rest { get; set; } }
                                         public class Home { public Person Who { get; set; } = null!; }
                                         public class Node { public int Number { get; set; } }
                                         public class Tree { public List<Node> All { get; set; } = new(); }
                                     }

                                     """;

        private const string Homes = "public partial Domain.Home Map(Api.Home h); ";

        private const string OfAHome = "var d = new M().Map(new Api.Home()).Who; return $\"{d.Number}|{d.Rest}\";";

        // ── A member of an object inside another ──────────────────────────────────────────────────────────────────

        /// <summary>What each report advises is written as it says, and does what it says.</summary>
        [Theory]
        [InlineData("nothing is mapped to it", "public int Rest { get; set; } public int Other { get; set; }", "",
            "DWARF001 Error: Destination member 'Other' of 'Domain.Person' has no matching source member; map it or write [MapIgnore<Domain.Person>(\"Other\")] on the mapper class, where it holds for every map into 'Domain.Person'",
            "[MapIgnore<Domain.Person>(\"Other\")] ", "7|8")]
        [InlineData("it is read-only", "public int Rest => 1;", "",
            "DWARF007 Error: Destination member 'Rest' of 'Domain.Person' is read-only; a matching source value cannot be assigned and would be lost (if intentional, write [MapIgnore<Domain.Person>(\"Rest\")] on the mapper class, where it holds for every map into 'Domain.Person')",
            "[MapIgnore<Domain.Person>(\"Rest\")] ", "7|1")]
        [InlineData("it has to be given a value", "public required int Rest { get; set; }", "[MapIgnore<Domain.Person>(\"Rest\")] ",
            "DWARF079 Error: Destination member 'Rest' cannot be ignored: it is `required`, so an object initializer that omits it does not compile (CS9035). Supply a placeholder in every map into 'Domain.Person' with [MapValue<Domain.Person>(\"Rest\", …)] on the mapper class, map it, or drop `required` from the member",
            "[MapValue<Domain.Person>(\"Rest\", 5)] ", "7|5")]
        public void A_member_is_named_with_the_type_that_is_meant(string what, string rest, string onClass, string report, string advised, string result)
        {
            var types = Types.Replace("public class Person { public int Number { get; set; } public int Rest { get; set; } }", $"public class Person {{ public int Number {{ get; set; }} {rest} }}", StringComparison.Ordinal);

            Assert.Equal((what, report), (what, Reported(types, onClass, Homes)));
            Assert.Equal((what, "", result), (what, Reported(types, advised, Homes), Result(types, advised, Homes, OfAHome)));
        }

        [Fact]
        public void A_member_that_its_name_does_not_map_is_named_with_the_types_that_are_meant()
        {
            const string homes = "[MapProperty(\"Who\", \"Who\")] " + Homes;
            const string number = "[MapProperty<Api.Person, Domain.Person>(\"Number\", \"Number\")] ";
            const string rest = "[MapIgnore<Domain.Person>(\"Rest\")] ";

            Assert.Equal(["Number", "Rest"],
                Reported(Types, "", homes, "(AutoMatchMembers = false)").Split('\n').Select(report =>
                {
                    var member = report.Split('\'')[1];
                    Assert.StartsWith($"DWARF072 Error: Destination member '{member}' of 'Domain.Person' has a same-named source member", report, StringComparison.Ordinal);
                    Assert.Contains($"Map it deliberately with [MapProperty<Api.Person, Domain.Person>(\"{member}\", \"{member}\")] or skip it in every map into 'Domain.Person' with [MapIgnore<Domain.Person>(\"{member}\")], on the mapper class.",
                        report, StringComparison.Ordinal);
                    return member;
                }));
            Assert.Equal(("", "7|0"), (Reported(Types, number + rest, homes, "(AutoMatchMembers = false)"), Result(Types, number + rest, homes, OfAHome, "(AutoMatchMembers = false)")));
        }

        // ── A directive that does not reach its object ────────────────────────────────────────────────────────────

        [Fact]
        public void A_directive_on_the_map_of_a_list_is_reported_with_the_types_of_its_elements()
        {
            const string map = "[MapIgnore(\"Rest\")] public partial List<Domain.Person> Map(List<Api.Person> all); ";
            const string read = "var d = new M().Map(new List<Api.Person> { new() })[0]; return $\"{d.Number}|{d.Rest}\";";

            Assert.Equal("DWARF090 Warning: [MapIgnore(\"Rest\")] on 'Map' does not reach an 'Api.Person': it becomes a 'Domain.Person' through the map of that pair, which is shared by every route to it and takes its " +
                         "configuration only from directives that name the pair. There 'Rest' is mapped from 'Rest' as if nothing were said of it. " +
                         "Write [MapIgnore<Domain.Person>(\"Rest\")] on the mapper class instead, where it holds for every map into 'Domain.Person'.",
                Reported(Types, "", map));
            Assert.Equal(("", "7|0"), (Reported(Types, "[MapIgnore<Domain.Person>(\"Rest\")] ", map), Result(Types, "[MapIgnore<Domain.Person>(\"Rest\")] ", map, read)));

            // What no attribute can say of a pair is said by a map that is declared for it.
            Assert.Contains("There 'Number' is mapped from 'Number' as if nothing were said of it. [MapProperty] with a StringFormat cannot name a pair: put it on a declared map of the pair, 'partial Domain.Person <Name>(Api.Person source)', instead.",
                Reported(Types.Replace("public class Person { public int Number", "public class Person { public string Number", StringComparison.Ordinal), "",
                    map.Replace("[MapIgnore(\"Rest\")]", "[MapProperty(\"Number\", \"Number\", StringFormat = \"D3\")]", StringComparison.Ordinal)), StringComparison.Ordinal);
        }

        [Fact]
        public void An_ignore_on_the_class_is_reported_with_the_types_of_the_object_inside()
        {
            const string map = Homes + "public partial Api.Being Copy(Domain.Person p); ";

            Assert.Equal("DWARF090 Warning: [MapIgnore(\"Rest\")] on 'M' does not reach an 'Api.Person' that becomes a 'Domain.Person': it holds for the pairs of types that the class declares, by a mapping method, a query or " +
                         "a [GenerateMap], and this is none of them. There 'Rest' is mapped from 'Rest' as if nothing were said of it. " +
                         "Write [MapIgnore<Domain.Person>(\"Rest\")] on the mapper class, where it holds for every map into 'Domain.Person', or [MapProperty<Api.Person, Domain.Person>(\"Rest\", \"Rest\")] to say that it is meant.",
                Reported(Types, "[MapIgnore(\"Rest\")] ", map));
            Assert.Equal(("", "7|0"), (Reported(Types, "[MapIgnore(\"Rest\")] [MapIgnore<Domain.Person>(\"Rest\")] ", map), Result(Types, "[MapIgnore(\"Rest\")] [MapIgnore<Domain.Person>(\"Rest\")] ", map, OfAHome)));
            Assert.Equal("", Reported(Types, "[MapIgnore(\"Rest\")] [MapProperty<Api.Person, Domain.Person>(\"Rest\", \"Rest\")] ", map));
        }

        // ── Reports about a pair ──────────────────────────────────────────────────────────────────────────────────

        [Fact]
        public void A_hook_that_does_not_run_for_a_pair_is_reported_with_its_types()
        {
            Assert.Equal("DWARF123 Warning: [AfterMap] method 'Mark(Person, Person)' does not run where an 'Api.Person' becomes a 'Domain.Person' inside another map: 'One(Being)' does that, and it runs the hooks for a 'Being'; " +
                         "declare a map for exactly 'Api.Person' to 'Domain.Person', or let the hook take a 'Being'",
                Reported(Types, "", Homes + "public partial Domain.Person One(Api.Being b); [AfterMap] private static void Mark(Api.Person p, Domain.Person d) => d.Rest = 1; "));
        }

        [Fact]
        public void Two_maps_that_a_node_cannot_both_follow_are_reported_with_the_types_of_the_node()
        {
            const string flat = "[FlattenGraph(\"Root\", \"All\")] public partial Domain.Tree Map(Api.Tree t); ";
            const string two = "[MapIgnore(\"Number\")] public partial Domain.Node Short(Api.Node n); public partial Domain.Node Full(Api.Node n); ";

            Assert.Equal("DWARF034 Error: [FlattenGraph] makes a 'Domain.Node' of each 'Api.Node', for which the mapper has two maps that differ: 'Short' leaves out 'Number' and 'Full' does not; " +
                         "let the two agree on it, or flatten the graph in a mapper of its own, with [MapIgnore<Domain.Node>(\"Number\")] if its nodes are to leave it out",
                Reported(Types, "", flat + two));
            Assert.Equal(("", "0"), (Reported(Types, "[MapIgnore<Domain.Node>(\"Number\")] ", flat), Result(Types, "[MapIgnore<Domain.Node>(\"Number\")] ", flat, "return $\"{new M().Map(new Api.Tree()).All[0].Number}\";")));
        }

        /// <summary>A sentence needs no more than the name of a type; an attribute finds one that stands in another only through that.</summary>
        [Fact]
        public void A_node_whose_type_stands_in_another_is_named_through_it_where_it_is_written()
        {
            const string types = "using System.Collections.Generic; using DwarfMapper; " +
                                 "namespace Api { public class Node { public int Number { get; set; } = 7; public List<Node> Kids { get; set; } = new(); } public class Tree { public Node Root { get; set; } = new(); } } " +
                                 "namespace Domain { public class Garden { public class Elm { public int Number { get; set; } } } public class Wood { public List<Garden.Elm> All { get; set; } = new(); } } ";
            const string flat = "[FlattenGraph(\"Root\", \"All\")] public partial Domain.Wood Map(Api.Tree t); ";
            const string two = "[MapIgnore(\"Number\")] public partial Domain.Garden.Elm Short(Api.Node n); public partial Domain.Garden.Elm Full(Api.Node n); ";

            Assert.Equal("DWARF034 Error: [FlattenGraph] makes an 'Elm' of each 'Node', for which the mapper has two maps that differ: 'Short' leaves out 'Number' and 'Full' does not; " +
                         "let the two agree on it, or flatten the graph in a mapper of its own, with [MapIgnore<Garden.Elm>(\"Number\")] if its nodes are to leave it out",
                Reported(types, "", flat + two));
        }

        /// <summary>An object that a node leaves out under <c>Preserve</c> comes with the ignore that says it is meant.</summary>
        [Fact]
        public void A_member_that_a_node_does_not_get_is_reported_with_the_type_of_the_node()
        {
            var types = Types.Replace("public class Node { public int Number { get; set; } = 7;", "public class Node { public int Number { get; set; } = 7; public Person Who { get; set; } = new();", StringComparison.Ordinal)
                             .Replace("public class Node { public int Number { get; set; } }", "public class Node { public int Number { get; set; } public Person? Who { get; set; } }", StringComparison.Ordinal);
            const string flat = "[FlattenGraph(\"Root\", \"All\")] public partial Domain.Tree Map(Api.Tree t); ";
            const string preserve = "(ReferenceHandling = ReferenceHandlingStrategy.Preserve)";

            var report = Assert.Single(GeneratorTestHarness.Run(Mapper(types, "", flat, preserve, "")).Diagnostics, d => d.Id == "DWARF075").GetMessage(CultureInfo.InvariantCulture);
            Assert.Contains("it is left at the destination's default. Leave it out on purpose with [MapIgnore<Domain.Node>(\"Who\")] (an [AfterMap] hook can fill it)", report, StringComparison.Ordinal);

            const string advised = "[MapIgnore<Domain.Node>(\"Who\")] ";
            Assert.DoesNotContain(GeneratorTestHarness.Run(Mapper(types, advised, flat, preserve, "")).Diagnostics, d => d.Id == "DWARF075");
            Assert.Equal("7|", Result(types, advised, flat, "var n = new M().Map(new Api.Tree()).All[0]; return $\"{n.Number}|{n.Who}\";", preserve));
        }

        [Fact]
        public void An_object_that_would_be_mapped_in_two_ways_is_reported_with_its_types()
        {
            const string types = "using System.Collections.Generic; using DwarfMapper; " +
                                 "namespace Api { public struct Part { public int Weight { get; set; } public List<Part> Parts { get; set; } } public class Machine { public Part Main { get; set; } = new() { Weight = 7, Parts = new() }; public Part Spare { get; set; } = new() { Weight = 8, Parts = new() }; } } " +
                                 "namespace Domain { public struct Part { public int Weight { get; set; } public List<Part> Parts { get; set; } } public class Machine { public Part Main { get; set; } public Part Spare { get; set; } } } ";
            const string preserve = "(ReferenceHandling = ReferenceHandlingStrategy.Preserve)";
            const string map = "public partial Domain.Machine Map(Api.Machine m); ";

            var report = Reported(types, "", "[MapProperty(\"Main\", \"Main\", Use = nameof(Short))] " + map + "[MapIgnore(\"Weight\")] public partial Domain.Part Short(Api.Part p); ", preserve);
            Assert.StartsWith("DWARF032 Error: What 'Short' says about 'Api.Part' holds for every 'Api.Part' inside the one it maps", report, StringComparison.Ordinal);
            Assert.EndsWith("on the mapper class ([MapIgnore<Domain.Part>(...)], [MapProperty<Api.Part, Domain.Part>(...)]), or declare another method that maps 'Api.Part' to 'Domain.Part': those inside are mapped by it then.", report,
                StringComparison.Ordinal);

            const string advised = "[MapIgnore<Domain.Part>(\"Weight\")] ";
            Assert.Equal(("", "0|0"), (Reported(types, advised, map, preserve), Result(types, advised, map, "var d = new M().Map(new Api.Machine()); return $\"{d.Main.Weight}|{d.Spare.Weight}\";", preserve)));

            // One that stands in another type is written through that.
            var nested = types.Replace("public struct Part { public int Weight { get; set; } public List<Part> Parts { get; set; } } public class Machine { public Part Main { get; set; } public Part Spare { get; set; } }",
                "public class Works { public struct Item { public int Weight { get; set; } public List<Item> Parts { get; set; } } } public class Machine { public Works.Item Main { get; set; } public Works.Item Spare { get; set; } }", StringComparison.Ordinal);
            var ofTheNested = Reported(nested, "", "[MapProperty(\"Main\", \"Main\", Use = nameof(Short))] " + map + "[MapIgnore(\"Weight\")] public partial Domain.Works.Item Short(Api.Part p); ", preserve);
            Assert.StartsWith("DWARF032 Error: What 'Short' says about 'Part' holds for every 'Part' inside the one it maps", ofTheNested, StringComparison.Ordinal);
            Assert.EndsWith("on the mapper class ([MapIgnore<Works.Item>(...)], [MapProperty<Part, Works.Item>(...)]), or declare another method that maps 'Part' to 'Item': those inside are mapped by it then.", ofTheNested,
                StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("[MapIgnore(\"Rest\")] public partial Domain.Person One(Api.Person p); public partial Domain.Person Other(Api.Person p); ",
            "is mapped by 'One' and 'Other', which say different things about its members; give them the same directives, or move one to another mapper")]
        [InlineData("[MapIgnore(\"Rest\")] public partial Domain.Person One(Api.Being p); public partial Domain.Person Other(Api.IOne p); ",
            "has no map of its own, and more than one takes it: 'Being' to 'Person' and 'IOne' to 'Person'; declare a query or a map for exactly these types")]
        public void What_a_query_cannot_tell_of_a_pair_is_reported_with_its_types(string maps, string report)
        {
            var types = Types.Replace("public class Person : Being { }", "public interface IOne { int Number { get; } int Rest { get; } } public class Person : Being, IOne { }", StringComparison.Ordinal);

            Assert.Equal("DWARF028 Error: Projection member 'Who' cannot be translated to SQL: 'Api.Person' to 'Domain.Person' " + report + ".",
                Reported(types, "", "public partial IQueryable<Domain.Home> Project(IQueryable<Api.Home> q); " + maps));
        }

        private const string Pairs = """
                                     namespace Api
                                     {
                                         public class Order { public class Line { public int Number { get; set; } public int Rest { get; set; } } }
                                         public class Crowd { public List<Person> All { get; set; } = new(); }
                                         public class Animal { public int Number { get; set; } }
                                         public class Eagle : Animal { public int Width { get; set; } }
                                         public struct Dot { public int X; }
                                         public class Dots { public Dot[] All { get; set; } = Array.Empty<Dot>(); }
                                         public struct Spot { public int X; public static implicit operator Domain.Spot(Spot s) => new() { X = s.X * 2 }; }
                                         public class Spots { public Spot[] All { get; set; } = Array.Empty<Spot>(); }
                                     }
                                     namespace Domain
                                     {
                                         public class Crowd { public List<Person> All { get; set; } = new(); }
                                         public class Animal { public int Number { get; set; } }
                                         public class Eagle : Animal { public int Width { get; set; } }
                                         public struct Dot { public int X; }
                                         public class Dots { public Dot[] All { get; set; } = Array.Empty<Dot>(); }
                                         public struct Spot { public int X; }
                                         public class Spots { public Spot[] All { get; set; } = Array.Empty<Spot>(); }
                                     }

                                     """;

        [Theory]
        [InlineData("DWARF099", "[MapNullSkip<Api.Person, Domain.Person>(true)] [MapNullSkip<Api.Person, Domain.Person>(false)] ", Homes,
            "declares [MapNullSkip<Api.Person, Domain.Person>(true)] and [MapNullSkip<Api.Person, Domain.Person>(false)] over the SAME pair.")]
        [InlineData("DWARF099", "[MapNullSkip<Api.Order.Line, Domain.Person>(true)] [MapNullSkip<Api.Order.Line, Domain.Person>(false)] ", "public partial Domain.Person Map(Api.Order.Line l); ",
            "declares [MapNullSkip<Order.Line, Person>(true)] and [MapNullSkip<Order.Line, Person>(false)] over the SAME pair.")]
        [InlineData("DWARF106", "", "[AutoNest(false)] [Reinterpret(\"All\")] public partial Domain.Spots Map(Api.Spots s); ",
            "takes precedence over the user-defined conversion operator from 'Api.Spot' to 'Domain.Spot', so the block copy fills 'All'")]
        [InlineData("DWARF106", "[MapIgnore<Domain.Dot>(\"X\")] ", "[Reinterpret(\"All\")] public partial Domain.Dots Map(Api.Dots d); ",
            "takes precedence over the pair-scoped [MapIgnore<T>] declared for 'Api.Dot' \u2192 'Domain.Dot', so the block copy fills 'All'")]
        [InlineData("DWARF106", "", "public partial Domain.Crowd Map(Api.Crowd c); private static List<Domain.Person> Conv(List<Api.Person> all) => new(); ",
            "so 'Conv', which converts 'System.Collections.Generic.List<Api.Person>' to 'System.Collections.Generic.List<Domain.Person>' as a whole, is not called for 'All'")]
        [InlineData("DWARF092", "", "[ReverseMap] public partial void Put(Api.Person p, Domain.Person d); ",
            "a forward 'Domain.Person <Name>(Api.Person s)' against an inverse 'Api.Person <Name>(Domain.Person t)'")]
        [InlineData("DWARF092", "", "[MapCollectionKey(\"All\", \"Number\")] public partial Domain.Crowd Map(Api.Crowd c); ",
            "Declare it on an update-into over the same pair \u2014 [MapCollectionKey(\"All\", \"Number\")] on a `partial void <Name>(Api.Crowd s, Domain.Crowd d)` on this mapper class")]
        [InlineData("DWARF092", "", "[MapDerivedType<Api.Eagle, Domain.Eagle>] public partial void Put(Api.Animal a, Domain.Animal d); ",
            "an 'Api.Eagle' becomes a 'Domain.Eagle' rather than a 'Domain.Animal' \u2014 from the source's RUNTIME type, and only the create map constructs one. Here the directive is discarded and " +
            "an 'Api.Eagle' is mapped as an 'Api.Animal', so every member 'Domain.Eagle' declares beyond 'Domain.Animal' is dropped.")]
        public void What_a_report_says_of_a_pair_names_its_types(string id, string onClass, string maps, string said)
        {
            var report = Assert.Single(GeneratorTestHarness.Run(Mapper(Types + Pairs, onClass, maps, "", "")).Diagnostics, d => d.Id == id);
            Assert.Contains(said, report.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        /// <summary>What an inherited member says cannot be followed for one source: the host is told which map it is to speak for.</summary>
        [Theory]
        [InlineData("Api.Person", "Api.Person", "Domain.Person", "[MapIgnore<Domain.Person>(\"Rest\")]", "[MapProperty<Api.Person, Domain.Person>(\"<source>\", \"Rest\")]")]
        [InlineData("Api.Order.Line", "Line", "Person", "[MapIgnore<Person>(\"Rest\")]", "[MapProperty<Order.Line, Person>(\"<source>\", \"Rest\")]")]
        public void A_type_that_hosts_its_map_is_told_of_its_pair(string source, string from, string to, string ignore, string rename)
        {
            ArgumentNullException.ThrowIfNull(ignore);
            ArgumentNullException.ThrowIfNull(rename);
            var types = "using DwarfMapper; using Api; namespace Api { public class Person { public int Number { get; set; } public int Rest { get; set; } } " +
                        "public class Order { public class Line { public int Number { get; set; } public int Rest { get; set; } } } } " +
                        $"namespace Domain {{ public class Kin {{ [MapProperty(\"Full\")] public int Rest {{ get; set; }} }} [GenerateMap<{source}, Person>] § public class Person : Kin {{ public int Number {{ get; set; }} }} }}";

            Assert.Equal($"[MapProperty(\"Full\")] on 'Kin.Rest' names no member of '{from}', so the map from '{from}' into '{to}' goes by the member's own name. Say on '{to}' what holds for it: {ignore}, or {rename}.",
                Assert.Single(Reports("")).GetMessage(CultureInfo.InvariantCulture));
            Assert.Empty(Reports(ignore));
            Assert.Empty(Reports(rename.Replace("<source>", "Rest", StringComparison.Ordinal)));

            IEnumerable<Diagnostic> Reports(string onHost)
            {
                return GeneratorTestHarness.RunAll(types.Replace("§", onHost, StringComparison.Ordinal)).Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning);
            }
        }

        [Fact]
        public void A_member_of_the_registry_is_reported_with_the_types_that_the_class_model_would_name()
        {
            const string types = "[assembly: DwarfMapperDefaults(AutoMatchMembers = false)] namespace Api { public class Person { public int Number { get; set; } = 7; } [MapTo(typeof(Domain.Home))] public class Home { [MapProperty(\"Who\")] public Person Who { get; set; } = new(); } } " +
                                 "namespace Domain { public class Person { public int Number { get; set; } } public class Home { public Person Who { get; set; } = new(); } }";

            var report = Assert.Single(GeneratorTestHarness.RunMapTo("using DwarfMapper; " + types), d => d.Severity == DiagnosticSeverity.Error);
            Assert.Equal("DWARFR10", report.Id);
            Assert.Contains("or the pair to the [DwarfMapper] class model, where [MapIgnore<Domain.Person>(\"Number\")] leaves it out. ", report.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        /// <summary>The same of a value that would be lost, where the type hosts a map of its own and only the class model can say that it is meant.</summary>
        [Fact]
        public void A_value_that_the_registry_would_lose_is_reported_with_the_types_that_the_class_model_would_name()
        {
            const string types = "using DwarfMapper; namespace Api { public class Raw { public int Number { get; set; } } [GenerateMap<Raw, Person>] public class Person { public int Number { get; set; } = 7; } " +
                                 "[MapTo(typeof(Domain.Home))] public class Home { public Person Who { get; set; } = new(); } } " +
                                 "namespace Domain { public class Person { public int Number { get; } = 1; } public class Home { public Person Who { get; set; } = new(); } }";

            var report = Assert.Single(GeneratorTestHarness.RunMapTo(types), d => d.Id == "DWARFR18");
            Assert.EndsWith("or map the pair with the [DwarfMapper] class model, where [MapIgnore<Domain.Person>(\"Number\")] states that losing it is intentional)", report.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        // ── As far as it takes ────────────────────────────────────────────────────────────────────────────────────

        /// <summary>Two types that are nested in others are told apart by those, without the namespace.</summary>
        [Fact]
        public void The_types_around_them_are_enough_where_they_differ()
        {
            const string types = "public class Order { public Line One { get; set; } = new(); public class Line { public int Number { get; set; } = 7; } } " +
                                 "public class OrderDto { public Line One { get; set; } = new(); public class Line { public int Number { get; set; } public int Extra { get; set; } } } ";
            const string map = "public partial Outer.OrderDto Map(Outer.Order o); ";
            var source = Types + "namespace Outer { " + types + "} ";

            Assert.Equal("DWARF001 Error: Destination member 'Extra' of 'OrderDto.Line' has no matching source member; map it or write [MapIgnore<OrderDto.Line>(\"Extra\")] on the mapper class, where it holds for every map into 'OrderDto.Line'",
                Reported(source, "", map));
            Assert.Equal(("", "7"), (Reported(source, "[MapIgnore<Outer.OrderDto.Line>(\"Extra\")] ", map), Result(source, "[MapIgnore<Outer.OrderDto.Line>(\"Extra\")] ", map, "return $\"{new M().Map(new Outer.Order()).One.Number}\";")));
        }

        private static string Reported(string types, string onClass, string maps, string options = "")
        {
            return string.Join("\n", GeneratorTestHarness.Run(Mapper(types, onClass, maps, options, "")).Diagnostics
                                                         .Where(d => d.Id is "DWARF056" or "DWARF090" or "DWARF095" or "DWARF123" || d.Severity == DiagnosticSeverity.Error)
                                                         .Select(d => d.Id + " " + d.Severity + ": " + d.GetMessage(CultureInfo.InvariantCulture))
                                                         .Order(StringComparer.Ordinal));
        }

        private static string Result(string types, string onClass, string maps, string run, string options = "")
        {
            return GeneratorTestHarness.RunProbe(Mapper(types, onClass, maps, options, " public static class Probe { public static string Run() { " + run + " } }"));
        }

        private static string Mapper(string types, string onClass, string maps, string options, string probe)
        {
            return types + "namespace Demo { [DwarfMapper" + options + "] " + onClass + "public partial class M { " + maps + "}" + probe + " }";
        }
    }
}
