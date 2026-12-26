// SPDX-License-Identifier: GPL-2.0-only

using System;

namespace DwarfMapper
{
    /// <summary>
    ///     Marks a method to run before mapping. Signature: <c>void Hook(TSource source)</c>.
    ///     Applies to every mapping method whose source type is assignable to the parameter, the maps of nested members and
    ///     collection elements included, and runs once for each object mapped. An object that a map declared for its base type
    ///     takes is mapped as that type: a hook for its own type does not run there (<c>DWARF123</c>). A query can run none, so
    ///     one over the types, or over objects that hold them, is refused (<c>DWARF028</c>).
    /// </summary>
    [DwarfSurface(SurfaceCategory.ConsumerDirective)]
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
    public sealed class BeforeMapAttribute : Attribute
    {
    }
}
