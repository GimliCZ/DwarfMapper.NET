// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.IO;
using System.Text;
using DwarfMapper.Generator.Tests.Contracts;
using Xunit;

namespace DwarfMapper.Generator.Tests.SelfValidation
{
    /// <summary>
    ///     <c>Get-RerunVerdict</c> (<c>scripts/gate-checks.ps1</c>): which finished run the <c>rerun-unassigned</c> workflow
    ///     starts again.
    ///     <para>
    ///         GitHub gives up on a job it finds no machine for after about a quarter of an hour, and records it as
    ///         cancelled, without a runner and without a step. Between 2026-12-08 and 12-25 that turned five nightlies red
    ///         that had nothing wrong with them, every time for want of a macOS machine. Such a run is repeated. One with
    ///         anything else in it that is not green never is: a red that somebody has to read must stay one.
    ///     </para>
    ///     Driven through the real function, house pattern; the first cases are runs as GitHub recorded them.
    /// </summary>
    public sealed class UnassignedJobRerunTests
    {
        [Fact]
        public void A_run_is_repeated_only_when_all_it_lacks_is_a_machine()
        {
            var dir = Path.Combine(Path.GetTempPath(), "dwarfmapper-rerun-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "battery.ps1"),
                    PwshBattery.ScriptPrelude +
                    """
                    function Job([string]$name, $conclusion, [int]$steps, [string]$runner) {
                        [pscustomobject]@{ name = $name; status = 'completed'; conclusion = $conclusion; runner_name = $runner
                                           steps = @(for ($i = 0; $i -lt $steps; $i++) { [pscustomobject]@{ number = $i } }) }
                    }
                    $green = Job 'build-test' 'success' 12 'GitHub Actions 1000006700'
                    $macOs = Job 'cross-platform (macos-latest)' 'cancelled' 0 ''
                    $skipped = Job 'mutation' 'skipped' 0 ''
                    # Runs 51770641231, 48612437737, 50267403851 and 51564284336.
                    Show 'only-macos-without-a-machine' { Get-RerunVerdict -Jobs @($green, $macOs) -Attempt 1 }
                    Show 'a-real-red-beside-it' { Get-RerunVerdict -Jobs @($green, $macOs, (Job 'toolchain-floor' 'failure' 13 'GitHub Actions 1000005713')) -Attempt 1 }
                    Show 'a-real-red-alone' { Get-RerunVerdict -Jobs @($green, (Job 'net11' 'failure' 20 'GitHub Actions 1000006040')) -Attempt 1 }
                    Show 'all-green' { Get-RerunVerdict -Jobs @($green, $skipped) -Attempt 1 }
                    # What a machine did begin is not a missing machine, and neither is a time limit.
                    Show 'cancelled-while-it-ran' { Get-RerunVerdict -Jobs @($green, (Job 'deep-test' 'cancelled' 9 'GitHub Actions 7')) -Attempt 1 }
                    Show 'cancelled-on-a-machine-before-a-step' { Get-RerunVerdict -Jobs @($green, (Job 'deep-test' 'cancelled' 0 'GitHub Actions 7')) -Attempt 1 }
                    Show 'timed-out-without-a-machine' { Get-RerunVerdict -Jobs @($green, (Job 'deep-test' 'timed_out' 0 '')) -Attempt 1 }
                    Show 'two-without-a-machine' { Get-RerunVerdict -Jobs @($macOs, (Job 'aot-trim-gate' 'cancelled' 0 $null)) -Attempt 3 }
                    Show 'the-last-attempt' { Get-RerunVerdict -Jobs @($green, $macOs) -Attempt 4 }
                    # No list of jobs is no reason to repeat anything.
                    Show 'no-jobs' { Get-RerunVerdict -Jobs @() -Attempt 1 }
                    """,
                    new UTF8Encoding(false));

                var cases = PwshBattery.Run(dir, 10, "the rerun decision");

                Assert.Equal("OK rerun: no machine was found for cross-platform (macos-latest)", cases["only-macos-without-a-machine"]);
                Assert.Equal("OK leave: toolchain-floor ended with failure", cases["a-real-red-beside-it"]);
                Assert.Equal("OK leave: net11 ended with failure", cases["a-real-red-alone"]);
                Assert.Equal("OK leave: every job is green", cases["all-green"]);
                Assert.Equal("OK leave: deep-test ended with cancelled", cases["cancelled-while-it-ran"]);
                Assert.Equal("OK leave: deep-test ended with cancelled", cases["cancelled-on-a-machine-before-a-step"]);
                Assert.Equal("OK leave: deep-test ended with timed_out", cases["timed-out-without-a-machine"]);
                Assert.Equal("OK rerun: no machine was found for cross-platform (macos-latest), aot-trim-gate", cases["two-without-a-machine"]);
                Assert.Equal("OK leave: attempt 4 was the last one", cases["the-last-attempt"]);
                Assert.Equal("OK leave: the run has no jobs to judge", cases["no-jobs"]);
            }
            finally
            {
                if (Directory.Exists(dir)) { Directory.Delete(dir, true); }
            }
        }

        /// <summary>
        ///     The workflow acts on that verdict and on nothing else, runs no code of the run it looks at, and may do no more
        ///     than start one again.
        /// </summary>
        [Fact]
        public void The_workflow_asks_the_function_and_holds_only_the_rights_it_needs()
        {
            var text = File.ReadAllText(Path.Combine(RepoPaths.Root, ".github", "workflows", "rerun-unassigned.yml"))
                .Replace("\r\n", "\n", StringComparison.Ordinal);

            Assert.Contains("workflows: [ CI ]", text, StringComparison.Ordinal);
            Assert.Contains("github.event.workflow_run.conclusion == 'failure'", text, StringComparison.Ordinal);
            Assert.Contains("github.event.workflow_run.head_repository.full_name == github.repository", text, StringComparison.Ordinal);
            Assert.Contains("$verdict = Get-RerunVerdict", text, StringComparison.Ordinal);
            Assert.Contains("if ($verdict -notlike 'rerun:*') { exit 0 }", text, StringComparison.Ordinal);
            Assert.Contains("rerun-failed-jobs", text, StringComparison.Ordinal);
            // The default checkout of this event is the default branch; a `ref:` would run what the other run was about.
            Assert.DoesNotContain("ref:", text, StringComparison.Ordinal);
            Assert.Contains("\npermissions: {}\n", text, StringComparison.Ordinal);
            Assert.Contains("      actions: write", text, StringComparison.Ordinal);
            Assert.DoesNotContain("contents: write", text, StringComparison.Ordinal);
        }
    }
}
