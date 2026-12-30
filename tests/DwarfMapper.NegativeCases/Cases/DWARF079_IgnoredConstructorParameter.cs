// SPDX-License-Identifier: GPL-2.0-only
// CASE: [MapIgnore] on a member that a constructor parameter without a default sets
// WHY:  A positional record's member is set by the constructor call, and C# has no call that leaves such a parameter out.
//       The ignore used to be dropped here without a word and the source's value was mapped all the same. The ways out
//       are not those of a `required` member: a parameter takes no [MapValue].
// EXPECT: DWARF079, DWARF078
// EXPECT-MESSAGE DWARF079: 'Id'
// EXPECT-MESSAGE DWARF079: constructor of 'Demo.Doc'
// EXPECT-MESSAGE DWARF079: parameter 'Id'
// EXPECT-MESSAGE DWARF079: default
// EXPECT-MESSAGE DWARF079: [MapProperty]
// EXPECT-MESSAGE DWARF079: [DwarfMapperConstructor]
// EXPECT-MESSAGE DWARF079: [MapIgnore<TTarget>("Id")]
// EXPECT-CS: CS8795

using DwarfMapper;

namespace Demo;

public class Src
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
}

public record Doc(string Id, string Name);

[DwarfMapper]
public partial class M
{
    [MapIgnore(nameof(Doc.Id))]
    public partial Doc Map(Src source);
}
