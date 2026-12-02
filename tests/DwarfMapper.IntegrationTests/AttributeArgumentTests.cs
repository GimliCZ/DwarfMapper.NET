// SPDX-License-Identifier: GPL-2.0-only

using System.Collections.Generic;
using Xunit;

namespace DwarfMapper.IntegrationTests
{
    /// <summary>
    ///     The generator reads DwarfMapper's attributes from the semantic model - the arguments a declaration wrote - so
    ///     their properties' getters never run inside a build. They are public API all the same: a consumer's analyzer,
    ///     a reflection-based check or a documentation tool reads an applied attribute through them. Each test builds an
    ///     attribute the way a declaration does and reads every argument back, so a constructor that stored the wrong
    ///     argument, or a property that lost its default, fails here rather than in someone else's tool.
    /// </summary>
    public class AttributeArgumentTests
    {
        [Fact]
        public void The_member_directive_reads_back_every_argument()
        {
            var renamed = new MapPropertyAttribute("FullName", "Name")
            {
                NullSubstitute = "anonymous",
                When = "HasName",
                StringFormat = "N2",
                AllowNull = true
            };

            Assert.Equal("anonymous", renamed.NullSubstitute);
            Assert.Equal("HasName", renamed.When);
            Assert.Equal("N2", renamed.StringFormat);
            Assert.True(renamed.AllowNull);

            var plain = new MapPropertyAttribute("FullName", "Name");
            Assert.Null(plain.NullSubstitute);
            Assert.Null(plain.When);
            Assert.Null(plain.StringFormat);
            Assert.False(plain.AllowNull);
        }

        [Fact]
        public void The_pair_scoped_directives_read_back_every_argument()
        {
            var property = new MapPropertyAttribute<Source, Target>("FullName", "Name")
            {
                Use = "Trim",
                NullSubstitute = "",
                When = "HasName",
                AllowNull = true
            };

            Assert.Equal("FullName", property.Source);
            Assert.Equal("Name", property.Target);
            Assert.Equal("Trim", property.Use);
            Assert.Equal("", property.NullSubstitute);
            Assert.Equal("HasName", property.When);
            Assert.True(property.AllowNull);

            Assert.Equal("Secret", new MapIgnoreAttribute<Target>("Secret").Target);

            var constant = new MapValueAttribute<Target>("Tier", 3);
            Assert.Equal("Tier", constant.Target);
            Assert.Equal(3, constant.Value);
            Assert.Null(constant.Use);

            var computed = new MapValueAttribute<Target>("Stamp")
            {
                Use = "Now"
            };
            Assert.Equal("Stamp", computed.Target);
            Assert.Null(computed.Value);
            Assert.Equal("Now", computed.Use);
        }

        [Fact]
        public void The_method_and_class_directives_read_back_every_argument()
        {
            Assert.True(new AutoNestAttribute().Enabled);
            Assert.False(new AutoNestAttribute(false).Enabled);

            var defaults = new DwarfMapperAttribute();
            Assert.True(defaults.AutoMatchMembers);
            Assert.True(defaults.RegisterCollectionShapes);
            var configured = new DwarfMapperAttribute
            {
                AutoMatchMembers = false,
                RegisterCollectionShapes = false
            };
            Assert.False(configured.AutoMatchMembers);
            Assert.False(configured.RegisterCollectionShapes);

            Assert.Equal("Password", new MapIgnoreSourceAttribute("Password").Source);

            var flatten = new FlattenGraphAttribute("Root", "Nodes");
            Assert.Equal("Root", flatten.SourceNavigation);
            Assert.Equal("Nodes", flatten.TargetCollection);

            var key = new MapCollectionKeyAttribute("Lines", "Sku");
            Assert.Equal("Lines", key.CollectionMember);
            Assert.Equal("Sku", key.KeyMember);

            var derived = new MapDerivedTypeAttribute(typeof(Source), typeof(Target));
            Assert.Same(typeof(Source), derived.SourceType);
            Assert.Same(typeof(Target), derived.TargetType);

            Assert.Same(typeof(List<>), new GenerateWrapperMapAttribute(typeof(List<>)).Wrapper);
        }

        private sealed class Source;

        private sealed class Target;
    }
}
