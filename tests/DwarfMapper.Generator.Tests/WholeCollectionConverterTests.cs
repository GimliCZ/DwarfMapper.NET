// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     A method written by hand for a WHOLE collection, <c>List&lt;Dst&gt; Conv(IEnumerable&lt;Src&gt;)</c> (round 37, M-36).
    /// </summary>
    /// <remarks>
    ///     Its signature fits as that of a converter for one value does, and one value's converter is adopted by its signature.
    ///     This one is not, because the same signature is as often a convenience beside the mapper,
    ///     <c>l.Select(Map).ToList()</c>: adopted, it would have the mapper call itself through it, outside what cuts a cycle,
    ///     shares an object and turns a null collection into an empty one, in mappers that build clean and work today
    ///     (<see cref="A_convenience_beside_the_mapper_changes_nothing" />). So the elements are mapped one by one, the build
    ///     says which method that passes over, and a member that means it names it.
    /// </remarks>
    public class WholeCollectionConverterTests
    {
        private const string Default = "[DwarfMapper]";
        private const string SetNull = "[DwarfMapper(OnCycle = OnCycleStrategy.SetNull)]";
        private const string Preserve = "[DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]";

        private const string Head =
            "#nullable enable\n" +
            "using System; using System.Collections; using System.Collections.Generic; using System.Collections.Immutable; using System.Linq; using DwarfMapper; namespace Demo;\n" +
            "public class Src { public int N { get; set; } } public class Dst { public int N { get; set; } } public class Nothing { }\n" +
            "public static class Show { public static string Of(object? v) => v switch { null => \"null\", string s => s, Dst d => d.N.ToString(), " +
            "IDictionary d => \"{\" + string.Join(\",\", d.Keys.Cast<object>().Select(k => Of(k) + \":\" + Of(d[k]))) + \"}\", " +
            "IEnumerable e => \"[\" + string.Join(\",\", e.Cast<object?>().Select(Of)) + \"]\", _ => v.ToString()! }; }\n";

        // From and To are what is mapped, Value is one of From, Conv is the method, Each is what its elements give and Whole what the method gives.
        private static readonly Dictionary<string, (string From, string To, string Value, string Conv, string Each, string Whole)> Kinds = new(StringComparer.Ordinal)
        {
            ["list"] = ("List<Src>", "List<Dst>", "new List<Src> { new Src { N = 1 }, new Src { N = 2 } }", "List<Dst> Conv(List<Src> all) => new() { new Dst { N = 100 } };", "[1,2]", "[100]"),
            ["any source"] = ("List<Src>", "List<Dst>", "new List<Src> { new Src { N = 1 } }", "List<Dst> Conv(IEnumerable<Src> all) => new() { new Dst { N = 100 } };", "[1]", "[100]"),
            ["array"] = ("Src[]", "Dst[]", "new[] { new Src { N = 1 } }", "Dst[] Conv(Src[] all) => new[] { new Dst { N = 100 } };", "[1]", "[100]"),
            ["set"] = ("HashSet<int>", "HashSet<string>", "new HashSet<int> { 1, 2 }", "HashSet<string> Conv(HashSet<int> all) => new() { \"whole\" };", "[1,2]", "[whole]"),
            ["dictionary"] = ("Dictionary<string, int>", "Dictionary<string, string>", "new Dictionary<string, int> { [\"a\"] = 1 }", "Dictionary<string, string> Conv(Dictionary<string, int> all) => new() { [\"whole\"] = \"w\" };", "{a:1}", "{whole:w}"),
            ["to an interface"] = ("List<int>", "IReadOnlyList<string>", "new List<int> { 1, 2 }", "List<string> Conv(List<int> all) => new() { \"whole\" };", "[1,2]", "[whole]"),
            ["from immutable"] = ("ImmutableArray<int>", "List<string>", "ImmutableArray.Create(1, 2)", "List<string> Conv(ImmutableArray<int> all) => new() { \"whole\" };", "[1,2]", "[whole]"),
            ["from immutable or nothing"] = ("ImmutableArray<int>?", "string[]", "ImmutableArray.Create(1, 2)", "string[] Conv(ImmutableArray<int>? all) => new[] { \"whole\" };", "[1,2]", "[whole]"),
            ["from immutable or nothing to a list"] = ("ImmutableArray<int>?", "List<string>", "ImmutableArray.Create(1, 2)", "List<string> Conv(ImmutableArray<int>? all) => new() { \"whole\" };", "[1,2]", "[whole]"),
            ["to immutable"] = ("List<int>", "ImmutableArray<string>", "new List<int> { 1, 2 }", "ImmutableArray<string> Conv(List<int> all) => ImmutableArray.Create(\"whole\");", "[1,2]", "[whole]"),
            ["to immutable or nothing"] = ("List<int>", "ImmutableArray<string>?", "new List<int> { 1, 2 }", "ImmutableArray<string> Conv(List<int> all) => ImmutableArray.Create(\"whole\");", "[1,2]", "[whole]"),
            ["block copy"] = ("int[]", "uint[]", "new[] { 1, 2 }", "uint[] Conv(int[] all) => new uint[] { 100 };", "[1,2]", "[100]"),
            ["widened"] = ("int[]", "long[]", "new[] { 1, 2 }", "long[] Conv(int[] all) => new long[] { 100 };", "[1,2]", "[100]"),
            ["narrowed"] = ("List<long>", "List<int>", "new List<long> { 1, 2 }", "List<int> Conv(List<long> all) => new() { 100 };", "[1,2]", "[100]"),
        };

        // Where a converter can be named: what the map says without one and with one, on the class and on the method; the map; what is read of it; the name the place goes by.
        private static readonly Dictionary<string, (string OnClass, string Named, string OnMethod, string MethodNamed, string Map, string Read, string Name)> Nameable = new(StringComparer.Ordinal)
        {
            ["member"] = ("", "", "", "[MapProperty(\"V\", \"V\", Use = \"Conv\")]", "public partial B Map(A a);", "new M().Map(new A()).V", "V"),
            ["renamed"] = ("", "", "[MapProperty(\"V\", \"W\")]", "[MapProperty(\"V\", \"W\", Use = \"Conv\")]", "public partial Other Map(A a);", "new M().Map(new A()).W", "W"),
            ["argument"] = ("", "", "", "[MapProperty(\"V\", \"V\", Use = \"Conv\")]", "public partial Made Map(A a);", "new M().Map(new A()).V", "V"),
            ["renamed argument"] = ("", "", "[MapProperty(\"V\", \"W\")]", "[MapProperty(\"V\", \"W\", Use = \"Conv\")]", "public partial Else Map(A a);", "new M().Map(new A()).W", "w"),
            ["nested"] = ("", "[MapProperty<A, B>(\"V\", \"V\", Use = \"Conv\")]", "", "", "public partial OuterDto Map(Outer a);", "new M().Map(new Outer()).In.V", "V"),
            ["generated"] = ("[GenerateMap<A, B>]", "[GenerateMap<A, B>] [MapProperty<A, B>(\"V\", \"V\", Use = \"Conv\")]", "", "", "", "new M().Map(new A()).V", "V"),
            ["updated"] = ("", "", "", "[MapProperty(\"V\", \"V\", Use = \"Conv\")]", "public partial B Map(A a, B b);", "new M().Map(new A(), new B()).V", "V"),
            ["flattened"] = ("", "", "[Flatten(\"In\")]", "[MapProperty(\"In.V\", \"V\", Use = \"Conv\")]", "public partial B Map(Outer a);", "new M().Map(new Outer()).V", "V"),
            ["unflattened"] = ("", "", "[MapProperty(\"V\", \"In.V\")]", "[MapProperty(\"V\", \"In.V\", Use = \"Conv\")]", "public partial OuterDto Map(A a);", "new M().Map(new A()).In.V", "In.V"),
        };

        // Where none can: the map, what is read of it, and the name the place goes by.
        private static readonly Dictionary<string, (string Map, string Read, string Name)> Unnamed = new(StringComparer.Ordinal)
        {
            ["element"] = ("public partial List<TO> Map(List<FROM> a);", "new M().Map(new List<FROM> { VALUE })[0]", "Map"),
            ["array element"] = ("public partial TO[][] Map(FROM[][] a);", "new M().Map(new FROM[][] { new FROM[] { VALUE } })[0][0]", "Map"),
            ["value"] = ("public partial Dictionary<string, TO> Map(Dictionary<string, FROM> a);", "new M().Map(new Dictionary<string, FROM> { [\"k\"] = VALUE })[\"k\"]", "Map"),
            ["element of a member"] = ("public partial Lists<TO> Map(Lists<FROM> a);", "new M().Map(new Lists<FROM> { All = { VALUE } }).All[0]", "All"),
            ["parameter"] = ("public partial B Map(Nothing a, FROM v);", "new M().Map(new Nothing(), VALUE).V", "V"),
        };

        private static string Types(string kind)
        {
            var (from, to, value, _, _, _) = Kinds[kind];
            return $"public class A {{ public {from} V {{ get; set; }} = {value}; }} public class B {{ public {to} V {{ get; set; }} = default!; }} public class Other {{ public {to} W {{ get; set; }} = default!; }} " +
                   $"public record Made({to} V); public class Else {{ public Else({to} w) {{ W = w; }} public {to} W {{ get; }} }} public class Lists<T> {{ public List<T> All {{ get; set; }} = new(); }} " +
                   "public class Outer { public A In { get; set; } = new(); } public class OuterDto { public B In { get; set; } = new(); }\n";
        }

        private static string Mapper(string options, string onClass, string body, string read)
        {
            return $"{options} {onClass} public partial class M {{ {body} }}\npublic static class Probe {{ public static string Run() => Show.Of({read}); }}\n";
        }

        private static string Place(string kind, string place, string options, bool named, bool method = true)
        {
            var (from, to, value, conv, _, _) = Kinds[kind];
            conv = method ? "public static " + conv : "";
            if (Nameable.TryGetValue(place, out var at))
            {
                return Head + Types(kind) + Mapper(options, named ? at.Named : at.OnClass, $"{(named ? at.MethodNamed : at.OnMethod)} {at.Map} {conv}", at.Read);
            }

            var (map, read, _) = Unnamed[place];
            return Head + Types(kind) + Mapper(options, "", Typed(map) + " " + conv, Typed(read));

            string Typed(string text)
            {
                return text.Replace("FROM", from, StringComparison.Ordinal).Replace("TO", to, StringComparison.Ordinal).Replace("VALUE", value, StringComparison.Ordinal);
            }
        }

        private static (string? Read, List<Diagnostic> Diagnostics) Run(string source)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.True(assembly is not null, string.Join("\n", diagnostics.Concat(errors).Select(d => d.ToString())) + "\n" + source);
            return ((string?)assembly?.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null), diagnostics.ToList());
        }

        private static List<string> PassedOver(IEnumerable<Diagnostic> diagnostics)
        {
            return diagnostics.Where(d => d.Id == "DWARF106").Select(d => d.GetMessage(CultureInfo.InvariantCulture)).ToList();
        }

        private static string Says(string kind, string name, bool advice)
        {
            var (from, to, _, _, _, _) = Kinds[kind];
            return $"A collection is mapped element by element, so 'Conv', which converts '{from}' to '{to}' as a whole, is not called for '{name}'" +
                   (advice ? $"; name it with Use in the [MapProperty] of '{name}' to call it instead" : "");
        }

        public static TheoryData<string, string> NameablePlaces()
        {
            var rows = new TheoryData<string, string>();
            foreach (var kind in Kinds.Keys)
                foreach (var place in Nameable.Keys)
                    rows.Add(kind, place);
            return rows;
        }

        public static TheoryData<string, string> UnnamedPlaces()
        {
            var rows = new TheoryData<string, string>();
            foreach (var kind in Kinds.Keys)
                foreach (var place in Unnamed.Keys.Where(p => kind != "to immutable or nothing" || p != "array element"))
                    rows.Add(kind, place);
            return rows;
        }

        [Theory]
        [MemberData(nameof(NameablePlaces))]
        public void The_elements_are_mapped_and_the_method_for_the_whole_is_named(string kind, string place)
        {
            var (read, diagnostics) = Run(Place(kind, place, Default, named: false));

            Assert.Equal(Kinds[kind].Each, read);
            Assert.Equal([Says(kind, Nameable[place].Name, advice: true)], PassedOver(diagnostics));
        }

        [Theory]
        [MemberData(nameof(NameablePlaces))]
        public void Named_as_the_report_says_the_method_is_called(string kind, string place)
        {
            var (read, diagnostics) = Run(Place(kind, place, Default, named: true));

            Assert.Equal(Kinds[kind].Whole, read);
            Assert.Empty(PassedOver(diagnostics));
        }

        [Theory]
        [MemberData(nameof(UnnamedPlaces))]
        public void Where_no_converter_can_be_named_none_is_advised(string kind, string place)
        {
            var (read, diagnostics) = Run(Place(kind, place, Default, named: false));

            Assert.Equal(Kinds[kind].Each, read);
            Assert.Equal([Says(kind, Unnamed[place].Name, advice: false)], PassedOver(diagnostics));
        }

        [Theory]
        [InlineData(SetNull, "list", true)]
        [InlineData(SetNull, "to immutable", true)]
        [InlineData(Preserve, "list", false)]
        [InlineData(Preserve, "dictionary", false)]
        [InlineData(Preserve, "to immutable", true)]
        [InlineData(Preserve, "to immutable or nothing", true)]
        public void Under_Preserve_a_converter_is_advised_only_where_one_may_be_named(string options, string kind, bool advice)
        {
            foreach (var place in new[] { "member", "argument", "nested" })
            {
                var (read, diagnostics) = Run(Place(kind, place, options, named: false));
                Assert.Equal(Kinds[kind].Each, read);
                Assert.Equal([Says(kind, "V", advice)], PassedOver(diagnostics));

                if (advice)
                {
                    Assert.Equal(Kinds[kind].Whole, Run(Place(kind, place, options, named: true)).Read);
                }
                else
                {
                    // What a named method makes of a reference type has no part in the identity map, so naming one is refused.
                    GeneratorAssert.Reports(Place(kind, place, options, named: true), "DWARF032");
                }
            }
        }

        [Fact]
        public void The_report_stands_at_the_map_and_is_no_more_than_a_hint()
        {
            var source = Place("list", "member", Default, named: false);

            var report = Assert.Single(Run(source).Diagnostics, d => d.Id == "DWARF106");

            Assert.Equal(DiagnosticSeverity.Info, report.Severity);
            Assert.Equal("Map", source[report.Location.SourceSpan.Start..report.Location.SourceSpan.End]);
        }

        [Theory]
        [InlineData("an arm", "[MapDerivedType(typeof(List<Src>), typeof(List<Dst>))] public partial object Map(object a);", "global::System.Collections.Generic.List<global::Demo.Src>")]
        [InlineData("a leaf of a flattened node", "[FlattenGraph(\"Root\", \"All\")] public partial Flat Map(Tree a);", "V")]
        public void An_arm_and_a_leaf_of_a_flattened_node_are_no_places_to_name_one(string place, string map, string name)
        {
            Assert.NotEmpty(place);
            var source = Head + "public class Node { public List<Src> V { get; set; } = new() { new Src { N = 1 } }; public Node? Next { get; set; } } public class NodeDto { public List<Dst> V { get; set; } = new(); public NodeDto? Next { get; set; } } " +
                         "public class Tree { public Node Root { get; set; } = new(); } public class Flat { public List<NodeDto> All { get; set; } = new(); }\n" +
                         Mapper(Default, "", map + " public static List<Dst> Conv(List<Src> all) => new();", "new M()");

            Assert.Equal([Says("list", name, advice: false)], PassedOver(Run(source).Diagnostics));
        }

        [Theory]
        [InlineData("public partial List<Dst> Map(List<Src> a);", "", "new M().Map(new List<Src> { new Src { N = 1 } })", "[1]")]
        [InlineData("public partial Dst[] Map(Src[] a);", "", "new M().Map(new[] { new Src { N = 1 } })", "[1]")]
        [InlineData("", "[GenerateMap<List<Src>, List<Dst>>]", "new M().Map(new List<Src> { new Src { N = 1 } })", "[1]")]
        public void A_map_declared_for_the_whole_pair_is_what_was_asked_for(string map, string onClass, string read, string expected)
        {
            var source = Head + Mapper(Default, onClass, map + " public static List<Dst> Conv(IEnumerable<Src> all) => new(); public static Dst[] Arr(IEnumerable<Src> all) => new Dst[0];", read);

            var (made, diagnostics) = Run(source);

            Assert.Equal(expected, made);
            Assert.Empty(PassedOver(diagnostics));
        }

        public static TheoryData<string, string, string, string> Unsaid()
        {
            return new TheoryData<string, string, string, string>
            {
                { "one type on both sides", "List<int>", "List<int>", "public partial B Map(A a); public static List<int> Conv(List<int> all) => new() { 100 };" },
                { "assigned to an interface", "List<int>", "IEnumerable<int>", "public partial B Map(A a); public static List<int> Conv(IEnumerable<int> all) => new() { 100 };" },
                { "a method for other elements", "List<int>", "List<string>", "public partial B Map(A a); public static List<string> Conv(List<long> all) => new() { \"whole\" };" },
                { "a method that makes something else", "List<int>", "List<string>", "public partial B Map(A a); public static List<long> Conv(List<int> all) => new() { 100 };" },
                { "a method for one element", "List<int>", "List<string>", "public partial B Map(A a); public static string Conv(int one) => \"one\";" },
                { "a declared map of a list", "List<Src>", "List<Dst>", "public partial B Map(A a); public partial List<Dst> All(List<Src> all);" },
                { "a declared map of an array", "Src[]", "Dst[]", "public partial B Map(A a); public partial Dst[] All(Src[] all);" },
                { "a method that another member names", "List<int>", "List<string>", "[MapProperty(\"W\", \"W\", Use = \"Conv\")] public partial B Map(A a); public static List<string> Conv(List<int> all) => new() { \"whole\" };" },
                { "an ignored member", "List<int>", "List<string>", "[MapIgnore(\"V\")] public partial B Map(A a); [MapIgnore(\"W\")] public static List<string> Conv(List<int> all) => new() { \"whole\" };" },
            };
        }

        [Theory]
        [MemberData(nameof(Unsaid))]
        public void Nothing_is_said_where_no_method_is_passed_over(string why, string from, string to, string body)
        {
            Assert.NotEmpty(why);
            var other = why == "a method that another member names" ? "List<int> W { get; set; } = new();|List<string> W { get; set; } = new();" : "int W { get; set; }|int W { get; set; }";
            var source = Head + $"public class A {{ public {from} V {{ get; set; }} = default!; public {other.Split('|')[0]} }} public class B {{ public {to} V {{ get; set; }} = default!; public {other.Split('|')[1]} }}\n" +
                         Mapper(Default, "", body, "new M()");

            Assert.Empty(PassedOver(Run(source).Diagnostics));
        }

        [Fact]
        public void Two_methods_for_the_whole_give_one_report_and_no_error()
        {
            // Nothing is chosen between them, so there is nothing ambiguous.
            var source = Place("list", "member", Default, named: false).Replace("public static List<Dst> Conv(", "public static List<Dst> Second(IEnumerable<Src> all) => new(); public static List<Dst> Conv(", StringComparison.Ordinal);

            var (read, diagnostics) = Run(source);

            Assert.Equal("[1,2]", read);
            Assert.Equal([Says("list", "V", advice: true).Replace("Conv", "Second", StringComparison.Ordinal)], PassedOver(diagnostics));
        }

        [Fact]
        public void Where_the_elements_do_not_convert_the_report_stands_beside_the_refusal()
        {
            // The refusal says that there is no usable method. There is one, and naming it is the way out.
            const string types = "public class A { public List<Src> V { get; set; } = new() { new Src { N = 1 } }; } public class B { public List<int> V { get; set; } = new(); }\n";
            const string method = " public partial B Map(A a); public static List<int> Conv(List<Src> all) => new() { 100 };";

            var diagnostics = GeneratorTestHarness.RunAll(Head + types + Mapper(Default, "", method, "new M()")).Diagnostics;

            Assert.Single(diagnostics, d => d.Id == "DWARF005");
            Assert.Equal(["A collection is mapped element by element, so 'Conv', which converts 'List<Src>' to 'List<int>' as a whole, is not called for 'V'; name it with Use in the [MapProperty] of 'V' to call it instead"], PassedOver(diagnostics));
            Assert.Equal("[100]", Run(Head + types + Mapper(Default, "", "[MapProperty(\"V\", \"V\", Use = \"Conv\")]" + method, "new M().Map(new A()).V")).Read);
        }

        [Fact]
        public void A_type_that_hosts_its_map_is_told_of_its_own_method()
        {
            static string Source(string onMember)
            {
                return Head + "public class A { public List<Src> V { get; set; } = new() { new Src { N = 1 } }; }\n" +
                       $"[GenerateMap<A, B>] public class B {{ {onMember} public List<Dst> V {{ get; set; }} = new(); internal static List<Dst> Conv(List<Src> all) => new() {{ new Dst {{ N = 100 }} }}; }}\n" +
                       "public static class Probe { public static string Run() => Show.Of(new BMapper().Map(new A()).V); }\n";
            }

            var (each, diagnostics) = Run(Source(""));
            Assert.Equal("[1]", each);
            Assert.Equal([Says("list", "V", advice: true)], PassedOver(diagnostics));

            var (whole, named) = Run(Source("[MapProperty(\"V\", Use = \"Conv\")]"));
            Assert.Equal("[100]", whole);
            Assert.Empty(PassedOver(named));
        }

        private const string Graph =
            "public class Box { public List<Src> Items { get; set; } = new() { new Src { N = 1 } }; } public class BoxDto { public List<Dst> Items { get; set; } = new(); }\n" +
            "public class Node { public int N { get; set; } public List<Node> Next { get; set; } = new(); } public class NodeDto { public int N { get; set; } public List<NodeDto> Next { get; set; } = new(); }\n" +
            "public static class Make { public static Node Cycle() { var a = new Node { N = 1 }; var b = new Node { N = 2 }; a.Next.Add(b); b.Next.Add(a); return a; } " +
            "public static Node Shared() { var a = new Node { N = 1 }; var b = new Node { N = 2 }; a.Next.Add(b); a.Next.Add(b); return a; } }\n";

        private const string Many = "public partial NodeDto Map(Node n); public List<NodeDto> MapMany(IEnumerable<Node> all) => all.Select(Map).ToList();";

        [Theory]
        [InlineData(Default, "public partial Dst Map(Src s); public partial BoxDto Map(Box b); public List<Dst> MapMany(IEnumerable<Src> all) => all.Select(Map).ToList();", "new M().Map(new Box()).Items", "[1]")]
        [InlineData(Default, "public partial Dst Map(Src s); public partial BoxDto Map(Box b); public List<Dst> MapMany(IEnumerable<Src> all) => all.Select(Map).ToList();", "new M().Map(new Box { Items = null! }).Items", "[]")]
        [InlineData(Default, "public partial List<Dst> MapAll(List<Src> all); public List<Dst> MapMany(IEnumerable<Src> all) => MapAll(all.ToList());", "new M().MapMany(new[] { new Src { N = 1 } })", "[1]")]
        [InlineData(SetNull, Many, "new M().Map(Make.Cycle()).Next[0].N", "2")]
        [InlineData(Preserve, Many, "ReferenceEquals(Back(new M().Map(Make.Cycle())), null)", "False")]
        [InlineData(Preserve, Many, "Twice(new M().Map(Make.Shared()))", "True")]
        public void A_convenience_beside_the_mapper_changes_nothing(string options, string body, string read, string expected)
        {
            var source = Head + Graph + Mapper(options, "", body, read).Replace("public static class Probe {", "public static class Probe { private static object? Back(NodeDto a) => ReferenceEquals(a.Next[0].Next[0], a) ? a : null; private static bool Twice(NodeDto a) => ReferenceEquals(a.Next[0], a.Next[1]);", StringComparison.Ordinal);

            Assert.Equal(expected, Run(source).Read);
        }

        [Fact]
        public void A_cycle_beside_a_convenience_is_still_cut_by_the_depth_bound()
        {
            var source = Head + Graph + Mapper(Default, "", Many, "new M().Map(Make.Cycle())");

            var thrown = Assert.Throws<TargetInvocationException>(() => Run(source));

            Assert.Equal("DwarfMappingDepthException", thrown.InnerException?.GetType().Name);
        }

        // What is no collection, or is one of a type the generator cannot fill: the elements have no part in it, and a method for the pair is the one way.
        private static readonly Dictionary<string, (string From, string To, string Value, string Conv, string Whole)> OnlyByMethod = new(StringComparer.Ordinal)
        {
            ["text to a list"] = ("string", "List<string>", "\"a,b\"", "List<string> Conv(string s) => s.Split(',').Reverse().ToList();", "[b,a]"),
            ["text to a dictionary"] = ("string", "Dictionary<string, int>", "\"a\"", "Dictionary<string, int> Conv(string s) => new() { [s] = 1 };", "{a:1}"),
            ["a number to a set"] = ("int", "HashSet<string>", "3", "HashSet<string> Conv(int n) => new() { \"n\" + n };", "[n3]"),
            ["an object to a list"] = ("Src", "List<int>", "new Src { N = 5 }", "List<int> Conv(Src s) => new() { s.N };", "[5]"),
            ["a number or nothing"] = ("int?", "List<string>", "5", "List<string> Conv(int? n) => new() { n is null ? \"none\" : \"some\" };", "[some]"),
            ["nothing"] = ("int?", "List<string>", "default(int?)", "List<string> Conv(int? n) => new() { n is null ? \"none\" : \"some\" };", "[none]"),
            ["no text"] = ("string?", "List<string>?", "null", "List<string> Conv(string s) => s.Split(',').ToList();", "null"),
            ["no text where some must be"] = ("string", "List<string>", "null!", "List<string> Conv(string s) => s.Split(',').ToList();", "null"),
            ["to a sorted set"] = ("List<int>", "SortedSet<int>", "new List<int> { 2, 1 }", "SortedSet<int> Conv(IEnumerable<int> all) => new(all);", "[1,2]"),
            ["to a table"] = ("int[]", "int[,]", "new[] { 1, 2 }", "int[,] Conv(int[] all) => new int[,] { { all[0] }, { all[1] } };", "[1,2]"),
            ["a table"] = ("int[,]", "int[,]", "new int[,] { { 1 }, { 2 } }", "int[,] Conv(int[,] all) => new int[,] { { all[1, 0], all[0, 0] } };", "[2,1]"),
        };

        public static TheoryData<string, string> OnlyByMethodPlaces()
        {
            var rows = new TheoryData<string, string>();
            foreach (var kind in OnlyByMethod.Keys)
            {
                // (A type argument that may be null has a matter of its own, the warnings in what is generated beside the mapper.)
                foreach (var place in Nameable.Keys.Concat(kind == "no text" ? ["parameter"] : ["element", "value", "parameter", "element of a member"]))
                    rows.Add(kind, place);

                // A map declared for a type the generator cannot fill is that of an object, whose members it sets. And one that is
                // given no text throws, as every map that is given a null does.
                if (kind != "to a sorted set" && !kind.StartsWith("no text", StringComparison.Ordinal))
                {
                    rows.Add(kind, "declared");
                    rows.Add(kind, "the pair itself");
                }

                if (!kind.Contains("table", StringComparison.Ordinal) && !kind.Contains("nothing", StringComparison.Ordinal) && !kind.StartsWith("no text", StringComparison.Ordinal))
                {
                    rows.Add(kind, "arm");
                }
            }

            return rows;
        }

        private static string OnlyByMethodSource(string kind, string place, bool method = true)
        {
            var (from, to, value, conv, _) = OnlyByMethod[kind];
            var types = $"public class A {{ public {from} V {{ get; set; }} = {value}; }} public class B {{ public {to} V {{ get; set; }} = default!; }} public class Other {{ public {to} W {{ get; set; }} = default!; }} " +
                        $"public record Made({to} V); public class Else {{ public Else({to} w) {{ W = w; }} public {to} W {{ get; }} }} public class Lists<T> {{ public List<T> All {{ get; set; }} = new(); }} " +
                        "public class Outer { public A In { get; set; } = new(); } public class OuterDto { public B In { get; set; } = new(); }\n";
            var by = method ? "public static " + conv : "";
            var (onClass, map, read) = place switch
            {
                "declared" => ("", $"public partial {to} Map({from} a);", $"new M().Map({value})"),
                "the pair itself" => ($"[GenerateMap<{from}, {to}>]", "", $"new M().Map({value})"),
                "arm" => ("", $"[MapDerivedType(typeof({from}), typeof({to}))] public partial object Map(object a);", $"new M().Map({value})"),
                _ when Nameable.TryGetValue(place, out var at) => (at.OnClass, at.OnMethod + " " + at.Map, at.Read),
                _ => ("", Typed(Unnamed[place].Map), Typed(Unnamed[place].Read)),
            };
            return Head + types + Mapper(Default, onClass, map + " " + by, read);

            string Typed(string text)
            {
                return text.Replace("FROM", from, StringComparison.Ordinal).Replace("TO", to, StringComparison.Ordinal).Replace("VALUE", value, StringComparison.Ordinal);
            }
        }

        [Theory]
        [MemberData(nameof(OnlyByMethodPlaces))]
        public void A_collection_only_a_method_can_make_is_made_by_it(string kind, string place)
        {
            var source = OnlyByMethodSource(kind, place);

            var (read, diagnostics) = Run(source);

            Assert.Equal(OnlyByMethod[kind].Whole, read);
            Assert.Empty(PassedOver(diagnostics));
            Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(source, includeRegistry: true));
        }

        [Theory]
        [InlineData(Default, "2,4 1")]
        [InlineData(SetNull, "2,4 1")]
        [InlineData(Preserve, "2,4 1")]
        public void An_object_that_is_a_collection_too_is_made_by_the_map_declared_for_it(string options, string expected)
        {
            // The map sets its members, so it was there, and beside it a member of the pair was refused.
            var source = Head + "public class Page { public int N { get; set; } public Page? Next { get; set; } } public class Book { public Page First { get; set; } = new(); } public class BookDto { public PageDto First { get; set; } = new(); }\n" +
                         "public class PageDto : IEnumerable<int> { public int N { get; set; } public PageDto? Next { get; set; } public IEnumerator<int> GetEnumerator() { for (var p = this; p is not null; p = p.Next) yield return p.N; } IEnumerator IEnumerable.GetEnumerator() => GetEnumerator(); }\n" +
                         Mapper(options, "", "public partial BookDto Map(Book b); [MapProperty(\"N\", \"N\", Use = \"Twice\")] public partial PageDto Map(Page p); private static int Twice(int n) => 2 * n;",
                             "string.Join(\",\", new M().Map(new Book { First = new Page { N = 1, Next = new Page { N = 2 } } }).First) + \" \" + new Page { N = 1 }.N");

            Assert.Equal(expected, Run(source).Read);
        }

        [Fact]
        public void Without_such_a_method_it_stays_refused()
        {
            foreach (var kind in OnlyByMethod.Keys)
                GeneratorAssert.Reports(OnlyByMethodSource(kind, "member", method: false), "DWARF027");
        }

        [Fact]
        public void What_was_reported_before_such_a_member_stays_reported()
        {
            var source = Head + "public class A { public long First { get; set; } = 7; public string V { get; set; } = \"a\"; } public class B { public int First { get; set; } public List<string> V { get; set; } = new(); }\n" +
                         Mapper(Default, "", "public partial B Map(A a); public static List<string> Conv(string s) => new() { s };", "new M().Map(new A()).V");

            var (read, diagnostics) = Run(source);

            Assert.Equal("[a]", read);
            Assert.Contains(diagnostics, d => d.Id == "DWARF038");
        }

        [Fact]
        public void A_method_that_does_not_take_the_member_as_it_is_written_is_not_advised()
        {
            // It takes what is inside the Nullable<T>, and naming it would be refused (DWARF014).
            const string types = "public class A { public ImmutableArray<Src>? V { get; set; } } public class B { public ImmutableArray<int>? V { get; set; } }\n";
            const string method = "public partial B Map(A a); public static ImmutableArray<int> Conv(ImmutableArray<Src> all) => ImmutableArray.Create(100);";

            var diagnostics = GeneratorAssert.Reports(Head + types + Mapper(Default, "", method, "new M()"), "DWARF005");

            Assert.NotEmpty(diagnostics);
            Assert.Empty(PassedOver(GeneratorTestHarness.RunAll(Head + types + Mapper(Default, "", method, "new M()")).Diagnostics));
            GeneratorAssert.Reports(Head + types + Mapper(Default, "", "[MapProperty(\"V\", \"V\", Use = \"Conv\")] " + method, "new M()"), "DWARF014");
        }

        [Theory]
        [InlineData("another member names it", "[MapProperty(\"W\", \"W\", Use = \"Conv\")] public partial B Map(A a); public static List<string> Conv(string s) => new();", "DWARF027")]
        [InlineData("two convert it", "public partial B Map(A a); public static List<string> Conv(string s) => new(); public static List<string> Second(string s) => new();", "DWARF013")]
        [InlineData("two take more than it", "public partial B Map(A a); public static List<string> Conv(IComparable s) => new(); public static List<string> Second(object s) => new();", "DWARF013")]
        [InlineData("it takes something else", "public partial B Map(A a); public static List<string> Conv(int s) => new();", "DWARF027")]
        public void A_method_that_is_not_for_it_or_not_alone_makes_none(string why, string body, string id)
        {
            Assert.NotEmpty(why);
            var source = Head + "public class A { public string V { get; set; } = \"\"; public string W { get; set; } = \"\"; } public class B { public List<string> V { get; set; } = new(); public List<string> W { get; set; } = new(); }\n" + Mapper(Default, "", body, "new M()");

            Assert.All(GeneratorAssert.Reports(source, id), d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        }

        [Theory]
        [InlineData("string[]", "public partial string[] Map(int? a);", "")]
        [InlineData("string[]", "", "[GenerateMap<int?, string[]>]")]
        public void A_map_of_a_null_its_method_does_not_take_is_refused_by_name(string to, string map, string onClass)
        {
            // It was a call that does not compile, in the generated file (CS1503).
            var source = Head + Mapper(Default, onClass, map + $" public static {to} Conv(int n) => new[] {{ \"n\" + n }};", "new M()");

            var report = Assert.Single(GeneratorAssert.Reports(source, "DWARF117"));

            Assert.Contains("a null has to be handled before the value can be converted", report.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("public partial string[] Map(ImmutableArray<int>? a);", "")]
        [InlineData("", "[GenerateMap<ImmutableArray<int>?, string[]>]")]
        public void A_map_of_a_collection_that_may_be_null_answers_the_null_itself(string map, string onClass)
        {
            var source = Head + Mapper(Default, onClass, map, "new[] { new M().Map(ImmutableArray.Create(1, 2)), new M().Map(default(ImmutableArray<int>?)) }");

            Assert.Equal("[[1,2],[]]", Run(source).Read);
        }
    }
}
