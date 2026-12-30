// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     A directive is about a map that is generated. On a method that is written by hand nothing read it, and nothing said so: a
    ///     member it leaves out was mapped by the body as before (round 37, M-34).
    /// </summary>
    public class DirectiveOnAMethodWrittenByHandTests
    {
        private const string Types = """
                                     #nullable enable
                                     using System; using System.Collections.Generic; using System.Linq; using DwarfMapper;
                                     namespace Demo;
                                     public class Town { public int Number { get; set; } = 7; public string Name { get; set; } = "n"; public int[] Data { get; set; } = { 1 }; }
                                     public class TownDto { public int Number { get; set; } public string Name { get; set; } = ""; public int[] Data { get; set; } = { }; }
                                     public class BigTown : Town { }
                                     public class BigTownDto : TownDto { }

                                     """;

        private const string Map = "public partial List<TownDto> Map(List<Town> all); ";

        private static string Said(string written, string method = "Hand")
        {
            return $"DWARF092 Warning: {written} on '{method}' is not read: it is about a map that is generated, and '{method}' is written by hand. " +
                   "Put it on the map it is meant for, or do in the body what it says.";
        }

        /// <summary>Every attribute that may stand on a method, as one can write it, but for <see cref="ForAMethodWrittenByHand" />.</summary>
        private static readonly string[] AboutAGeneratedMap =
        [
            "[MapIgnore(\"Number\")]",
            "[MapIgnore]",
            "[MapIgnoreSource(\"Number\")]",
            "[MapProperty(\"Name\", \"Name\")]",
            "[MapProperty(\"Name\", \"Name\", Use = nameof(Hand), AllowNull = true)]",
            "[MapValue(\"Number\", 1)]",
            "[MapValue(\"Name\", Use = \"Text\")]",
            "[MapNullSkip]",
            "[MapNullSkip(false)]",
            "[Flatten(\"Data\")]",
            "[FlattenGraph(\"Data\", \"Data\")]",
            "[Reinterpret(\"Data\")]",
            "[MapShare(\"Data\")]",
            "[MapDenseEnumKeys(\"Data\", Offset = 1)]",
            "[MapCollectionKey(\"Data\", \"Name\")]",
            "[MapDerivedType<BigTown, BigTownDto>]",
            "[MapDerivedType(typeof(BigTown), typeof(BigTownDto))]",
            "[ReverseMap]",
            "[RoundTrip]",
            "[MapClone]",
            "[AutoNest(false)]"
        ];

        /// <summary>What is meant for a method with a body.</summary>
        private static readonly string[] ForAMethodWrittenByHand = ["AfterMap", "BeforeMap", "ProvidesMap"];

        public static TheoryData<string> Directives()
        {
            var rows = new TheoryData<string>();
            foreach (var written in AboutAGeneratedMap) rows.Add(written);

            return rows;
        }

        [Theory]
        [MemberData(nameof(Directives))]
        public void It_is_reported_as_it_is_written(string directive)
        {
            Assert.Equal([Said(directive)], Reported(Map + directive + " private static TownDto Hand(Town t) => new() { Number = t.Number };"));
        }

        /// <summary>An attribute added later needs a row above, or a reason to stand on a method with a body.</summary>
        [Fact]
        public void Every_attribute_a_method_can_carry_is_in_one_of_the_two_lists()
        {
            var reported = AboutAGeneratedMap.Select(written => written.Trim('[', ']').Split('(', '<')[0]).ToHashSet(StringComparer.Ordinal);

            var missing = typeof(DwarfMapperAttribute).Assembly.GetExportedTypes()
                                                      .Where(type => type.IsSubclassOf(typeof(Attribute)) &&
                                                                     ((AttributeUsageAttribute)Attribute.GetCustomAttribute(type, typeof(AttributeUsageAttribute))!).ValidOn.HasFlag(AttributeTargets.Method))
                                                      .Select(type => type.Name.Split('`')[0].Replace("Attribute", "", StringComparison.Ordinal))
                                                      .Where(name => !reported.Contains(name) && !ForAMethodWrittenByHand.Contains(name, StringComparer.Ordinal))
                                                      .Distinct(StringComparer.Ordinal)
                                                      .ToList();

            Assert.True(reported.Count > 15 && missing.Count == 0, string.Join(", ", missing));
        }

        [Theory]
        [InlineData("a method of the instance", "[MapIgnore(\"Number\")] public TownDto Hand(Town t) => new();")]
        [InlineData("a method that converts nothing", "[MapIgnore(\"Number\")] private static int Hand() => 1;")]
        [InlineData("a hook that runs after the map", "[AfterMap] [MapIgnore(\"Number\")] private static void Hand(Town t, TownDto d) { }")]
        [InlineData("a hook that runs before it", "[BeforeMap, MapIgnore(\"Number\")] private static void Hand(Town t) { }")]
        [InlineData("a method that provides a map", "[ProvidesMap] [MapIgnore(\"Number\")] public BigTownDto Hand(BigTown t) => new();")]
        [InlineData("a partial method that its author implements", "[MapIgnore(\"Number\")] public partial TownDto Hand(Town t); public partial TownDto Hand(Town t) => new();")]
        [InlineData("the body of one", "public partial TownDto Hand(Town t); [MapIgnore(\"Number\")] public partial TownDto Hand(Town t) => new();")]
        public void It_is_reported_on_every_method_with_a_body(string where, string member)
        {
            Assert.Equal((where, Said("[MapIgnore(\"Number\")]")), (where, string.Join("|", Reported(Map + member))));
            Assert.Equal((where, Said("[MapIgnore(\"Number\")]")), (where, string.Join("|", Reported(member, "[GenerateMap<Town, TownDto>] "))));
        }

        /// <summary>A method without a body is none that the generator writes either: a class that derives from the mapper does.</summary>
        [Fact]
        public void It_is_reported_on_an_abstract_method()
        {
            Assert.Equal([Said("[MapIgnore(\"Number\")]")],
                ReportedIn("[DwarfMapper] public abstract partial class M { " + Map + "[MapIgnore(\"Number\")] public abstract TownDto Hand(Town t); }"));
        }

        /// <summary>It is quoted on one line, without what its author remarked beside it.</summary>
        [Fact]
        public void A_remark_inside_the_attribute_is_not_quoted()
        {
            Assert.Equal([Said("[MapProperty(\"Name\", \"Name\", AllowNull = true)]")],
                Reported(Map + "[MapProperty( /* from */ \"Name\", // to\n    \"Name\",\n  AllowNull=true )] private static TownDto Hand(Town t) => new();"));
        }

        /// <summary>A type that hosts its maps has no method that is one.</summary>
        [Fact]
        public void It_is_reported_on_a_method_of_a_type_that_hosts_its_map()
        {
            Assert.Equal([Said("[MapIgnore(\"Number\")]", "Text")],
                ReportedIn("[GenerateMap<Town, HostDto>] public class HostDto { public int Number { get; set; } public string Name { get; set; } = \"\"; public int[] Data { get; set; } = { }; " +
                           "[MapIgnore(\"Number\")] internal static string Text(string s) => s.Trim(); }"));
        }

        [Fact]
        public void Each_one_is_reported_at_the_place_where_it_stands()
        {
            var source = Types + "[DwarfMapper] public partial class M { " + Map + "[MapIgnore(\"Number\"), MapValue(\"Name\", \"x\")] [MapNullSkip] private static TownDto Hand(Town t) => new(); }";

            Assert.Equal(["MapIgnore(\"Number\")", "MapNullSkip", "MapValue(\"Name\", \"x\")"],
                GeneratorAssert.Reports(source, "DWARF092").Select(d => source.Substring(d.Location.SourceSpan.Start, d.Location.SourceSpan.Length)).Order(StringComparer.Ordinal));
        }

        /// <summary>One line, whatever its author made of it.</summary>
        [Fact]
        public void One_that_is_written_over_several_lines_is_quoted_in_one()
        {
            Assert.Equal([Said("[MapProperty(\"Name\", \"Name\", Use = nameof(Hand))]")],
                Reported(Map + "[MapProperty(\"Name\",\n        \"Name\",\n        Use =   nameof(Hand))]\n private static TownDto Hand(Town t) => new();"));
        }

        [Theory]
        [InlineData("a hook", "[AfterMap] private static void Hand(Town t, TownDto d) { }")]
        [InlineData("a hook before", "[BeforeMap] private static void Hand(Town t) { }")]
        [InlineData("a method that provides a map", "[ProvidesMap] public BigTownDto Hand(BigTown t) => new();")]
        [InlineData("an attribute of another library", "[Obsolete(\"use the map\")] [System.ComponentModel.Description(\"d\")] public TownDto Hand(Town t) => new();")]
        [InlineData("a map", "[MapIgnore(\"Number\")] public partial TownDto Hand(Town t);")]
        // The two halves of a round trip are declared, whoever writes their bodies.
        [InlineData("a round trip", "[RoundTrip] public partial TownDto Hand(Town t); public partial TownDto Hand(Town t) => new(); public partial Town Back(TownDto t);")]
        public void What_is_read_there_is_not_reported(string what, string member)
        {
            Assert.Equal((what, ""), (what, string.Join("|", Reported(Map + member))));
        }

        private static string[] Reported(string members, string onClass = "")
        {
            return ReportedIn("[DwarfMapper] " + onClass + "public partial class M { " + members + " }");
        }

        private static string[] ReportedIn(string code)
        {
            return GeneratorTestHarness.Run(Types + code).Diagnostics
                                       .Where(d => d.Id == "DWARF092" || d.Severity == DiagnosticSeverity.Error)
                                       .Select(d => d.Id + " " + d.Severity + ": " + d.GetMessage(CultureInfo.InvariantCulture))
                                       .Order(StringComparer.Ordinal)
                                       .ToArray();
        }
    }
}
