// SPDX-License-Identifier: GPL-2.0-only
// CASE: [Reinterpret] for an array whose elements are of another size, on a member that a constructor sets
//       (round 37, M-01)
// WHY:  The directive waives the check of the field NAMES, never the one of the bytes. A mismatched pair does not fail
//       loudly by itself: MemoryMarshal.Cast<int, long> halves the length of the span, so the copy would fill half the
//       destination and leave the rest at zero. That is why it is an ERROR and not a fall-back to the element loop,
//       which would leave the author believing that a block copy is in force.
//
//       The target is a positional record on purpose. For a member that a constructor sets the directive used to be
//       dropped without a word, right or wrong: this very mapper built, and copied element by element.
//
//       DWARF078 accompanies it because DWARF022 is an ERROR: the mapper is refused, so the partial Map method reports
//       CS8795, which DWARF078 exists to signpost.
// EXPECT: DWARF022, DWARF078
// EXPECT-MESSAGE DWARF022: [Reinterpret] member 'Data' must map an array to an array of an unmanaged (blittable) element type that is laid out the same
// EXPECT-CS: CS8795

using DwarfMapper;

namespace Demo;

public class Packet
{
    public int[] Data { get; set; } = [];
}

public record PacketDto(long[] Data);

[DwarfMapper]
public partial class ReinterpretOfAnotherSizeMapper
{
    [Reinterpret(nameof(PacketDto.Data))]
    public partial PacketDto Map(Packet s);
}
