// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Xunit;

// A collection whose element map is NOT on a cycle itself, but calls one that is: `Catalog` holds its Sections in a
// collection, and each `Section` holds a recursive `List<Category>`. The Category map is on a cycle, so the Category
// list's helper takes the depth context, so the Section map that calls it takes the context too - and the collection of
// Sections has to hand it on.
//
// Without reference handling it did not. A collection helper was upgraded once, before the context was propagated to
// callers, and only for an element map that was on a cycle itself: the Section map gained the (ctx, depth) parameters
// in place while the helper over the Sections kept calling it with one argument - CS7036 in the generated file, for a
// catalogue of sections of a category tree. Through a plain member (the "member" row) the same graph compiled.
//
// Every probe is bounded twice over: MaxDepth = 8, and a source getter that throws a Tripwire after 200 reads.
namespace DwarfMapper.Generator.Tests
{
    public class CollectionOfRecursiveContainersTests
    {
        // The edge from Catalog to its Sections: the source and target member types with their initial values, how a
        // probe adds `s`, and how it reads the first mapped Section back from `dto`.
        private static (string Source, string SourceInit, string Target, string TargetInit, string Add, string First) Edge(string edge)
        {
            return edge switch
            {
                "member" => ("Section?", "null", "SectionDto?", "null", "c.Sections = s", "dto.Sections!"),
                "list" => ("List<Section>", "new()", "List<SectionDto>", "new()", "c.Sections.Add(s)", "dto.Sections[0]"),
                "array" => ("Section[]", "System.Array.Empty<Section>()", "SectionDto[]", "System.Array.Empty<SectionDto>()", "c.Sections = new[] { s }", "dto.Sections[0]"),
                "set" => ("HashSet<Section>", "new()", "HashSet<SectionDto>", "new()", "c.Sections.Add(s)", "System.Linq.Enumerable.First(dto.Sections)"),
                "immutable list" => ("ImmutableList<Section>", "ImmutableList<Section>.Empty", "ImmutableList<SectionDto>", "ImmutableList<SectionDto>.Empty",
                    "c.Sections = c.Sections.Add(s)", "dto.Sections[0]"),
                "value" => ("Dictionary<string, Section>", "new()", "Dictionary<string, SectionDto>", "new()", "c.Sections[\"s\"] = s", "dto.Sections[\"s\"]"),
                "key" => ("Dictionary<Section, int>", "new()", "Dictionary<SectionDto, int>", "new()", "c.Sections[s] = 1", "System.Linq.Enumerable.First(dto.Sections.Keys)"),
                "immutable value" => ("ImmutableDictionary<string, Section>", "ImmutableDictionary<string, Section>.Empty", "ImmutableDictionary<string, SectionDto>",
                    "ImmutableDictionary<string, SectionDto>.Empty", "c.Sections = c.Sections.Add(\"s\", s)", "dto.Sections[\"s\"]"),
                _ => throw new ArgumentOutOfRangeException(nameof(edge), edge, null)
            };
        }

        private static string Source(string mode, string edge, bool update)
        {
            var (source, sourceInit, target, targetInit, add, first) = Edge(edge);
            var updateMethod = update ? "public partial void Update(Catalog c, CatalogDto d);" : "";
            var map = update ? "var dto = new CatalogDto(); new M().Update(c, dto);" : "var dto = new M().Map(c);";
            return $$"""
                     #nullable enable
                     using System.Collections.Generic;
                     using System.Collections.Immutable;
                     using DwarfMapper;
                     namespace Demo;
                     public sealed class Tripwire : System.Exception { }
                     public class Catalog { public {{source}} Sections { get; set; } = {{sourceInit}}; }
                     public class Section { public string Title { get; set; } = ""; public List<Category> Categories { get; set; } = new(); }
                     public class Category
                     {
                         private List<Category> _children = new();
                         public int Id { get; set; }
                         public List<Category> Children { get { if (++Probe.Reads > 200) throw new Tripwire(); return _children; } set { _children = value; } }
                     }
                     public class CatalogDto { public {{target}} Sections { get; set; } = {{targetInit}}; }
                     public class SectionDto { public string Title { get; set; } = ""; public List<CategoryDto> Categories { get; set; } = new(); }
                     public class CategoryDto { public int Id { get; set; } public List<CategoryDto> Children { get; set; } = new(); }
                     {{mode}}
                     public partial class M
                     {
                         public partial CatalogDto Map(Catalog c);
                         {{updateMethod}}
                     }
                     public static class Probe
                     {
                         public static int Reads;

                         // A category that holds itself.
                         public static string Cycle()
                         {
                             var category = new Category { Id = 1 };
                             category.Children.Add(category);
                             return Run(category);
                         }

                         // Two categories, the first holding the second: no cycle, well within MaxDepth.
                         public static string Tree()
                         {
                             var category = new Category { Id = 1 };
                             category.Children.Add(new Category { Id = 2 });
                             return Run(category);
                         }

                         private static string Run(Category category)
                         {
                             var s = new Section { Title = "s" };
                             s.Categories.Add(category);
                             var c = new Catalog();
                             {{add}};
                             Reads = 0;
                             try
                             {
                                 {{map}}
                                 var mapped = {{first}}.Categories[0];
                                 var child = mapped.Children[0];
                                 return child is null ? "null" : ReferenceEquals(child, mapped) ? "same" : "copy " + child.Id;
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

        private const string None = "[DwarfMapper(MaxDepth = 8)]";
        private const string Preserve = "[DwarfMapper(MaxDepth = 8, ReferenceHandling = ReferenceHandlingStrategy.Preserve)]";
        private const string SetNull = "[DwarfMapper(MaxDepth = 8, OnCycle = OnCycleStrategy.SetNull)]";

        public static TheoryData<string> EveryEdge() => new()
        {
            "member",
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
        public void In_the_default_mode_a_cycle_below_a_collection_of_containers_meets_the_depth_bound(string edge)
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
        public void In_the_default_mode_a_tree_below_a_collection_of_containers_maps(string edge)
        {
            Assert.Equal("copy 2", RunProbe(Source(None, edge, false), "Tree"));
        }

        // The reference-handling modes compiled these shapes before: the same probe, as controls.
        [Theory]
        [MemberData(nameof(EveryEdge))]
        public void Under_Preserve_the_cycle_is_the_same_object(string edge)
        {
            Assert.Equal("same", RunProbe(Source(Preserve, edge, false), "Cycle"));
        }

        [Theory]
        [MemberData(nameof(EveryEdge))]
        public void Under_SetNull_the_cycle_is_cut(string edge)
        {
            Assert.Equal("null", RunProbe(Source(SetNull, edge, false), "Cycle"));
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
