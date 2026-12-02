// SPDX-License-Identifier: GPL-2.0-only

using System.Threading.Tasks;
using Xunit;
using static VerifyXunit.Verifier;

namespace DwarfMapper.Generator.Tests
{
    public partial class SnapshotSuite
    {
        // ── Update-into-existing: void Map(S src, T dest) ─────────────────────────
        [Fact]
        public Task Snap_MapInto_Void()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int Id { get; set; } public string Name { get; set; } = ""; public long Score { get; set; } }
                               public class D { public int Id { get; set; } public string Name { get; set; } = ""; public int Score { get; set; } }
                               [DwarfMapper]
                               public partial class M { public partial void Update(S src, D dest); }
                               """;
            var (_, generated) = GeneratorTestHarness.Run(src);
            return Verify(generated);
        }

        // ── Update-into-existing: T Map(S src, T dest) (fluent return) ────────────
        [Fact]
        public Task Snap_MapInto_Return()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int Id { get; set; } }
                               public class D { public int Id { get; set; } }
                               [DwarfMapper]
                               public partial class M { public partial D Update(S src, D dest); }
                               """;
            var (_, generated) = GeneratorTestHarness.Run(src);
            return Verify(generated);
        }

        // ── Zero-alloc span map: void Map(ReadOnlySpan<S> src, Span<D> dst) ───────
        [Fact]
        public Task Snap_SpanMap_Scalar()
        {
            // int -> double: an implicit conversion that is not one Vector.Widen step, so the element loop (round 35 T6
            // moved int -> long onto the widen loop, which Snap_Golden_SpanMapWiden shows).
            const string src = """
                               using System;
                               using DwarfMapper;
                               namespace Demo;
                               [DwarfMapper]
                               public partial class M { public partial void Map(ReadOnlySpan<int> src, Span<double> dst); }
                               """;
            var (_, generated) = GeneratorTestHarness.Run(src);
            return Verify(generated);
        }

        // ── Async streaming map: IAsyncEnumerable<D> Map(IAsyncEnumerable<S> src) ──
        [Fact]
        public Task Snap_AsyncStreamMap()
        {
            const string src = """
                               using System.Collections.Generic;
                               using DwarfMapper;
                               namespace Demo;
                               public class S { public int Id { get; set; } public long Score { get; set; } }
                               public class D { public int Id { get; set; } public int Score { get; set; } }
                               [DwarfMapper]
                               public partial class M { public partial IAsyncEnumerable<D> Map(IAsyncEnumerable<S> src); }
                               """;
            var (_, generated) = GeneratorTestHarness.Run(src);
            return Verify(generated);
        }
    }
}
