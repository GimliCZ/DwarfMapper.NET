// SPDX-License-Identifier: GPL-2.0-only

using System;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     A converter written for a nullable value, <c>string Describe(int? score)</c>, says itself what becomes of a null
    ///     (round 37, V-01). The value was taken out first: the converter never saw the null, which threw, stayed a null or became a
    ///     zero, and one that gives a nullable value too was not called at all.
    /// </summary>
    public class ConvertersThatTakeANullTests
    {
        private const string Types = "public record struct Point(int X); public record struct Spot(int X); public record Place(int X); public enum Kind { Low, High } ";

        /// <summary>A converter, the types of the member, what the source holds and what has to come out.</summary>
        private static readonly (string From, string To, string Converter, string Value, string Expected)[] Pairs =
        [
            ("int?", "string", "string Describe(int? v) => v is null ? \"n/a\" : \"some\" + v;", "null", "n/a"),
            ("int?", "string", "string Describe(int? v) => v is null ? \"n/a\" : \"some\" + v;", "3", "some3"),
            ("int?", "string?", "string? Describe(int? v) => v is null ? \"n/a\" : \"some\" + v;", "null", "n/a"),
            ("int?", "int", "int OrMinusOne(int? v) => v ?? -1;", "null", "-1"),
            ("int?", "int", "int Twice(int? v) => v * 2 ?? -1;", "3", "6"),
            ("int?", "long", "long Twice(int? v) => v * 2 ?? -1;", "null", "-1"),
            ("int?", "long", "int Twice(int? v) => v * 2 ?? -1;", "3", "6"),
            ("Kind?", "int", "int Rank(Kind? v) => v is null ? -1 : 10 + (int)v;", "null", "-1"),
            ("Point?", "Spot?", "Spot? Far(Point? v) => new Spot(v?.X * 2 ?? -1);", "null", "Spot { X = -1 }"),
            ("Point?", "Spot?", "Spot? Far(Point? v) => new Spot(v?.X * 2 ?? -1);", "new Point(3)", "Spot { X = 6 }"),
            ("Point?", "Spot", "Spot Far(Point? v) => new(v?.X * 2 ?? -1);", "null", "Spot { X = -1 }"),
            ("Point?", "Place", "Place Far(Point? v) => new(v?.X * 2 ?? -1);", "null", "Place { X = -1 }"),
            ("Point?", "Place?", "Place? Far(Point? v) => new(v?.X * 2 ?? -1);", "new Point(3)", "Place { X = 6 }")
        ];

        private static string Source(string place, string from, string to, string value, string converters, string options = "")
        {
            return ValuePlaces.Program(place, from, to, value, to switch { "string" or "string?" => "\"old\"", "Place" or "Place?" => "new Place(0)", _ => "default" }, Types + "public partial class M { " + converters + " }", options);
        }

        public static TheoryData<string, int> EveryPairInEveryPlace()
        {
            var data = new TheoryData<string, int>();
            foreach (var place in ValuePlaces.InAMapper)
                for (var pair = 0; pair < Pairs.Length; pair++)
                    data.Add(place, pair);
            return data;
        }

        [Theory]
        [MemberData(nameof(EveryPairInEveryPlace))]
        public void It_is_handed_the_null(string place, int pair)
        {
            var (from, to, converter, value, expected) = Pairs[pair];
            var source = Source(place, from, to, value, "private static " + converter);
            Assert.Equal(expected, GeneratorTestHarness.RunProbe(source));
            Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(source));
        }

        /// <summary>The answer is the converter's under each strategy for a null; a member that skips its nulls has none to hand over.</summary>
        [Theory]
        [InlineData("NullStrategy = NullStrategy.SetDefault", "null", "n/a")]
        [InlineData("NullStrategy = NullStrategy.Throw", "null", "n/a")]
        [InlineData("SkipNullSourceMembers = true", "null", "old")]
        [InlineData("SkipNullSourceMembers = true", "3", "some3")]
        public void The_strategy_for_a_null_is_not_asked(string options, string value, string expected)
        {
            Assert.Equal(expected, GeneratorTestHarness.RunProbe(Source("member", "int?", "string", value, "private static string Describe(int? v) => v is null ? \"n/a\" : \"some\" + v;", options)));
        }

        /// <summary>
        ///     Nor is the method, where a <c>NullSubstitute</c> says what a null becomes: the member is mapped as it is in a mapper
        ///     without the method, and with two of them.
        /// </summary>
        [Theory]
        [InlineData("", "[MapProperty(\"V\", \"V\", NullSubstitute = 5)] public partial Dst Map(Src s);", "new M().Map(s).V")]
        [InlineData("", "[MapProperty(\"V\", \"V\", NullSubstitute = 5)] public partial Wide Map(Src s);", "new M().Map(s).V")]
        [InlineData("", "[MapProperty(\"V\", \"V\", NullSubstitute = 5)] public partial Built Map(Src s);", "new M().Map(s).V")]
        [InlineData("", "[MapProperty(\"V\", \"V\", NullSubstitute = 5)] public partial void Map(Src s, Dst d); public Dst On(Dst d, Src s) { Map(s, d); return d; }", "new M().On(new Dst(), s).V")]
        [InlineData("[GenerateMap<Src, Dst>] [MapProperty<Src, Dst>(\"V\", \"V\", NullSubstitute = 5)]", "", "new M().Map(s).V")]
        [InlineData("[MapProperty<Src, Dst>(\"V\", \"V\", NullSubstitute = 5)]", "public partial OuterDst Map(Outer o);", "new M().Map(new Outer { In = s }).In.V")]
        public void A_substitute_for_the_null_is_not_asked_of_a_method(string attributes, string maps, string value)
        {
            const string one = "private static int Clamp(int? v) => v is null ? -1 : System.Math.Min(v.Value, 100); private static long Long(int? v) => -1; ";
            foreach (var methods in new[] { "", one, one + "private static int Other(int? v) => -2;" })
                Assert.Equal("5 500", GeneratorTestHarness.RunProbe($$"""
                    #nullable enable
                    using DwarfMapper;
                    namespace Demo;
                    public class Src { public int? V { get; set; } }
                    public class Dst { public int V { get; set; } }
                    public class Wide { public long V { get; set; } }
                    public record Built(int V);
                    public class Outer { public Src In { get; set; } = new(); }
                    public class OuterDst { public Dst In { get; set; } = new(); }
                    [DwarfMapper] {{attributes}} public partial class M { {{maps}} {{methods}} }
                    public static class Probe { private static object Of(Src s) => {{value}}; public static string Run() => Of(new Src()) + " " + Of(new Src { V = 500 }); }
                    """));
        }

        /// <summary>
        ///     Where nothing but the null has to be answered, only the nullable type itself says that the method was written for it.
        ///     What takes any object, or a wider number, would otherwise be handed each such member. Where the value has to be
        ///     converted, whatever takes a null is handed it (V-08).
        /// </summary>
        [Theory]
        [InlineData("int", "int Hash(object? v) => 99;", "3", "3")]
        [InlineData("int", "int Hash(object? v) => 99;", "null", nameof(InvalidOperationException))]
        [InlineData("long", "long Twice(long? v) => v * 2 ?? -1;", "3", "3")]
        [InlineData("long", "long Twice(long? v) => v * 2 ?? -1;", "null", nameof(InvalidOperationException))]
        [InlineData("string", "string Show(object? v) => \"show \" + (v ?? \"null\");", "3", "show 3")]
        [InlineData("string", "string Show(object? v) => \"show \" + (v ?? \"null\");", "null", "show null")]
        // Beside a method for the plain number both fit the value inside, and the one that fits the nullable is called.
        [InlineData("string", "string Plain(int v) => \"plain\"; private static string Show(object? v) => \"show \" + (v ?? \"null\");", "null", "show null")]
        [InlineData("string", "string Plain(int v) => \"plain\"; private static string Wide(long? v) => \"wide \" + v;", "3", "wide 3")]
        [InlineData("string", "string Plain(int v) => \"plain\"; private static string Describe(int? v) => \"some\" + v;", "3", "some3")]
        // Nothing has to be converted.
        [InlineData("int?", "int? Twice(int? v) => v * 2;", "3", "3")]
        public void A_method_that_is_not_written_for_it_is_called_where_one_is_needed(string to, string converters, string value, string expected)
        {
            Assert.Equal(expected, GeneratorTestHarness.RunProbe(Source("member", "int?", to, value, "private static " + converters)));
        }

        /// <summary>
        ///     Of two methods for a plain value the one for exactly its type goes first. It cannot take the null of a nullable
        ///     one, and where another can, C# calls that: so it was, whatever the target takes, and so it is.
        /// </summary>
        [Theory]
        [InlineData("Spot")]
        [InlineData("Spot?")]
        [InlineData("Place")]
        [InlineData("Place?")]
        public void One_for_what_is_inside_does_not_go_before_one_that_takes_the_null(string to)
        {
            ArgumentNullException.ThrowIfNull(to);
            var made = to.TrimEnd('?');
            var inside = $"private static {made} Far(Point p) => new(100 + p.X); ";
            foreach (var wide in new[] { "object?", "Point?", "System.IEquatable<Point>?" })
            foreach (var converters in new[] { inside + $"private static {made} Any({wide} o) => new(o is null ? -1 : 7);", $"private static {made} Any({wide} o) => new(o is null ? -1 : 7); " + inside })
            foreach (var options in new[] { "", "NullStrategy = NullStrategy.SetDefault", "ReferenceHandling = ReferenceHandlingStrategy.Preserve" })
            {
                Assert.Equal((wide, options, made + " { X = -1 }"), (wide, options, GeneratorTestHarness.RunProbe(Source("member", "Point?", to, "null", converters, options))));
                Assert.Equal((wide, options, made + " { X = 7 }"), (wide, options, GeneratorTestHarness.RunProbe(Source("member", "Point?", to, "new Point(3)", converters, options))));
            }
        }

        /// <summary>Where none takes the null, the one for exactly what is inside is as good for a nullable value as for a plain one.</summary>
        [Theory]
        [InlineData("string Plain(int v) => \"plain\" + v; private static string Wide(long v) => \"wide\" + v;")]
        [InlineData("string Wide(long v) => \"wide\" + v; private static string Plain(int v) => \"plain\" + v;")]
        public void One_for_what_is_inside_goes_before_one_that_takes_no_null_either(string converters)
        {
            Assert.Equal("plain3", GeneratorTestHarness.RunProbe(Source("member", "int?", "string", "3", "private static " + converters)));
            Assert.Equal(nameof(InvalidOperationException), GeneratorTestHarness.RunProbe(Source("member", "int?", "string", "null", "private static " + converters)));
        }

        /// <summary>It is no way out either where two others can take the null. One for exactly the nullable type is.</summary>
        [Fact]
        public void Two_that_take_the_null_beside_one_for_what_is_inside_are_refused()
        {
            const string three = "private static string Plain(int v) => \"\"; private static string Show(object? v) => \"\"; private static string Form(System.IFormattable? v) => \"\"; ";
            Assert.All(GeneratorAssert.Reports(Source("member", "int?", "string", "3", three), "DWARF013"), d => Assert.Equal(
                "Cannot map to 'Value': more than one mapping method converts these types, none of them for exactly these; declare one that is, or name one with [MapProperty(Use = ...)]",
                d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)));
            Assert.Equal("own3", GeneratorTestHarness.RunProbe(Source("member", "int?", "string", "3", three + "private static string Own(int? v) => \"own\" + v;")));
        }

        /// <summary>It is a converter like any other: a result that may be null is DWARF107 where the member takes none.</summary>
        [Fact]
        public void A_result_that_may_be_null_is_reported()
        {
            var source = Source("member", "int?", "string", "3", "private static string? Describe(int? v) => v?.ToString();");
            Assert.Contains("Describe", Assert.Single(GeneratorAssert.Reports(source, "DWARF107")).GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(source));
        }

        /// <summary>One for exactly the nullable type goes before one that takes any object, in either order.</summary>
        [Theory]
        [InlineData("string Describe(int? v) => \"some\" + v; private static string Show(object? v) => \"show\";")]
        [InlineData("string Show(object? v) => \"show\"; private static string Describe(int? v) => \"some\" + v;")]
        public void The_one_for_the_nullable_type_goes_first(string converters)
        {
            Assert.Equal("some3", GeneratorTestHarness.RunProbe(Source("member", "int?", "string", "3", "private static " + converters)));
            Assert.Equal("some", GeneratorTestHarness.RunProbe(Source("member", "int?", "string", "null", "private static " + converters)));
        }

        /// <summary>Two methods for one pair are refused, as they are where nothing is nullable.</summary>
        [Theory]
        [InlineData("string", "string Describe(int? v) => \"\"; private static string Name(int? v) => \"\";")]
        [InlineData("int", "int OrZero(int? v) => v ?? 0; private static int OrOne(int? v) => v ?? 1;")]
        public void Two_methods_for_it_are_refused(string to, string converters)
        {
            Assert.Single(GeneratorAssert.Reports(Source("member", "int?", to, "3", "private static " + converters), "DWARF013"));
        }

        /// <summary>A method that a <c>Use</c> names is that member's own.</summary>
        [Fact]
        public void One_that_another_member_names_is_left_to_it()
        {
            Assert.Equal("5 -1 InvalidOperationException", GeneratorTestHarness.RunProbe("""
                #nullable enable
                using DwarfMapper;
                namespace Demo;
                public class Src { public int? One { get; set; } public int? Two { get; set; } }
                public class Dst { public int One { get; set; } public int Two { get; set; } }
                [DwarfMapper] public partial class M { [MapProperty("Two", "Two", Use = nameof(OrMinusOne))] public partial Dst Map(Src s); private static int OrMinusOne(int? v) => v ?? -1; }
                public static class Probe
                {
                    public static string Run()
                    {
                        var it = new M().Map(new Src { One = 5 });
                        try { new M().Map(new Src()); return "no exception"; }
                        catch (System.InvalidOperationException e) { return it.One + " " + it.Two + " " + e.GetType().Name; }
                    }
                }
                """));
        }

        /// <summary>
        ///     A map that is declared for a nullable struct is no such method: it is generated, and has nothing to say about a null.
        ///     It is called for the value, as before, and stands aside where an object is followed (Preserve, SetNull).
        /// </summary>
        [Theory]
        [InlineData("")]
        [InlineData("ReferenceHandling = ReferenceHandlingStrategy.Preserve")]
        [InlineData("OnCycle = OnCycleStrategy.SetNull")]
        public void A_declared_map_is_not_handed_the_null(string options)
        {
            const string map = "[MapProperty(\"Value.X\", \"X\")] public partial Place? ToPlace(Point? v);";
            Assert.Equal("null", GeneratorTestHarness.RunProbe(Source("member", "Point?", "Place?", "null", map, options)));
            Assert.Equal("Place { X = 3 }", GeneratorTestHarness.RunProbe(Source("member", "Point?", "Place?", "new Point(3)", map, options)));
            var (_, generated) = GeneratorTestHarness.Run(Source("member", "Point?", "Place?", "null", map, options));
            Assert.Contains("s.Value.HasValue ? ", generated, StringComparison.Ordinal);
        }
    }
}
