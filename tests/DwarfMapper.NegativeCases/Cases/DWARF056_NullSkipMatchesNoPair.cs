// SPDX-License-Identifier: GPL-2.0-only
// CASE: a pair-scoped [MapNullSkip<S, T>] whose types are turned round
// WHY:  Round 37, G-03. The map of the pair goes on writing its nulls over what they were meant to leave alone. Of the
//       attributes about a pair it was the one whose loss nothing said.
// EXPECT: DWARF056
// EXPECT-MESSAGE DWARF056: [MapNullSkip<Demo.Setting, Demo.SettingDto>(true)] matches no mapped pair; add [GenerateMap<Demo.Setting, Demo.SettingDto>] (or a mapping that nests it), or fix the type arguments

using DwarfMapper;

namespace Demo;

public class SettingDto
{
    public string? Theme { get; set; }
}

public class Setting
{
    public string? Theme { get; set; }
}

[DwarfMapper]
[MapNullSkip<Setting, SettingDto>]
public partial class SettingMapper
{
    public partial void Patch(SettingDto src, Setting dst);
}
