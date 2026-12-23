// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Xunit;

namespace DwarfMapper.Generator.Roslyn512.Tests.Unions
{
    /// <summary>
    ///     <c>RequiredMapping = Both</c> where a C# 15 union is mapped. A union has no members to read: the map of one answers
    ///     for the maps of its cases, as a dispatch does for its arms, and whoever maps a list of them for those as well.
    /// </summary>
    public sealed class UnionSourceCoverageTests
    {
        private const string Pets = """
            #nullable enable
            using System.Collections.Generic;
            using DwarfMapper;
            namespace Demo;
            public record class Cat(string Name, int Lives);
            public record class Dog(string Name, int Tricks);
            public record class CatDto(string Name);
            public record class DogDto(string Name);
            public union Pet(Cat, Dog);
            public union PetDto(CatDto, DogDto);
            public union Litter(List<Cat>, Dog);
            public union LitterDto(List<CatDto>, DogDto);
            public union Tree(List<Tree>, Cat);
            public union TreeDto(List<TreeDto>, CatDto);

            """;

        private const string Arms = "[MapDerivedType<Cat, CatDto>] [MapDerivedType<Dog, DogDto>] ";

        private const string SetNull = ", OnCycle = OnCycleStrategy.SetNull";

        private const string Preserve = ", ReferenceHandling = ReferenceHandlingStrategy.Preserve";

        private static List<string> Unread(string options, string body)
        {
            var source = Pets + $"[DwarfMapper(RequiredMapping = RequiredMappingStrategy.Both{options})] public partial class M {{ {body} }}\n";
            var run = Roslyn512Harness.Run(source);
            Assert.Empty(run.CompileDiagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error));
            return run.GeneratorDiagnostics.Where(d => d.Id == "DWARF039")
                      .Select(d => string.Join(' ', d.GetMessage(CultureInfo.InvariantCulture).Split('\'').Where((_, i) => i is 1 or 3)) +
                                   " at " + source[d.Location.SourceSpan.Start..d.Location.SourceSpan.End])
                      .OrderBy(r => r, StringComparer.Ordinal)
                      .ToList();
        }

        [Theory]
        [InlineData("")]
        [InlineData(SetNull)]
        [InlineData(Preserve)]
        public void The_map_of_a_union_answers_for_its_cases(string options)
        {
            const string map = Arms + "public partial PetDto Map(Pet p);";

            Assert.Equal(["Lives Demo.Cat at Map", "Tricks Demo.Dog at Map"], Unread(options, map));
            Assert.Equal(["Tricks Demo.Dog at Map"], Unread(options, "[MapIgnoreSource(\"Lives\")] " + map));
            // The list's elements go to that map, or to a helper that does as it does.
            Assert.Equal(["Lives Demo.Cat at Map", "Tricks Demo.Dog at Map"], Unread(options, map + " public partial List<PetDto> All(List<Pet> p);"));
        }

        [Theory]
        [InlineData("")]
        [InlineData(SetNull)]
        [InlineData(Preserve)]
        public void A_case_with_a_map_of_its_own_answers_there(string options)
        {
            const string cases = "[MapIgnoreSource(\"Lives\")] public partial CatDto OfCat(Cat c); public partial DogDto OfDog(Dog d);";

            Assert.Equal(["Tricks Demo.Dog at OfDog"], Unread(options, "public partial PetDto Map(Pet p); " + cases));
            Assert.Equal(["Tricks Demo.Dog at OfDog"], Unread(options, "public partial List<PetDto> Map(List<Pet> p); " + cases));
        }

        /// <summary>No map is declared for this union, and one of its cases is a list, which answers for its elements.</summary>
        [Theory]
        [InlineData("")]
        [InlineData(SetNull)]
        [InlineData(Preserve)]
        public void A_list_of_unions_answers_for_the_elements_of_a_case(string options)
        {
            Assert.Equal(["Lives Demo.Cat at All", "Lives Demo.Cat at Cats", "Tricks Demo.Dog at OfDog"],
                Unread(options, "public partial List<LitterDto> All(List<Litter> l); public partial List<CatDto> Cats(List<Cat> c); public partial DogDto OfDog(Dog d);"));
        }

        /// <summary>A union that holds a list of itself is asked about once.</summary>
        [Fact]
        public void A_union_that_leads_back_to_itself_is_asked_once()
        {
            Assert.Equal(["Lives Demo.Cat at OfCat"],
                Unread("", "public partial List<TreeDto> Map(List<Tree> t); public partial CatDto OfCat(Cat c);"));
        }
    }
}
