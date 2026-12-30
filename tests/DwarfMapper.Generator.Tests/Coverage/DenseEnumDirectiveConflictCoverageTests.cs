// SPDX-License-Identifier: GPL-2.0-only

// Covers: MapperExtractor.ReportCopiesOfNothing — ignore conflict (DWARF012), MapValue conflict beside another refusal (DWARF105) (+1 more)
using System;
using System.Globalization;
using System.Linq;
using Xunit;

// Two conflicts [MapDenseEnumKeys] must refuse rather than resolve silently, each reached by nothing before:
// - the member is also ignored: the ignore/explicit conflict is reported instead of a fill being planned;
// - the member is claimed by a Use= converter while ANOTHER dense member is refused: each of the two is named once,
//   for its own reason.
namespace DwarfMapper.Generator.Tests.Coverage
{
    public class DenseEnumDirectiveConflictCoverageTests
    {
        private const string Shapes = """
                                      using DwarfMapper;
                                      using System.Collections.Generic;
                                      using System.Runtime.CompilerServices;
                                      namespace Demo;
                                      public enum Platform { Web = 0, Ios = 1, Android = 2 }
                                      [InlineArray(3)] public struct Counts3 { private int _e0; }

                                      """;

        [Fact]
        public void A_dense_member_that_is_also_ignored_is_refused_as_an_ignore_conflict()
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(Shapes + """
                                                                    public sealed class A { public Dictionary<Platform, int> Counts { get; set; } = new(); }
                                                                    public sealed class B { public Counts3 Counts { get; set; } }
                                                                    [DwarfMapper] public partial class M { [MapIgnore("Counts")][MapDenseEnumKeys("Counts")] public partial B Map(A a); }
                                                                    """);

            var conflict = Assert.Single(diagnostics, d => d.Id == "DWARF012");
            Assert.Contains("'Counts'", conflict.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        [Fact]
        public void Each_refused_dense_member_is_named_once_beside_another_refusal()
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(Shapes + """
                                                                    public sealed class A { public Dictionary<Platform, int> X { get; set; } = new(); public Dictionary<Platform, int> Y { get; set; } = new(); }
                                                                    public sealed class B { public Counts3 X { get; set; } public Counts3 Y { get; set; } }
                                                                    [DwarfMapper]
                                                                    public partial class M
                                                                    {
                                                                        [MapValue("Y", Use = nameof(Make))]
                                                                        [MapProperty(nameof(A.X), nameof(B.X), Use = nameof(Pack))]
                                                                        [MapDenseEnumKeys("Y")]
                                                                        [MapDenseEnumKeys("X")]
                                                                        public partial B Map(A a);
                                                                        private static Counts3 Make() => default;
                                                                        private static Counts3 Pack(Dictionary<Platform, int> d) => default;
                                                                    }
                                                                    """);

            var refusals = diagnostics.Where(d => d.Id == "DWARF105").Select(d => d.GetMessage(CultureInfo.InvariantCulture)).ToList();
            Assert.Equal(2, refusals.Count);
            Assert.Single(refusals, m => m.Contains("member 'Y' is also assigned by [MapValue]", StringComparison.Ordinal));
            Assert.Single(refusals, m => m.Contains("member 'X' also carries a [MapProperty]", StringComparison.Ordinal));
        }

        /// <summary>
        ///     A dense member bound through the CONSTRUCTOR is judged with the argument, and refused for what is wrong with
        ///     it: this source is no dictionary. The members are not looked at after that, so nothing about <c>Y</c> is said.
        /// </summary>
        [Fact]
        public void A_constructor_bound_dense_member_is_refused_for_what_its_argument_is()
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(Shapes + """
                                                                    public sealed class A { public Counts3 X { get; set; } public Dictionary<Platform, int> Y { get; set; } = new(); }
                                                                    public sealed class B { public B(Counts3 x) { X = x; } public Counts3 X { get; set; } public Counts3 Y { get; set; } }
                                                                    [DwarfMapper]
                                                                    public partial class M
                                                                    {
                                                                        [MapValue("Y", Use = nameof(Make))]
                                                                        [MapDenseEnumKeys("Y")]
                                                                        [MapDenseEnumKeys("X")]
                                                                        public partial B Map(A a);
                                                                        private static Counts3 Make() => default;
                                                                    }
                                                                    """);

            var text = Assert.Single(diagnostics, d => d.Id == "DWARF105").GetMessage(CultureInfo.InvariantCulture);
            Assert.Contains("[MapDenseEnumKeys] member 'X'", text, StringComparison.Ordinal);
            Assert.Contains("Counts3", text, StringComparison.Ordinal);
        }
    }
}
