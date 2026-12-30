// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DwarfMapper.Generator.Pipeline;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     Round 37, P-01. A collection of structs is block-copied only in place of the element map the mapper would
    ///     otherwise build, so the copy has to give each element what that map gives it. The layout proof establishes
    ///     that the two structs hold the same bytes under the same field names. It says nothing about what the element
    ///     map does, and the element map works on MEMBERS: it skips an <c>[Obsolete]</c> member under
    ///     <c>IgnoreObsoleteMembers</c>, it writes a property through its accessors, it runs the constructor it selects,
    ///     it cannot reach a private field, and it calls a conversion the user declared for a nested pair. Each of those
    ///     was copied byte for byte instead, with no diagnostic.
    ///     <para>
    ///         The oracle is the element map itself. Every row compiles one mapper that declares the element pair
    ///         (<c>Scalar</c>) and one that maps only a collection of it (<c>Many</c>), runs both on the same value, and
    ///         compares. The expected value is written out as well, so a change to the element map itself is caught too.
    ///     </para>
    /// </summary>
    public class BlockCopyAgreesWithTheScalarMapTests
    {
        /// <summary>One element pair: its types, the mapper attribute, members both mappers declare, and the probe.</summary>
        private sealed record Pair(string Types, string Attribute, string Members, string Input, string Render, string Expected);

        private static readonly Dictionary<string, Pair> Disagreeing = new(StringComparer.Ordinal)
        {
            ["an obsolete member under IgnoreObsoleteMembers"] = new(
                """
                public struct SrcV { public int X; [System.Obsolete] public int Legacy; }
                public struct DstV { public int X; [System.Obsolete] public int Legacy; }
                """,
                "[DwarfMapper(IgnoreObsoleteMembers = true)]",
                "",
                "new SrcV { X = 1, Legacy = 7 }",
                "d.X + \",\" + d.Legacy",
                "1,0"),
            ["an obsolete internal member under IgnoreObsoleteMembers"] = new(
                """
                public struct SrcV { public int X; [System.Obsolete] internal int Legacy; }
                public struct DstV { public int X; [System.Obsolete] internal int Legacy; }
                """,
                "[DwarfMapper(IgnoreObsoleteMembers = true, AllowNonPublic = true)]",
                "",
                "new SrcV { X = 1, Legacy = 7 }",
                "d.X + \",\" + d.Legacy",
                "1,0"),
            ["properties whose accessors reach the other field"] = new(
                """
                public struct SrcV { private int _a; private int _b; public int X { get => _a; set => _a = value; } public int Y { get => _b; set => _b = value; } }
                public struct DstV { private int _a; private int _b; public int X { get => _b; set => _b = value; } public int Y { get => _a; set => _a = value; } }
                """,
                "[DwarfMapper]",
                "",
                "new SrcV { X = 1, Y = 2 }",
                "d.X + \",\" + d.Y",
                "1,2"),
            ["a constructor that normalises its argument"] = new(
                """
                public struct SrcV { public int X; }
                public struct DstV { public int X; public DstV(int x) { X = x < 0 ? 0 : x; } }
                """,
                "[DwarfMapper]",
                "",
                "new SrcV { X = -5 }",
                "d.X.ToString(System.Globalization.CultureInfo.InvariantCulture)",
                "0"),
            ["a setter written with the field keyword"] = new(
                """
                public struct SrcV { public int X { get; set; } }
                public struct DstV { public int X { get; set => field = value < 0 ? 0 : value; } }
                """,
                "[DwarfMapper]",
                "",
                "new SrcV { X = -5 }",
                "d.X.ToString(System.Globalization.CultureInfo.InvariantCulture)",
                "0"),
            ["a private field the element map cannot reach"] = new(
                """
                public struct SrcV { public int X; private int _tag; public SrcV(int x, int tag) { X = x; _tag = tag; } }
                public struct DstV { public int X; private int _tag; public int Tag => _tag; }
                """,
                "[DwarfMapper]",
                "",
                "new SrcV(1, 7)",
                "d.X + \",\" + d.Tag",
                "1,0"),
            ["a conversion declared for a nested pair"] = new(
                """
                public struct SrcI { public int A; }
                public struct DstI { public int A; }
                public struct SrcV { public SrcI In; }
                public struct DstV { public DstI In; }
                """,
                "[DwarfMapper]",
                "private static DstI Tenfold(SrcI s) => new DstI { A = s.A * 10 };",
                "new SrcV { In = new SrcI { A = 3 } }",
                "d.In.A.ToString(System.Globalization.CultureInfo.InvariantCulture)",
                "30"),
            ["an obsolete member of a nested pair"] = new(
                """
                public struct SrcI { public int A; [System.Obsolete] public int Old; }
                public struct DstI { public int A; [System.Obsolete] public int Old; }
                public struct SrcV { public SrcI In; }
                public struct DstV { public DstI In; }
                """,
                "[DwarfMapper(IgnoreObsoleteMembers = true)]",
                "",
                "new SrcV { In = new SrcI { A = 1, Old = 7 } }",
                "d.In.A + \",\" + d.In.Old",
                "1,0"),
            // The class speaks of every pair it declares, and a query declares its pair (round 37, item D).
            ["a member the mapper ignores, of a pair only a query declares"] = new(
                """
                public struct SrcI { public int A; public int Dropped; }
                public struct DstI { public int A; public int Dropped; }
                public struct SrcV { public SrcI In; }
                public struct DstV { public DstI In; }
                """,
                "[DwarfMapper] [MapIgnore(\"Dropped\")]",
                "public partial System.Linq.IQueryable<DstI> Inner(System.Linq.IQueryable<SrcI> q);",
                "new SrcV { In = new SrcI { A = 1, Dropped = 7 } }",
                "d.In.A + \",\" + d.In.Dropped",
                "1,0"),
            ["a getter written with the field keyword"] = new(
                """
                public struct SrcV { public int X { get => field * 2; set; } }
                public struct DstV { public int X { get; set; } }
                """,
                "[DwarfMapper]",
                "",
                "new SrcV { X = 3 }",
                "d.X.ToString(System.Globalization.CultureInfo.InvariantCulture)",
                "6"),
            ["a setter with a block body"] = new(
                """
                public struct SrcV { public int X { get; set; } }
                public struct DstV { public int X { get; set { field = value < 0 ? 0 : value; } } }
                """,
                "[DwarfMapper]",
                "",
                "new SrcV { X = -5 }",
                "d.X.ToString(System.Globalization.CultureInfo.InvariantCulture)",
                "0"),
            // Every field is written after the constructor runs, so only what it does besides is lost: here, a count.
            ["a parameterless constructor with a body"] = new(
                """
                public struct SrcV { public int X; }
                public struct DstV { public static int Made; public int X; public DstV() { Made++; } }
                """,
                "[DwarfMapper]",
                "",
                "new SrcV { X = 1 }",
                "d.X + \",\" + System.Threading.Interlocked.Exchange(ref DstV.Made, 0)",
                "1,1"),
            ["a constructor a record declares beside its positional one"] = new(
                """
                public record struct SrcV(int X);
                public record struct DstV(int X) { [DwarfMapperConstructor] public DstV(long x) : this(x < 0 ? 0 : (int)x) { } }
                """,
                "[DwarfMapper]",
                "",
                "new SrcV(-5)",
                "d.X.ToString(System.Globalization.CultureInfo.InvariantCulture)",
                "0"),
            ["a pair-scoped directive on a nested pair"] = new(
                """
                public struct SrcI { public int A; public int B; }
                public struct DstI { public int A; public int B; }
                public struct SrcV { public SrcI In; }
                public struct DstV { public DstI In; }
                """,
                "[DwarfMapper] [MapIgnore<DstI>(\"B\")]",
                "",
                "new SrcV { In = new SrcI { A = 1, B = 2 } }",
                "d.In.A + \",\" + d.In.B",
                "1,0"),
            // A member the map writes besides the fields: every field is copied, the setter is not run.
            ["a destination property that holds no field"] = new(
                """
                public struct SrcV { public int X; public int Note => X + 100; }
                public struct DstV { public static int Noted; public int X; public int Note { get => 0; set => Noted = value; } }
                """,
                "[DwarfMapper]",
                "",
                "new SrcV { X = 1 }",
                "d.X + \",\" + System.Threading.Interlocked.Exchange(ref DstV.Noted, 0)",
                "1,101"),
            // Redeclared last, so the fields still line up and the layout proof passes; the other property is still the
            // compiler's, so a look at one of them is not enough.
            ["a record that redeclares one of its positional properties"] = new(
                """
                public record struct SrcV(int X, int Y);
                public record struct DstV(int X, int Y) { public int Y { get; init; } = Y < 0 ? 0 : Y; }
                """,
                "[DwarfMapper]",
                "",
                "new SrcV(7, -5)",
                "d.X + \",\" + d.Y",
                "7,0"),
            // The initializer runs with the constructor; the value it leaves is overwritten either way, so here too it is counted.
            ["a field with an initializer beside a record's positional properties"] = new(
                """
                public record struct SrcV(int X) { public int Y = 0; }
                public record struct DstV(int X) { public static int Made; public int Y = ++Made; }
                """,
                "[DwarfMapper]",
                "",
                "new SrcV(1) { Y = 7 }",
                "d.X + \",\" + d.Y + \",\" + System.Threading.Interlocked.Exchange(ref DstV.Made, 0)",
                "1,7,1"),
            // The declaration has no body; the implementation, which the map runs, has one.
            ["a partial property whose implementation has a body"] = new(
                """
                public struct SrcV { public int X { get; set; } }
                public partial struct DstV { public partial int X { get; set; } }
                public partial struct DstV { public partial int X { get => field; set => field = value < 0 ? 0 : value; } }
                """,
                "[DwarfMapper]",
                "",
                "new SrcV { X = -5 }",
                "d.X.ToString(System.Globalization.CultureInfo.InvariantCulture)",
                "0"),
        };

        private static readonly Dictionary<string, Pair> Agreeing = new(StringComparer.Ordinal)
        {
            ["public fields"] = new(
                """
                public struct SrcV { public int X; public int Y; }
                public struct DstV { public int X; public int Y; }
                """,
                "[DwarfMapper]",
                "",
                "new SrcV { X = 1, Y = 2 }",
                "d.X + \",\" + d.Y",
                "1,2"),
            ["auto-properties"] = new(
                """
                public struct SrcV { public int X { get; set; } public int Y { get; set; } }
                public struct DstV { public int X { get; set; } public int Y { get; set; } }
                """,
                "[DwarfMapper]",
                "",
                "new SrcV { X = 1, Y = 2 }",
                "d.X + \",\" + d.Y",
                "1,2"),
            ["init-only auto-properties"] = new(
                """
                public struct SrcV { public int X { get; init; } public int Y { get; init; } }
                public struct DstV { public int X { get; init; } public int Y { get; init; } }
                """,
                "[DwarfMapper]",
                "",
                "new SrcV { X = 1, Y = 2 }",
                "d.X + \",\" + d.Y",
                "1,2"),
            ["a nested pair of public fields"] = new(
                """
                public struct SrcI { public int A; public int B; }
                public struct DstI { public int A; public int B; }
                public struct SrcV { public SrcI In; }
                public struct DstV { public DstI In; }
                """,
                "[DwarfMapper]",
                "",
                "new SrcV { In = new SrcI { A = 1, B = 2 } }",
                "d.In.A + \",\" + d.In.B",
                "1,2"),
            ["an optional nested pair"] = new(
                """
                public struct SrcI { public int A; }
                public struct DstI { public int A; }
                public struct SrcV { public SrcI? In; }
                public struct DstV { public DstI? In; }
                """,
                "[DwarfMapper]",
                "",
                "new SrcV { In = new SrcI { A = 1 } }",
                "d.In.HasValue ? d.In.Value.A.ToString(System.Globalization.CultureInfo.InvariantCulture) : \"null\"",
                "1"),
            ["a positional record struct"] = new(
                """
                public record struct SrcV(int X, int Y);
                public record struct DstV(int X, int Y);
                """,
                "[DwarfMapper]",
                "",
                "new SrcV(1, 2)",
                "d.X + \",\" + d.Y",
                "1,2"),
            ["a readonly positional record struct"] = new(
                """
                public readonly record struct SrcV(int X, int Y);
                public readonly record struct DstV(int X, int Y);
                """,
                "[DwarfMapper]",
                "",
                "new SrcV(1, 2)",
                "d.X + \",\" + d.Y",
                "1,2"),
            // The map skips the property, so its setter - code - is never run either way.
            ["an obsolete forwarding property under IgnoreObsoleteMembers"] = new(
                """
                public struct SrcV { public int X; [System.Obsolete] public int OldX { get => X; set => X = value; } }
                public struct DstV { public int X; [System.Obsolete] public int OldX { get => X; set => X = value; } }
                """,
                "[DwarfMapper(IgnoreObsoleteMembers = true)]",
                "",
                "new SrcV { X = 1 }",
                "d.X.ToString(System.Globalization.CultureInfo.InvariantCulture)",
                "1"),
            // A conversion operator is the resolver's last resort, after auto-nesting: the nested pair is mapped by
            // member, so the operator is not the element map's either.
            ["a nested pair with a conversion operator"] = new(
                """
                public struct SrcI { public int A; }
                public struct DstI { public int A; public static implicit operator DstI(SrcI s) => new DstI { A = s.A * 10 }; }
                public struct SrcV { public SrcI In; }
                public struct DstV { public DstI In; }
                """,
                "[DwarfMapper]",
                "",
                "new SrcV { In = new SrcI { A = 3 } }",
                "d.In.A.ToString(System.Globalization.CultureInfo.InvariantCulture)",
                "3"),
        };

        /// <summary>Pairs the element map refuses outright, which a collection of them must not get past.</summary>
        private static readonly Dictionary<string, Pair> Refused = new(StringComparer.Ordinal)
        {
            ["get-only members"] = new(
                """
                public struct SrcV { public int X { get; } }
                public struct DstV { public int X { get; } }
                """,
                "[DwarfMapper]",
                "",
                "default(SrcV)",
                "d.X.ToString(System.Globalization.CultureInfo.InvariantCulture)",
                "0"),
            ["names that differ only in case, under CaseInsensitive"] = new(
                """
                public struct SrcV { public int X; public int x; }
                public struct DstV { public int X; public int x; }
                """,
                "[DwarfMapper(CaseInsensitive = true)]",
                "",
                "default(SrcV)",
                "d.X.ToString(System.Globalization.CultureInfo.InvariantCulture)",
                "0"),
            // Constructor parameters are matched without regard to case whatever the option says.
            ["positional names that differ only in case"] = new(
                """
                public record struct SrcV(int X, int x);
                public record struct DstV(int X, int x);
                """,
                "[DwarfMapper]",
                "",
                "default(SrcV)",
                "d.X.ToString(System.Globalization.CultureInfo.InvariantCulture)",
                "0"),
            ["a source field the element map cannot read"] = new(
                """
                public struct SrcV { public int X; private int Y; public SrcV(int x, int y) { X = x; Y = y; } public int Sum => X + Y; }
                public struct DstV { public int X; public int Y; }
                """,
                "[DwarfMapper]",
                "",
                "default(SrcV)",
                "d.X.ToString(System.Globalization.CultureInfo.InvariantCulture)",
                "0"),
        };

        /// <summary>
        ///     A pair the class DECLARES is mapped, under SetNull, by a helper that also takes the class-level ignores
        ///     and the renames inherited from a <c>[ReverseMap]</c> (round 35 T2); a bare declared pair with neither
        ///     keeps its block copy (NestedDeclaredPairDirectiveTests).
        /// </summary>
        private static readonly Dictionary<string, (string ClassAttribute, string Extra, string Expected)> DeclaredUnderSetNull =
            new(StringComparer.Ordinal)
            {
                ["a class-level ignore"] = ("[MapIgnore(\"B\")]", "", "1,0"),
                ["a rename inherited from the reverse map"] =
                    ("", "[ReverseMap] [MapProperty(\"A\", \"B\")] public partial C MapBack(D d);", "2,2"),
            };

        /// <summary>
        ///     Every storage a block copy is synthesized for: the four array and list shapes, an immutable array, and
        ///     a span map, whose gate is a separate one (it resolves the element pair first).
        /// </summary>
        private static readonly (string Src, string Dst)[] Shapes =
        {
            ("SrcV[]", "DstV[]"),
            ("SrcV[]", "List<DstV>"),
            ("List<SrcV>", "DstV[]"),
            ("List<SrcV>", "List<DstV>"),
            ("SrcV[]", "ImmutableArray<DstV>"),
            ("span", "span"),
        };

        public static TheoryData<string, string, string> DisagreeingRows()
        {
            return Rows(Disagreeing.Keys);
        }

        public static TheoryData<string, string, string> AgreeingRows()
        {
            return Rows(Agreeing.Keys);
        }

        public static TheoryData<string, string, string> RefusedRows()
        {
            return Rows(Refused.Keys);
        }

        public static TheoryData<string> RefusedPairs()
        {
            return new TheoryData<string>(Refused.Keys);
        }

        public static TheoryData<string> DeclaredPairs()
        {
            return new TheoryData<string>(DeclaredUnderSetNull.Keys);
        }

        public static TheoryData<string, string> ShapeRows()
        {
            var rows = new TheoryData<string, string>();
            foreach (var (src, dst) in Shapes)
                rows.Add(src, dst);

            return rows;
        }

        private static TheoryData<string, string, string> Rows(IEnumerable<string> pairs)
        {
            var rows = new TheoryData<string, string, string>();
            foreach (var pair in pairs)
            foreach (var (src, dst) in Shapes)
                rows.Add(pair, src, dst);

            return rows;
        }

        [Theory]
        [MemberData(nameof(DisagreeingRows))]
        public void A_collection_gives_each_element_what_the_element_map_gives_it(string pair, string src, string dst)
        {
            var p = Disagreeing[pair];
            Assert.Equal(p.Expected + "/" + p.Expected, RunBoth(p, src, dst));
        }

        [Theory]
        [MemberData(nameof(AgreeingRows))]
        public void A_pair_whose_element_map_copies_every_field_by_name_still_blits(string pair, string src, string dst)
        {
            var p = Agreeing[pair];
            Assert.Equal(p.Expected + "/" + p.Expected, RunBoth(p, src, dst));

            var (_, generated) = GeneratorTestHarness.Run(Source(p, src, dst, withScalar: false));
            Assert.Contains("MemoryMarshal.Cast<", generated, StringComparison.Ordinal);
        }

        /// <summary>
        ///     A pair the element map cannot map at all was copied byte for byte. The collection map now refuses it as
        ///     the element map does (the control below pins that refusal). The span map always did: it resolves the
        ///     element pair before its block-copy gate.
        /// </summary>
        [Theory]
        [MemberData(nameof(RefusedRows))]
        public void A_collection_of_a_pair_the_element_map_refuses_is_refused_too(string pair, string src, string dst)
        {
            var (diagnostics, generated) = GeneratorTestHarness.Run(Source(Refused[pair], src, dst, withScalar: false));
            Assert.True(diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error),
                "The collection map was accepted although the element map of the pair is refused:\n  " +
                string.Join("\n  ", diagnostics) + "\n\n" + generated);
        }

        [Theory]
        [MemberData(nameof(RefusedPairs))]
        public void Control_the_element_map_of_the_pair_is_refused(string pair)
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(Source(Refused[pair], "SrcV[]", "DstV[]", withScalar: true, withMany: false));
            Assert.Contains(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        }

        [Theory]
        [MemberData(nameof(DeclaredPairs))]
        public void A_declared_pair_under_SetNull_is_copied_only_where_its_helper_copies(string what)
        {
            var (classAttribute, extra, expected) = DeclaredUnderSetNull[what];
            var source = $$"""
                           using DwarfMapper;
                           namespace Demo;
                           public struct C { public int A; public int B; }
                           public struct D { public int A; public int B; }
                           [DwarfMapper(OnCycle = OnCycleStrategy.SetNull)] {{classAttribute}}
                           public partial class M
                           {
                               {{extra}}
                               public partial D MapCell(C c);
                               public partial D[] MapArray(C[] cells);
                           }
                           public static class Probe
                           {
                               public static string Run()
                               {
                                   var c = new C { A = 1, B = 2 };
                                   var one = new M().MapCell(c);
                                   var many = new M().MapArray(new[] { c })[0];
                                   return one.A + "," + one.B + "/" + many.A + "," + many.B;
                               }
                           }
                           """;

            Assert.Equal(expected + "/" + expected, Invoke(source));
        }

        /// <summary>
        ///     An <c>[InlineArray]</c> keeps its block copy: the copy moves every element, which is what the element
        ///     map should do and does not (round 37 P-03, pinned with its fix).
        /// </summary>
        [Theory]
        [MemberData(nameof(ShapeRows))]
        public void An_inline_array_is_still_copied_whole(string src, string dst)
        {
            var source = Source(InlineArray, src, dst, withScalar: false);
            Assert.Equal("1,2,3,4", Invoke(source));

            var (_, generated) = GeneratorTestHarness.Run(source);
            Assert.Contains("MemoryMarshal.Cast<", generated, StringComparison.Ordinal);
        }

        private static readonly Pair InlineArray = new(
            """
            [System.Runtime.CompilerServices.InlineArray(4)] public struct SrcV { private int _e0; }
            [System.Runtime.CompilerServices.InlineArray(4)] public struct DstV { private int _e0; }
            public static class Fill { public static SrcV Make() { var s = new SrcV(); s[0] = 1; s[1] = 2; s[2] = 3; s[3] = 4; return s; } }
            """,
            "[DwarfMapper]",
            "",
            "Fill.Make()",
            "d[0] + \",\" + d[1] + \",\" + d[2] + \",\" + d[3]",
            "1,2,3,4");

        [Fact]
        public void A_registry_nobody_set_up_vouches_for_no_block_copy()
        {
            var compilation = GeneratorTestHarness.BuildCompilation("BlockCopyRule", "namespace Demo; public struct V { public int X; }", NullableContextOptions.Enable);
            var v = compilation.GetTypeByMetadataName("Demo.V");
            Assert.NotNull(v);
            var registry = new NestedMappingRegistry();

            Assert.False(registry.ElementMapIsAFieldCopy(v, v));

            registry.SetBlockCopyRule((s, t) => SymbolEqualityComparer.Default.Equals(s, t));
            Assert.True(registry.ElementMapIsAFieldCopy(v, v));
        }

        /// <summary>
        ///     DWARF100 says a pair is "one rename away" from a block copy. A pair declined because its element map is
        ///     not a field copy already lines up by name, so no rename would change anything, and nothing is said.
        /// </summary>
        [Theory]
        [MemberData(nameof(ShapeRows))]
        public void A_name_aligned_pair_that_is_not_block_copied_gets_no_rename_hint(string src, string dst)
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(
                Source(Disagreeing["properties whose accessors reach the other field"], src, dst, withScalar: false));
            Assert.DoesNotContain(diagnostics, d => string.Equals(d.Id, "DWARF100", StringComparison.Ordinal));
        }

        /// <summary>Compiles both mappers, runs both on the probe value, and answers "scalar/collection".</summary>
        private static string RunBoth(Pair pair, string src, string dst)
        {
            return Invoke(Source(pair, src, dst, withScalar: true));
        }

        /// <summary>Compiles <paramref name="source" /> with the generator and answers what <c>Demo.Probe.Run()</c> returns.</summary>
        private static string Invoke(string source)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.True(assembly is not null,
                "The probe source did not compile:\n  " + string.Join("\n  ", errors.Concat(diagnostics)));

            var run = assembly.GetType("Demo.Probe")?.GetMethod("Run", BindingFlags.Public | BindingFlags.Static);
            Assert.NotNull(run);
            return run.Invoke(null, null) as string ?? "<null>";
        }

        private static string Source(Pair pair, string src, string dst, bool withScalar, bool withMany = true)
        {
            var span = string.Equals(src, "span", StringComparison.Ordinal);
            var containers = span
                ? ""
                : $"public class C {{ public {src} V {{ get; set; }} }}\npublic class D {{ public {dst} V {{ get; set; }} }}";
            var manyMethod = span
                ? "public partial void Map(System.ReadOnlySpan<SrcV> src, System.Span<DstV> dst);"
                : "public partial D Map(C c);";
            var collect = span
                ? "var buffer = new DstV[1]; new Many().Map(new[] { s }, buffer); var d = buffer[0];"
                : "var d = new Many().Map(new C { V = " + Wrap(src) + " }).V[0];";
            var scalar = withScalar ? $"{pair.Attribute} public partial class Scalar {{ public partial DstV Map(SrcV s); {pair.Members} }}" : "";
            var many = withMany ? $"{pair.Attribute} public partial class Many {{ {manyMethod} {pair.Members} }}" : "";
            // Without the scalar mapper the probe answers the collection's element alone.
            var one = withScalar ? "Render(new Scalar().Map(s)) + \"/\"" : "\"\"";
            var probe = withMany
                ? $$"""
                    public static class Probe
                    {
                        public static string Run()
                        {
                            var s = {{pair.Input}};
                            var one = {{one}};
                            {{collect}}
                            return one + Render(d);
                        }

                        private static string Render(DstV d) => {{pair.Render}};
                    }
                    """
                : "";

            return $"""
                    using System.Collections.Generic;
                    using System.Collections.Immutable;
                    using DwarfMapper;
                    namespace Demo;
                    {pair.Types}
                    {containers}
                    {scalar}
                    {many}
                    {probe}
                    """;
        }

        private static string Wrap(string src)
        {
            return src switch
            {
                "SrcV[]" => "new[] { s }",
                "List<SrcV>" => "new List<SrcV> { s }",
                _ => throw new ArgumentOutOfRangeException(nameof(src), src, "no wrapper for this source shape"),
            };
        }
    }
}
