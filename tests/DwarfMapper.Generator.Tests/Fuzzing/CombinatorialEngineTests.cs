// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using DwarfMapper.Testing;
using Microsoft.CodeAnalysis;
using DwarfMapper.TestInfrastructure;
using Xunit;

namespace DwarfMapper.Generator.Tests.Fuzzing
{
    // ─── Default-tier exhaustive tests (depth ≤1) ────────────────────────────────
// NOTE (C9): [Trait("tier","exhaustive")] only ENABLES filtering — it does NOT
// automatically exclude these tests from the default 'dotnet test' run. To skip
// them you must explicitly pass --filter "tier!=exhaustive". Without that filter
// ALL tests in this class run as part of the normal suite.

/// <summary>
///     Plan 19 Part E — exhaustive combinatorial engine (depth ≤1).
///     Matrix: ~20 basic types × 11 shapes × 2 variants.
///     Each cell: generate source, run DwarfGenerator, assert no unexpected diagnostic,
///     emit assembly, materialize via ObjectFactoryV2, map, verify via GraphOracleComparer.
///     Failure messages include seed + cell identity + generated source for repro.
/// </summary>
public class CombinatorialEngineTests
    {
        // ── Matrix data ──────────────────────────────────────────────────────────
        // Rows are cell KEYS, so xunit runs each cell as its own test case (MatrixCell.Key says why).
        public static TheoryData<string> DepthOneIdentityCells()
        {
            return CombinatorialSchema.Keys(CombinatorialSchema.DepthOneMatrix().Where(c => c.Variant == MatrixVariant.Identity));
        }

        public static TheoryData<string> DepthOneDivergentCells()
        {
            return CombinatorialSchema.Keys(CombinatorialSchema.DepthOneMatrix().Where(c => c.Variant == MatrixVariant.TypeDivergent));
        }

        // ── Identity variant ────────────────────────────────────────────────────

        /// <summary>
        ///     The identity cells are dealt into four classes (round 34 E12, <see cref="TheoryParts" />): their 692
        ///     rows in one class finished build-test's run 5 s after an even spread would have.
        /// </summary>
        private const int Parts = 4;

        public static TheoryData<string> DepthOneIdentityCells(int part)
        {
            return CombinatorialSchema.Keys(TheoryParts.Of(
                CombinatorialSchema.DepthOneMatrix().Where(c => c.Variant == MatrixVariant.Identity), part, Parts));
        }

        internal static void IdentityCell(string key)
        {
            var cell = CombinatorialSchema.Cell(key);

            // 1. Run generator — no unexpected DWARF errors allowed. The same run emits the assembly checked in step 2.
            var (diagnostics, generatedSource, asm, emitErrors) = GeneratorTestHarness.RunAndEmit(cell.Source);
            var unexpectedErrors = diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .ToList();
            if (unexpectedErrors.Count != 0)
            {
                Assert.Fail(FormatCellFailure(cell,
                    "generator produced unexpected errors",
                    string.Join(", ",
                        unexpectedErrors.Select(d => d.Id + ": " + d.GetMessage(CultureInfo.InvariantCulture))),
                    generatedSource));
            }

            // 2. Emit assembly
            if (asm is null)
            {
                Assert.Fail(FormatCellFailure(cell,
                    "assembly emit failed",
                    string.Join(", ", emitErrors.Select(e => e.Id + ": " + e.GetMessage(CultureInfo.InvariantCulture))),
                    generatedSource));
            }

            // 3. Materialize, map, and verify (where the type supports it)
            TryMapAndVerify(cell, asm, generatedSource);
        }

        // ── Type-divergent variant ───────────────────────────────────────────────

        [Theory]
        [MemberData(nameof(DepthOneDivergentCells))]
        public void Divergent_cell_compiles_emits_and_maps(string key)
        {
            var cell = CombinatorialSchema.Cell(key);

            var (diagnostics, generatedSource, asm, emitErrors) = GeneratorTestHarness.RunAndEmit(cell.Source);
            var unexpectedErrors = diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                // DWARF027 (unsupported collection) is expected and acceptable
                .Where(d => d.Id != "DWARF027")
                .ToList();
            if (unexpectedErrors.Count != 0)
            {
                Assert.Fail(FormatCellFailure(cell,
                    "generator produced unexpected errors",
                    string.Join(", ",
                        unexpectedErrors.Select(d => d.Id + ": " + d.GetMessage(CultureInfo.InvariantCulture))),
                    generatedSource));
            }

            if (asm is null)
            {
                Assert.Fail(FormatCellFailure(cell,
                    "assembly emit failed",
                    string.Join(", ", emitErrors.Select(e => e.Id + ": " + e.GetMessage(CultureInfo.InvariantCulture))),
                    generatedSource));
            }

            TryMapAndVerify(cell, asm, generatedSource);
        }

        // ── Private helpers ──────────────────────────────────────────────────────

        private static void TryMapAndVerify(MatrixCell cell, Assembly asm, string generatedSource)
        {
            var srcType = asm.GetType("Cmb.CmbSrc");
            var dstType = asm.GetType("Cmb.CmbDst");
            var mapperType = asm.GetType("Cmb.CmbMapper");
            if (srcType is null || dstType is null || mapperType is null)
            {
                return; // structural issue already caught by emit test
            }

            var mapper = Activator.CreateInstance(mapperType)!;
            var mapMethod = mapperType.GetMethod("Map",
                new[]
                {
                    srcType
                });
            if (mapMethod is null)
            {
                return;
            }

            var rng = new Random(cell.Seed);
            object? srcInstance;
            try
            {
                srcInstance = ObjectFactoryV2.Create(srcType, rng, 0);
            }
            catch (TargetInvocationException ex)
            {
                Assert.Fail(FormatCellFailure(cell,
                    "ObjectFactoryV2.Create threw (TargetInvocationException)",
                    ex.InnerException?.Message ?? ex.Message,
                    generatedSource));
                return;
            }
            catch (InvalidOperationException ex)
            {
                Assert.Fail(FormatCellFailure(cell,
                    "ObjectFactoryV2.Create threw (InvalidOperationException)",
                    ex.Message,
                    generatedSource));
                return;
            }

            object? dstInstance;
            try
            {
                dstInstance = mapMethod.Invoke(mapper,
                    new[]
                    {
                        srcInstance
                    });
            }
            catch (TargetInvocationException tie) when (tie.InnerException is not null)
            {
                Assert.Fail(FormatCellFailure(cell,
                    "mapper.Map threw at runtime",
                    tie.InnerException.GetType().Name + ": " + tie.InnerException.Message,
                    generatedSource));
                return;
            }

            if (dstInstance is null)
            {
                Assert.Fail(FormatCellFailure(cell, "mapper returned null", "(no further info)", generatedSource));
                return;
            }

            // Value verification: src.Val and dst.Val should be equal (accounting for widenings)
            VerifyValMember(cell, srcType, srcInstance!, dstType, dstInstance, generatedSource);
        }

        private static void VerifyValMember(
            MatrixCell cell,
            Type srcType,
            object srcInstance,
            Type? dstType,
            object? dstInstance,
            string generatedSource)
        {
            if (dstInstance is null)
            {
                return; // caught above
            }

            var srcProp = srcType.GetProperty("Val", BindingFlags.Public | BindingFlags.Instance);
            if (srcProp is null)
            {
                return; // shouldn't happen
            }

            var dstProp = dstType?.GetProperty("Val", BindingFlags.Public | BindingFlags.Instance);
            if (dstProp is null)
            {
                return;
            }

            var sv = srcProp.GetValue(srcInstance);
            var dv = dstProp.GetValue(dstInstance);

            var diffs = GraphOracleComparer.CrossTypeDiff(sv,
                dv,
                srcProp.PropertyType,
                dstProp.PropertyType,
                "Val");

            Assert.True(diffs.Count == 0,
                FormatCellFailure(cell,
                    "value not preserved after mapping",
                    GraphOracleComparer.RenderValueDiff(diffs),
                    generatedSource));
        }

        private static string FormatCellFailure(
            MatrixCell cell,
            string reason,
            string details,
            string generatedSource)
        {
            return new StringBuilder()
                .AppendLine("CELL [" +
                            cell.BasicType +
                            " × " +
                            cell.ShapeName +
                            " × " +
                            cell.Variant +
                            "] seed=" +
                            cell.Seed.ToString(CultureInfo.InvariantCulture))
                .AppendLine("REASON: " + reason)
                .AppendLine("DETAILS: " + details)
                .AppendLine("--- generated ---")
                .AppendLine(generatedSource)
                .AppendLine("--- source ---")
                .AppendLine(cell.Source)
                .ToString();
        }
    }

// ─── Exhaustive-tier depth-2 tests ───────────────────────────────────────────

/// <summary>
///     Plan 19 Part E — depth-2 combinatorial cells (heavier; tagged exhaustive tier).
///     Sample-subset of basic types × depth-2 shapes.
///     Tag [Trait("tier","exhaustive")] so default dotnet test doesn't include them unless filtered.
/// </summary>
public class CombinatorialDepthTwoTests
    {
        // Rows are cell KEYS, so xunit runs each cell as its own test case (MatrixCell.Key says why).
        public static TheoryData<string> DepthTwoCells()
        {
            return CombinatorialSchema.Keys(CombinatorialSchema.DepthTwoMatrix());
        }

        [Trait("tier", "exhaustive")]
        [Theory]
        [MemberData(nameof(DepthTwoCells))]
        public void DepthTwo_cell_compiles_and_maps(string key)
        {
            var cell = CombinatorialSchema.Cell(key);

            // One driver run for the diagnostics and the emitted assembly (round 34 E7).
            var (diagnostics, generatedSource, asm, emitErrors) = GeneratorTestHarness.RunAndEmit(cell.Source);
            var unexpectedErrors = diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error && d.Id != "DWARF027")
                .ToList();
            Assert.True(unexpectedErrors.Count == 0,
                "Cell [" +
                cell.BasicType +
                " × " +
                cell.ShapeName +
                "] seed=" +
                cell.Seed.ToString(CultureInfo.InvariantCulture) +
                "\n" +
                "Errors: " +
                string.Join(", ", unexpectedErrors.Select(d => d.Id)) +
                "\n" +
                cell.Source);

            Assert.True(asm is not null,
                "Cell [" +
                cell.BasicType +
                " × " +
                cell.ShapeName +
                "] seed=" +
                cell.Seed.ToString(CultureInfo.InvariantCulture) +
                " emit failed: " +
                string.Join(", ", emitErrors.Select(e => e.Id)));

            // Also verify maps correctly. CombinatorialSchema declares all of these - CmbSrc, CmbDst and CmbMapper's
            // partial Map - and the emit above succeeded, so a missing one means the schema and this test drifted
            // apart. That used to end the test here, passing, before anything was mapped.
            var srcType = asm.GetType("Cmb.CmbSrc");
            var dstType = asm.GetType("Cmb.CmbDst");
            var mapperType = asm.GetType("Cmb.CmbMapper");
            Assert.NotNull(srcType);
            Assert.NotNull(dstType);
            Assert.NotNull(mapperType);

            var mapper = Activator.CreateInstance(mapperType);
            Assert.NotNull(mapper);
            var mapMethod = mapperType.GetMethod("Map",
                new[]
                {
                    srcType
                });
            Assert.NotNull(mapMethod);

            var rng = new Random(cell.Seed);
            var srcInstance = ObjectFactoryV2.Create(srcType, rng, 0);
            try
            {
                var dstInstance = mapMethod.Invoke(mapper,
                    new[]
                    {
                        srcInstance
                    });
                Assert.IsType(dstType, dstInstance);
            }
            catch (TargetInvocationException tie) when (tie.InnerException is not null)
            {
                Assert.Fail("Cell [" +
                            cell.BasicType +
                            " × " +
                            cell.ShapeName +
                            "] seed=" +
                            cell.Seed.ToString(CultureInfo.InvariantCulture) +
                            " Map threw: " +
                            tie.InnerException.GetType().Name +
                            ": " +
                            tie.InnerException.Message +
                            "\n" +
                            generatedSource);
            }
        }
    }

// ─── Extended behavioral fuzz ─────────────────────────────────────────────────

/// <summary>
///     Extended behavioral fuzz that uses GraphOracleComparer.CrossTypeDiff for cross-type
///     comparison — covers a fresh batch of seeds using the new oracle.
/// </summary>
public class ExtendedBehavioralFuzzTests
    {
        public static IEnumerable<object[]> Seeds()
        {
            // 400 seeds, 200-599, no overlap with the other fuzz families' — see
            // TestPopulation.ExtendedBehavioralSeeds.
            return Enumerable.Range(200, TestPopulations.Count(TestPopulation.ExtendedBehavioralSeeds))
                .Select(i => new object[]
                {
                    i
                });
        }

        [Theory]
        [MemberData(nameof(Seeds))]
        public void Oracle_crosstype_diff_catches_no_false_positives(int seed)
        {
            var src = SyntheticSchema.GenerateBehavioral(seed);
            var (asm, errors) = GeneratorTestHarness.EmitAssembly(src);
            Assert.True(asm is not null,
                "seed=" +
                seed.ToString(CultureInfo.InvariantCulture) +
                " emit failed: " +
                string.Join(", ", errors.Select(e => e.Id)) +
                "\n" +
                src);

            var srcType = asm.GetType("Fuzz.Src")!;
            var dstType = asm.GetType("Fuzz.Dst")!;
            var mapperType = asm.GetType("Fuzz.FuzzMapper")!;
            var mapper = Activator.CreateInstance(mapperType)!;
            var map = mapperType.GetMethod("Map")!;

            var rng = new Random(seed);
            var srcInstance = ObjectFactoryV2.Create(srcType, rng, 0)!;
            var dstInstance = map.Invoke(mapper,
                new[]
                {
                    srcInstance
                })!;

            var diffs = GraphOracleComparer.CrossTypeDiff(srcInstance,
                dstInstance,
                srcType,
                dstType);

            Assert.True(diffs.Count == 0,
                "seed=" +
                seed.ToString(CultureInfo.InvariantCulture) +
                " not value-preserving (oracle):\n" +
                GraphOracleComparer.RenderValueDiff(diffs) +
                "\n--- source ---\n" +
                src);
        }
    }

    // Round 34 (E12): CombinatorialEngineTests's heavy theory, dealt into parts by TheoryParts so the parts run in
    // parallel; each part is a class of its own because xunit runs one class's tests one after another.
    public sealed class CombinatorialEngineTestsPart0
    {
        [Theory]
        [MemberData(nameof(CombinatorialEngineTests.DepthOneIdentityCells), 0, MemberType = typeof(CombinatorialEngineTests))]
        public void Identity_cell_compiles_emits_and_maps(string key)
        {
            CombinatorialEngineTests.IdentityCell(key);
        }
    }

    public sealed class CombinatorialEngineTestsPart1
    {
        [Theory]
        [MemberData(nameof(CombinatorialEngineTests.DepthOneIdentityCells), 1, MemberType = typeof(CombinatorialEngineTests))]
        public void Identity_cell_compiles_emits_and_maps(string key)
        {
            CombinatorialEngineTests.IdentityCell(key);
        }
    }

    public sealed class CombinatorialEngineTestsPart2
    {
        [Theory]
        [MemberData(nameof(CombinatorialEngineTests.DepthOneIdentityCells), 2, MemberType = typeof(CombinatorialEngineTests))]
        public void Identity_cell_compiles_emits_and_maps(string key)
        {
            CombinatorialEngineTests.IdentityCell(key);
        }
    }

    public sealed class CombinatorialEngineTestsPart3
    {
        [Theory]
        [MemberData(nameof(CombinatorialEngineTests.DepthOneIdentityCells), 3, MemberType = typeof(CombinatorialEngineTests))]
        public void Identity_cell_compiles_emits_and_maps(string key)
        {
            CombinatorialEngineTests.IdentityCell(key);
        }
    }
}
