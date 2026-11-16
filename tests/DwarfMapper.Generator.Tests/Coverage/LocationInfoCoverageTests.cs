// SPDX-License-Identifier: GPL-2.0-only

// Covers: LocationInfo.From — Location.None/null/real-location arms, plus the stale-span guard (+1 more)
using System;
using DwarfMapper.Generator.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Xunit;

// Coverage suite for DwarfMapper.Generator.Diagnostics.LocationInfo.
// Techniques: unit, adversary, defensive, deterministic, fixture.
namespace DwarfMapper.Generator.Tests.Coverage
{
    /// <summary>
    ///     Tests for <c>LocationInfo</c> value record — covers both branches of <c>From()</c>
    ///     plus value equality and <c>ToLocation()</c>.
    /// </summary>
    public class LocationInfoCoverageTests
    {
        // ─── From(Location.None) — the no-location branch ─────────────────────────

        [Fact]
        public void From_Location_None_returns_null()
        {
            var result = LocationInfo.From(Location.None);
            Assert.Null(result);
        }

        [Fact]
        public void From_null_location_returns_null()
        {
            // The From() implementation guards: if (location is null || location.SourceTree is null)
            var result = LocationInfo.From(null!);
            Assert.Null(result);
        }

        // ─── From(real location) — the file/span branch ────────────────────────────

        [Fact]
        public void From_real_location_returns_non_null_with_file_and_span()
        {
            var (location, expectedFile, expectedSpan) = BuildLocation(
                "namespace Test { class C { } }",
                "TestFile.cs");

            var info = LocationInfo.From(location);

            Assert.NotNull(info);
            Assert.Equal(expectedFile, info.FilePath);
            Assert.Equal(expectedSpan, info.TextSpan);
        }

        [Fact]
        public void From_real_location_LineSpan_is_populated()
        {
            var (location, _, _) = BuildLocation(
                "namespace Test { class C { } }",
                "TestFile2.cs");

            var info = LocationInfo.From(location);

            Assert.NotNull(info);
            Assert.True(info.LineSpan.Start.Line >= 0);
            Assert.True(info.LineSpan.Start.Character >= 0);
        }

        // ─── ToLocation() ─────────────────────────────────────────────────────────

        [Fact]
        public void ToLocation_returns_non_null_location()
        {
            // LocationInfo.ToLocation() calls Location.Create(FilePath, TextSpan, LineSpan).
            // That creates a file-path-based location (no SourceTree reference), so
            // SourceTree is null on the returned location, but GetMappedLineSpan().Path
            // and SourceSpan are set.
            var info = new LocationInfo("RoundTrip.cs",
                new TextSpan(6, 4),
                new LinePositionSpan(new LinePosition(0, 6), new LinePosition(0, 10)));

            var loc = info.ToLocation();

            Assert.NotNull(loc);
            Assert.Equal(new TextSpan(6, 4), loc.SourceSpan);
            // The path is accessible via GetMappedLineSpan (file-based location).
            Assert.Equal("RoundTrip.cs", loc.GetMappedLineSpan().Path);
        }

        // ─── Value equality ────────────────────────────────────────────────────────

        [Fact]
        public void Two_LocationInfo_with_same_values_are_equal()
        {
            var span1 = new TextSpan(10, 5);
            var lineSpan1 = new LinePositionSpan(new LinePosition(1, 2), new LinePosition(1, 7));

            var a = new LocationInfo("file.cs", span1, lineSpan1);
            var b = new LocationInfo("file.cs", span1, lineSpan1);

            Assert.Equal(a, b);
            Assert.True(a == b);
            Assert.False(a != b);
            Assert.Equal(a.GetHashCode(), b.GetHashCode());
        }

        [Fact]
        public void Two_LocationInfo_with_different_file_are_not_equal()
        {
            var span = new TextSpan(0, 1);
            var lineSpan = new LinePositionSpan(new LinePosition(0, 0), new LinePosition(0, 1));

            var a = new LocationInfo("fileA.cs", span, lineSpan);
            var b = new LocationInfo("fileB.cs", span, lineSpan);

            Assert.NotEqual(a, b);
        }

        [Fact]
        public void Two_LocationInfo_with_different_span_are_not_equal()
        {
            var lineSpan = new LinePositionSpan(new LinePosition(0, 0), new LinePosition(0, 1));

            var a = new LocationInfo("f.cs", new TextSpan(0, 1), lineSpan);
            var b = new LocationInfo("f.cs", new TextSpan(5, 3), lineSpan);

            Assert.NotEqual(a, b);
        }

        [Fact]
        public void Two_LocationInfo_with_different_line_span_are_not_equal()
        {
            var span = new TextSpan(0, 1);
            var ls1 = new LinePositionSpan(new LinePosition(0, 0), new LinePosition(0, 1));
            var ls2 = new LinePositionSpan(new LinePosition(1, 0), new LinePosition(1, 1));

            var a = new LocationInfo("f.cs", span, ls1);
            var b = new LocationInfo("f.cs", span, ls2);

            Assert.NotEqual(a, b);
        }

        // ─── Adversary: location with edge-case spans ─────────────────────────────

        [Fact]
        public void From_location_with_zero_length_span_does_not_throw()
        {
            var source = "class C{}";
            var (location, _, _) = BuildLocation(source, "Empty.cs", 0, 0);

            // Not throwing is necessary and was all this asserted, which a From() that returned null - or that
            // widened the empty span to something non-empty - would also have satisfied. The span survives as an
            // EMPTY span at the position asked for.
            var info = LocationInfo.From(location);

            Assert.NotNull(info);
            Assert.Equal(0, info.TextSpan.Length);
            Assert.Equal(0, info.LineSpan.Start.Character);
        }

        [Fact]
        public void From_location_at_end_of_file()
        {
            var source = "namespace T { class C { } }";
            var (location, _, _) = BuildLocation(source, "EndOfFile.cs", source.Length - 1, 1);

            var info = LocationInfo.From(location);

            // Asserting only NotNull let this pass against any span From() cared to invent - including the
            // `new TextSpan(0, 0)` a mutation of that line produces, which is the whole failure mode the stale-span
            // guard above exists for. Every field is pinned instead, including the LINE position, which is the one
            // From() computes rather than copies.
            Assert.NotNull(info);
            Assert.Equal("EndOfFile.cs", info.FilePath);
            Assert.Equal(source.Length - 1, info.TextSpan.Start);
            Assert.Equal(source.Length, info.TextSpan.End);
            Assert.Equal(0, info.LineSpan.Start.Line);
            Assert.Equal(source.Length - 1, info.LineSpan.Start.Character);
        }

        // ─── Defensive: From always safe ──────────────────────────────────────────

        [Fact]
        public void From_Location_Create_with_empty_path_does_not_throw()
        {
            var source = "class C {}";
            var tree = CSharpSyntaxTree.ParseText(source, path: "");
            var span = new TextSpan(0, 5);
            var loc = Location.Create(tree, span);
            var info = LocationInfo.From(loc);
            Assert.NotNull(info);
            Assert.Equal("", info.FilePath);
        }

        // ─── Regression: stale span must not take the whole generator down ────────

        // An IDE hands the generator symbols from a compilation snapshot the user is still editing, so
        // ISymbol.Locations can name a span in a file that has since shrunk. GetLineSpan() then throws
        // ArgumentOutOfRangeException('character') inside Roslyn, and because a source generator that
        // throws "will not contribute to the output", ONE stale span erased every generated map in the
        // consuming project. Reported from a consuming solution as DwarfGenerator failing in MapperExtractor.ExtractCore.
        private static Location StaleLocation()
        {
            var tree = CSharpSyntaxTree.ParseText("class C {}", path: "Stale.cs");
            // A span naming text well past the end of THIS tree - what an edited-away region looks like.
            return Location.Create(tree, new TextSpan(tree.Length + 20, 5));
        }

        [Fact]
        public void From_span_past_end_of_text_returns_null_rather_than_throwing()
        {
            var location = StaleLocation();

            var ex = Record.Exception(() => LocationInfo.From(location));

            Assert.Null(ex);
            Assert.Null(LocationInfo.From(location));
        }

        [Fact]
        public void The_stale_span_fixture_really_does_throw_without_the_guard()
        {
            // Non-vacuity control: proves the test above exercises the real failure rather than a span
            // Roslyn tolerates. If Roslyn ever stops throwing here, this fails and the guard can be revisited.
            var location = StaleLocation();

            Assert.Throws<ArgumentOutOfRangeException>(() => location.GetLineSpan());
        }

        [Fact]
        public void A_diagnostic_built_from_a_stale_span_still_reports_without_a_position()
        {
            // The degradation contract every consumer relies on: `Location?.ToLocation() ?? Location.None`.
            var location = StaleLocation();

            var info = LocationInfo.From(location);
            var reported = info?.ToLocation() ?? Location.None;

            Assert.Equal(Location.None, reported);
        }

        // ─── Deterministic: same info created twice equals ────────────────────────

        [Fact]
        public void LocationInfo_created_twice_from_same_values_is_equal()
        {
            var (location, _, _) = BuildLocation("namespace X { class Y {} }", "Deterministic.cs");
            var a = LocationInfo.From(location);
            var b = LocationInfo.From(location);
            Assert.Equal(a, b);
        }

        // ─── Fixture: record ToString contains FilePath ────────────────────────────

        [Fact]
        public void LocationInfo_ToString_contains_FilePath()
        {
            var info = new LocationInfo("src/File.cs",
                new TextSpan(0, 1),
                new LinePositionSpan(new LinePosition(0, 0), new LinePosition(0, 1)));
            var str = info.ToString();
            Assert.Contains("src/File.cs", str, StringComparison.Ordinal);
        }

        // ─── IEquatable via record: Equals(null) returns false ───────────────────

        [Fact]
        public void Equals_null_returns_false()
        {
            var a = new LocationInfo("f.cs",
                new TextSpan(0, 1),
                new LinePositionSpan(new LinePosition(0, 0), new LinePosition(0, 1)));
            Assert.False(a.Equals(null));
        }

        // ─── Helper ───────────────────────────────────────────────────────────────

        /// <summary>
        ///     Builds a real Roslyn Location from a source snippet and file name.
        /// </summary>
        private static (Location Location, string FilePath, TextSpan Span)
            BuildLocation(string source, string filePath, int startPos = 6, int length = 4)
        {
            if (startPos >= source.Length)
            {
                startPos = 0;
            }

            if (startPos + length > source.Length)
            {
                length = source.Length - startPos;
            }

            if (length < 0)
            {
                length = 0;
            }

            var tree = CSharpSyntaxTree.ParseText(source, path: filePath);
            var span = new TextSpan(startPos, length);
            var location = Location.Create(tree, span);
            return (location, filePath, span);
        }
    }
}
