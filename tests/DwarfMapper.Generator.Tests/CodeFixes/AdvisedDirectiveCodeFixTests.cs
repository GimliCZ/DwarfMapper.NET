// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DwarfMapper.CodeFixes;
using DwarfMapper.Generator.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace DwarfMapper.Generator.Tests.CodeFixes
{
    /// <summary>
    ///     <b>The lightbulb writes the directive that the message advises, where it holds</b> (round 37, CF-01). It wrote
    ///     <c>[MapIgnore("Member")]</c> or <c>[MapProperty("Member", "Member")]</c> on the method that a report is at, whatever pair of
    ///     types the report was about: for a member of an object inside, that is a directive about nothing, and for a source that is a
    ///     path or is spelled otherwise it names a member that is not there. Here each is offered, written into the source, and the
    ///     source is generated again. A report comes from the source GENERATOR and not from an analyzer, so the providers are driven
    ///     directly: its span is a place in the text, and fits a document with the same text.
    /// </summary>
    public class AdvisedDirectiveCodeFixTests
    {
        private const string Types = """
                                     #nullable enable
                                     using System.Collections.Generic;
                                     using System.Linq;
                                     using DwarfMapper;
                                     namespace Demo;
                                     public class Town { public int Id { get; set; } public int Number { get; set; } }
                                     public class TownDto { public int Id { get; set; } public int Number { get; set; } }
                                     public class TownPlus { public int Id { get; set; } public int Number { get; set; } public int Rest { get; set; } }
                                     public record TownRecord(int Id, int Number);
                                     public record TownOptional(int Id, int Number = 3);
                                     public class TownPassing { public TownPassing(int Id, int number = 3) { this.Id = Id; Sum = Id + number; } public int Id { get; } public int Sum { get; } }
                                     public class Lower { public int Id { get; set; } public int number { get; set; } }
                                     public class Holder { public Town In { get; set; } = new(); }
                                     public class HolderDto { public TownDto In { get; set; } = new(); }
                                     public class HolderPlus { public TownPlus In { get; set; } = new(); }
                                     public class Flat { public int Number { get; set; } }
                                     public class TownNeedy { public int Id { get; set; } public required int Number { get; set; } }
                                     public class TownNeedier { public int Id { get; set; } public required int Rest { get; set; } }
                                     public class Outer { public class Box<T> { public T Held { get; set; } = default!; } public class BoxDto { public int Held { get; set; } } }

                                     """;

        private const string Explicit = "[DwarfMapper(AutoMatchMembers = false)]";
        private const string Id = "[MapProperty(\"Id\", \"Id\")]";
        private const string IdOfTowns = "[MapProperty<Town, TownDto>(\"Id\", \"Id\")]";

        /// <summary>
        ///     What the row is, the id and the member of the report, the mapper it is about, what is offered, and the line that each
        ///     action writes. A line on a method stands in front of it, one on the class behind the attributes that are there.
        /// </summary>
        public static TheoryData<string, string, string, string, string[]> Advised()
        {
            const string town = "public partial TownDto Map(Town t);";
            const string holder = "[MapProperty(\"In\", \"In\")] public partial HolderDto Map(Holder h);";
            return new TheoryData<string, string, string, string, string[]>
            {
                { "nothing for the member", "DWARF001", "Rest", "[DwarfMapper] public partial class M { public partial TownPlus Map(Town t); }", ["[MapIgnore(\"Rest\")]"] },
                {
                    "nothing for the member of an object inside", "DWARF001", "Rest", "[DwarfMapper] public partial class M { public partial HolderPlus Map(Holder h); }",
                    ["[MapIgnore<TownPlus>(\"Rest\")]"]
                },
                {
                    "nothing for the member of an object inside a query", "DWARF001", "Rest",
                    "[DwarfMapper] public partial class M { public partial IQueryable<HolderPlus> Query(IQueryable<Holder> q); }", ["[MapIgnore<TownPlus>(\"Rest\")]"]
                },
                {
                    "nothing for the member of a generated pair", "DWARF001", "Rest", "[DwarfMapper] [GenerateMap<Town, TownPlus>] public partial class M;",
                    ["[MapIgnore<TownPlus>(\"Rest\")]"]
                },
                {
                    "a member", "DWARF072", "Number", $"{Explicit} public partial class M {{ {Id} {town} }}",
                    ["[MapProperty(\"Number\", \"Number\")]", "[MapIgnore(\"Number\")]"]
                },
                { "a member that has to be given a value", "DWARF072", "Number", $"{Explicit} public partial class M {{ {Id} public partial TownNeedy Map(Town t); }}", ["[MapProperty(\"Number\", \"Number\")]"] },
                { "nothing for a member that has to be given a value", "DWARF001", "Rest", "[DwarfMapper] public partial class M { public partial TownNeedier Map(Town t); }", [] },
                {
                    "a member of an update", "DWARF072", "Number", $"{Explicit} public partial class M {{ {Id} public partial void Into(Town t, TownDto d); }}",
                    ["[MapProperty(\"Number\", \"Number\")]", "[MapIgnore(\"Number\")]"]
                },
                {
                    "a member of a query", "DWARF072", "Number", $"{Explicit} public partial class M {{ {Id} public partial IQueryable<TownDto> Query(IQueryable<Town> q); }}",
                    ["[MapProperty(\"Number\", \"Number\")]", "[MapIgnore(\"Number\")]"]
                },
                {
                    "a parameter that has to be given", "DWARF072", "Number", $"{Explicit} public partial class M {{ {Id} public partial TownRecord Map(Town t); }}",
                    ["[MapProperty(\"Number\", \"Number\")]"]
                },
                {
                    "a parameter with a default", "DWARF072", "Number", $"{Explicit} public partial class M {{ {Id} public partial TownOptional Map(Town t); }}",
                    ["[MapProperty(\"Number\", \"Number\")]", "[MapIgnore(\"Number\")]"]
                },
                {
                    "a parameter that sets no member", "DWARF072", "number", $"{Explicit} public partial class M {{ {Id} [MapIgnore(\"Sum\")] public partial TownPassing Map(Town t); }}",
                    ["[MapProperty(\"Number\", \"number\")]"]
                },
                {
                    "a source that is spelled otherwise", "DWARF072", "Number",
                    $"[DwarfMapper(AutoMatchMembers = false, CaseInsensitive = true)] public partial class M {{ {Id} public partial TownDto Map(Lower t); }}",
                    ["[MapProperty(\"number\", \"Number\")]", "[MapIgnore(\"Number\")]"]
                },
                {
                    "a source that is a path", "DWARF072", "Number", $"{Explicit} public partial class M {{ [Flatten(\"In\")] public partial Flat Map(Holder h); }}",
                    ["[MapProperty(\"In.Number\", \"Number\")]", "[MapIgnore(\"Number\")]"]
                },
                {
                    "a member of an object inside", "DWARF072", "Number", $"{Explicit} {IdOfTowns} public partial class M {{ {holder} }}",
                    ["[MapProperty<Town, TownDto>(\"Number\", \"Number\")]", "[MapIgnore<TownDto>(\"Number\")]"]
                },
                {
                    "a member of an element", "DWARF072", "Number", $"{Explicit} {IdOfTowns} public partial class M {{ public partial List<TownDto> Map(List<Town> t); }}",
                    ["[MapProperty<Town, TownDto>(\"Number\", \"Number\")]", "[MapIgnore<TownDto>(\"Number\")]"]
                },
                {
                    "a member of an object inside a query", "DWARF072", "Number",
                    $"{Explicit} {IdOfTowns} public partial class M {{ [MapProperty(\"In\", \"In\")] public partial IQueryable<HolderDto> Query(IQueryable<Holder> q); }}",
                    ["[MapProperty<Town, TownDto>(\"Number\", \"Number\")]", "[MapIgnore<TownDto>(\"Number\")]"]
                },
                {
                    "a member of a generated pair", "DWARF072", "Number", $"{Explicit} [GenerateMap<Town, TownDto>] {IdOfTowns} public partial class M;",
                    ["[MapProperty<Town, TownDto>(\"Number\", \"Number\")]", "[MapIgnore<TownDto>(\"Number\")]"]
                },
                {
                    "a member of a generated pair of types within others", "DWARF072", "Held", $"{Explicit} [GenerateMap<Outer.Box<int>, Outer.BoxDto>] public partial class M;",
                    ["[MapProperty<Outer.Box<int>, Outer.BoxDto>(\"Held\", \"Held\")]", "[MapIgnore<Outer.BoxDto>(\"Held\")]"]
                }
            };
        }

        [Theory]
        [MemberData(nameof(Advised))]
        public async Task Each_directive_is_written_where_it_holds(string what, string id, string member, string mapper, string[] directives)
        {
            ArgumentNullException.ThrowIfNull(directives);
            var applied = await ApplyEachAsync(Types + mapper, id, member);

            Assert.Equal(directives.Length, applied.Count);
            foreach (var (directive, (_, fixedSource)) in directives.Zip(applied))
            {
                Assert.True(fixedSource.Contains(directive, StringComparison.Ordinal), $"{what}: no {directive} in\n{fixedSource[Types.Length..]}");
                Assert.Empty(ReportsOf(fixedSource, member));
                GeneratorAssert.EmitsCompilableCode(fixedSource);
            }
        }

        /// <summary>
        ///     The refusals, which the generator's own reports do not reach: one that carries no directive, as an older generator's, and
        ///     one at a place where there is no declaration to write it on.
        /// </summary>
        [Theory]
        [InlineData("public partial TownPlus Map", null)]
        [InlineData("using DwarfMapper;", "global::DwarfMapper.MapIgnore(\"Rest\")")]
        [InlineData("public partial class M", "global::DwarfMapper.MapIgnore(\"Rest\")")]
        [InlineData("using DwarfMapper;", "global::DwarfMapper.MapIgnore<global::Demo.TownPlus>(\"Rest\")")]
        public async Task Nothing_is_offered_where_nothing_can_be_written(string at, string? directive)
        {
            ArgumentNullException.ThrowIfNull(at);
            const string source = Types + "[DwarfMapper] public partial class M { public partial TownPlus Map(Town t); }";
            using var workspace = new AdhocWorkspace();
            var document = DocumentIn(workspace, source);
            var span = new TextSpan(source.IndexOf(at, StringComparison.Ordinal), at.Length);
            var properties = ImmutableDictionary<string, string?>.Empty.Add("Member", "Rest");
            var report = Diagnostic.Create(DiagnosticDescriptors.UnmappedMember, Location.Create((await document.GetSyntaxTreeAsync())!, span),
                directive is null ? properties : properties.Add("LeaveOutWith", directive), "'Rest'", "ignore it");
            var actions = new List<CodeAction>();

            await ProviderFor("DWARF001").RegisterCodeFixesAsync(new CodeFixContext(document, report, (a, _) => actions.Add(a), CancellationToken.None));

            Assert.Empty(actions);
        }

        /// <summary>Each answers for its own report alone: one that grew a second id would write a directive on a report that never advised it.</summary>
        [Theory]
        [InlineData("DWARF001")]
        [InlineData("DWARF072")]
        public void Each_provider_answers_for_one_report(string id)
        {
            Assert.Equal(id, Assert.Single(ProviderFor(id).FixableDiagnosticIds));
        }

        /// <summary>The menu shows the directive as it stands in the message, without the namespaces that are written into the file.</summary>
        [Theory]
        [InlineData("DWARF001", "Rest", "[DwarfMapper] public partial class M { public partial TownPlus Map(Town t); }", "Add [MapIgnore(\"Rest\")]")]
        [InlineData("DWARF001", "Rest", "[DwarfMapper] public partial class M { public partial HolderPlus Map(Holder h); }", "Add [MapIgnore<TownPlus>(\"Rest\")]")]
        [InlineData("DWARF072", "Number", Explicit + " public partial class M { " + Id + " public partial TownDto Map(Town t); }",
            "Add [MapProperty(\"Number\", \"Number\")]|Add [MapIgnore(\"Number\")]")]
        [InlineData("DWARF072", "Held", Explicit + " [GenerateMap<Outer.Box<int>, Outer.BoxDto>] public partial class M;",
            "Add [MapProperty<Box<int>, BoxDto>(\"Held\", \"Held\")]|Add [MapIgnore<BoxDto>(\"Held\")]")]
        public async Task The_title_of_an_action_is_the_directive_it_writes(string id, string member, string mapper, string titles)
        {
            Assert.Equal(titles, string.Join('|', (await ApplyEachAsync(Types + mapper, id, member)).Select(a => a.Title)));
        }

        /// <summary>A file that says <c>DwarfMapper.</c> itself gets a directive that says it too.</summary>
        [Fact]
        public async Task A_file_without_the_namespace_gets_a_name_it_can_find()
        {
            const string source = """
                                  namespace Demo;
                                  public class Town { public int Id { get; set; } }
                                  public class TownPlus { public int Id { get; set; } public int Rest { get; set; } }
                                  [DwarfMapper.DwarfMapper] public partial class M { public partial TownPlus Map(Town t); }
                                  """;

            var (_, fixedSource) = Assert.Single(await ApplyEachAsync(source, "DWARF001", "Rest"));

            Assert.Contains("[DwarfMapper.MapIgnore(\"Rest\")]", fixedSource, StringComparison.Ordinal);
            Assert.Empty(ReportsOf(fixedSource, "Rest"));
            GeneratorAssert.EmitsCompilableCode(fixedSource);
        }

        /// <summary>A type of no namespace is named plainly too, in the menu and in the file: what is written for any file begins with <c>global::</c>.</summary>
        [Fact]
        public async Task A_type_of_no_namespace_is_named_without_the_alias()
        {
            const string source = """
                                  using DwarfMapper;
                                  public class Town { public int Id { get; set; } }
                                  public class TownPlus { public int Id { get; set; } public int Rest { get; set; } }
                                  [DwarfMapper] [GenerateMap<Town, TownPlus>] public partial class M;
                                  """;

            var (title, fixedSource) = Assert.Single(await ApplyEachAsync(source, "DWARF001", "Rest"));

            Assert.Equal("Add [MapIgnore<TownPlus>(\"Rest\")]", title);
            Assert.Contains("[MapIgnore<TownPlus>(\"Rest\")]", fixedSource, StringComparison.Ordinal);
            Assert.Empty(ReportsOf(fixedSource, "Rest"));
            GeneratorAssert.EmitsCompilableCode(fixedSource);
        }

        /// <summary>A comment on the method stays in front of the attribute, and the method keeps its own line.</summary>
        [Fact]
        public async Task What_stands_around_the_place_stays_as_it_is()
        {
            const string source = Types + """
                                          /// <summary>The mapper.</summary>
                                          [DwarfMapper]
                                          public partial class M
                                          {
                                              /// <summary>The map.</summary>
                                              public partial TownPlus Map(Town t);

                                              public partial HolderPlus Hold(Holder h);
                                          }
                                          """;

            var (_, fixedSource) = Assert.Single(await ApplyEachAsync(source, "DWARF001", "Rest"));

            Assert.Equal(source.Replace("public partial TownPlus Map", "[MapIgnore(\"Rest\")]\n    public partial TownPlus Map", StringComparison.Ordinal), fixedSource);
        }

        /// <summary>
        ///     Every directive for every member, at once: this is how a mapper is turned to <c>AutoMatchMembers = false</c>. They are
        ///     all written at one place, on the method or on the class, where the batch fixer keeps the first alone. One that two
        ///     reports advise, that of a map and that of a query over the same objects, is written once, in however many parts the
        ///     class is.
        /// </summary>
        [Theory]
        [InlineData("DWARF072", 0, Explicit + "\npublic partial class M\n{\n    public partial TownDto Map(Town t);\n}",
            Explicit + "\npublic partial class M\n{\n    [MapProperty(\"Id\", \"Id\")]\n    [MapProperty(\"Number\", \"Number\")]\n    public partial TownDto Map(Town t);\n}")]
        [InlineData("DWARF072", 1, Explicit + "\npublic partial class M\n{\n    public partial TownDto Map(Town t);\n}",
            Explicit + "\npublic partial class M\n{\n    [MapIgnore(\"Id\")]\n    [MapIgnore(\"Number\")]\n    public partial TownDto Map(Town t);\n}")]
        [InlineData("DWARF072", 0,
            Explicit + "\npublic partial class M\n{\n    [MapProperty(\"In\", \"In\")]\n    public partial HolderDto Map(Holder h);\n\n    public partial IQueryable<HolderDto> Query(IQueryable<Holder> q);\n}",
            Explicit + "\n[MapProperty<Town, TownDto>(\"Id\", \"Id\")]\n[MapProperty<Town, TownDto>(\"Number\", \"Number\")]\npublic partial class M\n{\n    [MapProperty(\"In\", \"In\")]\n    public partial HolderDto Map(Holder h);\n\n    [MapProperty(\"In\", \"In\")]\n    public partial IQueryable<HolderDto> Query(IQueryable<Holder> q);\n}")]
        [InlineData("DWARF001", 0,
            "[DwarfMapper]\npublic partial class M\n{\n    public partial HolderPlus Map(Holder h);\n}\n\npublic partial class M\n{\n    public partial IQueryable<HolderPlus> Query(IQueryable<Holder> q);\n}",
            "[DwarfMapper]\npublic partial class M\n{\n    public partial HolderPlus Map(Holder h);\n}\n\n[MapIgnore<TownPlus>(\"Rest\")]\npublic partial class M\n{\n    public partial IQueryable<HolderPlus> Query(IQueryable<Holder> q);\n}")]
        [InlineData("DWARF001", 0,
            "[DwarfMapper]\npublic partial class M\n{\n    public partial HolderPlus Map(Holder h);\n\n    public partial IQueryable<HolderPlus> Query(IQueryable<Holder> q);\n}",
            "[DwarfMapper]\n[MapIgnore<TownPlus>(\"Rest\")]\npublic partial class M\n{\n    public partial HolderPlus Map(Holder h);\n\n    public partial IQueryable<HolderPlus> Query(IQueryable<Holder> q);\n}")]
        [InlineData("DWARF001", 0,
            "[DwarfMapper]\npublic partial class M\n{\n    public partial TownPlus Map(Town t);\n\n    public partial TownPlus Too(Town t);\n}\n\n[DwarfMapper]\npublic partial class N\n{\n    public partial TownPlus Map(Town t);\n}",
            "[DwarfMapper]\npublic partial class M\n{\n    [MapIgnore(\"Rest\")]\n    public partial TownPlus Map(Town t);\n\n    [MapIgnore(\"Rest\")]\n    public partial TownPlus Too(Town t);\n}\n\n[DwarfMapper]\npublic partial class N\n{\n    [MapIgnore(\"Rest\")]\n    public partial TownPlus Map(Town t);\n}")]
        [InlineData("DWARF001", 0,
            "[DwarfMapper]\npublic partial class M\n{\n    public partial HolderPlus Map(Holder h);\n}\n\n[DwarfMapper]\npublic partial class N\n{\n    public partial HolderPlus Map(Holder h);\n}",
            "[DwarfMapper]\n[MapIgnore<TownPlus>(\"Rest\")]\npublic partial class M\n{\n    public partial HolderPlus Map(Holder h);\n}\n\n[DwarfMapper]\n[MapIgnore<TownPlus>(\"Rest\")]\npublic partial class N\n{\n    public partial HolderPlus Map(Holder h);\n}")]
        public async Task All_of_them_are_written_at_once_and_each_once(string id, int action, string mapper, string expected)
        {
            using var workspace = new AdhocWorkspace();
            var document = DocumentIn(workspace, Types + mapper);
            var tree = await document.GetSyntaxTreeAsync();
            var reports = GeneratorTestHarness.Run(Types + mapper).Diagnostics.Where(d => d.Id == id)
                .Select(d => Diagnostic.Create(d.Descriptor, Location.Create(tree!, d.Location.SourceSpan), d.Properties)).ToImmutableArray();
            var provider = ProviderFor(id);
            var actions = new List<CodeAction>();
            await provider.RegisterCodeFixesAsync(new CodeFixContext(document, reports[0], (a, _) => actions.Add(a), CancellationToken.None));

            var forAll = await provider.GetFixAllProvider()!.GetFixAsync(new FixAllContext(document, provider, FixAllScope.Document, actions[action].EquivalenceKey!, [id],
                new Reported(reports), CancellationToken.None));

            var fixedSource = await ResultOfAsync(forAll!, document);
            Assert.Equal(expected, fixedSource[Types.Length..]);
            Assert.DoesNotContain(GeneratorTestHarness.Run(fixedSource).Diagnostics, d => d.Id == id);
        }

        /// <summary>The reports of a document, for Fix-All to ask for.</summary>
        private sealed class Reported(ImmutableArray<Diagnostic> reports) : FixAllContext.DiagnosticProvider
        {
            public override Task<IEnumerable<Diagnostic>> GetAllDiagnosticsAsync(Project project, CancellationToken cancellationToken)
            {
                return Task.FromResult<IEnumerable<Diagnostic>>(reports);
            }

            public override Task<IEnumerable<Diagnostic>> GetDocumentDiagnosticsAsync(Document document, CancellationToken cancellationToken)
            {
                return Task.FromResult<IEnumerable<Diagnostic>>(reports);
            }

            public override Task<IEnumerable<Diagnostic>> GetProjectDiagnosticsAsync(Project project, CancellationToken cancellationToken)
            {
                return Task.FromResult<IEnumerable<Diagnostic>>([]);
            }
        }

        private static Diagnostic[] ReportsOf(string source, string member)
        {
            return
            [
                .. GeneratorTestHarness.Run(source).Diagnostics
                    .Where(d => d.Id is "DWARF001" or "DWARF072" && d.GetMessage(CultureInfo.InvariantCulture).Contains($"{member}'", StringComparison.Ordinal))
            ];
        }

        /// <summary>What the lightbulb offers for the first report <paramref name="id" /> about <paramref name="member" />: the title of each action, and the source it leaves.</summary>
        private static async Task<List<(string Title, string Fixed)>> ApplyEachAsync(string source, string id, string member)
        {
            var report = ReportsOf(source, member).First(d => d.Id == id);
            using var workspace = new AdhocWorkspace();
            var document = DocumentIn(workspace, source);
            var actions = new List<CodeAction>();
            await ProviderFor(id).RegisterCodeFixesAsync(new CodeFixContext(document, report, (a, _) => actions.Add(a), CancellationToken.None)).ConfigureAwait(false);

            var applied = new List<(string Title, string Fixed)>();
            foreach (var action in actions)
            {
                applied.Add((action.Title, await ResultOfAsync(action, document).ConfigureAwait(false)));
            }

            return applied;
        }

        private static CodeFixProvider ProviderFor(string id)
        {
            return id == "DWARF001" ? new AddMapIgnoreCodeFixProvider() : new ResolveExplicitOnlyMemberCodeFixProvider();
        }

        private static Document DocumentIn(AdhocWorkspace workspace, string source)
        {
            return workspace.AddProject(ProjectInfo.Create(ProjectId.CreateNewId(), VersionStamp.Default, "FixAsm", "FixAsm", LanguageNames.CSharp,
                metadataReferences: GeneratorTestHarness.ReferenceSet)).AddDocument("M.cs", source);
        }

        private static async Task<string> ResultOfAsync(CodeAction action, Document document)
        {
            var operations = await action.GetOperationsAsync(CancellationToken.None).ConfigureAwait(false);
            var changed = operations.OfType<ApplyChangesOperation>().Single().ChangedSolution.GetDocument(document.Id)!;
            return (await changed.GetTextAsync().ConfigureAwait(false)).ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
        }
    }
}
