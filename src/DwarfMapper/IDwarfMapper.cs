// SPDX-License-Identifier: GPL-2.0-only

using System.Diagnostics.CodeAnalysis;

namespace DwarfMapper
{
    /// <summary>
    ///     Ambient mapper facade: resolves a map from the process-wide <see cref="DwarfMapperRegistry" /> by
    ///     destination type. This is the cross-assembly convenience (AutoMapper-<c>IMapper</c>-style ergonomics)
    ///     — inject it once and call <c>Map&lt;TDestination&gt;(source)</c> regardless of which assembly declared
    ///     the map. Prefer the concrete generated mapper classes for in-assembly mapping (compile-checked, no
    ///     dictionary hop); use this only for ambient / cross-assembly resolution.
    /// </summary>
    public interface IDwarfMapper
    {
        /// <summary>
        ///     Maps <paramref name="source" /> to <typeparamref name="TDestination" /> (resolved by the
        ///     runtime type of <paramref name="source" />).
        /// </summary>
        TDestination Map<TDestination>(object source);

        /// <summary>
        ///     Maps <paramref name="source" /> to <typeparamref name="TDestination" /> using the static
        ///     source type — avoids the <c>GetType()</c> hop when the source type is known.
        /// </summary>
        TDestination Map<TSource, TDestination>([DisallowNull] TSource source);

        /// <summary>
        ///     Maps <paramref name="source" /> ONTO the existing <paramref name="destination" />, preserving its
        ///     identity — the update-into (merge) shape.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Both other overloads CONSTRUCT a new destination, which is the wrong shape for a tracked
        ///         entity, a pooled object, or a PATCH endpoint. Before this existed, the only way to reach
        ///         update-into was to inject the concrete generated mapper alongside the facade — the single place
        ///         a ~300-map migration was not a near-verbatim swap, at 16 call sites.
        ///     </para>
        ///     <para>
        ///         Fully generic in both directions, so both types are known at the call site: this is no more
        ///         type-erased than <see cref="Map{TSource,TDestination}(TSource)" />, which already ships.
        ///     </para>
        ///     <para>
        ///         Resolved from an exact <c>(TSource, TDestination)</c> pair in a key space distinct from the
        ///         create-maps — a pair can have both, and they are different operations.
        ///     </para>
        /// </remarks>
        void Map<TSource, TDestination>([DisallowNull] TSource source, [DisallowNull] TDestination destination);
    }

    /// <summary>
    ///     Default <see cref="IDwarfMapper" /> backed by <see cref="DwarfMapperRegistry" />. Stateless;
    ///     register a single instance (see the generated <c>AddDwarfMappers</c> DI extension).
    /// </summary>
    public sealed class DwarfMapperFacade : IDwarfMapper
    {
        /// <summary>Shared stateless instance (the registry holds the only mutable state).</summary>
        public static readonly IDwarfMapper Instance = new DwarfMapperFacade();

        /// <inheritdoc />
        public TDestination Map<TDestination>(object source)
        {
            return (TDestination)DwarfMapperRegistry.Map(source, typeof(TDestination));
        }

        /// <inheritdoc />
        /// <remarks>
        ///     The same resolution as <see cref="Dwarf.Map{TSource,TDestination}(TSource)" />: the exact
        ///     <c>(TSource, TDestination)</c> pair first, so <c>Map&lt;Base, Dto&gt;(derived)</c> uses the map the caller
        ///     asked for rather than dispatching on the derived runtime type, then the runtime-type walk. Through this
        ///     interface the call is never bound at compile time - that would bypass an injected implementation - so
        ///     it always looks the pair up.
        /// </remarks>
        public TDestination Map<TSource, TDestination>([DisallowNull] TSource source)
        {
            return Dwarf.Map<TSource, TDestination>(source);
        }

        /// <inheritdoc />
        public void Map<TSource, TDestination>([DisallowNull] TSource source, [DisallowNull] TDestination destination)
        {
            Dwarf.Map(source, destination);
        }
    }
}
