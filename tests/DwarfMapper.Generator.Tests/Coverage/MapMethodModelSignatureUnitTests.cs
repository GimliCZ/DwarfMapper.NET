// SPDX-License-Identifier: GPL-2.0-only

// Covers: MapMethodModel.EmitParameterTypeSignature — signature-vs-full-name fallback (+2 more)
using System;
using DwarfMapper.Generator.Collections;
using DwarfMapper.Generator.Model;
using Xunit;

// Unit tests for MapMethodModel's Emit…TypeSignature properties, which state once the `signature ?? full name` fallback
// that MapEmitter and AggregateEmitter spelled inline at every site writing a user-matched signature (per-branch rule:
// extract and test directly). Async-stream and update-into models always carry their signatures, so at those sites the
// fallback was an outcome no mapper reached. The update-into destination's fallback is reached by no site at all, so
// all six answers are pinned here.
namespace DwarfMapper.Generator.Tests.Coverage
{
    public class MapMethodModelSignatureUnitTests
    {
        private static readonly MapMethodModel Bare = new(
            "Map",
            "public",
            "global::Demo.Dst",
            "global::Demo.Src",
            "s",
            true,
            EquatableArray.From(Array.Empty<MemberMap>()),
            EquatableArray.From(Array.Empty<HookCall>()),
            EquatableArray.From(Array.Empty<HookCall>()),
            false,
            "");

        [Fact]
        public void Without_declared_signatures_every_slot_falls_back_to_the_full_name()
        {
            Assert.Equal("global::Demo.Src", Bare.EmitParameterTypeSignature);
            Assert.Equal("global::Demo.Dst", Bare.EmitReturnTypeSignature);
            Assert.Equal("global::Demo.Dst", Bare.EmitUpdateTargetTypeSignature);
        }

        [Fact]
        public void Declared_signatures_keep_their_annotations()
        {
            var declared = Bare with
            {
                ParameterTypeSignature = "global::Demo.Src?",
                ReturnTypeSignature = "global::Demo.Dst?",
                UpdateTargetTypeSignature = "global::Demo.Dst?"
            };

            Assert.Equal("global::Demo.Src?", declared.EmitParameterTypeSignature);
            Assert.Equal("global::Demo.Dst?", declared.EmitReturnTypeSignature);
            Assert.Equal("global::Demo.Dst?", declared.EmitUpdateTargetTypeSignature);
        }

        [Fact]
        public void The_types_a_map_builds_and_casts_to_keep_what_is_annotated_inside_them()
        {
            var generic = Bare with
            {
                ParameterTypeFullName = "global::Demo.Src<string>",
                ReturnTypeFullName = "global::Demo.Dst<string>",
                ParameterTypeSignature = "global::Demo.Src<string?>?",
                ReturnTypeSignature = "global::Demo.Dst<string?>?"
            };

            Assert.Equal("global::Demo.Src<string?>", generic.EmitParameterType);
            Assert.Equal("global::Demo.Dst<string?>", generic.EmitReturnType);
            Assert.Equal("global::Demo.Src", Bare.EmitParameterType);
            Assert.Equal("global::Demo.Dst", Bare.EmitReturnType);
        }

        [Fact]
        public void An_update_builds_the_type_of_its_destination_and_not_what_it_returns()
        {
            var update = Bare with
            {
                IsUpdateInto = true,
                ReturnTypeFullName = "global::Demo.Dst<string>",
                ReturnTypeSignature = "void",
                UpdateTargetTypeSignature = "global::Demo.Dst<string?>"
            };

            Assert.Equal("global::Demo.Dst<string?>", update.EmitReturnType);
        }

        [Fact]
        public void The_question_mark_of_a_nullable_value_type_is_part_of_the_type()
        {
            var value = Bare with
            {
                ParameterTypeFullName = "int?",
                ParameterTypeSignature = "int?"
            };

            Assert.Equal("int?", value.EmitParameterType);
        }
    }
}
