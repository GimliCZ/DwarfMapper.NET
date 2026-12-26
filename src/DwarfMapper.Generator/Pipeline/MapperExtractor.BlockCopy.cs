// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;
using DwarfMapper.Generator.Core;
using DwarfMapper.Generator.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DwarfMapper.Generator.Pipeline
{
    internal static partial class MapperExtractor
    {
        /// <summary>
        ///     The array and list-shape gates' condition for the automatic block copy of a struct pair: the layout
        ///     proof, and - when the resolver would map each element with a synthesized object map - that map's
        ///     agreement with the copy (<see cref="NestedMappingRegistry.ElementMapIsAFieldCopy" />). The span map
        ///     asks the second half directly: it resolves the element first, so it already knows the map exists.
        /// </summary>
        /// <remarks>
        ///     Under <c>[AutoNest(false)]</c> the resolver builds no element map, and the block copy stays the one way
        ///     the pair maps (round 29): there is nothing for it to disagree with. That is why this asks
        ///     <see cref="IsAutoNestedObjectPair" /> and not <see cref="AutoNestWouldClaim" />: a struct nothing of which can
        ///     be set has no element map either, but there the resolver refuses the pair, and a copy of its private fields
        ///     would go past the refusal. With <c>AutoMatchMembers = false</c> there is something for it to disagree with: a copy
        ///     gives each member the one of the same name, and that has to have been said.
        /// </remarks>
        private static bool BlockCopyStandsIn(ConversionRequest req, ITypeSymbol srcElem, ITypeSymbol tgtElem)
        {
            return BlittableProof.CanReinterpret(srcElem, tgtElem) &&
                   ((!req.NestedRegistry.IsExplicitOnly && !IsAutoNestedObjectPair(req with { SrcType = srcElem, TgtType = tgtElem })) ||
                    req.NestedRegistry.ElementMapIsAFieldCopy(srcElem, tgtElem));
        }

        /// <summary>
        ///     True when the helper this mapper synthesizes for <paramref name="src" /> → <paramref name="tgt" /> - the
        ///     element map a collection of the pair loops over - writes every destination field from the same-named
        ///     source field and does nothing else, so a block copy gives each element exactly what that map gives it.
        ///     Asked only of a pair the layout proof accepted, and only once the pair's own customization and any
        ///     conversion the user declared for it have been asked. Round 37, P-01.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         The proof establishes that the bytes line up by field name. That was taken to settle the question,
        ///         and it does not: the element map works on MEMBERS. It skips an <c>[Obsolete]</c> member under
        ///         <c>IgnoreObsoleteMembers</c>, writes a property through its accessors (which may reach a field of
        ///         another name, or clamp through the C# 14 <c>field</c> keyword), runs the constructor it selects,
        ///         cannot reach a private field, refuses a member it cannot write or match, and maps a nested pair
        ///         with whatever the user declared for it. The copy did none of that, and said nothing. So this asks
        ///         the element map's own questions through the functions the element map asks them with:
        ///         <see cref="MemberFacts" /> for what it reads and writes, <see cref="ObsoleteMemberNames" /> for what
        ///         it skips, <see cref="ConstructorSelector" /> for how it constructs.
        ///     </para>
        ///     <para>
        ///         Its inputs are the ones <c>DrainNestedMappingQueue</c> builds the helper from. A helper for a pair
        ///         the class DECLARES also takes the class-level <c>[MapIgnore]</c>s and inherited <c>[ReverseMap]</c>
        ///         renames (round 35 T2); anything written on the declared method itself already makes the pair
        ///         customized.
        ///     </para>
        /// </remarks>
        private static bool ElementMapIsAFieldCopy(
            MapperDeclarations decls,
            MapperPolicy policy,
            Compilation compilation,
            NestedMappingRegistry registry,
            ITypeSymbol src,
            ITypeSymbol tgt)
        {
            // The layout proof accepts nothing but two named structs.
            var s = (INamedTypeSymbol)src;
            var t = (INamedTypeSymbol)tgt;
            var sourceFields = BlittableProof.InstanceFields(s);
            var targetFields = BlittableProof.InstanceFields(t);

            // An [InlineArray] is the one shape whose element map would itself be in the wrong: it would map the single
            // declared field, element 0, and drop the rest, so the resolver refuses it (DWARF121, round 37 P-03). The block
            // copy is the element-wise copy that map cannot be, so it is kept, provided the elements agree. The proof has
            // made the lengths equal.
            if (BlittableProof.InlineArrayLength(t) > 0)
            {
                return FieldTypesAgree(decls, policy, compilation, registry, sourceFields[0].Type, targetFields[0].Type);
            }

            var ignored = new HashSet<string>(IgnoreNameComparer);
            if (policy.IgnoreObsolete)
            {
                ignored.UnionWith(ObsoleteMemberNames(t, compilation, policy.AllowNonPublic));
            }

            var declared = DeclaredPartialFor(decls, s, t);
            if (ClassIgnoresSpeakOf(decls, s, t))
            {
                ignored.UnionWith(decls.ClassIgnores);
            }

            if (declared is not null && InheritedBy(decls, declared, s, t).Count > 0)
            {
                return false;
            }

            // The implicit constructor zero-fills and runs nothing. Any other parameterless one runs a body; one with
            // parameters is code too, save a positional record's own, which only stores each argument. A pair with no
            // usable constructor is refused by the element map.
            var constructor = ConstructorSelector.Select(compilation,
                t,
                new List<DiagnosticInfo>(),
                null,
                out var objectInitializerOnly,
                policy.AllowNonPublic,
                s);
            if (constructor is null ||
                (objectInitializerOnly ? !constructor.IsImplicitlyDeclared : !IsPositionalRecordConstructor(constructor, t)))
            {
                return false;
            }

            var readable = MemberFacts.Readable(s, compilation, policy.AllowNonPublic).Select(m => m.Symbol).ToList();
            var writable = MemberFacts.Writable(t, compilation, policy.AllowNonPublic).Select(m => m.Symbol).ToList();

            // Matched without regard to case - under the option, and always for constructor parameters - two source
            // names that differ only in case are one ambiguous name, which the element map refuses (DWARF010). The
            // destination needs no check of its own: each of its written members is matched to a readable source
            // member of its own name below.
            if ((policy.CaseInsensitive || !objectInitializerOnly) && NamesCollide(readable))
            {
                return false;
            }

            var written = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            for (var i = 0; i < targetFields.Count; i++)
            {
                // The member the element map writes this field through and the one it reads the value from; the
                // proof made the two fields' names equal. Skipped, unwritable or unreadable, the field is left at its
                // default or the pair is refused, as it is where a name is not enough and nothing else maps the member.
                if (WritingMember(targetFields[i]) is not { } member ||
                    ReadingMember(sourceFields[i]) is not { } read ||
                    ignored.Contains(member.Name) ||
                    (policy.ExplicitOnly && !decls.PairProps.Exists(p => IsPairPropMatch(p, s, t) && IsDoneAnyway(p, [(member.Name, read.Name)]))) ||
                    !writable.Contains(member, SymbolEqualityComparer.Default) ||
                    !readable.Contains(read, SymbolEqualityComparer.Default) ||
                    !FieldTypesAgree(decls, policy, compilation, registry, sourceFields[i].Type, targetFields[i].Type))
                {
                    return false;
                }

                written.Add(member);
            }

            // A member the element map writes that holds no field - a property whose setter has a body - is code the
            // copy never runs. One the map skips is no concern.
            return writable.All(m => written.Contains(m) || ignored.Contains(m.Name));
        }

        /// <summary>
        ///     The structs of which a <paramref name="target" /> holds a copy once the memory of a <paramref name="source" /> has been copied
        ///     into it: the pair itself, and each pair that stands inside, an optional one too.
        /// </summary>
        /// <remarks>
        ///     Asked only of a pair that the layout proof accepts, which walks the same fields: so there is an end, and the two have as many.
        ///     An inline array is no object of its own, and its one field stands for its elements.
        /// </remarks>
        /// <returns>
        ///     Each pair with the members of the target, by the places of their fields, and what of the source each of them is given. After
        ///     them comes every property that has a setter, with <see langword="null" />: which field it goes by is not told where none
        ///     stands for it.
        /// </returns>
        private static IEnumerable<(ITypeSymbol Source, ITypeSymbol Target, IReadOnlyList<(string Member, string? Source)> Given)> CopiedStructs(ITypeSymbol source, ITypeSymbol target)
        {
            // One type is copied as it is wherever it stands, and a number has no members.
            if (SymbolEqualityComparer.Default.Equals(source, target) || UnwrapNullable(source) is not INamedTypeSymbol { TypeKind: TypeKind.Struct, SpecialType: SpecialType.None } from)
            {
                yield break;
            }

            var to = (INamedTypeSymbol)UnwrapNullable(target);
            var read = BlittableProof.InstanceFields(from);
            var written = BlittableProof.InstanceFields(to);
            if (BlittableProof.InlineArrayLength(to) == 0)
            {
                // A list and no dictionary: while a type is being written it can have two members of one name.
                var setters = to.GetMembers().OfType<IPropertySymbol>().Where(property => property.SetMethod is not null);
                yield return (from, to, written.Select((field, place) => (NameOf(field), (string?)NameOf(read[place]))).Concat(setters.Select(property => (property.Name, (string?)null))).ToList());
            }

            for (var place = 0; place < written.Count; place++)
                foreach (var inside in CopiedStructs(read[place].Type, written[place].Type))
                    yield return inside;

            static string NameOf(IFieldSymbol field) => (field.AssociatedSymbol ?? field).Name;
        }

        /// <summary>
        ///     True when the element map gives a destination field of <paramref name="tgt" /> the value of the source
        ///     field of <paramref name="src" /> byte for byte. The proof has made the two the same type, two structs it
        ///     also proved, or two optional ones over such structs. The span map asks it of a whole element pair of two
        ///     inline arrays, which the resolver would refuse (round 37 P-03).
        /// </summary>
        private static bool FieldTypesAgree(
            MapperDeclarations decls,
            MapperPolicy policy,
            Compilation compilation,
            NestedMappingRegistry registry,
            ITypeSymbol src,
            ITypeSymbol tgt)
        {
            // One type is assigned as it is.
            if (SymbolEqualityComparer.Default.Equals(src, tgt))
            {
                return true;
            }

            // Two structs - lifted over the null when optional - are mapped by what the resolver picks for them as a
            // member of the helper, which always auto-nests: a conversion the user declared, or a map of their own,
            // whose directives and agreement are the gate's questions one level down. The request carries what those
            // questions read; the position and the interface flag are overwritten by the first of them.
            var s = UnwrapNullable(src);
            var t = UnwrapNullable(tgt);
            var settings = PolicySettings(policy, decls, compilation, true);
            var member = new ConversionRequest(compilation,
                s,
                t,
                null,
                decls.AllMethods,
                decls.MapperMethods,
                settings.EnumPolicy,
                settings.NullStrategy,
                null,
                t.Name,
                settings.Options.AutoNest,
                registry,
                settings.Options.NullAsNull,
                settings.Options.IsPreserve,
                false,
                settings.Options.IsSetNull,
                settings.Options.ImplicitConversions,
                settings.ReservedConverters);

            return !ElementPairResolvesToUserConversion(member, s, t) &&
                   !registry.PairIsCustomized(s, t) &&
                   registry.ElementMapIsAFieldCopy(s, t);
        }

        /// <summary>The type argument of <c>Nullable&lt;T&gt;</c>, or <paramref name="type" /> itself when it is not one.</summary>
        private static ITypeSymbol UnwrapNullable(ITypeSymbol type)
        {
            return type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
                ? nullable.TypeArguments[0]
                : type;
        }

        /// <summary>
        ///     True when <paramref name="constructor" /> is a record struct's primary constructor and the record holds
        ///     nothing else: every instance field backs a positional property the compiler synthesized. Such a
        ///     constructor stores each argument in its property, as the copy does in its field, and runs no
        ///     initializer, because a record with one has a field no synthesized property backs - including a
        ///     property the record redeclares (<c>public int X { get; init; } = Clamp(X);</c>).
        /// </summary>
        private static bool IsPositionalRecordConstructor(IMethodSymbol constructor, INamedTypeSymbol record)
        {
            return constructor.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is RecordDeclarationSyntax) &&
                   BlittableProof.InstanceFields(record)
                                 .All(f => f.AssociatedSymbol is IPropertySymbol property &&
                                           property.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is ParameterSyntax));
        }

        /// <summary>
        ///     The member through which the element map writes <paramref name="field" />: the field itself, or the
        ///     property it backs when that property's setter is the compiler's. Otherwise null - the field is written,
        ///     if at all, by code of the user's.
        /// </summary>
        private static ISymbol? WritingMember(IFieldSymbol field)
        {
            return field.AssociatedSymbol switch
            {
                null => field,
                IPropertySymbol property when AccessorIsTheCompilers(property.SetMethod) => property,
                _ => null,
            };
        }

        /// <summary>The member through which the element map reads <paramref name="field" />; see <see cref="WritingMember" />.</summary>
        private static ISymbol? ReadingMember(IFieldSymbol field)
        {
            return field.AssociatedSymbol switch
            {
                null => field,
                IPropertySymbol property when AccessorIsTheCompilers(property.GetMethod) => property,
                _ => null,
            };
        }

        /// <summary>
        ///     True when <paramref name="accessor" /> exists and is the compiler's: written without a body
        ///     (<c>get;</c>, <c>set;</c>, <c>init;</c>) or synthesized for a positional record. A body - the C# 14
        ///     <c>field</c> keyword's <c>set =&gt; field = Clamp(value)</c> among them - is code the copy never runs. Only
        ///     source structs get this far (the layout proof refuses a pair of types it cannot read the source of), so
        ///     every written accessor has its syntax.
        /// </summary>
        private static bool AccessorIsTheCompilers(IMethodSymbol? accessor)
        {
            return accessor is not null &&
                   !accessor.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is AccessorDeclarationSyntax { Body: not null } or AccessorDeclarationSyntax { ExpressionBody: not null });
        }

        /// <summary>True when two of <paramref name="members" /> have names that differ only in case.</summary>
        private static bool NamesCollide(List<ISymbol> members)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return members.Exists(m => !names.Add(m.Name));
        }
    }
}
