// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using DwarfMapper.Generator.Core;
using DwarfMapper.Generator.Diagnostics;
using DwarfMapper.Generator.Model;
using Microsoft.CodeAnalysis;

namespace DwarfMapper.Generator.Pipeline
{
    internal enum EnumStrategy
    {
        ByName = 0,
        ByValue = 1
    }

    /// <summary>Mirrors <c>DwarfMapper.EnumStringSource</c>; the numeric values must stay in step.</summary>
    internal enum EnumStringSource
    {
        Attribute = 0,
        Identifier = 1
    }

    /// <summary>
    ///     Everything the enum converters need from the mapper's policy layer, carried as ONE value.
    /// </summary>
    /// <remarks>
    ///     Bundled rather than threaded as two parameters because the strategy travels through ten signatures and
    ///     roughly thirty call sites on its way from <c>[DwarfMapper]</c> to <see cref="EnumConverter.TryCreate" />.
    ///     Adding a parameter beside it means every one of those has to be edited correctly, and a site that was
    ///     missed would silently fall back to the default — the failure this option exists to prevent.
    /// </remarks>
    [StructLayout(LayoutKind.Auto)]
    internal readonly struct EnumPolicy
    {
        public EnumPolicy(EnumStrategy strategy, EnumStringSource stringSource)
        {
            Strategy = strategy;
            StringSource = stringSource;
        }

        public EnumStrategy Strategy { get; }

        public EnumStringSource StringSource { get; }

        /// <summary>By-name enum↔enum, attribute-driven enum↔string — the built-in defaults.</summary>
        public static EnumPolicy Default => new(EnumStrategy.ByName, EnumStringSource.Attribute);
    }

    internal static class EnumConverter
    {
        /// <summary>
        ///     If (src, tgt) is an enum-related pair, synthesize (or reuse) a conversion
        ///     method, register it in <paramref name="synthesized" />, and return its name.
        ///     Returns null if the pair is not enum-related.
        /// </summary>
        public static string? TryCreate(
            ITypeSymbol src,
            ITypeSymbol tgt,
            EnumPolicy policy,
            Dictionary<string, SynthesizedMethod> synthesized,
            LocationInfo? location,
            string targetName,
            List<DiagnosticInfo> diagnostics)
        {
            var strategy = policy.Strategy;
            var stringSource = policy.StringSource;
            var srcEnum = src.TypeKind == TypeKind.Enum;
            var tgtEnum = tgt.TypeKind == TypeKind.Enum;
            var srcNum = IsIntegral(src);
            var tgtNum = IsIntegral(tgt);
            var srcStr = src.SpecialType == SpecialType.System_String;
            var tgtStr = tgt.SpecialType == SpecialType.System_String;

            if (srcEnum && tgtEnum)
            {
                return strategy == EnumStrategy.ByValue
                    ? AddEnumByValue(synthesized, (INamedTypeSymbol)src, (INamedTypeSymbol)tgt)
                    : AddEnumByName(synthesized,
                        (INamedTypeSymbol)src,
                        (INamedTypeSymbol)tgt,
                        location,
                        diagnostics);
            }

            if (srcEnum && tgtStr)
            {
                // Under Identifier there is nothing to diverge from: the mapping IS the identifier, which is what
                // DWARF083 tells the reader to make sure of. Reporting it anyway would be reporting the fix.
                if (stringSource == EnumStringSource.Attribute)
                {
                    ReportAttributeDivergence((INamedTypeSymbol)src, location, diagnostics);
                }

                return AddEnumToString(synthesized, (INamedTypeSymbol)src, stringSource);
            }

            if (srcStr && tgtEnum)
            {
                if (stringSource == EnumStringSource.Attribute)
                {
                    ReportAttributeDivergence((INamedTypeSymbol)tgt, location, diagnostics);
                }

                return AddStringToEnum(synthesized, (INamedTypeSymbol)tgt, stringSource);
            }

            if (srcEnum && tgtNum)
            {
                return AddEnumToNum(synthesized, (INamedTypeSymbol)src, tgt);
            }

            if (srcNum && tgtEnum)
            {
                return AddNumToEnum(synthesized, src, (INamedTypeSymbol)tgt);
            }

            return null;
        }

        private static string AddEnumByValue(
            Dictionary<string, SynthesizedMethod> synth,
            INamedTypeSymbol src,
            INamedTypeSymbol tgt)
        {
            var name = MethodName("EnumVal", src, tgt);
            if (!synth.ContainsKey(name))
            {
                // Cast source enum to its underlying type, then use CreateChecked into the
                // target enum's underlying type, then cast to the target enum.
                // Throws OverflowException when the source value does not fit the target underlying.
                var srcUnderlying = Fq(src.EnumUnderlyingType!);
                var tgtUnderlying = Fq(tgt.EnumUnderlyingType!);
                var w = new CodeWriter(1);
                w.Line("private static " + Fq(tgt) + " " + name + "(" + Fq(src) + " v) => (" + Fq(tgt) + ")" + tgtUnderlying + ".CreateChecked((" + srcUnderlying + ")v);");
                synth[name] = new SynthesizedMethod(name, w.ToString());
            }

            return name;
        }

        /// <summary>
        ///     enum → numeric: cast enum to its underlying type, then CreateChecked into target.
        ///     Throws OverflowException when the enum value does not fit the numeric target.
        /// </summary>
        private static string AddEnumToNum(
            Dictionary<string, SynthesizedMethod> synth,
            INamedTypeSymbol srcEnum,
            ITypeSymbol tgtNum)
        {
            var name = MethodName("EnumNum", srcEnum, tgtNum);
            if (!synth.ContainsKey(name))
            {
                var srcUnderlying = Fq(srcEnum.EnumUnderlyingType!);
                // e.g.: global::System.Int32.CreateChecked((global::System.Int64)v)
                var w = new CodeWriter(1);
                w.Line("private static " + Fq(tgtNum) + " " + name + "(" + Fq(srcEnum) + " v) => " + Fq(tgtNum) + ".CreateChecked((" + srcUnderlying + ")v);");
                synth[name] = new SynthesizedMethod(name, w.ToString());
            }

            return name;
        }

        /// <summary>
        ///     numeric → enum: CreateChecked into the enum's underlying type, then cast to enum.
        ///     Throws OverflowException when the numeric value does not fit the enum's underlying.
        /// </summary>
        private static string AddNumToEnum(
            Dictionary<string, SynthesizedMethod> synth,
            ITypeSymbol srcNum,
            INamedTypeSymbol tgtEnum)
        {
            var name = MethodName("NumEnum", srcNum, tgtEnum);
            if (!synth.ContainsKey(name))
            {
                var tgtUnderlying = Fq(tgtEnum.EnumUnderlyingType!);
                // e.g.: (global::Demo.Color)global::System.Int32.CreateChecked(v)
                var w = new CodeWriter(1);
                w.Line("private static " + Fq(tgtEnum) + " " + name + "(" + Fq(srcNum) + " v) => (" + Fq(tgtEnum) + ")" + tgtUnderlying + ".CreateChecked(v);");
                synth[name] = new SynthesizedMethod(name, w.ToString());
            }

            return name;
        }

        private static string AddEnumByName(
            Dictionary<string, SynthesizedMethod> synth,
            INamedTypeSymbol src,
            INamedTypeSymbol tgt,
            LocationInfo? location,
            List<DiagnosticInfo> diagnostics)
        {
            var name = MethodName("EnumName", src, tgt);

            // Completeness diagnostics are emitted on EVERY call (at the call's location),
            // so that two mapping methods using the same incomplete enum pair each report DWARF015.
            var targetNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var m in EnumMembers(tgt)) targetNames.Add(m.Name);
            foreach (var m in DistinctValuedMembers(src))
            {
                if (!targetNames.Contains(m.Name))
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.IncompleteEnumMapping, location, m.Name));
                }
            }

            // The synthesized switch method body is still registered only once (dedup by name).
            if (!synth.ContainsKey(name))
            {
                synth[name] = new SynthesizedMethod(name,
                    IsFlagsEnum(src) && IsFlagsEnum(tgt)
                        ? EmitFlagsByName(name, src, tgt, targetNames)
                        : EmitSwitchByName(name, src, tgt, targetNames));
            }

            return name;
        }

        private static string EmitSwitchByName(
            string name,
            INamedTypeSymbol src,
            INamedTypeSymbol tgt,
            HashSet<string> targetNames)
        {
            var w = new CodeWriter(1);
            ObsoleteGuard(w, NamesObsoleteMember(src) || NamesObsoleteMember(tgt), () =>
            {
                w.Line("private static " + Fq(tgt) + " " + name + "(" + Fq(src) + " v) => v switch");
                w.Line("{");
                using (w.Indent())
                {
                    foreach (var m in DistinctValuedMembers(src))
                    {
                        if (targetNames.Contains(m.Name))
                        {
                            w.Line(Fq(src) + "." + Identifiers.Escape(m.Name) + " => " + Fq(tgt) + "." + Identifiers.Escape(m.Name) + ",");
                        }
                    }

                    w.Line("_ => throw new global::System.ArgumentOutOfRangeException(nameof(v), v, \"Unmapped enum value\"),");
                }

                w.Line("};");
            });
            return w.ToString();
        }

        /// <summary>
        ///     By-name mapping for a <c>[Flags]</c> enum pair, done BITWISE.
        ///     <para>
        ///         A one-arm-per-declared-member switch is simply wrong for a flags enum: the whole point of
        ///         <c>[Flags]</c> is that <c>Read | Write</c> (value 3) is a legal value, and it matches no declared
        ///         member, so it fell to <c>_ =&gt; throw</c>. Every combined value — the ordinary case for a flags enum
        ///         — threw <c>ArgumentOutOfRangeException</c> at run time, on valid input, with nothing said at build
        ///         time. And <c>ByName</c> is the DEFAULT strategy, so this was the default behaviour.
        ///     </para>
        ///     <para>
        ///         Instead: translate each set flag individually and re-combine. Bits that correspond to no declared
        ///         source flag are left over and still throw — an undeclared bit is genuinely unmappable, and staying
        ///         loud there is the point. (A source flag with no same-named target member is caught earlier, at
        ///         compile time, by DWARF015.)
        ///     </para>
        /// </summary>
        private static string EmitFlagsByName(
            string name,
            INamedTypeSymbol src,
            INamedTypeSymbol tgt,
            HashSet<string> targetNames)
        {
            var underlying = Fq(src.EnumUnderlyingType!);

            var w = new CodeWriter(1);
            ObsoleteGuard(w, NamesObsoleteMember(src) || NamesObsoleteMember(tgt), () =>
            {
                using (w.Block("private static " + Fq(tgt) + " " + name + "(" + Fq(src) + " v)"))
                {
                    w.Line("var __r = default(" + Fq(tgt) + ");");
                    w.Line("var __rest = (" + underlying + ")v;");

                    foreach (var m in DistinctValuedMembers(src))
                    {
                        if (!targetNames.Contains(m.Name))
                        {
                            continue;
                        }

                        // The zero member (None = 0) carries no bit: `(v & None) == None` is true for every value, so
                        // testing it would be meaningless. It needs no arm — default(TTarget) already IS zero.
                        if (IsZero(m.ConstantValue))
                        {
                            continue;
                        }

                        var srcMember = Fq(src) + "." + Identifiers.Escape(m.Name);
                        using (w.Block("if ((v & " + srcMember + ") == " + srcMember + ")"))
                        {
                            w.Line("__r |= " + Fq(tgt) + "." + Identifiers.Escape(m.Name) + ";");
                            w.Line("__rest &= unchecked((" + underlying + ")~(" + underlying + ")" + srcMember + ");");
                        }
                    }

                    w.Line("if (__rest != 0) throw new global::System.ArgumentOutOfRangeException(" + "nameof(v), v, \"Unmapped enum flag\");");
                    w.Line("return __r;");
                }
            });

            return w.ToString();
        }

        /// <summary>True when the enum carries <c>[Flags]</c>, so combined values are legal by design.</summary>
        private static bool IsFlagsEnum(INamedTypeSymbol enumType)
        {
            foreach (var attribute in enumType.GetAttributes())
                if (KnownNames.IsAttributeNamed(attribute.AttributeClass, "FlagsAttribute", "System"))
                {
                    return true;
                }

            return false;
        }

        /// <summary>
        ///     Whether an enum member's constant value is zero, without enumerating the eight underlying types by
        ///     hand.
        ///     <para>
        ///         The obvious tool is generic math (<c>INumberBase&lt;T&gt;.IsZero</c>), but it is unavailable HERE: the
        ///         generator targets netstandard2.0 because that is what the Roslyn host loads, and generic math is
        ///         .NET 7+. It is available in the code we EMIT (which targets net10 — that is why the numeric
        ///         converters can emit <c>CreateChecked</c>), just not in the process doing the emitting.
        ///     </para>
        ///     <para>
        ///         <c>decimal</c> is the netstandard2.0 stand-in: every enum underlying type is integral, and decimal
        ///         represents all of <c>sbyte</c>…<c>ulong</c> exactly, so a single conversion decides it for all of
        ///         them with no per-type list to drift out of date.
        ///     </para>
        /// </summary>
        /// <remarks>
        ///     Internal so a unit test can pass a value that is not <see cref="IConvertible" />: an enum constant is always
        ///     a boxed integral, so that answer was never reached through the converter.
        /// </remarks>
        internal static bool IsZero(object? constantValue)
        {
            return constantValue is IConvertible c && c.ToDecimal(CultureInfo.InvariantCulture) == 0m;
        }

        private static IEnumerable<IFieldSymbol> EnumMembers(INamedTypeSymbol enumType)
        {
            foreach (var m in enumType.GetMembers())
                if (m is IFieldSymbol { IsConst: true, HasConstantValue: true } f)
                {
                    if (IsObsolete(f, out var isError) && isError)
                    {
                        continue; // [Obsolete(…, error: true)] is CS0619, which no pragma lifts; nobody can name it
                    }

                    yield return f;
                }
        }

        /// <summary>
        ///     The enum's nameable constant members, first of each value: an alias of a value already yielded is skipped,
        ///     so a switch never carries two arms for one constant.
        /// </summary>
        /// <remarks>
        ///     The one statement of the alias rule four emitters each spelled inline. A constant with no value is skipped
        ///     too: an enum member always has one, so that answer is reached only through this method's own test, with a
        ///     class constant set to null.
        /// </remarks>
        internal static IEnumerable<IFieldSymbol> DistinctValuedMembers(INamedTypeSymbol enumType)
        {
            var seen = new HashSet<object>();
            foreach (var m in EnumMembers(enumType))
                if (m.ConstantValue is not null && seen.Add(m.ConstantValue))
                {
                    yield return m;
                }
        }

        /// <summary>
        ///     Whether an enum member carries <c>[Obsolete]</c>, and whether it is the error form.
        ///     <para>
        ///         An exhaustive enum map has to name every member, deprecated ones included: a domain enum keeps
        ///         them for backward compatibility, and dropping the arm would turn a legal (deprecated) input into
        ///         a runtime <c>ArgumentOutOfRangeException</c>. Naming one is CS0618 (CS0612 for the message-less
        ///         form) — a warning raised INSIDE the generated file, which the consumer can neither
        ///         <c>#pragma</c> nor <c>.editorconfig</c> away — so each switch that names such a member is
        ///         wrapped in a scoped <c>#pragma warning disable CS0612, CS0618</c>
        ///         (<see cref="ObsoleteGuard" />), and only then. The error form is CS0619, an error no pragma
        ///         lifts, and the member is unreferenceable by anyone: <see cref="EnumMembers" /> skips it.
        ///     </para>
        /// </summary>
        private static bool IsObsolete(IFieldSymbol member, out bool isError)
        {
            isError = false;
            foreach (var attribute in member.GetAttributes())
            {
                if (!KnownNames.IsAttributeClass(attribute.AttributeClass, "System.ObsoleteAttribute"))
                {
                    continue;
                }

                // ObsoleteAttribute(string message, bool error): the second constructor argument is the error flag.
                // Compared with Equals rather than tested with `is true`: that argument is always a bool when it arrives.
                // A mistyped one fails constructor binding and records no arguments at all, and a consumer-declared
                // look-alike taking another type crashes the compiler's own obsolete decoding first (both measured).
                isError = attribute.ConstructorArguments.Length >= 2 && Equals(attribute.ConstructorArguments[1].Value, true);
                return true;
            }

            return false;
        }

        /// <summary>True when any member the map will name carries a warning-level <c>[Obsolete]</c>.</summary>
        private static bool NamesObsoleteMember(INamedTypeSymbol enumType)
        {
            foreach (var m in EnumMembers(enumType))
                if (IsObsolete(m, out _))
                {
                    return true;
                }

            return false;
        }

        /// <summary>
        ///     Writes <paramref name="body" /> between a scoped CS0612/CS0618 disable/restore when
        ///     <paramref name="wrap" /> is set; otherwise the body alone. Both ids, because the compiler raises
        ///     CS0612 for the bare <c>[Obsolete]</c> and CS0618 for <c>[Obsolete("message")]</c> — a guard naming
        ///     only the second let the bare form through. The pragma is deliberately not in the file header: it
        ///     belongs around the one switch that has to name a deprecated member, so an obsolete-use warning
        ///     anywhere else in the generated file stays visible.
        /// </summary>
        private static void ObsoleteGuard(CodeWriter w, bool wrap, Action body)
        {
            if (wrap)
            {
                w.Line("#pragma warning disable CS0612, CS0618 // [Obsolete] members are still legal values of this enum; an exhaustive map must name them");
            }

            body();
            if (wrap)
            {
                w.Line("#pragma warning restore CS0612, CS0618");
            }
        }

        private static bool IsIntegral(ITypeSymbol t)
        {
            return TypeInterfaces.IsIntegral(t);
        }

        private static string Fq(ITypeSymbol t)
        {
            return t.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        }

        private static string MethodName(string prefix, ITypeSymbol a, ITypeSymbol b)
        {
            return GeneratedNames.Base +
                   prefix +
                   "_" +
                   Sanitize(a) +
                   "__" +
                   Sanitize(b) +
                   "_" +
                   StableHash.Fnv1a(prefix + "|" + Fq(a) + "|" + Fq(b));
        }

        private static string Sanitize(ITypeSymbol t)
        {
            var s = Fq(t);
            var sb = new StringBuilder(s.Length);
            foreach (var ch in s) sb.Append(char.IsLetterOrDigit(ch) ? ch : '_');
            return sb.ToString();
        }

        /// <summary>
        ///     The STRING form of an enum member for enum↔string mapping: <c>[EnumMember(Value = "…")]</c> wins,
        ///     then <c>[Description("…")]</c>, else the C# member name. Lets an enum expose a serialization/display
        ///     name that differs from its identifier (<c>InProgress → "in_progress"</c>) without a custom converter.
        ///     <para>
        ///         Applies to NON-flags enums only; a <c>[Flags]</c> enum keeps member-name semantics in both directions
        ///         (its string form is a comma-joined list that <c>Enum.ToString</c> builds from identifiers).
        ///     </para>
        /// </summary>
        private static string SerializedName(IFieldSymbol member, EnumStringSource source)
        {
            // EnumStringSource.Identifier says the annotations on this enum are for display and the persisted
            // form is the member name — the one-line parity switch for a codebase migrating off .ToString().
            if (source == EnumStringSource.Identifier)
            {
                return member.Name;
            }

            foreach (var attribute in member.GetAttributes())
            {
                var cls = attribute.AttributeClass;
                // Value is EnumMemberAttribute's only settable property, so it is looked up by name: a loop testing each
                // named argument's key has an answer no application gives, because the compiler drops an unknown one.
                if (cls is { Name: "EnumMemberAttribute" } && KnownNames.IsNamespace(cls.ContainingNamespace, "System.Runtime.Serialization") &&
                    MapperExtractor.TryGetNamedArgument(attribute.NamedArguments, "Value", out var value) && value.Value is string v)
                {
                    return v;
                }
            }

            foreach (var attribute in member.GetAttributes())
            {
                var cls = attribute.AttributeClass;
                if (cls is { Name: "DescriptionAttribute" } && KnownNames.IsNamespace(cls.ContainingNamespace, "System.ComponentModel") && attribute.ConstructorArguments.Length == 1 && attribute.ConstructorArguments[0].Value is string d)
                {
                    return d;
                }
            }

            return member.Name;
        }

        /// <summary>
        ///     Reports <c>DWARF083</c> when an enum's string form is NOT its identifier, because an
        ///     <c>[EnumMember]</c>/<c>[Description]</c> on one or more members redirects it.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         The precedence itself is good and deliberate: it lets <c>InProgress</c> serialize as
        ///         <c>"in_progress"</c> with no custom converter. The hazard is that <c>[Description]</c> is
        ///         overwhelmingly a <b>display</b> annotation — people put it on enums for combo-box labels — and
        ///         here it silently becomes the <b>persistence</b> format.
        ///     </para>
        ///     <para>
        ///         Round 18 came within one code review of shipping that: <c>DispatchChannel.NextDay</c> carried
        ///         <c>[Description("Next-Day")]</c>, and the migration would have started writing <c>"Next-Day"</c> into
        ///         a MongoDB collection full of <c>"NextDay"</c> — breaking reads of every existing document. The
        ///         previous mapper used <c>.ToString()</c>, i.e. always the identifier.
        ///     </para>
        ///     <para>
        ///         Reported ONCE PER ENUM, not per member: an enum annotated for display typically annotates most
        ///         of its members, and a wall of identical Infos is how a useful diagnostic gets ignored.
        ///     </para>
        /// </remarks>
        private static void ReportAttributeDivergence(
            INamedTypeSymbol enumType,
            LocationInfo? location,
            List<DiagnosticInfo> diagnostics)
        {
            // [Flags] keeps identifier semantics in both directions, so there is nothing to diverge.
            if (IsFlagsEnum(enumType))
            {
                return;
            }

            var divergent = new List<string>();

            foreach (var member in EnumMembers(enumType))
            {
                var serialized = SerializedName(member, EnumStringSource.Attribute);
                if (!string.Equals(serialized, member.Name, StringComparison.Ordinal))
                {
                    divergent.Add(member.Name + " -> \"" + serialized + "\"");
                }
            }

            if (divergent.Count == 0)
            {
                return;
            }

            var shown = divergent.Count <= 3
                ? string.Join(", ", divergent)
                : string.Join(", ", divergent.Take(3)) + $", … ({divergent.Count} in total)";

            diagnostics.Add(new DiagnosticInfo(
                DiagnosticDescriptors.EnumStringNameDiverges,
                location,
                enumType.Name + "' maps to strings that are not its member identifiers: " + shown + " ('"));
        }

        /// <summary>Escapes a serialized name for emission as a C# string literal.</summary>
        private static string Escape(string s)
        {
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private static string AddEnumToString(
            Dictionary<string, SynthesizedMethod> synth,
            INamedTypeSymbol src,
            EnumStringSource stringSource)
        {
            // The strategy is part of the identity, not just of the body. Two mappers in one compilation may
            // choose differently for the same enum; keyed by TYPE alone they would collide on a single helper and
            // whichever was synthesized first would silently win for both — the bug class fixed twice already
            // this round (Use= auto-adoption, [MapConstructor] as an element converter).
            var name = GeneratedNames.EnumToStr + Sanitize(src) + "_" + StableHash.Fnv1a("EnumStr|" + stringSource + "|" + Fq(src));
            if (!synth.ContainsKey(name))
            {
                // A [Flags] enum keeps Enum.ToString() (comma-joined identifiers) for combined values;
                // [EnumMember]/[Description] custom names apply to non-flags enums only.
                var flags = IsFlagsEnum(src);
                var w = new CodeWriter(1);
                ObsoleteGuard(w, NamesObsoleteMember(src), () =>
                {
                    w.Line("private static string " + name + "(" + Fq(src) + " v) => v switch");
                    w.Line("{");
                    using (w.Indent())
                    {
                        foreach (var m in DistinctValuedMembers(src))
                        {
                            var text = flags ? m.Name : SerializedName(m, stringSource);
                            w.Line(Fq(src) + "." + Identifiers.Escape(m.Name) + " => \"" + Escape(text) + "\",");
                        }

                        w.Line("_ => v.ToString(),");
                    }

                    w.Line("};");
                });
                synth[name] = new SynthesizedMethod(name, w.ToString());
            }

            return name;
        }

        private static string AddStringToEnum(
            Dictionary<string, SynthesizedMethod> synth,
            INamedTypeSymbol tgt,
            EnumStringSource stringSource)
        {
            // Same identity argument as AddEnumToString, and it matters more here: the parse switch matches on
            // the serialized text, so a helper synthesized under the wrong strategy does not merely write the
            // wrong string — it throws on every value it is asked to read.
            var name = GeneratedNames.StrToEnum + Sanitize(tgt) + "_" + StableHash.Fnv1a("StrEnum|" + stringSource + "|" + Fq(tgt));
            if (!synth.ContainsKey(name))
            {
                synth[name] = new SynthesizedMethod(name,
                    // The flags emitter takes no string source: a [Flags] enum keeps identifier semantics under
                    // both, because its string form is the comma-joined list Enum.ToString builds from names.
                    IsFlagsEnum(tgt)
                        ? EmitStringToFlags(name, tgt)
                        : EmitStringToEnum(name, tgt, stringSource));
            }

            return name;
        }

        private static string EmitStringToEnum(string name, INamedTypeSymbol tgt, EnumStringSource stringSource)
        {
            var w = new CodeWriter(1);
            ObsoleteGuard(w, NamesObsoleteMember(tgt), () =>
            {
                w.Line("private static " + Fq(tgt) + " " + name + "(string v) => v switch");
                w.Line("{");
                using (w.Indent())
                {
                    // Match on the serialized name ([EnumMember]/[Description] or the identifier). De-dup by that name so a
                    // duplicated [EnumMember(Value=…)] cannot emit two identical case labels (CS0152) — first member wins.
                    var seenNames = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var m in EnumMembers(tgt))
                    {
                        var text = SerializedName(m, stringSource);
                        if (!seenNames.Add(text))
                        {
                            continue;
                        }

                        w.Line("\"" + Escape(text) + "\" => " + Fq(tgt) + "." + Identifiers.Escape(m.Name) + ",");
                    }

                    w.Line("_ => throw new global::System.ArgumentOutOfRangeException(nameof(v), v, \"Unrecognized enum name\"),");
                }

                w.Line("};");
            });
            return w.ToString();
        }

        /// <summary>
        ///     string → <c>[Flags]</c> enum. The counterpart of the bitwise by-name mapping, and broken for the
        ///     same reason: a flags enum formats a combined value as <c>"Read, Write"</c> (that is what
        ///     <c>Enum.ToString()</c> produces, and what <see cref="AddEnumToString" /> therefore emits), but the
        ///     one-arm-per-name switch only recognised single names and threw on every combination — so a value
        ///     this very library had just written out could not be read back in. Split on the separator and OR the
        ///     parts. Unknown names still throw: reflection-free, allocation-light, and never silent.
        /// </summary>
        private static string EmitStringToFlags(string name, INamedTypeSymbol tgt)
        {
            // Allocation-free split. The previous form was `foreach (var __part in v.Split(','))` plus
            // `__part.Trim()`: one string[] and N substrings per call, plus another string per part that actually
            // needed trimming — on a mapper run over many records that is pure garbage, and the doc comment
            // claiming "allocation-light" was simply wrong. Slicing a ReadOnlySpan<char> allocates nothing.
            //
            // Every MemoryExtensions member is invoked STATICALLY: they are extension methods, and generated code
            // deliberately emits no `using` directives, so `v.AsSpan()` / `span.Trim()` would not compile (CS1061).
            // Span-vs-constant pattern matching is avoided for the same class of reason: it requires a recent
            // LangVersion in the CONSUMER's project, which this generator does not control.
            var w = new CodeWriter(1);
            ObsoleteGuard(w, NamesObsoleteMember(tgt), () =>
            {
                using (w.Block("private static " + Fq(tgt) + " " + name + "(string v)"))
                {
                    w.Line("var __r = default(" + Fq(tgt) + ");");
                    w.Line("var __s = global::System.MemoryExtensions.AsSpan(v);");
                    using (w.Block("while (true)"))
                    {
                        w.Line("var __i = global::System.MemoryExtensions.IndexOf(__s, ',');");
                        w.Line("var __part = global::System.MemoryExtensions.Trim(__i < 0 ? __s : __s.Slice(0, __i));");
                        using (w.Block("if (__part.Length > 0)"))
                        {
                            var first = true;
                            foreach (var m in EnumMembers(tgt))
                            {
                                w.Line((first ? "if" : "else if") + " (global::System.MemoryExtensions.Equals(__part, global::System.MemoryExtensions.AsSpan(\"" + m.Name + "\"), global::System.StringComparison.Ordinal)) __r |= " + Fq(tgt) + "." + Identifiers.Escape(m.Name) + ";");
                                first = false;
                            }

                            // Unknown names still throw — reflection-free and never silent.
                            w.Line((first ? "" : "else ") + "throw new global::System.ArgumentOutOfRangeException(nameof(v), v, \"Unrecognized enum name\");");
                        }

                        w.Line();
                        w.Line("if (__i < 0) break;");
                        w.Line("__s = __s.Slice(__i + 1);");
                    }

                    w.Line();
                    w.Line("return __r;");
                }
            });

            return w.ToString();
        }
    }
}
