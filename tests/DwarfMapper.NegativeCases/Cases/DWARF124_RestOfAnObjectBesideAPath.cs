// SPDX-License-Identifier: GPL-2.0-only
// CASE: a dotted target into a member that the source has as well.
// WHY:  Round 37 (M-56). The path is followed, and it takes the place of the match by name for the whole object: the zip code of
//       the source's address went nowhere, with nothing reported.
// EXPECT: DWARF124
// EXPECT-MESSAGE DWARF124: 'Address' gets what a path gives it and nothing else: the rest of the source's 'Address' is not mapped
// EXPECT-MESSAGE DWARF124: Map it as well, behind the path, with [MapProperty("Address", "Address")]
// EXPECT-MESSAGE DWARF124: or say that the path alone is meant with [MapIgnoreSource("Address")]
// EXPECT-CS:
// NOTE: 'Note' has a path into it for each member, so nothing is left of it and nothing is said.

using DwarfMapper;

namespace Demo;

public class Place
{
    public string City { get; set; } = "";
    public string Zip { get; set; } = "";
}

public class PlaceDto
{
    public string City { get; set; } = "";
    public string Zip { get; set; } = "";
}

public class Remark
{
    public string Text { get; set; } = "";
}

public class RemarkDto
{
    public string Text { get; set; } = "";
}

public class Person
{
    public string Town { get; set; } = "";
    public Place Address { get; set; } = new();
    public Remark Note { get; set; } = new();
}

public class PersonDto
{
    public PlaceDto Address { get; set; } = new();
    public RemarkDto Note { get; set; } = new();
}

[DwarfMapper]
public partial class PersonMapper
{
    [MapProperty("Town", "Address.City")]
    [MapProperty("Town", "Note.Text")]
    public partial PersonDto Map(Person person);
}
