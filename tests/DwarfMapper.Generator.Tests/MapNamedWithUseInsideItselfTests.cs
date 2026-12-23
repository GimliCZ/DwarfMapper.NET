// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     A map that a member names with <c>Use</c> is for that member and converts nothing else of its pair. What it maps
    ///     itself is another matter: an object of its own pair inside it follows its directives, as it does when nobody names it.
    ///     So does one inside any other map that is not what the rest of the mapper maps the pair by.
    /// </summary>
    /// <remarks>
    ///     Naming it took its directives from everything of the pair, itself included: <c>Short</c>, which leaves out a member,
    ///     left it out of the user it was called with and not out of the user's staff, because a member of another map named it
    ///     (round 37, M-39).
    /// </remarks>
    public class MapNamedWithUseInsideItselfTests
    {
        private const string Default = "";
        private const string SetNull = "OnCycle = OnCycleStrategy.SetNull";
        private const string Preserve = "ReferenceHandling = ReferenceHandlingStrategy.Preserve";

        private const string Short = "[MapIgnore(\"Dropped\")] public partial UserDto Short(User u);";
        private const string Open = "[MapProperty(\"One\", \"One\", Use = nameof(Short))] public partial TicketDto Open(Ticket t);";

        /// <summary>What <c>Of</c> writes of a user whose member was left out, there and in everyone inside, and of one whose member was mapped.</summary>
        private const string Without = "0: 0 0 0 0 0";
        private const string With = "5: 5 5 5 5 5";

        private const string Everything = "alone {Of(m.Short(Make()))}, one {Of(t.One)}, two {Of(t.Two)}, all {Of(t.All[0])}, lead {Of(t.Team.Lead)}";

        /// <summary>
        ///     A user that leads back to users in every way: through a list, a dictionary, an array, a list of lists and another
        ///     object. <c>Of</c> writes the member of the user and of each of them.
        /// </summary>
        private static string Source(string kind, string options, string maps, string read = Everything)
        {
            return $$"""
                #nullable disable
                using System; using System.Collections.Generic; using DwarfMapper; namespace Demo;
                public {{kind}} User    { public int Dropped { get; set; } public int Other { get; set; } public List<User> Staff { get; set; } public Dictionary<string, User> Named { get; set; } public User[] Row { get; set; } public List<List<User>> Rows { get; set; } public Team Team { get; set; } }
                public {{kind}} UserDto { public int Dropped { get; set; } public List<UserDto> Staff { get; set; } public Dictionary<string, UserDto> Named { get; set; } public UserDto[] Row { get; set; } public List<List<UserDto>> Rows { get; set; } public TeamDto Team { get; set; } }
                public class Team    { public User Lead { get; set; } }
                public class TeamDto { public UserDto Lead { get; set; } }
                public class Crowd    { public User Lead { get; set; } }
                public class CrowdDto { public UserDto Lead { get; set; } }
                public class Ticket    { public User One { get; set; } = Probe.Make(); public User Two { get; set; } = Probe.Make(); public List<User> All { get; set; } = new() { Probe.Make() }; public Team Team { get; set; } = new() { Lead = Probe.Make() }; }
                public class TicketDto { public UserDto One { get; set; } public UserDto Two { get; set; } public List<UserDto> All { get; set; } public TeamDto Team { get; set; } }
                [DwarfMapper({{options}})]
                public partial class M { {{maps}} }
                public static class Probe
                {
                    private static User Leaf() => new() { Dropped = 5, Other = 7, Staff = new(), Named = new(), Row = [], Rows = new(), Team = new() };
                    public static User Make() => new() { Dropped = 5, Other = 7, Staff = new() { Leaf() }, Named = new() { ["k"] = Leaf() }, Row = [Leaf()], Rows = new() { new() { Leaf() } }, Team = new() { Lead = Leaf() } };
                    private static string Of(UserDto d) => $"{d.Dropped}: {d.Staff[0].Dropped} {d.Named["k"].Dropped} {d.Row[0].Dropped} {d.Rows[0][0].Dropped} {d.Team.Lead.Dropped}";
                    public static string Run() { var m = new M(); var t = m.Open(new Ticket()); return $"{{read}}"; }
                }
                """;
        }

        private static string? Run(string source)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.Empty(errors);
            Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            return assembly?.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null) as string;
        }

        public static TheoryData<string, string> Kinds() => new() { { Default, "class" }, { Default, "struct" }, { SetNull, "class" }, { SetNull, "struct" } };

        [Theory]
        [MemberData(nameof(Kinds))]
        public void What_it_leaves_out_is_left_out_of_everything_it_maps_and_of_nothing_else(string options, string kind)
        {
            const string Expected = $"alone {Without}, one {Without}, two {With}, all {With}, lead {With}";
            Assert.Equal(Expected, Run(Source(kind, options, Short + Open)));
            // Whichever of the two maps a list of users first, the other one's is another list.
            Assert.Equal(Expected, Run(Source(kind, options, Open + Short)));
        }

        /// <summary>Each of two such maps follows its own directives, and everything else of the pair neither's.</summary>
        [Theory]
        [MemberData(nameof(Kinds))]
        public void Two_of_one_pair_are_told_apart(string options, string kind)
        {
            const string maps = Short + "[MapProperty(\"Other\", \"Dropped\")] public partial UserDto Brief(User u);" +
                                "[MapProperty(\"One\", \"One\", Use = nameof(Short))] [MapProperty(\"Two\", \"Two\", Use = nameof(Brief))] public partial TicketDto Open(Ticket t);";
            Assert.Equal($"alone {Without}, one {Without}, two 7: 7 7 7 7 7, all {With}, lead {With}", Run(Source(kind, options, maps)));
        }

        /// <summary>A map that no member names is the pair's, and is asked for the users inside too: naming one tells the two apart.</summary>
        [Theory]
        [MemberData(nameof(Kinds))]
        [InlineData(Preserve, "struct")]
        public void Beside_a_map_that_is_the_pairs_the_objects_inside_go_to_that_one(string options, string kind)
        {
            const string inside = "0: 5 5 5 5 5";
            Assert.Equal($"alone {inside}, one {inside}, two {With}, all {With}, lead {With}", Run(Source(kind, options, Short + Open + "public partial UserDto Whole(User u);")));
        }

        /// <summary>A pair with a map of its own is mapped as that map says, and knows nothing of the one it is reached from.</summary>
        [Theory]
        [MemberData(nameof(Kinds))]
        public void An_object_with_a_map_of_its_own_is_mapped_by_it(string options, string kind)
        {
            const string inside = "0: 0 0 0 0 5";
            Assert.Equal($"alone {inside}, one {inside}, two {With}, all {With}, lead {With}", Run(Source(kind, options, Short + Open + "public partial TeamDto Crew(Team t);")));
        }

        /// <summary>
        ///     A map that takes a parameter more is called by nobody but the user, so it is never the pair's map either: the users
        ///     inside the one it maps got none of its directives (round 37, M-42).
        /// </summary>
        [Theory]
        [MemberData(nameof(Kinds))]
        [InlineData(Preserve, "class")]
        [InlineData(Preserve, "struct")]
        public void What_a_map_with_a_parameter_more_leaves_out_is_left_out_of_everything_it_maps(string options, string kind)
        {
            const string maps = "[MapIgnore(\"Dropped\")] public partial UserDto Short(User u, int more); public partial TicketDto Open(Ticket t);";
            Assert.Equal($"alone {Without}, one {With}, all {With}", Run(Source(kind, options, maps, "alone {Of(m.Short(Make(), 1))}, one {Of(t.One)}, all {Of(t.All[0])}")));
        }

        /// <summary>The keys of a dictionary are mapped as its values are, and the two dictionaries are told apart by them as well.</summary>
        [Theory]
        [InlineData(Default)]
        [InlineData(SetNull)]
        public void A_dictionary_keyed_by_the_pair_is_another_dictionary_inside_it(string options)
        {
            var source = $$"""
                #nullable disable
                using System.Collections.Generic; using System.Linq; using DwarfMapper; namespace Demo;
                public class User    { public int Dropped { get; set; } = 5; public Dictionary<User, int> Ranks { get; set; } = new(); }
                public class UserDto { public int Dropped { get; set; } public Dictionary<UserDto, int> Ranks { get; set; } }
                public class Club    { public Dictionary<User, int> Ranks { get; set; } = new() { [new User()] = 1 }; }
                public class ClubDto { public Dictionary<UserDto, int> Ranks { get; set; } }
                [DwarfMapper({{options}})]
                public partial class M
                {
                    [MapIgnore("Dropped")] public partial UserDto Short(User u, int more);
                    public partial ClubDto Map(Club c);
                }
                public static class Probe
                {
                    public static string Run() { var m = new M(); return $"{m.Short(new User { Ranks = new() { [new User()] = 1 } }, 1).Ranks.Keys.Single().Dropped} {m.Map(new Club()).Ranks.Keys.Single().Dropped}"; }
                }
                """;
            Assert.Equal("0 5", Run(source));
        }

        /// <summary>What it says is about its own pair. One that shares the source with it or the target is another.</summary>
        [Fact]
        public void An_object_of_another_pair_inside_it_is_not_mapped_by_its_directives()
        {
            const string source = """
                #nullable disable
                using DwarfMapper; namespace Demo;
                public class User    { public int Dropped { get; set; } = 5; public Admin Boss { get; set; } public User Twin { get; set; } }
                public class Admin   { public int Dropped { get; set; } = 5; public Admin Boss { get; set; } public User Twin { get; set; } }
                public class UserDto { public int Dropped { get; set; } public UserDto Boss { get; set; } public CardDto Twin { get; set; } }
                public class CardDto { public int Dropped { get; set; } }
                [DwarfMapper]
                public partial class M { [MapIgnore("Dropped")] public partial UserDto Short(User u, int more); }
                public static class Probe
                {
                    public static string Run() { var d = new M().Short(new User { Boss = new Admin(), Twin = new User() }, 1); return $"{d.Dropped}, boss {d.Boss.Dropped}, twin {d.Twin.Dropped}"; }
                }
                """;
            Assert.Equal("0, boss 5, twin 5", Run(source));
        }

        /// <summary>A map is told from another by all it takes: these two have the name and the first parameter in common.</summary>
        [Theory]
        [MemberData(nameof(Kinds))]
        public void Two_overloads_of_one_pair_are_told_apart(string options, string kind)
        {
            const string more = "[MapProperty(\"Other\", \"Dropped\")] public partial UserDto Short(User u, int more);";
            Assert.Equal($"alone {Without}, more 7: 7 7 7 7 7, two {With}",
                Run(Source(kind, options, Short + more + Open, "alone {Of(m.Short(Make()))}, more {Of(m.Short(Make(), 1))}, two {Of(t.Two)}")));
        }

        /// <summary>
        ///     One map keeps one copy of an object, so where it meets the pair both inside such a map and outside, which copy it
        ///     keeps depends on what it reaches first. That is refused; when nothing else maps the pair there is one kind of copy.
        /// </summary>
        [Theory]
        [InlineData(Short, Open)]
        [InlineData(Open, Short)]
        // Where nothing but the member that names it leads to a user, and the users inside it lead to a map declared for a team.
        [InlineData(Short, "[MapIgnore(\"Two\")] [MapIgnore(\"All\")] [MapIgnore(\"Team\")]" + Open + "public partial TeamDto Crew(Team t);")]
        [InlineData("[MapIgnore(\"Dropped\")] public partial UserDto Short(User u, int more);", "public partial TeamDto Crew(Team t); public partial TicketDto Open(Ticket t);")]
        public void Where_an_object_has_one_copy_it_cannot_be_mapped_in_two_ways(string first, string second)
        {
            var source = Source("struct", Preserve, first + second);
            var refusal = Assert.Single(GeneratorTestHarness.Run(source, NullableContextOptions.Disable).Diagnostics, d => d.Id == "DWARF032");
            Assert.Equal(
                "What 'Short' says about 'User' holds for every 'User' inside the one it maps, and the rest of the mapper maps them otherwise. Under ReferenceHandling=Preserve one call keeps one " +
                "result for each object, so an object that is reached in both ways would get the result of whichever comes first. Write the directives for the pair, on the mapper class " +
                "([MapIgnore<UserDto>(...)], [MapProperty<User, UserDto>(...)]), or declare another method that maps 'User' to 'UserDto': those inside are mapped by it then.",
                refusal.GetMessage(CultureInfo.InvariantCulture));
            Assert.Equal("Short", source[refusal.Location.SourceSpan.Start..refusal.Location.SourceSpan.End]);
        }

        // A user is mapped by one of two helpers where Short takes a parameter more, and Crew leads from its own to the other.
        private const string Parameterized = " public partial UserDto Short(User u, int more); public partial TeamDto Crew(Team t); public partial TicketDto Open(Ticket t);";

        private const string AloneAndRest = "alone {Of(m.Short(Make(), 1))}, one {Of(t.One)}, lead {Of(t.Team.Lead)}";

        /// <summary>
        ///     What it says need not make a difference to a user. Then both ways give one result, and there is nothing to refuse: the
        ///     refusal hit every map with an attribute, whatever that says (round 37, E-22).
        /// </summary>
        [Theory]
        [InlineData("[MapIgnoreSource(\"Other\")]")]
        [InlineData("[MapProperty(\"Dropped\", \"Dropped\")]")]
        [InlineData("[MapProperty(\"Team\", \"Team\")] [MapProperty(\"Rows\", \"Rows\")]")]
        [InlineData("[AutoNest(true)]")]
        public void Where_an_object_has_one_copy_a_map_that_says_nothing_new_is_as_good_as_any(string directives)
        {
            Assert.Equal($"alone {With}, one {With}, two {With}, all {With}, lead {With}", Run(Source("struct", Preserve, directives + "public partial UserDto Short(User u);" + Open)));
            foreach (var kind in new[] { "class", "struct" })
                Assert.Equal($"alone {With}, one {With}, lead {With}", Run(Source(kind, Preserve, directives + Parameterized, AloneAndRest)));
        }

        /// <summary>A difference need not show in every user: a null, or a user a guard turns away, is enough of one.</summary>
        [Theory]
        [InlineData("[MapIgnore(\"Dropped\")]")]
        [InlineData("[MapProperty(\"Other\", \"Dropped\")]")]
        [InlineData("[MapProperty(\"Dropped\", \"Dropped\", When = nameof(Always))]")]
        [InlineData("[MapProperty(\"Dropped\", \"Dropped\", Use = nameof(Same))]")]
        [InlineData("[MapNullSkip]")]
        public void Where_an_object_has_one_copy_a_map_that_says_something_new_is_refused(string directives)
        {
            const string methods = " private static bool Always(User u) => true; private static int Same(int number) => number;";
            foreach (var kind in new[] { "class", "struct" })
            {
                var source = Source(kind, Preserve, directives + Parameterized + methods, AloneAndRest);
                var refusal = Assert.Single(GeneratorTestHarness.Run(source, NullableContextOptions.Disable).Diagnostics, d => d.Id == "DWARF032");
                Assert.StartsWith("What 'Short' says about 'User' holds for every 'User' inside the one it maps", refusal.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            }
        }

        /// <summary>What a constructor is given is compared as well as what is assigned.</summary>
        [Theory]
        [InlineData("[MapProperty(\"Dropped\", \"Dropped\")]", false)]
        [InlineData("[MapProperty(\"Other\", \"Dropped\")]", true)]
        public void Where_an_object_has_one_copy_a_constructors_argument_can_be_the_difference(string directives, bool refused)
        {
            var source = Source("class", Preserve, directives + Parameterized, AloneAndRest)
                .Replace("public class UserDto {", "public class UserDto { [DwarfMapperConstructor] public UserDto(int dropped) { Dropped = dropped; } public UserDto() { }", StringComparison.Ordinal);
            if (refused)
            {
                Assert.Single(GeneratorTestHarness.Run(source, NullableContextOptions.Disable).Diagnostics, d => d.Id == "DWARF032");
            }
            else
            {
                Assert.Equal($"alone {With}, one {With}, lead {With}", Run(source));
            }
        }

        /// <summary>One of the two ways may have been refused for a reason of its own. That is said, and nobody can tell what it would have done.</summary>
        [Fact]
        public void Where_an_object_has_one_copy_a_way_that_is_refused_is_not_compared()
        {
            var source = Source("class", Preserve, "[MapProperty(\"Other\", \"extra\")]" + Parameterized, AloneAndRest)
                .Replace("public class UserDto {", "public class UserDto { public UserDto(int extra) { }", StringComparison.Ordinal);
            var ids = GeneratorTestHarness.Run(source, NullableContextOptions.Disable).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).Distinct();
            Assert.Equal(["DWARF024"], ids);
        }

        /// <summary>The same where it is the way of the map itself that is refused: a team inside it leads to users in both.</summary>
        [Fact]
        public void Where_an_object_has_one_copy_a_way_of_its_own_that_is_refused_is_not_compared()
        {
            var source = $$"""
                #nullable disable
                using DwarfMapper; namespace Demo;
                public struct User    { public Pair Two { get; set; } public int Number { get; set; } }
                public struct UserDto { [DwarfMapperConstructor] public UserDto(PairDto two, int number) { Number = number; } public int Number { get; } }
                public class Pair    { public User One { get; set; } public Team Team { get; set; } }
                public class PairDto { public UserDto One { get; set; } public TeamDto Team { get; set; } }
                public class Team    { public User Lead { get; set; } }
                public class TeamDto { public UserDto Lead { get; set; } }
                [DwarfMapper({{Preserve}})]
                public partial class M
                {
                    [MapIgnore("Number")] public partial UserDto Short(User u, int more);
                    public partial TeamDto Crew(Team t);
                }
                """;
            var ids = GeneratorTestHarness.Run(source, NullableContextOptions.Disable).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).Distinct();
            // The users that Crew leads to have a map, whose argument leads back to a user: a report of its own.
            Assert.Equal(["DWARF030", "DWARF079"], ids.Order(StringComparer.Ordinal));
        }

        /// <summary>One user met in both ways is one copy still.</summary>
        [Fact]
        public void Where_an_object_has_one_copy_both_ways_lead_to_it()
        {
            const string read = "{Shared(m)}";
            var source = Source("class", Preserve, "[MapIgnoreSource(\"Other\")]" + Parameterized, read)
                .Replace("private static User Leaf()", "private static bool Shared(M m) { var leaf = Leaf(); var d = m.Short(new User { Staff = new() { leaf }, Named = new(), Row = [], Rows = new(), Team = new() { Lead = leaf } }, 1); return ReferenceEquals(d.Staff[0], d.Team.Lead); } private static User Leaf()", StringComparison.Ordinal);
            Assert.Equal("True", Run(source));
        }

        [Fact]
        public void Where_an_object_has_one_copy_each_of_two_such_maps_says_so()
        {
            const string maps = Short + "[MapProperty(\"Other\", \"Dropped\")] public partial UserDto Brief(User u);" +
                                "[MapIgnore(\"All\")] [MapIgnore(\"Team\")] [MapProperty(\"One\", \"One\", Use = nameof(Short))] [MapProperty(\"Two\", \"Two\", Use = nameof(Brief))] public partial TicketDto Open(Ticket t);";
            var source = Source("struct", Preserve, maps);
            Assert.Equal(["Short", "Brief"],
                GeneratorTestHarness.Run(source, NullableContextOptions.Disable).Diagnostics.Where(d => d.Id == "DWARF032")
                                    .Select(d => source[d.Location.SourceSpan.Start..d.Location.SourceSpan.End]));
        }

        [Fact]
        public void Where_an_object_has_one_copy_and_nothing_else_maps_the_pair_it_is_followed()
        {
            const string open = "[MapIgnore(\"Two\")] [MapIgnore(\"All\")] [MapIgnore(\"Team\")]" + Open;
            Assert.Equal($"alone {Without}, one {Without}", Run(Source("struct", Preserve, Short + open, "alone {Of(m.Short(Make()))}, one {Of(t.One)}")));
        }

        [Fact]
        public void Where_an_object_has_one_copy_two_maps_that_no_call_leads_to_both_of_are_as_good_as_one()
        {
            const string open = "[MapIgnore(\"Two\")] [MapIgnore(\"All\")] [MapIgnore(\"Team\")]" + Open;
            Assert.Equal($"one {Without}, lead {With}",
                Run(Source("struct", Preserve, Short + open + "public partial CrowdDto Gather(Crowd c);", "one {Of(t.One)}, lead {Of(m.Gather(new Crowd { Lead = Make() }).Lead)}")));
        }

        [Fact]
        public void Where_an_object_has_one_copy_a_map_without_directives_is_as_good_as_any()
        {
            const string bare = "public partial UserDto Short(User u);";
            Assert.Equal($"alone {With}, one {With}, two {With}, all {With}, lead {With}", Run(Source("struct", Preserve, bare + Open)));
        }

        /// <summary>A pair of an attribute is mapped with what the attributes of the class say of it, whatever map is declared last.</summary>
        [Theory]
        [MemberData(nameof(Kinds))]
        public void A_generated_pair_is_inside_of_no_map(string options, string kind)
        {
            const string maps = "public partial TicketDto Open(Ticket t); [MapProperty(\"Lead\", \"Lead\", Use = nameof(Short))] public partial TeamDto Crew(Team t);" + Short;
            var source = Source(kind, options, maps, "crew {Of(m.Crew(new Team { Lead = Make() }).Lead)}, map {Of(m.Map(new Crowd { Lead = Make() }).Lead)}")
                .Replace("[DwarfMapper(", "[GenerateMap<Crowd, CrowdDto>] [DwarfMapper(", StringComparison.Ordinal);
            // The team of a user inside the map that leaves out is mapped by the map declared for a team, as in the test above.
            Assert.Equal($"crew 0: 0 0 0 0 0, map 5: 5 5 5 5 0", Run(source));
        }

        /// <summary>A node of a flattened graph can lead to the pair as well, and two maps can flatten the same nodes.</summary>
        [Theory]
        [InlineData("", false)]
        [InlineData("", true)]
        [InlineData("[MapDerivedType<Big, BigDto>] [MapDerivedType<Node, NodeDto>]", false)]
        [InlineData("[MapDerivedType<Big, BigDto>] [MapDerivedType<Node, NodeDto>]", true)]
        public void The_nodes_it_flattens_lead_to_its_own_and_those_of_another_map_do_not(string arms, bool wideFirst)
        {
            const string flatten = "[FlattenGraph(\"Root\", \"Nodes\")]";
            var named = $"{flatten} {arms} [MapIgnore(\"Dropped\")] public partial GraphDto Flat(Graph g);";
            var wide = $"{flatten} {arms} public partial WideDto Wide(Wide w);";
            var source = $$"""
                #nullable disable
                using System.Collections.Generic; using DwarfMapper; namespace Demo;
                public class Node    { public int V { get; set; } public Node Next { get; set; } public Graph Home { get; set; } }
                public class NodeDto { public int V { get; set; } public GraphDto Home { get; set; } }
                public class Big : Node { }
                public class BigDto : NodeDto { }
                public class Plain   { public int V { get; set; } public GraphDto Home { get; set; } }
                public class Graph    { public int Dropped { get; set; } public Node Root { get; set; } public List<Plain> Nodes { get; set; } }
                public class GraphDto { public int Dropped { get; set; } public List<NodeDto> Nodes { get; set; } }
                public class Wide    { public Node Root { get; set; } }
                public class WideDto { public List<NodeDto> Nodes { get; set; } }
                public class Box    { public Graph One { get; set; } }
                public class BoxDto { public GraphDto One { get; set; } }
                [DwarfMapper]
                public partial class M
                {
                    {{(wideFirst ? wide + named : named + wide)}}
                    [MapProperty("One", "One", Use = nameof(Flat))] public partial BoxDto Open(Box b);
                }
                public static class Probe
                {
                    private static Node Make() => new() { V = 1, Home = new() { Dropped = 5, Nodes = new() } };
                    public static string Run() { var m = new M(); return $"{m.Flat(new Graph { Root = Make() }).Nodes[0].Home.Dropped} {m.Wide(new Wide { Root = Make() }).Nodes[0].Home.Dropped}"; }
                }
                """;
            Assert.Equal("0 5", Run(source));
        }

        /// <summary>A mapper may lead to so many pairs of types. A pair counts once, however many maps are written for it.</summary>
        [Fact]
        public void Helpers_of_its_own_do_not_use_up_the_pairs_a_mapper_may_lead_to()
        {
            const int pairs = 300;
            var types = new StringBuilder();
            for (var i = 0; i < pairs; i++)
                types.Append(CultureInfo.InvariantCulture, $"public class C{i} {{ public C{i + 1} Next {{ get; set; }} }} public class D{i} {{ public D{i + 1} Next {{ get; set; }} }}\n");
            var source = $$"""
                #nullable disable
                using DwarfMapper; namespace Demo;
                {{types}}
                public class C{{pairs}} { public int Dropped { get; set; } public int Kept { get; set; } } public class D{{pairs}} { public int Dropped { get; set; } public int Kept { get; set; } }
                public class Box    { public C0 One { get; set; } public C0 Two { get; set; } }
                public class BoxDto { public D0 One { get; set; } public D0 Two { get; set; } }
                [DwarfMapper]
                public partial class M
                {
                    [MapIgnore("None")] public partial D0 Named(C0 c);
                    [MapProperty("One", "One", Use = nameof(Named))] public partial BoxDto Open(Box b);
                }
                """;
            var ids = GeneratorTestHarness.Run(source, NullableContextOptions.Disable).Diagnostics.Select(d => d.Id).ToList();
            Assert.DoesNotContain("DWARF031", ids);
        }

        /// <summary>The second helper is written where it says something else, and nowhere else.</summary>
        [Theory]
        [InlineData("public partial UserDto Short(User u);" + Open, false)]
        [InlineData(Short + "public partial TicketDto Open(Ticket t);", false)]
        [InlineData("public partial UserDto Short(User u, int more); public partial TicketDto Open(Ticket t);", false)]
        [InlineData("[MapIgnore(\"Dropped\")] public partial UserDto Short(User u, UserDto into); public partial TicketDto Open(Ticket t);", false)]
        [InlineData("[MapIgnoreSource(\"Dropped\")] public partial void Short(ReadOnlySpan<User> from, Span<UserDto> to); public partial TicketDto Open(Ticket t);", false)]
        // An attribute of somebody else says nothing about the pair, whatever the name of its namespace begins with.
        [InlineData("[DwarfMapperNotes.Note] public partial UserDto Short(User u);" + Open, false)]
        [InlineData("[MapIgnore(\"Dropped\")] public partial UserDto Short(User u, int more); public partial TicketDto Open(Ticket t);", true)]
        [InlineData(Short + Open, true)]
        public void Only_a_map_that_is_not_the_pairs_and_has_directives_has_helpers_of_its_own(string maps, bool ofItsOwn)
        {
            // The other library's attribute needs a namespace beside this one, which one that spans the file does not allow.
            var source = Source("class", Default, maps)
                .Replace("namespace Demo;", "namespace DwarfMapperNotes { public class NoteAttribute : Attribute { } } namespace Demo {", StringComparison.Ordinal) + "}";
            var (_, generated) = GeneratorTestHarness.Run(source, NullableContextOptions.Disable);
            Assert.Contains(" Short(", generated, StringComparison.Ordinal);
            Assert.Equal(ofItsOwn, generated.Contains("_inside", StringComparison.Ordinal));
        }

        /// <summary>What a map takes over from the <c>[ReverseMap]</c> of its inverse is followed inside it as well.</summary>
        [Theory]
        [InlineData(Default)]
        [InlineData(SetNull)]
        public void Renames_taken_over_from_the_inverse_are_followed_too(string options)
        {
            var source = $$"""
                #nullable disable
                using DwarfMapper; namespace Demo;
                public class Node    { public int A { get; set; } public Node Next { get; set; } }
                public class NodeDto { public int A { get; set; } public int B { get; set; } public NodeDto Next { get; set; } }
                public class Box    { public Node One { get; set; } public Node Two { get; set; } }
                public class BoxDto { public NodeDto One { get; set; } public NodeDto Two { get; set; } }
                [DwarfMapper({{options}})]
                public partial class M
                {
                    [ReverseMap] [MapProperty("A", "B")] public partial NodeDto To(Node n);
                    public partial Node Back(NodeDto n);
                    [MapProperty("One", "One", Use = nameof(Back))] public partial Box Open(BoxDto b);
                }
                public static class Probe
                {
                    private static NodeDto Make() => new() { A = 1, B = 2, Next = new() { A = 1, B = 2 } };
                    public static string Run() { var m = new M(); var b = m.Open(new BoxDto { One = Make(), Two = Make() }); var n = m.Back(Make()); return $"{n.A} {n.Next.A}, one {b.One.A} {b.One.Next.A}, two {b.Two.A} {b.Two.Next.A}"; }
                }
                """;
            Assert.Equal("2 2, one 2 2, two 1 1", Run(source));
        }

        private static string Animals(string options, string maps, string read, string onClass = "", string animal = "")
        {
            return $$"""
                #nullable disable
                using DwarfMapper; namespace Demo;
                public class Owner    { public int Age { get; set; } }
                public class OwnerDto { public int Age { get; set; } }
                public {{animal}} class Animal    { public int N { get; set; } = 5; public int K { get; set; } = 6; public Owner Owner { get; set; } }
                public class AnimalDto { public int N { get; set; } public int K { get; set; } public OwnerDto Owner { get; set; } }
                public class Cat : Animal { }
                public class Dog : Animal { }
                public class DogDto : AnimalDto { }
                public class Zoo    { public Animal One { get; set; } = new Cat(); public Animal Two { get; set; } = new Cat(); }
                public class ZooDto { public AnimalDto One { get; set; } public AnimalDto Two { get; set; } }
                [DwarfMapper({{options}})] {{onClass}}
                public partial class M { {{maps}} }
                public static class Probe
                {
                    private static string Of(AnimalDto a) => a.N + " " + a.K;
                    public static string Run() { var m = new M(); return $"{{read}}"; }
                }
                """;
        }

        private const string Arms = "[MapDerivedType<Dog, DogDto>] [MapDerivedType<Animal, AnimalDto>] ";

        /// <summary>
        ///     The arm of a dispatch for its own pair is mapped with the directives written on the dispatch (DWARF119's
        ///     documentation says so), whoever names it. An arm for a derived type is a pair of its own.
        /// </summary>
        [Theory]
        [InlineData(Default)]
        [InlineData(SetNull)]
        public void The_arm_a_dispatch_has_for_its_own_pair_follows_it(string options)
        {
            const string maps = Arms + "[MapIgnore(\"N\")] public partial AnimalDto Pet(Animal a); [MapProperty(\"One\", \"One\", Use = nameof(Pet))] public partial ZooDto Open(Zoo z);";
            Assert.Equal("0 6, dog 5 6, one 0 6, two 5 6",
                Run(Animals(options, maps, "{Of(m.Pet(new Cat()))}, dog {Of(m.Pet(new Dog()))}, one {Of(m.Open(new Zoo()).One)}, two {Of(m.Open(new Zoo()).Two)}")));
        }

        /// <summary>An abstract type has a map as an arm only, and that arm follows the dispatch as any other does.</summary>
        [Theory]
        [InlineData(Default)]
        [InlineData(SetNull)]
        public void The_arm_for_its_own_pair_follows_it_when_the_type_is_abstract_too(string options)
        {
            const string maps = Arms + "[MapIgnore(\"N\")] public partial AnimalDto Pet(Animal a); [MapIgnore(\"Two\")] [MapProperty(\"One\", \"One\", Use = nameof(Pet))] public partial ZooDto Open(Zoo z);";
            Assert.Equal("0 6, one 0 6", Run(Animals(options, maps, "{Of(m.Pet(new Cat()))}, one {Of(m.Open(new Zoo()).One)}", animal: "abstract")));
        }

        /// <summary>Two dispatches of one pair shared the map of that arm, and with it the directives of the one declared first.</summary>
        [Theory]
        [InlineData(Default)]
        [InlineData(SetNull)]
        [InlineData(Preserve)]
        public void Two_dispatches_of_one_pair_follow_their_own_directives(string options)
        {
            const string maps = Arms + "[MapIgnore(\"N\")] public partial AnimalDto First(Animal a); " + Arms + "[MapIgnore(\"K\")] public partial AnimalDto Second(Animal a);";
            Assert.Equal("0 6, 5 0", Run(Animals(options, maps, "{Of(m.First(new Cat()))}, {Of(m.Second(new Cat()))}")));
        }

        /// <summary>A pair that restates such a dispatch restates what the arm for its own pair does, not what the rest of the mapper makes of the pair.</summary>
        [Theory]
        [InlineData("[MapIgnore(\"N\")]", false)]
        [InlineData("", true)]
        public void A_pair_that_restates_the_dispatch_is_compared_with_that_arm(string directives, bool drifts)
        {
            var maps = Arms + "[MapIgnore(\"N\")] public partial AnimalDto Pet(Animal a); [MapProperty(\"One\", \"One\", Use = nameof(Pet))] public partial ZooDto Open(Zoo z); " +
                       directives + " public partial DogDto Kennel(Dog d);";
            var (diagnostics, _) = GeneratorTestHarness.Run(Animals(Default, maps, "", "[RestatesBase<Dog, DogDto>]"), NullableContextOptions.Disable);

            Assert.DoesNotContain(diagnostics, d => d.Id == "DWARF084");
            Assert.Equal(drifts, diagnostics.Any(d => d.Id == "DWARF085"));
        }

        /// <summary>Of two dispatches for the base pair, the one a map is named after is the one it restates, as with any two maps.</summary>
        [Theory]
        [InlineData("N", "K", false)]
        [InlineData("K", "N", true)]
        public void Of_two_dispatches_a_pair_restates_the_one_of_its_name(string first, string second, bool drifts)
        {
            const string arm = "[MapDerivedType<Animal, AnimalDto>] ";
            var maps = arm + "[MapIgnore(\"N\")] public partial AnimalDto First(Animal a); " + arm + "[MapIgnore(\"K\")] public partial AnimalDto Second(Animal a);" +
                       $"[MapIgnore(\"{first}\")] public partial DogDto First(Dog d); [MapIgnore(\"{second}\")] public partial DogDto Second(Dog d);";
            var (diagnostics, _) = GeneratorTestHarness.Run(Animals(Default, maps, "", "[RestatesBase<Dog, DogDto>]"), NullableContextOptions.Disable);

            Assert.DoesNotContain(diagnostics, d => d.Id is "DWARF084" or "DWARF013");
            Assert.Equal(drifts, diagnostics.Any(d => d.Id == "DWARF085"));
        }

        /// <summary>
        ///     A map of a span owes an account of what its elements' map reads of the source. The map of the same pair that such a
        ///     map has for itself is none of its business.
        /// </summary>
        [Fact]
        public void A_span_map_answers_for_the_map_its_elements_go_to_and_no_other()
        {
            const string maps = "[MapIgnoreSource(\"Dropped\")] [MapIgnoreSource(\"Other\")]" + Short + Open +
                                "[MapIgnoreSource(\"Other\")] public partial void Each(ReadOnlySpan<User> from, Span<UserDto> to);";
            var (diagnostics, _) = GeneratorTestHarness.Run(Source("class", "RequiredMapping = RequiredMappingStrategy.Both", maps), NullableContextOptions.Disable);

            Assert.DoesNotContain(diagnostics, d => d.Id == "DWARF039");
        }
    }
}
