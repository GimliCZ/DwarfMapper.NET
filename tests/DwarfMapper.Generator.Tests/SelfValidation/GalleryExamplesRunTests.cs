// SPDX-License-Identifier: GPL-2.0-only

using System.Collections.Generic;
using System.Linq;
using DwarfMapper.DocTooling;
using Xunit;

namespace DwarfMapper.Generator.Tests.SelfValidation
{
    /// <summary>
    ///     Every Gallery example RUNS under the suite. The Gallery is documentation that executes: each example's
    ///     <c>Run()</c> maps its own input and prints what arrived. Until this test nothing executed it - not CI,
    ///     not a test - so an example could throw, or stop reading what its mapper writes, and every build stayed
    ///     green. The list is the catalogue's own (<see cref="ExampleCatalogue.Scan" />), the one the Gallery runner
    ///     and the README index read, so a new example is covered the moment it is indexed.
    ///     <para>
    ///         Invoked through the catalogue's <see cref="DocExampleEntry.Run" />, as the Gallery's own runner does:
    ///         the examples are public static methods discovered by attribute, and that discovery is what is under
    ///         test here, not a list a reader would have to keep in step.
    ///     </para>
    /// </summary>
    public class GalleryExamplesRunTests
    {
        public static IEnumerable<object[]> Examples()
        {
            return ExampleCatalogue.Scan().Select(entry => new object[] { entry.RelativeFile });
        }

        [Theory]
        [MemberData(nameof(Examples))]
        public void The_gallery_example_runs(string relativeFile)
        {
            var entry = Assert.Single(ExampleCatalogue.Scan(), e => e.RelativeFile == relativeFile);

            entry.Run.Invoke(null, null);
        }
    }
}
