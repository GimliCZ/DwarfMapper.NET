// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DwarfMapper.Generator.Tests.Fuzzing;

namespace DwarfMapper.Generator.Tests.Framework
{
    /// <summary>
    ///     The pinned corpus. Ids are stable so schema growth appears as explicit added/removed manifest lines
    ///     rather than an unreadable reshuffle. Three axes, because the type axis alone would miss the entire
    ///     feature surface (FlattenGraph, projection, span, async-stream, derived types, hooks, ambient registry)
    ///     and the second generator.
    /// </summary>
    internal static class GoldenCorpus
    {
        /// <summary>Fixed seed range for the fuzz axis. Fixed, not random, or the manifest could never be stable.</summary>
        public const int SyntheticSeedCount = 40;

        private static readonly Lazy<Dictionary<string, GoldenCase>> CasesById =
            new(() => Cases().ToDictionary(c => c.Id, StringComparer.Ordinal));

        /// <summary>One case by its id, built once per test host: the per-case rows look their case up by id.</summary>
        public static GoldenCase Case(string id)
        {
            return CasesById.Value[id];
        }

        public static IReadOnlyList<GoldenCase> Cases()
        {
            var cases = new List<GoldenCase>();

            // ── Type axis: the combinatorial matrices ────────────────────────────
            foreach (var cell in CombinatorialSchema.DepthOneMatrix().Concat(CombinatorialSchema.DepthTwoMatrix()))
                cases.Add(new GoldenCase(
                    $"cmb:{cell.BasicType}|{cell.ShapeName}|{cell.Variant}",
                    cell.Source,
                    "DwarfGenerator"));

            // ── Fuzz axis: a FIXED seed range ────────────────────────────────────
            for (var seed = 0; seed < SyntheticSeedCount; seed++)
                cases.Add(new GoldenCase(
                    "syn:seed-" + seed.ToString("D4", CultureInfo.InvariantCulture),
                    SyntheticSchema.Generate(seed),
                    "DwarfGenerator"));

            // ── Feature axis: one case per feature, incl. the registry generator ─
            foreach (var (id, source, generatorName) in FeatureCases())
                cases.Add(new GoldenCase("feat:" + id, source, generatorName));

            // Deterministic order: the manifest is compared line by line.
            return cases.OrderBy(c => c.Id, StringComparer.Ordinal).ToList();
        }

        private static IEnumerable<(string Id, string Source, string GeneratorName)> FeatureCases()
        {
            yield return ("Basic", Mapper("public partial B Map(A a);"), "DwarfGenerator");

            yield return ("UpdateInto", Mapper("public partial void Update(A a, B b);"), "DwarfGenerator");

            yield return ("Projection", """
                                        using DwarfMapper;
                                        using System.Linq;
                                        namespace Demo;
                                        public class A { public int X { get; set; } }
                                        public class B { public int X { get; set; } }
                                        [DwarfMapper] public partial class M { public partial IQueryable<B> Project(IQueryable<A> q); }
                                        """, "DwarfGenerator");

            // The element loop. int -> double is an implicit conversion that is NOT one Vector.Widen step, so it keeps
            // the loop; until round 35 this case was int -> long, which T6 moved onto the widen loop (SpanMapWiden below).
            yield return ("SpanMap", """
                                     using DwarfMapper;
                                     using System;
                                     namespace Demo;
                                     [DwarfMapper] public partial class M { public partial void Map(ReadOnlySpan<int> src, Span<double> dst); }
                                     """, "DwarfGenerator");

            // Round 35 T6: a lossless primitive widen pair takes the Vector.Widen loop the array and List shapes use.
            yield return ("SpanMapWiden", """
                                          using DwarfMapper;
                                          using System;
                                          namespace Demo;
                                          [DwarfMapper] public partial class M { public partial void Map(ReadOnlySpan<int> src, Span<long> dst); }
                                          """, "DwarfGenerator");

            // Round 29 T0.2 fix-round-1 (controller ruling, corpus-hole rule): the element-loop SpanMap case above
            // never exercises the blit fast path (its element types differ in size). A layout-identical
            // struct-element pair is the shape that actually reaches MemoryMarshal.Cast.
            yield return ("SpanMapBlit", """
                                         using DwarfMapper;
                                         using System;
                                         namespace Demo;
                                         public struct Vec3 { public float X; public float Y; public float Z; }
                                         public struct Vec3Dst { public float X; public float Y; public float Z; }
                                         [DwarfMapper] public partial class M { public partial void Map(ReadOnlySpan<Vec3> src, Span<Vec3Dst> dst); }
                                         """, "DwarfGenerator");

            // Round 29 T3.1: the share, in both of its modes, because the two take DIFFERENT decisions in the
            // same method and only a case carrying both pins that they are different. `Proven` is an
            // ImmutableList of a sealed get-only element, which the proof accepts and shares with no attribute;
            // `Asserted` is an IReadOnlyList of the same element, which the proof refuses on principle (an
            // interface is not a guarantee) and which only [MapShare] can share; `Copied` is the same interface
            // WITHOUT the attribute, and it must keep the helper — the manifest is what will notice if the
            // automatic path ever starts accepting an interface.
            yield return ("MapShare", """
                                      using DwarfMapper;
                                      using System.Collections.Generic;
                                      using System.Collections.Immutable;
                                      namespace Demo;
                                      public sealed class Badge { public Badge(string n) { Name = n; } public string Name { get; } }
                                      public class A { public ImmutableList<Badge> Proven { get; set; } = ImmutableList<Badge>.Empty; public IReadOnlyList<Badge> Asserted { get; set; } = System.Array.Empty<Badge>(); public IReadOnlyList<Badge> Copied { get; set; } = System.Array.Empty<Badge>(); }
                                      public class B { public ImmutableList<Badge> Proven { get; set; } = ImmutableList<Badge>.Empty; public IReadOnlyList<Badge> Asserted { get; set; } = System.Array.Empty<Badge>(); public IReadOnlyList<Badge> Copied { get; set; } = System.Array.Empty<Badge>(); }
                                      [DwarfMapper] public partial class M { [MapShare("Asserted")] public partial B Map(A a); }
                                      """, "DwarfGenerator");

            // Round 29 T3.2: the dense fill, with an Offset that is not zero, because the offset is part of the
            // emitted ARITHMETIC and a case at Offset = 0 would pin a subtraction the compiler could fold away.
            // `Counts` is the dense member and `Legacy` is the same dictionary mapped ORDINARILY beside it, so
            // the manifest notices if the directive ever starts reaching a member that did not ask for it — or
            // stops reaching the one that did.
            yield return ("MapDenseEnumKeys", """
                                              using DwarfMapper;
                                              using System.Collections.Generic;
                                              using System.Runtime.CompilerServices;
                                              namespace Demo;
                                              public enum Platform { Web = 1, Ios = 2, Android = 3 }
                                              [InlineArray(3)] public struct Counts3 { private int _e0; }
                                              public class A { public Dictionary<Platform, int> Counts { get; set; } = new(); public Dictionary<Platform, int> Legacy { get; set; } = new(); }
                                              public class B { public Counts3 Counts { get; set; } public Dictionary<Platform, int> Legacy { get; set; } = new(); }
                                              [DwarfMapper] public partial class M { [MapDenseEnumKeys("Counts", Offset = 1)] public partial B Map(A a); }
                                              """, "DwarfGenerator");

            yield return ("AsyncStream", """
                                         using DwarfMapper;
                                         using System.Collections.Generic;
                                         namespace Demo;
                                         public class A { public int X { get; set; } }
                                         public class B { public int X { get; set; } }
                                         [DwarfMapper] public partial class M { public partial IAsyncEnumerable<B> Map(IAsyncEnumerable<A> src); }
                                         """, "DwarfGenerator");

            yield return ("FlattenGraph", """
                                          using DwarfMapper;
                                          using System.Collections.Generic;
                                          namespace Demo;
                                          public class Node { public int Id { get; set; } public List<string> Tags { get; set; } = new(); public Node? Next { get; set; } }
                                          public class NodeDto { public int Id { get; set; } public List<string> Tags { get; set; } = new(); }
                                          public class Root { public Node? Entry { get; set; } }
                                          public class RootDto { public List<NodeDto> Nodes { get; set; } = new(); }
                                          [DwarfMapper] public partial class M { [FlattenGraph("Entry", "Nodes")] public partial RootDto Map(Root r); }
                                          """, "DwarfGenerator");

            // The HETEROGENEOUS FlattenGraph path: an abstract node base with declared [MapDerivedType] arms,
            // where each concrete type gets its own traversal. Added because scripts/extracted-reach.ps1
            // measured that the corpus reached NONE of the 468 lines that path occupies -- so byte-identity
            // over the manifest was locking nothing there, however green it read. A dedicated snapshot test
            // covers the same shape; this puts it under the manifest as well, where the lock is per-case and
            // survives the snapshot being retired.
            yield return ("HeteroFlattenGraph", """
                                                using DwarfMapper;
                                                using System.Collections.Generic;
                                                namespace Demo;
                                                public abstract class FsNode { public string Name { get; set; } = ""; }
                                                public class Folder : FsNode { public List<FsNode> Children { get; set; } = new(); }
                                                public class FileNode : FsNode { public long Size { get; set; } }
                                                public abstract class FsNodeDto { public string Name { get; set; } = ""; }
                                                public class FolderDto : FsNodeDto { public List<FsNodeDto>? Children { get; set; } }
                                                public class FileNodeDto : FsNodeDto { public long Size { get; set; } }
                                                public class Tree { public FsNode? Root { get; set; } public string Label { get; set; } = ""; }
                                                public class TreeDto { public List<FsNodeDto> Nodes { get; set; } = new(); public string Label { get; set; } = ""; }
                                                [DwarfMapper]
                                                public partial class M
                                                {
                                                    [FlattenGraph(nameof(Tree.Root), nameof(TreeDto.Nodes))]
                                                    [MapDerivedType<Folder, FolderDto>]
                                                    [MapDerivedType<FileNode, FileNodeDto>]
                                                    public partial TreeDto Map(Tree t);
                                                }
                                                """, "DwarfGenerator");

            yield return ("Flatten", """
                                     using DwarfMapper;
                                     namespace Demo;
                                     public class Addr { public string City { get; set; } = ""; }
                                     public class A { public Addr Address { get; set; } = new(); }
                                     public class B { public string City { get; set; } = ""; }
                                     [DwarfMapper] public partial class M { [Flatten(nameof(A.Address))] public partial B Map(A a); }
                                     """, "DwarfGenerator");

            yield return ("ConstructorMapping", """
                                                using DwarfMapper;
                                                namespace Demo;
                                                public class A { public int X { get; set; } }
                                                public class B { public B(int x) { X = x; } public int X { get; } }
                                                [DwarfMapper] public partial class M { public partial B Map(A a); }
                                                """, "DwarfGenerator");

            // Round 29 task 2.6. The manifest moved ZERO rows for the payload-edge null-guard fix, and that was
            // the hole rather than the reassurance: no case in it routed a nested REFERENCE member through a map
            // method the USER declared — every nested edge here resolves to a synthesized __DwarfMap_Obj_ helper,
            // which has null-guarded internally since it was written. The three arms of that decision are what
            // these two cases pin. NestedViaDeclaredMap carries all three at once: Inner (nullable -> nullable,
            // lifted), Strict (nullable -> non-nullable, the DWARF070 arm, left forgiven and NOT lifted) and Plain
            // (non-nullable both ways, lifted with the forgiving null arm).
            yield return ("NestedViaDeclaredMap", """
                                                  #nullable enable
                                                  using DwarfMapper;
                                                  namespace Demo;
                                                  public class Child { public int V { get; set; } }
                                                  public class ChildDto { public int V { get; set; } }
                                                  public class A { public Child? Inner { get; set; } public Child? Strict { get; set; } public Child Plain { get; set; } = new(); }
                                                  public class B { public ChildDto? Inner { get; set; } public ChildDto Strict { get; set; } = new(); public ChildDto Plain { get; set; } = new(); }
                                                  [DwarfMapper] public partial class M { public partial B Map(A a); public partial ChildDto ToDto(Child c); }
                                                  """, "DwarfGenerator");

            // [GenerateWrapperMap] itself was unpinned too, in both payload spellings — the nullable one that used
            // to emit CS8604 into the consumer's file and the non-nullable one that used to throw at run time.
            yield return ("WrapperMapPayloadEdge", """
                                                   #nullable enable
                                                   using DwarfMapper;
                                                   namespace Demo;
                                                   public class Child { public int V { get; set; } }
                                                   public class ChildDto { public int V { get; set; } }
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
                                                   """, "DwarfGenerator");

            // Round 29 task 2.7 — the same blind spot one path over. Phase 5 extra parameters had no golden case
            // at all, and the two defects they carried both need the nullable context to show: the emitted
            // partial dropped the '?' off `Child? lifted` (CS8611 against the user's own declaration) and the
            // phase discarded the null-handling decision, so the body was emitted bare. `#nullable enable` opens
            // the case source because GeneratorRunner defaults to NullableContextOptions.Disable, under which
            // every annotation here is Oblivious and none of these arms is reachable.
            yield return ("NullableExtraParameter", """
                                                    #nullable enable
                                                    using DwarfMapper;
                                                    namespace Demo;
                                                    public class Child { public int V { get; set; } }
                                                    public class ChildDto { public int V { get; set; } }
                                                    public class A { public int Id { get; set; } }
                                                    public class B
                                                    {
                                                        public int Id { get; set; }
                                                        public ChildDto? Lifted { get; set; }
                                                        public ChildDto Forgiven { get; set; } = new();
                                                        public Child Raw { get; set; } = new();
                                                        public int Count { get; set; }
                                                    }
                                                    [DwarfMapper]
                                                    public partial class M
                                                    {
                                                        public partial B Map(A a, Child? lifted, Child? forgiven, Child? raw, int? count);
                                                        public partial ChildDto ToDto(Child c);
                                                    }
                                                    """, "DwarfGenerator");

            // Round 29 task 2.7 fix round 1. The extra parameter's sibling: the SOURCE parameter of the user's
            // own partial. `#nullable enable` for the same reason — GeneratorRunner defaults to Disable, where
            // the annotation is Oblivious and the arm is unreachable.
            yield return ("NullableSourceParameter", """
                                                     #nullable enable
                                                     using DwarfMapper;
                                                     namespace Demo;
                                                     public class A { public int Id { get; set; } }
                                                     public class B { public int Id { get; set; } }
                                                     [DwarfMapper]
                                                     public partial class M
                                                     {
                                                         public partial B Map(A? a);
                                                         public partial void Update(A? a, B b);
                                                     }
                                                     """, "DwarfGenerator");

            // Round 29 task 2.8 — the RETURN half. `#nullable enable` for the same reason again, and here it is
            // load-bearing twice over: under Disable the emitted signature, the extension facade's return type
            // and the registry's null guard are all identical to the unannotated case, so the manifest could
            // never have caught this class of change. The scalar arm's diagnostics were not in the mapper file
            // at all — they were in the two aggregates, which this case's hash does not cover; the marker in
            // GoldenFeatureCoverageTests pins the mapper-file half, and the two standing oracles the rest.
            yield return ("NullableReturnType", """
                                                #nullable enable
                                                using System.Collections.Generic;
                                                using DwarfMapper;
                                                namespace Demo;
                                                public class A { public int Id { get; set; } }
                                                public class B { public int Id { get; set; } }
                                                [DwarfMapper]
                                                public partial class M
                                                {
                                                    public partial B? Map(A a);
                                                    public partial List<B?> Many(List<A> a);
                                                    public partial void Update(A a, B? b);
                                                }
                                                """, "DwarfGenerator");

            // Round 29 task 2.8, defect B — the async-stream element edge. `#nullable enable` again: under
            // Disable the element annotation is Oblivious, the null decision is None, and the emitted loop is
            // byte-identical to the hand-written one this replaced, so the manifest could not see the change.
            // Both destination shapes, because they take different arms of the shared element expression.
            yield return ("AsyncStreamNullableElement", """
                                                       #nullable enable
                                                       using System.Collections.Generic;
                                                       using DwarfMapper;
                                                       namespace Demo;
                                                       public class A { public int Id { get; set; } }
                                                       public class B { public int Id { get; set; } }
                                                       public class Child { public int V { get; set; } }
                                                       public class ChildDto { public int V { get; set; } }
                                                       [DwarfMapper]
                                                       public partial class M
                                                       {
                                                           public partial IAsyncEnumerable<B> Strict(IAsyncEnumerable<A?> a);
                                                           public partial IAsyncEnumerable<ChildDto?> Lifted(IAsyncEnumerable<Child?> c);
                                                           public partial ChildDto ToDto(Child c);
                                                       }
                                                       """, "DwarfGenerator");

            // Round 29 task 2.9 — the element edge reached through a map method the USER declared. The three
            // cases above pin the MEMBER path's three arms and the async stream's two; none of them routes a
            // nullable ELEMENT through a declared converter, which is exactly the arm CollectionConverter's own
            // IsSynthesized proxy answered for and got wrong. `#nullable enable` again, and for the same reason:
            // under Disable the element annotation is Oblivious, the forgiveness is unreachable and this case
            // would be byte-identical to a pre-fix run. Strict is the forgiven arm, Lifted the arm that must NOT
            // move, and Tolerant the null-accepting converter that must keep its null.
            yield return ("ElementViaDeclaredMap", """
                                                   #nullable enable
                                                   using System.Collections.Generic;
                                                   using DwarfMapper;
                                                   namespace Demo;
                                                   public class Child { public int V { get; set; } }
                                                   public class ChildDto { public int V { get; set; } }
                                                   public class Loose { public int V { get; set; } }
                                                   public class LooseDto { public int V { get; set; } }
                                                   public class A
                                                   {
                                                       public List<Child?> Strict { get; set; } = new();
                                                       public Dictionary<string, Child?> Lookup { get; set; } = new();
                                                       public List<Child?> Lifted { get; set; } = new();
                                                       public List<Loose?> Tolerant { get; set; } = new();
                                                   }
                                                   public class B
                                                   {
                                                       public List<ChildDto> Strict { get; set; } = new();
                                                       public Dictionary<string, ChildDto> Lookup { get; set; } = new();
                                                       public List<ChildDto?> Lifted { get; set; } = new();
                                                       public List<LooseDto> Tolerant { get; set; } = new();
                                                   }
                                                   [DwarfMapper]
                                                   public partial class M
                                                   {
                                                       public partial B Map(A a);
                                                       public partial ChildDto ToDto(Child c);
                                                       public LooseDto ToLoose(Loose? l) => new LooseDto { V = l?.V ?? 0 };
                                                   }
                                                   """, "DwarfGenerator");

            // Round 29 task 2.9, the RETURN half. Nothing in the corpus had ever declared a converter that
            // returns a nullable reference — which is why the manifest moved zero EMISSION rows for the fix, and
            // why that silence is the hole rather than the reassurance. Strict is the forgiven member arm, Free
            // the nullable destination that must gain nothing, and the collection and dictionary members prove
            // the two element builders answer it the same way the member emitter does.
            yield return ("NullableReturnConverter", """
                                                     #nullable enable
                                                     using System.Collections.Generic;
                                                     using DwarfMapper;
                                                     namespace Demo;
                                                     public class Child { public int V { get; set; } }
                                                     public class ChildDto { public int V { get; set; } }
                                                     public class A
                                                     {
                                                         public Child Strict { get; set; } = new();
                                                         public Child Free { get; set; } = new();
                                                         public List<Child> Items { get; set; } = new();
                                                         public Dictionary<string, Child> Lookup { get; set; } = new();
                                                         public Dictionary<Child, int> Counts { get; set; } = new();
                                                     }
                                                     public class B
                                                     {
                                                         public ChildDto Strict { get; set; } = new();
                                                         public ChildDto? Free { get; set; }
                                                         public List<ChildDto> Items { get; set; } = new();
                                                         public Dictionary<string, ChildDto> Lookup { get; set; } = new();
                                                         public Dictionary<ChildDto, int> Counts { get; set; } = new();
                                                     }
                                                     [DwarfMapper]
                                                     public partial class M
                                                     {
                                                         public partial B Map(A a);
                                                         public partial ChildDto? ToDto(Child c);
                                                     }
                                                     """, "DwarfGenerator");

            yield return ("EnumByName", """
                                        using DwarfMapper;
                                        namespace Demo;
                                        public enum SrcColor { Red = 1, Green = 2 }
                                        public enum DstColor { Red = 1, Green = 2 }
                                        public class A { public SrcColor C { get; set; } }
                                        public class B { public DstColor C { get; set; } }
                                        [DwarfMapper(EnumStrategy = EnumStrategy.ByName)] public partial class M { public partial B Map(A a); }
                                        """, "DwarfGenerator");

            // Non-default EnumStrategy: EnumStrategy.ByName is the documented default, so EnumByName above would
            // emit byte-identical output even if attribute reading were completely broken. Source/destination
            // members are deliberately named differently (A/B vs X/Y, same underlying values) so that if the
            // strategy were NOT actually wired to ByValue and fell back to ByName, the by-name completeness check
            // would report DWARF015 as a build error — a broken wiring is caught even before the marker check runs.
            yield return ("EnumByValue", """
                                         using DwarfMapper;
                                         namespace Demo;
                                         public enum SrcCode { A = 1, B = 2 }
                                         public enum DstCode { X = 1, Y = 2 }
                                         public class Src { public SrcCode C { get; set; } }
                                         public class Dst { public DstCode C { get; set; } }
                                         [DwarfMapper(EnumStrategy = EnumStrategy.ByValue)] public partial class M { public partial Dst Map(Src a); }
                                         """, "DwarfGenerator");

            yield return ("FlagsEnumFromString", """
                                                 using DwarfMapper;
                                                 using System;
                                                 namespace Demo;
                                                 [Flags] public enum Perm { None = 0, Read = 1, Write = 2 }
                                                 public class A { public string P { get; set; } = ""; }
                                                 public class B { public Perm P { get; set; } }
                                                 [DwarfMapper(EnumStrategy = EnumStrategy.ByName)] public partial class M { public partial B Map(A a); }
                                                 """, "DwarfGenerator");

            yield return ("NullStrategyThrow", """
                                               using DwarfMapper;
                                               namespace Demo;
                                               public class A { public int? V { get; set; } }
                                               public class B { public int V { get; set; } }
                                               [DwarfMapper(NullStrategy = NullStrategy.Throw)] public partial class M { public partial B Map(A a); }
                                               """, "DwarfGenerator");

            // Non-default NullStrategy: NullStrategy.Throw is the documented default, so NullStrategyThrow above
            // would emit byte-identical output even if attribute reading were completely broken. This case pins
            // the SetDefault codegen shape (.GetValueOrDefault()), which only fires when the strategy is actually
            // read off the attribute.
            yield return ("NullStrategySetDefault", """
                                                    using DwarfMapper;
                                                    namespace Demo;
                                                    public class A { public int? V { get; set; } }
                                                    public class B { public int V { get; set; } }
                                                    [DwarfMapper(NullStrategy = NullStrategy.SetDefault)] public partial class M { public partial B Map(A a); }
                                                    """, "DwarfGenerator");

            // Round 30 (corpus hole, owner-approved): no case set SkipNullSourceMembers, so the golden corpus never
            // executed ApplySkipNullSourceMembers past its option check — the deferrable-target walk and the
            // IsNullCapableSourceMember lookup were locked by nothing, which extracted-reach measured (49/52) the
            // moment that predicate sat in a seam file. One member per arm of the decision: Name (nullable
            // REFERENCE into a non-nullable target — guarded, and its DWARF070 cleared), Count (nullable value type —
            // guarded), Id (non-nullable value type — never null, left in the initializer) and Code (init-only
            // target — cannot be deferred, left in the initializer). `#nullable enable` because under the runner's
            // default Disable the reference annotation is Oblivious and the reference arm is not the one taken.
            yield return ("SkipNullSourceMembers", """
                                                   #nullable enable
                                                   using DwarfMapper;
                                                   namespace Demo;
                                                   public class A { public int Id { get; set; } public string? Name { get; set; } public int? Count { get; set; } public string? Code { get; set; } }
                                                   public class B { public int Id { get; set; } public string Name { get; set; } = ""; public int Count { get; set; } public string? Code { get; init; } }
                                                   [DwarfMapper(SkipNullSourceMembers = true)] public partial class M { public partial B Map(A a); }
                                                   """, "DwarfGenerator");

            yield return ("PreserveReferences", """
                                                using DwarfMapper;
                                                namespace Demo;
                                                public class Node { public int V { get; set; } public Node? Next { get; set; } }
                                                public class NodeDto { public int V { get; set; } public NodeDto? Next { get; set; } }
                                                [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)] public partial class M { public partial NodeDto Map(Node n); }
                                                """, "DwarfGenerator");

            yield return ("DerivedTypes", """
                                          using DwarfMapper;
                                          namespace Demo;
                                          public class A { public int X { get; set; } }
                                          public class ADerived : A { public int Y { get; set; } }
                                          public class B { public int X { get; set; } }
                                          public class BDerived : B { public int Y { get; set; } }
                                          [DwarfMapper] public partial class M { [MapDerivedType(typeof(ADerived), typeof(BDerived))] [MapDerivedType(typeof(A), typeof(B))] public partial B Map(A a); }
                                          """, "DwarfGenerator");

            yield return ("Hooks", """
                                   using DwarfMapper;
                                   namespace Demo;
                                   public class A { public int X { get; set; } }
                                   public class B { public int X { get; set; } }
                                   [DwarfMapper] public partial class M
                                   {
                                       public partial B Map(A a);
                                       [AfterMap] private static void After(A a, B b) { }
                                   }
                                   """, "DwarfGenerator");

            yield return ("ReverseMap", """
                                        using DwarfMapper;
                                        namespace Demo;
                                        public class A { public int X { get; set; } }
                                        public class B { public int X { get; set; } }
                                        [DwarfMapper] public partial class M
                                        {
                                            [RoundTrip] public partial B ToB(A a);
                                            public partial A FromB(B b);
                                        }
                                        """, "DwarfGenerator");

            yield return ("CoLocatedGenerateMap", """
                                                  using DwarfMapper;
                                                  namespace Demo;
                                                  public class A { public int X { get; set; } }
                                                  [GenerateMap<A, B>] public sealed class B { public int X { get; set; } }
                                                  """, "DwarfGenerator");

            yield return ("RegistryBasic", """
                                           using DwarfMapper;
                                           namespace Demo;
                                           [MapTo(typeof(Dto))] public class Src { public int Id { get; set; } public string Name { get; set; } = ""; }
                                           public class Dto { public int Id { get; set; } public string Name { get; set; } = ""; }
                                           """, "MapToGenerator");

            yield return ("RegistryCollection", """
                                                using DwarfMapper;
                                                using System.Collections.Generic;
                                                namespace Demo;
                                                [MapTo(typeof(Dto))] public class Src { public List<int> Xs { get; set; } = new(); }
                                                public class Dto { public List<long> Xs { get; set; } = new(); }
                                                """, "MapToGenerator");

            // What the registry builds again and what it hands over (round 37, R-04): a list, a dictionary of objects and a set,
            // each with what tells its keys apart, an array of other elements, and the two guards of what nobody can change.
            yield return ("RegistryRebuiltCollections", """
                                                        #nullable enable
                                                        using DwarfMapper;
                                                        using System.Collections.Generic;
                                                        using System.Collections.Immutable;
                                                        namespace Demo;
                                                        public class Line { public int V { get; set; } }
                                                        public class LineDto { public int V { get; set; } }
                                                        [MapTo(typeof(Dto))]
                                                        public class Src
                                                        {
                                                            public List<Line> Lines { get; set; } = new();
                                                            public Dictionary<string, Line> ByName { get; set; } = new();
                                                            public Dictionary<int, List<int>> Groups { get; set; } = new();
                                                            public HashSet<string> Codes { get; set; } = new();
                                                            public int[] Counts { get; set; } = new int[0];
                                                            public ImmutableList<int> Fixed { get; set; } = ImmutableList<int>.Empty;
                                                            public ImmutableArray<int> Parts { get; set; }
                                                        }
                                                        public class Dto
                                                        {
                                                            public List<Line> Lines { get; set; } = new();
                                                            public Dictionary<string, LineDto> ByName { get; set; } = new();
                                                            public IReadOnlyDictionary<int, IReadOnlyList<int>> Groups { get; set; } = new Dictionary<int, IReadOnlyList<int>>();
                                                            public ISet<string> Codes { get; set; } = new HashSet<string>();
                                                            public long[] Counts { get; set; } = new long[0];
                                                            public ImmutableList<int> Fixed { get; set; } = ImmutableList<int>.Empty;
                                                            public ImmutableArray<int> Parts { get; set; }
                                                        }
                                                        """, "MapToGenerator");

            yield return ("RegistryNested", """
                                            using DwarfMapper;
                                            namespace Demo;
                                            public class Inner { public int V { get; set; } }
                                            public class InnerDto { public int V { get; set; } }
                                            [MapTo(typeof(Dto))] public class Src { public Inner I { get; set; } = new(); }
                                            public class Dto { public InnerDto I { get; set; } = new(); }
                                            """, "MapToGenerator");

            yield return ("RegistryInheritedDestination", """
                                                          using DwarfMapper;
                                                          namespace Demo;
                                                          public class DtoBase { public int Id { get; set; } }
                                                          public class Dto : DtoBase { public string Name { get; set; } = ""; }
                                                          [MapTo(typeof(Dto))]
                                                          public class Src { public int Id { get; set; } public string Name { get; set; } = ""; }
                                                          """, "MapToGenerator");

            yield return ("RegistryInheritedSource", """
                                                     using DwarfMapper;
                                                     namespace Demo;
                                                     public class SrcBase { public int Id { get; set; } }
                                                     [MapTo(typeof(Dto))]
                                                     public class Src : SrcBase { public string Name { get; set; } = ""; }
                                                     public class Dto { public int Id { get; set; } public string Name { get; set; } = ""; }
                                                     """, "MapToGenerator");

            // DWARF066 (round 32): two When-guarded members, one with its own non-null default (not reported - the
            // remedy the message names now works) and one whose default is a null in disguise (reported). No other case
            // in the corpus reports DWARF066 at all.
            yield return ("WhenGuardDefaults", """
                                               #nullable enable
                                               using DwarfMapper;
                                               namespace Demo;
                                               public class A { public string Title { get; set; } = ""; public string Note { get; set; } = ""; public bool Ready { get; set; } }
                                               public class B { public string Title { get; set; } = "(untitled)"; public string Note { get; set; } = null!; }
                                               [DwarfMapper]
                                               public partial class M
                                               {
                                                   private static bool IsReady(A a) => a.Ready;
                                                   [MapProperty(nameof(A.Title), nameof(B.Title), When = nameof(IsReady))]
                                                   [MapProperty(nameof(A.Note), nameof(B.Note), When = nameof(IsReady))]
                                                   public partial B Map(A a);
                                               }
                                               """, "DwarfGenerator");

            // A [MapNullSkip]-guarded member through a declared converter (round 32): the guard keeps the null away from
            // the converter's non-nullable parameter, so no DWARF070 - a false positive found migrating a consumer application.
            yield return ("SkipGuardedConverterArg", """
                                                     #nullable enable
                                                     using DwarfMapper;
                                                     namespace Demo;
                                                     public class Child { public int V { get; set; } }
                                                     public class ChildDto { public int V { get; set; } }
                                                     public class A { public Child? Child { get; set; } }
                                                     public class B { public ChildDto Child { get; set; } = new(); }
                                                     [DwarfMapper]
                                                     public partial class M
                                                     {
                                                         [MapNullSkip] public partial B Map(A a);
                                                         public partial ChildDto ToChildDto(Child c);
                                                     }
                                                     """, "DwarfGenerator");

            // [MapProperty(When = …, KeepDefault = true)] (round 32): a guarded member whose default IS a null, accepted -
            // no DWARF066 - beside a KeepDefault with no When guard, which accepts nothing (DWARF116).
            yield return ("KeepDefault", """
                                         #nullable enable
                                         using DwarfMapper;
                                         namespace Demo;
                                         public class A { public string Note { get; set; } = ""; public string Code { get; set; } = ""; public bool Ready { get; set; } }
                                         public class B { public string Note { get; set; } = null!; public string Code { get; set; } = ""; }
                                         [DwarfMapper]
                                         public partial class M
                                         {
                                             private static bool IsReady(A a) => a.Ready;
                                             [MapProperty(nameof(A.Note), nameof(B.Note), When = nameof(IsReady), KeepDefault = true)]
                                             [MapProperty(nameof(A.Code), nameof(B.Code), KeepDefault = true)]
                                             public partial B Map(A a);
                                         }
                                         """, "DwarfGenerator");

            // [MapClone] (round 32): a declared clone, accepted - no DWARF076 - beside a statement on a map between
            // two types, which accepts nothing (DWARF116), and a same-type map with no statement, whose DWARF076 names
            // the three ways to accept it. The diagnostics are in the hash, so this pins all three; no other case in
            // the corpus reports DWARF076 at all.
            yield return ("MapClone", """
                                      using DwarfMapper;
                                      namespace Demo;
                                      public class A { public int X { get; set; } public string Name { get; set; } = ""; }
                                      public class B { public int X { get; set; } public string Name { get; set; } = ""; }
                                      [DwarfMapper]
                                      public partial class M
                                      {
                                          [MapClone] public partial A Copy(A a);
                                          [MapClone] public partial B Map(A a);
                                          public partial B CopyB(B b);
                                      }
                                      """, "DwarfGenerator");

            // A dictionary VALUE differing only by its annotation (round 32): #100's value twin - a null value throws,
            // as a null collection element always has, instead of being copied bare (CS8601) and stored.
            yield return ("DictionaryNullableValueIntoNonNullable", """
                                                                    #nullable enable
                                                                    using DwarfMapper;
                                                                    using System.Collections.Generic;
                                                                    namespace Demo;
                                                                    public class A { public Dictionary<string, string?> Labels { get; set; } = new(); }
                                                                    public class B { public Dictionary<string, string> Labels { get; set; } = new(); }
                                                                    [DwarfMapper] public partial class M { public partial B Map(A a); }
                                                                    """, "DwarfGenerator");

            // [MapProperty(AllowNull = true)] (round 32): one statement that accepts a null - no DWARF070, the '!' kept -
            // and one with nothing to accept, which is DWARF116. The diagnostics are in the hash, so this pins both.
            yield return ("AllowNullMember", """
                                             #nullable enable
                                             using DwarfMapper;
                                             namespace Demo;
                                             public class A { public string? Name { get; set; } public string Code { get; set; } = ""; }
                                             public class B { public string Name { get; set; } = ""; public string Code { get; set; } = ""; }
                                             [DwarfMapper]
                                             public partial class M
                                             {
                                                 [MapProperty(nameof(A.Name), nameof(B.Name), AllowNull = true)]
                                                 [MapProperty(nameof(A.Code), nameof(B.Code), AllowNull = true)]
                                                 public partial B Map(A a);
                                             }
                                             """, "DwarfGenerator");

            // DWARFR15 (2026-10-11): every edge the registry used to emit bare - CS8601/CS8619 in its .g.cs - in one
            // nullable-enabled source, plus the invariant widening that is forgiven but not reported. The runner
            // compiles with nullable disabled by default, so the case states its own context.
            yield return ("RegistryNullableIntoNonNullable", """
                                                             #nullable enable
                                                             using DwarfMapper;
                                                             using System.Collections.Generic;
                                                             namespace Demo;
                                                             [MapTo(typeof(Dto))]
                                                             public class Src
                                                             {
                                                                 public string? Name { get; set; }
                                                                 public List<string?> Tags { get; set; } = new();
                                                                 public Dictionary<string, string?> Lookup { get; set; } = new();
                                                                 public List<string> Widened { get; set; } = new();
                                                             }
                                                             public class Dto
                                                             {
                                                                 public string Name { get; set; } = "";
                                                                 public List<string> Tags { get; set; } = new();
                                                                 public Dictionary<string, string> Lookup { get; set; } = new();
                                                                 public List<string?> Widened { get; set; } = new();
                                                             }
                                                             """, "MapToGenerator");

            // [MapNullSkip] around every value expression that tests for null (round 36): the reference and value lifts,
            // the unwrap with and without a converter, a shared collection, converter arguments that used to be
            // forgiven, and the recursion-capable calls under Preserve and through a None-mode depth companion; MF
            // repeats the lift and the unwrap on a destination a [MapConstructor] factory builds, whose members a loop
            // of their own assigns. The corpus had none of these under the guard, so the null test each repeated
            // inside it was pinned nowhere (NullSkipGuardRepeatsNoNullTestTests). Substituted is the member whose own
            // NullSubstitute keeps it out of the guard (NullSubstituteUnderNullSkipTests).
            yield return ("SkipGuardedValues", """
                                               #nullable enable
                                               using System.Collections.Generic;
                                               using DwarfMapper;
                                               namespace Demo;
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
                                                   public string? Substituted { get; set; }
                                               }
                                               public class B
                                               {
                                                   public ChildDto? Lifted { get; set; }
                                                   public ChildDto Forgiving { get; set; } = new();
                                                   public ChildDto Declared { get; set; } = new();
                                                   public LeafDto Synth { get; set; } = new();
                                                   public LeafDto? SynthLift { get; set; }
                                                   public E2? KindLift { get; set; }
                                                   public E2 KindThrow { get; set; }
                                                   public int Count { get; set; }
                                                   public IReadOnlyList<int>? Shared { get; set; }
                                                   public string Substituted { get; set; } = "";
                                               }
                                               [DwarfMapper]
                                               public partial class M
                                               {
                                                   [MapNullSkip]
                                                   [MapShare(nameof(B.Shared))]
                                                   [MapProperty(nameof(A.Substituted), nameof(B.Substituted), NullSubstitute = "n/a")]
                                                   public partial B Map(A a);
                                                   public partial ChildDto ToChildDto(Child c);
                                               }
                                               public class Node { public Node? Next { get; set; } public Node Must { get; set; } = null!; }
                                               public class NodeDto { public NodeDto? Next { get; set; } public NodeDto Must { get; set; } = null!; }
                                               [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]
                                               public partial class MP { [MapNullSkip] public partial NodeDto Map(Node n); }
                                               [DwarfMapper]
                                               public partial class MN { [MapNullSkip] public partial NodeDto Map(Node n); }
                                               public class FA { public Child? Lifted { get; set; } public int? Count { get; set; } }
                                               public class FB { public ChildDto? Lifted { get; set; } public int Count { get; set; } }
                                               [DwarfMapper(SkipNullSourceMembers = true)]
                                               [GenerateMap<FA, FB>]
                                               [MapConstructor<FA, FB>(nameof(Make))]
                                               public partial class MF
                                               {
                                                   private static FB Make(FA a) => new FB();
                                                   public partial ChildDto ToChildDto(Child c);
                                               }
                                               """, "DwarfGenerator");

            // An update-into method under reference handling (round 37, E-08 and E-08b). The update builds its context in
            // the mapper's mode and puts its own root in it: Preserve registers the destination being updated, SetNull
            // enters the source. A struct source gets the SetNull context with no entry, and a create map between two
            // structs still builds that context for the pairs below it. The corpus had no update-into under either mode,
            // so the two root lines were pinned nowhere: the mutation run over the fix left their text alive.
            yield return ("UpdateIntoReferenceModes", """
                                                      #nullable enable
                                                      using System.Collections.Generic;
                                                      using DwarfMapper;
                                                      namespace Demo;
                                                      public class Folder { public string Name { get; set; } = ""; public List<Doc> Docs { get; set; } = new(); }
                                                      public class Doc { public int Id { get; set; } public Folder? Owner { get; set; } }
                                                      public class FolderDto { public string Name { get; set; } = ""; public List<DocDto> Docs { get; set; } = new(); }
                                                      public class DocDto { public int Id { get; set; } public FolderDto? Owner { get; set; } }
                                                      public struct Wrap { public Folder? Head { get; set; } }
                                                      public class WrapDto { public FolderDto? Head { get; set; } }
                                                      public struct WrapValue { public FolderDto? Head { get; set; } }
                                                      [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]
                                                      public partial class MP
                                                      {
                                                          public partial FolderDto Map(Folder f);
                                                          public partial void Update(Folder f, FolderDto d);
                                                      }
                                                      [DwarfMapper(OnCycle = OnCycleStrategy.SetNull)]
                                                      public partial class MS
                                                      {
                                                          public partial FolderDto Map(Folder f);
                                                          public partial void Update(Folder f, FolderDto d);
                                                          public partial void UpdateWrap(Wrap w, WrapDto d);
                                                          public partial WrapValue MapWrap(Wrap w);
                                                      }
                                                      """, "DwarfGenerator");

            // OnCycle = SetNull on a recursive pair built through a constructor: two named arguments and three members
            // left for the object initializer (round 37). The mutation run over E-03, which re-indented this part of the
            // guarded body, found it covered but pinned by no golden case: dropping an argument name, the line break
            // before the initializer, an indentation or the comma after an initializer member changed no test result.
            yield return ("SetNullConstructorArguments", """
                                                         #nullable enable
                                                         using DwarfMapper;
                                                         namespace Demo;
                                                         public class Node { public int Id { get; set; } public string Name { get; set; } = ""; public int V { get; set; } public string Note { get; set; } = ""; public Node? Next { get; set; } }
                                                         public class NodeDto
                                                         {
                                                             public NodeDto(int id, string name) { Id = id; Name = name; }
                                                             public int Id { get; }
                                                             public string Name { get; }
                                                             public int V { get; set; }
                                                             public string Note { get; set; } = "";
                                                             public NodeDto? Next { get; set; }
                                                         }
                                                         [DwarfMapper(OnCycle = OnCycleStrategy.SetNull)]
                                                         public partial class M { public partial NodeDto Map(Node n); }
                                                         """, "DwarfGenerator");

            // A [MapConstructor] factory beside an unflatten target, in the default mode (round 37, E-04). The factory
            // branch of the default body wrote `__dwarf_target.Address.City` straight after the factory call and threw
            // NullReferenceException when the factory left Address null; it now creates the intermediate first, after
            // the member loop. No golden case had a factory and an unflatten target on one pair.
            yield return ("ConstructorFactoryUnflatten", """
                                                         #nullable enable
                                                         using DwarfMapper;
                                                         namespace Demo;
                                                         public class Order { public int Id { get; set; } public string City { get; set; } = ""; }
                                                         public class AddressDto { public string City { get; set; } = ""; public string Zip { get; set; } = ""; }
                                                         public class OrderDto { public int Id { get; set; } public string Tag { get; set; } = ""; public AddressDto? Address { get; set; } }
                                                         [DwarfMapper]
                                                         [GenerateMap<Order, OrderDto>]
                                                         [MapConstructor<Order, OrderDto>(nameof(Create))]
                                                         [MapIgnore<OrderDto>(nameof(OrderDto.Tag))]
                                                         [MapProperty<Order, OrderDto>(nameof(Order.City), "Address.City")]
                                                         public partial class M
                                                         {
                                                             private static OrderDto Create(Order o) => new OrderDto { Tag = "made" };
                                                         }
                                                         """, "DwarfGenerator");

            // Deferred members under OnCycle = SetNull (round 37). The create map of a recursive pair writes its When
            // member after construction, inside the guard; the update-into writes its When-guarded recursive member
            // with the context and depth 0. The mutation run over E-04, which touched both calls, found their text
            // pinned by no golden case: an empty indentation, or an empty depth argument, changed no test result.
            yield return ("SetNullDeferredMembers", """
                                                    #nullable enable
                                                    using DwarfMapper;
                                                    namespace Demo;
                                                    public class Node { public int V { get; set; } public string? Label { get; set; } public Node? Next { get; set; } }
                                                    public class NodeDto { public int V { get; set; } public string? Label { get; set; } public NodeDto? Next { get; set; } }
                                                    [DwarfMapper(OnCycle = OnCycleStrategy.SetNull)]
                                                    public partial class M
                                                    {
                                                        private static bool Labelled(Node n) => n.Label is not null;
                                                        private static bool Linked(Node n) => n.Next is not null;
                                                        [MapProperty(nameof(Node.Label), nameof(NodeDto.Label), When = nameof(Labelled))]
                                                        public partial NodeDto Map(Node n);
                                                        [MapProperty(nameof(Node.Next), nameof(NodeDto.Next), When = nameof(Linked))]
                                                        public partial void Update(Node n, NodeDto d);
                                                    }
                                                    """, "DwarfGenerator");

            // A plain and a nullable-element source of one shape, mapped to one destination (round 37, C-01). The
            // helpers were named on the plain type, so the member mapped first wrote one helper for both. No golden
            // case had the two side by side: every corpus source of a shape carried one annotation.
            yield return ("CollectionHelperPerNullableSource", """
                                                               #nullable enable
                                                               using System.Collections.Generic;
                                                               using DwarfMapper;
                                                               namespace Demo;
                                                               public class Src
                                                               {
                                                                   public List<string> A { get; set; } = new();
                                                                   public List<string?> B { get; set; } = new();
                                                                   public Dictionary<string, string> C { get; set; } = new();
                                                                   public Dictionary<string, string?> D { get; set; } = new();
                                                               }
                                                               public class Dst
                                                               {
                                                                   public List<string> A { get; set; } = new();
                                                                   public List<string> B { get; set; } = new();
                                                                   public Dictionary<string, string> C { get; set; } = new();
                                                                   public Dictionary<string, string> D { get; set; } = new();
                                                               }
                                                               [DwarfMapper]
                                                               public partial class M { public partial Dst Map(Src s); }
                                                               """, "DwarfGenerator");

            // [MapDenseEnumKeys] over a nullable and a plain reference value, into a generic inline array (round 37,
            // C-11). The helper's signature carries both types' annotations, and each pair gets its own helper. The
            // corpus's one other dense case maps `int` into a non-generic inline array.
            yield return ("DenseEnumNullableValue", """
                                                    #nullable enable
                                                    using System.Collections.Generic;
                                                    using System.Runtime.CompilerServices;
                                                    using DwarfMapper;
                                                    namespace Demo;
                                                    public enum Platform { Web = 0, Ios = 1, Android = 2 }
                                                    [InlineArray(3)] public struct Buf3<T> { private T _e0; }
                                                    public sealed class Src
                                                    {
                                                        public Dictionary<Platform, string?> Notes { get; set; } = new();
                                                        public Dictionary<Platform, string> Names { get; set; } = new();
                                                    }
                                                    public sealed class Dst { public Buf3<string?> Notes { get; set; } public Buf3<string> Names { get; set; } }
                                                    [DwarfMapper]
                                                    public partial class M
                                                    {
                                                        [MapDenseEnumKeys(nameof(Dst.Notes))]
                                                        [MapDenseEnumKeys(nameof(Dst.Names))]
                                                        public partial Dst Map(Src s);
                                                    }
                                                    """, "DwarfGenerator");

            // A null into a nullable struct (round 37, C-16): the lift casts to the destination's type, as a member, a
            // constructor argument and a flattened graph's node. No case here lifted any of them into a Nullable<T>, so
            // the untyped null went through the struct's own operator with the whole corpus green.
            yield return ("NullIntoNullableStruct", """
                                                    #nullable enable
                                                    using System.Collections.Generic;
                                                    using DwarfMapper;
                                                    namespace Demo;
                                                    public struct UserId
                                                    {
                                                        public string Text;
                                                        public static implicit operator UserId(string text) => new UserId { Text = text };
                                                    }
                                                    public struct Money { public int Cents { get; set; } }
                                                    public struct Price { public int Cents { get; set; } }
                                                    public class Src { public string? Id { get; set; } public Money? Cost { get; set; } }
                                                    public record Dst(UserId? Id) { public Price? Cost { get; set; } }
                                                    public class Node { public string? Id { get; set; } public Money? Cost { get; set; } public Node? Next { get; set; } }
                                                    public class NodeDto { public UserId? Id { get; set; } public Price? Cost { get; set; } }
                                                    public class Root { public List<Node> Entries { get; set; } = new(); }
                                                    public class RootDto { public List<NodeDto> Nodes { get; set; } = new(); }
                                                    [DwarfMapper]
                                                    public partial class M
                                                    {
                                                        public partial Dst Map(Src s);
                                                        [FlattenGraph(nameof(Root.Entries), nameof(RootDto.Nodes))]
                                                        public partial RootDto Map(Root r);
                                                    }
                                                    """, "DwarfGenerator");

            // Hooks whose name the mapper gives another method too (round 37, H-04): the call writes the types the hook
            // declares, or C# takes the overload closer to the map's. The one hook case above has its name to itself.
            yield return ("OverloadedHooks", """
                                             #nullable enable
                                             using DwarfMapper;
                                             namespace Demo;
                                             public class Animal { public int X { get; set; } }
                                             public class Dog : Animal { }
                                             public class AnimalDto { public int X { get; set; } }
                                             public class DogDto : AnimalDto { }
                                             [DwarfMapper]
                                             public partial class M
                                             {
                                                 public partial DogDto Map(Dog s);
                                                 [BeforeMap] private void Check(Animal s) { }
                                                 private void Check(Dog s) { }
                                                 [AfterMap] private void Finish(Animal s, AnimalDto d) { }
                                                 [AfterMap] private void Finish(Dog s, DogDto d) { }
                                             }
                                             """, "DwarfGenerator");

            // Hooks behind a dispatch (round 37, M-05): the map of the arm runs them, and the dispatch asks which arm it is
            // to run them for the one that is a method written by hand. No case above has both a dispatch and a hook.
            yield return ("DispatchHooks", """
                                           #nullable enable
                                           using DwarfMapper;
                                           namespace Demo;
                                           public abstract class Animal { public int X { get; set; } }
                                           public class Dog : Animal { }
                                           public class Cat : Animal { }
                                           public abstract class AnimalDto { public int X { get; set; } }
                                           public class DogDto : AnimalDto { }
                                           public class CatDto : AnimalDto { }
                                           [DwarfMapper]
                                           public partial class M
                                           {
                                               [MapDerivedType<Dog, DogDto>]
                                               [MapDerivedType<Cat, CatDto>]
                                               public partial AnimalDto Map(Animal s);
                                               private static CatDto Convert(Cat s) => new CatDto { X = s.X };
                                               [BeforeMap] private void Check(Animal s) { }
                                               [AfterMap] private void Finish(Animal s, AnimalDto d) { }
                                           }
                                           """, "DwarfGenerator");

            // Hooks of a nested object under Preserve (round 37, E-02): after the identity lookup, and what a ref hook leaves
            // is registered again. The hook case above is a flat map in the default mode.
            yield return ("PreservedHooks", """
                                            #nullable enable
                                            using DwarfMapper;
                                            namespace Demo;
                                            public class Node { public int X { get; set; } public Node? Next { get; set; } }
                                            public class NodeDto { public int X { get; set; } public NodeDto? Next { get; set; } }
                                            [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]
                                            public partial class M
                                            {
                                                public partial NodeDto Map(Node s);
                                                [BeforeMap] private void Check(Node s) { }
                                                [AfterMap] private void Finish(ref NodeDto d) { }
                                            }
                                            """, "DwarfGenerator");

            // Under Preserve a declared map that another map calls takes the identity map of its caller (round 37, M-08): a
            // plain map and a dispatch, from a member, a list and an immutable array. The dispatch keeps the identity of the
            // arm a method by hand maps. In every Preserve case above, the maps that share an object are nested ones.
            yield return ("SharedIdentity", """
                                            #nullable enable
                                            using System.Collections.Generic;
                                            using System.Collections.Immutable;
                                            using DwarfMapper;
                                            namespace Demo;
                                            public class Tag { public int Id { get; set; } }
                                            public class TagDto { public int Id { get; set; } }
                                            public abstract class Animal { public int X { get; set; } }
                                            public class Dog : Animal { public Tag? Tag { get; set; } }
                                            public class Cat : Animal { }
                                            public abstract class AnimalDto { public int X { get; set; } }
                                            public class DogDto : AnimalDto { public TagDto? Tag { get; set; } }
                                            public class CatDto : AnimalDto { }
                                            public class Zoo { public Animal? Star { get; set; } public List<Animal> All { get; set; } = new(); public ImmutableArray<Tag> Tags { get; set; } }
                                            public class ZooDto { public AnimalDto? Star { get; set; } public List<AnimalDto> All { get; set; } = new(); public ImmutableArray<TagDto> Tags { get; set; } }
                                            [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve, AutoNest = false)]
                                            public partial class M
                                            {
                                                public partial ZooDto Map(Zoo s);
                                                [MapDerivedType<Dog, DogDto>]
                                                [MapDerivedType<Cat, CatDto>]
                                                public partial AnimalDto Map(Animal s);
                                                public partial DogDto Map(Dog s);
                                                public partial TagDto Map(Tag s);
                                                private static CatDto Convert(Cat s) => new CatDto { X = s.X };
                                                [AfterMap] private void Finish(Animal s, AnimalDto d) { }
                                            }
                                            """, "DwarfGenerator");

            // The directives that say how a member is copied, and the share that needs none, for the arguments of a
            // constructor and for a flattened member (round 37, M-01 and M-29). Every case above has them on members the map
            // assigns from the source member of that name.
            yield return ("CopiedArguments", """
                                             #nullable enable
                                             using System.Collections.Generic;
                                             using System.Collections.Immutable;
                                             using System.Runtime.CompilerServices;
                                             using DwarfMapper;
                                             namespace Demo;
                                             public enum Kind { A, B }
                                             [InlineArray(2)] public struct Slots { private int _e0; }
                                             public class Deep { public ImmutableList<string> Tags { get; set; } = ImmutableList<string>.Empty; }
                                             public class Src { public int[] Items { get; set; } = new[] { 1 }; public IReadOnlyList<string> Names { get; set; } = new List<string>(); public Dictionary<Kind, int> Counts { get; set; } = new(); public ImmutableList<string> Marks { get; set; } = ImmutableList<string>.Empty; public Deep Deep { get; set; } = new(); }
                                             public record Dst(uint[] Items, IReadOnlyList<string> Names, Slots Counts, ImmutableList<string> Marks) { public ImmutableList<string> Tags { get; set; } = ImmutableList<string>.Empty; }
                                             [DwarfMapper]
                                             public partial class M
                                             {
                                                 [Reinterpret(nameof(Dst.Items))]
                                                 [MapShare(nameof(Dst.Names))]
                                                 [MapDenseEnumKeys(nameof(Dst.Counts))]
                                                 [Flatten(nameof(Src.Deep))]
                                                 public partial Dst Map(Src s);
                                             }
                                             """, "DwarfGenerator");

            // Two maps that have helpers for themselves: one that a member names with Use, and one that takes a parameter more.
            // What they say about a user holds for the users inside the one they map, in whatever holds them, and for no other
            // (round 37, M-39 and M-42). No case above has a map of either kind that leads back to its own pair.
            yield return ("HelpersOfOneMap", """
                                             #nullable enable
                                             using System.Collections.Generic;
                                             using DwarfMapper;
                                             namespace Demo;
                                             public class User { public string Name { get; set; } = ""; public int Tenant { get; set; } public List<User> Staff { get; set; } = new(); public Dictionary<string, User> Named { get; set; } = new(); public Team? Team { get; set; } }
                                             public class UserDto { public string Name { get; set; } = ""; public int Tenant { get; set; } public List<UserDto> Staff { get; set; } = new(); public Dictionary<string, UserDto> Named { get; set; } = new(); public TeamDto? Team { get; set; } }
                                             public class Team { public User? Lead { get; set; } }
                                             public class TeamDto { public UserDto? Lead { get; set; } }
                                             public class Ticket { public User By { get; set; } = new(); public User For { get; set; } = new(); public List<User> Readers { get; set; } = new(); }
                                             public class TicketDto { public UserDto By { get; set; } = new(); public UserDto For { get; set; } = new(); public List<UserDto> Readers { get; set; } = new(); }
                                             [DwarfMapper]
                                             public partial class M
                                             {
                                                 [MapProperty(nameof(Ticket.By), nameof(TicketDto.By), Use = nameof(Short))]
                                                 public partial TicketDto Map(Ticket t);
                                                 [MapIgnore(nameof(UserDto.Name))]
                                                 public partial UserDto Short(User u);
                                                 [MapIgnore(nameof(UserDto.Team))]
                                                 public partial UserDto Map(User u, int tenant);
                                             }
                                             """, "DwarfGenerator");

            // Where a hook is called from, for the maps no case above has one in: an update, a map that starts from what a
            // factory made, and both ends of a map that keeps track of the objects it is in.
            yield return ("UpdateAndFactoryHooks", """
                                                   #nullable enable
                                                   using DwarfMapper;
                                                   namespace Demo;
                                                   public class Src { public int X { get; set; } }
                                                   public class Dst { public int X { get; set; } }
                                                   public class Made { public int X { get; set; } }
                                                   [DwarfMapper]
                                                   [GenerateMap<Src, Made>]
                                                   [MapConstructor<Src, Made>(nameof(Make))]
                                                   public partial class M
                                                   {
                                                       public partial void Update(Src s, Dst d);
                                                       private static Made Make(Src s) => new Made();
                                                       [BeforeMap] private void Check(Src s) { }
                                                       [AfterMap] private void Finish(Src s, Dst d) { }
                                                       [AfterMap] private void Complete(Src s, Made d) { }
                                                   }
                                                   """, "DwarfGenerator");

            yield return ("SetNullHooks", """
                                          #nullable enable
                                          using DwarfMapper;
                                          namespace Demo;
                                          public class Node { public int Id { get; set; } public Node? Next { get; set; } }
                                          public class NodeDto { public int Id { get; set; } public NodeDto? Next { get; set; } }
                                          [DwarfMapper(OnCycle = OnCycleStrategy.SetNull)]
                                          public partial class M
                                          {
                                              public partial NodeDto Map(Node n);
                                              [BeforeMap] private void Check(Node n) { }
                                              [AfterMap] private void Finish(Node n, NodeDto d) { }
                                          }
                                          """, "DwarfGenerator");

            // The graph of HeteroFlattenGraph into an array: the walk fills a list, and a helper of its own makes the array of it.
            yield return ("HeteroFlattenGraphIntoArray", """
                                                         using DwarfMapper;
                                                         using System;
                                                         using System.Collections.Generic;
                                                         namespace Demo;
                                                         public abstract class FsNode { public string Name { get; set; } = ""; }
                                                         public class Folder : FsNode { public List<FsNode> Children { get; set; } = new(); }
                                                         public class FileNode : FsNode { public long Size { get; set; } }
                                                         public abstract class FsNodeDto { public string Name { get; set; } = ""; }
                                                         public class FolderDto : FsNodeDto { public List<FsNodeDto>? Children { get; set; } }
                                                         public class FileNodeDto : FsNodeDto { public long Size { get; set; } }
                                                         public class Tree { public FsNode? Root { get; set; } }
                                                         public class TreeDto { public FsNodeDto[] Nodes { get; set; } = Array.Empty<FsNodeDto>(); }
                                                         [DwarfMapper]
                                                         public partial class M
                                                         {
                                                             [FlattenGraph(nameof(Tree.Root), nameof(TreeDto.Nodes))]
                                                             [MapDerivedType<Folder, FolderDto>]
                                                             [MapDerivedType<FileNode, FileNodeDto>]
                                                             public partial TreeDto Map(Tree t);
                                                         }
                                                         """, "DwarfGenerator");

            // A collection that is a struct, with a '?' and without: each helper takes it with one and reads the value in it.
            yield return ("StructCollections", """
                                               #nullable enable
                                               using DwarfMapper;
                                               using System.Collections;
                                               using System.Collections.Generic;
                                               using System.Collections.Immutable;
                                               namespace Demo;
                                               public struct Point { public int X { get; set; } }
                                               public struct Place { public int X { get; set; } }
                                               public struct Prices : IReadOnlyDictionary<string, int>
                                               {
                                                   private readonly Dictionary<string, int> _all;
                                                   public Prices(Dictionary<string, int> all) { _all = all; }
                                                   public int Count => _all.Count;
                                                   public int this[string key] => _all[key];
                                                   public IEnumerable<string> Keys => _all.Keys;
                                                   public IEnumerable<int> Values => _all.Values;
                                                   public bool ContainsKey(string key) => _all.ContainsKey(key);
                                                   public bool TryGetValue(string key, out int value) => _all.TryGetValue(key, out value);
                                                   public IEnumerator<KeyValuePair<string, int>> GetEnumerator() => _all.GetEnumerator();
                                                   IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
                                               }
                                               public class Src
                                               {
                                                   public ImmutableArray<int>? Numbers { get; set; }
                                                   public ImmutableArray<int>? Wide { get; set; }
                                                   public ImmutableArray<Point>? Points { get; set; }
                                                   public ImmutableArray<string>? Names { get; set; }
                                                   public ImmutableArray<string> Tags { get; set; }
                                                   public Prices? Prices { get; set; }
                                               }
                                               public class Dst
                                               {
                                                   public List<int> Numbers { get; set; } = new();
                                                   public ImmutableArray<long>? Wide { get; set; }
                                                   public Place[] Points { get; set; } = new Place[0];
                                                   public string[]? Names { get; set; }
                                                   public ImmutableHashSet<string> Tags { get; set; } = ImmutableHashSet<string>.Empty;
                                                   public Dictionary<string, int> Prices { get; set; } = new();
                                               }
                                               [DwarfMapper]
                                               public partial class M { public partial Dst Map(Src s); }
                                               """, "DwarfGenerator");

            // Walks of one mapper over the same nodes: from a node and from a list of them, and with arms of their own. Each has a
            // helper of its own, and those of a node are shared.
            yield return ("SeveralWalks", """
                                          using DwarfMapper;
                                          using System.Collections.Generic;
                                          namespace Demo;
                                          public abstract class Node { public int Id { get; set; } }
                                          public class Leaf : Node { public Node? Next { get; set; } }
                                          public class Twig : Node { public int Size { get; set; } }
                                          public abstract class NodeDto { public int Id { get; set; } }
                                          public class LeafDto : NodeDto { }
                                          public class TwigDto : NodeDto { public int Size { get; set; } }
                                          public class Tree { public Node? Root { get; set; } public List<Node> Roots { get; set; } = new(); }
                                          public class TreeDto { public List<NodeDto> One { get; set; } = new(); public List<NodeDto> All { get; set; } = new(); }
                                          public class LeavesDto { public List<NodeDto> One { get; set; } = new(); }
                                          [DwarfMapper]
                                          public partial class M
                                          {
                                              [FlattenGraph(nameof(Tree.Root), nameof(TreeDto.One))]
                                              [FlattenGraph(nameof(Tree.Roots), nameof(TreeDto.All))]
                                              [MapDerivedType<Leaf, LeafDto>]
                                              [MapDerivedType<Twig, TwigDto>]
                                              public partial TreeDto ToTree(Tree t);

                                              [FlattenGraph(nameof(Tree.Root), nameof(LeavesDto.One))]
                                              [MapDerivedType<Leaf, LeafDto>]
                                              public partial LeavesDto ToLeaves(Tree t);
                                          }
                                          """, "DwarfGenerator");

            // Dictionaries of objects in the two modes that keep a context: each helper hands it on to the map of the values, and
            // under Preserve the one that fills a dictionary somebody else may hold registers it first.
            yield return ("PreservedDictionaries", """
                                                   #nullable enable
                                                   using DwarfMapper;
                                                   using System.Collections.Generic;
                                                   using System.Collections.Immutable;
                                                   namespace Demo;
                                                   public class Item { public int N { get; set; } }
                                                   public class ItemDto { public int N { get; set; } }
                                                   public class Src { public Dictionary<int, Item> D { get; set; } = new(); public Dictionary<int, Item> I { get; set; } = new(); }
                                                   public class Dst { public Dictionary<int, ItemDto> D { get; set; } = new(); public ImmutableDictionary<int, ItemDto> I { get; set; } = ImmutableDictionary<int, ItemDto>.Empty; }
                                                   [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)] public partial class M { public partial Dst Map(Src s); }
                                                   """, "DwarfGenerator");

            yield return ("SetNullDictionaries", """
                                                 #nullable enable
                                                 using DwarfMapper;
                                                 using System.Collections.Generic;
                                                 using System.Collections.Immutable;
                                                 namespace Demo;
                                                 public class Item { public int N { get; set; } }
                                                 public class ItemDto { public int N { get; set; } }
                                                 public class Src { public Dictionary<int, Item> D { get; set; } = new(); public Dictionary<int, Item> I { get; set; } = new(); }
                                                 public class Dst { public Dictionary<int, ItemDto> D { get; set; } = new(); public ImmutableDictionary<int, ItemDto> I { get; set; } = ImmutableDictionary<int, ItemDto>.Empty; }
                                                 [DwarfMapper(OnCycle = OnCycleStrategy.SetNull)] public partial class M { public partial Dst Map(Src s); }
                                                 """, "DwarfGenerator");
        }

        private static string Mapper(string methodDeclaration)
        {
            return $$"""
                     using DwarfMapper;
                     namespace Demo;
                     public class A { public int X { get; set; } public string Name { get; set; } = ""; }
                     public class B { public int X { get; set; } public string Name { get; set; } = ""; }
                     [DwarfMapper] public partial class M { {{methodDeclaration}} }
                     """;
        }
    }
}
