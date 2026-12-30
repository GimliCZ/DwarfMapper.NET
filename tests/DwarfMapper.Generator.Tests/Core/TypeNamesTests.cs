// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Linq;
using DwarfMapper.Generator.Core;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests.Core
{
    /// <summary>
    ///     What each spelling of <see cref="TypeNames" /> keeps and drops, for the types where they part. A wrong one compiles
    ///     in every mapper that has no nullable type argument, so the spellings are pinned here and not through a mapper.
    /// </summary>
    public class TypeNamesTests
    {
        private const string Declarations = """
                                            #nullable enable
                                            using System;
                                            using System.Collections.Generic;
                                            namespace Demo;
                                            public class Box<T> { public class Lid { } }
                                            public class Jar { public class Lid { } }
                                            public struct Pair<T> { }
                                            """;

        public static TheoryData<string, string, string, string> Spellings() => new()
        {
            // declared, Identity, Emitted, Declared
            { "string", "string", "string", "string" },
            { "string?", "string", "string", "string?" },
            { "Box<string?>", "global::Demo.Box<string>", "global::Demo.Box<string?>", "global::Demo.Box<string?>" },
            { "Box<string?>?", "global::Demo.Box<string>", "global::Demo.Box<string?>", "global::Demo.Box<string?>?" },
            { "Box<Box<string?>?>?", "global::Demo.Box<global::Demo.Box<string>>", "global::Demo.Box<global::Demo.Box<string?>?>", "global::Demo.Box<global::Demo.Box<string?>?>?" },
            { "Box<string?>.Lid?", "global::Demo.Box<string>.Lid", "global::Demo.Box<string?>.Lid", "global::Demo.Box<string?>.Lid?" },
            { "string?[]?", "string[]", "string?[]", "string?[]?" },
            { "string?[]?[]", "string[][]", "string?[]?[]", "string?[]?[]" },
            { "Dictionary<string, string?>?", "global::System.Collections.Generic.Dictionary<string, string>", "global::System.Collections.Generic.Dictionary<string, string?>", "global::System.Collections.Generic.Dictionary<string, string?>?" },

            // The `?` of a value type is another type, not an annotation: every spelling keeps it.
            { "int", "int", "int", "int" },
            { "int?", "int?", "int?", "int?" },
            { "Pair<string?>", "global::Demo.Pair<string>", "global::Demo.Pair<string?>", "global::Demo.Pair<string?>" },
            { "Pair<string?>?", "global::Demo.Pair<string>?", "global::Demo.Pair<string?>?", "global::Demo.Pair<string?>?" },
            { "Box<int?>?", "global::Demo.Box<int?>", "global::Demo.Box<int?>", "global::Demo.Box<int?>?" }
        };

        [Theory]
        [MemberData(nameof(Spellings))]
        public void Each_spelling_keeps_its_own_annotations(string type, string identity, string emitted, string declared)
        {
            var symbol = TypeOf(type);

            Assert.Equal(identity, TypeNames.Identity(symbol));
            Assert.Equal(emitted, TypeNames.Emitted(symbol));
            Assert.Equal(declared, TypeNames.Declared(symbol));
            Assert.Equal(emitted + "?", TypeNames.AdmittingNull(symbol));
        }

        /// <summary>The emitters hold a model's strings and no symbol, so they derive the same spelling from two of them.</summary>
        [Theory]
        [MemberData(nameof(Spellings))]
        public void The_emitted_spelling_is_the_same_from_a_symbol_and_from_its_strings(string type, string identity, string emitted, string declared)
        {
            Assert.Equal(TypeNames.Emitted(TypeOf(type)), TypeNames.Emitted(declared, identity));
            Assert.Equal(emitted, TypeNames.Emitted(emitted, identity));
        }

        /// <summary>
        ///     The two types of a pair, in a message and in an attribute. They are written as far as it takes to tell them apart, and as short as
        ///     ever where nothing does: one type, or two that an attribute cannot tell apart.
        /// </summary>
        [Theory]
        [InlineData("Box<int>", "Pair<int>", "Box<int> Pair<int>", "Box<int> Pair<int>")]
        [InlineData("Box<string?>.Lid?", "Jar.Lid?", "Box<string?>.Lid Jar.Lid", "Box<string>.Lid Jar.Lid")]
        [InlineData("System.Threading.Timer?", "System.Timers.Timer?", "System.Threading.Timer System.Timers.Timer", "System.Threading.Timer System.Timers.Timer")]
        [InlineData("Box<System.Threading.Timer>", "Box<System.Timers.Timer>", "Demo.Box<System.Threading.Timer> Demo.Box<System.Timers.Timer>", "Demo.Box<System.Threading.Timer> Demo.Box<System.Timers.Timer>")]
        [InlineData("Jar.Lid", "Jar.Lid?", "Lid Lid", "Jar.Lid Jar.Lid")]
        [InlineData("Box<string?>", "Box<string>", "Box<string?> Box<string>", "Box<string> Box<string>")]
        [InlineData("(int A, int B)", "(int X, int Y)", "(int A, int B) (int X, int Y)", "ValueTuple<int, int> ValueTuple<int, int>")]
        public void The_types_of_a_pair_are_told_apart(string source, string target, string inAMessage, string inAnAttribute)
        {
            Assert.Equal((inAMessage, inAnAttribute), (Both(TypeNames.PairInAMessage(TypeOf(source), TypeOf(target))), Both(TypeNames.PairInAnAttribute(TypeOf(source), TypeOf(target)))));

            static string Both((string Source, string Target) pair) => pair.Source + " " + pair.Target;
        }

        [Theory]
        [InlineData("Address", "an 'Address'")]
        [InlineData("Entry", "an 'Entry'")]
        [InlineData("Item", "an 'Item'")]
        [InlineData("Order", "an 'Order'")]
        [InlineData("User", "a 'User'")]
        [InlineData("Town", "a 'Town'")]
        [InlineData("aged", "an 'aged'")]
        [InlineData("even", "an 'even'")]
        [InlineData("int", "an 'int'")]
        [InlineData("object", "an 'object'")]
        [InlineData("uint", "a 'uint'")]
        [InlineData("string", "a 'string'")]
        public void One_of_a_type_comes_with_its_article(string name, string one)
        {
            Assert.Equal(one, TypeNames.One(name));
        }

        private static ITypeSymbol TypeOf(string type)
        {
            var probe = GeneratorTestHarness.BuildCompilation("TypeNamesTestAsm", Declarations + "\npublic class Probe { public " + type + " Member = default!; }")
                .GetTypeByMetadataName("Demo.Probe") ?? throw new InvalidOperationException("Demo.Probe is not declared.");
            return probe.GetMembers("Member").OfType<IFieldSymbol>().Single().Type;
        }
    }
}
