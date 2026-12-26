// SPDX-License-Identifier: GPL-2.0-only

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DwarfMapper.CodeFixes;
using DwarfMapper.Generator.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Host;
using Microsoft.CodeAnalysis.Host.Mef;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace DwarfMapper.Generator.Tests.CodeFixes
{
    /// <summary>
    ///     A document may be of a language that has no syntax: <c>GetSyntaxRootAsync</c> answers <see langword="null" /> for it. A fix that is
    ///     written where the report stands has no place there. It is not offered, and asking for it does not throw into the host.
    /// </summary>
    public class DocumentWithoutSyntaxCodeFixTests
    {
        /// <summary>Each with all that it needs elsewhere to offer a fix.</summary>
        private static readonly Dictionary<string, (CodeFixProvider Provider, DiagnosticDescriptor Descriptor, string[] Properties)> Providers = new(System.StringComparer.Ordinal)
        {
            ["DWARF001"] = (new AddMapIgnoreCodeFixProvider(), DiagnosticDescriptors.UnmappedMember, ["LeaveOutWith", "global::DwarfMapper.MapIgnore(\"X\")"]),
            ["DWARF052"] = (new AddReverseMapInverseCodeFixProvider(), DiagnosticDescriptors.ReverseMapTargetMissing, []),
            ["DWARF072"] = (new ResolveExplicitOnlyMemberCodeFixProvider(), DiagnosticDescriptors.AutoMatchDisabled, ["MapWith", "global::DwarfMapper.MapProperty(\"X\", \"X\")"]),
            ["DWARF085"] = (new RestateBaseConfigurationCodeFixProvider(), DiagnosticDescriptors.RestatedBaseDrift, ["SourcePair", "A|B", "Member", "X"])
        };

        [Theory]
        [InlineData("DWARF001")]
        [InlineData("DWARF052")]
        [InlineData("DWARF072")]
        [InlineData("DWARF085")]
        public async Task Nothing_is_offered(string id)
        {
            var (provider, descriptor, properties) = Providers[id];
            using var workspace = new AdhocWorkspace(MefHostServices.Create(MefHostServices.DefaultAssemblies.Add(typeof(LanguageWithoutSyntax).Assembly)));
            var document = workspace.AddProject("Words", LanguageWithoutSyntax.Name).AddDocument("M.txt", "M");
            Assert.Null(await document.GetSyntaxRootAsync());

            var report = Diagnostic.Create(descriptor,
                Location.Create("M.txt", new TextSpan(0, 1), new LinePositionSpan(new LinePosition(0, 0), new LinePosition(0, 1))),
                properties.Chunk(2).ToImmutableDictionary(p => p[0], p => (string?)p[1]));
            Assert.Equal(id, report.Id);
            var actions = new List<CodeAction>();

            await provider.RegisterCodeFixesAsync(new CodeFixContext(document, report, (a, _) => actions.Add(a), CancellationToken.None));

            Assert.Empty(actions);
        }
    }

    /// <summary>What makes the workspace know a language, and gives it nothing to parse one with.</summary>
    [ExportLanguageService(typeof(LanguageWithoutSyntax), Name)]
    [Shared]
    public sealed class LanguageWithoutSyntax : ILanguageService
    {
        public const string Name = "Words";
    }
}
