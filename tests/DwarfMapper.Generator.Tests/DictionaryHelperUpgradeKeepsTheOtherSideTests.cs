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
