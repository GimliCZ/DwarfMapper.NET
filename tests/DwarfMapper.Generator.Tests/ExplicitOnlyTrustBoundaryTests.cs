// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     DWARF072 / <c>[DwarfMapper(AutoMatchMembers = false)]</c> — the trust-boundary / anti-over-posting guard.
    ///     <para>
    ///         By-name auto-matching is exactly how mass assignment (OWASP API6) happens with a mapper: an
    ///         attacker-controlled <c>IsAdmin</c> that lines up by name with a protected entity field is copied silently,
    ///         and the completeness gate never notices because the field IS mapped. Proven directly: with auto-matching on,
    ///         <c>IsAdmin = input.IsAdmin</c> is emitted with zero diagnostics. Explicit-only mode refuses to auto-wire, so
    ///         the over-post becomes a build error the developer must resolve deliberately.
    ///     </para>
    ///     <para>
    ///         The negative cases matter as much as the positive one: explicit <c>[MapProperty]</c>, <c>[MapValue]</c> and
    ///         <c>[MapIgnore]</c> must still work, or the mode is unusable and nobody adopts it. That it holds for every pair, at every
    ///         endpoint, is asked by <see cref="ExplicitOnlyHoldsForEveryPairTests" />.
    ///     </para>
    /// </summary>
    public class ExplicitOnlyTrustBoundaryTests
    {
        private static string[] Ids(string source)
        {
            return GeneratorTestHarness.Run(source).Diagnostics.Select(d => d.Id).ToArray();
        }

        [Fact]
        public void Default_mapper_silently_auto_wires_a_same_named_field()
        {
            // The baseline this feature exists to fix: without the guard, a same-named field auto-wires with no
            // diagnostic. This is the mass-assignment amplifier, asserted so a regression that "helpfully" made
            // auto-match safe-by-default (changing everyone's behaviour) would show up here.
            const string source = """
                                  using DwarfMapper;
                                  namespace Demo;
                                  public class UserInput { public string Name { get; set; } = ""; public bool IsAdmin { get; set; } }
                                  public class UserEntity { public string Name { get; set; } = ""; public bool IsAdmin { get; set; } }
                                  [DwarfMapper]
                                  public partial class M { public partial UserEntity Map(UserInput input); }
                                  """;

            var (diagnostics, generated) = GeneratorTestHarness.Run(source);

            Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.Contains("IsAdmin = input.IsAdmin", generated, StringComparison.Ordinal);
        }

        [Fact]
        public void Explicit_only_refuses_to_auto_wire_a_same_named_field()
        {
            const string source = """
                                  using DwarfMapper;
                                  namespace Demo;
                                  public class UserInput { public string Name { get; set; } = ""; public bool IsAdmin { get; set; } }
                                  public class UserEntity { public string Name { get; set; } = ""; public bool IsAdmin { get; set; } }
                                  [DwarfMapper(AutoMatchMembers = false)]
                                  public partial class M { public partial UserEntity Map(UserInput input); }
                                  """;

            var (diagnostics, _) = GeneratorTestHarness.Run(source);

            // Both Name and IsAdmin have same-named sources; both must be surfaced, not silently wired.
            var d072 = diagnostics.Where(x => x.Id == "DWARF072").ToList();
            Assert.Equal(2, d072.Count);
            Assert.All(d072, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));

            var messages = string.Join(" | ", d072.Select(d => d.GetMessage(CultureInfo.InvariantCulture)));
            Assert.Contains("IsAdmin", messages, StringComparison.Ordinal);
            Assert.Contains("Name", messages, StringComparison.Ordinal);
        }

        [Fact]
        public void Explicit_only_refuses_the_by_name_match_before_resolving_it()
        {
            // The refusal `continue`s past the resolver. That is what makes it a trust boundary rather than a
            // warning bolted onto a wire that still happens: a same-named source whose type does not even
            // convert (a class into a bool) is refused for being same-named and for nothing else — no DWARF005
            // about a conversion the mapper was never going to perform.
            const string source = """
                                  using DwarfMapper;
                                  namespace Demo;
                                  public class Flag { }
                                  public class UserInput { public string Name { get; set; } = ""; public Flag IsAdmin { get; set; } = new(); }
                                  public class UserEntity { public string Name { get; set; } = ""; public bool IsAdmin { get; set; } }
                                  [DwarfMapper(AutoMatchMembers = false)]
                                  public partial class M { public partial UserEntity Map(UserInput input); }
                                  """;

            var (diagnostics, _) = GeneratorTestHarness.Run(source);

            Assert.Equal(2, diagnostics.Count(d => d.Id == "DWARF072"));
            Assert.Equal(["DWARF072"], diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).Distinct().ToArray());
        }

        [Fact]
        public void Explicit_only_honours_MapProperty_and_MapIgnore_and_then_compiles()
        {
            // The intended usage: map what you allow, ignore what you protect — every field a deliberate decision.
            const string source = """
                                  using DwarfMapper;
                                  namespace Demo;
                                  public class UserInput { public string Name { get; set; } = ""; public bool IsAdmin { get; set; } }
                                  public class UserEntity { public string Name { get; set; } = ""; public bool IsAdmin { get; set; } }
                                  [DwarfMapper(AutoMatchMembers = false)]
                                  [MapIgnore("IsAdmin")]
                                  public partial class M
                                  {
                                      [MapProperty(nameof(UserInput.Name), nameof(UserEntity.Name))]
                                      public partial UserEntity Map(UserInput input);
                                  }
                                  """;

            var (diagnostics, generated) = GeneratorTestHarness.Run(source);

            Assert.DoesNotContain(diagnostics, d => d.Id == "DWARF072");
            Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            // Name is mapped (explicitly); IsAdmin is not assigned at all (ignored) — the protected field cannot
            // be over-posted.
            Assert.Contains("Name = input.Name", generated, StringComparison.Ordinal);
            Assert.DoesNotContain("IsAdmin = input.IsAdmin", generated, StringComparison.Ordinal);
        }

        [Fact]
        public void Explicit_only_still_reports_a_truly_unmapped_member_as_DWARF001_not_DWARF072()
        {
            // A destination member with NO source at all is the DWARF001 case, unchanged. DWARF072 is specifically
            // the "a source EXISTS but I won't auto-wire it" case — the distinction is the whole point.
            const string source = """
                                  using DwarfMapper;
                                  namespace Demo;
                                  public class UserInput { public string Name { get; set; } = ""; }
                                  public class UserEntity { public string Name { get; set; } = ""; public int Orphan { get; set; } }
                                  [DwarfMapper(AutoMatchMembers = false)]
                                  public partial class M
                                  {
                                      [MapProperty(nameof(UserInput.Name), nameof(UserEntity.Name))]
                                      public partial UserEntity Map(UserInput input);
                                  }
                                  """;

            var ids = Ids(source);
            Assert.Contains("DWARF001", ids); // Orphan: no source
            Assert.DoesNotContain("DWARF072", ids); // Name is explicitly mapped; nothing auto-wireable remains
        }

        [Fact]
        public void Explicit_only_still_allows_MapValue_to_satisfy_a_member()
        {
            const string source = """
                                  using DwarfMapper;
                                  namespace Demo;
                                  public class UserInput { public string Name { get; set; } = ""; }
                                  public class UserEntity { public string Name { get; set; } = ""; public string Source { get; set; } = ""; }
                                  [DwarfMapper(AutoMatchMembers = false)]
                                  public partial class M
                                  {
                                      [MapProperty(nameof(UserInput.Name), nameof(UserEntity.Name))]
                                      [MapValue(nameof(UserEntity.Source), "api")]
                                      public partial UserEntity Map(UserInput input);
                                  }
                                  """;

            var (diagnostics, _) = GeneratorTestHarness.Run(source);
            Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        }

        [Fact]
        public void Explicit_only_asks_for_the_parameters_of_a_constructor_too()
        {
            // A constructor's parameter is a member under another syntax: `record Dst(int Id, string Name)` says what
            // `class Dst { Id; Name; }` says. It was matched by name all the same, because the call needs it. It is named instead, and
            // a record stays mappable.
            static string Mapped(string directives) => $$"""
                using DwarfMapper;
                namespace Demo;
                public class Src { public int Id { get; set; } public string Name { get; set; } = ""; }
                public record Dst(int Id, string Name);
                [DwarfMapper(AutoMatchMembers = false)]
                public partial class M { {{directives}} public partial Dst Map(Src s); }
                """;

            Assert.Equal(["DWARF072", "DWARF072"], GeneratorTestHarness.Run(Mapped("")).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id));
            GeneratorAssert.CompilesClean(Mapped("[MapProperty(nameof(Src.Id), nameof(Dst.Id))] [MapProperty(nameof(Src.Name), nameof(Dst.Name))]"));
        }

        [Fact]
        public void Explicit_only_asks_for_the_members_of_a_nested_object_too()
        {
            // Mapping `Home` says that the object is mapped, and nothing of what is in it. Its members were matched by name for that,
            // so an `IsAdmin` one level down was copied under a mapper that promises to copy nothing by name.
            static string Mapped(string ofThePair) => $$"""
                using DwarfMapper;
                namespace Demo;
                public class Addr { public string City { get; set; } = ""; }
                public class AddrDto { public string City { get; set; } = ""; }
                public class Src { public string Name { get; set; } = ""; public Addr Home { get; set; } = new(); }
                public class Dst { public string Name { get; set; } = ""; public AddrDto Home { get; set; } = new(); }
                [DwarfMapper(AutoMatchMembers = false)]
                {{ofThePair}}
                public partial class M
                {
                    [MapProperty(nameof(Src.Name), nameof(Dst.Name))]
                    [MapProperty(nameof(Src.Home), nameof(Dst.Home))]
                    public partial Dst Map(Src s);
                }
                """;

            Assert.StartsWith("Destination member 'City' of 'AddrDto' has a same-named source member",
                Assert.Single(GeneratorTestHarness.Run(Mapped("")).Diagnostics, d => d.Severity == DiagnosticSeverity.Error).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            GeneratorAssert.CompilesClean(Mapped("[MapProperty<Addr, AddrDto>(nameof(Addr.City), nameof(AddrDto.City))]"));
        }
    }
}
