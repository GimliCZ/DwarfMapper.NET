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

        private const string PositionalOptional = "public record Dst(int Id, string Text = \"default\");";
        private const string SettableOptional = "public class Dst { public Dst(int id, string text = \"default\") { Id = id; Text = text; } public int Id { get; set; } public string Text { get; set; } }";
        private const string Params = "public class Dst { public Dst(int id, params string[] text) { Id = id; Text = text.Length + \" given\"; } public int Id { get; } public string Text { get; } }";

        /// <summary>The shapes of the target, by name.</summary>
        internal static string Shape(string name)
        {
            return name switch
            {
                "properties" => Properties,
                "positional" => Positional,
                "get-only" => GetOnly,
                "settable" => Settable,
                "optional" => Optional,
                "positional, optional" => PositionalOptional,
                "settable, optional" => SettableOptional,
                "params" => Params,
                "required" => Required,
                "two constructors" => TwoConstructors,
                // Set by no constructor, but while the target is built all the same.
                "init" => "public class Dst { public int Id { get; set; } public string Text { get; init; } = \"own\"; }",
                "required, no constructor" => "public class Dst { public int Id { get; set; } public required string Text { get; set; } }",
                "record struct" => "public record struct Dst(int Id, string Text);",
                _ => throw new System.ArgumentOutOfRangeException(nameof(name), name, null)
            };
        }

        private const string Outers = "public partial IQueryable<Outer> Project(IQueryable<OuterSrc> s);";
        private const string OfAnOuter = "m.Project(new[] { new OuterSrc() }.AsQueryable()).First().Item";

        /// <summary>The forms that map the pair in a query: its own, or one over an object that holds it.</summary>
        internal static readonly string[] Queries =
            ["projection", "projection, for its pair", "nested projection", "nested projection, by its map", "nested projection, by its query"];

        /// <summary>Those of them in which nothing but the query maps the pair, so what is wrong with it is said once.</summary>
        internal static readonly string[] QueriesAlone = ["projection", "projection, for its pair", "nested projection"];

        /// <summary>A mapper of <c>Src</c> to <paramref name="target" /> in one form, with a probe that reads one member of what it makes.</summary>
        internal static string Source(string form, string target, string directives, string member = "Text")
        {
            var scoped = directives.Replace("[MapProperty(", "[MapProperty<Src, Dst>(", System.StringComparison.Ordinal)
                .Replace("[MapIgnore(", "[MapIgnore<Dst>(", System.StringComparison.Ordinal);
            // [MapProperty] without its two types is for a method alone, so of a pair of directives it goes there.
            var maps = directives.IndexOf("[MapProperty(", System.StringComparison.Ordinal);
            var (ofTheClass, ofTheMethod) = maps < 0 ? (directives, "") : (directives[..maps], directives[maps..]);
            var (onClass, body, read) = form switch
            {
                "declared" => ("", directives + " public partial Dst Map(Src s);", "m.Map(new Src())"),
                "class-wide" => (ofTheClass, ofTheMethod + " public partial Dst Map(Src s);", "m.Map(new Src())"),
                "declared, for its pair" => (scoped, "public partial Dst Map(Src s);", "m.Map(new Src())"),
                // Under Preserve the member goes to a map of its own, built with what the declared one says.
                "declared, shared" => ("", directives + " public partial Dst Map(Src s); public partial Outer Map(OuterSrc s);", "m.Map(new OuterSrc()).Item"),
                "generated" => ("[GenerateMap<Src, Dst>] " + scoped, "", "m.Map(new Src())"),
                "class-wide, generated" => ("[GenerateMap<Src, Dst>] " + directives, "", "m.Map(new Src())"),
                "configured" => ("[GenerateMap<Src, Dst>]", "private static void Members(MapConfig<Src, Dst> c) => c" + directives + ";", "m.Map(new Src())"),
                "nested" => (scoped, "public partial Outer Map(OuterSrc s);", "m.Map(new OuterSrc()).Item"),
                "element" => (scoped, "public partial List<Dst> Map(List<Src> s);", "m.Map(new List<Src> { new() })[0]"),
                "projection" => ("", directives + " public partial IQueryable<Dst> Project(IQueryable<Src> s);", "m.Project(new[] { new Src() }.AsQueryable()).First()"),
                "projection, for its pair" => (scoped, "public partial IQueryable<Dst> Project(IQueryable<Src> s);", "m.Project(new[] { new Src() }.AsQueryable()).First()"),
                "nested projection" => (scoped, Outers, OfAnOuter),
                "nested projection, by its map" => ("", directives + " public partial Dst Map(Src s); " + Outers, OfAnOuter),
                "nested projection, by its query" => ("", directives + " public partial IQueryable<Dst> Items(IQueryable<Src> s); " + Outers, OfAnOuter),
                _ => throw new System.ArgumentOutOfRangeException(nameof(form), form, null)
            };
            return $$"""
                #nullable enable
                using System.Collections.Generic;
                using System.Linq;
                using DwarfMapper;
                namespace Demo;
                public class Deep { public string Text { get; set; } = "deep"; }
                public class Src { public int Id { get; set; } = 1; public string Text { get; set; } = "text"; public string Other { get; set; } = "other"; public string? Maybe { get; set; } = "maybe"; public string? Missing { get; set; } public int? NoNumber { get; set; } public int Number { get; set; } = 7; public Deep Inner { get; set; } = new(); }
                {{target}}
                public class OuterSrc { public Src Item { get; set; } = new(); }
                public class Outer { public Dst Item { get; set; } = default!; }
                {{(form == "declared, shared" ? "[DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]" : "[DwarfMapper]")}}
                {{onClass}}
                public partial class M { {{body}} private static string Hash(int i) => "#" + i; private static bool Never(Src s) => false; private static bool Always(Src s) => true; }
                public static class Probe { public static string Run() { var m = new M(); return {{read}}.{{member}}; } }
                """;
        }

        public static TheoryData<string, string, string, string> Renames()
        {
            var data = new TheoryData<string, string, string, string>();
            foreach (var form in new[] { "declared", "generated", "nested", "element" }.Concat(Queries))
                foreach (var shape in new[] { "properties", "positional", "get-only", "settable", "optional", "required" })
                {
                    data.Add(form, shape, "[MapProperty(nameof(Src.Other), nameof(Dst.Text))]", "other");
                    data.Add(form, shape, "[MapProperty(\"Inner.Text\", nameof(Dst.Text))]", "deep");
                    data.Add(form, shape, "[MapProperty(nameof(Src.Maybe), nameof(Dst.Text), AllowNull = true)]", "maybe");
                    if (!Queries.Contains(form))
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
        [InlineData("projection, for its pair")]
        [InlineData("nested projection")]
        [InlineData("nested projection, by its map")]
        [InlineData("nested projection, by its query")]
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
        [InlineData("projection, for its pair")]
        [InlineData("nested projection")]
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
        [InlineData("projection, for its pair")]
        [InlineData("nested projection")]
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

        /// <summary>What ignores <c>Text</c> in one form.</summary>
        private static string Ignore(string form)
        {
            return form == "configured" ? ".Ignore(d => d.Text)" : "[MapIgnore(nameof(Dst.Text))]";
        }

        private static readonly string[] MapForms =
            ["declared", "class-wide", "declared, for its pair", "declared, shared", "generated", "class-wide, generated", "configured", "nested", "element"];

        public static TheoryData<string, string, string> Ignored()
        {
            var data = new TheoryData<string, string, string>();
            foreach (var form in MapForms)
            {
                data.Add(form, "properties", "");
                data.Add(form, "optional", "default");
                data.Add(form, "positional, optional", "default");
                data.Add(form, "settable, optional", "default");
                data.Add(form, "params", "0 given");
                data.Add(form, "two constructors", "short");
            }

            foreach (var form in Queries)
            {
                data.Add(form, "properties", "");
                data.Add(form, "two constructors", "short");
            }

            return data;
        }

        /// <summary>An ignored member keeps what it has without the source: its own default, its parameter's, or another constructor's.</summary>
        [Theory]
        [MemberData(nameof(Ignored))]
        public void An_ignored_member_is_not_given_the_value_of_the_source(string form, string shape, string expected)
        {
            Assert.Equal(expected, Run(Source(form, Shape(shape), Ignore(form))));
        }

        private static readonly (string Target, string? Expected)[] Constructed =
        [
            // The annotation chooses the constructor, whatever an ignore would leave without a source.
            ("public class Dst { public Dst(int id) { Id = id; Text = \"short\"; } [DwarfMapperConstructor] public Dst(int id, string text) { Id = id; Text = text; } public int Id { get; } public string Text { get; } }", null),
            // C# wants a `required` member in the initializer beside a parameter that could be left out ...
            ("public class Dst { public Dst(int id, string text = \"default\") { Id = id; Text = text; } public int Id { get; } public required string Text { get; set; } }", null),
            // ... unless the constructor says that it sets it.
            ("public class Dst { [System.Diagnostics.CodeAnalysis.SetsRequiredMembers] public Dst(int id, string text = \"default\") { Id = id; Text = text; } public int Id { get; } public required string Text { get; set; } }", "default"),
            // The parameter spelled as the member is, where another differs from it in case alone.
            ("public class Dst { public Dst(int id, string TEXT = \"other\", string Text = \"default\") { Id = id; this.Text = Text + TEXT.Length; } public int Id { get; } public string Text { get; } }", "default4"),
            // Nothing is taken from a base class's member either.
            ("public class Base { public Base(string text) { Text = text; } public string Text { get; } } public class Dst : Base { public Dst(int id, string text = \"default\") : base(text) { Id = id; } public int Id { get; } }", "default"),
            ("public readonly struct Dst { public Dst(int id, string text = \"default\") { Id = id; Text = text; } public int Id { get; } public string Text { get; } }", "default"),
            ("public readonly record struct Dst(int Id, string Text);", null)
        ];

        public static TheoryData<string, int> ConstructedTargets()
        {
            var data = new TheoryData<string, int>();
            foreach (var form in new[] { "declared", "generated", "nested" })
                for (var i = 0; i < Constructed.Length; i++)
                    data.Add(form, i);

            return data;
        }

        /// <summary>What the constructor makes of an ignored member decides between its default and the report.</summary>
        [Theory]
        [MemberData(nameof(ConstructedTargets))]
        public void An_ignored_member_is_left_to_the_constructor_that_can_do_without_it(string form, int shape)
        {
            var (target, expected) = Constructed[shape];
            var source = Source(form, target, Ignore(form));
            if (expected is null)
            {
                Assert.Single(GeneratorTestHarness.Run(source).Diagnostics, d => d.Id == "DWARF079");
            }
            else
            {
                Assert.Equal(expected, Run(source));
            }
        }

        public static TheoryData<string, string> Needed()
        {
            var data = new TheoryData<string, string>();
            foreach (var form in MapForms.Concat(QueriesAlone))
                foreach (var shape in new[] { "positional", "get-only", "settable", "required" })
                    data.Add(form, shape);

            return data;
        }

        /// <summary>A constructor cannot be called without a parameter that has no default, so there the ignore cannot be kept.</summary>
        [Theory]
        [MemberData(nameof(Needed))]
        public void An_ignored_member_a_constructor_has_to_be_given_is_reported(string form, string shape)
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(Source(form, Shape(shape), Ignore(form)));
            var reports = diagnostics.Where(d => d.Id == "DWARF079").ToList();
            // A shared pair is mapped twice, at the method that declares it and behind the member, and each says so at its place.
            Assert.Equal(form == "declared, shared" ? 2 : 1, reports.Count);
            var reported = reports[0];
            var message = reported.GetMessage(System.Globalization.CultureInfo.InvariantCulture);
            Assert.Contains(form == "nested projection" ? "'Item.Text' cannot be ignored" : "'Text' cannot be ignored", message, System.StringComparison.Ordinal);
            Assert.Contains(shape == "positional" ? "parameter 'Text'" : "parameter 'text'", message, System.StringComparison.Ordinal);

            // A default is no way out of a query, which has to name every argument.
            Assert.EndsWith((QueriesAlone.Contains(form) ? ". Map it" : ". Give the parameter a default, map it") +
                " from another source member with [MapProperty], or mark a constructor without it [DwarfMapperConstructor]; an ignore meant for another map " +
                "belongs on the method of that map, or in [MapIgnore<TTarget>(\"Text\")]",
                message,
                System.StringComparison.Ordinal);

            // What a code fix could write on the method is for a member of the method's own pair.
            Assert.Equal(form != "nested projection", reported.Properties.TryGetValue("Member", out var member));
            Assert.Equal(form == "nested projection" ? null : "Text", member);
            Assert.DoesNotContain(diagnostics, d => d.Id is "DWARF001" or "DWARF024" or "DWARF095");
        }

        /// <summary>The ignore may be meant for another map of the mapper, so the message says how to write it for that one alone.</summary>
        [Fact]
        public void An_ignore_for_every_map_is_reported_where_a_constructor_needs_the_member()
        {
            const string both = """
                #nullable enable
                using DwarfMapper;
                namespace Demo;
                public class Src { public int Id { get; set; } public string Text { get; set; } = ""; }
                public class Plain { public int Id { get; set; } public string Text { get; set; } = ""; }
                public record Dst(int Id, string Text);
                [DwarfMapper] [MapIgnore("Text")] public partial class M { public partial Plain ToPlain(Src s); public partial Dst ToDst(Src s); }
                """;
            var reported = Assert.Single(GeneratorTestHarness.Run(both).Diagnostics, d => d.Id == "DWARF079");
            var message = reported.GetMessage(System.Globalization.CultureInfo.InvariantCulture);
            Assert.Contains("[MapIgnore<TTarget>(\"Text\")]", message, System.StringComparison.Ordinal);
            Assert.Contains("'Demo.Dst'", message, System.StringComparison.Ordinal);
            Assert.DoesNotContain("Plain", message, System.StringComparison.Ordinal);
        }

        public static TheoryData<string, string, string> IgnoredAndMapped()
        {
            var data = new TheoryData<string, string, string>();
            foreach (var form in new[] { "declared", "class-wide", "generated", "nested" }.Concat(QueriesAlone))
                foreach (var shape in new[] { "properties", "positional", "get-only", "optional", "required" })
                    data.Add(form, shape, "nameof(Dst.Text)");

            foreach (var form in new[] { "declared", "generated", "nested" }.Concat(QueriesAlone))
                foreach (var shape in new[] { "get-only", "optional" })
                    data.Add(form, shape, "\"text\"");

            return data;
        }

        /// <summary>One of the two has to go, whichever of its names the parameter is mapped by.</summary>
        [Theory]
        [MemberData(nameof(IgnoredAndMapped))]
        public void A_member_ignored_and_mapped_at_once_is_reported(string form, string shape, string mapped)
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(Source(form, Shape(shape), "[MapIgnore(nameof(Dst.Text))] [MapProperty(nameof(Src.Other), " + mapped + ")]"));
            var reported = Assert.Single(diagnostics, d => d.Id == "DWARF012");
            Assert.Contains("'Text'", reported.GetMessage(System.Globalization.CultureInfo.InvariantCulture), System.StringComparison.Ordinal);
            Assert.DoesNotContain(diagnostics, d => d.Id is "DWARF079" or "DWARF024");
        }

        /// <summary>A query's expression has to name every argument, so what a parameter would default to cannot be left to it.</summary>
        [Theory]
        [InlineData("optional")]
        [InlineData("positional, optional")]
        [InlineData("params")]
        public void A_projection_cannot_leave_an_ignored_parameter_out(string shape)
        {
            foreach (var form in QueriesAlone)
            {
                var (diagnostics, _) = GeneratorTestHarness.Run(Source(form, Shape(shape), Ignore(form)));
                var reported = Assert.Single(diagnostics, d => d.Id == "DWARF028");
                Assert.Equal($"Projection member '{(form == "nested projection" ? "Item." : "")}Text' cannot be translated to SQL: [MapIgnore] would leave the constructor's parameter 'Text' to its " +
                             "default, and an expression tree cannot leave an argument out (CS0854); map this type at runtime, or mark a constructor without the parameter [DwarfMapperConstructor].",
                    reported.GetMessage(System.Globalization.CultureInfo.InvariantCulture), ignoreCase: true);
                Assert.DoesNotContain(diagnostics, d => d.Id is "DWARF024" or "DWARF079");
            }
        }

        /// <summary>An ignore names a member. One that names the parameter instead is reported as excluding nothing, and excludes nothing.</summary>
        [Theory]
        [InlineData("declared")]
        [InlineData("class-wide")]
        [InlineData("declared, for its pair")]
        [InlineData("generated")]
        [InlineData("nested")]
        [InlineData("projection")]
        [InlineData("projection, for its pair")]
        [InlineData("nested projection")]
        public void An_ignore_that_names_the_parameter_itself_is_reported(string form)
        {
            var source = Source(form, Optional, "[MapIgnore(\"text\")]");
            GeneratorAssert.Reports(source, "DWARF095");
            Assert.Equal("text", Run(source));
        }

        public static TheoryData<string, bool> Internal()
        {
            var data = new TheoryData<string, bool>();
            foreach (var form in new[] { "declared", "generated", "nested" }.Concat(QueriesAlone))
            {
                data.Add(form, true);
                data.Add(form, false);
            }

            return data;
        }

        /// <summary>A mapper that may see an internal member can ignore it. To any other it is no member, and the ignore is reported.</summary>
        [Theory]
        [MemberData(nameof(Internal))]
        public void An_internal_member_is_ignored_where_the_mapper_may_see_it(string form, bool allowed)
        {
            var source = Source(form, GetOnly.Replace("public string Text", "internal string Text", System.StringComparison.Ordinal), Ignore(form))
                .Replace("[DwarfMapper]", "[DwarfMapper(AllowNonPublic = " + (allowed ? "true" : "false") + ")]", System.StringComparison.Ordinal);
            var ids = GeneratorTestHarness.Run(source).Diagnostics.Select(d => d.Id).ToList();
            Assert.Contains(allowed ? "DWARF079" : "DWARF095", ids);
            Assert.DoesNotContain(allowed ? "DWARF095" : "DWARF079", ids);
        }

        /// <summary>The type that holds its own map ignores one of its members on the member itself.</summary>
        [Theory]
        [InlineData("string text = \"default\"", "default", null)]
        [InlineData("string text", null, "DWARF079")]
        public void A_member_ignored_where_it_is_declared_is_not_given_the_value_of_the_source(string parameter, string? expected, string? id)
        {
            var source = $$"""
                #nullable enable
                using DwarfMapper;
                namespace Demo;
                public class Src { public int Id { get; set; } = 1; public string Text { get; set; } = "text"; }
                [GenerateMap<Src, Dst>] public sealed class Dst
                {
                    public Dst(int id, {{parameter}}) { Id = id; Text = text; }
                    public int Id { get; }
                    [MapIgnore] public string Text { get; }
                }
                public static class Probe { public static string Run() => new DstMapper().Map(new Src()).Text; }
                """;
            if (id is null)
            {
                Assert.Equal(expected, Run(source));
            }
            else
            {
                GeneratorAssert.Reports(source, id);
            }
        }

        /// <summary>The value of an ignored member is not read, and <c>RequiredMapping = Both</c> says so as it does for a property.</summary>
        [Theory]
        [InlineData("properties")]
        [InlineData("optional")]
        public void The_source_of_an_ignored_member_is_not_counted_as_read(string shape)
        {
            var source = Source("declared", Shape(shape), Ignore("declared")).Replace("[DwarfMapper]", "[DwarfMapper(RequiredMapping = RequiredMappingStrategy.Both)]", System.StringComparison.Ordinal);
            Assert.Contains(GeneratorTestHarness.Run(source).Diagnostics, d => d.Id == "DWARF039" && d.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("'Text'", System.StringComparison.Ordinal));
        }

        /// <summary>A flattened graph fills its member itself. The parameter that sets the member too is given the source's, as ever.</summary>
        [Fact]
        public void A_flattened_graph_may_fill_a_member_a_constructor_needs()
        {
            const string graph = """
                #nullable enable
                using System.Collections.Generic;
                using System.Linq;
                using DwarfMapper;
                namespace Demo;
                public class Node { public int X { get; set; } public Node? Next { get; set; } }
                public class NodeDto { public int X { get; set; } public NodeDto? Next { get; set; } }
                public class Root { public int Id { get; set; } = 1; public Node? Entry { get; set; } public List<Node> Nodes { get; set; } = new(); }
                public record RootDto(int Id, List<NodeDto> Nodes);
                [DwarfMapper] public partial class M { [FlattenGraph("Entry", "Nodes")] public partial RootDto Map(Root r); }
                public static class Probe { public static string Run() => string.Join(" ", new M().Map(new Root { Entry = new Node { X = 1, Next = new Node { X = 2 } } }).Nodes.Select(n => n.X)); }
                """;
            Assert.Equal("1 2", Run(graph));
        }

        /// <summary>Compiles the source with the generator, runs <c>Demo.Probe.Run()</c> and returns what it read.</summary>
        internal static string Run(string source)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.True(assembly is not null, "did not emit: " + string.Join("; ", diagnostics.Concat(errors).Select(d => d.ToString())));
            return Assert.IsType<string>(assembly.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null));
        }
    }
}
