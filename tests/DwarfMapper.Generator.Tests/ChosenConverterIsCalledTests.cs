// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;
using DwarfMapper.Generator.Pipeline;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     <b>The converter that is chosen is the one that is called</b> (round 37, C-29).
    ///     <para>
    ///         A converter was called by its name alone, so which overload of that name ran was C#'s choice: the one closest to
    ///         the value. That can be the one that belongs to another member, one that makes something else, a method that is no
    ///         converter at all, or the very map the call is written in.
    ///     </para>
    /// </summary>
    public class ChosenConverterIsCalledTests
    {
        private const string Default = "[DwarfMapper]";
        private const string SetNull = "[DwarfMapper(OnCycle = OnCycleStrategy.SetNull)]";
        private const string Preserve = "[DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]";

        private const string Head = """
            #nullable enable
            using System; using System.Collections.Generic; using System.Collections.Immutable; using System.Linq; using System.Threading.Tasks; using DwarfMapper;
            namespace Demo;
            public abstract class Root { public int Id { get; set; } = 7; } public class Base : Root { } public class Sub : Base { }
            public class Src { public Sub A { get; set; } = new(); } public class Dst { public int A { get; set; } }
            public class Outer { public Src In { get; set; } = new(); } public class OuterDto { public Dst In { get; set; } = new(); }

            """;

        private static readonly Dictionary<string, (string Types, string OnClass, string Maps, string Read)> Places = new(StringComparer.Ordinal)
        {
            ["a property"] = ("", "", "public partial Dst Map(Src s);", "m.Map(new Src()).A"),
            ["an init-only property"] = ("public class Set { public int A { get; init; } }", "", "public partial Set Map(Src s);", "m.Map(new Src()).A"),
            ["a constructor parameter"] = ("public record Rec(int A);", "", "public partial Rec Map(Src s);", "m.Map(new Src()).A"),
            ["a property of a nested object"] = ("", "", "public partial OuterDto Map(Outer o);", "m.Map(new Outer()).In.A"),
            ["a property that is updated"] = ("public static class Updated { public static int By(M m) { var d = new Dst(); m.Map(new Src(), d); return d.A; } }", "", "public partial void Map(Src s, Dst d);", "Updated.By(m)"),
            ["a property with a condition"] = ("", "", "[MapProperty(nameof(Src.A), nameof(Dst.A), When = nameof(Yes))] public partial Dst Map(Src s); private static bool Yes(Src s) => true;", "m.Map(new Src()).A"),
            ["a property that is skipped when null"] = ("public class May { public Sub? A { get; set; } = new(); }", "", "[MapNullSkip] public partial Dst Map(May s);", "m.Map(new May()).A"),
            ["a property that can be null"] = ("public class May { public Sub? A { get; set; } = new(); } public class MayDto { public int? A { get; set; } }", "", "public partial MayDto Map(May s);", "m.Map(new May()).A"),
            ["a property of a generated map"] = ("", "[GenerateMap<Src, Dst>]", "", "m.Map(new Src()).A"),
            ["a flattened property"] = ("", "", "[Flatten(nameof(Outer.In))] public partial Dst Map(Outer o);", "m.Map(new Outer()).A"),
            ["a path into a property"] = ("", "", "[MapProperty(\"In.A\", nameof(Dst.A))] public partial Dst Map(Outer o);", "m.Map(new Outer()).A"),
            ["a dotted target"] = ("", "", "[MapProperty(nameof(Src.A), \"In.A\")] public partial OuterDto Map(Src s);", "m.Map(new Src()).In.A"),
            ["a further parameter"] = ("public class Empty { }", "", "public partial Dst Map(Empty e, Sub a);", "m.Map(new Empty(), new Sub()).A"),
            ["an element of a list"] = (Many("List<Sub>", "List<int>"), "", "public partial Ints Map(Subs s);", "m.Map(new Subs()).All.First()"),
            ["an element of an array"] = (Many("Sub[]", "int[]"), "", "public partial Ints Map(Subs s);", "m.Map(new Subs()).All.First()"),
            ["an element of a set"] = (Many("HashSet<Sub>", "HashSet<int>"), "", "public partial Ints Map(Subs s);", "m.Map(new Subs()).All.First()"),
            ["an element of an immutable array"] = (Many("ImmutableArray<Sub>", "ImmutableArray<int>"), "", "public partial Ints Map(Subs s);", "m.Map(new Subs()).All.First()"),
            ["an element of a list that is mapped itself"] = ("", "", "public partial List<int> Map(List<Sub> all);", "m.Map(new List<Sub> { new() })[0]"),
            ["an element of a span"] = ("public static class Spans { public static int First(M m) { var to = new int[1]; m.Map(new[] { new Sub() }, to); return to[0]; } }", "", "public partial void Map(ReadOnlySpan<Sub> from, Span<int> to);", "Spans.First(m)"),
            ["an element of a stream"] = ("public static class Streams { private static async IAsyncEnumerable<Sub> One() { await Task.CompletedTask; yield return new Sub(); } public static async Task<int> First(M m) { await foreach (var i in m.Map(One())) return i; return 0; } }", "", "public partial IAsyncEnumerable<int> Map(IAsyncEnumerable<Sub> all);", "Streams.First(m).GetAwaiter().GetResult()"),
            ["a value of a dictionary"] = ("public class Names { public Dictionary<string, Sub> By { get; set; } = new() { [\"k\"] = new() }; } public class NamesDto { public Dictionary<string, int> By { get; set; } = new(); }", "", "public partial NamesDto Map(Names n);", "m.Map(new Names()).By[\"k\"]"),
            ["a key of a dictionary"] = ("public class Names { public Dictionary<Sub, string> By { get; set; } = new() { [new()] = \"v\" }; } public class NamesDto { public Dictionary<int, string> By { get; set; } = new(); }", "", "public partial NamesDto Map(Names n);", "m.Map(new Names()).By.Keys.First()"),
            ["an arm of a dispatch"] = ("", "", "[MapDerivedType(typeof(Sub), typeof(int))] public partial int Map(Root r);", "m.Map((Root)new Sub())"),
            ["a value that is mapped itself"] = ("", "", "public partial int Map(Sub s);", "m.Map(new Sub())"),
            ["a generated map of a value"] = ("", "[GenerateMap<Sub, int>]", "", "m.Map(new Sub())"),
            ["a leaf of a flattened node"] = ("public class Node { public Sub A { get; set; } = new(); public Node? Next { get; set; } } public class NodeDto { public int A { get; set; } } public class Graph { public Node? Entry { get; set; } = new(); } public class Flat { public List<NodeDto> Nodes { get; set; } = new(); }", "", "[FlattenGraph(nameof(Graph.Entry), nameof(Flat.Nodes))] public partial Flat Map(Graph g);", "m.Map(new Graph()).Nodes[0].A"),
            ["a leaf of a flattened node of a derived type"] = ("public abstract class Node { } public class Leaf : Node { public Sub A { get; set; } = new(); } public abstract class NodeDto { } public class LeafDto : NodeDto { public int A { get; set; } } public class Graph { public Node? Entry { get; set; } = new Leaf(); } public class Flat { public List<NodeDto> Nodes { get; set; } = new(); }", "", "[FlattenGraph(nameof(Graph.Entry), nameof(Flat.Nodes))] [MapDerivedType<Leaf, LeafDto>] public partial Flat Map(Graph g);", "((LeafDto)m.Map(new Graph()).Nodes[0]).A")
        };

        private static string Many(string from, string to)
        {
            return $"public class Subs {{ public {from} All {{ get; set; }} = [new()]; }} public class Ints {{ public {to} All {{ get; set; }} = default!; }}";
        }

        public static TheoryData<string, string> PlacesInEveryMode()
        {
            var rows = new TheoryData<string, string>();
            foreach (var place in Places.Keys)
            foreach (var mode in new[] { Default, SetNull, Preserve })
                rows.Add(place, mode);

            return rows;
        }

        private static string Run(string source)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.True(assembly is not null, string.Join("\n", diagnostics.Concat(errors)));

            return (string)(assembly.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null) ?? "");
        }

        private static string Mapper(string onClass, string members, string read)
        {
            return $$"""
                {{onClass}}
                public partial class M
                {
                    {{members}}
                }
                public static class Probe { public static string Run() { var m = new M(); return {{read}}; } }
                """;
        }

        /// <summary>The closer overload belongs to one member, which names it with <c>Use</c>. Every other value of that type takes the other one.</summary>
        [Theory]
        [MemberData(nameof(PlacesInEveryMode))]
        public void It_is_wherever_a_value_is_converted(string place, string mode)
        {
            var (types, onClass, maps, read) = Places[place];
            var source = Head + types + "\npublic class Held { public Sub First { get; set; } = new(); } public class Own { public int First { get; set; } }\n" +
                         Mapper(mode + " " + onClass,
                             "[MapProperty(nameof(Held.First), nameof(Own.First), Use = nameof(Conv))] public partial Own Dedicated(Held h); " +
                             "private static int Conv(Sub s) => -1; private static int Conv(Base b) => b.Id; " + maps,
                             "m.Dedicated(new Held()).First + \" \" + " + read);

            Assert.Equal("-1 7", Run(source));
            Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(source));
        }

        /// <summary>Whatever C# would find closer: the pair is converted by the one method that converts it.</summary>
        [Theory]
        [InlineData("one that makes something else", "private static string Conv(Sub s) => \"\";")]
        [InlineData("one that makes nothing", "private static void Conv(Sub s) { }")]
        [InlineData("one that takes something more", "private static int Conv(Sub s, int times = 3) => s.Id * times;")]
        [InlineData("one that takes any number", "private static int Conv(params Sub[] all) => -1;")]
        [InlineData("one for every type", "private static int Conv<T>(T value) => -1;")]
        [InlineData("a declared map", "public partial Other Conv(Sub s);")]
        [InlineData("a map that updates", "public partial void Conv(Sub s, Other o); private static void Conv(Sub s) { }")]
        public void It_is_beside_a_closer_method_of_its_name(string closer, string method)
        {
            var source = Head + "public class Other { public int Id { get; set; } }\n" + Many("List<Sub>", "List<int>") + "\n" +
                         Mapper(Default,
                             method + " private static int Conv(Base b) => b.Id; public partial Dst Map(Src s); public partial Ints Map(Subs s);",
                             "m.Map(new Src()).A + \" \" + m.Map(new Subs()).All[0]");

            Assert.Equal((closer, "7 7"), (closer, Run(source)));
        }

        /// <summary>A name means a method that takes the member and nothing more, whatever else C# would find closer.</summary>
        [Theory]
        [InlineData("one that makes nothing", "private static void Conv(Sub s) { }")]
        [InlineData("one that takes something more", "private static int Conv(Sub s, int times = 3) => s.Id * times;")]
        [InlineData("one that takes any number", "private static int Conv(params Sub[] all) => -1;")]
        [InlineData("one for every type", "private static int Conv<T>(T value) => -1;")]
        public void It_is_when_it_is_named_beside_a_method_that_is_no_converter(string closer, string method)
        {
            var source = Head + Mapper(Default,
                method + " private static int Conv(Base b) => b.Id; [MapProperty(nameof(Src.A), nameof(Dst.A), Use = nameof(Conv))] public partial Dst Map(Src s);", "m.Map(new Src()).A + \"\"");

            Assert.Equal((closer, "7"), (closer, Run(source)));
        }

        /// <summary>Two methods, neither closer than the other: C# calls none of them (CS0121), and only one converts the pair.</summary>
        [Theory]
        [InlineData("")]
        [InlineData("[MapProperty(nameof(From.A), nameof(Dst.A), Use = nameof(Conv))]")]
        public void It_is_where_no_method_of_its_name_is_closer(string directive)
        {
            Assert.Equal("7", Run(Head + "public interface IOne { } public interface ITwo { } public class Both : IOne, ITwo { } public class From { public Both A { get; set; } = new(); }\n" +
                                  Mapper(Default, $"private static string Conv(IOne o) => \"\"; private static int Conv(ITwo t) => 7; {directive} public partial Dst Map(From f);", "m.Map(new From()).A + \"\"")));
        }

        /// <summary>A name that means two methods is C#'s to refuse. The mapper does not take the first one.</summary>
        [Fact]
        public void A_named_method_that_could_be_either_of_two_is_not_picked()
        {
            var (_, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(
                Head + "public interface IOne { } public interface ITwo { } public class Both : IOne, ITwo { } public class From { public Both A { get; set; } = new(); }\n" +
                Mapper(Default, "private static int Conv(IOne o) => 1; private static int Conv(ITwo t) => 2; [MapProperty(nameof(From.A), nameof(Dst.A), Use = nameof(Conv))] public partial Dst Map(From f);", "\"\""));

            Assert.Null(assembly);
            Assert.Equal("CS0121", Assert.Single(errors).Id);
        }

        /// <summary>A value that is not an object: unwrapped, defaulted or lifted first, and then given to the method for a wider number.</summary>
        [Theory]
        [InlineData("long", "int", "string", "3", "", "L3")]
        [InlineData("long", "int?", "string", "3", "", "L3")]
        [InlineData("long", "int?", "string", "null", "NullStrategy = NullStrategy.SetDefault", "L0")]
        [InlineData("long", "int?", "string?", "3", "", "L3")]
        [InlineData("long", "int?", "string?", "null", "", "null")]
        [InlineData("long?", "int", "string", "3", "", "L3")]
        [InlineData("oblivious", "int", "string", "3", "", "L3")]
        public void It_is_given_the_number_it_takes(string parameter, string from, string to, string value, string options, string expected)
        {
            var source = Head + $"public class From {{ public {from} A {{ get; set; }} = {value}; public List<{from}> All {{ get; set; }} = [{value}]; }} public class To {{ public {to} A {{ get; set; }} = \"\"; public List<{to}> All {{ get; set; }} = []; }}\n" +
                         Mapper($"[DwarfMapper({options})]",
                             "private static bool Conv(int i) => false; " + (parameter == "oblivious" ? "\n#nullable disable\nprivate static string Conv(long l) => \"L\" + l;\n#nullable enable\n" : $"private static string Conv({parameter} l) => \"L\" + l;") + " public partial To Map(From f);",
                             "(m.Map(new From()).A ?? \"null\") + \" \" + (m.Map(new From()).All[0] ?? \"null\")");

            Assert.Equal(expected + " " + expected, Run(source));
            Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(source));
        }

        /// <summary>
        ///     What the argument is cast to says about null what the parameter does: a plain cast of a value that may be null is a
        ///     warning (CS8600), and so is one to <c>Base?</c> for a parameter that takes no null (CS8604), in a file nobody can edit.
        /// </summary>
        [Theory]
        [InlineData("Base", "Sub", "Dto", "null")]
        [InlineData("Base", "Sub", "Dto?", "null")]
        [InlineData("Base", "Sub?", "Dto", "-1")]
        [InlineData("Base", "Sub?", "Dto?", "null")]
        [InlineData("Base?", "Sub", "Dto", "-1")]
        [InlineData("Base?", "Sub", "Dto?", "-1")]
        [InlineData("Base?", "Sub?", "Dto", "-1")]
        [InlineData("Base?", "Sub?", "Dto?", "-1")]
        [InlineData("oblivious", "Sub", "Dto", "-1")]
        [InlineData("oblivious", "Sub", "Dto?", "-1")]
        [InlineData("oblivious", "Sub?", "Dto", "-1")]
        [InlineData("oblivious", "Sub?", "Dto?", "-1")]
        public void It_is_without_a_warning_whatever_says_it_can_be_null(string parameter, string from, string to, string ofNull)
        {
            var method = parameter == "oblivious"
                ? "\n#nullable disable\nprivate static Dto Conv(Base b) => new Dto { Id = b is null ? -1 : b.Id };\n#nullable enable\n"
                : $"private static Dto Conv({parameter} b) => new Dto {{ Id = b is null ? -1 : b.Id }};";
            var types = $"public class Dto {{ public int Id {{ get; set; }} }} public class From {{ public {from} A {{ get; set; }} = default!; public List<{from}> All {{ get; set; }} = []; public Dictionary<string, {from}> By {{ get; set; }} = []; }}\n" +
                        $"public class To {{ public {to} A {{ get; set; }} = new(); public List<{to}> All {{ get; set; }} = []; public Dictionary<string, {to}> By {{ get; set; }} = []; }}\n" +
                        "public static class Show { public static string Of(M m, Sub? a) { var t = m.Map(new From { A = a!, All = [a!], By = { [\"k\"] = a! } }); return string.Join(\" \", new Dto?[] { t.A, t.All[0], t.By[\"k\"] }.Select(d => d is null ? \"null\" : d.Id + \"\")); } }\n";
            var source = Head + types + Mapper(Default, method + " private static string Conv(Sub s) => \"\"; public partial To Map(From f);", "Show.Of(m, new Sub()) + \", \" + Show.Of(m, null)");

            Assert.Equal($"7 7 7, {ofNull} {ofNull} {ofNull}", Run(source));
            Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(source));
        }

        /// <summary>
        ///     A map on a cycle is called through a companion that takes the depth along, which has the overloads the map has. A
        ///     collection's helper learns of it last and is written again.
        /// </summary>
        [Fact]
        public void It_is_when_the_call_takes_the_depth_along()
        {
            var source = Head + """
                public class Link { public int Id { get; set; } = 7; public Link? Next { get; set; } } public class Twin : Link { public Twin? Other { get; set; } }
                public class LinkDto { public int Id { get; set; } public LinkDto? Next { get; set; } public LinkDto? Other { get; set; } }
                public class From { public Twin A { get; set; } = new(); public List<Twin> All { get; set; } = [new()]; public Dictionary<string, Twin> By { get; set; } = new() { ["k"] = new() }; }
                public class To { public LinkDto A { get; set; } = new(); public List<LinkDto> All { get; set; } = []; public Dictionary<string, LinkDto> By { get; set; } = new(); }

                """ + Mapper(Default,
                "[MapIgnore(nameof(LinkDto.Id))] [MapProperty(nameof(Twin.Other), nameof(LinkDto.Other), Use = nameof(Conv))] public partial LinkDto Conv(Twin t); " +
                "[MapIgnore(nameof(LinkDto.Other))] public partial LinkDto Conv(Link l); public partial To Map(From f);",
                "string.Join(\" \", new[] { m.Map(new From()).A, m.Map(new From()).All[0], m.Map(new From()).By[\"k\"] }.Select(l => l.Id))");

            Assert.Equal("7 7 7", Run(source));
            Assert.Equal(3, GeneratorTestHarness.Run(source).GeneratedSource.Split("__DwarfMap_Depth_Conv((global::Demo.Link)(", StringSplitOptions.None).Length - 1);
        }

        /// <summary>A dispatch is called as it is in every mode, for a member of a type that has a method of its own.</summary>
        [Theory]
        [InlineData(Default)]
        [InlineData(SetNull)]
        [InlineData(Preserve)]
        public void It_is_when_it_is_a_dispatch(string mode)
        {
            var source = Head + "public abstract class RootDto { public int Id { get; set; } } public class SubDto : RootDto { } public class From { public Base A { get; set; } = new Sub(); public List<Base> All { get; set; } = [new Sub()]; } public class To { public RootDto? A { get; set; } public List<RootDto> All { get; set; } = []; }\n" +
                         Mapper(mode,
                             "private static string Conv(Base b) => \"\"; [MapDerivedType<Sub, SubDto>] public partial RootDto Conv(Root r); public partial To Map(From f);",
                             "m.Map(new From()).A!.Id + \" \" + m.Map(new From()).All[0].Id");

            Assert.Equal("7 7", Run(source));
        }

        /// <summary>The closest method of the name is the map the call is written in, which called itself for every value it was given.</summary>
        [Theory]
        [InlineData("a map of a value", "", "", "public partial string Map(int i); private static string Map(long l) => \"L\" + l;", "m.Map(7)", "L7")]
        [InlineData("a generated map of a value", "", "[GenerateMap<int, string>]", "private static string Map(long l) => \"L\" + l;", "m.Map(7)", "L7")]
        [InlineData("a dispatch", "public interface IHas { int Id { get; } } public abstract class Has : IHas { public int Id { get; set; } = 7; } public class Leaf : Has { } public abstract class HasDto { public int Id { get; set; } } public class LeafDto : HasDto { }", "",
            "[MapDerivedType<Leaf, LeafDto>] public partial HasDto Map(Has h); private static LeafDto Map(IHas h) => new() { Id = 100 + h.Id };", "m.Map((Has)new Leaf()).Id", "107")]
        public void It_is_when_the_map_has_its_name(string map, string types, string onClass, string members, string read, string expected)
        {
            Assert.Equal((map, expected), (map, Run(Head + types + "\n" + Mapper(Default + " " + onClass, members, read + " + \"\""))));
        }

        /// <summary>Generated maps are all called <c>Map</c>, and no symbol shows them.</summary>
        [Fact]
        public void It_is_when_every_map_is_generated()
        {
            Assert.Equal("7 7", Run(Head + """
                public class Near { public int Id { get; set; } } public class Far { public int Id { get; set; } }
                public class From { public Sub A { get; set; } = new(); public List<Sub> All { get; set; } = [new()]; } public class To { public Far A { get; set; } = new(); public List<Far> All { get; set; } = []; }

                """ + Mapper(Default + " [GenerateMap<Sub, Near>] [GenerateMap<Base, Far>] [GenerateMap<From, To>]", "", "m.Map(new From()).A.Id + \" \" + m.Map(new From()).All[0].Id")));
        }

        /// <summary>Which names a mapper shares is a question to its declarations. A registry without them casts nothing.</summary>
        [Fact]
        public void A_registry_nobody_set_up_knows_no_shared_name()
        {
            var registry = new NestedMappingRegistry();

            Assert.False(registry.SharesItsName("Conv"));

            registry.SetSharedNameRule(static name => string.Equals(name, "Conv", StringComparison.Ordinal));
            Assert.True(registry.SharesItsName("Conv"));
            Assert.False(registry.SharesItsName("Other"));
        }

        /// <summary>The methods of a type that hosts its maps are called from another class, by the type's name and theirs.</summary>
        [Fact]
        public void It_is_when_it_is_a_method_of_the_type_that_declares_the_maps()
        {
            Assert.Equal("-1 7", Run(Head + """
                public class Held { public Sub First { get; set; } = new(); } public class Own { public int First { get; set; } }
                [GenerateMap<Held, Own>] [GenerateMap<Src, Home>] [MapProperty<Held, Own>(nameof(Held.First), nameof(Own.First), Use = nameof(Conv))]
                public partial class Home { public int A { get; set; } internal static int Conv(Sub s) => -1; internal static int Conv(Base b) => b.Id; }
                public static class Probe { public static string Run() { var m = new HomeMapper(); return m.Map(new Held()).First + " " + m.Map(new Src()).A; } }
                """));
        }

        /// <summary>A format is written by a helper, in place of the method that converts the pair and of what that method is given.</summary>
        [Theory]
        [InlineData("a property", "public class Shown { public string A { get; set; } = \"\"; }")]
        [InlineData("a constructor parameter", "public record Shown(string A);")]
        public void It_is_not_where_a_format_is_asked_for(string place, string target)
        {
            var source = Head + "public class Plain { public int A { get; set; } = 7; }\n" + target + "\n" +
                         Mapper(Default,
                             "private static string Conv(object o) => \"\"; private static string Conv(string s) => s; [MapProperty(nameof(Plain.A), nameof(Shown.A), StringFormat = \"D3\")] public partial Shown Map(Plain p);",
                             "m.Map(new Plain()).A");

            Assert.Equal((place, "007"), (place, Run(source)));
        }

        /// <summary>A cast to <c>dynamic</c> would leave the choice to the run time, which goes by what the value is.</summary>
        [Theory]
        [InlineData("dynamic")]
        [InlineData("dynamic?")]
        public void It_is_when_it_takes_a_dynamic(string parameter)
        {
            var source = Head + Mapper(Default, $"private static string Conv(Sub s) => \"\"; private static int Conv({parameter} d) {{ object? given = d; return ((Root)given!).Id; }} public partial Dst Map(Src s);", "m.Map(new Src()).A + \"\"");

            Assert.Equal((parameter, "7"), (parameter, Run(source)));
            Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(source));
        }

        /// <summary>Nothing is added to a call that can only be meant one way: to the one method of its name, or to the one that takes just what the member is.</summary>
        [Theory]
        [InlineData("the only method", "", "private static int Conv(Base b) => b.Id;")]
        [InlineData("the only method, named", "[MapProperty(nameof(Src.A), nameof(Dst.A), Use = nameof(Conv))]", "private static int Conv(Base b) => b.Id;")]
        [InlineData("the member's own of two, named", "[MapProperty(nameof(Src.A), nameof(Dst.A), Use = nameof(Conv))]", "private static int Conv(Sub b) => b.Id; private static int Conv(Root r) => -1;")]
        public void It_is_called_plainly_where_there_is_no_choice(string which, string directive, string methods)
        {
            var source = Head + Mapper(Default, $"{methods} {directive} public partial Dst Map(Src s);", "m.Map(new Src()).A + \"\"");

            Assert.Equal((which, "7"), (which, Run(source)));
            Assert.Contains(" A = Conv(s.A),", GeneratorTestHarness.Run(source).GeneratedSource, StringComparison.Ordinal);
        }
    }
}
