// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     <c>[MapShare]</c>, <c>[Reinterpret]</c> and <c>[MapDenseEnumKeys]</c> say how a member is copied. Each is followed
    ///     whoever sets the member and wherever its value comes from, or refused. The first two were dropped for a member a
    ///     constructor sets, a flattened one and one a mapping parameter fills, and a <c>[Reinterpret]</c> beside any
    ///     <c>[MapProperty]</c> (round 37).
    /// </summary>
    public class ConstructorSetMemberCopyTests
    {
        private static string Target(string shape, string type, string member)
        {
            var parameter = char.ToLowerInvariant(member[0]) + member[1..];
            return shape switch
            {
                "properties" => $"public class Dst {{ public int Id {{ get; set; }} public {type} {member} {{ get; set; }} = default!; }}",
                "init" => $"public class Dst {{ public int Id {{ get; set; }} public {type} {member} {{ get; init; }} = default!; }}",
                "positional" => $"public record Dst(int Id, {type} {member});",
                "optional" => $"public record Dst(int Id, {type}? {member} = null);",
                "get-only" => $"public class Dst {{ public Dst(int id, {type} {parameter}) {{ Id = id; {member} = {parameter}; }} public int Id {{ get; }} public {type} {member} {{ get; }} }}",
                "settable" => $"public class Dst {{ public Dst(int id, {type} {parameter}) {{ Id = id; {member} = {parameter}; }} public int Id {{ get; set; }} public {type} {member} {{ get; set; }} }}",
                "required" => $"public class Dst {{ public Dst(int id, {type} {parameter}) {{ Id = id; {member} = {parameter}; }} public int Id {{ get; }} public required {type} {member} {{ get; set; }} }}",
                "required, set by it" => $"public class Dst {{ [System.Diagnostics.CodeAnalysis.SetsRequiredMembers] public Dst(int id, {type} {parameter}) {{ Id = id; {member} = {parameter}; }} public int Id {{ get; }} public required {type} {member} {{ get; set; }} }}",
                "set by nobody" => $"public class Dst {{ public int Id {{ get; set; }} public {type} {member} {{ get; }} = default!; }}",
                _ => throw new ArgumentOutOfRangeException(nameof(shape), shape, null)
            };
        }

        private static string Source(string target, string directives, string read)
        {
            return $$"""
                #nullable enable
                using System.Collections.Generic;
                using System.Collections.Immutable;
                using DwarfMapper;
                namespace Demo;
                public enum Kind { A, B }
                [System.Runtime.CompilerServices.InlineArray(2)] public struct Slots { private int _e0; }
                public class Leaf { public int V { get; set; } }
                public class Inner { public int[] Items { get; set; } = new[] { 5, 6 }; public int[] Bytes { get; set; } = new[] { 7, -8 }; public IReadOnlyList<string> Words { get; set; } = new List<string> { "w" }; public ImmutableList<string> Frozen { get; set; } = ImmutableList.Create("f"); public Dictionary<Kind, int> Counts { get; set; } = new() { [Kind.B] = 5 }; public Leaf Leaf { get; set; } = new(); }
                public class Src { public int Id { get; set; } = 1; public int[] Items { get; set; } = new[] { 1, -2 }; public int[] Others { get; set; } = new[] { 3, 4 }; public Inner Deep { get; set; } = new(); public IReadOnlyList<string> Names { get; set; } = new List<string> { "a" }; }
                {{target}}
                [DwarfMapper]
                public partial class M { {{directives}} public partial Dst Map(Src s); private static bool Always(Src s) => true; private static uint[] Made() => new uint[] { 9 }; private static IReadOnlyList<string> Said() => new List<string> { "b" }; private static uint[] Turn(int[] v) => new uint[] { 8 }; }
                public static class Probe { private static int Second(Slots v) => v[1]; public static string Run() { var s = new Src(); var d = new M().Map(s); return ({{read}}).ToString(); } }
                """;
        }

        private static string Shared(string shape, string directives)
        {
            return Source(Target(shape, "IReadOnlyList<string>", "Names"), directives, "ReferenceEquals(s.Names, d.Names)");
        }

        private static string Reinterpreted(string shape, string directives, string read = "d.Items[1]")
        {
            return Source(Target(shape, "uint[]", "Items"), directives, read);
        }

        /// <summary>The member of <c>Inner</c> with that name, on its way to one of <c>Dst</c>.</summary>
        private static string Taken(string way, string directive, string member, string? type = null)
        {
            var (from, to, read) = member switch
            {
                "Bytes" => ("int[]", "uint[]", "d.Bytes[1]"),
                "Words" => ("IReadOnlyList<string>", "IReadOnlyList<string>", "ReferenceEquals(s.Deep.Words, d.Words)"),
                "Frozen" => ("ImmutableList<string>", "ImmutableList<string>", "d.Frozen[0]"),
                "Counts" => ("Dictionary<Kind, int>", "Slots", "Second(d.Counts)"),
                "Leaf" => ("Leaf", "Leaf", "ReferenceEquals(s.Deep.Leaf, d.Leaf)"),
                _ => throw new ArgumentOutOfRangeException(nameof(member), member, null)
            };
            if (directive.Length > 0)
            {
                directive = $"[{directive}(nameof(Dst.{member}))]";
            }

            var target = Target("properties", type ?? to, member);
            return way switch
            {
                "flattened" => Source(target, "[Flatten(nameof(Src.Deep))] " + directive, read),
                "path" => Source(target, $"[MapProperty(\"Deep.{member}\", nameof(Dst.{member}))] " + directive, read),
                "argument" => Source(Target("positional", type ?? to, member), $"[MapProperty(\"Deep.{member}\", nameof(Dst.{member}))] " + directive, read),
                "parameter" => Source(target, directive, read)
                    .Replace("Dst Map(Src s)", $"Dst Map(Src s, {from} {char.ToLowerInvariant(member[0]) + member[1..]})", StringComparison.Ordinal)
                    .Replace(".Map(s)", $".Map(s, s.Deep.{member})", StringComparison.Ordinal),
                _ => throw new ArgumentOutOfRangeException(nameof(way), way, null)
            };
        }

        /// <summary>The same map, reached as the member of another one as well, whose private map of the pair is a second place to report at.</summary>
        private static string Nested(string source, string directives = "")
        {
            return source
                .Replace("[DwarfMapper]", "public class Holder { public Src A { get; set; } = new(); } public class HolderDto { public Dst A { get; set; } = null!; } " + directives + "[DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]", StringComparison.Ordinal)
                .Replace("private static bool Always", "public partial HolderDto MapHolder(Holder h); private static bool Always", StringComparison.Ordinal);
        }

        private static string[] Errors(string source, params string[] ids)
        {
            var errors = GeneratorTestHarness.Run(source).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            Assert.All(errors, d => Assert.Contains(d.Id, ids, StringComparer.Ordinal));
            return errors.Select(d => d.GetMessage(CultureInfo.InvariantCulture)).ToArray();
        }

        private static string OnlyReport(string source, string id)
        {
            return Assert.Single(Errors(source, id));
        }

        private static string Run(string source)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.True(assembly is not null, string.Join("\n", diagnostics.Concat(errors).Select(d => d.ToString())));
            return (string?)assembly.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null) ?? "<nothing>";
        }

        /// <summary>C# wants a <c>required</c> member in the initializer as well as in the constructor's call, so both share it.</summary>
        [Theory]
        [InlineData("properties", "")]
        [InlineData("init", "")]
        [InlineData("positional", "")]
        [InlineData("get-only", "")]
        [InlineData("settable", "")]
        [InlineData("optional", "")]
        [InlineData("required", "")]
        [InlineData("required, set by it", "")]
        [InlineData("properties", "[MapProperty(nameof(Src.Names), nameof(Dst.Names))]")]
        [InlineData("positional", "[MapProperty(nameof(Src.Names), nameof(Dst.Names))]")]
        [InlineData("get-only", "[MapProperty(nameof(Src.Names), nameof(Dst.Names))]")]
        public void A_share_is_followed_whoever_sets_the_member(string shape, string rename)
        {
            var source = Shared(shape, "[MapShare(nameof(Dst.Names))] " + rename);
            Assert.Equal("True", Run(source));
            Assert.DoesNotContain("__DwarfMapColl_", GeneratorTestHarness.Run(source).GeneratedSource, StringComparison.Ordinal);
            Assert.Equal("False", Run(Shared(shape, rename)));
        }

        /// <summary>The copy it takes the place of answers a null with an empty collection.</summary>
        [Theory]
        [InlineData("properties")]
        [InlineData("positional")]
        [InlineData("optional")]
        [InlineData("required")]
        public void A_shared_null_is_an_empty_collection_whoever_sets_the_member(string shape)
        {
            Assert.Equal("0", Run(Source(Target(shape, "IReadOnlyList<string>", "Names"), "[MapShare(nameof(Dst.Names))]", "d.Names!.Count")
                .Replace("var s = new Src();", "var s = new Src { Names = null! };", StringComparison.Ordinal)));
        }

        /// <summary>The parameter is left to its default, so nothing of the source is there to share or to copy.</summary>
        [Fact]
        public void A_copy_directive_for_a_member_left_to_its_default_is_refused()
        {
            const string why = "'Absent' is left to the default of the constructor's parameter 'Absent', because no source member matches it";
            Assert.Contains("[MapShare] member " + why,
                OnlyReport(Source(Target("optional", "IReadOnlyList<string>", "Absent"), "[MapShare(nameof(Dst.Absent))] [MapShare(nameof(Dst.Absent))]", "d.Id"), "DWARF104"), StringComparison.Ordinal);
            Assert.Contains("[Reinterpret] member " + why,
                OnlyReport(Source(Target("optional", "uint[]", "Absent"), "[Reinterpret(nameof(Dst.Absent))] [Reinterpret(nameof(Dst.Absent))]", "d.Id"), "DWARF022"), StringComparison.Ordinal);
            Assert.Contains("[MapDenseEnumKeys] member " + why,
                OnlyReport(Source(Target("optional", "Slots", "Absent"), "[MapDenseEnumKeys(nameof(Dst.Absent))]", "d.Id"), "DWARF105"), StringComparison.Ordinal);
        }

        /// <summary>A directive gives the member's name. One that gives the parameter's is refused for that, and for nothing else.</summary>
        [Theory]
        [InlineData("MapShare", "DWARF104", "IReadOnlyList<string>", "Names", "names")]
        [InlineData("MapShare", "DWARF104", "IReadOnlyList<string>", "Absent", "absent")]
        [InlineData("Reinterpret", "DWARF022", "uint[]", "Items", "items")]
        [InlineData("Reinterpret", "DWARF022", "uint[]", "Absent", "absent")]
        [InlineData("MapDenseEnumKeys", "DWARF105", "Slots", "Absent", "absent")]
        public void A_copy_directive_that_names_the_parameter_is_refused(string directive, string id, string type, string member, string parameter)
        {
            ArgumentNullException.ThrowIfNull(member);
            var target = Target("get-only", type, member).Replace(type + " " + parameter + ")", type + "? " + parameter + " = null)", StringComparison.Ordinal)
                                                         .Replace(member + " = " + parameter + ";", member + " = " + parameter + "!;", StringComparison.Ordinal);
            Assert.Contains("[" + directive + "] member '" + parameter + "' does not name a ", OnlyReport(Source(target, "[" + directive + "(\"" + parameter + "\")]", "d.Id"), id), StringComparison.Ordinal);
        }

        /// <summary>Nothing copies an object that is one type on both sides, so its share is in force whoever sets the member.</summary>
        [Theory]
        [InlineData("properties")]
        [InlineData("positional")]
        [InlineData("settable")]
        [InlineData("required")]
        public void A_share_of_a_member_that_is_handed_on_as_it_is_is_no_error(string shape)
        {
            Assert.Equal("True", Run(Source(Target(shape, "Inner", "Deep"), "[MapShare(nameof(Dst.Deep))]", "ReferenceEquals(s.Deep, d.Deep)")));
        }

        /// <summary>One block copy is what such an array gets anyway.</summary>
        [Theory]
        [InlineData("properties")]
        [InlineData("positional")]
        [InlineData("required")]
        public void A_reinterpretation_of_an_array_that_is_copied_whole_is_no_error(string shape)
        {
            Assert.Equal("-2", Run(Source(Target(shape, "int[]", "Items"), "[Reinterpret(nameof(Dst.Items))]", "d.Items[1]")));
        }

        /// <summary>-2 has no value as a <c>uint</c>, so only its bytes can arrive: a checked conversion of each element throws.</summary>
        [Theory]
        [InlineData("properties", "", "4294967294")]
        [InlineData("init", "", "4294967294")]
        [InlineData("positional", "", "4294967294")]
        [InlineData("get-only", "", "4294967294")]
        [InlineData("settable", "", "4294967294")]
        [InlineData("optional", "", "4294967294")]
        [InlineData("required", "", "4294967294")]
        [InlineData("required, set by it", "", "4294967294")]
        [InlineData("properties", "[MapProperty(nameof(Src.Items), nameof(Dst.Items))]", "4294967294")]
        [InlineData("init", "[MapProperty(nameof(Src.Items), nameof(Dst.Items))]", "4294967294")]
        [InlineData("positional", "[MapProperty(nameof(Src.Items), nameof(Dst.Items))]", "4294967294")]
        [InlineData("get-only", "[MapProperty(nameof(Src.Items), nameof(Dst.Items))]", "4294967294")]
        [InlineData("properties", "[MapProperty(nameof(Src.Others), nameof(Dst.Items))]", "4")]
        public void A_reinterpretation_is_followed_whoever_sets_the_member(string shape, string rename, string expected)
        {
            var source = Reinterpreted(shape, "[Reinterpret(nameof(Dst.Items))] " + rename);
            Assert.Equal(expected, Run(source));
            Assert.Contains("MemoryMarshal", GeneratorTestHarness.Run(source).GeneratedSource, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("")]
        [InlineData("[MapProperty(nameof(Src.Items), nameof(Dst.Items))]")]
        public void An_update_reinterprets_as_a_create_does(string rename)
        {
            Assert.Equal("4294967294", Run(Reinterpreted("properties", "[Reinterpret(nameof(Dst.Items))] " + rename)
                .Replace("partial Dst Map(Src s)", "partial void Map(Src s, Dst d)", StringComparison.Ordinal)
                .Replace("var d = new M().Map(s);", "var d = new Dst(); new M().Map(s, d);", StringComparison.Ordinal)));
        }

        /// <summary>A flattened member, a dotted path and a mapping parameter are three ways to one value, and an argument takes a path too.</summary>
        [Theory]
        [InlineData("flattened")]
        [InlineData("path")]
        [InlineData("parameter")]
        [InlineData("argument")]
        public void A_copy_directive_is_followed_wherever_the_value_comes_from(string way)
        {
            Assert.Equal("4294967288", Run(Taken(way, "Reinterpret", "Bytes")));
            Assert.Equal("True", Run(Taken(way, "MapShare", "Words")));
            Assert.Equal("5", Run(Taken(way, "MapDenseEnumKeys", "Counts")));
        }

        /// <summary>A get-only member has no setter for the map; the constructor that sets it takes the filled array.</summary>
        [Theory]
        [InlineData("properties")]
        [InlineData("positional")]
        [InlineData("get-only")]
        [InlineData("settable")]
        [InlineData("optional")]
        [InlineData("required")]
        [InlineData("required, set by it")]
        public void A_dense_fill_is_followed_whoever_sets_the_member(string shape)
        {
            var source = Source(Target(shape, "Slots", "Counts"), "[MapProperty(\"Deep.Counts\", nameof(Dst.Counts))] [MapDenseEnumKeys(nameof(Dst.Counts))]", shape == "optional" ? "Second(d.Counts!.Value)" : "Second(d.Counts)");
            if (shape == "optional")
            {
                // `Slots?` declares no slots. The refusal is about that type, and it is the only one.
                Assert.Contains("[MapDenseEnumKeys] member 'Counts'", OnlyReport(source, "DWARF105"), StringComparison.Ordinal);
                return;
            }

            Assert.Equal("5", Run(source));
        }

        /// <summary>What nobody can write is shared unasked, with no helper to copy it, and what somebody might is copied.</summary>
        [Theory]
        [InlineData("flattened")]
        [InlineData("path")]
        [InlineData("parameter")]
        [InlineData("argument")]
        public void An_immutable_member_is_shared_wherever_the_value_comes_from(string way)
        {
            Assert.Equal("f", Run(Taken(way, "", "Frozen")));
            Assert.Contains("rozen ?? global::System.Collections.Immutable.ImmutableList<string>.Empty", GeneratorTestHarness.Run(Taken(way, "", "Frozen")).GeneratedSource, StringComparison.Ordinal);
            Assert.Equal("False", Run(Taken(way, "", "Words")));
            Assert.Equal("True", Run(Taken(way, "MapShare", "Leaf")));
        }

        /// <summary>And an argument that is found by its name, where no directive says a word about the member.</summary>
        [Theory]
        [InlineData("positional")]
        [InlineData("get-only")]
        [InlineData("required")]
        public void An_immutable_argument_found_by_its_name_is_shared_too(string shape)
        {
            var source = Source(Target(shape, "ImmutableList<string>", "Frozen"), "", "d.Frozen[0]")
                .Replace("public Inner Deep { get; set; } = new();", "public Inner Deep { get; set; } = new(); public ImmutableList<string> Frozen { get; set; } = ImmutableList.Create(\"f\");", StringComparison.Ordinal);
            var generated = GeneratorTestHarness.Run(source).GeneratedSource;

            Assert.Equal("f", Run(source));
            Assert.Contains("rozen: s.Frozen ?? global::System.Collections.Immutable.ImmutableList<string>.Empty", generated, StringComparison.Ordinal);
            Assert.DoesNotContain("__DwarfMapColl_", generated, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("flattened")]
        [InlineData("path")]
        [InlineData("parameter")]
        [InlineData("argument")]
        public void A_copy_directive_that_cannot_be_followed_is_refused_wherever_the_value_comes_from(string way)
        {
            Assert.Contains("must map an array to an array of an unmanaged (blittable) element type", OnlyReport(Taken(way, "Reinterpret", "Bytes", "bool[]"), "DWARF022"), StringComparison.Ordinal);
            Assert.Contains("a reference can only be shared when the two sides are the same type", OnlyReport(Taken(way, "MapShare", "Words", "List<string>"), "DWARF104"), StringComparison.Ordinal);
            Assert.Contains("[MapDenseEnumKeys] member 'Counts'", OnlyReport(Taken(way, "MapDenseEnumKeys", "Counts", "int[]"), "DWARF105"), StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("properties", "Use = nameof(Turn)", "Use=")]
        [InlineData("properties", "When = nameof(Always)", "When=")]
        [InlineData("positional", "Use = nameof(Turn)", "Use=")]
        [InlineData("required", "Use = nameof(Turn)", "Use=")]
        public void A_reinterpretation_beside_a_modifier_is_refused(string shape, string modifier, string named)
        {
            var text = OnlyReport(Reinterpreted(shape, "[Reinterpret(nameof(Dst.Items))] [MapProperty(nameof(Src.Items), nameof(Dst.Items), " + modifier + ")]"), "DWARF022");
            Assert.Contains("'Items' also carries a [MapProperty] that modifies its assignment (" + named + "); the block copy hands over the bytes of the array and calls nothing", text, StringComparison.Ordinal);
        }

        [Fact]
        public void A_copy_directive_beside_a_value_is_refused()
        {
            Assert.Contains("'Items' is also assigned by [MapValue]",
                OnlyReport(Reinterpreted("properties", "[Reinterpret(nameof(Dst.Items))] [MapValue(nameof(Dst.Items), Use = nameof(Made))]"), "DWARF022"), StringComparison.Ordinal);
            Assert.Contains("'Names' is also assigned by [MapValue]",
                OnlyReport(Shared("properties", "[MapShare(nameof(Dst.Names))] [MapValue(nameof(Dst.Names), Use = nameof(Said))]"), "DWARF104"), StringComparison.Ordinal);
        }

        /// <summary>One says the array is copied as bytes, or that each value goes to its slot; the other that nothing is copied.</summary>
        [Theory]
        [InlineData("properties")]
        [InlineData("positional")]
        [InlineData("required")]
        public void A_share_beside_another_copy_directive_is_refused(string shape)
        {
            Assert.Contains("[MapShare] member 'Items' is also named by [Reinterpret]",
                OnlyReport(Reinterpreted(shape, "[Reinterpret(nameof(Dst.Items))] [MapShare(nameof(Dst.Items))]"), "DWARF104"), StringComparison.Ordinal);
        }

        [Fact]
        public void Of_two_other_copy_directives_one_is_refused()
        {
            var dense = Taken("path", "MapDenseEnumKeys", "Counts");
            Assert.Contains("[MapShare] member 'Counts' is also named by [MapDenseEnumKeys]",
                OnlyReport(dense.Replace("[MapDenseEnumKeys", "[MapShare(nameof(Dst.Counts))] [MapDenseEnumKeys", StringComparison.Ordinal), "DWARF104"), StringComparison.Ordinal);
            Assert.Contains("[MapDenseEnumKeys] member 'Items' is also named by [Reinterpret]",
                OnlyReport(Reinterpreted("properties", "[Reinterpret(nameof(Dst.Items))] [MapDenseEnumKeys(nameof(Dst.Items))]"), "DWARF105"), StringComparison.Ordinal);
        }

        /// <summary>A name that is no member, or none the map can write, used to be told what an array has to look like.</summary>
        [Theory]
        [InlineData("properties", "Items", "Itmes")]
        [InlineData("positional", "Items", "items")]
        [InlineData("set by nobody", "Absent", "Absent")]
        public void A_copy_directive_that_names_no_writable_member_says_so(string shape, string member, string named)
        {
            ArgumentNullException.ThrowIfNull(member);
            Assert.Contains($"[Reinterpret] member '{named}' does not name a writable destination member of 'Demo.Dst'",
                OnlyReport(Source(Target(shape, "uint[]", member), $"[Reinterpret(\"{named}\")] [Reinterpret(\"{named}\")]", "d.Id"), "DWARF022"), StringComparison.Ordinal);
            Assert.Contains($"[MapShare] member '{named}' does not name a writable destination member of 'Demo.Dst'",
                OnlyReport(Source(Target(shape, "uint[]", member), $"[MapShare(\"{named}\")] [MapShare(\"{named}\")]", "d.Id"), "DWARF104"), StringComparison.Ordinal);
        }

        /// <summary>The member is filled by the directives that name its own members; it takes nothing from the source itself.</summary>
        [Theory]
        [InlineData("MapShare", "DWARF104")]
        [InlineData("Reinterpret", "DWARF022")]
        public void A_copy_directive_for_an_object_that_is_put_together_is_refused(string directive, string id)
        {
            var source = Source("public class Part { public int Count { get; set; } } " + Target("properties", "Part", "Part"),
                $"[MapProperty(nameof(Src.Id), \"Part.Count\")] [{directive}(nameof(Dst.Part))]", "d.Part.Count");
            Assert.Contains("'Part' is put together from the values mapped into it", OnlyReport(source, id), StringComparison.Ordinal);
        }

        /// <summary>The longer name is that of another member, not of a part of the first.</summary>
        [Fact]
        public void A_member_whose_name_begins_with_that_of_a_copied_one_is_no_part_of_it()
        {
            const string target = "public class Dst { public int Id { get; set; } public IReadOnlyList<string> Names { get; set; } = null!; public int NamesTotal { get; set; } }";
            Assert.Equal("True", Run(Source(target, "[MapShare(nameof(Dst.Names))] [MapProperty(nameof(Src.Id), nameof(Dst.NamesTotal))]", "ReferenceEquals(s.Names, d.Names)")));
        }

        [Fact]
        public void The_names_of_no_member_are_reported_in_their_own_order()
        {
            var texts = Errors(Shared("properties", "[MapShare(\"Zinc\")] [MapShare(\"Alum\")] [Reinterpret(\"Iron\")]"), "DWARF104", "DWARF022");
            Assert.Equal(["'Alum'", "'Iron'", "'Zinc'"], texts.Select(text => text.Split(' ')[2]));
        }

        /// <summary>A member of the assembly alone is one only where the mapper is told to see it, and the constructor sets it either way.</summary>
        [Fact]
        public void A_member_that_is_not_public_is_named_where_the_mapper_may_see_it()
        {
            var source = Shared("get-only", "[MapShare(\"Names\")]").Replace("public IReadOnlyList<string> Names { get; }", "internal IReadOnlyList<string> Names { get; }", StringComparison.Ordinal);
            Assert.Equal("True", Run(source.Replace("[DwarfMapper]", "[DwarfMapper(AllowNonPublic = true)]", StringComparison.Ordinal)));
            Assert.Contains("'Names' does not name a writable destination member", OnlyReport(source, "DWARF104"), StringComparison.Ordinal);
        }

        /// <summary>The argument is filled by the first of them, so the contradiction is what is left to report.</summary>
        [Fact]
        public void Two_offsets_for_an_argument_are_one_contradiction()
        {
            var source = Taken("argument", "MapDenseEnumKeys", "Counts").Replace("[MapDenseEnumKeys(nameof(Dst.Counts))]",
                "[MapDenseEnumKeys(nameof(Dst.Counts))] [MapDenseEnumKeys(nameof(Dst.Counts), Offset = 1)]", StringComparison.Ordinal);
            Assert.Contains("more than once", OnlyReport(source, "DWARF105"), StringComparison.Ordinal);
        }

        /// <summary>The path to the value is read whichever way the value is copied, and a null on it throws.</summary>
        [Theory]
        [InlineData("MapShare", "Words")]
        [InlineData("Reinterpret", "Bytes")]
        [InlineData("", "Frozen")]
        public void A_nullable_object_a_member_is_flattened_from_is_reported_beside_them(string directive, string member)
        {
            ArgumentNullException.ThrowIfNull(directive);
            var source = Taken("flattened", directive, member).Replace("public Inner Deep { get; set; } = new();", "public Inner? Deep { get; set; } = new();", StringComparison.Ordinal);
            Assert.Single(GeneratorTestHarness.Run(source).Diagnostics, d => d.Id == "DWARF044");
        }

        /// <summary>The copy a share takes the place of answers a null itself, and so does the share: there is no null to accept.</summary>
        [Theory]
        [InlineData("properties")]
        [InlineData("positional")]
        public void A_null_accepted_for_a_shared_member_is_reported_with_what_becomes_of_it(string shape)
        {
            var source = Shared(shape, "[MapShare(nameof(Dst.Names))] [MapProperty(nameof(Src.Names), nameof(Dst.Names), AllowNull = true)]")
                .Replace("public IReadOnlyList<string> Names { get; set; }", "public IReadOnlyList<string>? Names { get; set; }", StringComparison.Ordinal)
                .Replace("public IReadOnlyList<string>? Names { get; set; } = default!;", "public IReadOnlyList<string> Names { get; set; } = default!;", StringComparison.Ordinal);
            var stale = Assert.Single(GeneratorTestHarness.Run(source).Diagnostics, d => d.Id == "DWARF116");
            Assert.Contains("it is shared, and a null becomes an empty collection", stale.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        /// <summary>Under <c>AutoMatchMembers = false</c> a reinterpretation says enough to map a member; how it may be shared does not.</summary>
        [Fact]
        public void Only_a_reinterpretation_names_a_member_to_map()
        {
            static string Named(string source) => source.Replace("[DwarfMapper]", "[DwarfMapper(AutoMatchMembers = false)]", StringComparison.Ordinal);
            const string id = " [MapProperty(nameof(Src.Id), nameof(Dst.Id))]";

            Assert.Equal("4294967294", Run(Named(Reinterpreted("properties", "[Reinterpret(nameof(Dst.Items))]" + id))));
            Assert.Contains("'Names'", OnlyReport(Named(Shared("properties", "[MapShare(nameof(Dst.Names))]" + id)), "DWARF072"), StringComparison.Ordinal);
        }

        /// <summary>The map of a nested object takes the directives of the method declared for its pair, and answers for them.</summary>
        [Fact]
        public void The_map_of_a_nested_object_takes_them_as_well()
        {
            static string Within(string source, string read) => Nested(source).Replace("var d = new M().Map(s);", "var h = new Holder(); var a = new M().MapHolder(h).A; s = h.A; var d = a;", StringComparison.Ordinal)
                .Replace("return (", "return " + read + "(", StringComparison.Ordinal);

            Assert.Equal("True", Run(Within(Shared("positional", "[MapShare(nameof(Dst.Names))]"), "")));
            Assert.Equal("4294967294", Run(Within(Reinterpreted("positional", "[Reinterpret(nameof(Dst.Items))]"), "")));
            Assert.Equal("5", Run(Within(Taken("argument", "MapDenseEnumKeys", "Counts"), "")));
            Assert.Equal(2, Errors(Nested(Source(Target("positional", "long[]", "Items"), "[Reinterpret(nameof(Dst.Items))]", "d.Id")), "DWARF022").Length);
        }

        /// <summary>A factory sets what only an initializer can set. The method declared for the pair makes the object itself, and follows them.</summary>
        [Fact]
        public void A_copy_directive_for_a_member_a_factory_sets_is_refused()
        {
            const string why = "is set by the [MapConstructor] factory that builds 'Demo.Dst', so nothing of the source is copied into it — remove the directive, or make the member one the factory " +
                               "leaves to the map: with an ordinary setter, and not required";
            static string Made(string source) => Nested(source, "[GenerateMap<Src, Dst>] [MapConstructor<Src, Dst>(\"Make\")] ")
                .Replace("partial Dst Map(Src s)", "partial Dst Declared(Src s)", StringComparison.Ordinal)
                .Replace("private static bool Always", "private static Dst Make(Src s) => new Dst(); private static bool Always", StringComparison.Ordinal);

            Assert.Contains("[MapShare] member 'Names' " + why, OnlyReport(Made(Shared("init", "[MapShare(nameof(Dst.Names))]")), "DWARF104"), StringComparison.Ordinal);
            Assert.Contains("[Reinterpret] member 'Items' " + why, OnlyReport(Made(Reinterpreted("init", "[Reinterpret(nameof(Dst.Items))]")), "DWARF022"), StringComparison.Ordinal);
            Assert.Contains("[MapDenseEnumKeys] member 'Counts' " + why,
                OnlyReport(Made(Source(Target("init", "Slots", "Counts"), "[MapProperty(\"Deep.Counts\", nameof(Dst.Counts))] [MapDenseEnumKeys(nameof(Dst.Counts))]", "d.Id")), "DWARF105"), StringComparison.Ordinal);
        }

        /// <summary>A member that is left out has no copy to speak of, whichever of the two leaves it out.</summary>
        [Fact]
        public void A_copy_directive_for_a_member_that_is_left_out_is_one_contradiction()
        {
            var ignored = "[MapIgnore(nameof(Dst.Names))] [MapShare(nameof(Dst.Names))] [Reinterpret(nameof(Dst.Names))]";
            Assert.Equal(["[Reinterpret]", "[MapShare]"], Contradicted(Shared("optional", ignored)));

            var retired = Shared("optional", "[MapShare(\"Names\")] [Reinterpret(\"Names\")]")
                .Replace("[DwarfMapper]", "[DwarfMapper(IgnoreObsoleteMembers = true)]", StringComparison.Ordinal)
                .Replace("IReadOnlyList<string>? Names", "[property: System.Obsolete] IReadOnlyList<string>? Names", StringComparison.Ordinal);
            Assert.Equal(["[Reinterpret]", "[MapShare]"], Contradicted(retired));

            static string[] Contradicted(string source) => Errors(source, "DWARF012").Select(text => text.Contains("[MapShare]", StringComparison.Ordinal) ? "[MapShare]" : "[Reinterpret]").ToArray();
        }

        /// <summary>The constructor takes the source's list, which is shared. It is the value that cannot reach the member.</summary>
        [Fact]
        public void A_share_beside_a_value_a_constructor_leaves_no_room_for_is_no_error()
        {
            Assert.Contains("'Names'", OnlyReport(Shared("positional", "[MapShare(nameof(Dst.Names))] [MapValue(nameof(Dst.Names), Use = nameof(Said))]"), "DWARF042"), StringComparison.Ordinal);
        }

        /// <summary>Nothing guards the member, so no default is left in place (<c>DWARF116</c>), however its value is copied.</summary>
        [Theory]
        [InlineData("path", "Reinterpret", "Bytes")]
        [InlineData("path", "MapShare", "Words")]
        [InlineData("path", "MapDenseEnumKeys", "Counts")]
        [InlineData("path", "", "Frozen")]
        [InlineData("argument", "Reinterpret", "Bytes")]
        [InlineData("argument", "MapShare", "Words")]
        [InlineData("argument", "MapDenseEnumKeys", "Counts")]
        public void A_default_accepted_where_nothing_leaves_one_is_reported_beside_them(string way, string directive, string member)
        {
            ArgumentNullException.ThrowIfNull(directive);
            var source = Taken(way, directive, member).Replace($"\"Deep.{member}\", nameof(Dst.{member})", $"\"Deep.{member}\", nameof(Dst.{member}), KeepDefault = true", StringComparison.Ordinal);
            var stale = Assert.Single(GeneratorTestHarness.Run(source).Diagnostics, d => d.Id == "DWARF116");
            Assert.Contains("there is no When guard on it", stale.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
    }
}
