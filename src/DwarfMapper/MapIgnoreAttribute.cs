// SPDX-License-Identifier: GPL-2.0-only

using System;

namespace DwarfMapper
{
    /// <summary>
    ///     Excludes a member from mapping. Three placements:
    ///     <list type="bullet">
    ///         <item>
    ///             On a <b>mapping method or class</b> (class model): <c>[MapIgnore(destination)]</c> excludes
    ///             that destination from completeness checking (silences <c>DWARF001</c>). A member that a constructor
    ///             parameter sets is left to the parameter's default; without a default it is <c>DWARF079</c>.
    ///             On a method it holds for the object that the method maps. One that the method hands to another map (an
    ///             element of a collection, a <c>[MapDerivedType]</c> arm of another pair) goes by
    ///             <see cref="MapIgnoreAttribute{TTarget}" />; <c>DWARF090</c> reports it. On a class it holds for every pair
    ///             of types that the class declares, by a mapping method, a query or a <c>[GenerateMap]</c>, wherever an object
    ///             of the pair is met. For an object of another pair it does not hold, which <c>DWARF090</c> reports as well.
    ///         </item>
    ///         <item>
    ///             On a <b>source member</b> (the <c>[MapTo]</c> registry): <c>[MapIgnore]</c> never reads the
    ///             annotated member. Stack with <see cref="MapPropertyAttribute" /> for per-target map/ignore (positional).
    ///         </item>
    ///         <item>
    ///             On a <b>member of a type that hosts its own map</b> (<c>[GenerateMap]</c> on the destination type):
    ///             <c>[MapIgnore]</c> never assigns the annotated member. It holds for a host that inherits the member as well.
    ///         </item>
    ///     </list>
    /// </summary>
    [DwarfSurface(SurfaceCategory.ConsumerDirective)]
    [DwarfSurfaceSite(AttributeTargets.Property | AttributeTargets.Field,
        SurfaceEndpoints.Registry | SurfaceEndpoints.CoLocatedHost,
        "The member-placement form IS the registry form: the no-target constructor says 'never read THE ANNOTATED " +
        "MEMBER', which only means anything where the annotated type is itself the declaration of the mapping. " +
        "That holds at Registry ([MapTo] on the source type) and at CoLocatedHost ([GenerateMap<S,T>] on the " +
        "target type), so both stay claimed. At the other five endpoints the mapping is declared by a partial " +
        "method on a SEPARATE [DwarfMapper] class, which is also where the method/class form's completeness " +
        "obligation lives; a member of the DTO pair — two ordinary types the consumer may not even own — is not " +
        "part of that declaration and so has no destination set to exclude anything from. The two placements are " +
        "two features sharing a name, not one feature the generator happens to read in one place.")]
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Class | AttributeTargets.Property | AttributeTargets.Field,
        AllowMultiple = true,
        Inherited = false)]
    public sealed class MapIgnoreAttribute : Attribute
    {
        /// <summary>
        ///     Member-placement form: never read the annotated member (the <c>[MapTo]</c> registry), or never assign it (a type that
        ///     hosts its own map).
        /// </summary>
        public MapIgnoreAttribute()
        {
            Target = null;
        }

        /// <summary>Method/class-placement form (class model): ignore the destination member named <paramref name="target" />.</summary>
        /// <param name="target">Name of the destination member to ignore.</param>
        public MapIgnoreAttribute(string target)
        {
            Target = target;
        }

        /// <summary>
        ///     Name of the destination member to ignore (method/class form); <c>null</c> for the member form.
        ///     (Was <c>TargetMember</c> before 1.0; renamed for consistency with <see cref="MapPropertyAttribute" />.)
        /// </summary>
        public string? Target { get; }
    }
}
