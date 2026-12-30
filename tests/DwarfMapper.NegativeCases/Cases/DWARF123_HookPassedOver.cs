// SPDX-License-Identifier: GPL-2.0-only
// CASE: a member of a derived type, a map declared for its base type, and one hook for each of the two types.
// WHY:  Round 37 (M-41). The map for the base type takes the member's object and runs the hooks for the base type. The hook for
//       the object's own type was left out of it with nothing reported, and the note it blanks stayed.
// EXPECT: DWARF123
// EXPECT-MESSAGE DWARF123: [AfterMap] method 'Blank(Team, TeamDto)' does not run where a 'Team' becomes a 'TeamDto' inside another map
// EXPECT-MESSAGE DWARF123: 'Map(TeamBase)' does that, and it runs the hooks for a 'TeamBase'
// EXPECT-MESSAGE DWARF123: declare a map for exactly 'Team' to 'TeamDto', or let the hook take a 'TeamBase'
// EXPECT-CS:
// NOTE: 'Count' is for the base type and runs, so nothing is said about it.

using DwarfMapper;

namespace Demo;

public class TeamBase
{
    public string Note { get; set; } = "";
}

public class Team : TeamBase
{
}

public class TeamDto
{
    public string Note { get; set; } = "";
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

    public partial TeamDto Map(TeamBase team);

    [BeforeMap]
    private void Count(TeamBase team) => Mapped++;

    [AfterMap]
    private void Blank(Team team, TeamDto dto) => dto.Note = "";
}
