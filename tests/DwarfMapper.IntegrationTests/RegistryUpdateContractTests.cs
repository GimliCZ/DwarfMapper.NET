// SPDX-License-Identifier: GPL-2.0-only

using System;
using Xunit;

namespace DwarfMapper.IntegrationTests
{
    /// <summary>
    ///     The update table's contract, which nothing pinned. <c>RegisterUpdate</c> was referenced exactly twice
    ///     in the repository — its own declaration and the generator emitting calls to it — and executed only
    ///     IMPLICITLY, through module initializers registering update maps and consumer tests reaching them via
    ///     <c>Update</c>. First-wins, ambiguity marking, and separation from the create table were all unasserted
    ///     on the same shared static the create table guards carefully.
    ///     <para>
    ///         What that hid, measured rather than read: a duplicate <c>RegisterUpdate</c> WAS marked, but into
    ///         the create table's ambiguity set — the only one that existed. Two update registrations for a pair
    ///         with no create map left <c>IsAmbiguous</c> true while <c>IsProvided</c> was false. Every test
    ///         below fails against that code, three of them at compile time (there was no
    ///         <c>IsUpdateAmbiguous</c>) and <see cref="Duplicate_update_registrations_do_not_mark_the_create_table" />
    ///         on its assertion.
    ///     </para>
    ///     <para>
    ///         Pinned to the <c>registry-torture</c> collection: <see cref="DwarfMapperRegistry" /> is a process-wide
    ///         static that lives for the whole run, so these must not race the torture tests through it. Isolation
    ///         within the collection comes from key types unique to each test, the same convention the torture
    ///         suite uses — the runtime assembly exposes no reset hook, deliberately.
    ///     </para>
    /// </summary>
    [Collection("registry-torture")]
    public sealed class RegistryUpdateContractTests
    {
        /// <summary>
        ///     The update entry point must refuse each null argument AS ArgumentNullException, naming the
        ///     offending parameter — not fall through to a missing-map throw (for a null value argument) or an
        ///     NRE out of the key's hash (for a null type argument). E3-E1 hole 2: all four guard statements on
        ///     <see cref="DwarfMapperRegistry.Update" /> could be deleted with no test noticing — the update
        ///     entry point had no null-argument test at all, the exact asymmetry with the create table this file
        ///     exists to close. The pair is deliberately NEVER registered, so a deleted guard cannot stumble
        ///     into a registered delegate and pass by accident.
        /// </summary>
        [Fact]
        public void Update_null_arguments_throw_with_the_offending_parameter_named()
        {
            var forSource = Assert.Throws<ArgumentNullException>(() => DwarfMapperRegistry.Update(null!, new UNullDst(), typeof(UNullSrc), typeof(UNullDst)));
            Assert.Equal("source", forSource.ParamName);

            var forDestination = Assert.Throws<ArgumentNullException>(() => DwarfMapperRegistry.Update(new UNullSrc(), null!, typeof(UNullSrc), typeof(UNullDst)));
            Assert.Equal("destination", forDestination.ParamName);

            var forSourceType = Assert.Throws<ArgumentNullException>(() => DwarfMapperRegistry.Update(new UNullSrc(), new UNullDst(), null!, typeof(UNullDst)));
            Assert.Equal("sourceType", forSourceType.ParamName);

            var forDestinationType = Assert.Throws<ArgumentNullException>(() => DwarfMapperRegistry.Update(new UNullSrc(), new UNullDst(), typeof(UNullSrc), null!));
            Assert.Equal("destinationType", forDestinationType.ParamName);
        }

        /// <summary>
        ///     A duplicate keeps the FIRST delegate, exactly as <c>Register</c> does. Last-wins would let the
        ///     behaviour of a pair depend on assembly load order, which is not something a consumer controls.
        /// </summary>
        [Fact]
        public void A_duplicate_update_registration_is_first_wins_and_marked_ambiguous()
        {
            // Both delegates read the source, the winner copying it and the loser negating it, so the one
            // assertion pins the winner AND that Update hands it the source the caller passed.
            DwarfMapperRegistry.RegisterUpdate(typeof(USrc), typeof(UDst), (s, d) => ((UDst)d).Id = ((USrc)s).Id);
            DwarfMapperRegistry.RegisterUpdate(typeof(USrc), typeof(UDst), (s, d) => ((UDst)d).Id = -((USrc)s).Id);

            var dst = new UDst();
            DwarfMapperRegistry.Update(new USrc
                {
                    Id = 7
                },
                dst,
                typeof(USrc),
                typeof(UDst));

            Assert.Equal(7, dst.Id);
            Assert.True(DwarfMapperRegistry.IsUpdateAmbiguous(typeof(USrc), typeof(UDst)),
                "A duplicate update registration must be MARKED, exactly as the create table marks its " + "duplicates. Silently dropping the loser is the asymmetry the create table already solved.");
        }

        /// <summary>
        ///     The regression guard for the defect this file was written to find: a duplicate on the UPDATE table
        ///     must not be recorded against the CREATE table.
        /// </summary>
        /// <remarks>
        ///     Before the fix this asserted pair read <c>IsAmbiguous == true</c> and <c>IsProvided == false</c> —
        ///     an ambiguous create map for a pair that had no create map at all. `IsAmbiguous` is documented as
        ///     answering whether more than one assembly registered a MAP for the pair, so the update table
        ///     writing into it made the create-side accessor answer with the update table's data. Nothing else in
        ///     the repository reads that set, which is exactly why it went unnoticed.
        /// </remarks>
        [Fact]
        public void Duplicate_update_registrations_do_not_mark_the_create_table()
        {
            DwarfMapperRegistry.RegisterUpdate(typeof(UMarkSrc), typeof(UMarkDst), (s, d) => ((UMarkDst)d).Id = ((UMarkSrc)s).Id);
            DwarfMapperRegistry.RegisterUpdate(typeof(UMarkSrc), typeof(UMarkDst), (s, d) => ((UMarkDst)d).Id = -((UMarkSrc)s).Id);

            Assert.True(DwarfMapperRegistry.IsUpdateAmbiguous(typeof(UMarkSrc), typeof(UMarkDst)));

            Assert.False(DwarfMapperRegistry.IsProvided(typeof(UMarkSrc), typeof(UMarkDst)),
                "sanity: no create map was ever registered for this pair.");
            Assert.False(DwarfMapperRegistry.IsAmbiguous(typeof(UMarkSrc), typeof(UMarkDst)),
                "A duplicate UPDATE registration marked the CREATE table's ambiguity set, so this pair reported " +
                "'ambiguous but not provided' — a create map that is contested and does not exist. The two key " +
                "spaces are separate precisely because a pair can legitimately have both a create map and an " +
                "update map; their ambiguity must be separate for the same reason.");

            // The same separation at dispatch, where a caller meets it: the marked update table still runs its
            // first delegate, and the create table, never given this pair, has nothing to run.
            var dst = new UMarkDst();
            DwarfMapperRegistry.Update(new UMarkSrc
                {
                    Id = 7
                },
                dst,
                typeof(UMarkSrc),
                typeof(UMarkDst));
            Assert.Equal(7, dst.Id);
            Assert.Throws<DwarfMapMissingException>(() => DwarfMapperRegistry.Map(new UMarkSrc(), typeof(UMarkDst)));
        }

        /// <summary>
        ///     A single registration is not ambiguous — without this the marking assertions could pass on a set that is
        ///     always non-empty.
        /// </summary>
        [Fact]
        public void A_single_update_registration_is_not_ambiguous()
        {
            Assert.False(DwarfMapperRegistry.IsUpdateAmbiguous(typeof(USoloSrc), typeof(USoloDst)),
                "sanity: nothing registered yet.");

            DwarfMapperRegistry.RegisterUpdate(typeof(USoloSrc), typeof(USoloDst), (s, d) => ((USoloDst)d).Id = ((USoloSrc)s).Id);

            Assert.True(DwarfMapperRegistry.IsUpdateProvided(typeof(USoloSrc), typeof(USoloDst)));
            Assert.False(DwarfMapperRegistry.IsUpdateAmbiguous(typeof(USoloSrc), typeof(USoloDst)));

            // And the one registration is the one that runs.
            var dst = new USoloDst();
            DwarfMapperRegistry.Update(new USoloSrc
                {
                    Id = 7
                },
                dst,
                typeof(USoloSrc),
                typeof(USoloDst));
            Assert.Equal(7, dst.Id);
        }

        /// <summary>
        ///     The two key spaces do not alias, in both directions. A create registration must not surface as an
        ///     update registration — a caller would get a create where they asked for an in-place update — and its
        ///     ambiguity must not surface as the update table's.
        /// </summary>
        [Fact]
        public void The_update_table_does_not_alias_the_map_table()
        {
            DwarfMapperRegistry.Register(typeof(UAliasSrc), typeof(UAliasDst), s => new UAliasDst
            {
                Id = ((UAliasSrc)s).Id
            });
            DwarfMapperRegistry.Register(typeof(UAliasSrc), typeof(UAliasDst), s => new UAliasDst
            {
                Id = -((UAliasSrc)s).Id
            });

            Assert.True(DwarfMapperRegistry.IsAmbiguous(typeof(UAliasSrc), typeof(UAliasDst)),
                "sanity: the create table marked its own duplicate.");

            Assert.False(DwarfMapperRegistry.IsUpdateProvided(typeof(UAliasSrc), typeof(UAliasDst)),
                "A Register on the create table must not surface as an update registration — a caller would get " + "a create where they asked for an in-place update.");
            Assert.False(DwarfMapperRegistry.IsUpdateAmbiguous(typeof(UAliasSrc), typeof(UAliasDst)),
                "The create table's duplicate must not surface as an update-table duplicate either. The " + "separation has to hold in BOTH directions, or one accessor is still reading the other's set.");

            // The same separation at dispatch: Map runs the create table's first delegate on the source it is
            // given, and Update finds no update map rather than falling back to a create one.
            var created = Assert.IsType<UAliasDst>(DwarfMapperRegistry.Map(new UAliasSrc
                {
                    Id = 7
                },
                typeof(UAliasDst)));
            Assert.Equal(7, created.Id);
            Assert.Throws<DwarfMapMissingException>(() =>
                DwarfMapperRegistry.Update(new UAliasSrc(), new UAliasDst(), typeof(UAliasSrc), typeof(UAliasDst)));
        }

        private sealed class USrc
        {
            public int Id { get; set; }
        }

        private sealed class UDst
        {
            public int Id { get; set; }
        }

        private sealed class UMarkSrc
        {
            public int Id { get; set; }
        }

        private sealed class UMarkDst
        {
            public int Id { get; set; }
        }

        private sealed class UAliasSrc
        {
            public int Id { get; set; }
        }

        private sealed class UAliasDst
        {
            public int Id { get; set; }
        }

        private sealed class USoloSrc
        {
            public int Id { get; set; }
        }

        private sealed class USoloDst
        {
            public int Id { get; set; }
        }

        // Keys and nothing more: this pair is never registered, so no delegate exists that could read a member.
        private sealed class UNullSrc;

        private sealed class UNullDst;
    }
}
