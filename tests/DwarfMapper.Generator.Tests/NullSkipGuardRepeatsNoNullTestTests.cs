// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     <b>Inside the <c>[MapNullSkip]</c> guard the source is not tested for null a second time.</b> The guard
    ///     (<c>if (a.X is not null) t.X = …;</c>) wrapped the member's ordinary value expression, and every arm of that
    ///     expression that answers a null answered it again: the null-preserving ternaries
    ///     (<c>a.X is null ? null : ToX(a.X)</c>, its <c>null!</c> twin, <c>a.X.HasValue ? Conv(a.X.Value) : null</c>),
    ///     the unwrap's <c>?? throw</c>, a shared collection's <c>?? Array.Empty&lt;T&gt;()</c>, and the <c>!</c> on a
    ///     converter's argument. Each is a branch no input can take, or a forgiveness flow analysis does not need,
    ///     emitted into a file the reader cannot edit.
    /// </summary>
    /// <remarks>
    ///     Found by the generated-code complexity pass (2026-11-16): a consumer application had six
    ///     <c>if (s.A is not null) t.A = s.A is null ? null : ToA(s.A);</c> sites and three more with the <c>!</c>, and
    ///     this repository's own IntegrationTests emitted <c>?? throw</c> under the guard. The golden corpus had no
    ///     member under the guard whose value expression tests for null, so nothing pinned any of these shapes; the
    ///     <c>SkipGuardedValues</c> case closes that hole. Every shape here was read off a real generator run
    ///     before the fix.
    /// </remarks>
    public class NullSkipGuardRepeatsNoNullTestTests
    {
        private const string Header = """
            #nullable enable
            using System.Collections.Generic;
            using DwarfMapper;
            namespace Demo;
            """;

        private const string FlatShapes = """
            public enum E1 { A, B }
            public enum E2 { A, B }
            public class Child { public int V { get; set; } }
            public class ChildDto { public int V { get; set; } }
            public class Leaf { public int V { get; set; } }
            public class LeafDto { public int V { get; set; } }
            public class A
            {
                public Child? Lifted { get; set; }
                public Child Forgiving { get; set; } = new();
                public Child? Declared { get; set; }
                public Leaf? Synth { get; set; }
                public Leaf? SynthLift { get; set; }
                public E1? KindLift { get; set; }
                public E1? KindThrow { get; set; }
                public int? Count { get; set; }
                public IReadOnlyList<int>? Shared { get; set; }
                public string? Name { get; set; }
            }
            public class B
            {
                public ChildDto? Lifted { get; set; } = new() { V = -1 };
                public ChildDto Forgiving { get; set; } = new() { V = -1 };
                public ChildDto Declared { get; set; } = new() { V = -1 };
                public LeafDto Synth { get; set; } = new() { V = -1 };
                public LeafDto? SynthLift { get; set; } = new() { V = -1 };
                public E2? KindLift { get; set; } = E2.B;
                public E2 KindThrow { get; set; } = E2.B;
                public int Count { get; set; } = -1;
                public IReadOnlyList<int>? Shared { get; set; } = new[] { -1 };
                public string? Name { get; set; } = "kept";
            }
            [DwarfMapper]
            public partial class M
            {
                [MapNullSkip]
                [MapShare(nameof(B.Shared))]
                public partial B Map(A a);
                public partial ChildDto ToChildDto(Child c);
            }
            """;

        private const string NodeShapes = """
            public class Node { public Node? Next { get; set; } public Node Must { get; set; } = null!; public int V { get; set; } }
            public class NodeDto { public NodeDto? Next { get; set; } public NodeDto Must { get; set; } = null!; public int V { get; set; } }
            """;

        private const string PreserveMapper = """
            [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]
            public partial class MP
            {
                [MapNullSkip] public partial NodeDto Map(Node n);
            }
            """;

        private const string NoneMapper = """
            [DwarfMapper]
            public partial class MN
            {
                [MapNullSkip] public partial NodeDto Map(Node n);
            }
            """;

        /// <summary>
        ///     Every shape in one compilation, for the questions asked of the whole generated output (the warnings). The
        ///     statement checks compile each mapper class on its own instead: the harness returns ONE per-mapper file, so
        ///     a single compilation showed them <c>M</c> alone and never <c>MP</c> or <c>MN</c>.
        /// </summary>
        private const string Shapes = Header + "\n" + FlatShapes + "\n" + NodeShapes + "\n" + PreserveMapper + "\n" + NoneMapper;

        /// <summary>
        ///     A destination built by a <c>[MapConstructor]</c> factory. Its members are assigned by a loop of their own
        ///     (the factory path of <c>MapEmitter.EmitMethod</c>), the second site that writes the guard, so the fix had
        ///     to reach it as well as the deferred assignments every other shape here goes through.
        /// </summary>
        private const string FactoryShapes = """
                                             #nullable enable
                                             using DwarfMapper;
                                             namespace Demo;
                                             public class Child { public int V { get; set; } }
                                             public class ChildDto { public int V { get; set; } }
                                             public class FA { public Child? Lifted { get; set; } public int? Count { get; set; } }
                                             public class FB { public ChildDto? Lifted { get; set; } = new() { V = -1 }; public int Count { get; set; } = -1; }
                                             [DwarfMapper(SkipNullSourceMembers = true)]
                                             [GenerateMap<FA, FB>]
                                             [MapConstructor<FA, FB>(nameof(Make))]
                                             public partial class MF
                                             {
                                                 private static FB Make(FA a) => new FB();
                                                 public partial ChildDto ToChildDto(Child c);
                                             }
                                             """;

        /// <summary>
        ///     The guarded statements, generator-internal names normalized (<see cref="GeneratorAssert.NormalizeLocals" />),
        ///     each with the arm it used to repeat.
        /// </summary>
        public static TheoryData<string, string> GuardedStatements =>
            new()
            {
                { "reference lift through a declared map (a.X is null ? null : …)", "if (a.Lifted is not null) __L.Lifted = ToChildDto(a.Lifted);" },
                { "reference lift into a non-nullable destination (… ? null! : …)", "if (a.Forgiving is not null) __L.Forgiving = ToChildDto(a.Forgiving);" },
                { "declared map whose parameter refuses null (the argument's !)", "if (a.Declared is not null) __L.Declared = ToChildDto(a.Declared);" },
                { "synthesized nested map (the argument's !)", "if (a.Synth is not null) __L.Synth = __L(a.Synth);" },
                { "synthesized nested map into a nullable destination (the argument's !)", "if (a.SynthLift is not null) __L.SynthLift = __L(a.SynthLift);" },
                { "value lift (.HasValue ? Conv(.Value) : null)", "if (a.KindLift is not null) __L.KindLift = __L(a.KindLift.Value);" },
                { "unwrap through a converter (Conv(x ?? throw))", "if (a.KindThrow is not null) __L.KindThrow = __L(a.KindThrow.Value);" },
                { "unwrap (x ?? throw)", "if (a.Count is not null) __L.Count = a.Count.Value;" },
                { "shared collection (?? Array.Empty<T>())", "if (a.Shared is not null) __L.Shared = a.Shared;" },
                // MP's helper names its parameter s and MN's n, which is what tells the two mappers' rows apart; their
                // public entries normalize to the same text, so one row stands for both.
                { "Preserve: recursion-capable call (the argument's !)", "if (s.Must is not null) __L.Must = __L(s.Must, ctx, depth + 1);" },
                { "Preserve: recursion-capable call into a nullable destination (the argument's !)", "if (s.Next is not null) __L.Next = __L(s.Next, ctx, depth + 1);" },
                { "None: depth companion lift into a non-nullable destination (… ? null! : …)", "if (n.Must is not null) __L.Must = __L(n.Must, ctx, depth + 1);" },
                { "None: depth companion lift (… ? null : …)", "if (n.Next is not null) __L.Next = __L(n.Next, ctx, depth + 1);" },
                { "either mapper's public entry", "if (n.Next is not null) __L.Next = __L(n.Next, __L, 0);" }
            };

        /// <summary>
        ///     The three mapper classes' generated files, each from a compilation of its own, so that none of them can
        ///     be the file the harness leaves out. Each must be present - the check that this split is not vacuous.
        /// </summary>
        private static string EveryMapperFile()
        {
            var flat = GeneratorAssert.CompilesClean(Header + "\n" + FlatShapes, NullableContextOptions.Enable);
            var preserve = GeneratorAssert.CompilesClean(Header + "\n" + NodeShapes + "\n" + PreserveMapper, NullableContextOptions.Enable);
            var none = GeneratorAssert.CompilesClean(Header + "\n" + NodeShapes + "\n" + NoneMapper, NullableContextOptions.Enable);
            Assert.Contains("public partial class M\n", flat.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
            Assert.Contains("public partial class MP\n", preserve.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
            Assert.Contains("public partial class MN\n", none.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
            return flat + "\n" + preserve + "\n" + none;
        }

        [Theory]
        [MemberData(nameof(GuardedStatements))]
        public void The_guarded_value_is_written_once_as_the_non_null_value_it_is(string shape, string statement)
        {
            var generated = GeneratorAssert.NormalizeLocals(EveryMapperFile());

            Assert.True(generated.Contains(statement, StringComparison.Ordinal), shape + ": expected `" + statement + "`\n--- generated ---\n" + generated);
        }

        [Fact]
        public void No_guarded_statement_repeats_a_null_test_or_forgives_its_source()
        {
            var generated = EveryMapperFile();
            var guarded = generated.Split('\n').Select(line => line.Trim()).Where(line => line.Contains(" is not null) ", StringComparison.Ordinal)).ToList();

            // Non-vacuity, and the whole set: M's ten guarded members, and Next and Must at both MP's and MN's public
            // entry and recursion-capable helper.
            Assert.True(guarded.Count == 18, "expected 18 guarded statements, found " + guarded.Count + "\n" + string.Join("\n", guarded));
            var repeated = guarded.Where(line => line.Contains(" is null ?", StringComparison.Ordinal) ||
                                                 line.Contains(".HasValue ?", StringComparison.Ordinal) ||
                                                 line.Contains("?? ", StringComparison.Ordinal) ||
                                                 line.Contains('!', StringComparison.Ordinal))
                .ToList();
            Assert.True(repeated.Count == 0, "guarded statements that test or forgive the source again:\n" + string.Join("\n", repeated));
        }

        [Fact]
        public void The_guarded_values_compile_without_a_warning()
        {
            // The '!' and the ternaries were never needed for the compiler: inside the guard its flow analysis knows the
            // source is not null. This is the check that it agrees - a CS8604/CS8629 here would be unfixable for a user.
            var warnings = GeneratorTestHarness.GeneratedCodeWarnings(Shapes);

            Assert.True(warnings.IsEmpty, "warnings in the generated code:\n" + string.Join("\n", warnings.Select(w => w.ToString())));
        }

        [Fact]
        public void A_factory_built_destination_gets_the_same_single_null_test()
        {
            var generated = GeneratorAssert.NormalizeLocals(GeneratorAssert.CompilesClean(FactoryShapes, NullableContextOptions.Enable));

            // Non-vacuity: the factory path ran, so the statements below are the ones its own loop wrote.
            Assert.Contains("var __L = Make(src);", generated, StringComparison.Ordinal);
            Assert.Contains("if (src.Lifted is not null) __L.Lifted = ToChildDto(src.Lifted);", generated, StringComparison.Ordinal);
            Assert.Contains("if (src.Count is not null) __L.Count = src.Count.Value;", generated, StringComparison.Ordinal);
            var warnings = GeneratorTestHarness.GeneratedCodeWarnings(FactoryShapes);
            Assert.True(warnings.IsEmpty, "warnings in the generated code:\n" + string.Join("\n", warnings.Select(w => w.ToString())));
        }

        [Fact]
        public void A_factory_built_destination_still_keeps_its_values_for_a_null_source_and_maps_a_present_one()
        {
            var (assembly, errors) = GeneratorTestHarness.EmitAssembly(FactoryShapes);
            Assert.True(assembly is not null, "did not emit: " + string.Join(", ", errors.Select(e => e.Id + " " + e.GetMessage(CultureInfo.InvariantCulture))));
            var mapper = Instance(assembly, "Demo.MF");
            var map = mapper.GetType().GetMethods().Single(m => m.ReturnType.Name == "FB" && m.GetParameters() is [{ ParameterType.Name: "FA" }]);

            var empty = map.Invoke(mapper, [Instance(assembly, "Demo.FA")]);
            Assert.NotNull(empty);
            Assert.Equal(-1, ChildV(empty, "Lifted"));
            Assert.Equal(-1, Read(empty, "Count"));

            var a = Instance(assembly, "Demo.FA");
            Property(a, "Lifted").SetValue(a, WithV(assembly, Property(a, "Lifted").PropertyType, 8));
            Property(a, "Count").SetValue(a, 9);
            var full = map.Invoke(mapper, [a]);
            Assert.NotNull(full);
            Assert.Equal(8, ChildV(full, "Lifted"));
            Assert.Equal(9, Read(full, "Count"));
        }

        [Fact]
        public void A_null_source_still_keeps_every_destination_value()
        {
            var b = Map(new Dictionary<string, object?>());

            Assert.Equal(-1, ChildV(b, "Lifted"));
            Assert.Equal(-1, ChildV(b, "Declared"));
            Assert.Equal(-1, ChildV(b, "Synth"));
            Assert.Equal(-1, ChildV(b, "SynthLift"));
            Assert.Equal("B", Read(b, "KindLift")?.ToString());
            Assert.Equal("B", Read(b, "KindThrow")?.ToString());
            Assert.Equal(-1, Read(b, "Count"));
            Assert.Equal(new[] { -1 }, Assert.IsAssignableFrom<IEnumerable<int>>(Read(b, "Shared")));
            Assert.Equal("kept", Read(b, "Name"));
        }

        [Fact]
        public void A_non_null_source_is_still_mapped_through_each_arm()
        {
            var shared = new[] { 7 };
            var b = Map(new Dictionary<string, object?>
            {
                ["Lifted"] = 1,
                ["Forgiving"] = 2,
                ["Declared"] = 3,
                ["Synth"] = 4,
                ["SynthLift"] = 5,
                ["KindLift"] = "A",
                ["KindThrow"] = "A",
                ["Count"] = 6,
                ["Shared"] = shared,
                ["Name"] = "written"
            });

            Assert.Equal(1, ChildV(b, "Lifted"));
            Assert.Equal(2, ChildV(b, "Forgiving"));
            Assert.Equal(3, ChildV(b, "Declared"));
            Assert.Equal(4, ChildV(b, "Synth"));
            Assert.Equal(5, ChildV(b, "SynthLift"));
            Assert.Equal("A", Read(b, "KindLift")?.ToString());
            Assert.Equal("A", Read(b, "KindThrow")?.ToString());
            Assert.Equal(6, Read(b, "Count"));
            Assert.Same(shared, Read(b, "Shared"));
            Assert.Equal("written", Read(b, "Name"));
        }

        /// <summary>
        ///     Compiles <see cref="Shapes" />, builds an <c>A</c> from <paramref name="values" /> (an int for a nested
        ///     object's <c>V</c>, an enum member's name, or the value itself) and maps it with <c>M.Map</c>.
        /// </summary>
        private static object Map(IReadOnlyDictionary<string, object?> values)
        {
            var (assembly, errors) = GeneratorTestHarness.EmitAssembly(Shapes);
            Assert.True(assembly is not null, "did not emit: " + string.Join(", ", errors.Select(e => e.Id + " " + e.GetMessage(CultureInfo.InvariantCulture))));

            var a = Instance(assembly, "Demo.A");
            foreach (var (name, value) in values)
            {
                var property = Property(a, name);
                property.SetValue(a, value switch
                {
                    int v when property.PropertyType.IsClass => WithV(assembly, property.PropertyType, v),
                    string member when Nullable.GetUnderlyingType(property.PropertyType) is { IsEnum: true } enumType => Enum.Parse(enumType, member),
                    _ => value
                });
            }

            var mapper = Instance(assembly, "Demo.M");
            var map = mapper.GetType().GetMethod("Map");
            Assert.NotNull(map);
            var b = map.Invoke(mapper, [a]);
            Assert.NotNull(b);
            return b;
        }

        private static object WithV(Assembly assembly, Type type, int v)
        {
            var instance = Instance(assembly, type.FullName ?? type.Name);
            Property(instance, "V").SetValue(instance, v);
            return instance;
        }

        private static int ChildV(object b, string member)
        {
            var child = Read(b, member);
            Assert.NotNull(child);
            return Assert.IsType<int>(Read(child, "V"));
        }

        private static object? Read(object target, string member)
        {
            return Property(target, member).GetValue(target);
        }

        private static PropertyInfo Property(object target, string member)
        {
            var property = target.GetType().GetProperty(member);
            Assert.NotNull(property);
            return property;
        }

        private static object Instance(Assembly assembly, string typeName)
        {
            var type = assembly.GetType(typeName);
            Assert.NotNull(type);
            var instance = Activator.CreateInstance(type);
            Assert.NotNull(instance);
            return instance;
        }
    }
}
