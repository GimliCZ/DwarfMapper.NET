// SPDX-License-Identifier: GPL-2.0-only
// CASE: a [MapIgnore] on the map of a list, on a [MapDerivedType] dispatch and on an update.
// WHY:  Round 37 (M-31, M-42b). Each of the three hands objects to the map of another pair or makes them anew by it: the towns of
//       the list, a Dog behind the dispatch, the node inside the one that is updated. That map never saw the directive, so the
//       note went over to each of them, and only a span or stream map said so.
// EXPECT: DWARF065, DWARF090
// EXPECT-MESSAGE DWARF090: [MapIgnore("Note")] on 'MapAll' does not reach a 'Town': it becomes a 'TownDto' through the map of that pair
// EXPECT-MESSAGE DWARF090: Write [MapIgnore<TownDto>("Note")] on the mapper class instead, where it holds for every map into 'TownDto'.
// EXPECT-MESSAGE DWARF090: [MapIgnore("Note")] on 'Map' does not reach a 'Dog': it becomes a 'DogDto'
// EXPECT-MESSAGE DWARF090: Write [MapIgnore<DogDto>("Note")] on the mapper class, where it holds for every map into 'DogDto', or
// EXPECT-MESSAGE DWARF090: [MapIgnore("Note")] on 'Put' does not reach a 'Node' inside the object that it updates
// EXPECT-MESSAGE DWARF090: or [MapProperty<Node, NodeDto>("Note", "Note")] to say that it is meant
// EXPECT-MESSAGE DWARF065: Map the leaf members directly, or accept the replacement
// EXPECT-CS:
// NOTE: DWARF065 is about the update alone: the node inside is replaced by a new one, which is why the directive does not reach it.
//       'CapitalDto' is there so that 'TownDto' cannot be a struct, which DWARF103 would propose.

using System.Collections.Generic;
using DwarfMapper;

namespace Demo;

public sealed class Town
{
    public string? Note { get; set; }

    public string Name { get; set; } = "";

    public int Number { get; set; }
}

public class TownDto
{
    public string? Note { get; set; }

    public string Name { get; set; } = "";

    public int Number { get; set; }
}

public sealed class CapitalDto : TownDto
{
}

public class Animal
{
    public string? Note { get; set; }
}

public sealed class Dog : Animal
{
    public string Breed { get; set; } = "";
}

public class AnimalDto
{
    public string? Note { get; set; }
}

public sealed class DogDto : AnimalDto
{
    public string Breed { get; set; } = "";
}

public sealed class Node
{
    public string? Note { get; set; }

    public Node? Next { get; set; }
}

public sealed class NodeDto
{
    public string? Note { get; set; }

    public NodeDto? Next { get; set; }
}

[DwarfMapper]
public partial class HandsOnMapper
{
    [MapIgnore("Note")]
    public partial List<TownDto> MapAll(List<Town> towns);

    [MapIgnore("Note")]
    [MapDerivedType<Dog, DogDto>]
    [MapDerivedType<Animal, AnimalDto>]
    public partial AnimalDto Map(Animal animal);

    [MapIgnore("Note")]
    public partial void Put(Node from, NodeDto into);
}
