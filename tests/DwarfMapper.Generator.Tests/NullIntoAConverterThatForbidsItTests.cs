// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Xunit;

// Round 37, C-24 and C-25. What happens to a null reference on its way into a converter whose parameter forbids null has
// had one answer since round 29: lifted past the converter when the destination can hold it, otherwise DWARF070 at build
// time and a null-forgiven call. Two kinds of edge never got it. A conversion OPERATOR was handed the null with nothing
// said, a `string?` destination included. And a converter into a VALUE type - `static int Parse(string s)` for `string?`
// into `int`, the commonest converter there is - was called bare: CS8604 inside a generated file, and no DWARF070.
namespace DwarfMapper.Generator.Tests
{
    public class NullIntoAConverterThatForbidsItTests
    {
        private const string Types = """
                                     #nullable enable
                                     using System;
                                     using System.Collections.Generic;
                                     using DwarfMapper;
                                     namespace Demo;

                                     """;

        private const string Operators = """
                                         public class W { public string V = "v"; public static implicit operator string(W w) => w.V; public static implicit operator int(W w) => w.V.Length; }
                                         public struct S { public string V; public static implicit operator S(string t) => new S { V = t.Trim() }; }

                                         """;

        private const string Plain = """
                                     public class W { public string V = "v"; }
                                     public struct S { public string V; }

                                     """;

        private const string Methods = " private static string A(W w) => w.V; private static int B(W w) => w.V.Length; private static S D(string t) => new S { V = t.Trim() };";

        /// <summary>One conversion in both of its forms: a declared method, and the type's own operator.</summary>
        public static TheoryData<bool, string, string, string, string> Pairs()
        {
            var rows = new TheoryData<bool, string, string, string, string>();
            foreach (var byOperator in new[] { false, true })
                foreach (var (source, destination, reported, gives) in new[]
                         {
                             // Nothing in the types says a null can come; one that does come is kept, not dereferenced.
                             ("W", "string", "", "null"),
                             ("W", "string?", "", "null"),
                             ("W", "int", "", "NullReferenceException"),
                             ("W?", "string", "DWARF070", "NullReferenceException"),
                             ("W?", "string?", "", "null"),
                             ("W?", "int", "DWARF070", "NullReferenceException"),
                             ("W?", "int?", "", "null"),
                             ("string?", "S", "DWARF070", "NullReferenceException"),
                             ("string?", "S?", "", "null"),
                             ("List<W?>", "List<string>", "DWARF070", "NullReferenceException"),
                             ("List<W?>", "List<string?>", "", "null"),
                             ("List<W?>", "List<int>", "DWARF070", "NullReferenceException"),
                             ("List<W?>", "List<int?>", "", "null")
                         })
                    rows.Add(byOperator, source, destination, reported, gives);
            return rows;
        }

        [Theory]
        [MemberData(nameof(Pairs))]
        public void A_null_is_kept_where_the_destination_can_hold_it_and_reported_where_it_cannot(
            bool byOperator, string source, string destination, string reported, string gives)
        {
            ArgumentNullException.ThrowIfNull(source);
            var list = source.StartsWith("List", StringComparison.Ordinal);
            var text = Types + (byOperator ? Operators : Plain) +
                       "public class Src { public " + source + " Item { get; set; } = " + (list ? "new() { null }" : "null!") + "; }\n" +
                       "public class Dst { public " + destination + " Item { get; set; } = default!; }\n" +
                       Mapper(byOperator, "public partial Dst Map(Src s);") +
                       "public static class Probe { public static object? Run() => new M().Map(new Src()).Item" + (list ? "[0]" : "") + "; }";

            var (diagnostics, generated, assembly, errors) = GeneratorTestHarness.RunAndEmit(text);

            Assert.Empty(errors);
            Assert.Equal(reported, Ids(diagnostics));
            AssertNoWarning(text, generated);
            Assert.Equal(gives, Outcome(assembly));
        }

        /// <summary>The edge, and the text that shows the call was made there; a <c>string?</c> goes into an <c>S</c> on each.</summary>
        private static readonly (string Edge, string Call, string Source)[] Edges =
        [
            ("a constructor argument", "Item: CONV(s.Item!)", "public class Src { public string? Item { get; set; } } public record Dst(S Item);\nMAP public partial Dst Map(Src s);"),
            ("an array element", "= CONV(src[__i]!)", "public class Src { public string?[] Item { get; set; } = []; } public class Dst { public S[] Item { get; set; } = []; }\nMAP public partial Dst Map(Src s);"),
            ("a dictionary value", "= CONV(__kv.Value!)", "public class Src { public Dictionary<int, string?> Item { get; set; } = new(); } public class Dst { public Dictionary<int, S> Item { get; set; } = new(); }\nMAP public partial Dst Map(Src s);"),
            ("a span element", "= CONV(s[__i]!)", "MAP public partial void Map(ReadOnlySpan<string?> s, Span<S> d);"),
            ("an async stream element", "CONV(__item!)", "MAP public partial IAsyncEnumerable<S> Map(IAsyncEnumerable<string?> s);"),
            ("a member read through a path", "Item = CONV(s.Leaf.Item!)", "public class Leaf { public string? Item { get; set; } } public class Src { public Leaf Leaf { get; set; } = new(); } public class Dst { public S Item { get; set; } }\nMAP [MapProperty(\"Leaf.Item\", nameof(Dst.Item))] public partial Dst Map(Src s);"),
            ("a flattened member", "Item = CONV(s.Leaf.Item!)", "public class Leaf { public string? Item { get; set; } } public class Src { public Leaf Leaf { get; set; } = new(); } public class Dst { public S Item { get; set; } }\nMAP [Flatten(nameof(Src.Leaf))] public partial Dst Map(Src s);"),
            ("an unflattened member", "Leaf.Item = CONV(s.Item!)", "public class Src { public string? Item { get; set; } } public class Slip { public S Item { get; set; } } public class Dst { public Slip? Leaf { get; set; } }\nMAP [MapProperty(nameof(Src.Item), \"Leaf.Item\")] public partial Dst Map(Src s);"),
            ("a flattened graph", "Item = CONV(", "public class Node { public string? Item { get; set; } public Node? Next { get; set; } } public class NodeDto { public S Item { get; set; } } public class Src { public Node? Root { get; set; } } public class Dst { public List<NodeDto> Nodes { get; set; } = new(); }\nMAP [FlattenGraph(nameof(Src.Root), nameof(Dst.Nodes))] public partial Dst Map(Src s);"),
            ("an update", "d.Item = CONV(s.Item!)", "public class Src { public string? Item { get; set; } } public class Dst { public S Item { get; set; } }\nMAP public partial void Map(Src s, Dst d);"),
            ("a mapping parameter", "Item = CONV(item!)", "public class Src { public int Id { get; set; } } public class Dst { public int Id { get; set; } public S Item { get; set; } }\nMAP public partial Dst Map(Src s, string? item);"),
            ("a nested member", "Item = CONV(s.Item!)", "public class Leaf { public string? Item { get; set; } } public class LeafDto { public S Item { get; set; } } public class Src { public Leaf Leaf { get; set; } = new(); } public class Dst { public LeafDto Leaf { get; set; } = new(); }\nMAP public partial Dst Map(Src s);")
        ];

        public static TheoryData<bool, string> EdgeNames()
        {
            var rows = new TheoryData<bool, string>();
            foreach (var edge in Edges)
            {
                rows.Add(false, edge.Edge);
                rows.Add(true, edge.Edge);
            }

            return rows;
        }

        [Theory]
        [MemberData(nameof(EdgeNames))]
        public void Every_edge_into_a_value_type_reports_the_null_once(bool byOperator, string edge)
        {
            var (_, call, template) = Assert.Single(Edges, e => e.Edge == edge);
            var split = template.IndexOf("MAP ", StringComparison.Ordinal);
            var source = Types + (byOperator ? Operators : Plain) + template[..split] + Mapper(byOperator, template[(split + 4)..]);

            var (diagnostics, generated) = GeneratorTestHarness.Run(source, NullableContextOptions.Enable);

            var converter = byOperator ? Regex.Match(generated, @"static \S+ (__DwarfMap_UserConv_\w+)\(").Groups[1].Value : "D";
            var expected = call.Replace("CONV", converter, StringComparison.Ordinal);
            Assert.True(generated.Contains(expected, StringComparison.Ordinal), "No '" + expected + "' in:\n" +
                                                                               string.Join("\n", generated.Split('\n').Where(l => l.Contains(converter + "(", StringComparison.Ordinal))));
            Assert.Equal("DWARF070", Ids(diagnostics));
            AssertNoWarning(source, generated);
        }

        /// <summary>
        ///     The unflattened member was the one edge that asked neither question: assigned as it is, a <c>string?</c> into
        ///     a <c>string</c> there was CS8601 in the generated file and no report either.
        /// </summary>
        [Theory]
        [InlineData("string?", "string", "", "DWARF070", "Leaf.Item = s.Item!;")]
        [InlineData("string?", "string", ", AllowNull = true", "", "Leaf.Item = s.Item!;")]
        [InlineData("string?", "string?", "", "", "Leaf.Item = s.Item;")]
        [InlineData("string", "string", "", "", "Leaf.Item = s.Item;")]
        public void An_unflattened_member_is_assigned_by_the_rule_of_any_other(string source, string destination, string argument, string reported, string assignment)
        {
            var text = Types + "public class Src { public " + source + " Item { get; set; } = default!; } public class Slip { public " + destination + " Item { get; set; } = default!; } " +
                       "public class Dst { public Slip? Leaf { get; set; } }\n" +
                       Mapper(true, "[MapProperty(nameof(Src.Item), \"Leaf.Item\"" + argument + ")] public partial Dst Map(Src s);");

            var (diagnostics, generated) = GeneratorTestHarness.Run(text, NullableContextOptions.Enable);

            Assert.Contains(assignment, generated, StringComparison.Ordinal);
            Assert.Equal(reported, Ids(diagnostics));
            AssertNoWarning(text, generated);
        }

        /// <summary>A converter or an operator written for null is handed it, and there is nothing to report.</summary>
        [Theory]
        [InlineData(false, "string")]
        [InlineData(false, "string?")]
        [InlineData(false, "int")]
        [InlineData(true, "string")]
        [InlineData(true, "string?")]
        [InlineData(true, "int")]
        public void One_that_accepts_null_is_given_it(bool byOperator, string destination)
        {
            const string operators = " public static implicit operator string(W? w) => w?.V ?? \"none\"; public static implicit operator int(W? w) => w?.V.Length ?? -1;";
            const string methods = " private static string A(W? w) => w?.V ?? \"none\"; private static int B(W? w) => w?.V.Length ?? -1;";
            var text = Types + "public class W { public string V = \"v\";" + (byOperator ? operators : "") + " }\n" +
                       "public class Src { public W? Item { get; set; } }\npublic class Dst { public " + destination + " Item { get; set; } = default!; }\n" +
                       "[DwarfMapper] public partial class M { public partial Dst Map(Src s);" + (byOperator ? "" : methods) + " }\n" +
                       "public static class Probe { public static object? Run() => new M().Map(new Src()).Item; }";

            var (diagnostics, generated, assembly, errors) = GeneratorTestHarness.RunAndEmit(text);

            Assert.Empty(errors);
            Assert.Equal("", Ids(diagnostics));
            AssertNoWarning(text, generated);
            Assert.Equal(destination == "int" ? "-1" : "none", Outcome(assembly));
        }

        /// <summary>One declared where annotations are off promises nothing about null, so nothing is said about it.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void One_declared_without_annotations_is_not_reported(bool byOperator)
        {
            var text = Types + "#nullable disable\npublic class W { public string V = \"v\";" + (byOperator ? " public static implicit operator int(W w) => w is null ? -1 : w.V.Length;" : "") + " }\n" +
                       (byOperator ? "" : "public partial class M { private static int Length(W w) => w is null ? -1 : w.V.Length; }\n") + "#nullable enable\n" +
                       "public class Src { public W? Item { get; set; } }\npublic class Dst { public int Item { get; set; } }\n" +
                       "[DwarfMapper] public partial class M { public partial Dst Map(Src s); }\n" +
                       "public static class Probe { public static object? Run() => new M().Map(new Src()).Item; }";

            var (diagnostics, generated, assembly, errors) = GeneratorTestHarness.RunAndEmit(text);

            Assert.Empty(errors);
            Assert.Equal("", Ids(diagnostics));
            AssertNoWarning(text, generated);
            Assert.Equal("-1", Outcome(assembly));
        }

        private static string Mapper(bool byOperator, string methods)
        {
            return "[DwarfMapper] public partial class M { " + methods + (byOperator ? "" : Methods) + " }\n";
        }

        private static string Ids(IEnumerable<Diagnostic> diagnostics)
        {
            return string.Join(" ", diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning).Select(d => d.Id));
        }

        private static void AssertNoWarning(string source, string generated)
        {
            var warnings = GeneratorTestHarness.GeneratedCodeWarnings(source);
            Assert.True(warnings.IsEmpty, string.Join("\n", warnings.Select(w => w.Id + ": " + w.GetMessage(CultureInfo.InvariantCulture))) + "\n" + generated);
        }

        /// <summary>What mapping the null gives: the value, "null", or the name of the exception.</summary>
        private static string Outcome(Assembly? assembly)
        {
            var run = assembly?.GetType("Demo.Probe")?.GetMethod("Run");
            Assert.NotNull(run);
            try
            {
                return Convert.ToString(run.Invoke(null, null), CultureInfo.InvariantCulture) is { Length: > 0 } value ? value : "null";
            }
            catch (TargetInvocationException e)
            {
                return e.InnerException?.GetType().Name ?? "";
            }
        }
    }
}
