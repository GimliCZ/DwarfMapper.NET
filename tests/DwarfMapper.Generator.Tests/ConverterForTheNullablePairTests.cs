// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Xunit;

// Round 37, C-17. `Money? -> MoneyDto?` is first unwrapped by the two arms for a Nullable<T> source, and each recursion
// on `Money -> MoneyDto` reported why it failed (DWARF005) before its arm fell through. The arm that adopts a converter
// the mapper declares then found `MoneyDto? Conv(Money? m)`, written for the pair exactly as it is - and the two
// reports of the attempts it replaced still withheld the whole mapper (DWARF078).
namespace DwarfMapper.Generator.Tests
{
    public class ConverterForTheNullablePairTests
    {
        private const string Types = """
                                     #nullable enable
                                     using DwarfMapper;
                                     namespace Demo;
                                     public struct Money { public int Cents; }
                                     public struct MoneyDto { public int Cents; }
                                     public class C { public Money? Price { get; set; } }
                                     public class D { public MoneyDto? Price { get; set; } }
                                     public static class Probe
                                     {
                                         public static string Run() => Show(new M().Map(new C { Price = new Money { Cents = 7 } })) + "/" + Show(new M().Map(new C()));
                                         private static string Show(D d) => d.Price is { } p ? p.Cents.ToString(System.Globalization.CultureInfo.InvariantCulture) : "null";
                                     }

                                     """;

        // Without auto-nesting nothing converts the unwrapped `Money -> MoneyDto`: the converter is the only way the pair maps.
        private const string Converter = """
                                         [DwarfMapper(AutoNest = false)]
                                         public partial class M
                                         {
                                             public partial D Map(C c);
                                             private static MoneyDto? Conv(Money? m) => m.HasValue ? new MoneyDto { Cents = m.Value.Cents * 10 } : new MoneyDto { Cents = -1 };
                                         }
                                         """;

        /// <summary>The converter maps both the value (times ten) and the null (-1) - it is called for the pair it was written for.</summary>
        [Fact]
        public void A_converter_declared_for_the_nullable_pair_maps_it()
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(Types + Converter);
            Assert.True(assembly is not null,
                "did not emit: " + string.Join(" | ", diagnostics.Concat(errors).Select(d => d.Id + " " + d.GetMessage(CultureInfo.InvariantCulture))));
            Assert.Equal("70/-1", Run(assembly));
        }

        /// <summary>No refusal of the attempts it replaced is left behind, at any severity.</summary>
        [Fact]
        public void A_converter_declared_for_the_nullable_pair_leaves_no_refusal()
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(Types + Converter);
            Assert.DoesNotContain(diagnostics, d => d.Id is "DWARF005" or "DWARF078");
        }

        /// <summary>
        ///     Only the attempts' reports are withdrawn: a member resolved before this one keeps what its own resolution
        ///     reported (here DWARF038, an int widened into a double), and the pair still maps through the converter.
        /// </summary>
        [Fact]
        public void An_earlier_member_keeps_its_report()
        {
            var source = (Types + Converter)
                .Replace("public class C { public Money? Price { get; set; } }",
                    "public class C { public int Count { get; set; } = 3; public Money? Price { get; set; } }", StringComparison.Ordinal)
                .Replace("public class D { public MoneyDto? Price { get; set; } }",
                    "public class D { public double Count { get; set; } public MoneyDto? Price { get; set; } }", StringComparison.Ordinal);
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.True(assembly is not null,
                "did not emit: " + string.Join(" | ", diagnostics.Concat(errors).Select(d => d.Id + " " + d.GetMessage(CultureInfo.InvariantCulture))));
            Assert.Equal("70/-1", Run(assembly));
            Assert.Contains(diagnostics, d => string.Equals(d.Id, "DWARF038", StringComparison.Ordinal));
        }

        /// <summary>The withdrawal is the converter's doing: without one, the pair is still refused.</summary>
        [Fact]
        public void Without_a_converter_the_nullable_pair_is_still_refused()
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(Types + """
                                                                   [DwarfMapper(AutoNest = false)]
                                                                   public partial class M { public partial D Map(C c); }
                                                                   """);
            Assert.Contains(diagnostics, d => string.Equals(d.Id, "DWARF005", StringComparison.Ordinal));
        }

        private static string Run(Assembly assembly)
        {
            var run = assembly.GetType("Demo.Probe")?.GetMethod("Run", BindingFlags.Public | BindingFlags.Static);
            Assert.NotNull(run);
            return Assert.IsType<string>(run.Invoke(null, null));
        }
    }
}
