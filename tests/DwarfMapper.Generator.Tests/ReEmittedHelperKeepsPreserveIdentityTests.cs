// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Xunit;

// Under Preserve a helper over a MUTABLE collection or dictionary publishes what it builds into the reference context
// before filling it, so a collection two members share is mapped once and shared again. A helper whose element comes to
// take the depth context only once the recursion phases have run is re-emitted in place - and that re-emission dropped
// the registration: the shared list came out as two lists, with no diagnostic.
//
// Under Preserve nearly every element that can take the context later is routed through its depth companion from the
// start, so nothing is re-emitted. A [FlattenGraph] method over a STRUCT is not - the companion route is for reference
// types - and a struct that holds a collection of itself puts that method on a cycle.
namespace DwarfMapper.Generator.Tests
{
    public class ReEmittedHelperKeepsPreserveIdentityTests
    {
        private static string Source(string shape, bool cyclic)
        {
            var (source, target, empty, shared, count, first) = shape switch
            {
                "list" => ("List<G>", "List<GDto>", "new()", "new List<G> { inner }", "dto.A.Count", "dto.A[0]"),
                "array" => ("G[]", "GDto[]", "System.Array.Empty<G>()", "new[] { inner }", "dto.A.Length", "dto.A[0]"),
                "dictionary" => ("Dictionary<string, G>", "Dictionary<string, GDto>", "new()", "new Dictionary<string, G> { [\"k\"] = inner }", "dto.A.Count", "dto.A[\"k\"]"),
                "immutable list" => ("ImmutableList<G>", "ImmutableList<GDto>", "ImmutableList<G>.Empty", "ImmutableList.Create(inner)", "dto.A.Count", "dto.A[0]"),
                _ => throw new ArgumentOutOfRangeException(nameof(shape), shape, null)
            };
            var targetEmpty = empty.Replace("<G>", "<GDto>", StringComparison.Ordinal);
            // The cycle: a G holds a collection of G, so the flatten method calls itself through the collection's helper.
            var subs = cyclic ? "public " + source + "? Subs { get; set; }" : "";
            var subsDto = cyclic ? "public " + target + "? Subs { get; set; }" : "";
            return $$"""
                     #nullable enable
                     using System.Collections.Generic;
                     using System.Collections.Immutable;
                     using DwarfMapper;
                     namespace Demo;
                     public class Node { public int Id { get; set; } public Node? Next { get; set; } }
                     public class NodeDto { public int Id { get; set; } public int? NextId { get; set; } }
                     public struct G { public Node? Entry { get; set; } {{subs}} }
                     public struct GDto { public List<NodeDto> Nodes { get; set; } {{subsDto}} }
                     public class Holder { public {{source}} A { get; set; } = {{empty}}; public {{source}} B { get; set; } = {{empty}}; }
                     public class HolderDto { public {{target}} A { get; set; } = {{targetEmpty}}; public {{target}} B { get; set; } = {{targetEmpty}}; }
                     [DwarfMapper(MaxDepth = 8, ReferenceHandling = ReferenceHandlingStrategy.Preserve)]
                     public partial class M
                     {
                         [FlattenGraph(nameof(G.Entry), nameof(GDto.Nodes))]
                         public partial GDto MapG(G g);
                         public partial HolderDto Map(Holder h);
                     }
                     public static class Probe
                     {
                         public static string Run()
                         {
                             var inner = new G { Entry = new Node { Id = 2 } };
                             var shared = {{shared}};
                             var dto = new M().Map(new Holder { A = shared, B = shared });
                             return (ReferenceEquals(dto.A, dto.B) ? "shared" : "split") + ":" + {{count}} + ":" + {{first}}.Nodes.Count;
                         }
                     }
                     """;
        }

        public static TheoryData<string> MutableShapes() => new()
        {
            "list",
            "array",
            "dictionary"
        };

        [Theory]
        [MemberData(nameof(MutableShapes))]
        public void Under_Preserve_a_collection_two_members_share_stays_shared_when_its_helper_is_re_emitted(string shape)
        {
            var source = Source(shape, true);

            // The cycle is what re-emits the helper: through the flatten method's depth companion.
            Assert.Contains("__DwarfMap_Depth_MapG(", GeneratorTestHarness.Run(source).GeneratedSource, StringComparison.Ordinal);
            Assert.Equal("shared:1:1", RunProbe(source));
        }

        // The control: without the cycle nothing is re-emitted, and the collection was always shared.
        [Theory]
        [MemberData(nameof(MutableShapes))]
        public void Under_Preserve_a_collection_two_members_share_stays_shared_without_the_cycle(string shape)
        {
            Assert.Equal("shared:1:1", RunProbe(Source(shape, false)));
        }

        // An immutable collection is not registered in either form; the re-emission changes nothing there either.
        [Fact]
        public void Under_Preserve_an_immutable_collection_maps_the_same_with_and_without_the_cycle()
        {
            Assert.Equal(RunProbe(Source("immutable list", false)), RunProbe(Source("immutable list", true)));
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
