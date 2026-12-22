// SPDX-License-Identifier: GPL-2.0-only

// Covers: MapperExtractor.DrainNestedMappingQueue — ElementPairsOwedCoverage match for span element vs. other-source nested pairs
using System;
using System.Globalization;
using Xunit;

// A span or async-stream map does not resolve members itself: its ELEMENT pair is resolved by the nested-pair drain,
// and DrainNestedMappingQueue runs RequiredMapping = Both's source-coverage check for exactly the element pairs those
// endpoints registered (ElementPairsOwedCoverage) — never for a genuinely nested member pair, where source coverage has
// never applied. The loop that matches a drained pair against the owed list had only ever seen a drained pair whose
// SOURCE matched an owed one; a nested pair over a different source type had not drained beside an owed element pair.
namespace DwarfMapper.Generator.Tests.Coverage
{
    public class ElementPairSourceCoverageTests
    {
        [Fact]
        public void Source_coverage_runs_for_the_span_element_pair_and_not_for_a_nested_pair_over_another_source()
        {
            const string src = """
                               using System;
                               using DwarfMapper;
                               namespace Demo;
                               public class Src { public int A { get; set; } public int Unused { get; set; } }
                               public class Dst { public int A { get; set; } }
                               public class Child { public int C { get; set; } public int Extra { get; set; } }
                               public class ChildDto { public int C { get; set; } }
                               public class Holder { public Child Kid { get; set; } = new(); }
                               public class HolderDto { public ChildDto Kid { get; set; } = new(); }
                               [DwarfMapper(RequiredMapping = RequiredMappingStrategy.Both)]
                               public partial class M
                               {
                                   public partial void Map(ReadOnlySpan<Src> source, Span<Dst> destination);
                                   public partial HolderDto ToHolder(Holder h);
                               }
                               """;

            var (diagnostics, _) = GeneratorTestHarness.Run(src);

            var leftover = Assert.Single(diagnostics, d => d.Id == "DWARF039");
            Assert.Contains("'Unused'", leftover.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        /// <summary>
        ///     A nullable struct element is mapped by the map of the struct itself, so what it leaves unread is owed all the
        ///     same.
        /// </summary>
        [Theory]
        [InlineData("void Map(ReadOnlySpan<Src> s, Span<Dst> d)")]
        [InlineData("void Map(ReadOnlySpan<Src?> s, Span<Dst?> d)")]
        [InlineData("System.Collections.Generic.IAsyncEnumerable<Dst> Map(System.Collections.Generic.IAsyncEnumerable<Src> s)")]
        [InlineData("System.Collections.Generic.IAsyncEnumerable<Dst?> Map(System.Collections.Generic.IAsyncEnumerable<Src?> s)")]
        public void A_struct_element_owes_coverage_whether_or_not_it_can_be_null(string method)
        {
            var (diagnostics, _) = GeneratorTestHarness.Run("""
                #nullable enable
                using System;
                using DwarfMapper;
                namespace Demo;
                public struct Src { public int A { get; set; } public string Unused { get; set; } }
                public struct Dst { public long A { get; set; } }
                [DwarfMapper(RequiredMapping = RequiredMappingStrategy.Both)]
                public partial class M { public partial 
                """ + method + "; }\n");

            var leftover = Assert.Single(diagnostics, d => d.Id == "DWARF039");
            Assert.Contains("'Unused'", leftover.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        /// <summary>
        ///     One method accepts the unread member, the other does not. The report belongs to the other, wherever it is
        ///     declared and whether the two element pairs are one pair or differ in a nullable type argument.
        /// </summary>
        [Theory]
        [InlineData("string", "string?", false)]
        [InlineData("string", "string?", true)]
        [InlineData("string?", "string", false)]
        [InlineData("string?", "string", true)]
        [InlineData("string", "string", false)]
        [InlineData("string", "string", true)]
        public void A_member_one_method_accepts_unread_is_reported_for_the_other(string accepted, string owed, bool acceptedFirst)
        {
            var accepts = "[MapIgnoreSource(\"Extra\")] public partial void Accepts(ReadOnlySpan<Holder<" + accepted + ">> s, Span<HolderDto> d);\n";
            var owes = "public partial void Owes(ReadOnlySpan<Holder<" + owed + ">> s, Span<HolderDto> d);\n";
            var src = """
                      #nullable enable
                      using System;
                      using DwarfMapper;
                      namespace Demo;
                      public class Holder<T> { public T Value { get; set; } = default!; public int Extra { get; set; } }
                      public class HolderDto { public string? Value { get; set; } }
                      [DwarfMapper(RequiredMapping = RequiredMappingStrategy.Both)]
                      public partial class M
                      {

                      """ + (acceptedFirst ? accepts + owes : owes + accepts) + "}\n";

            var (diagnostics, _) = GeneratorTestHarness.Run(src);

            var leftover = Assert.Single(diagnostics, d => d.Id == "DWARF039");
            Assert.Contains("'Extra'", leftover.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            var line = src.Split('\n')[leftover.Location.GetLineSpan().StartLinePosition.Line];
            Assert.Contains("partial void Owes(", line, StringComparison.Ordinal);
        }
    }
}
