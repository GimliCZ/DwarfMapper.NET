// SPDX-License-Identifier: GPL-2.0-only
// CASE: a class that hosts its own map ([GenerateMap] on a plain class) with a private converter and an instance hook.
// WHY:  Round 37 (M-18). The map is generated into a class of its own, 'PersonDtoMapper', which called both by their bare
//       names: CS0103 inside the generated file, for every method such a class has, the reachable ones included. Those are
//       called through the class now. These two cannot be, and are not passed over: the number would be formatted by the
//       built-in conversion and the check would not run, while the class reads as if both did their work.
// EXPECT: DWARF122, DWARF078
// EXPECT-MESSAGE DWARF122: 'PersonDto' hosts its maps, and the mapper generated for it, 'PersonDtoMapper', is another class
// EXPECT-MESSAGE DWARF122: it cannot call 'Format', which is not accessible to it
// EXPECT-MESSAGE DWARF122: it cannot call 'Check', which is an instance method
// EXPECT-MESSAGE DWARF122: Make the method static and at least internal
// EXPECT-MESSAGE DWARF122: or declare the map on a [DwarfMapper] class, which can call every method of its own

using System;
using DwarfMapper;

namespace Demo;

public sealed class Person
{
    public long Phone { get; set; }
}

[GenerateMap<Person, PersonDto>]
public sealed class PersonDto
{
    public string Phone { get; set; } = "";

    private static string Format(long phone) => "+" + phone;

    [BeforeMap]
    public void Check(Person person) => ArgumentOutOfRangeException.ThrowIfNegative(person.Phone);
}
