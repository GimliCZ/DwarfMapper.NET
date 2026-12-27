// SPDX-License-Identifier: GPL-2.0-only
// CASE: the facade is asked for a map of internal types, right beside the mapper that declares it
// WHY:  Only maps between public types are registered, for other assemblies to ask for. The call compiled, was
//       left out of what a validation root checks, and threw DwarfMapMissingException when it ran. The mapper
//       itself knows the pair, so there is a way out without making anything public. There is no root here on
//       purpose: that the map is never registered does not depend on the rest of the graph.
// EXPECT: DWARF125
// EXPECT-MESSAGE DWARF125: 'Draft' and 'DraftDto' are not public. Call the mapper itself, or make them public.

using DwarfMapper;

namespace Demo;

internal class Draft
{
    public string Text { get; set; } = "";
}

internal class DraftDto
{
    public string Text { get; set; } = "";
}

[DwarfMapper]
[GenerateMap<Draft, DraftDto>]
internal partial class DraftMapper;

internal static class Desk
{
    public static DraftDto Copy(IDwarfMapper mapper, Draft draft) => mapper.Map<DraftDto>(draft);
}
