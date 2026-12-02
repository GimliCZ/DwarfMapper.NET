// SPDX-License-Identifier: GPL-2.0-only

using System.Reflection;
using Xunit;

namespace DwarfMapper.Generator.Tests.SelfValidation
{
    /// <summary>
    ///     <c>[DwarfSurface]</c> is read by the surface catalogue through its attribute DATA, so its <c>Security</c> and
    ///     <c>Discovery</c> getters never ran. Read here through the attribute instance as declared on two runtime
    ///     types, so the two reading paths cannot drift: a declaration's named arguments and the properties they set
    ///     mean the same thing.
    /// </summary>
    public class SurfaceAttributeReadBackTests
    {
        [Fact]
        public void A_declared_security_surface_reads_back_through_its_property()
        {
            var surface = Assert.Single(typeof(DwarfMapperAttribute).GetCustomAttributes<DwarfSurfaceAttribute>());

            Assert.Equal(SecuritySurface.TrustBoundary | SecuritySurface.ResourceBound, surface.Security);
            Assert.Equal(Discoverability.GalleryExample, surface.Discovery);
        }

        [Fact]
        public void A_declared_discoverability_reads_back_through_its_property()
        {
            var surface = Assert.Single(typeof(DwarfProvidesMapAttribute).GetCustomAttributes<DwarfSurfaceAttribute>());

            Assert.Equal(Discoverability.Infrastructure, surface.Discovery);
            Assert.Equal(SecuritySurface.None, surface.Security);
        }
    }
}
