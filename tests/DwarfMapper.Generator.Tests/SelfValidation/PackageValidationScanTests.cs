// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DwarfMapper.Generator.Tests.Contracts;
using Xunit;

namespace DwarfMapper.Generator.Tests.SelfValidation
{
    /// <summary>
    ///     <b>CI compares a pack with the last published version; the release tag is not the first place that happens.</b>
    ///     <para>
    ///         <c>DwarfMapper.csproj</c> validates a pack against <c>PackageValidationBaselineVersion</c> (ApiCompat, after
    ///         the pack). Until round 36 the one pack that kept validation on was release.yml's, which runs on a version
    ///         tag: ci.yml's reproducible-build, package-consumer and net11 jobs turn it off, because their reds must mean
    ///         "the bytes moved" or "the package does not load", never "the API changed". I15 (round 23) named the missing
    ///         job of its own and left it open. So a public-API break, or a suppression the baseline no longer needs,
    ///         reached nothing before a tag - on the release path that had already failed once on a step only it ran
    ///         (ilverify, the first v1.1.0-rc.1). Moving the baseline to 1.1.0-rc.1 had to be proven by a pack by hand.
    ///     </para>
    ///     <para>
    ///         The <c>package-validation</c> job closes it, and this scan keeps it closed: a ci.yml job packs the shipped
    ///         project with validation on and fails when the validation task did not run (a pack also succeeds with
    ///         validation taken out of the project, and the job would then prove nothing); the project keeps validation and
    ///         a baseline; and the release pack does not turn it off.
    ///     </para>
    /// </summary>
    public class PackageValidationScanTests
    {
        private const string PacksTheShippedProject = "dotnet pack src/DwarfMapper/DwarfMapper.csproj";

        private const string TurnsValidationOff = "EnablePackageValidation=false";

        /// <summary>MSBuild's detailed-log line for the finished ApiCompat task: the job's own proof that validation ran.</summary>
        private const string ValidationRan = "Done executing task \"Microsoft.DotNet.ApiCompat.Task.ValidatePackageTask\"";

        /// <summary>The check as a job writes it: the ran-line looked up in the pack's detailed log.</summary>
        private const string ValidationCheck = "grep -q 'Done executing task \"Microsoft.DotNet.ApiCompat.Task.ValidatePackageTask\"' \"$RUNNER_TEMP/pack.log\"";

        /// <summary>The restore every ci.yml job that packs runs first: the pack builds more than the project it names.</summary>
        private const string RestoresTheSolution = "dotnet restore DwarfMapper.NET.sln --locked-mode";

        /// <summary>SemVer 2.0 core with an optional pre-release part: the shape of every version published so far.</summary>
        private static readonly Regex PublishedVersion = new(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);

        /// <summary>
        ///     The scan's decision, isolated from its file I/O so the controls can feed it the jobs it must reject. True for
        ///     a job that packs the shipped project, never turns validation off, and checks that the validation task ran.
        /// </summary>
        internal static bool ValidatesThePack(string jobBody)
        {
            return jobBody.Contains(PacksTheShippedProject, StringComparison.Ordinal) &&
                   !jobBody.Contains(TurnsValidationOff, StringComparison.Ordinal) &&
                   jobBody.Contains(ValidationRan, StringComparison.Ordinal);
        }

        private static string RepoFile(params string[] parts)
        {
            return File.ReadAllText(Path.Combine([RepoPaths.Root, .. parts]));
        }

        [Fact]
        public void The_decision_accepts_only_a_validating_pack_that_proves_validation_ran()
        {
            // package-consumer's pack, as it stands: validation off, for the reason on reproducible-build.
            Assert.False(ValidatesThePack("dotnet pack src/DwarfMapper/DwarfMapper.csproj -c Release -o \"$RUNNER_TEMP/pack\" -p:EnablePackageValidation=false"));
            // Validation left on, but nothing notices a pack that skipped it.
            Assert.False(ValidatesThePack("dotnet pack src/DwarfMapper/DwarfMapper.csproj -c Release -o \"$RUNNER_TEMP/pack\""));
            // The check, on a pack of something other than the shipped project.
            Assert.False(ValidatesThePack("dotnet pack src/DwarfMapper.Testing/DwarfMapper.Testing.csproj -c Release\n" + ValidationCheck));
            Assert.True(ValidatesThePack("dotnet pack src/DwarfMapper/DwarfMapper.csproj -c Release --no-restore -o \"$RUNNER_TEMP/pack\"\n" + ValidationCheck));
        }

        [Fact]
        public void A_ci_job_packs_the_shipped_package_with_validation_on_and_proves_it_ran()
        {
            var jobs = CiToolPrerequisiteScanTests.Jobs(RepoFile(".github", "workflows", "ci.yml"));
            var packing = jobs.Where(job => job.Value.Contains("dotnet pack", StringComparison.Ordinal)).Select(job => job.Key).OrderBy(name => name, StringComparer.Ordinal).ToList();

            // Non-vacuity: ci.yml packs in several jobs; a parse that found none would make the assertion below meaningless.
            Assert.NotEmpty(packing);
            Assert.True(jobs.Values.Any(ValidatesThePack),
                "No ci.yml job runs `" + PacksTheShippedProject + "` with package validation on and checks for `" + ValidationRan + "` in a detailed log, so a public-API " +
                "break first fails the release tag. Jobs that pack: " + string.Join(", ", packing) + ".");
        }

        [Fact]
        public void The_validating_job_restores_the_solution_its_pack_builds()
        {
            // Round 36: the job first restored src/DwarfMapper/DwarfMapper.csproj alone. Its pack builds the two generator
            // builds and the code fixes as well, whose assets files that restore never wrote, so the job's rehearsal in the
            // SDK container failed in four seconds on NETSDK1004, before validation could run: a red that says nothing
            // about the API. Every other ci.yml job that packs restores the solution.
            var jobs = CiToolPrerequisiteScanTests.Jobs(RepoFile(".github", "workflows", "ci.yml"));
            var validating = jobs.Where(job => ValidatesThePack(job.Value)).ToList();

            Assert.NotEmpty(validating);
            foreach (var (name, body) in validating)
            {
                Assert.True(body.Contains(RestoresTheSolution, StringComparison.Ordinal),
                    name + " packs with --no-restore after a restore other than `" + RestoresTheSolution + "`, which leaves the generator and " +
                    "code-fix projects the pack builds without assets files (NETSDK1004).");
            }
        }

        [Fact]
        public void The_shipped_project_validates_every_pack_against_a_published_baseline()
        {
            var project = XDocument.Parse(RepoFile("src", "DwarfMapper", "DwarfMapper.csproj"));
            var enabled = project.Descendants("EnablePackageValidation").Select(e => e.Value.Trim()).ToList();
            var baseline = project.Descendants("PackageValidationBaselineVersion").Select(e => e.Value.Trim()).ToList();

            Assert.Equal("true", Assert.Single(enabled));
            Assert.Matches(PublishedVersion, Assert.Single(baseline));
        }

        [Fact]
        public void The_release_pack_keeps_validation_on()
        {
            var release = RepoFile(".github", "workflows", "release.yml");

            Assert.Contains("dotnet pack", release, StringComparison.Ordinal);
            Assert.DoesNotContain(TurnsValidationOff, release, StringComparison.Ordinal);
        }
    }
}
