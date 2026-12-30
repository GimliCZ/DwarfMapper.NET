// SPDX-License-Identifier: GPL-2.0-only
// CASE: [RestatesBase] with only a dispatch above the pair
// WHY:  A [MapDerivedType] map over abstract types hands every object on to another map and maps no member itself. The
//       pair is declared, so "no base pair" would send its author looking for what is there; but nothing of it can be
//       compared, and a check that compares nothing looks like one that passed.
// EXPECT: DWARF084, DWARF078
// EXPECT-MESSAGE DWARF084: 'Demo.Command -> Demo.CommandDto' only hands its objects on to other maps
// EXPECT-MESSAGE DWARF084: maps no member itself
// EXPECT-CS: CS8795

using DwarfMapper;

namespace Demo;

public abstract class Command
{
    public string Raw { get; set; } = "";
}

public class AliasCommand : Command
{
    public string Alias { get; set; } = "";
}

public abstract class CommandDto
{
    public string Raw { get; set; } = "";
}

public class AliasCommandDto : CommandDto
{
    public string Alias { get; set; } = "";
}

[DwarfMapper]
[RestatesBase<AliasCommand, AliasCommandDto>]
public partial class M
{
    [MapDerivedType<AliasCommand, AliasCommandDto>]
    public partial CommandDto Map(Command command);

    public partial AliasCommandDto Map(AliasCommand command);
}
