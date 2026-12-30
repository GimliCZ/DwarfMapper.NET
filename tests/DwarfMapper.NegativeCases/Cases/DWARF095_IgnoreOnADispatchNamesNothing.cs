// SPDX-License-Identifier: GPL-2.0-only
// CASE: a [MapIgnore] on a [MapDerivedType] dispatch that is written in the wrong case.
// WHY:  Round 37 (M-42b). An ignore on a dispatch was not judged at all, so a name that nothing has excluded nothing and went
//       unnoticed. It is judged against the objects of the arms: 'Breed' is a member of one of them alone, and is fine.
// EXPECT: DWARF095
// EXPECT-MESSAGE DWARF095: [MapIgnore("note")] on 'Map' names no destination member of any object that is mapped there
// EXPECT-CS:

using DwarfMapper;

namespace Demo;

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

[DwarfMapper]
[MapIgnore<DogDto>("Breed")]
public partial class AnimalMapper
{
    [MapIgnore("note")]
    [MapIgnore("Breed")]
    [MapDerivedType<Dog, DogDto>]
    [MapDerivedType<Animal, AnimalDto>]
    public partial AnimalDto Map(Animal animal);
}
