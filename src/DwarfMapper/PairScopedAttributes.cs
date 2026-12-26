// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Diagnostics.CodeAnalysis;

namespace DwarfMapper
{
    /// <summary>
    ///     Configures a member mapping for a specific <c>(TSource → TTarget)</c> pair <b>from the class</b>, with no
    ///     <c>partial</c> method to attach to. This is the pair-scoped counterpart of the method-level
    ///     <see cref="MapPropertyAttribute" />: apply it next to a <c>[GenerateMap&lt;TSource, TTarget&gt;]</c> so a
    ///     fully-configured mapper can be declared with no methods at all.
    ///     <code>
    /// [DwarfMapper]
    /// [GenerateMap&lt;Place, PlaceDto&gt;]
    /// [MapProperty&lt;Person, PersonDto&gt;(nameof(Person.Name), nameof(PersonDto.FullName))]
    /// public partial class Mappers { }   // no methods; Person -> PersonDto is even mapped as a nested list element
    /// </code>
    ///     <para>
    ///         The linkage applies <b>wherever</b> the <c>(TSource → TTarget)</c> pair is mapped — a top-level
    ///         <c>[GenerateMap]</c> pair, an auto-synthesized nested/collection-element pair, an update-into of the pair,
    ///         <b>or</b> a query over it — unless a declared <c>partial</c> method for that pair overrides it. A pair-scoped
    ///         attribute that matches no mapped pair is <c>DWARF056</c>.
    ///     </para>
    /// </summary>
    /// <typeparam name="TSource">The source type of the pair this linkage configures.</typeparam>
    /// <typeparam name="TTarget">The destination type of the pair this linkage configures.</typeparam>
    [DwarfSurface(SurfaceCategory.ConsumerDirective)]
    [ExcludeFromCodeCoverage(Justification = "compile-time-only attribute, consumed by the generator (round-22 P4's one " + "sanctioned category): read from the semantic model at build time; no runtime code path constructs or " + "executes it. Issues/round22/RESEARCH-97-PERCENT-GATES.md §2.2.")]
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
    public sealed class MapPropertyAttribute<TSource, TTarget> : Attribute
    {
        /// <summary>Creates a pair-scoped explicit member mapping.</summary>
        /// <param name="source">Name of the source member to read from (a dotted path is allowed).</param>
        /// <param name="target">Name of the destination member to assign.</param>
        public MapPropertyAttribute(string source, string target)
        {
            Source = source;
            Target = target;
        }

        /// <summary>Name of the source member to read from.</summary>
        public string Source { get; }

        /// <summary>Name of the destination member to assign.</summary>
        public string Target { get; }

        /// <summary>
        ///     Optional name of a conversion method on the mapper that transforms the source value into the
        ///     destination type (takes the source member type, returns the destination member type). It is then for
        ///     the members that name it: no other member is converted by it.
        /// </summary>
        public string? Use { get; set; }

        /// <summary>
        ///     Optional constant coalesced onto a nullable source — emitted as <c>source ?? value</c>. The value must
        ///     be assignable to the destination type, else <c>DWARF049</c> (same validation as the method-level twin).
        /// </summary>
        public object? NullSubstitute { get; set; }

        /// <summary>
        ///     Optional <c>bool</c>-returning predicate method (takes the source) that guards the assignment. An
        ///     invalid predicate is <c>DWARF050</c> (same validation as the method-level twin).
        /// </summary>
        public string? When { get; set; }

        /// <summary>
        ///     States that the destination member may receive a <c>null</c> from a nullable source although its type
        ///     forbids one: the assignment is unchanged and <c>DWARF070</c> is not reported for it (same meaning as
        ///     the method-level twin). Stated on a member that no null can reach, it is <c>DWARF116</c>.
        /// </summary>
        public bool AllowNull { get; set; }

        /// <summary>
        ///     States that the destination member keeping its default when the <see cref="When" /> predicate is false
        ///     is intended, so <c>DWARF066</c> is not reported for it (same meaning as the method-level twin). Without
        ///     <see cref="When" />, or where <c>DWARF066</c> would not report, it is <c>DWARF116</c>.
        /// </summary>
        public bool KeepDefault { get; set; }
    }

    /// <summary>
    ///     Ignores a destination member of <typeparamref name="TTarget" /> <b>from the class</b>, for any pair that maps
    ///     to <typeparamref name="TTarget" /> — the pair-scoped counterpart of the method-level
    ///     <see cref="MapIgnoreAttribute" />. Use it to suppress the completeness error (<c>DWARF001</c>) for a member
    ///     of a <c>[GenerateMap]</c> or nested pair without writing a <c>partial</c> method. A node of a
    ///     <c>[FlattenGraph]</c> follows it too. A pair-scoped attribute that matches no mapped pair is <c>DWARF056</c>.
    ///     It is for every source, also where an update-into or a query could take the member from its own. For the maps of
    ///     one source alone, put <c>[MapIgnore]</c> on the <c>partial</c> method that maps it.
    /// </summary>
    /// <typeparam name="TTarget">The destination type whose member is ignored.</typeparam>
    [DwarfSurface(SurfaceCategory.ConsumerDirective)]
    [ExcludeFromCodeCoverage(Justification = "compile-time-only attribute, consumed by the generator (round-22 P4's one " + "sanctioned category): read from the semantic model at build time; no runtime code path constructs or " + "executes it. Issues/round22/RESEARCH-97-PERCENT-GATES.md §2.2.")]
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
    public sealed class MapIgnoreAttribute<TTarget> : Attribute
    {
        /// <summary>Ignores the destination member named <paramref name="target" /> on <typeparamref name="TTarget" />.</summary>
        public MapIgnoreAttribute(string target)
        {
            Target = target;
        }

        /// <summary>Name of the destination member to leave unmapped.</summary>
        public string Target { get; }
    }

    /// <summary>
    ///     Overrides how the <c>(TSource → TTarget)</c> destination is <b>constructed</b> <b>from the class</b>:
    ///     instead of letting the generator pick a constructor, it calls the named <b>factory function</b> on the
    ///     mapper, then populates the remaining writable members from the source — the compile-time equivalent of
    ///     AutoMapper's <c>ConstructUsing</c>. Apply it next to a <c>[GenerateMap&lt;TSource, TTarget&gt;]</c>.
    ///     <code>
    /// [GenerateMap&lt;CommandDto, AliasCommand&gt;]
    /// [MapConstructor&lt;CommandDto, AliasCommand&gt;(nameof(MakeAlias))]
    /// public partial class Mapper
    /// {
    ///     private static AliasCommand MakeAlias(CommandDto s) => new(s.CommandFormat, s.Alias!);
    /// }
    /// </code>
    ///     <para>
    ///         The factory is any method on the mapper taking a value assignable from <typeparamref name="TSource" /> and
    ///         returning a value assignable to <typeparamref name="TTarget" />; it may invoke any constructor or logic. After
    ///         it runs, the generator assigns every <b>settable</b> (non-<c>init</c>, non-read-only) destination member from
    ///         the source, exactly as a normal map would; <c>init</c>-only, <c>required</c> and get-only members are the
    ///         factory's responsibility and are not reassigned. An invalid factory name/signature is <c>DWARF059</c>; an
    ///         attribute that matches no mapped pair is <c>DWARF056</c>. A query can call no factory, so one over the pair, or
    ///         over objects that hold it, is refused (<c>DWARF028</c>).
    ///     </para>
    /// </summary>
    /// <typeparam name="TSource">The source type of the pair whose construction this overrides.</typeparam>
    /// <typeparam name="TTarget">The destination type the factory produces.</typeparam>
    [DwarfSurface(SurfaceCategory.ConsumerDirective)]
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
    public sealed class MapConstructorAttribute<TSource, TTarget> : Attribute
    {
        /// <summary>Names the factory method on the mapper that constructs the destination from the source.</summary>
        public MapConstructorAttribute(string method)
        {
            Method = method;
        }

        /// <summary>Name of the factory method: takes <typeparamref name="TSource" />, returns <typeparamref name="TTarget" />.</summary>
        public string Method { get; }
    }

    /// <summary>
    ///     Assigns a <b>constant</b> or <b>computed</b> value to a source-less member of <typeparamref name="TTarget" />
    ///     <b>from the class</b> — the pair-scoped counterpart of the method-level <see cref="MapValueAttribute" />. It
    ///     counts the member as mapped (suppressing <c>DWARF001</c>), so a <c>[GenerateMap]</c> pair whose target has a
    ///     member with no source can be completed with no <c>partial</c> method. A pair-scoped attribute that matches no
    ///     mapped pair is <c>DWARF056</c>.
    ///     It is for every source. For the maps of one source alone, put <c>[MapValue]</c> on the <c>partial</c> method that maps it.
    ///     <para>
    ///         The same value/<see cref="Use" /> validation as the method-level twin applies: a constant that is not
    ///         attribute-legal/assignable to the destination is <c>DWARF040</c>, a <see cref="Use" /> method that is not
    ///         parameterless or whose return type is not assignable is <c>DWARF041</c>, and an unknown target or a missing
    ///         value/<see cref="Use" /> is <c>DWARF042</c>.
    ///     </para>
    /// </summary>
    /// <typeparam name="TTarget">The destination type whose member is assigned.</typeparam>
    [DwarfSurface(SurfaceCategory.ConsumerDirective)]
    [ExcludeFromCodeCoverage(Justification = "compile-time-only attribute, consumed by the generator (round-22 P4's one " + "sanctioned category): read from the semantic model at build time; no runtime code path constructs or " + "executes it. Issues/round22/RESEARCH-97-PERCENT-GATES.md §2.2.")]
// B25 (round 22 W2): the same correction the arity-0 twin got, applied to the generic form it was left off.
// Without a declared argument list the catalogue samples "Id" for the target and "probe" for the object-typed
// value — a string constant assigned to an int member — so every one of these cells measured the generator's
// reaction to a TYPE ERROR (DWARF040) rather than to a constant assignment. `Name` is the flat pair's string
// member, so the constant is assignable and the cell asks about the directive.
    [DwarfSurfaceProbe(1, Arguments = "{Name}")]
    [DwarfSurfaceProbe(2, Arguments = "{Name}, \"probe\"")]
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
    public sealed class MapValueAttribute<TTarget> : Attribute
    {
        /// <summary>Assigns a constant <paramref name="value" /> to <paramref name="target" /> on <typeparamref name="TTarget" />.</summary>
        public MapValueAttribute(string target, object? value)
        {
            Target = target;
            Value = value;
        }

        /// <summary>Declares a <paramref name="target" /> whose value comes from the <see cref="Use" /> method.</summary>
        public MapValueAttribute(string target)
        {
            Target = target;
        }

        /// <summary>Name of the destination member to assign.</summary>
        public string Target { get; }

        /// <summary>The constant value (when the two-argument constructor is used).</summary>
        public object? Value { get; }

        /// <summary>Name of a parameterless method on the mapper that produces the value.</summary>
        public string? Use { get; set; }
    }
}
