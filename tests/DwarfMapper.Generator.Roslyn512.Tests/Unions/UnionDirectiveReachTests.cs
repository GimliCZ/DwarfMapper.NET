// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Roslyn512.Tests.Unions
{
    /// <summary>
    ///     A map of a C# 15 union maps no object itself: it hands each case to the map of its pair, and that one does not know what
    ///     stands on the map of the union. Nothing said so, and a member that was left out was mapped (round 37, M-31).
    /// </summary>
    public sealed class UnionDirectiveReachTests
    {
        private const string Pets = """
            #nullable enable
            using System.Collections.Generic;
            using DwarfMapper;
            namespace Demo;
            public class Cat { public int Number { get; set; } = 7; public string Name { get; set; } = "n"; }
            public class Dog { public int Number { get; set; } = 7; public string Name { get; set; } = "n"; public string Breed { get; set; } = "b"; }
            public class CatDto { public int Number { get; set; } public string Name { get; set; } = "init"; }
            public class DogDto { public int Number { get; set; } public string Name { get; set; } = "init"; public string Breed { get; set; } = "init"; }
            public union Pet(Cat, Dog);
            public union PetDto(CatDto, DogDto);
            public union Litter(List<Cat>, Dog);
            public union LitterDto(List<CatDto>, DogDto);
            public union Tree(List<Tree>, Cat);
            public union TreeDto(List<TreeDto>, CatDto);
            public union Guest(Cat, Dog);
            public union GuestDto(CatDto, Dog);
            public union Host(Cat, Dog);
            public class Home { public Pet In { get; set; } = new Cat(); }
            public class HomeDto { public PetDto In { get; set; } }

            """;

        private static readonly string[] Modes = ["", "(ReferenceHandling = ReferenceHandlingStrategy.Preserve)", "(OnCycle = OnCycleStrategy.SetNull)"];

        /// <summary>What pairs the cases, on a map of the union.</summary>
        private const string Arms = "[MapDerivedType<Cat, CatDto>] [MapDerivedType<Dog, DogDto>] ";

        private const string One = "public partial PetDto Map(Pet p); ";

        private const string AList = "public partial List<PetDto> Map(List<Pet> p); ";

        private const string OfAList = AList + Arms + "public partial PetDto One(Pet p); ";

        private const string Shared = "the map of that pair, which is shared by every route to it and takes its configuration only from directives that name the pair";

        private static string Said(string written, string from, string there, string remedy, string through = Shared)
        {
            return $"DWARF090 Warning: {written} on 'Map' does not reach a '{from}': it becomes a '{from}Dto' through {through}. There {there} as if nothing were said of it. Write {remedy} on the mapper class instead{(remedy.Contains(", ", StringComparison.Ordinal) ? "" : $", where it holds for every map into '{from}Dto'")}.";
        }

        private static string Source(string members, string mode, string onClass)
        {
            return Pets + "[DwarfMapper" + mode + "] " + onClass + " public partial class M { " + members + " }\n";
        }

        private static string Reported(string members, string mode = "", string onClass = "")
        {
            return string.Join("\n", Roslyn512Harness.Run(Source(members, mode, onClass)).GeneratorDiagnostics
                                                     .Where(d => d.Id is "DWARF090" or "DWARF092" or "DWARF095" || d.Severity == DiagnosticSeverity.Error)
                                                     .Select(d => d.Id + " " + d.Severity + ": " + d.GetMessage(CultureInfo.InvariantCulture))
                                                     .Order(StringComparer.Ordinal));
        }

        /// <summary>What a cat and a dog become, by a map of one of them or of a list.</summary>
        private static string Numbers(string members, string mode, string onClass, bool list, bool isReported = false)
        {
            var read = list ? "m.Map(new List<Pet> { p })[0]" : "m.Map(p)";
            var source = Source(members, mode, onClass) +
                         "public static class Probe { public static string Run() { var m = new M(); return Of(new Cat()) + \"|\" + Of(new Dog()); " +
                         "string Of(Pet p) => " + read + " switch { CatDto c => c.Number.ToString(), DogDto d => d.Number.ToString(), _ => \"?\" }; } }";
            return (string)Roslyn512Harness.Invoke(isReported ? Roslyn512Harness.Run(source) : Roslyn512Harness.CompilesClean(source), "Demo.Probe", "Run")!;
        }

        [Theory]
        [InlineData(Arms + One, false)]
        [InlineData(OfAList, true)]
        public void One_on_a_map_of_a_union_is_reported_for_each_case(string map, bool list)
        {
            const string both = "[MapIgnore<CatDto>(\"Number\")] [MapIgnore<DogDto>(\"Number\")]";
            foreach (var mode in Modes)
            {
                Assert.Equal((mode, SaidOf("Cat") + "\n" + SaidOf("Dog")), (mode, Reported("[MapIgnore(\"Number\")] " + map, mode)));
                Assert.Equal((mode, SaidOf("Dog")), (mode, Reported("[MapIgnore(\"Number\")] " + map, mode, "[MapIgnore<CatDto>(\"Number\")]")));
                Assert.Equal((mode, "", "0|0"), (mode, Reported("[MapIgnore(\"Number\")] " + map, mode, both), Numbers("[MapIgnore(\"Number\")] " + map, mode, both, list)));
            }

            static string SaidOf(string from) => Said("[MapIgnore(\"Number\")]", from, "'Number' is mapped from 'Number'", $"[MapIgnore<{from}Dto>(\"Number\")]");
        }

        /// <summary>What stands on the class is about the pairs that it declares, and the case of a union is none by itself.</summary>
        [Theory]
        [InlineData(Arms + One, false)]
        [InlineData(OfAList, true)]
        public void One_on_the_class_is_reported_for_each_case(string map, bool list)
        {
            const string ignored = "[MapIgnore(\"Number\")] ";
            const string both = "[MapIgnore<CatDto>(\"Number\")] [MapIgnore<DogDto>(\"Number\")]";
            foreach (var mode in Modes)
            {
                Assert.Equal((mode, SaidOf("Cat") + "\n" + SaidOf("Dog"), "7|7"), (mode, Reported(map, mode, ignored), Numbers(map, mode, ignored, list, true)));
                Assert.Equal((mode, SaysNothing("Number"), "0|0"), (mode, Reported(map, mode, ignored + both), Numbers(map, mode, ignored + both, list, true)));
                Assert.Equal((mode, "", "0|0"), (mode, Reported(map, mode, ignored + "[GenerateMap<Cat, CatDto>] [GenerateMap<Dog, DogDto>]"), Numbers(map, mode, ignored + "[GenerateMap<Cat, CatDto>] [GenerateMap<Dog, DogDto>]", list)));
            }

            static string SaidOf(string from) =>
                $"DWARF090 Warning: [MapIgnore(\"Number\")] on 'M' does not reach a '{from}' that becomes a '{from}Dto': it holds for the pairs of types that the class declares, by a mapping method, a query or a [GenerateMap], and this is none of them. " +
                $"There 'Number' is mapped from 'Number' as if nothing were said of it. Write [MapIgnore<{from}Dto>(\"Number\")] on the mapper class instead, where it holds for every map into '{from}Dto'.";
        }

        /// <summary>A union is made of one of its cases and has no member of its own to leave out, also where a member holds it.</summary>
        [Theory]
        [InlineData("Value")]
        [InlineData("Typo")]
        public void One_on_the_class_that_no_case_has_is_reported(string name)
        {
            foreach (var map in new[] { Arms + One, OfAList, "public partial HomeDto Map(Home h); private partial CatDto OfCat(Cat c); private partial DogDto OfDog(Dog d); " })
                Assert.Equal((map, SaysNothing(name)), (map, Reported(map, "", $"[MapIgnore(\"{name}\")]")));
        }

        private static string SaysNothing(string name)
        {
            return $"DWARF095 Warning: [MapIgnore(\"{name}\")] on mapper 'M' names no destination member of any pair that this mapper declares — it excludes nothing (directive names match exactly, including case); fix the name or remove the attribute";
        }

        /// <summary>A case is asked about what it has.</summary>
        [Theory]
        [InlineData("[MapIgnore(\"Breed\")]", "'Breed' is mapped from 'Breed'", "[MapIgnore<DogDto>(\"Breed\")]")]
        [InlineData("[MapProperty(\"Breed\", \"Name\")]", "'Name' is mapped from 'Name'", "[MapProperty<Dog, DogDto>(\"Breed\", \"Name\")]")]
        public void It_is_reported_for_the_cases_that_have_what_it_names(string directive, string there, string remedy)
        {
            ArgumentNullException.ThrowIfNull(remedy);
            foreach (var map in new[] { Arms + One, OfAList })
                Assert.Equal((map, Said(directive, "Dog", there, remedy)), (map, Reported(directive + " " + map)));
        }

        [Fact]
        public void A_case_with_a_map_of_its_own_is_reported_by_its_name()
        {
            const string own = "public partial CatDto OfCat(Cat c); [MapIgnore(\"Number\")] public partial DogDto OfDog(Dog d); ";
            foreach (var map in new[] { One, AList })
                Assert.Equal((map, Said("[MapIgnore(\"Number\")]", "Cat", "'Number' is mapped from 'Number'", "[MapIgnore<CatDto>(\"Number\")]", "'OfCat(Cat)', which takes its configuration from what stands on it and from directives that name the pair")),
                    (map, Reported("[MapIgnore(\"Number\")] " + map + own)));
        }

        /// <summary>A case that is a list leads to its elements, and a union that holds a list of itself is asked about once.</summary>
        [Theory]
        [InlineData("[MapDerivedType<List<Cat>, List<CatDto>>] [MapDerivedType<Dog, DogDto>] public partial LitterDto Map(Litter l); ", "Cat,Dog")]
        [InlineData("[MapDerivedType<List<Tree>, List<TreeDto>>] [MapDerivedType<Cat, CatDto>] public partial TreeDto Map(Tree t); ", "Cat")]
        [InlineData("public partial List<TreeDto> Map(List<Tree> t); [MapDerivedType<List<Tree>, List<TreeDto>>] [MapDerivedType<Cat, CatDto>] public partial TreeDto One(Tree t); ", "Cat")]
        public void The_elements_of_a_case_are_reported(string map, string cases)
        {
            ArgumentNullException.ThrowIfNull(cases);
            foreach (var mode in Modes)
                Assert.Equal((mode, string.Join("\n", cases.Split(',').Select(from => Said("[MapIgnore(\"Number\")]", from, "'Number' is mapped from 'Number'", $"[MapIgnore<{from}Dto>(\"Number\")]")))),
                    (mode, Reported("[MapIgnore(\"Number\")] " + map, mode)));
        }

        /// <summary>A case that both unions have is handed over as it is, and nothing is mapped that a directive could be about.</summary>
        [Fact]
        public void A_case_that_is_handed_over_as_it_is_is_not_reported()
        {
            Assert.Equal(Said("[MapIgnore(\"Number\")]", "Cat", "'Number' is mapped from 'Number'", "[MapIgnore<CatDto>(\"Number\")]"),
                Reported("[MapIgnore(\"Number\")] [MapDerivedType<Cat, CatDto>] public partial GuestDto Map(Guest g); "));
            Assert.Equal("DWARF090 Warning: [MapIgnore(\"Number\")] on 'Map' does not reach anything: no object is mapped there by its members. Remove it.",
                Reported("[MapIgnore(\"Number\")] public partial Host Map(Guest g); "));
        }

        [Theory]
        [InlineData("[MapIgnore(\"Typo\")]", "has what it names")]
        [InlineData("[MapValue(\"Typo\", 1)]", "has what it names")]
        [InlineData("[Flatten(\"Typo\")]", "takes anything out of 'Typo'")]
        public void One_that_no_case_can_follow_is_reported(string directive, string there)
        {
            foreach (var map in new[] { Arms + One, OfAList })
                Assert.Equal((map, $"DWARF090 Warning: {directive} on 'Map' does not reach anything: no object that is mapped there {there}. Fix the name or remove it."),
                    (map, Reported(directive + " " + map)));
        }

        [Theory]
        [InlineData("[FlattenGraph(\"Kids\", \"Kids\")]")]
        [InlineData("[MapDenseEnumKeys(\"Kids\")]")]
        [InlineData("[ReverseMap]")]
        public void What_is_about_the_map_of_one_object_is_reported_on_a_map_of_a_union(string directive)
        {
            foreach (var map in new[] { Arms + One, OfAList })
                Assert.Equal((map, $"DWARF092 Warning: {directive} on 'Map' is not read: it is about the map of one object, and 'Map' maps none itself. Put it on the map it is meant for."),
                    (map, Reported(directive + " " + map)));
        }
    }
}
