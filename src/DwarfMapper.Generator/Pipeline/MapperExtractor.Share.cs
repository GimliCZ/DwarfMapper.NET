// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;
using DwarfMapper.Generator.Diagnostics;
using DwarfMapper.Generator.Model;
using Microsoft.CodeAnalysis;

namespace DwarfMapper.Generator.Pipeline
{
    internal static partial class MapperExtractor
    {
        /// <summary>
        ///     What <see cref="TryPlanShare" /> decided for one member: share it, or copy it as before.
        /// </summary>
        /// <param name="EmptyFallback">
        ///     The allocation-free empty value the share's guard falls back to; see
        ///     <see cref="Model.MemberMap.ShareEmptyFallback" />. Null where there is no guard, because the destination keeps the null.
        /// </param>
        /// <param name="GuardsDefault">
        ///     Whether the guard is written as <c>.IsDefault ? … : …</c> rather than <c>?? …</c>.
        /// </param>
        private readonly record struct SharePlan(string? EmptyFallback, bool GuardsDefault);

        /// <summary>
        ///     Settles a value whose directive says how it is copied: as the bytes of an array (<c>[Reinterpret]</c>), into the slots
        ///     of an inline array (<c>[MapDenseEnumKeys]</c>), or not at all (<c>[MapShare]</c>, and without a directive what is
        ///     proven immutable). One rule for every place a value comes from, and for a constructor's argument as for a member.
        /// </summary>
        /// <param name="copies">What the directives say, and what it takes to follow them.</param>
        /// <param name="member">The name the directives give the target, and where its value is read.</param>
        /// <param name="from">The type of that value.</param>
        /// <param name="to">The type of what takes it.</param>
        /// <param name="modifier">
        ///     What a <c>[MapProperty]</c> does to the value or to the assignment, or <see langword="null" />. None of the three can be
        ///     followed beside it: each hands the value over without another step, so the modifier would be dropped.
        /// </param>
        /// <param name="copied">The member with the way it is copied; <see langword="null" /> when no directive is followed.</param>
        /// <returns>True when the value is settled, copied or refused; false when it takes the ordinary conversion.</returns>
        /// <remarks>
        ///     Asked BEFORE the conversion is resolved. That would synthesize a helper nothing then calls, and every helper in the
        ///     table is written. Round 37 (M-01, M-23, M-29): each pass had some of these blocks or none, so a directive was dropped
        ///     without a word beside a <c>[MapProperty]</c>, for an argument, for a flattened member and for a mapping parameter.
        /// </remarks>
        private static bool TryCopyAsDirected(
            CopyRequest copies,
            MemberMap member,
            ITypeSymbol from,
            ITypeSymbol to,
            string? modifier,
            out MemberMap? copied)
        {
            copied = null;
            var name = member.TargetName;
            if (modifier is not null)
            {
                // Standing aside for the modifier is right; standing aside silently would leave a directive somebody wrote doing
                // nothing. What is shared without a directive falls through to the copy, and there is nothing to say about it.
                foreach (var (descriptor, directive, nature) in copies.Naming(name))
                    copies.Refuse(descriptor, directive, name,
                        $"also carries a [MapProperty] that modifies its assignment ({modifier}); {nature}, so the two cannot both apply — remove one of them");
                return false;
            }

            // Where two of them name the member the first one here is followed, and ReportCopiesOfNothing refuses the other. All three
            // answer a null themselves, so a nullable source needs no word here.
            if (copies.Reinterpreted.Contains(name))
            {
                // [Reinterpret] lets the caller assert the field CORRESPONDENCE the by-name proof cannot verify. It does NOT let
                // them assert that the bytes line up, because a mismatched pair does not fail loudly: MemoryMarshal.Cast<int, long>
                // halves the span length, so the copy fills half the destination and zeroes the rest. Whether an element holds
                // references is asked of one side only: the proof answers for a pair of which one side does.
                if (from is not IArrayTypeSymbol fromArray ||
                    to is not IArrayTypeSymbol toArray ||
                    !fromArray.ElementType.IsUnmanagedType ||
                    !BlittableProof.SameBytesIgnoringNames(fromArray.ElementType, toArray.ElementType))
                {
                    copies.Refuse(DiagnosticDescriptors.ReinterpretInvalid, "[Reinterpret]", name,
                        "must map an array to an array of an unmanaged (blittable) element type that is laid out the same — for example int[] → " +
                        "uint[]. Arrays of reference types, or of structs that contain references, can't be reinterpreted.");
                    return true;
                }

                // DWARF106 (round 29, T0.2c review fix 3). Everywhere else the blit yields to a conversion the user wrote;
                // [Reinterpret] names THIS member while an adopted converter is ambient, so it is honoured, and the bypass is
                // reported, naming what is not being called and how to get it called.
                ReportReinterpretBypass(copies, name, fromArray.ElementType, toArray.ElementType);
                var copy = CollectionConverter.SynthesizeBlit(copies.Synthesized, from, fromArray.ElementType, toArray.ElementType);
                copies.NestedRegistry.RecordBlockCopy(copy, fromArray.ElementType, toArray.ElementType);
                copied = member with { ConverterMethod = copy };
                return true;
            }

            if (copies.Dense.TryGetValue(name, out var offset))
            {
                // A refusal is an error, so it settles the member too: the ordinary conversion would only add an unrelated report.
                if (TryPlanDense(from, to, offset, copies.Synthesized, copies.Location, name, copies.Diagnostics, out var fill))
                {
                    copied = member with { ConverterMethod = fill };
                }

                return true;
            }

            if (!TryPlanShare(from, to, copies.Settings.Options.NullAsNull, copies.Shared.Contains(name), copies.Location, name, copies.Diagnostics, out var share))
            {
                return false;
            }

            copied = member with { ShareEmptyFallback = share.EmptyFallback, SourceGuardsOnDefault = share.GuardsDefault };
            return true;
        }

        /// <summary>The same for a member, which is added to the map when it is copied so (<see cref="TryCopyAsDirected" />).</summary>
        private static bool CopiesAsDirected(MemberRequest req, MemberAccumulators acc, MemberMap member, ITypeSymbol from, ITypeSymbol to, string? modifier)
        {
            var settled = TryCopyAsDirected(req.Copies(acc), member, from, to, modifier, out var copied);
            if (copied is not null)
            {
                acc.Result.Add(copied);
            }

            return settled;
        }

        /// <summary>
        ///     Reports each directive about the copy of a member that <see cref="TryCopyAsDirected" /> does not get to follow: nothing of
        ///     the source is copied into the member, or another directive says how. A name that is no member is a typo, and one that
        ///     copies in silence is worse than a build break.
        /// </summary>
        private static void ReportCopiesOfNothing(MemberRequest req, MemberLookups lookups, MemberAccumulators acc)
        {
            var copies = req.Copies(acc);
            foreach (var name in copies.Reinterpreted.Union(copies.Dense.Keys, StringComparer.Ordinal).Union(copies.Shared, StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal))
                if (req.Ignores.Contains(name))
                {
                    foreach (var (_, directive, _) in copies.Naming(name))
                        acc.Diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.IgnoreExplicitConflict, req.Location, name, MessageArg2: directive));
                }
                else if (WhyNothingIsCopied(req, lookups, acc, name) is { } why)
                {
                    copies.RefuseAll(name, why);
                }
                else
                {
                    var named = copies.Naming(name).ToList();
                    foreach (var (descriptor, directive, _) in named.Skip(1))
                        copies.Refuse(descriptor, directive, name, $"is also named by {named[0].Directive}, and a value is copied in one way only — remove one of them");
                }
        }

        /// <summary>
        ///     Why nothing is copied into the member <paramref name="name" />, or <see langword="null" /> when something is: a member a
        ///     constructor sets was judged with the constructor's arguments.
        /// </summary>
        private static string? WhyNothingIsCopied(MemberRequest req, MemberLookups lookups, MemberAccumulators acc, string name)
        {
            var writable = lookups.WritableByName.ContainsKey(name);
            // That set has the parameters' own names as well; a directive has to give the member's.
            if (IsAssignedByConstructorOnly(req.ConsumedCtorParams, req.RequiredMustInitialize, name) &&
                (writable || ReadOnlyMembers(req.TargetType, req.Compilation, req.Options.AllowNonPublic).Any(m => StringComparer.Ordinal.Equals(m.Name, name))))
            {
                return !req.BuiltByFactory
                    ? null
                    : $"is set by the [MapConstructor] factory that builds '{req.TargetType.ToDisplayString()}', so nothing of the source is copied into it — remove the directive, or make " +
                      "the member one the factory leaves to the map: with an ordinary setter, and not required";
            }

            if (req.MapValues.Any(v => StringComparer.Ordinal.Equals(v.Target, name)))
            {
                return "is also assigned by [MapValue], which supplies the value outright; nothing of the source is left to copy — remove one of them";
            }

            if (!writable)
            {
                return $"does not name a writable destination member of '{req.TargetType.ToDisplayString()}'";
            }

            return acc.Result.Any(m => m.TargetName.StartsWith(name + ".", StringComparison.Ordinal))
                ? "is put together from the values mapped into it, so there is no one value to copy — remove the directive"
                : null;
        }

        /// <summary>
        ///     Decides whether a member may be assigned by REFERENCE instead of routed through the collection or
        ///     dictionary helper that copies it.
        ///     <para>
        ///         <b>The proof is the whole feature.</b> Sharing a mutable object couples two graphs the consumer
        ///         believes are independent, and nothing reports that afterwards — the failure class the DWARF103
        ///         code fix exists to refuse. So the automatic path shares only what
        ///         <see cref="ImmutabilityProof" /> answers <see cref="ImmutabilityVerdict.Proven" /> for, and an
        ///         explicit <c>[MapShare]</c> extends that to
        ///         <see cref="ImmutabilityVerdict.Unprovable" /> — the caller's assertion about a shape the proof
        ///         cannot see through, exactly as <c>[Reinterpret]</c> asserts a layout the blit proof declines —
        ///         while <see cref="ImmutabilityVerdict.Mutable" /> is refused with <c>DWARF104</c> in both modes,
        ///         because no assertion can make a settable member unsettable.
        ///     </para>
        ///     <para>
        ///         <b>Why the element pair needs no separate customization gate here, unlike the blit.</b> The blit
        ///         at chain position 2 had to ask (round 29 T0.2c) because it replaced an element LOOP that would
        ///         have called a user conversion or applied a pair-scoped directive. This cannot: it fires only
        ///         when the two member types are IDENTICAL, which makes the element pair identical too, and an
        ///         identical element pair resolves through <c>HasImplicitConversion</c> to a direct assignment
        ///         before <c>FindUserDeclaredConversion</c> is ever consulted. The helper being replaced is
        ///         therefore already a bulk copy with no per-element mapping in it —
        ///         <c>new List&lt;Badge&gt;(src)</c>, <c>ImmutableList.CreateRange(src)</c> — so there is nothing
        ///         for the share to bypass. Stated rather than assumed, because "a fast path that silently skipped
        ///         a declared conversion" is this round's most expensive finding.
        ///     </para>
        /// </summary>
        /// <param name="srcType">The source member's type.</param>
        /// <param name="tgtType">The destination member's type.</param>
        /// <param name="nullAsNull">The mapper's <c>NullCollectionStrategy.AsNull</c> setting.</param>
        /// <param name="forced">True when the caller wrote <c>[MapShare]</c> for this member.</param>
        /// <param name="location">Where to report a refusal.</param>
        /// <param name="targetName">The destination member's name, for the refusal message.</param>
        /// <param name="diagnostics">Refusal sink. Written only when <paramref name="forced" />.</param>
        /// <param name="plan">The share, when one was decided.</param>
        /// <returns>True when the member should be shared and the conversion resolver skipped entirely.</returns>
        private static bool TryPlanShare(
            ITypeSymbol srcType,
            ITypeSymbol tgtType,
            bool nullAsNull,
            bool forced,
            LocationInfo? location,
            string targetName,
            List<DiagnosticInfo> diagnostics,
            out SharePlan plan)
        {
            plan = default;

            // Same type on both sides is not a convenience — it is what makes "assign the reference" a MAPPING
            // rather than a conversion. SymbolEqualityComparer.Default ignores nullable ANNOTATIONS, which is
            // right: `List<Badge>?` and `List<Badge>` are the same storage, and the guard below answers the null.
            if (!SymbolEqualityComparer.Default.Equals(srcType, tgtType))
            {
                if (forced)
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.ShareInvalid,
                        location,
                        $"[MapShare] member '{targetName}' maps '{srcType.ToDisplayString()}' to " +
                        $"'{tgtType.ToDisplayString()}'; a reference can only be shared when the two sides are the " +
                        "same type, because sharing performs no conversion at all",
                        MemberName: targetName));
                }

                return false;
            }

            // An ImmutableArray<T>? is judged by the array in it (round 37 C-38).
            var keepsItsNull = IsNullableValue(tgtType, out _);
            srcType = Unwrapped(srcType);
            tgtType = Unwrapped(tgtType);

            // Not a collection or dictionary member: the resolver already assigns it directly (an identity
            // conversion is implicit, and HasImplicitConversion is consulted before the auto-nest arm), so
            // there is no helper to remove and no guard to write. A [MapShare] here is honoured by the code
            // that was already going to be emitted, which is why it is not a diagnostic.
            //
            // ASKED BEFORE Classify, and the order is the fix to a message that lied. With the proof first,
            // [MapShare("Child")] on a same-type MUTABLE class reported "sharing would alias mutable state" —
            // about a member the generator raw-assigns by default, and goes on raw-assigning the moment the
            // attribute is deleted. The refusal was true of nothing: there was no copy to refuse.
            if (!CollectionConverter.TryResolve(srcType, tgtType, out _, out _, out _) &&
                !DictionaryConverter.TryResolve(srcType, tgtType, out _, out _, out _, out _, out _))
            {
                return false;
            }

            // ...but only at the TOP level. The same comparer ignores the annotations of the type ARGUMENTS too, and
            // there they are a contract: `ImmutableList<string?>` may hold null where `ImmutableList<string>` says it
            // does not. The copying helper checks that element by element and throws; a shared reference would hand
            // the nulls through unchecked, and the assignment itself is CS8619 in a file the consumer cannot edit.
            // Round 33, from the fast-path axis audit. Refused in both modes, like the proof below.
            if (TypeArgumentNullabilityConflicts(srcType, tgtType))
            {
                if (forced)
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.ShareInvalid,
                        location,
                        $"[MapShare] member '{targetName}' maps '{srcType.ToDisplayString()}' to " +
                        $"'{tgtType.ToDisplayString()}', whose elements differ in nullability; a shared reference " +
                        "would pass every element through unchecked, where the copying helper checks each one",
                        MemberName: targetName));
                }

                return false;
            }

            var verdict = ImmutabilityProof.Classify(tgtType, out var reason);
            if (verdict == ImmutabilityVerdict.Mutable)
            {
                // Refused in BOTH modes. The automatic path is silent about it (a refusal costs a copy, which is
                // what every member got yesterday); the explicit one is not, because the caller asked.
                if (forced)
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.ShareInvalid,
                        location,
                        $"[MapShare] member '{targetName}' is not immutable: sharing would alias mutable state — " +
                        reason,
                        MemberName: targetName));
                }

                return false;
            }

            if (!forced && verdict != ImmutabilityVerdict.Proven)
            {
                return false;
            }

            // Its null is an answer in either mode, and no guard is written to turn it into another.
            if (keepsItsNull)
            {
                return true;
            }

            // AsNull hands a null source through to the destination; the share's guard turns it into an empty
            // collection. Those are different answers, so the share stands aside wherever the option is in
            // force — checked ONCE, ahead of the shape analysis, and not per shape. An earlier draft asked
            // `shape.NullAsNull` off the COLLECTION resolution only, which left a same-type
            // ImmutableDictionary sharing under AsNull while the dictionary helper it replaced returned null:
            // a divergence visible only to a caller who had opted into the option, which is the worst place
            // for one. Refusing here costs a copy on a path that asked for different null semantics anyway.
            if (nullAsNull)
            {
                if (forced)
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.ShareInvalid,
                        location,
                        $"[MapShare] member '{targetName}' is mapped under NullCollectionStrategy.AsNull, whose " +
                        "null-preserving contract the share does not implement — the share answers a null source " +
                        "with an empty collection; remove [MapShare] or map this member under the default AsEmpty",
                        MemberName: targetName));
                }

                return false;
            }

            var empty = ImmutabilityProof.TryEmptyExpression(tgtType);
            if (empty is null)
            {
                if (forced)
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.ShareInvalid,
                        location,
                        $"[MapShare] member '{targetName}' has no allocation-free empty value ('{tgtType.ToDisplayString()}' " +
                        "exposes no static Empty and is not a read-only sequence interface), so the share could not " +
                        "reproduce what the copying helper returns for a null source without allocating",
                        MemberName: targetName));
                }

                return false;
            }

            plan = new SharePlan(empty, ImmutabilityProof.GuardsOnDefault(tgtType));
            return true;
        }

        /// <summary>
        ///     Whether a type argument, at any depth, is annotated nullable on one side and not-nullable on the other -
        ///     the mismatch the compiler reports as CS8619. An oblivious argument (no annotation context) conflicts
        ///     with nothing, as it does not for the compiler. The two types are already equal ignoring annotations,
        ///     so their type arguments line up.
        /// </summary>
        private static bool TypeArgumentNullabilityConflicts(ITypeSymbol srcType, ITypeSymbol tgtType)
        {
            if (srcType is not INamedTypeSymbol src || tgtType is not INamedTypeSymbol tgt)
            {
                return false;
            }

            for (var i = 0; i < src.TypeArguments.Length; i++)
            {
                var annotations = (src.TypeArguments[i].NullableAnnotation, tgt.TypeArguments[i].NullableAnnotation);
                if (annotations is (NullableAnnotation.Annotated, NullableAnnotation.NotAnnotated)
                        or (NullableAnnotation.NotAnnotated, NullableAnnotation.Annotated) ||
                    TypeArgumentNullabilityConflicts(src.TypeArguments[i], tgt.TypeArguments[i]))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
