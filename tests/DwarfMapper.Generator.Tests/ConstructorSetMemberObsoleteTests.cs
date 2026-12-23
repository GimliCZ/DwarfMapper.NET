// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;
using static DwarfMapper.Generator.Tests.ConstructorSetMemberDirectiveTests;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     <c>IgnoreObsoleteMembers</c> leaves an <c>[Obsolete]</c> member of the target out, "neither required nor auto-populated",
    ///     and a <c>[MapProperty]</c> maps one all the same. The member pass did that. A constructor's parameter was given the
    ///     source's value whatever its member said (round 37).
    /// </summary>
    public class ConstructorSetMemberObsoleteTests
    {
        private static readonly string[] Created = ["declared", "declared, shared", "generated", "nested", "element"];
        private static readonly string[] Projected = ["projection", "nested projection"];

        /// <summary>The shape with its member retired, in a mapper that leaves retired members out.</summary>
        private static string Retired(string form, string shape, string directives, bool leftOut = true)
        {
            var target = Shape(shape).Replace("(int Id, string Text", "(int Id, [property: System.Obsolete] string Text", StringComparison.Ordinal)
                .Replace("public string Text", "[System.Obsolete] public string Text", StringComparison.Ordinal)
                .Replace("public required string Text", "[System.Obsolete] public required string Text", StringComparison.Ordinal);
            Assert.Contains("System.Obsolete]", target, StringComparison.Ordinal);
            var source = Source(form, target, directives);
            return leftOut
                ? source.Replace("[DwarfMapper]", "[DwarfMapper(IgnoreObsoleteMembers = true)]", StringComparison.Ordinal)
                    .Replace("[DwarfMapper(Ref", "[DwarfMapper(IgnoreObsoleteMembers = true, Ref", StringComparison.Ordinal)
                : source;
        }

        private static Diagnostic[] Reports(string source, string id)
        {
            return GeneratorTestHarness.Run(source).Diagnostics.Where(d => d.Id == id).ToArray();
        }

        public static TheoryData<string, string, string> LeftOut()
        {
            var data = new TheoryData<string, string, string>();
            foreach (var form in Created)
            {
                data.Add(form, "properties", "");
                data.Add(form, "init", "own");
                data.Add(form, "optional", "default");
                data.Add(form, "positional, optional", "default");
                data.Add(form, "settable, optional", "default");
                data.Add(form, "params", "0 given");
                data.Add(form, "two constructors", "short");
            }

            foreach (var form in Projected)
            {
                data.Add(form, "properties", "");
                data.Add(form, "init", "own");
                data.Add(form, "two constructors", "short");
            }

            return data;
        }

        [Theory]
        [MemberData(nameof(LeftOut))]
        public void A_retired_member_keeps_its_own_value(string form, string shape, string expected)
        {
            Assert.Equal(expected, Run(Retired(form, shape, "")));
        }

        [Theory]
        [InlineData("declared", "positional")]
        [InlineData("generated", "get-only")]
        [InlineData("nested", "optional")]
        [InlineData("projection", "positional")]
        [InlineData("nested projection", "properties")]
        public void Without_the_option_it_is_a_member_like_any_other(string form, string shape)
        {
            Assert.Equal("text", Run(Retired(form, shape, "", false)));
        }

        public static TheoryData<string, string> Mandatory()
        {
            var data = new TheoryData<string, string>();
            foreach (var form in Created.Concat(Projected))
                foreach (var shape in new[] { "positional", "get-only", "settable", "required", "record struct" })
                    data.Add(form, shape);
            return data;
        }

        /// <summary>The call needs the argument, so the member cannot be left out: said once for each map, with the ways out there are.</summary>
        [Theory]
        [MemberData(nameof(Mandatory))]
        public void A_retired_member_a_constructor_has_to_be_given_is_reported(string form, string shape)
        {
            var source = Retired(form, shape, "");
            var reports = Reports(source, "DWARF079");
            Assert.Equal(form == "declared, shared" ? 2 : 1, reports.Length);
            foreach (var text in reports.Select(d => d.GetMessage(CultureInfo.InvariantCulture)))
            {
                Assert.Contains(form == "nested projection" ? "'Item.Text' cannot be ignored" : "'Text' cannot be ignored", text, StringComparison.Ordinal);
                Assert.Contains("IgnoreObsoleteMembers", text, StringComparison.Ordinal);
                Assert.Contains("constructor of 'Demo.Dst'", text, StringComparison.Ordinal);
                Assert.Contains("[DwarfMapperConstructor]", text, StringComparison.Ordinal);
                Assert.DoesNotContain("[MapIgnore", text, StringComparison.Ordinal);
                // No default helps in an expression tree, and no directive reaches an object inside one.
                Assert.Equal(!Projected.Contains(form), text.Contains("a default", StringComparison.Ordinal));
                Assert.Equal(form != "nested projection", text.Contains("[MapProperty]", StringComparison.Ordinal));
                Assert.Equal(form == "nested projection", text.Contains("at runtime", StringComparison.Ordinal));
            }

            Assert.Empty(Reports(source, "DWARF024"));
        }

        public static TheoryData<string, string, string> OptedIn()
        {
            var data = new TheoryData<string, string, string>();
            foreach (var form in Created.Append("projection"))
            {
                foreach (var shape in new[] { "properties", "positional", "get-only", "settable", "optional", "positional, optional", "required", "two constructors", "record struct" })
                    data.Add(form, shape, "nameof(Dst.Text)");
                foreach (var shape in new[] { "get-only", "settable", "optional", "two constructors" })
                    data.Add(form, shape, "\"text\"");
            }

            return data;
        }

        /// <summary>A directive that names the member, or the parameter that sets it, maps it all the same.</summary>
        [Theory]
        [MemberData(nameof(OptedIn))]
        public void A_retired_member_a_directive_names_is_mapped(string form, string shape, string target)
        {
            Assert.Equal("other", Run(Retired(form, shape, "[MapProperty(nameof(Src.Other), " + target + ")]")));
        }

        /// <summary>An expression tree cannot leave an argument out, so a default is out of reach there.</summary>
        [Theory]
        [InlineData("optional")]
        [InlineData("positional, optional")]
        [InlineData("params")]
        public void A_projection_cannot_leave_a_retired_member_to_its_default(string shape)
        {
            foreach (var form in Projected)
            {
                var report = Assert.Single(Reports(Retired(form, shape, ""), "DWARF028"));
                Assert.Contains("IgnoreObsoleteMembers", report.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
                Assert.DoesNotContain("[MapIgnore]", report.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            }
        }

        /// <summary>C# wants a <c>required</c> member in the initializer whoever leaves it out, unless the constructor answers for it.</summary>
        [Theory]
        [InlineData("declared", "'Text'", "[MapValue(\"Text\", …)]")]
        [InlineData("projection", "'Text'", "[MapValue(\"Text\", …)]")]
        [InlineData("nested projection", "'Item.Text'", "Map this type at runtime")]
        public void A_retired_member_the_initializer_has_to_name_is_reported(string form, string named, string remedy)
        {
            var source = Retired(form, "required, no constructor", "");
            var text = Assert.Single(Reports(source, "DWARF079")).GetMessage(CultureInfo.InvariantCulture);
            Assert.Contains(named, text, StringComparison.Ordinal);
            Assert.Contains(remedy, text, StringComparison.Ordinal);

            var answered = source.Replace("public class Dst {", "public class Dst { [System.Diagnostics.CodeAnalysis.SetsRequiredMembers] public Dst() { Text = \"own\"; }", StringComparison.Ordinal);
            Assert.Equal("own", Run(answered));
        }

        /// <summary>A field nobody outside can name is no member of the map, whatever a parameter is called.</summary>
        [Theory]
        [InlineData("declared")]
        [InlineData("generated")]
        [InlineData("nested")]
        [InlineData("projection")]
        [InlineData("nested projection")]
        public void An_obsolete_field_behind_a_member_retires_nothing(string form)
        {
            const string field = "public class Dst { [System.Obsolete] private readonly string text; public Dst(int id, string text) { Id = id; this.text = text; } public int Id { get; } public string Text => text; }";
            var source = Source(form, field, "").Replace("[DwarfMapper]", "[DwarfMapper(IgnoreObsoleteMembers = true)]", StringComparison.Ordinal);
            Assert.Equal("text", Run(source));
        }

        /// <summary>What is written down is what is answered: the directive, not the option that would have done the same.</summary>
        [Fact]
        public void A_retired_member_that_is_ignored_as_well_is_reported_for_its_directive()
        {
            var report = Assert.Single(Reports(Retired("declared", "positional", "[MapIgnore(nameof(Dst.Text))]"), "DWARF079"));
            Assert.Contains("[MapIgnore<TTarget>(\"Text\")]", report.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.Equal("default", Run(Retired("declared", "optional", "[MapIgnore(nameof(Dst.Text))]")));
        }

        /// <summary>A constant names the member too, and is refused for a parameter as it is without the option.</summary>
        [Theory]
        [InlineData("declared")]
        [InlineData("declared, for its pair")]
        [InlineData("generated")]
        [InlineData("nested")]
        [InlineData("projection")]
        public void A_value_for_a_retired_member_is_the_only_thing_reported(string form)
        {
            const string value = "[MapValue(nameof(Dst.Text), \"v\")]";
            // Without types it is for a method alone.
            string At(string shape) => form is "declared" or "projection"
                ? Retired(form, shape, value)
                : Retired(form, shape, "").Replace("public partial class M", value.Replace("[MapValue(", "[MapValue<Dst>(", StringComparison.Ordinal) + " public partial class M", StringComparison.Ordinal);
            Assert.Single(Reports(At("positional"), "DWARF042"));
            Assert.Empty(Reports(At("positional"), "DWARF079"));
            Assert.Equal("v", Run(At("properties")));
        }
    }
}
