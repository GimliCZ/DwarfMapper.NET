// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using DwarfMapper.TestInfrastructure;
using Xunit;
using Xunit.Abstractions;

namespace DwarfMapper.Generator.Tests
{
    // CA1062: theory parameters are supplied by [MemberData] (never null); validation would be noise.
#pragma warning disable CA1062

    /// <summary>
    ///     Exhaustive feature-COMBINATION fuzz. The per-feature tests and the FeatureInteractionCompileMatrix
    ///     cover each feature in isolation; this crosses the 3 reference-handling modes (None / Preserve / SetNull)
    ///     with subsets of the member-shaping features (rename, MapValue, unflatten, deep path, When, NullSubstitute)
    ///     — every combination includes a self-referential child so the Preserve/SetNull EMIT paths actually engage.
    ///     This is the surface that hid the unflatten×SetNull (non-compiling) and unflatten×Preserve (NRE) bugs:
    ///     the deferred-member emission was added to the main path but not the reference-handling paths. Every
    ///     generated combination must compile cleanly with no error diagnostic.
    /// </summary>
    public class FeatureCombinationFuzzTests
    {
        private readonly ITestOutputHelper _output;

        public FeatureCombinationFuzzTests(ITestOutputHelper output)
        {
            _output = output;
        }

        // Each feature contributes self-consistent source members, target members, method attributes, and any
        // helper methods. Member names are uniquely prefixed so features never collide when combined. The set
        // spans every member-level EMITTER: direct/rename, constant value, unflatten, deep path, conditional,
        // null-substitute, collection, dictionary, enum, nested object, narrowing/parse conversion, nullable,
        // and ignore.
        private static readonly (string Name, string Src, string Tgt, string Attr, string Helper)[] Features =
        {
            ("rename", "public int F1o { get; set; }", "public int F1 { get; set; }", "[MapProperty(\"F1o\", \"F1\")]", ""), ("mapvalue", "", "public string F2 { get; set; } = \"\";", "[MapValue(\"F2\", \"v2\")]", ""), ("unflatten", "public string F3c { get; set; } = \"\";", "public FzAddr F3 { get; set; } = new();",
                "[MapProperty(\"F3c\", \"F3.City\")]", ""),
            ("deeppath", "public FzInner F4i { get; set; } = new();", "public string F4 { get; set; } = \"\";",
                "[MapProperty(\"F4i.Name\", \"F4\")]", ""),
            ("when", "public int F5 { get; set; } public int F5t { get; set; }", "public int F5 { get; set; }",
                "[MapProperty(\"F5\", \"F5\", When = nameof(FzWhen))]",
                "private static bool FzWhen(FzSrc s) => s.F5t > 0;"),
            ("nullsubst", "public string? F6 { get; set; }", "public string F6 { get; set; } = \"\";",
                "[MapProperty(\"F6\", \"F6\", NullSubstitute = \"n6\")]", ""),
            ("collection", "public System.Collections.Generic.List<FzC> F7 { get; set; } = new();",
                "public System.Collections.Generic.List<FzCDto> F7 { get; set; } = new();", "", ""),
            ("dictionary", "public System.Collections.Generic.Dictionary<string,int> F8 { get; set; } = new();",
                "public System.Collections.Generic.Dictionary<string,int> F8 { get; set; } = new();", "", ""),
            ("enum", "public FzEnA F9 { get; set; }", "public FzEnB F9 { get; set; }", "", ""), ("nested", "public FzN F10 { get; set; } = new();", "public FzNDto F10 { get; set; } = new();", "", ""), ("narrow", "public long F11 { get; set; }", "public int F11 { get; set; }", "", ""),
            ("parse", "public string F12 { get; set; } = \"0\";", "public int F12 { get; set; }", "", ""), ("nullable", "public int? F13 { get; set; }", "public int? F13 { get; set; }", "", ""), ("ignore", "", "public int F14 { get; set; }", "[MapIgnore(\"F14\")]", ""), ("flatten", "public FzFl F15 { get; set; } = new();", "public int F15x { get; set; }", "[Flatten(\"F15\")]",
                ""),
            ("aftermap", "", "public int F16 { get; set; }", "[MapIgnore(\"F16\")]",
                "[AfterMap] private static void FzAfter(FzDst d) => d.F16 = 1;")
        };

        // Mode axis: a class attribute. Reference-handling modes (FullSubsets=true) cross with feature
        // singles+pairs+all — that is the interaction surface the deferred-member bug hid in. Config modes
        // (FullSubsets=false) cross with feature SINGLES — a lighter check that each config compiles with each
        // feature. Modes whose invalid combinations SHOULD error (strict ImplicitConversions × lossy
        // conversions; AsNull × non-nullable collection) are deliberately excluded here and covered by the
        // dedicated ConversionPolicy / NullCollections tests.
        private static readonly (string Name, string Attr, bool FullSubsets)[] Modes =
        {
            ("none", "[DwarfMapper]", true), ("preserve", "[DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]", true), ("setnull", "[DwarfMapper(OnCycle = OnCycleStrategy.SetNull)]", true),
            // Strict ImplicitConversions is crossed with the FULL subsets too — but it is a "should error"
            // mode: any subset that includes a lossy conversion (narrow long→int, parse string→int) MUST
            // surface DWARF038 (Error). ExpectedError() encodes that, so the matrix confirms both the
            // clean AND the caught-as-error outcomes exhaustively.
            ("strict", "[DwarfMapper(ImplicitConversions = false)]", true), ("caseinsensitive", "[DwarfMapper(CaseInsensitive = true)]", false), ("flexible", "[DwarfMapper(NameConvention = NameConvention.Flexible)]", false), ("byvalue", "[DwarfMapper(EnumStrategy = EnumStrategy.ByValue)]", false), ("setdefault", "[DwarfMapper(NullStrategy = NullStrategy.SetDefault)]", false),
            ("requireboth", "[DwarfMapper(RequiredMapping = RequiredMappingStrategy.Both)]", false)
        };

        // Feature indices that are LOSSY numeric conversions (narrow=10, parse=11) — under strict
        // ImplicitConversions these become a build error (DWARF038).
        private static readonly int[] LossyFeatures =
        {
            10, 11
        };

        // Method-kind axis: a construction mapper (T Map(S)) vs an update-into mapper (void Map(S, T dest)).
        // Update-into is a SEPARATE emitter that also assigns members — it had the same deferred-member bug.
        private static readonly string[] Kinds =
        {
            "construct", "update"
        };

        /// <summary>The exact diagnostic id a combination must surface, or null when it must compile clean.</summary>
        private static string? ExpectedError(string mode, int[] featureIdx)
        {
            return mode == "strict" && featureIdx.Any(i => LossyFeatures.Contains(i)) ? "DWARF038" : null;
        }

        public static IEnumerable<object[]> Combos()
        {
            var n = Features.Length;
            var singles = new List<int[]>();
            var full = new List<int[]>();
            for (var i = 0; i < n; i++)
            {
                singles.Add(new[]
                {
                    i
                });
                full.Add(new[]
                {
                    i
                });
            } // singles

            for (var i = 0; i < n; i++)
            for (var j = i + 1; j < n; j++)
                full.Add(new[]
                {
                    i, j
                }); // pairs

            // Order 3 (see TestPopulation.FeatureCombinationSubsetOrder): all C(16,3) = 560 triples, on every
            // emit-path consumer of the full subsets, on top of the singles and pairs where the deferred-member
            // bugs hid. Every subset is Full_power_set_compiles_on_every_emit_path, in a job of its own.
            if (TestPopulations.Count(TestPopulation.FeatureCombinationSubsetOrder) >= 3)
            {
                for (var i = 0; i < n; i++)
                for (var j = i + 1; j < n; j++)
                for (var k = j + 1; k < n; k++)
                    full.Add(new[]
                    {
                        i, j, k
                    }); // triples
            }

            full.Add(Enumerable.Range(0, n).ToArray()); // all features at once

            foreach (var kind in Kinds)
            foreach (var (mn, _, fullSubsets) in Modes)
            {
                // Update-into is None-semantics — only the default mode applies.
                if (kind == "update" && mn != "none")
                {
                    continue;
                }

                foreach (var sub in fullSubsets ? full : singles)
                    yield return new object[]
                    {
                        kind + "/" + mn + ":" + string.Join("+", sub.Select(i => Features[i].Name)), kind, mn, sub
                    };
            }
        }

        /// <summary>
        ///     The rows are dealt into four classes (round 34 E12, <see cref="TheoryParts" />): the 3,565 in one class
        ///     ran alone for the last 14 s of the run they were in.
        /// </summary>
        private const int Parts = 4;

        public static IEnumerable<object[]> Combos(int part)
        {
            return TheoryParts.Of(Combos(), part, Parts);
        }

        internal static void ResolvesAsExpected(string label, string kind, string refMode, int[] featureIdx)
        {
            _ = label;
            var src = BuildSource(kind, refMode, featureIdx);
            var expected = ExpectedError(refMode, featureIdx);
            if (expected is not null)
            {
                // A "should error" combination — confirm the exact diagnostic, cited.
                var (diags, _) = GeneratorTestHarness.Run(src, NullableContextOptions.Enable);
                Assert.True(diags.Any(d => d.Id == expected),
                    $"Expected {expected} for '{label}', got: " + string.Join(", ", diags.Select(d => d.Id).Distinct()));
            }
            else
            {
                // A valid combination — must compile clean with no error diagnostic. One generator run answers both
                // (round 34 E11); this ran Run for the diagnostics and EmitsCompilableCode, a second run, for the
                // compile errors.
                GeneratorAssert.CompilesClean(src, NullableContextOptions.Enable);
            }
        }

        // Full-scale exhaustion: the generator is stateless per run, so the entire 2^16 power set of member
        // features is run in parallel across the 3 construction emit-paths (None/Preserve/SetNull) AND
        // update-into = ~262k generated mappers, every one of which must compile. The [Theory] above gives
        // fast pairwise feedback; this [Fact] is the complete proof that no higher-order combination produces
        // non-compiling code on any member-assigning emitter path.
        [Fact]
        public void Full_power_set_compiles_on_every_emit_path()
        {
            // The COMPLETE proof: ~262k parallel compilations (full 2^16 power set × 3 construction emit-paths
            // + update-into), ~10 min wall-clock (10.5 min on 6 cores / 12 threads, 2026-10-27). Gated behind
            // DWARF_FUZZ_FULL=1 so routine `dotnet test` stays fast — the always-on pairwise [Theory] above covers
            // the interaction surface where bugs live.
            // Runs nightly in ci.yml's own fuzz-exhaustion job, and locally in housekeeping's stage 2/4. Until
            // round 34 this said "CI/nightly runs the full exhaustion" while no CI job set the variable.
            if (Environment.GetEnvironmentVariable("DWARF_FUZZ_FULL") != "1")
            {
                return;
            }

            var n = Features.Length;
            var emitModes = Modes.Where(m => m.FullSubsets && m.Name != "strict").Select(m => m.Name).ToArray();
            var failures = new ConcurrentBag<string>();
            var compiled = 0;
            Parallel.For(0,
                1 << n,
                mask =>
                {
                    var sub = new List<int>(n);
                    for (var i = 0; i < n; i++)
                        if ((mask & (1 << i)) != 0)
                        {
                            sub.Add(i);
                        }

                    var arr = sub.ToArray();
                    foreach (var mode in emitModes) CompileInto(failures, "construct", mode, arr);
                    CompileInto(failures, "update", "none", arr);
                    Interlocked.Add(ref compiled, emitModes.Length + 1);
                });
            Assert.True(failures.IsEmpty,
                failures.Count + " power-set combination(s) produced non-compiling code, e.g.: " + string.Join(" | ", failures.Take(8)));

            // Complete, not merely green: every subset on every path. The line below is what ci.yml's
            // fuzz-exhaustion job reads to tell this run from the early return above.
            Assert.Equal((1 << n) * (emitModes.Length + 1), compiled);
            _output.WriteLine($"power set: {1 << n} subsets x {emitModes.Length + 1} emit paths = {compiled} compilations, 0 failures");
        }

        private static void CompileInto(ConcurrentBag<string> failures, string kind, string mode, int[] sub)
        {
            var src = BuildSource(kind, mode, sub);
            var errs = GeneratorTestHarness.RunAndGetCompilationErrors(src);
            if (errs.Length > 0)
            {
                failures.Add(kind +
                             "/" +
                             mode +
                             ":" +
                             string.Join("+", sub.Select(i => Features[i].Name)) +
                             " -> " +
                             errs[0].Id);
            }
        }

        private static string BuildSource(string kind, string mode, int[] featureIdx)
        {
            var refAttr = Modes.First(r => r.Name == mode).Attr;
            var srcMembers = new StringBuilder();
            var tgtMembers = new StringBuilder();
            var attrs = new StringBuilder();
            var helpers = new StringBuilder();
            foreach (var i in featureIdx)
            {
                var f = Features[i];
                srcMembers.Append(' ').Append(f.Src);
                tgtMembers.Append(' ').Append(f.Tgt);
                if (f.Attr.Length > 0)
                {
                    attrs.Append("    ").Append(f.Attr).Append('\n');
                }

                if (f.Helper.Length > 0)
                {
                    helpers.Append("    ").Append(f.Helper).Append('\n');
                }
            }

            var sb = new StringBuilder();
            sb.Append("using DwarfMapper;\n#nullable enable\nnamespace Fz;\n");
            // Self-referential child forces the Preserve/SetNull (and update-into recursion) path to engage.
            sb.Append("public class FzNode { public int V { get; set; } public FzNode? Next { get; set; } }\n");
            sb.Append("public class FzNodeDto { public int V { get; set; } public FzNodeDto? Next { get; set; } }\n");
            sb.Append("public class FzAddr { public string City { get; set; } = \"\"; }\n");
            sb.Append("public class FzInner { public string Name { get; set; } = \"\"; }\n");
            sb.Append("public class FzC { public int X { get; set; } }\n");
            sb.Append("public class FzCDto { public int X { get; set; } }\n");
            sb.Append("public class FzN { public int Y { get; set; } }\n");
            sb.Append("public class FzNDto { public int Y { get; set; } }\n");
            sb.Append("public enum FzEnA { A, B }\n");
            sb.Append("public enum FzEnB { A, B }\n");
            sb.Append("public class FzFl { public int F15x { get; set; } }\n");
            sb.Append("public class FzSrc { public FzNode Child { get; set; } = new();").Append(srcMembers).Append(" }\n");
            sb.Append("public class FzDst { public FzNodeDto Child { get; set; } = new();").Append(tgtMembers)
                .Append(" }\n");
            sb.Append(refAttr).Append("\npublic partial class FzM\n{\n");
            sb.Append(attrs);
            sb.Append(kind == "update"
                ? "    public partial void Map(FzSrc s, FzDst dest);\n"
                : "    public partial FzDst Map(FzSrc s);\n");
            sb.Append(helpers);
            sb.Append("}\n");
            return sb.ToString();
        }
    }

    // Round 34 (E12): FeatureCombinationFuzzTests's heavy theory, dealt into parts by TheoryParts so the parts run in
    // parallel; each part is a class of its own because xunit runs one class's tests one after another.
    public sealed class FeatureCombinationFuzzTestsPart0
    {
        [Theory]
        [MemberData(nameof(FeatureCombinationFuzzTests.Combos), 0, MemberType = typeof(FeatureCombinationFuzzTests))]
        public void Feature_combination_resolves_as_expected(string label, string kind, string refMode, int[] featureIdx)
        {
            FeatureCombinationFuzzTests.ResolvesAsExpected(label, kind, refMode, featureIdx);
        }
    }

    public sealed class FeatureCombinationFuzzTestsPart1
    {
        [Theory]
        [MemberData(nameof(FeatureCombinationFuzzTests.Combos), 1, MemberType = typeof(FeatureCombinationFuzzTests))]
        public void Feature_combination_resolves_as_expected(string label, string kind, string refMode, int[] featureIdx)
        {
            FeatureCombinationFuzzTests.ResolvesAsExpected(label, kind, refMode, featureIdx);
        }
    }

    public sealed class FeatureCombinationFuzzTestsPart2
    {
        [Theory]
        [MemberData(nameof(FeatureCombinationFuzzTests.Combos), 2, MemberType = typeof(FeatureCombinationFuzzTests))]
        public void Feature_combination_resolves_as_expected(string label, string kind, string refMode, int[] featureIdx)
        {
            FeatureCombinationFuzzTests.ResolvesAsExpected(label, kind, refMode, featureIdx);
        }
    }

    public sealed class FeatureCombinationFuzzTestsPart3
    {
        [Theory]
        [MemberData(nameof(FeatureCombinationFuzzTests.Combos), 3, MemberType = typeof(FeatureCombinationFuzzTests))]
        public void Feature_combination_resolves_as_expected(string label, string kind, string refMode, int[] featureIdx)
        {
            FeatureCombinationFuzzTests.ResolvesAsExpected(label, kind, refMode, featureIdx);
        }
    }
}
