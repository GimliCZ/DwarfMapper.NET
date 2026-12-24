// SPDX-License-Identifier: GPL-2.0-only

using System.Collections.Generic;
using System.Linq;
using Xunit;

// A constructor parameter is matched to the member it sets without regard to case: `Text` to `text`. Where a type has a member
// of each spelling, the parameter sets the one that is spelled as it is, and the other is a member like any other: it takes its
// own directives, and it has to be mapped. A field behind a property is no such member. The two hold one value.
namespace DwarfMapper.Generator.Tests
{
    public class MembersThatDifferInCaseTests
    {
        private const string Read = " public string Both => text + \"/\" + Text; }";

        /// <summary>Targets with a member <c>text</c> that the constructor sets and another one, <c>Text</c>.</summary>
        private static readonly Dictionary<string, string> TwoMembers = new()
        {
            ["a property each"] = "public class Dst { public Dst(string text) { this.text = text; } public string text { get; } public string Text { get; set; } = \"init\";" + Read,
            ["a settable property each"] = "public class Dst { public Dst(string text) { this.text = text; } public string text { get; set; } public string Text { get; set; } = \"init\";" + Read,
            ["a positional record"] = "public record Dst(string text) { public string Text { get; init; } = \"init\";" + Read,
            ["a field each"] = "public class Dst { public Dst(string text) { this.text = text; } public readonly string text; public string Text = \"init\";" + Read,
            ["a property and a field"] = "public class Dst { public Dst(string text) { this.text = text; } public string text { get; } public string Text = \"init\";" + Read,
            ["a struct"] = "public struct Dst { public Dst(string text) { this.text = text; Text = \"init\"; } public string text { get; } public string Text { get; set; }" + Read,
            ["one of a base class"] = "public class Base { public string Text { get; set; } = \"init\"; } public class Dst : Base { public Dst(string text) { this.text = text; } public string text { get; }" + Read
        };

        private static readonly (string Directives, string Expected)[] Said =
        [
            ("", "text/text"),
            ("[MapProperty(nameof(Src.Other), nameof(Dst.Text))]", "text/other"),
            ("[MapProperty(nameof(Src.Other), nameof(Dst.text))]", "other/text"),
            ("[MapProperty(nameof(Src.Other), nameof(Dst.text))] [MapProperty(\"Inner.Text\", nameof(Dst.Text))]", "other/deep"),
            ("[MapIgnore(nameof(Dst.Text))]", "text/init"),
            ("[MapIgnore(nameof(Dst.Text))] [MapProperty(nameof(Src.Other), nameof(Dst.text))]", "other/init")
        ];

        public static TheoryData<string, string, string, string> EachTakesItsOwn()
        {
            var data = new TheoryData<string, string, string, string>();
            foreach (var target in TwoMembers.Keys)
            {
                foreach (var form in new[] { "declared", "declared, for its pair", "generated", "nested", "element" }.Concat(ConstructorSetMemberDirectiveTests.Queries))
                    foreach (var (directives, expected) in Said)
                        data.Add(target, form, directives, expected);
            }

            return data;
        }

        [Theory]
        [MemberData(nameof(EachTakesItsOwn))]
        public void Each_of_two_members_takes_its_own_value(string target, string form, string directives, string expected)
        {
            Assert.Equal(expected, Run(Source(form, TwoMembers[target], directives, "Both")));
        }

        /// <summary>What a map can say of a member and an expression tree cannot, and what is said of members a parameter sets not at all.</summary>
        [Theory]
        [InlineData("[MapProperty(nameof(Src.Other), nameof(Dst.Text), When = \"Always\")]", "text/other")]
        [InlineData("[MapProperty(nameof(Src.Other), nameof(Dst.Text), When = \"Never\")]", "text/init")]
        [InlineData("[MapProperty(nameof(Src.Missing), nameof(Dst.Text), NullSubstitute = \"none\")]", "text/none")]
        [InlineData("[MapProperty(nameof(Src.Id), nameof(Dst.Text), Use = \"Hash\")]", "text/#1")]
        [InlineData("[MapValue(nameof(Dst.Text), \"value\")]", "text/value")]
        public void The_member_beside_the_parameters_takes_any_directive(string directives, string expected)
        {
            Assert.Equal(expected, Run(Source("declared", TwoMembers["a property each"], directives, "Both")));
        }

        /// <summary>Targets with one member, <c>Text</c>, whatever else bears the parameter's name.</summary>
        private static readonly Dictionary<string, string> OneMember = new()
        {
            ["a private field"] = "public class Dst { private readonly string text; public Dst(string text = \"default\") { this.text = text; } public string Text => text; }",
            ["a private field behind a setter"] = "public class Dst { private string text; public Dst(string text = \"default\") { this.text = text; } public string Text { get => text; set => text = value; } }",
            ["a field"] = "public class Dst { public readonly string text; public Dst(string text = \"default\") { this.text = text; } public string Text => text; }",
            ["a field behind a setter"] = "public class Dst { public string text; public Dst(string text = \"default\") { this.text = text; } public string Text { get => text; set => text = value; } }",
            ["an internal field"] = "public class Dst { internal readonly string text; public Dst(string text = \"default\") { this.text = text; } public string Text => text; }",
            ["a static property"] = "public class Dst { public static string text { get; set; } = \"static\"; public Dst(string text = \"default\") { Text = text; } public string Text { get; } }",
            ["a constant"] = "public class Dst { public const string text = \"constant\"; public Dst(string text = \"default\") { Text = text; } public string Text { get; } }",
            ["a method"] = "public class Dst { public static string text() => \"\"; public Dst(string text = \"default\") { Text = text; } public string Text { get; } }"
        };

        public static TheoryData<string, string, string, string> OneValue()
        {
            var data = new TheoryData<string, string, string, string>();
            foreach (var target in OneMember.Keys)
                foreach (var form in new[] { "declared", "generated", "nested", "projection" })
                {
                    data.Add(target, form, "", "text");
                    data.Add(target, form, "[MapProperty(nameof(Src.Other), nameof(Dst.Text))]", "other");
                    data.Add(target, form, "[MapProperty(nameof(Src.Other), \"text\")]", "other");
                    if (form != "projection")
                    {
                        data.Add(target, form, "[MapIgnore(nameof(Dst.Text))]", "default");
                    }
                }

            return data;
        }

        /// <summary>A field may be where the property keeps its value, so what is said of the property is said of the parameter.</summary>
        [Theory]
        [MemberData(nameof(OneValue))]
        public void A_member_is_the_one_its_parameter_sets_unless_another_is_spelled_like_it(string target, string form, string directives, string expected)
        {
            var source = Source(form, OneMember[target], directives);
            Assert.Equal(expected, Run(source));
            Assert.Equal(expected, Run(source.Replace("[DwarfMapper]", "[DwarfMapper(AllowNonPublic = true)]", System.StringComparison.Ordinal)));
        }

        /// <summary>A member out of the mapper's reach is none of its business: the parameter sets the one that is in reach.</summary>
        [Theory]
        [InlineData("[DwarfMapper]", "[MapProperty(nameof(Src.Other), nameof(Dst.Text))]", "other/init")]
        [InlineData("[DwarfMapper(AllowNonPublic = true)]", "[MapProperty(nameof(Src.Other), nameof(Dst.Text))]", "text/other")]
        [InlineData("[DwarfMapper(AllowNonPublic = true)]", "", "text/text")]
        public void An_internal_member_counts_where_the_mapper_sees_it(string mapper, string directives, string expected)
        {
            const string target = "public class Dst { public Dst(string text) { this.text = text; } internal string text { get; } public string Text { get; set; } = \"init\";" + Read;
            Assert.Equal(expected, Run(Source("declared", target, directives, "Both").Replace("[DwarfMapper]", mapper, System.StringComparison.Ordinal)));
        }

        private const string Twin = "public record Dst(string Text) { public string text { get; set; } = \"init\";" + Read;

        /// <summary>The source has no <c>text</c>, and the parameter that takes its <c>Text</c> sets another member.</summary>
        [Theory]
        [InlineData("declared", "'text'")]
        [InlineData("generated", "'text'")]
        [InlineData("nested", "'text'")]
        [InlineData("projection", "'text'")]
        [InlineData("nested projection", "'Item.text'")]
        public void A_member_no_parameter_sets_has_to_be_mapped(string form, string member)
        {
            var report = Assert.Single(GeneratorTestHarness.Run(Source(form, Twin, "", "Both")).Diagnostics, d => d.Id == "DWARF001");
            Assert.Contains(member, report.GetMessage(System.Globalization.CultureInfo.InvariantCulture), System.StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("[DwarfMapper(CaseInsensitive = true)]", "", "text/text")]
        [InlineData("[DwarfMapper(NameConvention = NameConvention.Flexible)]", "", "text/text")]
        [InlineData("[DwarfMapper]", "[MapProperty(nameof(Src.Text), nameof(Dst.text))]", "text/text")]
        [InlineData("[DwarfMapper]", "[MapIgnore(nameof(Dst.text))]", "init/text")]
        [InlineData("[DwarfMapper]", "[MapIgnore(nameof(Dst.text))] [MapProperty(nameof(Src.Other), nameof(Dst.Text))]", "init/other")]
        public void The_parameter_may_be_the_one_in_capitals(string mapper, string directives, string expected)
        {
            foreach (var form in new[] { "declared", "projection" })
                Assert.Equal(expected, Run(Source(form, Twin, directives, "Both").Replace("[DwarfMapper]", mapper, System.StringComparison.Ordinal)));
        }

        /// <summary>A query follows the naming convention to a parameter, and there as well the parameter sets the member that is spelled as it is.</summary>
        [Theory]
        [InlineData("Text = te_xt + \"!\"; } public string Text { get; set; } public string Both => Text; }", "text!")]
        [InlineData("this.te_xt = te_xt + \"!\"; } public string te_xt; public string Text { get => te_xt; set => te_xt = value; } public string Both => Text; }", "text!")]
        [InlineData("this.te_xt = te_xt; } public string te_xt { get; } public string Text { get; set; } = \"init\"; public string Both => te_xt + \"/\" + Text; }", "text/text")]
        [InlineData("Text = te_xt + \"!\"; } public required string Text { get; set; } public string Both => Text; }", "text")]
        public void A_query_binds_a_parameter_by_the_naming_convention(string members, string expected)
        {
            foreach (var form in new[] { "projection", "nested projection" })
                Assert.Equal(expected, Run(Flexible(form, "string te_xt", members, "")));
        }

        /// <summary>So what is said of the member is said of that parameter.</summary>
        [Theory]
        [InlineData("string te_xt", "Text = te_xt + \"!\"; } public string Text { get; } public string Both => Text; }", "[MapProperty(nameof(Src.Other), nameof(Dst.Text))]", "other!")]
        [InlineData("string te_xt", "Text = te_xt + \"!\"; } public string Text { get; set; } public string Both => Text; }", "[MapProperty(nameof(Src.Other), nameof(Dst.Text))]", "other!")]
        [InlineData("string te_xt", "Text = te_xt + \"!\"; } public string Text { get; } public string Both => Text; }", "[MapIgnore(nameof(Dst.Text))]", "DWARF079")]
        [InlineData("string te_xt", "Text = te_xt + \"!\"; } public string Text { get; set; } public string Both => Text; }", "[MapIgnore(nameof(Dst.Text))]", "DWARF079")]
        [InlineData("string te_xt = \"default\"", "Text = te_xt; } public string Text { get; } public string Both => Text; }", "[MapIgnore(nameof(Dst.Text))]", "DWARF028")]
        [InlineData("string te_xt", "Text = te_xt; } [System.Obsolete] public string Text { get; } public string Both => \"\"; }", "", "DWARF079")]
        [InlineData("string te_xt, string text", "Text = te_xt + \"/\" + text; } public string Text { get; } public string Both => Text; }", "[MapProperty(nameof(Src.Other), nameof(Dst.Text))]", "text/other")]
        [InlineData("string text", "Text = text; } public string Text { get; } public string te_xt { get; set; } = \"init\"; public string Both => Text + \"/\" + te_xt; }", "", "text/text")]
        [InlineData("string text", "Text = text; } public string Text { get; } public string te_xt { get; set; } = \"init\"; public string Both => Text + \"/\" + te_xt; }", "[MapIgnore(nameof(Dst.te_xt))]", "text/init")]
        public void A_query_takes_what_is_said_of_a_member_to_the_parameter_the_convention_finds(string parameter, string members, string directives, string expected)
        {
            System.ArgumentNullException.ThrowIfNull(expected);
            foreach (var form in ConstructorSetMemberDirectiveTests.QueriesAlone)
            {
                var source = Flexible(form, parameter, members, directives);
                if (!expected.StartsWith("DWARF", System.StringComparison.Ordinal))
                {
                    Assert.Equal(expected, Run(source));
                    continue;
                }

                var report = Assert.Single(GeneratorTestHarness.Run(source).Diagnostics, d => d.Id == expected);
                Assert.Contains(form == "nested projection" ? "'Item.Text'" : "'Text'", report.GetMessage(System.Globalization.CultureInfo.InvariantCulture), System.StringComparison.Ordinal);
            }
        }

        private static string Flexible(string form, string parameter, string members, string? directives)
        {
            return Source(form, "public class Dst { public Dst(" + parameter + ") { " + members, directives, "Both")
                .Replace("[DwarfMapper]", "[DwarfMapper(NameConvention = NameConvention.Flexible, IgnoreObsoleteMembers = true)]", System.StringComparison.Ordinal);
        }

        /// <summary>A directive names a member as it is written, or a parameter as that is: a third spelling names nothing.</summary>
        [Theory]
        [InlineData("declared", "[MapProperty(nameof(Src.Other), \"TEXT\")]", "DWARF008")]
        [InlineData("generated", "[MapProperty(nameof(Src.Other), \"TEXT\")]", "DWARF008")]
        [InlineData("projection", "[MapProperty(nameof(Src.Other), \"TEXT\")]", "DWARF008")]
        [InlineData("declared", "[MapValue(\"TEXT\", \"value\")]", "DWARF042")]
        [InlineData("declared", "[MapIgnore(\"TEXT\")]", "DWARF095")]
        [InlineData("declared", "[MapShare(\"TEXT\")]", "DWARF104")]
        public void A_name_in_neither_spelling_is_reported(string form, string directives, string id)
        {
            var target = ConstructorSetMemberDirectiveTests.Shape("get-only");
            var report = Assert.Single(GeneratorTestHarness.Run(Source(form, target, directives)).Diagnostics, d => d.Id == id);
            Assert.Contains("TEXT", report.GetMessage(System.Globalization.CultureInfo.InvariantCulture), System.StringComparison.Ordinal);
            Assert.DoesNotContain("constructor parameter", report.GetMessage(System.Globalization.CultureInfo.InvariantCulture), System.StringComparison.Ordinal);
        }

        /// <summary>C# wants the one that is <c>required</c> in the initializer, and that says nothing about the other.</summary>
        [Theory]
        [InlineData("public required string Text { get; set; } public string text { get; }", "", "text/text", null)]
        [InlineData("public required string Text { get; set; } public string text { get; }", "[MapProperty(nameof(Src.Other), nameof(Dst.text))]", "other/text", null)]
        [InlineData("public required string Text { get; set; } public string text { get; }", "[MapProperty(nameof(Src.Other), nameof(Dst.Text))]", "text/other", null)]
        [InlineData("public required string Text { get; set; } public string text { get; }", "[MapIgnore(nameof(Dst.Text))]", null, "it is `required`")]
        [InlineData("public required string text { get; set; } public string Text { get; set; } = \"init\";", "[MapIgnore(nameof(Dst.Text))] [MapProperty(nameof(Src.Other), nameof(Dst.text))]", "other/init", null)]
        public void Only_the_member_that_is_required_has_to_be_initialized(string members, string directives, string? expected, string? reported)
        {
            var target = "public class Dst { public Dst(string text) { this.text = text; } " + members + Read;
            foreach (var form in new[] { "declared", "projection" })
            {
                var source = Source(form, target, directives, "Both");
                if (reported is null)
                {
                    Assert.Equal(expected, Run(source));
                    continue;
                }

                var report = Assert.Single(GeneratorTestHarness.Run(source).Diagnostics, d => d.Id == "DWARF079");
                Assert.Contains(reported, report.GetMessage(System.Globalization.CultureInfo.InvariantCulture), System.StringComparison.Ordinal);
            }
        }

        /// <summary>What a factory leaves to the map is asked by name as well: neither the member nor the field in another case speaks for it.</summary>
        [Theory]
        [InlineData("public string text { get; } public string Text { get; set; } = \"init\";", "", "made/text")]
        [InlineData("public string text { get; } public string Text { get; set; } = \"init\";", "[MapProperty<Src, Dst>(nameof(Src.Other), nameof(Dst.Text))]", "made/other")]
        [InlineData("private readonly string text; public string Text { get; set; } = \"init\";", "", "made/text")]
        [InlineData("public string text { get; } private const string TEXT = \"\"; public string Text { get; set; } = \"init\";", "", "made/text")]
        public void A_factory_owns_the_members_only_it_can_set(string members, string directives, string expected)
        {
            var target = "public class Dst { public Dst(string text) { this.text = text; } " + members + Read;
            foreach (var form in new[] { "generated", "nested" })
            {
                var source = Source(form, target, directives, "Both")
                    .Replace("[DwarfMapper]", "[DwarfMapper] [MapConstructor<Src, Dst>(\"Make\")]" + (form == "nested" ? " [GenerateMap<Src, Dst>]" : ""), System.StringComparison.Ordinal)
                    .Replace("private static bool Never", "private static Dst Make(Src s) => new(\"made\"); private static bool Never", System.StringComparison.Ordinal);
                Assert.Equal(expected, Run(source));
            }
        }

        private static string Source(string form, string target, string? directives, string member = "Text")
        {
            return ConstructorSetMemberDirectiveTests.Source(form, target, directives ?? "", member);
        }

        private static string Run(string source)
        {
            return ConstructorSetMemberDirectiveTests.Run(source);
        }
    }
}
