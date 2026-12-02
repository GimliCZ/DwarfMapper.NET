// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;

// 11 — IQueryable projection (the one place a lambda is actually generated).
// Declare `IQueryable<Dto> Project(IQueryable<Src>)` and the generator emits `src.Select(s => new Dto { ... })`
// — an expression tree your ORM translates to SQL. You never write the lambda; the generator does. Projection
// translates direct members, renames, [MapIgnore], nested objects, List/array collections, enum→int casts
// and dotted [MapProperty] flattening; a member needing a *runtime* conversion (narrowing, parse, enum-by-name,
// custom Use=) is DWARF028, by design — do that with a runtime Map method instead.

namespace DwarfMapper.Gallery.Ex11
{
    public sealed class Order
    {
        public int Id { get; set; }

        public string Code { get; set; } = "";
    }

    public sealed class OrderDto
    {
        public int Id { get; set; }

        public string Code { get; set; } = "";
    }

// <snippet: projection>
    [DwarfMapper]
    public partial class Mapper
    {
        public partial IQueryable<OrderDto> Project(IQueryable<Order> src);
    }
// </snippet>

    [DocExample(11,
        Tier.Configuration,
        "IQueryable projection",
        Shows = "the one place a `Select` lambda is generated for you")]
    public static class Example
    {
        public static void Run()
        {
            var orders = new List<Order>
            {
                new()
                {
                    Id = 1,
                    Code = "MITHRIL"
                },
                new()
                {
                    Id = 2,
                    Code = "GOLD"
                }
            }.AsQueryable();

            var projected = new Mapper().Project(orders).ToList();
            Console.WriteLine(
                $"11 Projection         -> {projected.Count} rows: {string.Join(", ", projected.Select(o => $"{o.Id}:{o.Code}"))}");
        }
    }
}
