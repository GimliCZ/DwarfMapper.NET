// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Xunit;

// Round 37, C-14. A conversion operator of the user's own is called through a one-line shim, memoized by name, and the
// name hashed the pair in the fully qualified format, which drops every `?`; the shim's signature was printed in that
// format too. So `Wrapper<string?>` and `Wrapper<string>` shared one shim declared over `Wrapper<string>`, and the other
// member's call was CS8620 inside a generated file no consumer can edit. An operator that returns a `Box<string?>` was
// called through a shim returning `Box<string>`, a CS8619 there and at the member it fed.
namespace DwarfMapper.Generator.Tests
{
    public class UserConversionShimPerNullableTypeArgumentTests
    {
        private const string Types = """
                                     #nullable enable
                                     using DwarfMapper;
                                     namespace Demo;
                                     public class Wrapper<T>
                                     {
                                         public T Value { get; set; } = default!;
                                         public static implicit operator Plain(Wrapper<T> w) => new Plain { Text = w.Value?.ToString() ?? "-" };
                                         public static implicit operator Box<T>(Wrapper<T> w) => new Box<T> { Value = w.Value };
                                     }
                                     public class Origin
                                     {
                                         public string Value { get; set; } = "";
                                         public static implicit operator Box<string?>(Origin o) => new Box<string?> { Value = o.Value };
                                     }
                                     public class Plain { public string Text { get; set; } = ""; }
                                     public class Base<T> { public T Value { get; set; } = default!; }
                                     public class Box<T> : Base<T> { }
                                     [DwarfMapper(AutoNest = false)]
                                     public partial class M { public partial Dst Map(Src s); }
                                     public static class Probe
                                     {
                                         public static string Run()
                                         {
                                             var d = new M().Map(new Src());
                                             return d.A.READ + "|" + d.B.READ;
                                         }
                                     }

                                     """;

        /// <summary>The first member's type, the second's (the pair mapped first is A's), and what both are mapped to.</summary>
        public static TheoryData<string, string, string, string> Pairs() => new()
        {
            // One destination, two spellings of the source.
            { "Wrapper<string>", "Wrapper<string?>", "Plain", "Plain" },
            { "Wrapper<string?>", "Wrapper<string>", "Plain", "Plain" },

            // The operator of each source returns its own spelling of the destination.
            { "Wrapper<string>", "Wrapper<string?>", "Box<string>", "Box<string?>" },
            { "Wrapper<string?>", "Wrapper<string>", "Box<string?>", "Box<string>" },
            { "Origin", "Wrapper<string>", "Box<string?>", "Box<string>" },

            // A conversion after the operator's: the Box it returns is stored as the Base it is.
            { "Wrapper<string>", "Wrapper<string?>", "Base<string>", "Base<string?>" },
            { "Origin", "Origin", "Base<string?>", "Box<string?>" }
        };

        [Theory]
        [MemberData(nameof(Pairs))]
        public void Each_spelling_goes_through_its_own_operator_without_a_warning(string a, string b, string toA, string toB)
        {
            ArgumentNullException.ThrowIfNull(toA);
            var source = Types.Replace("READ", toA == "Plain" ? "Text" : "Value", StringComparison.Ordinal) +
                         "public class Src { public " + a + " A { get; set; } = new() { Value = \"a\" }; public " + b + " B { get; set; } = new() { Value = \"b\" }; }\n" +
                         "public class Dst { public " + toA + " A { get; set; } = new(); public " + toB + " B { get; set; } = new(); }\n";

            var warnings = GeneratorTestHarness.GeneratedCodeWarnings(source);
            Assert.True(warnings.IsEmpty,
                "Warnings in generated code:\n  " + string.Join("\n  ", warnings.Select(d => d.Id + ": " + d.GetMessage(CultureInfo.InvariantCulture))));

            var (diagnostics, generated, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.True(assembly is not null,
                "did not emit: " + string.Join(", ", diagnostics.Concat(errors).Select(e => e.Id + " " + e.GetMessage(CultureInfo.InvariantCulture))));
            Assert.Contains("A = s.A is null ? null! : __DwarfMap_UserConv_", generated, StringComparison.Ordinal);
            Assert.Contains("B = s.B is null ? null! : __DwarfMap_UserConv_", generated, StringComparison.Ordinal);
            Assert.Equal("a|b", assembly.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null));
        }

        /// <summary>A destination that was written without a word about null takes what the operator returns as the operator spells it.</summary>
        [Fact]
        public void A_destination_outside_the_nullable_context_takes_the_operators_spelling()
        {
            var source = Types.Replace("READ", "Value", StringComparison.Ordinal) +
                         "public class Src { public Origin A { get; set; } = new() { Value = \"a\" }; public Origin B { get; set; } = new() { Value = \"b\" }; }\n" +
                         "#nullable disable\npublic class Dst { public Box<string> A { get; set; } = new(); public Base<string> B { get; set; } = new(); }\n";

            var warnings = GeneratorTestHarness.GeneratedCodeWarnings(source);
            Assert.True(warnings.IsEmpty,
                "Warnings in generated code:\n  " + string.Join("\n  ", warnings.Select(d => d.Id + ": " + d.GetMessage(CultureInfo.InvariantCulture))));
            var generated = GeneratorTestHarness.Run(source).GeneratedSource;
            Assert.Contains("private static global::Demo.Box<string?> __DwarfMap_UserConv_", generated, StringComparison.Ordinal);
            Assert.Contains("private static global::Demo.Base<string?> __DwarfMap_UserConv_", generated, StringComparison.Ordinal);
        }

        /// <summary>What the operator returns is no <c>long</c> under any spelling, so the shim is typed by the destination and widens it.</summary>
        [Fact]
        public void A_number_the_operator_returns_is_widened_to_the_destinations()
        {
            const string source = """
                                  #nullable enable
                                  using DwarfMapper;
                                  namespace Demo;
                                  public readonly struct Num(int value) { private readonly int _value = value; public static implicit operator int(Num n) => n._value; }
                                  public class Src { public Num A { get; set; } = new(7); }
                                  public class Dst { public long A { get; set; } }
                                  [DwarfMapper] public partial class M { public partial Dst Map(Src s); }
                                  public static class Probe { public static object Run() => new M().Map(new Src()).A; }
                                  """;

            var generated = GeneratorAssert.CompilesClean(source);
            Assert.Contains("private static long __DwarfMap_UserConv_Num_To_Int64_", generated, StringComparison.Ordinal);
            Assert.Equal(7L, GeneratorTestHarness.RunAndEmit(source).Assembly?.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null));
        }
    }
}
