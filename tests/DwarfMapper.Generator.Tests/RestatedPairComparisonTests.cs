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
    ///     What <c>[RestatesBase]</c> compares: every member the base pair maps or ignores, whoever sets it, in each of the
    ///     maps the pair has.
    /// </summary>
    /// <remarks>
    ///     The check read the list of assigned members alone (round 37, M-06). A pair of positional records passed whatever it
    ///     did, and a member assigned by one map and handed to a constructor by the other was "not mapped". A second map of the
    ///     base pair, an <c>Update</c> beside a <c>Map</c>, made the pair ambiguous with itself (M-07).
    /// </remarks>
    public class RestatedPairComparisonTests
    {
        private const string Sources = """
                                       using System;
                                       using System.Collections.Generic;
                                       using System.Collections.Immutable;
                                       using DwarfMapper;
                                       namespace Demo;
                                       public class Part { public string City { get; set; } = ""; }
                                       public class PartDto { public string City { get; set; } = ""; }
                                       public class Command
                                       {
                                           public string Raw { get; set; } = "";
                                           public string Text { get; set; } = "";
                                           public string? Maybe { get; set; }
                                           public int Number { get; set; }
                                           public int? MaybeNumber { get; set; }
                                           public Part Place { get; set; } = new();
                                           public List<int> Items { get; set; } = new();
                                           public IReadOnlyList<string> Names { get; set; } = new List<string>();
                                           public int[] Numbers { get; set; } = new int[0];
                                           public ImmutableArray<int> Frozen { get; set; }
                                           public DayOfWeek Day { get; set; }
                                           public Command? Parent { get; set; }
                                       }
                                       public class AliasCommand : Command { public string Alias { get; set; } = ""; }

                                       """;

        private const string Helpers = "private static string Clean(string raw) => raw.Trim();";

        /// <summary>Who sets <c>Text</c> in the target of the base pair, and who in the target of the derived one.</summary>
        private static readonly Dictionary<string, string> Setters = new(StringComparer.Ordinal)
        {
            ["assigned, assigned"] = "public class Dto { public string Text { get; set; } = \"\"; } " +
                                     "public class AliasDto : Dto { public string Alias { get; set; } = \"\"; }",
            ["assigned, constructor"] = "public class Dto { public string Text { get; set; } = \"\"; } " +
                                        "public class AliasDto : Dto { public AliasDto(string text, string alias) { Text = text; Alias = alias; } public string Alias { get; } }",
            ["initializer, constructor"] = "public class Dto { public string Text { get; init; } = \"\"; } " +
                                           "public class AliasDto : Dto { public AliasDto(string text, string alias) { Text = text; Alias = alias; } public string Alias { get; } }",
            ["constructor, assigned"] = "public class Dto { protected Dto() { } public Dto(string text) { Text = text; } public string Text { get; set; } = \"\"; } " +
                                        "public class AliasDto : Dto { public string Alias { get; set; } = \"\"; }",
            ["constructor, constructor"] = "public class Dto { public Dto(string text) { Text = text; } public string Text { get; } } " +
                                           "public class AliasDto : Dto { public AliasDto(string text, string alias) : base(text) { Alias = alias; } public string Alias { get; } }",
            ["constructor, constructor of another spelling"] = "public class Dto { public Dto(string text) { Text = text; } public string Text { get; } } " +
                                                               "public class AliasDto : Dto { public AliasDto(string Text, string alias) : base(Text) { Alias = alias; } public string Alias { get; } }",
            ["constructor over a field, constructor"] = "public class Dto { private readonly string text; public Dto(string text) { this.text = text; } public string Text => text; } " +
                                                        "public class AliasDto : Dto { public AliasDto(string text, string alias) : base(text) { Alias = alias; } public string Alias { get; } }",
            ["assigned, constructor beside a field"] = "public class Dto { public string Text { get; set; } = \"\"; } " +
                                                       "public class AliasDto : Dto { public readonly string text; public AliasDto(string text, string alias) { this.text = text; Text = text; Alias = alias; } public string Alias { get; } }",
            ["record, record"] = "public record Dto(string Text); public record AliasDto(string Text, string Alias) : Dto(Text);",
            ["required, constructor and initializer"] = "public class Dto { public required string Text { get; set; } } " +
                                                        "public class AliasDto : Dto { public AliasDto(string text, string alias) { Text = text; Alias = alias; } public string Alias { get; } }"
        };

        public static TheoryData<string> WhoSets()
        {
            var rows = new TheoryData<string>();
            foreach (var setter in Setters.Keys)
                rows.Add(setter);
            return rows;
        }

        [Theory]
        [MemberData(nameof(WhoSets))]
        public void A_converter_that_is_not_restated_is_reported_whoever_sets_the_member(string setters)
        {
            var drift = Assert.Single(Drifts(Declared(Setters[setters], "[MapProperty(\"Raw\", \"Text\", Use = nameof(Clean))]", "[MapProperty(\"Raw\", \"Text\")]")));

            Assert.Contains("declares [RestatesBase] but maps Text differently from the base pair. The base pair", drift, StringComparison.Ordinal);
            // By the member's name: a parameter is called what its author likes, and Overrides has to name the member.
            Assert.Contains("Overrides = new[] { \"Text\" }", drift, StringComparison.Ordinal);
        }

        [Theory]
        [MemberData(nameof(WhoSets))]
        public void A_faithful_restatement_is_none_whoever_sets_the_member(string setters)
        {
            Assert.Empty(Drifts(Declared(Setters[setters], "[MapProperty(\"Raw\", \"Text\", Use = nameof(Clean))]", "[MapProperty(\"Raw\", \"Text\", Use = nameof(Clean))]")));
        }

        [Theory]
        [MemberData(nameof(WhoSets))]
        public void An_override_exempts_the_member_whoever_sets_it(string setters)
        {
            Assert.Empty(Drifts(Declared(Setters[setters], "[MapProperty(\"Raw\", \"Text\", Use = nameof(Clean))]", "[MapProperty(\"Raw\", \"Text\")]", "(Overrides = new[] { \"Text\" })")));
        }

        /// <summary>A member's type in both targets, its name, and what both pairs say about it.</summary>
        public static TheoryData<string, string, string> Values => new()
        {
            { "string", "Text", "" },
            { "string", "Maybe", "" },
            { "string", "Maybe", "[MapProperty(\"Maybe\", \"Maybe\", NullSubstitute = \"none\")]" },
            { "int", "MaybeNumber", "" },
            { "int?", "MaybeNumber", "" },
            { "long", "Number", "" },
            { "string", "Number", "[MapProperty(\"Number\", \"Number\", StringFormat = \"D3\")]" },
            { "PartDto", "Place", "" },
            { "Part", "Place", "" },
            { "int[]", "Items", "" },
            { "IReadOnlyList<string>", "Names", "[MapShare(\"Names\")]" },
            { "uint[]", "Numbers", "[Reinterpret(\"Numbers\")]" },
            { "ImmutableArray<int>", "Frozen", "" },
            { "string", "Day", "" },
            { "string", "City", "[MapProperty(\"Place.City\", \"City\")]" }
        };

        /// <summary>
        ///     One value is one mapping, whether an initializer writes it or a constructor takes it: what is said about the value
        ///     has to be the same for both, whatever makes it.
        /// </summary>
        [Theory]
        [MemberData(nameof(Values))]
        public void A_value_an_initializer_writes_is_the_one_a_constructor_takes(string type, string member, string directive)
        {
            ArgumentNullException.ThrowIfNull(member);
            var parameter = char.ToLowerInvariant(member[0]) + member[1..];
            var targets = $$"""
                            public class Dto { public {{type}} {{member}} { get; set; } = default!; }
                            public class AliasDto : Dto { public AliasDto({{type}} {{parameter}}, string alias) { {{member}} = {{parameter}}; Alias = alias; } public string Alias { get; } }
                            """;

            Assert.Empty(Drifts(Declared(targets, directive, directive)));
        }

        /// <summary>The same for a map that fills an object and one that makes it, where a pair has only the one kind.</summary>
        [Theory]
        [MemberData(nameof(Values))]
        public void A_value_an_update_writes_is_the_one_a_new_object_gets(string type, string member, string directive)
        {
            var targets = $"public class Dto {{ public {type} {member} {{ get; set; }} = default!; }} public class AliasDto : Dto {{ public string Alias {{ get; set; }} = \"\"; }}";

            Assert.Empty(Drifts(Mapper(targets, $"{directive} public partial void Update(Command c, Dto d); {directive} public partial AliasDto Map(AliasCommand c);")));
            Assert.Empty(Drifts(Mapper(targets, $"{directive} public partial Dto Map(Command c); {directive} public partial void Update(AliasCommand c, AliasDto d);")));
        }

        /// <summary>The map of the base pair calls itself and the one of the derived pair calls it: one map for the member in both.</summary>
        [Theory]
        [InlineData("")]
        [InlineData("(OnCycle = OnCycleStrategy.SetNull)")]
        [InlineData("(ReferenceHandling = ReferenceHandlingStrategy.Preserve)")]
        public void A_member_that_leads_back_to_the_base_map_is_none_in_the_derived_one(string options)
        {
            var source = Declared("public class Dto { public Dto? Parent { get; set; } } public class AliasDto : Dto { public string Alias { get; set; } = \"\"; }", "", "")
                .Replace("[DwarfMapper]", "[DwarfMapper" + options + "]", StringComparison.Ordinal);

            Assert.Empty(Drifts(source));
            // Preserve writes a second map of the base pair for the member. It has the directives of the first, and no name to go by.
            Assert.Empty(Drifts(source.Replace("AliasDto Map(", "AliasDto ToAlias(", StringComparison.Ordinal)));
        }

        /// <summary>A flattened graph fills a member as any directive does. A map that a member names with Use has a walk of its own.</summary>
        [Theory]
        [InlineData("", "")]
        [InlineData("", "[MapProperty(\"One\", \"One\", Use = nameof(Flat))] public partial BoxDto Open(Box b);")]
        [InlineData("[MapDerivedType<Node, NodeDto>]", "")]
        [InlineData("[MapDerivedType<Node, NodeDto>]", "[MapProperty(\"One\", \"One\", Use = nameof(Flat))] public partial BoxDto Open(Box b);")]
        public void A_member_a_flattened_graph_fills_is_compared(string arms, string named)
        {
            const string Targets = "public class Node { public int Id { get; set; } public List<Node> Children { get; set; } = new(); } public class NodeDto { public int Id { get; set; } } " +
                                   "public class Tree { public Node? Root { get; set; } public List<NodeDto> Nodes { get; set; } = new(); } public class Oak : Tree { public string Alias { get; set; } = \"\"; } " +
                                   "public class TreeDto { public List<NodeDto> Nodes { get; set; } = new(); } public class OakDto : TreeDto { public string Alias { get; set; } = \"\"; } " +
                                   "public class Box { public Tree One { get; set; } = new(); } public class BoxDto { public TreeDto One { get; set; } = new(); }";
            var flattened = "[FlattenGraph(\"Root\", \"Nodes\")] " + arms;

            Assert.Empty(Drifts(Trees(flattened)));
            Assert.Contains("maps Nodes differently", Assert.Single(Drifts(Trees(""))), StringComparison.Ordinal);

            string Trees(string ofTheDerived) => Mapper(Targets, $"{flattened} public partial TreeDto Flat(Tree t); {ofTheDerived} public partial OakDto Map(Oak o); {named}")
                .Replace("RestatesBase<AliasCommand, AliasDto>", "RestatesBase<Oak, OakDto>", StringComparison.Ordinal);
        }

        /// <summary>A member that leads back to the source type is marked for another check, against each pair's own source type.</summary>
        [Fact]
        public void An_argument_that_leads_back_to_the_source_is_compared_by_its_value()
        {
            var source = Declared("public record Dto(Command? Parent); public record AliasDto(Command? Parent, string Alias) : Dto(Parent);", "", "")
                .Replace("[DwarfMapper]", "[DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]", StringComparison.Ordinal);

            Assert.Empty(Drifts(source));
        }

        [Fact]
        public void A_parameter_that_sets_no_member_is_known_by_its_own_name()
        {
            const string Targets = "public class Dto { public Dto(string wording) { Held = wording; } public string Held { get; } } " +
                                   "public class AliasDto : Dto { public AliasDto(string wording, string alias) : base(wording) { Alias = alias; } public string Alias { get; } }";

            var drift = Assert.Single(Drifts(Declared(Targets, "[MapProperty(\"Raw\", \"wording\", Use = nameof(Clean))]", "[MapProperty(\"Raw\", \"wording\")]")));

            Assert.Contains("maps wording differently from the base pair", drift, StringComparison.Ordinal);
            Assert.Empty(Drifts(Declared(Targets, "[MapProperty(\"Raw\", \"wording\", Use = nameof(Clean))]", "[MapProperty(\"Raw\", \"wording\", Use = nameof(Clean))]")));
        }

        /// <summary>Of another type it takes another value, as a redeclared member does.</summary>
        [Fact]
        public void A_parameter_that_sets_no_member_and_changes_its_type_is_exempt()
        {
            const string Targets = "public class Dto { public Dto(string wording) { Held = wording; } public string Held { get; } } " +
                                   "public class AliasDto : Dto { public AliasDto(int wording, string alias) : base(\"\") { Alias = alias; } public string Alias { get; } }";

            Assert.Empty(Drifts(Declared(Targets, "[MapProperty(\"Raw\", \"wording\")]", "[MapProperty(\"Number\", \"wording\")]")));
        }

        /// <summary>One type under the name in some constructor of each is enough: which of them a map calls is not told.</summary>
        [Fact]
        public void A_parameter_that_sets_no_member_is_compared_whichever_constructor_stands_first()
        {
            const string Targets = "public class Dto { public Dto(int wording, int nowhere) { Held = \"\"; } public Dto(string wording) { Held = wording; } public string Held { get; } } " +
                                   "public class AliasDto : Dto { public AliasDto(string wording, string alias) : base(wording) { Alias = alias; } public string Alias { get; } }";

            Assert.Contains("maps wording differently",
                Assert.Single(Drifts(Declared(Targets, "[MapProperty(\"Raw\", \"wording\", Use = nameof(Clean))]", "[MapProperty(\"Raw\", \"wording\")]"))),
                StringComparison.Ordinal);
        }

        /// <summary>A member spelled like the parameter is the one it sets, where another differs in case only.</summary>
        [Fact]
        public void A_parameter_is_known_by_the_member_of_its_own_spelling()
        {
            const string Targets = "public class Dto { public Dto(string text) { this.text = text; } public string Text { get; set; } = \"\"; public string text { get; } } " +
                                   "public class AliasDto : Dto { public AliasDto(string text, string alias) : base(text) { Alias = alias; } public string Alias { get; } }";

            var drift = Assert.Single(Drifts(Declared(Targets, "[MapProperty(\"Raw\", \"text\", Use = nameof(Clean))]", "[MapProperty(\"Raw\", \"text\")]")));

            Assert.Contains("maps text differently from the base pair", drift, StringComparison.Ordinal);
        }

        /// <summary>A <c>required</c> member that a parameter sets as well is written last by the initializer, and that value stays.</summary>
        [Fact]
        public void Of_two_values_for_one_member_the_one_that_stays_is_compared()
        {
            const string Targets = "public class Dto { public Dto(int number) { Number = \"\"; } public required string Number { get; set; } } " +
                                   "public class AliasDto : Dto { public AliasDto() : base(0) { } public string Alias { get; set; } = \"\"; }";

            Assert.Empty(Drifts(Declared(Targets, "", "")));
            // Whatever makes it: the parameter takes the number, and the member what the mapper's own method writes of it.
            Assert.Empty(Drifts(Declared(Targets, "", "").Replace(Helpers, Helpers + " private static string Mask(int number) => \"#\" + number;", StringComparison.Ordinal)));
        }

        /// <summary>What a mapper-wide option does with a null is a part of the mapping, and a constructor cannot skip one.</summary>
        [Fact]
        public void A_null_that_one_target_skips_and_the_other_is_given_is_a_difference()
        {
            var source = Declared(
                    "public class Dto { public string? Maybe { get; set; } = \"kept\"; } public class AliasDto : Dto { public AliasDto(string? maybe, string alias) { Maybe = maybe; Alias = alias; } public string Alias { get; } }",
                    "",
                    "")
                .Replace("[DwarfMapper]", "[DwarfMapper(SkipNullSourceMembers = true)]", StringComparison.Ordinal);

            Assert.Contains("maps Maybe differently", Assert.Single(Drifts(source)), StringComparison.Ordinal);
        }

        [Fact]
        public void A_member_put_together_from_a_dotted_target_is_compared()
        {
            const string Targets = "public class Dto { public Part Site { get; set; } = new(); } public class AliasDto : Dto { public string Alias { get; set; } = \"\"; }";
            const string Restated = "[MapProperty(\"Raw\", \"Site.City\", Use = nameof(Clean))]";

            Assert.Contains("maps Site.City differently from the base pair", Assert.Single(Drifts(Declared(Targets, Restated, "[MapProperty(\"Raw\", \"Site.City\")]"))), StringComparison.Ordinal);
            Assert.Empty(Drifts(Declared(Targets, Restated, Restated)));
        }

        /// <summary>Another object under the same name, with a member of the same name: two different members, as for a plain one.</summary>
        [Fact]
        public void A_dotted_target_of_a_redeclared_member_is_exempt()
        {
            const string Targets = "public class Dto { public Part Site { get; set; } = new(); } " +
                                   "public class AliasDto : Dto { public new PartDto Site { get; set; } = new(); public string Alias { get; set; } = \"\"; }";

            Assert.Empty(Drifts(Declared(Targets, "[MapProperty(\"Raw\", \"Site.City\", Use = nameof(Clean))]", "[MapProperty(\"Raw\", \"Site.City\")]")));
        }

        /// <summary>An ignore is configuration like any other: a derived pair that forgets it maps the member again.</summary>
        [Theory]
        [InlineData("public class Dto { public string Text { get; set; } = \"\"; } public class AliasDto : Dto { public string Alias { get; set; } = \"\"; }")]
        [InlineData("public record Dto(string Text = \"\"); public record AliasDto(string Text, string Alias) : Dto(Text);")]
        public void An_ignore_that_is_not_restated_is_reported(string targets)
        {
            const string Ignore = "[MapIgnore(\"Text\")]";
            var drift = Assert.Single(Drifts(Declared(targets, Ignore, "")));

            Assert.Contains("declares [RestatesBase] but maps Text, which the base pair ignores. The base pair", drift, StringComparison.Ordinal);
            Assert.Contains("Overrides = new[] { \"Text\" }", drift, StringComparison.Ordinal);
            Assert.Empty(Drifts(Declared(targets, Ignore, "", "(Overrides = new[] { \"Text\" })")));
        }

        [Fact]
        public void An_ignore_scoped_to_the_base_pair_has_to_be_restated_too()
        {
            const string Targets = "public class Dto { public string Text { get; set; } = \"\"; public int Number { get; set; } } public class AliasDto : Dto { public string Alias { get; set; } = \"\"; }";

            var drift = Assert.Single(Drifts(Generated(Targets, "[MapIgnore<Dto>(\"Text\")] [MapIgnore<Dto>(\"Number\")]")));

            Assert.Contains("but maps Number, Text, which the base pair ignores.", drift, StringComparison.Ordinal);
            Assert.Empty(Drifts(Generated(Targets, "[MapIgnore<Dto>(\"Text\")] [MapIgnore<AliasDto>(\"Text\")]")));
            Assert.Empty(Drifts(Generated(Targets, "[MapIgnore(\"Text\")]")));
        }

        /// <summary>It leaves nothing out of the base pair, and is reported for that.</summary>
        [Fact]
        public void An_ignore_that_names_no_member_of_the_base_target_is_none_to_restate()
        {
            Assert.Empty(Drifts(Declared(Plain, "[MapIgnore(\"Alias\")]", "")));
        }

        [Fact]
        public void An_ignored_member_the_derived_target_redeclares_is_exempt()
        {
            const string Targets = "public class Dto { public string Number { get; set; } = \"\"; } public class AliasDto : Dto { public new int Number { get; set; } public string Alias { get; set; } = \"\"; }";

            Assert.Empty(Drifts(Declared(Targets, "[MapIgnore(\"Number\")]", "")));
        }

        /// <summary>Every kind of drift has a part of the sentence, and what is named first is what an override would name.</summary>
        [Fact]
        public void The_three_kinds_of_drift_are_told_apart()
        {
            const string Targets = "public class Dto { public string Text { get; set; } = \"\"; public int Number { get; set; } public string Raw { get; set; } = \"\"; } " +
                                   "public class AliasDto : Dto { public string Alias { get; set; } = \"\"; }";

            var drift = Assert.Single(Drifts(Declared(Targets,
                "[MapProperty(\"Raw\", \"Text\", Use = nameof(Clean))] [MapIgnore(\"Raw\")]",
                "[MapProperty(\"Raw\", \"Text\")] [MapIgnore(\"Number\")]")));

            Assert.Contains("but maps Text differently from the base pair, and it does not map Number, which the base pair maps, and it maps Raw, which the base pair ignores. The base pair",
                drift,
                StringComparison.Ordinal);
            Assert.Contains("Overrides = new[] { \"Text\" }", drift, StringComparison.Ordinal);
        }

        private const string Plain = "public class Dto { public string Text { get; set; } = \"\"; } public class AliasDto : Dto { public string Alias { get; set; } = \"\"; }";

        private const string Cleaned = "[MapProperty(\"Raw\", \"Text\", Use = nameof(Clean))]";

        private const string Copied = "[MapProperty(\"Raw\", \"Text\")]";

        private const string Ignored = "[MapIgnore(\"Text\")]";

        /// <summary>An <c>Update</c> beside a <c>Map</c> is a second map of one pair, and each has directives of its own.</summary>
        [Fact]
        public void A_map_is_compared_with_the_one_of_its_own_kind()
        {
            var faithful = Mapper(Plain,
                $"{Cleaned} public partial Dto Map(Command c); {Copied} public partial void Update(Command c, Dto d); " +
                $"{Copied} public partial void Update(AliasCommand c, AliasDto d); {Cleaned} public partial AliasDto Map(AliasCommand c);");

            Assert.Empty(Drifts(faithful));
        }

        [Fact]
        public void The_second_map_of_a_derived_pair_is_checked_too()
        {
            var source = Mapper(Plain,
                $"{Cleaned} public partial Dto Map(Command c); {Cleaned} public partial void Update(Command c, Dto d); " +
                $"{Cleaned} public partial AliasDto Map(AliasCommand c); {Copied} public partial void Update(AliasCommand c, AliasDto d);");

            Assert.Contains("but maps Text differently from the base pair. The base pair", Assert.Single(Drifts(source)), StringComparison.Ordinal);
        }

        /// <summary>An override names it once too. How it drifts in the second map is the next report, when the first is settled.</summary>
        [Theory]
        [InlineData(Cleaned, Cleaned, Copied, Copied, "but maps Text differently from the base pair. The base pair")]
        [InlineData(Cleaned, Cleaned, Copied, Ignored, "but maps Text differently from the base pair. The base pair")]
        [InlineData(Cleaned, Cleaned, Ignored, Copied, "but does not map Text, which the base pair maps. The base pair")]
        [InlineData(Ignored, Cleaned, Cleaned, Copied, "but maps Text, which the base pair ignores. The base pair")]
        public void A_member_both_maps_of_a_pair_drift_in_is_named_once(string map, string update, string ofTheDerived, string updateOfTheDerived, string expected)
        {
            var source = Mapper(Plain,
                $"{map} public partial Dto Map(Command c); {update} public partial void Update(Command c, Dto d); " +
                $"{ofTheDerived} public partial AliasDto Map(AliasCommand c); {updateOfTheDerived} public partial void Update(AliasCommand c, AliasDto d);");

            Assert.Contains(expected, Assert.Single(Drifts(source)), StringComparison.Ordinal);
        }

        /// <summary>What a map does goes before what it is called: an update named as the base pair's create map restates its update.</summary>
        [Theory]
        [InlineData("public partial void Fill(Command c, Dto d);", "public partial void Map(AliasCommand c, AliasDto d);")]
        [InlineData("public partial void Fill(Command c, Dto d);", "public partial void Apply(AliasCommand c, AliasDto d);")]
        [InlineData("public partial Dto Numbered(Command c, int number);", "public partial AliasDto Map(AliasCommand c, int number);")]
        [InlineData("public partial Dto Numbered(Command c, int number);", "public partial AliasDto Create(AliasCommand c, int number);")]
        public void The_kind_of_a_map_goes_before_its_name(string ofTheBase, string ofTheDerived)
        {
            const string Targets = "public class Dto { public string Text { get; set; } = \"\"; public int Number { get; set; } } public class AliasDto : Dto { public string Alias { get; set; } = \"\"; }";
            var maps = $"{Copied} public partial Dto Map(Command c); {Cleaned} {ofTheBase} ";

            Assert.Empty(Drifts(Mapper(Targets, maps + Cleaned + " " + ofTheDerived)));
            Assert.Contains("maps Text differently", Assert.Single(Drifts(Mapper(Targets, maps + Copied + " " + ofTheDerived))), StringComparison.Ordinal);
        }

        /// <summary>Two maps of one kind differ in their names, and overloads restate each other.</summary>
        [Fact]
        public void Of_two_maps_of_one_kind_the_one_of_the_same_name_is_restated()
        {
            const string Base = Cleaned + " public partial Dto Map(Command c); " + Copied + " public partial Dto Plain(Command c); ";

            Assert.Empty(Drifts(Mapper(Plain, Base + Copied + " public partial AliasDto Plain(AliasCommand c); " + Cleaned + " public partial AliasDto Map(AliasCommand c);")));
            Assert.Contains("maps Text differently", Assert.Single(Drifts(Mapper(Plain, Base + Cleaned + " public partial AliasDto Plain(AliasCommand c);"))), StringComparison.Ordinal);
        }

        /// <summary>Which of two it restates its author alone knows. The first would be a guess, and a guess that finds nothing looks like a check.</summary>
        [Fact]
        public void A_map_that_could_restate_two_is_refused()
        {
            var source = Mapper(Plain, Cleaned + " public partial Dto ToDto(Command c); " + Copied + " public partial Dto ToPlain(Command c); " + Copied + " public partial AliasDto ToAlias(AliasCommand c);");

            var reports = GeneratorTestHarness.Run(source).Diagnostics;
            var refusal = Assert.Single(reports, d => d.Id == "DWARF084").GetMessage(CultureInfo.InvariantCulture);

            Assert.StartsWith("[RestatesBase<Demo.AliasCommand, Demo.AliasDto>] finds more than one map of the base pair 'Demo.Command -> Demo.Dto' that 'ToAlias' could restate (ToDto, ToPlain).", refusal, StringComparison.Ordinal);
            Assert.DoesNotContain(reports, d => d.Id == "DWARF085");
        }

        /// <summary>A method with a body converts a value as it likes. There are no mapped members to compare.</summary>
        [Theory]
        [InlineData("private static AliasDto Make(AliasCommand c)")]
        [InlineData("private static partial AliasDto Make(AliasCommand c); private static partial AliasDto Make(AliasCommand c)")]
        public void A_method_written_by_hand_is_no_map_of_the_pair(string method)
        {
            var source = Mapper(Plain, Cleaned + " public partial Dto Map(Command c); " + method + " => new AliasDto { Text = c.Raw, Alias = c.Alias };");

            var refusal = Assert.Single(GeneratorTestHarness.Run(source).Diagnostics, d => d.Id == "DWARF084").GetMessage(CultureInfo.InvariantCulture);

            Assert.StartsWith("[RestatesBase<Demo.AliasCommand, Demo.AliasDto>] names a pair this mapper does not declare.", refusal, StringComparison.Ordinal);
        }

        /// <summary>Half of a pair is none: the source alone, or the target alone, is mapped by another pair of the class.</summary>
        [Theory]
        [InlineData("[GenerateMap<AliasCommand, PartDto>] [MapProperty<AliasCommand, PartDto>(\"Raw\", \"City\")]", "")]
        [InlineData("[GenerateMap<Part, AliasDto>] [MapProperty<Part, AliasDto>(\"City\", \"Text\")] [MapProperty<Part, AliasDto>(\"City\", \"Alias\")]", "")]
        [InlineData("", "[MapProperty(\"Raw\", \"City\")] public partial PartDto Map(AliasCommand c);")]
        [InlineData("", "[MapProperty(\"City\", \"Text\")] [MapProperty(\"City\", \"Alias\")] public partial AliasDto Map(Part p);")]
        public void A_pair_that_shares_one_type_with_a_declared_one_is_not_declared(string attributes, string map)
        {
            var source = Mapper(Plain, Cleaned + " public partial Dto Map(Command c); " + map)
                .Replace("[DwarfMapper] ", "[DwarfMapper] " + attributes + " ", StringComparison.Ordinal);

            var refusal = Assert.Single(GeneratorTestHarness.Run(source).Diagnostics, d => d.Id == "DWARF084").GetMessage(CultureInfo.InvariantCulture);

            Assert.StartsWith("[RestatesBase<Demo.AliasCommand, Demo.AliasDto>] names a pair this mapper does not declare.", refusal, StringComparison.Ordinal);
        }

        /// <summary>A partial method that takes nothing is the author's own affair, and no map of any pair.</summary>
        [Fact]
        public void A_partial_method_without_a_parameter_is_passed_over()
        {
            var reports = GeneratorTestHarness.Run(Declared(Plain, Cleaned, Copied).Replace(Helpers, Helpers + " partial void Started();", StringComparison.Ordinal)).Diagnostics;

            Assert.Contains("maps Text differently", Assert.Single(reports, d => d.Id == "DWARF085").GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        /// <summary>The two ignores stand in an order of their own in the report, whatever the order of the attributes.</summary>
        [Fact]
        public void An_update_that_forgets_an_ignore_of_the_base_pair_is_reported()
        {
            const string Targets = "public class Dto { public string Text { get; set; } = \"\"; public int Number { get; set; } } public class AliasDto : Dto { public string Alias { get; set; } = \"\"; }";
            const string Base = "[MapIgnore(\"Text\")] [MapIgnore(\"Number\")] public partial void Update(Command c, Dto d); ";

            Assert.Contains("but maps Number, Text, which the base pair ignores.", Assert.Single(Drifts(Mapper(Targets, Base + "public partial void Update(AliasCommand c, AliasDto d);"))), StringComparison.Ordinal);
        }

        [Fact]
        public void A_base_pair_that_is_only_updated_is_compared_with_what_there_is()
        {
            Assert.Contains("maps Text differently",
                Assert.Single(Drifts(Mapper(Plain, $"{Cleaned} public partial void Update(Command c, Dto d); {Copied} public partial AliasDto Map(AliasCommand c);"))),
                StringComparison.Ordinal);
        }

        [Fact]
        public void A_map_that_takes_more_than_its_source_is_a_map_of_the_pair()
        {
            const string Base = "public partial Dto Map(Command c, string text);";

            Assert.Empty(Drifts(Mapper(Plain, Base + " public partial AliasDto Map(AliasCommand c, string text);")));
            Assert.Contains("maps Text differently", Assert.Single(Drifts(Mapper(Plain, Base + " public partial AliasDto Map(AliasCommand c);"))), StringComparison.Ordinal);
            // Of two maps of the base pair, the one that takes the same.
            Assert.Empty(Drifts(Mapper(Plain, "public partial Dto Map(Command c); " + Base + " public partial AliasDto Map(AliasCommand c, string text);")));
        }

        /// <summary>A refused map has a report of its own. That the pair were not declared is not true, and sends its author elsewhere.</summary>
        [Theory]
        [InlineData("public record Dto(string Text); public record AliasDto(string Text, string Alias, string Nowhere) : Dto(Text);")]
        [InlineData("public record Dto(string Text, string Nowhere); public record AliasDto(string Text, string Alias) : Dto(Text, \"\");")]
        public void A_pair_whose_map_is_refused_is_declared_all_the_same(string targets)
        {
            var reports = GeneratorTestHarness.Run(Declared(targets, "", "")).Diagnostics;

            Assert.Single(reports, d => d.Id == "DWARF024");
            Assert.DoesNotContain(reports, d => d.Id is "DWARF084" or "DWARF085");
        }

        /// <summary>
        ///     The map written for a member of the same types is not the one its author restated, and has none of its directives: it
        ///     does not stand in for the refused one.
        /// </summary>
        [Fact]
        public void A_map_written_for_a_member_does_not_stand_in_for_the_refused_one()
        {
            const string Targets = "public record Dto(string Text); public record AliasDto(string Text, string Alias) : Dto(Text); " +
                                   "public class Held { public AliasCommand One { get; set; } = new(); } public class HeldDto { public AliasDto One { get; set; } = null!; }";

            var reports = GeneratorTestHarness.Run(Mapper(Targets,
                $"{Cleaned} public partial Dto Map(Command c); {Cleaned} [MapIgnore(\"Alias\")] public partial AliasDto Map(AliasCommand c, int number); public partial HeldDto Map(Held h);")).Diagnostics;

            Assert.Single(reports, d => d.Id == "DWARF079");
            Assert.DoesNotContain(reports, d => d.Id is "DWARF084" or "DWARF085");
        }

        /// <summary>What is wrong with one member says nothing about the others.</summary>
        [Fact]
        public void A_map_that_is_withheld_for_a_member_is_compared_in_the_others()
        {
            const string Targets = "public class Dto { public string Text { get; set; } = \"\"; } public class AliasDto : Dto { public string Nowhere { get; set; } = \"\"; }";

            var faithful = GeneratorTestHarness.Run(Declared(Targets, Cleaned, Cleaned)).Diagnostics;
            var drifted = GeneratorTestHarness.Run(Declared(Targets, Cleaned, Copied)).Diagnostics;

            Assert.Single(faithful, d => d.Id == "DWARF001");
            Assert.DoesNotContain(faithful, d => d.Id is "DWARF084" or "DWARF085");
            Assert.Contains("maps Text differently", Assert.Single(drifted, d => d.Id == "DWARF085").GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        /// <summary>A factory makes the derived object, and what it owns the map does not set.</summary>
        [Fact]
        public void A_member_left_to_a_factory_is_not_mapped()
        {
            const string Targets = "public class Dto { public string Text { get; init; } = \"\"; } public class AliasDto : Dto { public string Alias { get; set; } = \"\"; }";
            const string Make = "private static AliasDto Make(AliasCommand c) => new AliasDto { Text = c.Raw };";

            var ofTheDerived = Generated(Targets, "[MapConstructor<AliasCommand, AliasDto>(\"Make\")]").Replace(Helpers, Helpers + " " + Make, StringComparison.Ordinal);
            var ofTheBase = Generated(Targets, "[MapConstructor<Command, Dto>(\"Make\")]")
                .Replace(Helpers, Helpers + " private static Dto Make(Command c) => new Dto { Text = c.Raw };", StringComparison.Ordinal);

            Assert.Contains("does not map Text, which the base pair maps", Assert.Single(Drifts(ofTheDerived)), StringComparison.Ordinal);
            Assert.Empty(Drifts(ofTheBase));
        }

        /// <summary>One step up on either side is nearer than two, whichever of the pairs the mapper declares first.</summary>
        [Theory]
        [InlineData("public partial AliasDto Near(AliasCommand c);", "public partial Dto Far(Command c);")]
        [InlineData("public partial AliasDto Near(AliasCommand c);", "public partial Dto Far(AliasCommand c);")]
        [InlineData("public partial Dto Near(AliasCommand c);", "public partial Dto Far(Command c);")]
        public void The_nearest_of_several_base_pairs_is_restated(string near, string far)
        {
            const string Targets = Plain + " public class UrgentCommand : AliasCommand { } public class UrgentDto : AliasDto { }";

            foreach (var bases in new[] { $"{Copied} {near} {Cleaned} {far} ", $"{Cleaned} {far} {Copied} {near} " })
            {
                Assert.Empty(Drifts(Urgent(bases + Copied)));
                Assert.Contains("The base pair is 'global::Demo.AliasCommand' -> ", Assert.Single(Drifts(Urgent(bases + Cleaned))), StringComparison.Ordinal);
            }

            string Urgent(string maps) => Mapper(Targets, maps + " public partial UrgentDto Map(UrgentCommand c);")
                .Replace("RestatesBase<AliasCommand, AliasDto>", "RestatesBase<UrgentCommand, UrgentDto>", StringComparison.Ordinal);
        }

        [Fact]
        public void The_base_pair_of_a_generic_base_class_is_found()
        {
            var source = Mapper(
                    "public class Box<T> { public string Raw { get; set; } = \"\"; public T Held { get; set; } = default!; } public class Named : Box<string> { public string Alias { get; set; } = \"\"; } " +
                    "public class BoxDto<T> { public string Text { get; set; } = \"\"; public T Held { get; set; } = default!; } public class NamedDto : BoxDto<string> { public string Alias { get; set; } = \"\"; }",
                    Cleaned + " public partial BoxDto<string> Map(Box<string> b); " + Copied + " public partial NamedDto Map(Named n);")
                .Replace("RestatesBase<AliasCommand, AliasDto>", "RestatesBase<Named, NamedDto>", StringComparison.Ordinal);

            Assert.Contains("maps Text differently", Assert.Single(Drifts(source)), StringComparison.Ordinal);
        }

        private const string Dispatched = "public class Dto { public string Text { get; set; } = \"\"; } public class AliasDto : Dto { public string Alias { get; set; } = \"\"; }";

        /// <summary>The map of a dispatch's own pair stands behind one of its arms, and has the directives of the dispatch.</summary>
        [Fact]
        public void A_base_pair_that_dispatches_is_compared_by_the_map_of_its_own_arm()
        {
            const string Dispatch = Cleaned + " [MapDerivedType<Command, Dto>] [MapDerivedType<AliasCommand, AliasDto>] public partial Dto Map(Command c); ";

            Assert.Contains("maps Text differently", Assert.Single(Drifts(Mapper(Dispatched, Dispatch + Copied + " public partial AliasDto Map(AliasCommand c);"))), StringComparison.Ordinal);
            Assert.Empty(Drifts(Mapper(Dispatched, Dispatch + Cleaned + " public partial AliasDto Map(AliasCommand c);")));
            Assert.Contains("maps Text, which the base pair ignores",
                Assert.Single(Drifts(Mapper(Dispatched, Dispatch.Replace(Cleaned, "[MapIgnore(\"Text\")]", StringComparison.Ordinal) + "public partial AliasDto Map(AliasCommand c);"))),
                StringComparison.Ordinal);
        }

        private const string Abstract = "public abstract class Dto { public string Text { get; set; } = \"\"; } public class AliasDto : Dto { public string Alias { get; set; } = \"\"; } " +
                                        "public abstract class Order { public string Text { get; set; } = \"\"; } public class Urgent : Order { public string Alias { get; set; } = \"\"; }";

        /// <summary>A dispatch over abstract types maps no member. There is nothing to compare with it, and nobody would know.</summary>
        [Fact]
        public void A_base_pair_that_maps_no_member_itself_is_refused()
        {
            var source = Mapper(Abstract, "[MapDerivedType<Urgent, AliasDto>] public partial Dto Map(Order o); public partial AliasDto Map(Urgent o);")
                .Replace("RestatesBase<AliasCommand, AliasDto>", "RestatesBase<Urgent, AliasDto>", StringComparison.Ordinal);

            var refusal = Assert.Single(GeneratorTestHarness.Run(source).Diagnostics, d => d.Id == "DWARF084").GetMessage(CultureInfo.InvariantCulture);

            Assert.Equal(
                "[RestatesBase<Demo.Urgent, Demo.AliasDto>] finds no base pair to restate on this mapper. 'Demo.Order -> Demo.Dto' only hands its objects on to other maps and maps no member " +
                "itself, so there is nothing to compare with. Declare a pair of base types that maps members, or remove the attribute.",
                refusal);
        }

        [Fact]
        public void A_derived_pair_that_maps_no_member_itself_is_refused()
        {
            const string Targets = "public class Dto { public string Text { get; set; } = \"\"; } public abstract class MidDto : Dto { } public class AliasDto : MidDto { public string Alias { get; set; } = \"\"; } " +
                                   "public abstract class Mid : Command { } public class Urgent : Mid { public string Alias { get; set; } = \"\"; }";
            var source = Mapper(Targets, "public partial Dto Map(Command c); [MapDerivedType<Urgent, AliasDto>] public partial MidDto Map(Mid o); public partial AliasDto Map(Urgent o);")
                .Replace("RestatesBase<AliasCommand, AliasDto>", "RestatesBase<Mid, MidDto>", StringComparison.Ordinal);

            var refusal = Assert.Single(GeneratorTestHarness.Run(source).Diagnostics, d => d.Id == "DWARF084").GetMessage(CultureInfo.InvariantCulture);

            Assert.Equal(
                "[RestatesBase<Demo.Mid, Demo.MidDto>] names a pair that only hands its objects on to other maps and maps no member itself, so there is nothing of it to compare. " +
                "Put the attribute on the pairs its arms lead to, or remove it.",
                refusal);
        }

        [Fact]
        public void A_base_pair_beyond_one_that_only_dispatches_is_found()
        {
            const string Targets = "public class Dto { public string Text { get; set; } = \"\"; } public abstract class MidDto : Dto { } public class AliasDto : MidDto { public string Alias { get; set; } = \"\"; } " +
                                   "public abstract class Mid : Command { } public class Urgent : Mid { public string Alias { get; set; } = \"\"; }";
            var source = Mapper(Targets,
                    Cleaned + " public partial Dto Map(Command c); [MapDerivedType<Urgent, AliasDto>] public partial MidDto Map(Mid o); " + Copied + " public partial AliasDto Map(Urgent o);")
                .Replace("RestatesBase<AliasCommand, AliasDto>", "RestatesBase<Urgent, AliasDto>", StringComparison.Ordinal);

            var drift = Assert.Single(Drifts(source));

            Assert.Contains("maps Text differently", drift, StringComparison.Ordinal);
            Assert.Contains("The base pair is 'global::Demo.Command' -> 'global::Demo.Dto'.", drift, StringComparison.Ordinal);
        }

        /// <summary>The messages of every drift. A source that does not compile, or that is refused, would compare nothing.</summary>
        /// <summary>
        ///     The same method makes the member in both pairs. Only the derived one's call has to say which overload it means:
        ///     what the source of that pair holds is closer to the other (C-29).
        /// </summary>
        [Fact]
        public void A_member_the_derived_source_redeclares_is_made_by_the_same_method()
        {
            const string Targets = "public class Town : Part { } public class Dto { public int Place { get; set; } } public class AliasDto : Dto { public string Alias { get; set; } = \"\"; }";

            Assert.Empty(Drifts(Declared(Targets, "", "")
                .Replace("AliasCommand : Command { ", "AliasCommand : Command { public new Town Place { get; set; } = new(); ", StringComparison.Ordinal)
                .Replace(Helpers, Helpers + " private static int Length(Part p) => p.City.Length; private static string Length(Town t) => t.City;", StringComparison.Ordinal)));
        }

        /// <summary>One name is two methods here, and each pair's value is made by another one.</summary>
        [Fact]
        public void A_name_that_means_another_method_in_the_derived_pair_is_a_difference()
        {
            const string Targets = "public class Town : Part { } public class Dto { public int Place { get; set; } } public class AliasDto : Dto { public string Alias { get; set; } = \"\"; }";
            const string Named = "[MapProperty(\"Place\", \"Place\", Use = nameof(Length))]";

            Assert.Contains("maps Place differently from the base pair", Assert.Single(Drifts(Declared(Targets, Named, Named)
                .Replace("AliasCommand : Command { ", "AliasCommand : Command { public new Town Place { get; set; } = new(); ", StringComparison.Ordinal)
                .Replace(Helpers, Helpers + " private static int Length(Part p) => p.City.Length; private static int Length(Town t) => -1;", StringComparison.Ordinal))), StringComparison.Ordinal);
        }

        private static List<string> Drifts(string source)
        {
            var (diagnostics, _, _, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.Empty(errors);
            return diagnostics.Where(d => d.Id == "DWARF085").Select(d => d.GetMessage(CultureInfo.InvariantCulture)).ToList();
        }

        private static string Declared(string targets, string ofTheBase, string ofTheDerived, string arguments = "")
        {
            return Mapper(targets, $"{ofTheBase} public partial Dto Map(Command c); {ofTheDerived} public partial AliasDto Map(AliasCommand c);", arguments);
        }

        private static string Generated(string targets, string directives)
        {
            return $"{Sources}{targets}\n[DwarfMapper] [GenerateMap<Command, Dto>] [GenerateMap<AliasCommand, AliasDto>] [RestatesBase<AliasCommand, AliasDto>]\n{directives}\npublic partial class M {{ {Helpers} }}\n";
        }

        private static string Mapper(string targets, string maps, string arguments = "")
        {
            return $"{Sources}{targets}\n[DwarfMapper] [RestatesBase<AliasCommand, AliasDto>{arguments}]\npublic partial class M {{ {maps} {Helpers} }}\n";
        }
    }
}
