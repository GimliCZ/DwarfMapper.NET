// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Linq;
using DwarfMapper.Generator.Tests.Framework;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests.Golden
{
    /// <summary>
    ///     Proves each feature case EXERCISES the feature it is named for. A case that silently generates nothing
    ///     still yields a valid fingerprint, so once Task 6 pins it the gap becomes permanent and invisible — the
    ///     corpus would advertise coverage it does not have.
    /// </summary>
    public class GoldenFeatureCoverageTests
    {
        /// <summary>featureId -> a marker that can only appear if the feature actually fired.</summary>
        public static TheoryData<string, string> FeatureMarkers()
        {
            return new TheoryData<string, string>
            {
                {
                    "Basic", "X = a.X"
                },
                {
                    "UpdateInto", "void Update("
                },
                {
                    "Projection", "global::System.Linq.Queryable.Select("
                },
                {
                    "SpanMap", "for (int __i = 0; __i < src.Length; __i++)"
                },
                {
                    "SpanMapWiden", "global::System.Numerics.Vector.Widen(__v, out var __lo, out var __hi);"
                },
                {
                    "SpanMapBlit", "MemoryMarshal.Cast"
                },
                {
                    "AsyncStream", "await foreach"
                },
                {
                    "FlattenGraph", "__DwarfMap_FlattenGraph"
                },
                {
                    // Deliberately NOT __DwarfMap_FlattenGraph, which the homogeneous case also emits: the
                    // per-node DISPATCH helper is synthesized only when several concrete node types share a
                    // base, so it cannot appear unless the heterogeneous path actually ran. A marker both cases
                    // satisfy would advertise coverage this case does not add.
                    "HeteroFlattenGraph", "__DwarfMap_FlatNodeDispatch_"
                },
                {
                    // The ASSERTED share, and deliberately not the proven one. `Proven = a.Proven ?? …` is what
                    // the automatic path emits with no attribute in sight, so a marker matching it would pass
                    // whether [MapShare] was read or not. `Asserted` is an IReadOnlyList the proof refuses on
                    // principle: the only way that member reaches a bare assignment is the attribute firing.
                    "MapShare", "Asserted = a.Asserted ?? global::System.Array.Empty<global::Demo.Badge>()"
                },
                {
                    // The emitted ARITHMETIC, not the helper's name. A marker matching "__DwarfDense_" would
                    // pass on the helper existing at all; the subtraction is what the Offset argument decides,
                    // so this is the byte that moves if the directive's value is ever dropped on the way
                    // through.
                    "MapDenseEnumKeys", "switch (__kv.Key)"
                },
                {
                    "Flatten", "City = "
                },
                {
                    "ConstructorMapping", "new global::Demo.B("
                },
                {
                    "EnumByName", "Unmapped enum value"
                },
                {
                    "EnumByValue", ".CreateChecked("
                },
                {
                    "FlagsEnumFromString", "MemoryExtensions"
                },
                {
                    "NullStrategyThrow", "throw"
                },
                {
                    "NullStrategySetDefault", ".GetValueOrDefault()"
                },
                {
                    // The deferred guard on the nullable-REFERENCE member — the arm the corpus never took. Emitted
                    // only when ApplySkipNullSourceMembers ran to IsNullCapableSourceMember and marked the member;
                    // without the option the same member is a plain initializer assignment.
                    "SkipNullSourceMembers", "if (a.Name is not null) "
                },
                {
                    "PreserveReferences", "TryGetReference"
                },
                {
                    "DerivedTypes", "ADerived __s =>"
                },
                {
                    "Hooks", "After(a, __dwarf_target);"
                },
                {
                    "ReverseMap", "public void VerifyRoundTrip_ToB"
                },
                {
                    "CoLocatedGenerateMap", "partial class BMapper"
                },
                {
                    "RegistryBasic", "ToDto"
                },
                {
                    "RegistryCollection", "__DwarfMapColl_"
                },
                {
                    "RegistryRebuiltCollections", "HashSet<string>(src, src.Comparer);"
                },
                {
                    "RegistryNested", "__DwarfMapObj_"
                },
                {
                    "RegistryInheritedDestination", "Id = source.Id"
                },
                {
                    "RegistryInheritedSource", "Id = source.Id"
                },
                {
                    // The forgiving spelling only DWARFR15's edge produces: before it, this member was emitted bare.
                    "RegistryNullableIntoNonNullable", "Name = source.Name!,"
                },
                {
                    // The '!' AllowNull leaves in place: the statement drops the report, never the forgiveness.
                    "AllowNullMember", "Name = a.Name!,"
                },
                {
                    // Only the value null-handling #100's twin selects emits this text.
                    "DictionaryNullableValueIntoNonNullable", "\"Dictionary entry was null\""
                },
                {
                    // The declared clone is generated; the statement changes no byte, so the hash pins the rest.
                    "MapClone", "Copy("
                },
                {
                    // The guard is emitted; which member DWARF066 names is in the hash.
                    "WhenGuardDefaults", "IsReady("
                },
                {
                    // The guard is still emitted - KeepDefault drops the report, never the guard.
                    "KeepDefault", "IsReady("
                },
                {
                    // The skip guard around the converter call is what makes the dropped report true.
                    "SkipGuardedConverterArg", "is not null"
                },
                {
                    // The guard around the reference lift, with the lift's own `is null ? null :` arm gone: only the
                    // fixed emission writes the call as the whole value. Before round 36 this line repeated the test.
                    "SkipGuardedValues", "if (a.Lifted is not null) __dwarf_target.Lifted = ToChildDto(a.Lifted);"
                },
                {
                    // The lift the payload edge was missing. Deliberately the FORGIVING spelling: the plain
                    // `is null ? null :` arm is also reachable from several already-pinned shapes, whereas
                    // `is null ? null! :` can only be emitted by the arm where both ends are non-nullable-
                    // annotated and the converter is a user-declared map — the one this case exists for.
                    "NestedViaDeclaredMap", "is null ? null! : ToDto("
                },
                {
                    "WrapperMapPayloadEdge", "value: src.Value is null ? null : ToDto(src.Value)"
                },
                {
                    // The extra parameter read as a source ACCESS rather than handed over as a finished
                    // expression. `lifted is null ? null :` can only be emitted when the null-handling decision
                    // reaches the Phase 5 member — the whole of task 2.7's second defect — and `lifted` is a
                    // parameter name, so no source-member edge can produce this text by accident.
                    "NullableExtraParameter", "Lifted = lifted is null ? null : ToDto(lifted)"
                },
                {
                    // The '?' surviving into the implementing half of the user's partial. `Map(global::Demo.A? a)`
                    // cannot be produced by the annotation-stripping format that site used before, and the pair's
                    // typeof registration in the same run proves the OTHER string stayed unannotated.
                    "NullableSourceParameter", "Map(global::Demo.A? a)"
                },
                {
                    // The '?' surviving into the RETURN slot of the user's partial. The generic form is the one
                    // the compiler is loud about (CS8819 + CS8619), and `List<global::Demo.B?>` cannot be
                    // produced by the annotation-stripping format that slot used before task 2.8; the `new
                    // global::Demo.B` in the same file proves the identity string kept its own spelling.
                    "NullableReturnType", "public partial global::System.Collections.Generic.List<global::Demo.B?> Many("
                },
                {
                    // The async-stream element edge reading its null decision. The lift with the destination
                    // element cast is what the shared CollectionConverter.ElementExpr writes and what the
                    // hand-written `yield return Conv(__item)` could not produce at all.
                    "AsyncStreamNullableElement", "yield return (__item is null ? null : (global::Demo.ChildDto?)ToDto(__item))"
                },
                {
                    // The COLLECTION element forgiving a user-declared converter's argument. `ToDto(__item!)`
                    // could not be emitted before task 2.9 at all: the '!' was gated on IsSynthesized, which is
                    // false for a method the user declared, and no synthesized helper is ever spelled `ToDto`.
                    // The dictionary value in the same case proves the twin builder answers identically.
                    "ElementViaDeclaredMap", "ToDto(__item!)"
                },
                {
                    // The CALL's result forgiven, which nothing before task 2.9 could emit: the '!' after the
                    // closing paren exists only on the return-side arm, and the `Free` member in the same case
                    // (a nullable destination) proves it is not sprayed on every call.
                    "NullableReturnConverter", "Strict = a.Strict is null ? null! : ToDto(a.Strict)!"
                },
                {
                    // The SetNull update entering its own source. Before round 37 (E-08) an update-into method built a
                    // context with no mode and never put its root in it, so no update emitted this line under any mode.
                    // The Preserve twin in the same case registers the destination instead.
                    "UpdateIntoReferenceModes", "_ = __dwarf_ctx.TryEnterNode(f);"
                },
                {
                    // A named constructor argument written inside the SetNull guard of the public method, 16 spaces in
                    // (inside its `try`).
                    "SetNullConstructorArguments", "                id: n.Id,"
                },
                {
                    // The factory-built target gets its intermediate before the leaf is written.
                    "ConstructorFactoryUnflatten", "if (__dwarf_target.Address is null) __dwarf_target.Address = new "
                },
                {
                    // The create map's When member, written after construction inside the SetNull guard's `try`.
                    "SetNullDeferredMembers", "            if (Labelled(n)) __dwarf_target.Label = n.Label;"
                },
                {
                    // The nullable-value dictionary has its own helper: shared with the plain one, its parameter was
                    // the plain type.
                    "CollectionHelperPerNullableSource", "global::System.Collections.Generic.Dictionary<string, string?>? src"
                },
                {
                    // The nullable pair's own helper, its return type and its parameter both annotated.
                    "DenseEnumNullableValue", "global::Demo.Buf3<string?> __DwarfDense_"
                },
                {
                    // The lift's converted value cast to the destination, which no member was before round 37 (C-16).
                    "NullIntoNullableStruct", "Cost = s.Cost.HasValue ? (global::Demo.Price?)"
                },
                {
                    "OverloadedHooks", "Finish((global::Demo.Animal)s, (global::Demo.AnimalDto)__dwarf_target);"
                },
                {
                    "DispatchHooks", "if (s switch { global::Demo.Dog _ => false, _ => true }) Check(s);"
                },
                {
                    "PreservedHooks", "Finish(ref __dwarf_t);"
                },
                {
                    "SharedIdentity", "if (s switch { global::Demo.Dog _ => false, _ => true }) ctx.SetReferenceAs<global::Demo.AnimalDto>(s, __dwarf_target);"
                },
                {
                    "CopiedArguments", "Names: s.Names ?? global::System.Array.Empty<string>()"
                },
                {
                    // The ending of a helper that one map has for itself.
                    "HelpersOfOneMap", "_inside"
                },
                {
                    // Into the update's own destination, under the name its author gave it.
                    "UpdateAndFactoryHooks", "        Finish(s, d);"
                },
                {
                    // After the object was entered, inside the `try` that leaves it again.
                    "SetNullHooks", "            Check(n);"
                },
                {
                    "HeteroFlattenGraphIntoArray", "    private global::Demo.FsNodeDto[] __DwarfMap_FlattenGraphArr_"
                },
                {
                    // The dictionary's helper asked its parameter, a Nullable<T>, for the count.
                    "StructCollections", "Dictionary<string, int>(src.GetValueOrDefault().Count);"
                },
                {
                    // The walk from the list, beside the two from a node.
                    "SeveralWalks", "(global::System.Collections.Generic.IEnumerable<global::Demo.Node>? entry)"
                },
                {
                    "PreservedDictionaries", "ctx.SetReferenceAs<global::System.Collections.Generic.Dictionary<int, global::Demo.ItemDto>>(src, __r);"
                },
                {
                    "SetNullDictionaries", "(__kv.Value, ctx, depth + 1); }"
                }
            };
        }

        [Theory]
        [MemberData(nameof(FeatureMarkers))]
        public void Feature_case_generates_output_that_proves_the_feature_fired(string featureId, string marker)
        {
            var c = GoldenCorpus.Case("feat:" + featureId);
            var generator = GeneratorRegistry.All.Single(g => g.Name == c.GeneratorName);
            var run = GeneratorRunner.Run(generator.Create(), c.Source);
            var output = run.AllOutputsConcatenated;

            Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.False(string.IsNullOrWhiteSpace(output),
                $"Feature case '{featureId}' generated NOTHING. Pinned into the manifest it would pass forever " + "while covering nothing.");
            Assert.True(output.Contains(marker, StringComparison.Ordinal),
                $"Feature case '{featureId}' generated output that does not contain '{marker}', so the feature " + "did not fire. Fix the CASE SOURCE (check the attribute/signature shape against the existing " + "dedicated tests for that feature) — do not delete this assertion.\n\n--- generated ---\n" + output);
        }

        [Fact]
        public void Every_feature_case_in_the_corpus_has_a_marker()
        {
            // Otherwise a new feature case could be added and never proved to fire.
            var corpusIds = GoldenCorpus.Cases()
                .Where(c => c.Id.StartsWith("feat:", StringComparison.Ordinal))
                .Select(c => c.Id["feat:".Length..])
                .OrderBy(x => x, StringComparer.Ordinal)
                .ToList();

            var markered = FeatureMarkers().Select(row => (string)row[0])
                .OrderBy(x => x, StringComparer.Ordinal).ToList();

            Assert.True(corpusIds.SequenceEqual(markered, StringComparer.Ordinal),
                "Feature cases and markers are out of sync.\n  corpus:  " + string.Join(", ", corpusIds) + "\n  markers: " + string.Join(", ", markered));
        }
    }
}
