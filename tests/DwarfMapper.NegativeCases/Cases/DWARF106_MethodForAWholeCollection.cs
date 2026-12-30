// SPDX-License-Identifier: GPL-2.0-only
// CASE: a member that is a collection, beside a method written by hand that converts the whole of it (round 37, M-36)
// WHY:  a method for one value is adopted by its signature, and the documentation says so. This one has a converter's
//       signature too and is not called: the elements are mapped one by one. Which of the two happened cannot be seen in
//       a clean build, so the method is named, and so is the way to have it called.
//
//       It is not adopted, because the same signature is that of a convenience beside the mapper, as here: MapMany would
//       have the mapper call itself, outside what cuts a cycle, shares an object and turns a null list into an empty
//       one. WholeCollectionConverterTests pins what such mappers do today.
//
//       INFORMATIONAL for the same reason: such a mapper is correct, and a warning would break its build under
//       TreatWarningsAsErrors.
//
//       DWARF103 (Info) comes with every list of new class objects.
// EXPECT: DWARF103, DWARF106
// EXPECT-MESSAGE DWARF106: 'MapMany', which converts 'List<WholeSrc>' to 'List<WholeDst>' as a whole, is not called for 'Items'
// EXPECT-MESSAGE DWARF106: name it with Use in the [MapProperty] of 'Items' to call it instead

using System.Collections.Generic;
using System.Linq;
using DwarfMapper;

namespace Demo;

public class WholeSrc
{
    public int X { get; set; }
}

public class WholeDst
{
    public int X { get; set; }
}

public class WholeSource
{
    public List<WholeSrc> Items { get; set; } = [];
}

public class WholeTarget
{
    public List<WholeDst> Items { get; set; } = [];
}

[DwarfMapper]
public partial class WholeMapper
{
    public partial WholeTarget Map(WholeSource s);

    public partial WholeDst Map(WholeSrc s);

    public List<WholeDst> MapMany(IEnumerable<WholeSrc> all)
    {
        return all.Select(Map).ToList();
    }
}
