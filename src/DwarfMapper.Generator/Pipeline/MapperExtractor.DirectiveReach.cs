// SPDX-License-Identifier: GPL-2.0-only

using System.Collections.Generic;
using System.Linq;
using DwarfMapper.Generator.Diagnostics;
using Microsoft.CodeAnalysis;

namespace DwarfMapper.Generator.Pipeline
{
    // What is said of a directive that does not reach every map one would expect it to.
    internal static partial class MapperExtractor
    {
        /// <summary>
        ///     Reports each directive on a method of <paramref name="classSymbol" /> that is written by hand: it is about a map that is
        ///     generated, and none is generated there (round 37, M-34).
        /// </summary>
        private static void ReportDirectivesOnMethodsWrittenByHand(INamedTypeSymbol classSymbol, List<DiagnosticInfo> diagnostics)
        {
            foreach (var method in classSymbol.GetMembers().OfType<IMethodSymbol>().Where(IsWrittenByHand))
                foreach (var directive in method.GetAttributes()
                                                .Where(a => KnownNames.IsOurs(a.AttributeClass) && !IsReadThere(KnownNames.AttributeSimpleName(a.AttributeClass), method))
                                                .Select(a => a.ApplicationSyntaxReference)
                                                .OfType<SyntaxReference>())
                    diagnostics.Add(new DiagnosticInfo(
                        DiagnosticDescriptors.DirectiveNotReadAtThisEndpoint,
                        LocationInfo.FromReference(directive),
                        $"{AsWritten(directive.GetSyntax())} on '{method.Name}' is not read: it is about a map that is generated, and '{method.Name}' is written by hand. " +
                        "Put it on the map it is meant for, or do in the body what it says."));

            // The two halves of a round trip are declared, whoever writes their bodies.
            static bool IsReadThere(string? directive, IMethodSymbol method)
            {
                return directive is KnownNames.BeforeMap or KnownNames.AfterMap or KnownNames.ProvidesMap || (directive == KnownNames.RoundTrip && method.IsPartialDefinition);
            }
        }

        /// <summary>An attribute as its author wrote it, but on one line and without comments: <c>[MapIgnore("Number")]</c>.</summary>
        private static string AsWritten(SyntaxNode attribute)
        {
            return "[" + attribute.ReplaceTrivia(attribute.DescendantTrivia(), static (_, _) => default).NormalizeWhitespace() + "]";
        }
    }
}
