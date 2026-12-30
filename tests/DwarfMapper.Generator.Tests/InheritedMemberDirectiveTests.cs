// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Loader;
using DwarfMapper.Generator.Registry;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     A directive on a member holds for the maps of a type whether the type declares the member, inherits it or overrides it.
    ///     A type that hosts its map read the members it declares itself and no other, and neither it nor the <c>[MapTo]</c>
    ///     registry asked what stands on the member that an override overrides; nothing said so (round 37, G-01).
    /// </summary>
    public class InheritedMemberDirectiveTests
    {
        private const string Head = """
                                    #nullable enable
                                    using System;
                                    using DwarfMapper;
                                    using DwarfMapper.Extensions;
                                    namespace Demo;
                                    public class In { public int Number { get; set; } = 7; public string Text { get; set; } = "t"; public string Full { get; set; } = "f"; public string? Maybe { get; set; } }
                                    public class Other { public string Text { get; set; } = "o"; public string Full { get; set; } = "g"; }
                                    public class Short { public string Text { get; set; } = "s"; }

                                    """;

        private const string OwnMethods = "internal static bool Never(In s) => false; internal static string Loud(string s) => s + \"!\"; ";

        // Where a directive on the member 'Text' stands, as seen from the type 'Out' that hosts the map.
        private static readonly Dictionary<string, string> Places = new(StringComparer.Ordinal)
        {
            ["its own member"] = "[GenerateMap<In, Out>] public class Out { § public string Text { get; set; } = \"x\"; " + OwnMethods + "}",
            ["a member of its base class"] = "public class Kin { § public string Text { get; set; } = \"x\"; } [GenerateMap<In, Out>] public class Out : Kin { " + OwnMethods + "}",
            ["a member of the base class of its base class"] =
                "public class Kin { § public string Text { get; set; } = \"x\"; } public class Mid : Kin { } [GenerateMap<In, Out>] public class Out : Mid { " + OwnMethods + "}",
            ["a member of a generic base class"] =
                "public class Kin<T> { § public T Text { get; set; } = default!; } [GenerateMap<In, Out>] public class Out : Kin<string> { public Out() { Text = \"x\"; } " + OwnMethods + "}",
            ["a field of its base class"] = "public class Kin { § public string Text = \"x\"; } [GenerateMap<In, Out>] public class Out : Kin { " + OwnMethods + "}",
            ["a member it overrides"] =
                "public class Kin { § public virtual string Text { get; set; } = \"y\"; } [GenerateMap<In, Out>] public class Out : Kin { public override string Text { get; set; } = \"x\"; " + OwnMethods + "}",
            ["a member that two classes override"] =
                "public class Kin { § public virtual string Text { get; set; } = \"y\"; } public class Mid : Kin { public override string Text { get; set; } = \"y\"; } " +
                "[GenerateMap<In, Out>] public class Out : Mid { public override string Text { get; set; } = \"x\"; " + OwnMethods + "}",
            ["a member that its base class overrides"] =
                "public class Kin { § public virtual string Text { get; set; } = \"y\"; } public class Mid : Kin { public override string Text { get; set; } = \"x\"; } " +
                "[GenerateMap<In, Out>] public class Out : Mid { " + OwnMethods + "}",
            ["an abstract member it implements"] =
                "public abstract class Kin { § public abstract string Text { get; set; } } [GenerateMap<In, Out>] public class Out : Kin { public override string Text { get; set; } = \"x\"; " + OwnMethods + "}"
        };

        private static readonly (string Directive, string Expected)[] Directives =
        [
            ("[MapIgnore]", "x"),
            ("[MapProperty(\"Full\")]", "f"),
            ("[MapProperty(\"Maybe\", NullSubstitute = \"s\")]", "s"),
            ("[MapProperty(\"Number\", StringFormat = \"D4\")]", "0007"),
            ("[MapProperty(\"Full\", When = nameof(Out.Never))]", "x"),
            ("[MapProperty(\"Full\", Use = nameof(Out.Loud))]", "f!")
        ];

        public static TheoryData<string, string, string> EveryPlaceAndDirective()
        {
            var data = new TheoryData<string, string, string>();
            foreach (var place in Places.Keys)
            foreach (var (directive, expected) in Directives)
                data.Add(place, directive, expected);
            return data;
        }

        [Theory]
        [MemberData(nameof(EveryPlaceAndDirective))]
        public void A_directive_holds_wherever_the_member_is_declared(string place, string directive, string expected)
        {
            Assert.Equal(expected, Run(Places[place].Replace("§", directive, StringComparison.Ordinal), "new In().ToOut().Text"));
        }

        [Fact]
        public void The_methods_a_directive_names_can_stand_beside_the_member()
        {
            Assert.Equal("f! x", Run("""
                                     public class Kin
                                     {
                                         [MapProperty("Full", Use = nameof(Loud))] public string Text { get; set; } = "x";
                                         [MapProperty("Full", When = nameof(Never))] public string Full { get; set; } = "x";
                                         internal static string Loud(string s) => s + "!";
                                         internal static bool Never(In s) => false;
                                     }
                                     [GenerateMap<In, Out>] public class Out : Kin { }
                                     """, "new In().ToOut().Text + \" \" + new In().ToOut().Full"));
        }

        /// <summary>The nearest class that has a method of that name is meant, the host first: what C# calls by the host's name.</summary>
        [Fact]
        public void A_method_of_the_host_is_nearer_than_one_beside_the_member()
        {
            Assert.Equal("f?", Run("public class Far { internal static string Loud(string s) => s + \"-\"; } " +
                                   "public class Kin : Far { [MapProperty(\"Full\", Use = \"Loud\")] public string Text { get; set; } = \"x\"; internal static string Loud(string s) => s + \"!\"; } " +
                                   "[GenerateMap<In, Out>] public class Out : Kin { internal static new string Loud(string s) => s + \"?\"; }", "new In().ToOut().Text"));
            Assert.Equal("f!", Run("public class Far { internal static string Loud(string s) => s + \"-\"; } " +
                                   "public class Kin : Far { [MapProperty(\"Full\", Use = \"Loud\")] public string Text { get; set; } = \"x\"; internal static new string Loud(string s) => s + \"!\"; } " +
                                   "[GenerateMap<In, Out>] public class Out : Kin { }", "new In().ToOut().Text"));
        }

        /// <summary>The method belongs to the member it is named for. That a base class has one that would fit another value converts nothing.</summary>
        [Fact]
        public void A_method_beside_the_member_converts_that_member_alone()
        {
            Assert.Equal("f! f", Run("public class Kin { [MapProperty(\"Full\", Use = nameof(Loud))] public string Text { get; set; } = \"x\"; public string Full { get; set; } = \"x\"; " +
                                     "internal static string Loud(string s) => s + \"!\"; internal static string Other(string s) => s + \"-\"; } [GenerateMap<In, Out>] public class Out : Kin { }",
                "new In().ToOut().Text + \" \" + new In().ToOut().Full"));
        }

        /// <summary>Of a value that something has to convert too: the method stays the one member's, and the other goes by the rule for its types.</summary>
        [Fact]
        public void A_method_beside_the_member_converts_no_other_value_of_its_type()
        {
            Assert.Equal("#7 8", Run("public class Row { public int Number { get; set; } = 7; public int Rest { get; set; } = 8; } " +
                                     "public class Kin { [MapProperty(\"Number\", Use = nameof(Show))] public string Label { get; set; } = \"x\"; public string Rest { get; set; } = \"x\"; internal static string Show(int n) => \"#\" + n; } " +
                                     "[GenerateMap<Row, Out>] public class Out : Kin { }",
                "new Row().ToOut().Label + \" \" + new Row().ToOut().Rest"));
        }

        /// <summary>A name that is a method's of none of these classes is reported as one on the host's own member is.</summary>
        [Theory]
        [InlineData("Use = \"Nowhere\"", "DWARF014")]
        [InlineData("When = \"Nowhere\"", "DWARF050")]
        public void A_method_that_no_class_has_is_reported(string names, string id)
        {
            var directive = "[MapProperty(\"Full\", " + names + ")] public string Text { get; set; } = \"x\"; ";
            var inherited = Assert.Single(Report("public class Kin { " + directive + "} [GenerateMap<In, Out>] public class Out : Kin { }"));

            Assert.StartsWith(id, inherited, StringComparison.Ordinal);
            Assert.Equal(Assert.Single(Report("[GenerateMap<In, Out>] public class Out { " + directive + "}")), inherited);
        }

        /// <summary>The mapper of the host is another class than the one the method is declared in, and cannot call every method of it.</summary>
        [Fact]
        public void A_method_beside_the_member_that_cannot_be_called_is_refused()
        {
            Assert.Contains(Report("public class Kin { [MapProperty(\"Full\", Use = nameof(Loud))] public string Text { get; set; } = \"x\"; protected static string Loud(string s) => s + \"!\"; } " +
                                   "[GenerateMap<In, Out>] public class Out : Kin { }"),
                report => report.StartsWith("DWARF122 at Loud: 'Out' hosts its maps", StringComparison.Ordinal));
        }

        /// <summary>The override is the nearer one: what stands on it holds, and what stands on the member it overrides does not.</summary>
        [Theory]
        [InlineData("[MapIgnore]", "[MapProperty(\"Full\")]", "f")]
        [InlineData("[MapProperty(\"Full\")]", "[MapIgnore]", "x")]
        [InlineData("[MapIgnore]", "[MapProperty(\"Text\")]", "t")]
        public void An_override_that_says_something_is_not_told_what_the_other_says(string overridden, string overriding, string expected)
        {
            Assert.Equal(expected, Run(
                "public class Kin { " + overridden + " public virtual string Text { get; set; } = \"y\"; } " +
                "[GenerateMap<In, Out>] public class Out : Kin { " + overriding + " public override string Text { get; set; } = \"x\"; }", "new In().ToOut().Text"));
        }

        [Fact]
        public void A_member_declared_new_is_judged_by_itself()
        {
            Assert.Equal("t", Run("public class Kin { [MapIgnore] public string Text { get; set; } = \"y\"; } " +
                                  "[GenerateMap<In, Out>] public class Out : Kin { public new string Text { get; set; } = \"x\"; }", "new In().ToOut().Text"));
        }

        /// <summary>What the host's class says of the pair is nearer than what a member it inherits says, and needs no change to that class.</summary>
        [Theory]
        [InlineData("[MapIgnore]", "[MapProperty<In, Out>(\"Text\", \"Text\")]", "t")]
        [InlineData("[MapIgnore]", "[MapProperty<In, Out>(\"Full\", \"Text\")]", "f")]
        [InlineData("[MapIgnore]", "[MapValue<Out>(\"Text\", \"v\")]", "v")]
        [InlineData("[MapProperty(\"Full\")]", "[MapProperty<In, Out>(\"Text\", \"Text\")]", "t")]
        [InlineData("[MapProperty(\"Full\")]", "[MapIgnore<Out>(\"Text\")]", "x")]
        [InlineData("[MapProperty(\"Full\")]", "[MapIgnore(\"Text\")]", "x")]
        [InlineData("[MapProperty(\"Full\")]", "[MapValue<Out>(\"Text\", \"v\")]", "v")]
        [InlineData("[MapProperty(\"Number\", StringFormat = \"D4\")]", "[MapProperty<In, Out>(\"Text\", \"Text\")]", "t")]
        [InlineData("[MapProperty(\"Maybe\", NullSubstitute = \"s\")]", "[MapProperty<In, Out>(\"Maybe\", \"Text\", NullSubstitute = \"z\")]", "z")]
        public void What_the_host_says_of_the_pair_holds_over_what_it_inherits(string inherited, string ofTheHost, string expected)
        {
            Assert.Equal(expected, Run("public class Kin { " + inherited + " public string Text { get; set; } = \"x\"; } " +
                                       "[GenerateMap<In, Out>] " + ofTheHost + " public class Out : Kin { }", "new In().ToOut().Text"));
        }

        [Theory]
        [InlineData("[GenerateMap<In, Out>] [GenerateMap<Other, Out>] public class Out { § }")]
        [InlineData("public class Kin { § } [GenerateMap<In, Out>] [GenerateMap<Other, Out>] public class Out : Kin { }")]
        public void One_directive_holds_for_every_map_of_the_host(string types)
        {
            ArgumentNullException.ThrowIfNull(types);
            Assert.Equal("f g", Run(types.Replace("§", "[MapProperty(\"Full\")] public string Text { get; set; } = \"x\";", StringComparison.Ordinal),
                "new In().ToOut().Text + \" \" + new Other().ToOut().Text"));
        }

        [Fact]
        public void Stacked_directives_on_an_inherited_member_go_by_the_pairs_of_the_host()
        {
            Assert.Equal("f x", Run("public class Kin { [MapProperty(\"Full\")] [MapIgnore] public string Text { get; set; } = \"x\"; } " +
                                    "[GenerateMap<In, Out>] [GenerateMap<Other, Out>] public class Out : Kin { }",
                "new In().ToOut().Text + \" \" + new Other().ToOut().Text"));
        }

        // ── a base class that says something of its own maps ───────────────────────────────────────────────────

        /// <summary>
        ///     One directive holds for every map into the class that declares the member, and into the types that inherit it. A name
        ///     that the source of this map has no member for is meant for the others.
        /// </summary>
        [Theory]
        [InlineData("[MapIgnore]", "In", "x")]
        [InlineData("[MapIgnore]", "Other", "x")]
        [InlineData("[MapProperty(\"Full\")]", "In", "f")]
        [InlineData("[MapProperty(\"Full\")]", "Other", "g")]
        [InlineData("[MapProperty(\"Full\")]", "Short", "s")]
        public void What_a_host_says_of_its_member_holds_for_the_hosts_derived_from_it(string directive, string source, string expected)
        {
            Assert.Equal(expected, Run("[GenerateMap<In, Kin>] public class Kin { " + directive + " public string Text { get; set; } = \"x\"; } " +
                                       "[GenerateMap<" + source + ", Out>] public class Out : Kin { }", "new " + source + "().ToOut().Text"));
        }

        /// <summary>Stacked directives go with the maps of the class they stand in, one each: the one from the same source is this one.</summary>
        [Theory]
        [InlineData("In", "f")]
        [InlineData("Other", "x")]
        [InlineData("Closer", "f")]
        public void Stacked_directives_of_a_host_go_by_the_source(string source, string expected)
        {
            Assert.Equal(expected, Run("public class Closer : In { } " +
                                       "[GenerateMap<In, Kin>] [GenerateMap<Other, Kin>] public class Kin { [MapProperty(\"Full\")] [MapIgnore] public string Text { get; set; } = \"x\"; } " +
                                       "[GenerateMap<" + source + ", Out>] public class Out : Kin { }", "new " + source + "().ToOut().Text"));
        }

        /// <summary>A source that has a map of its own there is meant by that one, whichever stands first, and not by the one for its base type.</summary>
        [Theory]
        [InlineData("[GenerateMap<Closer, Kin>] [GenerateMap<In, Kin>]", "f")]
        [InlineData("[GenerateMap<In, Kin>] [GenerateMap<Closer, Kin>]", "x")]
        public void The_map_from_the_very_source_is_nearer_than_one_from_its_base_type(string maps, string expected)
        {
            Assert.Equal(expected, Run("public class Closer : In { } " + maps + " public class Kin { [MapProperty(\"Full\")] [MapIgnore] public string Text { get; set; } = \"x\"; } " +
                                       "[GenerateMap<Closer, Out>] public class Out : Kin { }", "new Closer().ToOut().Text"));
        }

        /// <summary>Two maps from base types of the source fit alike.</summary>
        [Fact]
        public void Of_two_maps_from_base_types_of_the_source_neither_is_meant()
        {
            Assert.Equal([Untold("The directives on 'Kin.Text' are stacked for the maps into 'Kin', and which of them is meant for one from 'Closest' cannot be told", "Closest")],
                Report("public class Closer : In { } public class Closest : Closer { } [GenerateMap<In, Kin>] [GenerateMap<Closer, Kin>] public class Kin { [MapProperty(\"Full\")] [MapIgnore] public string Text { get; set; } = \"x\"; } " +
                       "[GenerateMap<Closest, Out>] public class Out : Kin { }"));
        }

        /// <summary>Directives that are not one for each map of their own class go with none of them there, and so with none that is derived from it.</summary>
        [Fact]
        public void Stacked_directives_that_their_own_class_cannot_place_are_not_placed_for_a_derived_host()
        {
            const string types = "[GenerateMap<In, Kin>] [GenerateMap<Other, Kin>] [GenerateMap<Short, Kin>] public class Kin { § public string Text { get; set; } = \"x\"; } [GenerateMap<In, Out>] public class Out : Kin { }";
            const string ofKin = "DWARF089 at MapProperty(\"Full\"): 'Text' carries 2 member-placement directives, but 'Kin' is the destination of 3 [GenerateMap<,>] pairs declared on it";

            var reports = Report(types.Replace("§", "[MapProperty(\"Full\")] [MapIgnore]", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(2, reports.Length);
            Assert.StartsWith(ofKin, reports[0], StringComparison.Ordinal);
            Assert.Equal(Untold("The directives on 'Kin.Text' are stacked for the maps into 'Kin', and which of them is meant for one from 'In' cannot be told", "In"), reports[1]);

            // None leaves the member out, so it goes by its own name and nothing is lost there.
            var names = types.Replace("§", "[MapProperty(\"Full\")] [MapProperty(\"Text\")]", StringComparison.Ordinal);
            Assert.StartsWith(ofKin, Assert.Single(Report(names)), StringComparison.Ordinal);
            Assert.Equal("t", GeneratorTestHarness.RunProbe(Source(names, "new In().ToOut().Text")));
        }

        [Fact]
        public void Stacked_names_of_a_host_say_nothing_of_a_source_it_has_no_map_for()
        {
            Assert.Equal("s", Run("[GenerateMap<In, Kin>] [GenerateMap<Other, Kin>] public class Kin { [MapProperty(\"Full\")] [MapProperty(\"Text\")] public string Text { get; set; } = \"x\"; } " +
                                  "[GenerateMap<Short, Out>] public class Out : Kin { }", "new Short().ToOut().Text"));
        }

        /// <summary>One of them leaves the member out, and nobody can tell whether it is meant for this map. The member is filled, and that is said.</summary>
        [Fact]
        public void Stacked_directives_of_a_host_that_leave_a_member_out_for_some_other_source_are_reported()
        {
            const string types = "[GenerateMap<In, Kin>] [GenerateMap<Other, Kin>] public class Kin { [MapProperty(\"Full\")] [MapIgnore] public string Text { get; set; } = \"x\"; } " +
                                 "[GenerateMap<Short, Out>] § public class Out : Kin { }";

            Assert.Equal([Untold("The directives on 'Kin.Text' are stacked for the maps into 'Kin', and which of them is meant for one from 'Short' cannot be told", "Short")],
                Report(types.Replace("§", "", StringComparison.Ordinal)));
            Assert.Empty(Report(types.Replace("§", "[MapIgnore<Out>(\"Text\")]", StringComparison.Ordinal)));
            Assert.Empty(Report(types.Replace("§", "[MapProperty<Short, Out>(\"Text\", \"Text\")]", StringComparison.Ordinal)));
        }

        /// <summary>
        ///     On the source of a <c>[MapTo]</c> a name is a destination's, so it is not followed here. Whether an ignore there is
        ///     meant for the map into the type as well, nobody can tell.
        /// </summary>
        [Fact]
        public void What_a_MapTo_source_says_of_its_member_is_not_said_of_the_map_into_a_derived_host()
        {
            const string types = "public class Away { public string Full { get; set; } = \"\"; } [MapTo(typeof(Away))] public class Kin { § public string Text { get; set; } = \"x\"; } " +
                                 "[GenerateMap<In, Out>] public class Out : Kin { }";
            Assert.Equal("t", Run(types.Replace("§", "[MapProperty(\"Full\")]", StringComparison.Ordinal), "new In().ToOut().Text"));

            const string silent = "public class Away { } [MapTo(typeof(Away))] public class Kin { [MapIgnore] public string Text { get; set; } = \"x\"; } [GenerateMap<In, Out>] § public class Out : Kin { }";
            Assert.Equal([Untold("The [MapIgnore] on 'Kin.Text' is about the maps out of 'Kin', which is the source of a [MapTo]", "In")], Report(silent.Replace("§", "", StringComparison.Ordinal)));
            Assert.Empty(Report(silent.Replace("§", "[MapIgnore<Out>(\"Text\")]", StringComparison.Ordinal)));
            Assert.Empty(Report(silent.Replace("§", "[MapProperty<In, Out>(\"Text\", \"Text\")]", StringComparison.Ordinal)));
        }

        /// <summary>A type with both is read by both, as a member of its own is.</summary>
        [Theory]
        [InlineData("[MapIgnore]", "x")]
        [InlineData("[MapProperty(\"Full\")]", "f")]
        public void What_a_type_says_that_is_both_holds_for_a_derived_host(string directive, string expected)
        {
            Assert.Equal(expected, Run("public class Away { public string Full { get; set; } = \"\"; } [MapTo(typeof(Away))] [GenerateMap<In, Kin>] public class Kin { " + directive +
                                       " public string Text { get; set; } = \"x\"; " + (directive == "[MapIgnore]" ? "public string Full { get; set; } = \"\";" : "") + " } " +
                                       "[GenerateMap<In, Out>] public class Out : Kin { }", "new In().ToOut().Text"));
        }

        // ── what cannot be followed ────────────────────────────────────────────────────────────────────────────

        /// <summary>The class serves many hosts. One whose source has no such member is told so, and what the others are told stands.</summary>
        [Fact]
        public void A_name_that_this_source_does_not_have_is_reported_at_the_host()
        {
            const string types = "public class Kin { [MapProperty(\"Full\")] public string Text { get; set; } = \"x\"; } " +
                                 "[GenerateMap<In, Out>] [GenerateMap<Short, Out>] § public class Out : Kin { }";

            Assert.Equal([Untold("[MapProperty(\"Full\")] on 'Kin.Text' names no member of 'Short'", "Short")], Report(types.Replace("§", "", StringComparison.Ordinal)));
            Assert.Equal("f s", Run(types.Replace("§", "[MapProperty<Short, Out>(\"Text\", \"Text\")]", StringComparison.Ordinal), "new In().ToOut().Text + \" \" + new Short().ToOut().Text"));
        }

        [Fact]
        public void A_path_is_followed_where_the_source_has_it()
        {
            const string types = "public class Inner { public string Deep { get; set; } = \"d\"; } public class Far { public Inner Way { get; set; } = new(); } " +
                                 "public class Kin { [MapProperty(\"Way.Deep\")] public string Text { get; set; } = \"x\"; } [GenerateMap<Far, Out>] public class Out : Kin { }";
            Assert.Equal("d", Run(types, "new Far().ToOut().Text"));
        }

        /// <summary>As many directives as the host has maps, or one. The class may serve another host that has as many, so it is said here, map by map.</summary>
        [Fact]
        public void A_count_that_does_not_go_with_the_pairs_of_the_host_is_reported_at_the_host()
        {
            const string types = "public class Kin { [MapProperty(\"Full\")] [MapIgnore] public string Text { get; set; } = \"x\"; } " +
                                 "[GenerateMap<In, Out>] [GenerateMap<Other, Out>] [GenerateMap<Short, Out>] § public class Out : Kin { }";

            const string reason = "2 directives are stacked on 'Kin.Text', and 'Out' declares 3 maps into itself";
            Assert.Equal([Untold(reason, "In"), Untold(reason, "Other"), Untold(reason, "Short")], Report(types.Replace("§", "", StringComparison.Ordinal)));
            Assert.Equal([Untold(reason, "Other"), Untold(reason, "Short")], Report(types.Replace("§", "[MapProperty<In, Out>(\"Full\", \"Text\")]", StringComparison.Ordinal)));
            Assert.Empty(Report(types.Replace("§", "[MapIgnore<Out>(\"Text\")]", StringComparison.Ordinal)));

            Assert.Equal([Untold("2 directives are stacked on 'Kin.Text', and 'Out' declares 1 map into itself", "In")],
                Report("public class Kin { [MapProperty(\"Full\")] [MapIgnore] public string Text { get; set; } = \"x\"; } [GenerateMap<In, Out>] public class Out : Kin { }"));
        }

        [Theory]
        [InlineData("[MapProperty(\"Full\", \"Text\")]", "DWARF089 at MapProperty(\"Full\", \"Text\"): [MapProperty] on 'Text' of the co-located host 'Out' was written with 2 arguments")]
        [InlineData("[MapIgnore(\"Text\")]", "DWARF089 at MapIgnore(\"Text\"): [MapIgnore(\"Text\")] on 'Text' of the co-located host 'Out' names a destination to exclude")]
        [InlineData("[MapProperty(null!)]", "DWARF089 at MapProperty(null!): [MapProperty] on 'Text' of the co-located host 'Out' names no source member")]
        public void The_form_for_a_method_is_refused_on_an_inherited_member_too(string directive, string expected)
        {
            var report = Assert.Single(Report("public class Kin { " + directive + " public string Text { get; set; } = \"x\"; } [GenerateMap<In, Out>] public class Out : Kin { }"));
            Assert.StartsWith(expected, report, StringComparison.Ordinal);
        }

        /// <summary>
        ///     Where the base class hosts maps, a directive that is not in the member form is reported for those, and no map follows
        ///     it. It is not reported again for every host derived from it.
        /// </summary>
        [Fact]
        public void What_the_base_class_reports_itself_is_not_reported_again()
        {
            const string types = "[GenerateMap<In, Kin>] public class Kin { [MapIgnore(\"Text\")] public string Text { get; set; } = \"x\"; } [GenerateMap<In, Out>] public class Out : Kin { }";
            Assert.StartsWith("DWARF089 at MapIgnore(\"Text\"): [MapIgnore(\"Text\")] on 'Text' of the co-located host 'Kin'", Assert.Single(Report(types)), StringComparison.Ordinal);
        }

        /// <summary>A class that maps other types says nothing with the members it inherits, and what they say is not for it.</summary>
        [Fact]
        public void A_host_that_is_no_destination_is_told_nothing_of_its_inherited_members()
        {
            Assert.Empty(Report("public class Kin { [MapProperty(\"Full\")] public string Text { get; set; } = \"x\"; } [GenerateMap<Short, Other2>] public class Out : Kin { } " +
                                "public class Other2 { public string Text { get; set; } = \"\"; }"));
        }

        /// <summary>A member the map cannot reach is not mapped, and one a class hides is not the one its name means.</summary>
        [Fact]
        public void A_member_that_no_map_can_reach_says_nothing()
        {
            Assert.Empty(Report("public class Kin { [MapProperty(\"Nowhere\")] private string Hidden { get; set; } = \"\"; [MapProperty(\"Nowhere\")] public string Text { get; set; } = \"\"; public string Read() => Hidden; } " +
                                "[GenerateMap<In, Out>] public class Out : Kin { public new string Text { get; set; } = \"\"; }"));
        }

        // ── a base class of another assembly ───────────────────────────────────────────────────────────────────

        /// <summary>The directive has no place in this source, so what is wrong with it is said at the host.</summary>
        [Fact]
        public void A_base_class_of_another_assembly_is_read_as_well()
        {
            const string library = "using DwarfMapper; namespace Lib; public class Kin { [MapIgnore] public string Text { get; set; } = \"x\"; [MapProperty(\"Full\")] public string Full2 { get; set; } = \"\"; " +
                                   "[MapProperty(\"Full\", \"Wrong\")] public string Full { get; set; } = \"\"; }";
            var (reports, answer) = RunWith(library, "[GenerateMap<In, Out>] public class Out : Lib.Kin { }", "new In().ToOut().Text + \" \" + new In().ToOut().Full2 + \" \" + new In().ToOut().Full");

            Assert.StartsWith("DWARF089 at Out: [MapProperty] on 'Full' of the co-located host 'Out' was written with 2 arguments", Assert.Single(reports), StringComparison.Ordinal);
            Assert.Equal("x f f", answer);
        }

        // ── the [MapTo] registry ───────────────────────────────────────────────────────────────────────────────

        /// <summary>The registry read the members a source inherits, and not what stands on one that the source overrides.</summary>
        [Theory]
        [InlineData("§", "[MapTo(typeof(To))]", "new Src().ToTo().")]
        [InlineData("[MapTo(typeof(BoxTo))] public class Box { public Src Held { get; set; } = new(); } public class BoxTo { public To Held { get; set; } = new(); } §", "", "new Box().ToBoxTo().Held.")]
        public void A_directive_on_an_overridden_member_holds_in_the_registry_too(string around, string mapTo, string made)
        {
            ArgumentNullException.ThrowIfNull(around);
            var types = around.Replace("§",
                "public class Kin { [MapProperty(\"Real\")] public virtual string Text { get; set; } = \"y\"; [MapIgnore] public virtual string Real { get; set; } = \"y\"; } " +
                mapTo + " public class Src : Kin { public override string Text { get; set; } = \"t\"; public override string Real { get; set; } = \"r\"; } public class To { public string Real { get; set; } = \"\"; }",
                StringComparison.Ordinal);
            Assert.Equal("t", Run(types, made + "Real"));
        }

        /// <summary>An override that is silent does not make a statement about the map into its base class one about this map.</summary>
        [Fact]
        public void What_a_host_says_of_the_map_into_itself_is_not_said_of_an_override_in_the_registry()
        {
            Assert.Equal("t", Run("""
                                  [GenerateMap<In, Kin>] public class Kin { [MapProperty("Full")] public virtual string Text { get; set; } = "y"; }
                                  public class Src : Kin { public override string Text { get; set; } = "t"; }
                                  [MapTo(typeof(BoxTo))] public class Box { public Src Held { get; set; } = new(); }
                                  public class BoxTo { public To Held { get; set; } = new(); }
                                  public class To { public string Text { get; set; } = ""; }
                                  """, "new Box().ToBoxTo().Held.Text"));
        }

        /// <summary>The report of a directive that is not followed: where, why, and what the host can say instead.</summary>
        private static string Untold(string reason, string source)
        {
            return "DWARF089 at Out: " + reason + ", so the map from '" + source + "' into 'Out' goes by the member's own name. Say on 'Out' what holds for it: " +
                   "[MapIgnore<Out>(\"Text\")], or [MapProperty<" + source + ", Out>(\"<source>\", \"Text\")].";
        }

        private static string Source(string types, string read)
        {
            return Head + types + "\npublic static class Probe { public static string Run() => " + read + "; }";
        }

        /// <summary>What the map gives, where nothing is reported.</summary>
        private static string Run(string types, string read)
        {
            Assert.Empty(Report(types));
            return GeneratorTestHarness.RunProbe(Source(types, read));
        }

        private static IReadOnlyList<string> Report(string types)
        {
            return RunWith(null, types, "\"\"").Reports;
        }

        /// <summary>
        ///     Compiles <paramref name="types" />, beside a library if one is given, and answers what is refused, where, and what the
        ///     probe gives. What a conversion has to say of itself is not asked here.
        /// </summary>
        private static (IReadOnlyList<string> Reports, string? Answer) RunWith(string? library, string types, string read)
        {
            var compilation = GeneratorTestHarness.BuildCompilation("InheritedMember_" + Guid.NewGuid().ToString("N"), Source(types, read), NullableContextOptions.Enable);
            byte[]? libraryImage = null;
            if (library is not null)
            {
                using var ms = new MemoryStream();
                Assert.True(GeneratorTestHarness.BuildCompilation("InheritedMemberLibrary", library).Emit(ms).Success);
                libraryImage = ms.ToArray();
                compilation = compilation.AddReferences(MetadataReference.CreateFromImage(libraryImage));
            }

            CSharpGeneratorDriver.Create(new DwarfGenerator(), new MapToGenerator()).RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
            var reports = diagnostics.Where(d => d.Id == "DWARF089" || d.Severity == DiagnosticSeverity.Error)
                                     .Select(d => d.Id + " at " + At(d) + ": " + d.GetMessage(CultureInfo.InvariantCulture))
                                     .ToArray();
            using var image = new MemoryStream();
            var emitted = output.Emit(image);
            if (libraryImage is null || !emitted.Success)
            {
                return (reports, null);
            }

            // One context for the two, or the second would not find the first.
            var context = new AssemblyLoadContext(compilation.AssemblyName, true);
            using var first = new MemoryStream(libraryImage);
            context.LoadFromStream(first);
            image.Position = 0;
            return (reports, context.LoadFromStream(image).GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null) as string);

            string At(Diagnostic diagnostic)
            {
                var span = diagnostic.Location.SourceSpan;
                return compilation.SyntaxTrees.Single().ToString()[span.Start..span.End];
            }
        }
    }
}
