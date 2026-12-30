// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Xunit;

// A [MapConstructor] factory builds the target, and every member it leaves is then written as its own statement. Each
// keeps the null handling of an ordinary member: under the default NullStrategy.Throw, a null `int?` source member bound
// for an `int` throws InvalidOperationException naming that member. Only a member under the null skip, inside its
// `if (src.X is not null)`, may drop the test. Round 37's mutation run over E-04 found no test of the factory branch's
// null handling: treating every member there as already tested for null changed no result.
namespace DwarfMapper.Generator.Tests
{
    public class ConstructorFactoryNullHandlingTests
    {
        private const string Source = """
                                      #nullable enable
                                      using DwarfMapper;
                                      namespace Demo;
                                      public class Order { public int Id { get; set; } public int? Count { get; set; } }
                                      public class OrderDto { public int Id { get; set; } public int Count { get; set; } public string Tag { get; set; } = ""; }
                                      [DwarfMapper]
                                      [GenerateMap<Order, OrderDto>]
                                      [MapConstructor<Order, OrderDto>(nameof(Create))]
                                      [MapIgnore<OrderDto>(nameof(OrderDto.Tag))]
                                      public partial class M
                                      {
                                          private static OrderDto Create(Order o) => new OrderDto { Tag = "made" };
                                      }
                                      public static class Probe
                                      {
                                          public static string Run(int? count)
                                          {
                                              try
                                              {
                                                  var d = new M().Map(new Order { Id = 7, Count = count });
                                                  return d.Id + ":" + d.Count + ":" + d.Tag;
                                              }
                                              catch (System.InvalidOperationException e)
                                              {
                                                  return "threw: " + e.Message;
                                              }
                                          }
                                      }
                                      """;

        [Theory]
        [InlineData(3, "7:3:made")]
        [InlineData(null, "threw: Source member 'Count' was null")]
        public void A_factory_built_target_keeps_the_null_handling_of_each_member(int? count, string expected)
        {
            var (diagnostics, generated, assembly, errors) = GeneratorTestHarness.RunAndEmit(Source);
            Assert.True(assembly is not null,
                "did not emit: " + string.Join(", ", diagnostics.Concat(errors).Select(e => e.Id + " " + e.GetMessage(CultureInfo.InvariantCulture))));
            Assert.Contains("var __dwarf_target = Create(", generated, StringComparison.Ordinal);
            var probe = assembly.GetType("Demo.Probe");
            Assert.NotNull(probe);
            var run = probe.GetMethod("Run");
            Assert.NotNull(run);
            Assert.Equal(expected, Assert.IsType<string>(run.Invoke(null, [count])));
        }
    }
}
