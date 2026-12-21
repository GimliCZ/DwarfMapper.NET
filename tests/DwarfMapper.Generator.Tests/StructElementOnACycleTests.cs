// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Xunit;

// A STRUCT element of a list or a dictionary whose member leads back to the owner. Under Preserve a declared map of a
// reference-type element is called through its depth companion from the start; a struct gets no companion up front
// (identity is a property of references), so its helper takes the context only once the recursion phases find the
// struct map on the cycle - synthesized or declared. Every mode has to bound the cycle all the same: the depth bound
// without reference handling, the back-edge cut to null under SetNull, the root itself under Preserve.
//
// Every probe is bounded twice over: MaxDepth = 8, and a source getter that throws a Tripwire after 200 reads.
namespace DwarfMapper.Generator.Tests
{
    public class StructElementOnACycleTests
    {
        private static (string Source, string Target, string Add, string Back) Edge(string edge)
        {
            return edge switch
            {
                "list" => ("List<Slot>", "List<SlotDto>", "n.Slots.Add(new Slot { Target = n })", "dto.Slots[0].Target"),
                "value" => ("Dictionary<string, Slot>", "Dictionary<string, SlotDto>", "n.Slots[\"k\"] = new Slot { Target = n }", "dto.Slots[\"k\"].Target"),
                "nullable list" => ("List<Slot?>", "List<SlotDto?>", "n.Slots.Add(new Slot { Target = n })", "dto.Slots[0]?.Target"),
                "nullable value" => ("Dictionary<string, Slot?>", "Dictionary<string, SlotDto?>", "n.Slots[\"k\"] = new Slot { Target = n }", "dto.Slots[\"k\"]?.Target"),
                _ => throw new ArgumentOutOfRangeException(nameof(edge), edge, null)
            };
        }

        private static string Source(string mode, string edge, bool declared)
        {
            var (source, target, add, back) = Edge(edge);
            var slotMap = declared ? "public partial SlotDto MapSlot(Slot s);" : "";
            return $$"""
                     #nullable enable
                     using System.Collections.Generic;
                     using DwarfMapper;
                     namespace Demo;
                     public sealed class Tripwire : System.Exception { }
                     public struct Slot { public Node? Target { get; set; } }
                     public struct SlotDto { public NodeDto? Target { get; set; } }
                     public class Node
                     {
                         private {{source}} _slots = new();
                         public int Id { get; set; }
                         public {{source}} Slots { get { if (++Probe.Reads > 200) throw new Tripwire(); return _slots; } set { _slots = value; } }
                     }
                     public class NodeDto { public int Id { get; set; } public {{target}} Slots { get; set; } = new(); }
                     [DwarfMapper(MaxDepth = 8{{mode}})]
                     public partial class M
                     {
                         public partial NodeDto Map(Node n);
                         {{slotMap}}
                     }
                     public static class Probe
                     {
                         public static int Reads;
                         public static string Run()
                         {
                             var n = new Node { Id = 1 };
                             {{add}};
                             Reads = 0;
                             try
                             {
                                 var dto = new M().Map(n);
                                 var b = {{back}};
                                 return b is null ? "null" : ReferenceEquals(b, dto) ? "root" : "copy";
                             }
                             catch (DwarfMappingDepthException) { return "depth"; }
                             catch (Tripwire) { return "tripped"; }
                         }
                     }
                     """;
        }

        public static TheoryData<string, string, bool, string> Cases()
        {
            var data = new TheoryData<string, string, bool, string>();
            foreach (var (mode, expected) in new[]
                     {
                         ("", "depth"),
                         (", OnCycle = OnCycleStrategy.SetNull", "null"),
                         (", ReferenceHandling = ReferenceHandlingStrategy.Preserve", "root")
                     })
            foreach (var edge in new[] { "list", "value", "nullable list", "nullable value" })
            foreach (var declared in new[] { false, true })
                data.Add(mode, edge, declared, expected);
            return data;
        }

        [Theory]
        [MemberData(nameof(Cases))]
        public void A_struct_element_whose_member_leads_back_to_the_owner_meets_the_mode_s_bound(string mode, string edge, bool declared, string expected)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(Source(mode, edge, declared));
            Assert.True(assembly is not null,
                "did not emit: " + string.Join(", ", diagnostics.Concat(errors).Select(e => e.Id + " " + e.GetMessage(CultureInfo.InvariantCulture))));
            var probe = assembly.GetType("Demo.Probe");
            Assert.NotNull(probe);
            var run = probe.GetMethod("Run");
            Assert.NotNull(run);
            Assert.Equal(expected, Assert.IsType<string>(run.Invoke(null, null)));
        }
    }
}
