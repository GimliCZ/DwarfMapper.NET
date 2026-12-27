// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using DwarfMapper.Generator.Core;
using DwarfMapper.Generator.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DwarfMapper.Generator.Pipeline
{
    /// <summary>
    ///     Collects the cross-assembly maps this compilation CONSUMES through the ambient <c>IDwarfMapper</c>
    ///     facade — auto-detected from <c>Map&lt;TDest&gt;(src)</c> / <c>Map&lt;TSrc,TDest&gt;(src)</c> call sites and
    ///     declared via <c>[UsesMap]</c> — emitted as <c>[assembly: DwarfRequiresMap(...)]</c> so the validation
    ///     root can verify every consumed pair is provided by some referenced assembly (DWARF061).
    /// </summary>
    internal static class AmbientRequiresCollector
    {
        private const string FacadeInterface = "DwarfMapper.IDwarfMapper";
        private const string Registry = "DwarfMapper.DwarfMapperRegistry";

        /// <summary>A pair that this compilation asks the registry for.</summary>
        /// <param name="Source">The source type, as generated code spells it.</param>
        /// <param name="Destination">The destination type, in the same way.</param>
        /// <param name="Refused">DWARF125 where no mapper registers such a pair: it is for no root to look for.</param>
        internal readonly record struct AmbientUse(string Source, string Destination, DiagnosticInfo? Refused);

        /// <summary>Cheap syntactic gate: a call of something named <c>Register</c>, <c>RegisterMany</c> or <c>RegisterUpdate</c>.</summary>
        public static bool IsRegistration(SyntaxNode node, CancellationToken _)
        {
            return node is InvocationExpressionSyntax inv && inv.Expression switch
            {
                MemberAccessExpressionSyntax access => access.Name.Identifier.Text,
                IdentifierNameSyntax name => name.Identifier.Text,
                _ => ""
            } is "Register" or "RegisterMany" or "RegisterUpdate";
        }

        /// <summary>
        ///     Whether the call registers a map by hand. Such a map is for any types, and for which is known when it runs, so what this
        ///     compilation asks for can be there (DWARF125). What the generator registers itself is not among the calls that it sees.
        /// </summary>
        public static bool RegistersByHand(GeneratorSyntaxContext ctx, CancellationToken ct)
        {
            return ctx.SemanticModel.GetSymbolInfo(ctx.Node, ct).Symbol is { } called && $"{called.ContainingType}" == Registry;
        }

        /// <summary>Cheap syntactic gate: any <c>receiver.Map&lt;...&gt;(...)</c> or bare <c>Map&lt;...&gt;(...)</c> invocation.</summary>
        public static bool IsFacadeMapCall(SyntaxNode node, CancellationToken _)
        {
            // The bare `Map<S, D>(x)` form is `using static DwarfMapper.Dwarf;` (round 31 T26): Dwarf.Map is static, so
            // it can be called without a receiver, and it consumes the same ambient pair as the facade does.
            return node is InvocationExpressionSyntax inv && inv.Expression switch
            {
                MemberAccessExpressionSyntax { Name: GenericNameSyntax g } => g.Identifier.Text == "Map",
                GenericNameSyntax g => g.Identifier.Text == "Map",
                _ => false
            };
        }

        /// <summary>
        ///     Resolves an <c>IDwarfMapper.Map</c> call site to the pair it asks for, or <c>null</c> when it
        ///     is not a facade call or the source type is not a concrete named type (object / type-parameter / no
        ///     argument — left to an explicit <c>[UsesMap]</c>).
        /// </summary>
        public static AmbientUse? ExtractFacadeRequire(
            GeneratorSyntaxContext ctx,
            CancellationToken ct)
        {
            var inv = (InvocationExpressionSyntax)ctx.Node;
            if (ctx.SemanticModel.GetSymbolInfo(inv, ct).Symbol is not IMethodSymbol method)
            {
                return null;
            }

            if (!IsFacadeMap(method.Name, method.ContainingType))
            {
                return null;
            }

            ITypeSymbol? source = null;
            ITypeSymbol? destination = null;

            if (method.TypeArguments.Length == 1)
            {
                // Map<TDest>(object source): TDest explicit; source = static type of the argument expression.
                destination = method.TypeArguments[0];
                var args = inv.ArgumentList.Arguments;
                if (args.Count >= 1)
                {
                    source = ctx.SemanticModel.GetTypeInfo(args[0].Expression, ct).Type;
                }
            }
            else if (method.TypeArguments.Length == 2)
            {
                source = method.TypeArguments[0];
                destination = method.TypeArguments[1];
            }

            // The registry goes by the object's own type, which is never an interface: of a call by one that is not public nothing is known.
            if (source is INamedTypeSymbol { TypeKind: TypeKind.Interface } by && !MapperExtractor.IsEffectivelyPublic(by) &&
                by.TypeArguments.All(MapperExtractor.IsEffectivelyPublic) && destination is not null && MapperExtractor.IsEffectivelyPublic(destination))
            {
                return null;
            }

            return ToUse(source, destination, LocationInfo.From((inv.Expression is MemberAccessExpressionSyntax access ? access.Name : inv.Expression).GetLocation()));
        }

        /// <summary>
        ///     Whether a method named <paramref name="name" /> declared on <paramref name="containingType" /> is
        ///     <c>IDwarfMapper.Map</c> or its statically-bound twin <c>Dwarf.Map</c>.
        /// </summary>
        /// <remarks>
        ///     Takes the name and the containing type rather than the method, so both "not the facade" answers can be
        ///     asked directly. Through a compilation neither is reachable at <see cref="ExtractFacadeRequire" />:
        ///     <see cref="IsFacadeMapCall" /> admits only invocations named <c>Map</c>, and a method bound from an
        ///     invocation always has a containing type.
        /// </remarks>
        internal static bool IsFacadeMap(string name, INamedTypeSymbol? containingType)
        {
            // Dwarf.Map (round 31 T26) consumes the same ambient pair as the facade, whether or not the call is
            // bound at compile time, so a missing provider is still DWARF061 at the validation root.
            return name == "Map" && containingType?.ToDisplayString() is FacadeInterface or DwarfCallSites.DwarfClass;
        }

        /// <summary>Reads assembly-level <c>[UsesMap]</c> (generic and non-generic) from the compilation.</summary>
        public static IReadOnlyList<AmbientUse> ReadAssemblyUsesMap(
            Compilation compilation,
            CancellationToken _)
        {
            return ReadUsesMap(compilation.Assembly.GetAttributes());
        }

        /// <summary>Reads a <c>[UsesMap]</c> applied to a class (via ForAttributeWithMetadataName).</summary>
        public static IReadOnlyList<AmbientUse> ReadClassUsesMap(
            GeneratorAttributeSyntaxContext ctx,
            CancellationToken _)
        {
            return ReadUsesMap(ctx.Attributes);
        }

        private static List<AmbientUse> ReadUsesMap(ImmutableArray<AttributeData> attributes)
        {
            var result = new List<AmbientUse>();
            foreach (var attr in attributes)
                if (ReadUsesMapAttribute(attr.AttributeClass, attr.ConstructorArguments, LocationInfo.FromReference(attr.ApplicationSyntaxReference)) is { } use)
                {
                    result.Add(use);
                }

            return result;
        }

        /// <summary>
        ///     The pair a <c>[UsesMap]</c> application declares, read from its attribute class and constructor arguments,
        ///     or <c>null</c> for any other attribute.
        /// </summary>
        /// <remarks>
        ///     Takes the class and the arguments rather than the <see cref="AttributeData" />: the class is declared
        ///     nullable, and every attribute a compilation hands the generator carries one, so the "no class" answer is
        ///     reached only through this method's own test.
        /// </remarks>
        internal static AmbientUse? ReadUsesMapAttribute(
            INamedTypeSymbol? cls,
            ImmutableArray<TypedConstant> constructorArguments,
            LocationInfo? location)
        {
            if (cls is null)
            {
                return null;
            }

            // Generic: UsesMapAttribute<TSource, TDestination> — types are the attribute's type arguments.
            if (cls.IsGenericType &&
                cls.OriginalDefinition.ToDisplayString() ==
                "DwarfMapper.UsesMapAttribute<TSource, TDestination>")
            {
                return ToUse(cls.TypeArguments.ElementAtOrDefault(0), cls.TypeArguments.ElementAtOrDefault(1), location);
            }

            // Non-generic: UsesMapAttribute(Type source, Type destination).
            if (cls.ToDisplayString() == KnownNames.UsesMapFqn && constructorArguments.Length == 2)
            {
                return ToUse(constructorArguments[0].Value as ITypeSymbol,
                    constructorArguments[1].Value as ITypeSymbol,
                    location);
            }

            return null;
        }

        /// <summary>The pair that is asked for, with the reason where no mapper registers it, or <see langword="null" /> where the types are not told.</summary>
        private static AmbientUse? ToUse(ITypeSymbol? source, ITypeSymbol? destination, LocationInfo? location)
        {
            if (source is null || destination is null)
            {
                return null;
            }

            source = ServedAs(source, destination);

            // Of a type that is not told, a type parameter or `object`, nothing is known. One that is not public is told, whatever the other is.
            var hidden = MapperExtractor.DeclaredNotPublicIn(source).Concat(MapperExtractor.DeclaredNotPublicIn(destination)).ToList();
            if (hidden.Count > 0)
            {
                return new AmbientUse(TypeNames.Identity(source), TypeNames.Identity(destination), new DiagnosticInfo(DiagnosticDescriptors.NoMapIsRegistered,
                    location,
                    WhyNoneIsRegistered(source, destination, hidden)));
            }

            return ToPair(source, destination) is { } pair ? new AmbientUse(pair.Source, pair.Destination, null) : null;
        }

        /// <summary>
        ///     The type whose map serves an object of <paramref name="source" />: for a collection of the project's own that becomes one of .NET's,
        ///     the first of its base types and interfaces that is public, which it is itself if it is, and through which all that it holds is
        ///     there. The type itself otherwise.
        /// </summary>
        private static ITypeSymbol ServedAs(ITypeSymbol source, ITypeSymbol destination)
        {
            return !AmbientValidator.IsCollectionOfDotNet(destination)
                ? source
                : MemberFacts.TypeAndBasesBelowObject(source).Concat(source.AllInterfaces)
                    .FirstOrDefault(type => MapperExtractor.IsEffectivelyPublic(type) && CollectionConverter.TryGetEnumerableElement(type, out _, out _)) ?? source;
        }

        internal static (string Source, string Destination)? ToPair(ITypeSymbol? source, ITypeSymbol? destination)
        {
            if (source is null || destination is null)
            {
                return null;
            }

            if (source.TypeKind is TypeKind.TypeParameter or TypeKind.Pointer or TypeKind.FunctionPointer or TypeKind.Dynamic ||
                destination.TypeKind is TypeKind.TypeParameter or TypeKind.Pointer or TypeKind.FunctionPointer or TypeKind.Dynamic)
            {
                return null;
            }

            if (source.SpecialType == SpecialType.System_Object)
            {
                return null;
            }

            // Named types and arrays (of public elements) are valid ambient keys — matching the breadth the
            // registration side covers; reject only unnameable/ref-struct-ish shapes above.
            // Only effectively-public pairs are ambient (cross-assembly) — and only such types can appear in the
            // generated [assembly: DwarfRequiresMap(typeof(...))] without an accessibility error. Internal/nested
            // consumption is in-assembly; use the concrete mapper there (DWARF125).
            // The ONE statement of the rule, shared with facade and ambient-registration gating: a second copy lived here
            // and had already drifted from the registration side's walk once it was rewritten.
            if (!MapperExtractor.IsEffectivelyPublic(source) || !MapperExtractor.IsEffectivelyPublic(destination))
            {
                return null;
            }

            return (TypeNames.Identity(source), TypeNames.Identity(destination));
        }

        private static string WhyNoneIsRegistered(ITypeSymbol source, ITypeSymbol destination, List<ITypeSymbol> hidden)
        {
            var (from, to) = TypeNames.PairInAMessage(source, destination);
            var named = hidden.Select(type => "'" + TypeNames.InAMessage(type) + "'").Distinct(StringComparer.Ordinal).ToList();
            var (are, them) = named.Count == 1 ? ("is", "it") : ("are", "them");
            // At run time the map of a base type or an interface takes the object, so that one can be meant.
            var taker = MapperExtractor.IsEffectivelyPublic(destination) && source is INamedTypeSymbol { IsReferenceType: true, DeclaredAccessibility: not Accessibility.Public }
                ? MemberFacts.TypeAndBasesBelowObject(source).Skip(1).Concat(source.AllInterfaces).FirstOrDefault(MapperExtractor.IsEffectivelyPublic)
                : null;
            return $"this asks for a registered map of '{from}' to '{to}', and no mapper registers one: only maps between public types are registered, and {string.Join(" and ", named)} {are} not public. " +
                   (hidden.Exists(type => type.IsAnonymousType) ? "Map from a type of your own that is."
                       : taker is null ? $"Call the mapper itself, or make {them} public."
                       : $"Call the mapper itself, make {them} public, or, where one of '{TypeNames.InAMessage(taker)}' is registered, ask for that: it is one as well.");
        }
    }
}
