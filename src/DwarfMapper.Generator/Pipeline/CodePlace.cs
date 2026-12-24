// SPDX-License-Identifier: GPL-2.0-only

using DwarfMapper.Generator.Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DwarfMapper.Generator.Pipeline
{
    /// <summary>
    ///     Where generated code will stand, which decides what C# finds for a call in it: a mapper sees what is hidden in the types
    ///     around it, and a class beside them does not.
    /// </summary>
    /// <param name="File">A file of the user's.</param>
    /// <param name="Position">The place in it that sees the same.</param>
    internal readonly record struct CodePlace(SemanticModel File, int Position)
    {
        /// <summary>In <paramref name="mapper" />, of which the generated file holds another part.</summary>
        public static CodePlace In(SemanticModel file, ClassDeclarationSyntax mapper)
        {
            // The name of a class sees what is in it, and stands in one without a body too.
            return new CodePlace(file, mapper.Identifier.SpanStart);
        }

        /// <summary>In a class of its own, which sees what the whole assembly sees.</summary>
        public static CodePlace Beside(SemanticModel file)
        {
            // Not the start, where a file may begin with a class.
            return new CodePlace(file, file.SyntaxTree.Length);
        }

        /// <summary>
        ///     Whether the code can call <paramref name="method" />. Asked of the assembly, no constructor of a type that is hidden in
        ///     the one around the mapper could be called.
        /// </summary>
        public bool Reaches(IMethodSymbol method)
        {
            return File.IsAccessible(Position, method);
        }

        /// <summary>
        ///     Whether C# finds a method of <paramref name="t" /> for <paramref name="call" /> that gives a <paramref name="result" />.
        ///     It finds none where the type implements an interface explicitly, and it may find another one, whose result is not the
        ///     one that is wanted. A retired method is CS0618 in a file that the consumer cannot change; called through the interface
        ///     it is not.
        /// </summary>
        /// <remarks>
        ///     What the user's file imports counts here and not in the generated one, so an extension method is no answer.
        /// </remarks>
        public bool Finds(ITypeSymbol t, string call, ITypeSymbol result)
        {
            // The numbers and DateTime have both methods in the open. They are what most texts are made of, and need no question.
            if (t is { IsValueType: true, SpecialType: not SpecialType.None })
            {
                return true;
            }

            if (File.GetSpeculativeSymbolInfo(Position, SyntaxFactory.ParseExpression(call), SpeculativeBindingOption.BindAsExpression).Symbol is not IMethodSymbol method ||
                TypeFacts.ViewAs(t, method.ContainingType) is null ||
                !MapperExtractor.HasImplicitConversion(File.Compilation, method.ReturnType, result))
            {
                return false;
            }

            // C# calls an override retired where the method it overrides is, whatever the override says of itself (CS0809).
            while (method.OverriddenMethod is { } overridden)
                method = overridden;
            return !MapperExtractor.IsObsolete(method);
        }
    }
}
