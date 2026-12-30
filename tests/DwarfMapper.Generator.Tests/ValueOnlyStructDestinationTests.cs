// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using DwarfMapper.Generator.Pipeline;
using Microsoft.CodeAnalysis;
using Xunit;

// Round 37, C-27. A struct that holds something, has no member to write it through and no constructor to pass it to -
// JsonElement, Half, a readonly struct with a private constructor - was still built as an object: `new JsonElement { }`,
// the default for every source, with no diagnostic. Such a struct is a value to convert, as an enum or a number is: a
// declared converter or the type's own operator converts the pair, and without one the pair is refused.
namespace DwarfMapper.Generator.Tests
{
    public class ValueOnlyStructDestinationTests
    {
        private const string Types = """
                                     #nullable enable
                                     using System;
                                     using System.Collections.Generic;
                                     using System.Linq;
                                     using System.Runtime.CompilerServices;
                                     using DwarfMapper;
                                     namespace Demo;
                                     public class Body { public int X { get; set; } }
                                     public interface IToken { string Show(); }
                                     public readonly struct Token : IToken { private readonly int _v; private Token(int v) { _v = v; } public static Token Of(int v) => new(v); public string Show() => "token " + _v; }
                                     public class Coin { public int X { get; set; } public static implicit operator Token(Coin c) => Token.Of(c.X); }

                                     """;

        /// <summary>
        ///     One route per place a pair of types is mapped: the declarations, the mapper with its method(s), the
        ///     expression that maps X = 5 and shows the token, and the diagnostic that refuses a pair nothing converts.
        /// </summary>
        private static readonly Dictionary<string, (string Types, string Mapper, string Probe, string Refusal)> Routes = new(StringComparer.Ordinal)
        {
            ["a member"] = (Members("Body", "Token"), Mapper("public partial Dst Map(Src s);"), "new M().Map(new Src()).Item.Show()", "DWARF005"),
            ["an optional member"] = (Members("Body", "Token?"), Mapper("public partial Dst Map(Src s);"), "new M().Map(new Src()).Item!.Value.Show()", "DWARF005"),
            ["a member with an optional source"] = (Members("Body?", "Token?"), Mapper("public partial Dst Map(Src s);"), "new M().Map(new Src()).Item!.Value.Show()", "DWARF005"),
            ["a list element"] = (Members("List<Body>", "List<Token>", "new() { new() { X = 5 } }"), Mapper("public partial Dst Map(Src s);"), "new M().Map(new Src()).Item[0].Show()", "DWARF005"),
            ["an array element"] = (Members("Body[]", "Token[]", "[new() { X = 5 }]"), Mapper("public partial Dst Map(Src s);"), "new M().Map(new Src()).Item[0].Show()", "DWARF005"),
            ["a dictionary value"] = (Members("Dictionary<int, Body>", "Dictionary<int, Token>", "new() { [0] = new() { X = 5 } }"), Mapper("public partial Dst Map(Src s);"), "new M().Map(new Src()).Item[0].Show()", "DWARF005"),
            ["a constructor argument"] = ("public class Src { public Body Item { get; set; } = new() { X = 5 }; }\npublic record Dst(Token Item);\n", Mapper("public partial Dst Map(Src s);"), "new M().Map(new Src()).Item.Show()", "DWARF005"),
            ["a member under Preserve"] = (Members("Body", "Token"), Mapper("public partial Dst Map(Src s);", "ReferenceHandling = ReferenceHandlingStrategy.Preserve"), "new M().Map(new Src()).Item.Show()", "DWARF005"),
            ["a list element under Preserve"] = (Members("List<Body>", "List<Token>", "new() { new() { X = 5 } }"), Mapper("public partial Dst Map(Src s);", "ReferenceHandling = ReferenceHandlingStrategy.Preserve"), "new M().Map(new Src()).Item[0].Show()", "DWARF005"),
            ["a member of an update"] = (Members("Body", "Token"), Mapper("public partial void Map(Src s, Dst d);"), "Update()", "DWARF005"),
            ["a mapping parameter"] = ("public class Src { public int N { get; set; } }\npublic class Dst { public int N { get; set; } public Token Item { get; set; } }\n", Mapper("public partial Dst Map(Src s, Body item);"), "new M().Map(new Src(), new Body { X = 5 }).Item.Show()", "DWARF005"),
            ["a member read through a path"] = (Leaf + "public class Src { public Leaf Leaf { get; set; } = new(); }\npublic class Dst { public Token Item { get; set; } }\n", Mapper("[MapProperty(\"Leaf.Item\", nameof(Dst.Item))] public partial Dst Map(Src s);"), "new M().Map(new Src()).Item.Show()", "DWARF005"),
            ["a flattened member"] = (Leaf + "public class Src { public Leaf Leaf { get; set; } = new(); }\npublic class Dst { public Token Item { get; set; } }\n", Mapper("[Flatten(nameof(Src.Leaf))] public partial Dst Map(Src s);"), "new M().Map(new Src()).Item.Show()", "DWARF005"),
            ["an unflattened member"] = ("public class Src { public Body Item { get; set; } = new() { X = 5 }; }\npublic class Slip { public Token Item { get; set; } }\npublic class Dst { public Slip? Leaf { get; set; } }\n", Mapper("[MapProperty(nameof(Src.Item), \"Leaf.Item\")] public partial Dst Map(Src s);"), "new M().Map(new Src()).Leaf!.Item.Show()", "DWARF005"),
            ["a nested member"] = (Leaf + "public class Src { public Leaf Leaf { get; set; } = new(); }\npublic class LeafDto { public Token Item { get; set; } }\npublic class Dst { public LeafDto Leaf { get; set; } = new(); }\n", Mapper("public partial Dst Map(Src s);"), "new M().Map(new Src()).Leaf.Item.Show()", "DWARF005"),
            ["a declared map"] = ("", Mapper("public partial Token Map(Body s);"), "new M().Map(new Body { X = 5 }).Show()", "DWARF005"),
            ["a declared optional map"] = ("", Mapper("public partial Token? Map(Body s);"), "new M().Map(new Body { X = 5 })!.Value.Show()", "DWARF005"),
            ["a declared pair"] = ("", "[GenerateMap<Body, Token>] " + Mapper(""), "new M().Map(new Body { X = 5 }).Show()", "DWARF005"),
            ["a declared list map"] = ("", Mapper("public partial List<Token> Map(List<Body> s);"), "new M().Map(new List<Body> { new() { X = 5 } })[0].Show()", "DWARF005"),
            ["a span element"] = ("", Mapper("public partial void Map(ReadOnlySpan<Body> s, Span<Token> d);"), "Span()", "DWARF005"),
            ["an async stream element"] = ("", Mapper("public partial IAsyncEnumerable<Token> Map(IAsyncEnumerable<Body> s);"), "Stream()", "DWARF005"),
            ["a derived arm"] = ("", Mapper("[MapDerivedType(typeof(Body), typeof(Token))] public partial IToken Map(object s);"), "new M().Map(new Body { X = 5 }).Show()", "DWARF005"),
            ["an abstract source"] = ("public class Src { public Shape Item { get; set; } = new Square { X = 5 }; }\npublic class Dst { public Token Item { get; set; } }\n" +
                                     "public abstract class Shape { public int X { get; set; } /*Body*/ }\npublic class Square : Shape { }\n", Mapper("public partial Dst Map(Src s);"), "new M().Map(new Src()).Item.Show()", "DWARF005"),
            ["a projected member"] = (Members("Body", "Token"), Mapper("public partial IQueryable<Dst> Project(IQueryable<Src> q);"), "new M().Project(new[] { new Src() }.AsQueryable()).First().Item.Show()", "DWARF028"),
            ["a projection of the pair"] = ("", Mapper("public partial IQueryable<Token> Project(IQueryable<Body> q);"), "new M().Project(new[] { new Body { X = 5 } }.AsQueryable()).First().Show()", "DWARF028"),
            ["a flattened graph"] = (Graph + "public class Dst { public List<Token> Nodes { get; set; } = new(); }\n", Mapper("[FlattenGraph(nameof(Src.Root), nameof(Dst.Nodes))] public partial Dst Map(Src s);"), "new M().Map(new Src()).Nodes[0].Show()", "DWARF034"),
            ["an arm of a flattened graph"] = (Graph + "public class Dst { public List<IToken> Nodes { get; set; } = new(); }\n", Mapper("[FlattenGraph(nameof(Src.Root), nameof(Dst.Nodes))] [MapDerivedType(typeof(Node), typeof(Token))] public partial Dst Map(Src s);"), "new M().Map(new Src()).Nodes[0].Show()", "DWARF035"),
        };

        private const string Leaf = "public class Leaf { public Body Item { get; set; } = new() { X = 5 }; }\n";
        private const string Graph = "public class Node { public int X { get; set; } public Node? Next { get; set; } }\npublic class Src { public Node? Root { get; set; } = new() { X = 5 }; }\n";

        // An expression tree calls no method and a flattened graph asks no converter, so nothing the user writes for the
        // pair can answer there.
        private static readonly HashSet<string> WithoutConverters = new(StringComparer.Ordinal)
        {
            "a projected member", "a projection of the pair", "a flattened graph", "an arm of a flattened graph"
        };

        public static TheoryData<string> AllRoutes()
        {
            return new TheoryData<string>(Routes.Keys);
        }

        public static TheoryData<string> ConvertingRoutes()
        {
            return new TheoryData<string>(Routes.Keys.Where(r => !WithoutConverters.Contains(r)));
        }

        /// <summary>Nothing converts the pair, so it is refused: no route gives the destination's default instead.</summary>
        [Theory]
        [MemberData(nameof(AllRoutes))]
        public void A_struct_that_can_be_neither_written_nor_constructed_is_refused(string route)
        {
            var (diagnostics, given) = Run(route, static text => text, "");

            Assert.True(IsRefused(diagnostics, given, Routes[route].Refusal), route + ": '" + Refusals(diagnostics) + "', gives " + given);
        }

        [Fact]
        public void A_query_over_the_pair_says_why()
        {
            var (diagnostics, _) = Run("a projection of the pair", static text => text, "");

            Assert.Equal("Projection member 'Token' cannot be translated to SQL: destination type 'global::Demo.Token' has no writable members and no usable constructor.",
                Assert.Single(diagnostics, d => d.Id == "DWARF028").GetMessage(CultureInfo.InvariantCulture));
        }

        /// <summary>An arm nobody can fill is the only one here, so the graph is not walked, and the list it was to fill is reported as unmapped.</summary>
        [Fact]
        public void An_arm_of_a_flattened_graph_that_cannot_be_written_says_why()
        {
            var (diagnostics, _) = Run("an arm of a flattened graph", static text => text, "");

            Assert.Equal("DWARF035 DWARF001", Refusals(diagnostics));
            Assert.Equal(
                "[MapDerivedType] target type 'global::Demo.Token' has no writable member, so every node of the flattened graph would come out as its default: the walk fills a node member by " +
                "member and calls neither a constructor nor a mapping method for it. Use a class or struct with settable or init members.",
                Assert.Single(diagnostics, d => d.Id == "DWARF035").GetMessage(CultureInfo.InvariantCulture));
        }

        [Fact]
        public void A_registry_nobody_set_up_calls_no_object_map_empty()
        {
            var compilation = GeneratorTestHarness.BuildCompilation("NothingToSetRule", "namespace Demo; public struct V { public int X; }", NullableContextOptions.Enable);
            var v = compilation.GetTypeByMetadataName("Demo.V");
            Assert.NotNull(v);
            var registry = new NestedMappingRegistry();

            Assert.False(registry.ObjectMapSetsNothing(v, v));

            registry.SetNothingToSetRule((s, t) => SymbolEqualityComparer.Default.Equals(s, t));
            Assert.True(registry.ObjectMapSetsNothing(v, v));
        }

        /// <summary>The source type's own operator answers for the pair. It was not asked: the object map claimed the pair first.</summary>
        [Theory]
        [MemberData(nameof(ConvertingRoutes))]
        public void Its_operator_converts_the_pair(string route)
        {
            var (diagnostics, given) = Run(route, static text => text
                .Replace("/*Body*/", "public static implicit operator Token(Shape s) => Token.Of(s.X);", StringComparison.Ordinal)
                .Replace("Body", "Coin", StringComparison.Ordinal), "");

            Assert.True(given == "token 5" && Refusals(diagnostics).Length == 0, route + ": '" + Refusals(diagnostics) + "', gives " + given);
        }

        /// <summary>So does a method of the mapper that takes the one type and returns the other.</summary>
        [Theory]
        [MemberData(nameof(ConvertingRoutes))]
        public void A_method_of_the_mapper_converts_the_pair(string route)
        {
            var (diagnostics, given) = Run(route, static text => text, (route == "an abstract source" ? "private static Token Conv(Shape b)" : "private static Token Conv(Body b)") + " => Token.Of(b.X); ");

            Assert.True(given == "token 5" && Refusals(diagnostics).Length == 0, route + ": '" + Refusals(diagnostics) + "', gives " + given);
        }

        /// <summary>An after-hook that takes the struct by <c>ref</c> gives it its value, so the object map around the hook stays.</summary>
        [Theory]
        [InlineData("a member")]
        [InlineData("a list element")]
        [InlineData("a declared map")]
        [InlineData("a declared pair")]
        [InlineData("a declared list map")]
        [InlineData("a declared optional map")]
        public void An_after_hook_taking_it_by_ref_fills_the_struct(string route)
        {
            var (diagnostics, given) = Run(route, static text => text, "[AfterMap] private static void Fill(Body b, ref Token d) => d = Token.Of(b.X); ");

            Assert.True(given == "token 5" && Refusals(diagnostics).Length == 0, route + ": '" + Refusals(diagnostics) + "', gives " + given);
        }

        /// <summary>Under Preserve the map of a member runs its hooks as any other does (E-02), with or without a declared map of the pair.</summary>
        [Theory]
        [InlineData("")]
        [InlineData("public partial Token One(Body b); ")]
        public void The_hook_fills_it_under_Preserve_too(string declared)
        {
            var (diagnostics, given) = Run("a member under Preserve", static text => text, declared + "[AfterMap] private static void Fill(Body b, ref Token d) => d = Token.Of(b.X); ");

            Assert.True(given == "token 5" && Refusals(diagnostics).Length == 0, declared + ": '" + Refusals(diagnostics) + "', gives " + given);
        }

        /// <summary>A hook that cannot fill it - for another source, or taking the struct by value - changes nothing.</summary>
        [Theory]
        [InlineData("[AfterMap] private static void Fill(Coin b, ref Token d) => d = Token.Of(b.X); ")]
        [InlineData("[AfterMap] private static void Fill(Body b, Token d) { } ")]
        [InlineData("[BeforeMap] private static void Look(Body b) { } ")]
        public void A_hook_that_cannot_fill_it_does_not_keep_the_object_map(string hook)
        {
            var (diagnostics, given) = Run("a member", static text => text, hook);

            Assert.True(Refusals(diagnostics) == "DWARF005", "'" + Refusals(diagnostics) + "', gives " + given);
        }

        /// <summary>So does the factory a <c>[MapConstructor]</c> names for a declared pair, for the pair and for its elements.</summary>
        [Theory]
        [InlineData("new M().Map(new Body { X = 5 }).Show()", "")]
        [InlineData("new M().Map(new Src()).Item.Show()", "")]
        [InlineData("new M().Map(new List<Body> { new() { X = 5 } })[0].Show()", "")]
        [InlineData("new M().Map(new Src()).Item.Show()", "ReferenceHandling = ReferenceHandlingStrategy.Preserve")]
        [InlineData("new M().Map(new Src()).Item.Show()", "OnCycle = OnCycleStrategy.SetNull")]
        public void A_factory_named_for_the_pair_builds_the_struct(string probe, string options)
        {
            ArgumentNullException.ThrowIfNull(probe);
            ArgumentNullException.ThrowIfNull(options);
            var (diagnostics, given) = Compile(Types + Members("Body", "Token") +
                                               "[GenerateMap<Body, Token>] [MapConstructor<Body, Token>(nameof(Make))] " +
                                               Mapper("private static Token Make(Body b) => Token.Of(b.X); public partial Dst Map(Src s); public partial List<Token> Map(List<Body> s);", options), probe);

            Assert.True(given == "token 5" && Refusals(diagnostics).Length == 0, "'" + Refusals(diagnostics) + "', gives " + given);
        }

        /// <summary>A map of the pair builds it itself. Through a helper it would be a conversion, and lose what only a map of an object has.</summary>
        [Theory]
        [InlineData("[GenerateMap<Body, Token>] [MapConstructor<Body, Token>(nameof(Make))] ", "private static Token Make(Body b) => Token.Of(b.X); ")]
        [InlineData("[GenerateMap<Body, Token>] ", "[AfterMap] private static void Fill(Body b, ref Token d) => d = Token.Of(b.X); ")]
        [InlineData("", "public partial Token Map(Body b); [AfterMap] private static void Fill(Body b, ref Token d) => d = Token.Of(b.X); ")]
        public void A_map_of_the_pair_that_is_given_its_value_builds_the_struct_itself(string onClass, string members)
        {
            var (diagnostics, generated) = GeneratorTestHarness.RunAll(Types + onClass + Mapper(members));

            Assert.Empty(diagnostics.Where(d => d.Severity > DiagnosticSeverity.Info).Select(d => d.Id));
            Assert.DoesNotContain("__DwarfMap_Obj_", generated, StringComparison.Ordinal);
            Assert.Contains("typeof(global::System.Collections.Generic.List<global::Demo.Token>)", generated, StringComparison.Ordinal);
        }

        /// <summary>
        ///     A declared METHOD of the pair does not read the factory itself. It converts the value with the pair's own map,
        ///     which does.
        /// </summary>
        [Fact]
        public void A_declared_method_beside_the_pair_goes_through_the_pair()
        {
            var (diagnostics, given) = Compile(Types + "[GenerateMap<Body, Token>] [MapConstructor<Body, Token>(nameof(Make))] " +
                                               Mapper("private static Token Make(Body b) => Token.Of(b.X); public partial Token One(Body b);"), "new M().One(new Body { X = 5 }).Show()");

            Assert.True(given == "token 5" && Refusals(diagnostics).Length == 0, "'" + Refusals(diagnostics) + "', gives " + given);
        }

        /// <summary>A map of the struct to itself has nothing to convert, as a map of an enum to itself has not.</summary>
        [Fact]
        public void A_map_of_the_struct_to_itself_is_refused_by_name()
        {
            var (diagnostics, given) = Compile(Types + Mapper("public partial Token Map(Token t);"), "new M().Map(Token.Of(5)).Show()");

            Assert.True(Refusals(diagnostics) == "DWARF117", "'" + Refusals(diagnostics) + "', gives " + given);
        }

        /// <summary>
        ///     A flattened graph builds each node with an object initializer and asks neither a constructor nor a converter, so
        ///     neither lets a struct without a writable member through - nor a number or an enum, which have no member at all.
        /// </summary>
        [Theory]
        [InlineData("Token", "", "Token")]
        [InlineData("Token", "private static Token Conv(Node n) => Token.Of(n.X); ", "Token")]
        [InlineData("Slot", "", "Slot")]
        [InlineData("int", "private static int Conv(Node n) => n.X; ", "Int32")]
        [InlineData("DayOfWeek", "private static DayOfWeek Conv(Node n) => (DayOfWeek)n.X; ", "DayOfWeek")]
        [InlineData("string", "private static string Conv(Node n) => n.X.ToString(); ", "String")]
        [InlineData("object", "", "Object")]
        public void A_flattened_graph_refuses_a_node_it_cannot_fill(string node, string converter, string name)
        {
            var (diagnostics, given) = Compile(Types + Graph + "public readonly struct Slot { public Slot(int x) { X = x; } public int X { get; } }\npublic class Dst { public List<" + node + "> Nodes { get; set; } = new(); }\n" +
                                               Mapper(converter + "[FlattenGraph(nameof(Src.Root), nameof(Dst.Nodes))] public partial Dst Map(Src s);"), "new M().Map(new Src()).Nodes[0].ToString()!");

            Assert.True(IsRefused(diagnostics, given, "DWARF034"), node + ": '" + Refusals(diagnostics) + "', gives " + given);
            Assert.Equal("[FlattenGraph] node DTO type '" + name + "' has no writable member, so every node would come out as its default: the walk fills a node member by member and " +
                         "calls neither a constructor nor a mapping method for it. Use a class or struct with settable or init members",
                Assert.Single(diagnostics, d => d.Id == "DWARF034").GetMessage(CultureInfo.InvariantCulture));
        }

        /// <summary>What decides is whether anything of the struct can be set, not how it is declared.</summary>
        [Theory]
        // Refused: nothing of these can be set.
        [InlineData("public struct Dto { private int _x; public int Get() => _x; }", "", "DWARF005")]
        [InlineData("public readonly struct Dto { private readonly long _at; public Dto() { _at = 7; } public long At() => _at; }", "", "DWARF005")]
        [InlineData("public readonly struct Dto { public Dto() { X = 0; } public int X { get; } }", "", "DWARF005")]
        [InlineData("public readonly struct Dto { private readonly int _x; public Dto() { _x = 7; } public Dto(int x) { _x = x; } public int Get() => _x; }", "", "DWARF005")]
        [InlineData("public struct Dto { public int X { get; internal set; } }", "", "DWARF005")]
        [InlineData("public struct Dto { public int X { get; private set; } }", "", "DWARF005")]
        [InlineData("public readonly struct Dto { internal Dto(int x) { X = x; } public int X { get; } }", "", "DWARF005")]
        // Kept: a member, a constructor, or nothing to lose.
        [InlineData("public struct Dto { public int X { get; set; } }", "", "")]
        [InlineData("public readonly struct Dto { public int X { get; init; } }", "", "")]
        [InlineData("public readonly struct Dto { public Dto(int x) { X = x; } public int X { get; } }", "", "")]
        [InlineData("public struct Dto { public int X { get; internal set; } }", "AllowNonPublic = true", "")]
        [InlineData("public readonly struct Dto { internal Dto(int x) { X = x; } public int X { get; } }", "AllowNonPublic = true", "")]
        [InlineData("public struct Dto { }", "", "")]
        [InlineData("public struct Dto { public static int Count; }", "", "")]
        public void Whether_the_struct_can_be_given_anything_decides(string dto, string options, string refusal)
        {
            ArgumentNullException.ThrowIfNull(options);
            var (diagnostics, given) = Compile(Types + dto + "\n" + Members("Body", "Dto") + Mapper("public partial Dst Map(Src s);", options), "new M().Map(new Src()).Item.ToString()!");

            Assert.True(Refusals(diagnostics) == refusal, dto + ": '" + Refusals(diagnostics) + "', gives " + given);
        }

        /// <summary>The platform's own value-only structs: nothing converts these two, C# converts the third explicitly.</summary>
        [Theory]
        [InlineData("Body", "System.Text.Json.JsonElement", "new() { X = 5 }", "DWARF005", "")]
        [InlineData("Guid", "Half", "Guid.Empty", "DWARF005", "")]
        [InlineData("Int128", "Half", "5", "", "5")]
        public void A_platform_struct_is_a_value_too(string source, string destination, string value, string refusal, string expected)
        {
            ArgumentNullException.ThrowIfNull(expected);
            var (diagnostics, given) = Compile(Types + Members(source, destination, value) + Mapper("public partial Dst Map(Src s);"), "new M().Map(new Src()).Item.ToString()!");

            Assert.True(Refusals(diagnostics) == refusal && (expected.Length == 0 || given == expected), source + ": '" + Refusals(diagnostics) + "', gives " + given);
        }

        /// <summary>
        ///     An array of them goes the way of one of them. The block copy reads and writes private fields, so it is taken
        ///     where the author asked for it, or where no object map would be built (<c>AutoNest = false</c>, round 29).
        /// </summary>
        [Theory]
        [InlineData("Left", "Right", "Left.Of(5)", "", "", "DWARF005")]
        [InlineData("Left[]", "Right[]", "[Left.Of(5)]", "", "", "DWARF005")]
        [InlineData("List<Left>", "List<Right>", "[Left.Of(5)]", "", "", "DWARF005")]
        [InlineData("Left[]", "Right[]", "[Left.Of(5)]", "AutoNest = false", "", "")]
        [InlineData("Left[]", "Right[]", "[Left.Of(5)]", "", "[Reinterpret(nameof(Dst.Item))] ", "")]
        public void An_array_goes_the_way_of_its_element(string source, string destination, string value, string options, string directive, string refusal)
        {
            ArgumentNullException.ThrowIfNull(options);
            ArgumentNullException.ThrowIfNull(refusal);
            var probe = "new M().Map(new Src()).Item" + (destination == "Right" ? "" : "[0]") + ".Show()";
            var (diagnostics, given) = Compile(Types +
                                               "public readonly struct Left { private readonly int _v; private Left(int v) { _v = v; } public static Left Of(int v) => new(v); }\n" +
                                               "public readonly struct Right { private readonly int _v; private Right(int v) { _v = v; } public string Show() => \"right \" + _v; }\n" +
                                               Members(source, destination, value) + Mapper(directive + "public partial Dst Map(Src s);", options), probe);

            Assert.True(Refusals(diagnostics) == refusal && (refusal.Length > 0 || given == "right 5"), source + ": '" + Refusals(diagnostics) + "', gives " + given);
        }

        /// <summary>An inline array keeps the refusal that names it.</summary>
        [Fact]
        public void An_inline_array_keeps_its_own_refusal()
        {
            var (diagnostics, given) = Compile(Types + "[InlineArray(4)] public struct Four { private int _e0; }\n" + Members("Body", "Four") + Mapper("public partial Dst Map(Src s);"), "new M().Map(new Src()).Item[0].ToString()");

            Assert.True(Refusals(diagnostics) == "DWARF121", "'" + Refusals(diagnostics) + "', gives " + given);
        }

        /// <summary>Refused by <paramref name="id" />, with nothing generated to run. A door may add what follows from the refusal (DWARF001, DWARF035).</summary>
        private static bool IsRefused(IEnumerable<Diagnostic> diagnostics, string given, string id)
        {
            return Refusals(diagnostics).Split(' ').Contains(id) && given.StartsWith("nothing: ", StringComparison.Ordinal);
        }

        private static string Refusals(IEnumerable<Diagnostic> diagnostics)
        {
            return string.Join(" ", diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error && d.Id.StartsWith("DWARF", StringComparison.Ordinal)).Select(d => d.Id).Distinct());
        }

        private static (IReadOnlyList<Diagnostic> Diagnostics, string Given) Run(string route, Func<string, string> change, string extra)
        {
            var (types, mapper, probe, _) = Routes[route];
            var at = mapper.IndexOf('{', StringComparison.Ordinal) + 1;
            return Compile(Types + change(types + mapper[..at] + " " + extra + mapper[at..]), change(probe));
        }

        private static (IReadOnlyList<Diagnostic> Diagnostics, string Given) Compile(string declarations, string probe)
        {
            var item = declarations.Contains("ReadOnlySpan<Coin>", StringComparison.Ordinal) || declarations.Contains("IAsyncEnumerable<Coin>", StringComparison.Ordinal) ? "Coin" : "Body";
            var helper = probe switch
            {
                "Update()" => "private static string Update() { var d = new Dst(); new M().Map(new Src(), d); return d.Item.Show(); }",
                "Span()" => "private static string Span() { var d = new Token[1]; new M().Map(new[] { new " + item + " { X = 5 } }, d); return d[0].Show(); }",
                "Stream()" => "private static string Stream() => First().GetAwaiter().GetResult(); " +
                              "private static async System.Threading.Tasks.Task<string> First() { await foreach (var t in new M().Map(One())) return t.Show(); return \"empty\"; } " +
                              "private static async IAsyncEnumerable<" + item + "> One() { await System.Threading.Tasks.Task.Yield(); yield return new " + item + " { X = 5 }; }",
                _ => ""
            };
            var source = declarations + "\npublic static class Probe\n{\n    public static string Run() => " + probe + ";\n    " + helper + "\n}\n";
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            if (assembly is null)
            {
                return (diagnostics, "nothing: " + string.Join(" ", errors.Select(e => e.Id + " " + e.GetMessage(CultureInfo.InvariantCulture)).Distinct()));
            }

            var run = assembly.GetType("Demo.Probe")?.GetMethod("Run");
            Assert.NotNull(run);
            try
            {
                return (diagnostics, (string)run.Invoke(null, null)!);
            }
            catch (TargetInvocationException thrown)
            {
                return (diagnostics, "throws " + thrown.InnerException?.GetType().Name + " " + thrown.InnerException?.Message);
            }
        }

        private static string Members(string source, string destination, string value = "new() { X = 5 }")
        {
            return "public class Src { public " + source + " Item { get; set; } = " + value + "; }\npublic class Dst { public " + destination + " Item { get; set; } = default!; }\n";
        }

        private static string Mapper(string methods, string options = "")
        {
            return "[DwarfMapper" + (options.Length == 0 ? "" : "(" + options + ")") + "] public partial class M { " + methods + " }";
        }
    }
}
