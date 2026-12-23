// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Xunit;

// A dictionary helper is re-synthesized when ONE side - here the value, a [MapDerivedType] dispatch that turns out to be
// on a cycle - comes to take the depth context. The other side has to keep exactly the call the helper was built with.
// Under SetNull the synthesized key map takes the context from the start; the re-synthesis used to fall back to the
// bare key converter WITHOUT the context, and wrote that into the helper - CS7036 in the generated file, for a
// dictionary keyed by an ordinary class whose values lead back to the dictionary's owner. With the two declared maps
// overloaded on one name the helper was not re-synthesized at all: the recursion tables were keyed by the name, the
// dispatch was never found on its cycle, and the helper called it as a public method - a fresh context on every call,
// so the cycle had no bound, in both modes.
//
// Every probe is bounded twice over: MaxDepth = 8, and a source getter that throws a Tripwire after 200 reads.
namespace DwarfMapper.Generator.Tests
{
    public class DictionaryHelperUpgradeKeepsTheOtherSideTests
    {
        // The value side on the cycle (`Dictionary<Keeper, Animal>`), or the key side (`Dictionary<Animal, Keeper>`).
        private static (string Source, string Target, string Add, string Dog, string Keeper) Layout(string side)
        {
            return side switch
            {
                "value" => ("Dictionary<Keeper, Animal>", "Dictionary<KeeperDto, AnimalDto>", "z.ByKeeper[new Keeper { Name = \"k\" }] = new Dog { V = 1, Home = z }",
                    "System.Linq.Enumerable.First(dto.ByKeeper.Values)", "System.Linq.Enumerable.First(dto.ByKeeper.Keys)"),
                "key" => ("Dictionary<Animal, Keeper>", "Dictionary<AnimalDto, KeeperDto>", "z.ByKeeper[new Dog { V = 1, Home = z }] = new Keeper { Name = \"k\" }",
                    "System.Linq.Enumerable.First(dto.ByKeeper.Keys)", "System.Linq.Enumerable.First(dto.ByKeeper.Values)"),
                _ => throw new ArgumentOutOfRangeException(nameof(side), side, null)
            };
        }

        private static string Source(string mode, string side, bool overloaded)
        {
            var (source, target, add, dog, keeper) = Layout(side);
            var (animalMap, zooMap) = overloaded ? ("Map", "Map") : ("MapAnimal", "MapZoo");
            return $$"""
                     #nullable enable
                     using System.Collections.Generic;
                     using DwarfMapper;
                     namespace Demo;
                     public class Keeper { public string Name { get; set; } = ""; }
                     public class KeeperDto { public string Name { get; set; } = ""; }
                     public abstract class Animal { public int V { get; set; } }
                     public class Dog : Animal { public Zoo? Home { get; set; } }
                     public abstract class AnimalDto { public int V { get; set; } }
                     public class DogDto : AnimalDto { public ZooDto? Home { get; set; } }
                     public sealed class Tripwire : System.Exception { }
                     public class Zoo
                     {
                         private {{source}} _byKeeper = new();
                         public {{source}} ByKeeper { get { if (++Probe.Reads > 200) throw new Tripwire(); return _byKeeper; } set { _byKeeper = value; } }
                     }
                     public class ZooDto { public {{target}} ByKeeper { get; set; } = new(); }
                     {{mode}}
                     public partial class M
                     {
                         [MapDerivedType<Dog, DogDto>]
                         public partial AnimalDto {{animalMap}}(Animal a);
                         public partial ZooDto {{zooMap}}(Zoo z);
                     }
                     public static class Probe
                     {
                         public static int Reads;

                         public static string Run()
                         {
                             var z = new Zoo();
                             {{add}};
                             Reads = 0;
                             try
                             {
                                 var dto = new M().{{zooMap}}(z);
                                 var dog = (DogDto){{dog}};
                                 return {{keeper}}.Name + dog.V + ":" + (dog.Home is null ? "null" : ReferenceEquals(dog.Home, dto) ? "root" : "copy");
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

        [Theory]
        [InlineData("value", true)]
        [InlineData("value", false)]
        [InlineData("key", true)]
        [InlineData("key", false)]
        public void Under_SetNull_the_synthesized_side_keeps_its_context_and_the_cycle_is_cut(string side, bool overloaded)
        {
            Assert.Equal("k1:null", RunProbe(Source("[DwarfMapper(MaxDepth = 8, OnCycle = OnCycleStrategy.SetNull)]", side, overloaded)));
        }

        // Without reference handling the key map takes no context up front, and none after: only the value side changes.
        [Theory]
        [InlineData("value", true)]
        [InlineData("value", false)]
        [InlineData("key", true)]
        [InlineData("key", false)]
        public void In_the_default_mode_the_cycle_meets_the_depth_bound(string side, bool overloaded)
        {
            Assert.Equal("depth", RunProbe(Source("[DwarfMapper(MaxDepth = 8)]", side, overloaded)));
        }

        // Under Preserve a declared map of a REFERENCE-type side is called through its depth companion from the start, so
        // one Tag object stands for one TagDto across the whole map. A declared map of a STRUCT side gets no companion up
        // front (identity is a property of references), and when that struct leads back to the dictionary's owner the
        // helper is re-synthesized for it. The other side has to keep the call the helper was built with, context and
        // all. A side that took the context up front is never re-resolved: a declared map behind its companion would
        // resolve to the same companion, but a mutable list takes the context for a reason the upgrade pass does not
        // know - it registers the list before filling it - and could resolve to a call WITHOUT it (CS7036 in the
        // generated file; the List<int> test below). AutoNest = false keeps the declared maps (with it on, Preserve maps
        // the pairs through synthesized object maps, which take the context up front).
        private static (string Source, string Target, string Add, string Tags) PreserveLayout(string side)
        {
            return side switch
            {
                "key" => ("Dictionary<Tag, Slot>", "Dictionary<TagDto, SlotDto>", "z.A[t] = new Slot { V = 1 }; z.B[t] = new Slot { V = 2 }",
                    "(System.Linq.Enumerable.First(dto.A.Keys), System.Linq.Enumerable.First(dto.B.Keys))"),
                "value" => ("Dictionary<Slot, Tag>", "Dictionary<SlotDto, TagDto>", "z.A[new Slot { V = 1 }] = t; z.B[new Slot { V = 2 }] = t",
                    "(System.Linq.Enumerable.First(dto.A.Values), System.Linq.Enumerable.First(dto.B.Values))"),
                "list value" => ("Dictionary<Slot, List<Tag>>", "Dictionary<SlotDto, List<TagDto>>",
                    "z.A[new Slot { V = 1 }] = new List<Tag> { t }; z.B[new Slot { V = 2 }] = new List<Tag> { t }",
                    "(System.Linq.Enumerable.First(System.Linq.Enumerable.First(dto.A.Values)), System.Linq.Enumerable.First(System.Linq.Enumerable.First(dto.B.Values)))"),
                _ => throw new ArgumentOutOfRangeException(nameof(side), side, null)
            };
        }

        private static string PreserveSource(string side, bool overloaded)
        {
            var (source, target, add, tags) = PreserveLayout(side);
            var (zooMap, tagMap, slotMap) = overloaded ? ("Map", "Map", "Map") : ("MapZoo", "MapTag", "MapSlot");
            return $$"""
                     #nullable enable
                     using System.Collections.Generic;
                     using DwarfMapper;
                     namespace Demo;
                     public class Tag { public string Name { get; set; } = ""; }
                     public class TagDto { public string Name { get; set; } = ""; }
                     public struct Slot { public int V { get; set; } public Zoo? Home { get; set; } }
                     public struct SlotDto { public int V { get; set; } public ZooDto? Home { get; set; } }
                     public class Zoo { public {{source}} A { get; set; } = new(); public {{source}} B { get; set; } = new(); }
                     public class ZooDto { public {{target}} A { get; set; } = new(); public {{target}} B { get; set; } = new(); }
                     [DwarfMapper(MaxDepth = 8, ReferenceHandling = ReferenceHandlingStrategy.Preserve, AutoNest = false)]
                     public partial class M
                     {
                         public partial ZooDto {{zooMap}}(Zoo z);
                         public partial TagDto {{tagMap}}(Tag t);
                         public partial SlotDto {{slotMap}}(Slot s);
                     }
                     public static class Probe
                     {
                         public static string Run()
                         {
                             var t = new Tag { Name = "k" };
                             var z = new Zoo();
                             {{add}};
                             var dto = new M().{{zooMap}}(z);
                             var (a, b) = {{tags}};
                             return a.Name + ":" + (ReferenceEquals(a, b) ? "shared" : "split");
                         }
                     }
                     """;
        }

        [Theory]
        [InlineData("key", true)]
        [InlineData("key", false)]
        [InlineData("value", true)]
        [InlineData("value", false)]
        [InlineData("list value", true)]
        [InlineData("list value", false)]
        public void Under_Preserve_the_side_that_takes_the_context_up_front_keeps_it_when_the_helper_is_re_synthesized(string side, bool overloaded)
        {
            var source = PreserveSource(side, overloaded);

            // The struct side's cycle is what re-synthesizes the helper: it calls the struct map's depth companion.
            var structEntry = side == "key" ? "Value" : "Key";
            Assert.Contains("__DwarfMap_Depth_" + (overloaded ? "Map" : "MapSlot") + "(__kv." + structEntry, GeneratorTestHarness.Run(source).GeneratedSource, StringComparison.Ordinal);
            Assert.Equal("k:shared", RunProbe(source));
        }

        // The re-synthesis writes the helper from scratch, and its body is the one the map runs: it has to size the
        // result from the source exactly as the first emission did.
        [Theory]
        [InlineData("key", "global::Demo.TagDto, global::Demo.SlotDto")]
        [InlineData("value", "global::Demo.SlotDto, global::Demo.TagDto")]
        [InlineData("list value", "global::Demo.SlotDto, global::System.Collections.Generic.List<global::Demo.TagDto>")]
        public void Under_Preserve_a_re_synthesized_dictionary_helper_still_sizes_its_result_from_the_source(string side, string typeArguments)
        {
            var generated = GeneratorTestHarness.Run(PreserveSource(side, false)).GeneratedSource;

            Assert.Contains("__DwarfMap_Depth_MapSlot(__kv." + (side == "key" ? "Value" : "Key"), generated, StringComparison.Ordinal);
            Assert.Contains("var __r = new global::System.Collections.Generic.Dictionary<" + typeArguments + ">(src.Count);", generated, StringComparison.Ordinal);
        }

        // The "list value" rows keep their context even if the dictionary re-resolved them: their element is a declared
        // map, so the same pass upgrades the list helper first, and a re-resolution then finds it context-taking. A list
        // whose element has no map at all (`List<int>` to `List<long>`) takes the context ONLY to register before it
        // fills, and no pass knows that. The dictionary must keep the call it was built with; re-resolving that side
        // would drop the context (CS7036 in the generated file) - and one list shared by two values would be copied
        // twice.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Under_Preserve_a_list_side_that_takes_the_context_only_to_register_keeps_it_when_the_helper_is_re_synthesized(bool overloaded)
        {
            var (zooMap, slotMap) = overloaded ? ("Map", "Map") : ("MapZoo", "MapSlot");
            var source = $$"""
                           #nullable enable
                           using System.Collections.Generic;
                           using DwarfMapper;
                           namespace Demo;
                           public struct Slot { public int V { get; set; } public Zoo? Home { get; set; } }
                           public struct SlotDto { public int V { get; set; } public ZooDto? Home { get; set; } }
                           public class Zoo { public Dictionary<Slot, List<int>> A { get; set; } = new(); public Dictionary<Slot, List<int>> B { get; set; } = new(); }
                           public class ZooDto { public Dictionary<SlotDto, List<long>> A { get; set; } = new(); public Dictionary<SlotDto, List<long>> B { get; set; } = new(); }
                           [DwarfMapper(MaxDepth = 8, ReferenceHandling = ReferenceHandlingStrategy.Preserve, AutoNest = false)]
                           public partial class M
                           {
                               public partial ZooDto {{zooMap}}(Zoo z);
                               public partial SlotDto {{slotMap}}(Slot s);
                           }
                           public static class Probe
                           {
                               public static string Run()
                               {
                                   var shared = new List<int> { 7 };
                                   var z = new Zoo();
                                   z.A[new Slot { V = 1 }] = shared;
                                   z.B[new Slot { V = 2 }] = shared;
                                   var dto = new M().{{zooMap}}(z);
                                   var a = System.Linq.Enumerable.First(dto.A.Values);
                                   var b = System.Linq.Enumerable.First(dto.B.Values);
                                   return a[0] + ":" + (ReferenceEquals(a, b) ? "shared" : "split");
                               }
                           }
                           """;

            Assert.Contains("__DwarfMap_Depth_" + slotMap + "(__kv.Key", GeneratorTestHarness.Run(source).GeneratedSource, StringComparison.Ordinal);
            Assert.Equal("7:shared", RunProbe(source));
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
