// SPDX-License-Identifier: GPL-2.0-only

using System.Collections.Immutable;
using System.Composition;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;

namespace DwarfMapper.CodeFixes
{
    /// <summary>
    ///     Code fix for <c>DWARF001</c> (a destination member has no source). The completeness gate requires the
    ///     member be either mapped or explicitly ignored; this offers the "ignore it" half, as the message advises it:
    ///     <c>[MapIgnore("Member")]</c> on the mapping method, or <c>[MapIgnore&lt;TTarget&gt;("Member")]</c> on the class for a
    ///     member of an object inside.
    /// </summary>
    [ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(AddMapIgnoreCodeFixProvider))]
    [Shared]
    public sealed class AddMapIgnoreCodeFixProvider : CodeFixProvider
    {
        public override ImmutableArray<string> FixableDiagnosticIds => ImmutableArray.Create("DWARF001");

        public override FixAllProvider GetFixAllProvider()
        {
            return AdvisedDirective.FixAll;
        }

        public override Task RegisterCodeFixesAsync(CodeFixContext context)
        {
            return AdvisedDirective.OfferAsync(context, "LeaveOutWith");
        }
    }
}
