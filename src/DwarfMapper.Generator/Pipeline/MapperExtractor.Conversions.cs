// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using DwarfMapper.Generator.Core;
using DwarfMapper.Generator.Diagnostics;
using DwarfMapper.Generator.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace DwarfMapper.Generator.Pipeline
{
    internal static partial class MapperExtractor
    {
        /// <summary>
        ///     True when the source is a concrete, NON-SEALED class that at least one other type in
        ///     this compilation derives from — i.e. a member declared as this type can hold a subclass instance at
        ///     run time, whose extra members an auto-nested map would silently drop (DWARF071).
        ///     <para>
        ///         Deliberately narrow, to keep the Info actionable rather than ambient noise:
        ///     </para>
        ///     <list type="bullet">
        ///         <item>
        ///             <description>sealed source → the declared type IS the runtime type; nothing can be dropped;</description>
        ///         </item>
        ///         <item>
        ///             <description>abstract source → already a hard error, DWARF033; not this diagnostic's business;</description>
        ///         </item>
        ///         <item>
        ///             <description>
        ///                 no derived type anywhere in the compilation → the risk is theoretical. A type
        ///                 derived in a DOWNSTREAM assembly is not visible here, and warning on every non-sealed class on
        ///                 that basis would fire on essentially every DTO in existence.
        ///             </description>
        ///         </item>
        ///     </list>
        /// </summary>
        /// <summary>
        ///     Every type that is a base of some other type declared in this assembly, computed in ONE pass and
        ///     cached per <see cref="Compilation" />.
        ///     <para>
        ///         <see cref="HasDerivedTypesInCompilation" /> used to walk every type in the assembly on each call, and
        ///         its call site sits in per-MEMBER auto-nest resolution — before the nested-registry dedupes the pair —
        ///         so the full walk repeated for every member that reached that branch, not merely once per distinct
        ///         type pair. On a large assembly that is O(members x types) of pure re-derivation at compile time.
        ///     </para>
        ///     Keyed by a <see cref="ConditionalWeakTable{TKey,TValue}" /> so the entry (and the symbols it holds)
        ///     dies with the compilation — a plain static dictionary in a long-lived generator host would pin
        ///     symbols from every compilation it ever saw.
        /// </summary>
        private static readonly ConditionalWeakTable<Compilation, HashSet<ISymbol>> BaseTypesByCompilation = new();

        private static bool TryResolveConversion(
            ResolutionSettings settings,
            ITypeSymbol srcType,
            ITypeSymbol tgtType,
            string? useMethod,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> allMethods,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> autoCandidates,
            Dictionary<string, SynthesizedMethod> synthesized,
            LocationInfo? location,
            string targetName,
            List<DiagnosticInfo> diagnostics,
            out string? converterMethod,
            out NullHandling nullHandling,
            out bool converterNeedsCtx,
            out ConverterParameter? converterParameter,
            NestedMappingRegistry nestedRegistry,
            bool allowInterfaceSrc = false)
        {
            // The settings' values under the names this body has always used (round 31 T08).
            var compilation = settings.Compilation;
            var enumPolicy = settings.EnumPolicy;
            var nullStrategy = settings.NullStrategy;
            var autoNest = settings.Options.AutoNest;
            var nullAsNull = settings.Options.NullAsNull;
            var isPreserve = settings.Options.IsPreserve;
            var isSetNull = settings.Options.IsSetNull;
            var implicitConversions = settings.Options.ImplicitConversions;
            converterMethod = null;
            nullHandling = NullHandling.None;
            converterNeedsCtx = false;
            // The parameter of the DECLARED method a name was adopted from, set only where a declared name
            // becomes the converter (Use= and auto-adoption, below, and the nullable arms that adopt the inner pair's
            // converter). An overloaded name is a different method per parameter type, and neither the recursion-cycle
            // phase nor C# can tell which one a bare name meant — see ConverterParameter.
            converterParameter = null;

            // One bundle for the arms below. Five of the six read 19 or 20 of this method's parameters, so
            // passing them individually would give each arm a signature nobody could read. diagnostics and
            // synthesized stay OUT of it: they are sinks, not inputs -- see ConversionRequest.
            var req = new ConversionRequest(compilation,
                srcType,
                tgtType,
                useMethod,
                allMethods,
                autoCandidates,
                enumPolicy,
                nullStrategy,
                location,
                targetName,
                autoNest,
                nestedRegistry,
                nullAsNull,
                isPreserve,
                allowInterfaceSrc,
                isSetNull,
                implicitConversions,
                settings.ReservedConverters) { Place = settings.Place, WrittenAs = settings.WrittenAs, NullIsReplaced = settings.NullIsReplaced };

            if (useMethod is not null)
            {
                // Union conversions count here (round 35 T23): an explicit converter whose parameter is the union
                // receives a case-typed member the way a call written by hand would, and so may its result go
                // into a union member.
                var fitting = OverloadsTaking(compilation, allMethods, useMethod, srcType).FindAll(m => HasImplicitOrUnionConversion(compilation, m.ReturnType, tgtType));
                if (fitting.Count > 0)
                {
                    // B4 / DWARF032: Under Preserve mode, a Use= converter pointing to an
                    // arbitrary user function cannot participate in reference-identity tracking —
                    // the generator does not own its body and cannot thread DwarfRefContext into it.
                    // A shared/cyclic reference-type object routed through this method will be
                    // duplicated rather than de-duplicated, silently producing wrong topology.
                    // Only fire for REFERENCE-TYPE targets: scalars (int, Guid, enum, string, etc.)
                    // are never tracked by the identity map and Use= on a scalar is fine.
                    if (isPreserve && tgtType.IsReferenceType)
                    {
                        diagnostics.Add(new DiagnosticInfo(
                            DiagnosticDescriptors.ReferenceHandlingUseConverter,
                            location,
                            $"Member '{targetName}' is produced by a [MapProperty(Use = ...)] converter, so under ReferenceHandling=Preserve the " +
                            "mapper can't track its identity: the result won't be shared with other references to the same object, and a cycle " +
                            "passing through it won't be reconnected. Map it without naming a converter to keep identity."));
                        // Report the diagnostic AND return false so no silent wrong code is emitted.
                        return false;
                    }

                    // The overload closest to the value is meant, or where none is closest the only one that makes what the
                    // member holds. Two that do are not told apart here: C# refuses the call (CS0121).
                    var named = fitting[0];
                    converterMethod = nestedRegistry.CallTo(named.Name, named.ParamType, diagnostics);
                    converterParameter = new ConverterParameter(TypeNames.Identity(named.ParamType),
                        fitting.Count == 1 && nestedRegistry.SharesItsName(named.Name) ? CastFor(compilation, srcType, named.ParamType) : null);
                    return true;
                }

                diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.UseMethodInvalid, location, useMethod));
                return false;
            }

            // DWARF113: after Use= (an explicit converter is the remedy, and it is honoured above), before every
            // automatic path — each of which would treat a union as an ordinary struct.
            if (UnionRefusal(srcType, tgtType, targetName, compilation, false) is { } unionMessage)
            {
                diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.UnionTypeNotMapped, location, unionMessage));
                return false;
            }

            if (HandleDictionaryConversion(req, diagnostics, synthesized, ref converterMethod, ref converterNeedsCtx, out var byElements) ||
                HandleCollectionConversion(req, diagnostics, synthesized, ref converterMethod, ref converterNeedsCtx, out byElements))
            {
                ReportConverterOfTheWhole(req, diagnostics);
                return byElements;
            }

            // ── DWARF027: target is collection/dict-shaped but not in the supported taxonomy ──
            // Check this BEFORE the implicit-conversion / object-field-mapping fallbacks so the user
            // gets a loud diagnostic instead of a wrong (or silent) mapping.
            if (IsUnsupportedCollectionTarget(tgtType))
            {
                // There are no elements to map one by one, so a method of the user's is all that can make it. It is asked for
                // the pair as it is written, before a Nullable<T> is unwrapped: one that takes the null gets it.
                if (AdoptUserDeclaredConversion(req, diagnostics, out var maker, out nullHandling, out _) is { } made)
                {
                    (converterMethod, converterParameter) = maker;
                    return made;
                }

                diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.UnsupportedCollectionTarget,
                    location,
                    targetName));
                return false;
            }

            // A case type into its union member is the language's own union conversion, assigned directly (round 35
            // T23; UnionRefusal above let the pair through only where union mapping is on).
            if (HasImplicitOrUnionConversion(compilation, srcType, tgtType))
            {
                // Cross-category numeric (integer ↔ floating/decimal, e.g. int→double, int→float) is implicit
                // in C# but crosses kinds (and int→float / long→double silently lose precision). Same-category
                // widening (int→long, float→double) is NOT flagged. DWARF038: suggestion / strict-mode error.
                if (NumericConverter.IsCrossCategoryLossy(srcType, tgtType))
                {
                    EmitImplicitConversionDiag(diagnostics,
                        location,
                        targetName,
                        srcType,
                        tgtType,
                        "cross-category numeric",
                        implicitConversions,
                        true);
                }

                return true; // direct assignment
            }

            // User-provided auto-candidate methods (no Use= annotation, auto-matched by type), for the pair as it is written: before
            // a Nullable<T> on either side is unwrapped (round 37, V-01 and V-08), and before the built-in synthesized converters
            // (NumericConverter, ParsableConverter), so that a user method can intentionally shadow the built-in behavior. The search
            // itself is MethodFor - shared verbatim with the array/list blit gate, which has to ask the same question one arm earlier
            // (round 29 T0.2c), and with a query, which can call none of them.
            if (AdoptUserDeclaredConversion(req, diagnostics, out var declared, out nullHandling, out var mapStandsAside) is { } decided)
            {
                (converterMethod, converterParameter) = declared;
                return decided;
            }
            // A map that stands aside (PrefersSynthesizedObjectMap) leaves the pair to the auto-nest arm, which
            // synthesizes the private __DwarfMap_Obj_* form instead.

            // Nullable-value source into a target that CAN HOLD NULL: T? → U? (both Nullable<>) or T? → U?
            // (a nullable-annotated reference target) with a non-implicit inner T→U. Null-preserving
            // (null → null). Must come before the source-nullable branch so that a nullable source with a
            // synthesized inner conversion resolves to NullableProject rather than ThrowIfNull/ValueOrDefault.
            //
            // The gate used to demand BOTH sides be Nullable<T>, which made the lift depend on the DESTINATION'S
            // KIND rather than on whether it can hold the null: `S1? → D1?` lifted when D1 was a struct and threw
            // ("Source member 'X' was null") when D1 was a class or a record — an inconsistency no user can predict
            // from the types, and undocumented (the NullStrategy contract governs nullable-value source →
            // NON-nullable target). TASKS.md I7 / round 23 N2. Nullable-capable is deliberately annotation-strict
            // for references: an unannotated or oblivious reference target keeps the documented throw.
            //
            // What the three nullable arms take from the INNER pair is a method that is synthesized. A declared one that fits
            // it fits the pair as it is written too, and was found above, with the overload it is.
            if (HandleNullableCapableTarget(req, diagnostics, synthesized, ref converterMethod, ref nullHandling, out var nullableTargetResolved))
            {
                return nullableTargetResolved;
            }

            // Inner unresolved or has no converter (implicit, already caught above) — fall through.
            if (HandleNullableValueSource(req, diagnostics, synthesized, ref converterMethod, ref nullHandling, out var nullableSourceResolved))
            {
                return nullableSourceResolved;
            }

            // Target-nullable composition: non-Nullable<> src → T? (Nullable<> target).
            // The source is not a Nullable<T>, so resolve src→underlying and let the implicit T→T? lift do the
            // rest (valid C# assignment). A nullable-VALUE source is handled by the nullable-capable-target
            // branch above.
            //
            // The source may still be a possibly-null REFERENCE, and then the lift has to be explicit: the
            // converter is a synthesized nested mapper with a value-type return, which cannot answer null, so
            // it threw ("Cannot map a null 'S' to value-type 'D'.") on a null the Nullable<U> destination could
            // have held — I7's reverse genre, and the mirror of the kind-instead-of-capability confusion the
            // gate above had. NullableProjectRef makes the CALL SITE test for null first, which is the only
            // place that can: the helper's return type leaves it no way to express the answer.
            // TASKS.md I7 / round 23 N2.
            if (HandleTargetNullableComposition(req, diagnostics, synthesized, ref converterMethod, ref nullHandling, out var targetNullableResolved))
            {
                return targetNullableResolved;
            }

            // Integral↔integral narrowing / sign-change: emit CreateChecked (throws on overflow).
            // Must come after the implicit-conversion check (widening uses direct assign, not this)
            // and after user auto-candidates (user methods take precedence over built-in synthesis).
            // Enums have SpecialType.None — IsIntegral is false for them, so this never intercepts enums.
            var numericMethod = NumericConverter.TryCreate(srcType, tgtType, synthesized);
            if (numericMethod is not null)
            {
                converterMethod = numericMethod;
                // DWARF038: a non-implicit numeric conversion (narrowing / sign-change, via CreateChecked) is
                // a non-lossless basic-type conversion. Surface it as a suggestion (permissive) or a build
                // error (ImplicitConversions = false). Lossless widening uses the implicit/direct path above
                // and is never flagged.
                EmitImplicitConversionDiag(diagnostics,
                    location,
                    targetName,
                    srcType,
                    tgtType,
                    "numeric (narrowing/sign-change)",
                    implicitConversions,
                    true);
                return true;
            }

            // string↔T via IParsable<T>.Parse / IFormattable.ToString (InvariantCulture, loud on bad input).
            // Wired AFTER autoCandidates (explicit Use= and auto-conversion methods still win) and BEFORE
            // EnumConverter (enum↔string routes through EnumConverter's by-name switch; ParsableConverter
            // guards against enum operands explicitly).
            var parsableMethod = ParsableConverter.TryCreate(nestedRegistry.Place, srcType, tgtType, synthesized);
            if (parsableMethod is not null)
            {
                converterMethod = parsableMethod;
                nullHandling = NullGuardOf(srcType, tgtType);
                // DWARF038: string↔T parse/format is a non-lossless basic-type conversion → suggestion / error.
                EmitImplicitConversionDiag(diagnostics,
                    location,
                    targetName,
                    srcType,
                    tgtType,
                    "parse/format (string↔T)",
                    implicitConversions,
                    true);
                return true;
            }

            var enumMethod = EnumConverter.TryCreate(srcType,
                tgtType,
                enumPolicy,
                synthesized,
                location,
                targetName,
                diagnostics);
            if (enumMethod is not null)
            {
                converterMethod = enumMethod;
                return true;
            }

            // ── Auto-synthesized nested object mapper ─────────────────────────────
            // Placed LAST before DWARF005: only fires when nothing else resolved the pair.
            // Gate: autoNest=true AND both types are mappable named object types.
            if (HandleAutoNestedObjectMap(req, mapStandsAside, diagnostics, ref converterMethod, out var autoNestedResolved))
            {
                return autoNestedResolved;
            }

            // ── User-defined conversion operators (e.g. a strong-type's `implicit operator int`) ──────────
            // The built-in classifier above excludes user-defined conversions; honor them here, LAST, so nothing
            // else is overridden. Implicit operators convert silently (the author declared them safe); explicit
            // operators are potentially lossy → DWARF038 (or a build error under ImplicitConversions = false).
            // One that gives a Nullable<T> is asked for that: a cast to what it holds would throw for the null (round 37, C-22).
            var asWritten = req.WrittenAs is { } written && UserConversionConverter.GivesAnOptional(compilation, srcType, written.TgtType) ? written.TgtType : tgtType;
            var userConv =
                UserConversionConverter.TryCreate(compilation, srcType, asWritten, synthesized, out var userConvExplicit);
            if (userConv is not null)
            {
                converterMethod = userConv;
                nullHandling = UserConverterNullGuard(req, (userConv, null));
                if (userConvExplicit)
                {
                    EmitImplicitConversionDiag(diagnostics,
                        location,
                        targetName,
                        srcType,
                        asWritten,
                        "user-defined explicit conversion operator",
                        implicitConversions);
                }

                return true;
            }

            diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.NoImplicitConversion, location, targetName));
            return false;
        }

        /// <summary>
        ///     The arm that converts a pair with the one method of the user's that fits it: a map of the mapper, or a method written
        ///     by hand.
        /// </summary>
        /// <param name="req">the conversion request.</param>
        /// <param name="diagnostics">takes the refusal when more than one fits (DWARF013).</param>
        /// <param name="converter">the call, and the parameter of the method it was found for.</param>
        /// <param name="nullHandling">what the call does about a null.</param>
        /// <param name="mapStandsAside">whether a map fits and leaves the pair to the one synthesized for it.</param>
        /// <returns>whether the pair is converted, or <see langword="null" /> when this arm does not decide it.</returns>
        private static bool? AdoptUserDeclaredConversion(
            ConversionRequest req,
            List<DiagnosticInfo> diagnostics,
            out (string? Method, ConverterParameter? Parameter) converter,
            out NullHandling nullHandling,
            out bool mapStandsAside)
        {
            converter = default;
            nullHandling = NullHandling.None;
            mapStandsAside = false;
            var (pair, closest, ofANull) = MethodFor(req);
            if (closest.Count > 1)
            {
                diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.AmbiguousConversion,
                    req.Location,
                    req.TargetName,
                    MessageArg2: IsForExactly(pair, closest[0])
                        ? "; disambiguate with [MapProperty(Use = ...)]"
                        : ", none of them for exactly these; declare one that is, or name one with [MapProperty(Use = ...)]"));
                return false;
            }

            if (closest.Count == 0)
            {
                return null;
            }

            var hit = closest[0];
            if (PrefersSynthesizedObjectMap(pair, hit))
            {
                mapStandsAside = true;
                return null;
            }

            if (hit.IsMap)
            {
                diagnostics.AddRange(req.NestedRegistry.HooksPassedOver(Unwrapped(pair.SrcType), Unwrapped(pair.TgtType), (hit.Name, hit.ParamType, hit.ReturnType)).FindAll(d => !diagnostics.Contains(d)));
            }

            // It converts the pair whatever else has its name. C# would call the method closest to the value, and that can be one
            // that is another member's own, one that makes something else or takes something more, or the map the call is in.
            converter = (hit.IsMap ? hit.Name : req.NestedRegistry.CallTo(hit.Name, hit.ParamType, diagnostics),
                new ConverterParameter(TypeNames.Identity(hit.ParamType), req.NestedRegistry.SharesItsName(hit.Name) ? CastFor(req.Compilation, pair.SrcType, hit.ParamType) : null));
            nullHandling = ofANull ?? UserConverterNullGuard(req, converter);
            return true;
        }

        /// <summary>
        ///     What an argument of type <paramref name="given" /> is cast to so that of all methods of one name C# calls the one
        ///     whose parameter is <paramref name="parameter" />, or <see langword="null" /> when nothing can be closer to it: it
        ///     is of the parameter's own type.
        /// </summary>
        /// <remarks>
        ///     The cast says about a null what the parameter does. <c>(T)x</c> of an <c>x</c> that may be null is a warning
        ///     (CS8600), as handing it to such a parameter is; <c>(T?)x</c> is one for a parameter that takes no null (CS8604), whatever
        ///     <c>x</c> is; and a parameter without an annotation takes either.
        /// </remarks>
        private static string? CastFor(Compilation compilation, ITypeSymbol given, ITypeSymbol parameter)
        {
            var type = ResolvedAsWritten(compilation, parameter);
            return SymbolEqualityComparer.Default.Equals(type, given) ? null
                : type.IsReferenceType && type.NullableAnnotation != NullableAnnotation.NotAnnotated ? TypeNames.AdmittingNull(type)
                : TypeNames.Emitted(type);
        }

        /// <summary>
        ///     <paramref name="type" />, or <c>object</c> for <c>dynamic</c>: the same parameter, but an argument cast to
        ///     <c>dynamic</c> leaves the choice among the overloads to the run time, which goes by what the value is.
        /// </summary>
        private static ITypeSymbol ResolvedAsWritten(Compilation compilation, ITypeSymbol type)
        {
            return type.TypeKind == TypeKind.Dynamic ? compilation.ObjectType.WithNullableAnnotation(type.NullableAnnotation) : type;
        }

        /// <summary>
        ///     Names the method written by hand that converts a collection as a whole, where the elements are mapped one by one
        ///     (DWARF106).
        /// </summary>
        /// <remarks>
        ///     A method for one value is adopted by its signature and this one is not, because the same signature is that of a
        ///     convenience beside the mapper: <c>List&lt;Dto&gt; MapMany(IEnumerable&lt;S&gt; all) =&gt; all.Select(Map).ToList()</c>.
        ///     Adopted, the map would call itself through it, outside what cuts a cycle, shares an object and turns a null
        ///     collection into an empty one: mappers that work today, broken in a clean build (round 37 M-36). Nothing in a
        ///     signature tells the two apart, so the elements are mapped as they always were, and the method is named in case
        ///     it was meant. The pair a mapping method is declared for is not in doubt, and one that needs no conversion asks
        ///     no method, here as for one value.
        /// </remarks>
        private static void ReportConverterOfTheWhole(ConversionRequest req, List<DiagnosticInfo> diagnostics)
        {
            var written = req.WrittenAs ?? req;
            if (written.Place == PairPlace.Whole ||
                HasImplicitConversion(written.Compilation, written.SrcType, written.TgtType) ||
                WrittenByHandFor(written).Select(m => m.Name).FirstOrDefault() is not { } method)
            {
                return;
            }

            // What a method named with Use makes of a reference type is refused under Preserve (DWARF032): no way out there.
            var instead = written.Place == PairPlace.Member && !(written.IsPreserve && written.TgtType.IsReferenceType)
                ? $"; name it with Use in the [MapProperty] of '{written.TargetName}' to call it instead"
                : "";
            var (from, to) = TypeNames.PairInAMessage(written.SrcType, written.TgtType);
            diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.ConversionPassedOver,
                written.Location,
                $"A collection is mapped element by element, so '{method}', which converts '{from}' to '{to}' as a whole, is not called for '{written.TargetName}'{instead}"));
        }

        // ── What the resolver WOULD answer, asked without answering it ──────────────────────────────────
        // The three queries below are the chain's own predicates, lifted out of the arms that used to state
        // them inline. They exist because HandleCollectionConversion decides the array/list blit near the TOP
        // of this chain and has to know what the auto-candidate, auto-nest and user-operator arms — all far
        // below it — would say about the ELEMENT pair, before any of them has run and without their side
        // effects (a reserved nested pair, a synthesized helper, a diagnostic).
        // Lifted rather than restated: a second copy of "would a user method be adopted here?" is exactly the
        // drift that let the blit bypass a user converter in the first place. Round 29 T0.2c.

        /// <summary>
        ///     The method of the mapper that converts <c>req.SrcType → req.TgtType</c>, a map or one written by hand, asked for before
        ///     a <c>Nullable&lt;T&gt;</c> on either side is unwrapped.
        /// </summary>
        /// <param name="req">the conversion request describing the source and target types and the candidates.</param>
        /// <returns>
        ///     <c>Pair</c> is what is handed over and made: the pair as it is written, or for the value in an optional source.
        ///     <c>Closest</c> holds none where no method fits, one, or several that fit equally well — the arm's DWARF013 refusal,
        ///     reported by the caller that owns the decision rather than by this query. <c>OfANull</c> is what the call does about a
        ///     null, or <see langword="null" /> for a pair without a <c>Nullable&lt;T&gt;</c>, whose annotations say it
        ///     (<see cref="UserConverterNullGuard" />).
        /// </returns>
        /// <remarks>
        ///     What says that it takes a null gets it: a method written by hand whose parameter is a <c>Nullable&lt;T&gt;</c>, or a
        ///     reference with a <c>?</c>. One without an annotation says nothing, and never got one; a map throws for a null, whatever
        ///     its parameter says. Where none takes it, the value goes, and the null is answered here: it stays one where the target can
        ///     hold it. A <c>NullSubstitute</c> has answered for it already.
        ///     <para>
        ///         Where the value needs no conversion there is nothing but its null to ask about, so only a method for exactly the
        ///         optional type is asked: one that takes any object, or a wider number, would be handed every such member.
        ///     </para>
        ///     <para>
        ///         Two sources of user candidates: <c>AutoCandidates</c> (partial mapper methods, S → D object-level
        ///         mappers) and <c>AllMethods</c> (non-partial scalar converter helpers, e.g. <c>int Shrink(long v)</c>);
        ///         the second skips what the first already offered, so a partial mapper is not counted twice.
        ///     </para>
        ///     <para>
        ///         A method named by some <c>[MapProperty(Use = …)]</c> is RESERVED: the author dedicated it to
        ///         that one member, which is a statement of intent, not an offer of a general-purpose converter.
        ///         Without this guard it is also auto-adopted for every other member whose types happen to line up
        ///         — silently, with no diagnostic and a green build. Found migrating a real codebase: a
        ///         <c>string BuildDocumentId(Guid)</c> written for <c>Document.Id</c> (it prefixes a date) was also
        ///         applied to <c>Document.DispatchId</c>, a plain auto-matched Guid→string member, so every record
        ///         would have stored the decorated id in the plain field. An explicit <c>Use=</c> for THIS member
        ///         resolves at the top of the chain and is unaffected — only auto-adoption is blocked.
        ///     </para>
        /// </remarks>
        private static (ConversionRequest Pair, List<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType, bool IsMap)> Closest, NullHandling? OfANull) MethodFor(ConversionRequest req)
        {
            var isOptional = IsNullableValue(req.SrcType, out var inside);
            if (!isOptional && !IsNullableValue(req.TgtType, out _))
            {
                return (req, ClosestOf(req, ThoseThatConvert(req).ToList()), null);
            }

            var onlyItsNull = isOptional && HasImplicitConversion(req.Compilation, inside, req.TgtType);
            if (!req.NullIsReplaced && (isOptional || SourceMayBeNullRef(req.SrcType)))
            {
                var takingIt = ThoseThatConvert(req).Where(m => onlyItsNull ? SymbolEqualityComparer.Default.Equals(m.ParamType, req.SrcType) : TakesANull(m.ParamType)).ToList();
                if (ClosestOf(req, takingIt) is { Count: > 0 } closest && !closest.Exists(m => m.IsMap))
                {
                    return (req, closest, NullHandling.None);
                }
            }

            // A value, as what it holds is: Preserve and SetNull have nothing to keep of it.
            var value = req with { SrcType = inside, IsPreserve = false, IsSetNull = false };
            return (value,
                onlyItsNull ? [] : ClosestOf(value, ThoseThatConvert(value).ToList()),
                !isOptional ? SourceMayBeNullRef(req.SrcType) ? NullHandling.NullableProjectRef : NullHandling.None
                : TryGetNullableCapableTarget(req.TgtType, out _) ? NullHandling.NullableProject
                : req.NullStrategy == NullStrategy.SetDefault ? NullHandling.ValueOrDefault : NullHandling.ThrowIfNull);
        }

        /// <summary>Whether a method with a parameter of this type says that it takes a null.</summary>
        private static bool TakesANull(ITypeSymbol parameter)
        {
            return IsNullableValue(parameter, out _) || (parameter.IsReferenceType && parameter.NullableAnnotation == NullableAnnotation.Annotated);
        }

        /// <summary>
        ///     Those of <paramref name="fitting" /> that nothing is closer than: the ones for exactly the two types, whatever else fits, or
        ///     all of them. One for exactly the two types is the pair's own, and what C# would call: to take it is no choice that depends
        ///     on the order of the methods.
        /// </summary>
        private static List<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType, bool IsMap)> ClosestOf(
            ConversionRequest pair,
            List<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType, bool IsMap)> fitting)
        {
            var own = fitting.FindAll(m => IsForExactly(pair, m));
            return own.FindAll(m => SymbolEqualityComparer.Default.Equals(m.ReturnType, pair.TgtType)) is { Count: > 0 } asWritten ? asWritten
                : own.Count > 0 ? own
                : fitting;
        }

        /// <summary>The maps of the mapper and the methods written by hand that convert the pair, in this order.</summary>
        private static IEnumerable<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType, bool IsMap)> ThoseThatConvert(ConversionRequest req)
        {
            // For a type that hosts its maps these are the maps of its mapper. A name in a Use or a [MapConstructor] is that of
            // a method of the type, so it holds none of them back.
            foreach (var c in req.AutoCandidates)
                if (Fits(req.Compilation, c, req.SrcType, req.TgtType) &&
                    (req.NestedRegistry.CallsAnotherType || !req.ReservedConverters.Contains((c.Name, TypeNames.Identity(c.ParamType)))))
                {
                    yield return (c.Name, c.ParamType, c.ReturnType, true);
                }

            foreach (var m in WrittenByHandFor(req)) yield return (m.Name, m.ParamType, m.ReturnType, false);
        }

        /// <summary>
        ///     Whether a method takes and makes exactly the two types of the pair. What gives a <c>U</c> makes a <c>U?</c> as well as
        ///     anything can that is not declared to.
        /// </summary>
        private static bool IsForExactly(ConversionRequest req, (string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType, bool IsMap) method)
        {
            return SymbolEqualityComparer.Default.Equals(method.ParamType, req.SrcType) && SymbolEqualityComparer.Default.Equals(Unwrapped(method.ReturnType), Unwrapped(req.TgtType));
        }

        /// <summary>
        ///     The methods written by hand that convert the pair of <paramref name="req" /> as it is, but for those that a
        ///     <c>Use</c> or a <c>[MapConstructor]</c> names for something else.
        /// </summary>
        private static IEnumerable<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> WrittenByHandFor(ConversionRequest req)
        {
            foreach (var m in req.AllMethods)
            {
                // The maps of the mapper are in this list too. Those of a type that hosts its maps are no methods of it: its
                // own Map(Src) is another method than the one generated for the pair, and two that convert one pair are
                // ambiguous under any name.
                if (!req.NestedRegistry.CallsAnotherType && req.AutoCandidates.Any(ac => string.Equals(ac.Name, m.Name, StringComparison.Ordinal) && SymbolEqualityComparer.Default.Equals(ac.ParamType, m.ParamType) && SymbolEqualityComparer.Default.Equals(ac.ReturnType, m.ReturnType)))
                {
                    continue;
                }

                if (Fits(req.Compilation, m, req.SrcType, req.TgtType) && !req.ReservedConverters.Contains((m.Name, TypeNames.Identity(m.ParamType))))
                {
                    yield return m;
                }
            }
        }

        /// <summary>
        ///     True when the auto-candidate arm, having found <paramref name="found" />, hands the pair on to the
        ///     auto-nest arm instead of adopting it.
        /// </summary>
        /// <remarks>
        ///     Plan 19 C2b: under Preserve OR SetNull mode, a found auto-candidate that is a PUBLIC partial mapper
        ///     method (from <c>AutoCandidates</c>) with auto-nest enabled yields to the synthesized private
        ///     <c>__DwarfMap_Obj_*</c> form. Public methods don't accept the shared <c>DwarfRefContext</c> —
        ///     calling one from a collection/dict helper would create a fresh context, losing identity/depth/
        ///     on-stack state and looping forever on cycles. User-provided converter HELPERS (<c>AllMethods</c>,
        ///     not <c>AutoCandidates</c>) are always respected.
        ///     <para>
        ///         Only the map of exactly the pair does, whose synthesized form follows what it says. One that takes a base
        ///         type of the source, or makes a type derived from the target, is another pair's: a form synthesized for
        ///         this one knew nothing of it, so what it leaves out was mapped in these two modes (round 37 M-41). It is
        ///         called, with the shared context, through its depth companion.
        ///     </para>
        ///     <para>
        ///         A declared method is told from a helper by the list it was found in. By name, a
        ///         hand-written <c>InnerDto Map(Inner i)</c> beside the declared <c>partial BarDto Map(Bar b)</c> was
        ///         taken for the declared map and yielded too: its edge was mapped member by member and the user's
        ///         code never ran (HandWrittenConverterNamedLikeADeclaredMapTests).
        ///     </para>
        ///     <para>
        ///         The blit gate reads this too, and must: when the answer is yes the resolver's verdict is the
        ///         synthesized object map, which for a layout-identical pair is what the blit copies — so a pair
        ///         in this state is still blittable, and treating the found name as a user converter would have
        ///         cost every Preserve-mode collection of a declared struct pair its fast path for nothing.
        ///     </para>
        /// </remarks>
        private static bool PrefersSynthesizedObjectMap(ConversionRequest req, (string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType, bool IsMap) found)
        {
            // Round 35 T13: a [MapDerivedType] dispatch does NOT yield. The synthesized form maps the declared
            // types' members and cannot choose the destination type from the runtime type, so a Dog held as an
            // Animal came out as an AnimalDto. The dispatch is reached with the shared context all the same,
            // through its depth companion.
            // T15: nor does a [FlattenGraph] method, whose destination collection has no source member at all -
            // the synthesized form could only report it unmapped (DWARF001, advising an ignore that would have
            // emptied the list).
            return (req.IsPreserve || req.IsSetNull) &&
                   req.AutoNest &&
                   found.IsMap &&
                   IsForExactly(req, found) &&
                   req.TgtType is INamedTypeSymbol namedTgt &&
                   IsMappableObjectPair(req.Compilation, req.SrcType, namedTgt) &&
                   !req.NestedRegistry.ObjectMapSetsNothing(req.SrcType, namedTgt) &&
                   !req.NestedRegistry.KeepsDeclaredRoute(found.Name, found.ParamType);
        }

        /// <summary>
        ///     True when the class declares a partial mapping method <paramref name="name" /> taking exactly
        ///     <paramref name="paramType" /> whose body is not a member-by-member map of its two types: a
        ///     <c>[MapDerivedType]</c> dispatch, which chooses the destination type at run time, or a
        ///     <c>[FlattenGraph]</c> method, which fills a collection from a walk (with arms, when both are written:
        ///     Plan 22). A synthesized object map of the same pair cannot stand in for either.
        /// </summary>
        internal static bool IsDeclaredDispatchOrFlattenMethod(INamedTypeSymbol classSymbol, string name, ITypeSymbol paramType)
        {
            return DeclaredMaps(classSymbol, name, paramType).Any(m => ReadDerivedTypeAttributes(m).Count > 0 || ReadFlattenGraphAttributes(m).Count > 0);
        }

        /// <summary>
        ///     True when <see cref="HandleAutoNestedObjectMap" /> would CLAIM this pair — the condition that arm
        ///     opens with, shared so the blit gate can ask it without running it (and so the two cannot drift).
        /// </summary>
        private static bool AutoNestWouldClaim(ConversionRequest req)
        {
            return IsAutoNestedObjectPair(req) && !req.NestedRegistry.ObjectMapSetsNothing(req.SrcType, req.TgtType);
        }

        /// <summary>
        ///     The part of <see cref="AutoNestWouldClaim" /> that reads the types and the option alone: auto-nesting is on
        ///     and both sides are objects. A pair that passes this and fails that is a struct nothing can be set of, which
        ///     the resolver converts or refuses.
        /// </summary>
        private static bool IsAutoNestedObjectPair(ConversionRequest req)
        {
            return req.AutoNest &&
                   req.TgtType is INamedTypeSymbol namedTgt &&
                   IsMappableObjectPair(req.Compilation, req.SrcType, namedTgt, req.AllowInterfaceSrc);
        }

        /// <summary>
        ///     True when an object map could only ever give <paramref name="tgt" />'s default, whatever the source held: a
        ///     struct that holds something, has no member to write it through, and that the constructor selector builds with
        ///     no argument - <c>JsonElement</c>, <c>Half</c>, a readonly struct whose constructor is private. Such a struct
        ///     is a value to convert, as an enum or a number is (round 37, C-27: the map was <c>new JsonElement { }</c>, in
        ///     a clean build).
        /// </summary>
        /// <remarks>
        ///     Two things the user can write for the pair fill the struct all the same - <see cref="HasDeclaredFactory" />
        ///     and <see cref="AfterHookFills" /> - and each door asks for the ones its map runs. The selector is asked for
        ///     its answer, not re-derived: an explicit parameterless constructor wins over one with parameters. Two structs
        ///     have an answer of their own: a C# 15 union, which is built case by case through the constructors the compiler
        ///     gives it, and an <c>[InlineArray]</c>, which DWARF121 refuses by name.
        /// </remarks>
        private static bool OnlyDefaultCanBeBuilt(Compilation compilation, bool allowNonPublic, ITypeSymbol src, ITypeSymbol tgt)
        {
            return tgt is INamedTypeSymbol named &&
                   MemberFacts.IsUnwritableStruct(named, compilation, allowNonPublic) &&
                   !IsUnionType(named) &&
                   BlittableProof.InlineArrayLength(src) == 0 &&
                   BlittableProof.InlineArrayLength(named) == 0 &&
                   ConstructorSelector.Select(compilation,
                       named,
                       new List<DiagnosticInfo>(),
                       null,
                       out _,
                       allowNonPublic,
                       src) is { Parameters.Length: 0 };
        }

        /// <summary>
        ///     True when an <c>[AfterMap]</c> takes the destination of this pair by <c>ref</c>. For a struct it is the one
        ///     hook that can give it a value.
        /// </summary>
        private static bool AfterHookFills(MapperDeclarations decls, Compilation compilation, ITypeSymbol src, ITypeSymbol tgt)
        {
            return HooksFor(compilation, decls, src, tgt, null, new List<DiagnosticInfo>()).After.Any(h => h.TargetByRef);
        }

        /// <summary>
        ///     True when a <c>[MapConstructor]</c> names a factory for this pair and a <c>[GenerateMap]</c> declares the
        ///     pair, which is where the factory is read. One that names a pair nothing declares is DWARF056.
        /// </summary>
        private static bool HasDeclaredFactory(MapperDeclarations decls, ITypeSymbol src, ITypeSymbol tgt)
        {
            return IsGeneratedPair(decls, src, tgt) && AnyPairConstructor(decls.PairConstructors, src, tgt);
        }

        /// <summary>
        ///     Returns true when both <paramref name="src" /> and <paramref name="tgt" /> are named types
        ///     suitable for auto-nested-mapper synthesis. Excludes: scalars, enums, string, collection/
        ///     IEnumerable types, Nullable&lt;T&gt;, interfaces, abstract target types, and
        ///     abstract/interface source types (C2: those would silently drop derived-only members).
        ///     When <paramref name="allowInterfaceSrc" /> is <see langword="true" />, interface source types
        ///     are accepted (used by [MapDerivedType] arm resolution where the caller explicitly opts in).
        /// </summary>
        internal static bool IsMappableObjectPair(
            Compilation compilation,
            ITypeSymbol src,
            INamedTypeSymbol tgt,
            bool allowInterfaceSrc = false)
        {
            // Source must be a named type (class or struct/record, not array/pointer/etc.)
            if (src is not INamedTypeSymbol namedSrc)
            {
                return false;
            }

            // Source must be Class, Struct, or (when allowed) Interface.
            // Enums (TypeKind.Enum), delegates, arrays, etc. are always excluded.
            if (allowInterfaceSrc)
            {
                if (namedSrc.TypeKind != TypeKind.Class && namedSrc.TypeKind != TypeKind.Struct && namedSrc.TypeKind != TypeKind.Interface)
                {
                    return false;
                }
            }
            else
            {
                // Default: both must be Class or Struct (records are Class or Struct).
                // This also implicitly excludes enums (TypeKind.Enum), interfaces (TypeKind.Interface),
                // delegates, arrays, etc. — no separate enum guard needed.
                if (namedSrc.TypeKind != TypeKind.Class && namedSrc.TypeKind != TypeKind.Struct)
                {
                    return false;
                }
            }

            if (tgt.TypeKind != TypeKind.Class && tgt.TypeKind != TypeKind.Struct)
            {
                return false;
            }

            // Not scalar / special types (string, int, Guid, etc.)
            if (namedSrc.SpecialType != SpecialType.None || tgt.SpecialType != SpecialType.None)
            {
                return false;
            }

            // Not Nullable<T>
            if (namedSrc.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            {
                return false;
            }

            if (tgt.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            {
                return false;
            }

            // C2: abstract SOURCE type — auto-nest would silently drop derived members.
            // We return false here so the caller can emit DWARF033 when appropriate.
            // Exception: interface sources are allowed when allowInterfaceSrc=true (caller explicitly
            // opted in via [MapDerivedType] dispatch, which is safe because the user controls the arms).
            if (!allowInterfaceSrc && namedSrc.IsAbstract)
            {
                return false;
            }

            // Not an interface target (can't construct an interface)
            if (tgt.IsAbstract)
            {
                return false;
            }

            // Not an IEnumerable / collection / dictionary — REGARDLESS of class vs struct.
            // (Struct collections like ImmutableArray<T> must NOT be object-field-mapped; they belong to
            //  CollectionConverter/DictionaryConverter, or fall to DWARF005 until supported. string is
            //  already excluded above by the SpecialType.None check.)
            if (ImplementsIEnumerable(namedSrc))
            {
                return false;
            }

            if (ImplementsIEnumerable(tgt))
            {
                return false;
            }

            // Target must have a constructible constructor (ConstructorSelector-compatible).
            // We do a lightweight check: at least one accessible non-static constructor.
            if (!tgt.InstanceConstructors.Any(c =>
                    c.DeclaredAccessibility == Accessibility.Public && !c.IsStatic))
            {
                return false;
            }

            return true;
        }

        private static HashSet<ISymbol> BaseTypesInAssembly(Compilation compilation)
        {
            return BaseTypesByCompilation.GetValue(compilation,
                static c =>
                {
                    var set = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
                    foreach (var type in AllTypesIn(c.Assembly.GlobalNamespace))
                        for (var b = type.BaseType; b is not null; b = b.BaseType)
                            set.Add(b.OriginalDefinition);
                    return set;
                });
        }

        internal static bool HasDerivedTypesInCompilation(Compilation compilation, ITypeSymbol src)
        {
            if (src is not INamedTypeSymbol { TypeKind: TypeKind.Class } namedSrc)
            {
                return false;
            }

            if (namedSrc.IsSealed || namedSrc.IsAbstract)
            {
                return false;
            }

            if (namedSrc.SpecialType != SpecialType.None)
            {
                return false;
            }

            // "Something derives from namedSrc" — a type is never its own BaseType, so the self-comparison the old
            // loop had to make is structurally impossible here.
            return BaseTypesInAssembly(compilation).Contains(namedSrc.OriginalDefinition);
        }

        /// <summary>Every named type declared under <paramref name="root" />, nested types too. The ONE walk of an assembly.</summary>
        /// <remarks>
        ///     A type is asked for its nested types and not for its members, which makes a symbol of everything the type declares,
        ///     and this asks every type of the assembly, mapped or not (round 37).
        /// </remarks>
        internal static IEnumerable<INamedTypeSymbol> AllTypesIn(INamespaceOrTypeSymbol root)
        {
            foreach (var member in root is INamespaceSymbol space ? space.GetMembers() : root.GetTypeMembers())
                switch (member)
                {
                    case INamespaceSymbol ns:
                        foreach (var t in AllTypesIn(ns)) yield return t;
                        break;

                    case INamedTypeSymbol type:
                        yield return type;
                        foreach (var t in AllTypesIn(type)) yield return t;
                        break;
                }
        }

        internal static bool IsAbstractOrInterfaceAutoNestSource(
            Compilation compilation,
            ITypeSymbol src,
            INamedTypeSymbol tgt)
        {
            if (src is not INamedTypeSymbol namedSrc)
            {
                return false;
            }

            // Must pass all other IsMappableObjectPair gates except the IsAbstract-source check
            if (namedSrc.TypeKind != TypeKind.Class && namedSrc.TypeKind != TypeKind.Struct)
            {
                return false;
            }

            if (tgt.TypeKind != TypeKind.Class && tgt.TypeKind != TypeKind.Struct)
            {
                return false;
            }

            if (namedSrc.SpecialType != SpecialType.None || tgt.SpecialType != SpecialType.None)
            {
                return false;
            }

            if (namedSrc.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            {
                return false;
            }

            if (tgt.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            {
                return false;
            }

            if (tgt.IsAbstract)
            {
                return false;
            }

            if (ImplementsIEnumerable(namedSrc))
            {
                return false;
            }

            if (ImplementsIEnumerable(tgt))
            {
                return false;
            }

            if (!tgt.InstanceConstructors.Any(c => c.DeclaredAccessibility == Accessibility.Public && !c.IsStatic))
            {
                return false;
            }

            // The source is abstract (class abstract) or interface — this is the C2 trigger
            return namedSrc.IsAbstract;
        }

        /// <summary>
        ///     Returns true when <paramref name="type" /> implements <c>IEnumerable</c> (generic or non-generic),
        ///     which means it is a collection/sequence type that belongs to CollectionConverter/DictionaryConverter.
        /// </summary>
        internal static bool ImplementsIEnumerable(INamedTypeSymbol type)
        {
            // Fast checks: well-known collection / dict names (all supported + well-known unsupported)
            if (type.Name is "List" or "Array" or "HashSet" or "Dictionary"
                or "IEnumerable" or "ICollection" or "IList"
                or "IReadOnlyList" or "IReadOnlyCollection"
                or "ISet" or "IReadOnlySet"
                or "ImmutableArray" or "ImmutableList" or "IImmutableList"
                or "ImmutableHashSet" or "IImmutableSet"
                or "ImmutableDictionary" or "IImmutableDictionary"
                or "IDictionary" or "IReadOnlyDictionary"
                // well-known unsupported (DWARF027)
                or "SortedSet" or "SortedDictionary" or "SortedList"
                or "Queue" or "Stack" or "LinkedList"
                or "ConcurrentDictionary" or "ConcurrentQueue" or "ConcurrentStack" or "ConcurrentBag")
            {
                return true;
            }

            // Check whether the type or any of its interfaces is IEnumerable<T> or IEnumerable
            foreach (var iface in type.AllInterfaces)
            {
                if (iface.SpecialType == SpecialType.System_Collections_IEnumerable)
                {
                    return true;
                }

                if (iface.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        ///     Returns true when <paramref name="type" /> is collection-shaped (implements IEnumerable,
        ///     is not string, is not already handled by CollectionConverter or DictionaryConverter)
        ///     → should emit DWARF027 rather than DWARF005.
        /// </summary>
        internal static bool IsUnsupportedCollectionTarget(ITypeSymbol type)
        {
            if (type.SpecialType == SpecialType.System_String)
            {
                return false;
            }

            // Multi-dimensional array (not IArrayTypeSymbol with Rank > 1 check needed here)
            if (type is IArrayTypeSymbol arr && arr.Rank > 1)
            {
                return true;
            }

            if (type is not INamedTypeSymbol named)
            {
                return false;
            }

            // Check if it implements IEnumerable (non-string collection-shaped)
            foreach (var iface in named.AllInterfaces)
            {
                if (iface.SpecialType == SpecialType.System_Collections_IEnumerable)
                {
                    return true;
                }

                if (iface.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)
                {
                    return true;
                }
            }

            // Also check the type itself (IEnumerable<T> as named type)
            if (named.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)
            {
                return true;
            }

            return false;
        }

        /// <summary>
        ///     Every method name dedicated to a member by a <c>Use=</c> anywhere on this mapper — class-level
        ///     pair-scoped attributes and per-method ones alike.
        /// </summary>
        /// <remarks>
        ///     These are withheld from signature-based auto-adoption. Naming a converter for a member states
        ///     that it belongs to that member; it is not an offer to convert every pair of those types. The
        ///     scan is deliberately generic over the named argument rather than per-attribute-type, so it
        ///     covers <c>[MapProperty]</c>, <c>[MapValue]</c> and their generic pair-scoped forms uniformly,
        ///     and keeps working if another attribute gains a <c>Use=</c>.
        /// </remarks>
        /// <summary>
        ///     True when the symbol carries <c>[SuppressMessage(…, "DWARFxxx…")]</c> for the given id.
        /// </summary>
        /// <remarks>
        ///     Generator-reported diagnostics do not pass through Roslyn's pragma filtering, so
        ///     <c>#pragma warning disable</c> cannot reach them — that is a platform limitation, not something
        ///     this generator can fix. <c>[SuppressMessage]</c> however is an ordinary attribute the generator
        ///     can read, so honouring it restores an in-FILE escape hatch next to the deliberate code, instead
        ///     of forcing an <c>.editorconfig</c> entry that disables the rule for the whole project.
        ///     <para>
        ///         The checkId is matched by prefix because the conventional spelling carries a description
        ///         after a colon: <c>"DWARF076:Source and target are the same type"</c>.
        ///     </para>
        /// </remarks>
        private static bool HasSuppressMessage(ISymbol symbol, string diagnosticId)
        {
            foreach (var a in symbol.GetAttributes())
            {
                if (!string.Equals(KnownNames.AttributeSimpleName(a.AttributeClass), "SuppressMessageAttribute", StringComparison.Ordinal))
                {
                    continue;
                }

                if (a.ConstructorArguments.Length < 2)
                {
                    continue;
                }

                if (a.ConstructorArguments[1].Value is string checkId && (string.Equals(checkId, diagnosticId, StringComparison.Ordinal) || checkId.StartsWith(diagnosticId + ":", StringComparison.Ordinal)))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        ///     The methods the mapper names for one use of them, each by its name and the type it takes: the converter a <c>Use</c>
        ///     names for a member, and the factory a <c>[MapConstructor]</c> names for a pair. They are found once for the whole
        ///     mapper, because a method written for a member of one map must not be taken by another map either.
        /// </summary>
        /// <remarks>
        ///     A factory is held back for the same reason as a converter and with more force. It only constructs the target of its
        ///     pair, and the pair assigns the members after that. Taken for a converter of elements it gave objects with nothing
        ///     filled in, for a whole collection and with a green build.
        ///     <para>
        ///         Of overloads, the one that takes the value is meant (<see cref="OverloadsTaking" />). When nothing takes it, or the
        ///         path names no member, the directive is an error of its own, and all of them are held back.
        ///     </para>
        /// </remarks>
        /// <param name="named">What names a method: the method's name, the source type, and the path of the member in it.</param>
        /// <param name="allMethods">The mapper's own methods.</param>
        /// <param name="compilation">The compilation the types belong to.</param>
        /// <param name="allowNonPublic">Whether a path may go through a non-public member.</param>
        private static HashSet<(string Name, string ParameterType)> CollectReservedConverters(
            IEnumerable<(string Name, ITypeSymbol Source, string Path)> named,
            List<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> allMethods,
            Compilation compilation,
            bool allowNonPublic)
        {
            var reserved = new HashSet<(string Name, string ParameterType)>();
            foreach (var (name, source, path) in named)
            {
                var given = source;
                var meant = path.Length == 0 || TryResolveSourcePath(source, path, compilation, allowNonPublic, out given, out _, out _)
                    ? OverloadsTaking(compilation, allMethods, name, given)
                    : [];
                foreach (var m in meant.Count > 0 ? meant : allMethods.FindAll(m => string.Equals(m.Name, name, StringComparison.Ordinal)))
                {
                    reserved.Add((m.Name, TypeNames.Identity(m.ParamType)));
                }
            }

            return reserved;
        }

        /// <summary>
        ///     Everything on the mapper that names a method for itself, from the same readers the maps are built with: a
        ///     <c>[MapProperty(Use = ...)]</c> on a method, one for a pair on the class or in a <c>MapConfig</c> method, one on a
        ///     member of a type that hosts its own maps, and the factory of a pair. A <c>[MapValue]</c> names a method without a
        ///     parameter, which converts nothing.
        /// </summary>
        private static IEnumerable<(string Name, ITypeSymbol Source, string Path)> MethodsNamedForOneUse(
            INamedTypeSymbol classSymbol,
            List<PairProp> pairProps,
            List<PairConstructor> pairConstructors,
            List<(ITypeSymbol Src, ITypeSymbol Tgt)> pairs,
            Dictionary<int, HostPairDirectives> hostDirectives)
        {
            foreach (var method in classSymbol.GetMembers().OfType<IMethodSymbol>().Where(m => m.Parameters.Length > 0))
            foreach (var map in ReadExplicitMaps(method.GetAttributes()))
                if (map.Use is not null)
                {
                    yield return (map.Use, method.Parameters[0].Type, map.Source);
                }

            foreach (var prop in pairProps)
                if (prop.Use is not null)
                {
                    yield return (prop.Use, prop.Source, prop.SrcMember);
                }

            foreach (var host in hostDirectives)
            foreach (var map in host.Value.Own.Named.Concat(host.Value.Inherited.Named))
                if (map.Use is not null)
                {
                    yield return (map.Use, pairs[host.Key].Src, map.Source);
                }

            foreach (var factory in pairConstructors)
            {
                yield return (factory.Method, factory.Source, "");
            }
        }

        /// <summary>
        ///     The method called <paramref name="name" /> that a call with a <paramref name="given" /> goes to: of the overloads that
        ///     take it, the closest one, which is C#'s own choice. All that take it when none is closest.
        /// </summary>
        /// <remarks>
        ///     A <c>Use</c> asks this twice: which method converts the member, and which one is therefore that member's own. The first
        ///     was answered with the first one declared, so a map was worked out for a method C# does not call. The second was
        ///     answered with everything of that name, so a declared map lost its pair to a namesake (round 37, M-12 and M-17).
        /// </remarks>
        private static List<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> OverloadsTaking(
            Compilation compilation,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> methods,
            string name,
            ITypeSymbol given)
        {
            var taking = methods.Where(m => string.Equals(m.Name, name, StringComparison.Ordinal) && HasImplicitOrUnionConversion(compilation, given, m.ParamType)).ToList();
            var closest = taking.FindAll(m => taking.TrueForAll(other => HasImplicitOrUnionConversion(compilation, m.ParamType, other.ParamType)));
            return closest.Count > 0 ? closest : taking;
        }

        private static List<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> CollectMethods(
            INamedTypeSymbol classSymbol)
        {
            var methods = new List<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)>();
            foreach (var m in classSymbol.GetMembers().OfType<IMethodSymbol>())
                if (m.MethodKind == MethodKind.Ordinary && !m.ReturnsVoid && m.Parameters.Length == 1)
                {
                    methods.Add((m.Name, m.Parameters[0].Type, m.ReturnType));
                }

            return methods;
        }

        /// <summary>
        ///     Collects parameterless, non-void methods on the mapper — the candidate value providers for
        ///     <c>[MapValue(Use = nameof(...))]</c>. Returns <c>(Name, ReturnType)</c> pairs.
        /// </summary>
        private static List<(string Name, ITypeSymbol ReturnType)> CollectValueProviders(INamedTypeSymbol classSymbol)
        {
            var providers = new List<(string Name, ITypeSymbol ReturnType)>();
            foreach (var m in classSymbol.GetMembers().OfType<IMethodSymbol>())
                if (m.MethodKind == MethodKind.Ordinary && !m.ReturnsVoid && m.Parameters.Length == 0)
                {
                    providers.Add((m.Name, m.ReturnType));
                }

            return providers;
        }

        private static List<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> CollectMapperMethods(OwnMethods own)
        {
            var methods = new List<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)>();
            foreach (var m in own.Declaring.GetMembers().OfType<IMethodSymbol>())
                if (own.IsMap(m) &&
                    !m.ReturnsVoid &&
                    m.Parameters.Length == 1 &&
                    m.ReturnType is INamedTypeSymbol or IArrayTypeSymbol)
                {
                    methods.Add((m.Name, m.Parameters[0].Type, m.ReturnType));
                }

            return methods;
        }

        /// <summary>
        ///     Turns the class's <c>[GenerateMap&lt;S,T&gt;]</c> pairs into resolution candidates, so an element or
        ///     member of those types routes through the declared pair instead of a freshly synthesized mapper that
        ///     cannot see its configuration.
        /// </summary>
        /// <remarks>
        ///     A pair that a declared partial method already covers is skipped rather than added alongside it.
        ///     Seeding both would put two matching candidates in front of the ambiguity check and turn a shape
        ///     that is legal today — declare the pair, then declare a partial method for it — into a
        ///     <c>DWARF013</c>. The declared method wins, which is the same precedence the rest of resolution uses.
        /// </remarks>
        private static List<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> GeneratedPairCandidates(
            IReadOnlyList<(ITypeSymbol Src, ITypeSymbol Tgt)> genPairs,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> declared)
        {
            var candidates = new List<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)>();
            foreach (var (src, tgt) in genPairs)
            {
                var alreadyDeclared = false;
                foreach (var d in declared)
                    if (SymbolEqualityComparer.Default.Equals(d.ParamType, src) && SymbolEqualityComparer.Default.Equals(d.ReturnType, tgt))
                    {
                        alreadyDeclared = true;
                        break;
                    }

                // Also skip a pair we have already added: [GenerateMap] twice over the same types is a
                // duplicate, not an ambiguity, and it must not become one here.
                if (!alreadyDeclared)
                {
                    foreach (var c in candidates)
                        if (SymbolEqualityComparer.Default.Equals(c.ParamType, src) && SymbolEqualityComparer.Default.Equals(c.ReturnType, tgt))
                        {
                            alreadyDeclared = true;
                            break;
                        }
                }

                if (!alreadyDeclared)
                {
                    candidates.Add((GeneratedNames.PairMap, src, tgt));
                }
            }

            return candidates;
        }

        /// <summary>
        ///     The candidate lists for a map of a value, an enum or a collection, which is converted as a whole: without any
        ///     map of the mapper that fits the pair, the one being resolved among them. A method written by hand that fits it
        ///     stays: it converts whatever has no elements to map one by one.
        /// </summary>
        /// <remarks>
        ///     Such a pair finds ITSELF by signature: <c>[GenerateMap&lt;int, long&gt;]</c> would resolve its own <c>Map</c> as
        ///     its converter and emit <c>return Map(src);</c>, which compiles, reports nothing, and recurses until the stack
        ///     ends. Two maps of one enum under two names each found the other (round 37 E-15). And a map between other types
        ///     took the value through a conversion that changes it (round 37 C-32): beside <c>string Two(int)</c>, <c>string
        ///     One(char)</c> gave "97" for 'a'; beside <c>float Two(string)</c>, <c>double One(string)</c> gave what a float
        ///     can hold. What such a map does, this one does itself.
        ///     <para>
        ///         Only for the pair as a whole: the elements of a collection are resolved with the same lists, and go to
        ///         the maps declared for them.
        ///     </para>
        /// </remarks>
        private static (List<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> Methods, List<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> Maps) CandidatesForAWholePair(
            MapperDeclarations decls,
            Compilation compilation,
            ITypeSymbol src,
            ITypeSymbol tgt)
        {
            return (decls.AllMethods.Where(m => !Fits(compilation, m, src, tgt) || !DeclaredMaps(decls.ClassSymbol, m.Name, m.ParamType).Any()).ToList(),
                decls.MapperMethods.Where(m => !Fits(compilation, m, src, tgt)).ToList());
        }

        /// <summary>
        ///     The candidate list for an <paramref name="arm" /> of <paramref name="dispatch" />, minus the
        ///     <c>[MapDerivedType]</c> dispatches that could only hand its object back, the arm's own among them.
        /// </summary>
        /// <remarks>
        ///     A dispatching method matches every arm of its own by signature — a derived source converts to the declared
        ///     source type — so <c>[MapDerivedType&lt;AliasCommand, CommandOverviewDto&gt;]</c> on
        ///     <c>partial CommandOverviewDto ToDto(Command)</c> resolved to ToDto itself and emitted
        ///     <c>AliasCommand __s =&gt; ToDto(__s)</c>: a switch arm calling its own switch, in a clean build. Excluded,
        ///     the arm synthesizes a real AliasCommand → CommandOverviewDto mapper, which is what "map this derived type
        ///     differently" asked for. A map that builds the object stays, even one with the dispatch's own signature: a
        ///     dispatcher and its base arm are exactly that, and without the arm the pair had nowhere to resolve.
        ///     <para>
        ///         Another dispatch matches the same way, and each can be what the other's arm chooses (round 37 E-14):
        ///         <c>[MapDerivedType&lt;Dog, PetDto&gt;]</c> on both <c>PetDto One(IPet)</c> and <c>PetDto Two(IBark)</c>
        ///         is enough. So another dispatch is a candidate only when it is declared for the arm's own source type,
        ///         which is narrower than the type this one takes, or when every arm such an object can meet there has a
        ///         target more derived than the type this one returns. Neither can go on for ever, so no object comes back.
        ///         A dispatch with no arm for such an object is none either: all it could do is throw.
        ///     </para>
        ///     <para>
        ///         Only for the arm as a whole: when it maps a collection, the elements are resolved with the same list, and
        ///         an element is another object.
        ///     </para>
        /// </remarks>
        private static List<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> ExcludingDispatchesThatHandBack(
            List<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> candidates,
            INamedTypeSymbol classSymbol,
            Compilation compilation,
            (ITypeSymbol Source, ITypeSymbol Target) dispatch,
            (ITypeSymbol Source, ITypeSymbol Target) arm)
        {
            return candidates.Where(c => !Fits(compilation, c, arm.Source, arm.Target) ||
                                         DispatchArms(classSymbol, c.Name, c.ParamType) is not { Count: > 0 } arms ||
                                         TakesItOnward(c.ParamType, arms))
                             .ToList();

            bool Converts(ITypeSymbol from, ITypeSymbol to)
            {
                return HasImplicitConversion(compilation, from, to);
            }

            bool TakesItOnward(ITypeSymbol otherSource, List<(INamedTypeSymbol Src, INamedTypeSymbol Tgt, bool WrittenGeneric)> others)
            {
                if (SymbolEqualityComparer.Default.Equals(otherSource, arm.Source) && !Converts(dispatch.Source, otherSource))
                {
                    return true;
                }

                var met = others.Where(other => CanMeet(other.Src, others)).ToList();
                return met.Any(other => arm.Source.IsAbstract || Converts(arm.Source, other.Src)) && met.All(other => !Converts(dispatch.Target, other.Tgt));
            }

            // An object of the arm's source type can also be of any type that converts to or from it, or of an interface;
            // and it never reaches an arm behind a more derived one that takes every such object.
            bool CanMeet(INamedTypeSymbol type, List<(INamedTypeSymbol Src, INamedTypeSymbol Tgt, bool WrittenGeneric)> others)
            {
                return (Converts(arm.Source, type) || Converts(type, arm.Source) || arm.Source.TypeKind == TypeKind.Interface || type.TypeKind == TypeKind.Interface) &&
                       !others.Any(other => !SymbolEqualityComparer.Default.Equals(other.Src, type) && Converts(arm.Source, other.Src) && Converts(other.Src, type));
            }
        }

        /// <summary>
        ///     True when <paramref name="method" /> takes a <paramref name="src" /> and gives a <paramref name="tgt" />, each
        ///     as it is or by an implicit conversion: how a method of the mapper is adopted for a pair.
        /// </summary>
        private static bool Fits(Compilation compilation, (string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType) method, ITypeSymbol src, ITypeSymbol tgt)
        {
            return HasImplicitConversion(compilation, src, method.ParamType) && HasImplicitConversion(compilation, method.ReturnType, tgt);
        }

        /// <summary>The partial mapping methods the class declares under this name for exactly this parameter type.</summary>
        private static IEnumerable<IMethodSymbol> DeclaredMaps(INamedTypeSymbol classSymbol, string name, ITypeSymbol paramType)
        {
            return classSymbol.GetMembers(name)
                              .OfType<IMethodSymbol>()
                              .Where(m => !IsWrittenByHand(m) &&
                                          m.Parameters.Length == 1 &&
                                          SymbolEqualityComparer.Default.Equals(m.Parameters[0].Type, paramType));
        }

        /// <summary>
        ///     The arms of the declared <c>[MapDerivedType]</c> dispatch of this name and parameter type; none when it is a
        ///     map that builds its object, a <c>[FlattenGraph]</c> method (whose arms are for the nodes it walks), a method
        ///     written by hand, or a generated pair.
        /// </summary>
        private static List<(INamedTypeSymbol Src, INamedTypeSymbol Tgt, bool WrittenGeneric)> DispatchArms(INamedTypeSymbol classSymbol, string name, ITypeSymbol paramType)
        {
            return DeclaredMaps(classSymbol, name, paramType)
                   .Where(m => ReadFlattenGraphAttributes(m).Count == 0)
                   .SelectMany(ReadDerivedTypeAttributes)
                   .ToList();
        }

        /// <summary>
        ///     True when <paramref name="source" /> converts to <paramref name="target" /> implicitly, without a
        ///     user-defined operator and without a C# 15 union conversion (<see cref="IsUnionConversion" />).
        /// </summary>
        /// <remarks>
        ///     Round 35 T23. Every check this answers - hook matching, declared-method adoption, arm validation,
        ///     flattening - asks whether a value of one type already IS a value of another, which is what implicit
        ///     conversions meant before C# 15. A union conversion builds a new union around the value; counting it here
        ///     made a hook written for <c>Pet</c> match every <c>Cat</c> map too (measured: DWARF109 for each case pair of
        ///     a <c>ref</c> after-hook, and a by-value hook would have run twice inside a union map). The few places a
        ///     value really goes INTO a union slot ask <see cref="HasImplicitOrUnionConversion" />.
        /// </remarks>
        internal static bool HasImplicitConversion(Compilation compilation, ITypeSymbol source, ITypeSymbol target)
        {
            var conversion = ((CSharpCompilation)compilation).ClassifyConversion(source, target);
            return conversion.IsImplicit && !conversion.IsUserDefined && !IsUnionConversion(conversion);
        }

        private static bool IsNullableValue(ITypeSymbol type, out ITypeSymbol underlying)
        {
            if (type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            {
                underlying = named.TypeArguments[0];
                return true;
            }

            underlying = type;
            return false;
        }

        /// <summary>
        ///     <paramref name="destination" /> as it is declared when it is a <c>Nullable&lt;T&gt;</c>, else null: what every
        ///     site that builds a member passes as <see cref="MemberMap.LiftTargetFqn" />. A reference destination needs no
        ///     name, because <c>null</c> converts to a reference type before any operator is looked at.
        /// </summary>
        private static string? LiftTarget(ITypeSymbol destination)
        {
            return IsNullableValue(destination, out _)
                ? TypeNames.Declared(destination)
                : null;
        }

        /// <summary>
        ///     Returns true when <paramref name="type" /> is a destination that CAN HOLD NULL — either a
        ///     <c>Nullable&lt;U&gt;</c> or a nullable-annotated reference — and yields the type a converter must
        ///     produce (<c>U</c> for <c>Nullable&lt;U&gt;</c>; the un-annotated reference type otherwise).
        ///     <para>
        ///         This is the predicate that decides whether a nullable source may be LIFTED (null → null) rather
        ///         than unwrapped with <c>?? throw</c>. It asks the only question that matters — can the destination
        ///         store the null? — instead of the destination's KIND, which is what made the same member throw or
        ///         lift depending on whether the mirrored node happened to be a struct or a class (TASKS.md I7).
        ///     </para>
        ///     <para>
        ///         Annotation-strict on the reference side on purpose: an un-annotated (or oblivious) reference target
        ///         is a promise that it holds no null, and the documented <c>NullStrategy</c> contract — nullable
        ///         source into a non-nullable target throws, or takes the default — continues to govern it.
        ///     </para>
        /// </summary>
        private static bool TryGetNullableCapableTarget(ITypeSymbol type, out ITypeSymbol underlying)
        {
            if (IsNullableValue(type, out underlying))
            {
                return true;
            }

            if (IsNullableReferenceType(type))
            {
                // Hand the converter resolver the un-annotated form: the conversion S → D is the same question
                // whether or not the destination slot is annotated, and stripping it keeps converter matching
                // (which compares symbols) from depending on an annotation the resolver does not model.
                underlying = type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
                return true;
            }

            underlying = type;
            return false;
        }

        /// <summary>
        ///     True when <paramref name="type" /> - the destination of a create map - is a VALUE to convert and not an
        ///     object to construct: an enum or a built-in scalar (the primitives, <c>string</c>, <c>decimal</c>,
        ///     <c>DateTime</c>), with or without a <c>Nullable&lt;T&gt;</c> around it. Asked by both doors of the create
        ///     map, the declared method and <c>[GenerateMap]</c>, so that they cannot disagree again (round 35 T16).
        /// </summary>
        internal static bool IsValueLikeDestination(ITypeSymbol type)
        {
            var unwrapped = Unwrapped(type);
            return unwrapped.TypeKind == TypeKind.Enum || unwrapped.SpecialType != SpecialType.None;
        }

        /// <summary>
        ///     The DWARF117 message when the scalar pair <paramref name="what" /> declares cannot be emitted as
        ///     <c>return helper(value);</c>, else <see langword="null" />: a null to handle first
        ///     (<paramref name="nullHandling" />), or no helper at all (<paramref name="converter" /> is null - the
        ///     value is assigned as it is).
        /// </summary>
        internal static string? ScalarMapRefusal(ITypeSymbol srcType, ITypeSymbol tgtType, string what, string? converter, NullHandling nullHandling)
        {
            var pair = what + " maps '" + srcType.ToDisplayString() + "' to '" + tgtType.ToDisplayString() + "', ";
            if (nullHandling != NullHandling.None)
            {
                return pair + "and a null has to be handled before the value can be converted, which a map of the value " +
                       "itself does not do. Declare it between the non-nullable types and decide about null where it " +
                       "is called, or write the conversion as an ordinary method (not partial): the mapper calls it " +
                       "wherever the pair appears";
            }

            return converter is null
                ? pair + "which needs no conversion: the value is assigned as it is, so there is nothing to generate. " +
                  "Remove the declaration and assign the value directly"
                : null;
        }

        /// <summary>
        ///     True when a map of <paramref name="source" /> as a whole can only hand its null to a method of the user's that
        ///     may not take one, so that <see cref="ScalarMapRefusal" /> has to be asked. A helper of ours for a collection
        ///     answers the null itself, and a map checks a reference before it calls anything.
        /// </summary>
        private static bool LeavesTheNullOut(ITypeSymbol source, string? converter)
        {
            return IsNullableValue(source, out _) && !GeneratedNames.IsAnySynthesized(converter);
        }

        /// <summary>
        ///     <paramref name="t" /> without a <c>Nullable&lt;T&gt;</c> around it: the type the value-like test above and
        ///     the union refusals (<c>UnionSupport.cs</c>) judge.
        /// </summary>
        internal static ITypeSymbol Unwrapped(ITypeSymbol t)
        {
            return t is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n
                ? n.TypeArguments[0]
                : t;
        }

        /// <summary>
        ///     The type a collection arm takes a source for: what is in it, if it is a <c>Nullable&lt;T&gt;</c>. A collection that
        ///     is a struct is mapped like any other, with a <c>?</c> or without, and the null in it answered as that of a class
        ///     (round 37 C-35). The same type on both sides stays what it is, to be assigned as it is, where nothing in it can
        ///     change: an <c>ImmutableArray&lt;List&lt;int&gt;&gt;?</c> would hand over the source's own lists (C-38).
        /// </summary>
        private static ITypeSymbol CollectionIn(ITypeSymbol srcType, ITypeSymbol tgtType)
        {
            return IsNullableValue(srcType, out var collection) &&
                   (TypeNames.Emitted(srcType) != TypeNames.Emitted(tgtType) || ImmutabilityProof.Classify(collection, out _) != ImmutabilityVerdict.Proven)
                ? collection
                : srcType;
        }

        /// <summary>
        ///     <paramref name="req" /> for the collection in its source. A map of the pair itself has nothing to assign it to, so
        ///     there the same type on both sides is mapped as well.
        /// </summary>
        private static ConversionRequest OfTheCollectionInIt(ConversionRequest req)
        {
            return req with { SrcType = req.Place == PairPlace.Whole ? Unwrapped(req.SrcType) : CollectionIn(req.SrcType, req.TgtType) };
        }

        /// <summary>
        ///     Returns true when <paramref name="type" /> is a nullable reference type
        ///     (i.e. a reference type with <c>NullableAnnotation.Annotated</c>), e.g. <c>List&lt;int&gt;?</c>.
        ///     Used to decide whether AsNull semantics are safe for a given target field (A3).
        /// </summary>
        private static bool IsNullableReferenceType(ITypeSymbol type)
        {
            return type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.Annotated;
        }


        /// <summary>
        ///     True when a source member of this type may be null from the compiler's point of view — a
        ///     reference type that is nullable-annotated OR oblivious (<c>#nullable disable</c> context).
        ///     Drives the null-forgiving <c>!</c> at synthesized-converter call sites: only such sources can
        ///     trip CS8604 when the converter's parameter is non-nullable. Value types (enums, numerics,
        ///     <c>Nullable&lt;T&gt;</c>) and non-nullable references never need it, so the emitter omits the
        ///     otherwise-spurious <c>!</c> for them. <see cref="MemberMap.SourceIsNullableRef" />.
        /// </summary>
        private static bool SourceMayBeNullRef(ITypeSymbol type)
        {
            return type.IsReferenceType && type.NullableAnnotation != NullableAnnotation.NotAnnotated;
        }

        /// <summary>
        ///     True when a nullable-annotated REFERENCE source is being assigned to a NON-nullable reference
        ///     target — i.e. exactly the case in which the C# compiler raises CS8601 on the generated assignment.
        ///     Drives DWARF070 and the null-forgiving <c>!</c> that keeps CS8601 out of the generated file.
        ///     <para>
        ///         Deliberately strict on BOTH sides (<c>== Annotated</c> / <c>== NotAnnotated</c>) rather than the
        ///         looser <c>!= NotAnnotated</c> used by <see cref="SourceMayBeNullRef" />. NullableAnnotation has
        ///         three states, and the third — <c>None</c>, "oblivious", a type written in a <c>#nullable disable</c>
        ///         context — means the user opted out of nullable analysis. The compiler emits no CS8601 there, so
        ///         neither do we: an oblivious codebase would otherwise be flooded with warnings about a contract it
        ///         never opted into. This predicate tracks the compiler exactly.
        ///     </para>
        /// </summary>
        private static bool NullRefIntoNonNullableRef(ITypeSymbol srcType, ITypeSymbol tgtType)
        {
            return srcType.IsReferenceType && srcType.NullableAnnotation == NullableAnnotation.Annotated && tgtType.IsReferenceType && tgtType.NullableAnnotation == NullableAnnotation.NotAnnotated;
        }

        /// <summary>
        ///     True when a nullable-annotated reference source goes into a destination that cannot hold its null: a
        ///     non-nullable reference (<see cref="NullRefIntoNonNullableRef" />), or a value type other than
        ///     <c>Nullable&lt;T&gt;</c>. Only a converter reaches the second, which is why the direct assignment asks the
        ///     narrower question.
        /// </summary>
        private static bool NullRefTheDestinationCannotHold(ITypeSymbol srcType, ITypeSymbol tgtType)
        {
            return NullRefIntoNonNullableRef(srcType, tgtType) || (IsNullableReferenceType(srcType) && !TypeFacts.CanBeNull(tgtType));
        }

        /// <summary>
        ///     True when this member resolves to a <b>raw</b> assignment of a nullable reference into a
        ///     non-nullable one — the only shape that actually emits CS8601. A converter or a NullHandling
        ///     strategy means the emitter routes the value through something that deals with the null
        ///     (<c>Conv(src.X!)</c>, <c>src.X ?? throw</c>, …), so neither the <c>!</c> nor DWARF070 applies there.
        /// </summary>
        private static bool IsDirectNullRefAssign(
            string? converterMethod,
            NullHandling nullHandling,
            ITypeSymbol srcType,
            ITypeSymbol tgtType)
        {
            return converterMethod is null && nullHandling == NullHandling.None && NullRefIntoNonNullableRef(srcType, tgtType);
        }

        /// <summary>
        ///     True when <paramref name="converter" /> resolves to a USER-declared map/converter method, or to a conversion
        ///     operator of the user's, whose parameter is a non-nullable reference type. This is the fact the emitter's <c>IsSynthesized</c> proxy
        ///     stood in for: a synthesized nested mapper (<c>__DwarfMap_Obj_</c>) has a non-nullable parameter and
        ///     null-guards internally, so a nullable source argument is null-forgiven; a user-declared nested map
        ///     (<c>MapFlat(FlatSrc s)</c>) has the same non-nullable parameter but is invisible to
        ///     <c>IsSynthesized</c>, so its call was left as <c>MapFlat(s.Inner)</c> — CS8604. Looking the converter
        ///     up in the user's own method lists recovers the parameter nullability the proxy discarded.
        ///     <para>
        ///         A null-TOLERANT user converter (declared with a nullable parameter) returns false here, so it is never
        ///         forgiven and keeps receiving the null it was written to accept.
        ///     </para>
        /// </summary>
        private static bool ConverterParamIsNonNullableRef(
            (string? Name, ConverterParameter? Parameter) converter,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> autoCandidates,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> allMethods)
        {
            return GeneratedNames.IsUserConvForbiddingNull(converter.Name) ||
                   (FindConverter(converter, autoCandidates, allMethods) is { } m &&
                    m.ParamType.IsReferenceType && m.ParamType.NullableAnnotation == NullableAnnotation.NotAnnotated);
        }

        /// <summary>
        ///     The method in the mapper's lists that <paramref name="converter" /> is - the same name AND the parameter
        ///     type resolution adopted it for - or <see langword="null" /> for a synthesized converter or none.
        /// </summary>
        /// <remarks>
        ///     A name is not a method's identity: a hand-written converter may share its name with a declared map, and
        ///     the questions asked of a converter (does its parameter accept null, may its result be null) were answered
        ///     by whichever method of the name came first. A converter written to accept null was then never handed one,
        ///     and DWARF070 or DWARF107 named a converter that had neither problem
        ///     (HandWrittenConverterNamedLikeADeclaredMapTests). Two methods of one class cannot share both name and
        ///     parameter type, and the parameter type is spelled the way resolution records it.
        /// </remarks>
        private static (string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)? FindConverter(
            (string? Name, ConverterParameter? Parameter) converter,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> autoCandidates,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> allMethods)
        {
            foreach (var m in autoCandidates)
                if (IsConverter(m.Name, m.ParamType, converter))
                {
                    return m;
                }

            // By its name alone, which is not the whole call where a type hosts its maps (OwnMethods).
            var own = converter.Name is { } call ? Identifiers.MethodOf(call) : null;
            foreach (var m in allMethods)
                if (IsConverter(m.Name, m.ParamType, (own, converter.Parameter)))
                {
                    return m;
                }

            return null;
        }

        /// <summary>
        ///     True when the method <paramref name="name" />(<paramref name="paramType" />) is
        ///     <paramref name="converter" /> - see <see cref="FindConverter" />.
        /// </summary>
        private static bool IsConverter(string name, ITypeSymbol paramType, (string? Name, ConverterParameter? Parameter) converter)
        {
            var adoptedFor = converter.Parameter?.TypeFqn;
            return string.Equals(name, converter.Name, StringComparison.Ordinal) &&
                   string.Equals(TypeNames.Identity(paramType), adoptedFor, StringComparison.Ordinal);
        }

        /// <summary>
        ///     The null handling a <b>user-declared</b> converter's call site needs - a method's, or the type's own
        ///     conversion operator's - asked once where that converter
        ///     is chosen so that every edge which routes through <c>TryResolveConversion</c> — a member, a collection
        ///     element, a dictionary value, a flatten leaf — gets the same answer.
        ///     <para>
        ///         WHY THIS EXISTS. A synthesized nested mapper opens with <c>if (s is null) return null!;</c>: null in,
        ///         null out. A USER-declared map method that the auto-candidate arm adopts for the same edge opens with
        ///         <c>ArgumentNullException.ThrowIfNull(source)</c> — it is also a public entry point, and that guard is
        ///         its own contract. Whether a nested edge preserved a null or threw therefore depended on which of the
        ///         two the resolver happened to pick, which is not a fact any user can predict from the types. Worse,
        ///         the call site got the null-forgiving <c>!</c> only through <see cref="ForgiveNestedNullableArg" />,
        ///         which requires <see cref="NullRefIntoNonNullableRef" /> — a NON-nullable destination — while the
        ///         null-preserving lift (<see cref="NullHandling.NullableProjectRef" />) was only ever reached for a
        ///         <c>Nullable&lt;U&gt;</c> VALUE destination. A nullable reference into a nullable reference fell
        ///         between the two and was emitted bare: <c>CS8604</c> inside the consumer's <c>.g.cs</c>, where no
        ///         <c>#pragma</c>, <c>NoWarn</c> or <c>.editorconfig</c> reaches it.
        ///     </para>
        ///     <para>
        ///         Gated on the converter's parameter being a NON-nullable reference: a user converter declared to accept
        ///         null was written to handle it, and keeps receiving the null it asked for.
        ///     </para>
        /// </summary>
        private static NullHandling UserConverterNullGuard(ConversionRequest req, (string? Name, ConverterParameter? Parameter) converter)
        {
            return ConverterParamIsNonNullableRef(converter, req.AutoCandidates, req.AllMethods) ? NullGuardOf(req.SrcType, req.TgtType) : NullHandling.None;
        }

        /// <summary>
        ///     What the call of a method that takes no null does about one: a converter of the user, or the helper that parses a
        ///     text or writes one (round 37, V-07: it got the null, and a member that can hold one a NullReferenceException).
        ///     <para>
        ///         Three arms, and the third is deliberately NOT one:
        ///         <list type="bullet">
        ///             <item>
        ///                 <description>
        ///                     Destination can hold null (nullable-annotated reference) →
        ///                     <see cref="NullHandling.NullableProjectRef" />: <c>x is null ? null : Conv(x)</c>.
        ///                 </description>
        ///             </item>
        ///             <item>
        ///                 <description>
        ///                     Destination cannot, and the SOURCE is not nullable-annotated either →
        ///                     <see cref="NullHandling.NullableProjectRefForgiving" />. Both annotations claim the value
        ///                     cannot be null; a <c>Result&lt;T&gt;</c> whose <c>Fail</c> stores <c>default!</c> makes one
        ///                     of them false at run time, and mapping a failed result must not throw. Same lift, with the
        ///                     <c>!</c> that keeps CS8601 out of the generated file.
        ///                 </description>
        ///             </item>
        ///             <item>
        ///                 <description>
        ///                     Destination cannot, and the source IS nullable-annotated → <see cref="NullHandling.None" />.
        ///                     For a converter of the user that is the shape <c>DWARF070</c> already names against the
        ///                     user's own DTO, and <see cref="ForgiveNestedNullableArg" /> already forgives the argument;
        ///                     a text helper throws, as it does for a null that is meant for an <c>int</c>. Silently
        ///                     lifting it here would swallow the one case the mapper is supposed to be loud about.
        ///                 </description>
        ///             </item>
        ///         </list>
        ///     </para>
        ///     <para>
        ///         Value-type sources and destinations are excluded — a value source is never null, and a non-nullable value
        ///         destination cannot express the lifted null at all (those pairs are already answered by the
        ///         <c>Nullable&lt;&gt;</c> arms further up the chain).
        ///     </para>
        /// </summary>
        internal static NullHandling NullGuardOf(ITypeSymbol source, ITypeSymbol target)
        {
            if (!source.IsReferenceType || !target.IsReferenceType)
            {
                return NullHandling.None;
            }

            if (target.NullableAnnotation == NullableAnnotation.Annotated)
            {
                return NullHandling.NullableProjectRef;
            }

            return source.NullableAnnotation == NullableAnnotation.Annotated
                ? NullHandling.None
                : NullHandling.NullableProjectRefForgiving;
        }

        /// <summary>
        ///     The single decision for EVERY <see cref="MemberMap" /> construction site (auto-match member, explicit
        ///     [MapProperty], flatten, and both constructor-argument paths): does a nullable-reference source flowing
        ///     into a user-declared converter with a non-nullable parameter need null-forgiving, AND — coupled here so
        ///     no site can forgive without also signalling — does it warrant DWARF070? Gated on the DESTINATION being
        ///     non-nullable (<see cref="NullRefTheDestinationCannotHold" />): a nullable destination legitimately propagates
        ///     the null. Emits DWARF070 exactly when it returns true, so the emitter's <c>!</c> and the diagnostic can
        ///     never diverge across sites. Returning the flag is what the emitter reads via
        ///     <c>MemberMap.ConverterParamIsNonNullableRef</c>.
        ///     See docs/superpowers/specs/2026-07-25-nested-nullable-parameter.md.
        /// </summary>
        /// <summary>
        ///     What kind of thing carries the null that <c>DWARF070</c> is about. The diagnostic's remedies are
        ///     not the same for all of them, which is the whole reason this is an enum rather than a name:
        ///     <c>[MapProperty(NullSubstitute = …)]</c> and <c>SkipNullSourceMembers</c> reach a source MEMBER
        ///     and nothing else, so naming a mapping parameter or a collection element a "member" points the
        ///     reader at two levers that cannot touch their shape.
        /// </summary>
        private enum NullSourceKind
        {
            /// <summary>A member of the source type — the original and still the common case.</summary>
            SourceMember = 0,

            /// <summary>A Phase 5 mapping PARAMETER (round 29 task 2.7).</summary>
            MappingParameter = 1,

            /// <summary>
            ///     One ELEMENT of a mapped collection, span or async stream (round 29 task 2.9). The null is in
            ///     the source element type (<c>List&lt;Child?&gt;</c>); the destination that cannot hold it is the
            ///     destination ELEMENT type, not the member.
            /// </summary>
            CollectionElement = 2,

            /// <summary>
            ///     One VALUE of a mapped dictionary (round 29 task 2.9). Same shape as
            ///     <see cref="CollectionElement" />, named separately because a reader hunting
            ///     <c>Dictionary&lt;string, Child?&gt;</c> is not looking for the word "element".
            /// </summary>
            DictionaryValue = 3
        }

        /// <summary>
        ///     How <c>DWARF070</c> names the thing that carries the null. The diagnostic's <c>{0}</c> is this
        ///     whole phrase rather than a bare name, because the same descriptor now covers four kinds of thing:
        ///     a member of the source type, a Phase 5 mapping PARAMETER, a collection/span/stream ELEMENT and a
        ///     dictionary VALUE. Calling any of the last three a "member" is not a wording nit — it points the
        ///     reader at <c>[MapProperty(NullSubstitute = …)]</c> and <c>SkipNullSourceMembers</c>, none of which
        ///     can reach them.
        ///     <para>
        ///         The element and value spellings name the DESTINATION member the edge feeds rather than a source
        ///         member: at a collection or dictionary arm the only name in scope is
        ///         <c>ConversionRequest.TargetName</c>, and for a span/async-stream endpoint the destination is a
        ///         parameter or the return type, not a member at all — so the method's name is what locates it.
        ///     </para>
        /// </summary>
        private static string NullSourceLabel(string name, NullSourceKind kind = NullSourceKind.SourceMember)
        {
            return kind switch
            {
                NullSourceKind.MappingParameter => "Mapping parameter '" + name + "'",
                NullSourceKind.CollectionElement => "The source element mapped into '" + name + "'",
                NullSourceKind.DictionaryValue => "The source value mapped into '" + name + "'",
                _ => "Source member '" + name + "'"
            };
        }

        /// <summary>
        ///     How <c>DWARF107</c> names the destination the converter's nullable return is written into — the
        ///     mirror of <see cref="NullSourceLabel" />, and here rather than at the call sites for the same
        ///     reason: the two diagnostics describe the same edges from opposite ends and must not end up naming
        ///     the same edge differently.
        /// </summary>
        private static string NullTargetLabel(string name, NullSourceKind kind = NullSourceKind.SourceMember)
        {
            return kind switch
            {
                NullSourceKind.CollectionElement => "the element type of '" + name + "'",
                NullSourceKind.DictionaryValue => "the value type of '" + name + "'",
                _ => "destination member '" + name + "'"
            };
        }

        /// <summary>
        ///     True when <paramref name="converter" /> resolves to a USER-declared map/converter method, or to a conversion
        ///     operator of the user's, whose RETURN is a nullable-annotated reference type. The mirror of
        ///     <see cref="ConverterParamIsNonNullableRef" />, reading the third element of the same tuples, and the
        ///     fact <c>MemberMap</c> was missing entirely: it carried the argument side and nothing at all for the
        ///     result side, so <c>partial ChildDto? ToDto(Child c)</c> feeding a non-nullable <c>ChildDto Inner</c>
        ///     emitted <c>Inner = s.Inner is null ? null! : ToDto(s.Inner)</c> — the null ARM forgiven and the
        ///     CALL not, which is CS8601 in the consumer's .g.cs (round 29 task 2.8 concern 1).
        /// </summary>
        internal static bool ConverterReturnIsNullableRef(
            (string? Name, ConverterParameter? Parameter) converter,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> autoCandidates,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> allMethods)
        {
            return GeneratedNames.IsNullableUserConv(converter.Name) ||
                   (FindConverter(converter, autoCandidates, allMethods) is { } m &&
                    m.ReturnType.IsReferenceType && m.ReturnType.NullableAnnotation == NullableAnnotation.Annotated);
        }

        /// <summary>
        ///     The RETURN-side twin of <see cref="ForgiveNestedNullableArg" />, and coupled the same way: does the
        ///     converter's result need the null-forgiving <c>!</c>, AND — decided here so no site can forgive
        ///     without signalling — does it warrant <c>DWARF107</c>?
        ///     <para>
        ///         Gated on the DESTINATION being a non-nullable-annotated reference, exactly as
        ///         <see cref="NullRefIntoNonNullableRef" /> gates its own half. A nullable destination holds the
        ///         returned null legitimately and needs neither the <c>!</c> nor the warning; a <c>!</c> where none
        ///         is owed is noise in a file the reader cannot edit. The SOURCE is deliberately not consulted —
        ///         that is the whole distinction from DWARF070, and the shape that proves it is a wholly
        ///         non-nullable pair (<c>Child Inner</c> -> <c>ChildDto Inner</c>) whose converter returns
        ///         <c>ChildDto?</c>: nothing on the source side is nullable and CS8601 is emitted anyway.
        ///     </para>
        ///     <para>
        ///         Annotation-strict on the destination for the reason recorded on
        ///         <see cref="NullRefIntoNonNullableRef" />: an oblivious destination is code that opted out of
        ///         nullable analysis, the compiler says nothing there, and neither does this.
        ///     </para>
        /// </summary>
        private static bool ForgiveConverterNullableReturn(
            (string? Name, ConverterParameter? Parameter) converter,
            ITypeSymbol tgtType,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> autoCandidates,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> allMethods,
            string targetName,
            LocationInfo? location,
            List<DiagnosticInfo> diagnostics,
            NullSourceKind kind = NullSourceKind.SourceMember)
        {
            if (converter.Name is null)
            {
                return false;
            }

            var forgive = tgtType.IsReferenceType &&
                          tgtType.NullableAnnotation == NullableAnnotation.NotAnnotated &&
                          ConverterReturnIsNullableRef(converter, autoCandidates, allMethods);
            if (forgive)
            {
                diagnostics.Add(new DiagnosticInfo(
                    DiagnosticDescriptors.ConverterNullableReturnToNonNullableTarget,
                    location,
                    GeneratedNames.IsUserConv(converter.Name) ? "operator " + tgtType.ToDisplayString() + "?" : converter.Name,
                    MessageArg2: NullTargetLabel(targetName, kind)));
            }

            return forgive;
        }

        private static bool ForgiveNestedNullableArg(
            (string? Name, ConverterParameter? Parameter) converter,
            ITypeSymbol srcType,
            ITypeSymbol tgtType,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> autoCandidates,
            IReadOnlyList<(string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType)> allMethods,
            string sourceName,
            LocationInfo? location,
            List<DiagnosticInfo> diagnostics,
            NullSourceKind kind = NullSourceKind.SourceMember)
        {
            var forgive = NullRefTheDestinationCannotHold(srcType, tgtType) && ConverterParamIsNonNullableRef(converter, autoCandidates, allMethods);
            if (forgive)
            {
                // kind defaults to SourceMember and the member/flatten/constructor-argument callers take that
                // default, which is CORRECT rather than convenient: every one of them resolves a member, a
                // flatten leaf or a constructor argument of the SOURCE TYPE. The extra-parameter phase and the
                // four element edges (collection, dictionary value, span, async stream) each pass their own kind
                // explicitly, because their remedy is not the source-member one.
                diagnostics.Add(new DiagnosticInfo(
                    DiagnosticDescriptors.NullableRefSourceToNonNullableTarget,
                    location,
                    NullSourceLabel(sourceName, kind)));
            }

            return forgive;
        }

        // Enumeration lives in Core.MemberFacts so both engines share one implementation. These wrappers keep the
        // class model's existing (Name, Type) shape so its 31 call sites are untouched by the move.
        //
        // ISSUE-044: both parameters are REQUIRED on purpose. They used to default to (null, false), and twenty
        // call sites silently took that default — so those paths answered "which members can I read?" as if the
        // mapper had never opted into AllowNonPublic, producing false DWARF043/DWARF045/DWARF001 on legal code.
        // A required parameter turns "I forgot to thread the flag" from a silent wrong answer into a compile
        // error at the call site, which is the only version of this that stays fixed.
        private static IEnumerable<(string Name, ITypeSymbol Type)> ReadableMembers(
            ITypeSymbol type,
            Compilation? compilation,
            bool allowNonPublic)
        {
            foreach (var m in MemberFacts.Readable(type, compilation, allowNonPublic))
                yield return (m.Name, m.Type);
        }

        private static IEnumerable<(string Name, ITypeSymbol Type)> WritableMembers(
            ITypeSymbol type,
            Compilation? compilation,
            bool allowNonPublic)
        {
            foreach (var m in MemberFacts.Writable(type, compilation, allowNonPublic))
                yield return (m.Name, m.Type);
        }
    }
}
