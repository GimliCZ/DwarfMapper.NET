// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DwarfMapper.Generator.Core;
using DwarfMapper.Generator.Tests.Contracts;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests.SelfValidation
{
    /// <summary>
    ///     <b>Only <c>TypeNames</c> decides how the generator spells a type.</b>
    ///     <para>
    ///         The plain fully qualified format drops every nullable annotation, and nothing at the call site says so. Four
    ///         files carried an annotated copy of it, about eighty sites used the plain one, and which of them were right
    ///         showed only once a type argument was annotated: a helper written for <c>Box&lt;string?&gt;</c> served
    ///         <c>Box&lt;string&gt;</c> as well, or the generated file did not compile without a warning (round 37, C-01
    ///         and C-13 to C-15). A site that has to name <see cref="TypeNames.Identity" />, <see cref="TypeNames.Emitted" />
    ///         or <see cref="TypeNames.Declared" /> says which one it means.
    ///     </para>
    /// </summary>
    public sealed class TypeSpellingScanTests
    {
        // Built from the API's own name, so this file does not match itself.
        private const string Needle = nameof(SymbolDisplayFormat) + "." + nameof(SymbolDisplayFormat.FullyQualifiedFormat);

        [Fact]
        public void Only_TypeNames_uses_the_fully_qualified_format()
        {
            string[] projects = [RepoPaths.GeneratorSrcDir, Path.Combine(RepoPaths.Src, "DwarfMapper.Generator.Roslyn512")];
            var files = projects.SelectMany(RepoPaths.SourceFiles).ToList();
            Assert.True(files.Count >= 60, $"found only {files.Count} source file(s) of the generator; this scan is reading the wrong thing.");

            // Non-vacuity: the uses that should exist are found, so a needle that stopped matching cannot pass.
            var home = Path.Combine(RepoPaths.GeneratorSrcDir, "Core", nameof(TypeNames) + ".cs");
            Assert.NotEmpty(Uses(home));

            var offenders = files
                .Where(f => !string.Equals(f, home, StringComparison.OrdinalIgnoreCase))
                .SelectMany(f => Uses(f).Select(line => Path.GetRelativePath(RepoPaths.Src, f).Replace('\\', '/') + ":" + line))
                .ToList();

            Assert.True(offenders.Count == 0,
                $"{offenders.Count} site(s) spell a type themselves: [" + string.Join(", ", offenders) + "]. Use TypeNames.Identity " +
                "for a key, a typeof or a message, TypeNames.Emitted for a type the generated code names, and " +
                "TypeNames.Declared for a signature the consumer wrote or an element type.");
        }

        /// <summary>The 1-based lines that use the format; documentation comments name it without using it.</summary>
        private static List<int> Uses(string file)
        {
            return File.ReadLines(file)
                .Select((text, index) => (Text: text, Line: index + 1))
                .Where(x => x.Text.Contains(Needle, StringComparison.Ordinal) &&
                            !x.Text.TrimStart().StartsWith("//", StringComparison.Ordinal))
                .Select(x => x.Line)
                .ToList();
        }
    }
}
