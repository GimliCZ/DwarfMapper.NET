// SPDX-License-Identifier: GPL-2.0-only
// CASE: a member mapped by a method named with Use, under ReferenceHandling = Preserve.
// WHY:  Preserve promises one result for each object of the source, and what a method written by hand makes is known to
//       nobody but that method. The message has to name the member and the way out. It used to offer to keep the converter as
//       well, which the error does not allow (round 37).
// EXPECT: DWARF032, DWARF078
// EXPECT-MESSAGE DWARF032: Member 'Home' is produced by a [MapProperty(Use = ...)] converter
// EXPECT-MESSAGE DWARF032: Map it without naming a converter to keep identity
// EXPECT-CS: CS8795

using DwarfMapper;

namespace Demo;

public class Address
{
    public string Street { get; set; } = "";
}

public class AddressDto
{
    public string Street { get; set; } = "";
}

public class User
{
    public Address Home { get; set; } = new();
}

public class UserDto
{
    public AddressDto Home { get; set; } = new();
}

[DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]
public partial class M
{
    [MapProperty(nameof(User.Home), nameof(UserDto.Home), Use = nameof(Short))]
    public partial UserDto Map(User u);

    private static AddressDto Short(Address a) => new() { Street = a.Street };
}
