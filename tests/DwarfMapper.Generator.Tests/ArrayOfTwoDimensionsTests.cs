// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Linq;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     An array of two dimensions is no list of its elements (round 37, C-43). It was taken for one: into a <c>List&lt;int&gt;</c>
    ///     it gave code that does not compile, into an <c>int[]</c> an <see cref="InvalidCastException" /> for each object
    ///     mapped, and <c>[MapTo]</c> wrote the rows one after another, which leaves out how many there are. As a destination
    ///     it was refused all along.
    /// </summary>
    public class ArrayOfTwoDimensionsTests
    {
        private const string Usings = """
                                      using System.Collections;
                                      using System.Collections.Generic;
                                      using System.Linq;
                                      using DwarfMapper;
                                      namespace Demo;
                                      public class Doc { public int N { get; set; } }
                                      public class DocDto { public int N { get; set; } }

                                      """;

        private static string Member(string from, string to)
        {
            return Usings + $$"""
                              public class Src { public {{from}} V { get; set; } = null!; }
                              public class Dst { public {{to}} V { get; set; } = null!; }
                              """;
        }

        private static string Errors(string source)
        {
            return string.Join(", ",
                GeneratorTestHarness.RunAll(source).Diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).Select(d => d.Id).Distinct());
        }

        [Theory]
        [InlineData("int[,]", "int[]", "DWARF005")]
        [InlineData("int[,]", "long[]", "DWARF005")]
        [InlineData("int[,,]", "int[]", "DWARF005")]
        [InlineData("Doc[,]", "DocDto[]", "DWARF005")]
        [InlineData("int[,]", "List<int>", "DWARF027")]
        [InlineData("int[,]", "IEnumerable<int>", "DWARF027")]
        [InlineData("int[,]", "HashSet<string>", "DWARF027")]
        [InlineData("int[][,]", "List<int[]>", "DWARF005")]
        public void It_is_refused_as_the_source_of_a_member(string from, string to, string id)
        {
            Assert.Equal(id, Errors(Member(from, to) + "[DwarfMapper] public partial class M { public partial Dst Map(Src s); }"));
        }

        [Theory]
        [InlineData("int[]")]
        [InlineData("List<int>")]
        [InlineData("HashSet<string>")]
        public void It_is_refused_in_the_registry(string to)
        {
            Assert.Equal("DWARFR05", Errors(Member("int[,]", to).Replace("public class Src", "[MapTo(typeof(Dst))] public class Src", StringComparison.Ordinal)));
        }

        [Fact]
        public void It_is_refused_in_a_query()
        {
            Assert.Equal("DWARF028", Errors(Member("int[,]", "List<int>") + "[DwarfMapper] public partial class M { public partial IQueryable<Dst> Map(IQueryable<Src> s); }"));
        }

        [Fact]
        public void It_is_refused_as_what_a_map_takes()
        {
            Assert.Equal("DWARF027", Errors(Usings + "[DwarfMapper] public partial class M { public partial List<int> Map(int[,] s); }"));
        }

        /// <summary>The list was built element by element all the same, and the method was called nowhere (DWARF106).</summary>
        [Fact]
        public void A_method_that_takes_the_whole_array_is_called()
        {
            Assert.Equal("1,2,3,4",
                GeneratorTestHarness.RunProbe(Member("int[,]", "List<int>") + """
                                                                              [DwarfMapper]
                                                                              public partial class M
                                                                              {
                                                                                  public partial Dst Map(Src s);
                                                                                  private static List<int> InRows(int[,] v) => v.Cast<int>().ToList();
                                                                              }
                                                                              public static class Probe
                                                                              {
                                                                                  public static string Run() => string.Join(",", new M().Map(new Src { V = new[,] { { 1, 2 }, { 3, 4 } } }).V);
                                                                              }
                                                                              """));
        }

        [Fact]
        public void It_is_handed_over_where_the_destination_takes_it_for_what_it_is()
        {
            Assert.Empty(Errors(Member("int[,]", "IEnumerable") + "[DwarfMapper] public partial class M { public partial Dst Map(Src s); }"));
        }
    }
}
