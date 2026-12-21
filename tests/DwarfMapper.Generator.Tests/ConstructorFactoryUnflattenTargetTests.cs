// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Xunit;

// An unflatten target ("Address.City") writes through an intermediate the destination may not have yet, so the emitter
// creates it first: `if (t.Address is null) t.Address = new AddressDto();`. A [MapConstructor] factory hands back an
// instance whose intermediate is whatever the factory left there. The Preserve and SetNull bodies send the unflatten
// member through the deferred assignments that create it; the factory branch of the default body wrote
// `__dwarf_target.Address.City = ...;` straight after the factory call, and a legal mapper threw NullReferenceException
// when the factory left Address null (round 37, E-04). A pair on no cycle takes that branch in every mode. An
// intermediate the factory did create is kept, with whatever else the factory put in it.
namespace DwarfMapper.Generator.Tests
{
    public class ConstructorFactoryUnflattenTargetTests
    {
        private const string Source = """
                                      #nullable enable
                                      using DwarfMapper;
                                      namespace Demo;
                                      public class Order { public int Id { get; set; } public string City { get; set; } = ""; }
                                      public class AddressDto { public string City { get; set; } = ""; public string Zip { get; set; } = ""; }
                                      public class OrderDto { public int Id { get; set; } public string Tag { get; set; } = ""; public AddressDto? Address { get; set; } }
                                      MODE
                                      [GenerateMap<Order, OrderDto>]
                                      [MapConstructor<Order, OrderDto>(nameof(Create))]
                                      [MapIgnore<OrderDto>(nameof(OrderDto.Tag))]
                                      [MapProperty<Order, OrderDto>(nameof(Order.City), "Address.City")]
                                      public partial class M
                                      {
                                          private static OrderDto Create(Order o) => new OrderDto { Tag = "made", Address = FACTORY_ADDRESS };
                                      }
                                      public static class Probe
                                      {
                                          public static string Run()
                                          {
                                              var d = new M().Map(new Order { Id = 7, City = "Brno" });
                                              return d.Id + ":" + d.Tag + ":" + (d.Address is null ? "none" : d.Address.City + ":" + d.Address.Zip);
                                          }
                                      }
                                      """;

        public static TheoryData<string, string, string> EveryModeAndFactory()
        {
            var rows = new TheoryData<string, string, string>();
            foreach (var mode in new[]
                     {
                         "[DwarfMapper]",
                         "[DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]",
                         "[DwarfMapper(OnCycle = OnCycleStrategy.SetNull)]"
                     })
            {
                rows.Add(mode, "null", "7:made:Brno:");
                rows.Add(mode, "new AddressDto { Zip = \"60200\" }", "7:made:Brno:60200");
            }

            return rows;
        }

        [Theory]
        [MemberData(nameof(EveryModeAndFactory))]
        public void The_factory_built_target_gets_its_unflatten_intermediate_before_the_leaf_is_written(string mode, string factoryAddress, string expected)
        {
            var source = Source.Replace("MODE", mode, StringComparison.Ordinal)
                .Replace("FACTORY_ADDRESS", factoryAddress, StringComparison.Ordinal);
            var (diagnostics, generated, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.True(assembly is not null,
                "did not emit: " + string.Join(", ", diagnostics.Concat(errors).Select(e => e.Id + " " + e.GetMessage(CultureInfo.InvariantCulture))));
            Assert.Contains("var __dwarf_target = Create(", generated, StringComparison.Ordinal);
            var probe = assembly.GetType("Demo.Probe");
            Assert.NotNull(probe);
            var run = probe.GetMethod("Run");
            Assert.NotNull(run);
            Assert.Equal(expected, Assert.IsType<string>(run.Invoke(null, null)));
        }
    }
}
