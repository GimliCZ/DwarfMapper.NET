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
    ///     A map runs code of the user's for an object inside the one it maps: a hook, a factory, a method written by hand, a dispatch by the
    ///     type at run time. A query can call nothing. It wrote the object out by its members, or cast the value, and gave something else than the
    ///     map without a word (round 37, P-17 and H-09). It is refused there. For a method and a dispatch, a query that the mapper declares for the
    ///     two types says how a query makes one, and is followed.
    /// </summary>
    public class CodeThatAQueryCannotRunTests
    {
        private const string Types = """
                                     #nullable enable
                                     using System; using System.Collections.Generic; using System.Linq; using DwarfMapper;
                                     namespace Demo;
                                     public enum Hue { Red = 1, Blue = 2 }
                                     public enum Tint { Red = 1, Blue = 2 }
                                     public class Town { public int Number { get; set; } = 7; }
                                     public class City : Town { }
                                     public class TownDto { public int Number { get; set; } }
                                     public class CityDto : TownDto { }
                                     public struct Spot { public int Number { get; set; } }
                                     public struct SpotDto { public int Number { get; set; } }
                                     public class Club<T> { public T Item { get; set; } = default!; }
                                     public class ClubDto<T> { public T Item { get; set; } = default!; }
                                     public record Card<T>(T Item);
                                     public class Twin { public Town One { get; set; } = new(); public Town Two { get; set; } = new(); }
                                     public class TwinDto { public TownDto One { get; set; } = new(); public TownDto Two { get; set; } = new(); }
                                     public static class Show
                                     {
                                         public static string Of(object? value) => value switch
                                         {
                                             null => "null",
                                             TownDto town => $"{town.GetType().Name} {town.Number}",
                                             SpotDto spot => $"SpotDto {spot.Number}",
                                             _ => FormattableString.Invariant($"{value}")
                                         };
                                     }

                                     """;

        private const string ByValue = "(EnumStrategy = EnumStrategy.ByValue)";

        /// <summary>Where one stands in a query: the query, over the types it is made of and into, and the way to it.</summary>
        private static readonly (string What, string Query, string Path)[] Places =
        [
            ("a member", "public partial IQueryable<ClubDto<{1}>> One(IQueryable<Club<{0}>> rows); ", "Item"),
            ("an argument", "public partial IQueryable<Card<{1}>> One(IQueryable<Club<{0}>> rows); ", "Item"),
            ("an element", "public partial IQueryable<ClubDto<List<{1}>>> One(IQueryable<Club<List<{0}>>> rows); ", "Item"),
            ("a member of an object inside", "public partial IQueryable<ClubDto<ClubDto<{1}>>> One(IQueryable<Club<Club<{0}>>> rows); ", "Item.Item"),
            ("an element of a row", "public partial IQueryable<List<{1}>> One(IQueryable<List<{0}>> rows); ", "One")
        ];

        private const string After = "[AfterMap] private static void Fill(Town town, TownDto made) { } ";
        private const string Before = "[BeforeMap] private static void Look(Town town) { } ";
        private const string Hand = "private static TownDto Hand(Town town) => new() { Number = town.Number + 100 }; ";
        private const string Dispatch = "[MapDerivedType<City, CityDto>] [MapDerivedType<Town, TownDto>] public partial TownDto Any(Town town); ";
        private const string Factory = "[GenerateMap<Town, TownDto>] [MapConstructor<Town, TownDto>(nameof(Make))]";
        private const string Make = "private static TownDto Make(Town town) => new CityDto(); ";

        // ── Refused, wherever it stands ─────────────────────────────────────────────────────────────────────

        [Theory]
        [InlineData("[AfterMap] method 'Fill(Town, TownDto)'", After)]
        [InlineData("[AfterMap] method 'Fill(TownDto)'", "[AfterMap] private static void Fill(TownDto made) { } ")]
        [InlineData("[BeforeMap] method 'Look(Town)'", Before)]
        public void A_hook_for_an_object_inside_is_refused(string named, string hook)
        {
            foreach (var (what, query, path) in Places)
                Assert.Equal((what, OfAHook(named, path)), (what, Reported(Mapper(Of(query, "Town", "TownDto") + hook))));
        }

        [Fact]
        public void A_factory_of_an_object_inside_is_refused()
        {
            foreach (var (what, query, path) in Places)
                Assert.Equal((what, OfAFactory(path)), (what, Reported(Mapper(Of(query, "Town", "TownDto") + Make, Factory))));
        }

        /// <summary>
        ///     What a map hands to a method: a query for the two types is the way out, and what it gives is what the query gave before. Declared for
        ///     types that need not be there, it holds as well.
        /// </summary>
        [Theory]
        [InlineData("by hand", "Town", "TownDto", Hand, "", "'Hand(Town)' converts a 'Town' to a 'TownDto'", "new Town()", "TownDto 7", "TownDto 107")]
        [InlineData("by hand, for any object", "Town", "TownDto", "private static TownDto Hand(object any) => new() { Number = 107 }; ", "", "'Hand(object)' converts a 'Town' to a 'TownDto'", "new Town()", "TownDto 7", "TownDto 107")]
        [InlineData("by hand, a narrower one", "Town", "TownDto", "private static CityDto Hand(Town town) => new() { Number = 107 }; ", "", "'Hand(Town)' converts a 'Town' to a 'TownDto'", "new Town()", "TownDto 7", "CityDto 107")]
        [InlineData("a dispatch", "Town", "TownDto", Dispatch, "", "'Any(Town)' maps a 'Town' to a 'TownDto' by the type that it has at run time ([MapDerivedType])", "new City()", "TownDto 7", "CityDto 7")]
        [InlineData("by hand, of a struct", "Spot", "SpotDto", "private static SpotDto Hand(Spot spot) => new() { Number = 107 }; ", "", "'Hand(Spot)' converts a 'Spot' to a 'SpotDto'", "new Spot { Number = 7 }", "SpotDto 7", "SpotDto 107")]
        [InlineData("by hand, an enum", "Hue", "Tint", "private static Tint Hand(Hue hue) => Tint.Blue; ", ByValue, "'Hand(Hue)' converts a 'Hue' to a 'Tint'", "Hue.Red", "Red", "Blue")]
        [InlineData("by hand, an enum out of a number", "int", "Tint", "private static Tint Hand(int number) => Tint.Blue; ", "", "'Hand(int)' converts an 'int' to a 'Tint'", "1", "Red", "Blue")]
        [InlineData("by hand, a number out of an enum", "Hue", "int", "private static int Hand(Hue hue) => 5; ", "", "'Hand(Hue)' converts a 'Hue' to an 'int'", "Hue.Red", "1", "5")]
        public void What_a_map_hands_to_a_method_is_refused(string what, string from, string to, string method, string options, string named, string value, string byTheQuery, string byTheMap)
        {
            var own = $"private partial IQueryable<{to}> Own(IQueryable<{from}> source); ";
            foreach (var (where, query, path) in Places)
            {
                var report = Reported(Mapper(Of(query, from, to) + method, "", options));
                Assert.Equal((what, where, OfAMethod(named, path, from, to)), (what, where, report));

                // As the report writes it, but for the name.
                Assert.Contains($"declare '{own.TrimEnd().TrimEnd(';').Replace("Own", "<Name>", StringComparison.Ordinal)}',", report, StringComparison.Ordinal);
                Assert.Equal((what, where, ""), (what, where, Reported(Mapper(Of(query, from, to) + method + own, "", options))));
            }

            // What need not be there is held to the same, by one query for what is there.
            var optional = Of(Places[0].Query, from + "?", to + "?");
            Assert.Equal((what, OfAMethod(named, "Item", from, to)), (what, Reported(Mapper(optional + method, "", options))));
            Assert.Equal((what, ""), (what, Reported(Mapper(optional + method + own, "", options))));
            Assert.Equal((what, ""), (what, Reported(Mapper(optional + method + $"public partial IQueryable<{to}?> Own(IQueryable<{from}?> rows); ", "", options))));

            var maps = Of(Places[0].Query, from, to) + method + own + $"public partial ClubDto<{to}> Map(Club<{from}> club); ";
            Assert.Equal((what, byTheQuery + "|" + byTheMap), (what, Result(Mapper(maps, "", options), $"new Club<{from}> {{ Item = {value} }}")));
        }

        /// <summary>
        ///     One that takes the null as well says what becomes of it, so it is asked before what the value inside is made of. So is one that takes
        ///     nothing at all as well as any object, where the value has a map: that map cannot take the null.
        /// </summary>
        [Theory]
        [InlineData("Spot", "SpotDto", "'Hand(Spot?)'", "private static SpotDto? Hand(Spot? spot) => null; ", "")]
        [InlineData("Hue", "Tint", "'Hand(Hue?)'", "private static Tint? Hand(Hue? hue) => null; ", ByValue)]
        [InlineData("Spot", "SpotDto", "'Hand(object)'", "public partial SpotDto Map(Spot spot); private static SpotDto Hand(object? any) => new(); ", "")]
        [InlineData("Hue", "Tint", "'Hand(object)'", "public partial Tint Map(Hue hue); private static Tint Hand(object? any) => default; ", ByValue)]
        [InlineData("int", "Tint", "'Hand(long?)'", "public partial Tint Map(int number); private static Tint? Hand(long? number) => null; ", "")]
        public void One_that_takes_what_need_not_be_there_is_refused(string from, string to, string named, string method, string options)
        {
            var query = Of(Places[0].Query, from + "?", to + "?");

            Assert.Equal(OfAMethod($"{named} converts {(from == "int" ? "an" : "a")} '{from}?' to a '{to}?'", "Item", from, to), Reported(Mapper(query + method, "", options)));
            Assert.Equal("", Reported(Mapper(query + method + $"public partial IQueryable<{to}> Own(IQueryable<{from}> rows); ", "", options)));

            // It is not asked for one that is always there.
            Assert.Equal("", Reported(Mapper(Of(Places[0].Query, from, to) + method, "", options)));
        }

        /// <summary>
        ///     What a method gives need not be there, as in the member (round 37, V-08): the query made what is there without a word. A query for the types is
        ///     followed.
        /// </summary>
        [Theory]
        [InlineData("Hue", "Tint", "Tint? Hand(Hue hue) => null; ", ByValue)]
        [InlineData("int", "Tint", "Tint? Hand(int number) => null; ", "")]
        [InlineData("Spot", "SpotDto", "SpotDto? Hand(Spot spot) => null; ", "")]
        [InlineData("Town", "SpotDto", "SpotDto? Hand(Town town) => null; ", "")]
        public void One_that_gives_what_need_not_be_there_is_refused(string from, string to, string method, string options)
        {
            var named = $"'Hand({from})' converts {(from == "int" ? "an" : "a")} '{from}' to a '{to}?'";
            foreach (var (where, query, path) in Places)
            foreach (var source in new[] { from, from + "?" })
            {
                var members = Of(query, source, to + "?") + "private static " + method;
                Assert.Equal((where, source, OfAMethod(source == "Town?" ? named : named.Replace($" '{from}' ", $" '{source}' ", StringComparison.Ordinal), path, from, to)), (where, source, Reported(Mapper(members, "", options))));
                Assert.Equal((where, source, ""), (where, source, Reported(Mapper(members + $"public partial IQueryable<{to}> Own(IQueryable<{from}> rows); ", "", options))));
            }
        }

        // ── The query's own objects ─────────────────────────────────────────────────────────────────────────

        /// <summary>What it makes of a row is said by what stands on it, so a method for the two types is another way to make one. A hook and a factory are the pair's.</summary>
        [Theory]
        [InlineData("Town", "TownDto")]
        [InlineData("Town?", "TownDto?")]
        public void A_row_is_refused_for_what_belongs_to_its_types(string from, string to)
        {
            var query = $"public partial IQueryable<{to}> One(IQueryable<{from}> rows); ";

            Assert.Equal(OfAHook("[AfterMap] method 'Fill(Town, TownDto)'", "One"), Reported(Mapper(query + After)));
            Assert.Equal(OfAHook("[BeforeMap] method 'Look(Town)'", "One"), Reported(Mapper(query + Before)));
            Assert.Equal(OfAFactory("One"), Reported(Mapper(query + Make, Factory)));
            Assert.Equal("", Reported(Mapper(query + Hand)));
            Assert.Equal("", Reported(Mapper(query + Dispatch)));
        }

        /// <summary>A query that is refused for the factory answers for no member it did not come to, and is all of the mapper that is missing.</summary>
        [Fact]
        public void A_factory_is_all_that_is_said_of_its_query()
        {
            const string types = "public class Lacking { public Lacking(string missing) { } public int Number { get; set; } } ";
            const string query = "public partial IQueryable<Lacking> One(IQueryable<Town> rows); private static Lacking Make(Town town) => new(\"\"); ";
            var both = Mapper(query, "[GenerateMap<Town, Lacking>] [MapConstructor<Town, Lacking>(nameof(Make))]", "(RequiredMapping = RequiredMappingStrategy.Both)") + types;

            Assert.Equal("DWARF028 Error: Projection member 'One' cannot be translated to SQL: 'Make' constructs every 'Lacking' that a 'Town' becomes ([MapConstructor]), " +
                         "and a query can call no method; keep the factory and the query in two mappers, or map at runtime.", Reported(both, DiagnosticSeverity.Info));

            var ids = GeneratorTestHarness.Run(both, NullableContextOptions.Enable).Diagnostics.Select(d => d.Id).ToList();
            Assert.Contains("DWARF096", ids);
            Assert.DoesNotContain("DWARF078", ids);
        }

        /// <summary>Of two, the one that is named makes the objects of these types.</summary>
        [Fact]
        public void The_factory_that_is_named_is_the_one_for_the_types()
        {
            const string two = "[GenerateMap<Spot, SpotDto>] [MapConstructor<Spot, SpotDto>(nameof(Other))] " + Factory;
            const string factories = "private static SpotDto Other(Spot spot) => new(); " + Make;

            Assert.Equal(OfAFactory("Item"), Reported(Mapper(Of(Places[0].Query, "Town", "TownDto") + factories, two)));
            Assert.Equal(OfAFactory("One"), Reported(Mapper("public partial IQueryable<TownDto> One(IQueryable<Town> rows); " + factories, two)));
        }

        /// <summary>What a method makes is all its doing: no member of it is asked for, until a query says that it makes one itself.</summary>
        [Fact]
        public void No_member_is_asked_for_in_what_a_method_makes()
        {
            const string types = "public class Wide { public int Number { get; set; } public int More { get; set; } } ";
            const string own = "private partial IQueryable<Wide> Own(IQueryable<Town> source); ";
            var query = Of(Places[0].Query, "Town", "Wide") + "private static Wide Hand(Town town) => new(); ";

            Assert.Equal(OfAMethod("'Hand(Town)' converts a 'Town' to a 'Wide'", "Item", "Town", "Wide"), Reported(Mapper(query) + types));
            Assert.Contains("Destination member 'More' has no matching source member", Reported(Mapper(query + own) + types), StringComparison.Ordinal);
            Assert.Equal("", Reported(Mapper(query + "[MapIgnore(\"More\")] " + own) + types));
        }

        /// <summary>No map runs a hook for a row that is no object of members: there is none for the whole of a list, nor for a number.</summary>
        [Theory]
        [InlineData("int", "long")]
        [InlineData("Hue", "int")]
        [InlineData("List<int>", "List<long>")]
        [InlineData("string", "string?")]
        public void A_hook_for_any_object_is_nothing_to_a_row_that_is_none(string from, string to)
        {
            var query = $"public partial IQueryable<{to}> One(IQueryable<{from}> rows); ";

            Assert.Equal("", Reported(Mapper(query + "[BeforeMap] private static void Look(object any) { } [AfterMap] private static void Stamp(object any, object made) { } ")));
        }

        // ── Said once ───────────────────────────────────────────────────────────────────────────────────

        [Fact]
        public void Each_is_said_once_for_a_query()
        {
            const string twins = "public partial IQueryable<TwinDto> One(IQueryable<Twin> rows); ";

            Assert.Equal(OfAHook("[AfterMap] method 'Fill(Town, TownDto)'", "One"), Reported(Mapper(twins + After)));
            Assert.Equal(OfAFactory("One"), Reported(Mapper(twins + Make, Factory)));
            Assert.Equal(OfAMethod("'Hand(Town)' converts a 'Town' to a 'TownDto'", "One", "Town", "TownDto"), Reported(Mapper(twins + Hand)));

            // One that takes any object is about the row before it is about an object inside.
            Assert.Equal("DWARF028 Error: Projection member 'One' cannot be translated to SQL: [AfterMap] method 'Stamp(object)' runs where a 'Twin' becomes a 'TwinDto', " +
                         "and a query can call no method; keep the hook and the query in two mappers, or map at runtime.",
                Reported(Mapper(twins + "[AfterMap] private static void Stamp(object made) { } ")));

            // Two hooks are two things to do.
            Assert.Equal(OfAHook("[AfterMap] method 'Fill(Town, TownDto)'", "One") + "\n" + OfAHook("[BeforeMap] method 'Look(Town)'", "One"), Reported(Mapper(twins + After + Before)));
        }

        /// <summary>A second query is refused for itself.</summary>
        [Fact]
        public void Each_query_is_told_for_itself()
        {
            var two = Of(Places[0].Query, "Town", "TownDto") + "public partial IQueryable<TownDto> Two(IQueryable<Town> rows); ";

            Assert.Equal(OfAHook("[AfterMap] method 'Fill(Town, TownDto)'", "Item") + "\n" + OfAHook("[AfterMap] method 'Fill(Town, TownDto)'", "Two"), Reported(Mapper(two + After)));
        }

        // ── Which method it is ──────────────────────────────────────────────────────────────────────────

        /// <summary>
        ///     A method for a base type is what a map calls where there is none for the types themselves, and a query for the base type is what a query
        ///     goes by. One for exactly the types goes before that.
        /// </summary>
        [Theory]
        [InlineData("by hand", Hand, "'Hand(Town)' converts a 'City' to a 'TownDto'")]
        [InlineData("a dispatch", Dispatch, "'Any(Town)' maps a 'City' to a 'TownDto' by the type that it has at run time ([MapDerivedType])")]
        [InlineData("two that fit alike", "private static TownDto Hand(object any) => new(); private static TownDto Other(Town town) => new(); ", "'Hand(object)' converts a 'City' to a 'TownDto'")]
        public void One_for_a_base_type_is_refused_where_no_query_takes_the_object(string what, string methods, string named)
        {
            var query = Of(Places[0].Query, "City", "TownDto");

            Assert.Equal((what, OfAMethod(named, "Item", "City", "TownDto")), (what, Reported(Mapper(query + methods))));
            Assert.Equal((what, ""), (what, Reported(Mapper(query + methods + "public partial IQueryable<TownDto> Cities(IQueryable<City> rows); "))));
            Assert.Equal((what, ""), (what, Reported(Mapper(query + methods + "public partial IQueryable<TownDto> Towns(IQueryable<Town> rows); "))));

            const string exact = "private static TownDto Exact(City city) => new(); ";
            foreach (var ofTheBase in new[] { "", "public partial IQueryable<TownDto> Towns(IQueryable<Town> rows); ", "public partial TownDto Map(Town town); " })
                Assert.Equal((what, ofTheBase, OfAMethod("'Exact(City)' converts a 'City' to a 'TownDto'", "Item", "City", "TownDto")), (what, ofTheBase, Reported(Mapper(query + methods + exact + ofTheBase))));
        }

        /// <summary>Two methods for exactly the types are no choice for a map (DWARF013), and none for a query.</summary>
        [Fact]
        public void Two_for_the_types_are_refused_as_one_is()
        {
            Assert.Equal(OfAMethod("'Hand(Town)' converts a 'Town' to a 'TownDto'", "Item", "Town", "TownDto"),
                Reported(Mapper(Of(Places[0].Query, "Town", "TownDto") + Hand + "private static TownDto Other(Town town) => new(); ")));
        }

        /// <summary>
        ///     What a map does not call either is nothing to a query. Beside a method that fits no better there is no choice for a map (DWARF013), and for a
        ///     query but one: what the map says can be written out.
        /// </summary>
        [Theory]
        [InlineData("a method beside the map of the types", "Town", "TownDto", "public partial TownDto Map(Town town); private static TownDto Hand(object any) => new(); ", "")]
        [InlineData("a method for the types beside their map", "Town", "TownDto", Hand + "public partial TownDto Map(Town town); ", "")]
        [InlineData("a dispatch beside the map of the types", "Town", "TownDto", Dispatch + "public partial TownDto Map(Town town); ", "")]
        [InlineData("a method that fits as the map of a base type does", "City", "TownDto", "private static TownDto Hand(object any) => new(); public partial TownDto Map(Town town); ", "")]
        [InlineData("a dispatch that fits as the map of a base type does", "City", "TownDto", Dispatch + "public partial TownDto Map(Town town); ", "")]
        [InlineData("a method for any object beside the map of what may be missing", "Spot?", "SpotDto?", "public partial SpotDto Map(Spot spot); private static SpotDto Hand(object any) => new(); ", "")]
        [InlineData("a method for a wider number, where none is needed", "int?", "long?", "private static long? Hand(long? number) => null; ", "")]
        [InlineData("a method that a member names", "Town", "TownDto", "[MapProperty(\"Item\", \"Item\", Use = nameof(Hand))] public partial ClubDto<TownDto> Map(Club<Town> club); " + Hand, "")]
        [InlineData("a method for other types", "Town", "TownDto", "private static CityDto Hand(City city) => new(); private static int Number(Town town) => 1; ", "")]
        [InlineData("a hook for other types", "Town", "TownDto", "[AfterMap] private static void Fill(Town town, CityDto made) { } [BeforeMap] private static void Look(City city) { } ", "")]
        [InlineData("what is handed on as it is", "Town", "Town", "private static Town Hand(Town town) => new(); [AfterMap] private static void Fill(Town town, Town made) { } ", "")]
        [InlineData("a text", "string", "string", "private static string Hand(string text) => \"\"; ", "")]
        [InlineData("a wider number", "int", "long", "private static long Hand(int number) => 0; ", "")]
        [InlineData("a list as a whole", "List<Town>", "List<TownDto>", "private static List<TownDto> Hand(List<Town> towns) => new(); ", "")]
        [InlineData("a map of the types", "Town", "TownDto", "public partial TownDto Map(Town town); ", "")]
        [InlineData("a generated map of the types", "Town", "TownDto", "", "[GenerateMap<Town, TownDto>]")]
        public void What_a_map_does_not_call_is_not_refused(string what, string from, string to, string members, string onClass)
        {
            Assert.Equal((what, ""), (what, Reported(Mapper(Of(Places[0].Query, from, to) + members, onClass))));
        }

        [Theory]
        [InlineData(After, "")]
        [InlineData(Make, Factory)]
        [InlineData(Hand, "")]
        [InlineData(Dispatch, "")]
        public void Nothing_is_said_of_a_member_that_is_left_out(string members, string onClass)
        {
            Assert.Equal("", Reported(Mapper("[MapIgnore(\"Item\")] " + Of(Places[0].Query, "Town", "TownDto") + members, onClass)));
        }

        /// <summary>A pair that no query can make keeps its own words: the query that is the way out for others would be refused as this one is.</summary>
        [Theory]
        [InlineData("Hue", "Tint", "enum by-name mapping is not translatable in projection; use EnumStrategy.ByValue or map at runtime")]
        [InlineData("Hue?", "Tint?", "enum by-name mapping is not translatable in projection; use EnumStrategy.ByValue or map at runtime")]
        [InlineData("Hue", "string", "enum by-name mapping is not translatable in projection; use EnumStrategy.ByValue or map at runtime")]
        [InlineData("string", "Hue", "enum by-name mapping is not translatable in projection; use EnumStrategy.ByValue or map at runtime")]
        [InlineData("Spot?", "SpotDto", "a nullable source mapped to a target that cannot hold null needs a null decision, and NullStrategy is not translatable in projection; make the target nullable, or map this member at runtime")]
        [InlineData("long", "int", "narrowing numeric conversion is not SQL-translatable (would need CreateChecked); map at runtime or use a widening target type")]
        [InlineData("string", "int", "string parse/format is not translatable in projection (IParsable/IFormattable); map at runtime")]
        public void What_no_query_can_make_keeps_its_own_words(string from, string to, string why)
        {
            Assert.Equal($"DWARF028 Error: Projection member 'Item' cannot be translated to SQL: {why}.", Reported(Mapper(Of(Places[0].Query, from, to) + $"private static {to} Hand({from} value) => default; ")));
        }

        // ── A hook for a narrower type ──────────────────────────────────────────────────────────────────

        /// <summary>
        ///     An object that goes by the map or the query of its base type is made as that says. A hook for the type itself runs in no map there
        ///     (DWARF123), and in no query: it is said at the hook, once.
        /// </summary>
        [Theory]
        [InlineData("public partial TownDto Map(Town town); ")]
        [InlineData("public partial IQueryable<TownDto> Towns(IQueryable<Town> rows); ")]
        public void A_hook_for_a_narrower_type_than_is_followed_is_reported(string ofTheBase)
        {
            const string hook = "[AfterMap] private static void Fill(City city, TownDto made) { } ";
            const string both = "public class Both { public City One { get; set; } = new(); public City Two { get; set; } = new(); } ";
            const string said = "DWARF123 Warning: [AfterMap] method 'Fill(City, TownDto)' does not run where a 'City' becomes a 'TownDto' inside the query 'One': it is made there as a 'Town' is, " +
                                "and a query can call no method; map at runtime, with a map for exactly 'City' to 'TownDto', where it has to run";
            var source = Mapper(Of(Places[0].Query, "City", "TownDto") + ofTheBase + hook);

            Assert.Equal(said, Reported(source));
            Assert.Equal(said, Reported(Mapper("public partial IQueryable<ClubDto<List<TownDto>>> One(IQueryable<Club<List<City>>> rows); " + ofTheBase + hook)));
            Assert.Equal(said, Reported(Mapper("public partial IQueryable<TwinDto> One(IQueryable<Both> rows); " + ofTheBase + hook) + both));
            Assert.Equal("", Reported(Mapper(Of(Places[0].Query, "City", "TownDto") + ofTheBase + "[AfterMap] private static void Fill(Spot spot, object made) { } ")));

            var report = Assert.Single(GeneratorTestHarness.Run(source, NullableContextOptions.Enable).Diagnostics, d => d.Id == "DWARF123");
            Assert.StartsWith("Fill(City city", source[report.Location.SourceSpan.Start..], StringComparison.Ordinal);

            // One for the base type is what a map runs there.
            Assert.Equal(OfAHook("[AfterMap] method 'Fill(Town, TownDto)'", "Item"), string.Join("\n", Reported(Mapper(Of(Places[0].Query, "City", "TownDto") + ofTheBase + After)).Split('\n').Where(r => !r.Contains("'Towns'", StringComparison.Ordinal))));
        }

        // ── What the tests are written with ──────────────────────────────────────────────────────────────

        private static string Of(string query, string from, string to)
        {
            return string.Format(CultureInfo.InvariantCulture, query, from, to);
        }

        private static string Refused(string path, string why)
        {
            return $"DWARF028 Error: Projection member '{path}' cannot be translated to SQL: {why}.";
        }

        private static string OfAHook(string named, string path)
        {
            return Refused(path, $"{named} runs where a 'Town' becomes a 'TownDto', and a query can call no method; keep the hook and the query in two mappers, or map at runtime");
        }

        private static string OfAFactory(string path)
        {
            return Refused(path, "'Make' constructs every 'TownDto' that a 'Town' becomes ([MapConstructor]), and a query can call no method; keep the factory and the query in two mappers, or map at runtime");
        }

        private static string OfAMethod(string named, string path, string from, string to)
        {
            return Refused(path, $"{named}, and a query can call no method; declare 'private partial IQueryable<{to}> <Name>(IQueryable<{from}> source)', which is followed here, or map at runtime");
        }

        private static string Mapper(string members, string onClass = "", string options = "")
        {
            return Types + $"[DwarfMapper{options}] {onClass} public partial class M {{ {members} }} ";
        }

        /// <summary>What the query gives for a row and what the map gives for it.</summary>
        private static string Result(string source, string row)
        {
            return GeneratorTestHarness.RunProbe(source + $$"""
                public static class Probe
                {
                    public static string Run()
                    {
                        var row = {{row}};
                        return Show.Of(new M().One(new[] { row }.AsQueryable()).Single().Item) + "|" + Show.Of(new M().Map(row).Item);
                    }
                }
                """);
        }

        private static string Reported(string source, DiagnosticSeverity least = DiagnosticSeverity.Warning)
        {
            var reports = GeneratorTestHarness.Run(source, NullableContextOptions.Enable).Diagnostics;
            return string.Join("\n", reports.Where(d => d.Severity >= least && d.Id is not ("DWARF078" or "DWARF096" or "DWARF038"))
                                            .Select(d => $"{d.Id} {d.Severity}: {d.GetMessage(CultureInfo.InvariantCulture)}")
                                            .OrderBy(text => text, StringComparer.Ordinal));
        }
    }
}
