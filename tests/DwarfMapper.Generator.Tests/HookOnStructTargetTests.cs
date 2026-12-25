// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     Round 37 H-02: an <c>[AfterMap]</c> hook that takes a struct target by value changes a copy, so it is refused
    ///     (DWARF023). Only the declared map said so. A <c>[GenerateMap]</c> pair, a nested member, an element and a
    ///     <c>[MapDerivedType]</c> dispatch left the hook out without a word. A struct that is <c>readonly</c> has nothing
    ///     such a hook could lose, so there it runs.
    /// </summary>
    public class HookOnStructTargetTests
    {
        private const string Head = """
                                    #nullable enable
                                    using System;
                                    using System.Collections.Generic;
                                    using System.Linq;
                                    using DwarfMapper;
                                    namespace Demo;
                                    public static class Log { public static string Text = ""; public static void Add(string s) => Text += s + " "; }
                                    public interface IHasX { int X { get; } }
                                    public abstract class Animal { public int X { get; set; } }
                                    public class Dog : Animal { }
                                    public class One { public Dog D { get; set; } = new(); }
                                    public class OneDto { public Dto D { get; set; } }
                                    public class Many { public List<Dog> D { get; set; } = new(); }
                                    public class ManyDto { public List<Dto> D { get; set; } = new(); }
                                    public class ManyArray { public Dto[] D { get; set; } = []; }
                                    public class Keyed { public Dictionary<string, Dog> D { get; set; } = new(); }
                                    public class KeyedDto { public Dictionary<string, Dto> D { get; set; } = new(); }

                                    """;

        private const string Mutable = "public struct Dto : IHasX { public int X { get; set; } }\n";
        private const string Fixed = "public readonly record struct Dto(int X) : IHasX;\n";

        /// <summary>Every way a mapper reaches the pair Dog to Dto: the mapper's declarations, and the call that maps one.</summary>
        public static TheoryData<string, string, string> Doors => new()
        {
            { "", "public partial Dto Map(Dog s);", "new M().Map(dog)" },
            { "[GenerateMap<Dog, Dto>] ", "", "new M().Map(dog)" },
            { "", "public partial OneDto Map(One s);", "new M().Map(new One { D = dog }).D" },
            { "", "public partial ManyDto Map(Many s);", "new M().Map(new Many { D = { dog } }).D[0]" },
            { "", "public partial ManyArray Map(Many s);", "new M().Map(new Many { D = { dog } }).D[0]" },
            { "", "public partial KeyedDto Map(Keyed s);", "new M().Map(new Keyed { D = { [\"k\"] = dog } }).D[\"k\"]" },
            { "", "[MapDerivedType(typeof(Dog), typeof(Dto))] public partial Dto Map(Animal s);", "new M().Map((Animal)dog)" },
            { "", "[MapDerivedType(typeof(Dog), typeof(Dto))] public partial Dto Map(Animal s); private static Dto Make(Dog s) => new() { X = s.X };", "new M().Map((Animal)dog)" }
        };

        [Theory]
        [MemberData(nameof(Doors))]
        public void A_hook_that_takes_a_mutable_struct_by_value_is_refused_at_every_door(string attributes, string door, string call)
        {
            foreach (var parameters in new[] { "Dto d", "Animal s, Dto d", "object d", "IHasX d" })
            {
                var source = Source(Mutable, attributes, door, "[AfterMap] private static void Fix(" + parameters + ") => Log.Add(\"ran\");", call);

                var message = Assert.Single(GeneratorAssert.Reports(source, "DWARF023")).GetMessage(CultureInfo.InvariantCulture);
                Assert.Contains("'Fix'", message, StringComparison.Ordinal);
                Assert.Contains("'ref Demo.Dto'", message, StringComparison.Ordinal);
            }
        }

        /// <summary>A dispatch and the arm synthesized for it are two maps into one struct, declared at one method.</summary>
        [Fact]
        public void A_dispatch_and_its_synthesized_arm_say_it_once()
        {
            var source = Source(Mutable, "", "[MapDerivedType(typeof(Dog), typeof(Dto))] public partial Dto Map(Animal s);", "[AfterMap] private static void Fix(Dto d) { }", "new M().Map((Animal)dog)");

            Assert.Single(GeneratorAssert.Reports(source, "DWARF023"));
        }

        /// <summary>
        ///     The refusal is about one hook and one pair. The mapper used to be withheld as a whole (DWARF078), which put a
        ///     CS8795 on every other map it declares.
        /// </summary>
        [Theory]
        [InlineData("Dto d", "DWARF023")]
        [InlineData("ref object d", "DWARF109")]
        public void The_mapper_is_generated_without_the_hook(string parameter, string id)
        {
            var source = Source(Mutable, "", "public partial Dto Map(Dog s);", "[AfterMap] private static void Fix(" + parameter + ") { }", "new M().Map(dog)");

            GeneratorAssert.Reports(source, id);
            GeneratorAssert.DoesNotReport(source, "DWARF078");
        }

        [Theory]
        [MemberData(nameof(Doors))]
        public void By_ref_it_runs_and_its_change_arrives(string attributes, string door, string call)
        {
            Assert.Equal("105 fix ", Run(Source(Mutable, attributes, door, "[AfterMap] private static void Fix(ref Dto d) { d.X += 100; Log.Add(\"fix\"); }", call)));
        }

        [Theory]
        [MemberData(nameof(Doors))]
        public void A_readonly_struct_has_nothing_to_lose_so_a_by_value_hook_runs(string attributes, string door, string call)
        {
            ArgumentNullException.ThrowIfNull(door);
            var construct = door.Replace("new() { X = s.X }", "new(s.X)", StringComparison.Ordinal);
            foreach (var parameters in new[] { "Dto d", "Animal s, Dto d", "object d", "IHasX d" })
                Assert.Equal("5 ran ", Run(Source(Fixed, attributes, construct, "[AfterMap] private static void See(" + parameters + ") { if ((object)d is Dto) Log.Add(\"ran\"); }", call)));
        }

        /// <summary>Nor has an <c>in</c> parameter: the compiler lets the hook change nothing through it.</summary>
        [Theory]
        [MemberData(nameof(Doors))]
        public void An_in_parameter_has_nothing_to_lose_so_the_hook_runs(string attributes, string door, string call)
        {
            Assert.Equal("5 ran ", Run(Source(Mutable, attributes, door, "[AfterMap] private static void See(in Dto d) => Log.Add(\"ran\");", call)));
        }

        /// <summary>The other way out the message names: a parameter type the struct does not convert to.</summary>
        [Theory]
        [MemberData(nameof(Doors))]
        public void A_hook_for_another_type_says_nothing_about_the_struct(string attributes, string door, string call)
        {
            var source = Source(Mutable, attributes, door, "[AfterMap] private static void Fix(OneDto d) => Log.Add(\"box\");", call);

            GeneratorAssert.DoesNotReport(source, "DWARF023");
        }

        private static string Source(string dto, string attributes, string door, string hook, string call)
        {
            return Head + dto + attributes + "[DwarfMapper] public partial class M { " + door + " " + hook + " }\n" + $$"""
                public static class Probe
                {
                    public static string Run()
                    {
                        var dog = new Dog { X = 5 };
                        var x = {{call}}.X;
                        return x + " " + Log.Text;
                    }
                }
                """;
        }

        private static string? Run(string source)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.True(assembly is not null, string.Join("\n", diagnostics.Concat(errors)));
            return assembly.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null)?.ToString();
        }
    }
}
