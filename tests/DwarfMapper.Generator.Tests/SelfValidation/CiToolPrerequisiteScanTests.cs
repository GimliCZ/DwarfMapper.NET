// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using DwarfMapper.Generator.Tests.Contracts;
using Xunit;

namespace DwarfMapper.Generator.Tests.SelfValidation
{
    /// <summary>
    ///     <b>A CI job that can reach a tool-dependent test must install the tool.</b>
    ///     <para>
    ///         <see cref="EmittedIlIsVerifiableTests" /> enforces the ruling that every method DwarfMapper emits
    ///         is verifiable IL, and it FAILS LOUDLY rather than skipping when <c>ilverify</c> is absent — "a
    ///         machine that cannot verify the IL cannot make this claim either, so absence is a loud failure, not
    ///         a skip". That design is deliberate and is not what this test guards. What it guards is the
    ///         consequence: a loud test is only useful if every job that runs it can actually satisfy it.
    ///     </para>
    ///     <para>
    ///         <b>The regression this exists for.</b> Round 29 added the tool install to <c>build-test</c> and to
    ///         <c>deep-test</c>, and stopped there. Three other jobs run the suite in a way that reaches the same
    ///         test — <c>roslyn-forward-compat</c> and <c>preview-sdk-canary</c> with the surface matrix filtered
    ///         out, as every per-push job ran then, and <c>cross-platform</c> with no filter at all. The
    ///         first of those went red the moment the round-29 PR reached CI, with two failures reading
    ///         <i>"ilverify is not on PATH"</i>; the other two are schedule-gated and would have failed on the
    ///         next nightly instead, which is the more expensive place to find out.
    ///     </para>
    ///     <para>
    ///         The fix was three lines of YAML. The reason this test exists rather than only those three lines is
    ///         that nothing else would notice the FOURTH job, whenever someone adds one.
    ///     </para>
    ///     <para>
    ///         <b>Round 33: the next one did not say <c>dotnet test</c>.</b> The <c>mutation</c> matrix runs the suite
    ///         through <c>dotnet stryker</c>, whose initial test run reaches the same two facts, and this scan only
    ///         recognised the suite by the other spelling. That job never installed the tool, so every leg log read,
    ///         from the generator leg's on 2026-10-04 to all six of PR #9's, logged "2 tests are failing. Stryker will
    ///         continue but outcome will be impacted." Stryker drops a test that fails before mutation from the tests
    ///         that may kill, so CI scored the legs without the two ILVerify facts, against floors measured with them.
    ///     </para>
    /// </summary>
    public class CiToolPrerequisiteScanTests
    {
        /// <summary>
        ///     A job whose filter SELECTS the <c>Category=Perf</c> tests (since round 31) cannot reach the ILVerify tests,
        ///     which do not carry it, so it is exempt. Any other <c>dotnet test</c> invocation can, whether it filters a
        ///     category OUT (<c>!=</c>, which this string does not match) or not at all. Until round 34 the surface
        ///     matrix's own job was exempt the same way; the suite runs as one since then, the matrix included.
        /// </summary>
        private const string PerfOnly = "Category=Perf";

        private static readonly Regex FilterOf = new(@"--filter\s+""(?<filter>[^""]*)""", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);

        private static readonly Regex SelectedName = new(@"^FullyQualifiedName[~=](?<name>[^&|!~=()]+)$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);

        /// <summary>
        ///     True only when <paramref name="filter" /> selects tests by name and none of the names can select an ILVerify
        ///     test: every <c>|</c>-separated term is a <c>FullyQualifiedName~</c> or <c>=</c> selection whose name neither
        ///     falls inside <see cref="EmittedIlIsVerifiableTests" />' full name (a namespace, the class) nor names the
        ///     class or a member of it. Any other term (a category, another property, an <c>&amp;</c>) counts as reaching
        ///     them. Its first version looked for "IlVerif", which the class name does not contain, so it waived the install
        ///     for a job selecting the ILVerify tests by name.
        /// </summary>
        internal static bool NameSelectionCannotReachIlVerify(string filter)
        {
            var ilVerify = typeof(EmittedIlIsVerifiableTests).Namespace + "." + nameof(EmittedIlIsVerifiableTests);
            return filter.Split('|').All(term => SelectedName.Match(term) is { Success: true } selected &&
                                                 !ilVerify.Contains(selected.Groups["name"].Value, StringComparison.Ordinal) &&
                                                 !selected.Groups["name"].Value.Contains(nameof(EmittedIlIsVerifiableTests), StringComparison.Ordinal));
        }

        [Theory]
        [InlineData("FullyQualifiedName~FeatureCombinationFuzzTests.Full_power_set_compiles_on_every_emit_path", true)]
        [InlineData("FullyQualifiedName=DwarfMapper.Generator.Tests.FeatureCombinationFuzzTests.Full_power_set_compiles_on_every_emit_path", true)]
        [InlineData("FullyQualifiedName~" + nameof(EmittedIlIsVerifiableTests), false)]
        [InlineData("FullyQualifiedName~" + nameof(EmittedIlIsVerifiableTests) + "." + nameof(EmittedIlIsVerifiableTests.Every_method_the_generator_emits_over_the_golden_corpus_is_verifiable), false)]
        [InlineData("FullyQualifiedName~SelfValidation", false)]
        [InlineData("FullyQualifiedName~DwarfMapper.Generator.Tests", false)]
        [InlineData("FullyQualifiedName~FeatureCombinationFuzzTests|FullyQualifiedName~" + nameof(EmittedIlIsVerifiableTests), false)]
        [InlineData("FullyQualifiedName~FeatureCombinationFuzzTests&Category!=Perf", false)]
        [InlineData("Category!=Perf", false)]
        public void A_name_filter_is_exempt_only_when_no_name_it_selects_can_be_an_ILVerify_test(string filter, bool exempt)
        {
            ArgumentNullException.ThrowIfNull(filter);

            Assert.Equal(exempt, NameSelectionCannotReachIlVerify(filter));
        }

        private static string Workflow()
        {
            return File.ReadAllText(Path.Combine(RepoPaths.Root, ".github", "workflows", "ci.yml"));
        }

        /// <summary>
        ///     Job name -> its YAML body, split on the two-space keys directly under <c>jobs:</c>. Shared with
        ///     <see cref="PackageValidationScanTests" />, so the two scans read one split of the workflow.
        /// </summary>
        internal static Dictionary<string, string> Jobs(string yaml)
        {
            var lines = yaml.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            var starts = new List<(int Line, string Name)>();
            for (var i = 0; i < lines.Length; i++)
            {
                var m = Regex.Match(lines[i], @"^  ([A-Za-z0-9_-]+):\s*$");
                if (m.Success) { starts.Add((i, m.Groups[1].Value)); }
            }

            var jobs = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var k = 0; k < starts.Count; k++)
            {
                var end = k + 1 < starts.Count ? starts[k + 1].Line : lines.Length;
                jobs[starts[k].Name] = string.Join("\n", lines[(starts[k].Line + 1)..end]);
            }

            return jobs;
        }

        /// <summary>
        ///     <c>dotnet test</c>, or <c>dotnet stryker</c>: a mutation leg's initial test run is the whole suite,
        ///     run before a single mutant is tested, and a test that fails there is lost to the leg's score.
        /// </summary>
        private static bool RunsTheSuite(string jobBody)
        {
            return jobBody.Contains("dotnet test", StringComparison.Ordinal) || jobBody.Contains("dotnet stryker", StringComparison.Ordinal);
        }

        [Fact]
        public void Every_job_that_can_reach_the_ILVerify_tests_installs_ilverify()
        {
            var jobs = Jobs(Workflow());

            // Non-vacuity first. A parser that found no jobs, or a workflow that stopped running tests, would
            // make the loop below pass by iterating over nothing.
            Assert.True(jobs.Count >= 10, $"parsed only {jobs.Count} CI job(s); the workflow has many more.");

            var runners = jobs.Where(j => RunsTheSuite(j.Value)).ToList();
            Assert.True(runners.Count >= 4,
                $"only {runners.Count} job(s) appear to run `dotnet test`; this scan is looking at the wrong thing.");

            var offenders = new List<string>();
            foreach (var (name, body) in runners)
            {
                // Exempt: filtered to the Perf category, so the ILVerify tests are out of scope for it.
                if (body.Contains(PerfOnly, StringComparison.Ordinal)) { continue; }

                // Exempt: every test run in it selects tests BY NAME, and none of the names can be an ILVerify test
                // (since round 34, fuzz-exhaustion runs one fact this way). A filter on a continuation line is not
                // read, so such a job is not exempt: the error this can make is demanding an install, never waiving one.
                var filters = Regex.Matches(body, @"dotnet test[^\n]*").Select(m => FilterOf.Match(m.Value)).ToList();
                if (!body.Contains("dotnet stryker", StringComparison.Ordinal) && filters.Count > 0 &&
                    filters.All(f => f.Success && NameSelectionCannotReachIlVerify(f.Groups["filter"].Value)))
                {
                    continue;
                }

                if (!body.Contains("dotnet-ilverify", StringComparison.Ordinal))
                {
                    offenders.Add(name);
                }
            }

            Assert.True(offenders.Count == 0,
                "CI job(s) run the test suite in a way that reaches EmittedIlIsVerifiableTests but do not " +
                "install ilverify, so they will fail with \"ilverify is not on PATH\" rather than with a real " +
                "finding: [" + string.Join(", ", offenders) + "]. Add " +
                "`- run: dotnet tool install --global dotnet-ilverify --version 10.0.11` to each, or select its " +
                "tests by name if it genuinely should not run them.");
        }

        /// <summary>
        ///     The exemption has to be real, or the check above passes by excusing everything. This pins that at
        ///     least one job IS exempt and that it is exempt for the stated reason — it filters to the Perf category —
        ///     rather than because the scan failed to see it.
        /// </summary>
        [Fact]
        public void The_category_exemption_applies_to_a_job_that_really_is_filtered()
        {
            var jobs = Jobs(Workflow());

            var exempt = jobs.Where(j => j.Value.Contains("dotnet test", StringComparison.Ordinal) &&
                                         j.Value.Contains(PerfOnly, StringComparison.Ordinal))
                             .Select(j => j.Key)
                             .ToList();

            Assert.True(exempt.Count > 0,
                "no CI job filters to " + PerfOnly + ", so the exemption in the check beside this one " +
                "excuses nothing and may be silently mis-written.");

            // And the exemption must not be swallowing the whole suite: at least one job must still be REQUIRED
            // to install the tool, or the guard above is vacuous.
            var required = jobs.Count(j => j.Value.Contains("dotnet test", StringComparison.Ordinal) &&
                                           !j.Value.Contains(PerfOnly, StringComparison.Ordinal));
            Assert.True(required > 0,
                "every test-running job claims the Perf exemption, so the ilverify requirement is " +
                "enforced against nothing.");
        }

        /// <summary>
        ///     The tool version is pinned everywhere it is installed, for the reason the workflow's own comments
        ///     give about Stryker and CycloneDX: the thing computing a gate's verdict must not move under the
        ///     gate. An unpinned install would let a tool upgrade change a verdict with no repository change to
        ///     point at.
        /// </summary>
        [Fact]
        public void Every_ilverify_install_pins_the_same_version()
        {
            var versions = Regex.Matches(Workflow(), @"dotnet tool install --global dotnet-ilverify --version ([\d.]+)")
                                .Select(m => m.Groups[1].Value)
                                .ToList();

            var bare = Regex.Count(Workflow(), @"dotnet tool install --global dotnet-ilverify(?! --version)");

            Assert.True(bare == 0, $"{bare} ilverify install(s) do not pin a version.");
            Assert.True(versions.Count >= 2, $"expected several pinned ilverify installs, found {versions.Count}.");
            Assert.True(versions.Distinct(StringComparer.Ordinal).Count() == 1,
                "ilverify is pinned to more than one version across the workflow: [" +
                string.Join(", ", versions.Distinct(StringComparer.Ordinal)) + "]. The tool computing a gate's " +
                "verdict must not differ between the jobs that compute it.");
        }

        /// <summary>
        ///     The same requirement for every OTHER workflow that runs the suite. The checks above read ci.yml alone,
        ///     and release.yml runs `dotnet test` before it packs: it had no ilverify install, so the first tag it ever
        ///     ran on, v1.1.0-rc.1, failed both EmittedIlIsVerifiableTests facts with "ilverify is not on PATH" and
        ///     released nothing (run 46932611257). The pin must be ci.yml's, for the reason the check above gives.
        /// </summary>
        [Fact]
        public void Every_other_workflow_that_runs_the_suite_installs_ilverify_at_the_same_pin()
        {
            var pin = Regex.Match(Workflow(), @"dotnet tool install --global dotnet-ilverify --version ([\d.]+)");
            Assert.True(pin.Success, "ci.yml installs no pinned ilverify, so there is no pin to compare against.");

            var scanned = new List<string>();
            var offenders = new List<string>();
            foreach (var file in Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, ".github", "workflows"), "*.yml")
                                          .Where(f => !string.Equals(Path.GetFileName(f), "ci.yml", StringComparison.Ordinal))
                                          .OrderBy(f => f, StringComparer.Ordinal))
            {
                foreach (var (job, body) in Jobs(File.ReadAllText(file))
                                                .Where(j => RunsTheSuite(j.Value) && !j.Value.Contains(PerfOnly, StringComparison.Ordinal)))
                {
                    var where = Path.GetFileName(file) + " / " + job;
                    scanned.Add(where);
                    var installed = Regex.Match(body, @"dotnet tool install --global dotnet-ilverify --version ([\d.]+)");
                    if (!installed.Success || !string.Equals(installed.Groups[1].Value, pin.Groups[1].Value, StringComparison.Ordinal))
                    {
                        offenders.Add(where);
                    }
                }
            }

            // Non-vacuity: release.yml's release job runs the suite, so this scan has at least that to check.
            Assert.Contains(scanned, s => s.StartsWith("release.yml / ", StringComparison.Ordinal));
            Assert.True(offenders.Count == 0,
                "workflow job(s) outside ci.yml run the test suite without installing ilverify at ci.yml's pin (" +
                pin.Groups[1].Value + "), so EmittedIlIsVerifiableTests fail there with \"ilverify is not on PATH\": [" +
                string.Join(", ", offenders) + "]. Add `- run: dotnet tool install --global dotnet-ilverify --version " +
                pin.Groups[1].Value + "` before the job's `dotnet test`.");
        }
    }
}
