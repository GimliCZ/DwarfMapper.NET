// SPDX-License-Identifier: GPL-2.0-only

using System;

namespace DwarfMapper
{
    /// <summary>
    ///     Declares a mapping from <typeparamref name="TSource" /> to <typeparamref name="TTarget" /> WITHOUT
    ///     writing a <c>partial</c> method per pair. Both placements get the same completeness gate,
    ///     conversions, nested/collection handling, and hooks as a declared partial mapper — they differ only
    ///     in <i>where</i> the generated method lands.
    ///     <para>
    ///         <b>Mode 1 — on a <c>[DwarfMapper]</c> partial class.</b> The generator emits
    ///         <c>public TTarget Map(TSource src)</c> overloads (one per declared pair) into that class. This keeps
    ///         migration low-ceremony: the source/target types stay plain POCOs (no attributes on them), and each
    ///         mapping is a single attribute line — a near-mechanical replacement for, e.g., AutoMapper's
    ///         <c>CreateMap&lt;A, B&gt;()</c>:
    ///     </para>
    ///     <code>
    /// [DwarfMapper]
    /// [GenerateMap&lt;Order, OrderDto&gt;]
    /// [GenerateMap&lt;Customer, CustomerDto&gt;]
    /// public partial class Mappers { }
    /// 
    /// // usage (overload resolved by the source type):
    /// OrderDto dto = new Mappers().Map(order);
    /// </code>
    ///     <para>
    ///         Overloads are told apart by source type, so two pairs with the same source and different targets on
    ///         one class are the build error <c>DWARF060</c>; declare those as named <c>partial</c> methods instead.
    ///         A method cannot be seen further than its types: with an <c>internal</c> type on a <c>public</c> mapper it is
    ///         <c>internal</c>, and with a <c>private</c> or <c>protected</c> one that the mapper stands beside,
    ///         <c>private</c>.
    ///     </para>
    ///     <para>
    ///         <b>Mode 2 — co-located on a plain class (no <c>[DwarfMapper]</c>, no <c>partial</c>).</b> Placed on a
    ///         host that is not a <c>[DwarfMapper]</c> mapper, the mapping is emitted into a SEPARATE generated
    ///         <c>&lt;Host&gt;Mapper</c> type (the host stays a plain class) and is consumed via the generated
    ///         convenience extension (<c>src.ToTarget()</c>) or <c>AddDwarfMappers()</c> DI. This lets a mapping
    ///         live next to the type it targets and disappear when that type is deleted. A name clash with an
    ///         existing <c>&lt;Host&gt;Mapper</c> type, or with that of another host of the same name in the namespace, is
    ///         reported as <c>DWARF057</c>. The host's own methods (converters,
    ///         guards, factories, hooks) are called from that type, so they have to be <c>static</c> and at least
    ///         <c>internal</c>; one a map needs and cannot call is <c>DWARF122</c>.
    ///     </para>
    ///     <code>
    /// // PersonDto.cs — the mapping lives ON the DTO, no [DwarfMapper], no partial:
    /// [GenerateMap&lt;Person, PersonDto&gt;]
    /// public sealed class PersonDto { /* ... */ }
    /// 
    /// // usage via the generated extension:
    /// PersonDto dto = person.ToPersonDto();
    /// </code>
    /// </summary>
    /// <typeparam name="TSource">The source type to map from.</typeparam>
    /// <typeparam name="TTarget">The destination type to map to.</typeparam>
    [DwarfSurface(SurfaceCategory.ConsumerDirective)]
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
    public sealed class GenerateMapAttribute<TSource, TTarget> : Attribute
    {
    }
}
