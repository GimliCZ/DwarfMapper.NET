// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace DwarfMapper.Generator.Core
{
    /// <summary>
    ///     The single implementation of "which members can be read from / written to a type", shared by both
    ///     engines. Both <see cref="Readable" /> and <see cref="Writable" /> walk what the type inherits
    ///     (<see cref="TypeAndBasesBelowObject" />: base types, or for an interface the interfaces it inherits) and
    ///     de-duplicate by name so a shadowing override yields once, and both apply ACCESSOR-level usability rather
    ///     than merely property-level.
    ///     <para>
    ///         This lived privately inside <c>MapperExtractor</c> while <c>MapToGenerator</c> had its own shallower
    ///         copy that never walked base types — so inherited members were invisible to the registry, silently
    ///         dropping data. One implementation is what stops that class of divergence recurring.
    ///     </para>
    /// </summary>
    internal static class MemberFacts
    {
        // A property accessor / field is usable by the generated mapper when it is public, or — when the mapper
        // opted in via [DwarfMapper(AllowNonPublic = true)] — an internal/protected-internal accessor the mapper's
        // assembly can reach (same assembly or via [InternalsVisibleTo]). private/protected stay unreachable.
        private static bool AccessorUsable(IMethodSymbol? accessor, Compilation? compilation, bool allowNonPublic)
        {
            return accessor is not null &&
                   IsMemberReachable(accessor, accessor.DeclaredAccessibility, compilation, allowNonPublic);
        }

        private static bool FieldUsable(IFieldSymbol field, Compilation? compilation, bool allowNonPublic)
        {
            return IsMemberReachable(field, field.DeclaredAccessibility, compilation, allowNonPublic);
        }

        // public is always reachable; internal / protected-internal is reachable when the mapper opted in AND the
        // mapper's own assembly can see it (same assembly, or [InternalsVisibleTo]). protected / private never are.
        private static bool IsMemberReachable(
            ISymbol member,
            Accessibility accessibility,
            Compilation? compilation,
            bool allowNonPublic)
        {
            if (accessibility == Accessibility.Public)
            {
                return true;
            }

            if (!allowNonPublic)
            {
                return false;
            }

            if (accessibility is not (Accessibility.Internal or Accessibility.ProtectedOrInternal))
            {
                return false;
            }

            if (compilation is null)
            {
                return true; // no context → same-assembly is the only safe assumption
            }

            // Reachable when the member lives in the mapper's own assembly, or its assembly grants
            // [InternalsVisibleTo] to the mapper's assembly. (IsSymbolAccessibleWithin is unreliable for
            // property accessors scoped to an IAssemblySymbol, so check assembly identity / IVT directly.)
            return AssemblyGrantsAccess(member.ContainingAssembly, compilation.Assembly);
        }

        /// <summary>
        ///     True when code in <paramref name="consumer" /> can see <paramref name="owner" />'s internal members: they
        ///     are one assembly, or <paramref name="owner" /> grants <c>[InternalsVisibleTo]</c>. A member always has a
        ///     containing assembly, so the <see langword="null" /> owner is answered here, where the unit test asks it.
        /// </summary>
        internal static bool AssemblyGrantsAccess(IAssemblySymbol? owner, IAssemblySymbol consumer)
        {
            return owner is not null && (SymbolEqualityComparer.Default.Equals(owner, consumer) || owner.GivesAccessTo(consumer));
        }

        // ISSUE-044: no defaults on purpose. `(null, false)` is a real answer — "public members only, no
        // cross-assembly context" — and it must be chosen at the call site, not inherited. The wrappers in
        // MapperExtractor were fixed first and ConstructorSelector still slipped through as a DIRECT caller,
        // which is exactly what a default here permits.
        internal static IEnumerable<(ISymbol Symbol, string Name, ITypeSymbol Type)> Readable(
            ITypeSymbol type,
            Compilation? compilation,
            bool allowNonPublic)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);

            // ONE classification for both branches, so the interface path and the class path cannot answer the same
            // "is this member readable?" question differently. ISSUE-040: the interface branch used to gate only on
            // `GetMethod is not null` and skipped the accessor-usability check the class branch applied, so a C# 8+
            // non-public default interface member leaked into generated code (CS0122) — the exact engine divergence
            // this shared class was extracted to end, reintroduced within one method.
            (ISymbol Symbol, string Name, ITypeSymbol Type)? Classify(ISymbol m)
            {
                return m switch
                {
                    IPropertySymbol p when !p.IsIndexer && AccessorUsable(p.GetMethod, compilation, allowNonPublic)
                        => (p, p.Name, ReadType(p.Type, p.GetAttributes(), p.GetMethod!.GetReturnTypeAttributes())),
                    IFieldSymbol f when !f.IsImplicitlyDeclared && FieldUsable(f, compilation, allowNonPublic)
                        => (f, f.Name, ReadType(f.Type, f.GetAttributes(), ImmutableArray<AttributeData>.Empty)),
                    _ => null
                };
            }

            foreach (var current in TypeAndBasesBelowObject(type))
            foreach (var m in current.GetMembers())
            {
                if (m.IsStatic)
                {
                    continue;
                }

                if (Classify(m) is { } r && seen.Add(r.Name))
                {
                    yield return r;
                }
            }
        }

        /// <summary>
        ///     Resolves a dotted source path (e.g. <c>"Customer.Name"</c>) hop-by-hop from <paramref name="root" />
        ///     over <see cref="Readable" />, returning the leaf member's type. <paramref name="nullableHop" /> is set
        ///     when an <i>interior</i> hop (any but the last) is a nullable/oblivious reference — dereferencing it can
        ///     throw at runtime (DWARF044). On failure, <paramref name="badSegment" /> names the first unresolved
        ///     segment (DWARF043). Segments are matched by exact ordinal name; member names never contain dots, so
        ///     the split is unambiguous. A path with no dot resolves as a single hop, which makes this a superset of
        ///     the flat lookup and lets a caller ask one question instead of two.
        /// </summary>
        /// <remarks>
        ///     ISSUE-R18-31: this walk lives here rather than in the extractor because FOUR places have to agree
        ///     about what a dotted source means — member resolution, constructor-argument resolution,
        ///     <c>ConstructorSelector</c>'s satisfiability scoring, and the projection resolver. Two of them had
        ///     their own flat-name lookup, so a path that resolved fine for a member was reported as a member that
        ///     "does not exist" when it fed a constructor parameter; a third had its own copy of this loop.
        ///     <para>
        ///         The DIAGNOSTIC each caller draws from the answer still differs, and should: projection deliberately
        ///         discards <paramref name="nullableHop" />, because a null interior throws in emitted C# and yields
        ///         null in a provider-translated join. One walk, four consequences.
        ///     </para>
        /// </remarks>
        internal static bool TryResolvePath(
            ITypeSymbol root,
            string dottedPath,
            Compilation? compilation,
            bool allowNonPublic,
            [NotNullWhen(true)] out ITypeSymbol? leafType,
            out bool nullableHop,
            out string badSegment)
        {
            leafType = null;
            nullableHop = false;
            badSegment = "";
            var segments = dottedPath.Split('.');
            var current = root;
            for (var i = 0; i < segments.Length; i++)
            {
                var seg = segments[i];
                var member = Readable(current, compilation, allowNonPublic)
                    .Where(m => StringComparer.Ordinal.Equals(m.Name, seg))
                    .Select(m => ((string Name, ITypeSymbol Type)?)(m.Name, m.Type))
                    .FirstOrDefault();
                if (member is null)
                {
                    badSegment = seg;
                    return false;
                }

                if (i < segments.Length - 1 && member.Value.Type.IsReferenceType && member.Value.Type.NullableAnnotation != NullableAnnotation.NotAnnotated)
                {
                    nullableHop = true;
                }

                current = member.Value.Type;
            }

            leafType = current;
            return true;
        }

        internal static IEnumerable<(ISymbol Symbol, string Name, ITypeSymbol Type)> Writable(
            ITypeSymbol type,
            Compilation? compilation,
            bool allowNonPublic)
        {
            return Settable(type, compilation, allowNonPublic)
                .Where(m => type.TypeKind != TypeKind.Interface || SymbolEqualityComparer.Default.Equals(DeclarerOf(type, m.Name, compilation), m.Symbol.ContainingType));
        }

        /// <summary>
        ///     The members that <paramref name="type" />, an interface, inherits under one name from two others of which neither
        ///     inherits the other, where one can be set. C# cannot tell which is meant (CS0229), so the generated code can write
        ///     none: they are not <see cref="Writable" />.
        /// </summary>
        internal static IEnumerable<(ISymbol Symbol, string Name, ITypeSymbol Type)> InheritedTwice(
            ITypeSymbol type,
            Compilation? compilation,
            bool allowNonPublic)
        {
            return type.TypeKind == TypeKind.Interface ? Settable(type, compilation, allowNonPublic).Where(m => DeclarerOf(type, m.Name, compilation) is null) : [];
        }

        /// <summary>The most derived member of each name that has a setter in reach, or is a field that can be assigned.</summary>
        private static IEnumerable<(ISymbol Symbol, string Name, ITypeSymbol Type)> Settable(
            ITypeSymbol type,
            Compilation? compilation,
            bool allowNonPublic)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var current in TypeAndBasesBelowObject(type))
            foreach (var m in current.GetMembers())
            {
                if (m.IsStatic)
                {
                    continue;
                }

                switch (m)
                {
                    case IPropertySymbol p
                        when !p.IsIndexer && AccessorUsable(p.SetMethod, compilation, allowNonPublic):
                        if (seen.Add(p.Name))
                        {
                            yield return (p, p.Name,
                                WriteType(p.Type, p.GetAttributes(), p.SetMethod!.Parameters[0].GetAttributes()));
                        }

                        break;

                    case IFieldSymbol f when !f.IsImplicitlyDeclared &&
                                             !f.IsReadOnly &&
                                             FieldUsable(f, compilation, allowNonPublic):
                        if (seen.Add(f.Name))
                        {
                            yield return (f, f.Name, WriteType(f.Type, f.GetAttributes(), ImmutableArray<AttributeData>.Empty));
                        }

                        break;
                }
            }
        }

        /// <summary>
        ///     The interface whose member <paramref name="name" /> means on the interface <paramref name="type" />, as C# looks it up:
        ///     the most derived one that has a member of that name in reach, of whatever kind, if it inherits every other that has
        ///     one. If it does not, the name is ambiguous there (CS0229), and the answer is <see langword="null" />.
        /// </summary>
        private static ITypeSymbol? DeclarerOf(ITypeSymbol type, string name, Compilation? compilation)
        {
            var declaring = TypeAndBasesBelowObject(type)
                .Where(t => t.GetMembers(name).Any(m => IsMemberReachable(m, m.DeclaredAccessibility, compilation, true)))
                .ToList();
            return declaring.Skip(1).All(t => declaring[0].AllInterfaces.Any(inherited => SymbolEqualityComparer.Default.Equals(inherited, t))) ? declaring[0] : null;
        }

        /// <summary>
        ///     A type and those it inherits members from, the more derived first: its base types, stopping before <c>object</c>, or
        ///     for an interface, which has none, the interfaces it inherits. The ONE statement of the member-declaring walk.
        /// </summary>
        internal static IEnumerable<ITypeSymbol> TypeAndBasesBelowObject(ITypeSymbol type)
        {
            for (ITypeSymbol? t = type; t is not null && t.SpecialType != SpecialType.System_Object; t = t.BaseType)
                yield return t;
            if (type.TypeKind == TypeKind.Interface)
            {
                foreach (var inherited in type.AllInterfaces) yield return inherited;
            }
        }

        /// <summary>
        ///     The property or field that each name of <paramref name="type" /> means to the generated code: the most derived one in
        ///     reach, whatever a map could do with it. A <c>new</c> member stands in front of the one it hides, and one that is out
        ///     of reach stands in front of nothing.
        /// </summary>
        internal static IEnumerable<ISymbol> Named(ITypeSymbol type, Compilation? compilation, bool allowNonPublic)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var declaring in TypeAndBasesBelowObject(type))
            foreach (var m in declaring.GetMembers())
                if (m is IPropertySymbol or IFieldSymbol && IsMemberReachable(m, m.DeclaredAccessibility, compilation, allowNonPublic) && seen.Add(m.Name))
                {
                    yield return m;
                }
        }

        /// <summary>
        ///     The members of <paramref name="type" /> that can be read and not written, and those of a name that it inherits twice
        ///     (<see cref="InheritedTwice" />). A source value meant for one is lost: <c>DWARF007</c> in the class model,
        ///     <c>DWARFR18</c> at the <c>[MapTo]</c> registry.
        /// </summary>
        internal static IEnumerable<(ISymbol Symbol, string Name, ITypeSymbol Type)> ReadOnly(
            ITypeSymbol type,
            Compilation? compilation,
            bool allowNonPublic)
        {
            var taken = new HashSet<string>(Writable(type, compilation, allowNonPublic).Select(m => m.Name), StringComparer.Ordinal);
            return Readable(type, compilation, allowNonPublic).Concat(InheritedTwice(type, compilation, allowNonPublic)).Where(m => taken.Add(m.Name)).ToList();
        }

        /// <summary>
        ///     Whether <paramref name="type" /> is a struct that holds a value and has no member to write it through:
        ///     <c>Guid</c>, <c>DateOnly</c>, a <c>KeyValuePair</c>, a readonly struct of the caller's own. An object
        ///     initializer builds an empty one whatever the source held (round 37, R-07).
        /// </summary>
        /// <remarks>
        ///     A struct's private fields are visible in metadata as well as in source - the compiler imports them to tell
        ///     an empty struct from one that holds something - so a type answers the same through a package as through a
        ///     project reference. A class's are not, so a class is judged by its members instead
        ///     (<see cref="ReadOnly" />).
        /// </remarks>
        internal static bool IsUnwritableStruct(ITypeSymbol type, Compilation? compilation, bool allowNonPublic)
        {
            return type.TypeKind == TypeKind.Struct &&
                   type.GetMembers().Any(m => m is IFieldSymbol { IsStatic: false }) &&
                   !Writable(type, compilation, allowNonPublic).Any();
        }

        private const string MaybeNullAttribute = "System.Diagnostics.CodeAnalysis.MaybeNullAttribute";
        private const string DisallowNullAttribute = "System.Diagnostics.CodeAnalysis.DisallowNullAttribute";

        /// <summary>
        ///     The type a READ of the member yields as far as the compiler's null analysis is concerned. A
        ///     <c>[MaybeNull]</c> member (on the member or on its getter's return) is annotated non-nullable but may
        ///     return null, and the compiler treats every read as maybe-null — so a raw assignment of it into a
        ///     non-nullable destination raises CS8601 inside the generated file. Folding the attribute into the
        ///     annotation here, at the one funnel every resolver reads members through, is what lets DWARF070 and its
        ///     null-forgiving <c>!</c> see it (research A6; Mapperly #2333/#2334).
        /// </summary>
        /// <remarks>
        ///     Only the two attributes that make a member MORE nullable than its annotation are honoured. <c>[NotNull]</c>
        ///     and <c>[AllowNull]</c> would remove reports, and a change that turns a report into silence is decided on
        ///     its own, not folded into a fix.
        /// </remarks>
        private static ITypeSymbol ReadType(ITypeSymbol type, ImmutableArray<AttributeData> member, ImmutableArray<AttributeData> accessor)
        {
            return type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.NotAnnotated &&
                   (HasAttribute(member, MaybeNullAttribute) || HasAttribute(accessor, MaybeNullAttribute))
                ? type.WithNullableAnnotation(NullableAnnotation.Annotated)
                : type;
        }

        /// <summary>
        ///     The type a WRITE into the member accepts. A <c>[DisallowNull]</c> member (on the member or on its setter's
        ///     value parameter) is annotated nullable but rejects null, and the compiler raises CS8601 for a maybe-null
        ///     value assigned to it — so for DWARF070 it is a non-nullable destination. See <see cref="ReadType" />.
        /// </summary>
        private static ITypeSymbol WriteType(ITypeSymbol type, ImmutableArray<AttributeData> member, ImmutableArray<AttributeData> value)
        {
            return type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.Annotated &&
                   (HasAttribute(member, DisallowNullAttribute) || HasAttribute(value, DisallowNullAttribute))
                ? type.WithNullableAnnotation(NullableAnnotation.NotAnnotated)
                : type;
        }

        private static bool HasAttribute(ImmutableArray<AttributeData> attributes, string fullName)
        {
            foreach (var a in attributes)
                if (a.AttributeClass is { } c && string.Equals(c.ToDisplayString(), fullName, StringComparison.Ordinal))
                {
                    return true;
                }

            return false;
        }
    }
}
