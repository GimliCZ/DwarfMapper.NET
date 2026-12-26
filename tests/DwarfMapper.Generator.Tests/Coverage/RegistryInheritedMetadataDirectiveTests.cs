// SPDX-License-Identifier: GPL-2.0-only

// Covers: MemberDirectives.Read — inherited metadata [MapIgnore]/[MapProperty] fall back to the [MapTo] source's own location
using System;
using System.Globalization;
using System.IO;
using DwarfMapper.Generator.Registry;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

// Coverage suite for a [MapTo] source that INHERITS a member from a referenced assembly. MemberFacts.Readable walks the
// whole base-type chain, so the base member's member-form directives are read. They come from metadata, where an
// attribute has no application syntax: MemberDirectives.Read then has no file, span or location to record
// (MemberDirectives.cs's `reference?.` arms), and each report of MapToGenerator's about such a directive falls back to
// the [MapTo] type's own location instead of reporting nowhere.
namespace DwarfMapper.Generator.Tests.Coverage
{
    public class RegistryInheritedMetadataDirectiveTests
    {
        private static PortableExecutableReference Library(string source)
        {
            var compilation = GeneratorTestHarness.BuildCompilation("RegistryInheritedMetadataDirective.Library", source);
            using var ms = new MemoryStream();
            var result = compilation.Emit(ms);
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            return MetadataReference.CreateFromImage(ms.ToArray());
        }

        // The one report with this id, and the text it stands at.
        private static (string Message, string At) Reported(string library, string consumer, string id)
        {
            var compilation = GeneratorTestHarness.BuildCompilation("RegistryInheritedMetadataDirective.Consumer", consumer, NullableContextOptions.Enable).AddReferences(Library(library));
            CSharpGeneratorDriver.Create(new MapToGenerator()).RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics);

            var report = Assert.Single(diagnostics, x => x.Id == id);
            var span = report.Location.GetLineSpan().Span;
            return (report.GetMessage(CultureInfo.InvariantCulture), consumer.Split('\n')[span.Start.Line].Substring(span.Start.Character, span.End.Character - span.Start.Character));
        }

        [Fact]
        public void An_inherited_metadata_MapIgnore_argument_is_reported_at_the_MapTo_source_type()
        {
            var library = Library("""
                                  namespace Lib;
                                  public class Base { [global::DwarfMapper.MapIgnore("X")] public int A { get; set; } }
                                  """);
            const string consumer = """
                                    namespace App;
                                    public class Dto { public int A { get; set; } public int B { get; set; } }
                                    [global::DwarfMapper.MapTo(typeof(Dto))]
                                    public class Src : global::Lib.Base { public int B { get; set; } }
                                    """;
            var compilation = GeneratorTestHarness.BuildCompilation("RegistryInheritedMetadataDirective.Consumer", consumer).AddReferences(library);

            CSharpGeneratorDriver.Create(new MapToGenerator()).RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics);

            var d = Assert.Single(diagnostics, x => x.Id == "DWARFR12");
            Assert.StartsWith("[MapIgnore(\"X\")] on 'A' carries an argument the [MapTo] registry does not read", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            // Pipeline diagnostics travel as LocationInfo and are rebuilt as file locations, so the fallback is
            // checked by its span rather than by IsInSource.
            Assert.NotEqual(Location.None, d.Location);
            var span = d.Location.GetLineSpan().Span;
            Assert.Equal(3, span.Start.Line);
            Assert.Equal("Src", consumer.Split('\n')[3].Substring(span.Start.Character, span.End.Character - span.Start.Character));
        }

        [Fact]
        public void An_inherited_metadata_MapProperty_argument_is_reported_at_the_MapTo_source_type()
        {
            // DWARFR16's twin of the fact above, with the name a null constant as well: the attribute has no
            // location of its own and no name to quote, and the report still lands on Src and still reads.
            var library = Library("""
                                  namespace Lib;
                                  public class Base { [global::DwarfMapper.MapProperty(null, Use = "Nope")] public int A { get; set; } }
                                  """);
            const string consumer = """
                                    namespace App;
                                    public class Dto { public int A { get; set; } public int B { get; set; } }
                                    [global::DwarfMapper.MapTo(typeof(Dto))]
                                    public class Src : global::Lib.Base { public int B { get; set; } }
                                    """;
            var compilation = GeneratorTestHarness.BuildCompilation("RegistryInheritedMetadataDirective.Consumer", consumer).AddReferences(library);

            CSharpGeneratorDriver.Create(new MapToGenerator()).RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics);

            var d = Assert.Single(diagnostics, x => x.Id == "DWARFR16");
            Assert.StartsWith("[MapProperty(\"…\", …)] on 'A' sets Use, which the [MapTo] registry does not read", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            var span = d.Location.GetLineSpan().Span;
            Assert.Equal(3, span.Start.Line);
            Assert.Equal("Src", consumer.Split('\n')[3].Substring(span.Start.Character, span.End.Character - span.Start.Character));
        }

        [Fact]
        public void Inherited_metadata_directives_that_go_with_no_target_are_reported_at_the_MapTo_source_type()
        {
            // DWARFR04 for a type inside the mapped one, whose member comes from the library with two directives.
            var (message, at) = Reported("""
                                         namespace Lib;
                                         public class Base { [global::DwarfMapper.MapProperty("A")] [global::DwarfMapper.MapIgnore] public int A { get; set; } }
                                         """,
                """
                namespace App;
                public class Item : global::Lib.Base { }
                public class ItemDto { public int A { get; set; } }
                public class Dto { public ItemDto In { get; set; } = new(); }
                [global::DwarfMapper.MapTo(typeof(Dto))]
                public class Src { public Item In { get; set; } = new(); }
                """, "DWARFR04");

            Assert.StartsWith("The directives on 'A' of nested type 'Item' are stacked, one for each target of the type's own [MapTo], and 'ItemDto' is not one of its targets", message, StringComparison.Ordinal);
            Assert.Equal("Src", at);
        }

        [Fact]
        public void An_inherited_metadata_AllowNull_that_accepts_nothing_is_reported_at_the_MapTo_source_type()
        {
            var (message, at) = Reported("""
                                         #nullable enable
                                         namespace Lib;
                                         public class Base { [global::DwarfMapper.MapProperty("A", AllowNull = true)] public string A { get; set; } = ""; }
                                         """,
                """
                namespace App;
                public class Dto { public string A { get; set; } = ""; }
                [global::DwarfMapper.MapTo(typeof(Dto))]
                public class Src : global::Lib.Base { }
                """, "DWARF116");

            Assert.StartsWith("[MapProperty(AllowNull = true)] on 'A' accepts a null that ", message, StringComparison.Ordinal);
            Assert.Equal("Src", at);
        }
    }
}
