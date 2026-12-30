// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Xunit;

// [MapCollectionKey] merges the source list into the destination's own list by key: a matched element replaces its
// slot, a new key is appended, and an existing element whose key the source lacks STAYS. The null skip
// (SkipNullSourceMembers, [MapNullSkip]) and a When predicate each guard a member; neither may turn the keyed merge
// into a whole-list replacement. The update-into emitter tested "deferred" before "keyed", so a keyed member under
// either guard went to the deferred assignments, which know no keys: `if (s.Items is not null) d.Items = copy(s.Items);`
// silently dropped every element the source did not mention. Gallery 27 teaches the null-skip PATCH and Gallery 46
// the keyed merge; a reader who puts them on one method met exactly this. A When predicate still decides whether the
// merge runs at all: the last call below carries a new element, and only the predicate keeps it out.
namespace DwarfMapper.Generator.Tests
{
    public class CollectionKeyUnderNullSkipAndWhenTests
    {
        private const string Source = """
                                      #nullable enable
                                      using System.Collections.Generic;
                                      using System.Linq;
                                      using DwarfMapper;
                                      namespace Demo;
                                      public class Item { public int Id { get; set; } public string Name { get; set; } = ""; }
                                      public class Src { public bool Allow { get; set; } = true; public List<Item>? Items { get; set; } }
                                      public class Dst { public List<Item> Items { get; set; } = new(); }
                                      CLASS
                                      public partial class M
                                      {
                                          [MapCollectionKey(nameof(Dst.Items), nameof(Item.Id))]
                                          METHOD
                                          public partial void Merge(Src s, Dst d);
                                          private static bool Allowed(Src s) => s.Allow;
                                      }
                                      public static class Probe
                                      {
                                          public static string Run()
                                          {
                                              var d = new Dst();
                                              d.Items.Add(new Item { Id = 1, Name = "a" });
                                              d.Items.Add(new Item { Id = 2, Name = "b" });
                                              var m = new M();
                                              m.Merge(new Src { Items = new List<Item> { new Item { Id = 1, Name = "a2" }, new Item { Id = 3, Name = "c" } } }, d);
                                              var merged = Ids(d);
                                              // A null source list changes nothing; a new element is merged unless a When predicate turns it away.
                                              m.Merge(new Src { Items = null }, d);
                                              m.Merge(new Src { Allow = false, Items = new List<Item> { new Item { Id = 4, Name = "d" } } }, d);
                                              return merged + "|" + Ids(d);
                                          }

                                          private static string Ids(Dst d) => string.Join(",", d.Items.Select(i => i.Id + i.Name));
                                      }
                                      """;

        // 1 replaced, 2 kept (the source does not mention it), 3 appended; then the null list changes nothing, and 4 is
        // appended unless the predicate keeps it out.
        private const string Merged = "1a2,2b,3c|1a2,2b,3c,4d";
        private const string MergedThenTurnedAway = "1a2,2b,3c|1a2,2b,3c";

        private const string When = "[MapProperty(nameof(Src.Items), nameof(Dst.Items), When = nameof(Allowed))]";

        public static TheoryData<string, string, string, string> EveryGuard() => new()
        {
            { "no guard (control)", "[DwarfMapper]", "", Merged },
            { "SkipNullSourceMembers", "[DwarfMapper(SkipNullSourceMembers = true)]", "", Merged },
            { "[MapNullSkip] on the method", "[DwarfMapper]", "[MapNullSkip]", Merged },
            { "[MapNullSkip<S, T>] on the class", "[DwarfMapper]\n[MapNullSkip<Src, Dst>]", "", Merged },
            { "When", "[DwarfMapper]", When, MergedThenTurnedAway },
            { "When under SkipNullSourceMembers", "[DwarfMapper(SkipNullSourceMembers = true)]", When, MergedThenTurnedAway }
        };

        [Theory]
        [MemberData(nameof(EveryGuard))]
        public void A_keyed_merge_keeps_the_elements_the_source_does_not_mention_under_every_guard(string guard, string classAttributes, string methodAttributes, string expected)
        {
            var source = Source.Replace("CLASS", classAttributes, StringComparison.Ordinal).Replace("METHOD", methodAttributes, StringComparison.Ordinal);
            var (diagnostics, generated, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.True(assembly is not null,
                guard + ": did not emit: " + string.Join(", ", diagnostics.Concat(errors).Select(e => e.Id + " " + e.GetMessage(CultureInfo.InvariantCulture))));
            // The keyed merge never assigns the destination list itself.
            Assert.DoesNotContain("d.Items =", generated, StringComparison.Ordinal);
            var probe = assembly.GetType("Demo.Probe");
            Assert.NotNull(probe);
            var run = probe.GetMethod("Run");
            Assert.NotNull(run);
            Assert.Equal(expected + " (" + guard + ")", Assert.IsType<string>(run.Invoke(null, null)) + " (" + guard + ")");
        }
    }
}
