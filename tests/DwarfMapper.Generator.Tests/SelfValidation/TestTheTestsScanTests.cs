// SPDX-License-Identifier: GPL-2.0-only

// Test-the-tests meta-suite.
// Purpose: catch hollowness and coverage gaps in the test suite itself, so that
// adding a new feature / attribute / enum value / collection target automatically
// fails if the test suite hasn't been updated.
//
//  Scan T1 — Hollow-test detector: every [Fact]/[Theory] method must contain a
//             real assertion (Assert.*, Verifier.Verify, Record.Exception, .ShouldBe).
//             Delegation to an in-file helper that contains assertions is also accepted
//             (Roslyn intra-file method resolution).  Methods with no assertion of any
//             kind, even indirectly, are HOLLOW.
//
//  Scan T2 — Feature-attribute in FeatureInteractionCompileMatrix: every public
//             Attribute type from DwarfMapper.dll must appear (by usage name) in
//             FeatureInteractionCompileMatrixTests.cs, or be in MatrixExemptAttributes.
//
//  Scan T3 — Enum-value in matrix or tests: every public enum VALUE from
//             DwarfMapper.dll must appear in the FIM source OR in a test source file.
//             (T3b, the TargetKind half, was superseded 2026-08-17 — see its banner.)

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace DwarfMapper.Generator.Tests.SelfValidation
{
    // ── Exemption lists ───────────────────────────────────────────────────────────

    /// <summary>
    ///     Attribute types exempt from the FeatureInteractionCompileMatrix coverage requirement.
    ///     Keep this list tiny and justified; it must only SHRINK — never grow without explicit
    ///     justification added as a comment.
    ///     RoundTrip         — pairing/verification feature, orthogonal to all others; the matrix
    ///     would need a *pair* of methods and an emit step, making it a full
    ///     integration scenario, not a compile-matrix case.  Covered by
    ///     RoundTripGenTests + integration tests.
    ///     DwarfMapperConstructor — constructor-selection marker; must live on the constructor,
    ///     not on the mapping method, so it's structurally incompatible with
    ///     the method-level matrix format.  Covered by ConstructorMappingTests.
    ///     DwarfMapperOptions — an ASSEMBLY-level compile-time option (controls generated-extension
    ///     visibility); it is not a per-mapping feature and has no method-level
    ///     matrix form.  Covered by FacadeExtensionsGeneratorTests.
    ///     DwarfProvidesMap / DwarfRequiresMap / UsesMap / DwarfMapperValidationRoot — the ambient
    ///     cross-assembly registry infrastructure (generator-emitted manifests, the
    ///     consumption marker, and the validation-root marker). None affect a single
    ///     mapping's generated output, so they have no per-mapping compile-matrix form.
    ///     Covered by AmbientManifestAttributesTests + AmbientRegistryTests (and the
    ///     ambient-registry generator/validation tests).
    /// </summary>
    file static class MatrixExemptAttributes
    {
        public static readonly IReadOnlySet<string> UsageNames =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "RoundTrip",
                "DwarfMapperConstructor",
                // DwarfMapper.MapToAttribute: the [MapTo] front door handled by MapToGenerator, not the
                // [DwarfMapper] partial-class pipeline the FIM matrix covers. Has its own coverage
                // (RegistryMapTo*RuntimeTests). Remove if [MapTo] folds into the main pipeline/matrix.
                "MapTo",
                "DwarfMapperOptions",
                // DwarfMapperDefaults: an ASSEMBLY-GLOBAL default-options marker, not a per-mapper feature the
                // FIM matrix crosses. It cannot be a matrix case (one [assembly:] attribute re-defaults the whole
                // matrix). Its layering is covered by AssemblyDefaultsTests.
                "DwarfMapperDefaults",
                "DwarfProvidesMap",
                "DwarfRequiresMap",
                "UsesMap",
                "DwarfMapperValidationRoot"
            };
    }

    /// <summary>
    ///     Test class-name prefixes whose [Fact]/[Theory] methods are legitimately
    ///     assertion-free in their OWN body — because they return a Task&lt;VerifyResult&gt;
    ///     from Verifier.Verify, which is the assertion mechanism at the runner level.
    ///     Every entry must be justified.  This list MUST only SHRINK.
    ///     SnapshotSuite — partial class; all methods are of the form
    ///     return Verifier.Verify(generated);
    ///     The Verify infrastructure throws on mismatch — the return-value IS the assertion.
    /// </summary>
    file static class HollowAllowlist
    {
        public static readonly IReadOnlySet<string> ClassNamePrefixes =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "SnapshotSuite"
            };
    }

// ─────────────────────────────────────────────────────────────────────────────
// The meta-test class
// ─────────────────────────────────────────────────────────────────────────────

    public sealed class TestTheTestsScanTests
    {
        /// <summary>This file's own name — excluded from any corpus it would otherwise pollute.</summary>
        private const string ThisFile = "TestTheTestsScanTests.cs";
        // ── Assembly & path resolution (mirrors AssemblyScanTests) ───────────────

        private static readonly Assembly DwarfMapperAssembly =
            typeof(DwarfMapperAttribute).Assembly;

        private static readonly Lazy<string> AllTestSourceText = new(() =>
            string.Concat(TestSources().Select(File.ReadAllText)));

        /// <summary>
        ///     The test-source blob with this file removed, for scans whose needles could otherwise be satisfied
        ///     by this file's own text (a qualified enum value written into a comment, for instance) rather than
        ///     by genuine coverage elsewhere — the same convention <c>AssemblyScanTests.TestSourceTextExcluding</c>
        ///     applies for the identical reason.
        /// </summary>
        private static readonly Lazy<string> TestSourceTextExcludingThisFile = new(() =>
            string.Concat(
                TestSources()
                    .Where(f => Path.GetFileName(f) != ThisFile)
                    .Select(File.ReadAllText)));

        private static readonly Lazy<string> FimSourceText = new(() => File.ReadAllText(FimFile));

        private static string RepoRoot { get; } = FindRepoRoot();

        /// <summary>Path to the FeatureInteractionCompileMatrix source file.</summary>
        private static string FimFile =>
            Path.Combine(RepoRoot,
                "tests",
                "DwarfMapper.Generator.Tests",
                "FeatureInteractionCompileMatrixTests.cs");

        private static string FindRepoRoot()
        {
            var dir = new DirectoryInfo(
                Path.GetDirectoryName(typeof(TestTheTestsScanTests).Assembly.Location)!);
            while (dir != null)
            {
                if (dir.GetFiles("DwarfMapper.NET.sln").Length > 0)
                {
                    return dir.FullName;
                }

                dir = dir.Parent;
            }

            throw new InvalidOperationException(
                "Cannot locate repository root: no DwarfMapper.NET.sln found walking upward from " +
                typeof(TestTheTestsScanTests).Assembly.Location);
        }

        private static IEnumerable<string> EnumerateSources(string subPath)
        {
            return Directory.EnumerateFiles(
                    Path.Combine(RepoRoot, subPath),
                    "*.cs",
                    SearchOption.AllDirectories)
                .Where(f => !f.Contains(
                    Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar,
                    StringComparison.Ordinal));
        }

        private static IEnumerable<string> TestSources()
        {
            return EnumerateSources("tests");
        }

        // ─────────────────────────────────────────────────────────────────────────
        // SCAN T1 — Hollow-test detector
        // ─────────────────────────────────────────────────────────────────────────

        /// <summary>
        ///     Parse every test .cs file with Roslyn.  Every [Fact]/[Theory] method body
        ///     must contain at least one ASSERTION — either directly or by calling a
        ///     method declared in the SAME file whose body contains an assertion.
        ///     Recognised direct assertion patterns:
        ///     Assert.            xunit Assert.* (True, False, Equal, Contains, etc.)
        ///     Verifier.Verify    Verify.Xunit snapshot assertion (return value = assertion)
        ///     await Verifier.    async snapshot
        ///     Record.Exception   xunit exception recorder
        ///     .ShouldBe          Shouldly (future-proof)
        ///     Intra-file delegation: if the method body calls a method (by simple name or
        ///     qualified with a file-local class) that is declared in the same source file
        ///     AND that callee's body contains a direct assertion, the caller is non-hollow.
        ///     Methods in HollowAllowlist.ClassNamePrefixes are skipped ONLY IF their body
        ///     contains a Verifier.Verify call (confirming the exemption is earned).
        /// </summary>
        [Fact]
        public void T1_No_Fact_or_Theory_method_is_hollow()
        {
            var hollow = new List<string>();

            foreach (var filePath in TestSources())
            {
                var text = File.ReadAllText(filePath);
                var tree = CSharpSyntaxTree.ParseText(text);
                var root = tree.GetRoot();

                // Build a map of all named method bodies in the file for intra-file resolution.
                // Multiple overloads of the same name are merged: if ANY overload contains an
                // assertion, the name is considered assertive.
                var fileMethodBodies = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var m in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
                {
                    var mName = m.Identifier.Text;
                    var mBody = GetMethodBodyText(m);
                    if (!fileMethodBodies.TryGetValue(mName, out var existing))
                    {
                        fileMethodBodies[mName] = mBody;
                    }
                    else
                    {
                        fileMethodBodies[mName] = existing + mBody; // merge: if any overload asserts, all pass
                    }
                }

                var factMethods = root.DescendantNodes()
                    .OfType<MethodDeclarationSyntax>()
                    .Where(m => IsFactOrTheory(m));

                foreach (var method in factMethods)
                {
                    var className = GetEnclosingClassName(method);
                    var methodName = method.Identifier.Text;

                    // ── Allowlist ──────────────────────────────────────────────
                    if (HollowAllowlist.ClassNamePrefixes
                        .Any(p => className.StartsWith(p, StringComparison.Ordinal)))
                    {
                        // Verify the allowlisted method genuinely uses Verifier.
                        var bodyText = GetMethodBodyText(method);
                        if (!ContainsVerifierCall(bodyText))
                        {
                            hollow.Add(
                                $"{Path.GetFileName(filePath)}::{className}::{methodName} " +
                                $"[in HollowAllowlist but has no Verifier.Verify call — not earned]");
                        }

                        continue;
                    }

                    // ── Direct assertion check ─────────────────────────────────
                    var body = GetMethodBodyText(method);
                    if (ContainsAssertion(body))
                    {
                        continue;
                    }

                    // ── Intra-file delegation check ────────────────────────────
                    // Extract all simple method-call names from the body and look them up
                    // in the file-local helper dictionary.
                    var calledNames = ExtractCalledMethodNames(method);
                    var delegatesAssertion = calledNames
                        .Any(name =>
                            fileMethodBodies.TryGetValue(name, out var calleeBody) &&
                            ContainsAssertion(calleeBody));

                    if (!delegatesAssertion)
                    {
                        hollow.Add($"{Path.GetFileName(filePath)}::{className}::{methodName}");
                    }
                }
            }

            Assert.True(hollow.Count == 0,
                "HOLLOW test(s) — [Fact]/[Theory] method(s) with no assertion (direct or via in-file helper):\n" +
                string.Join("\n", hollow.Select(h => "  " + h)) +
                "\nFix: add an Assert.* / Verifier.Verify / Record.Exception call (directly or via a helper), " +
                "or justify an exemption in HollowAllowlist.");
        }

        /// <summary>
        ///     Assert that every entry in HollowAllowlist.ClassNamePrefixes corresponds to
        ///     at least one class in the test sources (no stale entries).
        /// </summary>
        [Fact]
        public void T1b_HollowAllowlist_has_no_stale_entries()
        {
            var testText = AllTestSourceText.Value;

            var stale = HollowAllowlist.ClassNamePrefixes
                .Where(prefix => !testText.Contains(prefix, StringComparison.Ordinal))
                .ToList();

            Assert.True(stale.Count == 0,
                "HollowAllowlist.ClassNamePrefixes contains stale entries (class/prefix not found in test sources): " +
                string.Join(", ", stale));
        }

        // ─────────────────────────────────────────────────────────────────────────
        // SCAN T2 — Feature attribute in FeatureInteractionCompileMatrix
        // ─────────────────────────────────────────────────────────────────────────

        /// <summary>
        ///     Every public, non-abstract Attribute subclass in DwarfMapper.dll must have
        ///     its usage name appear in FeatureInteractionCompileMatrixTests.cs, UNLESS it
        ///     is in MatrixExemptAttributes.
        ///     Forces: new feature → must add a matrix case.
        ///     Usage-name derivation: strip backtick generic suffix first (e.g.
        ///     "MapDerivedTypeAttribute`2" → "MapDerivedTypeAttribute"), then strip
        ///     "Attribute" suffix (→ "MapDerivedType"), then deduplicate.  Both
        ///     MapDerivedTypeAttribute and MapDerivedTypeAttribute`2 resolve to "MapDerivedType".
        /// </summary>
        [Fact]
        public void T2_Every_feature_attribute_is_represented_in_FeatureInteractionCompileMatrix()
        {
            var fimText = FimSourceText.Value;

            var usageNames = GetAttributeUsageNames();

            var missing = usageNames
                .Where(name => !MatrixExemptAttributes.UsageNames.Contains(name))
                .Where(name => !fimText.Contains(name, StringComparison.Ordinal))
                .Select(name => $"[{name}]")
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();

            Assert.True(missing.Count == 0,
                "Feature attribute(s) not represented in FeatureInteractionCompileMatrixTests.cs:\n" +
                string.Join("\n", missing.Select(m => "  " + m)) +
                "\nFix: add a FimMatrixCase that exercises each missing attribute, " +
                "or add it to MatrixExemptAttributes with a justification.");
        }

        /// <summary>
        ///     Assert that every entry in MatrixExemptAttributes still exists as a real
        ///     attribute in the DwarfMapper assembly (stale exemption detection).
        /// </summary>
        [Fact]
        public void T2b_MatrixExemptAttributes_has_no_stale_entries()
        {
            var knownUsageNames = GetAttributeUsageNames();

            var stale = MatrixExemptAttributes.UsageNames
                .Where(name => !knownUsageNames.Contains(name))
                .ToList();

            Assert.True(stale.Count == 0,
                "MatrixExemptAttributes contains stale entries (usage name not found in DwarfMapper.dll): " +
                string.Join(", ", stale));
        }

        // ─────────────────────────────────────────────────────────────────────────
        // SCAN T3 — Enum values in matrix or tests + TargetKind in matrix or tests
        // ─────────────────────────────────────────────────────────────────────────

        /// <summary>
        ///     Every public enum VALUE from DwarfMapper.dll must appear in the
        ///     FeatureInteractionCompileMatrix OR in any test source file.
        /// </summary>
        [Fact]
        public void T3a_Every_public_enum_value_appears_in_matrix_or_tests()
        {
            var fimText = FimSourceText.Value;
            var testText = TestSourceTextExcludingThisFile.Value;
            var combinedText = fimText + testText;

            var publicEnums = DwarfMapperAssembly
                .GetTypes()
                .Where(t => t.IsPublic && t.IsEnum)
                .ToList();

            // Qualified `EnumType.Value`, not the bare value name — a bare Contains("Throw"/"None"/"Exact") passes
            // vacuously off unrelated text, so the gate would falsely report common-word values as covered.
            var missing = new List<string>();
            foreach (var enumType in publicEnums)
            foreach (var valueName in Enum.GetNames(enumType))
                if (!combinedText.Contains($"{enumType.Name}.{valueName}", StringComparison.Ordinal))
                {
                    missing.Add($"{enumType.Name}.{valueName}");
                }

            Assert.True(missing.Count == 0,
                "Public enum value(s) with no coverage in the FIM or any test file (as qualified `EnumType.Value`):\n" +
                string.Join("\n", missing.Select(m => "  " + m)) +
                "\nFix: add a matrix case or test that uses the missing value.");
        }

        // ─────────────────────────────────────────────────────────────────────────
        // SCAN T3b — SUPERSEDED by CollectionCoverageSelfValidationTests (2026-08-17)
        //
        // Byte-for-byte the same defect as AssemblyScanTests' Scan6b, one file over, and removed for the same
        // reason: it asked whether each TargetKind value's BARE name appeared in the FIM source or anywhere
        // under tests/. Every value is a BCL type name — Array, List, HashSet, Queue, Stack, IEnumerable — so
        // the needles matched ordinary C# in unrelated files, and substring nesting made it worse: `List` was
        // discharged by any `IList`, `ISet` by any `IReadOnlySet`. Tightening it to the qualified
        // `TargetKind.Value` form (the repair Scan6a took) is not available here either: no test source writes
        // that form at all, because tests exercise the taxonomy through the mapped collection TYPE.
        //
        // CollectionCoverageSelfValidationTests reads the same enum reflectively — a new value still cannot
        // escape — and then demands the value be EMITTED by the combinatorial matrix and by the fuzz schema,
        // with ObjectFactoryV2 proven to populate the shape. Deleting Scan6b and leaving this one would have made
        // that fix cosmetic.
        // ─────────────────────────────────────────────────────────────────────────

        // ─────────────────────────────────────────────────────────────────────────
        // SCAN T4 (self-check) — Allowlist size gates
        // ─────────────────────────────────────────────────────────────────────────

        /// <summary>
        ///     Sanity gate: the HollowAllowlist prefix set is smaller than a hard limit,
        ///     preventing the allowlist from growing unbounded to silence the hollow detector.
        /// </summary>
        [Fact]
        public void T4a_HollowAllowlist_is_small()
        {
            const int MaxAllowedEntries = 3;
            Assert.True(
                HollowAllowlist.ClassNamePrefixes.Count <= MaxAllowedEntries,
                $"HollowAllowlist.ClassNamePrefixes has {HollowAllowlist.ClassNamePrefixes.Count} entries " +
                $"(limit: {MaxAllowedEntries}). The allowlist must only SHRINK. " +
                "Fix hollow tests instead of exempting them.");
        }

        /// <summary>
        ///     Sanity gate: the MatrixExemptAttributes set is smaller than a hard limit.
        /// </summary>
        [Fact]
        public void T4b_MatrixExemptAttributes_is_small()
        {
            // 3 historical (RoundTrip, DwarfMapperConstructor, DwarfMapperOptions) + 4 ambient cross-assembly
            // registry markers (DwarfProvidesMap/DwarfRequiresMap/UsesMap/DwarfMapperValidationRoot) — none of
            // which affect a single mapping's output, so none have a per-mapping compile-matrix form. Bumped
            // 4 -> 7 with that justification, then 7 -> 8 for MapTo (the [MapTo] front door is handled by
            // MapToGenerator, not the [DwarfMapper] FIM pipeline, and has its own RegistryMapTo*RuntimeTests),
            // then 8 -> 9 for DwarfMapperDefaults (an ASSEMBLY-GLOBAL default-options marker — one [assembly:]
            // attribute re-defaults the whole matrix, so it cannot be a per-mapper matrix case; covered by
            // AssemblyDefaultsTests, structurally the same exemption as DwarfMapperOptions).
            // The set must still only SHRINK from here.
            const int MaxAllowedEntries = 9;
            Assert.True(
                MatrixExemptAttributes.UsageNames.Count <= MaxAllowedEntries,
                $"MatrixExemptAttributes has {MatrixExemptAttributes.UsageNames.Count} entries " +
                $"(limit: {MaxAllowedEntries}). The exempt set must only SHRINK. " +
                "Fix missing matrix coverage instead of exempting attributes.");
        }

        /// <summary>
        ///     T5 — NEGATIVE CONTROL for the hollow detector itself.
        ///     <para>
        ///         T1 polices every <c>[Fact]</c>/<c>[Theory]</c> in the repo, and it does so through one predicate.
        ///         Everything above proves the SCAN's inputs are sane (the universe is non-empty, the allowlists are
        ///         small and unstale) — nothing proved the PREDICATE still discriminates. That asymmetry is
        ///         dangerous in one direction: if the predicate grows too STRICT it produces loud false positives
        ///         (a real test flagged hollow, someone notices immediately), but if it grows too PERMISSIVE T1
        ///         passes over genuinely assertion-free tests forever and reports success while checking nothing.
        ///     </para>
        ///     <para>
        ///         Not hypothetical: an IDE cleanup rewrote the snapshot suite's <c>Verifier.Verify(x)</c> into the
        ///         modern <c>Verify(x)</c>, a form <see cref="ContainsVerifierCall" /> did not recognise. That
        ///         landed on the loud side. The same edit in the other direction would have been silent.
        ///     </para>
        /// </summary>
        [Fact]
        public void T5_The_hollow_detector_still_discriminates()
        {
            // Bodies with NO assertion of any kind must be classified hollow. Driven through the REAL extraction
            // path (GetMethodBodyText -> ContainsAssertion), because comment stripping happens during extraction —
            // testing the predicate alone would miss exactly the comment case below.
            string[] hollow =
            [
                "var x = Compile(src);",
                "var result = Run(source); _ = result.Diagnostics;",
                "// Arrange / Act / Assert. (a comment, not an assertion)",
                "/* Assert.Equal would go here, but this test never got finished */ var x = Run();"
            ];
            foreach (var body in hollow)
                Assert.False(DetectsAssertion(body),
                    $"The hollow detector accepted an assertion-free body as assertive: {body}");

            // Every form the detector is documented to recognise must still be recognised. A regression here is
            // the loud direction, but it is exactly what broke once, so it is pinned too.
            string[] assertive =
            [
                "Assert.Equal(1, x);",
                "Assert.True(ok);",
                "Record.Exception(() => Run());",
                "actual.ShouldBe(expected);",
                "Assert.Fail(\"report\");",
                "return Verifier.Verify(generated);", // legacy VerifyXunit form
                "await Verifier.Verify(generated);",
                "return Verify(generated);", // modern form the cleanup introduced
                "await Verify(generated);"
            ];
            foreach (var body in assertive)
                Assert.True(DetectsAssertion(body),
                    $"The hollow detector no longer recognises a real assertion: {body}");

            // The snapshot-exemption gate is a narrower question than "is there an assertion" — an allowlisted
            // class earns its exemption ONLY by actually calling Verify. Both spellings must count, and a plain
            // Assert must NOT, or the allowlist would silently launder non-snapshot tests.
            Assert.True(ContainsVerifierCall("return Verify(generated);"));
            Assert.True(ContainsVerifierCall("return Verifier.Verify(generated);"));
            Assert.False(ContainsVerifierCall("Assert.Equal(1, x);"));
        }

        /// <summary>
        ///     Runs <paramref name="body" /> through the same path T1 uses on real files: wrap it in a method,
        ///     parse it, extract the body via <see cref="GetMethodBodyText" /> (which strips comments), then apply
        ///     <see cref="ContainsAssertion" />. Testing the predicate in isolation would not exercise extraction,
        ///     and extraction is where the comment-stripping lives.
        /// </summary>
        private static bool DetectsAssertion(string body)
        {
            var method = CSharpSyntaxTree
                .ParseText("class C { public async System.Threading.Tasks.Task M() { " + body + " } }")
                .GetRoot()
                .DescendantNodes()
                .OfType<MethodDeclarationSyntax>()
                .Single();

            return ContainsAssertion(GetMethodBodyText(method));
        }

        // ─────────────────────────────────────────────────────────────────────────
        // Helpers: attribute usage-name derivation
        // ─────────────────────────────────────────────────────────────────────────

        /// <summary>
        ///     Derives the C# usage name for each public non-abstract Attribute subclass in
        ///     DwarfMapper.dll, deduplicating (e.g. MapDerivedTypeAttribute and
        ///     MapDerivedTypeAttribute`2 both yield "MapDerivedType").
        ///     Algorithm:
        ///     1. Strip backtick-suffix (generic arity marker), e.g. "Foo`2" → "Foo".
        ///     2. Strip "Attribute" suffix, e.g. "FooAttribute" → "Foo".
        /// </summary>
        private static HashSet<string> GetAttributeUsageNames()
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            foreach (var t in DwarfMapperAssembly.GetTypes()
                         .Where(t => t.IsPublic &&
                                     !t.IsAbstract &&
                                     typeof(Attribute).IsAssignableFrom(t)))
            {
                var name = t.Name;
                // Step 1: strip generic arity ("`2" etc.)
                var bt = name.IndexOf('`', StringComparison.Ordinal);
                if (bt >= 0)
                {
                    name = name[..bt];
                }

                // Step 2: strip "Attribute" suffix
                if (name.EndsWith("Attribute", StringComparison.Ordinal))
                {
                    name = name[..^"Attribute".Length];
                }

                if (!string.IsNullOrEmpty(name))
                {
                    result.Add(name);
                }
            }

            return result;
        }

        // ─────────────────────────────────────────────────────────────────────────
        // Helpers: Roslyn-based method analysis
        // ─────────────────────────────────────────────────────────────────────────

        private static bool IsFactOrTheory(MethodDeclarationSyntax method)
        {
            foreach (var attrList in method.AttributeLists)
            foreach (var attr in attrList.Attributes)
            {
                var name = attr.Name.ToString();
                if (name is "Fact" or "Theory" or
                    "Xunit.Fact" or "Xunit.Theory" or
                    "FactAttribute" or "TheoryAttribute")
                {
                    return true;
                }
            }

            return false;
        }

        private static string GetEnclosingClassName(MethodDeclarationSyntax method)
        {
            var parent = method.Parent;
            while (parent != null)
            {
                if (parent is ClassDeclarationSyntax cls)
                {
                    return cls.Identifier.Text;
                }

                parent = parent.Parent;
            }

            return "<unknown>";
        }

        private static string GetMethodBodyText(MethodDeclarationSyntax method)
        {
            if (method.Body != null)
            {
                return StripComments(method.Body);
            }

            if (method.ExpressionBody != null)
            {
                return StripComments(method.ExpressionBody);
            }

            return string.Empty;
        }

        /// <summary>
        ///     Renders a body WITHOUT comment trivia. Assertion detection is substring-based, so
        ///     <c>ToFullString()</c> let a comment merely MENTIONING <c>Assert.</c> — an "Arrange / Act / Assert."
        ///     header, or a note explaining why an assertion was left out — count as the assertion itself. That is a
        ///     false negative in the one direction that fails silently: the method is genuinely assertion-free, and
        ///     T1 waves it through. Stripping comments means only real code can satisfy the check.
        /// </summary>
        private static string StripComments(SyntaxNode node)
        {
            var comments = node.DescendantTrivia()
                .Where(t => t.IsKind(SyntaxKind.SingleLineCommentTrivia) || t.IsKind(SyntaxKind.MultiLineCommentTrivia) || t.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia) || t.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia))
                .ToList();

            return comments.Count == 0
                ? node.ToFullString()
                : node.ReplaceTrivia(comments, (_, _) => default).ToFullString();
        }

        /// <summary>
        ///     Returns true when the body text contains at least one recognised assertion.
        /// </summary>
        private static bool ContainsAssertion(string bodyText)
        {
            return bodyText.Contains("Assert.", StringComparison.Ordinal) || ContainsVerifierCall(bodyText) || bodyText.Contains("Record.Exception", StringComparison.Ordinal) || bodyText.Contains(".ShouldBe", StringComparison.Ordinal) || bodyText.Contains("Assert.Fail(", StringComparison.Ordinal);
        }

        // A VerifyXunit snapshot assertion (the return value IS the assertion). Accepts both the legacy
        // `Verifier.Verify(...)` form and the modern static `Verify(...)` form (invoked as `return Verify(` /
        // `await Verify(`), so a code-style change between the two never makes a real snapshot test read as hollow.
        private static bool ContainsVerifierCall(string bodyText)
        {
            return bodyText.Contains("Verifier.Verify", StringComparison.Ordinal) || bodyText.Contains("await Verifier.", StringComparison.Ordinal) || bodyText.Contains("return Verify(", StringComparison.Ordinal) || bodyText.Contains("await Verify(", StringComparison.Ordinal);
        }

        /// <summary>
        ///     Extracts simple method-call names from a test method, so we can resolve
        ///     intra-file helper delegation.  We collect:
        ///     - InvocationExpression where the expression is a simple IdentifierName
        ///     (e.g. "NoErrors(src)")
        ///     - InvocationExpression where the expression is a MemberAccessExpression
        ///     (e.g. "Col.NoErrors(src)") — we take the member name part.
        /// </summary>
        private static IEnumerable<string> ExtractCalledMethodNames(MethodDeclarationSyntax method)
        {
            var bodyNode = method.Body as SyntaxNode ?? method.ExpressionBody;
            if (bodyNode is null)
            {
                yield break;
            }

            foreach (var invocation in bodyNode.DescendantNodes().OfType<InvocationExpressionSyntax>())
                switch (invocation.Expression)
                {
                    case IdentifierNameSyntax id:
                        yield return id.Identifier.Text;
                        break;

                    case MemberAccessExpressionSyntax ma:
                        yield return ma.Name.Identifier.Text;
                        break;
                }
        }
    }
}
