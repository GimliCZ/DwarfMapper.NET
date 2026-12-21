// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Xunit;

// Under OnCycle = SetNull the guard that cuts a cycle runs in the pairs BELOW an endpoint, against the context the
// endpoint creates, so that context carries the mode whatever the endpoint's own pair is. The SetNull post-pass set the
// flag only on a method whose own source and destination are reference types: a public method taking a struct, or
// returning one (the DWARF108 fallback), built its context without the stack, and a cycle in one of its members ran to
// the depth exception instead of being cut, with no diagnostic in the struct-source case. Span and async-stream
// endpoints had been taken out of the same rule one shape at a time (B33).
namespace DwarfMapper.Generator.Tests
{
    public class SetNullValueTypeEndpointTests
    {
        private const string CreateShape = """
                                           #nullable enable
                                           using DwarfMapper;
                                           namespace Demo;
                                           public class Node { public int V { get; set; } public Node? Next { get; set; } }
                                           public class NodeDto { public int V { get; set; } public NodeDto? Next { get; set; } }
                                           public SOURCE Wrap { public Node? Head { get; set; } }
                                           public TARGET WrapDto { public NodeDto? Head { get; set; } }
                                           [DwarfMapper(OnCycle = OnCycleStrategy.SetNull)]
                                           public partial class M
                                           {
                                               public partial WrapDto Map(Wrap w);
                                           }
                                           public static class Probe
                                           {
                                               public static string Run()
                                               {
                                                   var n = new Node { V = 1 };
                                                   n.Next = n;
                                                   try
                                                   {
                                                       var head = new M().Map(new Wrap { Head = n }).Head;
                                                       return head is null ? "no head" : head.Next is null ? "null" : "copy";
                                                   }
                                                   catch (DwarfMappingDepthException)
                                                   {
                                                       return "depth";
                                                   }
                                               }
                                           }
                                           """;

        private const string UpdateFromAStruct = """
                                                 #nullable enable
                                                 using DwarfMapper;
                                                 namespace Demo;
                                                 public class Node { public int V { get; set; } public Node? Next { get; set; } }
                                                 public class NodeDto { public int V { get; set; } public NodeDto? Next { get; set; } }
                                                 public struct Wrap { public Node? Head { get; set; } }
                                                 public class WrapDto { public NodeDto? Head { get; set; } }
                                                 [DwarfMapper(OnCycle = OnCycleStrategy.SetNull)]
                                                 public partial class M
                                                 {
                                                     public partial void Update(Wrap w, WrapDto d);
                                                 }
                                                 public static class Probe
                                                 {
                                                     public static string Run()
                                                     {
                                                         var n = new Node { V = 1 };
                                                         n.Next = n;
                                                         var d = new WrapDto();
                                                         try
                                                         {
                                                             new M().Update(new Wrap { Head = n }, d);
                                                             return d.Head is null ? "no head" : d.Head.Next is null ? "null" : "copy";
                                                         }
                                                         catch (DwarfMappingDepthException)
                                                         {
                                                             return "depth";
                                                         }
                                                     }
                                                 }
                                                 """;

        [Theory]
        [InlineData("struct", "class")]
        [InlineData("class", "struct")]
        [InlineData("struct", "struct")]
        [InlineData("class", "class")]
        public void A_cycle_below_an_endpoint_is_cut_whatever_the_endpoint_s_own_types(string source, string target)
        {
            Assert.Equal("null", RunProbe(Create(source, target)));
        }

        [Fact]
        public void An_update_from_a_struct_source_cuts_a_cycle_below_it()
        {
            Assert.Equal("null", RunProbe(UpdateFromAStruct));
        }

        [Fact]
        public void An_update_from_a_struct_source_creates_the_setNull_context_and_puts_no_struct_on_the_stack()
        {
            var (_, generated) = GeneratorTestHarness.Run(UpdateFromAStruct);
            var body = UpdateIntoContextModeTests.Body(generated, "Update(global::Demo.Wrap w");
            Assert.Contains("new global::DwarfMapper.DwarfRefContext(64, preserve: false, setNull: true);", body, StringComparison.Ordinal);
            // A struct has no identity to find again: entering it would only box it on every call.
            Assert.DoesNotContain("TryEnterNode(", body, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("class", "struct", true)]
        [InlineData("struct", "struct", false)]
        [InlineData("struct", "class", false)]
        [InlineData("class", "class", false)]
        public void DWARF108_reports_exactly_a_reference_source_with_a_value_type_destination(string source, string target, bool reported)
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(Create(source, target));
            Assert.Equal(reported, diagnostics.Any(d => d.Id == "DWARF108"));
        }

        private static string Create(string source, string target) =>
            CreateShape.Replace("SOURCE", source, StringComparison.Ordinal).Replace("TARGET", target, StringComparison.Ordinal);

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
