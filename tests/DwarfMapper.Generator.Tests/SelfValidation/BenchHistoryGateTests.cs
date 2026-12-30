// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.IO;
using System.Text;
using DwarfMapper.Generator.Tests.Contracts;
using Xunit;

namespace DwarfMapper.Generator.Tests.SelfValidation
{
    /// <summary>
    ///     <c>Assert-BenchHistoryHolds</c> (<c>scripts/gate-checks.ps1</c>): what tells an alert of the
    ///     <c>bench-wall-time-alert</c> job from a comparison that never happened.
    ///     <para>
    ///         The comparing step is <c>continue-on-error</c>, so that a slower night does not fail the build. That also hid
    ///         that the step had never compared anything: a nightly or dispatched run carries no commit in its event, the
    ///         action needs a token to look it up, and the job gave it none. Every run from the first to 2026-12-24 stopped
    ///         at that and was green. The action writes the history before it raises an alert, so a history without this
    ///         commit means the comparison did not run.
    ///     </para>
    /// </summary>
    public sealed class BenchHistoryGateTests
    {
        [Fact]
        public void A_comparison_that_did_not_run_fails_the_job_and_an_alert_does_not()
        {
            var dir = Path.Combine(Path.GetTempPath(), "dwarfmapper-bench-history-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "battery.ps1"),
                    PwshBattery.ScriptPrelude +
                    """
                    function Gate($json, [string]$commit) {
                        $path = Join-Path $WorkDir 'benchmark-data.json'
                        Remove-Item -LiteralPath $path -ErrorAction SilentlyContinue
                        if ($null -ne $json) { Set-Content -LiteralPath $path -Value $json -NoNewline }
                        Assert-BenchHistoryHolds -Path $path -Commit $commit
                    }
                    function Nights([string[]]$commits) {
                        '{"lastUpdate":1,"entries":{"DwarfMapper smoke":[' + (($commits | ForEach-Object { '{"commit":{"id":"' + $_ + '"},"benches":[]}' }) -join ',') + ']}}'
                    }
                    Show 'compared' { Gate (Nights 'aaa','bbb') 'bbb' }
                    # Two nights on one commit: the action compares with the last other one.
                    Show 'the-same-commit-again' { Gate (Nights 'aaa','bbb','bbb') 'bbb' }
                    Show 'the-first-night' { Gate (Nights 'bbb') 'bbb' }
                    Show 'only-an-older-night' { Gate (Nights 'aaa') 'bbb' }
                    Show 'this-commit-is-not-the-newest' { Gate (Nights 'bbb','aaa') 'bbb' }
                    Show 'no-entries' { Gate '{"lastUpdate":1,"entries":{}}' 'bbb' }
                    Show 'no-file' { Gate $null 'bbb' }
                    """,
                    new UTF8Encoding(false));

                var cases = PwshBattery.Run(dir, 7, "the benchmark history check");

                Assert.Equal("OK the history holds 2 nights; bbb was compared with aaa", cases["compared"]);
                Assert.Equal("OK the history holds 3 nights; bbb was compared with aaa", cases["the-same-commit-again"]);
                Assert.Equal("OK the history holds 1 night; bbb is the first, so there was nothing to compare it with", cases["the-first-night"]);
                const string DidNotRun = "Read the step before this one: it may fail, so nothing else says that the comparison did not run.";
                Assert.Equal("THREW the newest night in the history is aaa, not bbb. " + DidNotRun, cases["only-an-older-night"]);
                Assert.Equal("THREW the newest night in the history is aaa, not bbb. " + DidNotRun, cases["this-commit-is-not-the-newest"]);
                Assert.Equal("THREW the history has no night in it. " + DidNotRun, cases["no-entries"]);
                Assert.Equal("THREW no history was written. " + DidNotRun, cases["no-file"]);
            }
            finally
            {
                if (Directory.Exists(dir)) { Directory.Delete(dir, true); }
            }
        }

        /// <summary>The job gives the action what it needs to find the commit, and asks afterwards whether it did.</summary>
        [Fact]
        public void The_job_gives_the_action_its_commit_and_checks_that_it_compared()
        {
            var yaml = File.ReadAllText(Path.Combine(RepoPaths.Root, ".github", "workflows", "ci.yml"));
            var job = CiToolPrerequisiteScanTests.Jobs(yaml)["bench-wall-time-alert"];

            var compare = job.IndexOf("uses: benchmark-action/github-action-benchmark@", StringComparison.Ordinal);
            var check = job.IndexOf("Assert-BenchHistoryHolds -Path bench-history/benchmark-data.json", StringComparison.Ordinal);
            Assert.True(compare > 0 && check > compare, "the check has to stand behind the step it is about");
            Assert.Contains("github-token: ${{ github.token }}", job, StringComparison.Ordinal);
            // The head of the branch may have moved since the run began.
            Assert.Contains("ref: ${{ github.sha }}", job, StringComparison.Ordinal);
            // The token reads. Nothing here may push or comment.
            Assert.Contains("    permissions:\n      contents: read", job, StringComparison.Ordinal);
            Assert.Contains("comment-always: false", job, StringComparison.Ordinal);
            Assert.Contains("comment-on-alert: false", job, StringComparison.Ordinal);
            Assert.DoesNotContain("auto-push: true", job, StringComparison.Ordinal);
            // The check itself can fail the job.
            Assert.DoesNotContain("continue-on-error", job[check..], StringComparison.Ordinal);
        }
    }
}
