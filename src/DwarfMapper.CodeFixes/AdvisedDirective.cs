// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Editing;
using Microsoft.CodeAnalysis.Simplification;

namespace DwarfMapper.CodeFixes
{
    /// <summary>
    ///     Writes the directive that a diagnostic advises.
    ///     <para>
    ///         The generator hands it over complete, in the diagnostic's PROPERTY bag, because only the generator knows which
    ///         member of the source it has to name, and whether the report is about the pair of types that the method maps or
    ///         about another one, which the directive names then. It is never read out of the message: rewording (or localising)
    ///         that would silently break the fix (ISSUE-028). What is decided here is where it is written: on the method that the
    ///         report is at, or, where it names its pair, on the class.
    ///     </para>
    /// </summary>
    internal static class AdvisedDirective
    {
        /// <summary>
        ///     Writes all that the reports of a document advise, each directive once. The batch fixer is not up to it: they are inserted
        ///     at one place, the method or the class, and of those it keeps the first alone.
        /// </summary>
        public static FixAllProvider FixAll { get; } = FixAllProvider.Create(async (context, document, reports) =>
            await WriteAsync(document, reports, context.CodeActionEquivalenceKey, context.CancellationToken).ConfigureAwait(false));

        /// <summary>
        ///     Offers the directives that the diagnostics of <paramref name="context" /> carry under these
        ///     <paramref name="properties" />, in their order. One that is not carried is not advised: a mandatory parameter of a
        ///     constructor cannot be ignored.
        /// </summary>
        public static async Task OfferAsync(CodeFixContext context, params string[] properties)
        {
            var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
            foreach (var report in context.Diagnostics)
                foreach (var property in properties)
                    foreach (var (_, written) in Advised(root, [report], property))
                    {
                        context.RegisterCodeFix(
                            CodeAction.Create(
                                $"Add [{new WithoutNamespaces().Visit(Parsed(written))}]",
                                cancellation => WriteAsync(context.Document, [report], property, cancellation),
                                property),
                            report);
                    }
        }

        private static async Task<Document> WriteAsync(Document document, IEnumerable<Diagnostic> reports, string? property, CancellationToken cancellation)
        {
            var editor = await DocumentEditor.CreateAsync(document, cancellation).ConfigureAwait(false);
            // By what is declared there and not by the place, since a class can be in several parts.
            var said = new HashSet<(string? Of, string Written)>();
            foreach (var (place, written) in Advised(editor.OriginalRoot, reports, property))
                if (said.Add((editor.SemanticModel.GetDeclaredSymbol(place, cancellation)?.ToDisplayString(), written)))
                {
                    editor.AddAttribute(place, Parsed(written).WithAdditionalAnnotations(Simplifier.Annotation));
                }

            return editor.GetChangedDocument();
        }

        /// <summary>
        ///     What each of the <paramref name="reports" /> advises under <paramref name="property" />, and the declaration that it is
        ///     written on. Nothing is advised where there is no such declaration.
        /// </summary>
        private static IEnumerable<(SyntaxNode Place, string Written)> Advised(SyntaxNode? root, IEnumerable<Diagnostic> reports, string? property)
        {
            foreach (var report in reports)
            {
                var written = report.Properties.FirstOrDefault(p => string.Equals(p.Key, property, StringComparison.Ordinal)).Value;
                if (written is null)
                {
                    continue;
                }

                var reported = root?.FindNode(report.Location.SourceSpan);
                SyntaxNode? place = Parsed(written).Name is QualifiedNameSyntax { Right: GenericNameSyntax }
                    ? reported?.FirstAncestorOrSelf<TypeDeclarationSyntax>()
                    : reported?.FirstAncestorOrSelf<MethodDeclarationSyntax>();
                if (place is not null)
                {
                    yield return (place, written);
                }
            }
        }

        private static AttributeSyntax Parsed(string written)
        {
            return SyntaxFactory.ParseCompilationUnit($"[{written}] class C;").Members[0].AttributeLists[0].Attributes[0];
        }

        /// <summary>The directive as the menu shows it. In the file every name is written in full, and shortened as far as its usings allow.</summary>
        private sealed class WithoutNamespaces : CSharpSyntaxRewriter
        {
            public override SyntaxNode? VisitQualifiedName(QualifiedNameSyntax node)
            {
                return Visit(node.Right);
            }

            public override SyntaxNode? VisitAliasQualifiedName(AliasQualifiedNameSyntax node)
            {
                return Visit(node.Name);
            }
        }
    }
}
