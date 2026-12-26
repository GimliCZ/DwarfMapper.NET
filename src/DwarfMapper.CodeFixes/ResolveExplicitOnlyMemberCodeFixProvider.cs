// SPDX-License-Identifier: GPL-2.0-only

using System.Collections.Immutable;
using System.Composition;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;

namespace DwarfMapper.CodeFixes
{
    /// <summary>
    ///     Code fix for <c>DWARF072</c> (explicit-only mapper: a destination member has a same-named source but
    ///     auto-matching is disabled). The trust-boundary guard deliberately makes each member a conscious
    ///     decision; this offers the two decisions, as the message advises them:
    ///     <list type="bullet">
    ///         <item>
    ///             <description>
    ///                 <b>Map it</b> — <c>[MapProperty("Source", "Member")]</c> on the mapping method, or with the types of its
    ///                 pair on the class for a member of an object inside.
    ///             </description>
    ///         </item>
    ///         <item>
    ///             <description><b>Leave it out</b> — <c>[MapIgnore("Member")]</c>, unless a constructor has to be given it.</description>
    ///         </item>
    ///     </list>
    ///     Both resolve the diagnostic, so the developer picks the intent rather than hand-typing the attribute —
    ///     the adoption-easing half of the never-silent trust-boundary story.
    /// </summary>
    [ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(ResolveExplicitOnlyMemberCodeFixProvider))]
    [Shared]
    public sealed class ResolveExplicitOnlyMemberCodeFixProvider : CodeFixProvider
    {
        public override ImmutableArray<string> FixableDiagnosticIds => ImmutableArray.Create("DWARF072");

        public override FixAllProvider GetFixAllProvider()
        {
            return AdvisedDirective.FixAll;
        }

        public override Task RegisterCodeFixesAsync(CodeFixContext context)
        {
            return AdvisedDirective.OfferAsync(context, "MapWith", "LeaveOutWith");
        }
    }
}
