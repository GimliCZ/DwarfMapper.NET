// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using static DwarfMapper.Generator.Tests.ConstructorSetMemberDirectiveTests;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     A parameter that nothing gives a value is left out of the call and takes its default. C# chooses a constructor for the
    ///     call that is left, by its own rules, so the one that the map had chosen was not always the one that was called: another
    ///     that takes less comes first (round 37, C-40).
    /// </summary>
    public class ConstructorThatIsCalledTests
    {
        private static readonly string[] Forms = ["declared", "declared, shared", "generated", "nested", "element"];

        /// <summary>
        ///     Targets of which another constructor can take what the map gives. The one that it chooses makes <c>Text</c> of a parameter
        ///     with a default.
        /// </summary>
        private static readonly Dictionary<string, (string Target, string Expected)> Shapes = new(StringComparer.Ordinal)
        {
            ["one without parameters"] = ("public class Dst { public Dst() { Text = \"another\"; } [DwarfMapperConstructor] public Dst(string text = \"default\") { Text = text; } public int Id { get; set; } public string Text { get; set; } }", "default"),
            ["one that takes the others"] = ("public class Dst { public Dst(int id) { Id = id; Text = \"another\"; } public Dst(int id, string text = \"default\") { Id = id; Text = text; } public int Id { get; } public string Text { get; } }", "default"),
            ["one for each number of parameters"] = ("public class Dst { public Dst(int id) { Id = id; Text = \"another\"; } public Dst(int id, string text) { Id = id; Text = \"another\"; } public Dst(int id, string text = \"default\", int extra = 4) { Id = id; Text = text + \" \" + extra; } public int Id { get; } public string Text { get; } }", "default 4"),
            ["one that would do as well"] = ("public class Dst { public Dst(int id, int extra = 0) { Id = id + extra; Text = \"another\"; } [DwarfMapperConstructor] public Dst(int id, string text = \"default\") { Id = id; Text = text; } public int Id { get; } public string Text { get; } }", "default"),
            ["one that is retired"] = ("public class Dst { [System.Obsolete] public Dst() { Text = \"another\"; } public Dst(string text = \"default\") { Text = text; } public int Id { get; set; } public string Text { get; } }", "default"),
            ["one that is not public"] = ("public class Dst { internal Dst() { Text = \"another\"; } public Dst(string text = \"default\") { Text = text; } public int Id { get; set; } public string Text { get; } }", "default"),
            ["the one that every struct has"] = ("public struct Dst { public Dst(string text = \"default\") { Id = 0; Text = text; } public int Id { get; set; } public string Text { get; } }", "default"),
            ["the one of a record struct"] = ("public record struct Dst(string Text = \"default\") { public int Id { get; set; } }", "default"),
            ["one that leaves a required member"] = ("public struct Dst { [System.Diagnostics.CodeAnalysis.SetsRequiredMembers] public Dst(string text = \"default\") { Id = 0; Text = text; } public int Id { get; set; } public required string Text { get; set; } }", "default"),
            ["one without the array"] = ("public class Dst { public Dst(int id) { Id = id; Text = \"another\"; } public Dst(int id, params string[] text) { Id = id; Text = text.Length + \" given\"; } public int Id { get; } public string Text { get; } }", "0 given"),
            ["one with an array of its own"] = ("public class Dst { public Dst(int id, params int[] more) { Id = id + more.Length; Text = \"another\"; } [DwarfMapperConstructor] public Dst(int id, params string[] text) { Id = id; Text = text.Length + \" given\"; } public int Id { get; } public string Text { get; } }", "0 given")
        };

        public static TheoryData<string, string> EveryShapeInEveryForm()
        {
            var data = new TheoryData<string, string>();
            foreach (var form in Forms)
                foreach (var shape in Shapes.Keys)
                    data.Add(form, shape);
            return data;
        }

        [Theory]
        [MemberData(nameof(EveryShapeInEveryForm))]
        public void An_ignored_member_takes_the_default_of_the_constructor_that_was_chosen(string form, string shape)
        {
            var (target, expected) = Shapes[shape];
            Assert.Equal(expected, Run(Source(form, target, "[MapIgnore(nameof(Dst.Text))]")));
        }

        /// <summary>The source has no <c>Label</c>, so nothing is left to be ignored.</summary>
        [Theory]
        [MemberData(nameof(EveryShapeInEveryForm))]
        public void So_does_a_member_the_source_has_nothing_for(string form, string shape)
        {
            var (target, expected) = Shapes[shape];
            Assert.Equal(expected, Run(Source(form, target.Replace("Text", "Label", StringComparison.Ordinal).Replace("text", "label", StringComparison.Ordinal), "", "Label")));
        }

        /// <summary>A parameter without a default cannot be left out, whichever constructor could do without it.</summary>
        [Theory]
        [InlineData("declared")]
        [InlineData("generated")]
        [InlineData("nested")]
        public void What_has_no_default_is_reported_beside_another_constructor_too(string form)
        {
            const string target = "public class Dst { public Dst(int id) { Id = id; Text = \"another\"; } [DwarfMapperConstructor] public Dst(int id, string text) { Id = id; Text = text; } public int Id { get; } public string Text { get; } }";
            Assert.Single(GeneratorAssert.Reports(Source(form, target, "[MapIgnore(nameof(Dst.Text))]"), "DWARF079"));
        }

        /// <summary>What is given stays as it is, converted or not, before the default and behind it.</summary>
        [Theory]
        [InlineData("string text = \"default\", string number = \"\", string other = \"\"", "default #7 other")]
        [InlineData("string number = \"\", string text = \"default\", string other = \"\"", "default #7 other")]
        [InlineData("string number = \"\", string other = \"\", string text = \"default\"", "default #7 other")]
        public void The_arguments_that_are_given_stay(string parameters, string expected)
        {
            var target = "public class Dst { public Dst(string number, string other) { Text = \"another\"; } [DwarfMapperConstructor] public Dst(" + parameters +
                         ") { Text = text + \" \" + number + \" \" + other; } public int Id { get; set; } public string Text { get; } }";
            Assert.Equal(expected, Run(Source("declared", target, "[MapIgnore(nameof(Dst.Text))] [MapProperty(nameof(Src.Number), \"number\", Use = \"Hash\")]")));
        }

        /// <summary>Of two parameters that differ in case alone, the one that is given is not taken for the other.</summary>
        [Fact]
        public void A_parameter_that_is_left_out_is_told_from_one_of_its_name_in_another_case()
        {
            Assert.Equal("other default", Run(Source("declared", "public class Dst { public Dst(string other) { Text = \"another\"; } [DwarfMapperConstructor] public Dst(string other, string Other = \"default\") { Text = other + \" \" + Other; } " +
                                                                 "public int Id { get; set; } public string Text { get; } = \"\"; public string other { get; } = \"\"; public string Other { get; } = \"\"; }", "[MapIgnore(\"Other\")] [MapIgnore(\"Text\")]")));
        }

        /// <summary>
        ///     The default is written where the call is, as a value of the parameter's own type: C# has no other word for it, and with a
        ///     literal of a closer type it would call yet another constructor.
        /// </summary>
        [Theory]
        [InlineData("string value = \"a\\\"b\\\\c\\n\"", "value", "a\"b\\c\n")]
        [InlineData("string? value = null", "value", "none")]
        [InlineData("string value = null!", "value", "none")]
        [InlineData("object? value = null", "value", "none")]
        [InlineData("List<string?>? value = null", "value", "none")]
        [InlineData("string @class = \"default\"", "@class", "default")]
        [InlineData("bool value = true", "value", "True")]
        [InlineData("char value = '\\''", "value", "'")]
        [InlineData("int value = -2147483648", "value", "-2147483648")]
        [InlineData("in int value = 5", "value", "5")]
        [InlineData("nint value = 5", "value", "5")]
        [InlineData("byte value = 5", "value", "5")]
        [InlineData("long value = -9223372036854775808", "value", "-9223372036854775808")]
        [InlineData("ulong value = 18446744073709551615", "value", "18446744073709551615")]
        [InlineData("short? value = -5", "value", "-5")]
        [InlineData("int? value = null", "value", "none")]
        [InlineData("float value = 0.1f", "value", "0.1")]
        [InlineData("double value = 1.5", "value", "1.5")]
        [InlineData("float value = -0f", "value", "-0")]
        [InlineData("double value = -0.0", "value", "-0")]
        [InlineData("double value = double.NaN", "value", "NaN")]
        [InlineData("double? value = double.PositiveInfinity", "value", "Infinity")]
        [InlineData("double value = double.NegativeInfinity", "value", "-Infinity")]
        [InlineData("float value = float.NaN", "value", "NaN")]
        [InlineData("float value = float.PositiveInfinity", "value", "Infinity")]
        [InlineData("float value = float.NegativeInfinity", "value", "-Infinity")]
        [InlineData("decimal value = 1.2345678901234567890123456789m", "value", "1.2345678901234567890123456789")]
        [InlineData("System.DayOfWeek value = System.DayOfWeek.Friday", "value", "Friday")]
        [InlineData("System.DayOfWeek? value = System.DayOfWeek.Friday", "value", "Friday")]
        [InlineData("Sign value = Sign.Minus", "value", "Minus")]
        [InlineData("System.TimeSpan value = default", "value", "00:00:00")]
        [InlineData("System.Threading.CancellationToken value = default", "value.CanBeCanceled", "False")]
        [InlineData("[System.Runtime.InteropServices.Optional, System.Runtime.CompilerServices.DateTimeConstant(5)] System.DateTime value", "value.Ticks", "5")]
        [InlineData("System.Span<int> value = default", "value.Length", "0")]
        [InlineData("params string?[] value", "value.Length", "0")]
        [InlineData("params List<string?>?[] value", "value.Length", "0")]
        [InlineData("params List<string?> value", "value.Count", "0")]
        [InlineData("params IEnumerable<int> value", "value.Count()", "0")]
        [InlineData("params System.ReadOnlySpan<int> value", "value.Length", "0")]
        public void Each_kind_of_default_is_written_as_what_it_is(string parameter, string read, string expected)
        {
            var source = Source("declared", "public enum Sign : sbyte { Minus = -1 } public class Dst { public Dst() { Label = \"another\"; } " +
                                            "[DwarfMapperConstructor] public Dst(" + parameter + ") { Label = Show(" + read + "); } public int Id { get; set; } public string Label { get; } " +
                                            "private static string Show(object? value) => value is null ? \"none\" : System.FormattableString.Invariant($\"{value}\"); }", "", "Label");

            Assert.Equal(expected, Run(source));
            Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(source));
        }

        [Theory]
        [InlineData("int value", "long value = 5")]
        [InlineData("byte value", "int value = 5")]
        [InlineData("string value", "object? value = null")]
        [InlineData("object value", "string value = \"default\"")]
        [InlineData("System.DayOfWeek value", "int value = 0")]
        [InlineData("int value", "System.DayOfWeek value = default")]
        [InlineData("string value", "params string[] value")]
        [InlineData("int[] value", "params string[] value")]
        public void The_default_is_of_the_type_of_its_parameter(string another, string chosen)
        {
            Assert.Equal("chosen", Run(Source("declared", "public class Dst { public Dst() { Label = \"another\"; } public Dst(" + another + ") { Label = \"another\"; } " +
                                                          "[DwarfMapperConstructor] public Dst(" + chosen + ") { Label = \"chosen\"; } public int Id { get; set; } public string Label { get; } }", "", "Label")));
        }

        /// <summary>Where neither type converts to the other, C# calls the one that has nothing left out. So the names alone tell whether another could take the call.</summary>
        [Theory]
        [InlineData("decimal id", "double id, string label = \"default\"")]
        [InlineData("double id", "decimal id, string label = \"default\"")]
        [InlineData("double id", "decimal id, in string label = \"default\"")]
        [InlineData("double id", "decimal id, [System.ComponentModel.Description(\"\")] string label = \"default\"")]
        public void Another_need_not_be_of_a_closer_type(string another, string chosen)
        {
            Assert.Equal("default", Run(Source("declared", "public class Dst { public Dst(" + another + ") { Label = \"another\"; } " +
                                                           "[DwarfMapperConstructor] public Dst(" + chosen + ") { Label = label; } public int Id { get; set; } public string Label { get; } }", "", "Label")));
        }

        /// <summary>A default that the call does without is not written.</summary>
        [Theory]
        [InlineData("", false)]
        [InlineData("public Dst(int another) { }", false)]
        [InlineData("public Dst(int id, int another) { }", false)]
        [InlineData("public Dst(int id) { }", true)]
        public void The_default_is_written_where_another_could_take_the_call(string another, bool written)
        {
            var code = GeneratorAssert.EmitsCompilableCode(Source("declared", "public class Dst { " + another + " [DwarfMapperConstructor] public Dst(int id, string label = \"default\") { Label = label; } " +
                                                                              "public int Id { get; set; } public string Label { get; } = \"\"; }", "", "Label"));
            Assert.Equal(written, code.Contains("label:", StringComparison.Ordinal));
        }

        /// <summary>
        ///     Where no other constructor would be called for what is given, the call leaves the parameter out as it always has. C# gives
        ///     this one another value than the default it declares, which tells the two apart.
        /// </summary>
        [Theory]
        [InlineData("", "")]
        [InlineData("public Dst(int another) { Label = \"another\"; }", "")]
        [InlineData("public Dst() { Label = \"another\"; }", "int id, ")]
        [InlineData("public Dst(int ID = 0) { Label = \"another\"; }", "int id, ")]
        [InlineData("public Dst(int id) { Label = \"another\"; }", "int id, int number, ")]
        [InlineData("public Dst(int id, int another) { Label = \"another\"; }", "int id, ")]
        // These have the names, and C# would not call them.
        [InlineData("public Dst(string id) { Label = \"another\"; }", "int id, ")]
        [InlineData("public Dst(object id) { Label = \"another\"; }", "int id, ")]
        [InlineData("public Dst(ref int id) { Label = \"another\"; }", "int id, ")]
        [InlineData("public Dst(out int id) { id = 0; Label = \"another\"; }", "int id, ")]
        [InlineData("private Dst(int id) { Label = \"another\"; }", "int id, ")]
        [InlineData("public Dst(Deep inner) { Label = \"another\"; }", "Copy inner, ")]
        [InlineData("public Dst(int id, string number) { Label = \"another\"; }", "int id, int number, ")]
        // The default between them is enough to tell the two apart.
        [InlineData("public Dst(int id) { Label = \"another\"; }", "int id, string between = \"\", ")]
        public void A_call_that_no_other_constructor_can_take_is_left_as_it_is(string another, string before)
        {
            Assert.Equal("Map", Run(Source("declared", "public class Copy { public string Text { get; set; } = \"\"; } public class Dst { " + another + " [DwarfMapperConstructor] public Dst(" + before +
                                                       "[System.Runtime.CompilerServices.CallerMemberName] string label = \"default\") { Label = label; } public int Id { get; set; } public string Label { get; } }", "", "Label")));
        }

        /// <summary>Beside one that would be called for the rest, the parameter is given the default that it declares.</summary>
        [Theory]
        [InlineData("public Dst(int id) { Label = \"another\"; }", "int id, ")]
        [InlineData("public Dst(in int id) { Label = \"another\"; }", "int id, ")]
        [InlineData("internal Dst(int id) { Label = \"another\"; }", "int id, ")]
        [InlineData("public Dst(int id) { Label = \"another\"; }", "long id, ")]
        [InlineData("public Dst(int id, params int[] more) { Label = \"another\"; }", "long id, ")]
        [InlineData("public Dst(int id, int more = 0) { Label = \"another\"; }", "int id, ")]
        [InlineData("public Dst(int id, string between = \"\") { Label = \"another\"; }", "int id, string between = \"\", ")]
        [InlineData("public Dst(int id, string text) { Label = \"another\"; }", "int id, [System.Runtime.CompilerServices.CallerMemberName] string text = \"\", ")]
        public void One_that_would_be_called_instead_takes_that_from_the_compiler(string another, string before)
        {
            Assert.Equal("default", Run(Source("declared", "public class Dst { " + another + " [DwarfMapperConstructor] public Dst(" + before +
                                                           "[System.Runtime.CompilerServices.CallerMemberName] string label = \"default\") { Label = label; } public int Id { get; set; } public string Label { get; } }", "", "Label")));
        }

        /// <summary>
        ///     Which constructors a call can mean is asked from where the call stands. Those of a type that only the mapper sees, hidden
        ///     in the one around it or in the mapper, were asked for from outside, where nobody can call them.
        /// </summary>
        [Theory]
        [InlineData("private", "public", "default")]
        [InlineData("protected", "public", "default")]
        [InlineData("private protected", "internal", "default")]
        [InlineData("private", "private", "Map")]
        [InlineData("private", "protected", "Map")]
        [InlineData("in the mapper", "public", "default")]
        [InlineData("in the mapper", "private", "Map")]
        public void It_is_the_same_for_a_type_that_only_the_mapper_sees(string hidden, string another, string expected)
        {
            var inTheMapper = hidden == "in the mapper";
            var types = $$"""
                {{(inTheMapper ? "private" : hidden)}} class Src { public int Id { get; set; } = 1; }
                {{(inTheMapper ? "private" : hidden)}} class Dst
                {
                    {{another}} Dst(int id) { Label = "another"; }
                    [DwarfMapperConstructor] public Dst(int id, [System.Runtime.CompilerServices.CallerMemberName] string label = "default") { Label = label; }
                    public int Id { get; set; }
                    public string Label { get; }
                }
                """;
            Assert.Equal(expected, Run($$"""
                using DwarfMapper;
                namespace Demo;
                public partial class Probe
                {
                    {{(inTheMapper ? "" : types)}}
                    [DwarfMapper] private partial class M { {{(inTheMapper ? types : "")}} private partial Dst Map(Src s); public string Label() => Map(new Src()).Label; }
                    public static string Run() => new M().Label();
                }
                """));
        }

        /// <summary>What the compiler fills in by the call, and what it wants a variable for, is not the same when it is written.</summary>
        [Theory]
        [InlineData("[System.Runtime.CompilerServices.CallerMemberName] string label = \"default\"")]
        [InlineData("[System.Runtime.CompilerServices.CallerFilePath] string label = \"default\"")]
        [InlineData("[System.Runtime.CompilerServices.CallerArgumentExpression(\"id\")] string label = \"default\"")]
        [InlineData("[System.Runtime.CompilerServices.CallerLineNumber] int label = -1")]
        [InlineData("ref readonly int label = 5", "5")]
        public void A_default_that_differs_when_it_is_written_is_left_to_the_compiler(string parameter, string? expected = null)
        {
            var source = Source("declared", "public class Dst { public Dst(string id) { Label = \"another\"; } [DwarfMapperConstructor] public Dst(int id, " + parameter +
                                            ") { Label = label.ToString(); } public int Id { get; set; } public string Label { get; } }", "", "Label");

            var label = Run(source);
            Assert.False(label is "another" or "default" or "-1", label);
            Assert.Equal(expected ?? label, label);
            Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(source));
        }

        /// <summary>A default is nothing that a map says of the member, so it does not matter to <c>[RestatesBase]</c> which map writes it.</summary>
        [Theory]
        [InlineData("", "public DerivedDst() { }")]
        [InlineData("public BaseDst() { }", "")]
        [InlineData("public BaseDst() { }", "public DerivedDst() { }")]
        public void A_default_that_is_written_is_no_drift_from_the_base_pair(string ofTheBase, string ofTheDerived)
        {
            GeneratorAssert.DoesNotReport($$"""
                using DwarfMapper;
                namespace Demo;
                public class BaseSrc { public string Text { get; set; } = "text"; } public class DerivedSrc : BaseSrc { }
                public class BaseDst { {{ofTheBase}} [DwarfMapperConstructor] public BaseDst(string text = "default") { Text = text; } public string Text { get; set; } = ""; }
                public class DerivedDst : BaseDst { {{ofTheDerived}} [DwarfMapperConstructor] public DerivedDst(string text = "own") : base(text) { } }
                [DwarfMapper] [GenerateMap<BaseSrc, BaseDst>] [GenerateMap<DerivedSrc, DerivedDst>] [RestatesBase<DerivedSrc, DerivedDst>]
                [MapIgnore<BaseDst>("Text")] [MapIgnore<DerivedDst>("Text")] public partial class M { }
                """, "DWARF085");
        }
    }
}
