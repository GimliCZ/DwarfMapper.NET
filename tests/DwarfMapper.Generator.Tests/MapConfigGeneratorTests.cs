// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     <c>.IgnoreSource</c> on a <c>MapConfig&lt;S,T&gt;</c> convention method must suppress the DWARF039
    ///     source-coverage suggestion (under <c>RequiredMapping = RequiredMappingStrategy.Both</c>) for that source
    ///     member, the same way <c>[MapIgnoreSource]</c> does for the pair-scoped attribute front-end.
    /// </summary>
    public class MapConfigGeneratorTests
    {
        private static Diagnostic? D039(IEnumerable<Diagnostic> diags)
        {
            return diags.FirstOrDefault(d => d.Id == "DWARF039");
        }

        private static Diagnostic? D068(IEnumerable<Diagnostic> diags)
        {
            return diags.FirstOrDefault(d => d.Id == "DWARF068");
        }

        private static Diagnostic? D069(IEnumerable<Diagnostic> diags)
        {
            return diags.FirstOrDefault(d => d.Id == "DWARF069");
        }

        [Fact]
        public void IgnoreSource_on_config_method_silences_DWARF039()
        {
            // NOTE: the DWARF039 source-coverage check only runs for the explicit-partial-method pair path
            // (see MapperExtractor.cs's `requiredMapping == 1` block), not for the separate [GenerateMap<S,T>]
            // synthesis path — so the pair here is declared the same way the sibling SourceCoverageGeneratorTests
            // do it, via an explicit `public partial D Map(S s);`, with a MapConfig<S,D> convention method
            // alongside it purely to supply `.IgnoreSource`.
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int A { get; set; } public int Unused { get; set; } }
                               public class D { public int A { get; set; } }
                               [DwarfMapper(RequiredMapping = RequiredMappingStrategy.Both)]
                               public partial class M
                               {
                                   private static void Cfg(MapConfig<S, D> c) => c.Map(t => t.A, s => s.A).IgnoreSource(s => s.Unused);
                                   public partial D Map(S s);
                               }
                               """;
            var (diags, _) = GeneratorTestHarness.Run(src);
            Assert.Null(D039(diags));
            Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
        }

        /// <summary>
        ///     F3 catch-all ("never silent" for an unrecognized op) defensive net: the receiver-gate (F1) plus the
        ///     typed <see cref="DwarfMapper.MapConfig{TSource,TTarget}" /> surface make it impossible to construct a
        ///     genuine unrecognized-op call through valid C# — there is no method to call that doesn't exist. So this
        ///     test instead proves the catch-all's NEGATIVE space: a config method chaining `.MapOr` and `.Value`
        ///     (Batch B's two new recognized ops) must emit NO DWARF068, confirming the new `else if` branches are
        ///     reached before the final catch-all `else`.
        /// </summary>
        [Fact]
        public void MapOr_and_Value_on_config_method_emit_no_DWARF068()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int? V { get; set; } public int A { get; set; } }
                               public class D { public int V { get; set; } public int Tag { get; set; } }
                               [DwarfMapper]
                               [GenerateMap<S, D>]
                               public partial class M
                               {
                                   private static void Cfg(MapConfig<S, D> c) => c.MapOr(t => t.V, s => s.V, 5).Value(t => t.Tag, 99);
                               }
                               """;
            var (diags, generated) = GeneratorTestHarness.Run(src);
            Assert.Null(D068(diags));
            Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
            // Recognized is not honoured: MapOr's fallback travels as a PRE-RENDERED literal (NullSubLiteral,
            // the MapConfig-only branch of the NullSubstitute arm), and the mutation leg emptied that branch
            // without a failure — the op parsed, the coalesce vanished. The emission is the proof.
            Assert.Contains("V = src.V ?? 5", generated, StringComparison.Ordinal);
            Assert.Contains("Tag = 99", generated, StringComparison.Ordinal);
        }

        /// <summary>
        ///     TryReadMemberPath's <c>ParenthesizedLambdaExpressionSyntax</c> arm — every other MapConfig fixture
        ///     in the suite writes the simple-lambda form (<c>t =&gt; t.A</c>), which is a DIFFERENT syntax node
        ///     (<c>SimpleLambdaExpressionSyntax</c>). A single-parameter selector written with explicit
        ///     parentheses (<c>(t) =&gt; t.A</c>) must resolve identically.
        /// </summary>
        [Fact]
        public void Map_with_parenthesized_single_parameter_selector_resolves_the_same_as_simple_lambda()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int A { get; set; } }
                               public class D { public int A { get; set; } }
                               [DwarfMapper]
                               [GenerateMap<S, D>]
                               public partial class M
                               {
                                   private static void Cfg(MapConfig<S, D> c) => c.Map((t) => t.A, (s) => s.A);
                               }
                               """;
            var (diags, generated) = GeneratorTestHarness.Run(src);
            // A parenthesized-parameter selector that TryReadMemberPath failed to parse would fall through to
            // the "not a member selector" DWARF068 refusal — its ABSENCE here is the proof the parenthesized
            // arm resolved the path, not the simple-lambda arm every other fixture exercises.
            Assert.Null(D068(diags));
            Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
            Assert.False(string.IsNullOrEmpty(generated));
        }

        /// <summary>
        ///     DWARF068: a non-member-access selector (a method CALL, not a member selector) must be
        ///     rejected by <c>TryReadMemberPath</c> and reported, not silently mis-parsed.
        /// </summary>
        [Fact]
        public void Map_with_method_call_selector_reports_DWARF068()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int A { get; set; } }
                               public class D { public int A { get; set; } }
                               [DwarfMapper]
                               [GenerateMap<S, D>]
                               public partial class M
                               {
                                   private static int Identity(int x) => x;
                                   private static void Cfg(MapConfig<S, D> c) => c.Map(t => t.A, s => Identity(s.A));
                               }
                               """;
            var (diags, _) = GeneratorTestHarness.Run(src);
            Assert.Equal("DWARF068", D068(diags)?.Id);
        }

        /// <summary>
        ///     DWARF068: an inline converter lambda (not a method group) in the 3-arg <c>.Map</c> overload
        ///     must be rejected by <c>TryReadMethodGroup</c> and reported.
        /// </summary>
        [Fact]
        public void Map_with_inline_converter_lambda_reports_DWARF068()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int A { get; set; } }
                               public class D { public int A { get; set; } }
                               [DwarfMapper]
                               [GenerateMap<S, D>]
                               public partial class M
                               {
                                   private static void Cfg(MapConfig<S, D> c) => c.Map(t => t.A, s => s.A, v => v);
                               }
                               """;
            var (diags, _) = GeneratorTestHarness.Run(src);
            Assert.Equal("DWARF068", D068(diags)?.Id);
        }

        /// <summary>
        ///     DWARF068: <c>MapWhen</c>'s own unsupported-expression refusal — a separate emission site from
        ///     <c>Map</c>'s, never independently exercised (every existing MapWhen fixture used valid selectors).
        /// </summary>
        [Fact]
        public void MapWhen_with_method_call_selector_reports_DWARF068()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int A { get; set; } }
                               public class D { public int A { get; set; } }
                               [DwarfMapper]
                               [GenerateMap<S, D>]
                               public partial class M
                               {
                                   private static int Identity(int x) => x;
                                   private static bool Always(S s) => true;
                                   private static void Cfg(MapConfig<S, D> c) => c.MapWhen(t => t.A, s => Identity(s.A), nameof(Always));
                               }
                               """;
            var (diags, _) = GeneratorTestHarness.Run(src);
            Assert.Equal("DWARF068", D068(diags)?.Id);
        }

        /// <summary>
        ///     DWARF068: <c>Ignore</c>'s own unsupported-expression refusal, a separate emission site.
        /// </summary>
        [Fact]
        public void Ignore_with_method_call_selector_reports_DWARF068()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int A { get; set; } }
                               public class D { public int A { get; set; } public int B { get; set; } }
                               [DwarfMapper]
                               [GenerateMap<S, D>]
                               public partial class M
                               {
                                   private static int Identity(int x) => x;
                                   private static void Cfg(MapConfig<S, D> c) => c.Ignore(t => Identity(t.B));
                               }
                               """;
            var (diags, _) = GeneratorTestHarness.Run(src);
            Assert.Equal("DWARF068", D068(diags)?.Id);
        }

        /// <summary>
        ///     DWARF068: <c>IgnoreSource</c>'s own unsupported-expression refusal, a separate emission site.
        /// </summary>
        [Fact]
        public void IgnoreSource_with_method_call_selector_reports_DWARF068()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int A { get; set; } public int Unused { get; set; } }
                               public class D { public int A { get; set; } }
                               [DwarfMapper(RequiredMapping = RequiredMappingStrategy.Both)]
                               public partial class M
                               {
                                   private static int Identity(int x) => x;
                                   private static void Cfg(MapConfig<S, D> c) => c.IgnoreSource(s => Identity(s.Unused));
                                   public partial D Map(S s);
                               }
                               """;
            var (diags, _) = GeneratorTestHarness.Run(src);
            Assert.Equal("DWARF068", D068(diags)?.Id);
        }

        /// <summary>
        ///     DWARF068: <c>Construct</c>'s own unsupported-expression refusal — it reads a factory METHOD GROUP
        ///     (<c>TryReadMethodGroup</c>), so an inline lambda (not a method group) must be rejected the same
        ///     way the 3-arg <c>Map</c> converter is.
        /// </summary>
        [Fact]
        public void Construct_with_inline_lambda_reports_DWARF068()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int A { get; set; } }
                               public class D { public int A { get; set; } }
                               [DwarfMapper]
                               [GenerateMap<S, D>]
                               public partial class M
                               {
                                   private static void Cfg(MapConfig<S, D> c) => c.Construct(s => new D());
                               }
                               """;
            var (diags, _) = GeneratorTestHarness.Run(src);
            Assert.Equal("DWARF068", D068(diags)?.Id);
        }

        /// <summary>
        ///     DWARF068: <c>MapOr</c>'s member-selector refusal, its own emission site.
        /// </summary>
        [Fact]
        public void MapOr_with_method_call_selector_reports_DWARF068()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int? A { get; set; } }
                               public class D { public int A { get; set; } }
                               [DwarfMapper]
                               [GenerateMap<S, D>]
                               public partial class M
                               {
                                   private static int? Identity(int? x) => x;
                                   private static void Cfg(MapConfig<S, D> c) => c.MapOr(t => t.A, s => Identity(s.A), 5);
                               }
                               """;
            var (diags, _) = GeneratorTestHarness.Run(src);
            Assert.Equal("DWARF068", D068(diags)?.Id);
        }

        /// <summary>
        ///     DWARF068: <c>MapOr</c>'s fallback must be a compile-time constant — its own refusal, separate
        ///     from the selector one above.
        /// </summary>
        [Fact]
        public void MapOr_with_a_non_constant_fallback_reports_DWARF068()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int? A { get; set; } }
                               public class D { public int A { get; set; } }
                               [DwarfMapper]
                               [GenerateMap<S, D>]
                               public partial class M
                               {
                                   private static readonly int NotConst = 5;
                                   private static void Cfg(MapConfig<S, D> c) => c.MapOr(t => t.A, s => s.A, NotConst);
                               }
                               """;
            var (diags, _) = GeneratorTestHarness.Run(src);
            Assert.Equal("DWARF068", D068(diags)?.Id);
        }

        /// <summary>
        ///     DWARF068: <c>Value</c>'s target-selector refusal, its own emission site.
        /// </summary>
        [Fact]
        public void Value_with_method_call_selector_reports_DWARF068()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int A { get; set; } }
                               public class D { public int A { get; set; } public int Tag { get; set; } }
                               [DwarfMapper]
                               [GenerateMap<S, D>]
                               public partial class M
                               {
                                   private static int Identity(int x) => x;
                                   private static void Cfg(MapConfig<S, D> c) => c.Value(t => Identity(t.Tag), 99);
                               }
                               """;
            var (diags, _) = GeneratorTestHarness.Run(src);
            Assert.Equal("DWARF068", D068(diags)?.Id);
        }

        /// <summary>
        ///     <c>Value</c>'s METHOD-GROUP form (a computed value, not a constant) — the existing MapOr/Value
        ///     fixture only ever used the constant overload; the method-group arm had never fired.
        /// </summary>
        [Fact]
        public void Value_with_a_method_group_computes_the_member_with_no_diagnostic()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int A { get; set; } }
                               public class D { public int A { get; set; } public int Tag { get; set; } }
                               [DwarfMapper]
                               [GenerateMap<S, D>]
                               public partial class M
                               {
                                   private static int ComputeTag() => 99;
                                   private static void Cfg(MapConfig<S, D> c) => c.Value(t => t.Tag, ComputeTag);
                               }
                               """;
            var (diags, generated) = GeneratorTestHarness.Run(src);
            Assert.Null(D068(diags));
            Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
            Assert.Contains("ComputeTag()", generated, StringComparison.Ordinal);
        }

        /// <summary>
        ///     DWARF068: <c>Value</c>'s second argument must be a constant or a method group — its own refusal
        ///     when it's neither (an inline lambda).
        /// </summary>
        [Fact]
        public void Value_with_neither_a_constant_nor_a_method_group_reports_DWARF068()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int A { get; set; } }
                               public class D { public int A { get; set; } public int Tag { get; set; } }
                               [DwarfMapper]
                               [GenerateMap<S, D>]
                               public partial class M
                               {
                                   private static void Cfg(MapConfig<S, D> c) => c.Value(t => t.Tag, () => 99);
                               }
                               """;
            var (diags, _) = GeneratorTestHarness.Run(src);
            Assert.Equal("DWARF068", D068(diags)?.Id);
        }

        /// <summary>
        ///     TryReadMethodGroup's <c>MemberAccessExpressionSyntax</c> arm — every method-group fixture in the
        ///     suite passes a BARE identifier (<c>IdentifierNameSyntax</c>); a dotted method group
        ///     (<c>Helpers.Compute</c>, a different syntax node with the same meaning) had never been tried.
        /// </summary>
        [Fact]
        public void Value_with_a_dotted_method_group_computes_the_member_with_no_diagnostic()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int A { get; set; } }
                               public class D { public int A { get; set; } public int Tag { get; set; } }
                               [DwarfMapper]
                               [GenerateMap<S, D>]
                               public partial class M
                               {
                                   private static int ComputeTag() => 99;
                                   private static void Cfg(MapConfig<S, D> c) => c.Value(t => t.Tag, M.ComputeTag);
                               }
                               """;
            var (diags, generated) = GeneratorTestHarness.Run(src);
            Assert.Null(D068(diags));
            Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
            Assert.Contains("ComputeTag()", generated, StringComparison.Ordinal);
        }

        /// <summary>
        ///     DWARF069: the same destination member ('A' on D) is configured once by
        ///     <c>[MapProperty&lt;S,T&gt;]</c> AND once by a <c>MapConfig&lt;S,T&gt;</c> <c>.Map</c> call — a genuine
        ///     attribute-vs-config collision, caught by <c>ReportMapConfigConflicts</c> at the merge point.
        /// </summary>
        [Fact]
        public void Attribute_and_config_both_targeting_same_member_reports_DWARF069()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int A { get; set; } public int B { get; set; } }
                               public class D { public int A { get; set; } }
                               [DwarfMapper]
                               [GenerateMap<S, D>]
                               [MapProperty<S, D>("A", "A")]
                               public partial class M
                               {
                                   private static void Cfg(MapConfig<S, D> c) => c.Map(t => t.A, s => s.B);
                               }
                               """;
            var (diags, _) = GeneratorTestHarness.Run(src);
            Assert.Equal("DWARF069", D069(diags)?.Id);
        }

        /// <summary>
        ///     DWARF069: two <c>.Map</c> calls within the SAME config method targeting the same destination
        ///     member ('A' on D) — a config-vs-config collision.
        /// </summary>
        [Fact]
        public void Config_with_two_Map_calls_on_same_member_reports_DWARF069()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int A { get; set; } public int B { get; set; } }
                               public class D { public int A { get; set; } }
                               [DwarfMapper]
                               [GenerateMap<S, D>]
                               public partial class M
                               {
                                   private static void Cfg(MapConfig<S, D> c) => c.Map(t => t.A, s => s.A).Map(t => t.A, s => s.B);
                               }
                               """;
            var (diags, _) = GeneratorTestHarness.Run(src);
            Assert.Equal("DWARF069", D069(diags)?.Id);
        }

        /// <summary>
        ///     DWARF056 reuse: a <c>MapConfig&lt;S,Other&gt;</c> convention method targets a type pair
        ///     (S,Other) that has no <c>[GenerateMap]</c> (the class's only generated map is &lt;S,T&gt;) — the
        ///     generator's "matched nothing" sweep must flag it for a config-origin entry the same way it does for
        ///     an attribute-origin one, since config entries carry the same Consumed flag through pairProps.
        /// </summary>
        [Fact]
        public void MapConfig_targeting_a_never_mapped_pair_reports_DWARF056()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int A { get; set; } }
                               public class T { public int A { get; set; } }
                               public class Other { public int A { get; set; } }
                               [DwarfMapper]
                               [GenerateMap<S, T>]
                               public partial class M
                               {
                                   private static void Cfg(MapConfig<S, Other> c) => c.Map(t => t.A, s => s.A);
                               }
                               """;
            var (diags, _) = GeneratorTestHarness.Run(src);
            Assert.Contains(diags, d => d.Id == "DWARF056");
        }
    }
}
