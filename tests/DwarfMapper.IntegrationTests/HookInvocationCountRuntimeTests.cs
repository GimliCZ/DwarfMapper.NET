// SPDX-License-Identifier: GPL-2.0-only

using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace DwarfMapper.IntegrationTests
{
    // Before/AfterMap hooks must fire EXACTLY ONCE per mapped node — including through the synthesized private
// helpers used for nested members and collection elements.
//
// This is the dual of a bug this library already shipped and fixed by hand: the synthesized helpers for
// nested/element maps did not replicate the pair's hooks, so hooks silently did NOT run (a no-op). The fix
// makes the helpers replicate the hooks — which opens the opposite failure: a helper that replicates them
// TWICE, or an element hook that also fires from the enclosing map. Nothing currently guards that direction,
// and a double-fired hook is exactly the kind of bug that is invisible unless you count.
//
// Counting is the whole point: an "it ran" assertion passes for both 1 and 2 invocations.

    public sealed class HookNode
    {
        public int V { get; set; }
    }

    public sealed class HookNodeDto
    {
        public int V { get; set; }
    }

    public sealed class HookRoot
    {
        public HookNode Nested { get; set; } = new();

        public List<HookNode> Items { get; set; } = new();
    }

    public sealed class HookRootDto
    {
        public HookNodeDto Nested { get; set; } = new();

        public List<HookNodeDto> Items { get; set; } = new();
    }

    [DwarfMapper]
    [GenerateMap<HookNode, HookNodeDto>]
    [GenerateMap<HookRoot, HookRootDto>]
    public partial class HookCountingMapper
    {
        public int NodeAfter;
        public int NodeBefore;

        // WHICH node each call saw, so a test can tell "once per node" from a total that merely adds up. The hook
        // parameters bind the hooks to the HookNode pair (an object-typed hook would apply to every pair), so they
        // are what the hooks read.
        public readonly List<(int Source, int Target)> SeenAfter = [];
        public readonly List<int> SeenBefore = [];

        [BeforeMap]
        private void OnBeforeNode(HookNode source)
        {
            NodeBefore++;
            SeenBefore.Add(source.V);
        }

        [AfterMap]
        private void OnAfterNode(HookNode source, HookNodeDto target)
        {
            NodeAfter++;
            SeenAfter.Add((source.V, target.V));
        }
    }

    /// <summary>The same pairs and hooks under Preserve, where a nested node's hooks did not run until round 37 (E-02).</summary>
    [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]
    [GenerateMap<HookNode, HookNodeDto>]
    [GenerateMap<HookRoot, HookRootDto>]
    public partial class PreservingHookCountingMapper
    {
        public readonly List<(int Source, int Target)> SeenAfter = [];
        public readonly List<int> SeenBefore = [];

        [BeforeMap]
        private void OnBeforeNode(HookNode source)
        {
            SeenBefore.Add(source.V);
        }

        [AfterMap]
        private void OnAfterNode(HookNode source, HookNodeDto target)
        {
            SeenAfter.Add((source.V, target.V));
        }
    }

    public class HookInvocationCountRuntimeTests
    {
        [Fact]
        public void Under_Preserve_hooks_fire_once_for_a_node_however_often_it_is_reached()
        {
            var mapper = new PreservingHookCountingMapper();
            var shared = new HookNode
            {
                V = 1
            };

            var dto = mapper.Map(new HookRoot
            {
                Nested = shared,
                Items =
                {
                    shared,
                    new HookNode
                    {
                        V = 2
                    },
                    shared
                }
            });

            Assert.Equal([1, 2], mapper.SeenBefore);
            Assert.Equal([(1, 1), (2, 2)], mapper.SeenAfter);
            Assert.Same(dto.Nested, dto.Items[0]);
            Assert.Same(dto.Nested, dto.Items[2]);
        }

        [Fact]
        public void Hooks_fire_exactly_once_per_node_through_nested_and_element_helpers()
        {
            var mapper = new HookCountingMapper();
            var src = new HookRoot
            {
                Nested = new HookNode
                {
                    V = 1
                },
                Items =
                {
                    new HookNode
                    {
                        V = 2
                    },
                    new HookNode
                    {
                        V = 3
                    },
                    new HookNode
                    {
                        V = 4
                    }
                }
            };

            var dto = mapper.Map(src);

            // 4 HookNode instances are mapped: 1 nested member + 3 collection elements.
            // Each hook must fire once per node — not zero (the original bug), not twice (its dual).
            Assert.Equal(4, mapper.NodeBefore);
            Assert.Equal(4, mapper.NodeAfter);

            // ...and once for EACH node: a total of 4 also passes when one node is hooked twice and another not at
            // all. Sorted, because the order the generated helpers visit the nodes in is not the contract. The
            // after-hook sees its target already mapped from that same source.
            Assert.Equal(new[]
                {
                    1, 2, 3, 4
                },
                mapper.SeenBefore.Order());
            Assert.Equal(new[]
                {
                    (1, 1), (2, 2), (3, 3), (4, 4)
                },
                mapper.SeenAfter.Order());

            // Sanity: the mapping itself is still correct.
            Assert.Equal(1, dto.Nested.V);
            Assert.Equal(new[]
                {
                    2, 3, 4
                },
                dto.Items.Select(i => i.V));
        }

        [Fact]
        public void Hooks_fire_once_on_a_direct_top_level_map()
        {
            var mapper = new HookCountingMapper();

            _ = mapper.Map(new HookNode
            {
                V = 7
            });

            Assert.Equal(1, mapper.NodeBefore);
            Assert.Equal(1, mapper.NodeAfter);
            Assert.Equal(7, Assert.Single(mapper.SeenBefore));
            Assert.Equal((7, 7), Assert.Single(mapper.SeenAfter));
        }
    }
}
