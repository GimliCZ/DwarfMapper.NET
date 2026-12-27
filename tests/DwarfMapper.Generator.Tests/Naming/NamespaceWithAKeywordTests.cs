// SPDX-License-Identifier: GPL-2.0-only

using System.Globalization;
using Xunit;

namespace DwarfMapper.Generator.Tests.Naming
{
    /// <summary>
    ///     A namespace with a keyword in its name, <c>Shop.@event</c> (round 37, M-95). The compiler writes such a name with its
    ///     <c>@</c>, which the generated code needs. The generated file was named after it as well, no file of a generator may have
    ///     one in its name, and the generator ended (CS8785, a warning): no mapper of the project was generated.
    /// </summary>
    public class NamespaceWithAKeywordTests
    {
        private const string Types = """
                                     #nullable enable
                                     using DwarfMapper;
                                     using DwarfMapper.Extensions;
                                     namespace Demo { public class Town { public int Number { get; set; } = 7; } public class TownDto { public int Number { get; set; } } }
                                     namespace Demo { [DwarfMapper] public partial class Beside { public partial TownDto Map(Town town); } }

                                     """;

        [Theory]
        [InlineData("a mapper", "namespace Demo.@event { [DwarfMapper] public partial class M { public partial TownDto Map(Town town); } }", "new @event.M().Map(new Town()).Number")]
        [InlineData("a mapper in a class", "namespace Demo.@event { public partial class @class { [DwarfMapper] public partial class M { public partial TownDto Map(Town town); } } }", "new @event.@class.M().Map(new Town()).Number")]
        [InlineData("a type with its map", "namespace Demo.@event { [GenerateMap<Town, Place>] public class Place { public int Number { get; set; } } }", "new Town().ToPlace().Number")]
        [InlineData("a namespace that is a keyword", "namespace @event { [DwarfMapper] public partial class M { public partial Demo.TownDto Map(Demo.Town town); } }", "new @event.M().Map(new Town()).Number")]
        public void It_is_generated_as_in_any_namespace(string what, string code, string read)
        {
            var answer = GeneratorTestHarness.RunProbe(Types + code + " namespace Demo { public static class Probe { public static string Run() => \"\" + " + read + " + new Beside().Map(new Town()).Number; } }");

            Assert.Equal((what, "77"), (what, answer));
        }

        [Fact]
        public void The_name_of_its_mapper_is_looked_up_there()
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(Types + "namespace Demo.@event { public class PlaceMapper; [GenerateMap<Town, Place>] public class Place { public int Number { get; set; } } }");

            Assert.Equal("the co-located mapping on 'Place' would generate a mapper named 'Demo.event.PlaceMapper', but a type with that name already exists — rename the existing type, " +
                         "or declare a [DwarfMapper] mapper class instead",
                Assert.Single(diagnostics, d => d.Id == "DWARF057").GetMessage(CultureInfo.InvariantCulture));
        }
    }
}
