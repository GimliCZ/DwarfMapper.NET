// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

// An update-into method builds the reference context its nested helpers share, exactly as a create map does: with the
// mapper's mode (`preserve: true` under Preserve, `setNull: true` under OnCycle = SetNull), and with its own root pair
// already in it - the existing destination under Preserve, the source on the stack under SetNull. Without the flag the
// helpers ran their protocol against a context that ignores it: a shared source gave two targets, and a cycle ran to
// the depth exception instead of being cut. Without the root, a back-reference to the object being updated
// (`doc.Owner == folder`, the usual parent/children update) mapped a second copy of the root instead of pointing at it.
namespace DwarfMapper.Generator.Tests
{
    public class UpdateIntoContextModeTests
    {
        private const string Preserve = "[DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]";
        private const string SetNull = "[DwarfMapper(OnCycle = OnCycleStrategy.SetNull)]";

        private const string SharedSource = """
                                            #nullable enable
                                            using DwarfMapper;
                                            namespace Demo;
                                            public class Inner { public int V { get; set; } }
                                            public class InnerDto { public int V { get; set; } }
                                            public class Src { public Inner A { get; set; } = new(); public Inner B { get; set; } = new(); }
                                            public class Dst { public InnerDto A { get; set; } = new(); public InnerDto B { get; set; } = new(); }
                                            MODE
                                            public partial class M
                                            {
                                                public partial Dst Map(Src s);
                                                public partial void Update(Src s, Dst d);
                                            }
                                            public static class Probe
                                            {
                                                public static string Run()
                                                {
                                                    var shared = new Inner { V = 1 };
                                                    var m = new M();
                                                    var created = m.Map(new Src { A = shared, B = shared });
                                                    var d = new Dst();
                                                    m.Update(new Src { A = shared, B = shared }, d);
                                                    return Same(created.A, created.B) + "|" + Same(d.A, d.B);
                                                }

                                                private static string Same(InnerDto a, InnerDto b) => ReferenceEquals(a, b) ? "same" : "different";
                                            }
                                            """;

        // A folder whose document points back at it: the cycle runs through the root of the update itself.
        private const string BackReference = """
                                             #nullable enable
                                             using System.Collections.Generic;
                                             using DwarfMapper;
                                             namespace Demo;
                                             public class Folder { public string Name { get; set; } = ""; public List<Doc> Docs { get; set; } = new(); }
                                             public class Doc { public int Id { get; set; } public Folder? Owner { get; set; } }
                                             public class FolderDto { public string Name { get; set; } = ""; public List<DocDto> Docs { get; set; } = new(); }
                                             public class DocDto { public int Id { get; set; } public FolderDto? Owner { get; set; } }
                                             MODE
                                             public partial class M
                                             {
                                                 public partial FolderDto Map(Folder f);
                                                 public partial void Update(Folder f, FolderDto d);
                                             }
                                             public static class Probe
                                             {
                                                 public static string Run()
                                                 {
                                                     var f = new Folder { Name = "root" };
                                                     f.Docs.Add(new Doc { Id = 1, Owner = f });
                                                     var m = new M();
                                                     string created;
                                                     try
                                                     {
                                                         var dto = m.Map(f);
                                                         created = Owner(dto.Docs[0].Owner, dto);
                                                     }
                                                     catch (DwarfMappingDepthException)
                                                     {
                                                         created = "depth";
                                                     }

                                                     string updated;
                                                     try
                                                     {
                                                         var d = new FolderDto();
                                                         m.Update(f, d);
                                                         updated = Owner(d.Docs[0].Owner, d);
                                                     }
                                                     catch (DwarfMappingDepthException)
                                                     {
                                                         updated = "depth";
                                                     }

                                                     return created + "|" + updated;
                                                 }

                                                 private static string Owner(FolderDto? owner, FolderDto root) =>
                                                     owner is null ? "null" : ReferenceEquals(owner, root) ? "root" : "copy";
                                             }
                                             """;

        [Fact]
        public void Under_Preserve_an_update_keeps_one_target_for_a_shared_source()
        {
            Assert.Equal("same|same", RunProbe(SharedSource.Replace("MODE", Preserve, StringComparison.Ordinal)));
        }

        [Fact]
        public void Under_Preserve_a_back_reference_to_the_root_is_the_destination_being_updated()
        {
            Assert.Equal("root|root", RunProbe(BackReference.Replace("MODE", Preserve, StringComparison.Ordinal)));
        }

        [Fact]
        public void Under_SetNull_a_back_reference_to_the_root_is_cut_where_the_create_map_cuts_it()
        {
            Assert.Equal("null|null", RunProbe(BackReference.Replace("MODE", SetNull, StringComparison.Ordinal)));
        }

        [Fact]
        public void In_the_default_mode_a_back_reference_to_the_root_meets_the_depth_bound_on_both_endpoints()
        {
            Assert.Equal("depth|depth", RunProbe(BackReference.Replace("MODE", "[DwarfMapper]", StringComparison.Ordinal)));
        }

        [Fact]
        public void Under_SetNull_the_update_context_carries_the_setNull_flag()
        {
            var (diagnostics, generated) = GeneratorTestHarness.Run(BackReference.Replace("MODE", SetNull, StringComparison.Ordinal));
            Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.Contains("setNull: true", Body(generated, "Update(global::Demo.Folder f"), StringComparison.Ordinal);
        }

        private static string RunProbe(string source)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.True(assembly is not null,
                "did not emit: " + string.Join(", ", diagnostics.Concat(errors).Select(e => e.Id + " " + e.GetMessage(CultureInfo.InvariantCulture))));
            var probe = assembly.GetType("Demo.Probe");
            Assert.NotNull(probe);
            var run = probe.GetMethod("Run");
            Assert.NotNull(run);
            return Assert.IsType<string>(run.Invoke(null, null));
        }

        /// <summary>The body of the generated method whose declaration contains <paramref name="signature" />.</summary>
        internal static string Body(string generated, string signature)
        {
            var at = generated.IndexOf(signature, StringComparison.Ordinal);
            Assert.True(at >= 0, "no method " + signature + " in:\n" + generated);
            var open = generated.IndexOf('{', at);
            var depth = 0;
            for (var i = open; i < generated.Length; i++)
            {
                depth += generated[i] switch
                {
                    '{' => 1,
                    '}' => -1,
                    _ => 0
                };
                if (depth == 0)
                {
                    return generated[open..(i + 1)];
                }
            }

            return generated[open..];
        }
    }
}
