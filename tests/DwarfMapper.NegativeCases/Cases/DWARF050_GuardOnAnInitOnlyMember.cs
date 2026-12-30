// SPDX-License-Identifier: GPL-2.0-only
// CASE: [MapProperty(When = …)] on an init-only member
// WHY:  An init-only member is written in the object initializer or not at all. The guarded assignment used to follow the
//       initializer, so the generated file did not compile (CS8852), and nothing in it can be edited.
// EXPECT: DWARF050, DWARF078
// EXPECT-MESSAGE DWARF050: 'Note'
// EXPECT-MESSAGE DWARF050: it is init-only
// EXPECT-MESSAGE DWARF050: Remove the guard
// EXPECT-CS: CS8795

using DwarfMapper;

namespace Demo;

public class Person
{
    public int Id { get; set; }
    public string Note { get; set; } = "";
    public bool Public { get; set; }
}

public class PersonDto
{
    public int Id { get; set; }
    public string Note { get; init; } = "";
}

[DwarfMapper]
public partial class M
{
    [MapProperty(nameof(Person.Note), nameof(PersonDto.Note), When = nameof(IsPublic))]
    public partial PersonDto Map(Person source);

    private static bool IsPublic(Person source) => source.Public;
}
