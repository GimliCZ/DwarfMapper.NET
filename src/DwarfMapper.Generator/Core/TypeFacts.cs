// SPDX-License-Identifier: GPL-2.0-only

using System.Linq;
using Microsoft.CodeAnalysis;

namespace DwarfMapper.Generator.Core
{
    /// <summary>
    ///     Type-level facts an emitter needs BEFORE it writes a null test into generated code.
    ///     <para>
    ///         One named predicate rather than an inline test per call site, because the inline form is how the
    ///         registry front door shipped broken output. <c>MapToGenerator</c> asked this question in three
    ///         different ways in one file: the nested-object helper asked <c>src.IsReferenceType</c> before
    ///         null-propagating; the extension-method path asked nothing at all and wrote
    ///         <c>if (source is null) throw …</c> into every method it emitted; and the collection helper asked
    ///         nothing either and wrote <c>if (s is null) return …</c> into every one it synthesized. A
    ///         <c>struct</c> source is legal per <c>[MapTo]</c>'s own <c>AttributeUsage</c>, so the second
    ///         produced a generated file the C# compiler rejects (CS0037) for a placement the attribute itself
    ///         permits — and the third needed no value-type source at all, because
    ///         <c>CollectionConverter.TryGetEnumerableElement</c> admits any <c>IEnumerable&lt;T&gt;</c>
    ///         including a struct one, so an ordinary CLASS with a value-type collection member reached it.
    ///     </para>
    ///     <para>
    ///         A guard that lives on one path and not on its siblings is the shape of that defect, and it does
    ///         not stop at two: the collection site was sixty lines from the other two and was missed by the fix
    ///         that unified them. All four emission sites read this predicate now.
    ///     </para>
    /// </summary>
    internal static class TypeFacts
    {
        /// <summary>
        ///     Whether a value of <paramref name="type" /> can be <c>null</c> at all — the question that has to be
        ///     answered before an <c>x is null</c> test is emitted, since the compiler rejects that pattern
        ///     against a non-nullable value type with CS0037.
        ///     <para>
        ///         NOT "is a reference type". <c>Nullable&lt;T&gt;</c> IS a value type and can still be null, so a
        ///         <c>T?</c> source needs the guard exactly as a class source does — the discrimination this
        ///         predicate exists to get right, and the one a naive <c>!IsValueType</c> would get wrong in the
        ///         opposite direction.
        ///     </para>
        ///     <para>
        ///         Keyed on <see cref="ITypeSymbol.IsValueType" /> with that single exception rather than on
        ///         <c>IsReferenceType</c>, so an unconstrained type parameter — which is neither, as far as the
        ///         symbol is concerned, and is null when substituted with a reference type — answers true and
        ///         keeps its guard, while <c>T where T : struct</c> answers false. No source position the registry
        ///         reads can currently BE a type parameter (<c>[MapTo]</c> sits on a class or struct declaration),
        ///         but a predicate that is correct only for the inputs which happen to reach it today is the next
        ///         version of the defect above.
        ///     </para>
        ///     <para>
        ///         Says nothing about nullable ANNOTATIONS on purpose. A non-nullable-annotated reference source
        ///         still answers true here: the annotation is a promise the caller makes to the compiler, not one
        ///         the generated code — which is public API reachable from unannotated assemblies — may rely on.
        ///         Annotation-sensitive questions have their own predicates on the mapper path.
        ///     </para>
        /// </summary>
        internal static bool CanBeNull(ITypeSymbol type)
        {
            return !type.IsValueType || IsNullableValueType(type);
        }

        /// <summary>
        ///     Whether <paramref name="named" />, a type argument of an attribute, names <paramref name="type" />. An attribute cannot write
        ///     what the elements of a tuple are called (CS8970), so a type that differs in nothing else is meant too.
        /// </summary>
        internal static bool IsNamedBy(ITypeSymbol type, ITypeSymbol named)
        {
            return SymbolEqualityComparer.Default.Equals(type, named) || (type, named) switch
            {
                (IArrayTypeSymbol array, IArrayTypeSymbol other) => array.Rank == other.Rank && IsNamedBy(array.ElementType, other.ElementType),
                (INamedTypeSymbol generic, INamedTypeSymbol other) => SymbolEqualityComparer.Default.Equals(generic.OriginalDefinition, other.OriginalDefinition) &&
                                                                      generic.TypeArguments.Zip(other.TypeArguments, IsNamedBy).All(static same => same) &&
                                                                      (generic.ContainingType is not { } around || IsNamedBy(around, other.ContainingType)),
                _ => false
            };
        }

        /// <summary>
        ///     <paramref name="type" /> as the <paramref name="target" /> it is - itself, a base type or an interface of it -
        ///     with the nullable annotations it has there: a <c>Box&lt;string?&gt;</c> seen as a <c>Base&lt;string&gt;</c> is
        ///     a <c>Base&lt;string?&gt;</c>. <see langword="null" /> when it is none of them: an <c>int</c> converted to a
        ///     <c>long</c>, or lifted into an <c>int?</c>.
        /// </summary>
        internal static ITypeSymbol? ViewAs(ITypeSymbol type, ITypeSymbol target)
        {
            for (var t = type; t is not null; t = t.BaseType)
                if (SymbolEqualityComparer.Default.Equals(t, target))
                {
                    return t;
                }

            foreach (var i in type.AllInterfaces)
                if (SymbolEqualityComparer.Default.Equals(i, target))
                {
                    return i;
                }

            return null;
        }

        // Constructed Nullable<T> only; the unbound System.Nullable<T> definition is matched through
        // OriginalDefinition so `int?` and `SrcValue?` both answer the same way.
        private static bool IsNullableValueType(ITypeSymbol type)
        {
            return type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
        }
    }
}
