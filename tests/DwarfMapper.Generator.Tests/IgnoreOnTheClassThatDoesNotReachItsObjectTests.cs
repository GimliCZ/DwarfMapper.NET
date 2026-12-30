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
    ///     A <c>[MapIgnore]</c> on the mapper class is about the pairs of types that the class declares. An object of another pair, one
    ///     that a member, a list or an arm leads to, was mapped as if the class had said nothing. Nothing said so where a declared pair had the
    ///     member too, and where none had, the class was told that no such member exists (round 37, M-42).
    /// </summary>
    public class IgnoreOnTheClassThatDoesNotReachItsObjectTests
    {
        private const string Types = """
                                     #nullable enable
                                     using System; using System.Collections.Generic; using System.Linq; using System.Runtime.CompilerServices; using System.Threading.Tasks; using DwarfMapper;
                                     namespace Demo;
                                     public class Town { public int Number { get; set; } = 7; public int Rest { get; set; } = 8; }
                                     public class TownDto { public int Number { get; set; } public int Rest { get; set; } }
                                     public class Plain { public int Number { get; set; } = 5; }
                                     public class PlainDto { public int Number { get; set; } }
                                     public class Home { public Town In { get; set; } = new(); }
                                     public class HomeDto { public TownDto In { get; set; } = new(); }
                                     public struct Spot { public int Number { get; set; } public int Rest { get; set; } public static Spot New => new() { Number = 7, Rest = 8 }; }
                                     public struct SpotDto { public int Number { get; set; } public int Rest { get; set; } }

                                     """;

        private const string Ignored = "[MapIgnore(\"Number\")] ";

        /// <summary>A map of another pair that the class declares and that has the member, so that the ignore is not for nothing.</summary>
        private const string Elsewhere = "public partial PlainDto Own(Plain p); ";

        private static readonly string[] Modes = ["", "(ReferenceHandling = ReferenceHandlingStrategy.Preserve)", "(OnCycle = OnCycleStrategy.SetNull)"];

        /// <summary>Where a mapper makes an object of a pair that its class does not declare.</summary>
        /// <param name="Map">What the class declares.</param>
        /// <param name="Run">Gives the number that the object has.</param>
        /// <param name="Before">That number.</param>
        /// <param name="After">The number once the ignore names the pair.</param>
        private sealed record Place(string Map, string Run, string Before = "7", string After = "0")
        {
            public string Types { get; init; } = "";

            public string OnClass { get; init; } = "";

            public string From { get; init; } = "Town";

            public string To { get; init; } = "TownDto";

            /// <summary>A query is written for no other mode.</summary>
            public bool IsQuery { get; init; }
        }

        private const string Many = "public class Many { public List<Town> L { get; set; } = new() { new() }; public Town[] A { get; set; } = { new() }; public List<List<Town>> D { get; set; } = new() { new() { new() } }; } " +
                                    "public class ManyDto { public List<TownDto> L { get; set; } = new(); public TownDto[] A { get; set; } = { }; public List<List<TownDto>> D { get; set; } = new(); } ";

        private const string Shapes = "public abstract class Shape { public int Rest { get; set; } = 8; } public class Circle : Shape { public int Number { get; set; } = 7; } " +
                                      "public abstract class ShapeDto { public int Rest { get; set; } } public class CircleDto : ShapeDto { public int Number { get; set; } } ";

        private const string Nodes = "public class Node { public int Number { get; set; } = 7; public int Rest { get; set; } = 8; public List<Node> Kids { get; set; } = new(); } public class Tree { public Node Root { get; set; } = new(); } " +
                                     "public class NodeDto { public int Number { get; set; } public int Rest { get; set; } } public class TreeDto { public List<NodeDto> Flat { get; set; } = new(); } ";

        private const string Rows = "public class Row { public Spot[] A { get; set; } = { Spot.New }; } public class RowDto { public SpotDto[] A { get; set; } = { }; } ";

        private static readonly Dictionary<string, Place> Places = new(StringComparer.Ordinal)
        {
            ["a member"] = new Place("public partial HomeDto Map(Home h); ", "return $\"{m.Map(new Home()).In.Number}\";"),
            ["what collections hold"] = new Place("public partial ManyDto Map(Many h); ", "var d = m.Map(new Many()); return $\"{d.L[0].Number}|{d.A[0].Number}|{d.D[0][0].Number}\";", "7|7|7", "0|0|0") { Types = Many },
            ["the values of a dictionary"] = new Place("public partial BookDto Map(Book h); ", "return $\"{m.Map(new Book()).V[\"a\"].Number}\";")
            {
                Types = "public class Book { public Dictionary<string, Town> V { get; set; } = new() { [\"a\"] = new() }; } public class BookDto { public Dictionary<string, TownDto> V { get; set; } = new(); } "
            },
            ["an object two levels down"] = new Place("public partial StreetDto Map(Street h); ", "return $\"{m.Map(new Street()).At.In.Number}\";")
            {
                Types = "public class Street { public Home At { get; set; } = new(); } public class StreetDto { public HomeDto At { get; set; } = new(); } "
            },
            ["an object inside what is updated"] = new Place("public partial void Put(Home h, HomeDto d); ", "var d = new HomeDto(); m.Put(new Home(), d); return $\"{d.In.Number}\";"),
            ["an arm"] = new Place("[MapDerivedType<Circle, CircleDto>] public partial ShapeDto Map(Shape s); ", "return $\"{((CircleDto)m.Map(new Circle())).Number}\";") { Types = Shapes, From = "Circle", To = "CircleDto" },
            ["the elements of a list"] = new Place("public partial List<TownDto> Map(List<Town> l); ", "return $\"{m.Map(new List<Town> { new() })[0].Number}\";"),
            ["the elements of a span"] = new Place("public partial void Map(ReadOnlySpan<Town> from, Span<TownDto> to); ", "var d = new TownDto[1]; m.Map(new[] { new Town() }, d); return $\"{d[0].Number}\";"),
            ["the elements of a stream"] = new Place("public partial IAsyncEnumerable<TownDto> Map(IAsyncEnumerable<Town> s); ",
                "return $\"{m.Map(Of()).ToBlockingEnumerable().First().Number}\"; static async IAsyncEnumerable<Town> Of() { await Task.Yield(); yield return new Town(); }"),
            ["a member of a generated pair"] = new Place("", "return $\"{m.Map(new Home()).In.Number}\";") { OnClass = "[GenerateMap<Home, HomeDto>] " },
            ["the elements of a generated pair"] = new Place("", "return $\"{m.Map(new List<Town> { new() })[0].Number}\";") { OnClass = "[GenerateMap<List<Town>, List<TownDto>>] " },
            ["a member inside a query"] = new Place("public partial IQueryable<HomeDto> Project(IQueryable<Home> q); ", "return $\"{m.Project(new[] { new Home() }.AsQueryable()).First().In.Number}\";") { IsQuery = true },
            ["what collections hold inside a query"] = new Place("public partial IQueryable<ManyDto> Project(IQueryable<Many> q); ",
                "var d = m.Project(new[] { new Many() }.AsQueryable()).First(); return $\"{d.L[0].Number}|{d.A[0].Number}|{d.D[0][0].Number}\";", "7|7|7", "0|0|0") { Types = Many, IsQuery = true },
            ["a node"] = new Place("[FlattenGraph(\"Root\", \"Flat\")] public partial TreeDto Map(Tree t); ", "return $\"{m.Map(new Tree()).Flat[0].Number}\";") { Types = Nodes, From = "Node", To = "NodeDto" },
            ["a node that an arm makes"] = new Place("[FlattenGraph(\"Root\", \"Flat\")] [MapDerivedType<Leaf, LeafDto>] public partial WoodDto Map(Wood t); ", "return $\"{((LeafDto)m.Map(new Wood()).Flat[0]).Number}\";")
            {
                Types = "public abstract class Part { public int Rest { get; set; } = 8; public List<Part> Kids { get; set; } = new(); } public class Leaf : Part { public int Number { get; set; } = 7; } public class Wood { public Part Root { get; set; } = new Leaf(); } " +
                        "public abstract class PartDto { public int Rest { get; set; } } public class LeafDto : PartDto { public int Number { get; set; } } public class WoodDto { public List<PartDto> Flat { get; set; } = new(); } ",
                From = "Leaf",
                To = "LeafDto"
            },
            ["an array that is copied"] = new Place("public partial RowDto Map(Row r); ", "return $\"{m.Map(new Row()).A[0].Number}\";") { Types = Rows, From = "Spot", To = "SpotDto" },
            ["a list that is copied"] = new Place("public partial List<SpotDto> Map(List<Spot> l); ", "return $\"{m.Map(new List<Spot> { Spot.New })[0].Number}\";") { From = "Spot", To = "SpotDto" },
            ["a span that is copied"] = new Place("public partial void Map(ReadOnlySpan<Spot> from, Span<SpotDto> to); ", "var d = new SpotDto[1]; m.Map(new[] { Spot.New }, d); return $\"{d[0].Number}\";") { From = "Spot", To = "SpotDto" },
            ["a struct inside one that is copied"] = new Place("public partial CaseDto[] Map(Case[] l); ", "var d = m.Map(new[] { new Case { In = Spot.New, Maybe = Spot.New } }); return $\"{d[0].In.Number}|{d[0].Maybe!.Value.Number}\";", "7|7", "0|0")
            {
                Types = "public struct Case { public Spot In { get; set; } public Spot? Maybe { get; set; } } public struct CaseDto { public SpotDto In { get; set; } public SpotDto? Maybe { get; set; } } ",
                From = "Spot",
                To = "SpotDto"
            }
        };

        public static TheoryData<string> EachPlace()
        {
            var names = new TheoryData<string>();
            foreach (var name in Places.Keys)
                names.Add(name);
            return names;
        }

        private static string Said(string from, string to, string remedy, string there = "'Number' is mapped from 'Number' as if nothing were said of it", string on = "M", string name = "Number")
        {
            var (instead, orMeant) = remedy == Instead ? (Instead, "") : ("", remedy);
            return $"DWARF090 Warning: [MapIgnore(\"{name}\")] on '{on}' does not reach {ReportText.One(from)} that becomes {ReportText.One(to)}: it holds for the pairs of types that the class declares, by a mapping method, a query or a [GenerateMap], " +
                   $"and this is none of them. There {there}. Write [MapIgnore<{to}>(\"{name}\")] on the mapper class{instead}, where it holds for every map into '{to}'{orMeant}.";
        }

        /// <summary>What is written holds nowhere, and goes.</summary>
        private const string Instead = " instead";

        private static string OrMeant(string from, string to, string member = "Number", string name = "Number")
        {
            return $", or [MapProperty<{from}, {to}>(\"{member}\", \"{name}\")] to say that it is meant";
        }

        private static string SaysNothing(string name, string on = "M")
        {
            return $"DWARF095 Warning: [MapIgnore(\"{name}\")] on mapper '{on}' names no destination member of any pair that this mapper declares — it excludes nothing (directive names match exactly, including case); fix the name or remove the attribute";
        }

        // ── Where it does not reach ────────────────────────────────────────────────────────────────────────────────

        /// <summary>The class has another pair with the member. There the ignore holds, so what is missing is said beside it.</summary>
        [Theory]
        [MemberData(nameof(EachPlace))]
        public void An_object_of_a_pair_that_the_class_does_not_declare_is_reported(string where)
        {
            var place = Places[where];
            var left = $"[MapIgnore<{place.To}>(\"Number\")] ";
            var meant = $"[MapProperty<{place.From}, {place.To}>(\"Number\", \"Number\")] ";
            foreach (var mode in place.IsQuery ? [""] : Modes)
            {
                Assert.Equal((mode, Said(place.From, place.To, OrMeant(place.From, place.To)), place.Before), (mode, Reported(place, Ignored, mode, Elsewhere), Result(place, Ignored, mode, Elsewhere)));

                // What the report says to write does what the report says of it.
                Assert.Equal((mode, "", place.After), (mode, Reported(place, Ignored + left, mode, Elsewhere), Result(place, Ignored + left, mode, Elsewhere)));
                Assert.Equal((mode, "", place.Before), (mode, Reported(place, Ignored + meant, mode, Elsewhere), Result(place, Ignored + meant, mode, Elsewhere)));
            }
        }

        /// <summary>No declared pair has the member, so the ignore holds nowhere, and is replaced by one that does.</summary>
        [Theory]
        [MemberData(nameof(EachPlace))]
        public void Where_no_declared_pair_has_the_member_the_ignore_is_to_be_replaced(string where)
        {
            var place = Places[where];
            var left = $"[MapIgnore<{place.To}>(\"Number\")] ";
            foreach (var mode in place.IsQuery ? [""] : Modes)
            {
                Assert.Equal((mode, Said(place.From, place.To, Instead), place.Before), (mode, Reported(place, Ignored, mode), Result(place, Ignored, mode)));
                Assert.Equal((mode, "", place.After), (mode, Reported(place, left, mode), Result(place, left, mode)));

                // Beside the one for the pair it says nothing any more.
                Assert.Equal((mode, SaysNothing("Number"), place.After), (mode, Reported(place, Ignored + left, mode), Result(place, Ignored + left, mode)));
            }
        }

        /// <summary>A pair that the class declares is one that the ignore speaks of, wherever an object of it is met.</summary>
        [Theory]
        [MemberData(nameof(EachPlace))]
        public void Where_the_class_declares_the_pair_it_holds(string where)
        {
            var place = Places[where];
            foreach (var mode in place.IsQuery ? [""] : Modes)
            {
                Assert.Equal((mode, "", place.After), (mode, Reported(place, Ignored, mode, $"public partial {place.To} One({place.From} source); "), Result(place, Ignored, mode, $"public partial {place.To} One({place.From} source); ")));
                Assert.Equal((mode, "", place.After), (mode, Reported(place, Ignored + $"[GenerateMap<{place.From}, {place.To}>] ", mode), Result(place, Ignored + $"[GenerateMap<{place.From}, {place.To}>] ", mode)));
            }
        }

        /// <summary>A query is a map of the class, also where it is the only one.</summary>
        [Fact]
        public void What_a_query_makes_is_a_pair_that_the_class_declares()
        {
            Assert.Equal(("", "0"), (Reported(Places["a member inside a query"], "[MapIgnore(\"In\")] ", ""), Result(Places["a member inside a query"], "[MapIgnore(\"In\")] ", "")));
        }

        [Fact]
        public void A_type_that_hosts_its_own_map_is_asked_as_a_mapper_is()
        {
            Assert.Equal((Said("Town", "TownDto", OrMeant("Town", "TownDto"), on: "Out"), "0|7"), Of("[MapIgnore(\"Number\")]"));
            Assert.Equal(("", "0|0"), Of("[MapIgnore(\"Number\")] [MapIgnore<TownDto>(\"Number\")]"));
            Assert.Equal(("", "0|7"), Of("[MapIgnore(\"Number\")] [MapProperty<Town, TownDto>(\"Number\", \"Number\")]"));
            Assert.Equal((SaysNothing("Typo", "Out"), "5|7"), Of("[MapIgnore(\"Typo\")]"));

            static (string, string) Of(string written)
            {
                var source = Types.Replace("namespace Demo;", "using DwarfMapper.Extensions; namespace Demo;", StringComparison.Ordinal) +
                             "public class Into { public int Number { get; set; } = 5; public Town In { get; set; } = new(); } " +
                             $"[GenerateMap<Into, Out>] {written} public partial class Out {{ public int Number {{ get; set; }} public TownDto In {{ get; set; }} = new(); }} ";
                return (Told(source), GeneratorTestHarness.RunProbe(source + "public static class Probe { public static string Run() { var d = new Into().ToOut(); return $\"{d.Number}|{d.In.Number}\"; } }"));
            }
        }

        /// <summary>A parameter that has to be given a value cannot be left out, which the constructor says then.</summary>
        [Theory]
        [InlineData("public partial BayDto Map(Bay h); ", "return $\"{m.Map(new Bay()).In.Number}\";")]
        [InlineData("public partial IQueryable<BayDto> Project(IQueryable<Bay> q); ", "return $\"{m.Project(new[] { new Bay() }.AsQueryable()).First().In.Number}\";")]
        public void A_parameter_of_a_constructor_is_reported(string map, string run)
        {
            var place = new Place(map, run) { Types = "public record TownRow(int Number, int Rest); public class Bay { public Town In { get; set; } = new(); } public class BayDto { public TownRow In { get; set; } = null!; } ", To = "TownRow" };

            Assert.Equal((Said("Town", "TownRow", OrMeant("Town", "TownRow")), "7"), (Reported(place, Ignored, "", Elsewhere), Result(place, Ignored, "", Elsewhere)));
            Assert.Equal((Said("Town", "TownRow", Instead), "7"), (Reported(place, Ignored, ""), Result(place, Ignored, "")));
            Assert.Equal(("", "7"), (Reported(place, Ignored + "[MapProperty<Town, TownRow>(\"Number\", \"Number\")] ", "", Elsewhere), Result(place, Ignored + "[MapProperty<Town, TownRow>(\"Number\", \"Number\")] ", "", Elsewhere)));
            Assert.StartsWith("DWARF079 Error: ", Reported(place, "[MapIgnore<TownRow>(\"Number\")] ", ""), StringComparison.Ordinal);
        }

        /// <summary>A query compares names as <c>NameConvention</c> says at every depth, so what it takes can be spelled otherwise.</summary>
        [Fact]
        public void The_member_that_is_taken_is_named_as_it_is_written()
        {
            var place = new Place("public partial IQueryable<BayDto> Project(IQueryable<Bay> q); ", "return $\"{m.Project(new[] { new Bay() }.AsQueryable()).First().In.Number}\";")
            {
                Types = "public class Quay { public int number_ { get; set; } = 7; } public class QuayDto { public int Number { get; set; } } public class Bay { public Quay In { get; set; } = new(); } public class BayDto { public QuayDto In { get; set; } = new(); } "
            };
            const string flexible = "(NameConvention = NameConvention.Flexible)";

            Assert.Equal((Said("Quay", "QuayDto", OrMeant("Quay", "QuayDto", "number_"), "'Number' is mapped from 'number_' as if nothing were said of it"), "7"), (Reported(place, Ignored, flexible, Elsewhere), Result(place, Ignored, flexible, Elsewhere)));
            Assert.Equal(("", "7"), (Reported(place, Ignored + "[MapProperty<Quay, QuayDto>(\"number_\", \"Number\")] ", flexible, Elsewhere), Result(place, Ignored + "[MapProperty<Quay, QuayDto>(\"number_\", \"Number\")] ", flexible, Elsewhere)));
        }

        /// <summary>What leads from a node to others is set to null. A node that leaves it out keeps what its member starts out with.</summary>
        [Fact]
        public void What_leads_to_other_nodes_is_reported()
        {
            var place = new Place("[FlattenGraph(\"Root\", \"Flat\")] public partial TreeDto Map(Tree t); ", "return $\"{m.Map(new Tree()).Flat[0].Kids is null}\";")
            {
                Types = "public class Node { public List<Node> Kids { get; set; } = new(); } public class Tree { public Node Root { get; set; } = new(); } " +
                        "public class NodeDto { public List<NodeDto>? Kids { get; set; } = new(); } public class TreeDto { public List<NodeDto> Flat { get; set; } = new(); } "
            };

            Assert.Equal((Said("Node", "NodeDto", Instead, "nothing is said of 'Kids'", name: "Kids"), "True"), (Reported(place, "[MapIgnore(\"Kids\")] ", ""), Result(place, "[MapIgnore(\"Kids\")] ", "")));
            Assert.Equal(("", "False"), (Reported(place, "[MapIgnore<NodeDto>(\"Kids\")] ", ""), Result(place, "[MapIgnore<NodeDto>(\"Kids\")] ", "")));
        }

        /// <summary>A node goes by the map of its base only where that one makes what the node becomes.</summary>
        [Fact]
        public void A_node_that_a_map_of_its_base_does_not_speak_for_is_reported()
        {
            var place = new Place("[FlattenGraph(\"Root\", \"Flat\")] public partial BayDto Map(Bay b); public partial BareDto One(Bare b); ", "return $\"{m.Map(new Bay()).Flat[0].Number}\";")
            {
                Types = "public class Bare { public int Number { get; set; } = 7; } public class Leaf : Bare { public List<Leaf> Kids { get; set; } = new(); } public class Bay { public Leaf Root { get; set; } = new(); } " +
                        "public class BareDto { public int Number { get; set; } } public class LeafDto : BareDto { } public class BayDto { public List<LeafDto> Flat { get; set; } = new(); } "
            };

            Assert.Equal((Said("Leaf", "LeafDto", OrMeant("Leaf", "LeafDto")), "7"), (Reported(place, Ignored, ""), Result(place, Ignored, "")));
            Assert.Equal(("", "0"), (Reported(place, Ignored + "[MapIgnore<LeafDto>(\"Number\")] ", ""), Result(place, Ignored + "[MapIgnore<LeafDto>(\"Number\")] ", "")));
            Assert.Equal(("", "7"), (Reported(place, Ignored + "[MapProperty<Leaf, LeafDto>(\"Number\", \"Number\")] ", ""), Result(place, Ignored + "[MapProperty<Leaf, LeafDto>(\"Number\", \"Number\")] ", "")));
        }

        // ── Copies of memory that are asked for ────────────────────────────────────────────────────────────────────

        /// <summary>A copy that is asked for by name is made whatever is said of the pair, and that is reported as ever (DWARF106).</summary>
        [Fact]
        public void An_array_that_is_reinterpreted_is_reported()
        {
            var place = new Place("[Reinterpret(\"A\")] public partial RowDto Map(Row r); ", "return $\"{m.Map(new Row()).A[0].Number}\";") { Types = Rows };
            foreach (var mode in Modes)
            {
                Assert.Equal((mode, Said("Spot", "SpotDto", OrMeant("Spot", "SpotDto")), "7"), (mode, Reported(place, Ignored, mode, Elsewhere), Result(place, Ignored, mode, Elsewhere)));
                Assert.Equal((mode, "", "7"), (mode, Reported(place, Ignored + "[MapProperty<Spot, SpotDto>(\"Number\", \"Number\")] ", mode, Elsewhere), Result(place, Ignored + "[MapProperty<Spot, SpotDto>(\"Number\", \"Number\")] ", mode, Elsewhere)));
                Assert.Equal((mode, "DWARF056,DWARF106"), (mode, Ids(place, "[MapIgnore<SpotDto>(\"Number\")] ", mode)));
            }
        }

        /// <summary>Such a copy goes by the places of the fields, so what a member is given can have another name.</summary>
        [Fact]
        public void What_a_reinterpreted_element_is_given_is_named_as_it_is_written()
        {
            var place = new Place("[Reinterpret(\"A\")] public partial RowDto Map(Row r); public partial FarDto Own(Far f); ", "var d = m.Map(new Row()).A[0]; return $\"{d.X}|{d.Y}\";")
            {
                Types = "public struct Dot { public int X { get; set; } public int Y { get; set; } } public class Row { public Spot[] A { get; set; } = { Spot.New }; } public class RowDto { public Dot[] A { get; set; } = { }; } " +
                        "public class Far { public int X { get; set; } } public class FarDto { public int X { get; set; } } "
            };
            const string left = "[MapIgnore(\"X\")] ";

            Assert.Equal((Said("Spot", "Dot", OrMeant("Spot", "Dot", name: "X"), "'X' is mapped from 'Number' as if nothing were said of it", name: "X"), "7|8"), (Reported(place, left, ""), Result(place, left, "")));
            Assert.Equal(("", "7|8"), (Reported(place, left + "[MapProperty<Spot, Dot>(\"Number\", \"X\")] ", ""), Result(place, left + "[MapProperty<Spot, Dot>(\"Number\", \"X\")] ", "")));
            Assert.Equal("", Ids(place, left + "[MapProperty<Spot, Dot>(\"Number\", \"X\")] [MapProperty<Spot, Dot>(\"Rest\", \"Y\")] ", ""));

            // What it does not do is asked for in vain, which is reported as ever.
            Assert.Equal("DWARF056,DWARF106", Ids(place, "[MapProperty<Spot, Dot>(\"Rest\", \"X\")] ", ""));
        }

        /// <summary>A file is wrong for a while when a line in it has been copied. That is no reason for no map at all to be generated.</summary>
        [Fact]
        public void A_member_that_stands_twice_does_not_end_the_generator()
        {
            var place = new Place("[Reinterpret(\"A\")] public partial LineDto Map(Line l); ", "")
            {
                Types = "public struct Dot { public int Number; public int Rest; } public struct DotDto { public int Number; public int Number; } " +
                        "public class Line { public Dot[] A { get; set; } = { }; } public class LineDto { public DotDto[] A { get; set; } = { }; } "
            };

            Assert.Equal(Said("Dot", "DotDto", Instead), Reported(place, Ignored, ""));
        }

        /// <summary>Another map of the pair can do what the copy does not. Then the directive is not one for nothing.</summary>
        [Fact]
        public void What_a_map_of_the_pair_follows_is_not_lost_beside_a_copy()
        {
            var place = new Place("[Reinterpret(\"A\")] public partial RowDto Map(Row r); public partial List<SpotDto> Map(List<Spot> l); ", "return $\"{m.Map(new Row()).A[0].Number}|{m.Map(new List<Spot> { Spot.New })[0].Number}\";") { Types = Rows };
            const string says = "[MapProperty<Spot, SpotDto>(\"Rest\", \"Number\")] ";

            Assert.Equal(("DWARF106", "7|8"), (Ids(place, says, ""), Result(place, says, "")));
        }

        /// <summary>One pair can be mapped in two ways, and the map that leaves the member out says nothing of the copy that does not.</summary>
        [Fact]
        public void What_one_way_to_make_the_object_leaves_out_is_reported_where_another_gives_it()
        {
            var place = new Place("[Reinterpret(\"A\")] public partial BayDto Map(Bay b); ", "var d = m.Map(new Bay());\n#pragma warning disable CS0612\nreturn $\"{d.In.Number}|{d.A[0].Number}\";")
            {
                Types = "public struct Old { public int Number { get; set; } } public struct OldDto { [Obsolete] public int Number { get; set; } } " +
                        "public class Bay { public Old In { get; set; } = new Old { Number = 7 }; public Old[] A { get; set; } = { new Old { Number = 7 } }; } public class BayDto { public OldDto In { get; set; } public OldDto[] A { get; set; } = { }; } "
            };

            Assert.Equal((Said("Old", "OldDto", Instead), "0|7"), (Reported(place, Ignored, "(IgnoreObsoleteMembers = true)"), Result(place, Ignored, "(IgnoreObsoleteMembers = true)")));
        }

        /// <summary>That the memory is copied whatever is declared for the pair has a report of its own.</summary>
        [Fact]
        public void A_reinterpreted_element_of_a_declared_pair_is_reported_as_one()
        {
            var place = new Place("[Reinterpret(\"A\")] public partial RowDto Map(Row r); public partial SpotDto One(Spot s); ", "return $\"{m.Map(new Row()).A[0].Number}\";") { Types = Rows };

            Assert.Equal(("", "7", "DWARF106"), (Reported(place, Ignored, ""), Result(place, Ignored, ""), Ids(place, Ignored, "")));
        }

        /// <summary>Which field a setter with a body of its own goes by cannot be told, so it is not said that the member is left out.</summary>
        [Fact]
        public void A_member_of_a_reinterpreted_element_that_no_field_stands_for_is_reported()
        {
            var place = new Place("[Reinterpret(\"A\")] public partial RowDto Map(Row r); ", "return $\"{m.Map(new Row()).A[0].Number}\";")
            {
                Types = "public struct Gate { public int At { get; set; } } public struct GateDto { private int _at; public int Number { get => _at; set => _at = value; } } " +
                        "public class Row { public Gate[] A { get; set; } = { new Gate { At = 7 } }; } public class RowDto { public GateDto[] A { get; set; } = { }; } "
            };

            Assert.Equal((Said("Gate", "GateDto", Instead, "nothing is said of 'Number'"), "7"), (Reported(place, Ignored, ""), Result(place, Ignored, "")));
        }

        /// <summary>Arrays that stand inside a struct are copied with it, and their elements have a pair of their own.</summary>
        [Fact]
        public void The_elements_of_an_inline_array_that_is_copied_are_reported()
        {
            var place = new Place("public partial void Map(ReadOnlySpan<Two> from, Span<TwoDto> to); ", "var s = new Two[1]; s[0][1] = Spot.New; var d = new TwoDto[1]; m.Map(s, d); return $\"{d[0][1].Number}\";")
            {
                Types = "[InlineArray(2)] public struct Two { public Spot E; } [InlineArray(2)] public struct TwoDto { public SpotDto E; } "
            };
            foreach (var mode in Modes)
            {
                Assert.Equal((mode, Said("Spot", "SpotDto", OrMeant("Spot", "SpotDto")), "7"), (mode, Reported(place, Ignored, mode, Elsewhere), Result(place, Ignored, mode, Elsewhere)));
                Assert.Equal((mode, Said("Spot", "SpotDto", Instead), "7"), (mode, Reported(place, Ignored, mode), Result(place, Ignored, mode)));
                Assert.Equal((mode, "", "7"), (mode, Reported(place, Ignored + "[MapProperty<Spot, SpotDto>(\"Number\", \"Number\")] ", mode, Elsewhere), Result(place, Ignored + "[MapProperty<Spot, SpotDto>(\"Number\", \"Number\")] ", mode, Elsewhere)));

                // Its one field stands for all of them and is no member of an object, and such an array is copied whole or not at all.
                Assert.Equal((mode, SaysNothing("E")), (mode, Reported(place, "[MapIgnore(\"E\")] ", mode)));
                Assert.Contains("DWARF121 Error: ", Reported(place, "[MapIgnore<SpotDto>(\"Number\")] ", mode), StringComparison.Ordinal);
            }
        }

        /// <summary>Where nothing nests, a copy is the one way to map such an array, and with a directive for the pair there is none.</summary>
        [Fact]
        public void An_array_that_is_copied_where_nothing_nests_is_reported()
        {
            var place = new Place("public partial RowDto Map(Row r); ", "return $\"{m.Map(new Row()).A[0].Number}\";") { Types = Rows };
            const string alone = "(AutoNest = false)";

            Assert.Equal((Said("Spot", "SpotDto", OrMeant("Spot", "SpotDto")), "7"), (Reported(place, Ignored, alone, Elsewhere), Result(place, Ignored, alone, Elsewhere)));
            Assert.Equal(("", "7"), (Reported(place, Ignored + "[MapProperty<Spot, SpotDto>(\"Number\", \"Number\")] ", alone, Elsewhere), Result(place, Ignored + "[MapProperty<Spot, SpotDto>(\"Number\", \"Number\")] ", alone, Elsewhere)));
            Assert.Contains("DWARF005", Ids(place, "[MapIgnore<SpotDto>(\"Number\")] ", alone), StringComparison.Ordinal);
        }

        /// <summary>That a member is meant as it is changes nothing in the object, so the elements are mapped as before: with one copy, where they were.</summary>
        [Theory]
        [InlineData("[MapProperty<Spot, SpotDto>(\"Number\", \"Number\")] ", true)]
        [InlineData("[MapProperty<Spot, SpotDto>(\"Number\", \"Number\")] [MapProperty<Spot, SpotDto>(\"Rest\", \"Rest\")] ", true)]
        [InlineData("[MapProperty<Spot, SpotDto>(\"Rest\", \"Number\")] [MapProperty<Spot, SpotDto>(\"Number\", \"Rest\")] ", false)]
        [InlineData("[MapProperty<Spot, SpotDto>(\"Number\", \"Number\", Use = nameof(Twice))] ", false)]
        [InlineData("[MapProperty<Spot, SpotDto>(\"Number\", \"Number\", When = nameof(Never))] ", false)]
        [InlineData("[MapProperty<Spot, SpotDto>(\"Number\", \"Number\")] [MapIgnore<SpotDto>(\"Rest\")] ", false)]
        public void A_directive_that_says_what_a_copy_does_costs_no_copy(string onClass, bool isAsBefore)
        {
            foreach (var map in new[] { "public partial SpotDto[] Map(Spot[] l); ", "public partial List<SpotDto> Map(List<Spot> l); ", "public partial void Map(ReadOnlySpan<Spot> from, Span<SpotDto> to); " })
            foreach (var mode in Modes)
            {
                var place = new Place(map + "private static int Twice(int n) => 2 * n; private static bool Never(object a) => false; ", "");
                var before = GeneratorTestHarness.Run(Mapper(place, "", mode, "")).GeneratedSource;

                Assert.True(mode.Length > 0 || before.Contains("MemoryMarshal.", StringComparison.Ordinal), map);
                Assert.Equal((map, mode, ""), (map, mode, Told(Mapper(place, onClass, mode, ""))));
                Assert.Equal((map, mode, isAsBefore), (map, mode, GeneratorTestHarness.Run(Mapper(place, onClass, mode, "")).GeneratedSource == before));
            }
        }

        /// <summary>What such a directive says besides is followed, or reported, by the map of the elements.</summary>
        [Theory]
        [InlineData("NullSubstitute = 5", "", "5")]
        [InlineData("AllowNull = true", "DWARF116", "")]
        [InlineData("KeepDefault = true", "DWARF116", "")]
        public void What_a_directive_says_besides_costs_the_copy(string besides, string ids, string value)
        {
            var place = new Place("public partial List<SlotDto> Map(List<Slot> l); ", "return $\"{m.Map(new List<Slot> { new() })[0].Number}\";")
            {
                Types = "public struct Slot { public int? Number { get; set; } public int Rest { get; set; } } public struct SlotDto { public int? Number { get; set; } public int Rest { get; set; } } "
            };
            var onClass = $"[MapProperty<Slot, SlotDto>(\"Number\", \"Number\", {besides})] ";

            Assert.Equal((besides, ids, value), (besides, Ids(place, onClass, ""), Result(place, onClass, "")));
            Assert.Equal(("", ""), (Ids(place, "", ""), Result(place, "", "")));
        }

        /// <summary>Structs that differ in what they hold are no copies of one another, and nothing is asked of their fields by their places.</summary>
        [Theory]
        [InlineData("public partial List<FewDto> Map(List<Few> l); ", "return $\"{m.Map(new List<Few> { new() { Number = 7 } })[0].Rest}\";")]
        [InlineData("public partial FewDto[] Map(Few[] l); ", "return $\"{m.Map(new[] { new Few { Number = 7 } })[0].Rest}\";")]
        [InlineData("public partial void Map(ReadOnlySpan<Few> from, Span<FewDto> to); ", "var d = new FewDto[1]; m.Map(new[] { new Few { Number = 7 } }, d); return $\"{d[0].Rest}\";")]
        public void A_directive_for_a_struct_with_more_members_than_its_source_is_followed(string map, string run)
        {
            var place = new Place(map, run)
            {
                Types = "public struct Few { public int Number { get; set; } } public struct FewDto { public int Number { get; set; } public int Rest { get; set; } } "
            };
            const string onClass = "[MapProperty<Few, FewDto>(\"Number\", \"Number\")] [MapProperty<Few, FewDto>(\"Number\", \"Rest\")] ";

            Assert.Equal(("", "7"), (Ids(place, onClass, ""), Result(place, onClass, "")));
        }

        /// <summary>A member of a struct inside the elements is none of theirs, though it is copied with them.</summary>
        [Fact]
        public void A_directive_for_what_a_struct_inside_has_is_refused()
        {
            Assert.Equal("DWARF008", Ids(Places["a struct inside one that is copied"], "[MapProperty<Case, CaseDto>(\"Number\", \"Number\")] ", ""));
        }

        /// <summary>One that names what is not there, or a member twice, is as wrong as anywhere else.</summary>
        [Theory]
        [InlineData("[MapProperty<Spot, SpotDto>(\"Typo\", \"Typo\")] ", "DWARF008")]
        [InlineData("[MapProperty<Spot, SpotDto>(\"number\", \"number\")] ", "DWARF008")]
        [InlineData("[MapProperty<Spot, SpotDto>(\"Typo\", \"Number\")] ", "DWARF009")]
        [InlineData("[MapProperty<Spot, SpotDto>(\"Number\", \"Number\")] [MapProperty<Spot, SpotDto>(\"Number\", \"Number\")] ", "DWARF011")]
        [InlineData("[MapProperty<Spot, SpotDto>(\"Number\", \"Number\")] [MapProperty<Spot, SpotDto>(\"Rest\", \"Number\")] ", "DWARF011")]
        public void A_directive_that_is_wrong_is_refused_where_a_copy_would_do(string onClass, string id)
        {
            Assert.Equal((onClass, id), (onClass, Ids(new Place("public partial SpotDto[] Map(Spot[] l); ", ""), onClass, "")));
        }

        // ── Where nothing is to be said ────────────────────────────────────────────────────────────────────────────

        /// <summary>What the class says of the pair is the answer for the member, whatever it is.</summary>
        [Theory]
        [InlineData("a member", "[MapProperty<Town, TownDto>(\"Rest\", \"Number\")] ", "8")]
        [InlineData("a member", "[MapValue<TownDto>(\"Number\", 42)] ", "42")]
        [InlineData("a member inside a query", "[MapProperty<Town, TownDto>(\"Rest\", \"Number\")] ", "8")]
        [InlineData("a member inside a query", "[MapValue<TownDto>(\"Number\", 42)] ", "42")]
        [InlineData("a list that is copied", "[MapProperty<Spot, SpotDto>(\"Rest\", \"Number\")] ", "8")]
        [InlineData("a list that is copied", "[MapValue<SpotDto>(\"Number\", 42)] ", "42")]
        public void What_is_said_of_the_pair_is_the_answer(string where, string says, string value)
        {
            var place = Places[where];

            Assert.Equal(("", value), (Reported(place, Ignored + says, "", Elsewhere), Result(place, Ignored + says, "", Elsewhere)));
            Assert.Equal((SaysNothing("Number"), value), (Reported(place, Ignored + says, ""), Result(place, Ignored + says, "")));
        }

        /// <summary>A member that is given nothing anyway is left out as the class says.</summary>
        [Theory]
        [InlineData("an obsolete member", "(IgnoreObsoleteMembers = true)", "public class Bay { public Old In { get; set; } = new(); } public class Old { public int Number { get; set; } = 7; } public class BayDto { public OldDto In { get; set; } = new(); } public class OldDto { [Obsolete] public int Number { get; set; } }",
            "public partial BayDto Map(Bay b); ", "\n#pragma warning disable CS0612\nreturn $\"{m.Map(new Bay()).In.Number}\";", "0")]
        [InlineData("an obsolete member inside a query", "(IgnoreObsoleteMembers = true)", "public class Bay { public Old In { get; set; } = new(); } public class Old { public int Number { get; set; } = 7; } public class BayDto { public OldDto In { get; set; } = new(); } public class OldDto { [Obsolete] public int Number { get; set; } }",
            "public partial IQueryable<BayDto> Project(IQueryable<Bay> b); ", "\n#pragma warning disable CS0612\nreturn $\"{m.Project(new[] { new Bay() }.AsQueryable()).First().In.Number}\";", "0")]
        [InlineData("a parameter that has a default", "", "public class Bay { public Bare In { get; set; } = new(); } public class Bare { public int Rest { get; set; } = 8; } public class BayDto { public BareRow In { get; set; } = null!; } public record BareRow(int Rest, int Number = 3);",
            "public partial BayDto Map(Bay b); ", "return $\"{m.Map(new Bay()).In.Number}\";", "3")]
        [InlineData("a member that a query does not set", "", "public class Bay { public Town In { get; set; } = new(); } public class BayDto { public SumDto In { get; set; } = new(); } public class SumDto { public int Rest { get; set; } public int Number => 9; }",
            "public partial IQueryable<BayDto> Project(IQueryable<Bay> b); ", "return $\"{m.Project(new[] { new Bay() }.AsQueryable()).First().In.Number}\";", "9")]
        [InlineData("a member of a node that the source does not have", "", "public class Bare { public List<Bare> Kids { get; set; } = new(); } public class Bay { public Bare Root { get; set; } = new(); } public class BareDto { public int Number { get; set; } = 3; } public class BayDto { public List<BareDto> Flat { get; set; } = new(); }",
            "[FlattenGraph(\"Root\", \"Flat\")] public partial BayDto Map(Bay b); ", "return $\"{m.Map(new Bay()).Flat[0].Number}\";", "3")]
        [InlineData("a node whose base has a map", "", "public class Bare { public int Number { get; set; } = 7; } public class Leaf : Bare { public List<Leaf> Kids { get; set; } = new(); } public class Bay { public Leaf Root { get; set; } = new(); } public class BareDto { public int Number { get; set; } } public class LeafDto : BareDto { } public class BayDto { public List<LeafDto> Flat { get; set; } = new(); }",
            "[FlattenGraph(\"Root\", \"Flat\")] public partial BayDto Map(Bay b); public partial LeafDto One(Bare b); ", "return $\"{m.Map(new Bay()).Flat[0].Number}\";", "0")]
        [InlineData("a computed member of a copy", "", "public struct Dot { public int A { get; set; } public int Number => A; } public struct DotDto { public int A { get; set; } public int Number => 2 * A; }",
            "public partial DotDto[] Map(Dot[] l); ", "return $\"{m.Map(new[] { new Dot { A = 2 } })[0].Number}\";", "4")]
        [InlineData("a struct that is copied as it is inside another", "", "public struct Case { public Spot In { get; set; } } public struct CaseDto { public Spot In { get; set; } }",
            "public partial CaseDto[] Map(Case[] l); ", "return $\"{m.Map(new[] { new Case { In = Spot.New } })[0].In.Number}\";", "7")]
        [InlineData("an object that is handed over", "", "public class Bay { public Town In { get; set; } = new(); } public class BayDto { public Town In { get; set; } = new(); }",
            "public partial BayDto Map(Bay b); ", "return $\"{m.Map(new Bay()).In.Number}\";", "7")]
        [InlineData("an object that is made by hand", "", "", "public partial HomeDto Map(Home h); private static TownDto Make(Town t) => new() { Number = 9 }; ", "return $\"{m.Map(new Home()).In.Number}\";", "9")]
        public void What_nothing_is_given_or_nothing_maps_is_not_reported(string what, string mode, string types, string map, string run, string value)
        {
            var place = new Place(map, run) { Types = types + " " };

            Assert.Equal((what, "", value), (what, Reported(place, Ignored, mode, Elsewhere), Result(place, Ignored, mode, Elsewhere)));
        }

        /// <summary>The members that a <c>[Flatten]</c> fills are the declared object's own.</summary>
        [Fact]
        public void A_flattened_leaf_is_left_out()
        {
            var place = new Place("[Flatten(\"In\")] public partial FlatDto Map(Home h); ", "var d = m.Map(new Home()); return $\"{d.Number}|{d.Rest}\";") { Types = "public class FlatDto { public int Number { get; set; } public int Rest { get; set; } } " };

            Assert.Equal(("", "0|8"), (Reported(place, Ignored, ""), Result(place, Ignored, "")));
        }

        // ── A name that nothing has ────────────────────────────────────────────────────────────────────────────────

        /// <summary>It was reported in no class with a map of a collection or a dispatch, since what those lead to could not be told.</summary>
        [Theory]
        [InlineData("a map", "public partial HomeDto Map(Home h); ", "")]
        [InlineData("a list", "public partial List<TownDto> Map(List<Town> l); ", "")]
        [InlineData("a dispatch", "[MapDerivedType<Circle, CircleDto>] public partial ShapeDto Map(Shape s); ", Shapes)]
        [InlineData("a span", "public partial void Map(ReadOnlySpan<Town> from, Span<TownDto> to); ", "")]
        [InlineData("a stream", "public partial IAsyncEnumerable<TownDto> Map(IAsyncEnumerable<Town> s); ", "")]
        [InlineData("an update", "public partial void Put(Home h, HomeDto d); ", "")]
        [InlineData("a query", "public partial IQueryable<HomeDto> Project(IQueryable<Home> q); ", "")]
        [InlineData("a graph", "[FlattenGraph(\"Root\", \"Flat\")] public partial TreeDto Map(Tree t); ", Nodes)]
        public void A_name_that_no_object_has_is_reported(string beside, string map, string types)
        {
            var place = new Place(map, "") { Types = types };

            Assert.Equal((beside, SaysNothing("Typo")), (beside, Reported(place, "[MapIgnore(\"Typo\")] ", "")));
            Assert.Equal((beside, SaysNothing("number")), (beside, Reported(place, "[MapIgnore(\"number\")] ", "")));
            Assert.Equal((beside, SaysNothing("In.Number")), (beside, Reported(place, "[MapIgnore(\"In.Number\")] ", "")));
            Assert.Equal((beside, SaysNothing("Typo")), (beside, Reported(place, "[MapIgnore(\"Typo\")] [MapIgnore(\"Typo\")] ", "")));
        }

        /// <summary>The list that holds the objects has a member of the name as well. Nothing is mapped by that one.</summary>
        [Theory]
        [InlineData("public partial List<CrowdDto> Map(List<Crowd> l); ", "")]
        [InlineData("", "[GenerateMap<List<Crowd>, List<CrowdDto>>] ")]
        public void The_members_of_a_collection_are_not_what_is_ignored(string map, string onClass)
        {
            var place = new Place(map, "return $\"{m.Map(new List<Crowd> { new() })[0].Count}\";") { Types = "public class Crowd { public int Count { get; set; } = 7; } public class CrowdDto { public int Count { get; set; } } ", OnClass = onClass };

            Assert.Equal((Said("Crowd", "CrowdDto", Instead, "'Count' is mapped from 'Count' as if nothing were said of it", name: "Count"), "7"), (Reported(place, "[MapIgnore(\"Count\")] ", ""), Result(place, "[MapIgnore(\"Count\")] ", "")));
            Assert.Equal(SaysNothing("Capacity"), Reported(place, "[MapIgnore(\"Capacity\")] ", ""));
        }

        /// <summary>Neither are those of anything else that is made whole.</summary>
        [Theory]
        [InlineData("Comparer", "public partial Dictionary<string, TownDto> Map(Dictionary<string, Town> l); ", "")]
        [InlineData("Length", "public partial TownDto[] Map(Town[] l); ", "")]
        [InlineData("Length", "public partial string Map(int number); ", "")]
        [InlineData("Year", "public partial DateTime Map(string text); ", "")]
        [InlineData("Length", "", "[GenerateMap<int, string>] ")]
        [InlineData("Provider", "public partial IQueryable<TownDto> Project(IQueryable<Town> q); ", "")]
        public void The_members_of_what_is_made_whole_are_not_what_is_ignored(string name, string map, string onClass)
        {
            Assert.Equal((map, SaysNothing(name)), (map, Reported(new Place(map, "") { OnClass = onClass }, $"[MapIgnore(\"{name}\")] ", "")));
        }

        /// <summary>A pair that is declared has the member, whether or not its map can be made.</summary>
        [Fact]
        public void One_for_a_declared_pair_that_is_refused_is_not_reported()
        {
            var place = new Place("public partial TallDto Map(Town t); ", "") { Types = "public class TallDto { public TallDto(int height) { } public int Number { get; set; } } " };

            Assert.StartsWith("DWARF024 Error: ", Assert.Single(Reported(place, Ignored, "").Split('\n')), StringComparison.Ordinal);
        }

        // ── What was refused ───────────────────────────────────────────────────────────────────────────────────────

        /// <summary>The ignore would have answered for the member. That it is not asked is said beside the refusal.</summary>
        [Theory]
        [InlineData("a member that the source does not have", "Bare", "BareDto", "public partial BayDto Map(Bay b); ", "DWARF001 Error: Destination member 'Number' ")]
        [InlineData("the same inside a query", "Bare", "BareDto", "public partial IQueryable<BayDto> Project(IQueryable<Bay> b); ", "DWARF001 Error: Destination member 'In.Number' ")]
        [InlineData("a member that cannot be set", "Town", "SumDto", "public partial BayDto Map(Bay b); ", "DWARF007 Error: Destination member 'Number' ")]
        [InlineData("a parameter that the source does not have", "Bare", "BareRow", "public partial BayDto Map(Bay b); ", "DWARF024 Error: Constructor parameter 'Number' ")]
        [InlineData("the same parameter inside a query", "Bare", "BareRow", "public partial IQueryable<BayDto> Project(IQueryable<Bay> b); ", "DWARF024 Error: Constructor parameter 'In.Number' ")]
        [InlineData("an object that cannot be made", "Town", "TallDto", "public partial BayDto Map(Bay b); ", "DWARF024 Error: Constructor parameter 'height' ")]
        public void One_that_a_refused_object_was_in_need_of_is_reported_beside_the_refusal(string what, string from, string to, string map, string refusal)
        {
            var place = new Place(map, "")
            {
                Types = "public class Bare { public int Rest { get; set; } = 8; } public class BareDto { public int Rest { get; set; } public int Number { get; set; } } public record BareRow(int Rest, int Number); public class SumDto { public int Rest { get; set; } public int Number => 9; } " +
                        $"public class TallDto {{ public TallDto(int height) {{ }} public int Number {{ get; set; }} }} public class Bay {{ public {from} In {{ get; set; }} = new(); }} public class BayDto {{ public {to} In {{ get; set; }} = null!; }} "
            };
            var reported = Reported(place, Ignored, "", Elsewhere).Split('\n');

            Assert.StartsWith(refusal, reported[0], StringComparison.Ordinal);
            Assert.Equal((what, Said(from, to, "", "nothing is said of 'Number'")), (what, Assert.Single(reported.Skip(1))));
        }

        /// <summary>What a map that was refused would have led to is not known, and why it was refused is said.</summary>
        [Theory]
        [InlineData("a declared map", "public partial TallDto Map(Home h); ", "")]
        [InlineData("a map inside another", "public partial BayDto Map(Bay b); ", "")]
        [InlineData("a query", "public partial IQueryable<TallDto> Project(IQueryable<Home> q); ", "")]
        [InlineData("a generated pair", "", "[GenerateMap<Home, TallDto>] ")]
        public void One_that_could_be_for_what_a_refused_map_leads_to_is_not_reported(string what, string map, string onClass)
        {
            var place = new Place(map, "")
            {
                Types = "public class TallDto { public TallDto(int height) { } public TownDto In { get; set; } = new(); } public class Bay { public Home At { get; set; } = new(); } public class BayDto { public TallDto At { get; set; } = null!; } ",
                OnClass = onClass
            };

            foreach (var written in new[] { Ignored, "[MapIgnore(\"Typo\")] " })
                Assert.StartsWith((what, "DWARF024 Error: ").ToString()[..^1], (what, Assert.Single(Reported(place, written, "").Split('\n'))).ToString(), StringComparison.Ordinal);
        }

        /// <summary>A map that misses a member was worked out all the same, and that the ignore has a wrong name can be why it is missed.</summary>
        [Theory]
        [InlineData("public partial TownDto Map(Bare b); ", "DWARF001 Error: Destination member 'Number' ")]
        [InlineData("public partial SumDto Map(Town t); ", "DWARF007 Error: Destination member 'Number' ")]
        public void One_that_names_nothing_is_reported_beside_a_member_that_it_could_be_meant_for(string map, string refusal)
        {
            var place = new Place(map, "") { Types = "public class Bare { public int Rest { get; set; } } public class SumDto { public int Rest { get; set; } public int Number => 9; } " };
            var reported = Reported(place, "[MapIgnore(\"Numbr\")] ", "").Split('\n');

            Assert.StartsWith(refusal, reported[0], StringComparison.Ordinal);
            Assert.Equal(SaysNothing("Numbr"), Assert.Single(reported.Skip(1)));
        }

        // ── How often, and where ───────────────────────────────────────────────────────────────────────────────────

        /// <summary>Once for each name and each pair, whatever leads to its objects.</summary>
        [Fact]
        public void Each_pair_is_reported_once()
        {
            var place = new Place("public partial ManyDto Map(Many m); public partial List<TownDto> Map(List<Town> l); public partial IQueryable<ManyDto> Project(IQueryable<Many> q); public partial HomeDto Map(Home h); public partial SpotDto[] Map(Spot[] l); public partial List<SpotDto> Map(List<Spot> l); ", "") { Types = Many };

            Assert.Equal(string.Join("\n", Said("Spot", "SpotDto", Instead), Said("Town", "TownDto", Instead)), Reported(place, Ignored + Ignored, ""));
        }

        /// <summary>Two instances of one type differ in what may be null alone, and a directive for the pair cannot tell them apart.</summary>
        [Fact]
        public void Two_annotations_of_one_pair_are_one_pair()
        {
            var place = new Place("public partial TubDto Map(Tub t); ", "") { Types = "public class Crate<T> { public int Number { get; set; } = 7; public T? Of { get; set; } } public class CrateDto { public int Number { get; set; } } public class Tub { public Crate<string> A { get; set; } = new(); public Crate<string?> B { get; set; } = new(); } public class TubDto { public CrateDto A { get; set; } = new(); public CrateDto B { get; set; } = new(); } " };

            Assert.Equal(Said("Crate<string>", "CrateDto", Instead), Reported(place, Ignored, ""));
        }

        [Fact]
        public void Each_one_is_reported_at_the_place_where_it_stands()
        {
            var source = Mapper(Places["a member"], "[MapIgnore(\"Typo\")]\n[MapIgnore(\"Rest\"), MapIgnore(\"Number\")]\n", "", "");

            Assert.Equal(["DWARF090 MapIgnore(\"Number\")]", "DWARF090 MapIgnore(\"Rest\"), MapIgnore(\"Number\")]", "DWARF095 MapIgnore(\"Typo\")]"],
                GeneratorTestHarness.Run(source).Diagnostics.Where(d => d.Id is "DWARF090" or "DWARF095").Select(d => d.Id + " " + source[d.Location.SourceSpan.Start..].Split('\n')[0]).Order(StringComparer.Ordinal));
        }

        private static string Reported(Place place, string onClass, string mode, string more = "")
        {
            return Told(Mapper(place, onClass, mode, more));
        }

        private static string Told(string source)
        {
            return string.Join("\n", GeneratorTestHarness.Run(source).Diagnostics
                                                         .Where(d => d.Id is "DWARF056" or "DWARF090" or "DWARF095" || d.Severity == DiagnosticSeverity.Error)
                                                         .Select(d => d.Id + " " + d.Severity + ": " + d.GetMessage(CultureInfo.InvariantCulture))
                                                         .Order(StringComparer.Ordinal));
        }

        /// <summary>The ids of everything that is reported, but for what is about the shape of a type.</summary>
        private static string Ids(Place place, string onClass, string mode)
        {
            return string.Join(",", GeneratorTestHarness.Run(Mapper(place, onClass, mode, "")).Diagnostics.Select(d => d.Id).Where(id => id is not ("DWARF078" or "DWARF101" or "DWARF103")).Distinct().Order(StringComparer.Ordinal));
        }

        private static string Result(Place place, string onClass, string mode, string more = "")
        {
            return GeneratorTestHarness.RunProbe(Mapper(place, onClass, mode, more) + " public static class Probe { public static string Run() { var m = new M(); " + place.Run + " } }");
        }

        private static string Mapper(Place place, string onClass, string mode, string more)
        {
            return Types + place.Types + "[DwarfMapper" + mode + "] " + place.OnClass + onClass + " public partial class M { " + place.Map + more + " }";
        }
    }
}
