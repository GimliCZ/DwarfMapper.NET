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
//
// An object inside the projected one has no method of its own in the query. It goes by what the mapper says of its pair: a query
// for the pair first, then the pair's map, then the class.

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

    public sealed class Customer
    {
        public string Name { get; set; } = "";

        public List<Order> Orders { get; set; } = [];
    }

    public sealed class CustomerDto
    {
        public string Name { get; set; } = "";

        public List<OrderLineDto> Orders { get; set; } = [];
    }

    public sealed class OrderLineDto
    {
        public string Label { get; set; } = "";
    }

// <snippet: projection-inside>
    [DwarfMapper]
    public partial class CustomerMapper
    {
        [MapProperty(nameof(Order.Code), nameof(OrderLineDto.Label), Use = nameof(InBrackets))]
        public partial OrderLineDto ToLine(Order order);

        // A query cannot call InBrackets. This says what to take instead, here and for the orders of a customer.
        [MapProperty(nameof(Order.Code), nameof(OrderLineDto.Label))]
        public partial IQueryable<OrderLineDto> Lines(IQueryable<Order> orders);

        public partial IQueryable<CustomerDto> Customers(IQueryable<Customer> customers);

        private static string InBrackets(string code)
        {
            return $"[{code}]";
        }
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

            var mapper = new CustomerMapper();
            var customers = new List<Customer>
            {
                new()
                {
                    Name = "Durin",
                    Orders = [.. orders]
                }
            }.AsQueryable();
            Console.WriteLine($"   inside a query     -> {string.Join(", ", mapper.Customers(customers).Single().Orders.Select(o => o.Label))}, by the map {mapper.ToLine(orders.First()).Label}");
        }
    }
}
