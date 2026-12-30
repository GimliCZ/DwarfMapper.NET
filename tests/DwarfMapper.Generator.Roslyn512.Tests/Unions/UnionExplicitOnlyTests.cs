// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Roslyn512.Tests.Unions
{
    /// <summary>
    ///     With <c>AutoMatchMembers = false</c> the members of a case are asked for as those of any other object are. They were matched by
    ///     name, because the class does not declare the pair (round 37, S-01).
    /// </summary>
    public sealed class UnionExplicitOnlyTests
    {
        private const string Pets = """
            #nullable enable
            using DwarfMapper;
            namespace Demo;
            public class Cat { public int Number { get; set; } = 7; public int Rest { get; set; } = 8; }
            public class Dog { public int Number { get; set; } = 7; }
            public class CatDto { public int Number { get; set; } public int Rest { get; set; } }
            public class DogDto { public int Number { get; set; } }
            public union Pet(Cat, Dog);
            public union PetDto(CatDto, DogDto);
            public class Home { public Pet In { get; set; } = new Cat(); }
            public class HomeDto { public PetDto In { get; set; } }

            """;

        private static readonly string[] Modes = ["", ", ReferenceHandling = ReferenceHandlingStrategy.Preserve", ", OnCycle = OnCycleStrategy.SetNull"];

        private static string Source(string onClass, string members, string mode)
        {
            return Pets + $"[DwarfMapper(AutoMatchMembers = false{mode})] {onClass} public partial class M {{ {members} }}\n";
        }

        private static string Reported(string source)
        {
            return string.Join("\n", Roslyn512Harness.Run(source).GeneratorDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                                                     .Select(d => d.Id + " " + Short(d.GetMessage(CultureInfo.InvariantCulture))).Order(StringComparer.Ordinal));

            static string Short(string message)
            {
                var named = message.Split(" has a same-named source member", 2);
                return named.Length == 1 ? message : named[0] + ": " + named[1].Split("trust boundary. ", 2)[1].Split(" This is what stops", 2)[0];
            }
        }

        private static string Result(string source, string read)
        {
            var run = Roslyn512Harness.CompilesClean(source + "public static class Probe { public static string Run() => " + read + " is CatDto c ? $\"{c.Number}|{c.Rest}\" : \"no cat\"; }\n");
            return Assert.IsType<string>(Roslyn512Harness.Invoke(run, "Demo.Probe", "Run"));
        }

        private static string OnTheClass(string member, string type)
        {
            return $"DWARF072 Destination member '{member}' of '{type}Dto': Map it deliberately with [MapProperty<{type}, {type}Dto>(\"{member}\", \"{member}\")] or skip it in every map into '{type}Dto' with [MapIgnore<{type}Dto>(\"{member}\")], on the mapper class.";
        }

        [Fact]
        public void The_members_of_a_case_that_an_arm_maps_are_not_matched_by_name()
        {
            const string map = "[MapDerivedType<Cat, CatDto>] [MapDerivedType<Dog, DogDto>] public partial PetDto Map(Pet p);";
            const string named = "[MapProperty<Cat, CatDto>(\"Number\", \"Number\")] [MapIgnore<CatDto>(\"Rest\")] [MapProperty<Dog, DogDto>(\"Number\", \"Number\")] ";
            foreach (var mode in Modes)
            {
                Assert.Equal((mode, OnTheClass("Number", "Cat") + "\n" + OnTheClass("Number", "Dog") + "\n" + OnTheClass("Rest", "Cat")), (mode, Reported(Source("", map, mode))));
                Assert.Equal((mode, "7|0"), (mode, Result(Source(named, map, mode), "new M().Map(new Cat())")));
            }
        }

        [Fact]
        public void The_members_of_a_case_inside_an_object_go_by_the_map_of_the_case()
        {
            const string map = "[MapProperty(\"In\", \"In\")] public partial HomeDto Map(Home h);";
            const string ofTheMethod = "DWARF072 Destination member '{0}': Map it deliberately with [MapProperty(\"{0}\", \"{0}\")] or skip it with [MapIgnore(\"{0}\")].";
            var number = ofTheMethod.Replace("{0}", "Number", StringComparison.Ordinal);
            foreach (var mode in Modes)
            {
                Assert.Equal((mode, number + "\n" + number + "\n" + ofTheMethod.Replace("{0}", "Rest", StringComparison.Ordinal)),
                    (mode, Reported(Source("", map + " public partial CatDto One(Cat c); public partial DogDto Two(Dog d);", mode))));
                Assert.Equal((mode, "7|0"),
                    (mode, Result(Source("", map + " [MapProperty(\"Number\", \"Number\")] [MapIgnore(\"Rest\")] public partial CatDto One(Cat c); [MapProperty(\"Number\", \"Number\")] public partial DogDto Two(Dog d);", mode),
                        "new M().Map(new Home()).In")));
            }
        }

        /// <summary>Without the option too, a member of a case that nothing fills is reported with the ignore for the pair of the case.</summary>
        [Fact]
        public void A_member_of_a_case_without_a_source_is_reported_with_the_ignore_for_its_pair()
        {
            const string wings = "public class Bird { } public class BirdDto { public int Wing { get; set; } } public union Any(Bird, Dog); public union AnyDto(BirdDto, DogDto); ";
            const string map = "public partial class M { [MapDerivedType<Bird, BirdDto>] [MapDerivedType<Dog, DogDto>] public partial AnyDto Map(Any p); }\n";

            Assert.Equal("DWARF001 Destination member 'Wing' of 'BirdDto' has no matching source member; map it or write [MapIgnore<BirdDto>(\"Wing\")] on the mapper class, where it holds for every map into 'BirdDto'",
                Reported(Pets + wings + "[DwarfMapper] " + map));
            Roslyn512Harness.CompilesClean(Pets + wings + "[DwarfMapper] [MapIgnore<BirdDto>(\"Wing\")] " + map);
        }
    }
}
