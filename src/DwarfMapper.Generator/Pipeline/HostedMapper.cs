// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;
using DwarfMapper.Generator.Collections;
using DwarfMapper.Generator.Diagnostics;
using DwarfMapper.Generator.Model;

namespace DwarfMapper.Generator.Pipeline
{
    /// <summary>The mapper that is generated beside a type which hosts its maps.</summary>
    /// <param name="Model">The mapper.</param>
    /// <param name="Taken">The name it takes in its namespace, or <see langword="null" /> for one that is refused already and takes none.</param>
    internal sealed record HostedMapper(MapperClassModel Model, HostedMapper.Name? Taken)
    {
        /// <summary>
        ///     The names that more than one of the types take, which can be told only when all are read: <c>One.Order</c> and
        ///     <c>Two.Order</c> would both get an <c>OrderMapper</c>. Where the types stand is needed for these alone, so it is dropped
        ///     for all others and an edit above them changes nothing.
        /// </summary>
        public static EquatableArray<Name> TakenTwice(IEnumerable<HostedMapper> all)
        {
            return EquatableArray.From(all
                .Select(hosted => hosted.Taken)
                .OfType<Name>()
                .GroupBy(name => name.Mapper, StringComparer.Ordinal)
                .Where(same => same.Count() > 1)
                .SelectMany(same => same)
                .OrderBy(name => name.Host, StringComparer.Ordinal));
        }

        /// <summary>The mapper, refused where another type takes its name as well (DWARF057).</summary>
        public MapperClassModel Among(EquatableArray<Name> takenTwice)
        {
            if (Taken is not { } own)
            {
                return Model;
            }

            var others = takenTwice.Where(name => name.Mapper == own.Mapper).ToList();
            return others.Remove(own)
                ? Model with
                {
                    Diagnostics = EquatableArray.From(Model.Diagnostics.Append(new DiagnosticInfo(
                        DiagnosticDescriptors.CoLocatedMapperNameCollision,
                        own.Location,
                        $"the co-located mapping on '{own.Host}' would generate a mapper named '{own.Mapper}', and so would that on " +
                        string.Join(", ", others.Select(other => $"'{other.Host}'")) + " — rename all but one of them, or declare a [DwarfMapper] mapper class instead")))
                }
                : Model;
        }

        /// <summary>The name of a generated mapper, and the type that it is generated for.</summary>
        internal sealed record Name(string Mapper, string Host, LocationInfo? Location);
    }
}
