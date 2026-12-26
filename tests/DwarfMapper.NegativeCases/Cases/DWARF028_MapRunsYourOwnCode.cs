// SPDX-License-Identifier: GPL-2.0-only
// CASE: a query over a club whose team a map gives to a method written by hand, and a hook for the club itself.
// WHY:  Round 37 (P-17, H-09). `Map` calls the method for the team. The query wrote the team out by its members instead, so the two gave
//       different values, and nothing was reported. A query can call neither the method nor the hook.
// EXPECT: DWARF028, DWARF096
// EXPECT-MESSAGE DWARF028: 'Convert(Team)' converts a 'Team' to a 'TeamDto', and a query can call no method
// EXPECT-MESSAGE DWARF028: declare 'private partial IQueryable<TeamDto> <Name>(IQueryable<Team> source)', which is followed here, or map at runtime
// EXPECT-MESSAGE DWARF028: [AfterMap] method 'Count(Club, ClubDto)' runs where a 'Club' becomes a 'ClubDto', and a query can call no method
// EXPECT-MESSAGE DWARF096: Projection method 'Project' was not generated
// EXPECT-CS: CS8795
// NOTE: 'Teams' is the query that the report about a team asks for. Nothing is said of it: no hook fits its rows, and what stands on a
//       query for the two types says how a query makes one, whatever the method does.

using System.Linq;
using DwarfMapper;

namespace Demo;

public class Team
{
    public string Name { get; set; } = "";
}

public class TeamDto
{
    public string Name { get; set; } = "";
}

public class Club
{
    public Team Held { get; set; } = new();
}

public class ClubDto
{
    public TeamDto Held { get; set; } = new();
}

[DwarfMapper]
public partial class ClubMapper
{
    public int Mapped { get; private set; }

    public partial ClubDto Map(Club club);

    public partial IQueryable<ClubDto> Project(IQueryable<Club> clubs);

    [AfterMap]
    private void Count(Club club, ClubDto dto) => Mapped++;

    private static TeamDto Convert(Team team) => new() { Name = team.Name.Trim() };
}

[DwarfMapper]
public partial class TeamMapper
{
    public partial IQueryable<TeamDto> Teams(IQueryable<Team> teams);

    private static TeamDto Convert(Team team) => new() { Name = team.Name.Trim() };
}
