// SPDX-License-Identifier: GPL-2.0-only

using System.Linq;
using DwarfMapper.Generator.Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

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
        ///     Whether C# finds a method of <paramref name="t" /> for <paramref name="call" /> that gives a <paramref name="result" />.
        ///     It finds none where the type implements an interface explicitly, and it may find another one, whose result is not the
        ///     one that is wanted. A retired method is CS0618 in a file that the consumer cannot change; called through the interface
        ///     it is not.
        /// </summary>
        /// <remarks>
        ///     C# is asked at the start of a file. What the file imports counts there and not in the generated one, so an extension
        ///     method is no answer.
        /// </remarks>
        internal static bool CanBeCalledByName(Compilation compilation, ITypeSymbol t, string call, ITypeSymbol result)
        {
            // The numbers and DateTime have both methods in the open. They are what most texts are made of, and need no question.
            return t is { IsValueType: true, SpecialType: not SpecialType.None } ||
                   (compilation.GetSemanticModel(compilation.SyntaxTrees.First()).GetSpeculativeSymbolInfo(0, SyntaxFactory.ParseExpression(call), SpeculativeBindingOption.BindAsExpression).Symbol is IMethodSymbol method &&
                    TypeFacts.ViewAs(t, method.ContainingType) is not null &&
                    MapperExtractor.HasImplicitConversion(compilation, method.ReturnType, result) &&
                    !MapperExtractor.IsObsolete(method));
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
