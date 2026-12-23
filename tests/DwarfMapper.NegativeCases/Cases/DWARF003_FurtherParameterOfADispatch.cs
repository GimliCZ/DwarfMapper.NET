// SPDX-License-Identifier: GPL-2.0-only
// CASE: a [MapDerivedType] method takes a mapping parameter after the source.
// WHY:  Round 37 (P3). An arm is given the source and nothing else, so the parameter has nowhere to go. It used to be left
//       out of the implementing half, and the compiler said CS0759 and CS8795 about a file nobody can edit. The report says
//       what a mapping method looks like, at the method; the CS8795 for the missing half is what every refusal costs.
// EXPECT: DWARF003, DWARF078
// EXPECT-MESSAGE DWARF003: Mapping method 'Map' must be a partial instance method
// EXPECT-CS: CS8795

using DwarfMapper;

namespace Demo;

public abstract class Animal
{
    public string Name { get; set; } = "";
}

public class Dog : Animal
{
}

public class AnimalDto
{
    public string Name { get; set; } = "";
}

public class DogDto : AnimalDto
{
}

[DwarfMapper]
public partial class M
{
    [MapDerivedType<Dog, DogDto>]
    public partial AnimalDto Map(Animal animal, int tenant);
}
