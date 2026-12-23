// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Linq;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     Round 37 H-04: the generated body calls a hook by its name, and where the mapper has several methods of that name
    ///     C# chose among them by the types of the arguments - the map's own types, more derived than those the hook
    ///     declares. Of two hooks <c>H(Animal, AnimalDto)</c> and <c>H(Dog, DogDto)</c> the second ran twice for a dog and
    ///     the first never; a plain method <c>H(Dog, DogDto)</c> ran in place of the hook. Nothing reported it.
    /// </summary>
    public class HookOverloadTests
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
                                    public class Animal { public int X { get; set; } }
                                    public class Dog : Animal { public Dog? Friend { get; set; } }
                                    public class AnimalDto : IHasX { public int X { get; set; } }
                                    public class DogDto : AnimalDto { public DogDto? Friend { get; set; } }
                                    public class One { public Dog D { get; set; } = new(); }
                                    public class OneDto { public DogDto D { get; set; } = new(); }
                                    public class Many { public List<Dog> D { get; set; } = new(); }
                                    public class ManyDto { public List<DogDto> D { get; set; } = new(); }

                                    """;

        private const string TwoAfter = "[AfterMap] private void H(Animal s, AnimalDto d) => Log.Add(\"animal\"); [AfterMap] private void H(Dog s, DogDto d) => Log.Add(\"dog\");";

        [Theory]
        [InlineData("two after hooks", TwoAfter, "animal dog ")]
        [InlineData("an after hook and a plain method", "[AfterMap] private void H(Animal s, AnimalDto d) => Log.Add(\"animal\"); private void H(Dog s, DogDto d) => Log.Add(\"NOT-A-HOOK\");", "animal ")]
        [InlineData("two before hooks", "[BeforeMap] private void H(Animal s) => Log.Add(\"animal\"); [BeforeMap] private void H(Dog s) => Log.Add(\"dog\");", "animal dog ")]
        [InlineData("a before hook and a plain method", "[BeforeMap] private void H(Animal s) => Log.Add(\"animal\"); private void H(Dog s) => Log.Add(\"NOT-A-HOOK\");", "animal ")]
        [InlineData("the target alone", "[AfterMap] private void H(object d) => Log.Add(\"object\"); [AfterMap] private void H(IHasX d) => Log.Add(\"interface\"); [AfterMap] private void H(AnimalDto d) => Log.Add(\"animal\"); [AfterMap] private void H(DogDto d) => Log.Add(\"dog\");", "object interface animal dog ")]
        [InlineData("crossed parameters, a CS0121 until now", "[AfterMap] private void H(Dog s, AnimalDto d) => Log.Add(\"first\"); [AfterMap] private void H(Animal s, DogDto d) => Log.Add(\"second\");", "first second ")]
        [InlineData("a ref target", "[AfterMap] private void H(Animal s, ref DogDto d) => Log.Add(\"animal\"); private void H(Dog s, ref DogDto d) => Log.Add(\"NOT-A-HOOK\");", "animal ")]
        [InlineData("a static and an instance method", "[AfterMap] private static void H(Animal s, AnimalDto d) => Log.Add(\"animal\"); private void H(Dog s, DogDto d) => Log.Add(\"NOT-A-HOOK\");", "animal ")]
        [InlineData("a generic method", "[AfterMap] private void H(AnimalDto d) => Log.Add(\"animal\"); private void H<T>(T d) => Log.Add(\"NOT-A-HOOK\");", "animal ")]
        [InlineData("a keyword for a name", "[AfterMap] private void @class(Animal s, AnimalDto d) => Log.Add(\"animal\"); private void @class(Dog s, DogDto d) => Log.Add(\"NOT-A-HOOK\");", "animal ")]
        [InlineData("a dynamic source", "[BeforeMap] private void H(dynamic s) => Log.Add(\"dynamic\"); [BeforeMap] private void H(Dog s) => Log.Add(\"dog\");", "dynamic dog ")]
        [InlineData("a dynamic target", "[AfterMap] private void H(Animal s, dynamic d) => Log.Add(\"dynamic\"); private void H(Dog s, DogDto d) => Log.Add(\"NOT-A-HOOK\");", "dynamic ")]
        public void The_hook_that_was_declared_runs(string because, string hooks, string expected)
        {
            Assert.Equal(because + ": " + expected, because + ": " + Run("", "public partial DogDto Map(Dog s);", hooks, "m.Map(dog)"));
        }

        /// <summary>C# leaves an override out of the candidates and looks at the method it overrides, beside that one's overloads.</summary>
        [Fact]
        public void An_override_runs_although_its_base_class_has_a_closer_overload()
        {
            const string baseClass = "public abstract class Base { public virtual void H(AnimalDto d) => Log.Add(\"NOT-THE-OVERRIDE\"); public void H(DogDto d) => Log.Add(\"NOT-A-HOOK\"); }\n";

            Assert.Equal("animal ", Run(baseClass, "public partial DogDto Map(Dog s);", "[AfterMap] public override void H(AnimalDto d) => Log.Add(\"animal\");", "m.Map(dog)", " : Base"));
        }

        /// <summary>
        ///     The <c>Map</c> of a <c>[GenerateMap]</c> pair is not declared by the mapper, so no symbol of that name shows. A
        ///     hook called <c>Map</c> called the generated map instead, from inside it, without end.
        /// </summary>
        [Fact]
        public void A_hook_named_as_the_generated_map_does_not_call_the_map()
        {
            const string hooks = "[BeforeMap] private void Map(Animal s) => Log.Add(\"animal\");";
            var generated = GeneratorAssert.CompilesClean(Source("", "", hooks, "m.Map(dog)", attributes: "[GenerateMap<Dog, DogDto>] "));

            Assert.DoesNotContain("Map(src);", generated, StringComparison.Ordinal);
            Assert.Equal("animal ", Run("", "", hooks, "m.Map(dog)", attributes: "[GenerateMap<Dog, DogDto>] "));
        }

        [Theory]
        [InlineData("[GenerateMap<Dog, DogDto>] ", "", "", "m.Map(dog)")]
        [InlineData("", "", "public partial void Update(Dog s, DogDto d);", "m.Update(dog, new DogDto())")]
        [InlineData("", "", "public partial OneDto Map(One s);", "m.Map(new One { D = dog })")]
        [InlineData("", "", "public partial ManyDto Map(Many s);", "m.Map(new Many { D = { dog } })")]
        [InlineData("", "OnCycle = OnCycleStrategy.SetNull", "public partial DogDto Map(Dog s);", "m.Map(dog)")]
        [InlineData("", "ReferenceHandling = ReferenceHandlingStrategy.Preserve", "public partial DogDto Map(Dog s);", "m.Map(dog)")]
        [InlineData("[MapConstructor<Dog, DogDto>(nameof(Make))] [GenerateMap<Dog, DogDto>] ", "", "private static DogDto Make(Dog s) => new();", "m.Map(dog)")]
        public void It_runs_from_every_kind_of_map(string attributes, string options, string door, string call)
        {
            const string hooks = "[BeforeMap] private void B(Animal s) => Log.Add(\"b-animal\"); [BeforeMap] private void B(Dog s) => Log.Add(\"b-dog\"); " + TwoAfter;

            Assert.Equal("b-animal b-dog animal dog ", Run("", door, hooks, call, attributes: attributes, options: options));
        }

        /// <summary>A name of its own needs no cast, and neither does an argument of exactly the declared type.</summary>
        [Fact]
        public void The_call_is_written_plainly_where_nothing_else_could_answer_it()
        {
            var alone = GeneratorAssert.CompilesClean(Source("", "public partial DogDto Map(Dog s);", "[BeforeMap] private void B(Animal s) { } [AfterMap] private void A(Animal s, AnimalDto d) { }", "m.Map(dog)"));
            Assert.Contains("B(s);", alone, StringComparison.Ordinal);
            Assert.Contains("A(s, __dwarf_target);", alone, StringComparison.Ordinal);

            var exact = GeneratorAssert.CompilesClean(Source("", "public partial DogDto Map(Dog s);", "[AfterMap] private void H(Dog s, DogDto d) { } private void H(Animal s, AnimalDto d) { }", "m.Map(dog)"));
            Assert.Contains("H(s, __dwarf_target);", exact, StringComparison.Ordinal);

            // "Map" is taken only where a [GenerateMap] pair adds it.
            var map = GeneratorAssert.CompilesClean(Source("", "public partial DogDto Convert(Dog s);", "[BeforeMap] private void Map(Animal s) { }", "m.Convert(dog)"));
            Assert.Contains("Map(s);", map, StringComparison.Ordinal);
        }

        private static string Source(string types, string door, string hooks, string call, string baseList = "", string attributes = "", string options = "")
        {
            return Head + types + attributes + "[DwarfMapper(" + options + ")] public partial class M" + baseList + " { " + door + " " + hooks + " }\n" + $$"""
                public static class Probe
                {
                    public static string Run()
                    {
                        var m = new M();
                        var dog = new Dog { X = 5 };
                        {{call}};
                        return Log.Text;
                    }
                }
                """;
        }

        private static string? Run(string types, string door, string hooks, string call, string baseList = "", string attributes = "", string options = "")
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(Source(types, door, hooks, call, baseList, attributes, options));
            Assert.True(assembly is not null, string.Join("\n", diagnostics.Concat(errors)));
            return assembly.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null)?.ToString();
        }
    }
}
