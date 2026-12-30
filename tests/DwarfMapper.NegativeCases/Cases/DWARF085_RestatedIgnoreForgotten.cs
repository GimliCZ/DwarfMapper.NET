// SPDX-License-Identifier: GPL-2.0-only
// CASE: A derived pair that maps a member its base pair ignores
// WHY:  An ignore is configuration, and the one that shows least when it is missing: the derived pair maps the member by
//       its name, as any other, and nothing about it looks forgotten. The records take it through their constructors, so
//       there is no assignment to compare either.
// EXPECT: DWARF085
// EXPECT-MESSAGE DWARF085: maps Note, which the base pair ignores
// EXPECT-MESSAGE DWARF085: Overrides = new[] { "Note" }

using DwarfMapper;

namespace Demo;

public class Command
{
    public string Raw { get; set; } = "";

    public string Note { get; set; } = "";
}

public class AliasCommand : Command
{
    public string Alias { get; set; } = "";
}

public record CommandDto(string Raw, string Note = "");

public record AliasCommandDto(string Raw, string Note, string Alias) : CommandDto(Raw, Note);

[DwarfMapper]
[GenerateMap<Command, CommandDto>]
[MapIgnore<CommandDto>(nameof(CommandDto.Note))]
[GenerateMap<AliasCommand, AliasCommandDto>]
[RestatesBase<AliasCommand, AliasCommandDto>]
public partial class M
{
}
