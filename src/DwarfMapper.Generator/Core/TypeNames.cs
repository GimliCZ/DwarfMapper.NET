// SPDX-License-Identifier: GPL-2.0-only

using System;
using Microsoft.CodeAnalysis;

namespace DwarfMapper.Generator.Core
{
    /// <summary>
    ///     The ways the generator spells a type. They differ in nullable reference annotations only, and every
    ///     site has to choose one, because a generated file is <c>#nullable enable</c>: the wrong choice is a warning in a
    ///     file the consumer can neither edit nor suppress, or one helper shared by two types that need two.
    /// </summary>
    /// <remarks>
    ///     A type with nothing annotated in it is spelled the same way by the first three, so the wrong one works in every
    ///     mapper until a consumer writes a <c>Box&lt;string?&gt;</c>. That is why no other file in the generator names
    ///     <see cref="SymbolDisplayFormat.FullyQualifiedFormat" /> (TypeSpellingScanTests): a new site asks for a spelling
    ///     by what it is for.
    /// </remarks>
    internal static class TypeNames
    {
        private static readonly SymbolDisplayFormat WithAnnotations =
            SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(
                SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

        private static readonly SymbolDisplayFormat TypeArgumentOfAnAttribute = new(
            typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
            genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
            miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes |
                                  SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers |
                                  SymbolDisplayMiscellaneousOptions.ExpandValueTuple);

        private static readonly SymbolDisplayFormat TypeArgumentOfAnAttributeInFull =
            SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.ExpandValueTuple);

        // The longer spellings of a pair, for two types that read the same in the shortest one.
        private static readonly SymbolDisplayFormat MessageWithTheTypesAround = new(
            typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
            genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
            miscellaneousOptions: SymbolDisplayFormat.MinimallyQualifiedFormat.MiscellaneousOptions);

        private static readonly SymbolDisplayFormat TypeArgumentWithItsNamespace =
            TypeArgumentOfAnAttributeInFull.WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted);

        /// <summary>
        ///     The type itself, with no annotation at all: the operand of <c>typeof</c>, the key a pair is registered and
        ///     looked up by, and text in a message. <c>Box&lt;string?&gt;</c> and <c>Box&lt;string&gt;</c> are one type to
        ///     the runtime, and this is its name.
        /// </summary>
        internal static string Identity(ITypeSymbol type)
        {
            return type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        }

        /// <summary>
        ///     The type as generated code names it: what is annotated INSIDE it is kept (<c>Box&lt;string?&gt;</c>), its
        ///     own <c>?</c> is not, because the places that take this spelling refuse one - <c>new Box&lt;string?&gt;?()</c>
        ///     is CS8628 - or add their own. It is also what a helper's name is hashed from: two spellings are two bodies.
        /// </summary>
        internal static string Emitted(ITypeSymbol type)
        {
            return type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(WithAnnotations);
        }

        /// <summary>
        ///     <see cref="Emitted(ITypeSymbol)" /> for the emitters, which are handed a model's strings and no symbol: the
        ///     <paramref name="declared" /> spelling without the type's own annotation. The <paramref name="identity" /> tells
        ///     whether it has one - a plain spelling ends in <c>?</c> only for a <c>Nullable&lt;T&gt;</c>, whose <c>?</c>
        ///     belongs to the type.
        /// </summary>
        internal static string Emitted(string declared, string identity)
        {
            return declared.EndsWith("?", StringComparison.Ordinal) && !identity.EndsWith("?", StringComparison.Ordinal)
                ? declared.Substring(0, declared.Length - 1)
                : declared;
        }

        /// <summary>
        ///     The type exactly as it is declared, its own <c>?</c> included: a signature that has to match the consumer's
        ///     partial method, a type argument that is an element (<c>List&lt;Box&lt;string?&gt;?&gt;</c>), and a cast to a
        ///     destination that admits null.
        /// </summary>
        internal static string Declared(ITypeSymbol type)
        {
            return type.ToDisplayString(WithAnnotations);
        }

        /// <summary>
        ///     The type of a helper's parameter that takes null whether or not the member it is called with admits one:
        ///     <see cref="Emitted(ITypeSymbol)" /> with a <c>?</c> of its own, so one helper serves <c>List&lt;string?&gt;</c> and
        ///     <c>List&lt;string?&gt;?</c>. For a reference type only - on a value type the <c>?</c> is another type.
        /// </summary>
        internal static string AdmittingNull(ITypeSymbol type)
        {
            return Emitted(type) + "?";
        }

        /// <summary>
        ///     The type as a message names it: the way its reader wrote it, without its namespaces and without a <c>?</c> of its
        ///     own - a <c>Team</c> that may be null is a <c>Team</c> to the map a message is about.
        /// </summary>
        internal static string InAMessage(ITypeSymbol type)
        {
            return type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        }

        /// <summary>
        ///     The type as a message tells its reader to write it into an attribute: <c>[MapIgnore&lt;Box&lt;string&gt;&gt;("Note")]</c>.
        ///     A type argument there may contain no <c>string?</c> and no named tuple (CS8970), and a pair is matched without them.
        /// </summary>
        internal static string InAnAttribute(ITypeSymbol type)
        {
            return type.ToDisplayString(TypeArgumentOfAnAttribute);
        }

        /// <summary>The same as a code fix writes it, for any file: <c>global::Demo.Box&lt;string&gt;</c>.</summary>
        internal static string InAnAttributeInFull(ITypeSymbol type)
        {
            return type.ToDisplayString(TypeArgumentOfAnAttributeInFull);
        }

        /// <summary>
        ///     The types of a pair as a message names them, <see cref="InAMessage" />. Where the two would read the same, <c>Person</c> and
        ///     <c>Person</c>, they come with the types they are in, or with their namespaces: as far as it takes to tell them apart.
        /// </summary>
        internal static (string Source, string Target) PairInAMessage(ITypeSymbol source, ITypeSymbol target)
        {
            return ToldApart(source, target, InAMessage, Unannotated(MessageWithTheTypesAround), Unannotated(SymbolDisplayFormat.CSharpErrorMessageFormat));

            static Func<ITypeSymbol, string> Unannotated(SymbolDisplayFormat format) => type => type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(format);
        }

        /// <summary>The types of a pair as a message tells its reader to write them, <see cref="InAnAttribute" />, told apart in the same way.</summary>
        internal static (string Source, string Target) PairInAnAttribute(ITypeSymbol source, ITypeSymbol target)
        {
            return ToldApart(source, target, InAnAttribute, type => type.ToDisplayString(TypeArgumentWithItsNamespace));
        }

        /// <summary>The first of the <paramref name="spellings" /> in which the two differ. Where they do in none, as one type does not, the first.</summary>
        private static (string Source, string Target) ToldApart(ITypeSymbol source, ITypeSymbol target, params Func<ITypeSymbol, string>[] spellings)
        {
            var spelled = Array.Find(spellings, spelling => spelling(source) != spelling(target)) ?? spellings[0];
            return (spelled(source), spelled(target));
        }

        /// <summary>A type that a message calls <paramref name="name" />, with the article before it: <c>a 'Town'</c>, <c>an 'Address'</c>.</summary>
        internal static string One(string name)
        {
            return $"{(name.IndexOfAny(['A', 'E', 'I', 'O', 'a', 'e', 'i', 'o']) == 0 ? "an" : "a")} '{name}'";
        }
    }
}
