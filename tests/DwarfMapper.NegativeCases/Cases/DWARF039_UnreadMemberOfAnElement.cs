// SPDX-License-Identifier: GPL-2.0-only
// CASE: a map of a list under RequiredMapping = Both, whose elements have a member that nothing reads.
// WHY:  Round 37. The method reads no member itself, so it has to answer for the map of its elements. It said nothing, and
//       neither did a [GenerateMap] pair or a [MapDerivedType] method, although the option promises that a source member
//       consumed by nothing is reported. The message names the type, which is not the one the method takes.
//       DWARF103 is about what a list of new objects costs, and comes with every such list.
// EXPECT: DWARF039, DWARF103
// EXPECT-MESSAGE DWARF039: Source member 'Notes' of 'Demo.Order' is read by no destination member
// EXPECT-MESSAGE DWARF039: annotate the mapper/method with [MapIgnoreSource("Notes")]
// EXPECT-CS:

using System.Collections.Generic;
using DwarfMapper;

namespace Demo;

public class Order
{
    public string Customer { get; set; } = "";
    public string Notes { get; set; } = "";
}

public class OrderDto
{
    public string Customer { get; set; } = "";
}

[DwarfMapper(RequiredMapping = RequiredMappingStrategy.Both)]
public partial class M
{
    public partial List<OrderDto> Map(List<Order> orders);
}
