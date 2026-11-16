// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Loader;
using System.Text;
using DwarfMapper.DocTooling;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace DwarfMapper.Generator.Tests.SelfValidation
{
    /// <summary>
    ///     Pins the API-reference renderer's doc-XML LOAD against a fixture file (B23).
    ///     <para>
    ///         <see cref="GeneratedDocsAreCurrentTests.The_api_reference_matches_the_public_surface" /> cannot
    ///         see a defect in here: it compares the committed page against this very renderer's current output,
    ///         so a renderer that eats characters is self-consistent and stays green forever. That is how
    ///         <c>ApiReferenceRenderer</c> shipped for four rounds silently deleting the space between two
    ///         adjacent inline doc tags — <c>&lt;/b&gt; &lt;c&gt;</c> rendered as one welded word.
    ///     </para>
    ///     <para>
    ///         The pin therefore compares against a HAND-WRITTEN expectation, not against the renderer, and it
    ///         goes through the real file-loading path. A test that built an <c>XElement</c> in memory and
    ///         flattened it would have passed before the fix too: the defect was
    ///         <c>XDocument.Load</c>'s default <c>LoadOptions.None</c> discarding whitespace-only text nodes,
    ///         which happens during the load and is unrecoverable afterwards.
    ///     </para>
    /// </summary>
    public class ApiReferenceRendererTests
    {
        /// <summary>
        ///     The doc XML the C# compiler emits for a summary whose text separates two inline elements by
        ///     nothing but a space. Every pair below is a shape that exists verbatim in
        ///     <c>src/DwarfMapper</c>'s public doc comments today.
        /// </summary>
        private const string Fixture = """
                                       <?xml version="1.0"?>
                                       <doc>
                                           <assembly><name>Fixture</name></assembly>
                                           <members>
                                               <member name="T:Fixture.Adjacent">
                                                   <summary>
                                                       A <c>DWARF038</c> <b>build error</b> and a
                                                       <c>System.Text.Json</c> <c>IgnoreCycles</c> and
                                                       <b>constructed</b> <b>from the class</b> and
                                                       <c>tag</c> <see cref="T:System.String" /> too.
                                                   </summary>
                                               </member>
                                               <member name="P:Fixture.Adjacent.NoSummary">
                                                   <remarks>Ignored — only summaries are read.</remarks>
                                               </member>
                                           </members>
                                       </doc>
                                       """;

        [Fact]
        public void A_space_between_two_adjacent_inline_tags_survives_the_load()
        {
            InTempFile(Fixture,
                path =>
                {
                    var summaries = ApiReferenceRenderer.ParseSummaries(path);

                    Assert.Equal(
                        "A DWARF038 build error and a System.Text.Json IgnoreCycles and " + "constructed from the class and tag String too.",
                        summaries["T:Fixture.Adjacent"]);
                });
        }

        /// <summary>
        ///     Three shapes the published page garbled: an empty <c>typeparamref</c>/<c>paramref</c> whose word is
        ///     its name attribute (dropped - "Declares a mapping from to"), a generic type's cref with its arity
        ///     suffix ("GenerateMapAttribute`2"), and a <c>code</c> example flattened into the table cell. A
        ///     reference with no name attribute contributes nothing rather than throwing.
        /// </summary>
        private const string ReferenceTagFixture = """
                                                   <?xml version="1.0"?>
                                                   <doc>
                                                       <assembly><name>Fixture</name></assembly>
                                                       <members>
                                                           <member name="T:Fixture.Refs">
                                                               <summary>From <typeparamref name="TSource" /> via <paramref name="src" /><paramref />.</summary>
                                                           </member>
                                                           <member name="T:Fixture.Arity">
                                                               <summary>See <see cref="T:DwarfMapper.GenerateMapAttribute`2" />.</summary>
                                                           </member>
                                                           <member name="T:Fixture.Code">
                                                               <summary>Example: <code>var dto = new Mappers().Map(order);</code> done.</summary>
                                                           </member>
                                                       </members>
                                                   </doc>
                                                   """;

        [Fact]
        public void A_type_or_parameter_reference_renders_as_its_name()
        {
            InTempFile(ReferenceTagFixture,
                path => Assert.Equal("From TSource via src.", ApiReferenceRenderer.ParseSummaries(path)["T:Fixture.Refs"]));
        }

        [Fact]
        public void A_generic_cref_renders_without_its_arity()
        {
            InTempFile(ReferenceTagFixture,
                path => Assert.Equal("See GenerateMapAttribute.", ApiReferenceRenderer.ParseSummaries(path)["T:Fixture.Arity"]));
        }

        [Fact]
        public void A_code_example_is_left_out_of_the_cell()
        {
            InTempFile(ReferenceTagFixture,
                path => Assert.Equal("Example: done.", ApiReferenceRenderer.ParseSummaries(path)["T:Fixture.Code"]));
        }

        /// <summary>
        ///     Members a type inherits from the framework are not this API: every attribute row listed
        ///     <c>TypeId</c> from <c>System.Attribute</c>, and every exception <c>Message</c>, <c>StackTrace</c>
        ///     and the rest of <c>System.Exception</c>.
        /// </summary>
        [Fact]
        public void Members_inherited_from_the_framework_are_not_listed()
        {
            var page = ApiReferenceRenderer.Render("<!-- banner -->");

            Assert.DoesNotContain("| `TypeId` |", page, StringComparison.Ordinal);
            Assert.DoesNotContain("| `StackTrace` |", page, StringComparison.Ordinal);
            Assert.Contains("| `MaxDepth` |", page, StringComparison.Ordinal);
        }

        [Fact]
        public void A_member_without_a_summary_contributes_no_entry()
        {
            // The other half of the loop's guard: a member carrying only <remarks> must not land in the map as
            // an empty summary, which would render a blank cell that looks like undocumented code.
            InTempFile(Fixture,
                path =>
                    Assert.False(ApiReferenceRenderer.ParseSummaries(path).ContainsKey("P:Fixture.Adjacent.NoSummary")));
        }

        /// <summary>
        ///     Everything the reader SKIPS or REWRITES, none of which the fixture above reaches: a member
        ///     element with no name, the three shapes a see-tag can take, and the pipe escape that keeps a
        ///     summary from breaking the markdown table it is rendered into.
        /// </summary>
        private const string SeeTagFixture = """
                                             <?xml version="1.0"?>
                                             <doc>
                                                 <assembly><name>Fixture</name></assembly>
                                                 <members>
                                                     <member>
                                                         <summary>No name attribute at all.</summary>
                                                     </member>
                                                     <member name="T:Fixture.Crefs">
                                                         <summary>Qualified <see cref="T:DwarfMapper.MapConfig" />, bare <see cref="T:Bare" />, plain <see cref="Plain" />, short <see cref="X" />, empty <see />.</summary>
                                                     </member>
                                                     <member name="T:Fixture.Langword">
                                                         <summary>Pass <see langword="null" /> or <see langword="false" />.</summary>
                                                     </member>
                                                     <member name="T:Fixture.Pipe">
                                                         <summary>one | two
                                                             three</summary>
                                                     </member>
                                                 </members>
                                             </doc>
                                             """;

        /// <summary>
        ///     A public type nested in a public type. GetExportedTypes returns it, so the page has to decide
        ///     whether to render it, and that decision was reading the wrong flag.
        /// </summary>
        // CA1034 asks for these not to be nested, and CA1812 for the internal one to be removed as
        // uninstantiated. A PUBLIC NESTED TYPE IS THE SHAPE UNDER TEST: the filter reads the wrong flag for
        // exactly this declaration, and the internal sibling is the arm that must stay excluded. Both exist as
        // Type arguments only, never as instances.
#pragma warning disable CA1034, CA1812
        public sealed class OuterProbe
        {
            public sealed class NestedPublicProbe
            {
            }

            internal sealed class NestedInternalProbe
            {
            }
        }
#pragma warning restore CA1034, CA1812

        // CA1034/CA1812 again, and for the same reason as OuterProbe above: these exist as Type arguments,
        // never as instances, and their SHAPE is what the method under test branches on.
#pragma warning disable CA1034, CA1812
        public abstract class AbstractProbe
        {
            public int Value { get; set; }
        }

        public interface IShapeProbe
        {
            int Value { get; }
        }

        /// <summary>A type whose construction fails - the reason the renderer catches at all.</summary>
        public sealed class ThrowingConstructorProbe
        {
            public ThrowingConstructorProbe()
            {
                throw new InvalidOperationException("this type refuses to be constructed");
            }

            public int Value { get; set; }
        }

        /// <summary>The ordinary case: a type whose property defaults CAN be read.</summary>
        public sealed class DefaultsProbe
        {
            public int Value { get; set; } = 7;
        }

        /// <summary>
        ///     A type whose only constructor is private. Reflection reports no public parameterless constructor
        ///     for it, so the defaults probe refuses it at the guard - the reason no catch for a missing method
        ///     is needed after that point.
        /// </summary>
        public sealed class PrivateConstructorProbe
        {
            private PrivateConstructorProbe()
            {
            }

            public int Value { get; set; }
        }

        /// <summary>A property whose getter throws - one cell of the table, not the page.</summary>
        public sealed class ThrowingGetterProbe
        {
            private readonly int _refusals = 1;

            public int Boom =>
                throw new InvalidOperationException($"this property refuses to be read ({_refusals})");

            public string Empty { get; set; } = "";
        }

        /// <summary>The value-type arm of Kind: the reflected assembly exports no struct of its own.</summary>
        public readonly record struct ShapeStructProbe
        {
            public int Value { get; init; }
        }

        public enum ShapeEnumProbe
        {
            One
        }

        // CA1008 asks for a zero-valued member. HAVING NO MEMBERS IS THE POINT: this fixture exists so the
        // renderer's memberless-enum arm can be stated, and adding a member would move it to the other arm.
#pragma warning disable CA1008
        public enum MemberlessProbe
        {
        }
#pragma warning restore CA1008

        [AttributeUsage(AttributeTargets.Class)]
        public sealed class ShapeProbeAttribute : Attribute
        {
        }
#pragma warning restore CA1034, CA1812

        /// <summary>
        ///     An abstract type and an interface have no instance to read defaults from, so the page reports
        ///     "—" for their members rather than crashing the whole reference.
        /// </summary>
        [Fact]
        public void An_abstract_type_and_an_interface_have_no_defaults_instance()
        {
            Assert.Null(ApiReferenceRenderer.TryCreateDefaults(typeof(AbstractProbe)));
            Assert.Null(ApiReferenceRenderer.TryCreateDefaults(typeof(IShapeProbe)));
        }

        /// <summary>
        ///     A constructor that throws must not take the page down with it. The catch is what turns one
        ///     uncooperative type into one "—" cell instead of a failed documentation build.
        /// </summary>
        [Fact]
        public void A_constructor_that_throws_leaves_the_defaults_unread()
        {
            Assert.Null(ApiReferenceRenderer.TryCreateDefaults(typeof(ThrowingConstructorProbe)));
        }

        /// <summary>
        ///     REGRESSION for the catch deleted on 2026-09-21 (owner ruling). Every shape that could raise a
        ///     MissingMethodException from Activator.CreateInstance is refused BEFORE the call: an abstract type
        ///     and an interface at the first guard, an open generic at the second, and anything with no public
        ///     parameterless constructor at the third - a struct with none declared, and a class whose own is
        ///     private. What is left cannot raise it, so the catch was unreachable rather than defensive.
        /// </summary>
        [Fact]
        public void Every_shape_that_cannot_be_constructed_is_refused_before_the_constructor_runs()
        {
            Assert.Null(ApiReferenceRenderer.TryCreateDefaults(typeof(AbstractProbe)));
            Assert.Null(ApiReferenceRenderer.TryCreateDefaults(typeof(IShapeProbe)));
            Assert.Null(ApiReferenceRenderer.TryCreateDefaults(typeof(PrivateConstructorProbe)));
            Assert.Null(ApiReferenceRenderer.TryCreateDefaults(typeof(List<>)));
        }

        /// <summary>The positive control: without this, the three nulls above would pass on a method that always returns null.</summary>
        [Fact]
        public void An_ordinary_type_yields_an_instance_to_read_defaults_from()
        {
            var instance = ApiReferenceRenderer.TryCreateDefaults(typeof(DefaultsProbe));

            Assert.Equal(7, Assert.IsType<DefaultsProbe>(instance).Value);
        }

        /// <summary>
        ///     An enum with no members renders its header and stops. The page must still carry the table - a
        ///     missing header would read as "this type has no value table" rather than "this enum has no
        ///     values" - and the loop must not be asked for a row it cannot produce.
        /// </summary>
        [Fact]
        public void A_memberless_enum_renders_a_header_and_no_rows()
        {
            var sb = new StringBuilder();

            ApiReferenceRenderer.RenderEnum(sb, typeof(MemberlessProbe), new Dictionary<string, string>(StringComparer.Ordinal));

            Assert.Equal("| Value | Numeric | Summary |\n|---|---|---|\n\n", sb.ToString());
        }

        /// <summary>The control beside it: a populated enum renders one row per member, with its summary.</summary>
        [Fact]
        public void A_populated_enum_renders_one_row_per_member()
        {
            var sb = new StringBuilder();
            var summaries = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [$"F:{typeof(ShapeEnumProbe).FullName}.One"] = "the only one"
            };

            ApiReferenceRenderer.RenderEnum(sb, typeof(ShapeEnumProbe), summaries);

            Assert.Equal("| Value | Numeric | Summary |\n|---|---|---|\n| `One` | 0 | the only one |\n\n",
                sb.ToString());
        }

        /// <summary>
        ///     A getter that throws is reported as "no value" for that member. Without the catch, one property
        ///     with a guard clause in it would fail the whole documentation build.
        /// </summary>
        [Fact]
        public void A_property_whose_getter_throws_reads_as_no_value()
        {
            var probe = new ThrowingGetterProbe();
            var boom = typeof(ThrowingGetterProbe).GetProperty(nameof(ThrowingGetterProbe.Boom))!;

            Assert.Null(ApiReferenceRenderer.SafeGet(probe, boom));
        }

        /// <summary>The positive control for the catch above.</summary>
        [Fact]
        public void A_property_that_reads_cleanly_gives_its_value()
        {
            var probe = new DefaultsProbe();
            var value = typeof(DefaultsProbe).GetProperty(nameof(DefaultsProbe.Value))!;

            Assert.Equal(7, ApiReferenceRenderer.SafeGet(probe, value));
        }

        /// <summary>
        ///     Every shape a default can take, including the empty string - which has to render as a visible
        ///     `""` rather than as nothing at all, or the column would read as "no default".
        /// </summary>
        [Fact]
        public void Each_default_value_renders_as_its_own_code_span()
        {
            Assert.Equal("`null`", ApiReferenceRenderer.FormatValue(null));
            Assert.Equal("`true`", ApiReferenceRenderer.FormatValue(true));
            Assert.Equal("`false`", ApiReferenceRenderer.FormatValue(false));
            Assert.Equal("`\"\"`", ApiReferenceRenderer.FormatValue(""));
            Assert.Equal("`\"text\"`", ApiReferenceRenderer.FormatValue("text"));
            Assert.Equal("`One`", ApiReferenceRenderer.FormatValue(ShapeEnumProbe.One));
            Assert.Equal("`42`", ApiReferenceRenderer.FormatValue(42));
        }

        /// <summary>
        ///     The word the page prints for each shape. The struct arm has no example in the reflected assembly,
        ///     so it was never taken; an attribute is a class and must not read as one.
        /// </summary>
        [Fact]
        public void Each_type_shape_gets_its_own_word()
        {
            Assert.Equal("enum", ApiReferenceRenderer.Kind(typeof(ShapeEnumProbe)));
            Assert.Equal("interface", ApiReferenceRenderer.Kind(typeof(IShapeProbe)));
            Assert.Equal("attribute", ApiReferenceRenderer.Kind(typeof(ShapeProbeAttribute)));
            Assert.Equal("struct", ApiReferenceRenderer.Kind(typeof(ShapeStructProbe)));
            Assert.Equal("class", ApiReferenceRenderer.Kind(typeof(DefaultsProbe)));
        }

        /// <summary>
        ///     REGRESSION. The type filter asked Type.IsPublic, which is FALSE for every nested type however
        ///     visible - the nested flavour is IsNestedPublic - so a public nested type was dropped from the API
        ///     reference without a word. Latent today: the runtime assembly's only nested types are private, so
        ///     no row is missing from the committed page. It would have bitten the first public nested type.
        /// </summary>
        [Fact]
        public void A_public_nested_type_belongs_on_the_page()
        {
            Assert.True(ApiReferenceRenderer.IsRenderableType(typeof(OuterProbe.NestedPublicProbe)));
        }

        /// <summary>The ordinary case, and the arm every rendered page is built from.</summary>
        [Fact]
        public void A_top_level_type_belongs_on_the_page()
        {
            Assert.True(ApiReferenceRenderer.IsRenderableType(typeof(ApiReferenceRenderer)));
        }

        /// <summary>
        ///     The arm the filter exists for. GetExportedTypes never hands this one over, so the predicate is
        ///     the only place the rule can be stated and the only place it can be checked.
        /// </summary>
        [Fact]
        public void A_nested_type_that_is_not_public_does_not()
        {
            Assert.False(ApiReferenceRenderer.IsRenderableType(typeof(OuterProbe.NestedInternalProbe)));
        }

        /// <summary>A member the compiler never writes, but a hand-edited or merged doc file can carry.</summary>
        [Fact]
        public void A_member_without_a_name_contributes_no_entry()
        {
            InTempFile(SeeTagFixture,
                path =>
                {
                    var summaries = ApiReferenceRenderer.ParseSummaries(path);

                    Assert.Equal(["T:Fixture.Crefs", "T:Fixture.Langword", "T:Fixture.Pipe"],
                        summaries.Keys.OrderBy(k => k, StringComparer.Ordinal));
                });
        }

        /// <summary>
        ///     A cref is a doc-comment ID, and the page wants the readable tail of it: the last segment when it
        ///     has a namespace, the part after the two-character prefix when it does not, and the value itself
        ///     when it carries no prefix either - including one too short to carry a prefix at all, which must
        ///     not be sliced into nothing. A see-tag carrying NEITHER attribute contributes no text rather than
        ///     throwing: hand-written doc XML does produce them.
        /// </summary>
        [Fact]
        public void A_cref_renders_as_its_readable_tail()
        {
            InTempFile(SeeTagFixture,
                path =>
                    Assert.Equal("Qualified MapConfig, bare Bare, plain Plain, short X, empty .",
                        ApiReferenceRenderer.ParseSummaries(path)["T:Fixture.Crefs"]));
        }

        /// <summary>
        ///     REGRESSION. A langword is a C# keyword, not an ID, and used to go through the cref path, which
        ///     strips two characters: "null" rendered as "ll" and "false" as "lse". No published page showed it
        ///     only because every langword in the reflected assembly sits in a param element, which this
        ///     renderer does not read - so the defect was waiting for the first one written into a summary.
        /// </summary>
        [Fact]
        public void A_langword_renders_as_the_keyword_itself()
        {
            InTempFile(SeeTagFixture,
                path =>
                    Assert.Equal("Pass null or false.",
                        ApiReferenceRenderer.ParseSummaries(path)["T:Fixture.Langword"]));
        }

        /// <summary>
        ///     A pipe would open a new cell in the markdown table the summary is rendered into, silently
        ///     shifting every column after it; the line break and indent would break the row outright.
        /// </summary>
        [Fact]
        public void A_pipe_is_escaped_and_whitespace_collapses()
        {
            InTempFile(SeeTagFixture,
                path =>
                    Assert.Equal(@"one \| two three", ApiReferenceRenderer.ParseSummaries(path)["T:Fixture.Pipe"]));
        }

        /// <summary>
        ///     An assembly with no doc XML beside it is a HARD failure, not an empty page: rendering a
        ///     reference with no summaries would present documented code as undocumented, and the page is
        ///     committed, so nobody would notice it had gone blank on purpose.
        ///     <para>
        ///         Driven with an assembly compiled in memory, which by construction has no file beside it.
        ///         Loading a copy of a product assembly from a temp directory would be worse than useless here:
        ///         this project's harness builds its metadata reference set from the assemblies loaded in the
        ///         process, so a second copy would change what every generator fixture compiles against.
        ///     </para>
        /// </summary>
        [Fact]
        public void An_assembly_with_no_doc_xml_beside_it_fails_by_name()
        {
            var compilation = CSharpCompilation.Create(
                "NoDocsProbe",
                [CSharpSyntaxTree.ParseText("namespace NoDocs { public sealed class Thing { } }")],
                [GeneratorTestHarness.ReferenceTo(typeof(object).Assembly)],
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            using var image = new MemoryStream();
            var emit = compilation.Emit(image);
            Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));

            image.Position = 0;
            var assembly = new AssemblyLoadContext("no-docs-probe", isCollectible: false).LoadFromStream(image);

            var ex = Assert.Throws<DocToolingException>(() => ApiReferenceRenderer.LoadSummaries(assembly));

            Assert.Contains("NoDocsProbe", ex.Message, StringComparison.Ordinal);
            Assert.Contains("GenerateDocumentationFile", ex.Message, StringComparison.Ordinal);
        }

        /// <summary>
        ///     The positive control: the real assembly the page is rendered from DOES have its XML, and the
        ///     summaries come back non-empty. Without it the failure above would pass against a method that
        ///     always threw.
        /// </summary>
        [Fact]
        public void The_reflected_assembly_has_its_doc_xml()
        {
            var summaries = ApiReferenceRenderer.LoadSummaries(typeof(DwarfMapperAttribute).Assembly);

            Assert.NotEmpty(summaries);
        }

        /// <summary>
        ///     ARCH-06: temp directory only, never the repository. Registered in
        ///     <see cref="RepoWriteGuardTests.Every_raw_write_api_use_in_the_test_tree_is_a_registered_pattern" />.
        /// </summary>
        private static void InTempFile(string content, Action<string> body)
        {
            var dir = Path.Combine(Path.GetTempPath(), "dwarfmapper-apiref-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var path = Path.Combine(dir, "Fixture.xml");
                File.WriteAllText(path, content);
                body(path);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }
    }
}
