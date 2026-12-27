// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace DwarfMapper.Generator.Pipeline
{
    /// <summary>
    ///     The applications of attributes on one declaration, which may stand on several of its parts and in several files.
    /// </summary>
    internal static class AttributeApplications
    {
        /// <summary>
        ///     The applications in the order of their files' names and of their places in the file. What stacked directives bind to goes
        ///     by it, so it may not go by the order in which the compiler gets the files. What comes from another assembly has no place,
        ///     and keeps its order.
        /// </summary>
        public static IEnumerable<AttributeData> InSourceOrder(this IEnumerable<AttributeData> applications)
        {
            return applications
                .Select(application => (Application: application, Place: application.ApplicationSyntaxReference))
                .OrderBy(a => a.Place?.SyntaxTree.FilePath ?? "", StringComparer.Ordinal)
                .ThenBy(a => a.Place?.Span.Start ?? 0)
                .Select(a => a.Application);
        }

        /// <summary>
        ///     Whether the part of the type at hand is the one to speak for all of it: the first that has the attribute. A generator is
        ///     handed a type once for each of these, and the type gets its maps, and its file, once.
        /// </summary>
        public static bool IsTheFirstPart(GeneratorAttributeSyntaxContext ctx)
        {
            var attribute = KnownNames.AttributeSimpleName(ctx.Attributes[0].AttributeClass);
            var first = ctx.TargetSymbol.GetAttributes()
                .Where(a => KnownNames.IsOurs(a.AttributeClass) && KnownNames.AttributeSimpleName(a.AttributeClass) == attribute)
                .Select(a => a.ApplicationSyntaxReference)
                .OfType<SyntaxReference>()
                .First();

            return first.SyntaxTree == ctx.TargetNode.SyntaxTree && ctx.TargetNode.Span.Contains(first.Span);
        }
    }
}
