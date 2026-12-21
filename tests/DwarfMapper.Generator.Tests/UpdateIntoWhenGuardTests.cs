// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Xunit;

// An update-into writes into an instance the caller already holds, so a When guard that says no leaves the member at
// its CURRENT value, and one that says yes writes it. The guarded member is written only inside its
// `if (pred(src))`: written also as a plain assignment before that test, a false guard would protect nothing. Round
// 37's mutation run over E-01, which moved the code around this test in EmitUpdateIntoMethod, found that no test ran an
// update-into whose When guard says no (WhenGuardInitializerTests checks only the diagnostic).
namespace DwarfMapper.Generator.Tests
{
    public class UpdateIntoWhenGuardTests
    {
        private const string Source = """
                                      #nullable enable
                                      using DwarfMapper;
                                      namespace Demo;
                                      public class A { public string Name { get; set; } = ""; public int Count { get; set; } public bool Ready { get; set; } }
                                      public class B { public string Name { get; set; } = ""; public int Count { get; set; } }
                                      [DwarfMapper]
                                      public partial class M
                                      {
                                          private static bool IsReady(A a) => a.Ready;
                                          [MapProperty(nameof(A.Name), nameof(B.Name), When = nameof(IsReady))]
                                          public partial void Patch(A a, B b);
                                      }
                                      public static class Probe
                                      {
                                          public static string Run()
                                          {
                                              var b = new B { Name = "current", Count = 1 };
                                              var m = new M();
                                              m.Patch(new A { Name = "skipped", Count = 2, Ready = false }, b);
                                              var afterFalse = b.Name + ":" + b.Count;
                                              m.Patch(new A { Name = "written", Count = 3, Ready = true }, b);
                                              return afterFalse + "|" + b.Name + ":" + b.Count;
                                          }
                                      }
                                      """;

        [Fact]
        public void A_false_guard_leaves_the_member_as_it_was_and_a_true_guard_writes_it()
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(Source);
            Assert.True(assembly is not null,
                "did not emit: " + string.Join(", ", diagnostics.Concat(errors).Select(e => e.Id + " " + e.GetMessage(CultureInfo.InvariantCulture))));
            var probe = assembly.GetType("Demo.Probe");
            Assert.NotNull(probe);
            var run = probe.GetMethod("Run");
            Assert.NotNull(run);
            // The unguarded Count is written by both calls; the guarded Name only by the second.
            Assert.Equal("current:2|written:3", Assert.IsType<string>(run.Invoke(null, null)));
        }
    }
}
