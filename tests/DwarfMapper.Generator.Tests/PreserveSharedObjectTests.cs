// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     Round 37, M-08. Under <c>ReferenceHandling = Preserve</c> an object reached twice in one map is mapped once,
    ///     whichever map converts it and wherever the two references are held.
    /// </summary>
    public class PreserveSharedObjectTests
    {
        private const string Types = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Collections.Immutable;
            using System.Linq;
            using System.Threading.Tasks;
            using DwarfMapper;
            namespace Demo;
            public class Body { public int X { get; set; } }
            public class Dto { public int X { get; set; } }
            public struct Slot { public Body? B { get; set; } }
            public struct SlotDto { public Dto? B { get; set; } }
            public struct Bag { public List<int>? L { get; set; } }
            public struct BagDto { public List<string>? L { get; set; } }
            public record struct Pack(List<int> L);
            public record struct PackDto(List<string> L);
            public record struct Size(int W) : IComparable { public int CompareTo(object? other) => 0; }
            public record struct SizeDto(int W);
            public interface IText { }
            public class Text : IText { public static implicit operator string(Text? t) => new string('t', 1); }
            public interface IWord { }
            public class Word : IWord { public string T { get; set; } = ""; }
            public abstract class Animal { public int X { get; set; } }
            public class Dog : Animal { }
            public class Puppy : Dog { }
            public class Cat : Animal { }
            public abstract class AnimalDto { public int X { get; set; } }
            public class DogDto : AnimalDto { }
            public class PuppyDto : DogDto { }
            public class CatDto : AnimalDto { }
            public class Node { public int V { get; set; } public Node? Next { get; set; } }
            public class NodeDto { public int V { get; set; } }
            public class Root { public List<Node> Entries { get; set; } = new(); }
            public class RootDto { public List<NodeDto> Nodes { get; set; } = new(); }

            """;

        private const string CatByHand = "private CatDto Convert(Cat c) => new CatDto { X = c.X };";

        private const string ValueArms = "[MapDerivedType(typeof(string), typeof(Word))] [MapDerivedType(typeof(Size), typeof(Word))] public partial IWord Map(IComparable c); " +
                                         "private static Word Convert(string s) => new Word { T = \"word\" }; private static Word Convert(Size s) => new Word { T = \"word\" };";

        /// <summary>The map that converts the object: its source and target types, the mapper's options and members, an object, and where the result holds it.</summary>
        private static readonly Dictionary<string, (string Source, string Target, string Attribute, string Options, string Maps, string Item, string Of)> Maps = new()
        {
            ["a nested map"] = ("Body", "Dto", "", "", "", "new Body { X = 1 }", "d"),
            ["a declared map"] = ("Body", "Dto", "", ", AutoNest = false", "public partial Dto Map(Body b);", "new Body { X = 1 }", "d"),
            ["a declared map beside nesting"] = ("Body", "Dto", "", "", "public partial Dto Map(Body b);", "new Body { X = 1 }", "d"),
            ["a declared map beside an update-into map"] = ("Body", "Dto", "", ", AutoNest = false", "public partial Dto Map(Body b); public partial void Map(Body b, Dto t);", "new Body { X = 1 }", "d"),
            ["a generated pair"] = ("Body", "Dto", "[GenerateMap<Body, Dto>]", ", AutoNest = false", "", "new Body { X = 1 }", "d"),
            ["a declared map of a struct that holds it"] = ("Slot", "SlotDto", "", ", AutoNest = false", "public partial SlotDto Map(Slot s); public partial Dto Map(Body b);",
                "new Slot { B = new Body { X = 1 } }", "d?.B"),
            ["a declared map of a struct that holds a list"] = ("Bag", "BagDto", "", ", AutoNest = false", "public partial BagDto Map(Bag b);", "new Bag { L = new List<int> { 1 } }", "d?.L"),
            ["a declared map of a struct built with a list"] = ("Pack", "PackDto", "", ", AutoNest = false", "public partial PackDto Map(Pack p);", "new Pack(new List<int> { 1 })", "d?.L"),
            ["a dispatch"] = ("Animal", "AnimalDto", "", "", "[MapDerivedType<Dog, DogDto>] public partial AnimalDto Map(Animal s);", "new Dog { X = 1 }", "d"),
            ["a dispatch to a declared map"] = ("Animal", "AnimalDto", "", ", AutoNest = false",
                "[MapDerivedType<Dog, DogDto>] public partial AnimalDto Map(Animal s); public partial DogDto Map(Dog s);", "new Dog { X = 1 }", "d"),
            ["a dispatch to a dispatch"] = ("Animal", "AnimalDto", "", "",
                "[MapDerivedType<Dog, DogDto>] public partial AnimalDto Map(Animal s); [MapDerivedType<Puppy, PuppyDto>] [MapDerivedType<Dog, DogDto>] public partial DogDto Map(Dog s);",
                "new Puppy { X = 1 }", "d"),
            ["a dispatch to a method written by hand"] = ("Animal", "AnimalDto", "", "", "[MapDerivedType<Cat, CatDto>] public partial AnimalDto Map(Animal s); " + CatByHand, "new Cat { X = 1 }", "d"),
            ["a dispatch to a declared map of a value"] = ("IText", "IComparable", "", "",
                "[MapDerivedType(typeof(Text), typeof(string))] public partial IComparable Map(IText t); public partial string Map(Text t);", "new Text()", "d"),
            ["the method by hand of a mixed dispatch"] = ("Animal", "AnimalDto", "", "",
                "[MapDerivedType<Dog, DogDto>] [MapDerivedType<Cat, CatDto>] public partial AnimalDto Map(Animal s); " + CatByHand, "new Cat { X = 1 }", "d"),
            ["the map of a mixed dispatch"] = ("Animal", "AnimalDto", "", "",
                "[MapDerivedType<Dog, DogDto>] [MapDerivedType<Cat, CatDto>] public partial AnimalDto Map(Animal s); " + CatByHand, "new Dog { X = 1 }", "d"),
            ["a flattened graph"] = ("Root", "RootDto", "", "", "[FlattenGraph(nameof(Root.Entries), nameof(RootDto.Nodes))] public partial RootDto Map(Root r);",
                "new Root { Entries = { new Node { V = 1 } } }", "d"),
        };

        /// <summary>Where the two references are held: types over S and D, the map of the holder, and the two results.</summary>
        private static readonly Dictionary<string, (string Types, string Map, string Results)> Places = new()
        {
            ["two members"] = ("public class K { public S? A { get; set; } public S? B { get; set; } } public class KDto { public D? A { get; set; } public D? B { get; set; } }",
                "public partial KDto Map(K k);", "var d = m.Map(new K { A = x, B = x }); return (d.A, d.B);"),
            ["two init-only members"] = ("public class K { public S? A { get; set; } public S? B { get; set; } } public class KDto { public D? A { get; init; } public D? B { get; init; } }",
                "public partial KDto Map(K k);", "var d = m.Map(new K { A = x, B = x }); return (d.A, d.B);"),
            ["two constructor arguments"] = ("public record K(S A, S B); public record KDto(D A, D B);",
                "public partial KDto Map(K k);", "var d = m.Map(new K(x, x)); return (d.A, d.B);"),
            ["a member and its member"] = ("public class I { public S? B { get; set; } } public class K { public S? A { get; set; } public I? In { get; set; } } " +
                                           "public class IDto { public D? B { get; set; } } public class KDto { public D? A { get; set; } public IDto? In { get; set; } }",
                "public partial KDto Map(K k); public partial IDto Map(I i);", "var d = m.Map(new K { A = x, In = new I { B = x } }); return (d.A, d.In!.B);"),
            ["a member and an unflattened one"] = ("public class I { public D? B { get; set; } } public class K { public S? A { get; set; } public S? B { get; set; } } public class KDto { public D? A { get; set; } public I? In { get; set; } }",
                """[MapProperty(nameof(K.B), "In.B")] public partial KDto Map(K k);""", "var d = m.Map(new K { A = x, B = x }); return (d.A, d.In!.B);"),
            ["a member and a parameter"] = ("public class K { public S? A { get; set; } } public class KDto { public D? A { get; set; } public D? B { get; set; } }",
                "public partial KDto Map(K k, S b);", "var d = m.Map(new K { A = x }, x); return (d.A, d.B);"),
            ["a member and a list"] = ("public class K { public S? A { get; set; } public List<S> L { get; set; } = new(); } public class KDto { public D? A { get; set; } public List<D> L { get; set; } = new(); }",
                "public partial KDto Map(K k);", "var d = m.Map(new K { A = x, L = { x } }); return (d.A, d.L[0]);"),
            ["a list"] = ("public class K { public List<S> L { get; set; } = new(); } public class KDto { public List<D> L { get; set; } = new(); }",
                "public partial KDto Map(K k);", "var d = m.Map(new K { L = { x, x } }); return (d.L[0], d.L[1]);"),
            ["a list of lists"] = ("public class K { public List<List<S>> L { get; set; } = new(); } public class KDto { public List<List<D>> L { get; set; } = new(); }",
                "public partial KDto Map(K k);", "var d = m.Map(new K { L = { new List<S> { x }, new List<S> { x } } }); return (d.L[0][0], d.L[1][0]);"),
            ["an immutable array"] = ("public class K { public ImmutableArray<S> L { get; set; } } public class KDto { public ImmutableArray<D> L { get; set; } }",
                "public partial KDto Map(K k);", "var d = m.Map(new K { L = ImmutableArray.Create(x, x) }); return (d.L[0], d.L[1]);"),
            ["dictionary values"] = ("public class K { public Dictionary<int, S> L { get; set; } = new(); } public class KDto { public Dictionary<int, D> L { get; set; } = new(); }",
                "public partial KDto Map(K k);", "var d = m.Map(new K { L = { [1] = x, [2] = x } }); return (d.L[1], d.L[2]);"),
            ["a declared list map"] = ("", "public partial List<D> Map(List<S> l);", "var d = m.Map(new List<S> { x, x }); return (d[0], d[1]);"),
            ["an update into an object"] = ("public class K { public S? A { get; set; } public S? B { get; set; } } public class KDto { public D? A { get; set; } public D? B { get; set; } }",
                "public partial void Map(K k, KDto t);", "var d = new KDto(); m.Map(new K { A = x, B = x }, d); return (d.A, d.B);"),
            ["a span map"] = ("", "public partial void Map(ReadOnlySpan<S> s, Span<D> t);", "var d = new D[2]; m.Map(new S[] { x, x }, d); return (d[0], d[1]);"),
            ["a stream map"] = ("public static class Twice { public static async IAsyncEnumerable<S> Of(S x) { yield return x; await Task.Yield(); yield return x; } }",
                "public partial IAsyncEnumerable<D> Map(IAsyncEnumerable<S> s);", "var d = m.Map(Twice.Of(x)).ToBlockingEnumerable().ToList(); return (d[0], d[1]);"),
            ["the members of an arm"] = ("public abstract class H { } public class K : H { public S? A { get; set; } public S? B { get; set; } } " +
                                         "public abstract class HDto { } public class KDto : HDto { public D? A { get; set; } public D? B { get; set; } }",
                "[MapDerivedType<K, KDto>] public partial HDto Map(H h); public partial KDto Map(K k);", "var d = (KDto)m.Map((H)new K { A = x, B = x }); return (d.A, d.B);"),
        };

        public static TheoryData<string, string> Routes()
        {
            var rows = new TheoryData<string, string>();
            foreach (var map in Maps.Keys)
                foreach (var place in Places.Keys)
                    rows.Add(map, place);

            return rows;
        }

        [Theory]
        [MemberData(nameof(Routes))]
        public void An_object_reached_twice_is_mapped_once(string through, string from)
        {
            var map = Maps[through];
            var place = Places[from];
            var source = Types + $$"""
                {{place.Types}}
                {{map.Attribute}} [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve{{map.Options}})]
                public partial class M { {{map.Maps}} {{place.Map}} }
                public static class Probe
                {
                    private static (D?, D?) Two(S x) { var m = new M(); {{place.Results}} }
                    private static object? Of(D? d) => {{map.Of}};
                    public static string Run() { var (a, b) = Two({{map.Item}}); return Of(a) is null ? "null" : ReferenceEquals(Of(a), Of(b)) ? "one" : "two"; }
                }
                """;
            source = source.Replace("namespace Demo;", "namespace Demo;\nusing S = " + map.Source + ";\nusing D = " + map.Target + ";", StringComparison.Ordinal);

            Assert.Equal((through, from, "one"), (through, from, Run(source)));
        }

        /// <summary>An object that is a dispatch's to one member and another map's to the other has a target of each type.</summary>
        [Theory]
        [InlineData("Animal", "AnimalDto", "Cat", "CatTag", "CatDto CatTag")]
        [InlineData("Cat", "CatTag", "Animal", "AnimalDto", "CatTag CatDto")]
        public void An_object_a_method_by_hand_maps_behind_a_dispatch_can_have_another_target_besides(string first, string firstTarget, string second, string secondTarget, string expected)
        {
            var source = Types + $$"""
                public class CatTag : AnimalDto { }
                public class K { public {{first}}? A { get; set; } public {{second}}? B { get; set; } public {{first}}? C { get; set; } public {{second}}? D { get; set; } }
                public class KDto { public {{firstTarget}}? A { get; set; } public {{secondTarget}}? B { get; set; } public {{firstTarget}}? C { get; set; } public {{secondTarget}}? D { get; set; } }
                [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]
                public partial class M { public partial KDto Map(K k); public partial CatTag Tag(Cat c); [MapDerivedType<Cat, CatDto>] public partial AnimalDto Map(Animal s); {{CatByHand}} }
                public static class Probe
                {
                    public static string Run()
                    {
                        var x = new Cat { X = 1 }; var d = new M().Map(new K { A = x, B = x, C = x, D = x });
                        return d.A!.GetType().Name + " " + d.B!.GetType().Name + (ReferenceEquals(d.A, d.C) && ReferenceEquals(d.B, d.D) ? "" : " twice");
                    }
                }
                """;

            Assert.Equal(expected, Run(source));
        }

        /// <summary>
        ///     The target of an arm that leads to a map is that map's, not the dispatch's: a map of its own from the same object
        ///     to the type the dispatch declares gives an object of its own, whichever of the two comes first.
        /// </summary>
        [Theory]
        [InlineData("Animal", "IThing", "Animal FoxThing, IThing ThingDto")]
        [InlineData("IThing", "Animal", "IThing ThingDto, Animal FoxThing")]
        public void An_object_an_arms_map_keeps_is_not_the_dispatchs_too(string first, string second, string expected)
        {
            var source = Types + $$"""
                public interface IThing { int X { get; } }
                public class Fox : Animal, IThing { }
                public class ThingDto { public int X { get; set; } }
                public class FoxThing : ThingDto { }
                public class CatThing : ThingDto { }
                public class K { public {{first}}? A { get; set; } public {{second}}? B { get; set; } }
                public class KDto { public ThingDto? A { get; set; } public ThingDto? B { get; set; } }
                [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]
                public partial class M
                {
                    public partial KDto Map(K k); public partial ThingDto Thing(IThing t);
                    [MapDerivedType<Fox, FoxThing>] [MapDerivedType<Cat, CatThing>] public partial ThingDto Map(Animal s); private CatThing Convert(Cat c) => new CatThing { X = c.X };
                }
                public static class Probe
                {
                    public static string Run() { var x = new Fox { X = 1 }; var d = new M().Map(new K { A = x, B = x }); return "{{first}} " + d.A!.GetType().Name + ", {{second}} " + d.B!.GetType().Name; }
                }
                """;

            Assert.Equal(expected, Run(source));
        }

        /// <summary>A question about the arm is written only where the answer differs from arm to arm.</summary>
        [Theory]
        [InlineData("a method by hand", CatByHand, "    };\n        ctx.SetReferenceAs<global::Demo.AnimalDto>(s, __dwarf_target);\n        return __dwarf_target;\n")]
        [InlineData("a map", "", "        if (s is null) return null!;\n        return s switch\n")]
        public void A_dispatch_whose_arms_are_all_of_one_kind_asks_nothing_about_them(string kind, string byHand, string expected)
        {
            var source = Types + $$"""
                public class K { public Animal? A { get; set; } }
                public class KDto { public AnimalDto? A { get; set; } }
                [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]
                public partial class M { public partial KDto Map(K k); [MapDerivedType<Cat, CatDto>] public partial AnimalDto Map(Animal s); {{byHand}} }
                """;

            var generated = GeneratorAssert.CompilesClean(source);

            Assert.True(generated.Contains(expected, StringComparison.Ordinal), kind + "\n" + generated);
        }

        /// <summary>A dispatch has no answer for a type none of its arms names, also when another map gave the object a target.</summary>
        [Theory]
        [InlineData("IThing", "Animal")]
        [InlineData("Animal", "IThing")]
        public void A_type_no_arm_names_is_refused_whatever_another_map_made_of_the_object(string first, string second)
        {
            var source = Types + $$"""
                public interface IThing { int X { get; } }
                public class Bird : Animal, IThing { }
                public class ThingDto { public int X { get; set; } }
                public class CatThing : ThingDto { }
                public class K { public {{first}}? A { get; set; } public {{second}}? B { get; set; } }
                public class KDto { public ThingDto? A { get; set; } public ThingDto? B { get; set; } }
                [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]
                public partial class M
                {
                    public partial KDto Map(K k); public partial ThingDto Thing(IThing t);
                    [MapDerivedType<Cat, CatThing>] public partial ThingDto Map(Animal s); private CatThing Convert(Cat c) => new CatThing { X = c.X };
                }
                public static class Probe
                {
                    public static string Run()
                    {
                        var x = new Bird { X = 1 };
                        try { var d = new M().Map(new K { A = x, B = x }); return "mapped"; } catch (ArgumentException e) { return e.Message.Contains("Demo.Bird", StringComparison.Ordinal) ? "refused" : e.Message; }
                    }
                }
                """;

            Assert.Equal("refused", Run(source));
        }

        /// <summary>A string and a struct are values: a dispatch that is given one twice converts it twice, boxed as they are.</summary>
        [Theory]
        [InlineData("\"w\"")]
        [InlineData("new Size(3)")]
        public void A_value_a_method_by_hand_converts_behind_a_dispatch_is_no_shared_object(string value)
        {
            var source = Types + $$"""
                public class K { public IComparable? A { get; set; } public IComparable? B { get; set; } }
                public class KDto { public IWord? A { get; set; } public IWord? B { get; set; } }
                [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]
                public partial class M { public partial KDto Map(K k); {{ValueArms}} }
                public static class Probe
                {
                    public static string Run() { IComparable x = {{value}}; var d = new M().Map(new K { A = x, B = x }); return ReferenceEquals(d.A, d.B) ? "one" : ((Word)d.A!).T + " " + ((Word)d.B!).T; }
                }
                """;

            Assert.Equal("word word", Run(source));
        }

        /// <summary>Only a map that has something to share is called through its second form, the one that takes the identity map.</summary>
        [Theory]
        [InlineData("a struct of values", "Size", "SizeDto", "public partial SizeDto Map(Size s);")]
        [InlineData("a value an operator gives", "Text", "string", "public partial string Map(Text t);")]
        [InlineData("a dispatch over values", "IComparable", "IWord", ValueArms)]
        [InlineData("a stream, which is read after the call", "IAsyncEnumerable<Body>", "IAsyncEnumerable<Dto>", "public partial IAsyncEnumerable<Dto> Map(IAsyncEnumerable<Body> s); public partial Dto Map(Body b);")]
        public void A_map_with_nothing_to_share_is_called_as_it_is(string through, string from, string to, string maps)
        {
            var source = Types + $$"""
                public class K { public {{from}} A { get; set; } = default!; }
                public class KDto { public {{to}} A { get; set; } = default!; }
                [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve, AutoNest = false)]
                public partial class M { public partial KDto Map(K k); {{maps}} }
                """;

            var generated = GeneratorAssert.CompilesClean(source);

            Assert.True(generated.Contains(" Map(k.A)", StringComparison.Ordinal), through + "\n" + generated);
        }

        /// <summary>
        ///     What a member names with <c>Use</c> is that member's own: another member of the same two types can name another map,
        ///     or none, and must not be given what the first one made. The objects inside are shared as everywhere.
        /// </summary>
        [Theory]
        [InlineData("both named", "[MapProperty(nameof(U.A), nameof(UDto.A), Use = nameof(Short))] [MapProperty(nameof(U.B), nameof(UDto.B), Use = nameof(Long))]", "public partial FullDto Long(Full f);", "1 0, 1 2")]
        [InlineData("both named, the other first", "[MapProperty(nameof(U.B), nameof(UDto.B), Use = nameof(Long))] [MapProperty(nameof(U.A), nameof(UDto.A), Use = nameof(Short))]", "public partial FullDto Long(Full f);", "1 0, 1 2")]
        [InlineData("one named, one declared", "[MapProperty(nameof(U.A), nameof(UDto.A), Use = nameof(Short))]", "public partial FullDto Long(Full f);", "1 0, 1 2")]
        [InlineData("one named, one nested", "[MapProperty(nameof(U.A), nameof(UDto.A), Use = nameof(Short))]", "", "1 0, 1 2")]
        [InlineData("one declared, one named after it", "[MapProperty(nameof(U.A), nameof(UDto.A))] [MapProperty(nameof(U.B), nameof(UDto.B), Use = nameof(Short))]", "public partial FullDto Long(Full f);", "1 2, 1 0")]
        [InlineData("one nested, one named after it", "[MapProperty(nameof(U.A), nameof(UDto.A))] [MapProperty(nameof(U.B), nameof(UDto.B), Use = nameof(Short))]", "", "1 2, 1 0")]
        public void What_a_member_names_with_Use_is_its_own(string which, string use, string other, string expected)
        {
            var source = Types + $$"""
                public class Full { public int X { get; set; } public int Y { get; set; } public Body? In { get; set; } }
                public struct FullDto { public int X { get; set; } public int Y { get; set; } public Dto? In { get; set; } }
                public class U { public Full A { get; set; } = new(); public Full B { get; set; } = new(); }
                public class UDto { public FullDto A { get; set; } public FullDto B { get; set; } }
                [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]
                public partial class M { {{use}} public partial UDto Map(U u); [MapIgnore(nameof(FullDto.Y))] public partial FullDto Short(Full f); {{other}} }
                public static class Probe
                {
                    public static string Run()
                    {
                        var x = new Full { X = 1, Y = 2, In = new Body { X = 3 } }; var d = new M().Map(new U { A = x, B = x });
                        return $"{d.A.X} {d.A.Y}, {d.B.X} {d.B.Y}, {(ReferenceEquals(d.A.In, d.B.In) ? "one" : "two")} {d.A.In!.X}";
                    }
                }
                """;

            Assert.Equal((which, expected + ", one 3"), (which, Run(source)));
        }

        /// <summary>Only what a member names is made for it alone. The copy any other map of a struct makes is found by the next member.</summary>
        [Theory]
        [InlineData("neither names it", "", "b1 ")]
        [InlineData("one names it", "[MapProperty(nameof(K.A), nameof(KDto.A), Use = nameof(Point))]", "b1 b1 ")]
        public void A_map_of_a_struct_runs_its_hooks_once_unless_a_member_names_it(string which, string use, string expected)
        {
            var source = Types + $$"""
                public struct PointDto { public int X { get; set; } }
                public class K { public Body A { get; set; } = new(); public Body B { get; set; } = new(); }
                public class KDto { public PointDto A { get; set; } public PointDto B { get; set; } }
                [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]
                public partial class M
                {
                    public string Log = "";
                    {{use}} public partial KDto Map(K k);
                    public partial PointDto Point(Body b);
                    [BeforeMap] private void Before(Body b) => Log += "b" + b.X + " ";
                }
                public static class Probe { public static string Run() { var b = new Body { X = 1 }; var m = new M(); m.Map(new K { A = b, B = b }); return m.Log; } }
                """;

            Assert.Equal((which, expected), (which, Run(source)));
        }

        [Fact]
        public void A_map_of_values_a_member_names_with_Use_is_called_as_it_is()
        {
            const string source = Types + """
                public struct PointDto { public int X { get; set; } }
                public class K { public Body A { get; set; } = new(); }
                public class KDto { public PointDto A { get; set; } }
                [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]
                public partial class M { [MapProperty(nameof(K.A), nameof(KDto.A), Use = nameof(Point))] public partial KDto Map(K k); public partial PointDto Point(Body b); }
                """;

            Assert.Contains("A = Point(k.A)", GeneratorAssert.CompilesClean(source), StringComparison.Ordinal);
        }

        /// <summary>A map that is refused is not written, and has no second form to call.</summary>
        [Fact]
        public void A_refused_map_is_called_by_the_name_the_user_declared()
        {
            const string source = Types + """
                public class Wide { public int X { get; set; } public int Missing { get; set; } }
                public class K { public Body? A { get; set; } }
                public class KDto { public Wide? A { get; set; } }
                [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve, AutoNest = false)]
                public partial class M { public partial KDto Map(K k); public partial Wide Map(Body b); }
                """;

            var (diagnostics, generated, _, errors) = GeneratorTestHarness.RunAndEmit(source);

            Assert.Contains(diagnostics, d => string.Equals(d.Id, "DWARF001", StringComparison.Ordinal));
            Assert.Contains(" Map(k.A)", generated, StringComparison.Ordinal);
            Assert.All(errors, e => Assert.Equal("CS8795", e.Id));
        }

        /// <summary>
        ///     A null member: only the caller of a declared map is told, by an exception. Inside another map the null is handed
        ///     on, as it is for a pair no map is declared for.
        /// </summary>
        [Theory]
        [InlineData("a declared map, a nullable member", "public partial Dto Map(Body b);", ", AutoNest = false", "public Body? A { get; set; }")]
        [InlineData("a declared map, a member that says nothing", "public partial Dto Map(Body b);", ", AutoNest = false", "\n#nullable disable\npublic Body A { get; set; }\n#nullable enable\n")]
        [InlineData("a nested map, a nullable member", "", "", "public Body? A { get; set; }")]
        [InlineData("a nested map, a member that says nothing", "", "", "\n#nullable disable\npublic Body A { get; set; }\n#nullable enable\n")]
        public void A_null_is_handed_on_inside_another_map(string through, string declared, string options, string member)
        {
            var source = Types + $$"""
                public class K { {{member}} }
                public class KDto { public Dto A { get; set; } = new(); }
                [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve{{options}})]
                public partial class M { public partial KDto Map(K k); {{declared}} }
                public static class Probe { public static string Run() => new M().Map(new K()).A is null ? "null" : "an object"; }
                """;

            Assert.Equal((through, "null"), (through, Run(source)));
        }

        [Fact]
        public void A_null_given_to_a_declared_map_itself_is_refused()
        {
            const string source = Types + """
                public class K { public Body? A { get; set; } public Body? B { get; set; } }
                public class KDto { public Dto? A { get; set; } public Dto? B { get; set; } }
                [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve, AutoNest = false)]
                public partial class M { public partial KDto Map(K k); public partial Dto Map(Body b); }
                public static class Probe { public static string Run() { try { return "" + new M().Map((Body)null!); } catch (ArgumentNullException e) { return "refused: " + e.ParamName; } } }
                """;

            Assert.Equal("refused: b", Run(source));
        }

        /// <summary>A flattened node calls a leaf's map from a helper that has no identity map to hand on, and a member calls the same map with one.</summary>
        [Fact]
        public void A_leaf_of_a_flattened_node_and_a_member_can_share_a_declared_map()
        {
            const string source = Types + """
                public class N { public Body? B { get; set; } public N? Next { get; set; } }
                public class NDto { public Dto? B { get; set; } }
                public class G { public Body? A { get; set; } public Body? C { get; set; } public List<N> Entries { get; set; } = new(); }
                public class GDto { public Dto? A { get; set; } public Dto? C { get; set; } public List<NDto> Flat { get; set; } = new(); }
                [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve, AutoNest = false)]
                public partial class M { [FlattenGraph(nameof(G.Entries), nameof(GDto.Flat))] public partial GDto Map(G g); public partial Dto Map(Body b); }
                public static class Probe
                {
                    public static string Run()
                    {
                        var x = new Body { X = 7 }; var d = new M().Map(new G { A = x, C = x, Entries = { new N { B = x } } });
                        return (ReferenceEquals(d.A, d.C) ? "one " : "two ") + d.Flat[0].B!.X;
                    }
                }
                """;

            Assert.Equal("one 7", Run(source));
        }

        /// <summary>A map nothing below it shares an object with needs no identity map when it is called on its own.</summary>
        [Fact]
        public void Only_the_map_that_shares_an_object_opens_an_identity_map()
        {
            const string source = Types + """
                public class K { public Body? A { get; set; } public List<Body> L { get; set; } = new(); }
                public class KDto { public Dto? A { get; set; } public List<Dto> L { get; set; } = new(); }
                [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve, AutoNest = false)]
                public partial class M { public partial KDto Map(K k); public partial Dto Map(Body b); }
                """;

            var generated = GeneratorAssert.CompilesClean(source);

            Assert.Equal(1, generated.Split("new global::DwarfMapper.DwarfRefContext(").Length - 1);
            Assert.DoesNotContain("__DwarfMap_Depth_Map(global::Demo.K ", generated, StringComparison.Ordinal);
            Assert.Contains("partial global::Demo.Dto Map(global::Demo.Body b)\n    {\n        global::System.ArgumentNullException.ThrowIfNull(b);\n        return new global::Demo.Dto", generated, StringComparison.Ordinal);
        }

        /// <summary>An object already mapped takes no depth, however deep the reference to it is.</summary>
        [Theory]
        [InlineData("Dog", "")]
        [InlineData("Cat", "private CatDto Convert(Cat c) => new CatDto { X = c.X };")]
        public void A_reference_at_the_deepest_level_allowed_finds_the_object_a_dispatch_mapped_before(string kind, string byHand)
        {
            var source = Types + $$"""
                public class Box { public Animal? A { get; set; } public Box? In { get; set; } }
                public class BoxDto { public AnimalDto? A { get; set; } public BoxDto? In { get; set; } }
                [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve, MaxDepth = 3)]
                public partial class M { public partial BoxDto Map(Box b); [MapDerivedType<Dog, DogDto>] [MapDerivedType<Cat, CatDto>] public partial AnimalDto Map(Animal s); {{byHand}} }
                public static class Probe
                {
                    public static string Run()
                    {
                        var x = new {{kind}} { X = 1 }; var d = new M().Map(new Box { A = x, In = new Box { A = x, In = new Box { A = x } } });
                        return ReferenceEquals(d.A, d.In!.In!.A) && ReferenceEquals(d.A, d.In.A) ? "one" : "two";
                    }
                }
                """;

            Assert.Equal("one", Run(source));
        }

        private static string Run(string source)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);

            var problems = diagnostics.Select(d => d.ToString()).Concat(errors.Select(e => e.ToString()));
            Assert.True(assembly is not null, string.Join(Environment.NewLine, problems));
            return Assert.IsType<string>(assembly.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null));
        }
    }
}
