// SPDX-License-Identifier: GPL-2.0-only
// CASE: a map named with Use leaves out a member of its pair, under ReferenceHandling = Preserve, and one call leads to
//       objects of that pair inside it and to others outside.
// WHY:  Round 37 (M-39). The parts inside the one 'Short' maps are mapped as it says, the other parts of the mapper are not.
//       Under Preserve one call keeps one result for each object, a list of parts included, so whichever way came first would
//       decide for both. The message has to name the map and both ways out.
// EXPECT: DWARF032, DWARF078
// EXPECT-MESSAGE DWARF032: What 'Short' says about 'Part' holds for every 'Part' inside the one it maps
// EXPECT-MESSAGE DWARF032: Write the directives for the pair, on the mapper class ([MapIgnore<PartDto>(...)], [MapProperty<Part, PartDto>(...)])
// EXPECT-MESSAGE DWARF032: or declare another method that maps 'Part' to 'PartDto'
// EXPECT-CS: CS8795

using System.Collections.Generic;
using DwarfMapper;

namespace Demo;

public struct Part
{
    public int Weight { get; set; }
    public List<Part> Parts { get; set; }
}

public struct PartDto
{
    public int Weight { get; set; }
    public List<PartDto> Parts { get; set; }
}

public class Machine
{
    public Part Main { get; set; }
    public Part Spare { get; set; }
}

public class MachineDto
{
    public PartDto Main { get; set; }
    public PartDto Spare { get; set; }
}

[DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]
public partial class M
{
    [MapProperty(nameof(Machine.Main), nameof(MachineDto.Main), Use = nameof(Short))]
    public partial MachineDto Map(Machine m);

    [MapIgnore(nameof(PartDto.Weight))]
    public partial PartDto Short(Part p);
}
