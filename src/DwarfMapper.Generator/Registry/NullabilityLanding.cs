// SPDX-License-Identifier: GPL-2.0-only

using System.Collections.Generic;
using System.Linq;
using DwarfMapper.Generator.Pipeline;
using Microsoft.CodeAnalysis;

namespace DwarfMapper.Generator.Registry
{
    /// <summary>
    ///     Where, if anywhere, assigning a value of one type to a member of another disagrees about nullable reference
    ///     annotations in a way C# warns about. Ordered: every value above <see cref="WarnsOnly" /> is a place a null can
    ///     land that the destination forbids.
    /// </summary>
    internal enum NullLanding
    {
        /// <summary>
        ///     The annotations agree, or differ only where C# accepts it: <c>string</c> into <c>string?</c>, or a
        ///     covariant widening such as <c>string[]</c> into <c>string?[]</c>.
        /// </summary>
        None = 0,

        /// <summary>
        ///     No null lands where one is forbidden, but C# warns in the generated file: an invariant type argument differs -
        ///     <c>List&lt;string&gt;</c> into <c>List&lt;string?&gt;</c> (CS8619) - or a null goes into a <c>string</c> of a file
        ///     without annotations, which the generated file writes as one that takes none.
        /// </summary>
        WarnsOnly = 1,

        /// <summary>The value itself is a nullable reference and the destination is not (CS8601).</summary>
        Value = 2,

        /// <summary>An element - an array's, or a collection type argument's - is nullable where the destination's is not.</summary>
        Element = 3,

        /// <summary>A dictionary's value type is nullable where the destination's is not.</summary>
        DictionaryValue = 4
    }

    /// <summary>
    ///     Finds the <see cref="NullLanding" /> of a direct assignment - what the registry emits for an identity or
    ///     implicit conversion. Walked in parallel over array element types and generic type arguments, the positions
    ///     such a conversion carries annotations through; a generic destination is matched against the source viewed
    ///     as that destination's definition (itself, a base type or an interface), so <c>List&lt;string?&gt;</c> into
    ///     <c>IReadOnlyList&lt;string&gt;</c> compares <c>string?</c> with <c>string</c>.
    /// </summary>
    /// <remarks>
    ///     Variance decides only whether C# WARNS about a difference, never whether a null lands: a nullable element
    ///     into a non-nullable one lands through a covariant <c>IReadOnlyList&lt;out T&gt;</c> exactly as through an
    ///     invariant <c>List&lt;T&gt;</c>. The one position that is fine the other way round is a contravariant
    ///     (<c>in</c>) argument, which consumes values instead of holding them.
    /// </remarks>
    internal static class NullabilityLanding
    {
        public static NullLanding Find(ITypeSymbol source, ITypeSymbol destination)
        {
            return OfANull(source, destination, NullLanding.Value) ?? Inside(source, destination);
        }

        /// <summary>What becomes of the null that <paramref name="source" /> itself may be, or null where C# does not mind it.</summary>
        private static NullLanding? OfANull(ITypeSymbol source, ITypeSymbol destination, NullLanding landingHere)
        {
            return !IsNullableRef(source) || !IsNonNullableRef(destination) ? null
                : destination.NullableAnnotation == NullableAnnotation.NotAnnotated ? landingHere
                : NullLanding.WarnsOnly;
        }

        private static NullLanding Inside(ITypeSymbol source, ITypeSymbol destination)
        {
            if (source is IArrayTypeSymbol sourceArray && destination is IArrayTypeSymbol destinationArray)
            {
                return Position(sourceArray.ElementType, destinationArray.ElementType, VarianceKind.Out, NullLanding.Element);
            }

            // A struct goes into a nullable one of its type as it is.
            if (MapperExtractor.Unwrapped(destination) is not INamedTypeSymbol { IsGenericType: true } named ||
                ViewAs(MapperExtractor.Unwrapped(source), named.OriginalDefinition) is not { } view)
            {
                return NullLanding.None;
            }

            var result = NullLanding.None;
            foreach (var landing in ArgumentsOf(view).Zip(ArgumentsOf(named), (from, to) => Position(from.Argument,
                         to.Argument,
                         to.Parameter.Variance,
                         to.Parameter.Ordinal == 1 && IsDictionary(named) ? NullLanding.DictionaryValue : NullLanding.Element)))
            {
                // The first position a null lands at names the diagnostic; a mere warning never outranks one.
                if (landing > NullLanding.WarnsOnly)
                {
                    return landing;
                }

                if (landing == NullLanding.WarnsOnly)
                {
                    result = NullLanding.WarnsOnly;
                }
            }

            return result;
        }

        /// <summary>The type arguments of a type, and those of the types it is nested in: <c>string</c> of an <c>Out&lt;string&gt;.In</c>.</summary>
        private static IEnumerable<(ITypeSymbol Argument, ITypeParameterSymbol Parameter)> ArgumentsOf(INamedTypeSymbol type)
        {
            for (INamedTypeSymbol? t = type; t is not null; t = t.ContainingType)
                foreach (var parameter in t.OriginalDefinition.TypeParameters)
                    yield return (t.TypeArguments[parameter.Ordinal], parameter);
        }

        /// <summary>
        ///     One type-argument position under its variance. A null landing anywhere inside it is reported as this
        ///     position (<paramref name="landingHere" />), because this position's declared type is what the consumer
        ///     edits to fix it.
        /// </summary>
        private static NullLanding Position(ITypeSymbol source, ITypeSymbol destination, VarianceKind variance, NullLanding landingHere)
        {
            var landing = variance == VarianceKind.In ? NullLanding.None : OfANull(source, destination, landingHere) ?? Inside(source, destination);
            if (landing > NullLanding.WarnsOnly)
            {
                return landingHere;
            }

            // A covariant argument goes from the source to the destination, a contravariant one the other way, where no null of it
            // lands, and an invariant one has to go both ways.
            return landing == NullLanding.None && variance != VarianceKind.Out
                ? Position(destination, source, VarianceKind.Out, NullLanding.WarnsOnly)
                : landing;
        }

        private static INamedTypeSymbol? ViewAs(ITypeSymbol source, INamedTypeSymbol definition)
        {
            for (var t = source as INamedTypeSymbol; t is not null; t = t.BaseType)
                if (SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, definition))
                {
                    return t;
                }

            foreach (var i in source.AllInterfaces)
                if (SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, definition))
                {
                    return i;
                }

            return null;
        }

        private static bool IsDictionary(INamedTypeSymbol type)
        {
            return IsDictionaryInterface(type) || type.AllInterfaces.Any(IsDictionaryInterface);
        }

        private static bool IsDictionaryInterface(INamedTypeSymbol type)
        {
            return type.TypeArguments.Length == 2 &&
                   type.Name is "IDictionary" or "IReadOnlyDictionary" &&
                   KnownNames.IsNamespace(type.ContainingNamespace, "System.Collections.Generic");
        }

        private static bool IsNullableRef(ITypeSymbol type)
        {
            return type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.Annotated;
        }

        /// <summary>Whether the generated file writes the type as one that takes no null, as it does one without an annotation.</summary>
        private static bool IsNonNullableRef(ITypeSymbol type)
        {
            return type.IsReferenceType && type.NullableAnnotation != NullableAnnotation.Annotated;
        }
    }
}
