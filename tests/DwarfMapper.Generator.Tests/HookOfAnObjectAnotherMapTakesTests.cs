// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     A map runs the hooks for its own types. An object of a derived type goes to the map of its base type, and a hook for the
    ///     derived type did not run for it: a value it blanks or fills was left as it was, and nothing said so (round 37, M-41).
    /// </summary>
    public class HookOfAnObjectAnotherMapTakesTests
    {
        private const string Types = """
                                     #nullable enable
                                     using System; using System.Collections.Generic; using System.Linq; using DwarfMapper;
                                     namespace Demo;
                                     public interface ITeam { }
                                     public class TeamBase { public string Name { get; set; } = "n"; }
                                     public class Team : TeamBase, ITeam { }
                                     public class TeamDto { public string Name { get; set; } = ""; }
                                     public class SpecialDto : TeamDto { }
                                     public class Club { public Team Held { get; set; } = new(); }
                                     public class ClubDto { public TeamDto Held { get; set; } = null!; }
                                     public class Union { public List<Team> Listed { get; set; } = new() { new() }; public Dictionary<string, Team> ByName { get; set; } = new() { ["a"] = new() }; public Team? Held { get; set; } }
                                     public record UnionDto(TeamDto? Held) { public List<TeamDto> Listed { get; set; } = null!; public Dictionary<string, TeamDto> ByName { get; set; } = null!; }

                                     """;

        private static readonly string[] Modes = ["", "(ReferenceHandling = ReferenceHandlingStrategy.Preserve)", "(OnCycle = OnCycleStrategy.SetNull)"];

        private const string Wide = "public partial TeamDto Map(TeamBase t); ";
        private const string InClub = "public partial ClubDto Map(Club c); ";
        private const string Mark = "[AfterMap] private void Mark(Team t, TeamDto d) => d.Name += \"!\"; ";
        private const string Check = "[BeforeMap] private void Check(Team t) => t.Name += \"?\"; ";

        private static string Said(string kind, string hook, string map, string runs = "TeamBase", string from = "Team", string to = "TeamDto")
        {
            return $"DWARF123 Warning: {kind} method '{hook}' does not run where {ReportText.One(from)} becomes {ReportText.One(to)} inside another map: '{map}' does that, and it runs the hooks for {ReportText.One(runs)}; " +
                   $"declare a map for exactly '{from}' to '{to}', or let the hook take {ReportText.One(runs)}";
        }

        [Theory]
        [InlineData("a member", InClub)]
        [InlineData("a list, a dictionary and a constructor", "public partial UnionDto Map(Union u); ")]
        [InlineData("an object that is updated", "public partial void Map(Club c, ClubDto d); ")]
        [InlineData("a map of a list", "public partial List<TeamDto> Map(List<Team> all); ")]
        [InlineData("a span", "public partial void Map(ReadOnlySpan<Team> s, Span<TeamDto> d); ")]
        [InlineData("a stream", "public partial IAsyncEnumerable<TeamDto> Map(IAsyncEnumerable<Team> s); ")]
        [InlineData("an arm of a dispatch", "[MapDerivedType<Team, TeamDto>] public partial object Any(object o); ")]
        // One hook is one report, however many objects it does not run for.
        [InlineData("several maps", InClub + "public partial UnionDto Map(Union u); public partial void Map(Club c, ClubDto d); public partial List<TeamDto> Map(List<Team> all); ")]
        public void It_is_reported_wherever_the_object_is_met(string where, string maps)
        {
            foreach (var mode in Modes)
            {
                Assert.Equal([(where, mode, Said("[AfterMap]", "Mark(Team, TeamDto)", "Map(TeamBase)")), (where, mode, Said("[BeforeMap]", "Check(Team)", "Map(TeamBase)"))],
                    Reported(maps + Wide + Check + Mark, mode).Select(r => (where, mode, r)));
                Assert.Equal([(where, mode, Said("[AfterMap]", "Mark(Team, TeamDto)", "Map(TeamBase)"))], Reported(maps + Mark, mode, "[GenerateMap<TeamBase, TeamDto>] ").Select(r => (where, mode, r)));
            }
        }

        /// <summary>Whatever another map is for, a type it does not take is the hook's own.</summary>
        [Theory]
        // An interface the object has and the type that the map takes has not.
        [InlineData(InClub + Wide + "[BeforeMap] private void Check(ITeam t) { }", "[BeforeMap]", "Check(ITeam)", "Map(TeamBase)", "TeamBase")]
        [InlineData(InClub + "[MapIgnore(\"Name\")] public partial TeamDto Map(ITeam t); " + Check, "[BeforeMap]", "Check(Team)", "Map(ITeam)", "ITeam")]
        [InlineData(InClub + "public partial SpecialDto Make(TeamBase t); " + Mark, "[AfterMap]", "Mark(Team, TeamDto)", "Make(TeamBase)", "TeamBase")]
        [InlineData(InClub + "[MapDerivedType<TeamBase, TeamDto>] public partial TeamDto Any(TeamBase t); " + Mark, "[AfterMap]", "Mark(Team, TeamDto)", "Any(TeamBase)", "TeamBase")]
        public void It_names_the_map_that_does_it(string members, string kind, string hook, string map, string runs)
        {
            foreach (var mode in Modes) Assert.Equal([(mode, Said(kind, hook, map, runs))], Reported(members, mode).Select(r => (mode, r)));
        }

        /// <summary>An optional value is an object of its type to the hook, on either side.</summary>
        [Fact]
        public void One_for_what_an_optional_value_holds_is_reported_as_well()
        {
            const string Values = " } public struct Seat : ITeam { public string Name { get; set; } } public struct SeatDto { public string Name { get; set; } } public class In { public ";
            Assert.Equal([Said("[AfterMap]", "Mark(Seat, TeamDto)", "Map(ITeam)", "ITeam", "Seat")],
                Reported("public partial Out Map(In i); [MapIgnore(\"Name\")] public partial TeamDto Map(ITeam t); [AfterMap] private void Mark(Seat t, TeamDto d) { }" +
                         Values + "Seat? One { get; set; } } public class Out { public TeamDto? One { get; set; }", ""));
            Assert.Equal([Said("[AfterMap]", "Mark(Team, SeatDto)", "Map(TeamBase)", to: "SeatDto")],
                Reported("public partial Out Map(In i); public partial SeatDto Map(TeamBase t); [AfterMap] private void Mark(Team t, ref SeatDto d) { }" +
                         Values + "Team One { get; set; } = new(); } public class Out { public SeatDto? One { get; set; }", ""));
        }

        /// <summary>A hook that runs is not reported, and it runs for each object once.</summary>
        [Theory]
        [InlineData("no other map", InClub + Check + Mark, "n?!")]
        [InlineData("a map for exactly the types", InClub + Wide + "public partial TeamDto Own(Team t); " + Check + Mark, "n?!")]
        [InlineData("a hook that takes what the map takes", InClub + Wide + "[AfterMap] private void Mark(TeamBase t, TeamDto d) => d.Name += \"!\"; ", "n!")]
        [InlineData("a hook that takes any object", InClub + Wide + "[AfterMap] private void Mark(object t, TeamDto d) => d.Name += \"!\"; ", "n!")]
        [InlineData("a hook that takes the target alone", InClub + Wide + "[AfterMap] private void Mark(TeamDto d) => d.Name += \"!\"; ", "n!")]
        [InlineData("a hook for another target", InClub + Wide + "[AfterMap] private void Mark(Team t, SpecialDto d) => d.Name += \"!\"; ", "n")]
        [InlineData("a dispatch with an arm for the types", InClub + "[MapDerivedType<Team, TeamDto>] [MapDerivedType<TeamBase, SpecialDto>] public partial TeamDto Any(TeamBase t); " + Check + Mark, "n?!")]
        // What a method written by hand makes of the object is its author's.
        [InlineData("a method written by hand", InClub + "private static TeamDto Make(TeamBase t) => new() { Name = \"made\" }; " + Check + Mark, "made")]
        public void One_that_runs_or_has_nothing_to_run_for_is_not_reported(string what, string members, string expected)
        {
            foreach (var mode in Modes)
            {
                Assert.Equal((what, mode, ""), (what, mode, string.Join("|", Reported(members, mode))));
                Assert.Equal((what, mode, expected), (what, mode, GeneratorTestHarness.RunProbe(Types + "[DwarfMapper" + mode + "] public partial class M { " + members + " } public static class Probe { public static string Run() => new M().Map(new Club()).Held.Name; }")));
            }
        }

        /// <summary>The member says itself which map makes it. (Under <c>Preserve</c> none can be named for an object, DWARF032.)</summary>
        [Theory]
        [InlineData("")]
        [InlineData("(OnCycle = OnCycleStrategy.SetNull)")]
        public void One_that_a_map_named_with_Use_passes_over_is_not_reported(string mode)
        {
            Assert.Empty(Reported("[MapProperty(\"Held\", \"Held\", Use = nameof(Named))] public partial ClubDto Map(Club c); public partial TeamDto Named(TeamBase t); " + Check + Mark, mode));
        }

        /// <summary>The report stands at the hook, which is what does not run.</summary>
        [Fact]
        public void It_stands_at_the_hook()
        {
            var source = Types + "[DwarfMapper] public partial class M { " + InClub + Wide + Mark + " }";

            Assert.StartsWith("Mark(Team t", source[Assert.Single(GeneratorAssert.Reports(source, "DWARF123")).Location.SourceSpan.Start..], StringComparison.Ordinal);
        }

        private static string[] Reported(string members, string mode, string onClass = "")
        {
            return GeneratorTestHarness.Run(Types + "[DwarfMapper" + mode + "] " + onClass + "public partial class M { " + members + " }").Diagnostics
                                       .Where(d => d.Id == "DWARF123" || d.Severity == DiagnosticSeverity.Error)
                                       .Select(d => d.Id + " " + d.Severity + ": " + d.GetMessage(CultureInfo.InvariantCulture))
                                       .Order(StringComparer.Ordinal)
                                       .ToArray();
        }
    }
}
