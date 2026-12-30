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
    ///     With <c>AutoMatchMembers = false</c> a name decides nothing. That held for the members of a pair that the class declares. Any other
    ///     object, one that a member, a list or an arm leads to, was mapped by its names as if the option had not been set, and so were the
    ///     parameters of a constructor and the parts of a <c>[Flatten]</c> (round 37, S-01).
    /// </summary>
    public class ExplicitOnlyHoldsForEveryPairTests
    {
        private const string Types = """
                                     #nullable enable
                                     using System; using System.Collections.Generic; using System.Linq; using System.Runtime.CompilerServices; using System.Threading.Tasks; using DwarfMapper;
                                     namespace Demo;
                                     public class Town { public int Number { get; set; } = 7; public int Rest { get; set; } = 8; }
                                     public class TownDto { public int Number { get; set; } public int Rest { get; set; } }
                                     public class Home { public Town In { get; set; } = new(); }
                                     public class HomeDto { public TownDto In { get; set; } = new(); }
                                     public struct Spot { public int Number { get; set; } public int Rest { get; set; } public static Spot New => new() { Number = 7, Rest = 8 }; }
                                     public struct SpotDto { public int Number { get; set; } public int Rest { get; set; } }
                                     public static class Say { public static string It(params object[] all) => string.Join(",", all.Select(o => $"{Of(o, "Number")}|{Of(o, "Rest")}")); private static object? Of(object o, string name) => o.GetType().GetProperty(name)!.GetValue(o); }

                                     """;

        private static readonly string[] Modes = ["", ", ReferenceHandling = ReferenceHandlingStrategy.Preserve", ", OnCycle = OnCycleStrategy.SetNull"];

        /// <summary>Where a mapper makes an object of a pair that its class does not declare. What holds the object is named by directives.</summary>
        /// <param name="Map">What the class declares.</param>
        /// <param name="Run">Gives the numbers that the object has.</param>
        private sealed record Place(string Map, string Run)
        {
            public string Types { get; init; } = "";

            public string OnClass { get; init; } = "";

            public string From { get; init; } = "Town";

            public string To { get; init; } = "TownDto";

            /// <summary>How many of them there are.</summary>
            public int Times { get; init; } = 1;

            /// <summary>What a query puts in front of the names of its members, and <see langword="null" /> where there is none. It is written for no other mode.</summary>
            public string? InAQuery { get; init; }

            /// <summary>Whether their memory is copied as one block.</summary>
            public bool IsCopied { get; init; }

            public string Each(string numbers) => string.Join(",", Enumerable.Repeat(numbers, Times));
        }

        private const string Many = "public class Many { public List<Town> L { get; set; } = new() { new() }; public Town[] A { get; set; } = { new() }; public List<List<Town>> D { get; set; } = new() { new() { new() } }; } " +
                                    "public class ManyDto { public List<TownDto> L { get; set; } = new(); public TownDto[] A { get; set; } = { }; public List<List<TownDto>> D { get; set; } = new(); } ";

        private const string OfMany = "[MapProperty(\"L\", \"L\")] [MapProperty(\"A\", \"A\")] [MapProperty(\"D\", \"D\")] ";

        private const string OfIn = "[MapProperty(\"In\", \"In\")] ";

        private const string Shapes = "public abstract class Shape { public int Rest { get; set; } = 8; } public class Circle : Shape { public int Number { get; set; } = 7; } " +
                                      "public abstract class ShapeDto { public int Rest { get; set; } } public class CircleDto : ShapeDto { public int Number { get; set; } } ";

        private const string Nodes = "public class Node { public int Number { get; set; } = 7; public int Rest { get; set; } = 8; public List<Node> Kids { get; set; } = new(); } public class Tree { public Node Root { get; set; } = new(); } " +
                                     "public class NodeDto { public int Number { get; set; } public int Rest { get; set; } } public class TreeDto { public List<NodeDto> Flat { get; set; } = new(); } ";

        private const string Rows = "public class Row { public Spot[] A { get; set; } = { Spot.New }; } public class RowDto { public SpotDto[] A { get; set; } = { }; } ";

        private static readonly Dictionary<string, Place> Places = new(StringComparer.Ordinal)
        {
            ["a member"] = new Place(OfIn + "public partial HomeDto Map(Home h); ", "return Say.It(m.Map(new Home()).In);"),
            ["what collections hold"] = new Place(OfMany + "public partial ManyDto Map(Many h); ", "var d = m.Map(new Many()); return Say.It(d.L[0], d.A[0], d.D[0][0]);") { Types = Many, Times = 3 },
            ["the values of a dictionary"] = new Place("[MapProperty(\"V\", \"V\")] public partial BookDto Map(Book h); ", "return Say.It(m.Map(new Book()).V[\"a\"]);")
            {
                Types = "public class Book { public Dictionary<string, Town> V { get; set; } = new() { [\"a\"] = new() }; } public class BookDto { public Dictionary<string, TownDto> V { get; set; } = new(); } "
            },
            ["an object two levels down"] = new Place("[MapProperty(\"At\", \"At\")] public partial StreetDto Map(Street h); ", "return Say.It(m.Map(new Street()).At.In);")
            {
                Types = "public class Street { public Home At { get; set; } = new(); } public class StreetDto { public HomeDto At { get; set; } = new(); } ",
                OnClass = "[MapProperty<Home, HomeDto>(\"In\", \"In\")] "
            },
            ["an object inside what is updated"] = new Place(OfIn + "public partial void Put(Home h, HomeDto d); ", "var d = new HomeDto(); m.Put(new Home(), d); return Say.It(d.In);"),
            ["an arm"] = new Place("[MapDerivedType<Circle, CircleDto>] public partial ShapeDto Map(Shape s); ", "return Say.It(m.Map(new Circle()));") { Types = Shapes, From = "Circle", To = "CircleDto" },
            ["the elements of a list"] = new Place("public partial List<TownDto> Map(List<Town> l); ", "return Say.It(m.Map(new List<Town> { new() })[0]);"),
            ["the elements of a span"] = new Place("public partial void Map(ReadOnlySpan<Town> from, Span<TownDto> to); ", "var d = new TownDto[1]; m.Map(new[] { new Town() }, d); return Say.It(d[0]);"),
            ["the elements of a stream"] = new Place("public partial IAsyncEnumerable<TownDto> Map(IAsyncEnumerable<Town> s); ",
                "return Say.It(m.Map(Of()).ToBlockingEnumerable().First()); static async IAsyncEnumerable<Town> Of() { await Task.Yield(); yield return new Town(); }"),
            ["a member of a generated pair"] = new Place("", "return Say.It(m.Map(new Home()).In);") { OnClass = "[GenerateMap<Home, HomeDto>] [MapProperty<Home, HomeDto>(\"In\", \"In\")] " },
            ["the elements of a generated pair"] = new Place("", "return Say.It(m.Map(new List<Town> { new() })[0]);") { OnClass = "[GenerateMap<List<Town>, List<TownDto>>] " },
            ["a member inside a query"] = new Place(OfIn + "public partial IQueryable<HomeDto> Project(IQueryable<Home> q); ", "return Say.It(m.Project(new[] { new Home() }.AsQueryable()).First().In);") { InAQuery = "In." },
            ["what collections hold inside a query"] = new Place(OfMany + "public partial IQueryable<ManyDto> Project(IQueryable<Many> q); ",
                "var d = m.Project(new[] { new Many() }.AsQueryable()).First(); return Say.It(d.L[0], d.A[0], d.D[0][0]);") { Types = Many, Times = 3, InAQuery = "L." },
            ["a node"] = new Place("[FlattenGraph(\"Root\", \"Flat\")] public partial TreeDto Map(Tree t); ", "return Say.It(m.Map(new Tree()).Flat[0]);") { Types = Nodes, From = "Node", To = "NodeDto" },
            ["a node that an arm makes"] = new Place("[FlattenGraph(\"Root\", \"Flat\")] [MapDerivedType<Leaf, LeafDto>] public partial WoodDto Map(Wood t); ", "return Say.It(m.Map(new Wood()).Flat[0]);")
            {
                Types = "public abstract class Part { public int Rest { get; set; } = 8; public List<Part> Kids { get; set; } = new(); } public class Leaf : Part { public int Number { get; set; } = 7; } public class Wood { public Part Root { get; set; } = new Leaf(); } " +
                        "public abstract class PartDto { public int Rest { get; set; } } public class LeafDto : PartDto { public int Number { get; set; } } public class WoodDto { public List<PartDto> Flat { get; set; } = new(); } ",
                From = "Leaf",
                To = "LeafDto"
            },
            ["an array that is copied"] = new Place("[MapProperty(\"A\", \"A\")] public partial RowDto Map(Row r); ", "return Say.It(m.Map(new Row()).A[0]);") { Types = Rows, From = "Spot", To = "SpotDto", IsCopied = true },
            ["a list that is copied"] = new Place("public partial List<SpotDto> Map(List<Spot> l); ", "return Say.It(m.Map(new List<Spot> { Spot.New })[0]);") { From = "Spot", To = "SpotDto", IsCopied = true },
            ["a span that is copied"] = new Place("public partial void Map(ReadOnlySpan<Spot> from, Span<SpotDto> to); ", "var d = new SpotDto[1]; m.Map(new[] { Spot.New }, d); return Say.It(d[0]);") { From = "Spot", To = "SpotDto", IsCopied = true },
            ["a struct inside one that is copied"] = new Place("public partial CaseDto[] Map(Case[] l); ", "var d = m.Map(new[] { new Case { In = Spot.New, Maybe = Spot.New } }); return Say.It(d[0].In, d[0].Maybe!.Value);")
            {
                Types = "public struct Case { public Spot In { get; set; } public Spot? Maybe { get; set; } } public struct CaseDto { public SpotDto In { get; set; } public SpotDto? Maybe { get; set; } } ",
                OnClass = "[MapProperty<Case, CaseDto>(\"In\", \"In\")] [MapProperty<Case, CaseDto>(\"Maybe\", \"Maybe\")] ",
                From = "Spot",
                To = "SpotDto",
                Times = 2,
                IsCopied = true
            }
        };

        public static TheoryData<string> EachPlace()
        {
            var names = new TheoryData<string>();
            foreach (var name in Places.Keys)
                names.Add(name);
            return names;
        }

        private static string Refused(string member, string remedy, string kind = "Destination member")
        {
            return $"DWARF072 Error: {kind} {member} has a same-named source member, but this mapper is explicit-only ([DwarfMapper(AutoMatchMembers = false)]) so nothing is auto-wired across the trust boundary. " +
                   $"{remedy} This is what stops an untrusted same-named field (e.g. IsAdmin) from silently over-posting onto a protected member.";
        }

        /// <summary>For a pair that a mapping method declares, on which the directives stand.</summary>
        private static string OnTheMethod(string member, string? from = null)
        {
            return Refused($"'{member}'", $"Map it deliberately with [MapProperty(\"{from ?? member}\", \"{member}\")] or skip it with [MapIgnore(\"{member}\")].");
        }

        /// <summary>For any other pair, which the directives have to name.</summary>
        private static string OnTheClass(Place place, string member)
        {
            return Refused($"'{place.InAQuery}{member}' of '{place.To}'",
                $"Map it deliberately with [MapProperty<{place.From}, {place.To}>(\"{member}\", \"{member}\")] or skip it in every map into '{place.To}' with [MapIgnore<{place.To}>(\"{member}\")], on the mapper class.");
        }

        /// <summary>For an ignore of the class that names no type. The objects there are given nothing for the member, and the report says no more than that.</summary>
        private static string Unreached(Place place, string instead = " instead")
        {
            return $"DWARF090 Warning: [MapIgnore(\"Rest\")] on 'M' does not reach {ReportText.One(place.From)} that becomes {ReportText.One(place.To)}: it holds for the pairs of types that the class declares, by a mapping method, a query or a [GenerateMap], and this is none of them. " +
                   $"There nothing is said of 'Rest'. Write [MapIgnore<{place.To}>(\"Rest\")] on the mapper class{instead}, where it holds for every map into '{place.To}'.";
        }

        private static string Named(Place place, string member) => $"[MapProperty<{place.From}, {place.To}>(\"{member}\", \"{member}\")] ";

        private static string Ignored(Place place, string member) => $"[MapIgnore<{place.To}>(\"{member}\")] ";

        private static string[] ModesOf(Place place) => place.InAQuery is null ? Modes : [""];

        // ── Every place where an object is made ───────────────────────────────────────────────────────────────────

        /// <summary>A name decides nothing there. What the report says to write is what it takes.</summary>
        [Theory]
        [MemberData(nameof(EachPlace))]
        public void An_object_of_a_pair_that_the_class_does_not_declare_is_not_matched_by_name(string where)
        {
            var place = Places[where];
            foreach (var mode in ModesOf(place))
            {
                Assert.Equal((mode, OnTheClass(place, "Number") + "\n" + OnTheClass(place, "Rest")), (mode, Reported(place, "", mode)));

                Assert.Equal((mode, OnTheClass(place, "Rest")), (mode, Reported(place, Named(place, "Number"), mode)));

                var named = Named(place, "Number") + Named(place, "Rest");
                Assert.Equal((mode, "", place.Each("7|8")), (mode, Reported(place, named, mode), Result(place, named, mode)));

                var ignored = Named(place, "Number") + Ignored(place, "Rest");
                Assert.Equal((mode, "", place.Each("7|0")), (mode, Reported(place, ignored, mode), Result(place, ignored, mode)));
            }
        }

        /// <summary>A map of the pair says for itself what it maps, and the object goes by it. What it does not say is said of it once.</summary>
        [Theory]
        [MemberData(nameof(EachPlace))]
        public void Where_a_method_maps_the_pair_its_directives_are_asked_for(string where)
        {
            var place = Places[where];
            var one = $"public partial {place.To} One({place.From} source); ";
            foreach (var mode in ModesOf(place))
            {
                string[] missing = [OnTheMethod("Number"), OnTheMethod("Rest"), .. place.InAQuery is null ? Array.Empty<string>() : [OnTheClass(place, "Number"), OnTheClass(place, "Rest")]];
                Assert.Equal((mode, string.Join("\n", missing.Order(StringComparer.Ordinal))), (mode, Reported(place, "", mode, one)));

                Assert.Equal((mode, "", place.Each("7|0")), (mode, Reported(place, "", mode, "[MapProperty(\"Number\", \"Number\")] [MapIgnore(\"Rest\")] " + one), Result(place, "", mode, "[MapProperty(\"Number\", \"Number\")] [MapIgnore(\"Rest\")] " + one)));
                Assert.Equal((mode, "", place.Each("7|8")), (mode, Reported(place, Named(place, "Number"), mode, "[MapProperty(\"Rest\", \"Rest\")] " + one), Result(place, Named(place, "Number"), mode, "[MapProperty(\"Rest\", \"Rest\")] " + one)));
            }
        }

        /// <summary>A generated pair takes its directives from the class, by the pair, wherever an object of it is made.</summary>
        [Theory]
        [MemberData(nameof(EachPlace))]
        public void Where_the_class_generates_the_pair_it_is_reported_once(string where)
        {
            var place = Places[where];
            var generated = $"[GenerateMap<{place.From}, {place.To}>] ";
            foreach (var mode in ModesOf(place))
            {
                string[] missing = [OnTheClass(place with { InAQuery = null }, "Number"), OnTheClass(place with { InAQuery = null }, "Rest"), .. place.InAQuery is null ? Array.Empty<string>() : [OnTheClass(place, "Number"), OnTheClass(place, "Rest")]];
                Assert.Equal((mode, string.Join("\n", missing.Order(StringComparer.Ordinal))), (mode, Reported(place, generated, mode)));

                var said = generated + Named(place, "Number") + Ignored(place, "Rest");
                Assert.Equal((mode, "", place.Each("7|0")), (mode, Reported(place, said, mode), Result(place, said, mode)));
            }
        }

        /// <summary>
        ///     An ignore on the class that names no type is for the pairs that the class declares. It does not leave a member of such an object
        ///     out, and the report about it does not claim that the member were mapped there.
        /// </summary>
        [Theory]
        [MemberData(nameof(EachPlace))]
        public void An_ignore_of_the_class_is_no_answer_for_a_pair_that_it_does_not_declare(string where)
        {
            var place = Places[where];
            // The pair of the dispatch has the member as well, and there the ignore holds.
            var unreached = where == "an arm" ? Unreached(place, "") : Unreached(place);
            foreach (var mode in ModesOf(place))
                Assert.Equal((mode, OnTheClass(place, "Number") + "\n" + OnTheClass(place, "Rest") + "\n" + unreached), (mode, Reported(place, "[MapIgnore(\"Rest\")] ", mode)));
        }

        /// <summary>The memory of a struct is copied in one block where that gives each member what it is said to be given, and nothing else.</summary>
        [Theory]
        [MemberData(nameof(EachPlace))]
        public void Memory_is_copied_where_every_member_is_named(string where)
        {
            var place = Places[where];
            if (!place.IsCopied)
            {
                return;
            }

            Assert.Equal((true, false), (IsCopied(Named(place, "Number") + Named(place, "Rest")), IsCopied(Named(place, "Number") + Ignored(place, "Rest"))));

            bool IsCopied(string onClass) => GeneratorTestHarness.Run(Mapper(place, onClass, "", "")).GeneratedSource.Contains("MemoryMarshal", StringComparison.Ordinal);
        }

        // ── The constructor of the object ─────────────────────────────────────────────────────────────────────────

        private const string Bay = "public record TownRow(int Number, int Rest = 3); public class Bay { public Town In { get; set; } = new(); } public class BayDto { public TownRow In { get; set; } = null!; } ";

        /// <summary>A parameter is matched by its name as a member is. One that has to be given a value cannot be skipped.</summary>
        [Theory]
        [InlineData("public partial TownRow Map(Town t); ", "", "return Say.It(m.Map(new Town()));", true)]
        [InlineData("", "[GenerateMap<Town, TownRow>] ", "return Say.It(m.Map(new Town()));", false)]
        [InlineData(OfIn + "public partial BayDto Map(Bay b); ", "", "return Say.It(m.Map(new Bay()).In);", false)]
        [InlineData("public partial List<TownRow> Map(List<Town> l); ", "", "return Say.It(m.Map(new List<Town> { new() })[0]);", false)]
        [InlineData(OfIn + "public partial void Put(Bay b, BayDto d); ", "", "var d = new BayDto(); m.Put(new Bay(), d); return Say.It(d.In);", false)]
        public void A_parameter_of_the_constructor_is_not_matched_by_name(string map, string onClass, string run, bool isOfTheMethod)
        {
            var place = new Place(map, run) { Types = Bay, OnClass = onClass, To = "TownRow" };
            var number = isOfTheMethod ? "[MapProperty(\"Number\", \"Number\")]" : "[MapProperty<Town, TownRow>(\"Number\", \"Number\")]";
            var rest = isOfTheMethod ? "[MapProperty(\"Rest\", \"Rest\")]" : "[MapProperty<Town, TownRow>(\"Rest\", \"Rest\")]";
            var without = isOfTheMethod ? "[MapIgnore(\"Rest\")]" : "[MapIgnore<TownRow>(\"Rest\")]";
            var (of, inEach, there) = isOfTheMethod ? ("", "", "") : (" of 'TownRow'", " in every map into 'TownRow'", ", on the mapper class");
            var forNumber = Refused("'Number'" + of, $"Map it deliberately with {number}{there}; the constructor has to be given its parameter 'Number', so it cannot be skipped.");
            var forRest = Refused("'Rest'" + of, $"Map it deliberately with {rest} or skip it{inEach} with {without}{there}.");
            foreach (var mode in Modes)
            {
                Assert.Equal((mode, forNumber + "\n" + forRest), (mode, Of(place, "", mode).Reported));
                Assert.Equal((mode, forRest), (mode, Of(place, number, mode).Reported));
                Assert.Equal((mode, "", "7|8"), (mode, Of(place, number + rest, mode).Reported, Of(place, number + rest, mode).Result()));
                Assert.Equal((mode, "", "7|3"), (mode, Of(place, number + without, mode).Reported, Of(place, number + without, mode).Result()));
            }

            (string Reported, Func<string> Result) Of(Place at, string said, string mode)
            {
                var (written, above) = isOfTheMethod ? (at with { Map = said + at.Map }, "") : (at, said);
                return (Reported(written, above, mode), () => Result(written, above, mode));
            }
        }

        /// <summary>A call in an expression tree is given every argument, so in a query none can be skipped.</summary>
        [Fact]
        public void Every_parameter_of_the_constructor_is_asked_for_in_a_query()
        {
            var place = new Place(OfIn + "public partial IQueryable<BayDto> Project(IQueryable<Bay> q); ", "return Say.It(m.Project(new[] { new Bay() }.AsQueryable()).First().In);") { Types = Bay, To = "TownRow" };

            Assert.Equal(For("Number") + "\n" + For("Rest"), Reported(place, "", ""));
            Assert.Equal(For("Rest"), Reported(place, Named(place, "Number"), ""));
            Assert.Equal(For("Number") + "\n" + For("Rest") + "\n" + Unreached(place), Reported(place, "[MapIgnore(\"Rest\")] ", ""));
            Assert.Equal(("", "7|8"), (Reported(place, Named(place, "Number") + Named(place, "Rest"), ""), Result(place, Named(place, "Number") + Named(place, "Rest"), "")));

            static string For(string member)
            {
                return Refused($"'In.{member}' of 'TownRow'",
                    $"Map it deliberately with [MapProperty<Town, TownRow>(\"{member}\", \"{member}\")], on the mapper class; the constructor has to be given its parameter '{member}', so it cannot be skipped.");
            }
        }

        /// <summary>A key and its value come in through the constructor of the pair that holds them.</summary>
        [Fact]
        public void A_key_and_its_value_are_asked_for()
        {
            const string from = "KeyValuePair<int, Town>";
            const string to = "KeyValuePair<int, TownDto>";
            var place = new Place("public partial List<" + to + "> Map(List<" + from + "> l); ", "var d = m.Map(new List<" + from + "> { new(1, new Town()) })[0]; return $\"{d.Key} {Say.It(d.Value)}\";");
            var pair = place with { From = from, To = to };

            Assert.Equal(For("Key", "key") + "\n" + For("Value", "value"), Reported(place, "", ""));

            var named = Named(pair, "Key") + Named(pair, "Value");
            Assert.Equal(OnTheClass(place, "Number") + "\n" + OnTheClass(place, "Rest"), Reported(place, named, ""));
            Assert.Equal(("", "1 7|0"), (Reported(place, named + Named(place, "Number") + Ignored(place, "Rest"), ""), Result(place, named + Named(place, "Number") + Ignored(place, "Rest"), "")));

            static string For(string member, string parameter)
            {
                return Refused($"'{member}' of '{to}'",
                    $"Map it deliberately with [MapProperty<{from}, {to}>(\"{member}\", \"{member}\")], on the mapper class; the constructor has to be given its parameter '{parameter}', so it cannot be skipped.");
            }
        }

        /// <summary>One report for one parameter: that its name would not have been enough is not said beside it.</summary>
        [Theory]
        [InlineData("public partial SlipRow Map(Slip s); ")]
        [InlineData("public partial IQueryable<SlipRow> Project(IQueryable<Slip> q); ")]
        public void A_parameter_of_another_type_is_asked_for_once(string map)
        {
            var place = new Place(map, "") { Types = "public class Slip { public Town Number { get; set; } = new(); } public record SlipRow(int Number); " };

            Assert.Equal(Refused("'Number'", "Map it deliberately with [MapProperty(\"Number\", \"Number\")]; the constructor has to be given its parameter 'Number', so it cannot be skipped."), Reported(place, "", ""));
        }

        /// <summary>What a factory gives a member is kept where the member is left out, and is not written over by its name.</summary>
        [Fact]
        public void A_member_that_a_factory_fills_is_not_matched_by_name()
        {
            var place = new Place("private static TownDto Make(Town t) => new() { Number = 100 }; ", "return Say.It(m.Map(new Town()));") { OnClass = "[GenerateMap<Town, TownDto>] [MapConstructor<Town, TownDto>(nameof(Make))] " };

            Assert.Equal(OnTheClass(place, "Number") + "\n" + OnTheClass(place, "Rest"), Reported(place, "", ""));
            Assert.Equal(("", "100|8"), (Reported(place, Ignored(place, "Number") + Named(place, "Rest"), ""), Result(place, Ignored(place, "Number") + Named(place, "Rest"), "")));
        }

        /// <summary>A directive names the member that the parameter sets, by its own name, and the parameter where it sets none.</summary>
        [Fact]
        public void A_parameter_is_named_as_a_directive_has_to_name_it()
        {
            var place = new Place("public partial Out Map(Town t); ", "return m.Map(new Town()).Told;")
            {
                Types = "public class Out { private readonly int _rest; public Out(int number, int rest) { Number = number; _rest = rest; } public int Number { get; } public string Told => $\"{Number}|{_rest}\"; } "
            };
            const string cannot = "; the constructor has to be given its parameter '{0}', so it cannot be skipped.";
            var number = Refused("'Number'", "Map it deliberately with [MapProperty(\"Number\", \"Number\")]" + cannot.Replace("{0}", "number", StringComparison.Ordinal));
            var rest = Refused("'rest'", "Map it deliberately with [MapProperty(\"Rest\", \"rest\")]" + cannot.Replace("{0}", "rest", StringComparison.Ordinal), "Constructor parameter");

            Assert.Equal(rest + "\n" + number, Reported(place, "", ""));

            var named = place with { Map = "[MapProperty(\"Number\", \"Number\")] [MapProperty(\"Rest\", \"rest\")] " + place.Map };
            Assert.Equal(("", "7|8"), (Reported(named, "", ""), Result(named, "", "")));

            // With a default it need not be given, and still nothing leaves it out: an ignore names a member.
            var optional = named with { Map = "[MapProperty(\"Number\", \"Number\")] " + place.Map, Types = place.Types.Replace("int rest)", "int rest = 5)", StringComparison.Ordinal) };
            Assert.Equal(Refused("'rest'", "Map it deliberately with [MapProperty(\"Rest\", \"rest\")]; it sets no member, so no [MapIgnore] can name it.", "Constructor parameter"), Reported(optional, "", ""));
            Assert.Equal(("", "7|8"), (Reported(named with { Types = optional.Types }, "", ""), Result(named with { Types = optional.Types }, "", "")));
        }

        /// <summary>One for which the source has nothing is reported as ever, and keeps its default where it has one.</summary>
        [Fact]
        public void A_parameter_without_a_source_is_no_match()
        {
            var place = new Place("[MapProperty(\"Number\", \"Number\")] public partial Out Map(Town t); ", "return $\"{m.Map(new Town())}\";") { Types = "public record Out(int Number, int Other = 4); public record Needy(int Number, int Other); " };

            Assert.Equal(("", "Out { Number = 7, Other = 4 }"), (Reported(place, "", ""), Result(place, "", "")));
            Assert.StartsWith("DWARF024 Error: ", Reported(place with { Map = place.Map.Replace("Out", "Needy", StringComparison.Ordinal) }, "", ""), StringComparison.Ordinal);
        }

        // ── What a [Flatten] opens ────────────────────────────────────────────────────────────────────────────────

        /// <summary>The directive names the object, and its parts went by their names.</summary>
        [Theory]
        [InlineData("[Flatten(\"In\")] public partial TownDto Map(Home h); ", "return Say.It(m.Map(new Home()));")]
        [InlineData("[Flatten(\"In\")] public partial void Put(Home h, TownDto d); ", "var d = new TownDto(); m.Put(new Home(), d); return Say.It(d);")]
        [InlineData("[Flatten(\"In\")] public partial IQueryable<TownDto> Project(IQueryable<Home> q); ", "return Say.It(m.Project(new[] { new Home() }.AsQueryable()).First());")]
        public void A_part_of_a_flattened_object_is_not_matched_by_name(string map, string run)
        {
            ArgumentNullException.ThrowIfNull(map);
            foreach (var mode in map.Contains("IQueryable", StringComparison.Ordinal) ? [""] : Modes)
            {
                Assert.Equal((mode, OnTheMethod("Number", "In.Number") + "\n" + OnTheMethod("Rest", "In.Rest")), (mode, Reported(new Place(map, run), "", mode)));

                var named = new Place("[MapProperty(\"In.Number\", \"Number\")] [MapIgnore(\"Rest\")] " + map, run);
                Assert.Equal((mode, "", "7|0"), (mode, Reported(named, "", mode), Result(named, "", mode)));
            }
        }

        // ── What is no match by a name ────────────────────────────────────────────────────────────────────────────

        /// <summary>
        ///     An object that is assigned as it is was named as a whole. So was memory that is reinterpreted, and a further parameter of the method is
        ///     there for nothing else.
        /// </summary>
        [Theory]
        [InlineData("public class Pack { public Town In { get; set; } = new(); } public class Box { public Town In { get; set; } = null!; } ", OfIn + "public partial Box Map(Pack p); ", "return Say.It(m.Map(new Pack()).In);", "7|8")]
        [InlineData("public class Pack { public List<Town> In { get; set; } = new() { new() }; } public class Box { public IReadOnlyList<Town> In { get; set; } = null!; } ", OfIn + "public partial Box Map(Pack p); ", "return Say.It(m.Map(new Pack()).In[0]);", "7|8")]
        [InlineData("public class Pack { public int[] A { get; set; } = { 7 }; } public class Box { public uint[] A { get; set; } = { }; } ", "[Reinterpret(\"A\")] public partial Box Map(Pack p); ", "return $\"{m.Map(new Pack()).A[0]}\";", "7")]
        [InlineData(Rows, "[Reinterpret(\"A\")] public partial RowDto Map(Row r); ", "return Say.It(m.Map(new Row()).A[0]);", "7|8")]
        [InlineData("public class Pack { public int[] A { get; set; } = { 7 }; } public record Box(uint[] A); ", "[Reinterpret(\"A\")] public partial Box Map(Pack p); ", "return $\"{m.Map(new Pack()).A[0]}\";", "7")]
        [InlineData("public class Bare { } public class Box { public int Number { get; set; } } ", "public partial Box Map(Bare b, int number); ", "return $\"{m.Map(new Bare(), 9).Number}\";", "9")]
        public void What_is_named_as_a_whole_is_not_reported(string types, string map, string run, string result)
        {
            foreach (var mode in Modes)
                Assert.Equal((mode, "", result), (mode, Reported(new Place(map, run) { Types = types }, "", mode), Result(new Place(map, run) { Types = types }, "", mode)));
        }

        // ── Members that nothing is given ─────────────────────────────────────────────────────────────────────────

        /// <summary>
        ///     A member without a source is reported with the directive that leaves it out where it is: a <c>[MapIgnore]</c> on the method is about
        ///     the pair of the method. With the option set or not.
        /// </summary>
        [Theory]
        [MemberData(nameof(EachPlace))]
        public void A_member_without_a_source_is_reported_with_the_ignore_for_its_pair(string where)
        {
            var place = Places[where];
            if (place.To is "NodeDto" or "LeafDto")
            {
                return; // A node says nothing of what its source does not have.
            }

            var said = $"DWARF001 Error: Destination member '{place.InAQuery}Rest' of '{place.To}' has no matching source member; map it or write [MapIgnore<{place.To}>(\"Rest\")] on the mapper class, where it holds for every map into '{place.To}'";
            foreach (var mode in ModesOf(place))
            {
                Assert.Equal((mode, said), (mode, Told(Bare(Mapper(place, Named(place, "Number"), mode, "")))));
                Assert.Equal((mode, said), (mode, Told(ByNames(Bare(Mapper(place, "", mode, ""))))));

                var left = Bare(Mapper(place, Named(place, "Number") + Ignored(place, "Rest"), mode, "") + Probe(place));
                Assert.Equal((mode, "", place.Each("7|0")), (mode, Told(left), GeneratorTestHarness.RunProbe(left)));
            }

            // Where the class maps the pair it is said once, there, and in the words that hold there.
            foreach (var mode in ModesOf(place).Where(_ => place.InAQuery is null))
            {
                Assert.Equal((mode, "DWARF001 Error: Destination member 'Rest' has no matching source member; map it or annotate the method with [MapIgnore(\"Rest\")]"),
                    (mode, Told(ByNames(Bare(Mapper(place, "", mode, $"public partial {place.To} One({place.From} source); "))))));
                Assert.Equal((mode, said), (mode, Told(ByNames(Bare(Mapper(place, $"[GenerateMap<{place.From}, {place.To}>] ", mode, ""))))));
            }

            static string Bare(string source) => source.Replace(" public int Rest { get; set; } = 8;", "", StringComparison.Ordinal)
                                                       .Replace(" public int Rest { get; set; } public static Spot New => new() { Number = 7, Rest = 8 };", " public static Spot New => new() { Number = 7 };", StringComparison.Ordinal);
        }

        // ── Members that C# wants to be given a value ─────────────────────────────────────────────────────────────

        /// <summary>
        ///     No initializer may leave a <c>required</c> member out, so an ignore is not advised for one, which would be refused (DWARF079). What
        ///     is advised does what it is advised for, and a value is offered where one is followed.
        /// </summary>
        [Theory]
        [MemberData(nameof(EachPlace))]
        public void A_required_member_is_not_offered_to_be_skipped(string where)
        {
            var place = Places[where];
            var takesAValue = place.To is not ("NodeDto" or "LeafDto");
            var value = takesAValue ? $" or give it a value in every map into '{place.To}' with [MapValue<{place.To}>(\"Number\", …)]" : "";
            var refused = Refused($"'{place.InAQuery}Number' of '{place.To}'",
                $"Map it deliberately with [MapProperty<{place.From}, {place.To}>(\"Number\", \"Number\")]{value}, on the mapper class; it is `required`, so it cannot be skipped.");
            var way = takesAValue ? $"Supply a placeholder in every map into '{place.To}' with [MapValue<{place.To}>(\"Number\", …)] on the mapper class, map it" : "Map it";
            foreach (var mode in ModesOf(place))
            {
                Assert.Equal((mode, refused), (mode, Told(Of(Named(place, "Rest"), mode, false))));
                Assert.Equal((mode, "", place.Each("7|8")), (mode, Told(Of(Named(place, "Number") + Named(place, "Rest"), mode, false)), ResultOf(Named(place, "Number") + Named(place, "Rest"), mode, false)));
                Assert.Equal((mode, CannotBeIgnored(place.InAQuery + "Number", way)), (mode, Told(Of(Ignored(place, "Number") + Named(place, "Rest"), mode, false))));
                if (takesAValue)
                {
                    var five = $"[MapValue<{place.To}>(\"Number\", 5)] " + Named(place, "Rest");
                    Assert.Equal((mode, "", place.Each("5|8")), (mode, Told(Of(five, mode, false)), ResultOf(five, mode, false)));
                }

                // The constructor says that it sets them, and there is no more to give.
                Assert.Equal((mode, OnTheClass(place, "Number")), (mode, Told(Of(Named(place, "Rest"), mode, true))));
                Assert.Equal((mode, "", place.Each("0|8")), (mode, Told(Of(Ignored(place, "Number") + Named(place, "Rest"), mode, true)), ResultOf(Ignored(place, "Number") + Named(place, "Rest"), mode, true)));
            }

            string Of(string onClass, string mode, bool isSet) => Requiring(place.To, Mapper(place, onClass, mode, ""), isSet);

            string ResultOf(string onClass, string mode, bool isSet) => GeneratorTestHarness.RunProbe(Requiring(place.To, Mapper(place, onClass, mode, "") + Probe(place), isSet));
        }

        /// <summary>For the pair of a method the directives stand on it, and for one that the class generates they name it.</summary>
        [Theory]
        [InlineData("public partial TownDto Map(Town t); ", "", "return Say.It(m.Map(new Town()));", true)]
        [InlineData("public partial IQueryable<TownDto> Project(IQueryable<Town> q); ", "", "return Say.It(m.Project(new[] { new Town() }.AsQueryable()).First());", true)]
        [InlineData("", "[GenerateMap<Town, TownDto>] ", "return Say.It(m.Map(new Town()));", false)]
        public void A_required_member_of_a_pair_of_the_class_is_not_offered_to_be_skipped(string map, string onClass, string run, bool isOfTheMethod)
        {
            var place = new Place(map, run) { OnClass = onClass };
            var (pair, target, of, inEach, there) = isOfTheMethod ? ("", "", "", "", "") : ("<Town, TownDto>", "<TownDto>", " of 'TownDto'", " in every map into 'TownDto'", " on the mapper class");
            var refused = Refused("'Number'" + of,
                $"Map it deliberately with [MapProperty{pair}(\"Number\", \"Number\")] or give it a value{inEach} with [MapValue{target}(\"Number\", …)]{(isOfTheMethod ? "" : ",")}{there}; it is `required`, so it cannot be skipped.");
            var rest = $"[MapProperty{pair}(\"Rest\", \"Rest\")] ";

            Assert.Equal(refused, Told(Of(rest)));
            Assert.Equal(("", "5|8"), (Told(Of(rest + $"[MapValue{target}(\"Number\", 5)] ")), GeneratorTestHarness.RunProbe(Of(rest + $"[MapValue{target}(\"Number\", 5)] "))));
            Assert.Equal(CannotBeIgnored("Number", $"Supply a placeholder{inEach} with [MapValue{target}(\"Number\", …)]{there}, map it"), Told(Of(rest + $"[MapIgnore{target}(\"Number\")] ")));

            string Of(string said)
            {
                var (written, above) = isOfTheMethod ? (place with { Map = said + place.Map }, "") : (place, said);
                return Requiring("TownDto", Mapper(written, above, "", "") + Probe(written), false);
            }
        }

        /// <summary>An update has no initializer. The object that it is given keeps what it has.</summary>
        [Fact]
        public void A_required_member_of_what_is_updated_can_be_skipped()
        {
            var place = new Place("public partial void Put(Town t, TownDto d); ", "var d = new TownDto { Number = 3 }; m.Put(new Town(), d); return Say.It(d);");

            Assert.Equal(OnTheMethod("Number") + "\n" + OnTheMethod("Rest"), Told(Requiring("TownDto", Mapper(place, "", "", ""), false)));

            var said = place with { Map = "[MapIgnore(\"Number\")] [MapProperty(\"Rest\", \"Rest\")] " + place.Map };
            Assert.Equal(("", "3|8"), (Told(Requiring("TownDto", Mapper(said, "", "", ""), false)), GeneratorTestHarness.RunProbe(Requiring("TownDto", Mapper(said, "", "", "") + Probe(said), false))));
        }

        /// <summary>
        ///     A parameter that sets such a member does not spare the initializer, unless the constructor says so. A value is for a member that the
        ///     initializer alone sets (DWARF042), so none is advised.
        /// </summary>
        [Fact]
        public void A_required_member_that_a_parameter_sets_has_to_be_mapped()
        {
            var place = new Place("[MapProperty(\"Rest\", \"Rest\")] public partial Out Map(Town t); ", "return Say.It(m.Map(new Town()));")
            {
                Types = "public class Out { public Out(int number = 3) => Number = number; public required int Number { get; set; } public int Rest { get; set; } } "
            };
            var satisfied = place with { Types = place.Types.Replace("public Out(", "[System.Diagnostics.CodeAnalysis.SetsRequiredMembers] public Out(", StringComparison.Ordinal) };
            var mapped = place with { Map = "[MapProperty(\"Number\", \"Number\")] " + place.Map };
            const string ignored = "[MapIgnore(\"Number\")] ";

            Assert.Equal(Refused("'Number'", "Map it deliberately with [MapProperty(\"Number\", \"Number\")]; it is `required`, so it cannot be skipped."), Reported(place, "", ""));
            Assert.Equal(("", "7|8"), (Reported(mapped, "", ""), Result(mapped, "", "")));
            Assert.Equal(CannotBeIgnored("Number", "Map it"), Reported(place with { Map = ignored + place.Map }, "", ""));

            Assert.Equal(OnTheMethod("Number"), Reported(satisfied, "", ""));
            Assert.Equal(("", "3|8"), (Reported(satisfied with { Map = ignored + place.Map }, "", ""), Result(satisfied with { Map = ignored + place.Map }, "", "")));

            // For one that the source has nothing for, the constructor has its default. The initializer has to be given something all the same.
            Assert.Equal("DWARF001 Error: Destination member 'Other' has no matching source member; map it or drop `required` from the member", Reported(OfAnother(place), "", ""));
            Assert.Equal(("", "3|8"), (Reported(OfAnother(satisfied), "", ""), Result(OfAnother(satisfied) with { Run = "var d = m.Map(new Town()); return $\"{d.Other}|{d.Rest}\";" }, "", "")));

            static Place OfAnother(Place place) => place with { Types = place.Types.Replace("Number", "Other", StringComparison.Ordinal).Replace("number", "other", StringComparison.Ordinal) };
        }

        /// <summary>
        ///     The map of a node's pair that says nothing of the member is reported for it, with what that map can be told. It is one mistake, and
        ///     the node says no more of it.
        /// </summary>
        [Fact]
        public void A_required_member_that_the_map_of_a_node_says_nothing_of_is_reported_once()
        {
            const string one = "[MapProperty(\"Rest\", \"Rest\")] public partial NodeDto One(Node source); ";

            Assert.Equal(Refused("'Number'", "Map it deliberately with [MapProperty(\"Number\", \"Number\")] or give it a value with [MapValue(\"Number\", …)]; it is `required`, so it cannot be skipped."),
                Told(Requiring("NodeDto", Mapper(Places["a node"], "", "", one))));
        }

        /// <summary>The same for one that the source has nothing for, whether or not names are matched.</summary>
        [Theory]
        [MemberData(nameof(EachPlace))]
        public void A_required_member_without_a_source_is_reported_with_what_gives_it_a_value(string where)
        {
            var place = Places[where];
            if (place.To is "NodeDto" or "LeafDto")
            {
                return; // A node says nothing of what its source does not have.
            }

            var said = $"DWARF001 Error: Destination member '{place.InAQuery}Number' of '{place.To}' has no matching source member; map it or write [MapValue<{place.To}>(\"Number\", …)] on the mapper class, where it holds for every map into '{place.To}'; " +
                       "it is `required`, so it cannot be left out";
            var value = $"[MapValue<{place.To}>(\"Number\", 5)] ";
            foreach (var mode in ModesOf(place))
            {
                Assert.Equal((mode, said), (mode, Told(Bare(Mapper(place, Named(place, "Rest"), mode, "")))));
                Assert.Equal((mode, said), (mode, Told(ByNames(Bare(Mapper(place, "", mode, ""))))));
                Assert.Equal((mode, "", place.Each("5|8")), (mode, Told(Bare(Mapper(place, value + Named(place, "Rest"), mode, ""))), GeneratorTestHarness.RunProbe(Bare(Mapper(place, value + Named(place, "Rest"), mode, "") + Probe(place)))));
            }

            const string own = "public partial TownDto Map(Town t); ";
            Assert.Equal("DWARF001 Error: Destination member 'Number' has no matching source member; map it or annotate the method with [MapValue(\"Number\", …)]; it is `required`, so it cannot be left out",
                Told(ByNames(Requiring("TownDto", Without(Mapper(new Place(own, ""), "", "", ""))))));

            string Bare(string source) => Requiring(place.To, Without(source));

            static string Without(string source) => source.Replace(" public int Number { get; set; } = 7;", "", StringComparison.Ordinal)
                                                          .Replace("public struct Spot { public int Number { get; set; }", "public struct Spot {", StringComparison.Ordinal)
                                                          .Replace("new() { Number = 7, Rest = 8 }", "new() { Rest = 8 }", StringComparison.Ordinal);
        }

        private static string CannotBeIgnored(string member, string way)
        {
            return $"DWARF079 Error: Destination member '{member}' cannot be ignored: it is `required`, so an object initializer that omits it does not compile (CS9035). {way}, or drop `required` from the member";
        }

        /// <summary>The <paramref name="source" /> with a <c>required</c> member <c>Number</c> of <paramref name="type" />, and with a constructor that says it sets it.</summary>
        private static string Requiring(string type, string source, bool isSet = false)
        {
            var member = source.IndexOf("public int Number", source.IndexOf($" {type} ", StringComparison.Ordinal), StringComparison.Ordinal);
            return source.Insert(member + "public ".Length, "required ")
                         .Insert(member, isSet ? $"[System.Diagnostics.CodeAnalysis.SetsRequiredMembers] public {type}() {{ }} " : "")
                         .Replace("public TownDto In { get; set; } = new();", "public TownDto In { get; set; } = null!;", StringComparison.Ordinal);
        }

        private static string ByNames(string source) => source.Replace("AutoMatchMembers = false", "AutoMatchMembers = true", StringComparison.Ordinal);

        // ── Members that a directive cannot be followed for ───────────────────────────────────────────────────────

        /// <summary>
        ///     A member that nothing can set loses what the source has for it, which is reported with the ignore that holds there. A query and a node
        ///     do not come to such a member.
        /// </summary>
        [Theory]
        [MemberData(nameof(EachPlace))]
        public void A_read_only_member_is_reported_with_the_ignore_for_its_pair(string where)
        {
            var place = Places[where];
            if (place.InAQuery is not null || place.To is "NodeDto" or "LeafDto")
            {
                return;
            }

            var lost = $"DWARF007 Error: Destination member 'Number' of '{place.To}' is read-only; a matching source value cannot be assigned and would be lost " +
                       $"(if intentional, write [MapIgnore<{place.To}>(\"Number\")] on the mapper class, where it holds for every map into '{place.To}')";
            foreach (var mode in Modes)
            {
                Assert.Equal((mode, lost), (mode, Told(ReadOnly(Mapper(place, Named(place, "Rest"), mode, "")))));
                Assert.Equal((mode, lost), (mode, Told(ByNames(ReadOnly(Mapper(place, "", mode, ""))))));

                var left = ReadOnly(Mapper(place, Ignored(place, "Number") + Named(place, "Rest"), mode, "") + Probe(place));
                Assert.Equal((mode, "", place.Each("9|8")), (mode, Told(left), GeneratorTestHarness.RunProbe(left)));
            }

            string ReadOnly(string source)
            {
                var member = source.IndexOf("public int Number { get; set; }", source.IndexOf($" {place.To} ", StringComparison.Ordinal), StringComparison.Ordinal);
                return source.Remove(member, "public int Number { get; set; }".Length).Insert(member, "public int Number => 9;");
            }
        }

        /// <summary>
        ///     An update cannot set an init-only member, whatever maps it. So no mapping is advised for one: what the source has for it is lost, and
        ///     that is reported, as it is where names are matched.
        /// </summary>
        [Fact]
        public void An_init_only_member_of_what_is_updated_is_not_offered_to_be_mapped()
        {
            const string lost = "DWARF007 Error: Destination member 'Number' is read-only; a matching source value cannot be assigned and would be lost (annotate the method with [MapIgnore(\"Number\")] if intentional)";
            var place = new Place("public partial void Put(Town t, Out d); ", "var d = new Out { Number = 3 }; m.Put(new Town(), d); return Say.It(d);") { Types = "public class Out { public int Number { get; init; } public int Rest { get; set; } } " };

            Assert.Equal(lost + "\n" + OnTheMethod("Rest"), Reported(place, "", ""));
            Assert.Equal(lost, Told(ByNames(Mapper(place, "", "", ""))));

            var said = place with { Map = "[MapIgnore(\"Number\")] [MapProperty(\"Rest\", \"Rest\")] " + place.Map };
            Assert.Equal(("", "3|8"), (Reported(said, "", ""), Result(said, "", "")));

            // Where the source has nothing for it, none of its values is lost.
            const string unmapped = "DWARF001 Error: Destination member 'Other' has no matching source member; map it or annotate the method with [MapIgnore(\"Other\")]";
            var other = place with { Map = "[MapProperty(\"Rest\", \"Rest\")] " + place.Map, Types = place.Types.Replace("Number", "Other", StringComparison.Ordinal) };
            Assert.Equal((unmapped, unmapped), (Reported(other, "", ""), Told(ByNames(Mapper(other, "", "", "")))));

            // An initializer can set it, also in a class that has an update too.
            const string create = "public partial Out Map(Town t); ";
            Assert.Equal(OnTheMethod("Number") + "\n" + OnTheMethod("Rest"), Reported(place with { Map = create }, "", ""));
            Assert.Equal(lost + "\n" + OnTheMethod("Number"), Reported(place with { Map = "[MapProperty(\"Rest\", \"Rest\")] " + create + "[MapProperty(\"Rest\", \"Rest\")] " + place.Map }, "", ""));
        }

        /// <summary>A value overrides the member of the source that its name would have mapped (DWARF064). Here none does.</summary>
        [Theory]
        [InlineData("[MapValue(\"Number\", 5)] [MapProperty(\"Rest\", \"Rest\")] public partial TownDto Map(Town t); ", "")]
        [InlineData("[MapValue(\"Number\", 5)] [MapProperty(\"Rest\", \"Rest\")] public partial void Put(Town t, TownDto d); ", "")]
        [InlineData("[MapValue(\"Number\", 5)] [MapProperty(\"Rest\", \"Rest\")] public partial IQueryable<TownDto> Project(IQueryable<Town> q); ", "")]
        [InlineData(OfIn + "public partial HomeDto Map(Home h); ", "[MapValue<TownDto>(\"Number\", 5)] [MapProperty<Town, TownDto>(\"Rest\", \"Rest\")] ")]
        [InlineData(OfIn + "public partial IQueryable<HomeDto> Project(IQueryable<Home> q); ", "[MapValue<TownDto>(\"Number\", 5)] [MapProperty<Town, TownDto>(\"Rest\", \"Rest\")] ")]
        public void A_value_overrides_nothing(string map, string onClass)
        {
            var source = Mapper(new Place(map, ""), onClass, "", "");

            Assert.Equal(("", 0, 1), (Told(source), Overridden(source), Overridden(ByNames(source))));

            static int Overridden(string source) => GeneratorTestHarness.Run(source).Diagnostics.Count(d => d.Id == "DWARF064");
        }

        // ── What a method says that is about more than its own objects ────────────────────────────────────────────

        /// <summary>The arm for the objects of the dispatch itself is a map of the method's pair, and the directives of the method are for it.</summary>
        [Fact]
        public void The_arm_for_the_own_pair_of_a_dispatch_goes_by_the_method()
        {
            const string run = "return Say.It(m.Map(new Part()), m.Map(new Leaf()));";
            const string types = "public class Part { public int Number { get; set; } = 7; public int Rest { get; set; } = 8; } public class Leaf : Part { } public class PartDto { public int Number { get; set; } public int Rest { get; set; } } public class LeafDto : PartDto { } ";
            const string map = "[MapDerivedType<Part, PartDto>] [MapDerivedType<Leaf, LeafDto>] public partial PartDto Map(Part p); ";
            var leaf = new Place(map, run) { Types = types, From = "Leaf", To = "LeafDto" };
            var named = Named(leaf, "Number") + Named(leaf, "Rest");
            foreach (var mode in Modes)
            {
                Assert.Equal((mode, OnTheMethod("Number") + "\n" + OnTheClass(leaf, "Number") + "\n" + OnTheMethod("Rest") + "\n" + OnTheClass(leaf, "Rest")), (mode, Reported(leaf, "", mode)));

                var said = leaf with { Map = "[MapProperty(\"Number\", \"Number\")] [MapIgnore(\"Rest\")] " + map };
                Assert.Equal((mode, "", "7|0,7|8"), (mode, Reported(said, named, mode), Result(said, named, mode)));
            }
        }

        /// <summary>The names that a map gives hold for its inverse as well.</summary>
        [Fact]
        public void An_inverse_takes_the_names_of_its_map()
        {
            var place = new Place("[ReverseMap] [MapProperty(\"Number\", \"Number\")] [MapProperty(\"Rest\", \"Rest\")] public partial TownDto Map(Town t); public partial Town Back(TownDto d); ", "return Say.It(m.Back(m.Map(new Town { Number = 1, Rest = 2 })));");

            Assert.Equal(("", "1|2"), (Reported(place, "", ""), Result(place, "", "")));
            Assert.Equal(OnTheMethod("Rest"), Reported(place with { Map = place.Map.Replace("[MapProperty(\"Rest\", \"Rest\")]", "[MapIgnore(\"Rest\")]", StringComparison.Ordinal) }, "", ""));
        }

        // ── How often, and where ──────────────────────────────────────────────────────────────────────────────────

        /// <summary>Once for each pair, whatever leads to its objects.</summary>
        [Fact]
        public void Each_pair_is_reported_once()
        {
            var place = new Place(OfMany + "public partial ManyDto Map(Many m); public partial List<TownDto> Map(List<Town> l); " + OfIn + "public partial HomeDto Map(Home h); ", "") { Types = Many };
            foreach (var mode in Modes)
                Assert.Equal((mode, OnTheClass(place, "Number") + "\n" + OnTheClass(place, "Rest")), (mode, Reported(place, "", mode)));
        }

        /// <summary>Two instances of one type differ in what may be null alone, and a directive for the pair cannot tell them apart.</summary>
        [Fact]
        public void Two_annotations_of_one_pair_are_one_pair()
        {
            var place = new Place("[MapProperty(\"A\", \"A\")] [MapProperty(\"B\", \"B\")] public partial TubDto Map(Tub t); ", "")
            {
                Types = "public class Crate<T> { public int Number { get; set; } = 7; public T? Of { get; set; } } public class CrateDto { public int Number { get; set; } } " +
                        "public class Tub { public Crate<string> A { get; set; } = new(); public Crate<string?> B { get; set; } = new(); } public class TubDto { public CrateDto A { get; set; } = new(); public CrateDto B { get; set; } = new(); } ",
                From = "Crate<string>",
                To = "CrateDto"
            };

            Assert.Equal(OnTheClass(place, "Number"), Reported(place, "", ""));
            Assert.Equal("", Reported(place, Named(place, "Number"), ""));
        }

        /// <summary>At the map of the pair, at the name of the class for one that it generates, and for any other at the map that came to it first.</summary>
        [Fact]
        public void Each_one_is_reported_at_the_map_of_its_pair()
        {
            const string member = OfIn + "public partial HomeDto Map(Home h);\n";
            const string node = "[FlattenGraph(\"Root\", \"Flat\")] public partial TreeDto Map(Tree t);\n";
            foreach (var mode in Modes)
            {
                Assert.Equal((mode, "Map(Home h);"), (mode, Standing("", member)));
                Assert.Equal((mode, "One(Town source);"), (mode, Standing("", member + "public partial TownDto One(Town source);\n")));
                Assert.Equal((mode, "M"), (mode, Standing("[GenerateMap<Town, TownDto>]\n", member)));

                Assert.Equal((mode, "Map(Tree t);"), (mode, Standing("", node)));
                Assert.Equal((mode, "One(Node source);"), (mode, Standing("", node + "public partial NodeDto One(Node source);\n")));
                Assert.Equal((mode, "M"), (mode, Standing("[GenerateMap<Node, NodeDto>]\n", node)));

                string Standing(string onClass, string maps)
                {
                    var source = Types + Nodes + "[DwarfMapper(AutoMatchMembers = false" + mode + ")]\n" + onClass + "public partial class M\n{\n" + maps + "}";
                    return string.Join(",", GeneratorTestHarness.Run(source).Diagnostics.Where(d => d.Id == "DWARF072").Select(d => source[d.Location.SourceSpan.Start..].Split('\n')[0]).Distinct());
                }
            }
        }

        /// <summary>A type that hosts its own map has no options of its own, and goes by those of the assembly.</summary>
        [Fact]
        public void A_type_that_hosts_its_own_map_is_asked_as_a_mapper_is()
        {
            var inside = new Place("", "");
            var own = inside with { From = "Into", To = "Out" };

            Assert.Equal(OnTheClass(own, "In"), Of("").Told);
            Assert.Equal(OnTheClass(inside, "Number") + "\n" + OnTheClass(inside, "Rest"), Of(Named(own, "In")).Told);

            var (told, result) = Of(Named(own, "In") + Named(inside, "Number") + Ignored(inside, "Rest"));
            Assert.Equal(("", "7|0"), (told, result()));

            static (string Told, Func<string> Result) Of(string written)
            {
                var source = Types.Replace("namespace Demo;", "using DwarfMapper.Extensions; [assembly: DwarfMapperDefaults(AutoMatchMembers = false)] namespace Demo;", StringComparison.Ordinal) +
                             "public class Into { public Town In { get; set; } = new(); } " +
                             $"[GenerateMap<Into, Out>] {written} public partial class Out {{ public TownDto In {{ get; set; }} = new(); }} ";
                return (Told(source), () => GeneratorTestHarness.RunProbe(source + "public static class Probe { public static string Run() => Say.It(new Into().ToOut().In); }"));
            }
        }

        /// <summary>Without nesting there is no map of the pair to say what is copied, and a copy of it all is not asked for.</summary>
        [Fact]
        public void Memory_is_not_copied_unasked_where_no_object_is_nested()
        {
            var place = Places["an array that is copied"];
            const string flat = ", AutoNest = false";

            Assert.StartsWith("DWARF005 Error: ", Reported(place, "", flat), StringComparison.Ordinal);
            Assert.StartsWith("DWARF005 Error: ", Reported(place, Named(place, "Number"), flat), StringComparison.Ordinal);
            Assert.Equal(("", "7|8"), (Reported(place, Named(place, "Number") + Named(place, "Rest"), flat), Result(place, Named(place, "Number") + Named(place, "Rest"), flat)));
        }

        /// <summary>A node writes its members out, and goes by a directive that names one by its own name and asks for nothing else.</summary>
        [Theory]
        [InlineData("[MapProperty<Node, NodeDto>(\"Rest\", \"Number\")] ")]
        [InlineData("[MapProperty<Node, NodeDto>(\"Number\", \"Number\", AllowNull = true)] ")]
        [InlineData("[MapProperty<Node, NodeDto>(\"Number\", \"Number\", NullSubstitute = 5)] ")]
        public void What_a_node_does_not_follow_names_nothing_for_it(string said)
        {
            var place = Places["a node"];

            Assert.Contains(OnTheClass(place, "Number"), Reported(place, said + Named(place, "Rest"), "").Split('\n'));
        }

        /// <summary>
        ///     What the map of a node's pair says of a member in a way that a node does not follow is not nothing, and nothing is missing in that
        ///     map. So the node is asked for it on the class.
        /// </summary>
        [Fact]
        public void A_node_is_asked_for_what_the_map_of_its_pair_gives_from_another_member()
        {
            const string one = "[MapProperty(\"Rest\", \"Number\")] [MapProperty(\"Rest\", \"Rest\")] public partial NodeDto One(Node source); ";
            var place = Places["a node"] with { Run = "return Say.It(m.Map(new Tree()).Flat[0], m.One(new Node()));" };
            foreach (var mode in Modes)
            {
                Assert.Equal((mode, OnTheClass(place, "Number")), (mode, Reported(place, "", mode, one)));
                Assert.Equal((mode, "", "7|8,8|8"), (mode, Reported(place, Named(place, "Number"), mode, one), Result(place, Named(place, "Number"), mode, one)));
            }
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

        private static string Result(Place place, string onClass, string mode, string more = "")
        {
            return GeneratorTestHarness.RunProbe(Mapper(place, onClass, mode, more) + Probe(place));
        }

        private static string Probe(Place place)
        {
            return " public static class Probe { public static string Run() { var m = new M(); " + place.Run + " } }";
        }

        private static string Mapper(Place place, string onClass, string mode, string more)
        {
            return Types + place.Types + "[DwarfMapper(AutoMatchMembers = false" + mode + ")] " + place.OnClass + onClass + " public partial class M { " + place.Map + more + " }";
        }
    }
}
