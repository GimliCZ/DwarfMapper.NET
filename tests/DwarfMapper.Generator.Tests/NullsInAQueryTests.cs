// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     What a query says of a null that it hands on into a place which is not to hold one (DWARF070).
    /// </summary>
    public class NullsInAQueryTests
    {
        private const string Types = """
                                     #nullable enable
                                     using System; using System.Collections.Generic; using System.Linq; using DwarfMapper;
                                     namespace Demo;
                                     public class Line { public string? Text { get; set; } }
                                     public class LineDto { public string Text { get; set; } = "init"; }

                                     """;

        /// <summary>
        ///     The null of a list is in its element, which has no name of its own. The query called it a source member by the name of its lambda's
        ///     parameter, <c>'__i0'</c>, and since each list has one of those, the second list of an object was taken for the first (round 37, M-55).
        /// </summary>
        [Theory]
        [InlineData("a list", "List<string?>", "List<string>")]
        [InlineData("an array", "string?[]", "string[]")]
        [InlineData("a sequence", "IEnumerable<string?>", "IEnumerable<string>")]
        [InlineData("a list of lists", "List<List<string?>>", "List<List<string>>")]
        [InlineData("a list for a parameter", "List<string?>", "List<string>", "public record PageDto(List<string> One, List<string> Two);")]
        public void The_null_of_a_list_is_reported_as_that_of_its_element(string what, string from, string to, string? made = null)
        {
            var source = Types + $"public class Page {{ public {from} One {{ get; set; }} = null!; public {from} Two {{ get; set; }} = null!; }} " +
                         (made ?? $"public class PageDto {{ public {to} One {{ get; set; }} = null!; public {to} Two {{ get; set; }} = null!; }} ");

            Assert.Equal((what, "The source element mapped into 'One'\nThe source element mapped into 'Two'"),
                (what, Reported(source + "[DwarfMapper] public partial class M { public partial IQueryable<PageDto> All(IQueryable<Page> pages); }")));
        }

        /// <summary>A member goes by its own name, wherever the object stands and however it is reached.</summary>
        [Theory]
        [InlineData("a member", "public Line Line { get; set; } = null!;", "public LineDto Line { get; set; } = null!;", "")]
        [InlineData("a member of an element", "public List<Line> Lines { get; set; } = null!;", "public List<LineDto> Lines { get; set; } = null!;", "")]
        [InlineData("the end of a path", "public Line Line { get; set; } = null!;", "public string Other { get; set; } = null!;", "[MapProperty(\"Line.Text\", \"Other\")]")]
        [InlineData("a leaf of a flattened member", "public Line Line { get; set; } = null!;", "public string Text { get; set; } = null!;", "[Flatten(\"Line\")]")]
        [InlineData("a member that a keyword is the name of", "public string? @class { get; set; }", "public string @class { get; set; } = null!;", "", "class")]
        public void The_null_of_a_member_is_reported_by_its_name(string what, string from, string to, string directive, string name = "Text")
        {
            var source = Types + $"public class Page {{ {from} }} public class PageDto {{ {to} }} " +
                         $"[DwarfMapper] public partial class M {{ {directive} public partial IQueryable<PageDto> All(IQueryable<Page> pages); }}";

            Assert.Equal((what, $"Source member '{name}'"), (what, Reported(source)));
        }

        /// <summary>What each report calls the null, and every error.</summary>
        private static string Reported(string source)
        {
            return string.Join("\n", GeneratorTestHarness.Run(source, NullableContextOptions.Enable).Diagnostics
                                                         .Where(d => d.Id == "DWARF070" || d.Severity == DiagnosticSeverity.Error)
                                                         .Select(d => d.GetMessage(CultureInfo.InvariantCulture).Split(" is a nullable reference", StringSplitOptions.None)[0])
                                                         .Order(StringComparer.Ordinal));
        }
    }
}
