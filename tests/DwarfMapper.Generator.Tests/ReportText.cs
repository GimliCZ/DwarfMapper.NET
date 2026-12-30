// SPDX-License-Identifier: GPL-2.0-only

using System;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>What the sentences of whole reports have in common, for the tests that expect them word for word.</summary>
    internal static class ReportText
    {
        /// <summary>The <paramref name="type" /> in a sentence, with the article before it.</summary>
        internal static string One(string type)
        {
            return ("aeio".Contains(type[0], StringComparison.OrdinalIgnoreCase) ? "an" : "a") + $" '{type}'";
        }
    }
}
