// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;
using DwarfMapper.Generator.Core;
using DwarfMapper.Generator.Diagnostics;
using Microsoft.CodeAnalysis;

namespace DwarfMapper.Generator.Pipeline
{
    internal static partial class MapperExtractor
    {
        /// <summary>
        ///     How generated code calls a method of the type that declares the maps, whatever the method is to them: a
        ///     converter, a guard, a value, a factory, a hook or a provided map.
        /// </summary>
        /// <remarks>
        ///     A mapper calls its own methods by name. The mapper of a type that hosts its maps is another class, which has no
        ///     such method, and a <c>Map</c> of its own for every pair: it calls them through the type. One it cannot call that
        ///     way is refused and never passed over, for the value would then be converted by another rule while the author
        ///     takes it for converted by theirs (round 37, M-18).
        /// </remarks>
        /// <param name="Declaring">The type that declares the maps.</param>
        /// <param name="HostMapper">The name of the mapper generated beside it, or <see langword="null" /> when it is one itself.</param>
        /// <param name="Compilation">The compilation both are in.</param>
        private sealed record OwnMethods(INamedTypeSymbol Declaring, string? HostMapper, Compilation Compilation)
        {
            /// <summary>The type to call the methods through, or <see langword="null" /> for a mapper's own.</summary>
            public string? Through => HostMapper is null ? null : TypeNames.Identity(Declaring);

            /// <summary>Whether no other file can name the type, the generated one included.</summary>
            private bool IsInFileLocalType
            {
                get
                {
                    for (var type = Declaring; type is not null; type = type.ContainingType)
                        if (type.IsFileLocal)
                        {
                            return true;
                        }

                    return false;
                }
            }

            /// <summary>
            ///     How far the map generated for a pair is seen: as far as its mapper, and where one of the two types is not seen
            ///     that far, as far as the type.
            /// </summary>
            /// <remarks>
            ///     A method cannot be seen further than the types it names (CS0050, CS0051), and nobody but the generator can write
            ///     another modifier there (round 37, G-04). It is <c>public</c> wherever the compiler takes that: an internal mapper
            ///     implements an interface with it, and the mapper of a host is internal.
            /// </remarks>
            public string AccessibilityOfAMap(ITypeSymbol source, ITypeSymbol target)
            {
                if (HostMapper is not null)
                {
                    return "public";
                }

                var hidden = NotPublicIn(source).Concat(NotPublicIn(target)).Where(type => !IsSeenNoFurtherThan(type)).ToList();
                if (hidden.Count == 0)
                {
                    return "public";
                }

                return hidden.TrueForAll(IsSeenInTheAssembly) ? "internal" : "private";
            }

            /// <summary>
            ///     Whether <paramref name="type" /> is seen wherever the mapper is. As the compiler asks it: is there a modifier, of
            ///     the mapper or of a type around it, that hides it as well as the one of <paramref name="type" /> hides that?
            /// </summary>
            private bool IsSeenNoFurtherThan(ITypeSymbol type)
            {
                for (var around = Declaring; around is not null; around = around.ContainingType)
                    if (IsHiddenAsWell(around, type))
                    {
                        return true;
                    }

                return false;
            }

            /// <summary>Whether <paramref name="around" /> is seen nowhere that <paramref name="type" /> is not, going by the modifiers of the two alone.</summary>
            private static bool IsHiddenAsWell(INamedTypeSymbol around, ITypeSymbol type)
            {
                if (IsSeenInTheAssembly(type) && around.DeclaredAccessibility is Accessibility.Private or Accessibility.ProtectedAndInternal or Accessibility.Internal)
                {
                    return true;
                }

                // Declared from the narrowest to the widest. Internal says nothing about the class it stands in, the others do.
                if (type.DeclaredAccessibility == Accessibility.Internal || around.DeclaredAccessibility > type.DeclaredAccessibility)
                {
                    return false;
                }

                // What is private is seen in the class it stands in alone, so in none but the classes around that one.
                for (var place = around.ContainingType; place is not null; place = around.DeclaredAccessibility == Accessibility.Private ? place.ContainingType : null)
                    if (TypeFacts.ViewAs(place, type.ContainingType) is not null)
                    {
                        return true;
                    }

                return false;
            }

            /// <summary>Whether the whole assembly sees <paramref name="type" />, going by its own modifier.</summary>
            private static bool IsSeenInTheAssembly(ITypeSymbol type)
            {
                return type.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedOrInternal;
            }

            /// <summary>
            ///     Whether <paramref name="method" /> declares a map. A type that hosts its maps declares them with
            ///     <c>[GenerateMap]</c>, and a partial method of it is nothing its mapper could implement.
            /// </summary>
            public bool IsMap(IMethodSymbol method)
            {
                return HostMapper is null && method.MethodKind == MethodKind.Ordinary && !IsWrittenByHand(method);
            }

            /// <summary>Whether generated code can call <paramref name="method" />, which is reported once when it cannot.</summary>
            public bool CanCall(IMethodSymbol method, List<DiagnosticInfo> diagnostics)
            {
                if (HostMapper is null || (method.IsStatic && Compilation.IsSymbolAccessibleWithin(method, Compilation.Assembly) && !IsInFileLocalType))
                {
                    return true;
                }

                var refusal = new DiagnosticInfo(DiagnosticDescriptors.HostMethodOutOfReach,
                    LocationInfo.FromFirst(method.Locations),
                    $"'{Declaring.Name}' hosts its maps, and the mapper generated for it, '{HostMapper}', is another class: it cannot call '{method.Name}', " +
                    $"which is {(method.IsStatic ? "not accessible to it" : "an instance method")}. Make the method static and at least internal, move it to another " +
                    "type if it is not meant for the map, or declare the map on a [DwarfMapper] class, which can call every method of its own");
                if (!diagnostics.Contains(refusal))
                {
                    diagnostics.Add(refusal);
                }

                return false;
            }

            /// <summary>The text that calls <paramref name="method" />, up to its arguments.</summary>
            public string Call(IMethodSymbol method, List<DiagnosticInfo> diagnostics)
            {
                return CanCall(method, diagnostics) && Through is { } type ? type + "." + Identifiers.Escape(method.Name) : method.Name;
            }

            /// <summary>
            ///     The same, for the method found by <paramref name="name" /> and what it takes: one
            ///     <paramref name="parameter" />, or nothing when that is <see langword="null" />.
            /// </summary>
            public string Call(string name, ITypeSymbol? parameter, List<DiagnosticInfo> diagnostics)
            {
                return Call(Declaring.GetMembers(name).OfType<IMethodSymbol>().First(m => parameter is null
                    ? m.Parameters.Length == 0
                    : m.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(m.Parameters[0].Type, parameter)), diagnostics);
            }
        }

        /// <summary>
        ///     The <c>[GenerateMap&lt;S,T&gt;]</c> pairs a type declares, in declaration order: a mapper's, or those of a type that
        ///     hosts its own map.
        /// </summary>
        internal static List<(ITypeSymbol Src, ITypeSymbol Tgt)> DeclaredPairs(INamedTypeSymbol type)
        {
            var pairs = new List<(ITypeSymbol Src, ITypeSymbol Tgt)>();
            foreach (var attr in type.GetAttributes())
                if (attr.AttributeClass is { Name: KnownNames.GenerateMap } ac && ac.TypeArguments.Length == 2 && KnownNames.IsNamespace(ac.ContainingNamespace, KnownNames.Ns) && ac.TypeArguments[1] is INamedTypeSymbol or IArrayTypeSymbol)
                {
                    pairs.Add((ac.TypeArguments[0], ac.TypeArguments[1]));
                }

            return pairs;
        }

        /// <summary>No host directives at all — every shape that is not a co-located host.</summary>
        private static readonly Dictionary<int, HostPairDirectives> EmptyHostDirectives = new();

        /// <summary>
        ///     Reads the MEMBER-placement <c>[MapProperty]</c> / <c>[MapIgnore]</c> forms off a co-located
        ///     <c>[GenerateMap&lt;S,T&gt;]</c> host, keyed by the index of the pair each directive binds to.
        ///     <para>
        ///         At this endpoint the mapping is declared BY the annotated type, so a member of it is part of
        ///         the declaration — which is the whole reason the member form means anything here and means
        ///         nothing on a <c>[DwarfMapper]</c> class, where the DTO pair is two ordinary types the consumer
        ///         may not even own. The annotated member is the DESTINATION, so the one argument names the SOURCE
        ///         member it is filled from; that is the mirror of the <c>[MapTo]</c> registry, where the annotated
        ///         type is the source and the argument names the destination. Both are read by the one
        ///         <see cref="MemberDirectives" /> parser, so the two placements cannot drift apart.
        ///     </para>
        ///     <para>
        ///         Confined to pairs whose TARGET is the host, and to the host's OWN members. A pair the host
        ///         merely declares about two other types is not configured by the host's members, and a member
        ///         inherited from a base type belongs to that base type's declaration, not to this one. Anything
        ///         the rule cannot place is refused as <c>DWARF089</c> rather than dropped — being dropped in
        ///         silence is the defect this reader exists to end (surface-matrix finding D20).
        ///     </para>
        /// </summary>
        /// <param name="host">The annotated class; also the destination type of the pairs this configures.</param>
        /// <param name="declaredPairs">
        ///     The <c>[GenerateMap&lt;S,T&gt;]</c> pairs as declared, BEFORE wrapper expansion appends synthetic
        ///     ones — the returned keys index into that same list.
        /// </param>
        /// <param name="diagnostics">
        ///     Diagnostic sink; a directive the placement rule cannot bind is refused as <c>DWARF089</c> here rather
        ///     than dropped in silence.
        /// </param>
        private static Dictionary<int, HostPairDirectives> ReadCoLocatedHostDirectives(
            INamedTypeSymbol host,
            List<(ITypeSymbol Src, ITypeSymbol Tgt)> declaredPairs,
            List<DiagnosticInfo> diagnostics)
        {
            // The pairs a host member can speak about, in declaration order: a stacked directive binds to the
            // i-th of THESE, not to the i-th [GenerateMap] overall, so a host that also declares an unrelated
            // pair does not shift its own members' bindings.
            var hostTargeted = new List<int>();
            for (var i = 0; i < declaredPairs.Count; i++)
                if (SymbolEqualityComparer.Default.Equals(declaredPairs[i].Tgt, host))
                {
                    hostTargeted.Add(i);
                }

            var byPair = new Dictionary<int, HostPairDirectives>();

            foreach (var member in host.GetMembers())
            {
                if (member is not IPropertySymbol { IsIndexer: false } && member is not IFieldSymbol { IsImplicitlyDeclared: false })
                {
                    continue;
                }

                var directives = MemberDirectives.Read(member);
                if (directives.Count == 0)
                {
                    continue;
                }

                if (!DirectivesArePlaceable(host, member, directives, hostTargeted.Count, diagnostics))
                {
                    continue;
                }

                for (var k = 0; k < hostTargeted.Count; k++)
                {
                    var d = directives.Count == 1 ? directives[0] : directives[k];
                    if (!byPair.TryGetValue(hostTargeted[k], out var config))
                    {
                        config = new HostPairDirectives();
                        byPair[hostTargeted[k]] = config;
                    }

                    if (d.Ignore)
                    {
                        config.Ignores.Add(member.Name);
                        continue;
                    }

                    // `!` is carried by DirectivesArePlaceable, which drops the member's whole directive SET
                    // unless every non-ignore one names something — arity one does not imply a name, because
                    // [MapProperty(null)] is a legal application and a half-typed one leaves an error constant.
                    config.Explicit.Add((d.Name!, member.Name, d.Use, d.AllowNull));
                    if (d.HasNullSub || d.When is not null || d.KeepDefault)
                    {
                        config.Extras.Add((member.Name, d.HasNullSub, d.NullSub, d.When, null, d.KeepDefault));
                    }

                    if (d.StringFormat is not null)
                    {
                        config.StringFormats[member.Name] = d.StringFormat;
                    }
                }
            }

            return byPair;
        }

        /// <summary>
        ///     Whether every directive on one host member can be placed, reporting <c>DWARF089</c> for each that
        ///     cannot. Returns <c>false</c> when the member's directives are dropped as a set — a member whose
        ///     bindings are half-applied would emit a mapping nobody wrote, which is worse than the one they did.
        /// </summary>
        /// <param name="host">The co-located host class, named in every message raised here.</param>
        /// <param name="member">The annotated host member — the DESTINATION the directives on it configure.</param>
        /// <param name="directives">
        ///     Every member-placement directive on that member, in source order. Stacked ones bind POSITIONALLY, one
        ///     per host-targeted pair, which is what the count check at the end tests.
        /// </param>
        /// <param name="hostTargetedPairs">How many declared pairs have the host as their destination.</param>
        /// <param name="diagnostics">Diagnostic sink; one <c>DWARF089</c> per directive that cannot be placed.</param>
        private static bool DirectivesArePlaceable(
            INamedTypeSymbol host,
            ISymbol member,
            List<MemberDirective> directives,
            int hostTargetedPairs,
            List<DiagnosticInfo> diagnostics)
        {
            var placeable = true;

            foreach (var d in directives)
                // Which arity IS the member form differs per attribute: [MapProperty("Source")] takes one
                // argument, a bare [MapIgnore] takes none. Keyed on "not the member form's arity" rather than on
                // the specific wrong one, so a constructor added later is refused here by default instead of
                // being accepted and discarded — the same rule, and for the same reason, as the registry's.
                if (!d.Ignore && d.ArgumentCount != 1)
                {
                    diagnostics.Add(new DiagnosticInfo(
                        DiagnosticDescriptors.MisplacedDirectiveOnCoLocatedHostMember,
                        d.Loc,
                        $"[MapProperty] on '{member.Name}' of the co-located host '{host.Name}' was written with " +
                        $"{d.ArgumentCount} arguments — that is the METHOD-placement overload, which names a " +
                        "source AND a destination because a mapping method has no annotated member to be one. " +
                        $"On a host member the destination IS '{member.Name}', so name only the source it is " +
                        "filled from: [MapProperty(\"<source>\")]."));
                    placeable = false;
                }
                // Arity one does NOT imply a name. [MapProperty(null)] binds the string overload and is at most
                // CS8625; a half-typed application in the IDE leaves an error constant in its place, and the
                // generator runs on every keystroke. Either way `Name` is null here, and a null source name
                // reaches member resolution as a name that does not exist — which threw, surfacing as CS8785
                // against a file the consumer never wrote. Refused as unplaceable instead: BEFORE this reader
                // existed the shape was ignored entirely, and a generator that fails on input it used to ignore
                // is worse than the gap it was closing. Every sibling path guards the same thing —
                // MapToGenerator's `!string.IsNullOrEmpty`, ReadExplicitMaps' `is string`, and DWARF088's own
                // `as string ?? "…"`, whose comment names this hazard.
                else if (!d.Ignore && string.IsNullOrEmpty(d.Name))
                {
                    diagnostics.Add(new DiagnosticInfo(
                        DiagnosticDescriptors.MisplacedDirectiveOnCoLocatedHostMember,
                        d.Loc,
                        $"[MapProperty] on '{member.Name}' of the co-located host '{host.Name}' names no source " + "member — the argument is null, empty, or not a constant string. The member form's one " + $"argument is the SOURCE member '{member.Name}' is filled from, so there is nothing " + "here to bind to: [MapProperty(\"<source>\")]."));
                    placeable = false;
                }
                else if (d.Ignore && d.ArgumentCount != 0)
                {
                    diagnostics.Add(new DiagnosticInfo(
                        DiagnosticDescriptors.MisplacedDirectiveOnCoLocatedHostMember,
                        d.Loc,
                        $"[MapIgnore(\"{d.Name ?? "…"}\")] on '{member.Name}' of the co-located host " +
                        $"'{host.Name}' names a destination to exclude — that is the form for a mapping method " +
                        $"or a mapper class. On a host member THE ANNOTATED MEMBER is what gets excluded, so it " +
                        $"names nothing further: write a bare [MapIgnore] to exclude '{member.Name}', or move " +
                        $"[MapIgnore(\"{d.Name ?? "…"}\")] onto '{host.Name}' itself, where the named form is " +
                        "read."));
                    placeable = false;
                }

            if (!placeable)
            {
                return false;
            }

            if (hostTargetedPairs == 0)
            {
                diagnostics.Add(new DiagnosticInfo(
                    DiagnosticDescriptors.MisplacedDirectiveOnCoLocatedHostMember,
                    directives[0].Loc,
                    $"'{member.Name}' carries a member-placement [MapProperty]/[MapIgnore], which says how THE " +
                    $"ANNOTATED MEMBER is mapped — but '{host.Name}' is not the destination of any " +
                    "[GenerateMap<,>] pair declared on it, so there is no mapping for the member to configure. " +
                    "Move the directive onto the destination type, or configure the pair from this class with " +
                    "[MapProperty<TSource, TTarget>(\"source\", \"target\")] / [MapIgnore<TTarget>(\"member\")]."));
                return false;
            }

            if (directives.Count > 1 && directives.Count != hostTargetedPairs)
            {
                diagnostics.Add(new DiagnosticInfo(
                    DiagnosticDescriptors.MisplacedDirectiveOnCoLocatedHostMember,
                    directives[0].Loc,
                    $"'{member.Name}' carries {directives.Count} member-placement directives, but '{host.Name}' " +
                    $"is the destination of {hostTargetedPairs} [GenerateMap<,>] pair" +
                    (hostTargetedPairs == 1 ? "" : "s") +
                    " declared on it. Stacked directives bind " +
                    "POSITIONALLY, one per pair in source order — write a single directive, which applies to " +
                    "every pair, or exactly one per pair."));
                return false;
            }

            return true;
        }

        /// <summary>
        ///     The member-level configuration one <c>[GenerateMap&lt;S,T&gt;]</c> pair gathers from the members of
        ///     its co-located host. Shaped as exactly what the pair's <c>ResolveMembers</c> call already takes, so
        ///     the host form joins the pair-scoped <c>[MapProperty&lt;S,T&gt;]</c> form at the same seam instead of
        ///     acquiring a code path of its own.
        /// </summary>
        private sealed class HostPairDirectives
        {
            public readonly List<(string Source, string Target, string? Use, bool AllowNull)> Explicit = new();

            public readonly List<(string Target, bool HasNullSub, TypedConstant NullSub, string? When, string? NullSubLiteral, bool KeepDefault)> Extras = new();

            public readonly List<string> Ignores = new();
            public readonly Dictionary<string, string> StringFormats = new(StringComparer.Ordinal);
        }
    }
}
