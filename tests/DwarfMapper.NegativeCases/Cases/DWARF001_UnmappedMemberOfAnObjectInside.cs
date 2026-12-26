// SPDX-License-Identifier: GPL-2.0-only
// CASE: A member of an object inside with nothing to fill it
// WHY:  The message used to advise a [MapIgnore] on the method, which is about the method's own object: written there it named
//       a member the method's target does not have, and the error stayed. It has to give the form that names the type.
// EXPECT: DWARF001, DWARF078
// EXPECT-MESSAGE DWARF001: 'Country' of 'AddressDto'
// EXPECT-MESSAGE DWARF001: [MapIgnore<AddressDto>("Country")] on the mapper class, where it holds for every map into 'AddressDto'
// EXPECT-CS: CS8795

using DwarfMapper;

namespace Demo;

public class Address
{
    public string City { get; set; } = "";
}

public class AddressDto
{
    public string City { get; set; } = "";
    public string Country { get; set; } = "";
}

public class User
{
    public Address Home { get; set; } = new();
}

public class UserDto
{
    public AddressDto Home { get; set; } = new();
}

[DwarfMapper]
public partial class M
{
    public partial UserDto Map(User source);
}
