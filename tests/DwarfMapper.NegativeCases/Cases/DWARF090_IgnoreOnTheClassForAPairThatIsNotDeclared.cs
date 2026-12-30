// SPDX-License-Identifier: GPL-2.0-only
// CASE: a [MapIgnore] on the class whose member an object of a pair has that the class does not declare.
// WHY:  Round 37 (M-42). Such an ignore holds for the pairs that the class declares, wherever an object of one is met. The town
//       inside the house is of none of them. It was mapped with its note, and nothing said so, since the declared pair has a note
//       as well. In 'Streets' no declared pair has one: there the class was told that no such member exists.
// EXPECT: DWARF090
// EXPECT-MESSAGE DWARF090: [MapIgnore("Note")] on 'Houses' does not reach a 'Town' that becomes a 'TownDto': it holds for the pairs of types that the class declares
// EXPECT-MESSAGE DWARF090: There 'Note' is mapped from 'Note' as if nothing were said of it.
// EXPECT-MESSAGE DWARF090: Write [MapIgnore<TownDto>("Note")] on the mapper class, where it holds for every map into 'TownDto', or [MapProperty<Town, TownDto>("Note", "Note")] to say that it is meant.
// EXPECT-MESSAGE DWARF090: [MapIgnore("Note")] on 'Streets' does not reach a 'Town' that becomes a 'TownDto'
// EXPECT-MESSAGE DWARF090: Write [MapIgnore<TownDto>("Note")] on the mapper class instead, where it holds for every map into 'TownDto'.
// EXPECT-CS:

using System.Collections.Generic;
using DwarfMapper;

namespace Demo;

public class Town
{
    public string? Note { get; set; }

    public string Name { get; set; } = "";
}

public class TownDto
{
    public string? Note { get; set; }

    public string Name { get; set; } = "";
}

public sealed class CapitalDto : TownDto
{
}

public sealed class House
{
    public string? Note { get; set; }

    public Town In { get; set; } = new();
}

public sealed class HouseDto
{
    public string? Note { get; set; }

    public TownDto In { get; set; } = new();
}

public sealed class Street
{
    public List<Town> Through { get; set; } = new();
}

public sealed class StreetDto
{
    public List<TownDto> Through { get; set; } = new();
}

[DwarfMapper]
[MapIgnore("Note")]
public partial class Houses
{
    public partial HouseDto Map(House house);
}

[DwarfMapper]
[MapIgnore("Note")]
public partial class Streets
{
    public partial StreetDto Map(Street street);
}
