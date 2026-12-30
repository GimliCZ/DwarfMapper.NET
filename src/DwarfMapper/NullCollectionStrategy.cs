// SPDX-License-Identifier: GPL-2.0-only

using System;

namespace DwarfMapper
{
    /// <summary>
    ///     Controls how a null source collection/dictionary is mapped, and an <c>ImmutableArray&lt;T&gt;</c> nobody has set
    ///     (<c>default</c>), which counts as null.
    /// </summary>
    public enum NullCollectionStrategy
    {
        /// <summary>
        ///     A null source collection produces an empty target collection (the default).
        ///     The mapper never throws a <see cref="NullReferenceException" /> for
        ///     a null collection source. A target written <c>ImmutableArray&lt;T&gt;?</c> keeps the null all the same.
        /// </summary>
        AsEmpty = 0,

        /// <summary>
        ///     A null source collection propagates as null on the target (the target
        ///     member must then be nullable — a nullable reference or a nullable value-type collection like
        ///     <c>ImmutableArray&lt;T&gt;?</c>; a non-nullable target silently degrades to AsEmpty).  Re-enumeration of a lazy
        ///     <c>IEnumerable&lt;T&gt;</c> target re-maps the source on each call.
        /// </summary>
        AsNull = 1
    }
}
