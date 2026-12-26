// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Roslyn512.Tests.Unions
{
    /// <summary>
    ///     A C# 15 union as the row of a query. No provider translates a match over its cases, so a query hands one on as it is and refuses every
    ///     other pair, in the words for a member of a row. A list of unions came out empty and an object took the union's own <c>Value</c>, without a
    ///     word; any other pair was refused for a member or a parameter called 'value' (round 37, P-14).
    /// </summary>
    public sealed class UnionRowTests
    {
        private const string Pets = """
            #nullable enable
            using System.Collections.Generic; using System.Linq; using DwarfMapper;
            namespace Demo;
            public class Cat { public int Number { get; set; } = 7; }
            public class Dog { public int Number { get; set; } = 8; }
            public class CatDto { public int Number { get; set; } }
            public class DogDto { public int Number { get; set; } }
            public union Pet(Cat, Dog);
            public union PetDto(CatDto, DogDto);
            public class Whatever { public object? Value { get; set; } }

            """;

        [Theory]
        [InlineData("a union", "Pet", "PetDto")]
        [InlineData("a union that need not be there", "Pet?", "PetDto?")]
        [InlineData("a union into one that need not be there", "Pet", "PetDto?")]
        [InlineData("a union out of one of its cases", "CatDto", "PetDto")]
        [InlineData("an object out of a union", "Pet", "Whatever")]
        [InlineData("anything out of a union", "Pet", "object")]
        [InlineData("a list of unions", "List<Pet>", "List<PetDto>")]
        [InlineData("a list of lists of unions", "List<List<Pet>>", "List<List<PetDto>>")]
        public void A_row_is_refused_where_a_member_is(string what, string from, string to)
        {
            var row = Reported(from, to, "public partial IQueryable<" + to + "> One(IQueryable<" + from + "> rows);");

            Assert.StartsWith("DWARF113 Error: 'One' maps 'Demo.", row, StringComparison.Ordinal);
            Assert.Contains("is a C# 15 union type. A union is not projected: ", row, StringComparison.Ordinal);
            Assert.Equal((what, Reported(from, to, "public partial IQueryable<HolderDto> Held(IQueryable<Holder> rows);")), (what, row));
        }

        [Theory]
        [InlineData("a union", "Pet", "new Cat()", "")]
        [InlineData("a union that is there", "Pet?", "new Cat()", "!.Value")]
        [InlineData("a list of unions", "List<Pet>", "new List<Pet> { new Cat() }", "[0]")]
        [InlineData("an array of unions", "Pet[]", "new Pet[] { new Cat() }", "[0]")]
        public void A_union_is_handed_on_as_it_is(string what, string type, string row, string read)
        {
            var source = Source(type, type, "public partial IQueryable<" + type + "> One(IQueryable<" + type + "> rows); public partial IQueryable<HolderDto> Held(IQueryable<Holder> rows);") + $$"""
                public static class Probe
                {
                    public static string Run()
                    {
                        {{type}} row = {{row}};
                        return Of(new M().One(new List<{{type}}> { row }.AsQueryable()).Single(){{read}}) + "|" +
                               Of(M.OneExpression.Compile()(row){{read}}) + "|" +
                               Of(new M().Held(new List<Holder> { new() { One = row } }.AsQueryable()).Single().One{{read}});
                    }

                    private static string Of(Pet pet) => pet is Cat cat ? "Cat " + cat.Number : "no cat";
                }
                """;
            var run = Roslyn512Harness.CompilesClean(source);

            Assert.Equal((what, "Cat 7|Cat 7|Cat 7"), (what, Roslyn512Harness.Invoke(run, "Demo.Probe", "Run")));
        }

        private static string Source(string from, string to, string queries)
        {
            return Pets + "public class Holder { public " + from + " One { get; set; } = default!; } public class HolderDto { public " + to + " One { get; set; } = default!; } " +
                   "[DwarfMapper] public partial class M { " + queries + " }\n";
        }

        private static string Reported(string from, string to, string queries)
        {
            return string.Join("\n", Roslyn512Harness.Run(Source(from, to, queries)).GeneratorDiagnostics
                                                     .Where(d => d.Severity >= DiagnosticSeverity.Warning && d.Id is not ("DWARF078" or "DWARF096"))
                                                     .Select(d => d.Id + " " + d.Severity + ": " + d.GetMessage(CultureInfo.InvariantCulture))
                                                     .Order(StringComparer.Ordinal));
        }
    }
}
