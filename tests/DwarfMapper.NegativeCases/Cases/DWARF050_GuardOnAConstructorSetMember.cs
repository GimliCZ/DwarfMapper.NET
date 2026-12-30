// SPDX-License-Identifier: GPL-2.0-only
// CASE: [MapProperty(When = …)] on a member that a constructor parameter sets
// WHY:  A guard leaves an assignment out, and an argument is always passed. The guard used to be dropped here without a
//       word: the source's value reached the record although the predicate said no.
// EXPECT: DWARF050, DWARF078
// EXPECT-MESSAGE DWARF050: [MapProperty(When = "IsPublic")] for 'Note'
// EXPECT-MESSAGE DWARF050: the constructor parameter 'Note' sets it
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

public record PersonDto(int Id, string Note);

[DwarfMapper]
public partial class M
{
    [MapProperty(nameof(Person.Note), nameof(PersonDto.Note), When = nameof(IsPublic))]
    public partial PersonDto Map(Person source);

    private static bool IsPublic(Person source) => source.Public;
}
