// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

// Round 37, C-20. `implicit operator string?(UserId id)` was called through a shim declared to return `string`, so the
// shim's own body was CS8600 and CS8603 inside a generated file no consumer can edit - for a `string?` destination as
// well, where nothing is wrong. A declared converter METHOD that returns a nullable has had its rule since round 29:
// into a destination that forbids null, DWARF107 is reported and the call is null-forgiven. The operator is the same
// edge, so it gets the same rule, wherever its result can go.
namespace DwarfMapper.Generator.Tests
{
    public class ConversionOperatorReturningNullableTests
    {
        private const string Types = """
                                     #nullable enable
                                     using System;
                                     using System.Collections.Generic;
                                     using DwarfMapper;
                                     namespace Demo;
                                     public struct Id { public string? Text { get; set; } public static implicit operator string?(Id id) => id.Text; }
                                     public class Wrapper<T> { public T Value { get; set; } = default!; public static implicit operator T(Wrapper<T> w) => w.Value; }
                                     public class Leaf { public Id Item { get; set; } }
                                     public class Animal { public Id Tag { get; set; } }

                                     """;

        /// <summary>The route, the generated text that shows it was taken, and its source, with TEXT for the destination type.</summary>
        private static readonly (string Route, string Marker, string Source)[] Rows =
        [
            ("a member", "Item = __DwarfMap_UserConv_", Members("Id", "TEXT") + Map("public partial Dst Map(Src s);")),
            ("a nullable member", "__DwarfMap_UserConv_", Members("Id?", "TEXT") + Map("public partial Dst Map(Src s);")),
            ("a nullable list element", "__DwarfMap_UserConv_", Members("List<Id?>", "List<TEXT>") + Map("public partial Dst Map(Src s);")),
            ("a member of a generic wrapper", " : __DwarfMap_UserConv_", Members("Wrapper<string?>", "TEXT") + Map("public partial Dst Map(Src s);")),
            ("a constructor argument", "Item: __DwarfMap_UserConv_", "public class Src { public Id Item { get; set; } } public record Dst(TEXT Item);\n" + Map("public partial Dst Map(Src s);")),
            ("a list element", ".Add(__DwarfMap_UserConv_", Members("List<Id>", "List<TEXT>") + Map("public partial Dst Map(Src s);")),
            ("an array element", "= __DwarfMap_UserConv_", Members("Id[]", "TEXT[]") + Map("public partial Dst Map(Src s);")),
            ("a dictionary value", "] = __DwarfMap_UserConv_", Members("Dictionary<int, Id>", "Dictionary<int, TEXT>") + Map("public partial Dst Map(Src s);")),
            ("a dictionary key", "[__DwarfMap_UserConv_", Members("Dictionary<Id, int>", "Dictionary<string, int>") + Map("public partial Dst Map(Src s);")),
            ("a set element", ".Add(__DwarfMap_UserConv_", Members("HashSet<Id>", "HashSet<TEXT>") + Map("public partial Dst Map(Src s);")),
            ("an immutable array element", "__DwarfMap_UserConv_", Members("System.Collections.Immutable.ImmutableArray<Id>", "System.Collections.Immutable.ImmutableArray<TEXT>") + Map("public partial Dst Map(Src s);")),
            ("a list map", ".Add(__DwarfMap_UserConv_", Map("public partial List<TEXT> Map(List<Id> s);")),
            ("a span map", "d[__i] = __DwarfMap_UserConv_", Map("public partial void Map(ReadOnlySpan<Id> s, Span<TEXT> d);")),
            ("an async stream", "yield return __DwarfMap_UserConv_", Map("public partial IAsyncEnumerable<TEXT> Map(IAsyncEnumerable<Id> s);")),
            ("a member read through a path", "Item = __DwarfMap_UserConv_", "public class Src { public Leaf Leaf { get; set; } = new(); } public class Dst { public TEXT Item { get; set; } = \"\"; }\n" + Map("[MapProperty(\"Leaf.Item\", nameof(Dst.Item))] public partial Dst Map(Src s);")),
            ("a flattened member", "Item = __DwarfMap_UserConv_", "public class Src { public Leaf Leaf { get; set; } = new(); } public class Dst { public TEXT Item { get; set; } = \"\"; }\n" + Map("[Flatten(nameof(Src.Leaf))] public partial Dst Map(Src s);")),
            ("an unflattened member", ".Leaf.Item = __DwarfMap_UserConv_", "public class Src { public Id Item { get; set; } } public class Slip { public TEXT Item { get; set; } = \"\"; } public class Dst { public Slip? Leaf { get; set; } }\n" + Map("[MapProperty(nameof(Src.Item), \"Leaf.Item\")] public partial Dst Map(Src s);")),
            ("a flattened graph", "Item = __DwarfMap_UserConv_", "public class Node { public Id Item { get; set; } public Node? Next { get; set; } } public class NodeDto { public TEXT Item { get; set; } = \"\"; } public class Src { public Node? Root { get; set; } } public class Dst { public List<NodeDto> Nodes { get; set; } = new(); }\n" + Map("[FlattenGraph(nameof(Src.Root), nameof(Dst.Nodes))] public partial Dst Map(Src s);")),
            ("an update", "d.Item = __DwarfMap_UserConv_", Members("Id", "TEXT") + Map("public partial void Map(Src s, Dst d);")),
            ("a mapping parameter", "Item = __DwarfMap_UserConv_", "public class Src { public int Number { get; set; } } public class Dst { public int Number { get; set; } public TEXT Item { get; set; } = \"\"; }\n" + Map("public partial Dst Map(Src s, Id item);")),
            ("a member under Preserve", "Item = __DwarfMap_UserConv_", Members("Id", "TEXT") + Preserve + Class("public partial Dst Map(Src s);")),
            ("a nested member", "Item = __DwarfMap_UserConv_", "public class Src { public Leaf Leaf { get; set; } = new(); } public class LeafDto { public TEXT Item { get; set; } = \"\"; } public class Dst { public LeafDto Leaf { get; set; } = new(); }\n" + Map("public partial Dst Map(Src s);")),
        ];

        public static TheoryData<string, bool> Routes()
        {
            var routes = new TheoryData<string, bool>();
            foreach (var row in Rows)
            {
                routes.Add(row.Route, false);
                // A dictionary key has no nullable form.
                if (row.Source.Contains("TEXT", StringComparison.Ordinal))
                {
                    routes.Add(row.Route, true);
                }
            }

            return routes;
        }

        [Theory]
        [MemberData(nameof(Routes))]
        public void The_result_is_reported_only_where_a_null_is_forbidden(string route, bool nullable)
        {
            var (_, marker, template) = Assert.Single(Rows, r => r.Route == route);
            var source = Types + template.Replace("TEXT", nullable ? "string?" : "string", StringComparison.Ordinal);

            var (diagnostics, generated) = GeneratorTestHarness.Run(source, NullableContextOptions.Enable);

            Assert.True(generated.Contains(marker, StringComparison.Ordinal), route + " is not taken - no '" + marker + "' is generated:\n" +
                                                                              Text(diagnostics) + "\n" + generated);
            Assert.Equal(nullable ? "" : "DWARF107", string.Join(" ", diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning).Select(d => d.Id)));
            Assert.All(diagnostics.Where(d => d.Id == "DWARF107"),
                d => Assert.StartsWith("'operator string?' is declared to return a nullable reference", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal));
            var warnings = GeneratorTestHarness.GeneratedCodeWarnings(source);
            Assert.True(warnings.IsEmpty, route + " warns in generated code:\n" + Text(warnings) + "\n" + generated);
        }

        /// <summary>What is reported is what happens: the operator's null is stored, not refused.</summary>
        [Theory]
        [InlineData("string")]
        [InlineData("string?")]
        public void The_null_an_operator_returns_is_stored(string destination)
        {
            var (_, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(Types + Members("Id", destination) + Map("public partial Dst Map(Src s);") +
                                                                           "\npublic static class Probe { public static string? Run(string? text) => new M().Map(new Src { Item = new Id { Text = text } }).Item; }");

            Assert.Empty(errors);
            var run = assembly?.GetType("Demo.Probe")?.GetMethod("Run");
            Assert.NotNull(run);
            Assert.Null(run.Invoke(null, [null]));
            Assert.Equal("a", run.Invoke(null, ["a"]));
        }

        /// <summary>The operator may return a type derived from the destination's: its null is reported there as well.</summary>
        [Theory]
        [InlineData("Base", "DWARF107")]
        [InlineData("Base?", "")]
        public void An_operator_that_returns_a_nullable_derived_type_is_judged_by_the_destination(string destination, string reported)
        {
            var source = Types + "public class Base { } public sealed class Box : Base { }\n" +
                         "public struct Crate { public static implicit operator Box?(Crate c) => null; }\n" +
                         Members("Crate", destination) + "[DwarfMapper(AutoNest = false)] " + Class("public partial Dst Map(Src s);");

            var (diagnostics, generated) = GeneratorTestHarness.Run(source, NullableContextOptions.Enable);

            Assert.Contains("private static global::Demo.Base? __DwarfMap_UserConv_", generated, StringComparison.Ordinal);
            Assert.Equal(reported, string.Join(" ", diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning).Select(d => d.Id)));
            Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(source));
        }

        /// <summary>
        ///     An operator that gives an <c>int?</c> is called for an <c>int?</c> (round 37, C-22). It was called for an <c>int</c>, with a
        ///     cast: its null threw, one that is implicit was reported as explicit, and beside it an operator that gives an <c>int</c>
        ///     was taken instead, which C# would not call.
        /// </summary>
        [Theory]
        [MemberData(nameof(Places))]
        public void One_that_gives_an_optional_value_is_called_for_one(string place)
        {
            const string types = """
                                 public readonly record struct Num(int X) { public static implicit operator int?(Num n) => n.X == 0 ? null : n.X + 100; public static explicit operator int(Num n) => -1; }
                                 public record Word(int X) { public static implicit operator int?(Word w) => w.X == 0 ? null : w.X + 100; }
                                 public readonly record struct Plain(int X) { public static implicit operator int(Plain p) => p.X + 100; }
                                 """;
            foreach (var options in new[] { "ImplicitConversions = false", "ImplicitConversions = false, ReferenceHandling = ReferenceHandlingStrategy.Preserve" })
            foreach (var (from, value, expected) in new[]
                     {
                         ("Num", "new Num(0)", "null"), ("Num", "new Num(3)", "103"), ("Num?", "null", "null"), ("Num?", "new Num(0)", "null"), ("Num?", "new Num(3)", "103"),
                         ("Word", "new Word(0)", "null"), ("Word?", "null", "null"), ("Word?", "new Word(3)", "103"), ("Plain", "new Plain(3)", "103"), ("Plain?", "null", "null")
                     })
            {
                var source = ValuePlaces.Program(place, from, "int?", value, "5", types, options);
                Assert.Equal((from, value, options, expected), (from, value, options, GeneratorTestHarness.RunProbe(source)));
                Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(source));
            }
        }

        public static TheoryData<string> Places()
        {
            var places = new TheoryData<string>();
            foreach (var place in ValuePlaces.InAMapper) places.Add(place);
            return places;
        }

        /// <summary>Into a plain value it has none to give, so the one for that is called, and an explicit one is said to be.</summary>
        [Theory]
        [InlineData("int", "public static explicit operator int(Num n) => 7;", "7", "Demo.Num → int")]
        [InlineData("int?", "public static explicit operator int?(Num n) => null;", "null", "Demo.Num → int?")]
        [InlineData("int?", "public static explicit operator int?(Num n) => null; public static implicit operator int(Num n) => 7;", "7", "")]
        public void An_explicit_one_is_reported_as_what_it_is(string target, string operators, string expected, string pair)
        {
            ArgumentNullException.ThrowIfNull(pair);
            var source = ValuePlaces.Program("member", "Num", target, "new Num()", "5", "public struct Num { " + operators + " }");

            Assert.Equal(expected, GeneratorTestHarness.RunProbe(source));
            Assert.Equal(pair.Length == 0 ? "" : "Member 'Value': implicit user-defined explicit conversion operator conversion " + pair,
                string.Join(" ", GeneratorTestHarness.Run(source, NullableContextOptions.Enable).Diagnostics.Where(d => d.Id == "DWARF038").Select(d => d.GetMessage(CultureInfo.InvariantCulture).Split(" is applied")[0])));
        }

        /// <summary>Only the operator's own annotation is asked. One declared where annotations are off is called as before.</summary>
        [Theory]
        [InlineData("#nullable disable\npublic struct Old { public string Text { get; set; } public static implicit operator string(Old id) => id.Text; }\n#nullable enable\n", "Old", "string")]
        [InlineData("public struct Strict { public static implicit operator string(Strict id) => \"\"; }\n", "Strict", "string")]
        public void An_operator_that_does_not_declare_a_nullable_reference_is_not_reported(string type, string source, string destination)
        {
            var text = Types + type + Members(source, destination) + Map("public partial Dst Map(Src s);");

            var (diagnostics, generated) = GeneratorTestHarness.Run(text, NullableContextOptions.Enable);

            Assert.Contains("Item = __DwarfMap_UserConv_", generated, StringComparison.Ordinal);
            Assert.DoesNotContain("_orNull", generated, StringComparison.Ordinal);
            Assert.DoesNotContain(diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
            Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(text));
        }

        private const string Preserve = "[DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)] ";

        private static string Text(IEnumerable<Diagnostic> diagnostics)
        {
            return string.Join("\n", diagnostics.Select(d => "  " + d.Id + ": " + d.GetMessage(CultureInfo.InvariantCulture)));
        }

        private static string Map(string members) => "[DwarfMapper] " + Class(members);

        private static string Class(string members) => "public partial class M { " + members + " }";

        private static string Members(string source, string destination)
        {
            return "public class Src { public " + source + " Item { get; set; } = default!; } " +
                   "public class Dst { public " + destination + " Item { get; set; } = default!; }\n";
        }
    }
}
