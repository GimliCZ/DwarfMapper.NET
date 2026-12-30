// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     <b>A directive that names a pair is about it, whatever the elements of a tuple in its types are called</b> (round 37, M-70).
    ///     An attribute cannot write those names (CS8970). Without them the directive was said to match no mapped pair, so there was no way
    ///     to write one.
    /// </summary>
    public class DirectiveForAPairWithTuplesTests
    {
        private const string Types = """
                                     #nullable enable
                                     using System; using System.Collections.Generic; using System.Linq; using DwarfMapper;
                                     namespace Demo;
                                     public class Crate<T> { public int Number { get; set; } = 7; public int Other { get; set; } = 5; public string? Note { get; set; } public T? What { get; set; } }
                                     public class CrateDto<T> { public int Number { get; set; } public int Other { get; set; } public string? Note { get; set; } = "init"; public T? What { get; set; } }
                                     public class Chest<T> { public int Number { get; set; } }
                                     public class ChestDto<T> { public int Number { get; set; } }
                                     public class Room<T> { public class Crate { public int Number { get; set; } = 7; public T? What { get; set; } } public class CrateDto { public int Number { get; set; } public T? What { get; set; } } }

                                     """;

        private static readonly string[] Modes = ["", "(ReferenceHandling = ReferenceHandlingStrategy.Preserve)", "(OnCycle = OnCycleStrategy.SetNull)"];

        /// <summary>Each kind of directive, on the map of the pair, on that of a list of them, and on an update.</summary>
        [Theory]
        [InlineData("[MapIgnore<CrateDto<ValueTuple<int, int>>>(\"Number\")]", "0|null")]
        [InlineData("[MapValue<CrateDto<ValueTuple<int, int>>>(\"Number\", 42)]", "42|null")]
        [InlineData("[MapProperty<Crate<ValueTuple<int, int>>, CrateDto<ValueTuple<int, int>>>(\"Other\", \"Number\")]", "5|null")]
        [InlineData("[MapNullSkip<Crate<ValueTuple<int, int>>, CrateDto<ValueTuple<int, int>>>]", "7|init")]
        public void It_is_followed(string directive, string expected)
        {
            foreach (var mode in Modes)
            {
                Assert.Equal((mode, "", expected), (mode, Reported(directive, mode, One), Read(directive, mode, One, "new M().Map(new())")));
                Assert.Equal((mode, "", expected), (mode, Reported(directive, mode, List), Read(directive, mode, List, "new M().Map(new List<Crate<(int A, int B)>> { new() })[0]")));
                Assert.Equal((mode, "", expected), (mode, Reported(directive, mode, Update), Read(directive, mode, Update, "Put(new())")));
            }
        }

        private const string One = "public partial CrateDto<(int A, int B)> Map(Crate<(int A, int B)> c);";
        private const string List = "public partial List<CrateDto<(int A, int B)>> Map(List<Crate<(int A, int B)>> all);";
        private const string Update = "public partial void Map(Crate<(int A, int B)> c, CrateDto<(int A, int B)> into);";

        /// <summary>A query is its own reader of them.</summary>
        [Fact]
        public void A_query_follows_it()
        {
            const string query = "public partial IQueryable<CrateDto<(int A, int B)>> Map(IQueryable<Crate<(int A, int B)>> all);";
            const string directive = "[MapIgnore<CrateDto<ValueTuple<int, int>>>(\"Number\")]";

            Assert.Equal(("", "0|null"), (Reported(directive, "", query), Read(directive, "", query, "new M().Map(new List<Crate<(int A, int B)>> { new() }.AsQueryable()).Single()")));
        }

        /// <summary>The tuple may lie deeper in the type.</summary>
        [Theory]
        [InlineData("Crate<(int A, int B)>", "CrateDto<(int, int)>")]
        [InlineData("Crate<(int A, int B)[]>", "CrateDto<ValueTuple<int, int>[]>")]
        [InlineData("Crate<List<(int A, int B)>>", "CrateDto<List<ValueTuple<int, int>>>")]
        [InlineData("Crate<((int A, int B) C, int D)>", "CrateDto<ValueTuple<ValueTuple<int, int>, int>>")]
        [InlineData("Room<(int A, int B)>.Crate", "Room<ValueTuple<int, int>>.CrateDto")]
        public void It_is_found_wherever_the_tuple_is(string from, string named)
        {
            Assert.Equal(("", "0"), Ignored(from, named));
        }

        /// <summary>A type that differs in anything else is another one.</summary>
        [Theory]
        [InlineData("another element", "Crate<(int A, string B)>", "CrateDto<ValueTuple<int, int>>")]
        [InlineData("another rank", "Crate<(int A, int B)[]>", "CrateDto<ValueTuple<int, int>[,]>")]
        [InlineData("another element of an array", "Crate<(int A, int B)[]>", "CrateDto<ValueTuple<int, string>[]>")]
        [InlineData("an array", "Crate<(int A, int B)[]>", "CrateDto<ValueTuple<int, int>>")]
        [InlineData("no array", "Crate<(int A, int B)>", "CrateDto<int[]>")]
        [InlineData("another type of as many arguments", "Crate<(int A, int B)>", "ChestDto<ValueTuple<int, int>>")]
        [InlineData("in another type", "Room<(int A, int B)>.Crate", "Room<int>.CrateDto")]
        public void Another_type_is_not_meant(string what, string from, string named)
        {
            Assert.Equal((what, "DWARF056", "7"), (what, Ignored(from, named).Reported, Ignored(from, named).Number));
        }

        private static (string Reported, string Number) Ignored(string from, string named)
        {
            ArgumentNullException.ThrowIfNull(from);
            var directive = $"[MapIgnore<{named}>(\"Number\")]";
            var map = $"public partial {from.Replace("Crate", "CrateDto", StringComparison.Ordinal)} Map({from} c);";
            return (Reported(directive, "", map), GeneratorTestHarness.RunProbe(Mapper(directive, "", map) + "public static class Probe { public static string Run() => new M().Map(new()).Number.ToString(); }"));
        }

        private static string Reported(string directive, string mode, string map)
        {
            return string.Join(",", GeneratorTestHarness.Run(Mapper(directive, mode, map)).Diagnostics
                                                        .Where(d => d.Id == "DWARF056" || d.Severity == DiagnosticSeverity.Error).Select(d => d.Id));
        }

        private static string Read(string directive, string mode, string map, string made)
        {
            return GeneratorTestHarness.RunProbe(Mapper(directive, mode, map) +
                                                 $"public static class Probe {{ public static string Run() {{ var d = {made}; return d.Number + \"|\" + (d.Note ?? \"null\"); }} " +
                                                 "private static CrateDto<(int A, int B)> Put(Crate<(int A, int B)> c) { var into = new CrateDto<(int A, int B)>(); " +
                                                 (map == Update ? "new M().Map(c, into); " : "") + "return into; } }");
        }

        private static string Mapper(string directive, string mode, string map)
        {
            return Types + "[DwarfMapper" + mode + "] " + directive + " public partial class M { " + map + " } ";
        }
    }
}
