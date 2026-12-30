// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Xunit;

// A declared STRUCT map reached through a Nullable<T> member, on a cycle: `Node.Location` is a `Point?` and
// `Point.Owner` leads back to the Node. The three nullable arms of resolution (both sides nullable, a nullable source
// unwrapped, a value lifted into a nullable destination) adopt the inner converter, the declared `Map(Point)`. They
// dropped the overload it was adopted for, so when the name is overloaded (`Map(Node)` beside `Map(Point)`) the call
// had no exact key: the recursion tables did not see it as a call to `Map(Point)`, the call stayed on the public
// method, and each turn round the cycle began a fresh context. The cycle was never cut, in every mode. With two names
// of its own each map has its key, and the same graph met the bound.
//
// Every probe is bounded twice over: MaxDepth = 8, and a source getter that throws a Tripwire after 200 reads - so a
// missing bound is a failed assertion, never a lost test host.
namespace DwarfMapper.Generator.Tests
{
    public class DeclaredStructMapBehindANullableMemberTests
    {
        private const string None = "";
        private const string SetNull = ", OnCycle = OnCycleStrategy.SetNull";
        private const string Preserve = ", ReferenceHandling = ReferenceHandlingStrategy.Preserve";

        private static string Source(string mode, string arm, bool overloaded)
        {
            var (src, tgt) = arm switch
            {
                "both nullable" => ("Point?", "PointDto?"),
                "unwrapped" => ("Point?", "PointDto"),
                "lifted" => ("Point", "PointDto?"),
                _ => throw new ArgumentOutOfRangeException(nameof(arm), arm, null)
            };
            var (mapNode, mapPoint) = overloaded ? ("Map", "Map") : ("MapNode", "MapPoint");
            var owner = tgt.EndsWith('?') ? "dto.Location?.Owner" : "dto.Location.Owner";
            return $$"""
                     #nullable enable
                     using DwarfMapper;
                     namespace Demo;
                     public sealed class Tripwire : System.Exception { }
                     public struct Point { public int X { get; set; } public Node? Owner { get; set; } }
                     public struct PointDto { public int X { get; set; } public NodeDto? Owner { get; set; } }
                     public class Node
                     {
                         private {{src}} _location;
                         public int Id { get; set; }
                         public {{src}} Location { get { if (++Probe.Reads > 200) throw new Tripwire(); return _location; } set { _location = value; } }
                     }
                     public class NodeDto { public int Id { get; set; } public {{tgt}} Location { get; set; } }
                     [DwarfMapper(MaxDepth = 8{{mode}})]
                     public partial class M
                     {
                         public partial NodeDto {{mapNode}}(Node n);
                         public partial PointDto {{mapPoint}}(Point p);
                     }
                     public static class Probe
                     {
                         public static int Reads;

                         // A point whose owner is the node that holds it.
                         public static string Run()
                         {
                             var n = new Node { Id = 1 };
                             n.Location = new Point { X = 2, Owner = n };
                             Reads = 0;
                             try
                             {
                                 var dto = new M().{{mapNode}}(n);
                                 var owner = {{owner}};
                                 return owner is null ? "null" : ReferenceEquals(owner, dto) ? "root" : "copy";
                             }
                             catch (DwarfMappingDepthException)
                             {
                                 return "depth";
                             }
                             catch (Tripwire)
                             {
                                 return "tripped";
                             }
                         }
                     }
                     """;
        }

        public static TheoryData<string, bool> Arms()
        {
            var data = new TheoryData<string, bool>();
            foreach (var arm in new[] { "both nullable", "unwrapped", "lifted" })
                foreach (var overloaded in new[] { true, false })
                    data.Add(arm, overloaded);
            return data;
        }

        [Theory]
        [MemberData(nameof(Arms))]
        public void In_the_default_mode_the_cycle_meets_the_depth_bound(string arm, bool overloaded)
        {
            Assert.Equal("depth", RunProbe(Source(None, arm, overloaded)));
        }

        [Theory]
        [MemberData(nameof(Arms))]
        public void Under_SetNull_the_back_reference_is_cut(string arm, bool overloaded)
        {
            Assert.Equal("null", RunProbe(Source(SetNull, arm, overloaded)));
        }

        [Theory]
        [MemberData(nameof(Arms))]
        public void Under_Preserve_the_back_reference_is_the_root(string arm, bool overloaded)
        {
            Assert.Equal("root", RunProbe(Source(Preserve, arm, overloaded)));
        }

        /// <summary>What an optional holds is a value and no object of the graph, so the map declared for it is called, and no other is written.</summary>
        [Theory]
        [InlineData(None)]
        [InlineData(SetNull)]
        [InlineData(Preserve)]
        public void The_declared_map_is_the_one_an_optional_is_mapped_by(string mode)
        {
            var (_, generated) = GeneratorTestHarness.Run(Source(mode, "both nullable", overloaded: false));
            Assert.Contains("MapPoint(", generated, StringComparison.Ordinal);
            Assert.DoesNotMatch("__DwarfMap_Obj_\\w*Point", generated);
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
