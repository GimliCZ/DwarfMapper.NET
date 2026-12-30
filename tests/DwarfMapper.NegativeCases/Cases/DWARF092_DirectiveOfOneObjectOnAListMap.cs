// SPDX-License-Identifier: GPL-2.0-only
// CASE: a [FlattenGraph] on the map of a list, beside the map of one object that it is meant for.
// WHY:  Round 37 (M-31). The walk of a graph begins at one object. The map of a list maps none itself, so nothing reads the
//       directive there, and nothing said so.
// EXPECT: DWARF092
// EXPECT-MESSAGE DWARF092: [FlattenGraph("Root", "Flat")] on 'MapAll' is not read: it is about the map of one object, and 'MapAll' maps none itself.
// EXPECT-MESSAGE DWARF092: Put it on the map it is meant for.
// EXPECT-CS:

using System.Collections.Generic;
using DwarfMapper;

namespace Demo;

public sealed class Leaf
{
    public int Number { get; set; }

    public Leaf? Next { get; set; }
}

public sealed class LeafDto
{
    public int Number { get; set; }
}

public sealed class Tree
{
    public Leaf? Root { get; set; }
}

public sealed class TreeDto
{
    public List<LeafDto> Flat { get; set; } = new();
}

[DwarfMapper]
public partial class TreeMapper
{
    [FlattenGraph("Root", "Flat")]
    public partial TreeDto Map(Tree tree);

    [FlattenGraph("Root", "Flat")]
    public partial List<TreeDto> MapAll(List<Tree> trees);
}
