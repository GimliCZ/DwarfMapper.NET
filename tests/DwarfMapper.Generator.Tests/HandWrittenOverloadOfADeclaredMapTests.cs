// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Xunit;

// A member converter may be a hand-written method that shares its NAME with the one declared partial map:
// `public partial BarDto Map(Bar b)` beside `public Tag Map(int v) => ...`, named by Use= or adopted by type. The
// recursion tables key a declared method by its name alone unless the name is overloaded among the DECLARED methods,
// and a hand-written method is not one - so the call to `Map(int)` could read as a call to `Map(Bar)`, the map calling
// itself.
namespace DwarfMapper.Generator.Tests
{
    public class HandWrittenOverloadOfADeclaredMapTests
    {
        private static string Source(string mode, string target, string adoption, bool cyclic)
        {
            var next = cyclic ? "public Bar? Next { get; set; }" : "";
            var nextDto = cyclic ? "public BarDto? Next { get; set; }" : "";
            var dto = target switch
            {
                "member" => "public class BarDto { public Tag N { get; set; } " + nextDto + " }",
                "constructor" => "public class BarDto { public BarDto(Tag n) { N = n; } public Tag N { get; } " + nextDto + " }",
                _ => throw new ArgumentOutOfRangeException(nameof(target), target, null)
            };
            var use = adoption switch
            {
                "use" => "[MapProperty(nameof(Bar.N), nameof(BarDto.N), Use = nameof(Map))]",
                "auto" => "",
                _ => throw new ArgumentOutOfRangeException(nameof(adoption), adoption, null)
            };
            var chain = cyclic ? "new Bar { N = 2, Next = new Bar { N = 3 } }" : "new Bar { N = 2 }";
            var report = cyclic ? "d.N.Text + \"/\" + (d.Next?.N.Text ?? \"none\")" : "d.N.Text";
            return $$"""
                     #nullable enable
                     using DwarfMapper;
                     namespace Demo;
                     // A value type, so that Preserve does not refuse a Use= converter producing it (DWARF032).
                     public readonly record struct Tag(string Text);
                     public class Bar { public int N { get; set; } {{next}} }
                     {{dto}}
                     [DwarfMapper({{mode}})]
                     public partial class M
                     {
                         {{use}}
                         public partial BarDto Map(Bar b);
                         public Tag Map(int v) => new("n" + v.ToString(System.Globalization.CultureInfo.InvariantCulture));
                     }
                     public static class Probe
                     {
                         public static string Run()
                         {
                             var d = new M().Map({{chain}});
                             return {{report}};
                         }
                     }
                     """;
        }

        public static TheoryData<string, string, string> Cases()
        {
            var data = new TheoryData<string, string, string>();
            foreach (var mode in new[] { "", "OnCycle = OnCycleStrategy.SetNull", "ReferenceHandling = ReferenceHandlingStrategy.Preserve" })
                foreach (var target in new[] { "member", "constructor" })
                    foreach (var adoption in new[] { "use", "auto" })
                        data.Add(mode, target, adoption);
            return data;
        }

        [Theory]
        [MemberData(nameof(Cases))]
        public void A_hand_written_overload_of_the_declared_map_is_called_as_written(string mode, string target, string adoption)
        {
            Assert.Equal("n2", RunProbe(Source(mode, target, adoption, false)));
        }

        [Theory]
        [MemberData(nameof(Cases))]
        public void A_hand_written_overload_of_a_recursive_declared_map_is_called_as_written(string mode, string target, string adoption)
        {
            Assert.Equal("n2/n3", RunProbe(Source(mode, target, adoption, true)));
        }

        /// <summary>Compiles the source with the generator, runs <c>Demo.Probe.Run()</c> and returns its report.</summary>
        private static string RunProbe(string source)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.True(assembly is not null,
                "did not emit: " + string.Join(", ", diagnostics.Concat(errors).Select(e => e.Id + " " + e.GetMessage(CultureInfo.InvariantCulture))));
            var probe = assembly.GetType("Demo.Probe");
            Assert.NotNull(probe);
            var run = probe.GetMethod("Run");
            Assert.NotNull(run);
            return Assert.IsType<string>(run.Invoke(null, null));
        }
    }
}
