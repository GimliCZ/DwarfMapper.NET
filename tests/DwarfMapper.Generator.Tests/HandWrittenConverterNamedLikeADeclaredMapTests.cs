// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Xunit;

// A hand-written converter that shares its NAME with the declared partial map - `InnerDto Map(Inner i)` beside
// `partial BarDto Map(Bar b)` - is a converter of its own, adopted by type like any other. Resolution told the two apart
// by name alone:
//  * under Preserve and SetNull a declared map's edge goes to a synthesized object map instead (a public method cannot
//    take the shared context), and the hand-written converter was taken for the declared map: its edge was mapped member
//    by member, the user's code never ran, and nothing said so;
//  * whether a converter's parameter accepts null, and whether its result may be null, were read off any method of the
//    name: a converter written to accept null was never handed one (the call site tested for null and wrote null
//    itself), and DWARF070 or DWARF107 named a converter that has neither problem.
// Every edge that adopts a converter is covered: a member, a constructor argument, a list element, a dictionary value,
// a span element and an async-stream element. "Convert" is the control throughout: the same converter under a name of
// its own.
namespace DwarfMapper.Generator.Tests
{
    public class HandWrittenConverterNamedLikeADeclaredMapTests
    {
        private static readonly string[] Modes = ["", "OnCycle = OnCycleStrategy.SetNull", "ReferenceHandling = ReferenceHandlingStrategy.Preserve"];

        private static readonly string[] Edges = ["member", "constructor", "list", "value", "span", "stream", "flatten leaf", "hetero leaf"];

        // A graph flattened into a list has no cycle of the declared map's own to add.
        private static bool[] CyclicFor(string edge)
        {
            return edge.EndsWith(" leaf", StringComparison.Ordinal) ? [false] : [false, true];
        }

        /// <summary>
        ///     A mapper with the declared <c>Map</c> (<c>declaredQ</c> makes its result nullable) and the hand-written
        ///     <paramref name="converter" />, and an edge that converts <paramref name="srcElem" /> into
        ///     <paramref name="tgtElem" />. With <paramref name="value" /> it also gets a <c>Probe.Run()</c> that maps the
        ///     value along the edge and reports what arrived.
        /// </summary>
        private static string Source(string mode, string edge, string declaredQ, string converter, string srcElem, string tgtElem, string? value, bool cyclic)
        {
            var next = cyclic ? " public Bar? Next { get; set; }" : "";
            var nextDto = cyclic ? " public BarDto? Next { get; set; }" : "";

            string Bars(string bar, string barDto)
            {
                return "public class Bar { " + bar + next + " }\npublic class BarDto { " + barDto + nextDto + " }";
            }

            var mapBar = "public partial BarDto" + declaredQ + " Map(Bar b);";
            // The types, the declared methods, and the probe's read of the result.
            var (types, declared, read) = edge switch
            {
                "member" => (Bars($"public {srcElem} In {{ get; set; }} = default!;", $"public {tgtElem} In {{ get; set; }} = default!;"), mapBar,
                    $"new M().Map(new Bar {{ In = {value} }}).In"),
                "constructor" => (Bars($"public {srcElem} In {{ get; set; }} = default!;", $"public BarDto({tgtElem} @in) {{ In = @in; }} public {tgtElem} In {{ get; }}"), mapBar,
                    $"new M().Map(new Bar {{ In = {value} }}).In"),
                "list" => (Bars($"public List<{srcElem}> In {{ get; set; }} = default!;", $"public List<{tgtElem}> In {{ get; set; }} = default!;"), mapBar,
                    $"new M().Map(new Bar {{ In = new() {{ {value} }} }}).In[0]"),
                "value" => (Bars($"public Dictionary<string, {srcElem}> In {{ get; set; }} = default!;", $"public Dictionary<string, {tgtElem}> In {{ get; set; }} = default!;"), mapBar,
                    $"new M().Map(new Bar {{ In = new() {{ [\"k\"] = {value} }} }}).In[\"k\"]"),
                "span" => (Bars("public int N { get; set; }", "public int N { get; set; }"), mapBar + $"\npublic partial void Copy(ReadOnlySpan<{srcElem}> src, Span<{tgtElem}> dst);",
                    $"Copied(new {srcElem}[] {{ {value} }})"),
                "stream" => (Bars("public int N { get; set; }", "public int N { get; set; }"), mapBar + $"\npublic partial IAsyncEnumerable<{tgtElem}> Stream(IAsyncEnumerable<{srcElem}> s);",
                    "new M().Stream(One()).ToBlockingEnumerable().First()"),
                "flatten leaf" => ($$"""
                                     public class Node { public {{srcElem}} In { get; set; } = default!; public Node? Next { get; set; } }
                                     public class NodeDto { public {{tgtElem}} In { get; set; } = default!; public NodeDto? Next { get; set; } }
                                     public class Root { public Node? Entry { get; set; } }
                                     public class RootDto { public List<NodeDto> Nodes { get; set; } = new(); }
                                     """,
                    "[FlattenGraph(nameof(Root.Entry), nameof(RootDto.Nodes))] public partial RootDto" + declaredQ + " Map(Root r);",
                    $"new M().Map(new Root {{ Entry = new Node {{ In = {value} }} }}).Nodes[0].In"),
                "hetero leaf" => ($$"""
                                    public abstract class FsNode { public {{srcElem}} In { get; set; } = default!; }
                                    public class Folder : FsNode { public List<FsNode> Children { get; set; } = new(); }
                                    public class File : FsNode { public long Size { get; set; } }
                                    public abstract class FsNodeDto { public {{tgtElem}} In { get; set; } = default!; }
                                    public class FolderDto : FsNodeDto { public List<FsNodeDto>? Children { get; set; } }
                                    public class FileDto : FsNodeDto { public long Size { get; set; } }
                                    public class Tree { public FsNode? Root { get; set; } }
                                    public class TreeDto { public List<FsNodeDto> Nodes { get; set; } = new(); }
                                    """,
                    "[FlattenGraph(nameof(Tree.Root), nameof(TreeDto.Nodes))] [MapDerivedType<Folder, FolderDto>] [MapDerivedType<File, FileDto>] " +
                    "public partial TreeDto" + declaredQ + " Map(Tree t);",
                    $"new M().Map(new Tree {{ Root = new File {{ In = {value} }} }}).Nodes[0].In"),
                _ => throw new ArgumentOutOfRangeException(nameof(edge), edge, null)
            };
            // The span probe fills a one-slot destination; the stream probe feeds a one-element stream.
            var helper = edge switch
            {
                "span" => $$"""
                            private static {{tgtElem}} Copied({{srcElem}}[] src)
                            {
                                var dst = new {{tgtElem}}[1];
                                new M().Copy(src, dst);
                                return dst[0];
                            }
                            """,
                "stream" => $$"""
                              private static async IAsyncEnumerable<{{srcElem}}> One()
                              {
                                  await Task.Yield();
                                  yield return {{value}};
                              }
                              """,
                _ => ""
            };
            var probe = value is null
                ? ""
                : $$"""
                    public static class Probe
                    {
                        public static string Run()
                        {
                            return {{read}} is { } x ? x.V.ToString(System.Globalization.CultureInfo.InvariantCulture) : "null";
                        }
                        {{helper}}
                    }
                    """;

            return $$"""
                     #nullable enable
                     using System;
                     using System.Collections.Generic;
                     using System.Linq;
                     using System.Threading.Tasks;
                     using DwarfMapper;
                     namespace Demo;
                     public class Inner { public int V { get; set; } }
                     public class InnerDto { public int V { get; set; } }
                     {{types}}
                     [DwarfMapper({{mode}})]
                     public partial class M
                     {
                         {{declared}}
                         public {{converter}}
                     }
                     {{probe}}
                     """;
        }

        // The converter both runtime theories use: it shows what it was handed, 1 -> 101 and null -> 50.
        private static string Converter(string name, string param)
        {
            return $"InnerDto {name}({param} i) => new InnerDto {{ V = (i?.V ?? -50) + 100 }};";
        }

        public static TheoryData<string, string, string, bool> ConvertedCases()
        {
            var data = new TheoryData<string, string, string, bool>();
            foreach (var mode in Modes)
                foreach (var edge in Edges)
                    foreach (var name in new[] { "Map", "Convert" })
                        foreach (var cyclic in CyclicFor(edge))
                            data.Add(mode, edge, name, cyclic);
            return data;
        }

        public static TheoryData<string, string, string> NullCases()
        {
            var data = new TheoryData<string, string, string>();
            foreach (var mode in Modes)
                foreach (var edge in Edges)
                    foreach (var name in new[] { "Map", "Convert" })
                        data.Add(mode, edge, name);
            return data;
        }

        public static TheoryData<string, string, string> DiagnosticCases()
        {
            var data = new TheoryData<string, string, string>();
            foreach (var id in new[] { "DWARF070", "DWARF107" })
                foreach (var edge in Edges)
                    foreach (var name in new[] { "Map", "Convert" })
                        data.Add(id, edge, name);
            return data;
        }

        // `cyclic` makes the declared map recursive, so it has a depth companion: an edge the hand-written converter
        // converts must still call the converter, not the companion of the declared map that shares its name.
        [Theory]
        [MemberData(nameof(ConvertedCases))]
        public void A_hand_written_converter_named_like_the_declared_map_converts_its_edge(string mode, string edge, string name, bool cyclic)
        {
            var source = Source(mode, edge, "", Converter(name, "Inner"), "Inner", "InnerDto", "new Inner { V = 1 }", cyclic);
            Assert.Equal("101", RunProbe(source));
        }

        [Theory]
        [MemberData(nameof(NullCases))]
        public void A_null_reaches_a_hand_written_converter_named_like_the_declared_map_that_accepts_it(string mode, string edge, string name)
        {
            var source = Source(mode, edge, "", Converter(name, "Inner?"), "Inner?", "InnerDto?", "null", false);
            Assert.Equal("50", RunProbe(source));
        }

        // DWARF070: a nullable source handed to a converter whose parameter accepts null is not a null into a non-nullable
        // parameter. DWARF107: a converter whose result is not nullable does not write a null into the destination -
        // whatever the declared map of the same name takes or returns.
        [Theory]
        [MemberData(nameof(DiagnosticCases))]
        public void A_hand_written_converter_named_like_the_declared_map_is_not_reported_for_the_declared_maps_nullability(string id, string edge, string name)
        {
            var source = id switch
            {
                "DWARF070" => Source("", edge, "", Converter(name, "Inner?"), "Inner?", "InnerDto", null, false),
                "DWARF107" => Source("", edge, "?", $"InnerDto {name}(Inner i) => new InnerDto {{ V = i.V + 100 }};", "Inner", "InnerDto", null, false),
                _ => throw new ArgumentOutOfRangeException(nameof(id), id, null)
            };
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.True(assembly is not null, "did not emit: " + string.Join(", ", errors.Select(e => e.Id + " " + e.GetMessage(CultureInfo.InvariantCulture))));
            Assert.DoesNotContain(diagnostics, d => d.Id == id);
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
