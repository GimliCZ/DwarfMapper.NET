// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DwarfMapper.Generator.Tests.Fuzzing;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     Generated code must not merely COMPILE — it must compile <b>without warnings</b>, in a nullable-annotated
    ///     context, because that is the build every real consumer has.
    ///     <para>
    ///         The suite already asserted that emitted code compiles, but "compiles" was defined as
    ///         <see cref="DiagnosticSeverity.Error" />. A generated file that only WARNS slipped through every tier — and
    ///         a warning out of generated code is strictly worse than one out of hand-written code: the consumer cannot
    ///         edit the file to fix it, cannot annotate it, and with <c>TreatWarningsAsErrors</c> (this repo's own default,
    ///         and a very common one) it is a hard build break with no remedy. DwarfMapper leaked exactly such a CS8601 for
    ///         every nullable-reference member mapped to a non-nullable one, and nothing caught it.
    ///     </para>
    ///     <para>
    ///         So the bar is: whatever DwarfMapper emits is clean. If a mapping is genuinely risky, DwarfMapper says so in
    ///         its OWN diagnostic (DWARF070 et al.) — actionable, pointing at the user's DTO, suppressible per-rule — and
    ///         leaves the compiler with nothing to complain about. Diagnostics arising in the user's own source are
    ///         excluded; only <c>.g.cs</c> is held to this standard.
    ///     </para>
    /// </summary>
    public class GeneratedCodeIsWarningFreeTests
    {
        // Rows are cell KEYS, so xunit runs each cell as its own test case (MatrixCell.Key says why).
        public static TheoryData<string> AllCells()
        {
            return CombinatorialSchema.Keys(CombinatorialSchema.DepthOneMatrix().Concat(CombinatorialSchema.DepthTwoMatrix()));
        }

        /// <summary>
        ///     The cells are dealt into four classes (round 34 E12, <see cref="TheoryParts" />): their 938 rows in
        ///     one class took 16 s of build-test's 21 s run.
        /// </summary>
        private const int Parts = 4;

        public static TheoryData<string> AllCells(int part)
        {
            return CombinatorialSchema.Keys(TheoryParts.Of(
                CombinatorialSchema.DepthOneMatrix().Concat(CombinatorialSchema.DepthTwoMatrix()), part, Parts));
        }

        internal static string Describe(MatrixCell cell)
        {
            return $"combinatorial cell [{cell.BasicType} / {cell.ShapeName} / {cell.Variant}]";
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        [InlineData(5)]
        [InlineData(6)]
        [InlineData(7)]
        [InlineData(8)]
        [InlineData(9)]
        [InlineData(10)]
        [InlineData(11)]
        [InlineData(12)]
        [InlineData(13)]
        [InlineData(14)]
        [InlineData(15)]
        [InlineData(16)]
        [InlineData(17)]
        [InlineData(18)]
        [InlineData(19)]
        public void Fuzz_seed_emits_warning_free_code(int seed)
        {
            AssertClean(SyntheticSchema.Generate(seed), $"fuzz seed {seed} (compile schema)");
            AssertClean(SyntheticSchema.GenerateBehavioral(seed), $"fuzz seed {seed} (behavioural schema)");
        }

        /// <summary>
        ///     Feature-driven cases that neither schema generates. The two schemas above vary TYPES and SHAPES
        ///     (basic type × collection shape × nullability), so anything reached only by an ATTRIBUTE was outside
        ///     the warning-free bar entirely — each of these emits a distinct code path, and none of them was ever
        ///     checked for warnings. Kept as explicit sources rather than folded into the schemas so a failure names
        ///     the feature that broke.
        /// </summary>
        public static IEnumerable<object[]> FeatureCases()
        {
            // [MapValue] — constant and computed assignment into a source-less member.
            yield return
            [
                "MapValue", """
                            using DwarfMapper;
                            namespace Demo;
                            public sealed class Src { public int Id { get; set; } }
                            public sealed class Dst { public int Id { get; set; } public string Tag { get; set; } = ""; public int Stamp { get; set; } }
                            [DwarfMapper]
                            public partial class M
                            {
                                [MapValue(nameof(Dst.Tag), "api-v2")]
                                [MapValue(nameof(Dst.Stamp), Use = nameof(Next))]
                                public partial Dst Map(Src s);
                                private static int Next() => 42;
                            }
                            """
            ];

            // [Reinterpret] — the forced blittable bulk-copy path (unsafe-adjacent emission).
            yield return
            [
                "Reinterpret", """
                               using DwarfMapper;
                               namespace Demo;
                               public struct A { public int X; public int Y; }
                               public struct B { public int X; public int Y; }
                               public sealed class Src { public A[] V { get; set; } = System.Array.Empty<A>(); }
                               public sealed class Dst { public B[] V { get; set; } = System.Array.Empty<B>(); }
                               [DwarfMapper]
                               public partial class M
                               {
                                   [Reinterpret(nameof(Src.V))]
                                   public partial Dst Map(Src s);
                               }
                               """
            ];

            // Nullable reference member + NullSubstitute — the DWARF070 resolution path, on the hot assignment.
            yield return
            [
                "NullSubstitute", """
                                  using DwarfMapper;
                                  namespace Demo;
                                  public sealed class Src { public string? Name { get; set; } }
                                  public sealed class Dst { public string Name { get; set; } = ""; }
                                  [DwarfMapper]
                                  public partial class M
                                  {
                                      [MapProperty(nameof(Src.Name), nameof(Dst.Name), NullSubstitute = "<none>")]
                                      public partial Dst Map(Src s);
                                  }
                                  """
            ];

            // Queue/Stack targets — emitters added after this suite was written.
            yield return
            [
                "StackQueue", """
                              using System.Collections.Generic;
                              using DwarfMapper;
                              namespace Demo;
                              public sealed class Src { public List<int> A { get; set; } = new(); public List<int> B { get; set; } = new(); }
                              public sealed class Dst { public Queue<int> A { get; set; } = new(); public Stack<int> B { get; set; } = new(); }
                              [DwarfMapper]
                              public partial class M { public partial Dst Map(Src s); }
                              """
            ];

            // Value-type SOURCE collection — the nullable-struct parameter that emitted uncompilable code
            // (CS0411/CS1061). Compiling is now covered elsewhere; this holds it to the warning bar too.
            yield return
            [
                "ImmutableArraySource", """
                                        using System.Collections.Generic;
                                        using System.Collections.Immutable;
                                        using DwarfMapper;
                                        namespace Demo;
                                        public sealed class Src { public ImmutableArray<int> V { get; set; } }
                                        public sealed class Dst { public List<int> V { get; set; } = new(); }
                                        [DwarfMapper]
                                        public partial class M { public partial Dst Map(Src s); }
                                        """
            ];

            // [GenerateWrapperMap] — synthesizes Envelope<A>->Envelope<B> for every declared payload pair, an
            // emitter driven purely by an attribute and reached by no schema.
            yield return
            [
                "GenerateWrapperMap", """
                                      using DwarfMapper;
                                      namespace Demo;
                                      public sealed class Env<T> { public T Payload { get; set; } = default!; public int Status { get; set; } public string? Note { get; set; } }
                                      public sealed class User { public int Id { get; set; } public string? Name { get; set; } }
                                      public sealed class UserDto { public int Id { get; set; } public string? Name { get; set; } }
                                      [DwarfMapper]
                                      [GenerateMap<User, UserDto>]
                                      [GenerateWrapperMap(typeof(Env<>))]
                                      public partial class M { }
                                      """
            ];

            // [MapCollectionKey] — key-correlated upsert into an existing list (update-into only).
            yield return
            [
                "MapCollectionKey", """
                                    using System.Collections.Generic;
                                    using DwarfMapper;
                                    namespace Demo;
                                    public sealed class Item { public int Id { get; set; } public string? Text { get; set; } }
                                    public sealed class Entity { public List<Item> Items { get; set; } = new(); }
                                    public sealed class Update { public List<Item> Items { get; set; } = new(); }
                                    [DwarfMapper]
                                    public partial class M
                                    {
                                        [MapCollectionKey(nameof(Entity.Items), nameof(Item.Id))]
                                        public partial void Merge(Update src, Entity dst);
                                    }
                                    """
            ];

            // Flexible naming — exercised on BOTH the runtime and projection emitters.
            yield return
            [
                "FlexibleProjection", """
                                      using System.Linq;
                                      using DwarfMapper;
                                      namespace Demo;
                                      public sealed class Src { public int user_id { get; set; } public string? user_name { get; set; } }
                                      public sealed class Dst { public int UserId { get; set; } public string? UserName { get; set; } }
                                      [DwarfMapper(NameConvention = NameConvention.Flexible)]
                                      public partial class M
                                      {
                                          public partial Dst Map(Src s);
                                          public partial IQueryable<Dst> Project(IQueryable<Src> q);
                                      }
                                      """
            ];

            // What may be null in a query. A map has a helper for each of these; a query writes them out, and it tested an optional
            // object through a cast that promised there was none (CS8600), and lent optional elements to a Select of others
            // (CS8620, CS8603, CS8619). Every query over an optional navigation warned in a file that nobody can edit.
            foreach (var options in new[] { "", "(NullCollections = NullCollectionStrategy.AsNull)" })
            foreach (var (how, dto) in new[]
                     {
                         ("members", "public class ClubDto { public TeamDto? One { get; set; } public SpotDto? Kind { get; set; } public List<TeamDto>? Listed { get; set; } public TeamDto[]? Array { get; set; } public List<TeamDto?> Some { get; set; } = new(); public TeamDto?[] Few { get; set; } = []; public List<List<TeamDto?>?>? Deep { get; set; } public List<string?> Notes { get; set; } = new(); public IEnumerable<string?>? Lazy { get; set; } public List<string> Sure { get; set; } = new(); public List<SpotDto?> Spots { get; set; } = new(); public List<Pair<string?>> Pairs { get; set; } = new(); }"),
                         ("parameters", "public record ClubDto(TeamDto? One, SpotDto? Kind, List<TeamDto>? Listed, TeamDto[]? Array, List<TeamDto?> Some, TeamDto?[] Few, List<List<TeamDto?>?>? Deep, List<string?> Notes, IEnumerable<string?>? Lazy, List<string> Sure, List<SpotDto?> Spots, List<Pair<string?>> Pairs);")
                     })
                yield return
                [
                    "NullsInAQuery, " + how + options, $$"""
                                                       using System.Collections.Generic;
                                                       using System.Linq;
                                                       using DwarfMapper;
                                                       namespace Demo;
                                                       public class Team { public string Name { get; set; } = ""; public string? Note { get; set; } }
                                                       public class TeamDto { public string Name { get; set; } = ""; public string? Note { get; set; } }
                                                       public class Kind { public int X { get; set; } }
                                                       public struct Spot { public int X { get; set; } }
                                                       public struct SpotDto { public int X { get; set; } }
                                                       public class Pair<T> { public T Left { get; set; } = default!; }
                                                       public class Club
                                                       {
                                                           public Team? One { get; set; }
                                                           public Kind? Kind { get; set; }
                                                           public List<Team>? Listed { get; set; }
                                                           public Team[]? Array { get; set; }
                                                           public List<Team?> Some { get; set; } = new();
                                                           public Team?[] Few { get; set; } = [];
                                                           public List<List<Team?>?>? Deep { get; set; }
                                                           public List<string?> Notes { get; set; } = new();
                                                           public List<string?>? Lazy { get; set; }
                                                           public List<string?> Sure { get; set; } = new();
                                                           public List<Spot?> Spots { get; set; } = new();
                                                           public List<Pair<string?>> Pairs { get; set; } = new();
                                                       }
                                                       {{dto}}
                                                       [DwarfMapper{{options}}]
                                                       public partial class M { public partial IQueryable<ClubDto> Project(IQueryable<Club> q); }
                                                       """
                ];

            // [GenerateWrapperMap] — the payload edge, in both dominant Result<T> spellings. Round 29 task 2.6:
            // the nullable one put an unsuppressible CS8604 in the consumer's .g.cs, the non-nullable one threw at
            // run time, and neither the schemas nor this list had ever declared a wrapper at all.
            yield return
            [
                "WrapperMapPayload", """
                                     using DwarfMapper;
                                     namespace Demo;
                                     public sealed class Child { public int V { get; set; } }
                                     public sealed class ChildDto { public int V { get; set; } }
                                     public sealed class Result<T> where T : class
                                     {
                                         public Result(T? value, string? error) { Value = value; Error = error; }
                                         public T? Value { get; }
                                         public string? Error { get; }
                                     }
                                     public sealed class Outcome<T> where T : class
                                     {
                                         public Outcome(T value, string? error) { Value = value; Error = error; }
                                         public T Value { get; }
                                         public string? Error { get; }
                                     }
                                     [DwarfMapper]
                                     [GenerateWrapperMap(typeof(Result<>))]
                                     [GenerateWrapperMap(typeof(Outcome<>))]
                                     [GenerateMap<Child, ChildDto>]
                                     public partial class M { public partial ChildDto ToDto(Child c); }
                                     """
            ];

            // The same null-guard decision without a wrapper anywhere: a nested member, a nested collection
            // element and a dictionary value, each routed through a map method the USER declared rather than
            // through a synthesized helper. That is the actual defect surface — the wrapper only makes it common.
            yield return
            [
                "NestedViaDeclaredMap", """
                                        using System.Collections.Generic;
                                        using DwarfMapper;
                                        namespace Demo;
                                        public sealed class Child { public int V { get; set; } }
                                        public sealed class ChildDto { public int V { get; set; } }
                                        public sealed class Src
                                        {
                                            public Child? Inner { get; set; }
                                            public Child Plain { get; set; } = new();
                                            public List<Child?> Items { get; set; } = new();
                                            public Dictionary<string, Child?> Map { get; set; } = new();
                                        }
                                        public sealed class Dst
                                        {
                                            public ChildDto? Inner { get; set; }
                                            public ChildDto Plain { get; set; } = new();
                                            public List<ChildDto?> Items { get; set; } = new();
                                            public Dictionary<string, ChildDto?> Map { get; set; } = new();
                                        }
                                        [DwarfMapper]
                                        public partial class M
                                        {
                                            public partial Dst Convert(Src s);
                                            public partial ChildDto ToDto(Child c);
                                        }
                                        """
            ];

            // Phase 5 extra parameters, every nullability arm at once. Round 29 task 2.7: the signature fragment
            // dropped the '?' off a nullable reference parameter (CS8611) and the phase discarded the
            // null-handling decision, so once the '?' came back the body was CS8604 (converter argument), CS8601
            // (raw assign) and CS0266 (nullable value into a non-nullable value member — a compile ERROR that had
            // been there since Phase 5 was written). No schema declares an extra parameter at all.
            //
            // Widget/WidgetDto carry the arm the other six do not: a converter the generator SYNTHESIZED rather
            // than one the user declared. It is the shape a consumer meets first (no ToDto on the class, the
            // pair auto-nested), it goes through a different clause of the emitter's `needsBang` — IsSynthesized
            // instead of ConverterParamIsNonNullableRef — and the helper it calls is null-tolerant, so it is
            // forgiven WITHOUT DWARF070 where the declared converter is forgiven WITH it.
            yield return
            [
                "NullableExtraParameter", """
                                          using DwarfMapper;
                                          namespace Demo;
                                          public sealed class Child { public int V { get; set; } }
                                          public sealed class ChildDto { public int V { get; set; } }
                                          public sealed class Widget { public int V { get; set; } }
                                          public sealed class WidgetDto { public int V { get; set; } }
                                          public sealed class Src { public int Id { get; set; } }
                                          public sealed class Dst
                                          {
                                              public int Id { get; set; }
                                              public ChildDto? Lifted { get; set; }
                                              public ChildDto Forgiven { get; set; } = new();
                                              public Child Raw { get; set; } = new();
                                              public Child? Plain { get; set; }
                                              public int Count { get; set; }
                                              public long? Widened { get; set; }
                                              public WidgetDto? Auto { get; set; }
                                              public WidgetDto AutoStrict { get; set; } = new();
                                          }
                                          [DwarfMapper]
                                          public partial class M
                                          {
                                              public partial Dst Map(Src s, Child? lifted, Child? forgiven, Child? raw, Child? plain, int? count, int? widened, Widget? auto, Widget? autoStrict);
                                              public partial ChildDto ToDto(Child c);
                                          }
                                          """
            ];

            // The SOURCE parameter of a user-declared partial, on the two branches that write their own
            // signature: the ordinary create-map and update-into. Round 29 task 2.7 fix round 1 — the same
            // dropped '?' as the extra parameter, one field over, and CS8611 in the consumer's .g.cs.
            yield return
            [
                "NullableSourceParameter", """
                                           using DwarfMapper;
                                           namespace Demo;
                                           public sealed class Src { public int Id { get; set; } }
                                           public sealed class Dst { public int Id { get; set; } }
                                           [DwarfMapper]
                                           public partial class M
                                           {
                                               public partial Dst Map(Src? s);
                                               public partial void Update(Src? s, Dst d);
                                           }
                                           """
            ];

            // The RETURN half, round 29 task 2.8. Three shapes on one mapper because they fail in three
            // different files: the scalar `Dst?` is silent on the partial and lands CS8603/CS8604 in
            // DwarfMapper.Extensions.g.cs and DwarfMapper.AmbientRegistration.g.cs, the generic `List<Dst?>` is
            // CS8819 + CS8619 on the partial itself, and the update-into destination parameter — spelled from
            // the same ReturnTypeFullName — is CS8611. No schema in this file had ever declared a nullable
            // return, which is why the oracle ran clean over all of it.
            yield return
            [
                "NullableReturnType", """
                                      using System.Collections.Generic;
                                      using DwarfMapper;
                                      namespace Demo;
                                      public sealed class Src { public int Id { get; set; } }
                                      public sealed class Dst { public int Id { get; set; } }
                                      [DwarfMapper]
                                      public partial class M
                                      {
                                          public partial Dst? Map(Src s);
                                          public partial List<Dst?> Many(List<Src> s);
                                          public partial void Update(Src s, Dst? d);
                                      }
                                      """
            ];

            // The async-stream element edge, round 29 task 2.8. The one element path that never went through
            // AppendValueExpression or CollectionConverter.ElementExpr: it built `yield return Conv(__item)` by
            // hand and read no null handling, so a nullable element was CS8604 in the consumer's .g.cs. Two
            // pairs, because they take different arms of the shared element expression — a non-nullable
            // destination element forgives into the SYNTHESIZED helper's own null guard, while a nullable one
            // reached through a USER-DECLARED converter lifts the null instead (null in, null out).
            //
            // The third combination — a user-declared converter into a NON-nullable destination element — was
            // deliberately absent when this case was written, because it was CS8604 on every element edge, the
            // collection path included: ElementExpr's forgiveness was keyed on IsSynthesized and blind to a
            // user-declared converter's non-nullable parameter the way the MEMBER path was before task 2.7
            // taught it ConverterParamIsNonNullableRef. Task 2.9 closed that on all six element edges at once;
            // it has its own case (ElementViaDeclaredMap) below rather than being folded in here, so this one
            // keeps pinning the two arms it was written for.
            yield return
            [
                "AsyncStreamNullableElement", """
                                             using System.Collections.Generic;
                                             using DwarfMapper;
                                             namespace Demo;
                                             public sealed class Src { public int Id { get; set; } }
                                             public sealed class Dst { public int Id { get; set; } }
                                             public sealed class Child { public int V { get; set; } }
                                             public sealed class ChildDto { public int V { get; set; } }
                                             [DwarfMapper]
                                             public partial class M
                                             {
                                                 public partial IAsyncEnumerable<Dst> Strict(IAsyncEnumerable<Src?> s);
                                                 public partial IAsyncEnumerable<ChildDto?> Lifted(IAsyncEnumerable<Child?> c);
                                                 public partial ChildDto ToDto(Child c);
                                             }
                                             """
            ];

            // Round 29 T2.9 — the shape the case above deliberately left out, on every edge that reaches the
            // shared element expression at once. A nullable-annotated REFERENCE element flowing through a map
            // method the USER declared, into a destination element the annotation says cannot hold null:
            // `ToDto(__item)` bare, CS8604 in the consumer's .g.cs, on the list, the array, the dictionary
            // value, the span, the async stream and the constructor-bound collection. The mapper also carries
            // the two shapes that must NOT move — a nullable destination element (lifted, not forgiven) and a
            // null-TOLERANT converter (left alone) — so "forgive everything" cannot pass this case either.
            yield return
            [
                "ElementViaDeclaredMap", """
                                         using System;
                                         using System.Collections.Generic;
                                         using DwarfMapper;
                                         namespace Demo;
                                         public sealed class Child { public int V { get; set; } }
                                         public sealed class ChildDto { public int V { get; set; } }
                                         public sealed class Loose { public int V { get; set; } }
                                         public sealed class LooseDto { public int V { get; set; } }
                                         public sealed class Src
                                         {
                                             public List<Child?> Items { get; set; } = new();
                                             public Child?[] Slots { get; set; } = new Child?[2];
                                             public Dictionary<string, Child?> Lookup { get; set; } = new();
                                             public List<Child?> Lifted { get; set; } = new();
                                             public List<Loose?> Tolerant { get; set; } = new();
                                         }
                                         public sealed class Dst
                                         {
                                             public List<ChildDto> Items { get; set; } = new();
                                             public ChildDto[] Slots { get; set; } = new ChildDto[2];
                                             public Dictionary<string, ChildDto> Lookup { get; set; } = new();
                                             public List<ChildDto?> Lifted { get; set; } = new();
                                             public List<LooseDto> Tolerant { get; set; } = new();
                                         }
                                         public sealed class Boxed
                                         {
                                             public Boxed(List<ChildDto> items) { Items = items; }
                                             public List<ChildDto> Items { get; }
                                         }
                                         [DwarfMapper]
                                         public partial class M
                                         {
                                             public partial Dst Map(Src s);
                                             public partial Boxed Box(Src s);
                                             public partial void Copy(ReadOnlySpan<Child?> src, Span<ChildDto> dst);
                                             public partial IAsyncEnumerable<ChildDto> Stream(IAsyncEnumerable<Child?> c);
                                             public partial ChildDto ToDto(Child c);
                                             public LooseDto ToLoose(Loose? l) => new LooseDto { V = l?.V ?? 0 };
                                         }
                                         """
            ];

            // Round 29 T2.9, the RETURN half of the same family. A converter DECLARED to hand back a nullable
            // reference, into destinations that forbid null: a member, a collection element, a dictionary value,
            // a constructor parameter, a span element and an async-stream element. MemberMap carried the
            // ARGUMENT side only, so the member arm emitted `Inner = s.Inner is null ? null! : ToDto(s.Inner)` —
            // the null arm forgiven and the call not — and each edge produced its own CS8600/CS8601/CS8603/CS8604
            // inside the consumer's .g.cs. `Free` is the guard on the other side: a NULLABLE destination holds
            // the returned null legitimately and must gain no suppression at all.
            yield return
            [
                "NullableReturnConverter", """
                                           using System;
                                           using System.Collections.Generic;
                                           using DwarfMapper;
                                           namespace Demo;
                                           public sealed class Child { public int V { get; set; } }
                                           public sealed class ChildDto { public int V { get; set; } }
                                           public sealed class Src
                                           {
                                               public Child Inner { get; set; } = new();
                                               public Child Free { get; set; } = new();
                                               public List<Child> Items { get; set; } = new();
                                               public Dictionary<string, Child> Lookup { get; set; } = new();
                                               public Dictionary<Child, int> Counts { get; set; } = new();
                                           }
                                           public sealed class Dst
                                           {
                                               public ChildDto Inner { get; set; } = new();
                                               public ChildDto? Free { get; set; }
                                               public List<ChildDto> Items { get; set; } = new();
                                               public Dictionary<string, ChildDto> Lookup { get; set; } = new();
                                               public Dictionary<ChildDto, int> Counts { get; set; } = new();
                                           }
                                           public sealed class Boxed
                                           {
                                               public Boxed(ChildDto inner) { Inner = inner; }
                                               public ChildDto Inner { get; }
                                           }
                                           [DwarfMapper]
                                           public partial class M
                                           {
                                               public partial Dst Map(Src s);
                                               public partial Boxed Box(Src s);
                                               public partial void Copy(ReadOnlySpan<Child> src, Span<ChildDto> dst);
                                               public partial IAsyncEnumerable<ChildDto> Stream(IAsyncEnumerable<Child> c);
                                               public partial ChildDto? ToDto(Child c);
                                           }
                                           """
            ];

            // [MapDenseEnumKeys] — round 29 T3.2. The golden manifest pins these bytes and the runtime suite
            // executes them, but NEITHER of those oracles reads warnings, and this list is hand-maintained
            // rather than derived from GoldenCorpus, so a new directive is outside the warning-free bar until
            // it is written here. The synthesized helper takes a NULLABLE parameter and answers null itself,
            // so the call site emits no `!` — which is precisely the shape that produces CS8604 when it is
            // got wrong. Both endpoints, both source shapes (Dictionary and IReadOnlyDictionary), and a
            // nullable-annotated source member, because that member is the one whose forgiveness is decided
            // rather than fixed.
            yield return
            [
                "MapDenseEnumKeys", """
                                    using System.Collections.Generic;
                                    using System.Runtime.CompilerServices;
                                    using DwarfMapper;
                                    namespace Demo;
                                    public enum Platform { Web = 1, Ios = 2, Android = 3 }
                                    [InlineArray(3)] public struct Counts3 { private int _e0; }
                                    public sealed class Src
                                    {
                                        public Dictionary<Platform, int> Counts { get; set; } = new();
                                        public IReadOnlyDictionary<Platform, int> Reads { get; set; } = new Dictionary<Platform, int>();
                                        public Dictionary<Platform, int>? Maybe { get; set; }
                                    }
                                    public sealed class Dst
                                    {
                                        public Counts3 Counts { get; set; }
                                        public Counts3 Reads { get; set; }
                                        public Counts3 Maybe;
                                    }
                                    [DwarfMapper]
                                    public partial class M
                                    {
                                        [MapDenseEnumKeys(nameof(Dst.Counts), Offset = 1)]
                                        [MapDenseEnumKeys(nameof(Dst.Reads), Offset = 1)]
                                        [MapDenseEnumKeys(nameof(Dst.Maybe), Offset = 1)]
                                        public partial Dst Map(Src s);

                                        [MapDenseEnumKeys(nameof(Dst.Counts), Offset = 1)]
                                        [MapDenseEnumKeys(nameof(Dst.Reads), Offset = 1)]
                                        [MapDenseEnumKeys(nameof(Dst.Maybe), Offset = 1)]
                                        public partial void Into(Src s, Dst d);
                                    }
                                    """
            ];

            // The block-copy and SIMD-widen fast paths — round 33. Their synthesized helpers took the source collection
            // as a NON-nullable parameter, where every other collection helper takes the nullable one and
            // null-guards inside; the call site passes the member as it is, so a NULLABLE-annotated source member
            // (`int[]?`) produced CS8604 in the consumer's .g.cs. Every fast path and every reference storage it reads,
            // through a nullable member, plus a non-nullable member of a fast-path pair (one helper serves both) and an
            // ImmutableArray source, which is a struct and must keep its non-nullable parameter.
            yield return
            [
                "FastPathCollectionHelpers", """
                                             using System.Collections.Generic;
                                             using System.Collections.Immutable;
                                             using DwarfMapper;
                                             namespace Demo;
                                             public struct SrcV { public int X; public int Y; }
                                             public struct DstV { public int X; public int Y; }
                                             public sealed class Src
                                             {
                                                 public SrcV[]? BlitArray { get; set; }
                                                 public SrcV[]? BlitArrayToList { get; set; }
                                                 public List<SrcV>? BlitListToArray { get; set; }
                                                 public ImmutableArray<SrcV> BlitImmutableToList { get; set; }
                                                 public int[]? WidenArray { get; set; }
                                                 public int[] WidenArrayNonNull { get; set; } = [];
                                                 public int[]? WidenArrayToList { get; set; }
                                                 public List<int>? WidenListToArray { get; set; }
                                                 public ImmutableArray<int> WidenImmutableToList { get; set; }
                                             }
                                             public sealed class Dst
                                             {
                                                 public DstV[]? BlitArray { get; set; }
                                                 public List<DstV>? BlitArrayToList { get; set; }
                                                 public DstV[]? BlitListToArray { get; set; }
                                                 public List<DstV> BlitImmutableToList { get; set; } = new();
                                                 public long[]? WidenArray { get; set; }
                                                 public long[] WidenArrayNonNull { get; set; } = [];
                                                 public List<long>? WidenArrayToList { get; set; }
                                                 public long[]? WidenListToArray { get; set; }
                                                 public List<long> WidenImmutableToList { get; set; } = new();
                                             }
                                             [DwarfMapper]
                                             public partial class M { public partial Dst Map(Src s); }
                                             """
            ];

            // Immutable targets whose ELEMENT is annotated nullable - round 33. Two emitters dropped the element's `?`:
            // the identity copy called `ImmutableX.CreateRange(src)`, inferring the element from a `string` source, and
            // the share's fallback named `ImmutableList<string>.Empty`; both are CS8619 against the invariant
            // `ImmutableX<string?>` they are assigned to. The copy for each immutable factory, and the share.
            yield return
            [
                "ImmutableTargetsWithANullableElement", """
                                                        using System.Collections.Immutable;
                                                        using DwarfMapper;
                                                        namespace Demo;
                                                        public sealed class Src
                                                        {
                                                            public ImmutableList<string> CopyList { get; set; } = ImmutableList<string>.Empty;
                                                            public ImmutableArray<string> CopyArray { get; set; } = ImmutableArray<string>.Empty;
                                                            public ImmutableHashSet<string> CopySet { get; set; } = ImmutableHashSet<string>.Empty;
                                                            public ImmutableList<string?> SharedList { get; set; } = ImmutableList<string?>.Empty;
                                                        }
                                                        public sealed class Dst
                                                        {
                                                            public ImmutableList<string?> CopyList { get; set; } = ImmutableList<string?>.Empty;
                                                            public ImmutableArray<string?> CopyArray { get; set; } = ImmutableArray<string?>.Empty;
                                                            public ImmutableHashSet<string?> CopySet { get; set; } = ImmutableHashSet<string?>.Empty;
                                                            public ImmutableList<string?> SharedList { get; set; } = ImmutableList<string?>.Empty;
                                                        }
                                                        [DwarfMapper]
                                                        public partial class M { public partial Dst Map(Src s); }
                                                        """
            ];
        }

        [Theory]
        [MemberData(nameof(FeatureCases))]
        public void Feature_case_emits_warning_free_code(string feature, string source)
        {
            AssertClean(source, $"feature case [{feature}]");
        }

        internal static void AssertClean(string source, string what)
        {
            var warnings = GeneratorTestHarness.GeneratedCodeWarnings(source);

            Assert.True(
                warnings.Length == 0,
                $"The generator emitted code that WARNS in {what}. The consumer cannot edit generated code to " +
                "silence this, and under TreatWarningsAsErrors it is an unfixable build break. Either emit clean " +
                "code, or — if the mapping is genuinely risky — suppress the compiler diagnostic and report a " +
                "DWARF diagnostic against the user's own source instead (as DWARF070 does).\n  " +
                string.Join("\n  ",
                    warnings
                        .Select(d => $"{d.Id} at {d.Location.SourceTree?.FilePath}: " + d.GetMessage(CultureInfo.InvariantCulture))
                        .Distinct(StringComparer.Ordinal)));
        }
    }

    // Round 34 (E12): GeneratedCodeIsWarningFreeTests's heavy theory, dealt into parts by TheoryParts so the parts run in
    // parallel; each part is a class of its own because xunit runs one class's tests one after another.
    public sealed class GeneratedCodeIsWarningFreeTestsPart0
    {
        [Theory]
        [MemberData(nameof(GeneratedCodeIsWarningFreeTests.AllCells), 0, MemberType = typeof(GeneratedCodeIsWarningFreeTests))]
        public void Combinatorial_cell_emits_warning_free_code(string key)
        {
            var cell = CombinatorialSchema.Cell(key);
            GeneratedCodeIsWarningFreeTests.AssertClean(cell.Source, GeneratedCodeIsWarningFreeTests.Describe(cell));
        }
    }

    public sealed class GeneratedCodeIsWarningFreeTestsPart1
    {
        [Theory]
        [MemberData(nameof(GeneratedCodeIsWarningFreeTests.AllCells), 1, MemberType = typeof(GeneratedCodeIsWarningFreeTests))]
        public void Combinatorial_cell_emits_warning_free_code(string key)
        {
            var cell = CombinatorialSchema.Cell(key);
            GeneratedCodeIsWarningFreeTests.AssertClean(cell.Source, GeneratedCodeIsWarningFreeTests.Describe(cell));
        }
    }

    public sealed class GeneratedCodeIsWarningFreeTestsPart2
    {
        [Theory]
        [MemberData(nameof(GeneratedCodeIsWarningFreeTests.AllCells), 2, MemberType = typeof(GeneratedCodeIsWarningFreeTests))]
        public void Combinatorial_cell_emits_warning_free_code(string key)
        {
            var cell = CombinatorialSchema.Cell(key);
            GeneratedCodeIsWarningFreeTests.AssertClean(cell.Source, GeneratedCodeIsWarningFreeTests.Describe(cell));
        }
    }

    public sealed class GeneratedCodeIsWarningFreeTestsPart3
    {
        [Theory]
        [MemberData(nameof(GeneratedCodeIsWarningFreeTests.AllCells), 3, MemberType = typeof(GeneratedCodeIsWarningFreeTests))]
        public void Combinatorial_cell_emits_warning_free_code(string key)
        {
            var cell = CombinatorialSchema.Cell(key);
            GeneratedCodeIsWarningFreeTests.AssertClean(cell.Source, GeneratedCodeIsWarningFreeTests.Describe(cell));
        }
    }
}
