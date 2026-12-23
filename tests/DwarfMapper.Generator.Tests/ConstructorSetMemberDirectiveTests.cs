// SPDX-License-Identifier: GPL-2.0-only

using System.Linq;
using Xunit;

// A member is set by an assignment or by a constructor parameter, and a parameter is matched to its member without regard
// to case: `Text` by `text`. What a directive says of the member has to hold either way, in every form a map is written in.
namespace DwarfMapper.Generator.Tests
{
    public class ConstructorSetMemberDirectiveTests
    {
        private const string Properties = "public class Dst { public int Id { get; set; } public string Text { get; set; } = \"\"; }";
        private const string Positional = "public record Dst(int Id, string Text);";
        private const string GetOnly = "public class Dst { public Dst(int id, string text) { Id = id; Text = text; } public int Id { get; } public string Text { get; } }";
        private const string Settable = "public class Dst { public Dst(int id, string text) { Id = id; Text = text; } public int Id { get; set; } public string Text { get; set; } }";
        private const string Optional = "public class Dst { public Dst(int id, string text = \"default\") { Id = id; Text = text; } public int Id { get; } public string Text { get; } }";
        private const string Required = "public class Dst { public Dst(int id, string text) { Id = id; Text = text; } public int Id { get; } public required string Text { get; set; } }";
        private const string TwoConstructors = "public class Dst { public Dst(int id) { Id = id; Text = \"short\"; } public Dst(int id, string text) { Id = id; Text = text; } public int Id { get; } public string Text { get; } }";

        /// <summary>The shapes of the target, by name.</summary>
        private static string Shape(string name)
        {
            return name switch
            {
                "properties" => Properties,
                "positional" => Positional,
                "get-only" => GetOnly,
                "settable" => Settable,
                "optional" => Optional,
                "required" => Required,
                "two constructors" => TwoConstructors,
                _ => throw new System.ArgumentOutOfRangeException(nameof(name), name, null)
            };
        }

        /// <summary>A mapper of <c>Src</c> to <paramref name="target" /> in one form, with a probe that reads one member of what it makes.</summary>
        private static string Source(string form, string target, string directives, string member = "Text")
        {
            var scoped = directives.Replace("[MapProperty(", "[MapProperty<Src, Dst>(", System.StringComparison.Ordinal);
            var (onClass, body, read) = form switch
            {
                "declared" => ("", directives + " public partial Dst Map(Src s);", "m.Map(new Src())"),
                "generated" => ("[GenerateMap<Src, Dst>] " + scoped, "", "m.Map(new Src())"),
                "nested" => (scoped, "public partial Outer Map(OuterSrc s);", "m.Map(new OuterSrc()).Item"),
                "element" => (scoped, "public partial List<Dst> Map(List<Src> s);", "m.Map(new List<Src> { new() })[0]"),
                "projection" => ("", directives + " public partial IQueryable<Dst> Project(IQueryable<Src> s);", "m.Project(new[] { new Src() }.AsQueryable()).First()"),
                "nested projection" => ("", directives + " public partial IQueryable<Outer> Project(IQueryable<OuterSrc> s);", "m.Project(new[] { new OuterSrc() }.AsQueryable()).First().Item"),
                _ => throw new System.ArgumentOutOfRangeException(nameof(form), form, null)
            };
            return $$"""
                #nullable enable
                using System.Collections.Generic;
                using System.Linq;
                using DwarfMapper;
                namespace Demo;
                public class Deep { public string Text { get; set; } = "deep"; }
                public class Src { public int Id { get; set; } = 1; public string Text { get; set; } = "text"; public string Other { get; set; } = "other"; public string? Maybe { get; set; } = "maybe"; public int Number { get; set; } = 7; public Deep Inner { get; set; } = new(); }
                {{target}}
                public class OuterSrc { public Src Item { get; set; } = new(); }
                public class Outer { public Dst Item { get; set; } = null!; }
                [DwarfMapper]
                {{onClass}}
                public partial class M { {{body}} private static string Hash(int i) => "#" + i; }
                public static class Probe { public static string Run() { var m = new M(); return {{read}}.{{member}}; } }
                """;
        }

        public static TheoryData<string, string, string, string> Renames()
        {
            var data = new TheoryData<string, string, string, string>();
            foreach (var form in new[] { "declared", "generated", "nested", "element", "projection" })
                foreach (var shape in new[] { "properties", "positional", "get-only", "settable", "optional", "required" })
                {
                    data.Add(form, shape, "[MapProperty(nameof(Src.Other), nameof(Dst.Text))]", "other");
                    data.Add(form, shape, "[MapProperty(\"Inner.Text\", nameof(Dst.Text))]", "deep");
                    data.Add(form, shape, "[MapProperty(nameof(Src.Maybe), nameof(Dst.Text), AllowNull = true)]", "maybe");
                    if (form != "projection")
                    {
                        data.Add(form, shape, "[MapProperty(nameof(Src.Number), nameof(Dst.Text), Use = \"Hash\")]", "#7");
                    }
                }

            return data;
        }

        [Theory]
        [MemberData(nameof(Renames))]
        public void A_directive_reaches_the_member_a_constructor_sets(string form, string shape, string directive, string expected)
        {
            System.ArgumentNullException.ThrowIfNull(directive);
            Assert.Equal(expected, Run(Source(form, Shape(shape), directive)));
        }

        /// <summary>The source has no <c>Label</c>, so a constructor that takes one can be called only with the directive's member.</summary>
        [Theory]
        [InlineData("declared")]
        [InlineData("generated")]
        [InlineData("nested")]
        [InlineData("element")]
        [InlineData("projection")]
        public void The_constructor_is_chosen_with_what_the_directives_supply(string form)
        {
            var target = TwoConstructors.Replace("string text)", "string label)", System.StringComparison.Ordinal)
                .Replace("Text = text;", "Label = label;", System.StringComparison.Ordinal)
                .Replace("Text = \"short\";", "Label = \"short\";", System.StringComparison.Ordinal)
                .Replace("string Text { get; }", "string Label { get; }", System.StringComparison.Ordinal);
            Assert.Equal("other", Run(Source(form, target, "[MapProperty(nameof(Src.Other), nameof(Dst.Label))]", "Label")));
        }

        /// <summary>C# wants a <c>required</c> member in the initializer although a parameter sets it, so the map writes it there too.</summary>
        [Theory]
        [InlineData("declared")]
        [InlineData("generated")]
        [InlineData("nested")]
        [InlineData("element")]
        [InlineData("projection")]
        [InlineData("nested projection")]
        public void A_required_member_a_parameter_sets_is_initialized_as_well(string form)
        {
            Assert.Equal("text", Run(Source(form, Required, "")));
        }

        /// <summary>The initializer of such a member would still read the source member of its own name, so the parameter's name is refused.</summary>
        [Theory]
        [InlineData("declared")]
        [InlineData("generated")]
        [InlineData("nested")]
        [InlineData("projection")]
        public void A_required_member_is_named_by_its_own_name(string form)
        {
            GeneratorAssert.Reports(Source(form, Required, "[MapProperty(nameof(Src.Other), \"text\")]"), "DWARF008");
        }

        /// <summary>A parameter and its member can differ in type, and each takes the value in its own.</summary>
        [Theory]
        [InlineData("declared")]
        [InlineData("projection")]
        public void A_required_member_and_its_parameter_convert_apart(string form)
        {
            const string apart = "public class One { public string Text { get; set; } = \"\"; } public class Two { public string Text { get; set; } = \"\"; } " +
                                 "public class Dst { public Dst(One part) { Text = \"n\" + part.Text; } public required Two Part { get; set; } public string Text { get; } }";
            Assert.Equal("ndeep", Run(Source(form, apart, "[MapIgnoreSource(\"Text\")] [MapIgnore(\"Text\")] [MapProperty(nameof(Src.Inner), nameof(Dst.Part))]")));
        }

        [Theory]
        [InlineData("declared")]
        [InlineData("generated")]
        [InlineData("nested")]
        [InlineData("projection")]
        public void A_parameter_named_by_two_directives_is_reported(string form)
        {
            const string twice = "[MapProperty(nameof(Src.Other), \"text\")] [MapProperty(\"Inner.Text\", nameof(Dst.Text))]";
            var (diagnostics, _) = GeneratorTestHarness.Run(Source(form, GetOnly, twice));
            var reported = Assert.Single(diagnostics, d => d.Id == "DWARF011");
            Assert.Contains("'Text'", reported.GetMessage(System.Globalization.CultureInfo.InvariantCulture), System.StringComparison.Ordinal);
        }

        /// <summary>Two directives under one name are reported by the pass over the members, and once is enough.</summary>
        [Fact]
        public void A_parameter_named_twice_in_one_way_is_reported_once()
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(Source("declared", GetOnly, "[MapProperty(nameof(Src.Other), \"text\")] [MapProperty(\"Inner.Text\", \"text\")]"));
            Assert.Single(diagnostics, d => d.Id == "DWARF011");
        }

        /// <summary>Two parameters that differ in case alone are two members, so each directive is for the one it spells.</summary>
        [Theory]
        [InlineData("[MapProperty(nameof(Src.Other), \"text\")] [MapProperty(\"Inner.Text\", \"Text\")]", "other/deep")]
        [InlineData("[MapProperty(\"Inner.Text\", \"Text\")]", "text/deep")]
        [InlineData("[MapProperty(nameof(Src.Other), \"text\")]", "other/text")]
        public void Parameters_that_differ_in_case_take_the_directive_that_spells_them(string directives, string expected)
        {
            System.ArgumentNullException.ThrowIfNull(directives);
            const string both = "public class Dst { public Dst(string text, string Text) { this.Text = text + \"/\" + Text; } public string Text { get; } }";
            Assert.Equal(expected, Run(Source("declared", both, directives)));
        }

        [Fact]
        public void An_accepted_null_is_not_reported_for_a_constructor_parameter()
        {
            const string accepted = "[MapProperty(nameof(Src.Maybe), nameof(Dst.Text), AllowNull = true)]";
            GeneratorAssert.DoesNotReport(Source("declared", GetOnly, accepted), "DWARF070");
            GeneratorAssert.DoesNotReport(Source("declared", GetOnly, accepted), "DWARF116");
        }

        /// <summary>Compiles the source with the generator, runs <c>Demo.Probe.Run()</c> and returns what it read.</summary>
        private static string Run(string source)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.True(assembly is not null, "did not emit: " + string.Join("; ", diagnostics.Concat(errors).Select(d => d.ToString())));
            return Assert.IsType<string>(assembly.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null));
        }
    }
}
