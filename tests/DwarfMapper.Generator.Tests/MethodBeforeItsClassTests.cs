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
    ///     <b>What a method says of a member holds over what its class says of it</b> (round 37), whichever directive each of them
    ///     says it with, and whatever kind of map the method is.
    ///     <para>
    ///         It held where both used the same directive. Of two different ones the generator made a contradiction, so that an
    ///         update that leaves alone what the class gives every map of the pair took the whole mapper with it.
    ///     </para>
    ///     <para>
    ///         An ignore of the class is the exception: a method that maps the member all the same is still refused, since nothing
    ///         else would say that the class is not followed.
    ///     </para>
    /// </summary>
    public class MethodBeforeItsClassTests
    {
        private const string Head = """
                                    using DwarfMapper;
                                    using System;
                                    using System.Collections.Generic;
                                    using System.Linq;
                                    namespace Demo;
                                    public class Item { public int Id { get; set; } = 1; public int Number { get; set; } = 5; public int Other { get; set; } = 7; }
                                    public class ItemDto { public int Id { get; set; } public int Number { get; set; } }
                                    public record ItemRecord(int Id, int Number = 0);
                                    public class H { public Item P { get; set; } = new(); }
                                    public class HDto { public Dst P { get; set; } = default!; }

                                    """;

        private const string OverH = " public partial IQueryable<HDto> Q(IQueryable<H> q);";
        private const string OfH = "new Mapper().Q(new[] { new H() }.AsQueryable()).First().P";

        /// <summary>The kinds of map: what the mapper declares, with <c>@</c> for what the method says, and how an item is mapped with it.</summary>
        private static readonly Dictionary<string, (string Declared, string Mapped)> Maps = new(StringComparer.Ordinal)
        {
            ["a map"] = ("@ public partial Dst One(Item i);", "new Mapper().One(new Item())"),
            ["a map with a further parameter"] = ("@ public partial Dst One(Item i, int id);", "new Mapper().One(new Item(), 3)"),
            ["an update"] = ("@ public partial void Put(Item i, Dst into);", "{ var into = new Dst(); new Mapper().Put(new Item(), into); return into; }"),
            ["an update that returns"] = ("@ public partial Dst Put(Item i, Dst into);", "new Mapper().Put(new Item(), new Dst())"),
            [AQuery] = ("@ public partial IQueryable<Dst> Q(IQueryable<Item> q);", "new Mapper().Q(new[] { new Item() }.AsQueryable()).First()"),
            ["a member, by the pair's map"] = ("@ public partial Dst One(Item i); public partial HDto MapH(H h);", "new Mapper().MapH(new H()).P"),
            [AQuery + ", by the pair's map"] = ("@ public partial Dst One(Item i);" + OverH, OfH),
            [AQuery + ", by the pair's query"] = ("@ public partial IQueryable<Dst> One(IQueryable<Item> q);" + OverH, OfH),
        };

        private const string AQuery = "a query";

        private static readonly string[] OnTheClass =
        [
            "[MapProperty<Item, Dst>(\"Other\", \"Number\")]",
            "[MapProperty<Item, Dst>(\"Other\", \"Number\", When = \"Never\")]",
            "[MapProperty<Item, Dst>(\"Number\", \"Number\", Use = \"Twice\")]",
            "[MapValue<Dst>(\"Number\", 3)]",
        ];

        private const string Ignored = "[MapIgnore(\"Number\")]";
        private const string Given = "[MapValue(\"Number\", 4)]";
        private const string Named = "[MapProperty(\"Id\", \"Number\")]";

        /// <summary>What the methods say, and what <c>Number</c> holds by it.</summary>
        private static readonly (string Directive, int Number)[] OnTheMethod = [(Ignored, 0), (Given, 4), (Named, 1)];

        public static TheoryData<string, string> Rows()
        {
            var rows = new TheoryData<string, string>();
            foreach (var map in Maps.Keys)
            {
                rows.Add(map, "ItemDto");
                if (!map.StartsWith("an update", StringComparison.Ordinal))
                {
                    rows.Add(map, "ItemRecord");
                }
            }

            return rows;
        }

        [Theory]
        [MemberData(nameof(Rows))]
        public void What_a_method_says_of_a_member_holds(string map, string destination)
        {
            ArgumentNullException.ThrowIfNull(map);
            var (declared, mapped) = Maps[map];
            var forms = (
                from onClass in OnTheClass
                from onMethod in OnTheMethod
                // A constructor's parameter takes no value, and a query cannot leave its argument out.
                where destination != "ItemRecord" || (onMethod.Directive != Given && (onMethod.Directive != Ignored || !map.StartsWith(AQuery, StringComparison.Ordinal)))
                select (Name: (onClass + " " + onMethod.Directive).Replace("Dst", destination, StringComparison.Ordinal).Replace("\"", "'", StringComparison.Ordinal), onClass, onMethod.Directive, onMethod.Number)).ToArray();

            var source = Head + string.Concat(forms.Select((form, i) =>
                             $"[DwarfMapper] {form.onClass} public partial class M{Text(i)} {{ {declared.Replace("@", form.Directive, StringComparison.Ordinal)} " +
                             "private static bool Never(Item i) => false; private static int Twice(int n) => 2 * n; }\n")) +
                         "public static class Probe { static string Read(Func<Dst> map) => map().Number.ToString(); public static string Run() => string.Join(\"\\n\", " +
                         string.Join(", ", forms.Select((form, i) => $"\"{form.Name}: \" + Read(() => {mapped.Replace("Mapper", "M" + Text(i), StringComparison.Ordinal)})")) + "); }";

            Assert.Equal(string.Join("\n", forms.Select(form => $"{form.Name}: {Text(form.Number)}")),
                Run(source.Replace("Dst", destination, StringComparison.Ordinal)));
        }

        /// <summary>What a method says is about its own map. The others of the pair go by the class.</summary>
        [Fact]
        public void The_other_maps_of_the_pair_go_by_the_class()
        {
            Assert.Equal("7 9 7 4", Run(Head.Replace("Dst", "ItemDto", StringComparison.Ordinal) + """
                [DwarfMapper] [MapProperty<Item, ItemDto>("Other", "Number")] public partial class M
                {
                    public partial ItemDto One(Item i);
                    [MapIgnore("Number")] public partial void Put(Item i, ItemDto into);
                    public partial void Full(Item i, ItemDto into);
                    [MapValue("Number", 4)] public partial IQueryable<ItemDto> Q(IQueryable<Item> q);
                }
                public static class Probe
                {
                    static int Into(Action<ItemDto> map) { var into = new ItemDto { Number = 9 }; map(into); return into.Number; }
                    public static string Run() => new M().One(new Item()).Number + " " + Into(d => new M().Put(new Item(), d)) + " " + Into(d => new M().Full(new Item(), d)) + " " +
                                                  new M().Q(new[] { new Item() }.AsQueryable()).First().Number;
                }
                """));
        }

        /// <summary>An ignore of the class is not overridden, by any map, and which of the two has to go is for the caller to say.</summary>
        [Theory]
        [InlineData("public partial ItemDto One(Item i);")]
        [InlineData("public partial void Put(Item i, ItemDto into);")]
        [InlineData("public partial IQueryable<ItemDto> Q(IQueryable<Item> q);")]
        public void An_ignore_of_the_class_is_not_overridden(string map)
        {
            foreach (var ignored in new[] { "[MapIgnore<ItemDto>(\"Number\")]", "[MapIgnore(\"Number\")]" })
            {
                Assert.Equal(["DWARF012: Destination member 'Number' is both ignored via [MapIgnore] and mapped via [MapProperty]; remove one"], Refused(ignored, Named + map));
                Assert.Equal(["DWARF042: [MapValue] target 'Number' is also [MapIgnore]d"], Refused(ignored, Given + map));
            }
        }

        private const string Places = """
                                      using DwarfMapper;
                                      using System;
                                      using System.Linq;
                                      namespace Demo;
                                      public class Place
                                      {
                                          public string City { get; set; } = "-"; public string Zip { get; set; } = "-";
                                          public static implicit operator Place(int letter) => new() { City = "c", Zip = "z" };
                                      }
                                      public class PlaceDto { public string City { get; set; } = "-"; public string Zip { get; set; } = "-"; }
                                      public class From { public string Town { get; set; } = "town"; public string Other { get; set; } = "other"; public int Letter { get; set; } public Place Home { get; set; } = new() { City = "c", Zip = "z" }; }
                                      public class To { public Place Address { get; set; } = new() { City = "tc", Zip = "tz" }; }
                                      public class Two { public Place Address { get; set; } = new(); public Place Address2 { get; set; } = new(); }
                                      public class Dto { public PlaceDto Address { get; set; } = new() { City = "tc", Zip = "tz" }; }

                                      """;

        private const string Create = "public partial To Map(From f);";
        private const string Update = "public partial void Put(From f, To into);";
        private const string Project = "public partial IQueryable<To> Q(IQueryable<From> q);";

        /// <summary>
        ///     To speak of an object is to speak of what a path leads to inside it, and to speak of one thing inside is not to speak of
        ///     another.
        /// </summary>
        [Theory]
        [InlineData("Address.City", "[MapProperty(\"Home\", \"Address\")]", Create, "c,z")]
        [InlineData("Address.City", "[MapProperty(\"Home\", \"Address\")]", Update, "c,z")]
        [InlineData("Address.City", "[MapProperty(\"Home\", \"Address\")]", Project, "c,z")]
        [InlineData("Address.City", "[MapIgnore(\"Address\")]", Create, "tc,tz")]
        [InlineData("Address.City", "[MapIgnore(\"Address\")]", Update, "tc,tz")]
        [InlineData("Address.City", "[MapIgnore(\"Address\")]", Project, "tc,tz")]
        [InlineData("Address.City", "[MapValue(\"Address\", Use = nameof(Made))]", Create, "mc,mz")]
        [InlineData("Address.City", "[MapValue(\"Address\", Use = nameof(Made))]", Update, "mc,mz")]
        [InlineData("Address.City", "[MapProperty(\"Town\", \"Address.City\")]", Create, "town,tz")]
        [InlineData("Address.City", "[MapProperty(\"Town\", \"Address.City\")]", Update, "town,tz")]
        [InlineData("Address.Zip", "[MapProperty(\"Town\", \"Address.City\")]", Create, "town,other")]
        [InlineData("Address.Zip", "[MapProperty(\"Town\", \"Address.City\")]", Update, "town,other")]
        public void A_path_goes_with_the_object_it_leads_into(string path, string onMethod, string map, string expected)
        {
            ArgumentNullException.ThrowIfNull(map);
            Assert.Equal(expected, Run(Places + $$"""
                [DwarfMapper] [MapProperty<From, To>("Other", "{{path}}")] public partial class M { {{onMethod}} {{map}} private static Place Made() => new() { City = "mc", Zip = "mz" }; }
                """ + Reading("To", map)));
        }

        /// <summary>
        ///     Where a member gets the source's own object, a path into the member would write into the source. In one of the two orders that was
        ///     refused, and in the other it was done.
        /// </summary>
        /// <remarks>What each of the two says is its own: behind the whole a path is refused whatever the whole is, and there another converter is no way out.</remarks>
        [Theory]
        [InlineData("", "[MapProperty(\"Home\", \"Address\")] [MapProperty(\"Town\", \"Address.City\")]", Create)]
        [InlineData("", "[MapProperty(\"Town\", \"Address.City\")] [MapProperty(\"Home\", \"Address\")]", Create)]
        [InlineData("", "[MapProperty(\"Town\", \"Address.City\")] [MapProperty(\"Home\", \"Address\")]", Update)]
        [InlineData("[MapProperty<From, To>(\"Home\", \"Address\")]", "[MapProperty(\"Town\", \"Address.City\")]", Create)]
        [InlineData("[MapProperty<From, To>(\"Home\", \"Address\")]", "[MapProperty(\"Town\", \"Address.City\")]", Update)]
        [InlineData("[MapProperty<From, To>(\"Town\", \"Address.City\")] [MapProperty<From, To>(\"Home\", \"Address\")] [GenerateMap<From, To>]", "", "")]
        public void A_path_into_an_object_of_the_source_is_refused(string onClass, string onMethod, string map)
        {
            ArgumentNullException.ThrowIfNull(onMethod);
            Assert.Equal([
                    onMethod.StartsWith("[MapProperty(\"Home", StringComparison.Ordinal)
                        ? "DWARF046: unflatten target 'Address.City' conflicts with a direct mapping of intermediate 'Address'"
                        : "DWARF046: unflatten target 'Address.City' would write into the source, whose own object is assigned to 'Address'; " +
                          "keep one of the two, or give 'Address' an object of its own with a converter (Use)"
                ],
                Errors(Places + $"[DwarfMapper] {onClass} public partial class M {{ {onMethod} {map} }}"));
        }

        /// <summary>Each path into the member is named, and none that leads elsewhere.</summary>
        [Fact]
        public void Every_path_into_an_object_of_the_source_is_named()
        {
            var refused = Errors(Places + """
                [DwarfMapper] public partial class M
                {
                    [MapProperty("Town", "Address2.City")] [MapProperty("Town", "Address.City")] [MapProperty("Other", "Address.Zip")] [MapProperty("Home", "Address")] public partial Two Map(From f);
                }
                """);
            Assert.Equal(["DWARF046: unflatten target 'Address.City' would", "DWARF046: unflatten target 'Address.Zip' would"], refused.Select(error => error[..error.IndexOf(" write", StringComparison.Ordinal)]));
        }

        /// <summary>An object made for the member can be written into, whether a map, a converter or an operator makes it: it is the map's own.</summary>
        [Theory]
        [InlineData("", "[MapProperty(\"Town\", \"Address.City\")] [MapProperty(\"Home\", \"Address\")]", "public partial Dto Map(From f);")]
        [InlineData("", "[MapProperty(\"Town\", \"Address.City\")] [MapProperty(\"Home\", \"Address\")]", "public partial void Put(From f, Dto into);")]
        [InlineData("[MapProperty<From, Dto>(\"Home\", \"Address\")]", "[MapProperty(\"Town\", \"Address.City\")]", "public partial Dto Map(From f);")]
        [InlineData("[MapProperty<From, Dto>(\"Home\", \"Address\")]", "[MapProperty(\"Town\", \"Address.City\")]", "public partial void Put(From f, Dto into);")]
        [InlineData("", "[MapProperty(\"Town\", \"Address.City\")] [MapProperty(\"Home\", \"Address\", Use = nameof(Copied))]", Create)]
        [InlineData("[MapProperty<From, To>(\"Home\", \"Address\", Use = \"Copied\")]", "[MapProperty(\"Town\", \"Address.City\")]", Update)]
        [InlineData("", "[MapProperty(\"Town\", \"Address.City\")] [MapProperty(\"Letter\", \"Address\")]", Create)]
        [InlineData("[MapProperty<From, To>(\"Letter\", \"Address\")]", "[MapProperty(\"Town\", \"Address.City\")]", Update)]
        public void A_path_into_an_object_made_for_the_member_is_followed(string onClass, string onMethod, string map)
        {
            ArgumentNullException.ThrowIfNull(map);
            Assert.Equal("town,z", Run(Places + $"[DwarfMapper] {onClass} public partial class M {{ {onMethod} {map} private static Place Copied(Place p) => new() {{ City = p.City, Zip = p.Zip }}; }}\n" +
                                       Reading(map.Contains("Dto", StringComparison.Ordinal) ? "Dto" : "To", map)));
        }

        /// <summary>
        ///     Inside a query the pair's map is asked after the pair's query, and what it inherits is part of that: the query has the member by
        ///     its name, and says nothing of it.
        /// </summary>
        [Fact]
        public void An_inherited_rename_holds_inside_a_query_where_the_pair_has_one_as_well()
        {
            Assert.Equal("7,0 -5,0", Run("""
                using DwarfMapper;
                using System.Linq;
                namespace Demo;
                public class Way { public int A { get; set; } = -1; public int Other { get; set; } }
                public class Turned { public int B { get; set; } = -5; public int A { get; set; } = 7; public int Other { get; set; } = 6; }
                public class H { public Turned P { get; set; } = new(); }
                public class HDto { public Way P { get; set; } = new(); }
                [DwarfMapper] public partial class M
                {
                    [ReverseMap] [MapProperty("A", "B")] public partial Turned Map(Way w);
                    public partial Way Back(Turned t);
                    [MapIgnore("Other")] public partial IQueryable<Way> Q(IQueryable<Turned> q);
                    public partial IQueryable<HDto> QH(IQueryable<H> q);
                }
                public static class Probe
                {
                    static string Text(Way w) => w.A + "," + w.Other;
                    public static string Run() => Text(new M().Q(new[] { new Turned() }.AsQueryable()).First()) + " " + Text(new M().QH(new[] { new H() }.AsQueryable()).First().P);
                }
                """));
        }

        /// <summary>
        ///     A rename that a <c>[ReverseMap]</c> brings is for a member that nothing speaks of. What the class says of the member goes before
        ///     it, whole: the rename took the place of the class's directive, and its guard and its substitute went with that.
        /// </summary>
        [Theory]
        [InlineData("", "", "-5")]
        [InlineData("[MapProperty<Turned, Way>(\"B\", \"A\", When = nameof(Positive))]", "", "-1")]
        [InlineData("[MapProperty<Turned, Way>(\"B\", \"A\", Use = nameof(Negated))]", "", "5")]
        [InlineData("[MapProperty<Turned, Way>(\"C\", \"A\")]", "", "6")]
        [InlineData("[MapValue<Way>(\"A\", 9)]", "", "9")]
        [InlineData("[MapIgnore<Way>(\"A\")]", "", "-1")]
        [InlineData("[MapIgnore(\"A\")]", "", "-1")]
        [InlineData("", "[MapIgnore(\"A\")]", "-1")]
        [InlineData("", "[MapValue(\"A\", 8)]", "8")]
        [InlineData("[MapProperty<Turned, Way>(\"B\", \"A\", When = nameof(Positive))]", "[MapProperty(\"C\", \"A\")]", "6")]
        [InlineData("[MapProperty<Turned, Way>(\"B\", \"A\", When = nameof(Positive))]", "[MapProperty(\"B\", \"A\")]", "-5")]
        public void An_inherited_rename_is_for_a_member_nothing_speaks_of(string onClass, string onMethod, string expected)
        {
            ArgumentNullException.ThrowIfNull(onClass);
            // The pair's own map, and where another map meets the pair as a member.
            Assert.Equal(expected + " " + expected, Run($$"""
                using DwarfMapper;
                namespace Demo;
                public class Way { public int A { get; set; } = -1; }
                public class Turned { public int B { get; set; } = -5; public int C { get; set; } = 6; }
                public class H { public Turned P { get; set; } = new(); }
                public class HDto { public Way P { get; set; } = new(); }
                [DwarfMapper] {{onClass.Replace("nameof(", "nameof(M.", StringComparison.Ordinal)}} public partial class M
                {
                    [ReverseMap] [MapProperty("A", "B")] [MapIgnore("C")] public partial Turned Map(Way w);
                    {{onMethod}} public partial Way Back(Turned t);
                    public partial HDto MapH(H h);
                    internal static bool Positive(Turned t) => t.B > 0;
                    internal static int Negated(int n) => -n;
                }
                public static class Probe { public static string Run() => new M().Back(new Turned()).A + " " + new M().MapH(new H()).P.A; }
                """));
        }

        /// <summary>A name is that of a member, or of the constructor's parameter that sets it: two names, and one member.</summary>
        [Theory]
        [InlineData("id", "Id", "public partial Dst Map(Src s);", "6")]
        [InlineData("Id", "id", "public partial Dst Map(Src s);", "6")]
        [InlineData("id", "Id", "public partial IQueryable<Dst> Q(IQueryable<Src> q);", "6")]
        [InlineData("Id", "id", "public partial IQueryable<Dst> Q(IQueryable<Src> q);", "6")]
        [InlineData("id", "Id", "public partial void Put(Src s, Dst into);", "6")]
        public void A_member_can_be_named_by_the_parameter_that_sets_it(string onClass, string onMethod, string map, string expected)
        {
            ArgumentNullException.ThrowIfNull(map);
            Assert.Equal(expected, Run($$"""
                using DwarfMapper;
                using System.Linq;
                namespace Demo;
                public class Src { public int Code { get; set; } = 5; public int Alt { get; set; } = 6; }
                public class Dst { public Dst(int id, int code) { Id = id; } public int Id { get; set; } }
                [DwarfMapper] [MapProperty<Src, Dst>("Code", "{{onClass}}")] public partial class M { [MapProperty("Alt", "{{onMethod}}")] {{map}} }
                public static class Probe { public static string Run() { var m = new M(); {{(map.Contains("Put", StringComparison.Ordinal) ? "var d = new Dst(1, 2); m.Put(new Src(), d);"
                    : map.Contains("Q(", StringComparison.Ordinal) ? "var d = m.Q(new[] { new Src() }.AsQueryable()).First();" : "var d = m.Map(new Src());")}} return d.Id.ToString(); } }
                """));
        }

        /// <summary>Names that are not for one member stay two: a parameter can set a member of another name, and two members can differ in case alone.</summary>
        [Theory]
        [InlineData("public Dst(int first, int second) { Sum = 10 * first + second; } public int Sum { get; }", "first", "second", "56")]
        [InlineData("public Dst(int first, int second) { Sum = 10 * first + second; } public int Sum { get; }", "second", "first", "65")]
        [InlineData("public Dst(int Id) { this.Id = Id; } public int id { get; set; } public int Id { get; set; } public int Sum => 10 * id + Id;", "Id", "id", "65")]
        [InlineData("public Dst(int Id) { this.Id = Id; } public int id { get; set; } public int Id { get; set; } public int Sum => 10 * id + Id;", "id", "Id", "56")]
        public void A_directive_for_another_member_is_none_for_this_one(string members, string onClass, string onMethod, string expected)
        {
            Assert.Equal(expected, Run($$"""
                using DwarfMapper;
                namespace Demo;
                public class Src { public int Code { get; set; } = 5; public int Alt { get; set; } = 6; }
                public class Dst { {{members}} }
                [DwarfMapper] [MapProperty<Src, Dst>("Code", "{{onClass}}")] public partial class M { [MapProperty("Alt", "{{onMethod}}")] public partial Dst Map(Src s); }
                public static class Probe { public static string Run() => new M().Map(new Src()).Sum.ToString(); }
                """));
        }

        /// <summary>Whatever the class says of a member by the name of the parameter that sets it, an update follows: a guard, a substitute, a value.</summary>
        [Theory]
        [InlineData("[MapProperty<Src, Dst>(\"Code\", \"id\")]", "5 5")]
        [InlineData("[MapProperty<Src, Dst>(\"Code\", \"id\", When = \"IsSmall\")]", "5 1")]
        [InlineData("[MapProperty<Src, Dst>(\"Maybe\", \"id\", NullSubstitute = 8)]", "8 9")]
        [InlineData("[MapValue<Dst>(\"id\", 3)]", "3 3")]
        [InlineData("[MapValue<Dst>(\"id\", 3)]", "3 3", "public Dst() { }")]
        public void An_update_follows_what_the_class_says_by_the_parameters_name(string onClass, string expected, string another = "")
        {
            Assert.Equal(expected, Run($$"""
                using DwarfMapper;
                namespace Demo;
                public class Src { public int Code { get; set; } = 5; public int? Maybe { get; set; } }
                public class Dst { {{another}} public Dst(int id) { Id = id; } public int Id { get; set; } }
                [DwarfMapper] {{onClass}} public partial class M { public partial void Put(Src s, Dst into); internal static bool IsSmall(Src s) => s.Maybe is null; }
                public static class Probe
                {
                    static int Into(Src s) { var into = new Dst(1); new M().Put(s, into); return into.Id; }
                    public static string Run() => Into(new Src()) + " " + Into(new Src { Maybe = 9 });
                }
                """));
        }

        /// <summary>
        ///     An update has no constructor, so there the class speaks of the member. One that it cannot write is reported with the way out,
        ///     and the way out is one.
        /// </summary>
        [Theory]
        [InlineData("get; set;", "id", "9x")]
        [InlineData("get; set;", "Id", "9x")]
        [InlineData("get;", "id", null)]
        [InlineData("get;", "Id", null)]
        [InlineData("get; init;", "id", null)]
        [InlineData("get; init;", "Id", null)]
        public void What_the_class_says_of_a_member_an_update_cannot_write(string accessors, string named, string? expected)
        {
            string Source(string onUpdate, string also = "") => $$"""
                using DwarfMapper;
                namespace Demo;
                public class Src { public int Code { get; set; } = 5; public string Name { get; set; } = "n"; {{also}} }
                public class Dst { public Dst(int id) { Id = id; } public int Id { {{accessors}} } public string Name { get; set; } = ""; }
                [DwarfMapper] [MapProperty<Src, Dst>("Code", "{{named}}")] public partial class M { public partial Dst Map(Src s); {{onUpdate}} public partial void Put(Src s, Dst into); }
                public static class Probe { public static string Run() { var m = new M(); var d = m.Map(new Src()); m.Put(new Src { Code = 9, Name = "x" }, d); return d.Id + d.Name; } }
                """;

            if (expected is not null)
            {
                Assert.Equal(expected, Run(Source("")));
            }
            else
            {
                // Once, where the source has a member of the name as well.
                foreach (var also in new[] { "", "public int Id { get; set; } = 3;" })
                {
                    Assert.Equal(["DWARF007: Destination member 'Id' is read-only; a matching source value cannot be assigned and would be lost (annotate the method with [MapIgnore(\"Id\")] if intentional)"], Errors(Source("", also)));
                }
            }

            Assert.Equal("5x", Run(Source("[MapIgnore(\"Id\")]")));
        }

        /// <summary>
        ///     What an update says itself of a member that only a constructor sets is a mistake in the directive, and so is a name that is neither
        ///     a member's nor a parameter's, whoever says it.
        /// </summary>
        [Theory]
        [InlineData("", "[MapProperty(\"Code\", \"id\")]", "get; set;", "id")]
        [InlineData("", "[MapProperty(\"Code\", \"Id\")]", "get;", "Id")]
        [InlineData("[MapProperty<Src, Dst>(\"Code\", \"ID\")]", "", "get; set;", "ID")]
        public void A_name_that_an_update_has_no_member_for_is_reported(string onClass, string onUpdate, string accessors, string named)
        {
            Assert.Contains($"DWARF008: [MapProperty] destination member '{named}' does not exist or is not writable", Errors($$"""
                using DwarfMapper;
                namespace Demo;
                public class Src { public int Code { get; set; } }
                public class Dst { public Dst(int id) { Id = id; } public int Id { {{accessors}} } }
                [DwarfMapper] {{onClass}} public partial class M { {{onUpdate}} public partial void Put(Src s, Dst into); }
                """));
        }

        private static string Reading(string destination, string map)
        {
            var made = map.Contains("Put", StringComparison.Ordinal) ? $"var t = new {destination}(); m.Put(f, t);"
                : map.Contains("Q(", StringComparison.Ordinal) ? "var t = m.Q(new[] { f }.AsQueryable()).First();" : "var t = m.Map(f);";
            return $"\npublic static class Probe {{ public static string Run() {{ var m = new M(); var f = new From(); {made} " +
                   "return t.Address.City + \",\" + t.Address.Zip + (f.Home.City == \"c\" ? \"\" : \" and the source holds \" + f.Home.City); } }";
        }

        private static string[] Refused(string onClass, string map)
        {
            return Errors(Head.Replace("Dst", "ItemDto", StringComparison.Ordinal) + $"[DwarfMapper] {onClass} public partial class M {{ {map} }}");
        }

        private static string[] Errors(string source)
        {
            return [.. GeneratorTestHarness.Run(source).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id + ": " + d.GetMessage(CultureInfo.InvariantCulture))];
        }

        private static string Text(int number)
        {
            return number.ToString(CultureInfo.InvariantCulture);
        }

        private static string Run(string source)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id + ": " + d.GetMessage(CultureInfo.InvariantCulture)));
            Assert.Empty(errors);

            // Neither may say of a directive that is followed, or overridden, that it matches nothing.
            Assert.DoesNotContain(diagnostics, d => d.Id is "DWARF056" or "DWARF095");
            return (string)assembly!.GetType("Demo.Probe")!.GetMethod("Run")!.Invoke(null, null)!;
        }
    }
}
