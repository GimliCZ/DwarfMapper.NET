// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     What stands on a method is about the object that the method maps. A dispatch hands each object to the map of its own type,
    ///     a map of a list hands on each element, and an update makes the objects inside the one it is given anew: nothing of what was
    ///     said arrived there, and nothing said so. A member that was left out was mapped (round 37, M-31, M-34, M-42).
    /// </summary>
    public class DirectiveThatDoesNotReachItsObjectTests
    {
        private const string Types = """
                                     #nullable enable
                                     using System; using System.Collections.Generic; using System.Linq; using System.Threading.Tasks; using DwarfMapper;
                                     namespace Demo;
                                     public class Badge { public int Id { get; } public Badge(int id) { Id = id; } }
                                     public class Town { public string City { get; set; } = "c"; }
                                     public class TownDto { public string City { get; set; } = "init"; }
                                     public class Animal { public int Number { get; set; } = 7; public string Name { get; set; } = "n"; public string Other { get; set; } = "o"; public string? Note { get; set; } public DateTime Born { get; set; } = new(2020, 1, 2); }
                                     public class Dog : Animal { public string Breed { get; set; } = "b"; }
                                     public class AnimalDto { public int Number { get; set; } public string Name { get; set; } = "init"; public string Other { get; set; } = "init"; public string? Note { get; set; } = "init"; public DateTime Born { get; set; } }
                                     public class DogDto : AnimalDto { public string Breed { get; set; } = "init"; }
                                     public abstract class Shape { public int Number { get; set; } = 7; public string Name { get; set; } = "n"; }
                                     public class Circle : Shape { }
                                     public class Square : Shape { }
                                     public abstract class ShapeDto { public int Number { get; set; } public string Name { get; set; } = "init"; }
                                     public class CircleDto : ShapeDto { }
                                     public class SquareDto : ShapeDto { }
                                     public class Pack { public IReadOnlyList<Badge> Badges { get; set; } = new List<Badge> { new(1) }; }
                                     public class Box : Pack { }
                                     public class PackDto { public IReadOnlyList<Badge> Badges { get; set; } = new List<Badge>(); }
                                     public class BoxDto : PackDto { }
                                     public class Strip { public int[] Data { get; set; } = { -1 }; }
                                     public class Tape : Strip { }
                                     public class StripDto { public uint[] Data { get; set; } = { }; }
                                     public class TapeDto : StripDto { }
                                     public struct Spot { public int Number { get; set; } public int Rest { get; set; } }
                                     public struct SpotDto { public int Number { get; set; } public int Rest { get; set; } }
                                     public class NodeIn { public int Number { get; set; } = 7; public string Name { get; set; } = "in"; public string Other { get; set; } = "other"; public string? Note { get; set; } public IReadOnlyList<Badge> Badges { get; set; } = new List<Badge> { new(1) }; public NodeIn? Next { get; set; } public List<NodeIn> Kids { get; set; } = new(); public Pair? Held { get; set; } }
                                     public class Node { public int Number { get; set; } public string Name { get; set; } = "init"; public string Other { get; set; } = "init"; public string? Note { get; set; } = "init"; public IReadOnlyList<Badge> Badges { get; set; } = new List<Badge>(); public Node? Next { get; set; } public List<Node> Kids { get; set; } = new(); public PairDto? Held { get; set; } }
                                     public class Pair { public NodeIn? One { get; set; } }
                                     public class PairDto { public Node? One { get; set; } }

                                     """;

        private static readonly string[] Modes = ["", "(ReferenceHandling = ReferenceHandlingStrategy.Preserve)", "(OnCycle = OnCycleStrategy.SetNull)"];

        private const string Methods = "private static string Mask(string s) => \"***\"; private static int Twice(int n) => 2 * n; private static bool Never(object a) => false; private static int Fixed() => 42; ";

        private const string Shared = "the map of that pair, which is shared by every route to it and takes its configuration only from directives that name the pair";

        private static string ItsOwn(string map)
        {
            return $"'{map}', which takes its configuration from what stands on it and from directives that name the pair";
        }

        private static string Said(string written, string from, string to, string there, string remedy, string through = Shared, string severity = "Warning")
        {
            return $"DWARF090 {severity}: {written} on 'Map' does not reach {ReportText.One(from)}: it becomes {ReportText.One(to)} through {through}. There {there}. {remedy}";
        }

        private static string ForItToo(string remedy, string meant)
        {
            var everywhere = Everywhere(remedy);
            return $"Write {remedy} on the mapper class{(everywhere.Length > 0 ? everywhere : " for it to hold there too")}, or {meant} to say that it is meant.";
        }

        /// <summary>One that names the type that is made alone holds for more maps than the one it is advised for, and the report says so.</summary>
        private static string Everywhere(string remedy)
        {
            return remedy.StartsWith("[MapIgnore<", StringComparison.Ordinal) || remedy.StartsWith("[MapValue<", StringComparison.Ordinal)
                ? $", where it holds for every map into '{remedy[(remedy.IndexOf('<', StringComparison.Ordinal) + 1)..remedy.IndexOf(">(", StringComparison.Ordinal)]}'"
                : "";
        }

        // ── A dispatch ─────────────────────────────────────────────────────────────────────────────────────────────

        private const string Arms = "[MapDerivedType<Dog, DogDto>] [MapDerivedType<Animal, AnimalDto>] public partial AnimalDto Map(Animal a); ";

        /// <summary>The arm of the method's own pair is mapped as the method says. The other one says itself what holds for it.</summary>
        [Theory]
        [InlineData("[MapIgnore(\"Number\")]", "'Number' is mapped from 'Number'", "[MapIgnore<DogDto>(\"Number\")]", "[MapProperty<Dog, DogDto>(\"Number\", \"Number\")]", "Number", "0|7", "0|0")]
        [InlineData("[MapProperty(\"Other\", \"Name\")]", "'Name' is mapped from 'Name'", "[MapProperty<Dog, DogDto>(\"Other\", \"Name\")]", "[MapProperty<Dog, DogDto>(\"Name\", \"Name\")]", "Name", "o|n", "o|o")]
        [InlineData("[MapProperty(\"Number\", \"Number\", Use = nameof(Twice))]", "'Number' is mapped from 'Number'", "[MapProperty<Dog, DogDto>(\"Number\", \"Number\", Use = nameof(Twice))]", "[MapProperty<Dog, DogDto>(\"Number\", \"Number\")]", "Number", "14|7", "14|14")]
        [InlineData("[MapProperty(\"Name\", \"Name\", When = nameof(Never))]", "'Name' is mapped from 'Name'", "[MapProperty<Dog, DogDto>(\"Name\", \"Name\", When = nameof(Never))]", "[MapProperty<Dog, DogDto>(\"Name\", \"Name\")]", "Name", "init|n", "init|init")]
        [InlineData("[MapProperty(\"Note\", \"Note\", NullSubstitute = \"none\")]", "'Note' is mapped from 'Note'", "[MapProperty<Dog, DogDto>(\"Note\", \"Note\", NullSubstitute = \"none\")]", "[MapProperty<Dog, DogDto>(\"Note\", \"Note\")]", "Note", "none|null", "none|none")]
        [InlineData("[MapValue(\"Number\", 42)]", "'Number' is mapped from 'Number'", "[MapValue<DogDto>(\"Number\", 42)]", "[MapProperty<Dog, DogDto>(\"Number\", \"Number\")]", "Number", "42|7", "42|42")]
        [InlineData("[MapValue(\"Number\", Use = nameof(Fixed))]", "'Number' is mapped from 'Number'", "[MapValue<DogDto>(\"Number\", Use = nameof(Fixed))]", "[MapProperty<Dog, DogDto>(\"Number\", \"Number\")]", "Number", "42|7", "42|42")]
        [InlineData("[MapNullSkip]", "a member whose source is null is assigned", "[MapNullSkip<Dog, DogDto>]", "[MapNullSkip<Dog, DogDto>(false)]", "Note", "init|null", "init|init")]
        public void An_arm_of_another_pair_is_reported(string directive, string there, string remedy, string meant, string read, string before, string after)
        {
            foreach (var mode in Modes)
            {
                Assert.Equal((mode, Said(directive, "Dog", "DogDto", there + " as if nothing were said of it", ForItToo(remedy, meant))), (mode, Reported(directive + " " + Arms, mode)));
                Assert.Equal((mode, before), (mode, OfBoth(directive + " " + Arms, mode, read)));

                // What the report says to write does what the report says of it.
                Assert.Equal((mode, "", after), (mode, Reported(directive + " " + Arms, mode, remedy), OfBoth(directive + " " + Arms, mode, read, remedy)));
                Assert.Equal((mode, "", before), (mode, Reported(directive + " " + Arms, mode, meant), OfBoth(directive + " " + Arms, mode, read, meant)));
            }
        }

        /// <summary>
        ///     One that names the type that is made alone holds for every map into it, as its report says: for one that is declared for another
        ///     source too, which the class had mapped with the member.
        /// </summary>
        [Fact]
        public void What_is_advised_for_the_type_that_is_made_holds_for_every_map_into_it()
        {
            const string other = "public partial DogDto Other(Pup p); ";
            const string types = "public class Pup : Dog { } ";
            const string run = "var m = new M(); return $\"{m.Other(new Pup { Number = 3 }).Number}|{m.Map(new Dog()).Number}\";";

            Assert.Equal("3|7", Result(other + "[MapIgnore(\"Number\")] " + Arms, "", run, types: types));
            Assert.Equal(("", "0|0"), (Reported(other + "[MapIgnore(\"Number\")] " + Arms, "", "[MapIgnore<DogDto>(\"Number\")]", types), Result(other + "[MapIgnore(\"Number\")] " + Arms, "", run, "[MapIgnore<DogDto>(\"Number\")]", types)));
        }

        /// <summary>The other way round, in a class that skips a null.</summary>
        [Theory]
        [InlineData("(SkipNullSourceMembers = true)")]
        [InlineData("(SkipNullSourceMembers = true, ReferenceHandling = ReferenceHandlingStrategy.Preserve)")]
        [InlineData("(SkipNullSourceMembers = true, OnCycle = OnCycleStrategy.SetNull)")]
        public void An_arm_that_keeps_a_value_where_the_method_assigns_a_null_is_reported(string mode)
        {
            const string map = "[MapNullSkip(false)] " + Arms;

            Assert.Equal(Said("[MapNullSkip(false)]", "Dog", "DogDto", "a member whose source is null keeps its value as if nothing were said of it", ForItToo("[MapNullSkip<Dog, DogDto>(false)]", "[MapNullSkip<Dog, DogDto>(true)]")),
                Reported(map, mode));
            Assert.Equal("null|init", OfBoth(map, mode, "Note"));
            Assert.Equal(("", "null|null"), (Reported(map, mode, "[MapNullSkip<Dog, DogDto>(false)]"), OfBoth(map, mode, "Note", "[MapNullSkip<Dog, DogDto>(false)]")));
            Assert.Equal(("", "null|init"), (Reported(map, mode, "[MapNullSkip<Dog, DogDto>(true)]"), OfBoth(map, mode, "Note", "[MapNullSkip<Dog, DogDto>(true)]")));
        }

        /// <summary>Three things that cannot be said of a pair. A declared map of the pair says them; that they are not meant for it, the class can say.</summary>
        [Theory]
        [InlineData("[MapShare(\"Badges\")]", "[MapShare]", "Badges", "Pack", "Box", "ReferenceEquals(s.Badges, d.Badges)", "True|False", "True|True")]
        [InlineData("[Reinterpret(\"Data\")]", "[Reinterpret]", "Data", "Strip", "Tape", "d.Data[0]", "4294967295|overflow", "4294967295|4294967295")]
        public void An_arm_that_only_a_declared_map_can_speak_for_is_reported(string directive, string name, string member, string from, string arm, string read, string before, string after)
        {
            var map = $"{directive} [MapDerivedType<{arm}, {arm}Dto>] [MapDerivedType<{from}, {from}Dto>] public partial {from}Dto Map({from} a); ";
            var own = $"public partial {arm}Dto Own({arm} source); ";
            var there = $"'{member}' is mapped from '{member}' as if nothing were said of it";
            var meant = $"[MapProperty<{arm}, {arm}Dto>(\"{member}\", \"{member}\")]";
            foreach (var mode in Modes)
            {
                Assert.Equal((mode, Said(directive, arm, arm + "Dto", there, $"{name} cannot name a pair: put it on a declared map of the pair, 'partial {arm}Dto <Name>({arm} source)', as well, or write {meant} on the mapper class to say that it is meant.")),
                    (mode, Reported(map, mode)));
                Assert.Equal((mode, Said(directive, arm, arm + "Dto", there, $"{name} cannot name a pair: put it on 'Own({arm})' as well, or write {meant} on the mapper class to say that it is meant.", ItsOwn($"Own({arm})"))),
                    (mode, Reported(map + own, mode)));
                Assert.Equal((mode, before, before), (mode, Read(map), Read(map + own)));

                Assert.Equal((mode, "", after), (mode, Reported(map + directive + " " + own, mode), Read(map + directive + " " + own)));
                Assert.Equal((mode, "", before), (mode, Reported(map, mode, meant), Read(map, meant)));

                string Read(string members, string onClass = "") => Result(members, mode, $"string Of({from} s) {{ try {{ var d = new M().Map(s); return $\"{{{read}}}\"; }} catch (OverflowException) {{ return \"overflow\"; }} }} return Of(new {from}()) + \"|\" + Of(new {arm}());", onClass);
            }
        }

        /// <summary>Where the arm has nothing for the member, there is nothing that could be said to be meant.</summary>
        [Theory]
        [InlineData("MapShare", "IReadOnlyList<Badge>", "IReadOnlyList<Badge>")]
        [InlineData("Reinterpret", "uint[]", "int[]")]
        public void An_arm_that_has_nothing_to_copy_is_sent_to_a_declared_map_alone(string directive, string from, string to)
        {
            var types = "public class Crate { public " + from + " Items { get; set; } = null!; } public class Chest : Crate { } " +
                        "public class CrateDto { public " + to + " Badges { get; set; } = null!; } public class ChestDto : CrateDto { } ";
            var map = "[" + directive + "(\"Badges\")] [MapProperty(\"Items\", \"Badges\")] [MapDerivedType<Chest, ChestDto>] [MapDerivedType<Crate, CrateDto>] public partial CrateDto Map(Crate c); ";

            Assert.Equal([
                    Said("[MapProperty(\"Items\", \"Badges\")]", "Chest", "ChestDto", "nothing is said of 'Badges'", "Write [MapProperty<Chest, ChestDto>(\"Items\", \"Badges\")] on the mapper class for it to hold there too."),
                    Said("[" + directive + "(\"Badges\")]", "Chest", "ChestDto", "nothing is said of 'Badges'",
                        "[" + directive + "] cannot name a pair: put it on a declared map of the pair, 'partial ChestDto <Name>(Chest source)', as well.")
                ],
                Reported(map, "", types: types).Split('\n').Where(r => r.StartsWith("DWARF090", StringComparison.Ordinal)));
            Assert.Equal("", Reported(map + "[" + directive + "(\"Badges\")] [MapProperty(\"Items\", \"Badges\")] public partial ChestDto Own(Chest c); ", "", types: types));
        }

        /// <summary>The form for a pair has no format, so with one the directive goes to a declared map as well.</summary>
        [Fact]
        public void An_arm_that_does_not_get_the_format_is_reported()
        {
            const string map = "[MapProperty(\"Born\", \"Name\", StringFormat = \"yyyy\")] " + Arms;
            const string there = "'Name' is mapped from 'Name' as if nothing were said of it";
            const string meant = "[MapProperty<Dog, DogDto>(\"Name\", \"Name\")]";

            Assert.Equal(Said("[MapProperty(\"Born\", \"Name\", StringFormat = \"yyyy\")]", "Dog", "DogDto", there, $"[MapProperty] with a StringFormat cannot name a pair: put it on 'Own(Dog)' as well, or write {meant} on the mapper class to say that it is meant.", ItsOwn("Own(Dog)")),
                Reported(map + "public partial DogDto Own(Dog d); ", ""));
            Assert.Equal(("", "2020|2020"), Both("[MapProperty(\"Born\", \"Name\", StringFormat = \"yyyy\")] public partial DogDto Own(Dog d); ", ""));
            Assert.Equal(("", "2020|n"), Both("", meant));

            static (string, string) Both(string own, string onClass) => (Reported(map + own, "", onClass), OfBoth(map + own, "", "Name", onClass));
        }

        /// <summary>A map of the arm's own says what holds there: the class can say it of the pair as well.</summary>
        [Theory]
        [InlineData("public partial DogDto Own(Dog d); ", "", true)]
        [InlineData("", "[GenerateMap<Dog, DogDto>] ", false)]
        public void An_arm_with_a_map_that_says_nothing_of_the_member_is_reported(string own, string onClass, bool named)
        {
            const string map = "[MapIgnore(\"Number\")] " + Arms;
            const string meant = "[MapProperty<Dog, DogDto>(\"Number\", \"Number\")]";
            foreach (var mode in Modes)
            {
                Assert.Equal((mode, Said("[MapIgnore(\"Number\")]", "Dog", "DogDto", "'Number' is mapped from 'Number' as if nothing were said of it", ForItToo("[MapIgnore<DogDto>(\"Number\")]", meant), named ? ItsOwn("Own(Dog)") : Shared)),
                    (mode, Reported(map + own, mode, onClass)));
                Assert.Equal((mode, "", "0|0"), (mode, Reported(map + own, mode, onClass + "[MapIgnore<DogDto>(\"Number\")]"), OfBoth(map + own, mode, "Number", onClass + "[MapIgnore<DogDto>(\"Number\")]")));
                Assert.Equal((mode, "", "0|7"), (mode, Reported(map + own, mode, onClass + meant), OfBoth(map + own, mode, "Number", onClass + meant)));
            }
        }

        /// <summary>Two maps can have one name. The arm goes to the one that takes its type, and the other has no part in it.</summary>
        [Fact]
        public void An_arm_is_reported_for_the_map_that_takes_it_and_for_no_namesake()
        {
            Assert.Equal(Said("[MapIgnore(\"Number\")]", "Circle", "CircleDto", "'Number' is mapped from 'Number' as if nothing were said of it", "Write [MapIgnore<CircleDto>(\"Number\")] on the mapper class instead, where it holds for every map into 'CircleDto'.", ItsOwn("Own(Circle)")),
                Reported("[MapIgnore(\"Number\")] [MapDerivedType<Circle, CircleDto>] public partial ShapeDto Map(Shape s); public partial CircleDto Own(Circle c); public partial SquareDto Own(Square s); ", ""));
        }

        /// <summary>What is said on the arm's own map is the answer, whatever it says of the member.</summary>
        [Theory]
        [InlineData("[MapIgnore(\"Number\")]", "0|0")]
        [InlineData("[MapProperty(\"Number\", \"Number\")]", "0|7")]
        [InlineData("[MapValue(\"Number\", 5)]", "0|5")]
        public void An_arm_whose_map_speaks_of_the_member_is_not_reported(string onIts, string expected)
        {
            const string map = "[MapIgnore(\"Number\")] " + Arms;
            foreach (var mode in Modes)
                Assert.Equal((mode, "", expected), (mode, Reported(map + onIts + " public partial DogDto Own(Dog d); ", mode), OfBoth(map + onIts + " public partial DogDto Own(Dog d); ", mode, "Number")));
        }

        /// <summary>A map of the method's own pair takes that arm as well, so nothing reads what stands on the dispatch.</summary>
        [Fact]
        public void The_arm_of_its_own_pair_that_another_map_takes_is_reported()
        {
            const string map = "public partial AnimalDto First(Animal a); [MapIgnore(\"Number\")] [MapDerivedType<Animal, AnimalDto>] public partial AnimalDto Map(Animal a); ";

            Assert.Equal(Said("[MapIgnore(\"Number\")]", "Animal", "AnimalDto", "'Number' is mapped from 'Number' as if nothing were said of it", "Write [MapIgnore<AnimalDto>(\"Number\")] on the mapper class instead, where it holds for every map into 'AnimalDto'.", ItsOwn("First(Animal)")),
                Reported(map, ""));
        }

        /// <summary>No arm is for the pair of the method, so nothing follows it: each pair says for itself what holds.</summary>
        [Fact]
        public void A_dispatch_without_an_arm_of_its_own_is_reported_for_each_arm()
        {
            const string map = "[MapIgnore(\"Number\")] [MapDerivedType<Circle, CircleDto>] [MapDerivedType<Square, SquareDto>] public partial ShapeDto Map(Shape s); ";
            const string read = "var m = new M(); return m.Map(new Circle()).Number + \"|\" + m.Map(new Square()).Number;";
            const string both = "[MapIgnore<CircleDto>(\"Number\")] [MapIgnore<SquareDto>(\"Number\")]";
            foreach (var mode in Modes)
            {
                Assert.Equal((mode, SaidOf("Circle") + "\n" + SaidOf("Square"), "7|7"), (mode, Reported(map, mode), Result(map, mode, read)));
                Assert.Equal((mode, SaidOf("Square"), "0|7"), (mode, Reported(map, mode, "[MapIgnore<CircleDto>(\"Number\")]"), Result(map, mode, read, "[MapIgnore<CircleDto>(\"Number\")]")));
                Assert.Equal((mode, "", "0|0"), (mode, Reported(map, mode, both), Result(map, mode, read, both)));
            }

            static string SaidOf(string from) =>
                Said("[MapIgnore(\"Number\")]", from, from + "Dto", "'Number' is mapped from 'Number' as if nothing were said of it", $"Write [MapIgnore<{from}Dto>(\"Number\")] on the mapper class instead, where it holds for every map into '{from}Dto'.");
        }

        /// <summary>Nothing follows the dispatch here either, so what cannot be said of a pair goes to the map that the arm has.</summary>
        [Fact]
        public void A_map_that_an_arm_has_is_named_where_only_a_declared_map_can_speak()
        {
            const string map = "[MapShare(\"Badges\")] [MapDerivedType<Box, BoxDto>] public partial object Map(object o); ";

            Assert.Equal(Said("[MapShare(\"Badges\")]", "Box", "BoxDto", "'Badges' is mapped from 'Badges' as if nothing were said of it", "[MapShare] cannot name a pair: put it on 'Own(Box)' instead.", ItsOwn("Own(Box)")),
                Reported(map + "public partial BoxDto Own(Box b); ", ""));
            Assert.Equal(Said("[MapShare(\"Badges\")]", "Box", "BoxDto", "'Badges' is mapped from 'Badges' as if nothing were said of it", "[MapShare] cannot name a pair: put it on a declared map of the pair, 'partial BoxDto <Name>(Box source)', instead."),
                Reported(map, ""));
            Assert.Equal("", Reported(map + "[MapShare(\"Badges\")] public partial BoxDto Own(Box b); ", ""));
        }

        /// <summary>
        ///     Where the object of the method's own pair has nothing to give, the directive is there to say what becomes of the member, which is what
        ///     DWARF119 advises. Another arm that has something is no loss then, and the report no warning.
        /// </summary>
        [Theory]
        [InlineData("[MapIgnore(\"Ribbon\")]", "GiftDto", "", "Ribbon", "[MapIgnore<GiftDto>(\"Ribbon\")]", "init|r")]
        [InlineData("[MapValue(\"Ribbon\", \"none\")]", "GiftDto", "", "Ribbon", "[MapValue<GiftDto>(\"Ribbon\", \"none\")]", "none|r")]
        [InlineData("[MapProperty(\"Name\", \"Ribbon\")]", "GiftDto", "", "Ribbon", "[MapProperty<Gift, GiftDto>(\"Name\", \"Ribbon\")]", "n|r")]
        [InlineData("[MapProperty(\"Name\", \"Ribbon\")]", "GiftRecord", "", "Ribbon", "[MapProperty<Gift, GiftRecord>(\"Name\", \"Ribbon\")]", "n|r")]
        [InlineData("[MapIgnore(\"Ribbon\")]", "GiftDto", "[Flatten(\"In\")]", "In.Ribbon", "[MapIgnore<GiftDto>(\"Ribbon\")]", "init|r")]
        public void What_only_another_arm_can_give_is_said_as_an_information(string directive, string to, string onIts, string from, string remedy, string read)
        {
            ArgumentNullException.ThrowIfNull(onIts);
            var types = "public class Order { public string Name { get; set; } = \"n\"; } " +
                        (from == "Ribbon" ? "public class Gift : Order { public string Ribbon { get; set; } = \"r\"; } " : "public class Wrap { public string Ribbon { get; set; } = \"r\"; } public class Gift : Order { public Wrap In { get; set; } = new(); } ") +
                        "public class GiftDto { public string Name { get; set; } = \"init\"; public string Ribbon { get; set; } = \"init\"; } public record GiftRecord(string Name, string Ribbon); ";
            foreach (var mode in Modes)
            {
                Assert.Equal((mode, SaidOfAGift(directive, to, onIts, from, remedy, "Info"), read), (mode, Reported(OfAGift(directive, to, onIts), mode, types: types), RibbonsOf(OfAGift(directive, to, onIts), mode, types)));
            }
        }

        /// <summary>But what the object of the method's own pair has is held back by the directive, by whatever name and on whatever way the other arm takes it.</summary>
        [Theory]
        [InlineData("by its name", "", "", "Ribbon", "public class Order { public string Ribbon { get; set; } = \"r\"; } ")]
        [InlineData("in another case", "(CaseInsensitive = true)", "", "ribbon", "public class Order { public string ribbon { get; set; } = \"r\"; } ")]
        [InlineData("out of an object", "", "[Flatten(\"In\")]", "In.Ribbon", "public class Wrap { public string Ribbon { get; set; } = \"r\"; } public class Order { public Wrap In { get; set; } = new(); } ")]
        public void What_the_object_of_its_own_pair_has_too_is_a_warning(string what, string option, string onIts, string from, string types)
        {
            ArgumentNullException.ThrowIfNull(onIts);
            const string directive = "[MapIgnore(\"Ribbon\")]";
            types += "public class Gift : Order { } public class GiftDto { public string Ribbon { get; set; } = \"init\"; } ";

            Assert.Equal((what, SaidOfAGift(directive, "GiftDto", onIts, from, "[MapIgnore<GiftDto>(\"Ribbon\")]", "Warning"), "init|r"),
                (what, Reported(OfAGift(directive, "GiftDto", onIts), option, types: types), RibbonsOf(OfAGift(directive, "GiftDto", onIts), option, types)));
        }

        private static string OfAGift(string directive, string to, string onIts)
        {
            return $"{directive} [MapDerivedType<Gift, {to}>] [MapDerivedType<Order, {to}>] public partial {to} Map(Order o); " + (onIts.Length > 0 ? $"{onIts} public partial {to} Own(Gift g); " : "");
        }

        private static string SaidOfAGift(string directive, string to, string onIts, string from, string remedy, string severity)
        {
            return Said(directive, "Gift", to, $"'Ribbon' is mapped from '{from}' as if nothing were said of it", ForItToo(remedy, $"[MapProperty<Gift, {to}>(\"{from}\", \"Ribbon\")]"), onIts.Length > 0 ? ItsOwn("Own(Gift)") : Shared, severity);
        }

        private static string RibbonsOf(string map, string mode, string types)
        {
            return Result(map, mode, "var m = new M(); return m.Map(new Order()).Ribbon + \"|\" + m.Map(new Gift()).Ribbon;", types: types);
        }

        /// <summary>An arm is asked about what it has, and one that has nothing of the kind is left alone.</summary>
        [Theory]
        [InlineData("a member that only the arm has", "[MapIgnore(\"Breed\")] " + Arms, "[MapIgnore(\"Breed\")]", "Dog", "'Breed' is mapped from 'Breed' as if nothing were said of it", "Write [MapIgnore<DogDto>(\"Breed\")] on the mapper class instead, where it holds for every map into 'DogDto'.")]
        [InlineData("one arm of two", "[MapIgnore(\"Number\")] [MapDerivedType<Circle, CircleDto>] [MapDerivedType<Town, TownDto>] public partial object Map(object o); ", "[MapIgnore(\"Number\")]", "Circle", "'Number' is mapped from 'Number' as if nothing were said of it", "Write [MapIgnore<CircleDto>(\"Number\")] on the mapper class instead, where it holds for every map into 'CircleDto'.")]
        [InlineData("a source that one arm of two has", "[MapProperty(\"Breed\", \"Name\")] [MapDerivedType<Circle, CircleDto>] [MapDerivedType<Dog, DogDto>] public partial object Map(object o); ", "[MapProperty(\"Breed\", \"Name\")]", "Dog", "'Name' is mapped from 'Name' as if nothing were said of it", "Write [MapProperty<Dog, DogDto>(\"Breed\", \"Name\")] on the mapper class instead.")]
        public void It_is_reported_for_the_arms_that_have_what_it_names(string what, string map, string written, string from, string there, string remedy)
        {
            Assert.Equal((what, Said(written, from, from + "Dto", there, remedy)), (what, Reported(map, "")));
        }

        /// <summary>What an arm cannot map is refused there, and to say that it is meant would be no way out.</summary>
        [Fact]
        public void An_arm_that_was_in_need_of_it_is_reported_beside_the_refusal()
        {
            const string types = "public class Beast { public string Name { get; set; } = \"n\"; public string Extra { get; set; } = \"e\"; } public class Wolf : Beast { } public class BeastDto { public string Name { get; set; } = \"\"; public string Extra { get; set; } = \"\"; } " +
                                 "public class WolfDto : BeastDto { public string Pack { get; set; } = \"\"; } ";
            const string map = "[MapProperty(\"Extra\", \"Pack\")] [MapDerivedType<Wolf, WolfDto>] public partial object Map(object o); ";

            var reported = Reported(map, "", types: types).Split('\n');

            Assert.Equal(["DWARF001", "DWARF090"], reported.Select(r => r.Split(' ')[0]));
            Assert.Equal(Said("[MapProperty(\"Extra\", \"Pack\")]", "Wolf", "WolfDto", "nothing is said of 'Pack'", "Write [MapProperty<Wolf, WolfDto>(\"Extra\", \"Pack\")] on the mapper class instead."),
                Assert.Single(reported, r => r.StartsWith("DWARF090", StringComparison.Ordinal)));
            Assert.Equal("", Reported(map, "", "[MapProperty<Wolf, WolfDto>(\"Extra\", \"Pack\")]", types));

            // Read by the arm of its own pair, and wanted by the other one, whose source lacks the member.
            const string more = "public class Fox { public string Name { get; set; } = \"n\"; public string Extra { get; set; } = \"e\"; } public class Vixen : Fox { } public class FoxDto { public string Name { get; set; } = \"\"; } public class VixenDto : FoxDto { public string Own { get; set; } = \"\"; } ";
            const string two = "[MapIgnore(\"Name\")] [MapDerivedType<Vixen, VixenDto>] [MapDerivedType<Fox, FoxDto>] public partial FoxDto Map(Fox f); ";
            Assert.Equal(Said("[MapIgnore(\"Name\")]", "Vixen", "VixenDto", "'Name' is mapped from 'Name' as if nothing were said of it", ForItToo("[MapIgnore<VixenDto>(\"Name\")]", "[MapProperty<Vixen, VixenDto>(\"Name\", \"Name\")]")),
                Assert.Single(Reported(two, "", types: more).Split('\n'), r => r.StartsWith("DWARF090", StringComparison.Ordinal)));

            // Read by the arm of its own pair, and what the other one cannot do without: there is no other way out.
            const string labelled = "public class Hen { public string Name { get; set; } = \"n\"; } public class Chick : Hen { } public class HenDto { public string Name { get; set; } = \"\"; public string Label { get; set; } = \"\"; } public class ChickDto : HenDto { } ";
            const string value = "[MapValue(\"Label\", \"x\")] [MapDerivedType<Chick, ChickDto>] [MapDerivedType<Hen, HenDto>] public partial HenDto Map(Hen h); ";
            Assert.Equal(Said("[MapValue(\"Label\", \"x\")]", "Chick", "ChickDto", "nothing is said of 'Label'", "Write [MapValue<ChickDto>(\"Label\", \"x\")] on the mapper class, where it holds for every map into 'ChickDto'."),
                Assert.Single(Reported(value, "", types: labelled).Split('\n'), r => r.StartsWith("DWARF090", StringComparison.Ordinal)));
            Assert.Equal("", Reported(value, "", "[MapValue<ChickDto>(\"Label\", \"x\")]", labelled));
        }

        /// <summary>A name that nothing has excludes nothing, on a dispatch as on every other map. A path is one, for an ignore.</summary>
        [Theory]
        [InlineData("Typo")]
        [InlineData("Name.Length")]
        public void An_ignore_on_a_dispatch_that_names_nothing_is_reported(string name)
        {
            foreach (var mode in Modes)
                Assert.Equal((mode, $"DWARF095 Warning: [MapIgnore(\"{name}\")] on 'Map' names no destination member of any object that is mapped there — it excludes nothing (directive names match exactly, including case); fix the name or remove the attribute"),
                    (mode, Reported($"[MapIgnore(\"{name}\")] " + Arms, mode)));
        }

        /// <summary>The arm of the method's own pair resolves what stands on the method, and says itself what is wrong with it.</summary>
        [Theory]
        [InlineData("[MapValue(\"Typo\", 1)]", "DWARF042")]
        [InlineData("[MapProperty(\"Number\", \"Typo\")]", "DWARF008")]
        [InlineData("[MapProperty(\"Typo\", \"Number\")]", "DWARF009")]
        [InlineData("[MapShare(\"Typo\")]", "DWARF104")]
        [InlineData("[Reinterpret(\"Typo\")]", "DWARF022")]
        [InlineData("[Flatten(\"Typo\")]", "DWARF016")]
        public void Any_other_that_names_nothing_is_reported_once(string directive, string id)
        {
            Assert.Equal((directive, id), (directive, string.Join(",", Reported(directive + " " + Arms, "").Split('\n').Select(r => r.Split(' ')[0]))));
        }

        [Theory]
        [InlineData("[MapIgnore(\"Typo\")]", "no object that is mapped there has what it names. Fix the name or remove it.")]
        [InlineData("[MapValue(\"Typo\", 1)]", "no object that is mapped there has what it names. Fix the name or remove it.")]
        [InlineData("[MapProperty(\"Number\", \"Typo\")]", "no object that is mapped there has what it names. Fix the name or remove it.")]
        [InlineData("[MapProperty(\"Typo\", \"Number\")]", "no object that is mapped there has what it names. Fix the name or remove it.")]
        [InlineData("[MapShare(\"Typo\")]", "no object that is mapped there has what it names. Fix the name or remove it.")]
        [InlineData("[Reinterpret(\"Typo\")]", "no object that is mapped there has what it names. Fix the name or remove it.")]
        [InlineData("[Flatten(\"Typo\")]", "no object that is mapped there takes anything out of 'Typo'. Fix the name or remove it.")]
        public void One_that_no_arm_can_follow_is_reported(string directive, string why)
        {
            Assert.Equal($"DWARF090 Warning: {directive} on 'Map' does not reach anything: {why}", Reported(directive + " [MapDerivedType<Circle, CircleDto>] public partial ShapeDto Map(Shape s); ", ""));
        }

        /// <summary>What a method written by hand makes of its object is its author's.</summary>
        [Fact]
        public void An_arm_that_a_method_written_by_hand_maps_is_not_reported()
        {
            const string hand = "private static DogDto Hand(Dog d) => new() { Number = 5 }; ";
            foreach (var mode in Modes) Assert.Equal((mode, "", "0|5"), (mode, Reported("[MapIgnore(\"Number\")] " + Arms + hand, mode), OfBoth("[MapIgnore(\"Number\")] " + Arms + hand, mode, "Number")));

            Assert.Equal("DWARF090 Warning: [MapIgnore(\"Number\")] on 'Map' does not reach anything: no object is mapped there by its members. Remove it.",
                Reported("[MapIgnore(\"Number\")] [MapDerivedType<Dog, DogDto>] public partial object Map(object o); " + hand, ""));

            // Beside an arm that is mapped by its members, it is about that one.
            Assert.Equal(Said("[MapIgnore(\"Number\")]", "Circle", "CircleDto", "'Number' is mapped from 'Number' as if nothing were said of it", "Write [MapIgnore<CircleDto>(\"Number\")] on the mapper class instead, where it holds for every map into 'CircleDto'."),
                Reported("[MapIgnore(\"Number\")] [MapDerivedType<Dog, DogDto>] [MapDerivedType<Circle, CircleDto>] public partial object Map(object o); " + hand, ""));
        }

        /// <summary>A map that has an error of its own is no ground for a claim about what is mapped behind it, and neither is a query.</summary>
        [Theory]
        [InlineData("a list whose map has an error", "[MapIgnore(\"Number\")] public partial List<List<int>> Map(List<List<Animal>> all); public partial List<int> Inner(List<Animal> all); ", "DWARF005")]
        [InlineData("an element whose map cannot be made", "[MapIgnore(\"Typo\")] public partial List<Lacking> Map(List<Animal> all); public partial Lacking One(Animal a); ", "DWARF024")]
        [InlineData("a query", "[MapIgnore(\"Typo\")] public partial List<IQueryable<AnimalDto>> Map(List<IQueryable<Animal>> all); public partial IQueryable<AnimalDto> Inner(IQueryable<Animal> all); ", "")]
        public void What_leads_to_a_map_that_nothing_is_known_of_is_not_said_to_reach_nothing(string what, string map, string ids)
        {
            var reported = Reported(map, "", types: "public class Lacking { public Lacking(string missing) { } } ");
            Assert.Equal((what, ids), (what, string.Join(",", reported.Split('\n').Select(line => line.Split(' ')[0]).Where(id => id != "DWARF078").Distinct(StringComparer.Ordinal))));
        }

        /// <summary>What comes to the same is not reported.</summary>
        [Theory]
        [InlineData("a member that is mapped so anyway", "[MapProperty(\"Name\", \"Name\")] " + Arms)]
        [InlineData("a pair without a null to skip", "[MapNullSkip] [MapDerivedType<Circle, CircleDto>] public partial ShapeDto Map(Shape s); ")]
        [InlineData("a source member that is said to be unread", "[MapIgnoreSource(\"Number\")] " + Arms)]
        [InlineData("a member that is only read, and that the source lacks", "[MapIgnore(\"Sum\")] public partial List<Total> Map(List<Town> all); ")]
        [InlineData("a parameter that has a value of its own, and that the source lacks", "[MapIgnore(\"Label\")] public partial List<Tagged> Map(List<Town> all); ")]
        [InlineData("a parameter that is given its own value, as another constructor would do without it", "[MapIgnore(\"Label\")] public partial List<Twofold> Map(List<Town> all); ")]
        [InlineData("a copy of what is no copy", "[MapShare(\"City\")] public partial List<TownDto> Map(List<Town> all); ")]
        [InlineData("structs without a null, copied as a block", "[MapNullSkip] public partial SpotDto[] Map(Spot[] all); ")]
        [InlineData("a null for a member that every new object has to be given", "[MapNullSkip] public partial List<Must> Map(List<Noted> all); ")]
        [InlineData("the parts of an object whose holder has them itself", "[Flatten(\"Place\")] public partial List<HomeDto> Map(List<Home> all); ")]
        [InlineData("the memory of a value that is given as it is", "[Reinterpret(\"Number\")] " + OfAList)]
        public void One_that_changes_nothing_there_is_not_reported(string what, string map)
        {
            const string types = "public class Total { public string City { get; set; } = \"\"; public int Sum => 1; } public record Tagged(string City, string Label = \"x\"); " +
                                 "public class Twofold { [DwarfMapperConstructor] public Twofold(string city, string label = \"x\") { City = city; Label = label; } public Twofold(string city) : this(city, \"y\") { } public string City { get; } public string Label { get; } } " +
                                 "public class Noted { public string? Note { get; set; } } public class Must { public required string? Note { get; set; } } " +
                                 "public class Home { public Town Place { get; set; } = new(); public string City { get; set; } = \"own\"; } public class HomeDto { public string City { get; set; } = \"\"; } ";
            foreach (var mode in Modes) Assert.Equal((what, mode, ""), (what, mode, Reported(map, mode, types: types)));
        }

        /// <summary>That a null is skipped, or is not, is nothing else where the mapper has it so.</summary>
        [Fact]
        public void A_null_skip_that_is_that_of_the_mapper_is_not_reported()
        {
            foreach (var map in new[] { OfAList, OfASpan, OfAStream })
            {
                Assert.Equal((map, ""), (map, Reported("[MapNullSkip(false)] " + map, "")));
                Assert.Equal((map, ""), (map, Reported("[MapNullSkip] " + map, "(SkipNullSourceMembers = true)")));
            }
        }

        /// <summary>
        ///     Structs that lie in memory as their targets do are copied as a block, which is what <c>[Reinterpret]</c> asks for. Under
        ///     <c>Preserve</c> they are mapped one by one.
        /// </summary>
        [Theory]
        [InlineData("Spot[] Data { get; set; } = { new() { Number = 7, Rest = 8 } };", "SpotDto[] Data { get; set; } = { };")]
        [InlineData("List<Spot> Data { get; set; } = new() { new() { Number = 7, Rest = 8 } };", "List<SpotDto> Data { get; set; } = new();")]
        public void The_memory_of_what_is_copied_as_a_block_anyway_is_not_reported(string holds, string takes)
        {
            var types = $"public class Roll {{ public {holds} }} public class RollDto {{ public {takes} }} ";
            const string map = "[Reinterpret(\"Data\")] public partial List<RollDto> Map(List<Roll> all); ";
            foreach (var mode in Modes)
            {
                var expected = mode.Contains("Preserve", StringComparison.Ordinal)
                    ? OnAWhole("[Reinterpret(\"Data\")]", "'Data' is mapped from 'Data' as if nothing were said of it", "[Reinterpret] cannot name a pair: put it on a declared map of the pair, 'partial RollDto <Name>(Roll source)', instead.", "Roll", "RollDto")
                    : "";
                Assert.Equal((mode, expected, "7 8"), (mode, Reported(map, mode, types: types), Result(map, mode, "var d = new M().Map(new List<Roll> { new() })[0].Data[0]; return d.Number + \" \" + d.Rest;", types: types)));
            }
        }

        /// <summary>A retired member is left out as it is, and one that is only read cannot take what its source has.</summary>
        [Fact]
        public void An_ignore_of_what_is_left_out_anyway_is_not_reported()
        {
            const string types = "public class Old { public string City { get; set; } = \"\"; public string Label { get; set; } = \"x\"; } public class OldDto { public string City { get; set; } = \"\"; [Obsolete(\"no\")] public string Label { get; set; } = \"y\"; } public class Shown { public string City => \"own\"; } ";
            const string retired = "[MapIgnore(\"Label\")] public partial List<OldDto> Map(List<Old> all); ";

            Assert.Equal("", Reported(retired, "(IgnoreObsoleteMembers = true)", types: types));
            Assert.Equal(OnAWhole("[MapIgnore(\"Label\")]", "'Label' is mapped from 'Label' as if nothing were said of it", "Write [MapIgnore<OldDto>(\"Label\")] on the mapper class instead, where it holds for every map into 'OldDto'.", "Old", "OldDto"), Reported(retired, "", types: types));

            Assert.Equal(["DWARF007", "DWARF090"], Reported("[MapIgnore(\"City\")] public partial List<Shown> Map(List<Old> all); ", "", types: types).Split('\n').Select(r => r.Split(' ')[0]));
            Assert.Equal("", Reported("[MapIgnore(\"City\")] public partial List<Shown> Map(List<Old> all); ", "", "[MapIgnore<Shown>(\"City\")]", types));

            // It takes both: a member that is not retired is not left out by the option, nor a retired one without it.
            const string lacking = "public class Plain { public string City { get; set; } = \"\"; public string Extra { get; set; } = \"\"; } public class Dated { public string City { get; set; } = \"\"; [Obsolete(\"no\")] public string Extra { get; set; } = \"\"; } ";
            foreach (var (to, option) in new[] { ("Plain", "(IgnoreObsoleteMembers = true)"), ("Dated", "") })
                Assert.Equal((to, OnAWhole("[MapIgnore(\"Extra\")]", "nothing is said of 'Extra'", $"Write [MapIgnore<{to}>(\"Extra\")] on the mapper class instead, where it holds for every map into '{to}'.", "Town", to)),
                    (to, Assert.Single(Reported($"[MapIgnore(\"Extra\")] public partial List<{to}> Map(List<Town> all); ", option, types: lacking).Split('\n'), r => r.StartsWith("DWARF090", StringComparison.Ordinal))));
        }

        // ── A map of a whole collection ────────────────────────────────────────────────────────────────────────────

        private const string OfAList = "public partial List<AnimalDto> Map(List<Animal> all); ";
        private const string OfASpan = "public partial void Map(ReadOnlySpan<Animal> all, Span<AnimalDto> into); ";
        private const string OfAStream = "public partial IAsyncEnumerable<AnimalDto> Map(IAsyncEnumerable<Animal> all); ";

        private static string OnAWhole(string written, string there, string remedy, string from = "Animal", string to = "AnimalDto", string through = Shared)
        {
            return Said(written, from, to, there, remedy, through);
        }

        /// <summary>Nothing on such a method is read: it is about the elements, and their map does not know the method.</summary>
        [Theory]
        [InlineData("a list", OfAList, "new M().Map(new List<Animal> { new() })[0].Number")]
        [InlineData("an array", "public partial AnimalDto[] Map(Animal[] all); ", "new M().Map(new Animal[] { new() })[0].Number")]
        [InlineData("a set", "public partial HashSet<AnimalDto> Map(List<Animal> all); ", "new M().Map(new List<Animal> { new() }).Single().Number")]
        [InlineData("a list of lists", "public partial List<List<AnimalDto>> Map(List<List<Animal>> all); ", "new M().Map(new List<List<Animal>> { new() { new() } })[0][0].Number")]
        [InlineData("a dictionary", "public partial Dictionary<string, AnimalDto> Map(Dictionary<string, Animal> all); ", "new M().Map(new Dictionary<string, Animal> { [\"a\"] = new() })[\"a\"].Number")]
        [InlineData("a dictionary of lists", "public partial Dictionary<string, List<AnimalDto>> Map(Dictionary<string, List<Animal>> all); ", "new M().Map(new Dictionary<string, List<Animal>> { [\"a\"] = new() { new() } })[\"a\"][0].Number")]
        [InlineData("a list that another map of the class maps", "public partial List<List<AnimalDto>> Map(List<List<Animal>> all); public partial List<AnimalDto> Inner(List<Animal> all); ", "new M().Map(new List<List<Animal>> { new() { new() } })[0][0].Number")]
        public void One_on_a_map_of_a_collection_is_reported(string what, string map, string read)
        {
            foreach (var mode in Modes)
            {
                Assert.Equal((what, mode, OnAWhole("[MapIgnore(\"Number\")]", "'Number' is mapped from 'Number' as if nothing were said of it", "Write [MapIgnore<AnimalDto>(\"Number\")] on the mapper class instead, where it holds for every map into 'AnimalDto'."), "7"),
                    (what, mode, Reported("[MapIgnore(\"Number\")] " + map, mode), Result("[MapIgnore(\"Number\")] " + map, mode, $"return $\"{{{read}}}\";")));
                Assert.Equal((what, mode, "", "0"), (what, mode, Reported(map, mode, "[MapIgnore<AnimalDto>(\"Number\")]"), Result(map, mode, $"return $\"{{{read}}}\";", "[MapIgnore<AnimalDto>(\"Number\")]")));
                // One that stands on both is said of the pair, and it holds.
                Assert.Equal((what, mode, ""), (what, mode, Reported("[MapIgnore(\"Number\")] " + map, mode, "[MapIgnore<AnimalDto>(\"Number\")]")));
            }
        }

        /// <summary>Whatever it says, it is quoted as it is written, and so is what the advice says to write.</summary>
        [Theory]
        [InlineData("[MapProperty(\"Other\", \"Name\")]", "'Name' is mapped from 'Name' as if nothing were said of it", "Write [MapProperty<Animal, AnimalDto>(\"Other\", \"Name\")] on the mapper class instead.")]
        [InlineData("[MapProperty(\"Name\", \"Name\", Use = nameof(Mask))]", "'Name' is mapped from 'Name' as if nothing were said of it", "Write [MapProperty<Animal, AnimalDto>(\"Name\", \"Name\", Use = nameof(Mask))] on the mapper class instead.")]
        [InlineData("[MapProperty(\"Name\", \"Name\", When = nameof(Never))]", "'Name' is mapped from 'Name' as if nothing were said of it", "Write [MapProperty<Animal, AnimalDto>(\"Name\", \"Name\", When = nameof(Never))] on the mapper class instead.")]
        [InlineData("[MapProperty(\"Note\", \"Note\", NullSubstitute = \"none\")]", "'Note' is mapped from 'Note' as if nothing were said of it", "Write [MapProperty<Animal, AnimalDto>(\"Note\", \"Note\", NullSubstitute = \"none\")] on the mapper class instead.")]
        [InlineData("[MapValue(\"Number\", 42)]", "'Number' is mapped from 'Number' as if nothing were said of it", "Write [MapValue<AnimalDto>(\"Number\", 42)] on the mapper class instead, where it holds for every map into 'AnimalDto'.")]
        [InlineData("[MapValue(\"Number\", Use = nameof(Fixed))]", "'Number' is mapped from 'Number' as if nothing were said of it", "Write [MapValue<AnimalDto>(\"Number\", Use = nameof(Fixed))] on the mapper class instead, where it holds for every map into 'AnimalDto'.")]
        [InlineData("[MapNullSkip]", "a member whose source is null is assigned as if nothing were said of it", "Write [MapNullSkip<Animal, AnimalDto>] on the mapper class instead.")]
        [InlineData("[MapNullSkip(true)]", "a member whose source is null is assigned as if nothing were said of it", "Write [MapNullSkip<Animal, AnimalDto>(true)] on the mapper class instead.")]
        public void It_is_quoted_as_it_is_written_and_so_is_its_remedy(string directive, string there, string remedy)
        {
            ArgumentNullException.ThrowIfNull(remedy);
            var onClass = remedy["Write ".Length..remedy.IndexOf(" on the mapper", StringComparison.Ordinal)];
            foreach (var map in new[] { OfAList, OfASpan, OfAStream })
            {
                Assert.Equal((map, OnAWhole(directive, there, remedy)), (map, Reported(directive + " " + map, "")));
                Assert.Equal((map, ""), (map, Reported(map, "", onClass)));
            }
        }

        [Theory]
        [InlineData("[MapShare(\"Badges\")]", "[MapShare]", "Pack", "'Badges' is mapped from 'Badges' as if nothing were said of it")]
        [InlineData("[Reinterpret(\"Data\")]", "[Reinterpret]", "Strip", "'Data' is mapped from 'Data' as if nothing were said of it")]
        [InlineData("[MapProperty(\"Born\", \"Name\", StringFormat = \"yyyy\")]", "[MapProperty] with a StringFormat", "Animal", "'Name' is mapped from 'Name' as if nothing were said of it")]
        public void One_that_cannot_be_said_of_a_pair_goes_to_a_declared_map(string directive, string name, string from, string there)
        {
            var own = $"public partial {from}Dto Own({from} source); ";
            foreach (var map in new[] { $"public partial List<{from}Dto> Map(List<{from}> all); ", $"public partial void Map(ReadOnlySpan<{from}> all, Span<{from}Dto> into); ", $"public partial IAsyncEnumerable<{from}Dto> Map(IAsyncEnumerable<{from}> all); " })
            {
                Assert.Equal((map, OnAWhole(directive, there, $"{name} cannot name a pair: put it on a declared map of the pair, 'partial {from}Dto <Name>({from} source)', instead.", from, from + "Dto")),
                    (map, Reported(directive + " " + map, "")));
                Assert.Equal((map, OnAWhole(directive, there, $"{name} cannot name a pair: put it on 'Own({from})' instead.", from, from + "Dto", ItsOwn($"Own({from})"))),
                    (map, Reported(directive + " " + map + own, "")));
                Assert.Equal((map, ""), (map, Reported(map + directive + " " + own, "")));
            }
        }

        /// <summary>An attribute cannot name an annotation or a tuple's element (CS8970), and names a type through the one it is in.</summary>
        [Theory]
        [InlineData("Crate<string?>", "Crate<string>", "Crate<string?>")]
        [InlineData("Crate<(int A, int B)>", "Crate<ValueTuple<int, int>>", "Crate<(int A, int B)>")]
        [InlineData("Outer.Crate", "Outer.Crate", "Crate")]
        public void The_types_of_its_remedy_are_written_as_an_attribute_can(string from, string inTheRemedy, string inTheText)
        {
            const string types = "public class Crate<T> { public int Number { get; set; } = 7; public T? What { get; set; } } public class CrateDto<T> { public int Number { get; set; } public T? What { get; set; } } " +
                                 "public static class Outer { public class Crate { public int Number { get; set; } = 7; } public class CrateDto { public int Number { get; set; } } } ";
            var map = $"public partial List<{Dto(from)}> Map(List<{from}> all); ";
            var remedy = $"[MapIgnore<{Dto(inTheRemedy)}>(\"Number\")]";

            Assert.Equal(OnAWhole("[MapIgnore(\"Number\")]", "'Number' is mapped from 'Number' as if nothing were said of it", $"Write {remedy} on the mapper class instead, where it holds for every map into '{Dto(inTheText)}'.", inTheText, Dto(inTheText)),
                Reported("[MapIgnore(\"Number\")] " + map, "", types: types));
            Assert.Equal(("", "0"), (Reported(map, "", remedy, types), Result(map, "", $"return new M().Map(new List<{from}> {{ new() }})[0].Number.ToString();", remedy, types)));

            static string Dto(string type)
            {
                ArgumentNullException.ThrowIfNull(type);
                return type.Replace("Crate", "CrateDto", StringComparison.Ordinal);
            }
        }

        /// <summary>The objects that the whole is made of, each pair for itself.</summary>
        [Theory]
        [InlineData("keys and values", "public partial Dictionary<CircleDto, SquareDto> Map(Dictionary<Circle, Square> all); ", "Circle", "Square")]
        [InlineData("the arms that take the elements", "public partial List<ShapeDto> Map(List<Shape> all); [MapDerivedType<Circle, CircleDto>] [MapDerivedType<Square, SquareDto>] public partial ShapeDto One(Shape s); ", "Circle", "Square")]
        public void Every_pair_that_has_the_member_is_reported(string what, string map, string one, string other)
        {
            foreach (var mode in Modes)
                Assert.Equal((what, mode, SaidOf(one) + "\n" + SaidOf(other)), (what, mode, Reported("[MapIgnore(\"Number\")] " + map, mode)));

            static string SaidOf(string from) =>
                OnAWhole("[MapIgnore(\"Number\")]", "'Number' is mapped from 'Number' as if nothing were said of it", $"Write [MapIgnore<{from}Dto>(\"Number\")] on the mapper class instead, where it holds for every map into '{from}Dto'.", from, from + "Dto");
        }

        /// <summary>An array of structs that is copied as a block is mapped member by member once something is said of its pair.</summary>
        [Theory]
        [InlineData("public partial SpotDto[] Map(Spot[] all); ", "var made = new M().Map(new[] { new Spot { Number = 7, Rest = 3 } });")]
        [InlineData("public partial List<SpotDto> Map(List<Spot> all); ", "var made = new M().Map(new List<Spot> { new() { Number = 7, Rest = 3 } });")]
        [InlineData("public partial void Map(ReadOnlySpan<Spot> all, Span<SpotDto> into); ", "var made = new SpotDto[1]; new M().Map(new[] { new Spot { Number = 7, Rest = 3 } }, made);")]
        public void Structs_that_are_copied_as_a_block_are_reported(string map, string make)
        {
            var read = make + " return made[0].Number + \" \" + made[0].Rest;";

            Assert.Equal((OnAWhole("[MapIgnore(\"Number\")]", "'Number' is mapped from 'Number' as if nothing were said of it", "Write [MapIgnore<SpotDto>(\"Number\")] on the mapper class instead, where it holds for every map into 'SpotDto'.", "Spot", "SpotDto"), "7 3"),
                (Reported("[MapIgnore(\"Number\")] " + map, ""), Result("[MapIgnore(\"Number\")] " + map, "", read)));
            Assert.Equal(("", "0 3"), (Reported(map, "", "[MapIgnore<SpotDto>(\"Number\")]"), Result(map, "", read, "[MapIgnore<SpotDto>(\"Number\")]")));
        }

        /// <summary>
        ///     A struct that is copied as a block has no constructor of its own, so a new one begins with the null that a skip would leave in
        ///     it. One that begins with something else is mapped member by member.
        /// </summary>
        [Fact]
        public void A_null_in_a_struct_is_reported_where_the_struct_begins_with_something_else()
        {
            const string types = "public struct Rest { public int Number { get; set; } public int? More { get; set; } } public struct RestDto { public RestDto() { Number = 0; More = 5; } public int Number { get; set; } public int? More { get; set; } } ";
            const string map = "public partial RestDto[] Map(Rest[] all); ";
            const string remedy = "[MapNullSkip<Rest, RestDto>]";
            const string read = "return new M().Map(new Rest[] { new() })[0].More is { } value ? value.ToString() : \"null\";";
            foreach (var mode in Modes)
            {
                Assert.Equal((mode, OnAWhole("[MapNullSkip]", "a member whose source is null is assigned as if nothing were said of it", $"Write {remedy} on the mapper class instead.", "Rest", "RestDto"), "null"),
                    (mode, Reported("[MapNullSkip] " + map, mode, types: types), Result("[MapNullSkip] " + map, mode, read, types: types)));
                Assert.Equal((mode, "", "5"), (mode, Reported(map, mode, remedy, types), Result(map, mode, read, remedy, types)));
            }

            var plain = types.Replace("public RestDto() { Number = 0; More = 5; } ", "", StringComparison.Ordinal);
            Assert.Equal(("", "null"), (Reported("[MapNullSkip] " + map, "", types: plain), Result("[MapNullSkip] " + map, "", read, types: plain)));
            Assert.Equal(("", "null"), (Reported(map, "", remedy, plain), Result(map, "", read, remedy, plain)));
        }

        [Theory]
        [InlineData("public partial AnimalDto One(Animal a); ", "", true)]
        [InlineData("", "[GenerateMap<Animal, AnimalDto>] ", false)]
        public void A_map_of_the_elements_that_says_nothing_of_the_member_is_reported(string one, string onClass, bool named)
        {
            foreach (var map in new[] { OfAList, OfASpan, OfAStream })
            {
                Assert.Equal((map, OnAWhole("[MapIgnore(\"Number\")]", "'Number' is mapped from 'Number' as if nothing were said of it", "Write [MapIgnore<AnimalDto>(\"Number\")] on the mapper class instead, where it holds for every map into 'AnimalDto'.", through: named ? ItsOwn("One(Animal)") : Shared)),
                    (map, Reported("[MapIgnore(\"Number\")] " + map + one, "", onClass)));
                Assert.Equal((map, ""), (map, Reported("[MapIgnore(\"Number\")] " + map + (named ? "[MapIgnore(\"Number\")] " + one : one), "", onClass + (named ? "" : "[MapIgnore<AnimalDto>(\"Number\")]"))));
            }
        }

        /// <summary>A query of the pair speaks for what queries write out. The map of the elements does not know it.</summary>
        [Theory]
        [InlineData("[MapValue(\"Number\", 42)]", "[MapValue(\"Number\", 41)]", "'Number' is mapped from 'Number'", "[MapValue<AnimalDto>(\"Number\", 42)]")]
        [InlineData("[MapNullSkip]", "[MapNullSkip(false)]", "a member whose source is null is assigned", "[MapNullSkip<Animal, AnimalDto>]")]
        public void What_a_query_of_the_pair_says_is_not_said_of_a_map(string directive, string ofTheQuery, string there, string remedy)
        {
            ArgumentNullException.ThrowIfNull(remedy);
            foreach (var map in new[] { OfAList, OfASpan, OfAStream })
                Assert.Equal((map, OnAWhole(directive, there + " as if nothing were said of it", $"Write {remedy} on the mapper class instead{Everywhere(remedy)}.")),
                    (map, Reported(directive + " " + map + ofTheQuery + " public partial IQueryable<AnimalDto> All(IQueryable<Animal> all); ", "")));
        }

        /// <summary>A member that the pair cannot map without it is refused there, and this says why what was written is no help.</summary>
        [Theory]
        [InlineData("a name that the source lacks", "public class Out { public string Label { get; set; } = \"\"; } ", "[MapProperty(\"City\", \"Label\")]", "[MapProperty<Town, Out>(\"City\", \"Label\")]", "DWARF001")]
        [InlineData("a member that has no source", "public class Out { public string City { get; set; } = \"\"; public string Extra { get; set; } = \"\"; } ", "[MapIgnore(\"Extra\")]", "[MapIgnore<Out>(\"Extra\")]", "DWARF001")]
        [InlineData("a parameter that has no source", "public record Out(string Label); ", "[MapProperty(\"City\", \"Label\")]", "[MapProperty<Town, Out>(\"City\", \"Label\")]", "DWARF024")]
        [InlineData("a parameter by a name that no member has", "public class Out { public Out(string amount) { Total = amount; } public string Total { get; } } ", "[MapProperty(\"City\", \"amount\")]", "[MapProperty<Town, Out>(\"City\", \"amount\")]", "DWARF024")]
        [InlineData("a member beside a parameter with a value of its own", "public class Out { public Out(string label = \"x\") { Label = label; } public string Label { get; } public string City { get; set; } = \"\"; public string Extra { get; set; } = \"\"; } ", "[MapIgnore(\"Extra\")]", "[MapIgnore<Out>(\"Extra\")]", "DWARF001")]
        [InlineData("a member that a constructor not called would set", "public class Out { public Out() { } public Out(string label) { Label = label; } public string Label { get; set; } = \"\"; public string City { get; set; } = \"\"; } ", "[MapIgnore(\"Label\")]", "[MapIgnore<Out>(\"Label\")]", "DWARF001")]
        [InlineData("a value for one that has no source", "public class Out { public string City { get; set; } = \"\"; public string Label { get; set; } = \"\"; } ", "[MapValue(\"Label\", \"x\")]", "[MapValue<Out>(\"Label\", \"x\")]", "DWARF001")]
        public void One_that_a_refused_pair_was_in_need_of_is_reported_beside_the_refusal(string what, string type, string directive, string remedy, string refusal)
        {
            ArgumentNullException.ThrowIfNull(remedy);
            var member = remedy.Split('"')[^2] == "x" ? "Label" : remedy.Split('"')[^2];
            var expected = OnAWhole(directive, $"nothing is said of '{member}'", $"Write {remedy} on the mapper class instead{Everywhere(remedy)}.", "Town", "Out");
            foreach (var map in new[] { "public partial List<Out> Map(List<Town> all); ", "public partial void Map(ReadOnlySpan<Town> all, Span<Out> into); ", "public partial IAsyncEnumerable<Out> Map(IAsyncEnumerable<Town> all); " })
            {
                var reported = Reported(directive + " " + map, "", types: type).Split('\n');

                Assert.Equal((what, map, expected), (what, map, Assert.Single(reported, r => r.StartsWith("DWARF090", StringComparison.Ordinal))));
                Assert.Contains(reported, r => r.StartsWith(refusal, StringComparison.Ordinal));
                Assert.Equal((what, map, ""), (what, map, Reported(map, "", remedy, type)));
            }
        }

        /// <summary>A parameter that has to be given cannot be ignored. Said of the pair that is refused (DWARF079), with what can be done instead.</summary>
        [Theory]
        [InlineData("Town", "nothing is said of 'Label'", "DWARF024,DWARF090")]
        [InlineData("Named", "'Label' is mapped from 'Label' as if nothing were said of it", "DWARF090")]
        public void An_ignore_of_what_a_constructor_has_to_be_given_is_reported_as_any_other(string from, string there, string ids)
        {
            const string types = "public class Named { public string Label { get; set; } = \"l\"; } public class Out { public Out(string label) { Label = label; } public string Label { get; set; } } ";
            var map = $"public partial List<Out> Map(List<{from}> all); ";
            var reported = Reported("[MapIgnore(\"Label\")] " + map, "", types: types).Split('\n');

            Assert.Equal(ids, string.Join(",", reported.Select(r => r.Split(' ')[0])));
            Assert.Equal(OnAWhole("[MapIgnore(\"Label\")]", there, "Write [MapIgnore<Out>(\"Label\")] on the mapper class instead, where it holds for every map into 'Out'.", from, "Out"), reported[^1]);
            Assert.StartsWith("DWARF079 Error: Destination member 'Label' cannot be ignored: the constructor of 'Demo.Out' has to be given its parameter 'label'.", Reported(map, "", "[MapIgnore<Out>(\"Label\")]", types), StringComparison.Ordinal);
        }

        /// <summary>What a flattened object gives is asked for member by member.</summary>
        [Fact]
        public void A_flattened_object_of_the_elements_is_reported()
        {
            const string types = "public class Home { public Town Place { get; set; } = new(); } public class HomeDto { public string City { get; set; } = \"\"; } ";
            foreach (var map in new[] { "public partial List<HomeDto> Map(List<Home> all); ", "public partial void Map(ReadOnlySpan<Home> all, Span<HomeDto> into); ", "public partial IAsyncEnumerable<HomeDto> Map(IAsyncEnumerable<Home> all); " })
            {
                var reported = Reported("[Flatten(\"Place\")] " + map, "", types: types).Split('\n');

                Assert.Equal((map, OnAWhole("[Flatten(\"Place\")]", "nothing is taken out of 'Place'", "Write [MapProperty<Home, HomeDto>(\"Place.<leaf>\", \"<leaf>\")] on the mapper class, one for each leaf.", "Home", "HomeDto")),
                    (map, Assert.Single(reported, r => r.StartsWith("DWARF090", StringComparison.Ordinal))));
                Assert.Equal((map, ""), (map, Reported("[Flatten(\"Place\")] " + map, "", "[MapProperty<Home, HomeDto>(\"Place.City\", \"City\")]", types)));

                // The map of the elements does the same, and what it takes out is a member like any other.
                const string one = "[Flatten(\"Place\")] public partial HomeDto One(Home h); ";
                Assert.Equal((map, ""), (map, Reported("[Flatten(\"Place\")] " + map + one, "", types: types)));
                Assert.Equal((map, OnAWhole("[MapIgnore(\"City\")]", "'City' is mapped from 'Place.City' as if nothing were said of it", "Write [MapIgnore<HomeDto>(\"City\")] on the mapper class instead, where it holds for every map into 'HomeDto'.", "Home", "HomeDto", ItsOwn("One(Home)"))),
                    (map, Reported("[MapIgnore(\"City\")] " + map + one, "", types: types)));
                Assert.Equal((map, ""), (map, Reported("[MapIgnore(\"City\")] " + map + one, "", "[MapIgnore<HomeDto>(\"City\")]", types)));
            }
        }

        /// <summary>The parts of an object are found as the class compares names, and where none is found nothing is taken out.</summary>
        [Fact]
        public void The_parts_of_a_flattened_object_are_found_as_the_class_compares_names()
        {
            const string types = "public class Low { public string city { get; set; } = \"low\"; } public class Nest { public Low Place { get; set; } = new(); } public class NestDto { public string City { get; set; } = \"\"; } ";

            Assert.Equal("DWARF090 Warning: [Flatten(\"Place\")] on 'Map' does not reach anything: no object that is mapped there takes anything out of 'Place'. Fix the name or remove it.", Only(""));
            Assert.Equal(OnAWhole("[Flatten(\"Place\")]", "nothing is taken out of 'Place'", "Write [MapProperty<Nest, NestDto>(\"Place.<leaf>\", \"<leaf>\")] on the mapper class, one for each leaf.", "Nest", "NestDto"),
                Only("(CaseInsensitive = true)"));

            string Only(string option) =>
                Assert.Single(Reported("[Flatten(\"Place\")] public partial List<NestDto> Map(List<Nest> all); ", option, types: types).Split('\n'), r => r.StartsWith("DWARF090", StringComparison.Ordinal));
        }

        /// <summary>A part goes to a member that can be set, that the holder does not have itself, and that is not left out as an obsolete one.</summary>
        [Theory]
        [InlineData("Nest", "NestDto", "", "", "DWARF001,DWARF090")]
        [InlineData("Nest", "NestDto", "", "[MapIgnore<NestDto>(\"City\")]", "")]
        [InlineData("Nest", "NestDto", "", "[MapProperty<Nest, NestDto>(\"Place.City\", \"City\")]", "")]
        [InlineData("Nest", "Made", "", "", "DWARF024,DWARF090")]
        [InlineData("Nest", "Eased", "", "", "DWARF090")]
        [InlineData("Nest", "Twofold", "", "", "DWARF090")]
        [InlineData("Nest", "Twofold", "", "[MapProperty<Nest, Twofold>(\"Place.City\", \"City\")]", "")]
        [InlineData("Nest", "Dated", "", "", "DWARF001,DWARF090")]
        [InlineData("Nest", "Dated", "(IgnoreObsoleteMembers = true)", "", "")]
        [InlineData("Nest", "Shown", "", "", "")]
        [InlineData("Odd", "NestDto", "", "", "DWARF005")]
        public void The_parts_of_a_flattened_object_are_missed_where_a_member_would_take_one(string from, string to, string option, string onClass, string ids)
        {
            const string types = "public class Nest { public Town Place { get; set; } = new(); } public class NestDto { public string City { get; set; } = \"\"; } " +
                                 "public class Odd { public Town Place { get; set; } = new(); public Uri[] City { get; set; } = { }; } public class Dated { [Obsolete(\"no\")] public string City { get; set; } = \"\"; } " +
                                 "public class Shown { public string City => \"own\"; } public class Made { public Made(string city) { City = city; } public string City { get; } } " +
                                 "public class Eased { public Eased(string city = \"x\") { City = city; } public string City { get; } } " +
                                 "public class Twofold { [DwarfMapperConstructor] public Twofold(string city = \"x\") { City = city; } public Twofold() : this(\"y\") { } public string City { get; } } ";
            var reports = Reported($"[Flatten(\"Place\")] public partial List<{to}> Map(List<{from}> all); ", option, onClass, types).Split('\n');

            Assert.Equal(ids, string.Join(",", reports.Select(r => r.Split(' ')[0])));
            foreach (var report in reports.Where(r => r.StartsWith("DWARF090", StringComparison.Ordinal)))
                Assert.Equal(OnAWhole("[Flatten(\"Place\")]", "nothing is taken out of 'Place'", $"Write [MapProperty<{from}, {to}>(\"Place.<leaf>\", \"<leaf>\")] on the mapper class, one for each leaf.", from, to), report);
        }

        /// <summary>
        ///     Whatever speaks of the member on the elements' own map is the answer: an ignore of the pair, or a value, would be refused
        ///     beside these. Three of them say how the member is copied and not from which one, so a plain rename can still be meant.
        /// </summary>
        [Theory]
        [InlineData("[MapShare(\"What\")]", "Shown", "What[0].Id", true)]
        [InlineData("[Reinterpret(\"What\")]", "Bytes", "What[0]", true)]
        [InlineData("[MapDenseEnumKeys(\"What\")]", "Tally", "What.First", true)]
        [InlineData("[FlattenGraph(\"Other\", \"What\")]", "Whole", "What[0].Number", false)]
        public void What_the_map_of_the_elements_says_of_the_member_is_the_answer(string says, string from, string read, bool takesARename)
        {
            ArgumentNullException.ThrowIfNull(says);
            const string types = "public class Shown { public IReadOnlyList<Badge> What { get; set; } = new List<Badge> { new(1) }; public IReadOnlyList<Badge> Other { get; set; } = new List<Badge> { new(2) }; } public class ShownDto { public IReadOnlyList<Badge> What { get; set; } = new List<Badge>(); } " +
                                 "public class Bytes { public int[] What { get; set; } = { 1 }; public int[] Other { get; set; } = { 2 }; } public class BytesDto { public uint[] What { get; set; } = { }; } " +
                                 "public enum Hue { Red, Green } [System.Runtime.CompilerServices.InlineArray(2)] public struct Two { private long _first; public readonly long First => _first; } " +
                                 "public class Tally { public Dictionary<Hue, long> What { get; set; } = new() { [Hue.Red] = 1 }; public Dictionary<Hue, long> Other { get; set; } = new() { [Hue.Red] = 2 }; } public class TallyDto { public Two What { get; set; } } " +
                                 "public class Part { public int Number { get; set; } = 1; public List<Part> Parts { get; set; } = new(); } public class PartDto { public int Number { get; set; } } public class Whole { public Part Other { get; set; } = new(); } public class WholeDto { public List<PartDto> What { get; set; } = new(); } ";
            const string rename = "[MapProperty(\"Other\", \"What\")]";
            var ofThePair = $"[MapProperty<{from}, {from}Dto>(\"Other\", \"What\")]";
            var one = $"{says} public partial {from}Dto One({from} source); ";
            foreach (var map in new[] { $"public partial List<{from}Dto> Map(List<{from}> all); ", $"public partial void Map(ReadOnlySpan<{from}> all, Span<{from}Dto> into); ", $"[MapDerivedType<{from}, {from}Dto>] public partial object Map(object o); " })
            {
                foreach (var directive in new[] { "[MapIgnore(\"What\")]", "[MapValue(\"What\", Use = nameof(Fixed))]", "[MapProperty(\"Other\", \"What\", When = nameof(Never))]", "[MapProperty(\"Other\", \"What.Capacity\", When = nameof(Never))]" })
                    Assert.Equal((map, directive, ""), (map, directive, Reported(directive + " " + map + one, "", types: types)));

                Assert.Equal((map, $"DWARF012 Error: Destination member 'What' is both ignored via [MapIgnore] and mapped via {says.Split('(')[0]}]; remove one"),
                    (map, Reported(map + one, "", $"[MapIgnore<{from}Dto>(\"What\")]", types)));
                Assert.Equal((map, takesARename ? OnAWhole(rename, "'What' is mapped from 'What' as if nothing were said of it", $"Write {ofThePair} on the mapper class instead.", from, from + "Dto", ItsOwn($"One({from})")) : ""),
                    (map, Reported(rename + " " + map + one, "", types: types)));
            }

            var run = $"return new M().One(new {from}()).{read}.ToString();";
            Assert.Equal("1", Result(one, "", run, types: types));
            if (takesARename)
            {
                Assert.Equal(("", "2"), (Reported(rename + $" public partial List<{from}Dto> Map(List<{from}> all); " + one, "", ofThePair, types), Result(one, "", run, ofThePair, types)));
            }
        }

        /// <summary>
        ///     The collection that a <c>[FlattenGraph]</c> fills is empty for a null root, whatever is said of a null. So a skip is asked
        ///     about the other members alone.
        /// </summary>
        [Fact]
        public void A_null_skip_is_not_asked_of_what_a_graph_fills()
        {
            const string types = "public class Part { public int Number { get; set; } public List<Part> Parts { get; set; } = new(); } public class PartDto { public int Number { get; set; } } " +
                                 "public class Tree { public Part? Root { get; set; } } public class TreeDto { public List<PartDto> Flat { get; set; } = new() { new() }; } public class Noted : Tree { public string? Note { get; set; } } public class NotedDto : TreeDto { public string? Note { get; set; } = \"init\"; } ";
            const string ofTrees = "public partial List<TreeDto> Map(List<Tree> all); ";
            const string ofNoted = "public partial List<NotedDto> Map(List<Noted> all); ";
            const string graph = "[FlattenGraph(\"Root\", \"Flat\")] ";
            const string one = graph + "public partial TreeDto One(Tree t); ";

            Assert.Equal("", Reported("[MapNullSkip] " + ofTrees + one, "", types: types));
            Assert.Equal(("0", "0"), (Count(""), Count("[MapNullSkip<Tree, TreeDto>] ")));
            Assert.Equal(OnAWhole("[MapNullSkip]", "a member whose source is null is assigned as if nothing were said of it", "Write [MapNullSkip<Noted, NotedDto>] on the mapper class instead.", "Noted", "NotedDto", ItsOwn("One(Noted)")),
                Reported("[MapNullSkip] " + ofNoted + graph + "public partial NotedDto One(Noted n); ", "", types: types));

            string Count(string onClass) => Result(ofTrees + one, "", "return new M().Map(new List<Tree> { new() })[0].Flat.Count.ToString();", onClass, types);
        }

        /// <summary>A path into a member is about the member: what is said of it, or into it, for the pair is an answer too.</summary>
        [Fact]
        public void A_path_into_a_member_is_reported()
        {
            const string types = "public class Inner { public string Text { get; set; } = \"init\"; } public class Bare { public string City { get; set; } = \"\"; public Inner In { get; set; } = new(); } public class Has { public string City { get; set; } = \"c\"; public Inner In { get; set; } = new() { Text = \"own\" }; } ";
            const string path = "[MapProperty(\"City\", \"In.Text\")]";
            const string whole = "public partial List<Bare> Map(List<Has> all); ";
            const string bare = "public partial List<Bare> Map(List<Town> all); ";

            Assert.Equal((OnAWhole(path, "'In' is mapped from 'In' as if nothing were said of it", "Write [MapProperty<Has, Bare>(\"City\", \"In.Text\")] on the mapper class instead.", "Has", "Bare"), "own"),
                (Reported(path + " " + whole, "", types: types), Result(path + " " + whole, "", "return new M().Map(new List<Has> { new() })[0].In.Text;", types: types)));
            Assert.Equal(OnAWhole(path, "nothing is said of 'In'", "Write [MapProperty<Town, Bare>(\"City\", \"In.Text\")] on the mapper class instead.", "Town", "Bare"),
                Assert.Single(Reported(path + " " + bare, "", types: types).Split('\n'), r => r.StartsWith("DWARF090", StringComparison.Ordinal)));

            const string ofThePair = "[MapProperty<Town, Bare>(\"City\", \"In.Text\")]";
            Assert.Equal(("", "", "c"), (Reported(path + " " + bare, "", ofThePair, types), Reported("[MapIgnore(\"In\")] " + bare, "", ofThePair, types), Result(path + " " + bare, "", "return new M().Map(new List<Town> { new() })[0].In.Text;", ofThePair, types)));
        }

        /// <summary>A map that the class has for the elements may be one of a whole itself.</summary>
        [Fact]
        public void The_elements_of_a_stream_that_another_map_of_the_class_takes_are_reported()
        {
            Assert.Equal(OnAWhole("[MapIgnore(\"Number\")]", "'Number' is mapped from 'Number' as if nothing were said of it", "Write [MapIgnore<AnimalDto>(\"Number\")] on the mapper class instead, where it holds for every map into 'AnimalDto'."),
                Reported("[MapIgnore(\"Number\")] public partial List<IAsyncEnumerable<AnimalDto>> Map(List<IAsyncEnumerable<Animal>> all); public partial IAsyncEnumerable<AnimalDto> Inner(IAsyncEnumerable<Animal> all); ", ""));
        }

        [Theory]
        [InlineData("numbers", "[MapIgnore(\"Number\")] public partial List<long> Map(List<int> all); ", "[MapIgnore(\"Number\")]", "no object is mapped there by its members. Remove it.")]
        [InlineData("enums that are copied as a block", "[MapIgnore(\"Number\")] public partial Tint[] Map(Hue[] all); ", "[MapIgnore(\"Number\")]", "no object is mapped there by its members. Remove it.")]
        [InlineData("numbers and a null", "[MapNullSkip] public partial List<long> Map(List<int> all); ", "[MapNullSkip]", "no object is mapped there by its members. Remove it.")]
        [InlineData("a span of numbers", "[MapIgnore(\"Number\")] public partial void Map(ReadOnlySpan<int> all, Span<long> into); ", "[MapIgnore(\"Number\")]", "no object is mapped there by its members. Remove it.")]
        [InlineData("objects that are handed on as they are", "[MapIgnore(\"Number\")] public partial List<Animal> Map(List<Animal> all); ", "[MapIgnore(\"Number\")]", "no object is mapped there by its members. Remove it.")]
        [InlineData("elements that a method written by hand maps", "[MapIgnore(\"Number\")] " + OfAList + "private static AnimalDto Hand(Animal a) => new(); ", "[MapIgnore(\"Number\")]", "no object is mapped there by its members. Remove it.")]
        [InlineData("a name that nothing has", "[MapIgnore(\"Typo\")] " + OfAList, "[MapIgnore(\"Typo\")]", "no object that is mapped there has what it names. Fix the name or remove it.")]
        [InlineData("a member of a struct inside the elements", "[MapIgnore(\"Number\")] public partial List<CaseDto> Map(List<Case> all); ", "[MapIgnore(\"Number\")]", "no object that is mapped there has what it names. Fix the name or remove it.")]
        [InlineData("a path, by which an ignore names nothing", "[MapIgnore(\"Name.Length\")] " + OfAList, "[MapIgnore(\"Name.Length\")]", "no object that is mapped there has what it names. Fix the name or remove it.")]
        [InlineData("a value for what nothing has", "[MapValue(\"Typo\", 1)] " + OfAStream, "[MapValue(\"Typo\", 1)]", "no object that is mapped there has what it names. Fix the name or remove it.")]
        [InlineData("values that another map of the class converts", "[MapIgnore(\"Number\")] public partial List<Tint> Map(List<Hue> all); public partial Tint One(Hue h); ", "[MapIgnore(\"Number\")]", "no object is mapped there by its members. Remove it.")]
        [InlineData("a member of an object inside the elements", "[MapIgnore(\"City\")] public partial List<HallDto> Map(List<Hall> all); ", "[MapIgnore(\"City\")]", "no object that is mapped there has what it names. Fix the name or remove it.")]
        [InlineData("a parameter, which is nothing that an ignore can name", "[MapIgnore(\"amount\")] public partial List<Sum> Map(List<Animal> all); ", "[MapIgnore(\"amount\")]", "no object that is mapped there has what it names. Fix the name or remove it.")]
        [InlineData("an object that none of the members is a part of", "[Flatten(\"In\")] public partial List<HallDto> Map(List<Hall> all); ", "[Flatten(\"In\")]", "no object that is mapped there takes anything out of 'In'. Fix the name or remove it.")]
        [InlineData("a source that nothing has", "[MapProperty(\"Typo\", \"Name\")] " + OfASpan, "[MapProperty(\"Typo\", \"Name\")]", "no object that is mapped there has what it names. Fix the name or remove it.")]
        public void One_on_a_map_of_a_collection_that_reaches_nothing_is_reported(string what, string map, string written, string why)
        {
            const string types = "public enum Hue { Red, Green } public enum Tint { Red, Green } public struct Case { public Spot In { get; set; } } public struct CaseDto { public SpotDto In { get; set; } } " +
                                 "public class Hall { public Town In { get; set; } = new(); } public class HallDto { public TownDto In { get; set; } = new(); } " +
                                 "public class Sum { public Sum(int amount = 5) { Total = amount; } public int Total { get; } public int Number { get; set; } } ";
            Assert.Equal((what, $"DWARF090 Warning: {written} on 'Map' does not reach anything: {why}"), (what, Reported(map, "", types: types)));
        }

        /// <summary>These are about the map of one object, and such a method is none.</summary>
        [Theory]
        [InlineData("[FlattenGraph(\"Kids\", \"Kids\")]", "public partial List<Node> Map(List<NodeIn> all); ")]
        [InlineData("[MapDenseEnumKeys(\"Kids\", Offset = 1)]", "public partial List<Node> Map(List<NodeIn> all); ")]
        [InlineData("[ReverseMap]", OfAList)]
        [InlineData("[ReverseMap]", "public partial int Map(string text); ")]
        public void What_is_about_the_map_of_one_object_is_reported_on_a_map_of_a_whole(string directive, string map)
        {
            Assert.Equal($"DWARF092 Warning: {directive} on 'Map' is not read: it is about the map of one object, and 'Map' maps none itself. Put it on the map it is meant for.",
                Reported(directive + " " + map, ""));
        }

        // ── An update ──────────────────────────────────────────────────────────────────────────────────────────────

        private const string Update = "public partial void Map(NodeIn s, Node d); ";
        private const string New = "public partial Node Make(NodeIn s); ";

        /// <summary>The object that is given keeps what the update leaves alone. The objects of its type inside are made, and nothing is left alone there.</summary>
        [Theory]
        [InlineData("[MapIgnore(\"Number\")]", "'Number' is mapped from 'Number'", "[MapIgnore<Node>(\"Number\")]", "[MapProperty<NodeIn, Node>(\"Number\", \"Number\")]", "Number", "9|7|7|7", "9|0|0|0")]
        [InlineData("[MapProperty(\"Other\", \"Name\")]", "'Name' is mapped from 'Name'", "[MapProperty<NodeIn, Node>(\"Other\", \"Name\")]", "[MapProperty<NodeIn, Node>(\"Name\", \"Name\")]", "Name", "other|in|in|in", "other|other|other|other")]
        [InlineData("[MapValue(\"Number\", 42)]", "'Number' is mapped from 'Number'", "[MapValue<Node>(\"Number\", 42)]", "[MapProperty<NodeIn, Node>(\"Number\", \"Number\")]", "Number", "42|7|7|7", "42|42|42|42")]
        [InlineData("[MapNullSkip]", "a member whose source is null is assigned", "[MapNullSkip<NodeIn, Node>]", "[MapNullSkip<NodeIn, Node>(false)]", "Note", "was|null|null|null", "was|init|init|init")]
        public void An_object_of_its_pair_inside_what_it_updates_is_reported(string directive, string there, string remedy, string meant, string read, string before, string after)
        {
            foreach (var mode in Modes)
            {
                Assert.Equal((mode, SaidOfAnUpdate(directive, there, ForItToo(remedy, meant))), (mode, Reported(directive + " " + Update, mode)));
                Assert.Equal((mode, before), (mode, OfAll(directive, mode, read)));
                Assert.Equal((mode, "", after), (mode, Reported(directive + " " + Update, mode, remedy), OfAll(directive, mode, read, remedy)));
                Assert.Equal((mode, "", before), (mode, Reported(directive + " " + Update, mode, meant), OfAll(directive, mode, read, meant)));
            }
        }

        [Fact]
        public void A_copy_inside_what_is_updated_is_reported()
        {
            foreach (var mode in Modes)
            {
                Assert.Equal((mode, SaidOfAnUpdate("[MapShare(\"Badges\")]", "'Badges' is mapped from 'Badges'",
                        "[MapShare] cannot name a pair: put it on a declared map of the pair, 'partial Node <Name>(NodeIn source)', as well, or write [MapProperty<NodeIn, Node>(\"Badges\", \"Badges\")] on the mapper class to say that it is meant.")),
                    (mode, Reported("[MapShare(\"Badges\")] " + Update, mode)));
                Assert.Equal((mode, ""), (mode, Reported("[MapShare(\"Badges\")] " + Update + New, mode)));
                Assert.Equal((mode, ""), (mode, Reported("[MapShare(\"Badges\")] " + Update, mode, "[MapProperty<NodeIn, Node>(\"Badges\", \"Badges\")]")));
            }
        }

        /// <summary>
        ///     However the way back to its pair goes: through a map that a member names, through the nodes of a collapsed graph, or through what a
        ///     constructor takes. What shares only one of the two types is another pair.
        /// </summary>
        /// <remarks>
        ///     Under <c>Preserve</c> a named map is refused (DWARF032), a node leaves such a member out (DWARF075), and what a constructor takes cannot lead
        ///     back (DWARF030).
        /// </remarks>
        [Theory]
        [InlineData("a map that a member names", "public class Cell { public Row? Of { get; set; } } public class CellDto { public RowDto? Of { get; set; } } ", "[MapProperty(\"Cell\", \"Cell\", Use = nameof(Own))]", "public partial CellDto Own(Cell c); ", "DWARF090,DWARF090", "DWARF032")]
        [InlineData("a node of a graph", "public class Cell { public Part? Root { get; set; } } public class CellDto { public List<PartDto> Flat { get; set; } = new(); } public class Part { public Row? Of { get; set; } public List<Part> Parts { get; set; } = new(); } public class PartDto { public RowDto? Of { get; set; } } ", "", "[FlattenGraph(\"Root\", \"Flat\")] public partial CellDto Own(Cell c); ", "DWARF090,DWARF118", "")]
        [InlineData("a parameter of a constructor", "public class Cell { public Row? Of { get; set; } } public record CellDto(RowDto? Of); ", "", "", "DWARF090", "DWARF030,DWARF090")]
        [InlineData("a member beside two of other pairs", "public class Cell { public Row? Of { get; set; } public Row? Shown { get; set; } public Old? Former { get; set; } } public class CellDto { public RowDto? Of { get; set; } public RowView? Shown { get; set; } public RowDto? Former { get; set; } } public class RowView { public int Number { get; set; } } public class Old { public int Number { get; set; } public Cell? Cell { get; set; } } ", "", "", "DWARF090", "DWARF090")]
        public void An_object_of_its_pair_is_reported_whatever_leads_to_it(string what, string types, string onIt, string own, string ids, string underPreserve)
        {
            const string rows = "public class Row { public int Number { get; set; } = 7; public Cell? Cell { get; set; } } public class RowDto { public int Number { get; set; } public CellDto? Cell { get; set; } } ";
            foreach (var mode in Modes)
            {
                var reported = Reported("[MapIgnore(\"Number\")] " + onIt + " public partial void Map(Row s, RowDto d); " + own, mode, types: types + rows).Split('\n');

                var isAWay = !mode.Contains("Preserve", StringComparison.Ordinal);
                Assert.Equal((what, mode, isAWay ? ids : underPreserve), (what, mode, string.Join(",", reported.Select(r => r.Split(' ')[0]))));
                if (isAWay)
                {
                    Assert.Equal((what, mode, SaidOfAnUpdate("[MapIgnore(\"Number\")]", "'Number' is mapped from 'Number'", ForItToo("[MapIgnore<RowDto>(\"Number\")]", "[MapProperty<Row, RowDto>(\"Number\", \"Number\")]"), "Row")),
                        (what, mode, Assert.Single(reported, r => r.Contains("[MapIgnore(", StringComparison.Ordinal))));
                }
            }
        }

        private static string SaidOfAnUpdate(string written, string there, string remedy, string from = "NodeIn")
        {
            var to = from == "NodeIn" ? "Node" : from + "Dto";
            return $"DWARF090 Warning: {written} on 'Map' does not reach {ReportText.One(from)} inside the object that it updates: it becomes {ReportText.One(to)} through {Shared}. There {there} as if nothing were said of it. {remedy}";
        }

        /// <summary>What an update leaves alone, a new object may need: the map that makes one says so for itself.</summary>
        [Theory]
        [InlineData("a map makes them", New, "")]
        [InlineData("a map of the class makes them", "", "[GenerateMap<NodeIn, Node>] ")]
        public void An_object_that_a_map_of_its_own_makes_is_not_reported(string what, string maps, string onClass)
        {
            foreach (var mode in Modes) Assert.Equal((what, mode, ""), (what, mode, Reported("[MapIgnore(\"Number\")] " + Update + maps, mode, onClass)));
        }

        /// <summary>
        ///     What the objects inside leave unread of their source is asked where a map is declared for them (<c>RequiredMapping = Both</c>).
        ///     The map of a list is one, and an update that holds the list is not.
        /// </summary>
        [Fact]
        public void An_update_does_not_answer_for_what_the_objects_inside_leave_unread()
        {
            const string types = "public class Kid { public int Number { get; set; } public int Unread { get; set; } } public class KidDto { public int Number { get; set; } } public class Row { public List<Kid> Kids { get; set; } = new(); } public class RowDto { public List<KidDto> Kids { get; set; } = new(); } ";
            const string both = "(RequiredMapping = RequiredMappingStrategy.Both)";

            Assert.Empty(Unread("public partial void Map(Row s, RowDto d); "));
            Assert.Equal("Source member 'Unread' of 'Demo.Kid' is read by no destination member; map it, or annotate the mapper/method with [MapIgnoreSource(\"Unread\")]",
                Assert.Single(Unread("public partial List<KidDto> Map(List<Kid> all); ")));

            string[] Unread(string members) =>
                GeneratorTestHarness.Run(Mapper(members, both, "", types)).Diagnostics.Where(d => d.Id == "DWARF039").Select(d => d.GetMessage(CultureInfo.InvariantCulture)).ToArray();
        }

        /// <summary>The update reads what stands on it, and says itself that a name is wrong.</summary>
        [Theory]
        [InlineData("Typo")]
        [InlineData("Next.Number")]
        public void An_ignore_on_an_update_that_names_nothing_is_reported_once(string name)
        {
            Assert.Equal($"DWARF095 Warning: [MapIgnore(\"{name}\")] on 'Map' names no destination member of 'Node' — it excludes nothing (directive names match exactly, including case); fix the name or remove the attribute",
                Reported($"[MapIgnore(\"{name}\")] " + Update, ""));
        }

        /// <summary>The pair is met in another map alone, or nothing of it is mapped inside.</summary>
        [Theory]
        [InlineData("another map alone", "public class Flat { public int Number { get; set; } public string Name { get; set; } = \"\"; } public class FlatDto { public int Number { get; set; } public string Name { get; set; } = \"\"; } public class Row { public List<Flat> All { get; set; } = new(); } public class RowDto { public List<FlatDto> All { get; set; } = new(); } ", "[MapIgnore(\"Number\")] public partial void Map(Flat s, FlatDto d); public partial RowDto Map(Row r); ")]
        [InlineData("one type", "", "[MapIgnore(\"Number\")] public partial void Map(Node s, Node d); ")]
        [InlineData("a merge by key", "", "[MapIgnore(\"Number\")] [MapCollectionKey(\"Kids\", \"Name\")] public partial void Map(Node s, Node d); ")]
        public void An_update_that_makes_none_of_its_pair_is_not_reported(string what, string types, string map)
        {
            foreach (var mode in Modes) Assert.Equal((what, mode, ""), (what, mode, Reported(map, mode, types: types)));
        }

        // ── Where it stands ────────────────────────────────────────────────────────────────────────────────────────

        /// <summary>Each stands at its attribute, and one attribute is one report for a pair, however often the pair is met.</summary>
        [Fact]
        public void Each_one_is_reported_at_the_place_where_it_stands()
        {
            const string source = Types + "[DwarfMapper] public partial class M { [MapIgnore(\"Number\"), MapValue(\"Name\", \"x\")] " + Arms +
                                  "[MapValue(\"Number\", 1)] public partial Dictionary<CircleDto, List<CircleDto>> All(Dictionary<Circle, List<Circle>> all); [MapIgnore(\"Number\")] public partial void Put(NodeIn s, Node d); }";

            Assert.Equal(["MapIgnore(\"Number\")", "MapIgnore(\"Number\")", "MapValue(\"Name\", \"x\")", "MapValue(\"Number\", 1)"],
                GeneratorAssert.Reports(source, "DWARF090").Select(d => source.Substring(d.Location.SourceSpan.Start, d.Location.SourceSpan.Length)).Order(StringComparer.Ordinal));
        }

        private static string Reported(string members, string mode, string onClass = "", string types = "")
        {
            return string.Join("\n", GeneratorTestHarness.Run(Mapper(members, mode, onClass, types)).Diagnostics
                                                         .Where(d => d.Id is "DWARF090" or "DWARF092" or "DWARF095" || d.Severity == DiagnosticSeverity.Error)
                                                         .Select(d => d.Id + " " + d.Severity + ": " + d.GetMessage(CultureInfo.InvariantCulture))
                                                         .Order(StringComparer.Ordinal));
        }

        /// <summary>A member of what an <c>Animal</c> and a <c>Dog</c> become.</summary>
        private static string OfBoth(string members, string mode, string read, string onClass = "")
        {
            return Result(members, mode, $"var m = new M(); return Of(m.Map(new Animal())) + \"|\" + Of(m.Map(new Dog())); string Of(AnimalDto d) => (object?)d.{read} is {{ }} value ? $\"{{value}}\" : \"null\";", onClass);
        }

        /// <summary>A member of an updated object, and of each object of its type inside: a member, an element, a member of another object.</summary>
        private static string OfAll(string directive, string mode, string read, string onClass = "")
        {
            return Result(directive + " " + Update, mode,
                "var d = new Node { Number = 9, Name = \"was\", Note = \"was\" }; new M().Map(new NodeIn { Next = new(), Kids = { new() }, Held = new() { One = new() } }, d); " +
                $"return Of(d) + \"|\" + Of(d.Next!) + \"|\" + Of(d.Kids[0]) + \"|\" + Of(d.Held!.One!); string Of(Node n) => (object?)n.{read} is {{ }} value ? $\"{{value}}\" : \"null\";", onClass);
        }

        private static string Result(string members, string mode, string run, string onClass = "", string types = "")
        {
            return GeneratorTestHarness.RunProbe(Mapper(members, mode, onClass, types) + " public static class Probe { public static string Run() { " + run + " } }");
        }

        private static string Mapper(string members, string mode, string onClass, string types)
        {
            return Types + types + "[DwarfMapper" + mode + "] " + onClass + " public partial class M { " + Methods + members + " }";
        }
    }
}
