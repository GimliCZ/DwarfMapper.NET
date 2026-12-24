// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     [MapValue] — assign a constant or computed value to a destination member with no source (Phase 2).
    ///     Constants are type-checked (DWARF040) and formatted as C# literals; Use= names a parameterless
    ///     provider whose return type must be assignable (DWARF041); conflicts/unknown targets are DWARF042.
    ///     A [MapValue]'d target counts as mapped (suppresses DWARF001).
    /// </summary>
    public class MapValueGeneratorTests
    {
        private static Diagnostic? Find(IEnumerable<Diagnostic> diags, string id)
        {
            return diags.FirstOrDefault(d => d.Id == id);
        }

        // ── Deterministic happy paths ──────────────────────────────────────────────

        [Fact]
        public void Constant_string_emits_literal_and_satisfies_completeness()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int Id { get; set; } }
                               public class D { public int Id { get; set; } public string Source { get; set; } = ""; }
                               [DwarfMapper] public partial class M
                               {
                                   [MapValue(nameof(D.Source), "api-v2")]
                                   public partial D Map(S s);
                               }
                               """;
            var gen = GeneratorAssert.CompilesClean(src);
            Assert.Contains("Source = \"api-v2\"", gen, StringComparison.Ordinal);
        }

        [Fact]
        public void Constant_widening_numeric_compiles()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int Id { get; set; } }
                               public class D { public int Id { get; set; } public long Score { get; set; } }
                               [DwarfMapper] public partial class M
                               {
                                   [MapValue(nameof(D.Score), 5)]
                                   public partial D Map(S s);
                               }
                               """;
            GeneratorAssert.EmitsCompilableCode(src);
        }

        [Fact]
        public void Float_constant_is_cast_and_compiles()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int Id { get; set; } }
                               public class D { public int Id { get; set; } public float Ratio { get; set; } }
                               [DwarfMapper] public partial class M
                               {
                                   [MapValue(nameof(D.Ratio), 1.5f)]
                                   public partial D Map(S s);
                               }
                               """;
            var (_, gen) = GeneratorTestHarness.Run(src);
            Assert.Contains("(float)(1.5)", gen, StringComparison.Ordinal);
            GeneratorAssert.EmitsCompilableCode(src);
        }

        [Fact]
        public void Enum_constant_is_cast_and_compiles()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public enum Color { Red, Green, Blue }
                               public class S { public int Id { get; set; } }
                               public class D { public int Id { get; set; } public Color C { get; set; } }
                               [DwarfMapper] public partial class M
                               {
                                   [MapValue(nameof(D.C), Color.Green)]
                                   public partial D Map(S s);
                               }
                               """;
            var (_, gen) = GeneratorTestHarness.Run(src);
            Assert.Contains(")(1)", gen, StringComparison.Ordinal); // (global::Demo.Color)(1)
            GeneratorAssert.EmitsCompilableCode(src);
        }

        [Fact]
        public void Constant_null_to_nullable_reference_emits_null()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int Id { get; set; } }
                               public class D { public int Id { get; set; } public string? Note { get; set; } }
                               [DwarfMapper] public partial class M
                               {
                                   [MapValue(nameof(D.Note), null)]
                                   public partial D Map(S s);
                               }
                               """;
            var (diags, gen) = GeneratorTestHarness.Run(src, NullableContextOptions.Enable);
            Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
            Assert.Contains("Note = null", gen, StringComparison.Ordinal);
        }

        [Fact]
        public void Computed_use_method_emits_call_and_compiles()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int Id { get; set; } }
                               public class D { public int Id { get; set; } public System.DateTime CreatedAt { get; set; } }
                               [DwarfMapper] public partial class M
                               {
                                   [MapValue(nameof(D.CreatedAt), Use = nameof(Now))]
                                   public partial D Map(S s);
                                   private static System.DateTime Now() => default;
                               }
                               """;
            var (_, gen) = GeneratorTestHarness.Run(src);
            Assert.Contains("CreatedAt = Now()", gen, StringComparison.Ordinal);
            GeneratorAssert.EmitsCompilableCode(src);
        }

        // ── Adversarial / diagnostics ───────────────────────────────────────────────

        [Fact]
        public void Constant_type_mismatch_reports_DWARF040()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int Id { get; set; } }
                               public class D { public int Id { get; set; } public int Count { get; set; } }
                               [DwarfMapper] public partial class M
                               {
                                   [MapValue(nameof(D.Count), "not-an-int")]
                                   public partial D Map(S s);
                               }
                               """;
            var (diags, _) = GeneratorTestHarness.Run(src);
            Assert.NotNull(Find(diags, "DWARF040"));
        }

        [Fact]
        public void Null_to_non_nullable_value_type_reports_DWARF040()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int Id { get; set; } }
                               public class D { public int Id { get; set; } public int Count { get; set; } }
                               [DwarfMapper] public partial class M
                               {
                                   [MapValue(nameof(D.Count), null)]
                                   public partial D Map(S s);
                               }
                               """;
            var (diags, _) = GeneratorTestHarness.Run(src);
            Assert.NotNull(Find(diags, "DWARF040"));
        }

        [Theory]
        [InlineData("Use = nameof(WithParam)", "private static int WithParam(int x) => x;")] // not parameterless
        [InlineData("Use = nameof(Voidy)", "private static void Voidy() { }")] // void return
        [InlineData("Use = \"DoesNotExist\"", "")] // missing method
        [InlineData("Use = nameof(WrongType)", "private static string WrongType() => \"x\";")] // unassignable return
        public void Invalid_use_provider_reports_DWARF041(string useArg, string member)
        {
            var src = $$"""
                        using DwarfMapper;
                        namespace Demo;
                        public class S { public int Id { get; set; } }
                        public class D { public int Id { get; set; } public int Count { get; set; } }
                        [DwarfMapper] public partial class M
                        {
                            [MapValue(nameof(D.Count), {{useArg}})]
                            public partial D Map(S s);
                            {{member}}
                        }
                        """;
            var (diags, _) = GeneratorTestHarness.Run(src);
            var d = Find(diags, "DWARF041");
            Assert.NotNull(d);
            // The descriptor's format is a bare "{0}", so the whole message IS the resolver's own text — an
            // id-only assertion passes against a blanked one. Pinned on the two facts the reader needs:
            // WHICH member, and WHAT a valid provider looks like (the destination type is the fourth
            // ingredient, and every row here targets the same int member).
            Assert.Contains("for 'Count' must name a parameterless method whose return type is assignable to 'int'",
                d.GetMessage(CultureInfo.InvariantCulture),
                StringComparison.Ordinal);
        }

        [Fact]
        public void MapValue_with_neither_a_constant_nor_Use_reports_DWARF042_saying_so()
        {
            // The one-argument constructor exists for the Use= form; written WITHOUT Use= it names a target and
            // supplies nothing for it. ReadMapValues marks that neither constant (two-argument form) nor
            // provider, and the resolver's third arm is the only thing standing between the caller and a
            // silently unassigned member — it had no test of its own before this one (the mutation leg found
            // both its Add and its message removable without a failure).
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int Id { get; set; } }
                               public class D { public int Id { get; set; } public int Count { get; set; } }
                               [DwarfMapper] public partial class M
                               {
                                   [MapValue(nameof(D.Count))]
                                   public partial D Map(S s);
                               }
                               """;
            var (diags, _) = GeneratorTestHarness.Run(src);
            var d = Find(diags, "DWARF042");
            Assert.NotNull(d);
            Assert.Contains("[MapValue] for 'Count' provides neither a constant value nor Use=",
                d.GetMessage(CultureInfo.InvariantCulture),
                StringComparison.Ordinal);
        }

        [Fact]
        public void Shadow_report_under_Flexible_finds_the_source_member_by_its_normalized_name()
        {
            // DWARF064 asks "would auto-match have used a source member here?", and under NameConvention.Flexible
            // auto-match keys the source groups by NORMALIZED name (strip '_', lowercase). The shadow lookup has
            // to normalize the target the same way or it answers "no" for exactly the pair Flexible exists to
            // join — snake_case source, PascalCase target — and the [MapValue] masks user_name in silence. The
            // remedy must also spell the member as the source declares it, because that is the spelling
            // [MapIgnoreSource] takes.
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int Id { get; set; } public string user_name { get; set; } = ""; }
                               public class D { public int Id { get; set; } public string UserName { get; set; } = ""; }
                               [DwarfMapper(NameConvention = NameConvention.Flexible)] public partial class M
                               {
                                   [MapValue(nameof(D.UserName), "stub")]
                                   public partial D Map(S s);
                               }
                               """;
            var (diags, _) = GeneratorTestHarness.Run(src);
            var d = Find(diags, "DWARF064");
            Assert.NotNull(d);
            Assert.Contains("[MapIgnoreSource(\"user_name\")]", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("[MapProperty(nameof(S.Extra), nameof(D.X))]")] // conflict with MapProperty
        [InlineData("[MapIgnore(nameof(D.X))]")] // conflict with MapIgnore
        [InlineData("[MapValue(nameof(D.X), 2)]")] // duplicate MapValue
        public void Conflicting_mapvalue_reports_DWARF042(string conflicting)
        {
            var src = $$"""
                        using DwarfMapper;
                        namespace Demo;
                        public class S { public int Id { get; set; } public int Extra { get; set; } }
                        public class D { public int Id { get; set; } public int X { get; set; } }
                        [DwarfMapper] public partial class M
                        {
                            [MapValue(nameof(D.X), 1)]
                            {{conflicting}}
                            public partial D Map(S s);
                        }
                        """;
            var (diags, _) = GeneratorTestHarness.Run(src);
            Assert.NotNull(Find(diags, "DWARF042"));
        }

        [Fact]
        public void Unknown_target_reports_DWARF042()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int Id { get; set; } }
                               public class D { public int Id { get; set; } }
                               [DwarfMapper] public partial class M
                               {
                                   [MapValue("Nonexistent", 1)]
                                   public partial D Map(S s);
                               }
                               """;
            var (diags, _) = GeneratorTestHarness.Run(src);
            Assert.NotNull(Find(diags, "DWARF042"));
        }

        [Fact]
        public void Targeting_constructor_parameter_reports_DWARF042()
        {
            // Source supplies Tag so the constructor resolves successfully; the [MapValue] then targets that
            // already-consumed constructor parameter, which is the DWARF042 case (object-init members only).
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int Id { get; set; } public string Tag { get; set; } = ""; }
                               public record D(int Id, string Tag);
                               [DwarfMapper] public partial class M
                               {
                                   [MapValue("Tag", "x")]
                                   public partial D Map(S s);
                               }
                               """;
            var (diags, _) = GeneratorTestHarness.Run(src);
            Assert.NotNull(Find(diags, "DWARF042"));
        }

        [Fact]
        public void Constant_on_a_public_field_target_compiles()
        {
            // [MapValue] targets a public FIELD, not only a property (both are mapped destinations).
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int Id { get; set; } }
                               public class D { public int Id; public string Source = ""; }
                               [DwarfMapper] public partial class M
                               {
                                   [MapValue(nameof(D.Source), "api-v2")]
                                   public partial D Map(S s);
                               }
                               """;
            var gen = GeneratorAssert.CompilesClean(src);
            Assert.Contains("Source = \"api-v2\"", gen, StringComparison.Ordinal);
        }

        [Fact]
        public void Dotted_target_path_reports_DWARF042()
        {
            // MapValue does not support unflatten/dotted target paths — caught with a clear message.
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class Addr { public string City { get; set; } = ""; }
                               public class S { public int Id { get; set; } }
                               public class D { public int Id { get; set; } public Addr Address { get; set; } = new(); }
                               [DwarfMapper] public partial class M
                               {
                                   [MapValue("Address.City", "x")]
                                   public partial D Map(S s);
                               }
                               """;
            var (diags, _) = GeneratorTestHarness.Run(src);
            Assert.NotNull(Find(diags, "DWARF042"));
        }

        // ── Combinatorial fuzz: valid (type, literal) pairs all compile cleanly ─────

        [Theory]
        [InlineData("string", "\"hello\"")]
        [InlineData("int", "42")]
        [InlineData("long", "42")] // int literal widening to long
        [InlineData("double", "42")] // int literal to double
        [InlineData("double", "3.14")]
        [InlineData("float", "3.14f")]
        [InlineData("decimal", "10")] // int literal to decimal
        [InlineData("bool", "true")]
        [InlineData("char", "'z'")]
        [InlineData("string?", "null")]
        public void Valid_constant_pairs_compile_without_error(string targetType, string literal)
        {
            var src = $$"""
                        using DwarfMapper;
                        #nullable enable
                        namespace Demo;
                        public class S { public int Id { get; set; } }
                        public class D { public int Id { get; set; } public {{targetType}} V { get; set; } }
                        [DwarfMapper] public partial class M
                        {
                            [MapValue(nameof(D.V), {{literal}})]
                            public partial D Map(S s);
                        }
                        """;
            GeneratorAssert.CompilesClean(src, NullableContextOptions.Enable);
        }

        /// <summary>C# has no digits for these numbers, only names. They were written without the type that has them (round 37, C-41).</summary>
        [Theory]
        [InlineData("double", "double.NaN", "NaN")]
        [InlineData("double", "double.PositiveInfinity", "Infinity")]
        [InlineData("double?", "double.NegativeInfinity", "-Infinity")]
        [InlineData("double", "float.NaN", "NaN")]
        [InlineData("float", "float.NaN", "NaN")]
        [InlineData("float", "float.PositiveInfinity", "Infinity")]
        [InlineData("float", "float.NegativeInfinity", "-Infinity")]
        [InlineData("float?", "float.NaN", "NaN")]
        [InlineData("float?", "float.PositiveInfinity", "Infinity")]
        [InlineData("float?", "float.NegativeInfinity", "-Infinity")]
        [InlineData("double", "0.0", "0")]
        [InlineData("float", "0f", "0")]
        // A zero loses its minus where it is written like an int.
        [InlineData("double", "-0.0", "-0")]
        [InlineData("float", "-0f", "-0")]
        public void A_number_that_has_a_name_alone_is_written_by_it(string type, string constant, string expected)
        {
            ArgumentNullException.ThrowIfNull(type);
            var source = $$"""
                           #nullable enable
                           using System.Linq;
                           using DwarfMapper;
                           namespace Demo;
                           public class S { public {{type.TrimEnd('?')}}? Given { get; set; } }
                           public class D { public {{type}} Value { get; set; } public {{type}} Given { get; set; } }
                           [DwarfMapper] public partial class M
                           {
                               [MapValue("Value", {{constant}})] [MapProperty("Given", "Given", NullSubstitute = {{constant}})] public partial D Map(S s);
                               [MapValue("Value", {{constant}})] [MapIgnore("Given")] public partial IQueryable<D> Project(IQueryable<S> s);
                           }
                           public static class Probe
                           {
                               public static string Run()
                               {
                                   var mapped = new M().Map(new S());
                                   return System.FormattableString.Invariant($"{mapped.Value} {mapped.Given} {new M().Project(new[] { new S() }.AsQueryable()).Single().Value}");
                               }
                           }
                           """;

            Assert.Equal(string.Join(" ", expected, expected, expected), ConstructorSetMemberDirectiveTests.Run(source));
        }

        /// <summary>In an <c>object</c> such a number is of the type that the attribute was given.</summary>
        [Theory]
        [InlineData("float.NaN", "Single NaN")]
        [InlineData("float.PositiveInfinity", "Single Infinity")]
        [InlineData("float.NegativeInfinity", "Single -Infinity")]
        [InlineData("-0f", "Single -0")]
        [InlineData("double.NaN", "Double NaN")]
        [InlineData("double.PositiveInfinity", "Double Infinity")]
        [InlineData("double.NegativeInfinity", "Double -Infinity")]
        [InlineData("-0.0", "Double -0")]
        public void Such_a_number_keeps_its_type(string constant, string expected)
        {
            Assert.Equal(expected, ConstructorSetMemberDirectiveTests.Run($$"""
                using DwarfMapper;
                namespace Demo;
                public class S { public int Id { get; set; } }
                public class D { public int Id { get; set; } public object Value { get; set; } = ""; }
                [DwarfMapper] public partial class M { [MapValue("Value", {{constant}})] public partial D Map(S s); }
                public static class Probe { public static string Run() { var value = new M().Map(new S()).Value; return System.FormattableString.Invariant($"{value.GetType().Name} {value}"); } }
                """));
        }
    }
}
