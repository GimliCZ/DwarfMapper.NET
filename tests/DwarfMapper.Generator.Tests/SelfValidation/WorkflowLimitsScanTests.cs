// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using DwarfMapper.Generator.Tests.Contracts;
using Xunit;

namespace DwarfMapper.Generator.Tests.SelfValidation
{
    /// <summary>
    ///     <b>What ends a run that does not end by itself, and what must not end one that is only slow.</b>
    ///     <para>
    ///         A job without a time limit has GitHub's, six hours. Seven jobs had none until round 37, the release among them.
    ///         A test that hangs is ended by the job's limit without a word about which one it was, unless the run's own hang
    ///         timeout comes first, which names it and leaves a dump. And a test host that only starts slowly was ended after
    ///         90 seconds, vstest's default: on 2026-12-02 that aborted a Windows run in which no test had failed.
    ///     </para>
    /// </summary>
    public class WorkflowLimitsScanTests
    {
        private static readonly Regex HangTimeout = new(@"--blame-hang --blame-hang-timeout (?<minutes>\d+)m\b", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);

        private static readonly Regex JobLimit = new(@"(?m)^    timeout-minutes: (?<minutes>\S+)", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);

        /// <summary>vstest's own limit, in seconds, for a test host to answer.</summary>
        private const int DefaultConnectionTimeout = 90;

        /// <summary>
        ///     The line without its comment. A <c>#</c> opens one at the start of a line or after a space, in YAML, in bash
        ///     and in PowerShell alike.
        /// </summary>
        internal static string WithoutComment(string line)
        {
            return Regex.Replace(line, @"(^|\s)#.*$", "").TrimEnd();
        }

        private static IEnumerable<(string Name, string Text)> Workflows()
        {
            return Directory.GetFiles(Path.Combine(RepoPaths.Root, ".github", "workflows"), "*.yml")
                            .OrderBy(path => path, StringComparer.Ordinal)
                            .Select(path => (Path.GetFileName(path), CodeOf(path)));
        }

        private static string CodeOf(string path)
        {
            return string.Join("\n", File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(WithoutComment));
        }

        private static List<(string Name, string Body)> Jobs()
        {
            return Workflows().SelectMany(w => CiToolPrerequisiteScanTests.Jobs(w.Text[w.Text.IndexOf("\njobs:", StringComparison.Ordinal)..])
                                                                          .Select(j => (w.Name + " / " + j.Key, j.Value)))
                              .ToList();
        }

        /// <summary>The scripts a workflow runs, which can start a test run in their turn. A message can name one as well.</summary>
        private static IEnumerable<(string Name, string Text)> ScriptsOf(string workflow)
        {
            return Regex.Matches(workflow, @"(?:\./|bash )scripts/(?<name>[A-Za-z0-9._-]+\.(?:ps1|sh))", RegexOptions.ExplicitCapture)
                        .Select(m => m.Groups["name"].Value)
                        .Distinct(StringComparer.Ordinal)
                        .Select(name => ("scripts/" + name, CodeOf(Path.Combine(RepoPaths.Root, "scripts", name))));
        }

        private static int Minutes(Regex limit, string text)
        {
            return int.Parse(limit.Match(text).Groups["minutes"].Value, CultureInfo.InvariantCulture);
        }

        private static List<string> TestRuns(string text)
        {
            return text.Split('\n').Where(line => line.Contains("dotnet test ", StringComparison.Ordinal)).Select(line => line.Trim()).ToList();
        }

        [Fact]
        public void Every_job_states_its_time_limit()
        {
            var jobs = Jobs();

            Assert.True(jobs.Count >= 20, $"parsed only {jobs.Count} job(s); the workflows have more.");
            var without = jobs.Where(j => !JobLimit.IsMatch(j.Body)).Select(j => j.Name).ToList();
            Assert.True(without.Count == 0,
                "job(s) without a time limit of their own, which a hang holds for six hours: [" + string.Join(", ", without) + "]. " +
                "Give each `timeout-minutes`, a few times what it has been measured to take.");
        }

        /// <summary>
        ///     The two vstest.console processes behind a mutation leg grow from under 1 GB to 4-7 GB each in its last minutes, when the
        ///     mutants with the longest lists of tests run. A console holds the list of a run that was cancelled until the run's own
        ///     time limit is over, since the timer for that limit is never disposed of: nine such runs of 6,000 tests took it from 0.3 to
        ///     1.9 GB, and stayed at 0.35 GB without a limit. With 27,372 tests 0.7 of 16 GB were left, and on 2026-12-30 a leg with
        ///     more lost its machine. Nothing reads those lists again, so they can lie on the disk. No setting of the GC helped: it is no garbage.
        /// </summary>
        [Fact]
        public void A_mutation_leg_has_swap_space_before_it_starts()
        {
            var legs = Jobs().Where(j => j.Body.Contains("dotnet stryker ", StringComparison.Ordinal)).ToList();

            Assert.NotEmpty(legs);
            Assert.All(legs, leg =>
            {
                var added = Regex.Match(leg.Body, @"sudo fallocate -l (?<size>\d+)G (?<file>\S+)\n[\s\S]*?sudo mkswap \k<file>\n\s+sudo swapon \k<file>\n", RegexOptions.ExplicitCapture);
                Assert.True(added.Success, leg.Name + " runs Stryker and adds no swap space.");
                Assert.True(added.Index < leg.Body.IndexOf("dotnet stryker ", StringComparison.Ordinal), leg.Name + " adds its swap space after Stryker has started.");
                Assert.True(int.Parse(added.Groups["size"].Value, CultureInfo.InvariantCulture) >= 16, leg.Name + " adds less swap space than the machine has memory.");
            });
        }

        [Fact]
        public void Every_test_run_of_a_workflow_is_ended_by_its_own_hang_timeout()
        {
            var places = Workflows().SelectMany(w => ScriptsOf(w.Text).Prepend(w)).DistinctBy(p => p.Name, StringComparer.Ordinal).ToList();

            var without = places.SelectMany(p => TestRuns(p.Text).Where(run => !HangTimeout.IsMatch(run)).Select(run => p.Name + ": " + run)).ToList();
            Assert.True(without.Count == 0,
                "test run(s) that a hanging test holds until the job's own limit, which does not say which test it was. Add " +
                "`--blame-hang --blame-hang-timeout 5m`:\n" + string.Join("\n", without));

            // The later of the two limits never gets to speak.
            var late = Jobs().Where(j => TestRuns(j.Body).Any(run => Minutes(HangTimeout, run) >= Minutes(JobLimit, j.Body))).Select(j => j.Name).ToList();
            Assert.True(late.Count == 0, "job(s) whose own limit comes before the hang timeout of their tests: [" + string.Join(", ", late) + "].");

            // Non-vacuity: ci.yml and release.yml start test runs themselves, and the instruction-set job does through its script.
            Assert.All(new[] { "ci.yml", "release.yml", "scripts/isa-matrix.ps1" },
                name => Assert.NotEmpty(TestRuns(places.Single(p => string.Equals(p.Name, name, StringComparison.Ordinal)).Text)));
        }

        [Fact]
        public void Every_workflow_that_runs_tests_gives_a_test_host_time_to_start()
        {
            var running = Workflows().Where(w => TestRuns(w.Text).Count > 0).ToList();
            Assert.True(running.Count >= 2, "found fewer than two workflows that run tests; ci.yml and release.yml both do.");

            foreach (var (name, text) in running)
            {
                // At the top level, so that it holds for every job, the mutation legs' test hosts included.
                var stated = Regex.Match(text, @"\nenv:\n(?:(?:  [^\n]*)?\n)*?  VSTEST_CONNECTION_TIMEOUT: (?<seconds>\d+)\s*\n", RegexOptions.ExplicitCapture);
                Assert.True(stated.Success, name + " runs tests and states no VSTEST_CONNECTION_TIMEOUT in its top-level `env:`, so a " +
                                            $"test host that needs more than {DefaultConnectionTimeout} seconds to start aborts the run.");
                Assert.True(int.Parse(stated.Groups["seconds"].Value, CultureInfo.InvariantCulture) > DefaultConnectionTimeout,
                    name + ": VSTEST_CONNECTION_TIMEOUT is no longer than vstest's default.");
            }
        }

        /// <summary>
        ///     A run is in a group of its own, by its id, unless it belongs to a pull request. A group shared by the pushes to
        ///     master would drop the verdict on every commit but the last, and one shared by dispatches would end an audit run
        ///     when the next one starts.
        /// </summary>
        [Fact]
        public void The_next_push_ends_the_run_of_a_pull_request_and_of_nothing_else()
        {
            var ci = Workflows().Single(w => string.Equals(w.Name, "ci.yml", StringComparison.Ordinal)).Text;

            Assert.Contains("\nconcurrency:\n" +
                            "  group: ci-${{ github.event_name == 'pull_request' && github.ref || github.run_id }}\n" +
                            "  cancel-in-progress: ${{ github.event_name == 'pull_request' }}\n", ci, StringComparison.Ordinal);
        }
    }
}
