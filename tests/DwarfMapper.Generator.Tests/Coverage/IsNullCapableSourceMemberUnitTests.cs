// SPDX-License-Identifier: GPL-2.0-only

// Covers: MapperExtractor.IsNullCapableSourceMember — reference/nullable-value/immutable-array/plain-value/missing-member arms
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using DwarfMapper.Generator.Pipeline;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

// Unit tests for MapperExtractor.IsNullCapableSourceMember, extracted from ApplySkipNullSourceMembers' inline lookup
// (per-branch rule: extract and test directly). The pass only asks it about members resolved from a readable source
// member, so through a mapper the name is always found. "Not a source member" is pinned here with the three answers a
// mapper does produce.
namespace DwarfMapper.Generator.Tests.Coverage
{
    public class IsNullCapableSourceMemberUnitTests
    {
        private static readonly Compilation Corlib = CSharpCompilation.Create("IsNullCapableSourceMember",
            references: [GeneratorTestHarness.ReferenceTo(typeof(object).Assembly), GeneratorTestHarness.ReferenceTo(typeof(ImmutableArray).Assembly)]);

        private static readonly Dictionary<string, ITypeSymbol> Members = new(StringComparer.Ordinal)
        {
            ["Text"] = Corlib.GetSpecialType(SpecialType.System_String),
            ["MaybeCount"] = Corlib.GetSpecialType(SpecialType.System_Nullable_T).Construct(Corlib.GetSpecialType(SpecialType.System_Int32)),
            ["Array"] = Corlib.GetTypeByMetadataName("System.Collections.Immutable.ImmutableArray`1")?.Construct(Corlib.GetSpecialType(SpecialType.System_Int32)) ??
                        throw new InvalidOperationException("ImmutableArray<T> was not found"),
            ["Count"] = Corlib.GetSpecialType(SpecialType.System_Int32),
        };

        [Theory]
        [InlineData("Text", true)]
        [InlineData("MaybeCount", true)]
        [InlineData("Array", true)]
        [InlineData("Count", false)]
        [InlineData("NotAMember", false)]
        public void Only_a_declared_reference_nullable_value_or_immutable_array_member_can_hold_nothing(string name, bool expected)
        {
            Assert.Equal(expected, MapperExtractor.IsNullCapableSourceMember(Members, name));
        }
    }
}
