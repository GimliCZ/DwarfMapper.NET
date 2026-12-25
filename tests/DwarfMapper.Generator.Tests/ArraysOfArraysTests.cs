// SPDX-License-Identifier: GPL-2.0-only

using System.Linq;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     An array whose elements are arrays (round 37, C-02 and C-33): C# writes the size of a new one in its FIRST brackets,
    ///     <c>new long[n][][]</c>, whatever stands behind it.
    /// </summary>
    public class ArraysOfArraysTests
    {
        private const string Head =
            "#nullable enable\n" +
            "using System; using System.Collections; using System.Collections.Generic; using System.Collections.Immutable; using System.Linq; using DwarfMapper; namespace Demo;\n" +
            "public static class Show { public static string Of(object? v) => v switch { null => \"null\", string s => s, IEnumerable e => \"[\" + string.Join(\",\", e.Cast<object?>().Select(Of)) + \"]\", _ => v.ToString()! }; }\n";

        public static TheoryData<string, string, string, string> Pairs()
        {
            return new TheoryData<string, string, string, string>
            {
                { "int[][]", "long[][]", "new[] { new[] { 1, 2 }, new[] { 3 } }", "[[1,2],[3]]" },
                { "int[][][]", "long[][][]", "new[] { new[] { new[] { 1, 2 } }, new[] { new[] { 3 } } }", "[[[1,2]],[[3]]]" },
                { "int[][][][]", "long[][][][]", "new[] { new[] { new[] { new[] { 1, 2 } } } }", "[[[[1,2]]]]" },
                { "List<List<int[]>>", "long[][][]", "new List<List<int[]>> { new List<int[]> { new[] { 1, 2 } } }", "[[[1,2]]]" },
                { "IEnumerable<int[][]>", "long[][][]", "new List<int[][]> { new[] { new[] { 1, 2 } } }", "[[[1,2]]]" },
                { "List<int[]>", "IEnumerable<long[]>", "new List<int[]> { new[] { 1, 2 } }", "[[1,2]]" },
                { "List<int[][]>", "IEnumerable<long[][]>", "new List<int[][]> { new[] { new[] { 1, 2 } } }", "[[[1,2]]]" },
                { "int[][]", "IEnumerable<IEnumerable<long>>", "new[] { new[] { 1, 2 } }", "[[1,2]]" },
                { "List<int[]?>", "long[]?[]", "new List<int[]?> { new[] { 1, 2 }, null }", "[[1,2],[]]" },
                { "List<int[]?[]>", "long[]?[][]", "new List<int[]?[]> { new int[]?[] { new[] { 1, 2 }, null } }", "[[[1,2],[]]]" },
                { "List<int[]?>", "IEnumerable<long[]?>", "new List<int[]?> { new[] { 1, 2 }, null }", "[[1,2],[]]" },
                { "List<int[]?[]>", "IEnumerable<long[]?[]>", "new List<int[]?[]> { new int[]?[] { new[] { 1, 2 }, null } }", "[[[1,2],[]]]" },
                { "ImmutableArray<int[][]>", "ImmutableArray<long[][]>", "ImmutableArray.Create<int[][]>(new[] { new[] { 1, 2 } })", "[[[1,2]]]" },
            };
        }

        [Theory]
        [MemberData(nameof(Pairs))]
        public void Every_level_is_created_and_filled(string from, string to, string value, string expected)
        {
            var source = Head + $"public class A {{ public {from} V {{ get; set; }} = {value}; }} public class B {{ public {to} V {{ get; set; }} = default!; }}\n" +
                         "[DwarfMapper] public partial class M { public partial B Map(A a); }\n" +
                         "public static class Probe { public static string Run() => Show.Of(new M().Map(new A()).V); }\n";

            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);

            Assert.True(assembly is not null, string.Join("\n", diagnostics.Concat(errors).Select(d => d.ToString())));
            Assert.Equal(expected, assembly?.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null));
            Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(source, includeRegistry: true));
        }
    }
}
