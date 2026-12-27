// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     Which method of the mapper gets an optional value (round 37, V-08 and V-10). The <c>?</c> was taken off both types before
    ///     the methods were asked, so one that gives an <c>int?</c> was passed over for an <c>int?</c>: the text was parsed, the
    ///     number checked, the enum matched and the object mapped instead, the last two without a word. And a value went with its null
    ///     to a method that takes any object, which had not said that it takes one.
    /// </summary>
    public class MethodsForAnOptionalValueTests
    {
        private const string Types = """
                                     public interface IPlaced { int X { get; } } public record struct Point(int X) : IPlaced; public record struct Spot(int X); public record Place(int X); public enum Kind { Low, High } public enum Sort { Low, High }

                                     """;

        /// <summary>The types of the member, the method, what the source holds and what has to come out.</summary>
        private static readonly (string From, string To, string Method, string Value, string Expected)[] Pairs =
        [
            // It gives an optional value, and the member takes one.
            ("string", "int?", "int? Read(string v) => 1000;", "\"7\"", "1000"),
            ("string", "int?", "int? Read(string v) => null;", "\"7\"", "null"),
            ("string", "int?", "short? Read(string v) => 1000;", "\"7\"", "1000"),
            ("long", "int?", "int? Cut(long v) => null;", "5", "null"),
            ("Kind", "Sort?", "Sort? Of(Kind v) => null;", "Kind.High", "null"),
            ("Point", "Spot?", "Spot? Far(Point v) => new Spot(v.X + 100);", "new Point(3)", "Spot { X = 103 }"),
            ("Place", "Spot?", "Spot? Far(Place v) => new Spot(v.X + 100);", "new Place(3)", "Spot { X = 103 }"),
            ("System.DateTime", "int?", "int? Year(System.DateTime v) => v.Year;", "new System.DateTime(2000, 1, 1)", "2000"),
            // The source is optional as well: the value goes to it, and a null stays one.
            ("string?", "int?", "int? Read(string v) => 1000;", "\"7\"", "1000"),
            ("string?", "int?", "int? Read(string v) => 1000;", "null", "null"),
            ("long?", "int?", "int? Cut(long v) => 1000;", "5", "1000"),
            ("long?", "int?", "int? Cut(long v) => 1000;", "null", "null"),
            ("Kind?", "Sort?", "Sort? Of(Kind v) => Sort.Low;", "Kind.High", "Low"),
            ("Kind?", "Sort?", "Sort? Of(Kind v) => Sort.Low;", "null", "null"),
            ("Point?", "Spot?", "Spot? Far(Point v) => new Spot(v.X + 100);", "new Point(3)", "Spot { X = 103 }"),
            ("Point?", "Spot?", "Spot? Far(Point v) => new Spot(v.X + 100);", "null", "null"),
            ("Place?", "Spot?", "Spot? Far(Place v) => new Spot(v.X + 100);", "null", "null"),
            // It says that it takes a null, and gets it.
            ("string?", "int?", "int? Read(string? v) => v is null ? -1 : 1000;", "null", "-1"),
            ("string?", "int?", "int Read(string? v) => v is null ? -1 : 1000;", "null", "-1"),
            ("string?", "int?", "int Read(string? v) => v is null ? -1 : 1000;", "\"7\"", "1000"),
            ("Place?", "Spot?", "Spot Far(Place? v) => new(v?.X ?? -1);", "null", "Spot { X = -1 }"),
            ("int?", "Kind?", "Kind? Of(long? v) => v is null ? Kind.High : Kind.Low;", "null", "High"),
            ("int?", "Kind?", "Kind? Of(long? v) => v is null ? Kind.High : Kind.Low;", "1", "Low"),
            ("int?", "string", "string Show(object? v) => \"show \" + (v ?? \"null\");", "null", "show null"),
            ("int?", "string", "string Wide(long? v) => \"wide \" + (v?.ToString() ?? \"null\");", "null", "wide null"),
            // What only a method can make.
            ("Point?", "System.Collections.Generic.LinkedList<int>?", "System.Collections.Generic.LinkedList<int> Path(Point v) => new();", "new Point(3)", "System.Collections.Generic.LinkedList`1[System.Int32]"),
            ("Point?", "System.Collections.Generic.LinkedList<int>?", "System.Collections.Generic.LinkedList<int> Path(Point v) => new();", "null", "null"),
            // It takes any object and no null.
            ("int?", "string?", "string Show(object v) => \"show \" + v;", "3", "show 3"),
            ("int?", "string?", "string Show(object v) => \"show \" + v;", "null", "null")
        ];

        /// <summary>What came out before and has to come out still.</summary>
        private static readonly (string From, string To, string Method, string Value, string Expected)[] AsBefore =
        [
            // Nothing has to be converted but for a null.
            ("int", "long?", "long? Twice(int v) => v * 2;", "3", "3"),
            ("int?", "int", "int Twice(int v) => v * 2;", "3", "3"),
            ("int?", "int", "int Twice(int v) => v * 2;", "null", nameof(InvalidOperationException)),
            ("int?", "long", "long Twice(int v) => v * 2;", "3", "3"),
            ("int?", "long", "long Twice(long? v) => v * 2 ?? -1;", "3", "3"),
            ("int?", "int", "int Hash(object? v) => 99;", "null", nameof(InvalidOperationException)),
            // What it gives is no optional value.
            ("string", "int?", "int Read(string v) => 1000;", "\"7\"", "1000"),
            ("string?", "int?", "int Read(string v) => 1000;", "null", "null"),
            ("Point?", "Spot?", "Spot Far(Point v) => new(v.X + 100);", "null", "null"),
            ("Point?", "Spot", "Spot Far(Point v) => new(v.X + 100);", "null", nameof(InvalidOperationException)),
            ("Point?", "Place?", "Place? Far(Point v) => new(v.X + 100);", "null", "null")
        ];

        private static string Source(string place, (string From, string To, string Method, string Value, string Expected) pair, string options = "", string before = "", string after = "")
        {
            return ValuePlaces.Program(place, pair.From, pair.To, pair.Value, pair.To switch { "string" or "string?" => "\"old\"", "Place" or "Place?" => "new Place(0)", _ => "default" },
                Types + "public partial class M { " + before + "private static " + pair.Method + after + " }", options);
        }

        public static TheoryData<string, int> InEveryPlace(bool asBefore)
        {
            var data = new TheoryData<string, int>();
            foreach (var place in ValuePlaces.InAMapper)
                for (var pair = 0; pair < (asBefore ? AsBefore : Pairs).Length; pair++)
                    data.Add(place, pair);
            return data;
        }

        [Theory]
        [MemberData(nameof(InEveryPlace), false)]
        public void One_that_fits_the_member_as_it_is_written_is_called(string place, int pair)
        {
            var source = Source(place, Pairs[pair]);
            Assert.Equal((Pairs[pair], Pairs[pair].Expected), (Pairs[pair], GeneratorTestHarness.RunProbe(source)));
            Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(source));
        }

        [Theory]
        [MemberData(nameof(InEveryPlace), true)]
        public void Others_are_asked_as_they_were(string place, int pair)
        {
            Assert.Equal((AsBefore[pair], AsBefore[pair].Expected), (AsBefore[pair], GeneratorTestHarness.RunProbe(Source(place, AsBefore[pair]))));
        }

        /// <summary>In every mode, and where a conversion without a method is an error: there is one.</summary>
        [Theory]
        [InlineData("ReferenceHandling = ReferenceHandlingStrategy.Preserve")]
        [InlineData("OnCycle = OnCycleStrategy.SetNull")]
        [InlineData("AutoNest = false")]
        [InlineData("ImplicitConversions = false")]
        [InlineData("EnumStrategy = EnumStrategy.ByValue")]
        [InlineData("NullStrategy = NullStrategy.SetDefault")]
        public void So_it_is_in_every_mode(string options)
        {
            foreach (var pair in Pairs)
            foreach (var place in new[] { "member", "element" })
                Assert.Equal((pair, place, options, pair.Expected), (pair, place, options, GeneratorTestHarness.RunProbe(Source(place, pair, options))));
        }

        /// <summary>A type without an annotation says nothing of a null, so the method is not handed one, as it never was.</summary>
        [Theory]
        [InlineData("string?", "int?", "int Read(string v) => v.Length;", "null", "null")]
        [InlineData("string?", "int?", "int? Read(string v) => v.Length;", "null", "null")]
        [InlineData("string?", "int?", "int? Read(string v) => v.Length + 100;", "\"7\"", "101")]
        [InlineData("int?", "string?", "string Show(object v) => v.ToString();", "null", "null")]
        [InlineData("Place?", "Spot?", "Spot? Far(Place v) => new Spot(v.X + 100);", "null", "null")]
        public void One_that_does_not_say_whether_it_takes_a_null_gets_none(string from, string to, string method, string value, string expected)
        {
            foreach (var place in ValuePlaces.InAMapper)
                Assert.Equal((place, expected), (place, GeneratorTestHarness.RunProbe(Source(place, (from, to, method, value, expected), before: "\n#nullable disable\n", after: "\n#nullable enable\n"))));
        }

        /// <summary>The one for exactly the two types goes first, then the one that gives what the <c>?</c> stands behind.</summary>
        [Theory]
        [InlineData("string", "int?", "int Plain(string v) => 1;", "int? Own(string v) => 2;", "\"7\"", "2")]
        [InlineData("string", "int?", "short? Narrow(string v) => 1;", "int Plain(string v) => 2;", "\"7\"", "2")]
        [InlineData("string", "int?", "short? Narrow(string v) => 1;", "int? Own(string v) => 2;", "\"7\"", "2")]
        [InlineData("long?", "int?", "int? Any(object v) => 1;", "int? Own(long v) => 2;", "5", "2")]
        [InlineData("long?", "int?", "int? Any(object v) => 1;", "int Plain(long v) => 2;", "5", "2")]
        [InlineData("long?", "int?", "int? Any(object v) => 1;", "int Plain(long v) => 2;", "null", "null")]
        [InlineData("long?", "int?", "int? Value(long v) => 1;", "int? Own(long? v) => 2;", "null", "2")]
        [InlineData("string?", "int?", "int? Text(string v) => 1;", "int? Own(string? v) => 2;", "null", "2")]
        public void The_closest_goes_first(string from, string to, string one, string two, string value, string expected)
        {
            foreach (var methods in new[] { one + " private static " + two, two + " private static " + one })
                Assert.Equal((methods, expected), (methods, GeneratorTestHarness.RunProbe(Source("member", (from, to, methods, value, expected)))));
        }

        [Theory]
        [InlineData("string", "int?", "int? One(string v) => 1; private static int? Two(string v) => 2;", "; disambiguate with [MapProperty(Use = ...)]")]
        [InlineData("string", "int?", "int One(string v) => 1; private static int Two(string v) => 2;", "; disambiguate with [MapProperty(Use = ...)]")]
        // Where the text can be no null, that one of them takes one makes it no closer.
        [InlineData("string", "int?", "int? One(string? v) => 1; private static int? Two(string v) => 2;", "; disambiguate with [MapProperty(Use = ...)]")]
        [InlineData("string", "int?", "short? One(string v) => 1; private static byte? Two(string v) => 2;", ", none of them for exactly these; declare one that is, or name one with [MapProperty(Use = ...)]")]
        [InlineData("long?", "int?", "int? One(long v) => 1; private static int? Two(long v) => 2;", "; disambiguate with [MapProperty(Use = ...)]")]
        [InlineData("long?", "int?", "int? One(object? v) => 1; private static int? Two(System.IFormattable? v) => 2;", ", none of them for exactly these; declare one that is, or name one with [MapProperty(Use = ...)]")]
        public void Two_that_fit_alike_are_refused_once(string from, string to, string methods, string wayOut)
        {
            Assert.Equal("Cannot map to 'Value': more than one mapping method converts these types" + wayOut,
                Assert.Single(GeneratorAssert.Reports(Source("member", (from, to, methods, "default!", "")), "DWARF013")).GetMessage(CultureInfo.InvariantCulture));
        }

        /// <summary>A null that nothing can hold becomes what the strategy says before the method is called.</summary>
        [Fact]
        public void The_strategy_answers_for_a_null_that_nothing_takes()
        {
            (string, string, string, string, string) pair = ("int?", "string", "string Show(int v) => \"show \" + v;", "null", "");
            foreach (var place in ValuePlaces.InAMapper)
            {
                Assert.Equal((place, "show 0"), (place, GeneratorTestHarness.RunProbe(Source(place, pair, "NullStrategy = NullStrategy.SetDefault"))));
                Assert.Equal((place, nameof(InvalidOperationException)), (place, GeneratorTestHarness.RunProbe(Source(place, pair))));
            }
        }

        /// <summary>Of an object that a query cannot make that is reported, and not the method as well.</summary>
        [Fact]
        public void What_a_query_cannot_make_is_reported_once()
        {
            Assert.Equal("DWARF001: 'Value.X' of 'SpotDto'", string.Join("; ", GeneratorTestHarness.Run("""
                #nullable enable
                using System.Linq;
                using DwarfMapper;
                namespace Demo;
                public class Town { public int Y { get; set; } }
                public struct SpotDto { public int X { get; set; } }
                public class Src { public Town Value { get; set; } = new(); }
                public class Dst { public SpotDto? Value { get; set; } }
                [DwarfMapper] public partial class M { public partial IQueryable<Dst> Map(IQueryable<Src> s); private static SpotDto? Hand(Town t) => null; }
                """).Diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error && d.Id != "DWARF078")
                .Select(d => d.Id + ": " + string.Join(" ", d.GetMessage(CultureInfo.InvariantCulture).Split(' ').Skip(2).Take(3)))));
        }

        /// <summary>
        ///     A map throws for a null, whatever its parameter says, so it is handed the value alone: as before, and also where a method
        ///     that takes the null fits as well but is for other types.
        /// </summary>
        [Theory]
        [InlineData("")]
        [InlineData("private static Spot Hand(object? any) => new(-1);")]
        public void A_map_of_the_types_gets_none_either(string other)
        {
            foreach (var (value, expected) in new[] { ("null", "null"), ("new Place(3)", "Spot { X = 3 }") })
                Assert.Equal((other, value, expected), (other, value, GeneratorTestHarness.RunProbe(
                    ValuePlaces.Program("member", "Place?", "Spot?", value, "default", Types + "public partial class M { public partial Spot Map(Place? place); " + other + " }"))));
        }

        /// <summary>Beside a map of the types that is declared, too: a value went to it with its null.</summary>
        [Theory]
        [InlineData("private static Spot Hand(object any) => new(any.GetHashCode());")]
        [InlineData("public partial Spot Map(IPlaced any);")]
        [InlineData("")]
        public void A_method_or_a_map_that_takes_no_null_gets_none(string other)
        {
            foreach (var (value, expected) in new[] { ("null", "null"), ("new Point(3)", "Spot { X = 3 }") })
            {
                var source = ValuePlaces.Program("member", "Point?", "Spot?", value, "default", Types + "public partial class M { public partial Spot Map(Point point); " + other + " }");
                Assert.Equal((other, value, expected), (other, value, GeneratorTestHarness.RunProbe(source)));
                Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(source));
            }
        }

        /// <summary>Two maps for what is in an array are two, also where a block copy could do without either.</summary>
        [Theory]
        [InlineData("")]
        [InlineData("(ReferenceHandling = ReferenceHandlingStrategy.Preserve)")]
        [InlineData("(OnCycle = OnCycleStrategy.SetNull)")]
        public void Two_maps_are_not_passed_over_by_a_block_copy(string mode)
        {
            Assert.Single(GeneratorAssert.Reports($$"""
                using DwarfMapper;
                namespace Demo;
                public struct Dot { public int X { get; set; } }
                public struct Mark { public int X { get; set; } }
                public class Src { public Dot[] V { get; set; } = []; }
                public class Dst { public Mark[] V { get; set; } = []; }
                [DwarfMapper{{mode}}] public partial class M { public partial Dst Map(Src s); public partial Mark One(Dot d); public partial Mark Two(Dot d); }
                """, "DWARF013"));
        }

        /// <summary>
        ///     Types of one layout are copied as a block where nothing has to be done for each of them. A method for what is in the
        ///     optional ones is something.
        /// </summary>
        [Theory]
        [InlineData("Dot?[]", "Mark?[]", "Mark Hand(Dot v) => new() { X = v.X + 100 };")]
        [InlineData("Dot?[]", "Mark?[]", "Mark? Hand(Dot v) => new Mark { X = v.X + 100 };")]
        [InlineData("System.Collections.Generic.List<Dot?>", "System.Collections.Generic.List<Mark?>", "Mark Hand(Dot v) => new() { X = v.X + 100 };")]
        public void Optional_values_are_not_copied_past_it(string from, string to, string method)
        {
            Assert.Equal((from, method, "103,null"), (from, method, GeneratorTestHarness.RunProbe($$"""
                #nullable enable
                using System.Linq;
                using DwarfMapper;
                namespace Demo;
                public struct Dot { public int X { get; set; } }
                public struct Mark { public int X { get; set; } }
                public class Src { public {{from}} V { get; set; } = [new Dot { X = 3 }, null]; }
                public class Dst { public {{to}} V { get; set; } = []; }
                [DwarfMapper] public partial class M { public partial Dst Map(Src s); private static {{method}} }
                public static class Probe { public static string Run() => string.Join(",", new M().Map(new Src()).V.Select(v => v?.X.ToString() ?? "null")); }
                """)));
        }
    }
}
