// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     A path into a member, <c>[MapProperty("Town", "Address.City")]</c>, is written into the object that the map makes for the member
    ///     (round 37). M-58: for a member that a constructor sets, the object can be the source's own. M-59: the object can be one that is
    ///     assigned only under a condition. M-57: C# lets some members be set only while their object is built.
    ///     M-56: the source can have a member of that name, and a path takes its place.
    /// </summary>
    public class PathsIntoMembersTests
    {
        private const string Types = """
                                     #nullable enable
                                     using DwarfMapper;
                                     using System;
                                     using System.Collections.Generic;
                                     namespace Demo;
                                     public class Place { public string City { get; set; } = "-"; public string Zip { get; set; } = "-"; }
                                     public class Villa : Place { }
                                     public class PlaceDto { public string City { get; set; } = "-"; public string Zip { get; set; } = "-"; }
                                     public class From
                                     {
                                         public string Town { get; set; } = "town"; public string Towns { get; set; } = "towns"; public string Other { get; set; } = "other";
                                         public Place Home { get; set; } = new() { City = "c", Zip = "z" }; public Place Address { get; set; } = new() { City = "ac", Zip = "az" };
                                     }
                                     public class Taken { public Taken(Place address) { Address = address; } public Place Address { get; set; } }
                                     public class Field { public Field(Place address) { Address = address; } public Place Address; }
                                     public class Made { public Made(PlaceDto address) { Address = address; } public PlaceDto Address { get; set; } }
                                     public class Holder { public From Inner { get; set; } = new(); }
                                     public class HolderDto { public Taken Inner { get; set; } = null!; }

                                     """;

        private const string Path = "[MapProperty(\"Town\", \"Address.City\")]";
        private const string Small = "public class Spot { public string City { get; set; } = \"c\"; }";
        private const string Spot = "public struct Spot { public Spot() { } public string City { get; set; } = \"c\"; public string Zip { get; set; } = \"z\"; }";
        private const string Second = "[MapProperty(\"Other\", \"Address.Zip\")]";

        private const string TooLate =
            "DWARF045: unflatten target 'Address.City' is written into an object that is there, and 'Address' can be set only while its object is built (it is init-only);";

        private const string Own = "private static Place Own(Place p) => new() { City = p.City, Zip = p.Zip };";

        private const string TakenByName =
            "DWARF046: unflatten target 'Address.City' would write into the source, whose own object the constructor's parameter 'address' takes; " +
            "give it an object of its own with a converter: ";

        private const string TakenAsDirected =
            "DWARF046: unflatten target 'Address.City' would write into the source, whose own object is assigned to 'Address'; " +
            "keep one of the two, or give 'Address' an object of its own with a converter (Use)";

        /// <summary>
        ///     The constructor is given the source's own object because the names agree. No directive says so, so there are no two of which one
        ///     could go, and the report writes down the one that is missing. It is applied, and the map does what both say.
        /// </summary>
        [Theory]
        [InlineData("a property", "", "Taken")]
        [InlineData("a field", "", "Field")]
        [InlineData("a share of the member", "[MapShare(\"Address\")] ", "Taken")]
        public void One_that_the_constructor_takes_by_its_name_is_not_written_into(string what, string beside, string target)
        {
            var source = Types + $"[DwarfMapper] public partial class M {{ {beside}{Path} ADVISED public partial {target} Map(From f); {Own} }}\n" + Reading("m.Map(f)");
            const string Advised = "[MapProperty(\"Address\", \"address\", Use = …)]";
            Assert.Equal((what, TakenByName + Advised), (what, Assert.Single(Errors(source.Replace("ADVISED", "", StringComparison.Ordinal)))));

            if (what != "a share of the member")
            {
                Assert.Equal((what, "town,az"), (what, Run(source.Replace("ADVISED", Followed(Advised), StringComparison.Ordinal))));
            }
        }

        /// <summary>
        ///     Where the path is one of the class, so is the directive, also for a pair that a method maps: there it would take the member from the
        ///     class, and the path with it.
        /// </summary>
        [Theory]
        [InlineData("the pair of a method", "", "public partial Taken Map(From f);", "m.Map(f)")]
        [InlineData("a generated pair", "[GenerateMap<From, Taken>]", "", "m.Map(f)")]
        [InlineData("the pair of a member", "", "public partial HolderDto Map(Holder h);", "m.Map(new Holder { Inner = f }).Inner")]
        public void Nor_is_it_where_the_class_speaks_of_the_pair(string what, string onClass, string map, string read)
        {
            var source = Types + $"[DwarfMapper] {onClass} [MapProperty<From, Taken>(\"Town\", \"Address.City\")] ADVISED public partial class M {{ {map} {Own} }}\n" + Reading(read);
            const string Advised = "[MapProperty<From, Taken>(\"Address\", \"address\", Use = …)]";
            Assert.Equal((what, TakenByName + Advised + ", on the mapper class"), (what, Assert.Single(Errors(source.Replace("ADVISED", "", StringComparison.Ordinal)))));
            Assert.Equal((what, "town,az"), (what, Run(source.Replace("ADVISED", Followed(Advised), StringComparison.Ordinal))));
        }

        /// <summary>A directive gives the constructor the object: by the name of the parameter in either order, or by the member's behind the path.</summary>
        [Theory]
        [InlineData(Path + " [MapProperty(\"Home\", \"address\"USE)]")]
        [InlineData("[MapProperty(\"Home\", \"address\"USE)] " + Path)]
        [InlineData(Path + " [MapProperty(\"Home\", \"Address\"USE)]")]
        public void Nor_is_one_that_a_directive_gives_to_the_constructor(string directives)
        {
            ArgumentNullException.ThrowIfNull(directives);
            const string Preserve = "(ReferenceHandling = ReferenceHandlingStrategy.Preserve)";
            foreach (var mode in new[] { "", Preserve, "(OnCycle = OnCycleStrategy.SetNull)" })
            {
                var source = Types + $"[DwarfMapper{mode}] public partial class M {{ {directives} public partial Taken Map(From f); {Own} }}\n" + Reading("m.Map(f)");
                Assert.Equal((mode, TakenAsDirected), (mode, Assert.Single(Errors(source.Replace("USE", "", StringComparison.Ordinal)))));

                // A converter that makes an object is refused by that mode, as it is everywhere (DWARF032): there one of the two has to go.
                var converted = source.Replace("USE", ", Use = \"Own\"", StringComparison.Ordinal);
                if (mode == Preserve)
                {
                    Assert.StartsWith("DWARF032: ", Assert.Single(Errors(converted)), StringComparison.Ordinal);
                }
                else
                {
                    Assert.Equal((mode, "town,z"), (mode, Run(converted)));
                }
            }
        }

        /// <summary>A class that derives from the member's is handed over as it is as well.</summary>
        [Fact]
        public void An_object_of_a_derived_class_is_the_sources_own_too()
        {
            Assert.Equal([TakenByName + "[MapProperty(\"Address\", \"address\", Use = …)]"], Errors(Types + $$"""
                public class Rich { public string Town { get; set; } = "town"; public Villa Address { get; set; } = new(); }
                [DwarfMapper] public partial class M { {{Path}} public partial Taken Map(Rich r); }
                """));
        }

        /// <summary>Each path into the member is named.</summary>
        [Fact]
        public void Every_path_into_it_is_named()
        {
            Assert.Equal(["'Address.City'", "'Address.Zip'"],
                Errors(Types + $"[DwarfMapper] public partial class M {{ {Path} [MapProperty(\"Other\", \"Address.Zip\")] public partial Taken Map(From f); }}")
                    .Select(error => error.Split(' ')[3]));
        }

        /// <summary>What the map makes for the parameter it may write into, and a path that is none is reported as that, and once.</summary>
        [Fact]
        public void An_object_made_for_the_parameter_is_written_into()
        {
            Assert.Equal("town,az", Run(Types + $"[DwarfMapper] public partial class M {{ {Path} public partial Made Map(From f); }}\n" + Reading("m.Map(f)")));
            Assert.Equal(["DWARF045: unflatten intermediate 'Address' (type 'Demo.Place') has no writable member 'Street'"],
                Errors(Types + "[DwarfMapper] public partial class M { [MapProperty(\"Town\", \"Address.Street\")] public partial Taken Map(From f); }"));
        }

        /// <summary>A default that is written into the call, because the class has a constructor without the parameter as well, is no object of the source.</summary>
        [Fact]
        public void A_parameter_that_takes_its_default_is_written_into()
        {
            Assert.Equal("town,-", Run(Types + $$"""
                public class Bare { public string Town { get; set; } = "town"; public string Note { get; set; } = ""; }
                public class Loose
                {
                    [DwarfMapperConstructor] public Loose(string note, Place? address = null) { Note = note; Address = address; }
                    public Loose(string note) { Note = note + "!"; }
                    public string Note { get; }
                    public Place? Address { get; set; }
                }
                [DwarfMapper] public partial class M { {{Path}} public partial Loose Map(Bare b); }
                public static class Probe { public static string Run() { var a = new M().Map(new Bare()).Address!; return a.City + "," + a.Zip; } }
                """));
        }

        /// <summary>
        ///     The member is given an object only where a guard or the null skip lets it, and the path is written into the one that the member
        ///     holds then. It was written before, into an object that was replaced after it, and the value was gone.
        /// </summary>
        [Theory]
        [InlineData("a guard", "", ", When = nameof(IsOn)", "f.On = false")]
        [InlineData("the null skip of the class", "SkipNullSourceMembers = true", "", "f.Maybe = null")]
        [InlineData("the null skip of the method", "", ")] [MapNullSkip(true", "f.Maybe = null")]
        public void A_path_is_written_after_the_object_that_a_condition_lets_in(string what, string option, string condition, string shut)
        {
            foreach (var mode in new[] { "", "ReferenceHandling = ReferenceHandlingStrategy.Preserve", "OnCycle = OnCycleStrategy.SetNull" })
                foreach (var map in new[] { "public partial Kept Map(Rich f);", "public partial void Put(Rich f, Kept into);" })
                {
                    var options = string.Join(", ", new[] { option, mode }.Where(o => o.Length > 0));
                    var made = map.Contains("Put", StringComparison.Ordinal) ? "var t = new Kept(); m.Put(f, t);" : "var t = m.Map(f);";
                    Assert.Equal((what, mode, map, "town,z town,tz"), (what, mode, map, Run(Types + $$"""
                        public class Rich { public string Town { get; set; } = "town"; public bool On { get; set; } = true; public Place? Maybe { get; set; } = new() { City = "c", Zip = "z" }; }
                        public class Kept { public PlaceDto Address { get; set; } = new() { City = "tc", Zip = "tz" }; }
                        [DwarfMapper({{options}})] public partial class M
                        {
                            {{Path}} [MapProperty("Maybe", "Address"{{condition}})] {{map}}
                            private static bool IsOn(Rich f) => f.On;
                        }
                        public static class Probe
                        {
                            private static string Of(Rich f) { var m = new M(); {{made}} return t.Address.City + "," + t.Address.Zip; }
                            public static string Run() { var open = Of(new Rich()); var f = new Rich(); {{shut}}; return open + " " + Of(f); }
                        }
                        """)));
                }
        }

        /// <summary>So no such object may be the source's own, whatever lets it in.</summary>
        [Theory]
        [InlineData("", ", When = nameof(IsOn)")]
        [InlineData("SkipNullSourceMembers = true", "")]
        [InlineData("", ")] [MapNullSkip(true")]
        public void An_object_of_the_source_is_refused_whatever_lets_it_in(string option, string condition)
        {
            foreach (var map in new[] { "public partial Kept Map(Rich f);", "public partial void Put(Rich f, Kept into);" })
            {
                Assert.Equal((map, TakenAsDirected), (map, Assert.Single(Errors(Types + $$"""
                    public class Rich { public string Town { get; set; } = "town"; public bool On { get; set; } = true; public Place? Maybe { get; set; } = new(); }
                    public class Kept { public Place Address { get; set; } = new(); }
                    [DwarfMapper({{option}})] public partial class M
                    {
                        {{Path}} [MapProperty("Maybe", "Address"{{condition}})] {{map}}
                        private static bool IsOn(Rich f) => f.On;
                    }
                    """))));
            }
        }

        /// <summary>
        ///     The path is written into an object that is there already, and into one made by <c>new</c> where there is none. A member that C# lets be
        ///     set only while its object is built can be on neither side of the dot. The generated file did not compile, and nothing of ours said why.
        /// </summary>
        [Theory]
        [InlineData("a record", "public record To(PlaceDto Address);", "'Address' can be set only while its object is built (it is init-only)")]
        [InlineData("an init-only member", "public class To { public PlaceDto Address { get; init; } = new(); }", "'Address' can be set only while its object is built (it is init-only)")]
        [InlineData("one of a base class", "public class Up { public PlaceDto Address { get; init; } = new(); } public class To : Up { }", "'Address' can be set only while its object is built (it is init-only)")]
        [InlineData("a required member", "public class To { public required PlaceDto Address { get; set; } }", "'Address' can be set only while its object is built (it is required)")]
        [InlineData("a required field", "public class To { public required PlaceDto Address; }", "'Address' can be set only while its object is built (it is required)")]
        [InlineData("an init-only leaf", "public class Leaf { public string City { get; init; } = \"\"; } public class To { public Leaf Address { get; set; } = new(); }", "'City' can be set only while its object is built (it is init-only)")]
        [InlineData("a required leaf", "public class Leaf { public required string City { get; set; } } public class To { public Leaf Address { get; set; } = null!; }", "'City' can be set only while its object is built (it is required)")]
        [InlineData("another required member beside the leaf", "public class Leaf { public string City { get; set; } = \"\"; public required string Note { get; set; } } public class To { public Leaf Address { get; set; } = null!; }", "'Note' can be set only while its object is built (it is required)")]
        [InlineData("a required one of the base class", "public class Low { public required string Note; } public class Leaf : Low { public string City { get; set; } = \"\"; } public class To { public Leaf Address { get; set; } = null!; }", "'Note' can be set only while its object is built (it is required)")]
        public void A_path_needs_members_that_can_be_set_afterwards(string what, string target, string why)
        {
            ArgumentNullException.ThrowIfNull(target);
            var made = target.Contains("class Leaf", StringComparison.Ordinal) ? "Leaf" : "PlaceDto";
            var note = target.Contains("Note", StringComparison.Ordinal) ? ", Note = \"\"" : "";
            var one = $"private static {made} One(string town) => new() {{ City = town{note} }};";
            foreach (var (onClass, onMethod, map, place) in new[]
                     {
                         ("", "[MapProperty(HERE)]", "public partial To Map(From f);", ""),
                         ("[MapProperty<From, To>(HERE)]", "", "public partial To Map(From f);", ", on the mapper class"),
                         ("[GenerateMap<From, To>] [MapProperty<From, To>(HERE)]", "", "", ", on the mapper class")
                     })
            {
                var form = onClass.Length > 0 ? "[MapProperty<From, To>(" : "[MapProperty(";
                var source = Types + target + $"\n[DwarfMapper] {onClass} public partial class M {{ {onMethod} {map} {one} }}\n" +
                             "public static class Probe { public static string Run() => new M().Map(new From()).Address.City; }";
                Assert.Equal((what, map, $"DWARF045: unflatten target 'Address.City' is written into an object that is there, and {why}; " +
                                         $"map 'Address' whole instead, with a converter that makes it: {form}\"Town\", \"Address\", Use = …)]{place}"),
                    (what, map, Assert.Single(Errors(source.Replace("HERE", "\"Town\", \"Address.City\"", StringComparison.Ordinal)))));
                Assert.Equal((what, map, "town"), (what, map, Run(source.Replace("HERE", "\"Town\", \"Address\", Use = \"One\"", StringComparison.Ordinal))));
            }
        }

        /// <summary>One report is enough for a path, and which member it names does not hang on the order they are written in.</summary>
        [Fact]
        public void Of_two_required_members_one_is_named()
        {
            Assert.Contains("and 'Area' can be set only while its object is built (it is required)", Assert.Single(Errors(Types + $$"""
                public class Leaf { public string City { get; set; } = ""; public required string Zone { get; set; } public required string Area { get; set; } }
                public class To { public Leaf Address { get; set; } = null!; }
                [DwarfMapper] public partial class M { {{Path}} public partial To Map(From f); }
                """)), StringComparison.Ordinal);
        }

        /// <summary>An update builds nothing, so <c>required</c> asks nothing of it, and a member that is init-only it cannot set at all.</summary>
        [Fact]
        public void An_update_builds_nothing()
        {
            Assert.Equal("town,uz", Run(Types + $$"""
                public class To { public required PlaceDto Address { get; set; } }
                [DwarfMapper] public partial class M { {{Path}} public partial void Put(From f, To into); }
                public static class Probe { public static string Run() { var t = new To { Address = new() { Zip = "uz" } }; new M().Put(new From(), t); return t.Address.City + "," + t.Address.Zip; } }
                """));
            const string Pair = "[MapProperty<From, To>(\"Town\", \"Address.City\")]";
            foreach (var (onClass, onMethod, paths, advised, place) in new[]
                     {
                         ("", Path, "path", "[MapIgnore(\"Address\")]", ""),
                         ("", Path + Second, "paths", "[MapIgnore(\"Address\")]", ""),
                         (Pair, "", "path", "[MapIgnore<To>(\"Address\")]", ", on the mapper class")
                     })
            {
                string With(string above, string beside) => Types + "public class To { public PlaceDto Address { get; init; } = new(); }\n" +
                                                            $"[DwarfMapper] {above} public partial class M {{ {beside} public partial void Put(From f, To into); }}";
                Assert.Equal([$"{TooLate} an update builds none, so write {advised} in place of the {paths}{place}"], Errors(With(onClass, onMethod)));
                Assert.Empty(Warnings(onClass.Length > 0 ? With(advised, "") : With("", advised)));
            }
        }

        /// <summary>Nor does a map whose factory builds the object, and there the factory is the place.</summary>
        [Fact]
        public void A_factory_builds_it()
        {
            string With(string directive, string made) => Types + $$"""
                public class To { public PlaceDto Address { get; init; } = new(); }
                [DwarfMapper] [GenerateMap<From, To>] [MapConstructor<From, To>(nameof(Make))] {{directive}}
                public partial class M { private static To Make(From f) => new() { {{made}} }; }
                public static class Probe { public static string Run() => new M().Map(new From()).Address.City; }
                """;
            Assert.Equal([$"{TooLate} the factory builds it, so set the member there, and write [MapIgnore<To>(\"Address\")] in place of the path, on the mapper class"],
                Errors(With("[MapProperty<From, To>(\"Town\", \"Address.City\")]", "")));
            var followed = With("[MapIgnore<To>(\"Address\")]", "Address = new() { City = f.Town }");
            Assert.Empty(Warnings(followed));
            Assert.Equal("town", Run(followed));
        }

        /// <summary>
        ///     Two paths into a member that comes whole or not at all are one mistake. A converter makes the object from one member of the source,
        ///     so it is the way out where the paths read one; where they do not, the object around it is made by a factory.
        /// </summary>
        [Theory]
        [InlineData("a method", "", "[PATHS] public partial To Map(From f);", " and of the method")]
        [InlineData("the class, for the pair of a method", "[PAIRS]", "public partial To Map(From f);", " and of the method")]
        [InlineData("a generated pair", "[GenerateMap<From, To>] [PAIRS]", "", "")]
        public void Several_paths_into_what_comes_whole_need_one_maker(string what, string onClass, string map, string method)
        {
            ArgumentNullException.ThrowIfNull(onClass);
            ArgumentNullException.ThrowIfNull(map);
            var form = onClass.Length > 0 ? "[MapProperty<From, To>(" : "[MapProperty(";
            var place = onClass.Length > 0 ? ", on the mapper class" : "";
            foreach (var (to, why) in new[]
                     {
                         ("public class To { public PlaceDto Address { get; init; } = new(); }", "'Address' can be set only while its object is built (it is init-only);"),
                         ("public class Leaf { public string City { get; init; } = \"-\"; public string Zip { get; init; } = \"-\"; } public class To { public Leaf Address { get; set; } = new(); }",
                             "'City' can be set only while its object is built (it is init-only);"),
                         ("public class Leaf { public required string City { get; set; } public string Zip { get; set; } = \"-\"; } public class To { public Leaf Address { get; set; } = null!; }",
                             "'City' can be set only while its object is built (it is required);")
                     })
            {
                var made = to.Contains("Leaf", StringComparison.Ordinal) ? "Leaf" : "PlaceDto";
                string With(string above, string members) => Types + to + $"\n[DwarfMapper] {above} public partial class M {{ {members} }}\n" +
                                                             "public static class Probe { public static string Run() { var a = new M().Map(new From()).Address; return a.City + \",\" + a.Zip; } }";
                string Said(string first, string second)
                {
                    var both = $"{form}\"{first}\", \"Address.City\")] {form}\"{second}\", \"Address.Zip\")]";
                    return Assert.Single(Errors(With(onClass.Replace("[PAIRS]", both, StringComparison.Ordinal), map.Replace("[PATHS]", both, StringComparison.Ordinal))));
                }

                const string Late = "DWARF045: unflatten target 'Address.City' is written into an object that is there, and ";
                Assert.Equal((what, $"{Late}{why} no converter takes all that the paths read, so make the 'To' in a factory: [MapConstructor<From, To>(…)] beside a [GenerateMap<From, To>], " +
                                    $"with [MapIgnore<To>(\"Address\")] in place of the paths{method}, on the mapper class"), (what, Said("Town", "Other")));
                Assert.Contains("no converter takes all that the paths read", Said("Town", "Towns"), StringComparison.Ordinal);
                var followed = With("[GenerateMap<From, To>] [MapConstructor<From, To>(nameof(Make))] [MapIgnore<To>(\"Address\")]",
                    "private static To Make(From f) => new() { Address = new() { City = f.Town, Zip = f.Other } };");
                Assert.Equal((what, ""), (what, string.Join("; ", Warnings(followed))));
                Assert.Equal((what, "town,other"), (what, Run(followed)));

                foreach (var (first, second, one, taken, expected) in new[]
                         {
                             ("Town", "Town", "Town", "string s) => new() { City = s, Zip = s }", "town,town"),
                             ("Home.City", "Home.Zip", "Home", "Place s) => new() { City = s.City, Zip = s.Zip }", "c,z")
                         })
                {
                    var advised = $"{form}\"{one}\", \"Address\", Use = …)]";
                    Assert.Equal((what, $"{Late}{why} map 'Address' whole instead, with a converter that makes it: {advised}{place}"), (what, Said(first, second)));
                    Assert.Equal((what, expected), (what, Run(With(onClass.Replace("[PAIRS]", Followed(advised), StringComparison.Ordinal),
                        map.Replace("[PATHS]", Followed(advised), StringComparison.Ordinal) + $" private static {made} Own({taken};"))));
                }
            }
        }

        /// <summary>Where the other paths can be written into the object that the converter makes, they stay, and stand before it.</summary>
        [Theory]
        [InlineData("a required member", "public class To { public required PlaceDto Address { get; set; } }", "'Address' can be set only while its object is built (it is required);")]
        [InlineData("one init-only leaf", "public class Leaf { public string City { get; init; } = \"-\"; public string Zip { get; set; } = \"-\"; } public class To { public Leaf Address { get; set; } = new(); }", "'City' can be set only while its object is built (it is init-only);")]
        [InlineData("a required member with an init-only leaf", "public class Leaf { public string City { get; init; } = \"-\"; public string Zip { get; set; } = \"-\"; } public class To { public required Leaf Address { get; set; } }", "'City' can be set only while its object is built (it is init-only);")]
        public void The_other_paths_are_written_into_what_the_converter_makes(string what, string to, string why)
        {
            ArgumentNullException.ThrowIfNull(to);
            var made = to.Contains("class Leaf", StringComparison.Ordinal) ? "Leaf" : "PlaceDto";
            string With(string directives) => Types + to + $"\n[DwarfMapper] public partial class M {{ {directives} public partial To Map(From f); private static {made} Own(string town) => new() {{ City = town }}; }}\n" +
                                              "public static class Probe { public static string Run() { var a = new M().Map(new From()).Address; return a.City + \",\" + a.Zip; } }";
            const string Advised = "[MapProperty(\"Town\", \"Address\", Use = …)]";
            Assert.Equal((what, $"DWARF045: unflatten target 'Address.City' is written into an object that is there, and {why} " +
                                $"map 'Address' whole instead, behind the other paths, with a converter that makes it: {Advised}"), (what, Assert.Single(Errors(With(Path + Second)))));
            Assert.Equal((what, "town,other"), (what, Run(With(Second + Followed(Advised)))));
        }

        /// <summary>A member that a path cannot be written into is said to be that, and nothing is said of the rest of it.</summary>
        [Fact]
        public void One_report_is_enough_for_a_member_that_paths_are_refused_for()
        {
            foreach (var paths in new[] { Path + Second, Second + Path })
            {
                Assert.StartsWith("DWARF045: ", Assert.Single(Warnings(Types + $$"""
                    public class Rest { public string Town { get; set; } = "town"; public string Other { get; set; } = "other"; public Place Address { get; set; } = new(); }
                    public class Leaf { public string City { get; init; } = "-"; public string Zip { get; set; } = "-"; public string Note { get; set; } = "-"; }
                    public class Whole { public Leaf Address { get; set; } = new(); }
                    [DwarfMapper] public partial class M { {{paths}} public partial Whole Map(Rest f); }
                    """)), StringComparison.Ordinal);
            }
        }

        /// <summary>
        ///     A <c>required</c> member is set when something else gives it its object: a directive behind the path, a constructor that says it sets
        ///     them all, or a factory. And an object whose constructor says so can be made for the path.
        /// </summary>
        [Theory]
        [InlineData("a directive", "public class To { public required PlaceDto Address { get; set; } }", "", " [MapProperty(\"Home\", \"Address\")]", "town,z")]
        [InlineData("a constructor", "public class To { [SetsRequiredMembers] public To() { Address = new() { Zip = \"sz\" }; } public required PlaceDto Address { get; set; } }", "", "", "town,sz")]
        [InlineData("a constructor of the object", "public class Leaf { [SetsRequiredMembers] public Leaf() { City = \"\"; } public required string City { get; set; } public string Zip { get; set; } = \"lz\"; } public class To { public Leaf Address { get; set; } = null!; }", "", "", "town,lz")]
        [InlineData("a factory", "public class To { public required PlaceDto Address { get; set; } }", "[GenerateMap<From, To>] [MapConstructor<From, To>(nameof(Make))]", "", "town,fz")]
        public void What_something_else_sets_is_written_into(string what, string target, string onClass, string beside, string expected)
        {
            ArgumentNullException.ThrowIfNull(onClass);
            var mapper = onClass.Length > 0
                ? $"{onClass} [MapProperty<From, To>(\"Town\", \"Address.City\")] public partial class M {{ private static To Make(From f) => new() {{ Address = new() {{ Zip = \"fz\" }} }}; }}"
                : $"public partial class M {{ {Path}{beside} public partial To Map(From f); }}";
            Assert.Equal((what, expected), (what, Run(Types.Replace("using System;", "using System; using System.Diagnostics.CodeAnalysis;", StringComparison.Ordinal) + target + "\n[DwarfMapper] " + mapper + "\n" +
                "public static class Probe { public static string Run() { var t = new M().Map(new From()); return t.Address.City + \",\" + t.Address.Zip; } }")));
        }

        /// <summary>
        ///     Without the path the source's member of that name is mapped to the object, all of it. With it, the object gets what the path says and
        ///     nothing else, and the rest of the source's was left behind without a word (DWARF124). Both ways out are written down: they are applied here.
        /// </summary>
        [Theory]
        [InlineData("the method", "", "[PATH] public partial Whole Map(Rest f);", "m.Map(f)", "")]
        [InlineData("the class, for the pair of a method", "[PAIR]", "public partial Whole Map(Rest f);", "m.Map(f)", ", on the mapper class")]
        [InlineData("the class, beside a method that speaks of something else", "[PAIR]", "[MapProperty(\"Town\", \"Note\")] public partial Whole Map(Rest f);", "m.Map(f)", ", on the mapper class")]
        [InlineData("the class", "[GenerateMap<Rest, Whole>] [PAIR]", "", "m.Map(f)", ", on the mapper class")]
        [InlineData("the class, for an object inside", "[PAIR]", "public partial List<Whole> Map(List<Rest> f);", "m.Map(new List<Rest> { f })[0]", ", on the mapper class")]
        [InlineData("a factory", "[GenerateMap<Rest, Whole>] [MapConstructor<Rest, Whole>(nameof(Make))] [PAIR]", "private static Whole Make(Rest f) => new();", "m.Map(f)", ", on the mapper class")]
        [InlineData("an update", "", "[PATH] public partial void Put(Rest f, Whole into);", "Put(m, f)", "")]
        public void The_rest_of_an_object_is_not_left_behind_without_a_word(string what, string onClass, string map, string read, string place)
        {
            ArgumentNullException.ThrowIfNull(onClass);
            ArgumentNullException.ThrowIfNull(place);
            var form = place.Length > 0 ? "[MapProperty<Rest, Whole>(" : "[MapProperty(";
            var put = what == "an update" ? "private static Whole Put(M m, Rest f) { var t = new Whole(); m.Put(f, t); return t; }" : "";
            var source = Types + $$"""
                public class Rest { public string Town { get; set; } = "town"; public string Note { get; set; } = ""; public Place Address { get; set; } = new() { City = "ac", Zip = "az" }; }
                public class Whole { public string Note { get; set; } = ""; public PlaceDto Address { get; set; } = new(); }
                [DwarfMapper] {{onClass}} public partial class M { {{map}} }
                public static class Probe { {{put}} public static string Run() { var m = new M(); var f = new Rest(); var a = {{read}}.Address; return a.City + "," + a.Zip; } }
                """;
            string With(string behind) => source.Replace("[PATH]", Path + behind, StringComparison.Ordinal)
                .Replace("[PAIR]", "[MapProperty<Rest, Whole>(\"Town\", \"Address.City\")]" + behind, StringComparison.Ordinal);

            Assert.Equal((what, $"DWARF124: 'Address' gets what a path gives it and nothing else: the rest of the source's 'Address' is not mapped. Map it as well, behind the path, " +
                                $"with {form}\"Address\", \"Address\")], or say that the path alone is meant with [MapIgnoreSource(\"Address\")]{place}"),
                (what, Assert.Single(Warnings(With("")))));
            foreach (var (advised, expected) in new[] { ($"{form}\"Address\", \"Address\")]", "town,az"), ("[MapIgnoreSource(\"Address\")]", "town,-") })
            {
                Assert.Equal((what, advised, ""), (what, advised, string.Join("; ", Warnings(With(advised)))));
                Assert.Equal((what, advised, expected), (what, advised, Run(With(advised))));
            }
        }

        /// <summary>Where the object would be the source's own, the path would be written into it (DWARF046), so the advice names a converter.</summary>
        [Fact]
        public void An_object_of_the_source_is_advised_with_a_converter()
        {
            const string Same = """
                public class Rest { public string Town { get; set; } = "town"; public Place Address { get; set; } = new() { City = "ac", Zip = "az" }; }
                public class Whole { public Place Address { get; set; } = new(); }
                """;
            var source = Types + Same + $$"""
                [DwarfMapper] public partial class M { {{Path}} ADVISED public partial Whole Map(Rest f); {{Own}} }
                public static class Probe { public static string Run() { var f = new Rest(); var a = new M().Map(f).Address; return a.City + "," + a.Zip + " " + f.Address.City; } }
                """;
            Assert.Contains("with [MapProperty(\"Address\", \"Address\", Use = …)], or say", Assert.Single(Warnings(source.Replace("ADVISED", "", StringComparison.Ordinal))), StringComparison.Ordinal);
            Assert.Equal("town,az ac", Run(source.Replace("ADVISED", "[MapProperty(\"Address\", \"Address\", Use = \"Own\")]", StringComparison.Ordinal)));
        }

        /// <summary>
        ///     A path from the one member into the other is how one would rename a member inside. The rest goes by its names with the directive that
        ///     does, so that one is advised, and applied here. A path with a converter says more than a rename, and is not turned into one.
        /// </summary>
        [Fact]
        public void A_rename_inside_the_object_has_a_directive_of_its_own()
        {
            const string Rename = "[MapProperty(\"Address.Town\", \"Address.City\")] [MapProperty(\"Address.Code\", \"Address.Zip\")]";
            var source = Types + """
                public class Spot { public string Town { get; set; } = "t"; public string Code { get; set; } = "c"; public string Note { get; set; } = "n"; }
                public class SpotDto { public string City { get; set; } = "-"; public string Zip { get; set; } = "-"; public string Note { get; set; } = "-"; }
                public class Rest { public Spot Address { get; set; } = new(); public string Extra { get; set; } = "e"; }
                public class Whole { public SpotDto Address { get; set; } = new(); }
                [DwarfMapper] ON_THE_CLASS public partial class M { ON_THE_METHOD public partial Whole Map(Rest f); private static string Loud(string s) => s + "!"; }
                public static class Probe { public static string Run() { var a = new M().Map(new Rest()).Address; return a.City + a.Zip + a.Note; } }
                """;
            string With(string onClass, string onMethod) =>
                source.Replace("ON_THE_CLASS", onClass, StringComparison.Ordinal).Replace("ON_THE_METHOD", onMethod, StringComparison.Ordinal);

            const string Advised = "[MapProperty<Spot, SpotDto>(\"Town\", \"City\")] [MapProperty<Spot, SpotDto>(\"Code\", \"Zip\")]";
            Assert.Equal("DWARF124: 'Address' gets what a path gives it and nothing else: the rest of the source's 'Address' is not mapped. To rename a member wherever a 'Spot' becomes a 'SpotDto', " +
                         $"write {Advised} on the mapper class instead of the paths, or say that the path alone is meant with [MapIgnoreSource(\"Address\")]",
                Assert.Single(Warnings(With("", Rename))));
            Assert.Contains("write [MapProperty<Spot, SpotDto>(\"Town\", \"City\")] on the mapper class instead of the path, or say",
                Assert.Single(Warnings(With("", "[MapProperty(\"Address.Town\", \"Address.City\")]"))), StringComparison.Ordinal);
            Assert.Empty(Warnings(With(Advised, "")));
            Assert.Equal("tcn", Run(With(Advised, "")));

            // Another member is another member where names are matched as they are written.
            Assert.Contains($"write {Advised} on the mapper class", Assert.Single(Warnings(With("", Rename).Replace("string Note { get; set; } = \"n\";", "string Note { get; set; } = \"n\"; public string city = \"cc\";",
                StringComparison.Ordinal))), StringComparison.Ordinal);
            foreach (var more in new[] { "[MapProperty(\"Address.Town\", \"Address.City\", Use = \"Loud\")]", "[MapProperty(\"Address.Town\", \"Address.City\")] [MapProperty(\"Extra\", \"Address.Zip\")]" })
            {
                Assert.Contains("Map it as well, behind the path, with [MapProperty(\"Address\", \"Address\")], or say", Assert.Single(Warnings(With("", more))), StringComparison.Ordinal);
            }

            // The source's own object is no copy that a directive for its pair could fill.
            Assert.Contains("with [MapProperty(\"Address\", \"Address\", Use = …)], or say",
                Assert.Single(Warnings(With("", Rename).Replace("SpotDto Address", "Spot Address", StringComparison.Ordinal).Replace("Address.City", "Address.Note", StringComparison.Ordinal)
                    .Replace("Address.Zip", "Address.Town", StringComparison.Ordinal))), StringComparison.Ordinal);
        }

        /// <summary>The name of a member can begin with the whole name of another one. What leads into the one does not lead into the other.</summary>
        [Theory]
        [InlineData("both are renamed inside", "", "[MapProperty(\"Address.Town\", \"Address.City\")] [MapProperty(\"AddressToo.Town\", \"AddressToo.City\")]",
            "To rename a member wherever a 'Spot' becomes a 'SpotDto', write [MapProperty<Spot, SpotDto>(\"Town\", \"City\")] on the mapper class instead of the path, ", "")]
        [InlineData("the one gets a part of the other", "", "[MapProperty(\"AddressToo.Town\", \"Address.City\")]", "Map it as well, behind the path, with [MapProperty(\"Address\", \"Address\")], ", "")]
        [InlineData("the class speaks of the one and the method of the other", "[MapProperty<Rest, Whole>(\"Town\", \"Address.City\")]", "[MapProperty(\"Town\", \"AddressToo.City\")]",
            "Map it as well, behind the path, with [MapProperty<Rest, Whole>(\"Address\", \"Address\")], ", ", on the mapper class")]
        public void A_name_that_begins_like_another_is_another_member(string what, string onClass, string onMethod, string advised, string place)
        {
            var source = Types + $$"""
                public class Spot { public string Town { get; set; } = "t"; public string Zip { get; set; } = "z"; }
                public class SpotDto { public string City { get; set; } = "-"; public string Zip { get; set; } = "-"; }
                public class Rest { public string Town { get; set; } = "town"; public Spot Address { get; set; } = new(); public Spot AddressToo { get; set; } = new(); }
                public class Whole { public SpotDto Address { get; set; } = new(); public SpotDto AddressToo { get; set; } = new(); }
                [DwarfMapper] [MapIgnore<SpotDto>("City")] {{onClass}} public partial class M { {{onMethod}} public partial Whole Map(Rest f); }
                """;

            Assert.Equal((what, $"DWARF124: 'Address' gets what a path gives it and nothing else: the rest of the source's 'Address' is not mapped. {advised}or say that the path alone is meant with [MapIgnoreSource(\"Address\")]{place}"),
                (what, Assert.Single(Warnings(source), warning => warning.StartsWith("DWARF124: 'Address' ", StringComparison.Ordinal))));
        }

        /// <summary>
        ///     That directive holds for every map of the pair. Where the member inside has a value without it, the others of the pair would get
        ///     another one than before, and where a method maps the pair it would not be read. There the object is mapped whole, behind the path.
        /// </summary>
        [Theory]
        [InlineData("a member of that name", "", "public string City { get; set; } = \"c\";", "", "", "t,z c")]
        [InlineData("one in another case", "CaseInsensitive = true", "public string city { get; set; } = \"c\";", "", "", "t,z c")]
        [InlineData("a method by hand", "", "", "", "private static SpotDto Conv(Spot s) => new() { Zip = s.Zip + \"!\" };", "t,z! -")]
        [InlineData("an operator", "AutoNest = false", "public static implicit operator SpotDto(Spot s) => new() { Zip = s.Zip + \"?\" };", "", "", "t,z? -")]
        [InlineData("a declared map", "", "", "", "[MapIgnore(\"City\")] public partial SpotDto Map(Spot s);", "t,z -")]
        [InlineData("a generated map", "", "", "[GenerateMap<Spot, SpotDto>] [MapIgnore<SpotDto>(\"City\")]", "", "t,z -")]
        public void A_rename_that_would_reach_further_is_not_advised(string what, string options, string member, string onClass, string beside, string expected)
        {
            string With(string behind) => Types + $$"""
                public class Spot { public string Town { get; set; } = "t"; {{member}} public string Zip { get; set; } = "z"; }
                public class SpotDto { public string City { get; set; } = "-"; public string Zip { get; set; } = "-"; }
                public class Rest { public Spot Address { get; set; } = new(); public Spot Work { get; set; } = new(); }
                public class Whole { public SpotDto Address { get; set; } = new(); public SpotDto Work { get; set; } = new(); }
                [DwarfMapper({{options}})] {{onClass}} public partial class M { [MapProperty("Address.Town", "Address.City")] {{behind}} public partial Whole Map(Rest f); {{beside}} }
                public static class Probe { public static string Run() { var t = new M().Map(new Rest()); return t.Address.City + "," + t.Address.Zip + " " + t.Work.City; } }
                """;
            const string Advised = "[MapProperty(\"Address\", \"Address\")]";
            Assert.Equal((what, "DWARF124: 'Address' gets what a path gives it and nothing else: the rest of the source's 'Address' is not mapped. " +
                                $"Map it as well, behind the path, with {Advised}, or say that the path alone is meant with [MapIgnoreSource(\"Address\")]"), (what, Assert.Single(Warnings(With("")))));
            Assert.Equal((what, ""), (what, string.Join("; ", Warnings(With(Advised)))));
            Assert.Equal((what, expected), (what, Run(With(Advised))));
        }

        /// <summary>Nothing is said where nothing is left behind, or where the source's member of that name would not have gone there.</summary>
        [Theory]
        [InlineData("a path for each member", "Place", "[MapProperty(\"Town\", \"Address.City\")] [MapProperty(\"Address.Zip\", \"Address.Zip\")]", "", "PlaceDto Address { get; set; } = new();")]
        [InlineData("a text of that name", "string", "[MapProperty(\"Town\", \"Address.City\")] [MapProperty(\"Address\", \"Address.Zip\")]", "", "PlaceDto Address { get; set; } = new();")]
        [InlineData("an interface, which is not mapped by its members", "IPlace", "[MapProperty(\"Town\", \"Address.City\")]", "", "PlaceDto Address { get; set; } = new();")]
        [InlineData("a text, beside methods for a text and for the object", "string", "[MapProperty(\"Town\", \"Address.City\")]", "", "PlaceDto Address { get; set; } = new();")]
        [InlineData("a text of that name that no path reads", "string", "[MapProperty(\"Town\", \"Address.City\")]", "", "PlaceDto Address { get; set; } = new();")]
        [InlineData("no match by name", "Place", "[MapProperty(\"Town\", \"Address.City\")]", "AutoMatchMembers = false", "PlaceDto Address { get; set; } = new();")]
        [InlineData("no object made by its members", "Place", "[MapProperty(\"Town\", \"Address.City\")]", "AutoNest = false", "PlaceDto Address { get; set; } = new();")]
        [InlineData("a constructor that takes it", "Place", "[MapProperty(\"Town\", \"Address.City\")]", "", "PlaceDto Address { get; set; } public Whole(PlaceDto address) => Address = address;")]
        public void Nothing_is_said_where_nothing_is_left_behind(string what, string type, string directives, string options, string member)
        {
            Assert.Equal((what, ""), (what, string.Join("; ", Warnings(Types + $$"""
                public interface IPlace { string City { get; } string Zip { get; } }
                public class Rest { public string Town { get; set; } = "town"; public {{type}} Address { get; set; } = default!; }
                public class Whole { public {{member}} }
                [DwarfMapper({{options}})] public partial class M { {{directives}} public partial Whole Map(Rest f); private static int Count(string s) => s.Length; private static PlaceDto Numbered(int zip) => new(); }
                """))));
        }

        /// <summary>
        ///     What is read somewhere is not left behind: the whole of the source's object, or each member that it has. A member of which only a
        ///     part is read is, and so is one that the object to be filled has no other place for.
        /// </summary>
        [Theory]
        [InlineData("all that it has goes into the object", Small, "[MapProperty(\"Address.City\", \"Address.City\")]", "", "c,- - -")]
        [InlineData("one member goes there and one elsewhere", Spot, "[MapProperty(\"Address.City\", \"Address.City\")] [MapProperty(\"Address.Zip\", \"Zip\")]", "", "c,- - z")]
        [InlineData("all of it goes to another member", Spot, "[MapProperty(\"Town\", \"Address.City\")] [MapProperty(\"Address\", \"Copy\")]", "", "town,- c -")]
        [InlineData("its members go by their names to the map's own", Spot, "[Flatten(\"Address\")] [MapProperty(\"Town\", \"Address.City\")]", "", "town,- - z")]
        [InlineData("another object goes by its names", Spot, "[Flatten(\"Other\")] [MapProperty(\"Town\", \"Address.City\")]", "Address", "")]
        [InlineData("one member goes nowhere", Spot, "[MapProperty(\"Address.City\", \"Address.City\")] [MapProperty(\"Address.City\", \"Zip\")]", "Address", "")]
        [InlineData("another object is mapped there", Spot, "[MapProperty(\"Town\", \"Address.City\")] [MapProperty(\"Copied\", \"Address\")]", "", "town,copied - -")]
        [InlineData("a member of another object goes elsewhere", Spot, "[MapProperty(\"Address.City\", \"Address.City\")] [MapProperty(\"Other.Zip\", \"Zip\")]", "Address", "")]
        [InlineData("a part of a member goes there", "public class Spot { public Place City { get; set; } = new(); }", "[MapProperty(\"Address.City.Zip\", \"Address.City\")]", "Address", "")]
        [InlineData("it has no members to read", "public struct Spot { public static implicit operator SpotDto(Spot s) => new(); }", "[MapProperty(\"Town\", \"Address.City\")]", "Address", "")]
        public void What_is_read_elsewhere_is_not_left_behind(string what, string spot, string directives, string left, string expected)
        {
            ArgumentNullException.ThrowIfNull(left);
            var source = Types + spot + $$"""

                public class SpotDto { public string City { get; set; } = "-"; public string Zip { get; set; } = "-"; }
                public class Rest { public string Town { get; set; } = "town"; public Spot Address { get; set; } = new(); public Place Other { get; set; } = new(); public Place Copied { get; set; } = new() { Zip = "copied" }; }
                public class Whole { public SpotDto Address { get; set; } = new(); public SpotDto Copy { get; set; } = new(); public string Zip { get; set; } = "-"; }
                [DwarfMapper] [MapIgnore<Whole>("Copy")] [MapIgnore<Whole>("Zip")] public partial class M { {{directives}} public partial Whole Map(Rest f); }
                public static class Probe { public static string Run() { var t = new M().Map(new Rest()); return t.Address.City + "," + t.Address.Zip + " " + t.Copy.City + " " + t.Zip; } }
                """;
            foreach (var given in new[] { "Copy", "Zip" }.Where(member => directives.Contains($", \"{member}\")", StringComparison.Ordinal) || (member == "Zip" && directives.Contains("Flatten", StringComparison.Ordinal))))
            {
                source = source.Replace($"[MapIgnore<Whole>(\"{given}\")] ", "", StringComparison.Ordinal);
            }

            Assert.Equal((what, left.Length > 0 ? $"DWARF124: '{left}' gets what a path gives it and nothing else: the rest of the source's '{left}' is not mapped" : ""),
                (what, string.Join("; ", Warnings(source)).Split(". ")[0]));
            if (left.Length == 0)
            {
                Assert.Equal((what, expected), (what, Run(source)));
            }
        }

        /// <summary>A collection holds its elements besides its members, and no path leads to those. As advised, a converter takes both.</summary>
        [Fact]
        public void The_elements_of_a_collection_are_left_behind_too()
        {
            string With(string behind) => Types + $$"""
                public class Tags : System.Collections.ObjectModel.Collection<string> { public string Name { get; set; } = "-"; }
                public class Rest { public string Town { get; set; } = "town"; public Tags Address { get; set; } = new() { "a", "b" }; }
                public class Whole { public Tags Address { get; set; } = new(); }
                [DwarfMapper] public partial class M { [MapProperty("Town", "Address.Name")] {{behind}} public partial Whole Map(Rest f); private static Tags Own(Tags t) { var own = new Tags(); foreach (var one in t) own.Add(one); return own; } }
                public static class Probe { public static string Run() { var f = new Rest(); var a = new M().Map(f).Address; return a.Name + "," + a.Count + " " + f.Address.Name; } }
                """;
            Assert.Equal("DWARF124: 'Address' gets what a path gives it and nothing else: the rest of the source's 'Address' is not mapped. Map it as well, behind the path, " +
                         "with [MapProperty(\"Address\", \"Address\", Use = …)], or say that the path alone is meant with [MapIgnoreSource(\"Address\")]", Assert.Single(Warnings(With(""))));
            const string Advised = "[MapProperty(\"Address\", \"Address\", Use = \"Own\")]";
            Assert.Empty(Warnings(With(Advised)));
            Assert.Equal("town,2 -", Run(With(Advised)));
        }

        /// <summary>
        ///     Whatever would have mapped the source's member counts: its members where it is an optional value, and an operator. And one report is
        ///     enough for a path that is refused.
        /// </summary>
        [Theory]
        [InlineData("an optional value", "", "public struct Spot { public string City { get; set; } public string Zip { get; set; } }", "Spot? Address { get; set; } = new Spot { City = \"c\", Zip = \"z\" };", "z")]
        [InlineData("a text that an operator converts", "", "", "string Address { get; set; } = \"a\";", "a!")]
        [InlineData("the second of a name", "[MapIgnoreSource(\"address\")]", "", "int address { get; set; } public string Address { get; set; } = \"a\";", "a!")]
        public void What_would_have_mapped_it_is_asked(string what, string directive, string types, string member, string zip)
        {
            string With(string behind) => Types + types + $$"""

                public class Leaf { public string City { get; set; } = "-"; public string Zip { get; set; } = "-"; public static implicit operator Leaf(string s) => new() { Zip = s + "!" }; }
                public class Rest { public string Town { get; set; } = "town"; public {{member}} }
                public class Whole { public Leaf Address { get; set; } = new(); }
                [DwarfMapper(CaseInsensitive = true)] public partial class M { {{Path}} {{directive}} {{behind}} public partial Whole Map(Rest f); }
                public static class Probe { public static string Run() { var a = new M().Map(new Rest()).Address; return a.City + "," + a.Zip; } }
                """;
            const string Advised = "[MapProperty(\"Address\", \"Address\")]";
            Assert.Contains($"the rest of the source's 'Address' is not mapped. Map it as well, behind the path, with {Advised}, or say", Assert.Single(Warnings(With(""))), StringComparison.Ordinal);
            Assert.Equal((what, ""), (what, string.Join("; ", Warnings(With(Advised)))));
            Assert.Equal((what, "town," + zip), (what, Run(With(Advised))));
            Assert.StartsWith("DWARF045", Assert.Single(Warnings(With("").Replace("City { get; set; } = \"-\"; public string Zip", "City { get; init; } = \"-\"; public string Zip", StringComparison.Ordinal))), StringComparison.Ordinal);
        }

        /// <summary>A name that only the mapper's own way of comparing finds is named as the source has it; and a method that makes the object maps it as well.</summary>
        [Fact]
        public void The_member_is_the_one_that_would_have_been_mapped()
        {
            Assert.Contains("the rest of the source's 'address' is not mapped", Assert.Single(Warnings(Types + $$"""
                public class Rest { public string Town { get; set; } = "town"; public Place address { get; set; } = new(); }
                public class Whole { public PlaceDto Address { get; set; } = new(); }
                [DwarfMapper(CaseInsensitive = true)] public partial class M { {{Path}} public partial Whole Map(Rest f); }
                """)), StringComparison.Ordinal);
            Assert.Contains("with [MapProperty(\"Address\", \"Address\")], or say", Assert.Single(Warnings(Types + $$"""
                public class Rest { public string Town { get; set; } = "town"; public string Address { get; set; } = "c,z"; }
                public class Whole { public PlaceDto Address { get; set; } = new(); }
                [DwarfMapper] public partial class M { {{Path}} public partial Whole Map(Rest f); private static PlaceDto Read(string text) => new() { Zip = text }; }
                """)), StringComparison.Ordinal);
            Assert.Contains("with [MapProperty(\"Address\", \"Address\")], or say", Assert.Single(Warnings(Types + $$"""
                public class Rest { public string Town { get; set; } = "town"; public Place Address { get; set; } = new(); }
                public class Whole { public PlaceDto Address { get; set; } = new(); }
                [DwarfMapper(AutoNest = false)] [GenerateMap<Place, PlaceDto>] public partial class M { {{Path}} public partial Whole Map(Rest f); }
                """)), StringComparison.Ordinal);
        }

        /// <summary>
        ///     What a constructor does with an object for a parameter that no member goes by cannot be seen, and the object is the source's own. With one
        ///     of its own, as advised, the source keeps what it holds.
        /// </summary>
        [Theory]
        [InlineData("by its name", "public partial class M { GIVEN public partial Rest Map(From f); ", "", "[MapProperty(", "")]
        [InlineData("by a directive", "public partial class M { GIVEN public partial Rest Map(From f); ", "[MapProperty(\"Home\", \"home\")]", "[MapProperty(", "")]
        [InlineData("a generated pair", "[GenerateMap<From, Rest>] GIVEN public partial class M { ", "", "[MapProperty<From, Rest>(", ", on the mapper class")]
        public void What_a_constructor_does_with_the_object_it_is_given_cannot_be_seen(string what, string mapper, string given, string form, string place)
        {
            ArgumentNullException.ThrowIfNull(mapper);
            string With(string beside) => Types + "public class Rest { public Rest(Place home) { Address = home; } public Place Address { get; set; } }\n[DwarfMapper] [MapIgnoreSource(\"Address\")] " +
                                          mapper.Replace("GIVEN", form + "\"Town\", \"Address.City\")] " + beside, StringComparison.Ordinal) + Own + " }\n" + Reading("m.Map(f)");

            var advised = form + "\"Home\", \"home\", Use = …)]";
            Assert.Equal((what, "DWARF046: the paths into 'Address' are written into the object that the constructor puts there, and the source's own 'Home' is what it takes for its parameter 'home'; " +
                                $"give it an object of its own with a converter: {advised}{place}"), (what, Assert.Single(Warnings(With(given)))));
            Assert.Equal((what, ""), (what, string.Join("; ", Errors(With(given)))));
            Assert.Equal((what, ""), (what, string.Join("; ", Warnings(With(Followed(advised))))));
            Assert.Equal((what, "town,z"), (what, Run(With(Followed(advised)))));
        }

        /// <summary>Nor can what a factory does. It can hand over an object of the source, where that has one that fits.</summary>
        [Theory]
        [InlineData("one", "public Place Home { get; set; } = new() { City = \"c\" };", "'Home'")]
        [InlineData("one of a derived class", "public Villa Home { get; set; } = new() { City = \"c\" };", "'Home'")]
        [InlineData("two", "public Place Home { get; set; } = new() { City = \"c\" }; public Place? Work { get; set; }", "'Home' or 'Work'")]
        public void What_a_factory_puts_into_the_member_cannot_be_seen(string what, string objects, string named)
        {
            string With(string path, string made) => Types + $$"""
                public class Owner { public string Town { get; set; } = "town"; {{objects}} }
                public class Rest { public Place Address { get; set; } = new(); public int Number { get; set; } }
                [DwarfMapper] [GenerateMap<Owner, Rest>] [MapConstructor<Owner, Rest>(nameof(Make))] {{path}} [MapIgnore<Rest>("Number")] public partial class M { private static Rest Make(Owner f) => new() { Address = {{made}} }; }
                public static class Probe { public static string Run() { var f = new Owner(); return new M().Map(f).Address.City + "," + f.Home.City; } }
                """;

            const string OnTheClass = "[MapProperty<Owner, Rest>(\"Town\", \"Address.City\")]";
            Assert.Equal((what, $"DWARF046: the paths into 'Address' are written into the object that the factory puts there, and that could be the source's own {named}; " +
                                "set in the factory what they are for, and write [MapIgnore<Rest>(\"Address\")] in place of them, on the mapper class"),
                (what, Assert.Single(Warnings(With(OnTheClass, "f.Home")))));
            var followed = With("[MapIgnore<Rest>(\"Address\")]", "new() { City = f.Town }");
            Assert.Equal((what, ""), (what, string.Join("; ", Warnings(followed))));
            Assert.Equal((what, "town,c"), (what, Run(followed)));
        }

        /// <summary>Nothing is said where the object cannot be one of the source, or the map gives the member another one before the path is written.</summary>
        [Theory]
        [InlineData("a parameter for another member", "public class Rest { public Rest(Place second) { Second = second; } public Place Address { get; set; } = new(); public Place Second { get; } }", "", "")]
        [InlineData("a parameter for an object of the source that does not fit", "public class Rest { public Rest(From more) { } public Place Address { get; set; } = new(); }", "", "")]
        [InlineData("a parameter of another type", "public class Rest { public Rest(PlaceDto home) { Kept = home.Zip; } public Place Address { get; set; } = new(); public string Kept; }", "", "")]
        [InlineData("a parameter, and the whole behind the path", "public class Rest { public Rest(Place home) { Address = home; } public Place Address { get; set; } }", "", "[MapProperty(\"Home\", \"Address\", Use = \"Own\")]")]
        [InlineData("a factory, and the whole behind the path", "public class Rest { public Place Address { get; set; } = new(); }", "Make(Owner f) => new() { Address = f.Home };", "[MapProperty<Owner, Rest>(\"Home\", \"Address\", Use = \"Own\")]")]
        [InlineData("a factory, and no such object", "public class Rest { public PlaceDto Address { get; set; } = new(); }", "Make(Owner f) => new();", "")]
        public void Nothing_is_said_of_an_object_that_is_not_the_sources(string what, string type, string factory, string behind)
        {
            ArgumentNullException.ThrowIfNull(factory);
            var mapper = factory.Length > 0
                ? $"[GenerateMap<Owner, Rest>] [MapConstructor<Owner, Rest>(nameof(Make))] [MapProperty<Owner, Rest>(\"Town\", \"Address.City\")] {behind} public partial class M {{ private static Rest {factory} {Own} }}"
                : $"[MapIgnoreSource(\"Second\")] public partial class M {{ {Path} {behind} public partial Rest Map(Owner f); {Own} }}";
            var source = Types + type + "\npublic class Owner { public string Town { get; set; } = \"town\"; public Place Home { get; set; } = new() { City = \"c\" }; public Place Second { get; set; } = new(); " +
                "public From More { get; set; } = new(); public string Kept { get; set; } = \"\"; }\n[DwarfMapper] " + mapper +
                "\npublic static class Probe { public static string Run() { var f = new Owner(); return new M().Map(f).Address.City + \",\" + f.Home.City; } }";
            Assert.Equal((what, ""), (what, string.Join("; ", Warnings(source))));
            Assert.Equal((what, "town,c"), (what, Run(source)));
        }

        private static string Followed(string advised)
        {
            return advised.Replace("Use = …", "Use = \"Own\"", StringComparison.Ordinal);
        }

        private static string Reading(string made)
        {
            return $"public static class Probe {{ public static string Run() {{ var m = new M(); var f = new From(); var a = {made}.Address; " +
                   "return a.City + \",\" + a.Zip + (f.Home.City == \"c\" && f.Address.City == \"ac\" ? \"\" : \" and the source holds \" + f.Home.City + \",\" + f.Address.City); } }";
        }

        private static string[] Errors(string source)
        {
            return Reported(source, DiagnosticSeverity.Error);
        }

        private static string[] Warnings(string source)
        {
            return Reported(source, DiagnosticSeverity.Warning);
        }

        private static string[] Reported(string source, DiagnosticSeverity atLeast)
        {
            return [.. GeneratorTestHarness.Run(source).Diagnostics.Where(d => d.Severity >= atLeast && d.Id != "DWARF078")
                .Select(d => d.Id + ": " + d.GetMessage(CultureInfo.InvariantCulture))];
        }

        private static string Run(string source)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.Empty(diagnostics.Concat(errors).Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id + ": " + d.GetMessage(CultureInfo.InvariantCulture)));
            return (string)assembly!.GetType("Demo.Probe")!.GetMethod("Run")!.Invoke(null, null)!;
        }
    }
}
