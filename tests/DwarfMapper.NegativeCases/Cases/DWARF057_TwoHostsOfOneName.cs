// SPDX-License-Identifier: GPL-2.0-only
// CASE: two types of one simple name, nested in two classes, each with its map
// WHY: the mapper of a type that hosts its map is called after its simple name, in its namespace. The two would be one class,
//      and the file of the second ended the generator, with every other map of the project (round 37, M-93).
// EXPECT: DWARF057, DWARF078
// EXPECT-MESSAGE DWARF057: the co-located mapping on 'Demo.One.Order' would generate a mapper named 'Demo.OrderMapper', and so would that on 'Demo.Two.Order' — rename all but one of them

using DwarfMapper;

namespace Demo;

public class Basket
{
    public int Number { get; set; }
}

public class One
{
    [GenerateMap<Basket, Order>]
    public class Order
    {
        public int Number { get; set; }
    }
}

public class Two
{
    [GenerateMap<Basket, Order>]
    public class Order
    {
        public int Number { get; set; }
    }
}
