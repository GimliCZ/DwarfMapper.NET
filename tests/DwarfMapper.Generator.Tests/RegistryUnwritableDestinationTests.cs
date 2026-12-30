// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using DwarfMapper.Generator.Registry;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     The <c>[MapTo]</c> registry builds an object with <c>new T { … }</c> and assigns T's writable members, and its
    ///     completeness gate walks those members too. A destination with NO writable member had nothing to complain about,
    ///     so it came back empty whatever the source held: <c>Money?</c> into <c>Price?</c> was null, a
    ///     <c>DateTimeOffset</c> into a <c>DateOnly</c> was 0001-01-01, and nothing reported it (round 37, R-07). The same
    ///     blind spot dropped a single read-only member beside writable ones, which the class model refuses as DWARF007
    ///     (R-08).
    /// </summary>
    public class RegistryUnwritableDestinationTests
    {
        private const string Types = """
                                     #nullable enable
                                     using System;
                                     using System.Collections.Generic;
                                     using DwarfMapper;
                                     namespace Demo;
                                     public enum Kind { A, B }
                                     public enum KindDto { A, B }
                                     public struct Money { public int Cents { get; set; } }
                                     public struct Price { public int Cents { get; set; } }
                                     public class Wallet { public int Cents { get; set; } }
                                     public class Purse { public int Cents { get; set; } }
                                     public readonly struct Coin { public Coin(int cents) => Cents = cents; public int Cents { get; } }
                                     public class Marker { }
                                     public struct MarkerStruct { }
                                     public struct Ping { public string Type => "ping"; }

                                     """;

        [Theory]
        // A nullable value: C# lifts only what it converts implicitly, and the registry unwraps nothing itself.
        [InlineData("Money?", "Price?")]
        [InlineData("Money?", "Price")]
        [InlineData("Money", "Price?")]
        [InlineData("Wallet", "Price?")]
        [InlineData("Wallet?", "Price?")]
        [InlineData("Money?", "Purse")]
        [InlineData("Kind?", "KindDto?")]
        [InlineData("Kind?", "int?")]
        [InlineData("int?", "Kind?")]
        [InlineData("long?", "int?")]
        [InlineData("DateTime?", "DateOnly?")]
        [InlineData("List<Money?>", "List<Price?>")]
        [InlineData("Money?[]", "Price?[]")]
        // A struct that holds a value and lets nobody write it.
        [InlineData("DateTimeOffset", "DateOnly")]
        [InlineData("TimeSpan", "TimeOnly")]
        [InlineData("Money", "Guid")]
        [InlineData("Wallet", "Coin")]
        [InlineData("KeyValuePair<long, string>", "KeyValuePair<int, string>")]
        [InlineData("List<DateTimeOffset>", "List<DateOnly>")]
        public void A_value_the_registry_cannot_write_is_refused(string source, string destination)
        {
            var (diagnostics, generated) = GeneratorTestHarness.RunMapToWithSource(Pair(source, destination, "default!"),
                NullableContextOptions.Enable);

            var refusal = Assert.Single(diagnostics);
            Assert.Equal("DWARFR05", refusal.Id);
            Assert.Contains("'Item' → 'Item' on 'Dst'", refusal.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.Empty(generated);
        }

        [Theory]
        [InlineData("int?", "long?", "5", "5")]
        [InlineData("int", "long?", "5", "5")]
        [InlineData("Money?", "Money?", "new Money { Cents = 5 }", "Demo.Money")]
        [InlineData("Guid", "Guid?", "Guid.Empty", "00000000-0000-0000-0000-000000000000")]
        [InlineData("Money", "Price", "new Money { Cents = 5 }", "Demo.Price")]
        // Nothing to lose: the destination holds no value of its own, so an empty one is the whole map.
        [InlineData("Wallet", "Marker", "new Wallet()", "Demo.Marker")]
        [InlineData("Wallet", "MarkerStruct", "new Wallet()", "Demo.MarkerStruct")]
        [InlineData("Wallet", "Ping", "new Wallet()", "Demo.Ping")]
        public void A_pair_the_registry_can_carry_still_maps(string source, string destination, string value, string expected)
        {
            var (diagnostics, answer) = Execute(Pair(source, destination, value) + "\npublic static class Probe { public static object? Run() => new Src().ToDst().Item; }");

            Assert.Empty(diagnostics);
            Assert.Equal(expected, answer);
        }

        [Theory]
        [InlineData("Price?")]
        [InlineData("int")]
        [InlineData("DateTime")]
        [InlineData("object")]
        [InlineData("Guid")]
        [InlineData("Coin")]
        [InlineData("KeyValuePair<int, string>")]
        // An enum has no member to write, and a type is no map of itself.
        [InlineData("KindDto")]
        [InlineData("Src")]
        public void A_target_the_registry_cannot_write_is_not_mappable(string target)
        {
            var (diagnostics, generated) = GeneratorTestHarness.RunMapToWithSource(
                Types + "[MapTo(typeof(" + target + "))] public class Src { public int Cents { get; set; } }",
                NullableContextOptions.Enable);

            Assert.Equal("DWARFR01", Assert.Single(diagnostics).Id);
            Assert.Empty(generated);
        }

        [Theory]
        [InlineData("Marker")]
        [InlineData("MarkerStruct")]
        [InlineData("Ping")]
        [InlineData("Price")]
        public void A_target_with_nothing_to_lose_still_maps(string target)
        {
            var (diagnostics, answer) = Execute(Types +
                                                "[MapTo(typeof(" + target + "))] public class Src { public int Cents { get; set; } }\n" +
                                                "public static class Probe { public static object? Run() => new Src().To" + target + "(); }");

            Assert.Empty(diagnostics);
            Assert.Equal("Demo." + target, answer);
        }

        [Theory]
        [InlineData("public string Note { get; } = \"kept\";")]
        [InlineData("public string Note => \"kept\";")]
        [InlineData("public string Note { get; private set; } = \"kept\";")]
        [InlineData("public readonly string Note = \"kept\";")]
        public void A_read_only_member_a_source_member_matches_is_reported(string note)
        {
            // The target's own member, and one a nested type declares.
            const string source = "public int Id { get; set; } public string Note { get; set; } = \"lost\";";
            var (target, ofTheTarget) = GeneratorTestHarness.RunMapToWithSource(
                Types + "[MapTo(typeof(Dst))] public class Src { " + source + " } public class Dst { public int Id { get; set; } " + note + " }",
                NullableContextOptions.Enable);
            var (nested, ofTheNested) = GeneratorTestHarness.RunMapToWithSource(
                Types + "public class Leaf { " + source + " } public class LeafDto { public int Id { get; set; } " + note + " }\n" +
                "[MapTo(typeof(Dst))] public class Src { public Leaf Item { get; set; } = new(); } public class Dst { public LeafDto Item { get; set; } = new(); }",
                NullableContextOptions.Enable);

            // The class model's answer to the same pair, which is the rule the registry's id restates.
            var classModel = GeneratorTestHarness.Run(
                Types + "public class Src { " + source + " } public class Dst { public int Id { get; set; } " + note + " }\n" +
                "[DwarfMapper] public partial class M { public partial Dst Map(Src s); }",
                NullableContextOptions.Enable).Diagnostics;

            Assert.Contains(classModel, d => d.Id == "DWARF007");
            Assert.Equal("DWARFR18", Assert.Single(target).Id);
            Assert.Equal(
                "Destination member 'Note' on 'Dst' is read-only; a matching source value cannot be assigned and would be lost (make it settable, or write [MapIgnore] on the source member if " +
                "that is intentional)",
                target[0].GetMessage(CultureInfo.InvariantCulture));
            Assert.Equal("DWARFR18", Assert.Single(nested).Id);
            Assert.Equal(
                "Destination member 'Note' on 'LeafDto' is read-only; a matching source value cannot be assigned and would be lost (make it settable, or map the pair with the [DwarfMapper] class " +
                "model, where [MapIgnore<LeafDto>(\"Note\")] states that losing it is intentional)",
                nested[0].GetMessage(CultureInfo.InvariantCulture));
            // Neither is mapped all the same, nor by a call to a map that was not written.
            Assert.Empty(ofTheTarget);
            Assert.Empty(ofTheNested);
        }

        [Fact]
        public void An_inherited_read_only_member_is_reported_and_each_member_once()
        {
            var diagnostics = GeneratorTestHarness.RunMapTo(Types + """
                                                                    public class Base { public string Note { get; } = "kept"; public int Rank { get; } }
                                                                    public class Dst : Base { public int Id { get; set; } }
                                                                    [MapTo(typeof(Dst))] public class Src { public int Id { get; set; } public string Note { get; set; } = "lost"; public int Rank { get; set; } }
                                                                    """,
                NullableContextOptions.Enable);

            Assert.Equal(["DWARFR18: 'Note' on 'Dst'", "DWARFR18: 'Rank' on 'Dst'"], diagnostics.Select(Named));
        }

        [Fact]
        public void A_source_member_that_is_ignored_or_sent_elsewhere_loses_nothing()
        {
            var (diagnostics, answer) = Execute(Types + """
                                                        [MapTo(typeof(Dst))] public class Src
                                                        {
                                                            [MapIgnore] public string Note { get; set; } = "lost";
                                                            [MapProperty("Other")] public string Rank { get; set; } = "sent";
                                                        }
                                                        public class Dst { public string Note { get; } = "kept"; public string Rank { get; } = "kept"; public string Other { get; set; } = ""; }
                                                        public static class Probe { public static object? Run() { var d = new Src().ToDst(); return d.Note + " " + d.Rank + " " + d.Other; } }
                                                        """);

            Assert.Empty(diagnostics);
            Assert.Equal("kept kept sent", answer);
        }

        /// <summary>
        ///     A read-only member the caller NAMES is the directive's error, and only that: DWARFR17 already says the name
        ///     binds nothing the registry can write.
        /// </summary>
        [Fact]
        public void A_read_only_member_the_caller_names_is_reported_once_at_the_directive()
        {
            var diagnostics = GeneratorTestHarness.RunMapTo(Types + """
                                                                    [MapTo(typeof(Dst))] public class Src
                                                                    {
                                                                        [MapProperty("Note")] public string Text { get; set; } = "lost";
                                                                    }
                                                                    public class Dst { public string Note { get; } = "kept"; }
                                                                    """,
                NullableContextOptions.Enable);

            Assert.Equal(["DWARFR17: 'Note' on 'Dst'"], diagnostics.Select(Named));
        }

        private static string Pair(string source, string destination, string value)
        {
            return Types +
                   "[MapTo(typeof(Dst))] public class Src { public " + source + " Item { get; set; } = " + value + "; }\n" +
                   "public class Dst { public " + destination + " Item { get; set; } = default!; }";
        }

        private static string Named(Diagnostic diagnostic)
        {
            var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
            var from = message.IndexOf('\'', StringComparison.Ordinal);
            var on = message.IndexOf("' on '", from, StringComparison.Ordinal);
            return diagnostic.Id + ": " + message[from..(message.IndexOf('\'', on + 6) + 1)];
        }

        private static (IReadOnlyList<Diagnostic> Diagnostics, string? Answer) Execute(string source)
        {
            var compilation = GeneratorTestHarness.BuildCompilation("RegistryUnwritable_" + Guid.NewGuid().ToString("N"), source, NullableContextOptions.Enable);
            CSharpGeneratorDriver.Create(new MapToGenerator()).RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
            using var image = new MemoryStream();
            var emitted = output.Emit(image);
            Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
            var probe = Assembly.Load(image.ToArray()).GetType("Demo.Probe")?.GetMethod("Run");
            return (diagnostics, Convert.ToString(probe?.Invoke(null, null), CultureInfo.InvariantCulture));
        }
    }
}
