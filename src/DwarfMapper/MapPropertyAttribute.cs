// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;

namespace DwarfMapper
{
    /// <summary>
    ///     Explicitly maps a source member to a differently-named destination member, overriding name-based
    ///     matching for that destination. Three placements:
    ///     <list type="bullet">
    ///         <item>On a <b>mapping method</b> (class model): <c>[MapProperty(sourceName, targetName)]</c>.</item>
    ///         <item>
    ///             On a <b>source member</b> (the <c>[MapTo]</c> registry): <c>[MapProperty(destinationMember)]</c> —
    ///             the annotated member supplies that destination. Stack the attribute to bind across multiple
    ///             <c>[MapTo]</c> targets (positional, in source order).
    ///         </item>
    ///         <item>
    ///             On a <b>member of a type that hosts its own map</b> (<c>[GenerateMap]</c> on the destination type):
    ///             <c>[MapProperty(sourceMember)]</c> — that source member supplies the annotated one. It holds for a host that
    ///             inherits the member as well.
    ///         </item>
    ///     </list>
    /// </summary>
    [DwarfSurface(SurfaceCategory.ConsumerDirective)]
    [DwarfSurfaceSite(AttributeTargets.Property | AttributeTargets.Field,
        SurfaceEndpoints.Registry | SurfaceEndpoints.CoLocatedHost,
        "The member-placement form IS the registry form: its one-argument constructor names the destination that " +
        "THE ANNOTATED MEMBER supplies, which only means anything where the annotated type is itself the " +
        "declaration of the mapping. That holds at Registry ([MapTo] on the source type) and at CoLocatedHost " +
        "([GenerateMap<S,T>] on the target type), so both stay claimed. At the other five endpoints the mapping " +
        "is declared by a partial method on a SEPARATE [DwarfMapper] class and the DTO pair is just two ordinary " +
        "types the consumer may not even own — a member of them is not part of that mapper's declaration, so " +
        "there is no directive here for the endpoint to reach. The two placements are two features sharing a " +
        "name, not one feature the generator happens to read in one place.")]
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Property | AttributeTargets.Field,
        AllowMultiple = true,
        Inherited = false)]
    public sealed class MapPropertyAttribute : Attribute
    {
        /// <summary>Method-placement form: maps source member <paramref name="source" /> to <paramref name="target" />.</summary>
        /// <param name="source">Name of the source member to read from.</param>
        /// <param name="target">Name of the destination member to assign.</param>
        public MapPropertyAttribute(string source, string target)
        {
            Source = source;
            Target = target;
        }

        /// <summary>
        ///     Member-placement form (the <c>[MapTo]</c> registry): the annotated member supplies the destination
        ///     member <paramref name="target" />. On a member of a type that hosts its own map it is the other way round.
        /// </summary>
        /// <param name="target">
        ///     Name of the destination member this source member supplies; on a member of a host, of the source member that supplies it.
        /// </param>
        public MapPropertyAttribute(string target)
        {
            Source = target;
            Target = target;
        }

        /// <summary>Name of the source member to read from.</summary>
        public string Source { get; }

        /// <summary>Name of the destination member to assign.</summary>
        public string Target { get; }

        /// <summary>
        ///     Optional name of a conversion method declared in the mapper class used to
        ///     transform the source value into the destination type. The method must take
        ///     the source member type and return the destination member type. It is then for
        ///     the members that name it: no other member is converted by it.
        /// </summary>
        public string? Use { get; set; }

        /// <summary>
        ///     Optional constant value coalesced onto the source — emitted verbatim as <c>source ?? value</c>
        ///     (so it takes effect when the source member is null; on a reference declared not to be null the <c>??</c> is
        ///     simply a harmless no-op, and a <b>value-type</b> source such as <c>int</c>, which is never null, is
        ///     <c>DWARF049</c>). The value must be assignable to the destination type (else <c>DWARF049</c>).
        ///     Direct-assignable members only — not combinable with a <see cref="Use" /> converter.
        /// </summary>
        public object? NullSubstitute { get; set; }

        /// <summary>
        ///     Optional name of a <c>bool</c>-returning predicate method on the mapper that takes the source; the
        ///     assignment is emitted only when it returns true (<c>if (Predicate(src)) target.Member = …;</c>),
        ///     otherwise the destination keeps its default. An invalid predicate is <c>DWARF050</c>, and so is a guard on a
        ///     member that is set while the object is built (by a constructor's parameter, or because it is <c>init</c>-only
        ///     or <c>required</c>): there is no assignment to leave out.
        /// </summary>
        public string? When { get; set; }

        /// <summary>
        ///     Optional .NET format string applied when converting the source to a <b>string</b> destination —
        ///     emitted as <c>source.ToString(format, CultureInfo.InvariantCulture)</c>. E.g. <c>"yyyy-MM-dd"</c> for
        ///     a <c>DateTime</c>, <c>"F2"</c> for a <c>decimal</c>, <c>"N0"</c> for an <c>int</c>.
        ///     <para>
        ///         The provider is always <see cref="CultureInfo.InvariantCulture" /> — by
        ///         design, so the formatted output is stable across deployments and threads rather than shifting with
        ///         the ambient culture (the same reason every generated <c>Parse</c>/<c>ToString</c> is invariant).
        ///         Only valid when the destination member is <c>string</c> and the source is
        ///         <see cref="IFormattable" />, and not combinable with <see cref="Use" />; otherwise
        ///         <c>DWARF073</c>.
        ///     </para>
        /// </summary>
        public string? StringFormat { get; set; }

        /// <summary>
        ///     States that the destination member may receive a <c>null</c> from a nullable source although its type
        ///     forbids one. The generated assignment does not change - the source value is written as it is - and
        ///     <c>DWARF070</c> is not reported for this member, because the null is now declared rather than
        ///     overlooked. Use it where the null is deliberate (for example parity with a mapper that wrote the raw
        ///     value); where it is not, prefer <see cref="NullSubstitute" /> or a nullable destination. Stated on a
        ///     member that no null can reach, it is itself reported (<c>DWARF116</c>).
        /// </summary>
        public bool AllowNull { get; set; }

        /// <summary>
        ///     States that the destination member keeping its default when the <see cref="When" /> predicate is false
        ///     is intended, so <c>DWARF066</c> is not reported for it. The generated code does not change. Meaningful
        ///     only beside <see cref="When" /> on a map that creates its destination; without <see cref="When" />, on a
        ///     member <c>DWARF066</c> would not report (a nullable member, a value type, a member with its own non-null
        ///     default) or on an update-into, which keeps the current value rather than a default, it accepts nothing
        ///     and is itself reported (<c>DWARF116</c>).
        /// </summary>
        public bool KeepDefault { get; set; }
    }
}
