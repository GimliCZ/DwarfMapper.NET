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
    ///     <b>A pre-release version is published as a GitHub pre-release, and only a pre-release version is.</b>
    ///     <para>
    ///         The first tagged release, v1.1.0-rc.1 (2026-12-06), came out as a full release: release.yml's
    ///         <c>gh release create</c> never passed <c>--prerelease</c>, so GitHub showed a release candidate as the
    ///         repository's latest release while nuget.org listed the same version as a pre-release. That Release was
    ///         corrected by hand; this scan keeps the next tag from repeating it.
    ///     </para>
    ///     <para>
    ///         The decision is shell that runs only on a tag, and the suite cannot run it: started from a Windows test
    ///         host, <c>bash</c> resolves to WSL's launcher in System32 before Git's bash on PATH. So the scan pins the
    ///         idiom and rejects the wrong forms - no flag at all, and a flag passed unconditionally, which would mark a
    ///         stable release as a pre-release. The idiom itself was run with a stub <c>gh</c> for an rc and a stable
    ///         version before it was committed.
    ///     </para>
    /// </summary>
    public class ReleaseWorkflowScanTests
    {
        private const string GhReleaseCreate = "gh release create";

        /// <summary>Empty by default, so a stable version passes no flag and <c>set -u</c> has a defined array to expand.</summary>
        private const string NoFlagByDefault = "prerelease=()";

        /// <summary>A '-' before any '+build' part: the SemVer pre-release marker, and the one nuget.org reads.</summary>
        private const string Decision = """case "${VERSION%%+*}" in *-*) prerelease=(--prerelease) ;; esac""";

        private const string FlagAssignment = "prerelease=(--prerelease)";

        private const string PassesTheDecision = "\"${prerelease[@]}\"";

        /// <summary>The step's script as v1.1.0-rc.1 ran it: no flag, so every release was a full release.</summary>
        private const string AsV110Rc1RanIt = """
                                              set -euo pipefail
                                              gh release create "$GITHUB_REF_NAME" \
                                                artifacts/*.nupkg artifacts/*.snupkg artifacts/SHA256SUMS artifacts/sbom/* \
                                                --title "$GITHUB_REF_NAME" \
                                                --notes-file "$RUNNER_TEMP/release-notes.md"
                                              """;

        /// <summary>The flag on every release: a stable 1.2.0 would be marked a pre-release and never become the latest.</summary>
        private const string Unconditional = """
                                             set -euo pipefail
                                             gh release create "$GITHUB_REF_NAME" \
                                               artifacts/*.nupkg artifacts/*.snupkg artifacts/SHA256SUMS artifacts/sbom/* \
                                               --title "$GITHUB_REF_NAME" \
                                               --notes-file "$RUNNER_TEMP/release-notes.md" \
                                               --prerelease
                                             """;

        /// <summary>The same mistake through the array: filled outside the decision, so it holds the flag for every version.</summary>
        private const string UnconditionalThroughTheArray = """
                                                            set -euo pipefail
                                                            prerelease=(--prerelease)
                                                            gh release create "$GITHUB_REF_NAME" \
                                                              artifacts/*.nupkg artifacts/*.snupkg artifacts/SHA256SUMS artifacts/sbom/* \
                                                              --title "$GITHUB_REF_NAME" \
                                                              --notes-file "$RUNNER_TEMP/release-notes.md" \
                                                              "${prerelease[@]}"
                                                            """;

        /// <summary>The decision undone: the array is emptied after it, so no version is marked.</summary>
        private const string ResetAfterTheDecision = """
                                                     set -euo pipefail
                                                     case "${VERSION%%+*}" in *-*) prerelease=(--prerelease) ;; esac
                                                     prerelease=()
                                                     gh release create "$GITHUB_REF_NAME" \
                                                       artifacts/*.nupkg artifacts/*.snupkg artifacts/SHA256SUMS artifacts/sbom/* \
                                                       --title "$GITHUB_REF_NAME" \
                                                       --notes-file "$RUNNER_TEMP/release-notes.md" \
                                                       "${prerelease[@]}"
                                                     """;

        /// <summary>The form the scan accepts, so a decision that rejected everything would fail here rather than pass.</summary>
        private const string MarksExactlyThePrereleases = """
                                                          set -euo pipefail
                                                          prerelease=()
                                                          case "${VERSION%%+*}" in *-*) prerelease=(--prerelease) ;; esac
                                                          gh release create "$GITHUB_REF_NAME" \
                                                            artifacts/*.nupkg artifacts/*.snupkg artifacts/SHA256SUMS artifacts/sbom/* \
                                                            --title "$GITHUB_REF_NAME" \
                                                            --notes-file "$RUNNER_TEMP/release-notes.md" \
                                                            "${prerelease[@]}"
                                                          """;

        private static readonly Regex RunBlockKey = new(@"^(?<lead>\s*(?:-\s+)?)run:\s*\|", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);

        /// <summary>
        ///     The scan's decision, isolated from its file I/O so the controls can feed it the forms it must reject. True
        ///     when the script starts the array empty, fills it only in the version decision, and hands it to
        ///     <c>gh release create</c>, in that order, with no literal flag on the command.
        /// </summary>
        internal static bool MarksExactlyThePrereleaseVersions(string script)
        {
            var lines = script.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(line => line.Trim()).ToList();
            var emptied = lines.IndexOf(NoFlagByDefault);
            var decided = lines.IndexOf(Decision);
            var created = lines.FindIndex(line => line.StartsWith(GhReleaseCreate, StringComparison.Ordinal));
            if (emptied < 0 || decided < emptied || created < decided || lines.LastIndexOf(NoFlagByDefault) != emptied)
            {
                return false;
            }

            var command = CommandAt(lines, created);
            return lines.Count(line => line.Contains(FlagAssignment, StringComparison.Ordinal)) == 1 &&
                   command.Contains(PassesTheDecision, StringComparison.Ordinal) &&
                   !command.Contains("--prerelease", StringComparison.Ordinal);
        }

        /// <summary>The command starting at <paramref name="start" />, its <c>\</c> continuation lines joined.</summary>
        private static string CommandAt(List<string> lines, int start)
        {
            var parts = new List<string>();
            for (var i = start; i < lines.Count; i++)
            {
                var continued = lines[i].EndsWith('\\');
                parts.Add(continued ? lines[i][..^1].TrimEnd() : lines[i]);
                if (!continued) { break; }
            }

            return string.Join(" ", parts);
        }

        /// <summary>
        ///     The <c>run: |</c> block holding line <paramref name="index" />: the lines after the key indented deeper
        ///     than it. A command outside any block scalar is returned alone, and then fails the decision.
        /// </summary>
        private static string RunBlockAround(string[] lines, int index)
        {
            for (var start = index; start >= 0; start--)
            {
                var key = RunBlockKey.Match(lines[start]);
                if (!key.Success) { continue; }

                var keyColumn = key.Groups["lead"].Value.Length;
                var block = lines.Skip(start + 1)
                                 .TakeWhile(line => string.IsNullOrWhiteSpace(line) || line.Length - line.TrimStart().Length > keyColumn);
                return string.Join("\n", block);
            }

            return lines[index];
        }

        /// <summary>
        ///     The package that goes out is built into a consumer after it is packed and before anything vouches for it. Until
        ///     round 37 only CI tried a package, and one it had packed itself.
        /// </summary>
        [Fact]
        public void The_package_is_tried_by_a_consumer_before_it_is_hashed_and_signed()
        {
            var release = CiToolPrerequisiteScanTests.Jobs(File.ReadAllText(Path.Combine(RepoPaths.Root, ".github", "workflows", "release.yml")))["release"];

            var steps = new[]
            {
                "run: dotnet pack DwarfMapper.NET.sln", "run: bash scripts/analyzer-selection-check.sh artifacts roslyn5.0",
                "sha256sum *.nupkg", "uses: actions/attest-build-provenance@",
            };
            Assert.All(steps, step => Assert.Contains(step, release, StringComparison.Ordinal));
            var order = steps.Select(step => release.IndexOf(step, StringComparison.Ordinal)).ToList();
            Assert.Equal(order.Order(), order);
        }

        /// <summary>
        ///     The bill of materials names what a user of the package gets: the package, at its version, and what it depends
        ///     on, which is nothing. Until round 37 both workflows made it from the solution, and it listed 95 components, the
        ///     test runner and the benchmarked mappers among them, so a scanner held the advisories of those against a package
        ///     that carries none of them.
        /// </summary>
        [Fact]
        public void The_bill_of_materials_is_about_the_package_and_not_about_the_solution()
        {
            const string Command = "dotnet CycloneDX src/DwarfMapper/DwarfMapper.csproj --exclude-dev --set-name DwarfMapper " +
                                   "--set-version \"$VERSION\" --set-type Library --set-nuget-purl -o ";

            var made = new[] { "ci.yml", "release.yml" }
                       .SelectMany(file => File.ReadLines(Path.Combine(RepoPaths.Root, ".github", "workflows", file)))
                       .Where(line => line.Contains("dotnet CycloneDX ", StringComparison.Ordinal))
                       .ToList();

            Assert.Equal(2, made.Count);
            Assert.All(made, line => Assert.Contains(Command, line, StringComparison.Ordinal));
        }

        [Fact]
        public void The_decision_rejects_no_flag_and_an_unconditional_flag_and_accepts_the_version_test()
        {
            Assert.False(MarksExactlyThePrereleaseVersions(AsV110Rc1RanIt));
            Assert.False(MarksExactlyThePrereleaseVersions(Unconditional));
            Assert.False(MarksExactlyThePrereleaseVersions(UnconditionalThroughTheArray));
            Assert.False(MarksExactlyThePrereleaseVersions(ResetAfterTheDecision));
            Assert.True(MarksExactlyThePrereleaseVersions(MarksExactlyThePrereleases));
        }

        [Fact]
        public void Every_GitHub_Release_a_workflow_creates_is_a_prerelease_exactly_when_the_version_is()
        {
            var scanned = new List<string>();
            var offenders = new List<string>();
            foreach (var path in Directory.GetFiles(Path.Combine(RepoPaths.Root, ".github", "workflows"), "*.yml").OrderBy(p => p, StringComparer.Ordinal))
            {
                var lines = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                for (var i = 0; i < lines.Length; i++)
                {
                    if (!lines[i].TrimStart().StartsWith(GhReleaseCreate, StringComparison.Ordinal)) { continue; }

                    var where = Path.GetFileName(path) + ":" + (i + 1);
                    scanned.Add(where);
                    if (!MarksExactlyThePrereleaseVersions(RunBlockAround(lines, i))) { offenders.Add(where); }
                }
            }

            // Non-vacuity: release.yml creates the GitHub Release, so a scan that found no command proves nothing.
            Assert.Contains(scanned, where => where.StartsWith("release.yml:", StringComparison.Ordinal));
            Assert.True(offenders.Count == 0,
                "A GitHub Release that is not a pre-release exactly when its version is (start `" + NoFlagByDefault + "`, decide with `" + Decision +
                "`, pass `" + PassesTheDecision + "` to `" + GhReleaseCreate + "`): " + string.Join(", ", offenders));
        }
    }
}
