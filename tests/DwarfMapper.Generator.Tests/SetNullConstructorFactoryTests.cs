// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

// A [MapConstructor] factory owns construction in every mode. The ordinary path calls it and the Preserve path calls it
// before registering the target (R18-03); the OnCycle = SetNull path built `new T { … }` inside its on-stack guard and
// never called the factory - silently, with no diagnostic - so whatever the factory set (here a Tag the map itself
// ignores) was lost on every node of a recursive pair.
namespace DwarfMapper.Generator.Tests
{
    public class SetNullConstructorFactoryTests
    {
        private const string Source = """
                                      #nullable enable
                                      using DwarfMapper;
                                      namespace Demo;
                                      public class Node { public int V { get; set; } public Node? Next { get; set; } }
                                      public class NodeDto { public int V { get; set; } public NodeDto? Next { get; set; } public string Tag { get; set; } = ""; }
                                      MODE
                                      [GenerateMap<Node, NodeDto>]
                                      [MapConstructor<Node, NodeDto>(nameof(Create))]
                                      [MapIgnore<NodeDto>(nameof(NodeDto.Tag))]
                                      public partial class M
                                      {
                                          private static NodeDto Create(Node n) => new NodeDto { Tag = "made" + n.V };
                                      }
                                      public static class Probe
                                      {
                                          public static string Chain()
                                          {
                                              var d = new M().Map(new Node { V = 1, Next = new Node { V = 2 } });
                                              return d.Tag + "/" + (d.Next is null ? "null" : d.Next.Tag + ":" + d.Next.V);
                                          }

                                          public static string Cycle()
                                          {
                                              var a = new Node { V = 1 };
                                              var b = new Node { V = 2, Next = a };
                                              a.Next = b;
                                              var d = new M().Map(a);
                                              return d.Tag + "/" + (d.Next is null ? "null" : d.Next.Tag + "/" + (d.Next.Next is null ? "null" : "copy"));
                                          }
                                      }
                                      """;

        private const string SetNull = "[DwarfMapper(OnCycle = OnCycleStrategy.SetNull)]";

        // What a factory-built node assigns after construction: a When guard, the null skip and an unflatten target are
        // statements after the plain members, as on the Preserve path. A member whose guard says no keeps what the factory
        // set (Points -1, Label "factory"), and the unflatten target gets its intermediate first. The default mode is
        // not a row: a factory beside an unflatten target creates no intermediate there (E-04, a separate finding).
        private const string Deferred = """
                                        #nullable enable
                                        using DwarfMapper;
                                        namespace Demo;
                                        public class Node { public int V { get; set; } public Node? Next { get; set; } public string? Label { get; set; } public int Points { get; set; } public string City { get; set; } = ""; }
                                        public class AddressDto { public string City { get; set; } = ""; }
                                        public class NodeDto { public int V { get; set; } public NodeDto? Next { get; set; } public string? Label { get; set; } public int Points { get; set; } public AddressDto? Address { get; set; } }
                                        MODE
                                        [GenerateMap<Node, NodeDto>]
                                        [MapConstructor<Node, NodeDto>(nameof(Create))]
                                        [MapNullSkip<Node, NodeDto>]
                                        [MapProperty<Node, NodeDto>(nameof(Node.Points), nameof(NodeDto.Points), When = nameof(Scored))]
                                        [MapProperty<Node, NodeDto>(nameof(Node.City), "Address.City")]
                                        public partial class M
                                        {
                                            private static NodeDto Create(Node n) => new NodeDto { Label = "factory", Points = -1 };
                                            private static bool Scored(Node n) => n.V > 1;
                                        }
                                        public static class Probe
                                        {
                                            public static string Run()
                                            {
                                                var a = new Node { V = 1, Points = 10, City = "x" };
                                                var b = new Node { V = 2, Label = "own", Points = 20, City = "y", Next = a };
                                                a.Next = b;
                                                var d = new M().Map(a);
                                                return Show(d) + "/" + (d.Next is null ? "null" : Show(d.Next) + "/" + (d.Next.Next is null ? "null" : ReferenceEquals(d.Next.Next, d) ? "root" : "copy"));
                                            }

                                            private static string Show(NodeDto n) => n.V + ":" + n.Label + ":" + n.Points + ":" + (n.Address is null ? "none" : n.Address.City);
                                        }
                                        """;

        [Theory]
        [InlineData("[DwarfMapper]")]
        [InlineData("[DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]")]
        [InlineData(SetNull)]
        public void The_factory_constructs_every_node_of_a_recursive_pair_in_every_mode(string mode)
        {
            Assert.Equal("made1/made2:2", Run(Source.Replace("MODE", mode, StringComparison.Ordinal), "Chain"));
        }

        [Fact]
        public void Under_SetNull_the_factory_constructs_both_nodes_of_a_cycle_and_the_back_edge_is_cut()
        {
            Assert.Equal("made1/made2/null", Run(Source.Replace("MODE", SetNull, StringComparison.Ordinal), "Cycle"));
        }

        [Theory]
        [InlineData(SetNull, "1:factory:-1:x/2:own:20:y/null")]
        [InlineData("[DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]", "1:factory:-1:x/2:own:20:y/root")]
        public void A_factory_built_node_keeps_its_guarded_members_and_creates_its_unflatten_intermediate(string mode, string expected)
        {
            Assert.Equal(expected, Run(Deferred.Replace("MODE", mode, StringComparison.Ordinal), "Run"));
        }

        [Fact]
        public void Under_SetNull_the_guarded_body_calls_the_factory()
        {
            var (diagnostics, generated) = GeneratorTestHarness.Run(Source.Replace("MODE", SetNull, StringComparison.Ordinal));
            Assert.DoesNotContain(diagnostics, d => d.Id.StartsWith("DWARF", StringComparison.Ordinal) && d.Severity >= DiagnosticSeverity.Warning);
            Assert.Contains("TryEnterNode(", generated, StringComparison.Ordinal);
            Assert.Contains("var __dwarf_target = Create(", generated, StringComparison.Ordinal);
            Assert.DoesNotContain("new global::Demo.NodeDto", generated, StringComparison.Ordinal);
        }

        private static string Run(string source, string method)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.True(assembly is not null,
                "did not emit: " + string.Join(", ", diagnostics.Concat(errors).Select(e => e.Id + " " + e.GetMessage(CultureInfo.InvariantCulture))));
            var probe = assembly.GetType("Demo.Probe");
            Assert.NotNull(probe);
            var run = probe.GetMethod(method);
            Assert.NotNull(run);
            return Assert.IsType<string>(run.Invoke(null, null));
        }
    }
}
