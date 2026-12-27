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
    ///     A declared map takes whatever derives from its source, and what it makes is good wherever a base type of it is asked for,
    ///     so an object of such a pair goes to it, with all that it says. That held by default alone: under <c>Preserve</c> and under
    ///     <c>SetNull</c> the pair had a map made for exactly its types, a query wrote it out by its names, and so did a flattened
    ///     graph, in every mode. None of them said that the declared map was passed over (round 37, M-41).
    /// </summary>
    public class DeclaredMapOfABaseTypeTests
    {
        private const string Said = "[MapIgnore(\"Extra\")] [MapProperty(\"Full\", \"Name\")] [MapValue(\"Fixed\", \"v\")] ";

        private const string Members = "public string Name { get; set; } = \"n\"; public string Full { get; set; } = \"f\"; public string Extra { get; set; } = \"e\"; ";

        // An object that holds one of the pair, for a query.
        private const string Asked = " public class TeamDto { public string Name { get; set; } = \"x\"; public string Extra { get; set; } = \"x\"; } " +
                                     "public class Club { public Team Held { get; set; } = new(); } public class ClubDto { public TeamDto Held { get; set; } = null!; } ";

        // A graph of them, flattened.
        private const string Nodes = "public class TeamBase : ITeam { " + Members + "} public class Team : TeamBase { public List<Team> Next { get; set; } = new(); } " +
                                     "public class TeamDto { public string Name { get; set; } = \"x\"; public string Extra { get; set; } = \"x\"; } " +
                                     "public class Club { public List<Team> Roots { get; set; } = new() { new() }; } public class ClubDto { public List<TeamDto> All { get; set; } = null!; } ";

        private const string Dto = "public class TeamDto { public string Name { get; set; } = \"x\"; public string Extra { get; set; } = \"x\"; public string Fixed { get; set; } = \"x\"; } ";

        // The types of the pair, and the map that takes it.
        private static readonly Dictionary<string, (string Types, string Map, string ClassLevel)> Shapes = new(StringComparer.Ordinal)
        {
            ["a base class of the source"] = ("public class TeamBase { " + Members + "} public class Team : TeamBase { } " + Dto, Said + "public partial TeamDto Map(TeamBase t);", ""),
            ["an abstract base class"] = ("public abstract class TeamBase { " + Members + "} public class Team : TeamBase { } " + Dto, Said + "public partial TeamDto Map(TeamBase t);", ""),
            ["an interface of the source"] =
                ("public interface ITeam { string Name { get; } string Full { get; } string Extra { get; } } public class Team : ITeam { " + Members + "} " + Dto, Said + "public partial TeamDto Map(ITeam t);", ""),
            ["an interface of a struct"] =
                ("public interface ITeam { string Name { get; } string Full { get; } string Extra { get; } } public struct Team : ITeam { public Team() { } " + Members + "} " + Dto, Said + "public partial TeamDto Map(ITeam t);", ""),
            ["a type derived from the target"] =
                ("public class Team { " + Members + "} public class SpecialDto : TeamDto { } " + Dto, Said + "public partial SpecialDto Map(Team t);", ""),
            ["a pair of the class"] =
                ("public class TeamBase { " + Members + "} public class Team : TeamBase { } " + Dto, "",
                    "[GenerateMap<TeamBase, TeamDto>] [MapIgnore<TeamDto>(\"Extra\")] [MapProperty<TeamBase, TeamDto>(\"Full\", \"Name\")] [MapValue<TeamDto>(\"Fixed\", \"v\")] ")
        };

        private static readonly string[] Modes = ["", "ReferenceHandling = ReferenceHandlingStrategy.Preserve", "OnCycle = OnCycleStrategy.SetNull"];

        public static TheoryData<string, string> EveryShapeInEveryMode()
        {
            var data = new TheoryData<string, string>();
            foreach (var shape in Shapes.Keys)
            foreach (var mode in Modes)
                data.Add(shape, mode);
            return data;
        }

        public static TheoryData<string> EveryShape()
        {
            var data = new TheoryData<string>();
            foreach (var shape in Shapes.Keys) data.Add(shape);
            return data;
        }

        [Theory]
        [MemberData(nameof(EveryShapeInEveryMode))]
        public void An_object_goes_to_the_map_that_takes_it_in_every_mode(string shape, string mode)
        {
            // Only a class can be the source of an arm.
            var arm = shape == "an interface of a struct" ? "" : "[MapDerivedType<Team, TeamDto>] ";
            Assert.Equal("member f x v|constructor f x v|list f x v|array f x v|list of lists f x v|dictionary f x v|updated f x v|arm f x v", Run(shape, mode,
                """
                public class Club
                {
                    public Team Held { get; set; } = new();
                    public List<Team> Listed { get; set; } = new() { new() };
                    public Team[] Array { get; set; } = [new()];
                    public List<List<Team>> Nested { get; set; } = new() { new() { new() } };
                    public Dictionary<string, Team> ByName { get; set; } = new() { ["a"] = new() };
                }
                public class ClubDto
                {
                    public TeamDto Held { get; set; } = null!;
                    public List<TeamDto> Listed { get; set; } = null!;
                    public TeamDto[] Array { get; set; } = null!;
                    public List<List<TeamDto>> Nested { get; set; } = null!;
                    public Dictionary<string, TeamDto> ByName { get; set; } = null!;
                }
                public record HeldDto(TeamDto Held);
                """,
                "public partial ClubDto Map(Club c); public partial HeldDto Hold(Club c); public partial void Update(Club c, ClubDto d); " + arm + "[MapDerivedType<Club, HeldDto>] public partial object Any(object o);",
                """
                var d = new M().Map(new Club());
                var u = new ClubDto();
                new M().Update(new Club(), u);
                return string.Join("|", "member " + Told(d.Held), "constructor " + Told(new M().Hold(new Club()).Held), "list " + Told(d.Listed[0]), "array " + Told(d.Array[0]),
                    "list of lists " + Told(d.Nested[0][0]), "dictionary " + Told(d.ByName["a"]), "updated " + Told(u.Held), "arm " +
                """ + (arm.Length > 0 ? "Told((TeamDto)new M().Any(new Team())));" : "Told(((HeldDto)new M().Any(new Club())).Held));")));
        }

        /// <summary>What a query writes out is what the map would have made, where it meets the pair in an object and where in a list.</summary>
        [Theory]
        [MemberData(nameof(EveryShape))]
        public void A_query_writes_out_what_the_map_that_takes_the_object_says(string shape)
        {
            Assert.Equal("f x v|f x v|f x v", Run(shape, "",
                "public class Club { public Team Held { get; set; } = new(); public List<Team> Listed { get; set; } = new() { new() }; } public record ClubDto(TeamDto Held) { public List<TeamDto> Listed { get; set; } = null!; } " +
                "public class Union { public Club Club { get; set; } = new(); } public class UnionDto { public ClubDto Club { get; set; } = null!; }",
                "public partial IQueryable<ClubDto> Project(IQueryable<Club> q); public partial IQueryable<UnionDto> Join(IQueryable<Union> q);",
                "var d = new M().Project(new[] { new Club() }.AsQueryable()).Single(); return Told(d.Held) + \"|\" + Told(d.Listed[0]) + \"|\" + Told(new M().Join(new[] { new Union() }.AsQueryable()).Single().Club.Held);"));
        }

        [Fact]
        public void A_query_makes_the_type_that_the_map_makes()
        {
            Assert.Equal("SpecialDto", Run("a type derived from the target", "",
                "public class Club { public Team Held { get; set; } = new(); } public class ClubDto { public TeamDto Held { get; set; } = null!; }",
                "public partial IQueryable<ClubDto> Project(IQueryable<Club> q);",
                "return new M().Project(new[] { new Club() }.AsQueryable()).Single().Held.GetType().Name;"));
        }

        /// <summary>It is given as what the member holds, as <c>.Map</c> gives it: a constructor that takes the narrower type is another one.</summary>
        [Theory]
        [InlineData("Team", "TeamDto", "SpecialDto")]
        [InlineData("Team?", "TeamDto?", "SpecialDto?")]
        public void What_a_query_makes_goes_to_the_constructor_that_was_chosen(string held, string takes, string narrower)
        {
            Assert.Equal("held held", Run("a type derived from the target", "",
                "public class Club { public " + held + " Held { get; set; } = new(); } " +
                "public class ClubDto { private readonly string _by; [DwarfMapperConstructor] public ClubDto(" + takes + " held) { _by = \"held\"; } public ClubDto(" + narrower + " other) { _by = \"other\"; } public string By() => _by; }",
                "public partial ClubDto Map(Club c); public partial IQueryable<ClubDto> Project(IQueryable<Club> q);",
                "return new M().Map(new Club()).By() + \" \" + new M().Project(new[] { new Club() }.AsQueryable()).Single().By();"));
        }

        /// <summary>The map for exactly the types is the pair's, whatever else takes them.</summary>
        [Fact]
        public void A_query_goes_by_the_map_for_exactly_the_types_first()
        {
            Assert.Equal("n e x", Run("a base class of the source", "",
                "public class Club { public Team Held { get; set; } = new(); } public class ClubDto { public TeamDto Held { get; set; } = null!; }",
                "public partial IQueryable<ClubDto> Project(IQueryable<Club> q); [MapIgnore(\"Fixed\")] public partial TeamDto Exactly(Team t);",
                "return Told(new M().Project(new[] { new Club() }.AsQueryable()).Single().Held);"));
        }

        /// <summary>The map reads its own type's members, which the type of the object can hide or implement out of sight.</summary>
        [Theory]
        [InlineData("public class TeamBase { public string Name { get; set; } = \"n\"; public string Extra { get; set; } = \"e\"; } public class Team : TeamBase { public new string Name { get; set; } = \"hides\"; }", "TeamBase")]
        [InlineData("public interface ITeam { string Name { get; } string Extra { get; } } public class Team : ITeam { string ITeam.Name => \"n\"; string ITeam.Extra => \"e\"; public string Name { get; set; } = \"its own\"; }", "ITeam")]
        public void A_query_reads_what_the_map_that_takes_the_object_reads(string types, string taken)
        {
            Assert.Equal("n x|n x", RunSource(types + Asked +
                                              "[DwarfMapper] public partial class M { public partial ClubDto Map(Club c); public partial IQueryable<ClubDto> Project(IQueryable<Club> q); [MapIgnore(\"Extra\")] public partial TeamDto Map(" + taken + " t); }",
                "var d = new M().Project(new[] { new Club() }.AsQueryable()).Single().Held; var e = new M().Map(new Club()).Held; return d.Name + \" \" + d.Extra + \"|\" + e.Name + \" \" + e.Extra;"));
        }

        /// <summary>A null stays one, and what is written for it compiles without a warning.</summary>
        [Theory]
        [InlineData("public class TeamBase { § } public class Team : TeamBase { }", "TeamDto Map(TeamBase t)")]
        [InlineData("public interface ITeam { string Name { get; } } public class Team : ITeam { § }", "TeamDto Map(ITeam t)")]
        [InlineData("public interface ITeam { string Name { get; } } public struct Team : ITeam { public Team() { } § }", "TeamDto Map(ITeam t)")]
        [InlineData("public class Team { § } public class SpecialDto : TeamDto { }", "SpecialDto Map(Team t)")]
        public void A_query_keeps_a_null_that_the_map_would_not_be_given(string types, string map)
        {
            ArgumentNullException.ThrowIfNull(types);
            Assert.Equal("True n x", RunSource(types.Replace("§", Members, StringComparison.Ordinal) +
                                               " public class TeamDto { public string Name { get; set; } = \"x\"; public string Extra { get; set; } = \"x\"; } public class Club { public Team? Held { get; set; } } public class ClubDto { public TeamDto? Held { get; set; } } " +
                                               "[DwarfMapper] public partial class M { public partial IQueryable<ClubDto> Project(IQueryable<Club> q); [MapIgnore(\"Extra\")] public partial " + map + "; }",
                "var d = new M().Project(new[] { new Club(), new Club { Held = new Team() } }.AsQueryable()).ToList(); return (d[0].Held is null) + \" \" + d[1].Held!.Name + \" \" + d[1].Held!.Extra;"));
        }

        /// <summary>Two queries stand to each other as two maps do.</summary>
        [Fact]
        public void A_query_writes_out_what_another_query_that_takes_the_object_says()
        {
            Assert.Equal("n x", RunSource("public class TeamBase { " + Members + "} public class Team : TeamBase { }" + Asked +
                                          "[DwarfMapper] public partial class M { public partial IQueryable<ClubDto> Project(IQueryable<Club> q); [MapIgnore(\"Extra\")] public partial IQueryable<TeamDto> Teams(IQueryable<TeamBase> q); }",
                "var d = new M().Project(new[] { new Club() }.AsQueryable()).Single().Held; return d.Name + \" \" + d.Extra;"));
        }

        /// <summary>
        ///     A map that a member names with <c>Use</c> is that member's, and what a dispatch makes of an object is for its arms to say, so a query that is
        ///     declared for the two types goes by none of what stands on it.
        /// </summary>
        [Theory]
        [InlineData("public class Other { public Team Held { get; set; } = new(); } public class OtherDto { public TeamDto Held { get; set; } = null!; } ",
            "[MapProperty(\"Held\", \"Held\", Use = nameof(Special))] public partial OtherDto Map(Other o); [MapIgnore(\"Extra\")] public partial TeamDto Special(TeamBase t);")]
        [InlineData("public class SpecialDto : TeamDto { } ", "[MapIgnore(\"Extra\")] [MapDerivedType<TeamBase, TeamDto>] [MapDerivedType<Team, SpecialDto>] public partial TeamDto Any(TeamBase t); public partial IQueryable<TeamDto> Teams(IQueryable<Team> q);")]
        public void A_query_does_not_go_by_a_map_that_is_for_something_else(string types, string maps)
        {
            Assert.Equal("n e TeamDto", RunSource("public class TeamBase { " + Members + "} public class Team : TeamBase { }" + Asked + types +
                                                  "[DwarfMapper] public partial class M { public partial IQueryable<ClubDto> Project(IQueryable<Club> q); " + maps + " }",
                "var d = new M().Project(new[] { new Club() }.AsQueryable()).Single().Held; return d.Name + \" \" + d.Extra + \" \" + d.GetType().Name;"));
        }

        /// <summary>Which of two is meant, a query cannot tell, as <c>.Map</c> cannot (DWARF013).</summary>
        [Fact]
        public void A_query_that_more_than_one_map_would_take_the_object_of_is_refused()
        {
            const string types = "public interface ITeam { string Name { get; } } public class TeamBase { public string Name { get; set; } = \"n\"; } public class Team : TeamBase, ITeam { } " +
                                 "public class TeamDto { public string Name { get; set; } = \"x\"; } public class Club { public Team Held { get; set; } = new(); } public class ClubDto { public TeamDto Held { get; set; } = null!; } ";
            const string maps = "[DwarfMapper] public partial class M { public partial IQueryable<ClubDto> Project(IQueryable<Club> q); [MapIgnore(\"Name\")] public partial TeamDto Map(TeamBase t); public partial TeamDto Map(ITeam t); § }";

            Assert.Equal(["DWARF028: Projection member 'Held' cannot be translated to SQL: 'Team' to 'TeamDto' has no map of its own, and more than one takes it: 'TeamBase' to 'TeamDto' and " +
                          "'ITeam' to 'TeamDto'; declare a query or a map for exactly these types."],
                Errors(types + maps.Replace("§", "", StringComparison.Ordinal)));
            Assert.Empty(Errors(types + maps.Replace("§", "public partial TeamDto Map(Team t);", StringComparison.Ordinal)));

            // Two that take the same object and make different ones of it are two as well.
            const string otherwise = "[DwarfMapper] public partial class M { public partial IQueryable<ClubDto> Project(IQueryable<Club> q); public partial NearDto Near(TeamBase t); public partial FarDto Far(TeamBase t); }";
            Assert.Equal(["DWARF028: Projection member 'Held' cannot be translated to SQL: 'Team' to 'TeamDto' has no map of its own, and more than one takes it: 'TeamBase' to 'NearDto' and " +
                          "'TeamBase' to 'FarDto'; declare a query or a map for exactly these types."],
                Errors(types + "public class NearDto : TeamDto { } public class FarDto : TeamDto { } " + otherwise));
        }

        /// <summary>What a map gives its members holds for no node (it is reported), but what it leaves out does.</summary>
        [Theory]
        [InlineData("public class TeamBase { § } public class Team : TeamBase { # }", "TeamDto Map(TeamBase t)")]
        [InlineData("public abstract class TeamBase { § } public class Team : TeamBase { # }", "TeamDto Map(TeamBase t)")]
        [InlineData("public interface ITeam { string Extra { get; } } public class Team : ITeam { § # }", "TeamDto Map(ITeam t)")]
        [InlineData("public class SpecialDto : TeamDto { } public class Team { § # }", "SpecialDto Map(Team t)")]
        public void A_node_of_a_flattened_graph_leaves_out_what_the_map_that_takes_it_leaves_out(string types, string map)
        {
            ArgumentNullException.ThrowIfNull(types);
            Assert.Equal("n x", RunSource(types.Replace("§", Members, StringComparison.Ordinal).Replace("#", "public List<Team> Next { get; set; } = new();", StringComparison.Ordinal) +
                                          " public class TeamDto { public string Name { get; set; } = \"x\"; public string Extra { get; set; } = \"x\"; } " +
                                          "public class Club { public List<Team> Roots { get; set; } = new() { new() }; } public class ClubDto { public List<TeamDto> All { get; set; } = null!; } " +
                                          "[DwarfMapper] public partial class M { [FlattenGraph(\"Roots\", \"All\")] public partial ClubDto Map(Club c); [MapIgnore(\"Extra\")] [MapProperty(\"Extra\", \"Name\")] public partial " + map + "; }",
                "var d = new M().Map(new Club()).All[0]; return d.Name + \" \" + d.Extra;"));
        }

        /// <summary>A pair of the class is a map like any other, and what the class leaves out of every one of the asked type stays out as well.</summary>
        [Theory]
        [InlineData("[GenerateMap<Team, SpecialDto>] [MapIgnore<SpecialDto>(\"Extra\")] ", "", "n x")]
        [InlineData("[MapIgnore<TeamDto>(\"Name\")] ", "[MapIgnore(\"Extra\")] public partial SpecialDto Map(Team t);", "x x")]
        [InlineData("[GenerateMap<Team, SpecialDto>] [MapIgnore<SpecialDto>(\"Extra\")] ", "public partial TeamDto Exactly(Team t);", "n e")]
        // A query writes its objects out itself, and speaks for no other map.
        [InlineData("[MapIgnore<SpecialDto>(\"Extra\")] ", "public partial IQueryable<SpecialDto> Asked(IQueryable<Team> q);", "n e")]
        public void A_node_goes_by_what_the_class_says_of_the_pair_that_takes_it(string classLevel, string maps, string expected)
        {
            Assert.Equal(expected, RunSource("public interface ITeam { } " + Nodes + "public class SpecialDto : TeamDto { } [DwarfMapper] " + classLevel + "public partial class M { [FlattenGraph(\"Roots\", \"All\")] public partial ClubDto Map(Club c); " + maps + " }",
                "var d = new M().Map(new Club()).All[0]; return d.Name + \" \" + d.Extra;"));
        }

        [Fact]
        public void A_node_that_two_maps_would_take_and_make_otherwise_is_refused()
        {
            Assert.Equal(["DWARF034: [FlattenGraph] makes a 'TeamDto' of each 'Team', for which the mapper has two maps that differ: 'Shown(ITeam)' leaves out 'Name' and 'Map(TeamBase)' does not; " +
                          "let the two agree on it, or flatten the graph in a mapper of its own, with [MapIgnore<TeamDto>(\"Name\")] if its nodes are to leave it out"],
                Errors("public interface ITeam { string Name { get; } } " + Nodes +
                       "[DwarfMapper] public partial class M { [FlattenGraph(\"Roots\", \"All\")] public partial ClubDto Map(Club c); [MapIgnore(\"Extra\")] public partial TeamDto Map(TeamBase t); " +
                       "[MapIgnore(\"Extra\")] [MapIgnore(\"Name\")] public partial TeamDto Shown(ITeam t); }"));
        }

        // ── one object, and one that leads back to itself ──────────────────────────────────────────────────────

        private const string Graph = """
                                     public class TeamBase { public string Name { get; set; } = "n"; public string Extra { get; set; } = "e"; public Team? Next { get; set; } public List<Team> Others { get; set; } = new(); }
                                     public class Team : TeamBase { }
                                     public class TeamDto { public string Name { get; set; } = "x"; public string Extra { get; set; } = "x"; public TeamDto? Next { get; set; } public List<TeamDto> Others { get; set; } = new(); }
                                     public class Club { public Team Held { get; set; } = null!; public Team Again { get; set; } = null!; public List<Team> Listed { get; set; } = new(); public Dictionary<string, Team> ByName { get; set; } = new(); }
                                     public class ClubDto { public TeamDto Held { get; set; } = null!; public TeamDto Again { get; set; } = null!; public List<TeamDto> Listed { get; set; } = new(); public Dictionary<string, TeamDto> ByName { get; set; } = new(); }

                                     """;

        [Fact]
        public void One_object_stays_one_under_Preserve_wherever_the_map_takes_it()
        {
            Assert.Equal("n x True True True True True", RunSource(Graph +
                                                                   "[DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)] public partial class M { public partial ClubDto Map(Club c); [MapIgnore(\"Extra\")] public partial TeamDto Map(TeamBase t); }",
                "var t = new Team(); t.Next = t; t.Others.Add(t); var d = new M().Map(new Club { Held = t, Again = t, Listed = { t }, ByName = { [\"a\"] = t } }); " +
                "return d.Held.Name + \" \" + d.Held.Extra + \" \" + ReferenceEquals(d.Held, d.Again) + \" \" + ReferenceEquals(d.Held, d.Listed[0]) + \" \" + ReferenceEquals(d.Held, d.ByName[\"a\"]) + \" \" + ReferenceEquals(d.Held, d.Held.Next) + \" \" + ReferenceEquals(d.Held, d.Held.Others[0]);"));
        }

        [Fact]
        public void A_way_back_is_cut_under_SetNull_wherever_the_map_takes_it()
        {
            Assert.Equal("n x x True 0", RunSource(Graph +
                                                 "[DwarfMapper(OnCycle = OnCycleStrategy.SetNull)] public partial class M { public partial ClubDto Map(Club c); [MapIgnore(\"Extra\")] public partial TeamDto Map(TeamBase t); }",
                "var t = new Team(); var u = new Team { Next = t }; t.Next = u; t.Others.Add(t); var d = new M().Map(new Club { Held = t, Again = t }); " +
                "return d.Held.Name + \" \" + d.Held.Extra + \" \" + d.Held.Next!.Extra + \" \" + (d.Held.Next.Next is null) + \" \" + d.Held.Others.Count(o => o is not null);"));
        }

        /// <summary>A chain that is no cycle and too deep is refused by the same bound as one of exactly the map's type.</summary>
        [Fact]
        public void The_depth_is_counted_through_the_map_that_takes_the_object()
        {
            Assert.Equal("DwarfMappingDepthException", RunSource(Graph +
                                                                 "[DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve, MaxDepth = 20)] public partial class M { public partial ClubDto Map(Club c); [MapIgnore(\"Extra\")] public partial TeamDto Map(TeamBase t); }",
                "var t = new Team(); for (var i = 0; i < 40; i++) t = new Team { Next = t }; try { new M().Map(new Club { Held = t }); return \"mapped\"; } catch (Exception e) { return e.GetType().Name; }"));
        }

        /// <summary>Structs that lie in memory as their targets do are copied as a block, but not past what the map says of them.</summary>
        [Theory]
        [InlineData("")]
        [InlineData("ReferenceHandling = ReferenceHandlingStrategy.Preserve")]
        [InlineData("OnCycle = OnCycleStrategy.SetNull")]
        public void A_block_of_structs_is_not_copied_past_the_map_that_takes_them(string mode)
        {
            Assert.Equal("1 0", RunSource(
                "public interface IPoint { int X { get; } int Y { get; } } public struct Point : IPoint { public int X { get; set; } public int Y { get; set; } } public struct PointDto { public int X { get; set; } public int Y { get; set; } } " +
                "public class Line { public Point[] Points { get; set; } = [new() { X = 1, Y = 2 }]; } public class LineDto { public PointDto[] Points { get; set; } = null!; } " +
                "[DwarfMapper(" + mode + ")] public partial class M { public partial LineDto Map(Line l); [MapIgnore(\"Y\")] public partial PointDto Map(IPoint p); }",
                "var d = new M().Map(new Line()).Points[0]; return d.X + \" \" + d.Y;"));
        }

        private static string Run(string shape, string mode, string types, string maps, string body)
        {
            var (pair, map, classLevel) = Shapes[shape];
            return RunSource(pair + types + " [DwarfMapper(" + mode + ")] " + classLevel + "public partial class M { " + maps + " " + map + " }", body);
        }

        private static string RunSource(string types, string body)
        {
            Assert.Empty(Errors(types));
            GeneratedCodeIsWarningFreeTests.AssertClean(Source(types, body), "a map of a base type");
            return GeneratorTestHarness.RunProbe(Source(types, body));
        }

        private static string Source(string types, string body)
        {
            var told = types.Contains("string Fixed", StringComparison.Ordinal) ? "static string Told(TeamDto d) => d.Name + \" \" + d.Extra + \" \" + d.Fixed;" : "";
            return "#nullable enable\nusing System; using System.Collections.Generic; using System.Linq; using DwarfMapper;\nnamespace Demo;\n" + types + "\npublic static class Probe { " + told +
                   " public static string Run() { " + body + " } }";
        }

        private static string[] Errors(string types)
        {
            return GeneratorTestHarness.Run(Source(types, "return \"\";")).Diagnostics
                                       .Where(d => d.Severity == DiagnosticSeverity.Error)
                                       .Select(d => d.Id + ": " + d.GetMessage(CultureInfo.InvariantCulture))
                                       .ToArray();
        }
    }
}
