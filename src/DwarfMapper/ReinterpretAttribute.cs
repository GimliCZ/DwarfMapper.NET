// SPDX-License-Identifier: GPL-2.0-only

using System;

namespace DwarfMapper
{
    /// <summary>
    ///     Forces a reinterpret blit (vectorized memmove) for an unmanaged array→array member, even when the
    ///     automatic layout proof is too conservative to confirm it. Apply to a mapping method.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <strong>What the forced path verifies (and what it does not).</strong>
    ///     </para>
    ///     <para>
    ///         When the code is generated, both element types have to be <c>unmanaged</c> (no managed references) and
    ///         have to occupy the same bytes: the automatic path's layout proof with the field names left out of it. A
    ///         pair it does not hold for is <c>DWARF022</c>, so the copy itself carries no check.
    ///     </para>
    ///     <para>
    ///         Which field means what is <strong>caller-asserted</strong>. Use this attribute only when you know that
    ///         the two types agree position by position, although the names of their fields do not. If you are wrong
    ///         no memory is corrupted, but the copied values land in the wrong fields.
    ///     </para>
    ///     <para>
    ///         The directive holds wherever the member's value comes from, and whoever sets the member, a constructor
    ///         included. Where it cannot be followed it is <c>DWARF022</c> too, and never ignored.
    ///     </para>
    /// </remarks>
    [DwarfSurface(SurfaceCategory.ConsumerDirective, ProbeKey = "reinterpretable-array-member",
        Security = SecuritySurface.MemorySafety)]
// A forced blit is an unmanaged ARRAY→ARRAY directive. The narrowing-conversion fixture has no array at all,
// and the sampled "Id" named an int, so the case measured the generator's reaction to a directive that could
// never apply. `Data` is int[] → uint[]: same width, both unmanaged, different types — exactly the shape the
// automatic layout proof declines and this attribute exists to force.
    [DwarfSurfaceProbe(1, Arguments = "{Data}")]
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
    public sealed class ReinterpretAttribute : Attribute
    {
        /// <summary>Creates a forced-blit directive for the named destination member.</summary>
        /// <param name="member">The array member to blit.</param>
        public ReinterpretAttribute(string member)
        {
            Member = member;
        }

        /// <summary>Name of the destination array member to blit.</summary>
        public string Member { get; }
    }
}
