// SPDX-License-Identifier: GPL-2.0-only

using System;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     What the parameter of a map is called (round 37, E-09). A map that is reached from itself has a private companion that
    ///     takes the mapping's context and the depth after the source, as <c>ctx</c> and <c>depth</c>, and it had the source under
    ///     the author's name: a map with a parameter named <c>ctx</c>, usual for the context of something, did not compile.
    /// </summary>
    public class RecursiveMapParameterNameTests
    {
        private const string Chain = """
                                     public class Node { public int V { get; set; } public Node? Next { get; set; } }
                                     public class NodeDto { public int V { get; set; } public NodeDto? Next { get; set; } }
                                     """;

        [Theory]
        [InlineData("ctx")]
        [InlineData("depth")]
        [InlineData("src")]
        [InlineData("@class")]
        public void A_map_that_leads_back_to_itself_takes_its_source_by_any_name(string name)
        {
            string[] settings = ["", "(OnCycle = OnCycleStrategy.SetNull)", "(ReferenceHandling = ReferenceHandlingStrategy.Preserve)"];
            foreach (var setting in settings)
            {
                var code = $$"""
                             #nullable enable
                             using DwarfMapper; namespace Demo;
                             {{Chain}}
                             [DwarfMapper{{setting}}] public partial class M { public partial NodeDto Map(Node {{name}}); }
                             public static class Probe
                             {
                                 public static string Run()
                                 {
                                     var r = new M().Map(new Node { V = 1, Next = new Node { V = 2, Next = new Node { V = 3 } } });
                                     return "" + r.V + r.Next!.V + r.Next.Next!.V + (r.Next.Next.Next is null);
                                 }
                             }
                             """;

                Assert.Equal("123True", GeneratorTestHarness.RunProbe(code));
                Assert.Contains($"public partial global::Demo.NodeDto Map(global::Demo.Node {name})", GeneratorTestHarness.RunAll(code).GeneratedSource, StringComparison.Ordinal);
            }
        }

        [Theory]
        [InlineData("ctx", "depth")]
        [InlineData("depth", "ctx")]
        public void So_do_maps_that_lead_back_through_each_other_a_list_and_a_dispatch(string first, string second)
        {
            var code = $$"""
                         using DwarfMapper; using System.Collections.Generic; namespace Demo;
                         public abstract class Part { public int V { get; set; } }
                         public class Leaf : Part { }
                         public class Group : Part { public List<Part> Parts { get; set; } = new(); }
                         public abstract class PartDto { public int V { get; set; } }
                         public class LeafDto : PartDto { }
                         public class GroupDto : PartDto { public List<PartDto> Parts { get; set; } = new(); }
                         [DwarfMapper] public partial class M
                         {
                             [MapDerivedType<Leaf, LeafDto>] [MapDerivedType<Group, GroupDto>] public partial PartDto Map(Part {{first}});
                             public partial GroupDto Map(Group {{second}});
                         }
                         public static class Probe
                         {
                             public static string Run()
                             {
                                 var inner = new Group { V = 2, Parts = { new Leaf { V = 3 } } };
                                 var r = (GroupDto)new M().Map((Part)new Group { V = 1, Parts = { inner } });
                                 return "" + r.V + r.Parts[0].V + ((GroupDto)r.Parts[0]).Parts[0].V;
                             }
                         }
                         """;

            Assert.Equal("123", GeneratorTestHarness.RunProbe(code));
        }
    }
}
