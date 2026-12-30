// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;
using DwarfMapper.Generator.Core;
using DwarfMapper.Generator.Diagnostics;
using Microsoft.CodeAnalysis;

namespace DwarfMapper.Generator.Pipeline
{
    /// <summary>
    ///     What the directives of a map say about the parameters of its target's constructor: one value, read by the choice of
    ///     the constructor and by the resolution of its arguments, so that the two cannot disagree about it.
    /// </summary>
    /// <param name="Members">The members of the target that a directive can name (<c>IgnorableMembers</c>), by name.</param>
    /// <param name="Maps">The <c>[MapProperty]</c> directives of the map, those for its other members included.</param>
    /// <param name="Ignored">The members of the target a <c>[MapIgnore]</c> names.</param>
    /// <param name="Extras">What the directives say about a null and a guard, by the name each gives its target.</param>
    /// <param name="Formats">Their <c>StringFormat</c>s, by the same name.</param>
    /// <param name="Retired">The <c>[Obsolete]</c> members that <c>IgnoreObsoleteMembers</c> leaves out and no directive names.</param>
    internal sealed record ConstructorDirectives(
        IReadOnlyDictionary<string, ISymbol> Members,
        IReadOnlyList<(string Source, string Target, string? Use, bool AllowNull)> Maps,
        IReadOnlyList<string> Ignored,
        IReadOnlyDictionary<string, (bool HasNullSub, TypedConstant NullSub, string? When, string? NullSubLiteral, bool KeepDefault)> Extras,
        IReadOnlyDictionary<string, string>? Formats,
        IReadOnlyList<string> Retired)
    {
        /// <summary>
        ///     How the map compares names, where it follows that to a parameter: a projection does, with its <c>NameConvention</c>.
        ///     Every map compares them without regard to case.
        /// </summary>
        public StringComparer Convention { get; init; } = StringComparer.OrdinalIgnoreCase;

        /// <summary>The method that maps the pair, or <see langword="null" /> where only the class speaks of it: a directive for a parameter is written there.</summary>
        public IMethodSymbol? Map { get; init; }

        /// <summary>The members of the target a <c>[Reinterpret]</c> names, and that are not left out.</summary>
        public HashSet<string> Reinterpreted { get; private init; } = new(StringComparer.Ordinal);

        /// <summary>The same for <c>[MapShare]</c>.</summary>
        public HashSet<string> Shared { get; private init; } = new(StringComparer.Ordinal);

        /// <summary>The same for <c>[MapDenseEnumKeys]</c>, each with the offset the first one for it states.</summary>
        public Dictionary<string, int> Dense { get; private init; } = new(StringComparer.Ordinal);

        /// <summary>
        ///     These directives with those that say how a member is copied. Only what names one of <see cref="Members" /> is kept: a
        ///     parameter can bear another name than its member, and a directive has to give the member's.
        /// </summary>
        public ConstructorDirectives Copying(
            IEnumerable<string> reinterpreted,
            IEnumerable<string> shared,
            IEnumerable<(string Member, int Offset)> dense)
        {
            return this with
            {
                Reinterpreted = new HashSet<string>(reinterpreted.Where(IsSet), StringComparer.Ordinal),
                Shared = new HashSet<string>(shared.Where(IsSet), StringComparer.Ordinal),
                Dense = dense.Where(d => IsSet(d.Member)).GroupBy(d => d.Member, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Offset, StringComparer.Ordinal)
            };

            bool IsSet(string name) => Members.ContainsKey(name) && !Ignored.Contains(name, StringComparer.Ordinal) && !Retired.Contains(name, StringComparer.Ordinal);
        }

        /// <summary>
        ///     The ignored member that a constructor's <paramref name="parameter" /> sets, or <see langword="null" />. Such a
        ///     parameter has no source, whatever the source object holds under its name.
        /// </summary>
        /// <remarks>
        ///     Round 37 (M-15): the member pass leaves a member that a constructor sets to the constructor, and the constructor
        ///     never heard of the ignore, so the value was mapped all the same.
        /// </remarks>
        public string? IgnoredMember(IParameterSymbol parameter)
        {
            return SetBy(parameter, Ignored);
        }

        /// <summary>
        ///     The retired member that a constructor's <paramref name="parameter" /> sets, or <see langword="null" />. It has no
        ///     source either, unless a <c>[MapProperty]</c> names the parameter: that maps a retired member all the same, and is
        ///     no contradiction, as it is beside a <c>[MapIgnore]</c>.
        /// </summary>
        public string? RetiredMember(IParameterSymbol parameter)
        {
            return SetBy(parameter, Retired);
        }

        /// <summary>The member that a constructor's <paramref name="parameter" /> sets, when a directive says how it is copied.</summary>
        public string? CopiedMember(IParameterSymbol parameter)
        {
            return SetBy(parameter, Reinterpreted.Union(Shared, StringComparer.Ordinal).Union(Dense.Keys, StringComparer.Ordinal));
        }

        /// <summary>The member that a constructor's <paramref name="parameter" /> sets, or <see langword="null" />. A directive for the parameter goes by that name.</summary>
        public string? MemberSetBy(IParameterSymbol parameter)
        {
            return SetBy(parameter, Members.Keys);
        }

        private string? SetBy(IParameterSymbol parameter, IEnumerable<string> members)
        {
            var ctor = (IMethodSymbol)parameter.ContainingSymbol;
            return members.FirstOrDefault(name => ParameterNamed(ctor, name)?.Ordinal == parameter.Ordinal);
        }

        /// <summary>
        ///     The parameter of <paramref name="ctor" /> that <paramref name="name" /> is for: the one spelled so, or else the one
        ///     that sets the member of that name. A parameter is matched to its member without regard to case (<c>text</c> sets
        ///     <c>Text</c>) and by the <see cref="Convention" />, but where the target has a member whose name is closer to its own
        ///     it sets that one, and <c>Text</c> is a member like any other. <see langword="null" /> when there is none.
        /// </summary>
        /// <remarks>
        ///     Round 37. M-14: the arguments looked for the exact spelling alone, while the member pass left the directive to the
        ///     constructor because IT compared without regard to case. Neither applied it, and nothing was reported. M-46: with
        ///     both comparing so, a directive for <c>Text</c> went to the parameter that sets <c>text</c>.
        /// </remarks>
        public IParameterSymbol? ParameterNamed(IMethodSymbol ctor, string name)
        {
            var spelledSo = ctor.Parameters.FirstOrDefault(p => StringComparer.Ordinal.Equals(p.Name, name));
            if (spelledSo is not null || !Members.TryGetValue(name, out var member))
            {
                return spelledSo;
            }

            return ctor.Parameters.FirstOrDefault(p => Sets(p, member, StringComparer.OrdinalIgnoreCase, StringComparer.Ordinal)) ??
                   ctor.Parameters.FirstOrDefault(p => Sets(p, member, Convention, StringComparer.OrdinalIgnoreCase));
        }

        /// <summary>
        ///     Whether <paramref name="parameter" /> sets <paramref name="member" />, because their names are the same for
        ///     <paramref name="alike" /> and no other member's is the same as the parameter's for <paramref name="closer" />. A field is
        ///     no other member than a property: it may be where the property keeps its value, as a private one is that no directive
        ///     can name.
        /// </summary>
        private bool Sets(IParameterSymbol parameter, ISymbol member, StringComparer alike, StringComparer closer)
        {
            return alike.Equals(parameter.Name, member.Name) &&
                   !Members.Values.Any(other => closer.Equals(parameter.Name, other.Name) && (other is IPropertySymbol || member is IFieldSymbol));
        }

        /// <summary>
        ///     The names that the parameters of <paramref name="ctor" /> go by: their own, and those of the members they set. A map
        ///     leaves what they name to the constructor.
        /// </summary>
        public HashSet<string> NamesOf(IMethodSymbol ctor)
        {
            return NamesOf(ctor, static _ => true);
        }

        /// <summary>Of the names that <see cref="NamesOf(IMethodSymbol)" /> gives, those of the parameters that <paramref name="which" /> picks.</summary>
        public HashSet<string> NamesOf(IMethodSymbol ctor, Func<IParameterSymbol, bool> which)
        {
            return new HashSet<string>(ctor.Parameters.Where(which).Select(p => p.Name)
                .Concat(Members.Keys.Where(name => ParameterNamed(ctor, name) is { } parameter && which(parameter))), StringComparer.Ordinal);
        }
    }

    /// <summary>
    ///     Deterministic policy for choosing a destination constructor to use for mapping.
    /// </summary>
    internal static class ConstructorSelector
    {
        private const string DwarfMapperConstructorAttribute = KnownNames.DwarfMapperConstructorFqn;
        private const string ObsoleteAttribute = "System.ObsoleteAttribute";

        /// <summary>
        ///     Select the best constructor for <paramref name="target" /> to use for mapping.
        /// </summary>
        /// <param name="compilation">
        ///     The compilation every accessibility test runs against — a constructor is a candidate only when the
        ///     generated code could actually call it.
        /// </param>
        /// <param name="target">The destination type.</param>
        /// <param name="diagnostics">Diagnostic sink; DWARF025/026 appended on failure.</param>
        /// <param name="location">Location for diagnostic reporting.</param>
        /// <param name="useObjectInitializerOnly">
        ///     Set to <see langword="true" /> when a parameterless constructor was chosen
        ///     (i.e. the existing object-initializer path — no ctor args needed).
        /// </param>
        /// <param name="allowNonPublicConstructors">
        ///     <c>[DwarfMapper(AllowNonPublic = true)]</c>: widens every accessibility test here, so a non-public
        ///     constructor becomes selectable.
        /// </param>
        /// <param name="sourceType">
        ///     The mapping's source type, or <see langword="null" /> from callers that have none to give. When
        ///     present, Policy 5 first narrows the field to constructors every parameter of which has a source, so a
        ///     wide-but-unbindable constructor no longer outranks a fully mappable one.
        /// </param>
        /// <param name="directives">
        ///     What the map's directives say about parameters, so that same narrowing counts one fed only by a rename as
        ///     having a source, and one whose member is ignored as having none.
        /// </param>
        /// <returns>
        ///     The selected <see cref="IMethodSymbol" />, or <see langword="null" /> when a blocking
        ///     diagnostic was emitted and the method should be skipped.
        /// </returns>
        public static IMethodSymbol? Select(
            Compilation compilation,
            INamedTypeSymbol target,
            List<DiagnosticInfo> diagnostics,
            LocationInfo? location,
            out bool useObjectInitializerOnly,
            bool allowNonPublicConstructors = false,
            ITypeSymbol? sourceType = null,
            ConstructorDirectives? directives = null)
        {
            useObjectInitializerOnly = false;

            // B31: report every [DwarfMapperConstructor] the candidate filter is about to drop, BEFORE any
            // branch below runs. Placed here rather than at the return points because the question — "was an
            // annotated constructor filtered out?" — has the same answer down every path, and answering it once
            // is what stops the report existing on some paths and not others (the shape A9a's DWARF092 was
            // generalized to fix). Nothing here changes what is selected.
            ReportUnusableAnnotatedConstructors(target,
                compilation,
                allowNonPublicConstructors,
                location,
                diagnostics);

            // ── Policy 0 (pre-filter): accessible parameterless ctor exists → object-initializer path.
            // We include implicitly-declared parameterless ctors here so that plain classes (which have
            // an implicit public parameterless ctor) continue to use the existing object-initializer path.
            // EXCEPTION: structs with explicit non-parameterless ctors — the implicit struct parameterless ctor
            // is a no-op (zero-init) and we should prefer the explicit ctor for proper initialization.
            // Detect this case: target is a value type AND has at least one explicit (non-implicitly-declared)
            // non-parameterless ctor AND there is no explicit parameterless ctor.
            // NOTE: this deliberately does NOT use IsUsableCandidate — it asks "does the struct declare an
            // explicit non-parameterless ctor at all?" so we can avoid silently using the implicit zero-init
            // parameterless ctor. An explicit ctor that is itself unusable (ref/out) must still suppress the
            // implicit fallback, so the unusable case surfaces DWARF026 rather than a wrong zero-init result.
            var hasExplicitNonParameterlessCtor = target.InstanceConstructors.Any(c =>
                !c.IsImplicitlyDeclared && IsAccessible(c, compilation, allowNonPublicConstructors) && !c.IsStatic && c.Parameters.Length > 0 && !IsObsolete(c));

            // For value types (structs) with explicit non-parameterless ctors, don't use the implicit
            // parameterless ctor — prefer the explicit ctor instead.
            var skipImplicitParameterlessCtor = target.IsValueType && hasExplicitNonParameterlessCtor;

            var anyParameterless = target.InstanceConstructors.FirstOrDefault(c =>
                IsAccessible(c, compilation, allowNonPublicConstructors) && !c.IsStatic && c.Parameters.Length == 0 && !IsObsolete(c) && (!c.IsImplicitlyDeclared || !skipImplicitParameterlessCtor));

            if (anyParameterless is not null)
            {
                // Check whether any annotated constructor wins over the parameterless one.
                // If so, fall through to explicit-annotation handling below.
                // Count all annotated candidates so that >1 → DWARF025 (same policy as the no-parameterless path).
                // An annotated ctor must also be a USABLE candidate (no ref/out, not a copy ctor, etc.) — otherwise
                // selecting it would emit CS1620/CS-invalid code. An unusable annotated ctor falls back to the
                // (safe) parameterless object-initializer path rather than producing broken output.
                var annotatedOverrides = target.InstanceConstructors
                    .Where(c => IsUsableCandidate(c, target, compilation, allowNonPublicConstructors) && IsAnnotated(c))
                    .ToList();

                if (annotatedOverrides.Count == 0)
                {
                    // Parameterless ctor wins → object-initializer path.
                    useObjectInitializerOnly = true;
                    return anyParameterless;
                }

                if (annotatedOverrides.Count > 1)
                {
                    // Multiple [DwarfMapperConstructor] annotations — ambiguous regardless of parameterless ctor.
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.AmbiguousConstructor, location, target.Name));
                    return null;
                }

                // Exactly one annotated ctor overrides parameterless preference.
                return annotatedOverrides[0];
            }

            // Build the candidate list: public, non-static, non-implicitly-declared, non-copy, non-obsolete,
            // and no ref/out parameters (ref/out args cannot be emitted with plain named-argument syntax).
            // `in` parameters (RefKind.In / ref-readonly) are fine — callable with plain named args.
            var candidates = new List<IMethodSymbol>();
            foreach (var ctor in target.InstanceConstructors)
                if (IsUsableCandidate(ctor, target, compilation, allowNonPublicConstructors))
                {
                    candidates.Add(ctor);
                }

            // ── Policy 1: [DwarfMapperConstructor] annotation ────────────────────
            var annotated = candidates.Where(IsAnnotated).ToList();

            if (annotated.Count > 1)
            {
                diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.AmbiguousConstructor, location, target.Name));
                return null;
            }

            if (annotated.Count == 1)
            {
                return annotated[0];
            }

            // ── Policy 2 (already handled above — no parameterless ctor at this point) ─

            // ── Policy 3: no candidates at all → DWARF026 ────────────────────────
            if (candidates.Count == 0)
            {
                diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.NoMappableConstructor, location, target.Name));
                return null;
            }

            // ── Policy 4: exactly one non-parameterless candidate ─────────────────
            if (candidates.Count == 1)
            {
                return candidates[0];
            }

            // ── Policy 5: multiple candidates → widest SATISFIABLE; tie → DWARF025 ───────
            // ISSUE-016: ranking by arity alone picks a wide constructor whose parameters cannot be bound at all,
            // reporting DWARF024 for a parameter the user never asked to bind while a fully mappable constructor
            // sat unused. Narrow the field to constructors every parameter of which HAS a source, then apply the
            // established widest-wins rule inside that field. When the source is unknown (callers that cannot
            // supply it) or NO candidate qualifies, the field is left untouched so the genuinely-unmappable case
            // still selects the widest and fails loudly downstream — this makes selection less surprising, never
            // quieter.
            if (sourceType is not null)
            {
                var satisfiable = candidates
                    .Where(c => AllParametersHaveASource(c,
                        sourceType,
                        directives,
                        compilation,
                        allowNonPublicConstructors))
                    .ToList();
                if (satisfiable.Count > 0)
                {
                    candidates = satisfiable;
                }
            }

            var maxParams = candidates.Max(c => c.Parameters.Length);
            var withMax = candidates.Where(c => c.Parameters.Length == maxParams).ToList();

            if (withMax.Count > 1)
            {
                diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.AmbiguousConstructor, location, target.Name));
                return null;
            }

            return withMax[0];
        }

        /// <summary>
        ///     Whether this constructor carries <c>[DwarfMapperConstructor]</c>. The ONE statement of that
        ///     question: it was written inline twice in this file — once on the parameterless-ctor override path
        ///     and once on Policy 1 — and the registry front door needed to ask it a third time to say that it
        ///     does NOT read the directive (<c>DWARFR11</c>). A notion spelled out at every site that needs it is
        ///     how one of them ends up asking a slightly different question.
        /// </summary>
        private static bool IsAnnotated(IMethodSymbol ctor)
        {
            return ctor.GetAttributes()
                .Any(a => KnownNames.IsAttributeClass(a.AttributeClass, DwarfMapperConstructorAttribute));
        }

        /// <summary>
        ///     Whether ANY constructor of <paramref name="target" /> carries <c>[DwarfMapperConstructor]</c> — the
        ///     question a code path that does NOT run this selector has to ask before it can say so.
        ///     <para>
        ///         Deliberately unfiltered by <see cref="IsUsableCandidate" />: the claim such a caller makes is
        ///         "this front door never reads the directive", which is true of an annotation on any constructor,
        ///         and a usability filter here would make the refusal quietly conditional on a rule the refusing
        ///         path does not apply.
        ///     </para>
        /// </summary>
        public static bool HasAnnotatedConstructor(INamedTypeSymbol target)
        {
            return target.InstanceConstructors.Any(IsAnnotated);
        }

        /// <summary>
        ///     True when every parameter of <paramref name="ctor" /> has somewhere to come from: an author-declared
        ///     default (or <c>params</c>), an explicit <c>[MapProperty]</c> for it (<see cref="ConstructorDirectives.ParameterNamed" />) naming a
        ///     real source member, or a readable source member matching the parameter name - unless the member it sets is
        ///     ignored or retired.
        ///     <para>
        ///         This deliberately mirrors the NAME-binding rules of <c>ResolveConstructorArguments</c> — same
        ///         <see cref="MemberFacts.Readable" /> enumeration, same ordinal-ignore-case parameter matching, same
        ///         optional/params exemption — so selection and resolution cannot disagree about which parameters have
        ///         a source. It stops at name binding and does NOT attempt conversion resolution: doing that here would
        ///         mean running the converter pipeline with a throw-away <c>synthesized</c> dictionary and a null
        ///         nested-mapping registry, and a dry run under different state than the real one is itself a drift
        ///         source. A parameter that binds by name but whose CONVERSION fails still fails loudly downstream,
        ///         exactly as before.
        ///     </para>
        /// </summary>
        private static bool AllParametersHaveASource(
            IMethodSymbol ctor,
            ITypeSymbol sourceType,
            ConstructorDirectives? directives,
            Compilation compilation,
            bool allowNonPublic)
        {
            // One option, [DwarfMapper(AllowNonPublic = true)], governs both constructor accessibility and member
            // accessibility — the caller's `allowNonPublicConstructors` is that same flag.
            //
            // ISSUE-044: this enumeration used to take MemberFacts.Readable's (null, false) default, so under
            // [DwarfMapper(AllowNonPublic = true)] a constructor whose parameter is fed by an internal source
            // member scored as unsatisfiable — and selection then preferred a different ctor, or reported
            // DWARF024/DWARF026 for a parameter that had a source all along. The doc comment above promises this
            // mirrors ResolveConstructorArguments' name binding; that promise only holds if the visibility rule
            // is the same one.
            var readable = MemberFacts.Readable(sourceType, compilation, allowNonPublic)
                .Select(m => m.Name).ToList();
            var byName = new HashSet<string>(readable, StringComparer.OrdinalIgnoreCase);
            var exact = new HashSet<string>(readable, StringComparer.Ordinal);

            foreach (var param in ctor.Parameters)
            {
                // An omitted optional / params parameter is satisfied by the language, not by the source.
                if (param.HasExplicitDefaultValue || param.IsParams)
                {
                    continue;
                }

                // An explicit [MapProperty] for the parameter wins, but only when `src` names a real source member —
                // otherwise resolution reports DWARF012 and this ctor is not actually satisfiable.
                //
                // R18-31: `src` may be a dotted PATH ("Window.Start"), which resolution accepts and a flat set
                // lookup does not. Scoring it unsatisfiable here would make selection prefer a different ctor —
                // or report DWARF024/DWARF026 — for a parameter that has a source, which is the same shape as
                // ISSUE-044 above. The path walk is the one MemberFacts owns, so the two cannot drift.
                var mapped = directives?.Maps.FirstOrDefault(m => directives.ParameterNamed(ctor, m.Target)?.Ordinal == param.Ordinal);
                if (mapped is { Target: not null })
                {
                    var src = mapped.Value.Source;
                    if (src.IndexOf('.') >= 0)
                    {
                        if (!MemberFacts.TryResolvePath(sourceType,
                                src,
                                compilation,
                                allowNonPublic,
                                out _,
                                out _,
                                out _))
                        {
                            return false;
                        }

                        continue;
                    }

                    if (!exact.Contains(src))
                    {
                        return false;
                    }

                    continue;
                }

                if (!byName.Contains(param.Name) || directives?.IgnoredMember(param) is not null || directives?.RetiredMember(param) is not null)
                {
                    return false;
                }
            }

            return true;
        }

        // Public ctors are always usable. A non-public ctor is usable only when the mapper opted in via
        // [DwarfMapper(AllowNonPublicConstructors = true)] AND code in the mapper's own assembly can reach
        // it — i.e. an internal/protected-internal ctor in the same assembly or one exposed via
        // [InternalsVisibleTo]. private / protected ctors (no derivation here) are never reachable, so
        // IsSymbolAccessibleWithin filters them out even when the flag is set.
        private static bool IsAccessible(IMethodSymbol ctor, Compilation compilation, bool allowNonPublic)
        {
            return ctor.DeclaredAccessibility == Accessibility.Public || (allowNonPublic && compilation.IsSymbolAccessibleWithin(ctor, compilation.Assembly));
        }

        /// <summary>
        ///     A constructor the generator can actually emit a call to: accessible, instance, explicitly declared,
        ///     not the record copy ctor, not <c>[Obsolete]</c>, and free of <c>ref</c>/<c>out</c> parameters (which
        ///     cannot be passed as named args — CS1620). Shared by every selection path so an annotated or
        ///     most-params pick can never resolve to a ctor that would emit broken code.
        /// </summary>
        private static bool IsUsableCandidate(
            IMethodSymbol ctor,
            INamedTypeSymbol target,
            Compilation compilation,
            bool allowNonPublic)
        {
            // Static first: a static constructor is declared private, so the accessibility test would otherwise answer
            // for it, and UnusableReason (which follows this order) would tell the caller to widen an accessibility
            // C# does not allow on a static constructor (CS0515).
            if (ctor.IsStatic)
            {
                return false;
            }

            if (!IsAccessible(ctor, compilation, allowNonPublic))
            {
                return false;
            }

            if (ctor.IsImplicitlyDeclared)
            {
                return false;
            }

            // Record copy constructor: single parameter whose type == target.
            if (ctor.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(ctor.Parameters[0].Type, target))
            {
                return false;
            }

            if (IsObsolete(ctor))
            {
                return false;
            }

            // ref / out parameters cannot be emitted as plain named args (CS1620). `in` (RefKind.In) is fine.
            if (ctor.Parameters.Any(p => p.RefKind == RefKind.Ref || p.RefKind == RefKind.Out))
            {
                return false;
            }

            return true;
        }

        /// <summary>
        ///     <c>DWARF098</c> (B31). Every constructor that CARRIES <c>[DwarfMapperConstructor]</c> and is not a
        ///     usable candidate is reported, with the specific filter that rejected it and the remedy for that
        ///     filter — the reasons are read off <see cref="IsUsableCandidate" />'s own tests, in its own order,
        ///     so the message cannot describe a rule the selector does not apply.
        ///     <para>
        ///         An implicitly-declared constructor is skipped without a word: it cannot carry an attribute, so
        ///         it can never be the annotated one, and naming it would be a report about source the caller did
        ///         not write. An ABSENT annotation is likewise silent — that is the row's two-messages question,
        ///         answered: only a directive that was WRITTEN can be discarded.
        ///     </para>
        /// </summary>
        private static void ReportUnusableAnnotatedConstructors(
            INamedTypeSymbol target,
            Compilation compilation,
            bool allowNonPublic,
            LocationInfo? location,
            List<DiagnosticInfo> diagnostics)
        {
            // Static constructors too: Roslyn lists them apart from InstanceConstructors, and one can carry the
            // attribute. Walking instance constructors alone dropped that directive without a word, the one case this
            // report exists for.
            foreach (var ctor in target.InstanceConstructors.Concat(target.StaticConstructors))
            {
                if (ctor.IsImplicitlyDeclared || !IsAnnotated(ctor))
                {
                    continue;
                }

                if (IsUsableCandidate(ctor, target, compilation, allowNonPublic))
                {
                    continue;
                }

                var reason = UnusableReason(ctor, target, compilation, allowNonPublic);
                diagnostics.Add(new DiagnosticInfo(
                    DiagnosticDescriptors.AnnotatedConstructorUnusable,
                    location,
                    $"[DwarfMapperConstructor] on '{target.Name}({Signature(ctor)})' is ignored: {reason} " + "The destination is constructed exactly as it would be with no annotation at all — the " + "fallback is deliberate (selecting this constructor would emit code the compiler rejects), " + "so the mapping is safe; the directive is not."));
            }
        }

        /// <summary>
        ///     The FIRST test in <see cref="IsUsableCandidate" /> that this constructor fails, phrased with its
        ///     remedy. Order matches the predicate's, so the reason given is the reason applied.
        /// </summary>
        internal static string UnusableReason(
            IMethodSymbol ctor,
            INamedTypeSymbol target,
            Compilation compilation,
            bool allowNonPublic)
        {
            if (ctor.IsStatic)
            {
                return "it is a STATIC constructor, which never constructs the destination — the directive " + "belongs on an instance constructor.";
            }

            if (!IsAccessible(ctor, compilation, allowNonPublic))
            {
                // Two different remedies, and giving the wrong one is worse than giving none. AllowNonPublic
                // widens the filter to what the CONSUMER'S ASSEMBLY can reach — so it rescues an `internal`
                // constructor and cannot rescue a `private` one, which no option can make callable from another
                // type. Measured before it was written: with AllowNonPublic = true a private ctor is STILL
                // filtered, so a message telling the caller to set the option would have sent them in a circle.
                var assemblyCanReachIt = compilation.IsSymbolAccessibleWithin(ctor, compilation.Assembly);
                return $"it is {AccessibilityWord(ctor.DeclaredAccessibility)}, " +
                       (assemblyCanReachIt
                           ? "and this mapper does not set [DwarfMapper(AllowNonPublic = true)]. Set that " + "option, or make the constructor public."
                           : "which no mapper option can reach from another type — [DwarfMapper(AllowNonPublic " + "= true)] widens the filter only as far as this assembly can see. Make the " + "constructor internal (with that option set) or public.");
            }

            if (ctor.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(ctor.Parameters[0].Type, target))
            {
                return "it is a COPY constructor (its single parameter is the destination type itself), so it " + "cannot build the destination from the source. Annotate a constructor whose parameters " + "come from the source type.";
            }

            if (IsObsolete(ctor))
            {
                return "it is marked [Obsolete], and the mapper does not generate calls to obsolete members. " + "Drop the [Obsolete], or annotate a supported constructor.";
            }

            var byRef = ctor.Parameters
                .FirstOrDefault(p => p.RefKind == RefKind.Ref || p.RefKind == RefKind.Out);
            if (byRef is not null)
            {
                return $"parameter '{byRef.Name}' is passed by " + $"{(byRef.RefKind == RefKind.Ref ? "ref" : "out")}, which cannot be written as a named " + "argument (CS1620). Take it by value or by 'in', or annotate a different constructor.";
            }

            // Unreachable unless IsUsableCandidate grows a test this function was not taught. Saying so is
            // better than a message that confidently names the wrong rule.
            return "the selector does not accept it (no specific reason could be determined — this is a gap " + "between the candidate filter and this message, please report it).";
        }

        /// <summary>The C# keyword for an accessibility, spelled out rather than lower-cased at runtime.</summary>
        internal static string AccessibilityWord(Accessibility a)
        {
            return a switch
            {
                Accessibility.Private => "private",
                Accessibility.ProtectedAndInternal => "private protected",
                Accessibility.Protected => "protected",
                Accessibility.Internal => "internal",
                Accessibility.ProtectedOrInternal => "protected internal",
                Accessibility.Public => "public",
                _ => "not accessible from the mapper"
            };
        }

        private static string Signature(IMethodSymbol ctor)
        {
            return string.Join(", ",
                ctor.Parameters.Select(p =>
                    p.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
        }

        private static bool IsObsolete(IMethodSymbol method)
        {
            return method.GetAttributes().Any(a => KnownNames.IsAttributeClass(a.AttributeClass, ObsoleteAttribute));
        }
    }
}
