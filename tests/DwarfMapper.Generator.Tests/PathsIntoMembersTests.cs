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
    /// </summary>
    public class PathsIntoMembersTests
    {
        private const string Types = """
                                     #nullable enable
                                     using DwarfMapper;
                                     using System;
                                     namespace Demo;
                                     public class Place { public string City { get; set; } = "-"; public string Zip { get; set; } = "-"; }
                                     public class Villa : Place { }
                                     public class PlaceDto { public string City { get; set; } = "-"; public string Zip { get; set; } = "-"; }
                                     public class From
                                     {
                                         public string Town { get; set; } = "town"; public string Other { get; set; } = "other";
                                         public Place Home { get; set; } = new() { City = "c", Zip = "z" }; public Place Address { get; set; } = new() { City = "ac", Zip = "az" };
                                     }
                                     public class Taken { public Taken(Place address) { Address = address; } public Place Address { get; set; } }
                                     public class Field { public Field(Place address) { Address = address; } public Place Address; }
                                     public class Made { public Made(PlaceDto address) { Address = address; } public PlaceDto Address { get; set; } }
                                     public class Holder { public From Inner { get; set; } = new(); }
                                     public class HolderDto { public Taken Inner { get; set; } = null!; }

                                     """;

        private const string Path = "[MapProperty(\"Town\", \"Address.City\")]";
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

        /// <summary>An update builds nothing, so <c>required</c> asks nothing of it, and a member that is init-only it cannot set at all.</summary>
        [Fact]
        public void An_update_builds_nothing()
        {
            Assert.Equal("town,uz", Run(Types + $$"""
                public class To { public required PlaceDto Address { get; set; } }
                [DwarfMapper] public partial class M { {{Path}} public partial void Put(From f, To into); }
                public static class Probe { public static string Run() { var t = new To { Address = new() { Zip = "uz" } }; new M().Put(new From(), t); return t.Address.City + "," + t.Address.Zip; } }
                """));
            Assert.Equal(["DWARF045: unflatten target 'Address.City' is written into an object that is there, and 'Address' can be set only while its object is built (it is init-only); " +
                          "an update builds none, so leave the path out"],
                Errors(Types + $$"""
                    public class To { public PlaceDto Address { get; init; } = new(); }
                    [DwarfMapper] public partial class M { {{Path}} public partial void Put(From f, To into); }
                    """));
        }

        /// <summary>Nor does a map whose factory builds the object, and there the factory is the place.</summary>
        [Fact]
        public void A_factory_builds_it()
        {
            Assert.Equal(["DWARF045: unflatten target 'Address.City' is written into an object that is there, and 'Address' can be set only while its object is built (it is init-only); " +
                          "the factory builds it, so set the member there, and leave the path out"],
                Errors(Types + """
                    public class To { public PlaceDto Address { get; init; } = new(); }
                    [DwarfMapper] [GenerateMap<From, To>] [MapConstructor<From, To>(nameof(Make))] [MapProperty<From, To>("Town", "Address.City")]
                    public partial class M { private static To Make(From f) => new(); }
                    """));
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
            return [.. GeneratorTestHarness.Run(source).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error && d.Id != "DWARF078")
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
