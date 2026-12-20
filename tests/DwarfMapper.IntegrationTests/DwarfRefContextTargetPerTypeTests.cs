// SPDX-License-Identifier: GPL-2.0-only

using System;
using Xunit;

namespace DwarfMapper.IntegrationTests
{
    /// <summary>
    ///     Direct pins for the <see cref="DwarfRefContext" /> identity map's typed contract (round 36 B4): every target
    ///     registered for a source is kept (the latest in the map itself, earlier ones beside it), and a typed lookup
    ///     returns the latest one of the asked type. Before it, the
    ///     map held one target per source and every generated lookup cast that target to its own type, so a source
    ///     mapped to two target types threw <c>InvalidCastException</c>; the generated-code half is
    ///     <c>PreserveSourceMappedToSeveralTargetTypesTests</c> in Generator.Tests. Each test here asserts a sentence of
    ///     the XML contract of <c>TryGetReference&lt;TTarget&gt;</c>, <c>TryGetReference</c> or <c>SetReference</c>.
    /// </summary>
    public sealed class DwarfRefContextTargetPerTypeTests
    {
        [Fact]
        public void A_source_mapped_to_two_types_keeps_a_target_of_each_and_finds_neither_for_a_third()
        {
            var ctx = new DwarfRefContext(10, true);
            var source = new object();
            var dto = new Dto();
            var reference = new Ref();

            ctx.SetReference(source, dto);
            Assert.False(ctx.TryGetReference<Ref>(source, out _), "The source's only target is a Dto: a lookup for a Ref must miss, so the caller maps one, instead of being handed the Dto.");
            ctx.SetReference(source, reference);

            Assert.True(ctx.TryGetReference<Dto>(source, out var foundDto));
            Assert.Same(dto, foundDto);
            Assert.True(ctx.TryGetReference<Ref>(source, out var foundRef));
            Assert.Same(reference, foundRef);
            Assert.False(ctx.TryGetReference<string>(source, out _), "No target of a third type was registered, so the lookup must miss and the caller map it.");
            Assert.False(ctx.TryGetReference<Dto>(new object(), out _), "A source never registered has no target of any type.");

            // A third type: the first target is now two registrations back, and must still be there.
            var list = new System.Collections.Generic.List<int>();
            ctx.SetReference(source, list);
            Assert.True(ctx.TryGetReference<Dto>(source, out var firstStill));
            Assert.Same(dto, firstStill);
            Assert.True(ctx.TryGetReference<Ref>(source, out var secondStill));
            Assert.Same(reference, secondStill);
            Assert.True(ctx.TryGetReference<System.Collections.Generic.List<int>>(source, out var third));
            Assert.Same(list, third);
        }

        [Fact]
        public void The_latest_target_of_a_type_wins_alone_or_beside_another_type()
        {
            var ctx = new DwarfRefContext(10, true);
            var alone = new object();
            var first = new Dto();
            var second = new Dto();
            ctx.SetReference(alone, first);
            ctx.SetReference(alone, second);
            Assert.True(ctx.TryGetReference<Dto>(alone, out var found));
            Assert.Same(second, found);

            var shared = new object();
            var reference = new Ref();
            var laterRef = new Ref();
            var laterDto = new Dto();
            ctx.SetReference(shared, first);
            ctx.SetReference(shared, reference);
            ctx.SetReference(shared, laterRef);
            ctx.SetReference(shared, laterDto);
            Assert.True(ctx.TryGetReference<Ref>(shared, out var foundRef));
            Assert.Same(laterRef, foundRef);
            Assert.True(ctx.TryGetReference<Dto>(shared, out var foundDto));
            Assert.Same(laterDto, foundDto);
        }

        [Fact]
        public void A_base_type_lookup_finds_a_derived_target_alone_or_after_an_unrelated_one()
        {
            var ctx = new DwarfRefContext(10, true);
            var alone = new object();
            var derived = new DerivedDto();
            ctx.SetReference(alone, derived);
            Assert.True(ctx.TryGetReference<Dto>(alone, out var found), "A polymorphic dispatch asks for its base type and must find the derived target its arm registered.");
            Assert.Same(derived, found);

            var mixed = new object();
            ctx.SetReference(mixed, new Ref());
            ctx.SetReference(mixed, derived);
            Assert.True(ctx.TryGetReference<Dto>(mixed, out var foundInSet));
            Assert.Same(derived, foundInSet);
        }

        [Fact]
        public void The_latest_assignable_target_wins_whichever_of_a_type_and_its_subtype_came_first()
        {
            // A constructor argument is mapped before its target exists, so a derived target of the same source can be
            // registered first; the target registered after it is then the latest, and wins.
            var ctx = new DwarfRefContext(10, true);
            var derivedFirst = new object();
            var derived = new DerivedDto();
            var exact = new Dto();
            ctx.SetReference(derivedFirst, derived);
            ctx.SetReference(derivedFirst, exact);
            Assert.True(ctx.TryGetReference<Dto>(derivedFirst, out var found));
            Assert.Same(exact, found);
            Assert.True(ctx.TryGetReference<DerivedDto>(derivedFirst, out var foundDerived));
            Assert.Same(derived, foundDerived);

            // The other order: the derived target is the latest, and it IS a Dto, so a Dto lookup returns it - the very
            // target the untyped lookup returned before round 36, whose cast succeeded.
            var exactFirst = new object();
            var laterDerived = new DerivedDto();
            ctx.SetReference(exactFirst, exact);
            ctx.SetReference(exactFirst, laterDerived);
            Assert.True(ctx.TryGetReference<Dto>(exactFirst, out var foundLatest));
            Assert.Same(laterDerived, foundLatest);
        }

        [Fact]
        public void Registering_a_registered_target_again_only_makes_it_the_latest()
        {
            // A dispatch wrapper registers the target its arm already registered.
            var ctx = new DwarfRefContext(10, true);
            var alone = new object();
            var dto = new Dto();
            ctx.SetReference(alone, dto);
            ctx.SetReference(alone, dto);
            Assert.True(ctx.TryGetReference(alone, out var single));
            Assert.Same(dto, single);

            var shared = new object();
            var reference = new Ref();
            ctx.SetReference(shared, dto);
            ctx.SetReference(shared, reference);
            ctx.SetReference(shared, dto);
            Assert.True(ctx.TryGetReference(shared, out var latest), "Registering the Dto again makes it the latest, as the untyped map's overwrite did.");
            Assert.Same(dto, latest);
            Assert.True(ctx.TryGetReference<Ref>(shared, out var foundRef), "The Ref registered between the two must still be found.");
            Assert.Same(reference, foundRef);
        }

        [Fact]
        public void Registering_the_latest_target_again_allocates_nothing_alone_or_in_a_set()
        {
            // Every polymorphic node under Preserve takes this path once: the dispatch wrapper registers, after its
            // switch, the target its arm registered a moment before. A set of one, or a grown list, per node would be
            // an allocation Preserve did not make before round 36.
            var ctx = new DwarfRefContext(10, true);
            var dto = new Dto();

            // JIT both paths on other sources first, so the measured calls allocate only what they themselves do.
            var warmAlone = new object();
            var warmSet = new object();
            ctx.SetReference(warmAlone, dto);
            ctx.SetReference(warmAlone, dto);
            ctx.SetReference(warmSet, new Ref());
            ctx.SetReference(warmSet, dto);
            ctx.SetReference(warmSet, dto);

            var alone = new object();
            var shared = new object();
            ctx.SetReference(alone, dto);
            ctx.SetReference(shared, new Ref());
            ctx.SetReference(shared, dto);

            var before = GC.GetAllocatedBytesForCurrentThread();
            ctx.SetReference(alone, dto);
            ctx.SetReference(shared, dto);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.True(allocated == 0, $"registering the latest target again allocated {allocated} bytes");

            // And a FIRST registration costs only the identity map's own entry: nothing is kept for earlier targets.
            // The map is sized 3 on its first insert, so the third source fits without a resize.
            var fresh = new DwarfRefContext(10, true);
            fresh.SetReference(new object(), dto);
            fresh.SetReference(new object(), dto);
            var third = new object();
            before = GC.GetAllocatedBytesForCurrentThread();
            fresh.SetReference(third, dto);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(allocated == 0, $"a first registration allocated {allocated} bytes beyond the map's own growth");
            Assert.True(ctx.TryGetReference<Dto>(alone, out var foundAlone));
            Assert.Same(dto, foundAlone);
            Assert.True(ctx.TryGetReference<Ref>(shared, out _), "The set must still hold the Ref registered before the Dto.");
        }

        [Fact]
        public void The_untyped_lookup_returns_the_latest_target_and_misses_where_the_typed_one_does()
        {
            var ctx = new DwarfRefContext(10, true);
            var source = new object();
            Assert.False(ctx.TryGetReference(source, out var missing));
            Assert.Null(missing);

            var dto = new Dto();
            ctx.SetReference(source, dto);
            Assert.True(ctx.TryGetReference(source, out var single));
            Assert.Same(dto, single);

            var reference = new Ref();
            ctx.SetReference(source, reference);
            Assert.True(ctx.TryGetReference(source, out var latest), "Code generated before round 36 casts the untyped result to its own type; it gets the target registered last, as it always did.");
            Assert.Same(reference, latest);
        }

        [Fact]
        public void None_mode_registers_nothing_and_both_lookups_miss()
        {
            var ctx = new DwarfRefContext(10);
            var source = new object();
            ctx.SetReference(source, new Dto());

            Assert.False(ctx.TryGetReference<Dto>(source, out _));
            Assert.False(ctx.TryGetReference(source, out var untyped));
            Assert.Null(untyped);
        }

        [Fact]
        public void A_null_source_or_target_from_code_without_nullable_annotations_is_never_registered()
        {
            var ctx = new DwarfRefContext(10, true);
            var source = new object();
            var dto = new Dto();

            RegisterFromObliviousCode(ctx, null, dto);
            RegisterFromObliviousCode(ctx, source, null);
            Assert.False(ctx.TryGetReference<object>(source, out _), "A null target must not be stored: a lookup would report a hit with nothing in it.");
            Assert.False(ctx.TryGetReference(source, out var nothing), "The untyped lookup must miss too, not report a hit holding null.");
            Assert.Null(nothing);

            ctx.SetReference(source, dto);
            RegisterFromObliviousCode(ctx, source, null);
            Assert.True(ctx.TryGetReference<Dto>(source, out var found), "A null target must not displace the source's registered one either.");
            Assert.Same(dto, found);
            Assert.True(ctx.TryGetReference(source, out var latest), "Nor may it become the latest, which the untyped lookup returns.");
            Assert.Same(dto, latest);
        }

        // The caller SetReference's null clause exists for: one compiled without nullable annotations, which the
        // compiler lets pass a null where the signature says object. Nothing generated does; the clause is a public
        // surface's guard, and this region is how a test stands where such a caller stands.
#nullable disable
        private static void RegisterFromObliviousCode(DwarfRefContext ctx, object src, object tgt) => ctx.SetReference(src, tgt);
#nullable restore

        private class Dto
        {
        }

        private sealed class DerivedDto : Dto
        {
        }

        private sealed class Ref
        {
        }
    }
}
