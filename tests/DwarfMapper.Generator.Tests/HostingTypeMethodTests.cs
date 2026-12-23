// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     A type that hosts its own maps (<c>[GenerateMap]</c> on a plain class) gets its mapper as a class of its own. Every
    ///     method the type has for those maps - a converter, a guard, a value, a factory, a hook - was called by its bare name, as
    ///     inside a <c>[DwarfMapper]</c> class, and that name means nothing in another class: <c>CS0103</c> in the generated file,
    ///     in every role (round 37, M-18). It is called through the type now, and one that cannot be is refused by name.
    /// </summary>
    public class HostingTypeMethodTests
    {
        private const string Masks = "string Mask(int i) => \"#\" + i;";

        /// <summary>What a method of the type can be to its map: the attribute on the type, the one on the member, the type's other members, the method, what to read, and what that gives.</summary>
        private static (string OnType, string OnMember, string Others, string Method, string Read, string Value) Role(string role)
        {
            return role switch
            {
                "named on the member" => ("", "[MapProperty(nameof(Src.Code), Use = \"Mask\")]", "", Masks, "d.Code", "#7"),
                "named for the pair" => ("[MapProperty<Src, Dst>(nameof(Src.Code), nameof(Dst.Code), Use = \"Mask\")]", "", "", Masks, "d.Code", "#7"),
                "named in a configuration" => ("", "", "internal static void Configure(MapConfig<Src, Dst> c) => c.Map(d => d.Code, s => s.Code, Mask);", Masks, "d.Code", "#7"),
                "found by its types" => ("", "", "", Masks, "d.Code", "#7"),
                "found for an element" => ("", "", "public List<string> Codes { get; set; } = new();", Masks, "d.Codes[0]", "#5"),
                "found for a dictionary value" => ("", "", "public Dictionary<string, string> Named { get; set; } = new();", Masks, "d.Named[\"a\"]", "#6"),
                "found for an argument" => ("", "", "public Dst(string depth) { Depth = depth; } public string Depth { get; }", Masks, "d.Depth", "#3"),
                "found for a nested object" => ("", "", "public InnerDto Inner { get; set; } = new();", Masks, "d.Inner.Depth", "#4"),
                "found for a whole pair" => ("[GenerateMap<Cell, string>]", "", "[MapIgnore] public string Code { get; set; } = \"\";", "string Mask(Cell c) => \"#\" + c.Number;", "new DstMapper().Map(new Cell { Number = 5 })", "#5"),
                "a guard on the member" => ("", "[MapProperty(nameof(Src.Text), When = \"Never\")]", "", "bool Never(Src s) => false;", "d.Code", "own"),
                "a guard for the pair" => ("[MapProperty<Src, Dst>(nameof(Src.Text), nameof(Dst.Code), When = \"Never\")]", "", "", "bool Never(Src s) => false;", "d.Code", "own"),
                "a guard in a configuration" => ("", "", "internal static void Configure(MapConfig<Src, Dst> c) => c.MapWhen(d => d.Code, s => s.Text, Never);", "bool Never(Src s) => false;", "d.Code", "own"),
                "a value" => ("[MapValue<Dst>(nameof(Dst.Code), Use = \"Fixed\")]", "", "", "string Fixed() => \"fixed\";", "d.Code", "fixed"),
                "a factory" => ("[MapConstructor<Src, Dst>(\"Make\")]", "", "[MapIgnore] public string Made { get; set; } = \"\";", "Dst Make(Src s) => new() { Made = \"made\" };", "d.Made", "made"),
                "a factory in a configuration" => ("", "", "internal static void Configure(MapConfig<Src, Dst> c) => c.Construct(Make); [MapIgnore] public string Made { get; set; } = \"\";", "Dst Make(Src s) => new() { Made = \"made\" };", "d.Made", "made"),
                "a hook before" => ("", "", "", "void Check(Src s) => s.Code = 9;", "d.Code", "9"),
                "a hook after" => ("", "", "", "void Fill(Src s, Dst d) => d.Code += \"!\";", "d.Code", "7!"),
                "a provided map" => ("", "", "[MapIgnore] public string Code { get; set; } = \"\";", "string Mask(Inner i) => \"#\" + i.Depth;", "DwarfMapperRegistry.Map(new Inner(), typeof(string)) as string", "#4"),
                _ => throw new ArgumentOutOfRangeException(nameof(role), role, null),
            };
        }

        private static readonly string[] Roles =
        [
            "named on the member", "named for the pair", "named in a configuration", "found by its types", "found for an element", "found for a dictionary value",
            "found for an argument", "found for a nested object", "found for a whole pair", "a guard on the member", "a guard for the pair", "a guard in a configuration",
            "a value", "a factory", "a factory in a configuration", "a hook before", "a hook after", "a provided map",
        ];

        private static string Source(string role, string modifiers)
        {
            var (onType, onMember, others, method, read, _) = Role(role);
            var marker = role switch { "a hook before" => "[BeforeMap] ", "a hook after" => "[AfterMap] ", "a provided map" => "[ProvidesMap] ", _ => "" };
            var code = others.Contains(" Code ", StringComparison.Ordinal) ? "" : onMember + " public string Code { get; set; } = \"own\";";
            return Host(onType, $"{code} {others} {marker}{modifiers} {method}", read);
        }

        private static string Host(string onType, string members, string read, string declaration = "class Dst")
        {
            return $$"""
                #nullable enable
                using System.Collections.Generic; using DwarfMapper;
                namespace Demo;
                public class Inner { public int Depth { get; set; } = 4; }
                public class InnerDto { public string Depth { get; set; } = ""; }
                public struct Cell { public int Number { get; set; } }
                public class Src
                {
                    public int Code { get; set; } = 7; public int Depth { get; set; } = 3; public string Text { get; set; } = "text"; public string? Maybe { get; set; }
                    public List<int> Codes { get; set; } = new() { 5 }; public Dictionary<string, int> Named { get; set; } = new() { ["a"] = 6 }; public Inner Inner { get; set; } = new();
                }
                [GenerateMap<Src, Dst>] {{onType}}
                public {{declaration}}
                {
                    {{members}}
                }
                public static class Probe { public static string Run() { var d = new DstMapper().Map(new Src()); return {{read}} ?? "null"; } }
                """;
        }

        private static object? Run(string source)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Concat(errors));
            return assembly?.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null);
        }

        private static string[] Refusals(string source)
        {
            var (diagnostics, _, _, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.DoesNotContain(errors, GeneratorTestHarness.IsInGeneratedCode);
            Assert.All(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error), d => Assert.Contains(d.Id, new[] { "DWARF122", "DWARF078" }));
            return diagnostics.Where(d => d.Id == "DWARF122").Select(d => source[d.Location.SourceSpan.Start..d.Location.SourceSpan.End] + ": " + d.GetMessage(CultureInfo.InvariantCulture)).ToArray();
        }

        public static TheoryData<string, string> Reached()
        {
            var rows = new TheoryData<string, string>();
            foreach (var role in Roles)
            foreach (var modifiers in new[] { "public static", "internal static", "protected internal static" })
                if (role != "a provided map" || modifiers == "public static")
                {
                    rows.Add(role, modifiers);
                }

            return rows;
        }

        public static TheoryData<string, string, string> OutOfReach()
        {
            var rows = new TheoryData<string, string, string>();
            foreach (var role in Roles)
            foreach (var (modifiers, why) in new[] { ("public", "an instance method"), ("private static", "not accessible to it"), ("protected static", "not accessible to it"), ("private protected static", "not accessible to it"), ("private", "an instance method") })
                if (role != "a provided map" || modifiers == "public")
                {
                    rows.Add(role, modifiers, why);
                }

            return rows;
        }

        [Theory]
        [MemberData(nameof(Reached))]
        public void A_static_method_of_the_type_takes_part_in_its_maps(string role, string modifiers)
        {
            Assert.Equal(Role(role).Value, Run(Source(role, modifiers)));
        }

        /// <summary>
        ///     Passing such a method over would convert the value by another rule while its author takes it for converted by theirs.
        /// </summary>
        [Theory]
        [MemberData(nameof(OutOfReach))]
        public void A_method_the_generated_mapper_cannot_call_is_refused(string role, string modifiers, string why)
        {
            var name = Role(role).Method.Split('(')[0].Split(' ')[^1];

            var refusal = Assert.Single(Refusals(Source(role, modifiers)));

            Assert.StartsWith(name + ": ", refusal, StringComparison.Ordinal);
            Assert.Contains($"'DstMapper', is another class: it cannot call '{name}', which is {why}.", refusal, StringComparison.Ordinal);
        }

        [Fact]
        public void A_method_that_several_maps_need_is_refused_once()
        {
            const string members = """
                public Dst(string text) { Code = text; } public string Code { get; set; } public string Depth { get; set; } = ""; public InnerDto Inner { get; set; } = new();
                public List<string> Codes { get; set; } = new(); public Dictionary<string, string> Named { get; set; } = new(); [BeforeMap] private static void Check(Src s) { }
                """;
            var refusals = Refusals(Host("[GenerateMap<Inner, InnerDto>]", $"{members} private static {Masks}", "d.Code"));

            Assert.Equal(new[] { "Check", "Mask" }, refusals.Select(r => r.Split(':')[0]).Order(StringComparer.Ordinal));
        }

        /// <summary>A type has methods for other things than its maps. What no map needs is nobody's concern.</summary>
        [Fact]
        public void A_method_no_map_needs_is_left_alone()
        {
            const string members = """
                public int Code { get; set; } private static string Label(System.Guid id) => id.ToString(); public string Describe(System.DateTime at) => Label(default) + at;
                public bool Equals(Dst? other) => other is not null; public override string ToString() => Describe(default); [BeforeMap] private void Weigh(Cell c) { }
                """;
            Assert.Equal("7", Run(Host("", members, "d.Code.ToString()", "class Dst : System.IEquatable<Dst>")));
        }

        /// <summary>
        ///     The generated class has a <c>Map</c> for every pair, and what every class has, and either would hide a method of
        ///     that name. A method named for one member converts that one alone, here as on a mapper.
        /// </summary>
        [Theory]
        [InlineData("[MapProperty(nameof(Src.Code), Use = \"Map\")]", "Map", "#7 5")]
        [InlineData("", "Map", "#7 #5")]
        [InlineData("[MapProperty(nameof(Src.Code), Use = \"class\")]", "@class", "#7 5")]
        [InlineData("", "@class", "#7 #5")]
        [InlineData("", "ToString", "#7 #5")]
        [InlineData("", "Equals", "#7 #5")]
        public void A_method_is_reached_whatever_its_name(string onMember, string name, string expected)
        {
            Assert.Equal(expected, Run(Host("",
                $"{onMember} public string Code {{ get; set; }} = \"\"; public List<string> Codes {{ get; set; }} = new(); public static string {name}(int i) => \"#\" + i;",
                "d.Code + \" \" + d.Codes[0]")));
        }

        [Fact]
        public void Of_overloads_the_one_that_takes_the_value_is_called()
        {
            const string members = """
                public string Code { get; set; } = ""; public string Inner { get; set; } = ""; public string Made { get; set; } = "";
                private string Show(int i, int width) => ""; public static string Show(int i) => "int " + i; private static string Show(System.Guid id) => "" + id; public static string Show(Inner i) => "inner " + i.Depth;
                private string Fixed(System.Guid id) => Show(1, 2) + Show(id); public static string Fixed() => "fixed";
                """;
            Assert.Equal("int 7 inner 4 fixed", Run(Host("[MapValue<Dst>(nameof(Dst.Made), Use = \"Fixed\")]", members, "d.Code + \" \" + d.Inner + \" \" + d.Made")));
        }

        [Theory]
        [InlineData("static class Maps", "this int i")]
        [InlineData("sealed class Maps", "int i")]
        public void A_type_that_hosts_the_map_of_two_others_lends_it_its_methods(string declaration, string parameter)
        {
            var source = Host("", $"public static string Mask({parameter}) => \"#\" + i;", "d.Code", declaration)
                .Replace("DstMapper()", "MapsMapper()", StringComparison.Ordinal) + " public class Dst { public string Code { get; set; } = \"\"; }";

            Assert.Equal("#7", Run(source));
        }

        [Fact]
        public void A_type_inside_another_is_called_by_its_whole_name()
        {
            var source = Host("", $"public string Code {{ get; set; }} = \"\"; internal static {Masks}", "d.Code")
                .Replace("[GenerateMap<Src, Dst>]", "public class Outer { [GenerateMap<Src, Dst>]", StringComparison.Ordinal)
                .Replace("public static class Probe", "} public static class Probe", StringComparison.Ordinal);

            Assert.Equal("#7", Run(source));
        }

        [Theory]
        [InlineData("public class Outer { ", "private static class Maps", " }")]
        [InlineData("", "file static class Maps", "")]
        [InlineData("file static class Outer { ", "static class Maps", " }")]
        public void A_type_the_generated_file_cannot_name_lends_it_no_method(string before, string declaration, string after)
        {
            var source = Host("", $"public static {Masks}", "d.Code", declaration)
                .Replace("[GenerateMap<Src, Dst>]", before + "[GenerateMap<Src, Dst>]", StringComparison.Ordinal)
                .Replace("public file", "file", StringComparison.Ordinal)
                .Replace("public private", "private", StringComparison.Ordinal)
                .Replace("DstMapper()", "MapsMapper()", StringComparison.Ordinal)
                .Replace("public static class Probe", after + " public class Dst { public string Code { get; set; } = \"\"; } public static class Probe", StringComparison.Ordinal);

            Assert.Contains("'MapsMapper', is another class: it cannot call 'Mask', which is not accessible to it.", Assert.Single(Refusals(source)), StringComparison.Ordinal);
        }

        /// <summary>
        ///     The mapper's <c>Map</c> of a pair and the type's own of the same signature are two methods, in two classes. One of
        ///     another name converts the pair as well as this one does, and is refused as ambiguous beside the pair: so is this
        ///     one, which was passed over for the generated map without a word.
        /// </summary>
        [Theory]
        [InlineData("Map")]
        [InlineData("Convert")]
        public void Its_own_map_of_a_pair_is_no_other_than_one_of_another_name(string name)
        {
            var own = $"public static InnerDto {name}(Inner i) => new() {{ Depth = \"own\" }};";
            var ambiguous = Host("[GenerateMap<Inner, InnerDto>]", $"public InnerDto Inner {{ get; set; }} = new(); {own}", "d.Inner.Depth");
            var named = ambiguous.Replace("public InnerDto Inner {", $"[MapProperty(nameof(Src.Inner), Use = \"{name}\")] public InnerDto Inner {{", StringComparison.Ordinal);
            var alone = ambiguous.Replace("[GenerateMap<Inner, InnerDto>]", "", StringComparison.Ordinal);

            Assert.Contains(GeneratorTestHarness.Run(ambiguous, NullableContextOptions.Enable).Diagnostics, d => d.Id == "DWARF013");
            Assert.Equal("own", Run(named));
            Assert.Equal("own", Run(alone));
        }

        [Theory]
        [InlineData("Map")]
        [InlineData("Convert")]
        public void A_value_pair_goes_to_its_method_and_not_back_to_itself(string name)
        {
            Assert.Equal("#5", Run(Host("[GenerateMap<Cell, string>]", $"public int Code {{ get; set; }} public static string {name}(Cell c) => \"#\" + c.Number;", "new DstMapper().Map(new Cell { Number = 5 })")));
        }

        /// <summary>A factory that maps by calling the pair's own map would lead back to itself (DWARF059). This one only bears its name.</summary>
        [Fact]
        public void A_factory_called_as_the_generated_map_is_a_factory()
        {
            Assert.Equal("made 7", Run(Host("[MapConstructor<Src, Dst>(\"Map\")]", "public int Code { get; set; } [MapIgnore] public string Made { get; set; } = \"\"; public static Dst Map(Src s) => new() { Made = \"made\" };", "d.Made + \" \" + d.Code")));
        }

        /// <summary>A member of such a pair asks for the factory too. The map the mapper has for the pair would run its hooks a second time.</summary>
        [Fact]
        public void A_member_built_by_a_factory_called_as_its_map_is_mapped_once()
        {
            const string members = "public InnerDto Inner { get; set; } = new(); public static InnerDto Map(Inner i) => new(); public static int Hooks; [AfterMap] internal static void Count(Inner i, InnerDto d) => Hooks++;";
            Assert.Equal("4 1", Run(Host("[GenerateMap<Inner, InnerDto>] [MapConstructor<Inner, InnerDto>(\"Map\")]", members, "d.Inner.Depth + \" \" + Dst.Hooks")));
        }

        /// <summary>
        ///     What is named, as a factory or for one member, is the type's own method. The mapper's map of the pair may bear the
        ///     same name, and was held back with it: the other members of the pair got a map that knew nothing of what is written
        ///     on the type's members (round 37, M-40).
        /// </summary>
        [Theory]
        [InlineData("[MapConstructor<Node, NodeDto>(\"Make\")]", "", "Make")]
        [InlineData("[MapConstructor<Node, NodeDto>(\"Map\")]", "", "Map")]
        [InlineData("", "[MapProperty(\"First\", Use = \"Make\")]", "Make")]
        [InlineData("", "[MapProperty(\"First\", Use = \"Map\")]", "Map")]
        public void The_mappers_map_of_a_pair_is_not_held_back_with_a_method_of_its_name(string onType, string onFirst, string name)
        {
            var source = $$"""
                #nullable enable
                using System.Collections.Generic; using DwarfMapper;
                namespace Demo;
                public class Node { public int Left { get; set; } = 5; public int Id { get; set; } = 1; public int Was { get; set; } = 6; public Node? First { get; set; } public Node? Next { get; set; } public List<Node> Kids { get; set; } = new(); }
                [GenerateMap<Node, NodeDto>] {{onType}}
                public class NodeDto
                {
                    [MapIgnore] public int Left { get; set; } [MapProperty("Was")] public int Id { get; set; }
                    {{onFirst}} public NodeDto? First { get; set; } public NodeDto? Next { get; set; } public List<NodeDto> Kids { get; set; } = new();
                    public static NodeDto {{name}}(Node n) => new();
                }
                public static class Probe
                {
                    public static string Run()
                    {
                        var d = new NodeDtoMapper().Map(new Node { Next = new Node(), Kids = { new Node() } });
                        return $"{d.Left} {d.Id}, next {d.Next?.Left} {d.Next?.Id}, kid {d.Kids[0].Left} {d.Kids[0].Id}";
                    }
                }
                """;
            Assert.Equal("0 6, next 0 6, kid 0 6", Run(source));
        }

        /// <summary>
        ///     The type declares its maps with an attribute. A partial method of it was taken for a map to implement, and
        ///     written into the mapper (<c>CS0759</c>) or refused as a map of a wrong shape.
        /// </summary>
        [Theory]
        [InlineData("public static partial string Mask(int i); public static partial string Mask(int i) => \"#\" + i;")]
        [InlineData("public static string Mask(int i) => \"#\" + i; partial void Changed(int code);")]
        [InlineData("public static string Mask(int i) => \"#\" + i; partial void Merge(Src s, Dst d);")]
        public void A_partial_method_of_the_type_is_no_map_of_it(string methods)
        {
            Assert.Equal("#7", Run(Host("", $"public string Code {{ get; set; }} = \"\"; {methods}", "d.Code", "partial class Dst")));
        }

        /// <summary>Four methods called <c>Map</c>: a converter of its own, a hook of its own, and the mapper's two.</summary>
        [Fact]
        public void Its_methods_are_told_from_the_generated_ones_of_the_same_name()
        {
            const string members = """
                public string Code { get; set; } = ""; public List<string> Codes { get; set; } = new(); public InnerDto Inner { get; set; } = new();
                public static string Mask(int i) => "#" + i; public static InnerDto Map(Inner i) => new() { Depth = "own" }; [AfterMap] internal static void Map(Src s, Dst d) => d.Code += "!";
                """;
            Assert.Equal("#7! #5 own", Run(Host("[GenerateMap<Cell, Cell>]", members, "d.Code + \" \" + d.Codes[0] + \" \" + d.Inner.Depth")));
        }

        /// <summary>A message speaks of the method, not of how the generated code calls it.</summary>
        [Theory]
        [InlineData("string?", "Clean", "string? Clean(string? s)", "goes through 'Clean', which decides what a null becomes")]
        [InlineData("string", "Clean", "string Clean(string s)", "goes through 'Clean', whose parameter is what refuses the null - the DWARF070 that remains is about that parameter: declare it nullable if 'Clean' can take a null")]
        [InlineData("string", "class", "string @class(string s)", "goes through 'class', whose parameter is what refuses the null - the DWARF070 that remains is about that parameter: declare it nullable if 'class' can take a null")]
        public void A_message_names_the_method_alone(string type, string name, string method, string expected)
        {
            var source = Host("", $"[MapProperty(nameof(Src.Maybe), Use = \"{name}\", AllowNull = true)] public {type} Text {{ get; set; }} = \"\"; public static {method} => s;", "d.Text");

            var stale = Assert.Single(GeneratorTestHarness.Run(source, NullableContextOptions.Enable).Diagnostics, d => d.Id == "DWARF116");
            Assert.Contains(expected, stale.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        /// <summary>Where a message names the class as well, it is the class the method is in.</summary>
        [Fact]
        public void A_provided_map_is_named_by_the_type_it_is_in()
        {
            var source = Host("", "public int Code { get; set; } [ProvidesMap] public static Dst Make(Src s) => new();", "d.Code.ToString()");

            Assert.Single(GeneratorTestHarness.Run(source, NullableContextOptions.Enable).Diagnostics.Select(d => d.GetMessage(CultureInfo.InvariantCulture)),
                m => m.StartsWith("DWARF111: [ProvidesMap] method 'Demo.Dst.Make' provides 'Demo.Src' -> 'Demo.Dst', which the generated map 'Demo.DstMapper.Map' already registers", StringComparison.Ordinal));
        }

        /// <summary>What a method says about null counts for the call as it does on a mapper.</summary>
        [Theory]
        [InlineData("string Clean(string s) => \"<\" + s + \">\"", "string", "DWARF070")]
        [InlineData("string Clean(string? s) => \"<\" + s + \">\"", "string", "")]
        [InlineData("string? Clean(string? s) => s", "string", "DWARF107")]
        [InlineData("string? Clean(string? s) => s", "string?", "")]
        public void A_nullable_value_goes_through_the_method_as_on_a_mapper(string method, string type, string expected)
        {
            var members = $"[MapProperty(nameof(Src.Maybe), Use = \"Clean\")] public {type} Text {{ get; set; }} = \"\"; public static {method};";
            var source = Host("", members, "d.Text");

            Assert.Equal(expected, string.Join(" ", GeneratorTestHarness.Run(source, NullableContextOptions.Enable).Diagnostics.Select(d => d.Id)));
            Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(source, includeRegistry: true));
        }
    }
}
