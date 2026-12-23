// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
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
                Assert.Contains("cannot be translated to SQL: IgnoreObsoleteMembers would leave the constructor's parameter '", report.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
                Assert.Contains("' to its default, and an expression tree cannot leave an argument out (CS0854); map this type at runtime, or mark a constructor without the parameter " +
                                "[DwarfMapperConstructor]", report.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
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

        /// <summary>A field nobody outside can name is no member of the map, whatever a parameter is called. Nor is a static property.</summary>
        [Theory]
        [InlineData("declared")]
        [InlineData("generated")]
        [InlineData("nested")]
        [InlineData("projection")]
        [InlineData("nested projection")]
        public void What_is_no_member_of_the_map_retires_nothing(string form)
        {
            foreach (var behind in new[] { "private readonly string text;", "public static string text { get; set; } = \"static\";" })
            {
                var target = "public class Dst { [System.Obsolete] " + behind + " public Dst(int id, string text) { Id = id; Text = text; } public int Id { get; } public string Text { get; } }";
                var source = Source(form, target, "").Replace("[DwarfMapper]", "[DwarfMapper(IgnoreObsoleteMembers = true)]", StringComparison.Ordinal);
                Assert.Equal("text", Run(source));
            }
        }

        /// <summary>What <c>Text</c> of the target is, with what a map leaves in it: the source's <c>text</c>, or the target's own where it is retired.</summary>
        private static readonly Dictionary<string, (string Target, string Expected)> Inherited = new(StringComparer.Ordinal)
        {
            // A name means its most derived member, so what the new one hides has no say.
            ["new, set by a constructor"] = (
                "public class Old { [System.Obsolete] public object Text { get; set; } = \"old\"; } public class Dst : Old { public Dst(int id, string text) { Id = id; Text = text; } public int Id { get; } public new string Text { get; } }", "text"),
            ["new, set by an optional parameter"] = (
                "public class Old { [System.Obsolete] public object Text { get; set; } = \"old\"; } public class Dst : Old { public Dst(int id, string text = \"default\") { Id = id; Text = text; } public int Id { get; } public new string Text { get; } }", "text"),
            ["new"] = (
                "public class Old { [System.Obsolete] public string Text { get; set; } = \"old\"; } public class Dst : Old { public int Id { get; set; } public new string Text { get; set; } = \"own\"; }", "text"),
            ["obsolete and new"] = (
                "public class Old { public string Text { get; set; } = \"old\"; } public class Dst : Old { public int Id { get; set; } [System.Obsolete] public new string Text { get; set; } = \"own\"; }", "own"),
            // An override is the member it overrides. C# calls it obsolete as well (CS0612), and asks for the attribute on it (CS0672).
            ["an override"] = (
                "public class Old { [System.Obsolete] public virtual string Text { get; set; } = \"old\"; } public class Dst : Old { public int Id { get; set; } public override string Text { get; set; } = \"own\"; }", "own"),
            ["an override of an override"] = (
                "public class Old { [System.Obsolete] public virtual string Text { get; set; } = \"old\"; } public class Mid : Old { public override string Text { get; set; } = \"mid\"; } public class Dst : Mid { public int Id { get; set; } public override string Text { get; set; } = \"own\"; }", "own"),
            ["an obsolete override"] = (
                "public class Old { public virtual string Text { get; set; } = \"old\"; } public class Dst : Old { public int Id { get; set; } [System.Obsolete] public override string Text { get; set; } = \"own\"; }", "own"),
            // What is out of reach stands for nothing: the generated file means the base's member as well.
            ["private and new"] = (
                "public class Old { public string Text { get; set; } = \"old\"; } public class Dst : Old { public int Id { get; set; } [System.Obsolete] private new string Text { get; set; } = \"own\"; }", "text"),
            ["private and new, over an obsolete one"] = (
                "public class Old { [System.Obsolete] public string Text { get; set; } = \"old\"; } public class Dst : Old { public int Id { get; set; } private new string Text { get; set; } = \"own\"; }", "old"),
            // Only the hidden one can be assigned, and the name does not mean it.
            ["new and get-only"] = (
                "public class Old { [System.Obsolete] public string Text { get; set; } = \"old\"; } public class Dst : Old { public int Id { get; set; } public new string Text { get; } = \"own\"; }", "own"),
            ["obsolete, new and get-only"] = (
                "public class Old { public string Text { get; set; } = \"old\"; } public class Dst : Old { public int Id { get; set; } [System.Obsolete] public new string Text { get; } = \"own\"; }", "own"),
            ["a new field"] = (
                "public class Old { [System.Obsolete] public string Text = \"old\"; } public class Dst : Old { public int Id { get; set; } public new string Text = \"own\"; }", "text"),
            // A parameter sets a member of the object, whatever the type keeps under a name that differs in case alone.
            ["beside a constant"] = (
                "public class Dst { [System.Obsolete] public const string TEXT = \"constant\"; public Dst(int id, string text = \"default\") { Id = id; Text = text; } public int Id { get; } public string Text { get; } }", "text"),
            ["beside a static property"] = (
                "public class Dst { [System.Obsolete] public static string TEXT => \"static\"; public Dst(int id, string text = \"default\") { Id = id; Text = text; } public int Id { get; } public string Text { get; } }", "text")
        };

        public static TheoryData<string, string> InheritedShapes()
        {
            var data = new TheoryData<string, string>();
            foreach (var form in Created.Concat(Projected))
                foreach (var shape in Inherited.Keys)
                    data.Add(form, shape);
            return data;
        }

        /// <summary>
        ///     Whether a member is retired is a question about that member. It was asked of every one of its name, down to the private
        ///     ones, so the value of a record's parameter or of a <c>new</c> member was left out for one that the map never meant.
        /// </summary>
        [Theory]
        [MemberData(nameof(InheritedShapes))]
        public void A_name_means_its_most_derived_member(string form, string shape)
        {
            var (target, expected) = Inherited[shape];
            Assert.Equal(expected, Run(Source(form, target, "").Replace("[DwarfMapper]", "[DwarfMapper(IgnoreObsoleteMembers = true)]", StringComparison.Ordinal)
                .Replace("[DwarfMapper(Ref", "[DwarfMapper(IgnoreObsoleteMembers = true, Ref", StringComparison.Ordinal)));
        }

        /// <summary>A member that is not public is one of the map's where the mapper asks for those, and unknown to it elsewhere. A projection never asks.</summary>
        [Theory]
        [InlineData("public class Dst { public int Id { get; set; } [System.Obsolete] internal string Text { get; set; } = \"own\"; }", "own", "own")]
        [InlineData("public class Dst { public Dst(int id, string text = \"default\") { Id = id; Text = text; } public int Id { get; } [System.Obsolete] internal string Text { get; } }", "text", "default")]
        public void An_internal_member_is_retired_where_the_mapper_sees_it(string target, string unseen, string seen)
        {
            foreach (var form in Created.Concat(Projected))
            {
                string Taken(string options) => Run(Source(form, target, "").Replace("[DwarfMapper]", "[DwarfMapper(IgnoreObsoleteMembers = true" + options + ")]", StringComparison.Ordinal)
                    .Replace("[DwarfMapper(Ref", "[DwarfMapper(IgnoreObsoleteMembers = true" + options + ", Ref", StringComparison.Ordinal));
                Assert.Equal((form, unseen), (form, Taken("")));
                Assert.Equal((form, Projected.Contains(form) ? unseen : seen), (form, Taken(", AllowNonPublic = true")));
            }
        }

        /// <summary>The settable one that a get-only member hides is left alone where it is internal as well.</summary>
        [Fact]
        public void An_internal_member_that_is_hidden_is_left_alone()
        {
            const string target = "public class Old { [System.Obsolete] internal string Text { get; set; } = \"old\"; } public class Dst : Old { public int Id { get; set; } public new string Text { get; } = \"own\"; }";
            foreach (var form in Created)
                Assert.Equal((form, "own"), (form, Run(Source(form, target, "").Replace("[DwarfMapper]", "[DwarfMapper(IgnoreObsoleteMembers = true, AllowNonPublic = true)]", StringComparison.Ordinal)
                    .Replace("[DwarfMapper(Ref", "[DwarfMapper(IgnoreObsoleteMembers = true, AllowNonPublic = true, Ref", StringComparison.Ordinal))));
        }

        /// <summary>The same of a source, whose retired members need not be read.</summary>
        [Theory]
        [InlineData("public class Old { [System.Obsolete] public int B { get; set; } } public class Src : Old { public int A { get; set; } }", 0)]
        [InlineData("public class Old { [System.Obsolete] public int B { get; set; } } public class Src : Old { public int A { get; set; } public new int B { get; set; } }", 1)]
        [InlineData("public interface IOld { [System.Obsolete] int B { get; } } public interface Src : IOld { int A { get; } }", 0)]
        [InlineData("public interface IOld { [System.Obsolete] int B { get; } } public interface Src : IOld { int A { get; } new int B { get; } }", 1)]
        [InlineData("public class Src { public int A { get; set; } [System.Obsolete] internal int B { get; set; } }", 0)]
        [InlineData("public class Src { public int A { get; set; } internal int B { get; set; } }", 1)]
        public void A_source_member_is_retired_as_the_one_its_name_means(string source, int unread)
        {
            foreach (var map in new[] { "Dst Map(Src s)", "IQueryable<Dst> Project(IQueryable<Src> s)" })
            {
                Assert.Equal((map, unread), (map, Reports($$"""
                    using System.Linq; using DwarfMapper;
                    namespace Demo;
                    {{source}}
                    public class Dst { public int A { get; set; } }
                    [DwarfMapper(IgnoreObsoleteMembers = true, AllowNonPublic = true, RequiredMapping = RequiredMappingStrategy.Both)] public partial class M { public partial {{map}}; }
                    """, "DWARF039").Length));
            }
        }

        /// <summary>An interface inherits from interfaces, and what it inherits is retired like its own.</summary>
        [Fact]
        public void A_member_an_interface_inherits_is_retired_too()
        {
            Assert.Equal("own 1", Run("""
                using DwarfMapper;
                namespace Demo;
                public interface IOld { [System.Obsolete] string Text { get; set; } }
                public interface IDst : IOld { int Id { get; set; } }
                public class Dst : IDst { public int Id { get; set; } public string Text { get; set; } = "own"; }
                public class Src { public int Id { get; set; } = 1; public string Text { get; set; } = "text"; }
                [DwarfMapper(IgnoreObsoleteMembers = true)] public partial class M { public partial void Map(Src s, IDst d); }
                public static class Probe { public static string Run() { var d = new Dst(); new M().Map(new Src(), d); return d.Text + " " + d.Id; } }
                """));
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
