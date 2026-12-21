// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Xunit;

// A cycle that leaves a declared map through a collection and comes back to it through a SYNTHESIZED element map:
// `Map(Folder)` -> the collection helper -> the `Doc` map -> `Doc.Owner` -> `Map(Folder)`. The plain parent/child back
// reference, with only the parent's map declared. The element map is on the cycle and takes the depth context, so the
// collection helper that calls it has to take and pass the context as well.
//
// Without reference handling neither happened. A collection helper was upgraded only when its element map was
// recursion-capable among the synthesized maps alone, which a cycle through a declared method never is: the helper
// called the element map with one argument, CS7036 in the generated file. A dictionary helper did not even record its
// synthesized key or value as a candidate, so the cycle was invisible and the maps called each other with no bound.
//
// Every probe is bounded twice over: MaxDepth = 8, and a source getter that throws a Tripwire after 200 reads - so a
// missing bound is a failed assertion, never a lost test host.
namespace DwarfMapper.Generator.Tests
{
    public class CollectionEdgeCycleThroughDeclaredMethodTests
    {
        private const string None = "[DwarfMapper(MaxDepth = 8)]";
        private const string Preserve = "[DwarfMapper(MaxDepth = 8, ReferenceHandling = ReferenceHandlingStrategy.Preserve)]";
        private const string SetNull = "[DwarfMapper(MaxDepth = 8, OnCycle = OnCycleStrategy.SetNull)]";

        // The edge from Folder to its documents: the source and target member types with their initial values, how a
        // probe adds a document, and how it reads the first mapped document back from `dto`.
        private static (string Source, string SourceInit, string Target, string TargetInit, string Add, string First) Edge(string edge)
        {
            return edge switch
            {
                "list" => ("List<Doc>", "new()", "List<DocDto>", "new()", "f.Docs.Add(doc)", "dto.Docs[0]"),
                "array" => ("Doc[]", "System.Array.Empty<Doc>()", "DocDto[]", "System.Array.Empty<DocDto>()", "f.Docs = new[] { doc }", "dto.Docs[0]"),
                "set" => ("HashSet<Doc>", "new()", "HashSet<DocDto>", "new()", "f.Docs.Add(doc)", "System.Linq.Enumerable.First(dto.Docs)"),
                "immutable list" => ("ImmutableList<Doc>", "ImmutableList<Doc>.Empty", "ImmutableList<DocDto>", "ImmutableList<DocDto>.Empty",
                    "f.Docs = f.Docs.Add(doc)", "dto.Docs[0]"),
                "value" => ("Dictionary<string, Doc>", "new()", "Dictionary<string, DocDto>", "new()", "f.Docs[\"d\"] = doc", "dto.Docs[\"d\"]"),
                "key" => ("Dictionary<Doc, int>", "new()", "Dictionary<DocDto, int>", "new()", "f.Docs[doc] = 1", "System.Linq.Enumerable.First(dto.Docs.Keys)"),
                "immutable value" => ("ImmutableDictionary<string, Doc>", "ImmutableDictionary<string, Doc>.Empty", "ImmutableDictionary<string, DocDto>",
                    "ImmutableDictionary<string, DocDto>.Empty", "f.Docs = f.Docs.Add(\"d\", doc)", "dto.Docs[\"d\"]"),
                _ => throw new ArgumentOutOfRangeException(nameof(edge), edge, null)
            };
        }

        private static string Source(string mode, string edge, bool update)
        {
            var (source, sourceInit, target, targetInit, add, first) = Edge(edge);
            var updateMethod = update ? "public partial void Update(Folder f, FolderDto d);" : "";
            var map = update ? "var dto = new FolderDto(); new M().Update(f, dto);" : "var dto = new M().Map(f);";
            return $$"""
                     #nullable enable
                     using System.Collections.Generic;
                     using System.Collections.Immutable;
                     using DwarfMapper;
                     namespace Demo;
                     public sealed class Tripwire : System.Exception { }
                     public class Folder
                     {
                         private {{source}} _docs = {{sourceInit}};
                         public string Name { get; set; } = "";
                         public {{source}} Docs { get { if (++Probe.Reads > 200) throw new Tripwire(); return _docs; } set { _docs = value; } }
                     }
                     public class Doc { public int Id { get; set; } public Folder? Owner { get; set; } }
                     public class FolderDto { public string Name { get; set; } = ""; public {{target}} Docs { get; set; } = {{targetInit}}; }
                     public class DocDto { public int Id { get; set; } public FolderDto? Owner { get; set; } }
                     {{mode}}
                     public partial class M
                     {
                         public partial FolderDto Map(Folder f);
                         {{updateMethod}}
                     }
                     public static class Probe
                     {
                         public static int Reads;

                         // A document that points back at its own folder.
                         public static string Cycle() => Run(f => new Doc { Id = 1, Owner = f });

                         // A document that points nowhere: the edge maps like any other.
                         public static string Flat() => Run(_ => new Doc { Id = 1 });

                         private static string Run(System.Func<Folder, Doc> make)
                         {
                             var f = new Folder { Name = "root" };
                             var doc = make(f);
                             {{add}};
                             Reads = 0;
                             try
                             {
                                 {{map}}
                                 var owner = {{first}}.Owner;
                                 return {{first}}.Id + ":" + (owner is null ? "null" : ReferenceEquals(owner, dto) ? "root" : "copy");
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

        public static TheoryData<string> EveryEdge() => new()
        {
            "list",
            "array",
            "set",
            "immutable list",
            "value",
            "key",
            "immutable value"
        };

        [Theory]
        [MemberData(nameof(EveryEdge))]
        public void In_the_default_mode_a_back_reference_through_a_collection_meets_the_depth_bound(string edge)
        {
            Assert.Equal("depth", RunProbe(Source(None, edge, false), "Cycle"));
        }

        [Theory]
        [MemberData(nameof(EveryEdge))]
        public void In_the_default_mode_an_update_meets_the_same_bound(string edge)
        {
            Assert.Equal("depth", RunProbe(Source(None, edge, true), "Cycle"));
        }

        [Theory]
        [MemberData(nameof(EveryEdge))]
        public void In_the_default_mode_a_collection_without_a_back_reference_maps(string edge)
        {
            Assert.Equal("1:null", RunProbe(Source(None, edge, false), "Flat"));
        }

        // The two reference-handling modes compiled this shape and bounded it before: the same probe, as controls.
        [Theory]
        [MemberData(nameof(EveryEdge))]
        public void Under_Preserve_the_back_reference_is_the_root(string edge)
        {
            Assert.Equal("1:root", RunProbe(Source(Preserve, edge, false), "Cycle"));
        }

        [Theory]
        [MemberData(nameof(EveryEdge))]
        public void Under_SetNull_the_back_reference_is_cut(string edge)
        {
            Assert.Equal("1:null", RunProbe(Source(SetNull, edge, false), "Cycle"));
        }

        /// <summary>Compiles the source with the generator, runs <c>Demo.Probe.&lt;method&gt;()</c> and returns its report.</summary>
        private static string RunProbe(string source, string method)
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
