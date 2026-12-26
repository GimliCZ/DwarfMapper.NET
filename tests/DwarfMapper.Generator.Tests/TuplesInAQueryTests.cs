// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     C# converts a tuple into one of other types element by element, and an expression tree cannot say so. The generated file did not
    ///     compile (CS8144), and with a <c>?</c> around both tuples it did, and the query failed at its first use (round 37, P-16).
    /// </summary>
    public class TuplesInAQueryTests
    {
        private static string Source(string from, string to, string value)
        {
            return $$"""
                     #nullable enable
                     using System; using System.Collections.Generic; using System.Linq; using DwarfMapper;
                     namespace Demo;
                     public class Page { public {{from}} One { get; set; } = {{value}}; }
                     public class PageDto { public {{to}} One { get; set; } = default!; }
                     [DwarfMapper] public partial class M { public partial IQueryable<PageDto> All(IQueryable<Page> pages); }
                     public static class Probe { public static string Run() => $"{M.AllExpression.Compile()(new Page()).One}|{new M().All(new[] { new Page() }.AsQueryable()).Single().One}"; }
                     """;
        }

        [Theory]
        [InlineData("another type", "(int, string)", "(long, string)")]
        [InlineData("another type, both optional", "(int, string)?", "(long, string)?")]
        [InlineData("another type, into an optional one", "(int, string)", "(long, string)?")]
        [InlineData("another type further in", "((int, int), int)", "((long, int), int)")]
        [InlineData("another type and other names", "(int A, string B)", "(long C, string D)")]
        [InlineData("another type in a list", "List<(int, string)>", "List<(long, string)>")]
        public void One_that_is_converted_element_by_element_is_refused(string what, string from, string to)
        {
            var reported = GeneratorTestHarness.Run(Source(from, to, "default!"), NullableContextOptions.Enable).Diagnostics
                                               .Where(d => d.Severity == DiagnosticSeverity.Error)
                                               .Select(d => d.Id + " " + d.GetMessage(CultureInfo.InvariantCulture));

            Assert.Equal((what, "DWARF028 Projection member 'One' cannot be translated to SQL: a tuple is converted element by element, which an expression tree cannot express; " +
                                "give both sides the same element types, or map at runtime."),
                (what, string.Join("\n", reported)));
        }

        [Theory]
        [InlineData("one type", "(int, string)", "(int, string)", "(5, \"a\")", "(5, a)")]
        [InlineData("other names", "(int A, string B)", "(int C, string D)", "(5, \"a\")", "(5, a)")]
        [InlineData("into an optional one", "(int, string)", "(int, string)?", "(5, \"a\")", "(5, a)")]
        [InlineData("both optional, with other names", "(int A, string B)?", "(int C, string D)?", "(5, \"a\")", "(5, a)")]
        [InlineData("none there", "(int, string)?", "(int, string)?", "null", "")]
        [InlineData("as an object", "(int, string)", "object", "(5, \"a\")", "(5, a)")]
        public void One_that_is_handed_over_as_it_is_stays(string what, string from, string to, string value, string expected)
        {
            var source = Source(from, to, value);

            Assert.Equal((what, $"{expected}|{expected}"), (what, GeneratorTestHarness.RunProbe(source)));
            Assert.True(GeneratorTestHarness.GeneratedCodeWarnings(source).IsEmpty, what);
        }
    }
}
