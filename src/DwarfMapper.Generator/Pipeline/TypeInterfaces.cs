// SPDX-License-Identifier: GPL-2.0-only

using System.Linq;
using Microsoft.CodeAnalysis;

namespace DwarfMapper.Generator.Pipeline
{
    /// <summary>
    ///     Symbol-level predicates against the (.NET 10) Compilation.
    ///     Pure functions; no state is stored in cached models.
    /// </summary>
    internal static class TypeInterfaces
    {
        /// <summary>
        ///     Returns true for the eight core integral types plus nint/nuint.
        ///     Enums have SpecialType.None — this returns false for them.
        /// </summary>
        // NOTE (ISSUE-017): System_Char is deliberately ABSENT. Including it would give int -> char a
        // CreateChecked converter, i.e. silently enable a conversion that is EXPLICIT in C#. Mapperly moved
        // explicit casts out of its default set in v5.0 for exactly that reason. char -> int / char -> double
        // stay available because those are IMPLICIT casts and need no converter. The apparent disagreement
        // with NumericConverter.IsCrossCategoryLossy (which DOES count char as integer-kind) is intentional:
        // that classifier answers "do these sit in different numeric categories", not "may we synthesize a
        // narrowing converter". Pinned by CharConversionPolicyTests.
        internal static bool IsIntegral(ITypeSymbol t)
        {
            return t.SpecialType is
                SpecialType.System_SByte or SpecialType.System_Byte or
                SpecialType.System_Int16 or SpecialType.System_UInt16 or
                SpecialType.System_Int32 or SpecialType.System_UInt32 or
                SpecialType.System_Int64 or SpecialType.System_UInt64 or
                SpecialType.System_IntPtr or SpecialType.System_UIntPtr;
        }

        /// <summary>
        ///     Returns true when <paramref name="t" /> implements <c>IParsable&lt;T&gt;</c>
        ///     (i.e. the self-referential implementation <c>T : IParsable&lt;T&gt;</c>).
        ///     Guards null in case the compilation does not have System.IParsable`1 (older TFMs).
        /// </summary>
        internal static bool ImplementsIParsable(Compilation compilation, ITypeSymbol t)
        {
            var parsableOpen = compilation.GetTypeByMetadataName("System.IParsable`1");
            if (parsableOpen is null)
            {
                return false;
            }

            return t.AllInterfaces.Any(i =>
                SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, parsableOpen) && i.TypeArguments.Length == 1 && SymbolEqualityComparer.Default.Equals(i.TypeArguments[0], t));
        }

        /// <summary>
        ///     Returns true when <paramref name="t" /> implements <c>System.IFormattable</c>.
        /// </summary>
        internal static bool ImplementsIFormattable(ITypeSymbol t)
        {
            return t.AllInterfaces.Any(i =>
                i.ToDisplayString() == "System.IFormattable");
        }

        /// <summary>
        ///     Whether what implements <paramref name="method" /> of an interface of <c>System</c> for <paramref name="t" /> can be
        ///     called by its name. An explicit implementation cannot, and a method that stands in the open beside it, under the
        ///     same name, is another one. A retired method is CS0618 in a file that the consumer cannot change; called through the
        ///     interface it is not.
        /// </summary>
        internal static bool ImplementsInTheOpen(ITypeSymbol t, string @interface, string method)
        {
            return t.AllInterfaces
                // IFormattable, or IParsable<T>: a base class may implement IParsable for itself.
                .Where(i => i.Name == @interface && KnownNames.IsNamespace(i.ContainingNamespace, "System") && i.TypeArguments.All(a => SymbolEqualityComparer.Default.Equals(a, t)))
                .SelectMany(i => i.GetMembers(method))
                .Any(m => t.FindImplementationForInterfaceMember(m) is { DeclaredAccessibility: Accessibility.Public } implementation && !MapperExtractor.IsObsolete(implementation));
        }

        /// <summary>
        ///     Returns true for the integral set (sufficient for our generic-math scope).
        ///     Also walks AllInterfaces for robustness on exotic types, but the SpecialType
        ///     short-circuit is authoritative for all built-in integral types.
        /// </summary>
        internal static bool IsINumberBase(Compilation compilation, ITypeSymbol t)
        {
            if (IsIntegral(t))
            {
                return true;
            }

            var numberBaseOpen = compilation.GetTypeByMetadataName("System.Numerics.INumberBase`1");
            if (numberBaseOpen is null)
            {
                return false;
            }

            return t.AllInterfaces.Any(i =>
                SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, numberBaseOpen));
        }
    }
}
