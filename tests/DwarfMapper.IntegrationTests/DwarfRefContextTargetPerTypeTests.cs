// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Xunit;

namespace DwarfMapper.IntegrationTests
{
    /// <summary>
    ///     Direct pins for the <see cref="DwarfRefContext" /> identity map's contract: a source keeps one target of every
    ///     type it is mapped to, and a lookup finds the one its own type registered. Round 36 B4: the map held one target per
    ///     source and every generated lookup cast that target to its own type, so a source mapped to two target types threw
    ///     <c>InvalidCastException</c>. Round 37 E-12: the lookup that replaced the cast took any target that WAS the asked
    ///     type, so a type and one derived from it took each other's. The generated-code half is
    ///     <c>PreserveSourceMappedToSeveralTargetTypesTests</c> in Generator.Tests. Each test here asserts a sentence of
    ///     the XML contract of <c>TryGetReference</c>, <c>SetReferenceAs</c> or <c>SetReference</c>.
    /// </summary>
    public sealed class DwarfRefContextTargetPerTypeTests
    {
        [Fact]
        public void A_source_mapped_to_several_types_keeps_a_target_of_each_and_finds_none_for_another()
        {
            var ctx = new DwarfRefContext(10, true);
            var source = new object();
            var dto = new Dto();
            var reference = new Ref();
            var list = new List<int>();

            ctx.SetReferenceAs(source, dto);
            Assert.False(ctx.TryGetReference<Ref>(source, out _), "The source's only target is a Dto: a lookup for a Ref must miss, so the caller maps one, instead of being handed the Dto.");
            ctx.SetReferenceAs(source, reference);
            ctx.SetReferenceAs(source, list);

            Assert.True(ctx.TryGetReference<Dto>(source, out var foundDto));
            Assert.Same(dto, foundDto);
            Assert.True(ctx.TryGetReference<Ref>(source, out var foundRef));
            Assert.Same(reference, foundRef);
            Assert.True(ctx.TryGetReference<List<int>>(source, out var foundList));
            Assert.Same(list, foundList);
            Assert.False(ctx.TryGetReference<string>(source, out var nothing), "No target of a fourth type was registered, so the lookup must miss and the caller map it.");
            Assert.Null(nothing);
            Assert.False(ctx.TryGetReference<Dto>(new object(), out _), "A source never registered has no target of any type.");
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void A_type_and_one_derived_from_it_are_two_types_whichever_came_first(bool derivedFirst)
        {
            var ctx = new DwarfRefContext(10, true);
            var source = new object();
            var exact = new Dto();
            var derived = new DerivedDto();

            if (derivedFirst)
            {
                ctx.SetReferenceAs(source, derived);
                Assert.False(ctx.TryGetReference<Dto>(source, out _), "The DerivedDto is a Dto, but another pair's: the map to a Dto makes its own.");
                ctx.SetReferenceAs(source, exact);
            }
            else
            {
                ctx.SetReferenceAs(source, exact);
                Assert.False(ctx.TryGetReference<DerivedDto>(source, out _));
                ctx.SetReferenceAs(source, derived);
            }

            Assert.True(ctx.TryGetReference<Dto>(source, out var foundExact));
            Assert.Same(exact, foundExact);
            Assert.True(ctx.TryGetReference<DerivedDto>(source, out var foundDerived));
            Assert.Same(derived, foundDerived);
        }

        [Fact]
        public void A_target_is_found_under_the_type_it_was_registered_as_not_the_type_it_is()
        {
            // A factory or a hook may give the map an object of a derived type, and the cycle must find it.
            var ctx = new DwarfRefContext(10, true);
            var source = new object();
            var derived = new DerivedDto();
            ctx.SetReferenceAs<Dto>(source, derived);

            Assert.True(ctx.TryGetReference<Dto>(source, out var found));
            Assert.Same(derived, found);
            Assert.False(ctx.TryGetReference<DerivedDto>(source, out _), "No map to a DerivedDto has registered one.");
        }

        [Fact]
        public void Registering_another_target_of_a_type_replaces_that_one_alone()
        {
            var ctx = new DwarfRefContext(10, true);
            var source = new object();
            var reference = new Ref();
            var second = new Dto();
            ctx.SetReferenceAs(source, new Dto());
            ctx.SetReferenceAs(source, reference);
            ctx.SetReferenceAs(source, second);

            Assert.True(ctx.TryGetReference<Dto>(source, out var found));
            Assert.Same(second, found);
            Assert.True(ctx.TryGetReference<Ref>(source, out var foundRef));
            Assert.Same(reference, foundRef);
        }

        [Fact]
        public void Two_equal_records_are_two_sources()
        {
            var ctx = new DwarfRefContext(10, true);
            var first = new Point(1, 2);
            var second = new Point(1, 2);
            Assert.Equal(first, second);
            var dto = new Dto();
            ctx.SetReferenceAs(first, dto);

            Assert.False(ctx.TryGetReference<Dto>(second, out _), "The records are equal and are not one object: merging them would corrupt the topology in silence.");
            Assert.True(ctx.TryGetReference<Dto>(first, out var found));
            Assert.Same(dto, found);
        }

        [Fact]
        public void Two_equal_records_of_one_identity_hash_code_are_two_sources()
        {
            // An identity hash code has 26 bits, so a graph of some thousand nodes holds two that share one. What tells those
            // two apart is the comparison alone, and it must not ask the records.
            var byHash = new Dictionary<int, Point>();
            var second = new Point(1, 2);
            Point? first;
            while (!byHash.TryGetValue(RuntimeHelpers.GetHashCode(second), out first))
            {
                byHash.Add(RuntimeHelpers.GetHashCode(second), second);
                second = new Point(1, 2);
            }

            Assert.NotSame(first, second);
            Assert.Equal(first, second);
            var ctx = new DwarfRefContext(10, true);
            ctx.SetReferenceAs(first, new Dto());

            Assert.False(ctx.TryGetReference<Dto>(second, out _), $"Two records share the identity hash code {RuntimeHelpers.GetHashCode(second)} and were taken for one source.");
        }

        [Fact]
        public void A_struct_target_is_kept_as_a_copy()
        {
            var ctx = new DwarfRefContext(10, true);
            var source = new object();
            Assert.False(ctx.TryGetReference<Size>(source, out var missing));
            Assert.Equal(default, missing);

            ctx.SetReferenceAs(source, new Size { Width = 3 });

            Assert.True(ctx.TryGetReference<Size>(source, out var found));
            Assert.Equal(3, found.Width);
        }

        [Fact]
        public void A_registration_allocates_nothing_beyond_the_map_itself()
        {
            // Every node of a graph under Preserve is registered once, and a dispatch registers what its arm made a moment
            // before. The map has room for four entries from the start: with the four registered here it is full, and the one
            // that is registered again must not ask for a fifth.
            var dto = new Dto();
            var reference = new Ref();
            Register(new DwarfRefContext(10, true), new object(), new object(), dto, reference); // JIT first

            var ctx = new DwarfRefContext(10, true);
            ctx.SetReferenceAs(new object(), dto);
            ctx.SetReferenceAs(new object(), dto);
            var source = new object();
            var before = GC.GetAllocatedBytesForCurrentThread();
            Register(ctx, source, source, dto, reference);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.True(allocated == 0, $"registering a source with two types, and one of them again, allocated {allocated} bytes");
            Assert.True(ctx.TryGetReference<Dto>(source, out _));
            Assert.True(ctx.TryGetReference<Ref>(source, out _));

            static void Register(DwarfRefContext ctx, object first, object second, Dto dto, Ref reference)
            {
                ctx.SetReferenceAs(first, dto);
                ctx.SetReferenceAs(second, reference);
                ctx.SetReferenceAs(second, reference);
            }
        }

        [Fact]
        public void The_lookup_without_a_type_returns_the_target_registered_last_without_one()
        {
            // The pair the code of earlier versions calls: it registers a target as it is and casts what it finds.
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
            Assert.False(ctx.TryGetReference<Ref>(source, out _), "A map that names its type finds what was registered under that type, and nothing was.");
        }

        [Fact]
        public void None_mode_registers_nothing_and_both_lookups_miss()
        {
            var ctx = new DwarfRefContext(10);
            var source = new object();
            ctx.SetReference(source, new Dto());
            ctx.SetReferenceAs(source, new Dto());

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
            Assert.False(FoundByObliviousCode(ctx, null), "A null source must not be stored: it is no object, so nothing can be shared through it.");
            RegisterFromObliviousCode(ctx, source, null);
            Assert.False(ctx.TryGetReference<Dto>(source, out _), "A null target must not be stored: a lookup would report a hit with nothing in it.");
            Assert.False(ctx.TryGetReference(source, out var nothing), "The untyped lookup must miss too, not report a hit holding null.");
            Assert.Null(nothing);

            RegisterFromObliviousCode(ctx, source, dto);
            RegisterFromObliviousCode(ctx, source, null);
            Assert.True(ctx.TryGetReference<Dto>(source, out var found), "A null target must not displace the source's registered one either.");
            Assert.Same(dto, found);
            Assert.True(ctx.TryGetReference(source, out var latest), "Nor the one registered without a type.");
            Assert.Same(dto, latest);
        }

        // The caller the null clause of SetReferenceAs exists for: one compiled without nullable annotations, which the
        // compiler lets pass a null where the signature says object. Nothing generated does; the clause is a public
        // surface's guard, and this region is how a test stands where such a caller stands.
#nullable disable
        private static void RegisterFromObliviousCode(DwarfRefContext ctx, object src, Dto tgt)
        {
            ctx.SetReference(src, tgt);
            ctx.SetReferenceAs(src, tgt);
        }

        private static bool FoundByObliviousCode(DwarfRefContext ctx, object src)
        {
            return ctx.TryGetReference(src, out _) || ctx.TryGetReference<Dto>(src, out _);
        }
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

        private sealed record Point(int X, int Y);

        private struct Size
        {
            public int Width { get; set; }
        }
    }
}
