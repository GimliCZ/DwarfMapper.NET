// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace DwarfMapper.Testing
{
    /// <summary>
    ///     Extended deterministic object factory (Plan 19 Part E self-materializer).
    ///     Constructs instances of ANY supported DwarfMapper type from a seed:
    ///     - every basic scalar type
    ///     - every supported collection / dictionary / immutable / interface target (populated up to a bounded
    ///     depth; empty at the depth cap to terminate recursion)
    ///     - nested objects and records (bounded depth)
    ///     - reference-graph fixtures: self-loop, 2-node cycle, diamond, owner graph A→B/B⇄C/C⇄D/B⇄D.
    ///     Deterministic and replayable: same seed always produces the same value.
    /// </summary>
    public static class ObjectFactoryV2
    {
        private const int DefaultMaxDepth = 6;

        /// <summary>
        ///     Probability that a nullable member comes back as <c>null</c>.
        ///     <para>
        ///         The factory used to unwrap <c>Nullable&lt;T&gt;</c> to <c>T</c> and always return a value, and never
        ///         returned a null reference either — so the fuzz suites drove the mapper exclusively with fully
        ///         populated graphs, and NONE of the null machinery (NullStrategy, NullSubstitute/DWARF049,
        ///         nullable→non-nullable/DWARF070, SkipNullSourceMembers, nullAsNull, null-propagation in synthesized
        ///         nested helpers) was ever exercised by a fuzzer. Null handling is exactly where subtle mapping bugs
        ///         live, so that was the single largest blind spot in the suite.
        ///     </para>
        /// </summary>
        public const double NullProbability = 0.15;

        /// <summary>
        ///     Probability that a numeric/char/string draw returns a boundary value (0, MinValue, MaxValue, -1, 1,
        ///     empty/whitespace) instead of a "comfortable" one. Every integral draw used to be
        ///     <c>rng.Next(1, MaxValue)</c> — never zero, never negative, never at a limit — so the narrowing and
        ///     sign-conversion machinery (CreateChecked/H4) was only ever probed by <c>long</c>'s 1-in-4 escape.
        /// </summary>
        public const double EdgeProbability = 0.25;

        /// <summary>Picks one of <paramref name="edges" /> with <see cref="EdgeProbability" />, else <paramref name="normal" />.</summary>
        private static object EdgeOr(Random rng, Func<object> normal, params object[] edges)
        {
            return rng.NextDouble() < EdgeProbability ? edges[rng.Next(edges.Length)] : normal();
        }

        /// <summary>
        ///     Element/member count for a generated collection. Empty (0) is drawn at any depth so the
        ///     empty-collection paths (nullCollections AsEmpty/AsNull, the unknown-count buffer) get exercised; the
        ///     LARGE draw is restricted to depth 0 because a large fan-out repeated at every nesting level would
        ///     explode combinatorially (16^6) and make the fuzz suite unusable.
        /// </summary>
        private static int NextCollectionSize(Random rng, int depth)
        {
            if (depth >= DefaultMaxDepth)
            {
                return 0;
            }

            var roll = rng.NextDouble();
            if (roll < 0.15)
            {
                return 0;
            }

            if (roll < 0.25 && depth == 0)
            {
                return rng.Next(8, 17);
            }

            return rng.Next(1, 4);
        }

        // ── Public entry points ──────────────────────────────────────────────────────

        /// <summary>Create a populated instance of <typeparamref name="T" /> for seed 0.</summary>
        public static T Create<T>()
        {
            return Create<T>(0);
        }

        /// <summary>Create a populated instance of <typeparamref name="T" /> for the given seed.</summary>
        public static T Create<T>(int seed)
        {
            return (T)Create(typeof(T), new Random(seed), 0)!;
        }

        /// <summary>
        ///     Create a populated instance of <paramref name="type" /> using <paramref name="rng" />.
        ///     Supports every scalar, T?, array, List, HashSet, IReadOnlyList, IReadOnlyCollection,
        ///     ICollection, IList, ISet, IReadOnlySet, IEnumerable, ImmutableArray, ImmutableList,
        ///     IImmutableList, ImmutableHashSet, IImmutableSet, Dictionary, IDictionary,
        ///     IReadOnlyDictionary, ImmutableDictionary, IImmutableDictionary,
        ///     and arbitrary class/struct/record types.
        /// </summary>
        public static object? Create(Type type, Random rng, int depth)
        {
            return Create(type, rng, depth, true);
        }

        /// <summary>
        ///     Create a populated instance of <paramref name="type" />, optionally allowing <c>null</c>.
        /// </summary>
        /// <param name="type">The type to materialise.</param>
        /// <param name="rng">Seeded random source; the same seed always produces the same value.</param>
        /// <param name="depth">Current nesting depth; recursion stops at the depth cap.</param>
        /// <param name="allowNull">
        ///     When false, never returns null. Used for positions where null is not a legal value regardless of the
        ///     mapping contract — dictionary KEYS (a null key throws) and graph-fixture roots.
        /// </param>
        /// <returns>A populated instance, or <c>null</c> when a nullable position was drawn as null.</returns>
        public static object? Create(Type type, Random rng, int depth, bool allowNull)
        {
            ArgumentNullException.ThrowIfNull(rng);

            ArgumentNullException.ThrowIfNull(type);

            // Nullable<T> → sometimes null, else unwrap and recurse. Nullable<T> may be null at ANY depth
            // (including a root `Create(typeof(int?), …)`), since that is the whole point of the type.
            var underlying = Nullable.GetUnderlyingType(type);
            if (underlying is not null)
            {
                return allowNull && rng.NextDouble() < NullProbability ? null : Create(underlying, rng, depth);
            }

            // Reference types: sometimes null, but only BELOW the root — callers materialise roots with `!` and a
            // null root would just be a broken fixture rather than an interesting input.
            if (!type.IsValueType && depth > 0 && allowNull && rng.NextDouble() < NullProbability)
            {
                return null;
            }

            // ── Scalars ──────────────────────────────────────────────────────────
            if (type == typeof(string))
            {
                return EdgeOr(rng,
                    () => "s" + rng.Next(0, 1_000_000).ToString(CultureInfo.InvariantCulture),
                    "",
                    " ",
                    "\t");
            }

            if (type == typeof(bool))
            {
                return rng.Next(0, 2) == 1;
            }

            if (type == typeof(byte))
            {
                return EdgeOr(rng, () => (byte)rng.Next(1, 256), (byte)0, byte.MinValue, byte.MaxValue, (byte)1);
            }

            if (type == typeof(sbyte))
            {
                return EdgeOr(rng,
                    () => (sbyte)rng.Next(1, 127),
                    (sbyte)0,
                    sbyte.MinValue,
                    sbyte.MaxValue,
                    (sbyte)-1,
                    (sbyte)1);
            }

            if (type == typeof(short))
            {
                return EdgeOr(rng,
                    () => (short)rng.Next(1, short.MaxValue),
                    (short)0,
                    short.MinValue,
                    short.MaxValue,
                    (short)-1,
                    (short)1);
            }

            if (type == typeof(ushort))
            {
                return EdgeOr(rng,
                    () => (ushort)rng.Next(1, ushort.MaxValue),
                    (ushort)0,
                    ushort.MinValue,
                    ushort.MaxValue,
                    (ushort)1);
            }

            if (type == typeof(int))
            {
                return EdgeOr(rng, () => rng.Next(1, int.MaxValue), 0, int.MinValue, int.MaxValue, -1, 1);
            }

            if (type == typeof(uint))
            {
                return EdgeOr(rng, () => (uint)rng.Next(1, int.MaxValue), 0u, uint.MinValue, uint.MaxValue, 1u);
            }

            // C9: occasionally emit out-of-int-range long values so the long→int CreateChecked
            // overflow path is exercised.
            if (type == typeof(long))
            {
                return EdgeOr(rng,
                    () => rng.Next(0, 4) == 0 ? rng.NextInt64(long.MinValue, long.MaxValue) : rng.Next(1, int.MaxValue),
                    0L,
                    long.MinValue,
                    long.MaxValue,
                    -1L,
                    1L);
            }

            if (type == typeof(ulong))
            {
                return EdgeOr(rng, () => (ulong)rng.Next(1, int.MaxValue), 0ul, ulong.MinValue, ulong.MaxValue, 1ul);
            }

            if (type == typeof(float))
            {
                return EdgeOr(rng, () => (float)(rng.NextDouble() * 1000), 0f, -1f, 1f, float.MinValue, float.MaxValue);
            }

            if (type == typeof(double))
            {
                return EdgeOr(rng, () => rng.NextDouble() * 1000, 0d, -1d, 1d, double.MinValue, double.MaxValue);
            }

            if (type == typeof(decimal))
            {
                return EdgeOr(rng,
                    () => (decimal)(rng.NextDouble() * 1000),
                    0m,
                    -1m,
                    1m,
                    decimal.MinValue,
                    decimal.MaxValue);
            }

            if (type == typeof(char))
            {
                return EdgeOr(rng, () => (char)rng.Next('A', 'Z' + 1), '\0', char.MinValue, char.MaxValue);
            }

            if (type == typeof(Guid))
            {
                var b = new byte[16];
                rng.NextBytes(b);
                return new Guid(b);
            }

            if (type == typeof(DateTime))
            {
                return new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(rng.Next(0, 5_000_000));
            }

            if (type == typeof(DateTimeOffset))
            {
                return new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(rng.Next(0, 5_000_000));
            }

            if (type == typeof(TimeSpan))
            {
                return TimeSpan.FromSeconds(rng.Next(1, 5_000_000));
            }

            // ── Enum ─────────────────────────────────────────────────────────────
            if (type.IsEnum)
            {
                var values = Enum.GetValues(type);
                if (values.Length == 0)
                {
                    return Activator.CreateInstance(type);
                }

                // MERGED FROM V1, 2026-08-26. A [Flags] enum's whole point is that COMBINED values
                // (Read | Write) are legal, and picking a single declared member can never produce one. So
                // the fuzzers only ever fed enums values that happened to have a NAME, and a by-name
                // converter that threw on every combination looked perfectly healthy.
                if (type.IsDefined(typeof(FlagsAttribute), false))
                {
                    var picks = rng.Next(1, Math.Min(values.Length, 4) + 1);

                    // Accumulate in the enum's own underlying type: an unsigned enum can hold values above
                    // long.MaxValue, which Convert.ToInt64 would throw on.
                    if (Enum.GetUnderlyingType(type) == typeof(ulong))
                    {
                        ulong acc = 0;
                        for (var i = 0; i < picks; i++)
                            acc |= Convert.ToUInt64(values.GetValue(rng.Next(values.Length)), CultureInfo.InvariantCulture);
                        return Enum.ToObject(type, acc);
                    }

                    long signed = 0;
                    for (var i = 0; i < picks; i++)
                        signed |= Convert.ToInt64(values.GetValue(rng.Next(values.Length)), CultureInfo.InvariantCulture);
                    return Enum.ToObject(type, signed);
                }

                return values.GetValue(rng.Next(values.Length));
            }

            // ── Array ─────────────────────────────────────────────────────────────
            if (type.IsArray)
            {
                var elemType = type.GetElementType()!;
                var n = NextCollectionSize(rng, depth);
                var array = Array.CreateInstance(elemType, n);
                for (var i = 0; i < n; i++)
                    array.SetValue(Create(elemType, rng, depth + 1), i);
                return array;
            }

            if (type.IsGenericType)
            {
                var gtd = type.GetGenericTypeDefinition();
                var args = type.GetGenericArguments();

                // ── List<T> ───────────────────────────────────────────────────────
                if (gtd == typeof(List<>))
                {
                    return MakeList(args[0], rng, depth);
                }

                // ── HashSet<T> ────────────────────────────────────────────────────
                if (gtd == typeof(HashSet<>))
                {
                    return MakeHashSet(args[0], rng, depth);
                }

                // ── IEnumerable<T>, ICollection<T>, IList<T>, IReadOnlyList<T>, IReadOnlyCollection<T>
                //    → materialise as List<T>
                if (gtd == typeof(IEnumerable<>) ||
                    gtd == typeof(ICollection<>) ||
                    gtd == typeof(IList<>) ||
                    gtd == typeof(IReadOnlyList<>) ||
                    gtd == typeof(IReadOnlyCollection<>))
                {
                    return MakeList(args[0], rng, depth);
                }

                // ── ISet<T>, IReadOnlySet<T> → HashSet<T>
                if (gtd == typeof(ISet<>) || gtd == typeof(IReadOnlySet<>))
                {
                    return MakeHashSet(args[0], rng, depth);
                }

                // ── Queue<T>, Stack<T> → built from a generated List<T> through their IEnumerable<T> constructor.
                // They used to fall through to the class path, where the parameterless constructor built them EMPTY
                // for every seed (53 construction calls in Generator.Tests, 2026-09-15 probe).
                if (gtd == typeof(Queue<>) || gtd == typeof(Stack<>))
                {
                    return Activator.CreateInstance(type, MakeList(args[0], rng, depth));
                }

                // ── ImmutableArray<T>: the list is generated with its real element type, then CONVERTED.
                // Owner ruling 2026-09-15 (T-Q1): build the collection, then convert it. The conversion used to be
                // a scan of the factory class's static methods for a CreateRange overload, so it depended on the
                // order reflection returned them in, and it returned an ImmutableArray<int> - the WRONG element
                // type, silently - when the scan came up empty.
                if (gtd == typeof(ImmutableArray<>))
                {
                    return ConvertWith(ToImmutableArrayDefinition, args, MakeList(args[0], rng, depth));
                }

                // ── ImmutableList<T>, IImmutableList<T>
                if (gtd == typeof(ImmutableList<>) ||
                    (type.IsInterface &&
                     args.Length == 1 &&
                     typeof(IImmutableList<>).MakeGenericType(args[0]).IsAssignableFrom(type)))
                {
                    return ConvertWith(ToImmutableListDefinition, args, MakeList(args[0], rng, depth));
                }

                // ── ImmutableHashSet<T>, IImmutableSet<T>
                if (gtd == typeof(ImmutableHashSet<>) ||
                    (type.IsInterface &&
                     args.Length == 1 &&
                     typeof(IImmutableSet<>).MakeGenericType(args[0]).IsAssignableFrom(type)))
                {
                    return ConvertWith(ToImmutableHashSetDefinition, args, MakeList(args[0], rng, depth));
                }

                // ── Dictionary<K,V>
                if (gtd == typeof(Dictionary<,>))
                {
                    return MakeDictionary(args[0], args[1], rng, depth);
                }

                // ── IDictionary<K,V>, IReadOnlyDictionary<K,V>
                if (gtd == typeof(IDictionary<,>) || gtd == typeof(IReadOnlyDictionary<,>))
                {
                    return MakeDictionary(args[0], args[1], rng, depth);
                }

                // ── ImmutableDictionary<K,V>, IImmutableDictionary<K,V>
                if (gtd == typeof(ImmutableDictionary<,>) ||
                    (type.IsInterface && args.Length == 2))
                {
                    // Check for IImmutableDictionary interface
                    var iimmutDictType = typeof(IImmutableDictionary<,>).MakeGenericType(args[0], args[1]);
                    if (iimmutDictType.IsAssignableFrom(type) || gtd == typeof(ImmutableDictionary<,>))
                    {
                        return ConvertWith(ToImmutableDictionaryDefinition,
                            args,
                            MakeDictionary(args[0], args[1], rng, depth));
                    }
                }
            }

            // ── Interface or abstract → substitute a concrete implementation ────
            //
            // MERGED FROM V1, 2026-08-26. This branch used to carry exactly this comment and then
            // `return null`, which is the bug V1 was fixed for: found migrating a ~300-map codebase off
            // AutoMapper, where a Dictionary<K, AbstractValue> came out with null VALUES, so every fixture
            // built from it exercised the null path rather than the dispatch path — the shape
            // [MapDerivedType] exists to map — and then looked like a real behavioural difference when
            // replayed against a mapper that correctly refuses nulls.
            if (type.IsInterface || type.IsAbstract)
            {
                var concrete = depth < DefaultMaxDepth ? PickConcrete(type, rng) : null;
                if (concrete is not null)
                {
                    return Create(concrete, rng, depth + 1, allowNull);
                }

                // No value-type arm: an interface or an abstract type is never a value type.
                return null;
            }

            if (depth >= DefaultMaxDepth)
            {
                return type.IsValueType ? Activator.CreateInstance(type) : null;
            }

            // ── Class / struct / record ──────────────────────────────────────────
            // MERGED FROM V1, 2026-08-26. This took ctors[0] — whichever constructor reflection happened to return
            // first. Reflection member order is not contractually stable, so the factory's output was not a pure
            // function of the seed, and seed-determinism is the property the entire fuzz corpus rests on. Order by
            // parameter count, then by signature.
            var ctors = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
                .OrderBy(c => c.GetParameters().Length)
                .ThenBy(c => string.Join(",", c.GetParameters().Select(x => x.ParameterType.FullName)),
                    StringComparer.Ordinal)
                .ToArray();

            // A struct can always be built without arguments. When it declares no parameterless constructor, that
            // way is its implicit default, which reflection does not list, so it counts as one more choice: the last.
            var implicitDefault = type.IsValueType && type.GetConstructor(Type.EmptyTypes) is null;
            var choices = ctors.Length + (implicitDefault ? 1 : 0);
            if (choices == 0)
            {
                // Only a class gets here: every one of its constructors is non-public.
                return null;
            }

            // The seed picks the construction shape (owner ruling 2026-09-15); only the parameterless constructor
            // used to run whenever there was one. The draw happens only when there IS a choice, so a type with a
            // single construction shape keeps the rng sequence, and so the fixtures, it had before.
            var pick = choices == 1 ? 0 : rng.Next(choices);
            object? instance;
            ParameterInfo[] bound = [];
            if (pick == ctors.Length)
            {
                // The implicit default, populated below. A struct with no declared constructor used to be returned
                // as this default, all zeros in every fuzz fixture (found 2026-09-15, fixed by owner ruling).
                instance = Activator.CreateInstance(type);
            }
            else
            {
                var chosen = ctors[pick];
                var parms = chosen.GetParameters();
                var pvals = new object?[parms.Length];
                for (var i = 0; i < parms.Length; i++)
                    pvals[i] = Create(parms[i].ParameterType, rng, depth + 1);

                // Falls through to the member loops below. This used to return here, so every member the
                // constructor does not set stayed at its default for every seed (owner ruling 2026-09-15).
                try
                {
                    instance = chosen.Invoke(pvals);
                }
                catch (TargetInvocationException ex)
                {
                    // Loud and named, with no retry and no fallback (owner ruling 2026-09-15): a constructor that
                    // refuses a legal value of its own parameter types is a fixture gap the test author must see.
                    throw new InvalidOperationException(
                        "ObjectFactoryV2 cannot build " + type.FullName + ": its constructor (" +
                        string.Join(", ", parms.Select(x => x.ParameterType.Name)) +
                        ") threw on the arguments seeded for it. The factory does not retry; build this fixture by hand, or give the type a constructor that accepts any value of its parameter types.",
                        ex.InnerException);
                }

                bound = parms;
            }

            // A member named like a constructor parameter was already set from its seeded argument, so it is not
            // drawn again. That also keeps a positional record's rng sequence, and so its fixtures, unchanged.
            foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                if (p.CanWrite && p.GetSetMethod() is not null && p.GetIndexParameters().Length == 0 && !IsBoundByConstructor(bound, p.Name))
                {
                    p.SetValue(instance, Create(p.PropertyType, rng, depth + 1));
                }

            foreach (var f in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
                if (!f.IsInitOnly && !IsBoundByConstructor(bound, f.Name))
                {
                    f.SetValue(instance, Create(f.FieldType, rng, depth + 1));
                }

            return instance;
        }

        /// <summary>Whether <paramref name="memberName" /> names one of the chosen constructor's parameters.</summary>
        private static bool IsBoundByConstructor(ParameterInfo[] parameters, string memberName)
        {
            return Array.Exists(parameters, x => string.Equals(x.Name, memberName, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Concrete candidates per abstract type, resolved once per process.</summary>
        private static readonly Dictionary<Type, Type[]> ConcreteCandidates = [];

        /// <summary>
        ///     A concrete type assignable to <paramref name="abstractType" /> that the factory can construct, or
        ///     <see langword="null" /> when the loaded assemblies offer none. Any public constructor qualifies, and
        ///     so does any struct, which can always be built through its implicit default. This used to demand a
        ///     parameterless constructor, so an implementation built only through arguments was never substituted
        ///     (owner ruling 2026-09-15).
        /// </summary>
        /// <remarks>
        ///     Ordered by full name before the draw so the choice is a pure function of the seed — fixtures
        ///     must not shift because the runtime happened to enumerate assemblies differently.
        /// </remarks>
        private static Type? PickConcrete(Type abstractType, Random rng)
        {
            Type[] candidates;
            lock (ConcreteCandidates)
            {
                if (!ConcreteCandidates.TryGetValue(abstractType, out candidates!))
                {
                    candidates = AppDomain.CurrentDomain.GetAssemblies()
                        .SelectMany(SafeTypes)
                        .Where(c => !c.IsAbstract && !c.IsInterface && !c.IsGenericTypeDefinition && abstractType.IsAssignableFrom(c) && (c.IsValueType || c.GetConstructors(BindingFlags.Public | BindingFlags.Instance).Length > 0))
                        .OrderBy(c => c.FullName, StringComparer.Ordinal)
                        .ToArray();
                    ConcreteCandidates[abstractType] = candidates;
                }
            }

            if (candidates.Length == 0 && UnloadedImplementations(abstractType) is { Length: > 0 } report)
            {
                throw new InvalidOperationException(report);
            }

            return candidates.Length == 0 ? null : candidates[rng.Next(candidates.Length)];
        }

        /// <summary>
        ///     What a half-loadable assembly could not load: the loader's reasons, and the metadata tokens of the types that
        ///     did load. Recorded by <see cref="SafeTypes" /> rather than dropped (owner ruling 2026-10-27: record and
        ///     report), so a scan that finds no concrete type can say when one was declared but did not load.
        /// </summary>
        private static readonly ConcurrentDictionary<Assembly, (string[] Reasons, HashSet<int> Loaded)> LoadFailures = new();

        /// <summary>
        ///     A half-loadable assembly must not take the whole scan down: its loadable types are still offered. What did
        ///     not load is recorded in <see cref="LoadFailures" />.
        /// </summary>
        private static IEnumerable<Type> SafeTypes(Assembly assembly)
        {
            try
            {
                return assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                var loaded = ex.Types.Where(t => t is not null).ToArray();
                LoadFailures[assembly] = (
                    ex.LoaderExceptions.OfType<Exception>().Select(e => e.Message).Distinct(StringComparer.Ordinal).ToArray(),
                    loaded.Select(t => t!.MetadataToken).ToHashSet());
                return loaded!;
            }
        }

        /// <summary>
        ///     Why no concrete <paramref name="abstractType" /> was found, when the cause is a declared implementation that
        ///     did not load; empty when there is none. Each assembly that failed to load types is read through its
        ///     metadata for a type naming <paramref name="abstractType" /> as its base or as an interface, which is not
        ///     among the types that loaded. Only an assembly loaded from a file can be read that way. One loaded from
        ///     memory stays recorded but unreported, because naming it on a guess would fail tests that have nothing to
        ///     do with it: an interface nobody implements is still a null member.
        /// </summary>
        private static string UnloadedImplementations(Type abstractType)
        {
            var target = (abstractType.IsGenericType ? abstractType.GetGenericTypeDefinition() : abstractType).FullName;
            var found = new List<string>();
            foreach (var (assembly, failure) in LoadFailures.OrderBy(f => f.Key.FullName, StringComparer.Ordinal))
            {
                if (string.IsNullOrEmpty(assembly.Location))
                {
                    continue;
                }

                using var stream = File.OpenRead(assembly.Location);
                using var pe = new PEReader(stream);
                var md = pe.GetMetadataReader();
                var missing = md.TypeDefinitions
                    .Where(handle => !failure.Loaded.Contains(MetadataTokens.GetToken(handle)))
                    .Select(md.GetTypeDefinition)
                    .Where(def => DeclaredSupertypes(md, def).Contains(target, StringComparer.Ordinal))
                    .Select(def => TypeName(md, def))
                    .OrderBy(name => name, StringComparer.Ordinal)
                    .ToList();
                if (missing.Count > 0)
                {
                    found.Add($"{string.Join(", ", missing)} in {assembly.GetName().Name} ({string.Join(" ", failure.Reasons)})");
                }
            }

            return found.Count == 0
                ? ""
                : $"No loadable concrete type implements {abstractType.FullName}, and its implementations did not load: " +
                  string.Join("; ", found) + ". Without them the fixture would have used null for every member of this type.";
        }

        /// <summary>The full names a type definition declares as its base type and its interfaces.</summary>
        private static IEnumerable<string> DeclaredSupertypes(MetadataReader md, TypeDefinition def)
        {
            var supertypes = def.GetInterfaceImplementations().Select(i => TypeName(md, md.GetInterfaceImplementation(i).Interface));
            return def.BaseType.IsNil ? supertypes : supertypes.Append(TypeName(md, def.BaseType));
        }

        /// <summary>
        ///     The reflection-style full name a metadata handle refers to (<c>Ns.Outer+Inner</c>, a generic definition as
        ///     <c>Ns.Name`1</c>); a generic instantiation answers with its definition's name.
        /// </summary>
        private static string TypeName(MetadataReader md, EntityHandle handle)
        {
            if (handle.Kind == HandleKind.TypeDefinition)
            {
                return TypeName(md, md.GetTypeDefinition((TypeDefinitionHandle)handle));
            }

            if (handle.Kind == HandleKind.TypeReference)
            {
                var reference = md.GetTypeReference((TypeReferenceHandle)handle);
                var name = md.GetString(reference.Name);
                return reference.ResolutionScope.Kind == HandleKind.TypeReference
                    ? TypeName(md, reference.ResolutionScope) + "+" + name
                    : Qualified(md.GetString(reference.Namespace), name);
            }

            // The only other kind a base type or an interface can be is a generic instantiation (ECMA-335 II.23.2.14:
            // GENERICINST, then CLASS or VALUETYPE, then the definition), named after its definition.
            var blob = md.GetBlobReader(md.GetTypeSpecification((TypeSpecificationHandle)handle).Signature);
            blob.ReadSignatureTypeCode();
            blob.ReadSignatureTypeCode();
            return TypeName(md, blob.ReadTypeHandle());
        }

        private static string TypeName(MetadataReader md, TypeDefinition def)
        {
            var name = md.GetString(def.Name);
            var declaring = def.GetDeclaringType();
            return declaring.IsNil
                ? Qualified(md.GetString(def.Namespace), name)
                : TypeName(md, md.GetTypeDefinition(declaring)) + "+" + name;
        }

        private static string Qualified(string ns, string name) => ns.Length == 0 ? name : ns + "." + name;

        // ── Graph fixture builders ───────────────────────────────────────────────────

        /// <summary>
        ///     Build a self-loop graph fixture using reflection.
        ///     The returned type must have a settable property named <paramref name="selfPropName" />
        ///     of the same type.
        /// </summary>
        public static object MakeSelfLoop(Type nodeType, string selfPropName, Random rng)
        {
            ArgumentNullException.ThrowIfNull(nodeType);

            var node = Create(nodeType, rng, 0)!;
            var prop = nodeType.GetProperty(selfPropName, BindingFlags.Public | BindingFlags.Instance) ?? throw new ArgumentException($"Property '{selfPropName}' not found on {nodeType.Name}", nameof(selfPropName));
            prop.SetValue(node, node);
            return node;
        }

        /// <summary>
        ///     Build a 2-node mutual cycle: a.Next=b, b.Next=a.
        ///     Returns (a, b).
        /// </summary>
        public static (object A, object B) MakeTwoNodeCycle(Type nodeType, string nextPropName, Random rng)
        {
            ArgumentNullException.ThrowIfNull(nodeType);

            var a = Create(nodeType, rng, 0)!;
            var b = Create(nodeType, rng, 0)!;
            var prop = nodeType.GetProperty(nextPropName, BindingFlags.Public | BindingFlags.Instance) ?? throw new ArgumentException($"Property '{nextPropName}' not found on {nodeType.Name}", nameof(nextPropName));
            prop.SetValue(a, b);
            prop.SetValue(b, a);
            return (a, b);
        }

        /// <summary>
        ///     Build the owner graph fixture A→B, B⇄C, C⇄D, B⇄D using four types.
        ///     Each type is constructed via <see cref="Create(Type, Random, int)" />; then back-edges are wired.
        ///     Returns (a, b, c, d).
        /// </summary>
        public static (object A, object B, object C, object D) MakeOwnerGraph(
            Type typeA,
            Type typeB,
            Type typeC,
            Type typeD,
            string bPropOnA,
            string cPropOnB,
            string dPropOnB,
            string bPropOnC,
            string dPropOnC,
            string bPropOnD,
            string cPropOnD,
            Random rng)
        {
            var a = Create(typeA, rng, 0)!;
            var b = Create(typeB, rng, 0)!;
            var c = Create(typeC, rng, 0)!;
            var d = Create(typeD, rng, 0)!;

            static void Set(object target, string propName, object value)
            {
                var p = target.GetType().GetProperty(propName, BindingFlags.Public | BindingFlags.Instance) ?? throw new ArgumentException($"Property '{propName}' not found on {target.GetType().Name}", nameof(propName));
                p.SetValue(target, value);
            }

            Set(a, bPropOnA, b);
            Set(b, cPropOnB, c);
            Set(b, dPropOnB, d);
            Set(c, bPropOnC, b);
            Set(c, dPropOnC, d);
            Set(d, bPropOnD, b);
            Set(d, cPropOnD, c);
            return (a, b, c, d);
        }

        /// <summary>
        ///     Build a diamond graph: root.Left = root.Right = sharedChild.
        /// </summary>
        public static (object Root, object SharedChild) MakeDiamond(
            Type rootType,
            Type childType,
            string leftProp,
            string rightProp,
            Random rng)
        {
            var root = Create(rootType, rng, 0)!;
            var child = Create(childType, rng, 0)!;

            static void Set(object target, string propName, object? value)
            {
                var p = target.GetType().GetProperty(propName, BindingFlags.Public | BindingFlags.Instance) ?? throw new ArgumentException($"Property '{propName}' not found on {target.GetType().Name}", nameof(propName));
                p.SetValue(target, value);
            }

            Set(root, leftProp, child);
            Set(root, rightProp, child);
            return (root, child);
        }

        // ── Private helpers ──────────────────────────────────────────────────────────

        private static object MakeList(Type elemType, Random rng, int depth)
        {
            var listType = typeof(List<>).MakeGenericType(elemType);
            var list = (IList)Activator.CreateInstance(listType)!;
            var n = NextCollectionSize(rng, depth);
            for (var i = 0; i < n; i++)
                list.Add(Create(elemType, rng, depth + 1));
            return list;
        }

        private static object MakeHashSet(Type elemType, Random rng, int depth)
        {
            var setType = typeof(HashSet<>).MakeGenericType(elemType);
            var add = setType.GetMethod("Add")!;
            var set = Activator.CreateInstance(setType)!;
            var n = NextCollectionSize(rng, depth);
            for (var i = 0; i < n; i++)
                add.Invoke(set,
                    new[]
                    {
                        Create(elemType, rng, depth + 1)
                    });
            return set;
        }

        private static object MakeDictionary(Type keyType, Type valType, Random rng, int depth)
        {
            var dictType = typeof(Dictionary<,>).MakeGenericType(keyType, valType);
            var dict = (IDictionary)Activator.CreateInstance(dictType)!;
            var n = depth >= DefaultMaxDepth ? 0 : rng.Next(1, 3); // smaller to avoid duplicate key conflicts
            var seen = new HashSet<object>();
            for (var i = 0; i < n; i++)
            {
                var key = Create(keyType, rng, depth + 1, false); // a null dictionary key throws
                if (key is null || seen.Contains(key))
                {
                    continue;
                }

                seen.Add(key);
                var val = Create(valType, rng, depth + 1);
                dict[key] = val;
            }

            return dict;
        }

        // ── Immutable conversions ────────────────────────────
        //
        // Each converter below is an ordinary generic method, so the C# COMPILER picks the CreateRange overload.
        // What is left for reflection is only the runtime type arguments, which a factory cannot know statically.
        // The four definitions come from a METHOD GROUP rather than a lookup by name: the cast is compile-checked
        // and refactor-safe, the field counts as a use (IDE0051 is an error here), and no lookup can return null
        // and need a null-forgiving operator.
        //
        // This replaced a scan of each factory class's static methods (owner ruling 2026-09-15, T-Q1). That scan
        // took whichever CreateRange reflection returned first, so its filters, its three swallowing catches and
        // its fallbacks were unreachable only because of that order - which this file itself says is not a
        // contract. The fallbacks were also WRONG-TYPED: an ImmutableArray, ImmutableList or ImmutableHashSet of
        // int whatever the element type was, and a plain Dictionary for an immutable one, so the caller's
        // SetValue would have thrown far from the cause.

        private static readonly MethodInfo ToImmutableArrayDefinition =
            ((Func<List<int>, ImmutableArray<int>>)ToImmutableArrayOf).Method.GetGenericMethodDefinition();

        private static readonly MethodInfo ToImmutableListDefinition =
            ((Func<List<int>, ImmutableList<int>>)ToImmutableListOf).Method.GetGenericMethodDefinition();

        private static readonly MethodInfo ToImmutableHashSetDefinition =
            ((Func<List<int>, ImmutableHashSet<int>>)ToImmutableHashSetOf).Method.GetGenericMethodDefinition();

        private static readonly MethodInfo ToImmutableDictionaryDefinition =
            ((Func<Dictionary<int, int>, ImmutableDictionary<int, int>>)ToImmutableDictionaryOf).Method
            .GetGenericMethodDefinition();

        /// <summary>Closes one converter over the runtime type arguments and runs it on the generated collection.</summary>
        private static object? ConvertWith(MethodInfo definition, Type[] typeArguments, object source)
        {
            return definition.MakeGenericMethod(typeArguments)
                .Invoke(null,
                    new[]
                    {
                        source
                    });
        }

        private static ImmutableArray<T> ToImmutableArrayOf<T>(List<T> items)
        {
            return ImmutableArray.CreateRange(items);
        }

        private static ImmutableList<T> ToImmutableListOf<T>(List<T> items)
        {
            return ImmutableList.CreateRange(items);
        }

        private static ImmutableHashSet<T> ToImmutableHashSetOf<T>(List<T> items)
        {
            return ImmutableHashSet.CreateRange(items);
        }

        private static ImmutableDictionary<TKey, TValue> ToImmutableDictionaryOf<TKey, TValue>(
            Dictionary<TKey, TValue> entries)
            where TKey : notnull
        {
            return ImmutableDictionary.CreateRange(entries);
        }
    }
}
