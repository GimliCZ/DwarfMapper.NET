// SPDX-License-Identifier: GPL-2.0-only
// CASE: a member whose source and destination are two different [InlineArray(4)] structs of int.
// WHY:  Round 37 (P-03). An inline array declares one field, and that field is its first element: the runtime
//       repeats it four times. The object map worked on that field alone, so this map read nothing it could reach
//       (the field is private), every element of the destination stayed 0, and the build said nothing. With a
//       public field it copied element 0 and dropped the other three. Every object map of an inline array is now
//       refused. What still maps one: a conversion the mapper declares for the pair, one inline array type on both
//       sides of a member, and the block copy of an array, list or span map of two inline arrays that line up.
// EXPECT: DWARF121, DWARF078
// EXPECT-MESSAGE DWARF121: 'Values' maps 'Demo.Samples' to 'Demo.SampleDto', and 'Demo.Samples' is an [InlineArray(4)] struct
// EXPECT-MESSAGE DWARF121: an object map would reach element 0 at most (none at all when that field is private) and never the rest
// EXPECT-MESSAGE DWARF121: Convert it yourself - a method of the mapper that takes the one type and returns the other
// EXPECT-CS: CS8795
// NOTE: DWARF078 and CS8795 are the documented refusal cascade: an Error here means the mapper is not generated.

using System.Runtime.CompilerServices;
using DwarfMapper;

namespace Demo;

[InlineArray(4)]
public struct Samples
{
    private int _e0;
}

[InlineArray(4)]
public struct SampleDto
{
    private int _e0;
}

public class Reading
{
    public Samples Values { get; set; }
}

public class ReadingDto
{
    public SampleDto Values { get; set; }
}

[DwarfMapper]
public partial class ReadingMapper
{
    public partial ReadingDto Map(Reading r);
}
