// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     What a <c>[MapTo]</c> lists and the registry can make nothing of (round 37, M-72). An array, a pointer or a <c>null</c> among
    ///     the types was passed over without a word, and the names of a member, one for each type of the list, were counted without
    ///     it. A <c>null</c> in place of the list ended the generator (CS8785, a warning): no map of the project was generated.
    /// </summary>
    public class TargetsThatAreNoClassTests
    {
        private const string Types = """
                                     #nullable disable
                                     using DwarfMapper;
                                     using DwarfMapper.Extensions;
                                     namespace Demo;
                                     public class TownDto { public int Number { get; set; } }
                                     public class CityDto { public int Digits { get; set; } }
                                     [MapTo(typeof(TownDto))] public class Beside { public int Number { get; set; } = 7; }

                                     """;

        private static (string Reports, string Source) Run(string code)
        {
            var (diagnostics, source) = GeneratorTestHarness.RunMapToWithSource(Types + code, NullableContextOptions.Disable);
            return (string.Join("\n", diagnostics.Select(d => d.Id + ": " + d.GetMessage(CultureInfo.InvariantCulture)).Order(StringComparer.Ordinal)), source);
        }

        private static string NotMappable(string shown)
        {
            return $"DWARFR01: [MapTo] target {shown} is not a mappable type (must be a non-abstract class, or a struct the registry can write a member of, and not a " +
                   "built-in type, a nullable value or the source type itself)";
        }

        [Theory]
        [InlineData("[MapTo(null)]", "null")]
        [InlineData("[MapTo(default)]", "null")]
        [InlineData("[MapTo((System.Type[])null)]", "null")]
        [InlineData("[MapTo(typeof(TownDto), null)]", "null")]
        [InlineData("[MapTo(typeof(TownDto))] [MapTo(null)]", "null")]
        [InlineData("[MapTo(typeof(TownDto[]))]", "Demo.TownDto[]")]
        [InlineData("[MapTo(typeof(TownDto), typeof(TownDto[,]))]", "Demo.TownDto[*,*]")]
        [InlineData("[MapTo(typeof(int*))]", "int*")]
        [InlineData("[MapTo(typeof(delegate*<int>))]", "delegate*<int>")]
        public void It_is_reported_and_takes_no_other_map_with_it(string directives, string shown)
        {
            var (reports, source) = Run(directives + " public class Spot { public int Number { get; set; } }");

            Assert.Equal((directives, NotMappable(shown)), (directives, reports));
            Assert.Contains("ToTownDto(this global::Demo.Beside", source, StringComparison.Ordinal);
            Assert.DoesNotContain("Demo.Spot", source, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("[MapTo]")]
        [InlineData("[MapTo()]")]
        [InlineData("[MapTo(new System.Type[0])]")]
        [InlineData("[MapTo(5)]")]
        [InlineData("[MapTo(typeof(TownDto), 5)]")]
        [InlineData("[MapTo(typeof(TownDto), Nowhere)]")]
        [InlineData("[MapTo(typeof(TownDto), Names.One)]")]
        [InlineData("[MapTo(Names.All)]")]
        public void An_empty_list_and_what_the_compiler_refuses_are_not(string directive)
        {
            const string names = "public static class Names { public static System.Type One = typeof(CityDto); public static System.Type[] All = { One }; } ";
            Assert.Equal((directive, ""), (directive, Run(names + directive + " public class Spot { public int Number { get; set; } }").Reports));
        }

        /// <summary>It is written, so it counts, and the other types are mapped to: the compiler says all there is to say.</summary>
        [Fact]
        public void What_the_compiler_refuses_has_its_place_in_the_list()
        {
            var (reports, source) = Run("""
                                        public static class Names { public static System.Type One = typeof(CityDto); }
                                        [MapTo(typeof(TownDto), Names.One)] public class Spot { [MapProperty("Number")] [MapProperty("Digits")] public int Count { get; set; } }
                                        """);

            Assert.Equal("", reports);
            Assert.Contains("ToTownDto(this global::Demo.Spot", source, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("[MapProperty(\"Number\")] [MapProperty(\"Count\")] [MapProperty(\"Digits\")]", "")]
        [InlineData("[MapProperty(\"Number\")] [MapProperty(\"Digits\")]",
            "\nDWARFR02: Destination member 'Digits' on 'CityDto' has no source member (add a source member, a [MapProperty] binding, or remove it)" +
            "\nDWARFR02: Destination member 'Number' on 'TownDto' has no source member (add a source member, a [MapProperty] binding, or remove it)" +
            "\nDWARFR04: [MapProperty] on 'Count' must have either one value (all targets) or exactly one value per [MapTo] target, in order.")]
        public void It_has_its_place_among_the_names_of_a_member(string names, string more)
        {
            var (reports, _) = Run("[MapTo(typeof(TownDto), typeof(TownDto[]), typeof(CityDto))] public class Spot { " + names + " public int Count { get; set; } }");

            Assert.Equal((names, NotMappable("Demo.TownDto[]") + more), (names, reports));
        }

        /// <summary>The methods for a type are public only where every type that they give is (they would not compile, CS0050).</summary>
        [Theory]
        [InlineData("public", "public")]
        [InlineData("internal", "internal")]
        public void One_type_that_is_not_public_keeps_the_methods_for_all_inside(string second, string methods)
        {
            var source = $$"""
                using DwarfMapper;
                [assembly: DwarfMapperOptions(PublicExtensions = true)]
                namespace Demo;
                public class TownDto { public int Number { get; set; } }
                {{second}} class CityDto { public int Number { get; set; } }
                [MapTo(typeof(TownDto), typeof(CityDto))] public class Spot { public int Number { get; set; } }
                """;

            Assert.Contains(methods + " static class __DwarfRegistry_Spot", GeneratorTestHarness.RunMapToWithSource(source).GeneratedSource, StringComparison.Ordinal);
            Assert.Empty(GeneratorTestHarness.EmitAssembly(source).Errors);
        }

        [Fact]
        public void It_has_its_place_among_the_names_of_a_member_further_down()
        {
            var (reports, _) = Run("""
                                   [MapTo(typeof(TownDto[]), typeof(CityDto))] public class Spot { [MapProperty("Number")] [MapProperty("Digits")] public int Count { get; set; } }
                                   [MapTo(typeof(PlaceDto))] public class Place { public Spot In { get; set; } }
                                   public class PlaceDto { public CityDto In { get; set; } }
                                   """);

            Assert.Equal(NotMappable("Demo.TownDto[]"), reports);
        }
    }
}
