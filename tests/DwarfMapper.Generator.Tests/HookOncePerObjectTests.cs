// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     Round 37, E-02 and M-05. A <c>[BeforeMap]</c> or <c>[AfterMap]</c> hook runs once for every object the mapper
    ///     maps: under every reference mode, wherever the object is held, and behind a <c>[MapDerivedType]</c> dispatch,
    ///     whose own map and whose arm's map are two maps of one object.
    /// </summary>
    public class HookOncePerObjectTests
    {
        private const string None = "";
        private const string SetNull = "OnCycle = OnCycleStrategy.SetNull";
        private const string Preserve = "ReferenceHandling = ReferenceHandlingStrategy.Preserve";

        private const string Types = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Threading.Tasks;
            using DwarfMapper;
            namespace Demo;
            /*aliases*/
            public static class Log { public static string Text = ""; public static void Add(string s) => Text += s + " "; }
            public class Body { public int X { get; set; } }
            public class Dto { public int X { get; set; } }
            public class Node { public int V { get; set; } public Node? Next { get; set; } }
            public class NodeDto { public int V { get; set; } public NodeDto? Next { get; set; } }
            public abstract class Animal { public int X { get; set; } }
            public class Dog : Animal { public Animal? Friend { get; set; } }
            public class Puppy : Dog { }
            public class Cat : Animal { }
            public abstract class AnimalDto { public int X { get; set; } }
            public class DogDto : AnimalDto { public AnimalDto? Friend { get; set; } }
            public class PuppyDto : DogDto { }
            public class CatDto : AnimalDto { }
            public class CatView : AnimalDto { }
            public abstract class Tree { public int X { get; set; } }
            public class Oak : Tree { }
            public class Elm : Tree { }
            public abstract class TreeDto { public int X { get; set; } }
            public class OakDto : TreeDto { }
            public class ElmDto : TreeDto { }

            """;

        private const string BodyHooks = """[BeforeMap] private void Before(Body s) => Log.Add("b" + s.X); [AfterMap] private void After(Body s, Dto d) => Log.Add("a" + d.X); """;

        private const string AnimalHooks =
            """[BeforeMap] private void Before(Animal s) => Log.Add("b" + s.GetType().Name + s.X); [AfterMap] private void After(Animal s, AnimalDto d) => Log.Add("a" + s.GetType().Name + d.X); """;

        /// <summary>Where two objects are held: types over S and D, the map of the holder, and the call that maps x and y.</summary>
        private static readonly Dictionary<string, (string Types, string Map, string Call)> Places = new()
        {
            ["itself"] = ("", "", "m.Map(x); m.Map(y);"),
            ["members"] = ("public class K { public S? A { get; set; } public S? B { get; set; } } public class KDto { public D? A { get; set; } public D? B { get; set; } }",
                "public partial KDto Map(K k);", "m.Map(new K { A = x, B = y });"),
            ["init-only members"] = ("public class K { public S? A { get; set; } public S? B { get; set; } } public class KDto { public D? A { get; init; } public D? B { get; init; } }",
                "public partial KDto Map(K k);", "m.Map(new K { A = x, B = y });"),
            ["constructor arguments"] = ("public record K(S A, S B); public record KDto(D A, D B);", "public partial KDto Map(K k);", "m.Map(new K(x, y));"),
            ["a list"] = ("public class K { public List<S> L { get; set; } = new(); } public class KDto { public List<D> L { get; set; } = new(); }",
                "public partial KDto Map(K k);", "m.Map(new K { L = { x, y } });"),
            ["dictionary values"] = ("public class K { public Dictionary<int, S> L { get; set; } = new(); } public class KDto { public Dictionary<int, D> L { get; set; } = new(); }",
                "public partial KDto Map(K k);", "m.Map(new K { L = { [1] = x, [2] = y } });"),
            ["a declared list map"] = ("", "public partial List<D> Map(List<S> l);", "m.Map(new List<S> { x, y });"),
            ["an update into an object"] = ("public class K { public S? A { get; set; } public S? B { get; set; } } public class KDto { public D? A { get; set; } public D? B { get; set; } }",
                "public partial void Map(K k, KDto t);", "m.Map(new K { A = x, B = y }, new KDto());"),
            ["a span map"] = ("", "public partial void Map(ReadOnlySpan<S> s, Span<D> t);", "m.Map(new S[] { x, y }, new D[2]);"),
            ["a stream map"] = ("public static class Two { public static async IAsyncEnumerable<S> Of(S x, S y) { yield return x; await Task.Yield(); yield return y; } }",
                "public partial IAsyncEnumerable<D> Map(IAsyncEnumerable<S> s);", "m.Map(Two.Of(x, y)).ToBlockingEnumerable().Count();"),
        };

        public static TheoryData<string, string> PlacesInEveryMode()
        {
            var rows = new TheoryData<string, string>();
            foreach (var mode in new[] { None, SetNull, Preserve })
                foreach (var place in Places.Keys)
                    rows.Add(place, mode);

            return rows;
        }

        [Theory]
        [MemberData(nameof(PlacesInEveryMode))]
        public void Both_hooks_run_once_for_an_object_held_by(string place, string mode)
        {
            foreach (var options in WithNestingAndWithout(mode))
                Assert.Equal((place, options, "b1 a1 b2 a2 "), (place, options, Held(place, "Body", "Dto", options, "public partial Dto Map(Body b); " + BodyHooks, "new Body { X = 1 }", "new Body { X = 2 }")));
        }

        [Theory]
        [MemberData(nameof(PlacesInEveryMode))]
        public void Both_hooks_run_once_for_an_object_a_dispatch_maps_held_by(string place, string mode)
        {
            const string dispatch = "[MapDerivedType<Dog, DogDto>] [MapDerivedType<Cat, CatDto>] public partial AnimalDto Map(Animal s); ";

            Assert.Equal((place, "bDog1 aDog1 bCat2 aCat2 "), (place, Held(place, "Animal", "AnimalDto", mode, dispatch + AnimalHooks, "new Dog { X = 1 }", "new Cat { X = 2 }")));
            // the same over trees, which hold no member that leads back to the dispatch
            Assert.Equal((place, "bOak1 aOak1 bElm2 aElm2 "), (place, Held(place, "Tree", "TreeDto", mode, AsTrees(dispatch + AnimalHooks), "new Oak { X = 1 }", "new Elm { X = 2 }")));
        }

        [Theory]
        [MemberData(nameof(PlacesInEveryMode))]
        public void Both_hooks_run_once_for_an_object_a_method_by_hand_maps_behind_a_dispatch_held_by(string place, string mode)
        {
            const string maps = """[MapDerivedType<Dog, DogDto>] [MapDerivedType<Cat, CatDto>] public partial AnimalDto Map(Animal s); private CatDto Convert(Cat s) { Log.Add("cat"); return new CatDto { X = s.X }; } """;

            Assert.Equal((place, "bCat1 cat aCat1 bDog2 aDog2 "), (place, Held(place, "Animal", "AnimalDto", mode, maps + AnimalHooks, "new Cat { X = 1 }", "new Dog { X = 2 }")));

            var twice = Held(place, "Animal", "AnimalDto", mode, maps + AnimalHooks, "new Cat { X = 1 }", "x");
            Assert.Equal((place, mode == Preserve && place != "itself" ? "bCat1 cat aCat1 " : "bCat1 cat aCat1 bCat1 cat aCat1 "), (place, twice));
        }

        [Theory]
        [MemberData(nameof(PlacesInEveryMode))]
        public void An_object_held_twice_runs_them_once_under_Preserve_and_once_for_each_map_elsewhere(string place, string mode)
        {
            // Two calls are two maps, with an identity map each.
            var expected = mode == Preserve && place != "itself" ? "b1 a1 " : "b1 a1 b1 a1 ";

            foreach (var options in WithNestingAndWithout(mode))
                Assert.Equal((place, options, expected), (place, options, Held(place, "Body", "Dto", options, "public partial Dto Map(Body b); " + BodyHooks, "new Body { X = 1 }", "x")));
        }

        /// <summary>A declared map beside the nested one the generator would write for the pair, and the declared map alone.</summary>
        private static IEnumerable<string> WithNestingAndWithout(string mode)
        {
            yield return mode;
            yield return string.IsNullOrEmpty(mode) ? "AutoNest = false" : mode + ", AutoNest = false";
        }

        private static string AsTrees(string animals)
        {
            return animals.Replace("Animal", "Tree", StringComparison.Ordinal).Replace("Dog", "Oak", StringComparison.Ordinal).Replace("Cat", "Elm", StringComparison.Ordinal);
        }

        /// <summary>What maps an arm, and which hooks run for a puppy (1), a dog (2) and a cat (3).</summary>
        [Theory]
        // the arm's own map, declared or synthesized, runs them
        [InlineData("a declared map", "[MapDerivedType<Dog, DogDto>] [MapDerivedType<Cat, CatDto>] public partial AnimalDto Map(Animal s); public partial DogDto Map(Dog s);", "", "bDog2 aDog2 bCat3 aCat3 ")]
        [InlineData("a dispatch", "[MapDerivedType<Dog, DogDto>] [MapDerivedType<Cat, CatDto>] public partial AnimalDto Map(Animal s); [MapDerivedType<Puppy, PuppyDto>] [MapDerivedType<Dog, DogDto>] public partial DogDto Map(Dog s);", "",
            "bPuppy1 aPuppy1 bDog2 aDog2 bCat3 aCat3 ")]
        [InlineData("a dispatch declared above", "[MapDerivedType<Puppy, PuppyDto>] [MapDerivedType<Dog, DogDto>] public partial DogDto Map(Dog s); [MapDerivedType<Dog, DogDto>] [MapDerivedType<Cat, CatDto>] public partial AnimalDto Map(Animal s);", "",
            "bPuppy1 aPuppy1 bDog2 aDog2 bCat3 aCat3 ")]
        // a method written by hand runs none, so the dispatch does
        [InlineData("a method written by hand", "[MapDerivedType<Cat, CatDto>] public partial AnimalDto Map(Animal s);", "cat", "bCat3 cat aCat3 ")]
        [InlineData("one of each", "[MapDerivedType<Dog, DogDto>] [MapDerivedType<Cat, CatDto>] public partial AnimalDto Map(Animal s);", "cat", "bDog2 aDog2 bCat3 cat aCat3 ")]
        // the first arm that matches is the one taken
        [InlineData("by hand below a synthesized one", "[MapDerivedType<Puppy, PuppyDto>] [MapDerivedType<Dog, DogDto>] public partial AnimalDto Map(Animal s);", "dog", "bPuppy1 aPuppy1 bDog2 dog aDog2 ")]
        [InlineData("by hand above a synthesized one", "[MapDerivedType<Puppy, PuppyDto>] [MapDerivedType<Dog, DogDto>] public partial AnimalDto Map(Animal s);", "puppy", "bPuppy1 puppy aPuppy1 bDog2 aDog2 ")]
        [InlineData("by hand between synthesized ones", "[MapDerivedType<Puppy, PuppyDto>] [MapDerivedType<Dog, DogDto>] [MapDerivedType<Cat, CatDto>] public partial AnimalDto Map(Animal s);", "dog",
            "bPuppy1 aPuppy1 bDog2 dog aDog2 bCat3 aCat3 ")]
        [InlineData("by hand around a synthesized one", "[MapDerivedType<Puppy, PuppyDto>] [MapDerivedType<Dog, DogDto>] [MapDerivedType<Cat, CatDto>] public partial AnimalDto Map(Animal s);", "puppy cat",
            "bPuppy1 puppy aPuppy1 bDog2 aDog2 bCat3 cat aCat3 ")]
        [InlineData("a dispatch with one by hand", "[MapDerivedType<Dog, DogDto>] public partial AnimalDto Map(Animal s); [MapDerivedType<Puppy, PuppyDto>] [MapDerivedType<Dog, DogDto>] public partial DogDto Map(Dog s);", "puppy",
            "bPuppy1 puppy aPuppy1 bDog2 aDog2 ")]
        // an update-into map of the arm's types is another method, although it carries the name and the source type
        [InlineData("by hand beside an update-into map", "[MapDerivedType<Cat, CatDto>] public partial AnimalDto Map(Animal s); public partial void Map(Cat s, CatDto d);", "cat", "bCat3 cat aCat3 ")]
        [InlineData("by hand beside a map into another type", "[MapDerivedType<Cat, CatDto>] public partial AnimalDto Map(Animal s); public partial CatView View(Cat s);", "cat", "bCat3 cat aCat3 ")]
        [InlineData("by hand beside a map with a parameter", "[MapDerivedType<Cat, CatDto>] public partial AnimalDto Map(Animal s); [MapIgnore(\"X\")] public partial CatDto Map(Cat s, int offset);", "cat", "bCat3 cat aCat3 ")]
        public void An_object_a_dispatch_maps_runs_them_once_whatever_maps_the_arm(string arm, string maps, string byHand, string expected)
        {
            ArgumentNullException.ThrowIfNull(byHand);
            ArgumentNullException.ThrowIfNull(expected);

            var methods = string.Concat(byHand.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(kind => kind switch
            {
                "puppy" => """private PuppyDto Map(Puppy s) { Log.Add("puppy"); return new PuppyDto { X = s.X }; } """,
                "dog" => """private DogDto Map(Dog s) { Log.Add("dog"); return new DogDto { X = s.X }; } """,
                _ => """private CatDto Map(Cat s) { Log.Add("cat"); return new CatDto { X = s.X }; } """,
            }));
            var objects = new[] { ("Puppy", 1), ("Dog", 2), ("Cat", 3) }.Where(o => expected.Contains("b" + o.Item1 + o.Item2, StringComparison.Ordinal));
            var calls = string.Concat(objects.Select(o => $$"""m.Map((Animal)new {{o.Item1}} { X = {{o.Item2}} }); """));

            foreach (var mode in new[] { None, SetNull, Preserve })
                Assert.Equal((arm, mode, expected), (arm, mode, Run("", mode, maps + " " + methods + AnimalHooks, calls + "return Log.Text;")));
        }

        /// <summary>The order the mapper declares, not the dispatch's hooks first.</summary>
        [Theory]
        [InlineData(None)]
        [InlineData(SetNull)]
        [InlineData(Preserve)]
        public void Hooks_of_the_arm_and_of_the_base_run_in_the_order_declared(string mode)
        {
            const string maps = """
                [MapDerivedType<Dog, DogDto>] public partial AnimalDto Map(Animal s);
                [BeforeMap] private void Dogs(Dog s) => Log.Add("dog-before"); [BeforeMap] private void Animals(Animal s) => Log.Add("animal-before");
                [AfterMap] private void Dogs(Dog s, DogDto d) => Log.Add("dog-after"); [AfterMap] private void Animals(Animal s, AnimalDto d) => Log.Add("animal-after");
                """;

            Assert.Equal("dog-before animal-before dog-after animal-after ", Run("", mode, maps, "m.Map((Animal)new Dog()); return Log.Text;"));
        }

        /// <summary>One kind of hook without the other: each kind is counted among its own.</summary>
        [Theory]
        [InlineData("[BeforeMap] private void Before(Animal s) => Log.Add(\"before\");", "before before ")]
        [InlineData("[AfterMap] private void After(AnimalDto d) => Log.Add(\"after\");", "after after ")]
        public void One_kind_of_hook_alone_runs_once_behind_a_dispatch(string hook, string expected)
        {
            const string maps = "[MapDerivedType<Dog, DogDto>] [MapDerivedType<Cat, CatDto>] public partial AnimalDto Map(Animal s); ";

            Assert.Equal(expected, Run("", None, maps + hook, "m.Map((Animal)new Dog()); m.Map((Animal)new Cat()); return Log.Text;"));
        }

        /// <summary>An arm that leads to a map of a value, declared or not: an enum has a map like any other pair.</summary>
        [Theory]
        [InlineData("")]
        [InlineData("public partial KindDto One(Kind s); ")]
        public void The_arm_of_an_enum_runs_them_once(string declared)
        {
            const string types = "public enum Kind { A, B } public enum KindDto { A, B }";
            const string maps = """
                [MapDerivedType(typeof(Kind), typeof(KindDto))] public partial Enum Map(IComparable s);
                [BeforeMap] private void Before(object s) => Log.Add("b" + s); [AfterMap] private void After(object s, object d) => Log.Add("a" + d);
                """;

            foreach (var mode in new[] { None, SetNull, Preserve })
                Assert.Equal((mode, "bB aB "), (mode, Run(types, mode, declared + maps, "m.Map((IComparable)Kind.B); return Log.Text;")));
        }

        /// <summary>What a hook that replaces its target puts there is what every reference gets.</summary>
        [Theory]
        [InlineData(None, "a5 a5 a5 a5 | 105 105 105 105 | 4")]
        [InlineData(SetNull, "a5 a5 a5 a5 | 105 105 105 105 | 4")]
        [InlineData(Preserve, "a5 | 105 105 105 105 | 1")]
        public void The_object_a_hook_puts_in_the_targets_place_is_kept(string mode, string expected)
        {
            Assert.Equal(expected, Replaced("Body", "Dto", "Dto", "", "Body"));
            Assert.Equal(expected, Replaced("Animal", "AnimalDto", "CatDto", "[MapDerivedType<Cat, CatDto>] public partial AnimalDto Map(Animal s); private CatDto Convert(Cat s) => new CatDto { X = s.X };", "Cat"));

            string Replaced(string source, string target, string another, string route, string built)
            {
                var types = $$"""
                    public class K { public {{source}}? A { get; set; } public {{source}}? B { get; set; } public List<{{source}}> L { get; set; } = new(); }
                    public class KDto { public {{target}}? A { get; set; } public {{target}}? B { get; set; } public List<{{target}}> L { get; set; } = new(); }
                    """;
                var maps = $$"""public partial KDto Map(K k); {{route}} [AfterMap] private void After({{source}} s, ref {{target}} d) { Log.Add("a" + d.X); d = new {{another}} { X = d.X + 100 }; }""";
                var run = $$"""
                    var x = new {{built}} { X = 5 }; var k = m.Map(new K { A = x, B = x, L = { x, x } });
                    var all = new[] { k.A!, k.B!, k.L[0], k.L[1] };
                    return Log.Text + "| " + string.Join(" ", all.Select(d => d.X)) + " | " + all.Distinct().Count();
                    """;

                return Run(types, mode, maps, run);
            }
        }

        /// <summary>A cycle: the way back to an object is no second map of it.</summary>
        [Theory]
        [InlineData(SetNull, "b1 b2 a2 a1 back=null")]
        [InlineData(Preserve, "b1 b2 a2 a1 back=1")]
        public void The_way_back_along_a_cycle_runs_none(string mode, string expected)
        {
            const string maps = """public partial NodeDto Map(Node n); [BeforeMap] private void Before(Node s) => Log.Add("b" + s.V); [AfterMap] private void After(Node s, NodeDto d) => Log.Add("a" + d.V);""";
            const string run = """var one = new Node { V = 1 }; one.Next = new Node { V = 2, Next = one }; var d = m.Map(one); return Log.Text + "back=" + (d.Next!.Next?.V.ToString() ?? "null");""";

            Assert.Equal(expected, Run("", mode, maps, run));
        }

        [Theory]
        [InlineData(SetNull, "bDog1 bDog2 aDog2 aDog1 back=null")]
        [InlineData(Preserve, "bDog1 bDog2 aDog2 aDog1 back=1")]
        public void The_way_back_through_a_dispatch_runs_none(string mode, string expected)
        {
            const string maps = "[MapDerivedType<Dog, DogDto>] [MapDerivedType<Cat, CatDto>] public partial AnimalDto Map(Animal s); " + AnimalHooks;
            const string run = """var one = new Dog { X = 1 }; one.Friend = new Dog { X = 2, Friend = one }; var d = (DogDto)m.Map((Animal)one); return Log.Text + "back=" + (((DogDto)d.Friend!).Friend?.X.ToString() ?? "null");""";

            Assert.Equal(expected, Run("", mode, maps, run));
        }

        /// <summary>A factory builds the object; the hooks around it are the same two.</summary>
        [Theory]
        [InlineData(None)]
        [InlineData(Preserve)]
        public void They_run_around_a_factory(string mode)
        {
            const string types = """public class K { public Body? A { get; set; } } public class KDto { public Dto? A { get; set; } } [GenerateMap<Body, Dto>] [MapConstructor<Body, Dto>("Make")]""";
            const string maps = """public partial KDto Map(K k); private static Dto Make(Body b) { Log.Add("make"); return new Dto(); } """ + BodyHooks;

            Assert.Equal("b7 make a7 ", Run(types, mode, maps, "m.Map(new K { A = new Body { X = 7 } }); return Log.Text;"));
        }

        /// <summary>A dispatch that leaves its hooks to its arms' maps writes none, and asks for the type only where they differ.</summary>
        [Fact]
        public void The_dispatch_is_written_plainly_where_all_arms_agree()
        {
            var covered = GeneratorAssert.CompilesClean(Source("", None, "[MapDerivedType<Dog, DogDto>] [MapDerivedType<Cat, CatDto>] public partial AnimalDto Map(Animal s); " + AnimalHooks, "return \"\";"));
            Assert.Contains("    return s switch", covered, StringComparison.Ordinal);

            var byHand = GeneratorAssert.CompilesClean(Source("", None,
                "[MapDerivedType<Cat, CatDto>] public partial AnimalDto Map(Animal s); private CatDto Convert(Cat s) => new CatDto { X = s.X }; " + AnimalHooks, "return \"\";"));
            Assert.Contains(GeneratorAssert.NormalizeLocals("\n        Before(s);\n        global::Demo.AnimalDto __dwarf_target = s switch"), GeneratorAssert.NormalizeLocals(byHand), StringComparison.Ordinal);

            var mixed = GeneratorAssert.CompilesClean(Source("", None,
                "[MapDerivedType<Dog, DogDto>] [MapDerivedType<Cat, CatDto>] public partial AnimalDto Map(Animal s); private CatDto Convert(Cat s) => new CatDto { X = s.X }; " + AnimalHooks, "return \"\";"));
            Assert.Contains("if (s switch { global::Demo.Dog _ => false, _ => true }) Before(s);", mixed, StringComparison.Ordinal);
        }

        /// <summary>Under Preserve the object is registered a second time only where a hook could have put another in its place.</summary>
        [Theory]
        [InlineData("PairDto d", 1)]
        [InlineData("ref PairDto d", 2)]
        public void The_object_is_registered_again_only_after_a_ref_hook(string parameter, int registrations)
        {
            var generated = GeneratorAssert.CompilesClean(Source("public class Pair { public Body? A { get; set; } } public class PairDto { public Dto? A { get; set; } }", Preserve,
                "public partial PairDto Map(Pair p); [AfterMap] private void After(" + parameter + ") { }", "return \"\";"));

            // the holder's own body, and the one of its member, which has no hook
            Assert.Equal(registrations + 1, generated.Split(".SetReferenceAs<").Length - 1);
        }

        private static string Held(string place, string source, string target, string mode, string maps, string x, string y)
        {
            var (types, map, call) = Places[place];
            return Given(Source(types, mode, maps + map, $"S x = {x}; S y = {y}; {call} return Log.Text;", $"using S = Demo.{source}; using D = Demo.{target};"));
        }

        private static string Source(string types, string mode, string maps, string run, string aliases = "")
        {
            return Types.Replace("/*aliases*/", aliases, StringComparison.Ordinal) + types +
                   "\n[DwarfMapper(" + mode + ")] public partial class M { " + maps + " }\npublic static class Probe { public static string Run() { var m = new M(); " + run + " } }\n";
        }

        private static string Run(string types, string mode, string maps, string run)
        {
            return Given(Source(types, mode, maps, run));
        }

        private static string Given(string source)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);

            var problems = diagnostics.Select(d => d.ToString()).Concat(errors.Select(e => e.ToString()));
            Assert.True(assembly is not null, string.Join(Environment.NewLine, problems));
            return Assert.IsType<string>(assembly.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null));
        }
    }
}
