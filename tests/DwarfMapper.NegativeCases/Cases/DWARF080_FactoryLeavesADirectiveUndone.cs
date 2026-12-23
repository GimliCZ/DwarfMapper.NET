// SPDX-License-Identifier: GPL-2.0-only
// CASE: A [MapProperty] for an init-only member that a [MapConstructor] factory owns
// WHY:  The hint of DWARF080 is mild because the factory may mean its own value. A directive says that somebody meant
//       another one, and it cannot be followed. It was reported only where the source also had a member of the target's
//       own name; a rename such as this one was dropped without a word.
// EXPECT: DWARF080
// EXPECT-MESSAGE DWARF080: 'Identifier'
// EXPECT-MESSAGE DWARF080: the value its [MapProperty] asks for is discarded
// EXPECT-MESSAGE DWARF080: in place of any [MapProperty]

using System;
using DwarfMapper;

namespace Demo;

public class Src
{
    public Guid Key { get; set; }
    public string Name { get; set; } = "";
}

public class Dst
{
    private Dst() { }

    public Guid Identifier { get; init; }
    public string Name { get; set; } = "";

    public static Dst Empty => new() { Identifier = Guid.NewGuid() };
}

[DwarfMapper]
[GenerateMap<Src, Dst>]
[MapConstructor<Src, Dst>(nameof(Create))]
[MapProperty<Src, Dst>(nameof(Src.Key), nameof(Dst.Identifier))]
public partial class M
{
    private static Dst Create(Src source) => Dst.Empty;
}
