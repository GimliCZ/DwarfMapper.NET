// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     DWARF073 — <c>[MapProperty(StringFormat="…")]</c> validity. A format string is only meaningful for an
    ///     IFormattable source mapped to a string destination and not alongside a <c>Use=</c> converter; every other
    ///     use is refused loudly rather than silently ignored.
    /// </summary>
    public class StringFormatDiagnosticTests
    {
        private static (ImmutableArray<Diagnostic> Diagnostics, string Generated) Run(string body)
        {
            return GeneratorTestHarness.Run($$"""
                                              using System;
                                              using DwarfMapper;
                                              namespace Demo;
                                              public class Src { public int N { get; set; } public DateTime D { get; set; } public string S { get; set; } = ""; }
                                              public class Dst { public string N { get; set; } = ""; public int NInt { get; set; } public string D { get; set; } = ""; }
                                              [DwarfMapper]
                                              public partial class M
                                              {
                                                  {{body}}
                                                  public partial Dst Map(Src s);
                                              }
                                              """);
        }

        [Fact]
        public void Valid_format_emits_a_ToString_with_the_format_and_invariant_culture()
        {
            var (diagnostics, generated) = Run(
                "[MapProperty(nameof(Src.N), nameof(Dst.N), StringFormat = \"N0\")] [MapIgnore(\"NInt\")] [MapIgnore(\"D\")]");

            Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.Contains(".ToString(\"N0\", global::System.Globalization.CultureInfo.InvariantCulture)",
                generated,
                StringComparison.Ordinal);
        }

        [Fact]
        public void Non_string_destination_reports_DWARF073()
        {
            // Target NInt is an int, not a string — a format cannot apply.
            var (diagnostics, _) = Run(
                "[MapProperty(nameof(Src.N), nameof(Dst.NInt), StringFormat = \"N0\")] [MapIgnore(\"N\")] [MapIgnore(\"D\")]");

            var d = Assert.Single(diagnostics.Where(x => x.Id == "DWARF073"));
            // Three refusals share DWARF073 and a bare "{0}" format; this arm's text is what distinguishes
            // it, and it has to name the member and the type it found there.
            Assert.Contains("for 'NInt' needs a string destination, but it is 'int'",
                d.GetMessage(CultureInfo.InvariantCulture),
                StringComparison.Ordinal);
        }

        [Fact]
        public void StringFormat_with_Use_converter_reports_DWARF073()
        {
            // The converter is declared AFTER the mapping method so the [MapProperty]/[MapIgnore] attributes attach
            // to Map, not to the converter.
            const string source = """
                                  using System;
                                  using DwarfMapper;
                                  namespace Demo;
                                  public class Src { public int N { get; set; } }
                                  public class Dst { public string N { get; set; } = ""; }
                                  [DwarfMapper]
                                  public partial class M
                                  {
                                      [MapProperty(nameof(Src.N), nameof(Dst.N), Use = nameof(Conv), StringFormat = "N0")]
                                      public partial Dst Map(Src s);
                                      public static string Conv(int v) => v.ToString();
                                  }
                                  """;

            var (diagnostics, _) = GeneratorTestHarness.Run(source);

            var d = Assert.Single(diagnostics.Where(x => x.Id == "DWARF073"));
            Assert.Contains("Use=", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        [Fact]
        public void Different_formats_on_the_same_source_type_get_distinct_converters()
        {
            // Two members of the same source type (int) with different formats must not collide on one synthesized
            // method — the format is part of the converter's identity.
            const string source = """
                                  using System;
                                  using DwarfMapper;
                                  namespace Demo;
                                  public class Src { public int A { get; set; } public int B { get; set; } }
                                  public class Dst { public string A { get; set; } = ""; public string B { get; set; } = ""; }
                                  [DwarfMapper]
                                  public partial class M
                                  {
                                      [MapProperty(nameof(Src.A), nameof(Dst.A), StringFormat = "N0")]
                                      [MapProperty(nameof(Src.B), nameof(Dst.B), StringFormat = "X8")]
                                      public partial Dst Map(Src s);
                                  }
                                  """;

            var (diagnostics, generated) = GeneratorTestHarness.Run(source);
            Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.Contains("\"N0\"", generated, StringComparison.Ordinal);
            Assert.Contains("\"X8\"", generated, StringComparison.Ordinal);
        }

        /// <summary>
        ///     DWARF073's THIRD arm: destination is a string and there is no Use=, so the first two arms pass,
        ///     but the SOURCE cannot be formatted.
        /// </summary>
        /// <remarks>
        ///     A round-27 coverage measurement found this arm executed by no test, while the sibling arms above
        ///     were covered — the diagnostic looked tested because its id was reported, from somewhere else.
        ///     <c>string</c> is the honest trigger and a realistic mistake: it is not <c>IFormattable</c>, so
        ///     there is no <c>ToString(format, provider)</c> to call, and asking to format one is a no-op the
        ///     author almost certainly did not intend.
        /// </remarks>
        [Fact]
        public void StringFormat_on_a_source_that_is_not_IFormattable_reports_DWARF073()
        {
            const string source = """
                                  using DwarfMapper;
                                  namespace Demo;
                                  public class Src { public string A { get; set; } = ""; }
                                  public class Dst { public string A { get; set; } = ""; }
                                  [DwarfMapper]
                                  public partial class M
                                  {
                                      [MapProperty(nameof(Src.A), nameof(Dst.A), StringFormat = "N0")]
                                      public partial Dst Map(Src s);
                                  }
                                  """;

            var reported = GeneratorAssert.Reports(source, "DWARF073");

            // Pinned to the arm, not just the id: all three arms report DWARF073, so asserting the id alone
            // would pass on either of the other two and leave this one uncovered again.
            Assert.Contains(reported, d => d.GetMessage(CultureInfo.InvariantCulture)
                .Contains("IFormattable", StringComparison.Ordinal));
        }
    }
}
