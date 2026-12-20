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
    ///     <b>Every <c>setup-dotnet</c> step installs the SDK <c>global.json</c> pins.</b>
    ///     <para>
    ///         <c>global.json</c> pins the SDK with <c>rollForward: disable</c>, so a job that installs another version
    ///         stops at its first <c>dotnet</c> command ("A compatible .NET SDK was not found"). The pin moves by hand, in
    ///         every step at once: round 36 moved it from 10.0.404 to 10.0.405 across fifteen steps. A job written before
    ///         that move and merged after it still named 10.0.404 - PR #24's package-validation job - and nothing short of
    ///         a run on GitHub would have said so.
    ///     </para>
    ///     <para>
    ///         A few jobs exist to build on another SDK and name theirs on purpose; <see cref="DeliberatelyOtherSdk" />
    ///         lists them with the reason, and an entry that no longer matches a job fails here too.
    ///     </para>
    /// </summary>
    public class CiSdkPinScanTests
    {
        /// <summary>
        ///     The jobs whose point is an SDK other than the pin, keyed <c>workflow-file/job</c>, with the reason.
        /// </summary>
        private static readonly Dictionary<string, string> DeliberatelyOtherSdk = new(StringComparer.Ordinal)
        {
            ["ci.yml/roslyn-forward-compat"] = "the newest 10.0 SDK, whose Roslyn may be newer than the pin's",
            ["ci.yml/toolchain-floor"] = "the newest SDK of the oldest supported band, 10.0.1xx",
            ["ci.yml/preview-sdk-canary"] = "the .NET 11 preview channel",
            ["ci.yml/net11"] = "the .NET 11 SDK, for the net11.0 target and the Roslyn 5.12 generator build"
        };

        /// <summary>Every version a <c>dotnet-version:</c> key names in the workflows, with the job it is in.</summary>
        private static List<(string File, int Line, string Job, string Version)> SetupDotnetVersions()
        {
            var found = new List<(string, int, string, string)>();
            var workflows = Directory.GetFiles(Path.Combine(RepoPaths.Root, ".github", "workflows"), "*.yml");
            foreach (var path in workflows.OrderBy(p => p, StringComparer.Ordinal))
            {
                var file = Path.GetFileName(path);
                var job = "";
                var lines = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                for (var i = 0; i < lines.Length; i++)
                {
                    var key = Regex.Match(lines[i], @"^  ([A-Za-z0-9_-]+):\s*$");
                    if (key.Success) { job = key.Groups[1].Value; }

                    var setting = Regex.Match(lines[i], @"^(?<indent>\s*)dotnet-version:\s*(?<value>[^#]*?)\s*(?:#.*)?$");
                    if (!setting.Success) { continue; }

                    var value = setting.Groups["value"].Value.Trim('\'', '"');
                    if (value is "|" or ">" or "|-" or ">-")
                    {
                        // A block list: one version per line, each indented deeper than the key.
                        var indent = setting.Groups["indent"].Value.Length;
                        for (var j = i + 1; j < lines.Length && lines[j].Length - lines[j].TrimStart().Length > indent; j++)
                        {
                            var item = lines[j].Trim().Trim('\'', '"');
                            if (item.Length > 0) { found.Add((file, j + 1, job, item)); }
                        }
                    }
                    else
                    {
                        found.Add((file, i + 1, job, value));
                    }
                }
            }

            return found;
        }

        [Fact]
        public void Every_setup_dotnet_step_installs_the_pinned_SDK()
        {
            var pin = OssScannerImageTests.PinnedSdk(RepoPaths.Root);
            var versions = SetupDotnetVersions();

            // Non-vacuity: the workflows install an SDK in well over a dozen jobs, and the pin is a full version. A scan
            // that found few, or a pin it could not read, is reading the wrong thing.
            Assert.Matches(@"^\d+\.\d+\.\d+$", pin);
            Assert.True(versions.Count >= 15, $"found only {versions.Count} `dotnet-version:` value(s) across the workflows.");

            var off = versions.Where(v => v.Version != pin && !DeliberatelyOtherSdk.ContainsKey(v.File + "/" + v.Job))
                              .Select(v => $"{v.File}:{v.Line} ({v.Job}) installs {v.Version}")
                              .ToList();
            Assert.True(off.Count == 0,
                "setup-dotnet step(s) that do not install the pinned SDK " + pin + ": [" + string.Join("; ", off) + "]. " +
                "global.json refuses any other SDK (rollForward: disable), so the job stops at its first dotnet command. " +
                "Name " + pin + ", or, for a job whose point is another SDK, list it in DeliberatelyOtherSdk with the reason.");
        }

        [Fact]
        public void Every_deliberate_exception_names_a_job_that_installs_another_SDK()
        {
            var pin = OssScannerImageTests.PinnedSdk(RepoPaths.Root);
            var versions = SetupDotnetVersions();

            var stale = DeliberatelyOtherSdk.Where(e => !versions.Any(v => v.File + "/" + v.Job == e.Key && v.Version != pin))
                                            .Select(e => e.Key + " (" + e.Value + ")")
                                            .ToList();
            Assert.True(stale.Count == 0,
                "DeliberatelyOtherSdk entries that no longer match a job installing a non-pinned SDK: [" +
                string.Join("; ", stale) + "]. An exception nothing uses would let the next job of that name drift unseen; " +
                "remove it.");
        }
    }
}
