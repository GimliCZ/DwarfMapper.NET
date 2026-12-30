// SPDX-License-Identifier: GPL-2.0-only

using System;
using Xunit;

// Covers: MapperExtractor.ShareTheIdentityMapWithDeclaredMaps — a settable-member caller of an acyclic dispatch method hands its context on
// Two members reaching one source object land in ONE identity map, because they call the private context-taking companion
// of the [MapDerivedType] dispatch and not the public method, which opens a map of its own. The constructor-argument half
// is in RecursionContextPropagationCoverageTests; what the shared map does at run time is in PreserveSharedObjectTests.
namespace DwarfMapper.Generator.Tests.Coverage
{
    public class PreserveDispatchMemberTests
    {
        [Fact]
        public void Members_calling_an_acyclic_dispatch_method_hand_it_their_context()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public abstract class Animal { public string Name { get; set; } = ""; }
                               public class Dog : Animal { public string Breed { get; set; } = ""; }
                               public abstract class AnimalDto { public string Name { get; set; } = ""; }
                               public class DogDto : AnimalDto { public string Breed { get; set; } = ""; }
                               public class Zoo { public Animal First { get; set; } = new Dog(); public Animal Second { get; set; } = new Dog(); }
                               public class ZooDto { public AnimalDto First { get; set; } = new DogDto(); public AnimalDto Second { get; set; } = new DogDto(); }
                               [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]
                               public partial class M
                               {
                                   [MapDerivedType<Dog, DogDto>]
                                   public partial AnimalDto Map(Animal a);
                                   public partial ZooDto ToZoo(Zoo z);
                               }
                               """;

            var generated = GeneratorAssert.EmitsCompilableCode(src);

            Assert.Contains("__dwarf_t.First = __DwarfMap_Depth_Map(z.First!, __dwarf_ctx, 0);", generated, StringComparison.Ordinal);
            Assert.Contains("__dwarf_t.Second = __DwarfMap_Depth_Map(z.Second!, __dwarf_ctx, 0);", generated, StringComparison.Ordinal);
            Assert.Contains("private global::Demo.AnimalDto __DwarfMap_Depth_Map(global::Demo.Animal a, global::DwarfMapper.DwarfRefContext ctx, int depth)", generated, StringComparison.Ordinal);
        }
    }
}
