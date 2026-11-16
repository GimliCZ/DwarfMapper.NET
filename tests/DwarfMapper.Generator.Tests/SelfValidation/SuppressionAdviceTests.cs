// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using DwarfMapper.Generator.Tests.Contracts;
using Xunit;

namespace DwarfMapper.Generator.Tests.SelfValidation
{
    /// <summary>
    ///     User-facing documentation and diagnostic text must not send a reader to <c>.editorconfig</c> to change a
    ///     DWARF diagnostic's severity: DwarfMapper reports at a location the compiler does not tie to a source file, so a
    ///     per-file severity never reaches its diagnostics. The
    ///     project-wide switch that does is a <c>.globalconfig</c> (<c>is_global = true</c>).
    /// </summary>
    /// <remarks>
    ///     Measured 2026-10-11 in a real build on 1.1.0-rc14 and pinned in-process by
    ///     <c>SuppressionPathwayTests</c> (NegativeCases): <c>.editorconfig</c> neither silenced nor escalated
    ///     DWARF070/DWARF076, a <c>.globalconfig</c> did both. <c>docs/diagnostics.md</c> had recommended
    ///     <c>.editorconfig</c> sixteen times, including in its severity table for every id - so a reader who
    ///     followed the docs exactly concluded the generator ignored its own configuration, and reached for a
    ///     project-wide <c>NoWarn</c>. The rule is deliberately blunt: a line that mentions <c>.editorconfig</c>
    ///     must be saying that it does not apply.
    /// </remarks>
    public sealed class SuppressionAdviceTests
    {
        private static readonly Regex Negation = new(@"\bnot\b|n't\b|\bno effect\b|\bnever\b", RegexOptions.IgnoreCase);

        public static IEnumerable<string> UserFacingFiles()
        {
            var root = RepoPaths.Root;
            yield return Path.Combine(root, "README.md");
            // Every page in docs/ is guidance now: the dated plan that needed an exemption here moved to Issues/history.
            foreach (var f in Directory.GetFiles(Path.Combine(root, "docs"), "*.md"))
                yield return f;
            foreach (var f in Directory.GetFiles(Path.Combine(root, "docs", "howto"), "*.md"))
                yield return f;
            foreach (var f in Directory.GetFiles(Path.Combine(root, "docs", "generated"), "*.md"))
                yield return f;
            foreach (var f in Directory.GetFiles(Path.Combine(root, "src", "DwarfMapper"), "*.cs"))
                yield return f;
            yield return Path.Combine(RepoPaths.GeneratorSrcDir, "Diagnostics", "DiagnosticDescriptors.cs");
        }

        [Fact]
        public void No_user_facing_text_recommends_editorconfig_for_a_DWARF_severity()
        {
            var offenders = new List<string>();
            foreach (var file in UserFacingFiles())
            {
                var lines = File.ReadAllLines(file);
                for (var i = 0; i < lines.Length; i++)
                    if (lines[i].Contains("editorconfig", StringComparison.OrdinalIgnoreCase) && !Negation.IsMatch(lines[i]))
                        offenders.Add(Path.GetRelativePath(RepoPaths.Root, file) + ":" + (i + 1) + "  " + lines[i].Trim());
            }

            Assert.True(offenders.Count == 0,
                "These lines send a reader to .editorconfig, which does not reach a DwarfMapper diagnostic (see " +
                "SuppressionPathwayTests). Name a .globalconfig (is_global = true) for a project-wide severity, or " +
                "the per-site intent statement where one exists:\n  " + string.Join("\n  ", offenders));
        }

        // Wider than Negation on purpose: "no DWARF warning ever needs a NoWarn" and "nothing short of a NoWarn
        // silenced it" are the two ways this text legitimately mentions the switch.
        private static readonly Regex NoWarnNegation = new(@"\bnot\b|n't\b|\bno\b|\bnever\b|\bnothing\b", RegexOptions.IgnoreCase);

        /// <summary>
        ///     Owner ruling 2026-09-27: "there should be no reason to do nowarn with dwarf". Every DWARF risk a
        ///     consumer accepts deliberately is accepted where it is - a per-site statement of intent
        ///     (<c>[MapProperty(AllowNull = true)]</c>, <c>[MapClone]</c>) - or, project-wide, in a
        ///     <c>.globalconfig</c>, which can also escalate. So user-facing text may mention <c>NoWarn</c> only to
        ///     say it is not the advice. DWARF076's own message, DWARF108's message and two docs entries recommended
        ///     it until round 32; this is what keeps the next one from doing so.
        /// </summary>
        [Fact]
        public void No_user_facing_text_recommends_NoWarn_for_a_DWARF_diagnostic()
        {
            var offenders = new List<string>();
            foreach (var file in UserFacingFiles())
            {
                var lines = File.ReadAllLines(file);
                for (var i = 0; i < lines.Length; i++)
                    if (lines[i].Contains("NoWarn", StringComparison.OrdinalIgnoreCase) && !NoWarnNegation.IsMatch(lines[i]))
                        offenders.Add(Path.GetRelativePath(RepoPaths.Root, file) + ":" + (i + 1) + "  " + lines[i].Trim());
            }

            Assert.True(offenders.Count == 0,
                "These lines recommend <NoWarn> for a DWARF diagnostic. Name the per-site statement of intent the " +
                "diagnostic's entry gives, or a .globalconfig for a project-wide severity:\n  " +
                string.Join("\n  ", offenders));
        }

        [Fact]
        public void The_scan_reads_the_files_it_claims_to()
        {
            // Non-vacuity: diagnostics.md is the file the rule exists for.
            Assert.Contains(UserFacingFiles(), f => f.EndsWith(Path.Combine("docs", "diagnostics.md"), StringComparison.Ordinal));
        }
    }
}
