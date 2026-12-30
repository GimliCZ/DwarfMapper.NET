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
    ///     What a <c>[MapProperty]</c> says beyond the two names it joins, for a member that is set while the target is built: by a
    ///     constructor, by the object initializer alone, or by a <c>[MapConstructor]</c> factory. It is applied there or refused, as
    ///     it is for a member that is assigned afterwards (round 37, M-01 and M-16).
    /// </summary>
    public class ConstructorSetMemberModifierTests
    {
        private static readonly string[] ByConstructor = ["positional", "get-only", "settable", "optional", "required", "record struct"];
        private static readonly string[] ScopedForms = ["declared", "declared, for its pair", "declared, shared", "generated", "configured", "nested", "element"];

        private static string Substitute(string form, string member)
        {
            return form == "configured" ? $".MapOr(d => d.Text, s => s.{member}, \"sub\")" : $"[MapProperty(nameof(Src.{member}), nameof(Dst.Text), NullSubstitute = \"sub\")]";
        }

        private static string Guard(string form, string predicate)
        {
            return form == "configured" ? $".MapWhen(d => d.Text, s => s.Other, {predicate})" : $"[MapProperty(nameof(Src.Other), nameof(Dst.Text), When = \"{predicate}\")]";
        }

        private static Diagnostic[] Reports(string source, string id)
        {
            return GeneratorTestHarness.Run(source).Diagnostics.Where(d => d.Id == id).ToArray();
        }

        private static string Text(Diagnostic diagnostic)
        {
            return diagnostic.GetMessage(CultureInfo.InvariantCulture);
        }

        /// <summary>A shared pair is mapped at the method that declares it and behind the member, and each says what is wrong at its place.</summary>
        private static int Places(string form)
        {
            return form == "declared, shared" ? 2 : 1;
        }

        public static TheoryData<string, string> Substituted()
        {
            var data = new TheoryData<string, string>();
            foreach (var form in ScopedForms)
                foreach (var shape in ByConstructor.Append("properties").Append("init"))
                    data.Add(form, shape);
            return data;
        }

        [Theory]
        [MemberData(nameof(Substituted))]
        public void A_null_is_replaced_where_a_constructor_sets_the_member(string form, string shape)
        {
            var missing = Source(form, Shape(shape), Substitute(form, "Missing"));
            Assert.Equal("sub", Run(missing));
            Assert.Equal("maybe", Run(Source(form, Shape(shape), Substitute(form, "Maybe"))));
            // Nothing is left to report of the null: DWARF070 advised the substitute that stood there.
            Assert.Empty(Reports(missing, "DWARF070"));
            // And nothing says that a factory has given the member its value.
            Assert.Empty(Reports(missing, "DWARF080"));
        }

        [Theory]
        [InlineData("positional")]
        [InlineData("get-only")]
        [InlineData("required")]
        [InlineData("properties")]
        public void A_null_number_is_replaced_as_well(string shape)
        {
            Assert.Equal("5", Run(Source("declared", Shape(shape), "[MapProperty(nameof(Src.NoNumber), nameof(Dst.Id), NullSubstitute = 5)]", "Id.ToString()")));
        }

        /// <summary>
        ///     <c>s.Number ?? 5</c> is no C# where the left side is never null (CS0019), and the reader of that error cannot edit the
        ///     file it is in. A reference declared not to be null still takes a substitute, as C# lets it.
        /// </summary>
        [Theory]
        [InlineData("positional")]
        [InlineData("get-only")]
        [InlineData("required")]
        [InlineData("properties")]
        public void A_substitute_for_a_number_that_is_never_null_is_reported(string shape)
        {
            var report = Assert.Single(Reports(Source("declared", Shape(shape), "[MapProperty(nameof(Src.Number), nameof(Dst.Id), NullSubstitute = 5)]", "Id.ToString()"), "DWARF049"));
            Assert.Contains("'Id' has nothing to replace: 'int' is never null", Text(report), StringComparison.Ordinal);
            Assert.Equal("other", Run(Source("declared", Shape(shape), Substitute("declared", "Other"))));
        }

        /// <summary>The parameter's own name serves as well, and what belongs to the directive is found under the name it was written with.</summary>
        [Theory]
        [InlineData("[MapProperty(nameof(Src.Missing), \"text\", NullSubstitute = \"sub\")]", "sub")]
        [InlineData("[MapProperty(nameof(Src.Number), \"text\", StringFormat = \"D3\")]", "007")]
        public void A_directive_that_names_the_parameter_is_applied_in_full(string directive, string expected)
        {
            ArgumentNullException.ThrowIfNull(directive);
            Assert.Equal(expected, Run(Source("declared", Shape("get-only"), directive)));
        }

        public static TheoryData<string, string> Formatted()
        {
            var data = new TheoryData<string, string>();
            foreach (var form in new[] { "declared", "class-wide", "declared, shared" })
                foreach (var shape in ByConstructor.Append("properties").Append("init"))
                    data.Add(form, shape);
            return data;
        }

        /// <summary>The mapper has a method that would take the number. A format says how this one is written, so it comes first.</summary>
        [Theory]
        [MemberData(nameof(Formatted))]
        public void A_format_applies_where_a_constructor_sets_the_member(string form, string shape)
        {
            var source = Source(form, Shape(shape), "[MapProperty(nameof(Src.Number), nameof(Dst.Text), StringFormat = \"D3\")]");
            Assert.Equal("007", Run(source));
            GeneratorAssert.EmitsCompilableCode(source);
        }

        /// <summary>The helper the format took the place of is not left behind.</summary>
        [Theory]
        [InlineData("positional")]
        [InlineData("properties")]
        public void The_conversion_a_format_replaces_is_not_generated(string shape)
        {
            var source = Source("declared", Shape(shape), "[MapProperty(nameof(Src.Number), nameof(Dst.Text), StringFormat = \"D3\")]")
                .Replace("private static string Hash(int i) => \"#\" + i;", "", StringComparison.Ordinal);
            Assert.Equal("007", Run(source));
            var helpers = GeneratorTestHarness.Run(source).GeneratedSource.Split('\n').Where(l => l.Contains("private static string __DwarfMap_", StringComparison.Ordinal)).ToList();
            Assert.Contains("\"D3\"", Assert.Single(helpers), StringComparison.Ordinal);
        }

        /// <summary>Only what the formatted value itself brought in is taken back: the member before it goes through the same helper.</summary>
        [Theory]
        [InlineData("public record Dst(string Id, string Text);")]
        [InlineData("public class Dst { public string Id { get; set; } = \"\"; public string Text { get; set; } = \"\"; }")]
        public void The_conversion_another_member_needs_stays(string target)
        {
            const string directives = "[MapProperty(nameof(Src.Id), nameof(Dst.Id))] [MapProperty(nameof(Src.Number), nameof(Dst.Text), StringFormat = \"D3\")]";
            foreach (var (member, value) in new[] { ("Id", "1"), ("Text", "007") })
                Assert.Equal(value,
                    Run(Source("declared", target, directives, member)
                        .Replace("private static string Hash(int i) => \"#\" + i;", "", StringComparison.Ordinal)));
        }

        public static TheoryData<string, string, string, string> Misused()
        {
            var data = new TheoryData<string, string, string, string>();
            // A required member is written twice, as its parameter's argument and in the initializer, and is reported once.
            foreach (var shape in new[] { "positional", "get-only", "optional", "required", "properties" })
            {
                data.Add(shape, "[MapProperty(nameof(Src.Number), nameof(Dst.Text), Use = \"Hash\", NullSubstitute = \"sub\")]", "DWARF049", "together with a converter");
                data.Add(shape, "[MapProperty(nameof(Src.Missing), nameof(Dst.Text), NullSubstitute = 5)]", "DWARF049", "[MapProperty(NullSubstitute=)] for 'Text': constant of type 'int' is not assignable to 'string'");
                data.Add(shape, "[MapProperty(nameof(Src.Number), nameof(Dst.Text), Use = \"Hash\", StringFormat = \"D3\")]", "DWARF073", "cannot be combined with Use=");
                data.Add(shape, "[MapProperty(nameof(Src.Other), nameof(Dst.Text), StringFormat = \"D3\")]", "DWARF073", "IFormattable");
                data.Add(shape, "[MapProperty(nameof(Src.Number), nameof(Dst.Id), StringFormat = \"D3\")]", "DWARF073", "needs a string destination");
            }

            return data;
        }

        [Theory]
        [MemberData(nameof(Misused))]
        public void A_modifier_that_does_not_fit_is_reported_where_a_constructor_sets_the_member(string shape, string directive, string id, string says)
        {
            ArgumentNullException.ThrowIfNull(directive);
            Assert.Contains(says, Text(Assert.Single(Reports(Source("declared", Shape(shape), directive), id))), StringComparison.Ordinal);
        }

        public static TheoryData<string, string, string> Guarded()
        {
            var data = new TheoryData<string, string, string>();
            foreach (var form in ScopedForms)
            {
                foreach (var shape in ByConstructor)
                    data.Add(form, shape, "the constructor parameter '");
                data.Add(form, "init", "it is init-only");
                data.Add(form, "required, no constructor", "it is required");
            }

            return data;
        }

        /// <summary>
        ///     A guard leaves the member out of the map when its predicate says no. A value that is needed to build the target cannot be
        ///     left out: the constructor's was mapped all the same, and the initializer's did not compile (CS8852, CS9035).
        /// </summary>
        [Theory]
        [MemberData(nameof(Guarded))]
        public void A_guard_on_a_member_set_while_the_target_is_built_is_refused(string form, string shape, string because)
        {
            foreach (var predicate in new[] { "Never", "Always" })
            {
                var source = Source(form, Shape(shape), Guard(form, predicate));
                var reports = Reports(source, "DWARF050");
                Assert.Equal(Places(form), reports.Length);
                Assert.All(reports, d => Assert.Contains("'Text'", Text(d), StringComparison.Ordinal));
                Assert.All(reports, d => Assert.Contains(because, Text(d), StringComparison.Ordinal));
                Assert.All(reports, d => Assert.EndsWith(
                    ", so it is set while the object is built, and a guard can only leave out what is assigned afterwards. Remove the guard, or make the member one with an " +
                    "ordinary setter that is not required and that no constructor sets",
                    Text(d),
                    StringComparison.Ordinal));
                Assert.Empty(Reports(source, "DWARF066"));
            }
        }

        [Theory]
        [InlineData("public class Dst { public int Id { get; set; } public string Text { get; set; } = \"\"; }")]
        [InlineData("public class Dst { public int Id { get; init; } public string Text { get; set; } = \"\"; }")]
        [InlineData("public class Dst { public required int Id { get; set; } public string Text { get; set; } = \"\"; }")]
        [InlineData("public class Dst { [System.Diagnostics.CodeAnalysis.SetsRequiredMembers] public Dst() { Text = \"\"; } public int Id { get; set; } public required string Text { get; set; } }")]
        public void A_guard_on_a_member_assigned_afterwards_is_kept(string target)
        {
            Assert.Equal("", Run(Source("declared", target, Guard("declared", "Never"))));
            Assert.Equal("other", Run(Source("declared", target, Guard("declared", "Always"))));
        }

        /// <summary>The constructor has set it, and <c>init</c> lets nothing else do so.</summary>
        [Fact]
        public void A_guard_on_a_required_member_that_is_init_only_is_refused_whoever_sets_it()
        {
            const string target = "public class Dst { [System.Diagnostics.CodeAnalysis.SetsRequiredMembers] public Dst() { Text = \"\"; } public int Id { get; set; } public required string Text { get; init; } }";
            Assert.Contains("it is init-only", Text(Assert.Single(Reports(Source("declared", target, Guard("declared", "Never")), "DWARF050"))), StringComparison.Ordinal);
        }

        private static string Updated(string shape)
        {
            return Source("declared", Shape(shape), "")
                .Replace("public partial Dst Map(Src s);", Guard("declared", "Never") + " public partial void Map(Src s, Dst d);", StringComparison.Ordinal)
                .Replace("return m.Map(new Src()).Text;", "var d = new Dst { Text = \"own\" }; m.Map(new Src(), d); return d.Text;", StringComparison.Ordinal);
        }

        /// <summary>An update writes into an object that is there, so a <c>required</c> member is one like any other.</summary>
        [Fact]
        public void A_guard_on_a_required_member_of_an_updated_object_is_kept()
        {
            Assert.Equal("own", Run(Updated("required, no constructor")));
        }

        /// <summary>It cannot write an <c>init</c>-only member at all, guarded or not, which is the one thing to say.</summary>
        [Fact]
        public void An_init_only_member_of_an_updated_object_is_reported_for_itself()
        {
            var source = Updated("init");
            Assert.Single(Reports(source, "DWARF007"));
            Assert.Empty(Reports(source, "DWARF050"));
        }

        public static TheoryData<string, string> Kept()
        {
            var data = new TheoryData<string, string>();
            foreach (var form in ScopedForms.Where(f => f != "configured"))
                foreach (var shape in ByConstructor.Append("properties").Append("init"))
                    data.Add(form, shape);
            return data;
        }

        /// <summary>A default nothing leaves in place is accepted for nothing.</summary>
        [Theory]
        [MemberData(nameof(Kept))]
        public void An_accepted_default_without_a_guard_is_reported(string form, string shape)
        {
            var source = Source(form, Shape(shape), "[MapProperty(nameof(Src.Other), nameof(Dst.Text), KeepDefault = true)]");
            var reports = Reports(source, "DWARF116");
            Assert.Equal(Places(form), reports.Length);
            Assert.All(reports, d => Assert.Contains("no When guard", Text(d), StringComparison.Ordinal));
        }

        private static string Made(string directives, string member = "Text")
        {
            const string target = "public class Dst { public int Id { get; set; } public string Text { get; init; } = \"\"; public string Extra { get; init; } = \"\"; public string Plain { get; } = \"plain\"; }";
            return Source("generated", target, "[MapConstructor<Src, Dst>(\"Make\")] " + directives, member)
                .Replace("private static bool Never", "private static Dst Make(Src s) => new() { Text = \"made\", Extra = \"made\" }; private static bool Never", StringComparison.Ordinal);
        }

        /// <summary>
        ///     A factory has given its <c>init</c>-only members their values. That a source member of the same name does not reach one is
        ///     a hint, because the factory may mean it. A directive that names one is there to be followed, so it is a warning.
        /// </summary>
        [Theory]
        [InlineData("[MapProperty(nameof(Src.Other), nameof(Dst.Text))]", "Text")]
        [InlineData("[MapProperty(nameof(Src.Text), nameof(Dst.Text))]", "Text")]
        [InlineData("[MapProperty(nameof(Src.Other), nameof(Dst.Extra))]", "Extra")]
        [InlineData("[MapProperty(nameof(Src.Other), nameof(Dst.Plain))]", "Plain")]
        [InlineData("[MapProperty(nameof(Src.Other), nameof(Dst.Text), When = \"Never\")]", "Text")]
        public void A_directive_for_a_member_the_factory_sets_is_reported(string directive, string member)
        {
            var reported = Assert.Single(Reports(Made(directive), "DWARF080"), d => Text(d).Contains("'" + member + "'", StringComparison.Ordinal));
            Assert.Equal(DiagnosticSeverity.Warning, reported.Severity);
            Assert.Contains("so the [MapConstructor] factory owns it and the value its [MapProperty] asks for is discarded", Text(reported), StringComparison.Ordinal);
            // And nothing is written over what the factory made.
            Assert.Equal(member == "Plain" ? "plain" : "made", Run(Made(directive, member)));
        }

        /// <summary>A read-only member as well: whatever sets it, it is not this map.</summary>
        [Theory]
        [InlineData("{ get; init; } = \"plain\";")]
        [InlineData("{ get; } = \"plain\";")]
        public void A_source_member_the_factory_leaves_out_is_a_hint(string accessors)
        {
            var source = Made("").Replace("{ get; } = \"plain\";", accessors, StringComparison.Ordinal)
                .Replace("public class Src { ", "public class Src { public string Plain { get; set; } = \"\"; ", StringComparison.Ordinal);
            var reports = Reports(source, "DWARF080");
            Assert.All(reports, d => Assert.Equal(DiagnosticSeverity.Info, d.Severity));
            Assert.All(reports, d => Assert.Contains("so the [MapConstructor] factory owns it and the matching source value is discarded", Text(d), StringComparison.Ordinal));
            Assert.Single(reports, d => Text(d).Contains("'Text'", StringComparison.Ordinal));
            Assert.Single(reports, d => Text(d).Contains("'Plain'", StringComparison.Ordinal));
            Assert.Equal(2, reports.Length);
        }

        [Fact]
        public void A_member_the_factory_sets_cannot_be_ignored_and_mapped_at_once()
        {
            var source = Made("[MapIgnore(nameof(Dst.Text))] [MapProperty(nameof(Src.Other), nameof(Dst.Text))]");
            Assert.Single(Reports(source, "DWARF012"));
            Assert.Empty(Reports(source, "DWARF080"));
        }

        /// <summary>There is no constructor whose parameter the name could be.</summary>
        [Fact]
        public void A_directive_beside_a_factory_names_a_member()
        {
            Assert.Contains("'text'", Text(Assert.Single(Reports(Made("[MapProperty(nameof(Src.Other), \"text\")]"), "DWARF008"))), StringComparison.Ordinal);
        }
    }
}
