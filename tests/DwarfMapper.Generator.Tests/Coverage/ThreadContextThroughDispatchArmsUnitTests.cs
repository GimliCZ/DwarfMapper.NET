// SPDX-License-Identifier: GPL-2.0-only

// Covers: MapperExtractor.MarkRecursionCapableCallers — a dispatch's arms: one already needing ctx is kept, the rest are threaded
using System;
using System.Collections.Generic;
using DwarfMapper.Generator.Collections;
using DwarfMapper.Generator.Model;
using DwarfMapper.Generator.Pipeline;
using Xunit;

// Unit tests for the arms of a dispatch in MapperExtractor.MarkRecursionCapableCallers (owner ruling 2026-09-13: extract,
// expose, test — no deletion). They were a pass of their own, ThreadContextThroughDispatchArms, which ran when the loop was
// done: what called the dispatch was never told that it takes the context (round 37, UN-03).
//
// Why no generator fixture reaches its "arm already needs ctx" arm: a [MapDerivedType] arm is resolved with
// TryResolveConversion's needsCtx, which is false for an object pair at that moment — Preserve and SetNull force the
// __DwarfMap_Obj_* helper recursion-capable only AFTER resolution, and this pass is what flags the arm. Probed with the
// Preserve auto-nested arm, the SetNull arm, a declared-method arm and overloaded dispatch names: every arm arrived
// unflagged. The arm stays as the idempotence guard its comment names ("previously patched"), and is pinned here.
namespace DwarfMapper.Generator.Tests.Coverage
{
    public class ThreadContextThroughDispatchArmsUnitTests
    {
        private static MapMethodModel Dispatch(string name, bool isPartial, params DerivedTypeArm[] arms) =>
            new(name, "public", "global::Demo.AnimalDto", "global::Demo.Animal", "a", true,
                EquatableArray.From(Array.Empty<MemberMap>()),
                EquatableArray.From(Array.Empty<HookCall>()),
                EquatableArray.From(Array.Empty<HookCall>()),
                false,
                "",
                IsPartial: isPartial,
                MaxDepth: 64,
                DerivedTypeArms: EquatableArray.From(arms));

        private static HashSet<string> Names(params string[] names) => new(names, StringComparer.Ordinal);

        private static MapMethodModel Run(MapMethodModel model, HashSet<string>? recursionCapable = null, HashSet<string>? selfRecursive = null)
        {
            var methods = new List<MapMethodModel> { model };
            Thread(methods, recursionCapable ?? Names(), selfRecursive ?? Names());
            return Assert.Single(methods);
        }

        private static void Thread(List<MapMethodModel> methods, HashSet<string> recursionCapable, HashSet<string> selfRecursive)
        {
            MapperExtractor.MarkRecursionCapableCallers(methods, new NestedMappingRegistry(), recursionCapable, selfRecursive, 128, new Dictionary<string, int>(StringComparer.Ordinal));
        }

        [Fact]
        public void An_arm_already_needing_ctx_is_kept_and_still_makes_the_dispatch_recursion_capable()
        {
            var arm = new DerivedTypeArm("global::Demo.Dog", "__DwarfMap_Obj_Dog", ConverterNeedsDepthCtx: true);

            var result = Run(Dispatch("Map", isPartial: true, arm));

            Assert.True(result.IsRecursionCapable);
            Assert.Equal(128, result.MaxDepth);
            Assert.Equal(arm, Assert.Single(result.DerivedTypeArms));
        }

        [Fact]
        public void A_recursion_capable_synthesized_arm_is_flagged_and_a_synthesized_dispatch_keeps_its_depth()
        {
            var result = Run(Dispatch("__DwarfMap_Obj_Animal", isPartial: false, new DerivedTypeArm("global::Demo.Dog", "__DwarfMap_Obj_Dog")),
                recursionCapable: Names("__DwarfMap_Obj_Dog"));

            Assert.True(result.IsRecursionCapable);
            Assert.Equal(64, result.MaxDepth);
            Assert.True(Assert.Single(result.DerivedTypeArms).ConverterNeedsDepthCtx);
        }

        [Fact]
        public void A_self_recursive_declared_arm_is_redirected_to_its_depth_companion()
        {
            var result = Run(Dispatch("Map", isPartial: true, new DerivedTypeArm("global::Demo.Dog", "ToDog")),
                selfRecursive: Names("ToDog"));

            var arm = Assert.Single(result.DerivedTypeArms);
            Assert.Equal("__DwarfMap_Depth_ToDog", arm.ConverterMethod);
            Assert.True(arm.ConverterNeedsDepthCtx);
        }

        /// <summary>The dispatch of a union member is called by the member, which may stand before it in the list.</summary>
        [Fact]
        public void What_calls_a_synthesized_dispatch_hands_it_the_context_its_arm_takes()
        {
            var methods = new List<MapMethodModel>
            {
                Dispatch("Map", isPartial: true) with
                {
                    Members = EquatableArray.From([new MemberMap("Pet", "Pet", "__DwarfMap_Obj_Pet")])
                },
                Dispatch("__DwarfMap_Obj_Pet", isPartial: false, new DerivedTypeArm("global::Demo.Dog", "ToDog"))
            };

            Thread(methods, Names(), Names("ToDog"));

            Assert.True(methods[0].IsRecursionCapable);
            Assert.True(methods[0].Members[0].ConverterNeedsDepthCtx);
            Assert.True(methods[1].IsRecursionCapable);
        }

        [Fact]
        public void An_arm_needing_nothing_and_a_method_with_no_arms_are_left_untouched()
        {
            var plain = Dispatch("Map", isPartial: true, new DerivedTypeArm("global::Demo.Dog", "ToDog"));
            var noArms = Dispatch("Other", isPartial: true);
            var methods = new List<MapMethodModel> { plain, noArms };

            Thread(methods, Names(), Names());

            Assert.Equal(plain, methods[0]);
            Assert.Equal(noArms, methods[1]);
        }
    }
}
