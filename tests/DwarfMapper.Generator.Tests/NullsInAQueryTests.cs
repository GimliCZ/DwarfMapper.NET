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
                                     public class Stop { public int Number { get; set; } = 7; }
                                     public class StopDto { public int Number { get; set; } }
                                     public class StopPlus : StopDto { }
                                     public class Way { public Stop? Stop { get; set; } }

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

        /// <summary>
        ///     An object that need not be there is handed on like a text: its null is stored, and reported where the type forbids it. The generated file had
        ///     the compiler's own warning for that, which nobody can answer there (round 37, Q-02).
        /// </summary>
        [Theory]
        [InlineData("a member", "Stop? One", "StopDto One", "One = null", "One", "Source member 'One'")]
        [InlineData("a parameter", "Stop? One", "", "One = null", "One", "Source member 'One'", "", "public record PageDto(StopDto One);")]
        [InlineData("an element of a list", "List<Stop?> One", "List<StopDto> One", "One = new() { null }", "One[0]", "The source element mapped into 'One'")]
        [InlineData("an element of an array", "Stop?[] One", "StopDto[] One", "One = new Stop?[] { null }", "One[0]", "The source element mapped into 'One'")]
        [InlineData("an element of a list of lists", "List<List<Stop?>> One", "List<List<StopDto>> One", "One = new() { new() { null } }", "One[0][0]", "The source element mapped into 'One'")]
        [InlineData("the end of a path", "Way One", "StopDto One", "One = new()", "One", "Source member 'Stop'", "[MapProperty(\"One.Stop\", \"One\")]")]
        [InlineData("a leaf of a flattened member", "Way One", "StopDto Stop", "One = new()", "Stop", "Source member 'Stop'", "[Flatten(\"One\")]")]
        [InlineData("one that another map takes", "Stop? One", "StopDto One", "One = null", "One", "Source member 'One'", "public partial StopPlus Map(Stop stop);")]
        [InlineData("elements that another map takes", "List<Stop?> One", "List<StopDto> One", "One = new() { null }", "One[0]", "The source element mapped into 'One'", "public partial StopPlus Map(Stop stop);")]
        public void The_null_of_an_object_is_reported_where_none_may_be(string what, string from, string to, string row, string made, string expected, string members = "", string? page = null)
        {
            var source = Query(from, page ?? $"public class PageDto {{ public {to} {{ get; set; }} = null!; }}", row, made, members);

            Assert.Equal((what, expected, "null"), (what, Reported(source), GeneratorTestHarness.RunProbe(source)));
            Assert.True(GeneratorTestHarness.GeneratedCodeWarnings(source).IsEmpty, what + "\n" + string.Join("\n", GeneratorTestHarness.GeneratedCodeWarnings(source)));
        }

        /// <summary>Where it may be stored, and where the object is always there, there is nothing to report.</summary>
        [Theory]
        [InlineData("a member", "Stop? One", "StopDto? One", "One = null", "One", "null")]
        [InlineData("an element", "List<Stop?> One", "List<StopDto?> One", "One = new() { null }", "One[0]", "null")]
        [InlineData("one that another map takes", "Stop? One", "StopDto? One", "One = null", "One", "null", "public partial StopPlus Map(Stop stop);")]
        [InlineData("one that another map takes, and that is there", "Stop? One", "StopDto? One", "One = new()", "One", "StopPlus 7", "public partial StopPlus Map(Stop stop);")]
        [InlineData("one that is always there", "Stop One", "StopDto One", "One = new()", "One", "StopDto 7")]
        [InlineData("one whose null is accepted", "Stop? One", "StopDto One", "One = null", "One", "null", "[MapProperty(\"One\", \"One\", AllowNull = true)]")]
        public void The_null_of_an_object_is_not_reported_where_one_may_be(string what, string from, string to, string row, string made, string expected, string members = "")
        {
            var source = Query(from, $"public class PageDto {{ public {to} {{ get; set; }} = null!; }}", row, made, members);

            Assert.Equal((what, "", expected), (what, Reported(source), GeneratorTestHarness.RunProbe(source)));
            Assert.True(GeneratorTestHarness.GeneratedCodeWarnings(source).IsEmpty, what + "\n" + string.Join("\n", GeneratorTestHarness.GeneratedCodeWarnings(source)));
        }

        /// <summary>
        ///     One whose class says nothing of nulls can be missing too, and then its null is stored. That is no promise broken, so it is not reported, and
        ///     neither has the generated file a warning of it (round 37, E-25).
        /// </summary>
        [Theory]
        [InlineData("a member", "Stop One", "StopDto One", "One = null", "One")]
        [InlineData("a parameter", "Stop One", "", "One = null", "One", "", "public record PageDto(StopDto One);")]
        [InlineData("an element", "List<Stop> One", "List<StopDto> One", "One = new() { null }", "One[0]")]
        [InlineData("one that another map takes", "Stop One", "StopDto One", "One = null", "One", "public partial StopPlus Map(Stop stop);")]
        [InlineData("elements that another map takes", "List<Stop> One", "List<StopDto> One", "One = new() { null }", "One[0]", "public partial StopPlus Map(Stop stop);")]
        public void The_null_of_a_class_that_says_nothing_of_nulls_is_not_reported(string what, string from, string to, string row, string made, string members = "", string? page = null)
        {
            var source = Query(from, page ?? $"public class PageDto {{ public {to} {{ get; set; }} = null!; }}", row, made, members, "disable");

            Assert.Equal((what, "", "null"), (what, Reported(source), GeneratorTestHarness.RunProbe(source)));
            Assert.True(GeneratorTestHarness.GeneratedCodeWarnings(source).IsEmpty, what + "\n" + string.Join("\n", GeneratorTestHarness.GeneratedCodeWarnings(source)));
        }

        /// <summary>A query over one page, and a probe that says what <paramref name="made" /> of it is.</summary>
        private static string Query(string from, string page, string row, string made, string members, string nulls = "enable")
        {
            return Types + $$"""
                             #nullable {{nulls}}
                             public class Page { public {{from}} { get; set; } }
                             #nullable enable
                             {{page}}
                             [DwarfMapper] public partial class M { {{members}} public partial IQueryable<PageDto> All(IQueryable<Page> pages); }
                             public static class Probe
                             {
                                 public static string Run()
                                 {
                                     object? made = new M().All(new List<Page> { new() { {{row}} } }.AsQueryable()).Single().{{made}};
                                     return made is StopDto stop ? $"{stop.GetType().Name} {stop.Number}" : made is null ? "null" : "other";
                                 }
                             }
                             """;
        }

        /// <summary>What each report calls the null, and every error.</summary>
        private static string Reported(string source)
        {
            return string.Join("\n", GeneratorTestHarness.Run(source, NullableContextOptions.Enable).Diagnostics
                                                         .Where(d => d.Id is "DWARF070" or "DWARF116" || d.Severity == DiagnosticSeverity.Error)
                                                         .Select(d => d.GetMessage(CultureInfo.InvariantCulture).Split(" is a nullable reference", StringSplitOptions.None)[0])
                                                         .Order(StringComparer.Ordinal));
        }
    }
}
