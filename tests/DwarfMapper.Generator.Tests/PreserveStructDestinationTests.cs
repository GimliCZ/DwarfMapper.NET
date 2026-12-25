// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Linq;
using System.Reflection;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     Round 37 E-10: under <c>ReferenceHandling = Preserve</c> a map keeps the object it builds for a source, so that
    ///     a second reference to the source gets it. A class is kept before it is filled, which is what closes a cycle. A
    ///     struct is kept as a boxed COPY: kept before it was filled, every later reference got the empty value, with no
    ///     diagnostic. A struct is kept once it is complete.
    /// </summary>
    public class PreserveStructDestinationTests
    {
        private const string Head = """
                                    #nullable enable
                                    using System;
                                    using System.Collections.Generic;
                                    using System.Collections.Immutable;
                                    using System.Linq;
                                    using DwarfMapper;
                                    namespace Demo;
                                    public class City { public string Name { get; set; } = "c"; }
                                    public class Body { public int X { get; set; } public int Y { get; set; } public string? Note { get; set; } public string CityName { get; set; } = "c"; }

                                    """;

        private const string Shared = """

                                      public class S { public Body A { get; set; } = null!; public Body B { get; set; } = null!; public List<Body> I { get; set; } = new(); public Body[] R { get; set; } = []; public Dictionary<string, Body> M { get; set; } = new(); }
                                      public class D { public Dto A { get; set; } public Dto B { get; set; } public List<Dto> I { get; set; } = new(); public Dto[] R { get; set; } = []; public Dictionary<string, Dto> M { get; set; } = new(); }
                                      public static class Probe
                                      {
                                          public static string Run()
                                          {
                                              var b = new Body { X = 5, Y = 6, Note = "n", CityName = "p" };
                                              var d = new M().Map(new S { A = b, B = b, I = { b, b }, R = [b, b], M = { ["k"] = b } });
                                              return string.Join(" ", new[] { d.A, d.B, d.I[0], d.I[1], d.R[0], d.R[1], d.M["k"] }.Select(Show));
                                          }

                                          private static string Show(Dto d) => $"{d.X}{d.Y}{d.Extra()}";
                                      }
                                      """;

        /// <summary>One source object in seven places, for every way a struct is filled after it was built.</summary>
        [Theory]
        [InlineData("settable members", "", "public struct Dto { public int X { get; set; } public int Y { get; set; } public readonly string Extra() => \"\"; }", "", "56")]
        [InlineData("fields", "", "public struct Dto { public int X; public int Y; public readonly string Extra() => \"\"; }", "", "56")]
        [InlineData("a constructor and a settable member", "", "public record struct Dto(int X) { public int Y { get; set; } public readonly string Extra() => \"\"; }", "", "56")]
        [InlineData("a factory and settable members", "[GenerateMap<Body, Dto>] [MapConstructor<Body, Dto>(nameof(Make))] ", "public struct Dto { public int X { get; set; } public int Y { get; set; } public readonly string Extra() => \"\"; }", "private static Dto Make(Body b) => new();", "56")]
        [InlineData("a member skipped when its source is null", "[MapNullSkip<Body, Dto>] ", "public struct Dto { public int X { get; set; } public int Y { get; set; } public string? Note { get; set; } public readonly string Extra() => Note ?? \"-\"; }", "", "56n")]
        [InlineData("positional, complete when built", "", "public readonly record struct Dto(int X, int Y) { public string Extra() => \"\"; }", "", "56")]
        [InlineData("init-only, complete when built", "", "public struct Dto { public int X { get; init; } public required int Y { get; init; } public readonly string Extra() => \"\"; }", "", "56")]
        [InlineData("a class", "", "public class Dto { public int X { get; set; } public int Y { get; set; } public string Extra() => \"\"; }", "", "56")]
        public void Every_reference_to_one_source_gets_the_filled_value(string shape, string attributes, string dto, string method, string expected)
        {
            ArgumentNullException.ThrowIfNull(dto);
            var members = dto.Contains("public class Dto", StringComparison.Ordinal)
                ? Shared.Replace("public Dto A { get; set; }", "public Dto A { get; set; } = null!;", StringComparison.Ordinal)
                        .Replace("public Dto B { get; set; }", "public Dto B { get; set; } = null!;", StringComparison.Ordinal)
                : Shared;

            var result = Run(Head + dto + "\n" + attributes +
                             "[DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)] public partial class M { public partial D Map(S s); " + method + " }" + members);

            Assert.Equal(shape + ": " + string.Join(" ", Enumerable.Repeat(expected, 7)), shape + ": " + result);
        }

        /// <summary>
        ///     The members a struct gets after its object initializer, on the map of the pair itself: a conditional member and
        ///     one written through an intermediate object. The declared pair is reached again from its own cycle.
        /// </summary>
        [Fact]
        public void The_members_assigned_last_are_kept_too()
        {
            var result = Run(Head + """
                                    public class Node { public int V { get; set; } public string CityName { get; set; } = "p"; public List<Node> Kids { get; set; } = new(); }
                                    public struct NodeDto { public int V { get; set; } public City Home { get; set; } public List<NodeDto> Kids { get; set; } }
                                    [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]
                                    public partial class M
                                    {
                                        [MapProperty("V", "V", When = nameof(Always))]
                                        [MapProperty("CityName", "Home.Name")]
                                        public partial NodeDto Map(Node s);
                                        private static bool Always(Node s) => true;
                                    }
                                    public static class Probe
                                    {
                                        public static string Run()
                                        {
                                            var leaf = new Node { V = 7 };
                                            var d = new M().Map(new Node { V = 1, Kids = { leaf, leaf } });
                                            return $"{d.V}{d.Home.Name} {d.Kids[0].V}{d.Kids[0].Home.Name} {d.Kids[1].V}{d.Kids[1].Home?.Name}";
                                        }
                                    }
                                    """);

            Assert.Equal("1p 7p 7p", result);
        }

        /// <summary>
        ///     A struct cannot be its own ancestor, so a cycle of the source closes at the object on the way: a list, an array
        ///     or a dictionary is kept before it is filled, and a class before its members. The struct inside it is complete.
        /// </summary>
        [Theory]
        [InlineData("List<Node> Kids { get; set; } = new();", "List<NodeDto> Kids { get; set; }", "a.Kids.Add(a);", "d.Kids[0]")]
        [InlineData("Node[] Kids { get; set; } = new Node[1];", "NodeDto[] Kids { get; set; }", "a.Kids[0] = a;", "d.Kids[0]")]
        [InlineData("Dictionary<string, Node> Kids { get; set; } = new();", "Dictionary<string, NodeDto> Kids { get; set; }", "a.Kids[\"k\"] = a;", "d.Kids[\"k\"]")]
        [InlineData("Box Kids { get; set; } = new(); } public class Box { public Node? N { get; set; }", "BoxDto Kids { get; set; } } public class BoxDto { public NodeDto N { get; set; }", "a.Kids.N = a;", "d.Kids.N")]
        public void A_cycle_closes_at_the_collection_or_class_that_holds_the_struct(string source, string target, string link, string inner)
        {
            var result = Run(Cycle(source, target, link, $"var i = {inner}; return $\"{{d.V}} {{i.V}} {{ReferenceEquals(d.Kids, i.Kids)}}\";"));

            Assert.Equal("7 7 True", result);
        }

        /// <summary>An immutable collection exists only once it is filled, so nothing on such a cycle can be kept: the depth bound ends it.</summary>
        [Theory]
        [InlineData("ImmutableArray<NodeDto> Kids { get; set; }")]
        [InlineData("ImmutableList<NodeDto> Kids { get; set; }")]
        public void A_cycle_of_values_alone_meets_the_depth_bound(string target)
        {
            var result = Run(Cycle("List<Node> Kids { get; set; } = new();", target, "a.Kids.Add(a);", "return $\"{d.V}\";"));

            Assert.Equal("threw DwarfMappingDepthException", result);
        }

        private static string Cycle(string source, string target, string link, string show) => Head + $$"""
            public class Node { public int V { get; set; } public {{source}} }
            public struct NodeDto { public int V { get; set; } public {{target}} }
            [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]
            public partial class M { public partial NodeDto Map(Node s); }
            public static class Probe
            {
                public static string Run()
                {
                    var a = new Node { V = 7 };
                    {{link}}
                    var d = new M().Map(a);
                    {{show}}
                }
            }
            """;

        private static string? Run(string source)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.True(assembly is not null, string.Join("\n", diagnostics.Concat(errors)));
            try
            {
                return assembly.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null)?.ToString();
            }
            catch (TargetInvocationException e) when (e.InnerException is { } inner)
            {
                return "threw " + inner.GetType().Name;
            }
        }
    }
}
