// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DwarfMapper.Generator.Tests.Contracts;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace DwarfMapper.Generator.Tests.SelfValidation
{
    /// <summary>
    ///     THE SELF-PARSE INVARIANT, and the proof that it is switched on; the same for a generator that threw.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <see cref="GeneratorTestHarness.AssertGeneratedSourceParses" /> carries the invariant and the
    ///         measurement that decided where it lives. This file answers the two questions the invariant cannot
    ///         answer about itself: does it actually FIRE on unparseable output, and is it actually WIRED into
    ///         every path that drives a generator — a check that is never called and a check that never fails are
    ///         indistinguishable from the outside, and this round has now recorded five instruments cited for
    ///         coverage they did not have.
    ///     </para>
    /// </remarks>
    public class GeneratedSourceParsesTests
    {
        private const string RunsADriver = "RunGeneratorsAndUpdateCompilation";

        /// <summary>
        ///     The check FIRES on output that does not parse — driven with a hand-broken source rather than by
        ///     un-fixing the generator, so the RED is reproducible without a revert.
        /// </summary>
        /// <remarks>
        ///     The text is the shape <c>b888cc3</c> shipped: an unescaped keyword where an identifier belongs.
        ///     A compilation is built around it whose tree carries a <c>.g.cs</c> path, because that suffix is
        ///     the harness's own discriminator for "the generator wrote this" — a fixture without it would pass
        ///     for reasons that have nothing to do with the check.
        /// </remarks>
        [Fact]
        public void The_invariant_fails_on_source_that_does_not_parse()
        {
            const string broken = """
                                  namespace Demo;
                                  public partial class M
                                  {
                                      public global::Demo.Dst Map(global::Demo.Src src)
                                      {
                                          return new global::Demo.Dst { class = src.class, };
                                      }
                                  }
                                  """;

            var compilation = CSharpCompilation.Create("SelfParseRedAsm",
                [CSharpSyntaxTree.ParseText(broken, path: "Demo.M.g.cs")],
                GeneratorTestHarness.ReferenceSet);

            var thrown = Record.Exception(() => GeneratorTestHarness.AssertGeneratedSourceParses(compilation));

            Assert.NotNull(thrown);
            Assert.Contains("DOES NOT PARSE", thrown.Message, StringComparison.Ordinal);
            Assert.Contains("Demo.M.g.cs", thrown.Message, StringComparison.Ordinal);
        }

        /// <summary>
        ///     The check PASSES on output that parses — so the assertion above is measuring the source and not
        ///     an unconditional throw.
        /// </summary>
        [Fact]
        public void The_invariant_passes_on_source_that_parses()
        {
            var compilation = CSharpCompilation.Create("SelfParseGreenAsm",
                [CSharpSyntaxTree.ParseText("namespace Demo { public partial class M { } }", path: "Demo.M.g.cs")],
                GeneratorTestHarness.ReferenceSet);

            Assert.Null(Record.Exception(() => GeneratorTestHarness.AssertGeneratedSourceParses(compilation)));
        }

        /// <summary>
        ///     It looks only at GENERATED trees. A test fixture is allowed to be broken C# — plenty deliberately
        ///     are — and attributing the consumer's own syntax error to the generator would make the invariant
        ///     fire on sources it has nothing to say about.
        /// </summary>
        [Fact]
        public void The_invariant_ignores_the_users_own_unparseable_source()
        {
            var compilation = CSharpCompilation.Create("SelfParseUserAsm",
                [CSharpSyntaxTree.ParseText("public class Broken { int class; }")],
                GeneratorTestHarness.ReferenceSet);

            Assert.Null(Record.Exception(() => GeneratorTestHarness.AssertGeneratedSourceParses(compilation)));
        }

        /// <summary>
        ///     No test of this project runs a driver but through the one method that asks both: whether a generator threw, and
        ///     whether what it wrote parses.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Roslyn turns the exception of a generator into a warning of its own (<c>CS8785</c>) and goes on without its files.
        ///         Eleven methods of the harness and two dozen tests ran a driver by themselves and read reports and files only, so
        ///         most of them took a generator that had ended for one with nothing to say (round 37, T-06).
        ///     </para>
        ///     <para>
        ///         Read out of the SOURCE rather than by running it, because "did this call happen" is not observable from a green
        ///         run: both checks are silent on correct output, so a missing call looks exactly like a passing one.
        ///     </para>
        /// </remarks>
        [Fact]
        public void Every_run_of_a_driver_goes_through_the_one_method_that_checks_it()
        {
            var places = new List<string>();
            foreach (var file in RepoPaths.SourceFiles(Path.Combine(RepoPaths.Tests, "DwarfMapper.Generator.Tests")))
            {
                var text = File.ReadAllText(file);
                if (text.Contains(RunsADriver, StringComparison.Ordinal))
                {
                    // Asked of the compiler: a text search finds the name in comments and in this file.
                    places.AddRange(CSharpSyntaxTree.ParseText(text).GetRoot().DescendantNodes().OfType<MemberAccessExpressionSyntax>()
                        .Where(access => access.Name.Identifier.ValueText == RunsADriver)
                        .Select(access => Path.GetFileName(file) + ", " + access.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.Identifier.ValueText));
                }
            }

            Assert.True(places is ["GeneratorTestHarness.cs, Drive"],
                "A driver is run in GeneratorTestHarness.Drive and nowhere else. It is run in:\n  " + string.Join("\n  ", places));
        }
    }
}
