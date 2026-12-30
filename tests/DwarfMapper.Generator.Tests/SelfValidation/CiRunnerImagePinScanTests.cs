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
    ///     <b>A job names the image it was proven on.</b>
    ///     <para>
    ///         GitHub moves <c>ubuntu-latest</c> from Ubuntu 24.04 to 26.04 over several weeks, 2026-10-19 to
    ///         2026-11-19 (actions/runner-images#14748). Inside that window two jobs of one run can land on different
    ///         images, so a red can be the image rather than the change, and a green says nothing about the image the
    ///         next run gets. The SDK (<c>global.json</c>, <c>rollForward: disable</c>) and every action (a commit SHA)
    ///         are pinned for the same reason: what a gate ran on is part of its verdict.
    ///     </para>
    ///     <para>
    ///         So no job floats on a <c>-latest</c> label, and moving to a new image is one commit that changes
    ///         <see cref="Pinned" /> here and the labels in the workflows together. Round 35 (T8) made that move, from
    ///         24.04 to 26.04, on the owner's decision that the pipeline runs one Ubuntu and not two; the canary job
    ///         that had tried 26.04 beside the 24.04 pins went with it, and no job is allowed another image. Round 37
    ///         pinned Windows and macOS as well, to the images their <c>-latest</c> stood for that day.
    ///     </para>
    /// </summary>
    public class CiRunnerImagePinScanTests
    {
        /// <summary>One image for each system the pipeline runs on.</summary>
        private static readonly string[] Pinned = ["macos-26", "ubuntu-26.04", "windows-2025"];

        /// <summary>
        ///     Every runner image the workflows name, with its place: on <c>runs-on:</c>, in a matrix, in a condition. The
        ///     comments are left out; they name the floating labels to say why no job uses them.
        /// </summary>
        private static List<(string Place, string Label)> Labels()
        {
            var found = new List<(string, string)>();
            var workflows = Directory.GetFiles(Path.Combine(RepoPaths.Root, ".github", "workflows"), "*.yml");
            foreach (var path in workflows.OrderBy(p => p, StringComparer.Ordinal))
            {
                var lines = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                for (var i = 0; i < lines.Length; i++)
                {
                    var place = $"{Path.GetFileName(path)}:{i + 1}";
                    found.AddRange(Regex.Matches(WorkflowLimitsScanTests.WithoutComment(lines[i]), @"\b(?:macos|ubuntu|windows)-[A-Za-z0-9.]+")
                                        .Select(label => (place, label.Value)));
                }
            }

            return found;
        }

        [Fact]
        public void Every_job_runs_on_the_one_pinned_image_of_its_system()
        {
            var labels = Labels();

            var unpinned = labels.Where(l => !Pinned.Contains(l.Label, StringComparer.Ordinal))
                                 .Select(l => $"{l.Place} names {l.Label}")
                                 .ToList();
            Assert.True(unpinned.Count == 0,
                "Image(s) that are not pinned: [" + string.Join("; ", unpinned) + "]. A `-latest` label moves between " +
                "images over weeks, so a job on it can be measured on another image than its neighbours. Name one of " +
                string.Join(", ", Pinned) + ", or move every use of a pin and its entry here in one commit.");

            // Non-vacuity: the workflows declare well over a dozen Linux jobs, so a scan that found few is reading the
            // wrong thing and the check above passed over nothing. And a pin that no workflow names any more is stale.
            Assert.True(labels.Count(l => l.Label.StartsWith("ubuntu-", StringComparison.Ordinal)) >= 15,
                $"found only {labels.Count} image name(s) across the workflows.");
            Assert.All(Pinned, image => Assert.Contains(labels, l => string.Equals(l.Label, image, StringComparison.Ordinal)));
        }
    }
}
