// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DwarfMapper.Generator.Tests.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace DwarfMapper.Generator.Tests.SelfValidation
{
    /// <summary>
    ///     <b>A set or a dictionary of strings says how it compares them.</b>
    ///     <para>
    ///         Every other way to make one without a comparer is MA0002, an error in this repository. A collection expression
    ///         could not state one before C# 15, so on the pinned SDK the analyzer passes over <c>HashSet&lt;string&gt; x = []</c>;
    ///         under the .NET 11 SDK it does not, and the <c>net11</c> job stopped at thirteen such places that every local
    ///         check had passed (round 37). This asks the same question on every SDK.
    ///     </para>
    /// </summary>
    public sealed class ComparerStatedScanTests
    {
        private static readonly CSharpParseOptions Options = new(LanguageVersion.Latest);

        [Fact]
        public void No_collection_expression_makes_a_string_keyed_collection()
        {
            var projects = Directory.EnumerateDirectories(RepoPaths.Src).ToList();
            var shared = Parse(Path.Combine(RepoPaths.Src, "Shared"));
            var generator = Parse(RepoPaths.GeneratorSrcDir);
            Assert.True(generator.Count >= 60, $"found only {generator.Count} source file(s) of the generator; this scan is reading the wrong thing.");

            var offenders = new List<string>();
            foreach (var project in projects)
            {
                var own = Parse(project);
                // The 5.12 build compiles the generator's files beside its own; alone, its types would not be found.
                var beside = string.Equals(Path.GetFileName(project), "DwarfMapper.Generator.Roslyn512", StringComparison.Ordinal) ? generator : [];
                offenders.AddRange(Offenders(own, [.. beside, .. string.Equals(Path.GetFileName(project), "Shared", StringComparison.Ordinal) ? [] : shared]));
            }

            Assert.True(offenders.Count == 0,
                $"{offenders.Count} place(s) make a string-keyed collection that does not say how it compares: [" + string.Join(", ", offenders) +
                "]. Write new HashSet<string>(StringComparer.Ordinal), or the comparer that is meant.");
        }

        /// <summary>The question itself, on what it has to find and on what it has to leave alone.</summary>
        [Fact]
        public void The_scan_tells_a_string_keyed_collection_from_the_others()
        {
            const string Source = """
                                  using System.Collections.Generic;
                                  class C
                                  {
                                      HashSet<string> _field = [];                             // 4
                                      Dictionary<string, int> Property { get; } = [];          // 5
                                      static HashSet<string> Returned(bool b) => b ? null : []; // 6
                                      static void Take(SortedSet<string> names, int more) { }
                                      static void Calls(HashSet<string> assigned)
                                      {
                                          Take([], 1);                                         // 10
                                          assigned = ["a"];                                    // 11
                                          List<string> list = [];
                                          string[] array = [];
                                          HashSet<int> numbers = [];
                                          IReadOnlyCollection<string> any = [];
                                          HashSet<string> stated = new(System.StringComparer.Ordinal);
                                      }
                                  }
                                  """;

            Assert.Equal(["probe.cs:4", "probe.cs:5", "probe.cs:6", "probe.cs:10", "probe.cs:11"],
                Offenders([CSharpSyntaxTree.ParseText(Source, Options, "probe.cs")], []));
        }

        private static List<SyntaxTree> Parse(string project)
        {
            return RepoPaths.SourceFiles(project).Select(f => CSharpSyntaxTree.ParseText(File.ReadAllText(f), Options, f)).ToList();
        }

        /// <summary>
        ///     The collection expressions of <paramref name="own" /> whose type could have been given a comparer of strings.
        ///     What else does not compile here (a file beside the wrong framework) leaves these types as they are.
        /// </summary>
        private static List<string> Offenders(List<SyntaxTree> own, List<SyntaxTree> beside)
        {
            var compilation = CSharpCompilation.Create("ComparerStated", [.. own, .. beside], GeneratorTestHarness.ReferenceSet,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            var offenders = new List<string>();
            foreach (var tree in own)
            {
                var made = tree.GetRoot().DescendantNodes().OfType<CollectionExpressionSyntax>().ToList();
                if (made.Count == 0)
                {
                    continue;
                }

                var model = compilation.GetSemanticModel(tree);
                offenders.AddRange(made
                    .Where(e => model.GetTypeInfo(e).ConvertedType is INamedTypeSymbol type && TakesAComparerOfStrings(type))
                    .Select(e => Path.GetFileName(tree.FilePath) + ":" + (tree.GetLineSpan(e.Span).StartLinePosition.Line + 1)));
            }

            return offenders;
        }

        private static bool TakesAComparerOfStrings(INamedTypeSymbol type)
        {
            return type.InstanceConstructors
                .SelectMany(c => c.Parameters)
                .Any(p => p.Type is INamedTypeSymbol { Name: nameof(IEqualityComparer<string>) or nameof(IComparer<string>), TypeArguments: [{ SpecialType: SpecialType.System_String }] });
        }
    }
}
