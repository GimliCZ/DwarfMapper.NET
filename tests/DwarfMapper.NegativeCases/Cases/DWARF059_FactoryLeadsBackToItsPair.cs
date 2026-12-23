// SPDX-License-Identifier: GPL-2.0-only
// CASE: a [MapConstructor] factory that is a mapping method of the same mapper, for a pair that holds itself.
// WHY:  Round 37 (M-19). A factory constructs the target and the map that calls it sets the members. A mapping method in
//       that place sets them as well, so each level down is mapped twice as often as the one above it. The message has to
//       name the way that leads back and both ways out.
// EXPECT: DWARF059, DWARF078
// EXPECT-MESSAGE DWARF059: the factory is itself a mapping method, and what it maps leads back to 'Demo.Node' → 'Demo.NodeDto'
// EXPECT-MESSAGE DWARF059: Let the factory only construct the target, or remove the [MapConstructor] and the pair's [GenerateMap] and let 'Make' map the pair
// EXPECT-CS: CS8795

using DwarfMapper;

namespace Demo;

public class Node
{
    public int Id { get; set; }
    public Node? Next { get; set; }
}

public class NodeDto
{
    public int Id { get; set; }
    public NodeDto? Next { get; set; }
}

[DwarfMapper]
[GenerateMap<Node, NodeDto>]
[MapConstructor<Node, NodeDto>(nameof(Make))]
public partial class M
{
    public partial NodeDto Make(Node n);
}
