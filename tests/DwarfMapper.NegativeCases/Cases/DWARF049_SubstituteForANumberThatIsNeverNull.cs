// SPDX-License-Identifier: GPL-2.0-only
// CASE: [MapProperty(NullSubstitute = …)] on an int source member
// WHY:  An int is never null, so there is nothing to replace, and `source.Count ?? 5` is no C#. It used to be written all
//       the same and failed in the generated file (CS0019), where the reader can change nothing.
// EXPECT: DWARF049, DWARF078
// EXPECT-MESSAGE DWARF049: 'Count' has nothing to replace
// EXPECT-MESSAGE DWARF049: 'int' is never null
// EXPECT-CS: CS8795

using DwarfMapper;

namespace Demo;

public class Src
{
    public int Count { get; set; }
}

public class Dst
{
    public int Count { get; set; }
}

[DwarfMapper]
public partial class M
{
    [MapProperty(nameof(Src.Count), nameof(Dst.Count), NullSubstitute = 5)]
    public partial Dst Map(Src source);
}
