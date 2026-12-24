// SPDX-License-Identifier: GPL-2.0-only

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using DwarfMapper.Generator.Core;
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
        ///     Resolves an <c>IDwarfMapper.Map</c> call site to the map it calls for, or <c>null</c> when it
        ///     is not a facade call or the source type is not a concrete named type (object / type-parameter / no
        ///     argument — left to an explicit <c>[UsesMap]</c>).
        /// </summary>
        public static RequiredMap? ExtractFacadeRequire(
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

            return CalledFor(source, destination, ctx.SemanticModel.Compilation);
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
        public static IReadOnlyList<RequiredMap> ReadAssemblyUsesMap(
            Compilation compilation,
            CancellationToken _)
        {
            var result = new List<RequiredMap>();
            foreach (var attr in compilation.Assembly.GetAttributes())
            {
                var pair = ReadUsesMapAttribute(attr.AttributeClass, attr.ConstructorArguments, compilation);
                if (pair is not null)
                {
                    result.Add(pair);
                }
            }

            return result;
        }

        /// <summary>Reads a <c>[UsesMap]</c> applied to a class (via ForAttributeWithMetadataName).</summary>
        public static IReadOnlyList<RequiredMap> ReadClassUsesMap(
            GeneratorAttributeSyntaxContext ctx,
            CancellationToken _)
        {
            var result = new List<RequiredMap>();
            foreach (var attr in ctx.Attributes)
            {
                var pair = ReadUsesMapAttribute(attr.AttributeClass, attr.ConstructorArguments, ctx.SemanticModel.Compilation);
                if (pair is not null)
                {
                    result.Add(pair);
                }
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
        internal static RequiredMap? ReadUsesMapAttribute(
            INamedTypeSymbol? cls,
            ImmutableArray<TypedConstant> constructorArguments,
            Compilation compilation)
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
                return CalledFor(cls.TypeArguments.ElementAtOrDefault(0), cls.TypeArguments.ElementAtOrDefault(1), compilation);
            }

            // Non-generic: UsesMapAttribute(Type source, Type destination).
            if (cls.ToDisplayString() == KnownNames.UsesMapFqn && constructorArguments.Length == 2)
            {
                return CalledFor(constructorArguments[0].Value as ITypeSymbol,
                    constructorArguments[1].Value as ITypeSymbol,
                    compilation);
            }

            return null;
        }

        /// <summary>The map that <paramref name="source" /> and <paramref name="destination" /> call for, or <c>null</c> where they name no ambient pair.</summary>
        private static RequiredMap? CalledFor(ITypeSymbol? source, ITypeSymbol? destination, Compilation compilation)
        {
            if (!IsAmbientPair(source, destination))
            {
                return null;
            }

            // Only the validation root looks the map up; every other assembly states the pair in its manifest and is done.
            return AmbientValidator.GetRootConfig(compilation).IsRoot
                ? RequiredMap.WithItsLookup(source, destination)
                : new RequiredMap(TypeNames.Identity(source), TypeNames.Identity(destination));
        }

        /// <summary>Whether the two types can be a key of the ambient registry, which any assembly may name.</summary>
        internal static bool IsAmbientPair([NotNullWhen(true)] ITypeSymbol? source, [NotNullWhen(true)] ITypeSymbol? destination)
        {
            if (source is null || destination is null)
            {
                return false;
            }

            if (source.TypeKind is TypeKind.TypeParameter or TypeKind.Pointer or TypeKind.FunctionPointer or TypeKind.Dynamic ||
                destination.TypeKind is TypeKind.TypeParameter or TypeKind.Pointer or TypeKind.FunctionPointer or TypeKind.Dynamic)
            {
                return false;
            }

            if (source.SpecialType == SpecialType.System_Object)
            {
                return false;
            }

            // Named types and arrays (of public elements) are valid ambient keys — matching the breadth the
            // registration side covers; reject only unnameable/ref-struct-ish shapes above.
            // Only effectively-public pairs are ambient (cross-assembly) — and only such types can appear in the
            // generated [assembly: DwarfRequiresMap(typeof(...))] without an accessibility error. Internal/nested
            // consumption is in-assembly; use the concrete mapper there.
            // The ONE statement of the rule, shared with facade and ambient-registration gating: a second copy lived here
            // and had already drifted from the registration side's walk once it was rewritten.
            return MapperExtractor.IsEffectivelyPublic(source) && MapperExtractor.IsEffectivelyPublic(destination);
        }
    }
}
