// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using DwarfMapper.Generator.Diagnostics;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     A query made its rows from the members of their types, whatever those types are: a number came out as zero, a list as an empty one,
    ///     and nothing said so (round 37, P-14). A row that is no object of members is converted whole, by the rules for a member of a query, and
    ///     refused where such a member is.
    /// </summary>
    public class QueryOverValuesAndCollectionsTests
    {
        private const string Types = """
                                     #nullable enable
                                     using System; using System.Collections.Generic; using System.Collections.Immutable; using System.Linq; using DwarfMapper;
                                     namespace Demo;
                                     public class Inner { public int Leaf { get; set; } = 3; }
                                     public class Town { public int Number { get; set; } = 7; public int Rest { get; set; } = 5; public string? Note { get; set; } public Inner Inner { get; set; } = new(); }
                                     public class TownDto { public int Number { get; set; } public int Rest { get; set; } public string? Note { get; set; } = "init"; }
                                     public class SmallDto { public int Number { get; set; } }
                                     public class LeafDto { public int Number { get; set; } public int Leaf { get; set; } }
                                     public class WideDto { public int Number { get; set; } public int Extra { get; set; } }
                                     public class DeepDto { public int Number { get; set; } public Inner Inner { get; set; } = new(); }
                                     public class TextDto { public string Number { get; set; } = ""; }
                                     public record MoreDto(int Number, int Extra = 4);
                                     public class Big : Town { }
                                     public struct Spot { public int Number { get; set; } public int Rest { get; set; } public Spot(int number) { Number = number; Rest = 5; } }
                                     public struct SpotDto { public int Number { get; set; } public int Rest { get; set; } }
                                     public struct WideSpotDto { public int Number { get; set; } public int Extra { get; set; } }
                                     public class Sack<T> { public T Value { get; set; } = default!; }
                                     public class Box<T> { public T Value { get; set; } = default!; }
                                     public record Pack<T>(T Value);
                                     public class Bag : Sack<string?> { }
                                     public class Crate : Box<string?> { }
                                     public class Wraps : Sack<Box<string?>> { }
                                     public class Toll { public int? Number { get; set; } public int Rest { get; set; } = 3; }
                                     public class TollDto { public int? Number { get; set; } }
                                     public struct Cell<T> { public T Value { get; set; } }
                                     public struct Mark { public string? Text { get; set; } }
                                     public struct MarkDto { public string? Text { get; set; } }
                                     public class OddDto { public string Number { get; set; } = ""; public string? Note { get; set; } }
                                     public class Outer<T> { public enum Kind { A = 1, B = 2 } }
                                     public class OuterDto<T> { public enum Kind { A = 1, B = 2 } }
                                     public enum Hue { Red = 1, Blue = 2 }
                                     public enum Tint { Red = 1, Blue = 2 }
                                     public static class Show
                                     {
                                         public static string Of(object? value) => value switch
                                         {
                                             null => "null",
                                             string text => text,
                                             Town town => $"Town {town.Number}",
                                             TownDto town => $"TownDto {town.Number}",
                                             SpotDto spot => $"SpotDto {spot.Number}",
                                             System.Collections.IEnumerable items => "[" + string.Join(", ", items.Cast<object?>().Select(Of)) + "]",
                                             _ => FormattableString.Invariant($"{value}")
                                         };
                                     }

                                     """;

        private const string ByValue = "(EnumStrategy = EnumStrategy.ByValue)";

        // ── What a row becomes ───────────────────────────────────────────────────────────────────────────────

        /// <summary>
        ///     In the rows of a list, in the expression that a provider is given, and as the member of an object: one conversion, one result.
        /// </summary>
        [Theory]
        [InlineData("a number", "int", "int", "5", "5")]
        [InlineData("a wider number", "int", "long", "5", "5")]
        [InlineData("a number that need not be there", "int", "int?", "5", "5")]
        [InlineData("a wider number that is there", "int?", "long?", "5", "5")]
        [InlineData("a number that is not there", "int?", "long?", "null", "null")]
        [InlineData("a text", "string", "string", "\"a\"", "a")]
        [InlineData("a text that is not there", "string?", "string?", "null", "null")]
        [InlineData("a member of an enum by its number", "Hue", "Tint", "Hue.Blue", "Blue", ByValue)]
        [InlineData("a member of an enum that need not be there", "Hue", "Tint?", "Hue.Blue", "Blue", ByValue)]
        [InlineData("a member of an enum that is not there", "Hue?", "Tint?", "null", "null", ByValue)]
        [InlineData("a member of an enum as a number", "Hue", "int", "Hue.Blue", "2")]
        [InlineData("a member of an enum as a number that need not be there", "Hue", "int?", "Hue.Blue", "2")]
        [InlineData("a number as a member of an enum", "int", "Hue", "2", "Blue")]
        [InlineData("a number as a member of an enum that need not be there", "int", "Hue?", "2", "Blue")]
        [InlineData("an object as what it is", "Town", "object", "new()", "Town 7")]
        [InlineData("a list", "List<Town>", "List<TownDto>", "new() { new() }", "[TownDto 7]")]
        [InlineData("a list of wider numbers", "List<int>", "List<long>", "new() { 1, 2 }", "[1, 2]")]
        [InlineData("a list of one type", "List<Town>", "List<Town>", "new() { new() }", "[Town 7]")]
        [InlineData("a list of lists", "List<List<Town>>", "List<List<TownDto>>", "new() { new() { new() } }", "[[TownDto 7]]")]
        [InlineData("a list with gaps", "List<Town?>", "List<TownDto?>", "new() { null, new() }", "[null, TownDto 7]")]
        [InlineData("a list that is not there", "List<Town>?", "List<TownDto>?", "null", "[]")]
        [InlineData("a list that is not there, to stay so", "List<Town>?", "List<TownDto>?", "null", "null", "(NullCollections = NullCollectionStrategy.AsNull)")]
        [InlineData("an array", "Town[]", "TownDto[]", "new Town[] { new() }", "[TownDto 7]")]
        [InlineData("bytes", "byte[]", "byte[]", "new byte[] { 1, 2 }", "[1, 2]")]
        [InlineData("an array of what need not be there", "int?[]", "long?[]", "new int?[] { 1, null }", "[1, null]")]
        [InlineData("a list as an array", "List<int>", "long[]", "new() { 1, 2 }", "[1, 2]")]
        [InlineData("an array as a list", "int[]", "List<long>", "new int[] { 1, 2 }", "[1, 2]")]
        [InlineData("a list as one to read", "List<Town>", "IReadOnlyList<TownDto>", "new() { new() }", "[TownDto 7]")]
        [InlineData("a sequence", "IEnumerable<Town>", "IEnumerable<TownDto>", "new List<Town> { new() }", "[TownDto 7]")]
        [InlineData("an object", "Town", "TownDto", "new()", "TownDto 7")]
        [InlineData("an object that is there", "Town?", "TownDto?", "new()", "TownDto 7")]
        [InlineData("an object that is not there", "Town?", "TownDto?", "null", "null")]
        [InlineData("an object as a struct that need not be there", "Town", "SpotDto?", "new()", "SpotDto 7")]
        [InlineData("a struct that need not be there", "Spot", "SpotDto?", "new(7)", "SpotDto 7")]
        [InlineData("a struct that is there", "Spot?", "SpotDto?", "new(7)", "SpotDto 7")]
        [InlineData("a struct that is not there", "Spot?", "SpotDto?", "null", "null")]
        [InlineData("a struct that is not there, as an object", "Spot?", "TownDto?", "null", "null", "", "[MapIgnore(\"Note\")] ")]
        [InlineData("an object that is not there, as a struct", "Town?", "SpotDto?", "null", "null")]
        [InlineData("an object that is there, as a struct", "Town?", "SpotDto?", "new()", "SpotDto 7")]
        public void A_row_becomes_what_a_member_of_its_type_becomes(string what, string from, string to, string row, string expected, string options = "", string directive = "")
        {
            ArgumentNullException.ThrowIfNull(directive);
            var source = Types + Held(from, to) + $$"""
                                                    [DwarfMapper{{options}}] {{directive.Replace("[MapIgnore(", "[MapIgnore<TownDto>(", StringComparison.Ordinal)}} public partial class M
                                                    {
                                                        public partial IQueryable<{{to}}> One(IQueryable<{{from}}> rows);
                                                        public partial IQueryable<HolderDto> Held(IQueryable<Holder> rows);
                                                    }
                                                    public static class Probe
                                                    {
                                                        public static string Run()
                                                        {
                                                            {{from}} row = {{row}};
                                                            return Show.Of(new M().One(new List<{{from}}> { row }.AsQueryable()).Single()) + "|" +
                                                                   Show.Of(M.OneExpression.Compile()(row)) + "|" +
                                                                   Show.Of(new M().Held(new List<Holder> { new() { One = row } }.AsQueryable()).Single().One);
                                                        }
                                                    }
                                                    """;

            Assert.Equal((what, "", $"{expected}|{expected}|{expected}"), (what, Reported(source), GeneratorTestHarness.RunProbe(source)));
            Assert.True(GeneratorTestHarness.GeneratedCodeWarnings(source).IsEmpty, what + "\n" + string.Join("\n", GeneratorTestHarness.GeneratedCodeWarnings(source)));
        }

        /// <summary>It is refused with the reason and in the words that the member is.</summary>
        [Theory]
        [InlineData("a text for a number", "int", "string", "string parse/format is not translatable in projection (IParsable/IFormattable); map at runtime")]
        [InlineData("a number out of a text", "string", "int", "string parse/format is not translatable in projection (IParsable/IFormattable); map at runtime")]
        [InlineData("a member of an enum by its name", "Hue", "Tint", "enum by-name mapping is not translatable in projection; use EnumStrategy.ByValue or map at runtime")]
        [InlineData("a smaller number", "long", "int", "narrowing numeric conversion is not SQL-translatable (would need CreateChecked); map at runtime or use a widening target type")]
        [InlineData("a smaller number that need not be there", "long", "int?", "narrowing numeric conversion is not SQL-translatable (would need CreateChecked); map at runtime or use a widening target type")]
        [InlineData("a number that may not be there", "int?", "int", NoNullDecision)]
        [InlineData("a member of an enum that may not be there", "Hue?", "Hue", NoNullDecision)]
        [InlineData("a list of numbers that may not be there", "List<int?>", "List<int>", NoNullDecision)]
        [InlineData("a struct that may not be there", "Spot?", "SpotDto", NoNullDecision)]
        [InlineData("a struct that may not be there, as an object", "Spot?", "SmallDto", NoNullDecision)]
        [InlineData("an object that may not be there, as a struct", "Town?", "SpotDto", "a nullable source mapped to the value-type target 'global::Demo.SpotDto' needs a null decision, and NullStrategy is not translatable in projection; make the target nullable, or map this member at runtime")]
        [InlineData("a set", "List<int>", "HashSet<int>", "collection type 'HashSet<int>' is not translatable in projection (HashSet/ISet/immutable/Dictionary targets are not supported by EF Core)")]
        [InlineData("an immutable array", "ImmutableArray<int>", "ImmutableArray<int>", "collection type 'ImmutableArray<int>' is not translatable in projection (HashSet/ISet/immutable/Dictionary targets are not supported by EF Core)")]
        [InlineData("a dictionary", "Dictionary<string, int>", "Dictionary<string, int>", "Dictionary targets are not translatable in projection; map at runtime")]
        public void A_row_is_refused_where_a_member_of_its_type_is(string what, string from, string to, string reason)
        {
            var expected = $"DWARF028 Error: Projection member 'One' cannot be translated to SQL: {reason}.";

            Assert.Equal((what, expected, expected),
                (what, Refused($"public partial IQueryable<{to}> One(IQueryable<{from}> rows);"), Refused("public partial IQueryable<HolderDto> Held(IQueryable<Holder> rows);")));

            string Refused(string query)
            {
                return Reported(Types + Held(from, to) + $"[DwarfMapper] public partial class M {{ {query} }}");
            }
        }

        private const string NoNullDecision = "a nullable source mapped to a target that cannot hold null needs a null decision, and NullStrategy is not translatable in projection; " +
                                              "make the target nullable, or map this member at runtime";

        /// <summary>A null that the row's type forbids is handed on and reported, as that of a list's element is.</summary>
        [Theory]
        [InlineData("a text", "string?", "string")]
        [InlineData("an object", "Town?", "TownDto")]
        public void A_row_that_cannot_hold_its_null_is_reported(string what, string from, string to)
        {
            var source = Types + $"[DwarfMapper] public partial class M {{ public partial IQueryable<{to}> One(IQueryable<{from}> rows); }} " +
                         $"public static class Probe {{ public static string Run() => Show.Of(new M().One(new List<{from}> {{ null }}.AsQueryable()).Single()) + \"|\" + Show.Of(M.OneExpression.Compile()(null)); }}";

            var report = Reported(source);
            Assert.StartsWith("DWARF070 Warning: The source element mapped into 'One' is a nullable reference but its destination is non-nullable", report, StringComparison.Ordinal);
            Assert.DoesNotContain('\n', report);
            // A code fix is told of a member, and a row is none.
            Assert.False(Assert.Single(GeneratorTestHarness.Run(source, NullableContextOptions.Enable).Diagnostics, d => d.Id == "DWARF070").Properties.ContainsKey(DiagnosticInfo.MemberPropertyKey), what);
            Assert.Equal((what, "null|null"), (what, GeneratorTestHarness.RunProbe(source)));
            Assert.True(GeneratorTestHarness.GeneratedCodeWarnings(source).IsEmpty, what);
        }

        /// <summary>
        ///     A query over objects makes new ones of the type it is asked for, also where C# would hand the row over as it is. One that asks for no
        ///     more than an <c>object</c> gets the row.
        /// </summary>
        [Theory]
        [InlineData("one type", "Town", "Town", "Town 7, a new one")]
        [InlineData("a base type", "Big", "Town", "Town 7, a new one")]
        [InlineData("an object", "Town", "object", "Town 7, the row")]
        [InlineData("anything", "Town", "dynamic", "Town 7, the row")]
        public void A_query_over_objects_makes_new_ones(string what, string from, string to, string expected)
        {
            var source = Types + $$"""
                                   [DwarfMapper] public partial class M { public partial IQueryable<{{to}}> One(IQueryable<{{from}}> rows); }
                                   public static class Probe
                                   {
                                       public static string Run()
                                       {
                                           var row = new {{from}}();
                                           object made = new M().One(new List<{{from}}> { row }.AsQueryable()).Single();
                                           return Show.Of(made) + (ReferenceEquals(row, made) ? ", the row" : ", a new one");
                                       }
                                   }
                                   """;

            Assert.Equal((what, "", expected), (what, Reported(source), GeneratorTestHarness.RunProbe(source)));
        }

        /// <summary>
        ///     The expression is offered to others by the types of the query, a null included. Where the row is always there, so is what is made of
        ///     it, and the expression says so although the query promises less.
        /// </summary>
        [Theory]
        [InlineData("Town?", "TownDto?", "global::Demo.Town?, global::Demo.TownDto?")]
        [InlineData("Spot?", "SpotDto?", "global::Demo.Spot?, global::Demo.SpotDto?")]
        [InlineData("string?", "string?", "string?, string?")]
        [InlineData("List<string?>", "List<string?>", "global::System.Collections.Generic.List<string?>, global::System.Collections.Generic.List<string?>")]
        [InlineData("string", "string?", "string, string")]
        [InlineData("List<Town>", "List<TownDto>?", "global::System.Collections.Generic.List<global::Demo.Town>, global::System.Collections.Generic.List<global::Demo.TownDto>")]
        [InlineData("Town", "TownDto?", "global::Demo.Town, global::Demo.TownDto")]
        [InlineData("Town", "TownDto", "global::Demo.Town, global::Demo.TownDto")]
        public void The_expression_has_the_types_of_the_query(string from, string to, string expected)
        {
            var source = Types + $"[DwarfMapper] public partial class M {{ public partial IQueryable<{to}> One(IQueryable<{from}> rows); }}";

            Assert.Contains($"public static global::System.Linq.Expressions.Expression<global::System.Func<{expected}>> OneExpression =>", GeneratorTestHarness.Run(source, NullableContextOptions.Enable).GeneratedSource, StringComparison.Ordinal);
            Assert.True(GeneratorTestHarness.GeneratedCodeWarnings(source).IsEmpty, from);
        }

        /// <summary>The elements of elements are read by a name of their own.</summary>
        [Fact]
        public void Each_level_of_a_list_has_a_parameter_of_its_own()
        {
            Assert.Contains("(__s, __i0 => global::System.Linq.Enumerable.ToList<long>(global::System.Linq.Enumerable.Select<int, long>(__i0, __i1 => __i1)))",
                GeneratorTestHarness.Run(Mapper(Query("List<List<{0}>>", "int", "long")), NullableContextOptions.Enable).GeneratedSource, StringComparison.Ordinal);
        }

        /// <summary>What a type argument says of nulls is part of the types that are read and made: without it, the compiler warned inside the generated file.</summary>
        [Theory]
        [InlineData("made by its members", "Sack<string?>", "Box<string?>", "new Sack<string?>()", ".Value", "null")]
        [InlineData("made by a constructor", "Sack<string?>", "Pack<string?>", "new Sack<string?>()", ".Value", "null")]
        [InlineData("not there", "Sack<string?>?", "Box<string?>?", "null", "", "null")]
        [InlineData("a struct made of what need not be there", "Sack<string?>?", "Cell<string?>?", "new Sack<string?>()", ".Value.Value", "null")]
        [InlineData("in a list", "List<Sack<string?>>", "List<Box<string?>>", "new List<Sack<string?>> { new() }", ".Single().Value", "null")]
        [InlineData("by the map of a base type", "List<Bag>", "List<Box<string?>>", "new List<Bag> { new() }", ".Single().Value", "null", "private partial Box<string?> Map(Sack<string?> sack);")]
        [InlineData("by the map of a base type into a derived one", "List<Bag>", "List<Box<string?>>", "new List<Bag> { new() }", ".Single().Value", "null", "private partial Crate Map(Sack<string?> sack);")]
        [InlineData("by that map, with a box inside", "List<Wraps>", "List<Box<Box<string?>>>", "new List<Wraps> { new() { Value = new Box<string?>() } }", ".Single().Value.Value", "null", "private partial Box<Box<string?>> Map(Sack<Box<string?>> sack);")]
        [InlineData("by that map, not there", "List<Bag?>", "List<Box<string?>?>", "new List<Bag?> { null }", ".Single()", "null", "private partial Crate Map(Sack<string?> sack);")]
        [InlineData("a member of an enum", "Outer<string?>.Kind", "OuterDto<string?>.Kind", "Outer<string?>.Kind.B", "", "B")]
        [InlineData("a member of an enum that need not be there", "Outer<string?>.Kind?", "OuterDto<string?>.Kind?", "Outer<string?>.Kind.B", "", "B")]
        [InlineData("a number as a member of an enum", "int", "OuterDto<string?>.Kind", "2", "", "B")]
        public void What_a_type_says_of_the_nulls_inside_it_is_kept(string what, string from, string to, string row, string read, string expected, string members = "")
        {
            var source = Types + Held(from, to) + $$"""
                                                    [DwarfMapper{{ByValue}}] public partial class M
                                                    {
                                                        {{members}}
                                                        public partial IQueryable<{{to}}> One(IQueryable<{{from}}> rows);
                                                        public partial IQueryable<HolderDto> Held(IQueryable<Holder> rows);
                                                    }
                                                    public static class Probe
                                                    {
                                                        public static string Run()
                                                        {
                                                            {{from}} row = {{row}};
                                                            return Show.Of(new M().One(new List<{{from}}> { row }.AsQueryable()).Single(){{read}}) + "|" +
                                                                   Show.Of(new M().Held(new List<Holder> { new() { One = row } }.AsQueryable()).Single().One{{read}});
                                                        }
                                                    }
                                                    """;

            Assert.Equal((what, "", $"{expected}|{expected}"), (what, Reported(source), GeneratorTestHarness.RunProbe(source)));
            Assert.True(GeneratorTestHarness.GeneratedCodeWarnings(source).IsEmpty, what + "\n" + string.Join("\n", GeneratorTestHarness.GeneratedCodeWarnings(source)));
        }

        // ── What is said of the rows ─────────────────────────────────────────────────────────────────────────

        /// <summary>
        ///     A query whose rows need not be there maps the objects of its pair as one whose rows are: what stands on it holds for them, and what the class says
        ///     of its pair.
        /// </summary>
        [Theory]
        [InlineData("[MapIgnore(\"Number\")]", "", "0")]
        [InlineData("[MapValue(\"Number\", 42)]", "", "42")]
        [InlineData("[MapProperty(\"Rest\", \"Number\")]", "", "5")]
        [InlineData("", "[MapIgnore(\"Number\")]", "0")]
        [InlineData("", "[MapIgnore<{1}>(\"Number\")]", "0")]
        [InlineData("", "[MapProperty<{0}, {1}>(\"Rest\", \"Number\")]", "5")]
        public void What_is_said_of_objects_holds_where_they_need_not_be_there(string onQuery, string onClass, string expected)
        {
            foreach (var (from, to) in new[] { ("Spot", "SpotDto"), ("Town", "TownDto"), ("Town", "SpotDto") })
                foreach (var (rows, made) in new[] { (from, to), (from + "?", to + "?"), (from, to + "?") })
                {
                    var source = Types + $"[DwarfMapper] {string.Format(CultureInfo.InvariantCulture, onClass, from, to)} public partial class M {{ {onQuery} public partial IQueryable<{made}> One(IQueryable<{rows}> rows); }} " +
                                 $"public static class Probe {{ public static string Run() => Show.Of(new M().One(new List<{rows}> {{ new {from}() {{ Number = 7, Rest = 5 }} }}.AsQueryable()).Single()); }}";

                    Assert.Equal((rows, made, "", $"{to} {expected}"), (rows, made, Reported(source), GeneratorTestHarness.RunProbe(source)));
                }
        }

        /// <summary>What is wrong with a member of theirs is reported as for rows that are there, and so is a hook, which no query can run.</summary>
        [Theory]
        [InlineData("a member without a source", "Spot", "WideSpotDto", "", "DWARF001 Error: Destination member 'Extra' has no matching source member; map it or annotate the method with [MapIgnore(\"Extra\")]")]
        [InlineData("a member without a source", "Town", "WideDto", "", "DWARF001 Error: Destination member 'Extra' has no matching source member; map it or annotate the method with [MapIgnore(\"Extra\")]")]
        [InlineData("a hook", "Spot", "SpotDto", "[AfterMap] private static void Fill(Spot s, ref SpotDto d) { }", "DWARF028 Error: Projection member 'One' cannot be translated to SQL: [AfterMap] method 'Fill(Spot, SpotDto)' runs where a 'Spot' becomes a 'SpotDto', and a query can call no method; keep the hook and the query in two mappers, or map at runtime.")]
        [InlineData("a hook", "Town", "TownDto", "[AfterMap] private static void Fill(Town s, TownDto d) { }", "DWARF028 Error: Projection member 'One' cannot be translated to SQL: [AfterMap] method 'Fill(Town, TownDto)' runs where a 'Town' becomes a 'TownDto', and a query can call no method; keep the hook and the query in two mappers, or map at runtime.")]
        [InlineData("a name that no member has", "Spot", "SpotDto", "[MapIgnore(\"Nope\")]", "DWARF095 Warning: [MapIgnore(\"Nope\")] on 'One' names no destination member of '{0}' — it excludes nothing (directive names match exactly, including case); fix the name or remove the attribute")]
        public void What_is_wrong_is_reported_as_for_rows_that_are_there(string what, string from, string to, string members, string expected)
        {
            foreach (var (rows, made) in new[] { (from, to), (from + "?", to + "?") })
                Assert.Equal((what, rows, string.Format(CultureInfo.InvariantCulture, expected, to)),
                    (what, rows, Reported(Types + $"[DwarfMapper] public partial class M {{ {members} public partial IQueryable<{made}> One(IQueryable<{rows}> rows); }}")));
        }

        /// <summary>That a member keeps its value where its source is null is what no query can do, whether the class says it of all or of their pair.</summary>
        [Theory]
        [InlineData("Mark", "MarkDto")]
        [InlineData("Mark?", "MarkDto?")]
        [InlineData("Mark", "MarkDto?")]
        public void A_null_skip_is_refused_as_for_rows_that_are_there(string from, string to)
        {
            var query = $"public partial IQueryable<{to}> One(IQueryable<{from}> rows); ";

            Assert.Equal(NoSkip("Text"), Reported(Mapper(query, "[MapNullSkip<Mark, MarkDto>]")));
            Assert.Equal(NoSkip("Text"), Reported(Mapper(query, options: Skips)));
            Assert.Equal("", Reported(Mapper(query, "[MapNullSkip<Mark, MarkDto>(false)]", Skips)));
            Assert.Equal("", Reported(Mapper("[MapNullSkip(false)] " + query, "[MapNullSkip<Mark, MarkDto>]")));
        }

        private const string Skips = "(SkipNullSourceMembers = true)";

        private static string NoSkip(string member)
        {
            return $"DWARF028 Error: Projection member '{member}' cannot be translated to SQL: SkipNullSourceMembers is not translatable in projection (an object initializer always assigns, so a null source would overwrite the target's default " +
                   "instead of keeping it); map this member at runtime, or drop the option for this mapper, or write [MapNullSkip(false)] on a query for its pair, which goes before what a map or the class says.";
        }

        private static readonly string[] Lists = ["List<{0}>", "{0}[]", "IEnumerable<{0}>", "List<List<{0}>>"];

        private static string Query(string list, string from = "Town", string to = "TownDto")
        {
            return $"public partial IQueryable<{list.Replace("{0}", to, StringComparison.Ordinal)}> One(IQueryable<{list.Replace("{0}", from, StringComparison.Ordinal)}> rows); ";
        }

        private static string NotReached(string written, string there, string remedy, string to = "TownDto")
        {
            return $"DWARF090 Warning: {written} on 'One' does not reach a 'Town': it becomes {ReportText.One(to)} inside the query, where an object goes by the query or the map of its pair and by directives that name the pair. There {there}. {remedy}";
        }

        /// <summary>
        ///     One whose rows are collections maps no object itself. What stands on it is not said of their elements, and the report says what to write
        ///     for it to be.
        /// </summary>
        [Theory]
        [InlineData("[MapIgnore(\"Number\")]", "'Number' is mapped from 'Number' as if nothing were said of it", "[MapIgnore<TownDto>(\"Number\")]", ", where it holds for every map into 'TownDto'", "0")]
        [InlineData("[MapValue(\"Number\", 42)]", "'Number' is mapped from 'Number' as if nothing were said of it", "[MapValue<TownDto>(\"Number\", 42)]", ", where it holds for every map into 'TownDto'", "42")]
        [InlineData("[MapProperty(\"Rest\", \"Number\")]", "'Number' is mapped from 'Number' as if nothing were said of it", "[MapProperty<Town, TownDto>(\"Rest\", \"Number\")]", "", "5")]
        public void What_stands_on_a_query_over_collections_is_not_said_of_their_elements(string directive, string there, string remedy, string reach, string expected)
        {
            foreach (var list in Lists)
            {
                Assert.Equal((list, NotReached(directive, there, $"Write {remedy} on the mapper class instead{reach}."), "7"), (list, Reported(Mapper(directive + " " + Query(list))), First(directive + " " + Query(list), list)));
                Assert.Equal((list, "", expected), (list, Reported(Mapper(Query(list), remedy)), First(Query(list), list, remedy)));
                // One that stands on both is said of the pair, and it holds.
                Assert.Equal((list, "", expected), (list, Reported(Mapper(directive + " " + Query(list), remedy)), First(directive + " " + Query(list), list, remedy)));
            }
        }

        /// <summary>A leaf is taken out by a path, which can name the pair.</summary>
        [Fact]
        public void A_flattened_member_is_not_taken_apart_for_the_elements()
        {
            const string query = "public partial IQueryable<List<LeafDto>> One(IQueryable<List<Town>> rows); ";

            Assert.Equal("DWARF001 Error: Destination member 'Leaf' of 'LeafDto' has no matching source member; map it or write [MapIgnore<LeafDto>(\"Leaf\")] on the mapper class, where it holds for every map into 'LeafDto'\n" +
                         NotReached("[Flatten(\"Inner\")]", "nothing is taken out of 'Inner'", "Write [MapProperty<Town, LeafDto>(\"Inner.<leaf>\", \"<leaf>\")] on the mapper class, one for each leaf.", "LeafDto"),
                Reported(Mapper("[Flatten(\"Inner\")] " + query)));
            Assert.Equal("", Reported(Mapper(query, "[MapProperty<Town, LeafDto>(\"Inner.Leaf\", \"Leaf\")]")));

            // Nothing is missing where the leaf is left out for the pair.
            Assert.Equal("", Reported(Mapper("[Flatten(\"Inner\")] " + query, "[MapIgnore<LeafDto>(\"Leaf\")]")));
        }

        /// <summary>What no query can do is not advised for the pair, where it would be refused.</summary>
        [Theory]
        [InlineData("[MapProperty(\"Number\", \"Number\", Use = nameof(Twice))]", "'Number' is mapped from 'Number' as if nothing were said of it")]
        [InlineData("[MapProperty(\"Number\", \"Number\", When = nameof(Never))]", "'Number' is mapped from 'Number' as if nothing were said of it")]
        [InlineData("[MapProperty(\"Note\", \"Note\", NullSubstitute = \"none\")]", "'Note' is mapped from 'Note' as if nothing were said of it")]
        [InlineData("[MapProperty(\"Number\", \"Note\", StringFormat = \"D3\")]", "'Note' is mapped from 'Note' as if nothing were said of it")]
        [InlineData("[MapValue(\"Number\", Use = nameof(Fixed))]", "'Number' is mapped from 'Number' as if nothing were said of it")]
        [InlineData("[MapNullSkip]", "a member whose source is null is assigned as if nothing were said of it")]
        [InlineData("[MapProperty(\"Number\", \"Inner.Leaf\")]", "'Inner' is mapped from 'Inner' as if nothing were said of it", "DeepDto")]
        public void What_no_query_can_do_is_not_advised(string directive, string there, string to = "TownDto")
        {
            foreach (var list in Lists)
                Assert.Equal((list, NotReached(directive, there, "A query cannot do that for any pair (DWARF028): remove it, or map at runtime.", to)), (list, Reported(Mapper(directive + " " + Query(list, to: to)))));
        }

        /// <summary>
        ///     One that would answer what the query is refused for is said not to reach it, and what to write is what lets the query through. What an
        ///     object came to of which a member was refused is not told.
        /// </summary>
        [Theory]
        [InlineData("[MapIgnore(\"Number\")]", "TextDto", "[MapIgnore<TextDto>(\"Number\")]", ", where it holds for every map into 'TextDto'",
            "DWARF028 Error: Projection member 'Number' cannot be translated to SQL: string parse/format is not translatable in projection (IParsable/IFormattable); map at runtime.")]
        [InlineData("[MapProperty(\"Note\", \"Number\")]", "TextDto", "[MapProperty<Town, TextDto>(\"Note\", \"Number\")]", "",
            "DWARF028 Error: Projection member 'Number' cannot be translated to SQL: string parse/format is not translatable in projection (IParsable/IFormattable); map at runtime.")]
        [InlineData("[MapProperty(\"Number\", \"Extra\")]", "MoreDto", "[MapProperty<Town, MoreDto>(\"Number\", \"Extra\")]", "",
            "DWARF024 Error: Constructor parameter 'Extra' has no mappable source member; add a source member with a matching name or use [MapProperty(src, \"<paramName>\")]")]
        public void What_would_answer_a_refusal_is_said_not_to_reach_it(string directive, string to, string remedy, string reach, string refused)
        {
            ArgumentNullException.ThrowIfNull(directive);
            var member = directive.Contains("Extra", StringComparison.Ordinal) ? "Extra" : "Number";
            foreach (var list in Lists)
            {
                Assert.Equal((list, refused + "\n" + NotReached(directive, $"nothing is said of '{member}'", $"Write {remedy} on the mapper class instead{reach}.", to)),
                    (list, Reported(Mapper(directive + " " + Query(list, to: to)))));
                Assert.DoesNotContain("Error", Reported(Mapper(Query(list, to: to), remedy)), StringComparison.Ordinal);
            }
        }

        /// <summary>A member without a source is answered by an ignore, so what the others are given is told as it is where there is none.</summary>
        [Fact]
        public void Beside_a_member_without_a_source_the_others_are_judged_by_theirs()
        {
            foreach (var list in Lists)
                Assert.Equal((list, "DWARF001 Error: Destination member 'Extra' of 'WideDto' has no matching source member; map it or write [MapIgnore<WideDto>(\"Extra\")] on the mapper class, where it holds for every map into 'WideDto'\n" +
                                    NotReached("[MapIgnore(\"Number\")]", "'Number' is mapped from 'Number' as if nothing were said of it", "Write [MapIgnore<WideDto>(\"Number\")] on the mapper class instead, where it holds for every map into 'WideDto'.", "WideDto")),
                    (list, Reported(Mapper("[MapIgnore(\"Number\")] " + Query(list, to: "WideDto")))));
        }

        /// <summary>
        ///     A mapper that skips nulls has its queries refused, and one that says otherwise on a query over lists has not said it of the objects in them. The skip
        ///     itself is no way out for any.
        /// </summary>
        [Fact]
        public void A_null_skip_on_it_is_said_not_to_reach_them_where_the_query_is_refused()
        {
            const string remedy = "[MapNullSkip<Town, TownDto>(false)]";
            foreach (var list in Lists)
            {
                Assert.Equal((list, NoSkip("Note") + "\n" + NotReached("[MapNullSkip(false)]", "a member whose source is null keeps its value as if nothing were said of it", $"Write {remedy} on the mapper class instead.")),
                    (list, Reported(Mapper("[MapNullSkip(false)] " + Query(list), options: Skips))));
                Assert.Equal((list, ""), (list, Reported(Mapper(Query(list), remedy, Skips))));
                Assert.Equal((list, ""), (list, Reported(Mapper("[MapNullSkip(false)] " + Query(list), remedy, Skips))));

                // Whatever it is refused for.
                Assert.Equal((list, "DWARF028 Error: Projection member 'Number' cannot be translated to SQL: string parse/format is not translatable in projection (IParsable/IFormattable); map at runtime.\n" +
                                    NotReached("[MapNullSkip]", "a member whose source is null is assigned as if nothing were said of it", "A query cannot do that for any pair (DWARF028): remove it, or map at runtime.", "OddDto")),
                    (list, Reported(Mapper("[MapNullSkip] " + Query(list, to: "OddDto")))));
            }
        }

        /// <summary>Whether they have a null to skip is asked of what their members are given.</summary>
        [Fact]
        public void A_null_skip_on_it_says_nothing_where_no_member_is_given_a_null()
        {
            foreach (var list in Lists)
            {
                var query = "[MapNullSkip] " + Query(list, "Toll", "TollDto");
                Assert.StartsWith("DWARF090 Warning: [MapNullSkip] on 'One' does not reach a 'Toll'", Reported(Mapper(query)), StringComparison.Ordinal);
                Assert.Equal((list, ""), (list, Reported(Mapper(query, "[MapProperty<Toll, TollDto>(\"Rest\", \"Number\")]"))));
            }
        }

        /// <summary>Nothing is said of the objects in rows that the query is refused for: it never came to one.</summary>
        [Fact]
        public void What_a_refusal_kept_from_being_met_is_not_judged()
        {
            Assert.Equal("DWARF028 Error: Projection member 'One' cannot be translated to SQL: collection type 'HashSet<TownDto>' is not translatable in projection (HashSet/ISet/immutable/Dictionary targets are not supported by EF Core).",
                Reported(Mapper("[MapIgnore(\"Number\")] public partial IQueryable<HashSet<TownDto>> One(IQueryable<List<Town>> rows); ")));
        }

        /// <summary>What is about the map of one object is not read where none is mapped, whatever that is.</summary>
        [Theory]
        [InlineData("[MapShare(\"Badges\")]")]
        [InlineData("[Reinterpret(\"Data\")]")]
        [InlineData("[ReverseMap]")]
        [InlineData("[MapCollectionKey(\"Kids\", \"Number\")]")]
        [InlineData("[MapDenseEnumKeys(\"Slots\")]")]
        [InlineData("[FlattenGraph(\"Next\", \"All\")]")]
        [InlineData("[MapDerivedType<Big, TownDto>]")]
        [InlineData("[MapDerivedType(typeof(Big), typeof(TownDto))]")]
        public void What_is_about_the_map_of_one_object_is_not_read(string directive)
        {
            foreach (var query in Lists.Select(list => Query(list)).Append("public partial IQueryable<long> One(IQueryable<int> rows); "))
                Assert.Equal((query, $"DWARF092 Warning: {directive} on 'One' is not read: it is about the map of one object, and 'One' maps none itself. Put it on the map it is meant for."),
                    (query, Reported(Mapper(directive + " " + query))));
        }

        /// <summary>One that names nothing the elements have, and any at all where no object is mapped, is for nothing.</summary>
        [Theory]
        [InlineData("[MapIgnore(\"Nope\")]", "List<Town>", "List<TownDto>", "that is mapped there has what it names. Fix the name or remove it.")]
        [InlineData("[MapIgnore(\"Capacity\")]", "List<Town>", "List<TownDto>", "that is mapped there has what it names. Fix the name or remove it.")]
        [InlineData("[MapIgnore(\"Number\")]", "int", "long", "is mapped there by its members. Remove it.")]
        [InlineData("[MapIgnore(\"Length\")]", "string", "string", "is mapped there by its members. Remove it.")]
        [InlineData("[MapNullSkip]", "List<int>", "List<long>", "is mapped there by its members. Remove it.")]
        public void What_names_nothing_there_is_reported(string directive, string from, string to, string expected)
        {
            Assert.Equal($"DWARF090 Warning: {directive} on 'One' does not reach anything: no object {expected}",
                Reported(Mapper($"{directive} public partial IQueryable<{to}> One(IQueryable<{from}> rows); ")));
        }

        /// <summary>
        ///     The elements go by a query or a map of their pair, as an object inside another one does. What that says too is not missing.
        /// </summary>
        [Theory]
        [InlineData("a query", "public partial IQueryable<TownDto> Towns(IQueryable<Town> towns); ")]
        [InlineData("a map", "public partial TownDto Map(Town town); ")]
        public void The_elements_go_by_what_speaks_for_their_pair(string what, string ofThePair)
        {
            foreach (var list in Lists)
                foreach (var directive in new[] { "", "[MapIgnore(\"Number\")] " })
                    Assert.Equal((what, list, "", "0"),
                        (what, list, Reported(Mapper(directive + Query(list) + "[MapIgnore(\"Number\")] " + ofThePair)), First(directive + Query(list) + "[MapIgnore(\"Number\")] " + ofThePair, list)));

            // It says nothing of the member: what stands on the other query is not said there either.
            Assert.Equal((what, NotReached("[MapIgnore(\"Number\")]", "'Number' is mapped from 'Number' as if nothing were said of it", "Write [MapIgnore<TownDto>(\"Number\")] on the mapper class instead, where it holds for every map into 'TownDto'.")),
                (what, Reported(Mapper("[MapIgnore(\"Number\")] " + Query("List<{0}>") + ofThePair))));
        }

        /// <summary>What the query of their pair says of the same is the answer, whatever that is.</summary>
        [Theory]
        [InlineData("[MapValue(\"Number\", 42)]", "[MapValue(\"Number\", 41)]", "41")]
        [InlineData("[MapProperty(\"Rest\", \"Number\")]", "[MapProperty(\"Number\", \"Number\")]", "7")]
        [InlineData("[MapNullSkip]", "[MapNullSkip(false)]", "7")]
        public void What_the_query_of_their_pair_says_of_the_same_is_the_answer(string directive, string ofThePair, string expected)
        {
            foreach (var list in Lists)
            {
                var queries = directive + " " + Query(list) + ofThePair + " public partial IQueryable<TownDto> Towns(IQueryable<Town> towns); ";
                Assert.Equal((list, "", expected), (list, Reported(Mapper(queries)), First(queries, list)));
            }
        }

        /// <summary>A null that is accepted for their pair is not asked for on the query, where the same is said of none of its own.</summary>
        [Fact]
        public void A_null_that_is_accepted_for_their_pair_is_not_looked_for_on_the_query()
        {
            const string accepted = "[MapProperty<Town, TownDto>(\"Rest\", \"Number\", AllowNull = true)]";
            foreach (var list in Lists)
                Assert.Equal((list, ""), (list, Reported(Mapper("[MapProperty(\"Rest\", \"Number\", AllowNull = true)] " + Query(list), accepted))));
        }

        /// <summary>An ignore on the class holds for the pairs that it declares, and that of the elements is none of them.</summary>
        [Fact]
        public void What_the_class_leaves_out_is_not_said_of_the_elements()
        {
            Assert.Equal("DWARF090 Warning: [MapIgnore(\"Number\")] on 'M' does not reach a 'Town' that becomes a 'TownDto': it holds for the pairs of types that the class declares, by a mapping method, a query or a [GenerateMap], and this is none of them. " +
                         "There 'Number' is mapped from 'Number' as if nothing were said of it. Write [MapIgnore<TownDto>(\"Number\")] on the mapper class instead, where it holds for every map into 'TownDto'.",
                Reported(Mapper(Query("List<{0}>"), "[MapIgnore(\"Number\")]")));

            // A list has a capacity, but it is no object whose members are mapped.
            Assert.Equal("DWARF095 Warning: [MapIgnore(\"Capacity\")] on mapper 'M' names no destination member of any pair that this mapper declares — it excludes nothing (directive names match exactly, including case); fix the name or remove the attribute",
                Reported(Mapper(Query("List<{0}>"), "[MapIgnore(\"Capacity\")]")));
        }

        /// <summary>
        ///     Under <c>RequiredMapping = Both</c> a query over collections answers for what is read of their elements, unless their pair has a query or a map,
        ///     where it is answered. What a collection has itself is nothing that a map could read.
        /// </summary>
        [Fact]
        public void What_is_not_read_of_the_elements_is_reported()
        {
            const string both = "(RequiredMapping = RequiredMappingStrategy.Both)";
            const string query = "public partial IQueryable<List<SmallDto>> One(IQueryable<List<Town>> rows); ";
            var unread = string.Join("\n", new[] { "Inner", "Note", "Rest" }.Select(name => $"DWARF039 Info: Source member '{name}' of 'Demo.Town' is read by no destination member; map it, or annotate the mapper/method with [MapIgnoreSource(\"{name}\")]"));

            Assert.Equal(unread, Reported(Mapper(query, options: both)));
            Assert.Equal("", Reported(Mapper("[MapIgnoreSource(\"Inner\")] [MapIgnoreSource(\"Note\")] [MapIgnoreSource(\"Rest\")] " + query, options: both)));
            Assert.Equal("", Reported(Mapper(query, "[MapIgnoreSource(\"Inner\")] [MapIgnoreSource(\"Note\")] [MapIgnoreSource(\"Rest\")]", both)));
            Assert.Equal(unread, Reported(Mapper(query + "public partial IQueryable<SmallDto> Towns(IQueryable<Town> towns); ", options: both)));
            Assert.Equal(unread, Reported(Mapper(query + "public partial SmallDto Map(Town town); ", options: both)));
            Assert.Equal("", Reported(Mapper("public partial IQueryable<List<long>> One(IQueryable<List<int>> rows); ", options: both)));

            // An object that need not be there is one of the query's own.
            Assert.Equal(unread, Reported(Mapper("public partial IQueryable<SmallDto?> One(IQueryable<Town?> rows); ", options: both)));
            Assert.Equal("DWARF039 Info: Source member 'Rest' of 'Demo.Spot' is read by no destination member; map it, or annotate the mapper/method with [MapIgnoreSource(\"Rest\")]",
                Reported(Mapper("public partial IQueryable<SmallDto?> One(IQueryable<Spot?> rows); ", options: both)));
        }

        /// <summary>A member of an element is reported by its own name and its type, with a remedy for every map into it.</summary>
        [Fact]
        public void What_is_wrong_with_a_member_of_an_element_is_reported_for_its_pair()
        {
            const string query = "public partial IQueryable<List<WideDto>> One(IQueryable<List<Town>> rows); ";

            Assert.Equal("DWARF001 Error: Destination member 'Extra' of 'WideDto' has no matching source member; map it or write [MapIgnore<WideDto>(\"Extra\")] on the mapper class, where it holds for every map into 'WideDto'",
                Reported(Mapper(query)));
            Assert.Equal("", Reported(Mapper(query, "[MapIgnore<WideDto>(\"Extra\")]")));
        }

        // ── What the tests are written with ──────────────────────────────────────────────────────────────────

        private static string Held(string from, string to)
        {
            return $"public class Holder {{ public {from} One {{ get; set; }} = default!; }} public class HolderDto {{ public {to} One {{ get; set; }} = default!; }} ";
        }

        private static string Mapper(string members, string onClass = "", string options = "")
        {
            return Types + $"[DwarfMapper{options}] {onClass} public partial class M {{ private static int Twice(int n) => 2 * n; private static bool Never(Town t) => false; private static int Fixed() => 42; {members} }} ";
        }

        /// <summary>The number of the first element of the first row, in the rows of a list and by the expression itself.</summary>
        private static string First(string members, string list, string onClass = "")
        {
            var towns = list.Replace("{0}", "Town", StringComparison.Ordinal);
            var row = list switch
            {
                "{0}[]" => "new Town[] { new() }",
                "List<List<{0}>>" => "new List<List<Town>> { new() { new() } }",
                _ => "new List<Town> { new() }"
            };
            var first = list == "List<List<{0}>>" ? ".First().First().Number" : ".First().Number";
            var result = GeneratorTestHarness.RunProbe(Mapper(members, onClass) +
                                                       $"public static class Probe {{ public static string Run() {{ {towns} row = {row}; return $\"{{new M().One(new List<{towns}> {{ row }}.AsQueryable()).Single(){first}}}|{{M.OneExpression.Compile()(row){first}}}\"; }} }}").Split('|');
            Assert.Equal(result[0], result[1]);
            return result[0];
        }

        /// <summary>Everything that is reported but the notes that a method or a class was not generated.</summary>
        private static string Reported(string source)
        {
            return string.Join("\n", GeneratorTestHarness.Run(source, NullableContextOptions.Enable).Diagnostics
                                                         .Where(d => d.Severity >= DiagnosticSeverity.Warning || d.Id == "DWARF039")
                                                         .Where(d => d.Id is not ("DWARF078" or "DWARF096"))
                                                         .Select(d => d.Id + " " + d.Severity + ": " + d.GetMessage(CultureInfo.InvariantCulture))
                                                         .Order(StringComparer.Ordinal));
        }
    }
}
