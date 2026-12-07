using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Gpu.Metal.Internal
{
    internal readonly record struct MetalIndexTableKey(int Set, int Binding, MetalShaderStage Stage);
    internal readonly record struct MetalIndexTableEntry(MetalIndexSpace Space, int Index);

    /// <summary>Maps bundled binding positions to the Metal argument table and index for each stage.</summary>
    internal sealed class MetalShaderIndexTable
    {
        const int MaxBundledBufferIndex = 15;

        readonly Dictionary<MetalIndexTableKey, MetalIndexTableEntry> _entries;
        readonly GpuResourceLayoutDescription[] _layouts;

        internal MetalShaderIndexTable(Dictionary<MetalIndexTableKey, MetalIndexTableEntry> entries,
            GpuResourceLayoutDescription[] layouts)
        {
            _entries = entries;
            _layouts = layouts;
        }

        /// <summary>The reflected layout array this table was built against, in set order. Held so
        /// <see cref="RequireLayoutShape"/> can compare an ENGINE-declared array against it rather than against a
        /// memory of it.</summary>
        internal IReadOnlyList<GpuResourceLayoutDescription> Layouts => _layouts;

        internal MetalShaderIndexTable WithActiveArguments(
            IReadOnlySet<(MetalShaderStage Stage, MetalIndexTableEntry Argument)> active)
        {
            var entries = new Dictionary<MetalIndexTableKey, MetalIndexTableEntry>();
            foreach (var entry in _entries)
                if (active.Contains((entry.Key.Stage, entry.Value))) entries.Add(entry.Key, entry.Value);

            foreach (var (stage, argument) in active.Except(entries.Select(entry => (entry.Key.Stage, entry.Value))))
                throw MetalPipelineBindingReflection.UnknownArgument(stage, (uint)argument.Index, (uint)argument.Space);

            return entries.Count == _entries.Count ? this : new MetalShaderIndexTable(entries, _layouts);
        }

        /// <summary>The number of binding and stage pairs recorded in the table.</summary>
        internal int Count => _entries.Count;

        /// <summary>Build the declared graphics binding table before Metal resolves which stages use each argument.</summary>
        internal static MetalShaderIndexTable FromEntries(IReadOnlyList<GpuShaderBinding> bindings, string label)
            => FromEntries(bindings, label, [MetalShaderStage.Vertex, MetalShaderStage.Fragment]);

        /// <summary>Build the compute-only table from a compiled kernel's bundled bindings.</summary>
        internal static MetalShaderIndexTable FromComputeEntries(IReadOnlyList<GpuShaderBinding> bindings, string label)
            => FromEntries(bindings, label, [MetalShaderStage.Compute]);

        static MetalShaderIndexTable FromEntries(IReadOnlyList<GpuShaderBinding> bindings, string label,
            ReadOnlySpan<MetalShaderStage> stages)
        {
            ArgumentNullException.ThrowIfNull(bindings);

            GpuShaderStages visibility = GpuShaderStages.None;
            foreach (MetalShaderStage stage in stages) visibility |= stage.ToGpu();
            GpuShaderStages? refusalStage = stages.Length == 1 ? visibility : null;

            var sets = new List<List<GpuResourceLayoutElement>>();
            var entries = new Dictionary<MetalIndexTableKey, MetalIndexTableEntry>();
            var occupied = new HashSet<MetalIndexTableEntry>();
            foreach (GpuShaderBinding binding in bindings.OrderBy(b => b.Set).ThenBy(b => b.Binding))
            {
                while (sets.Count <= binding.Set) sets.Add([]);
                List<GpuResourceLayoutElement> elements = sets[binding.Set];
                if (binding.Binding < elements.Count)
                {
                    throw new ShaderValidationException(ShaderValidationRefusal.MetalResourceUseDuplicate,
                        $"{label} set={Text(binding.Set)} binding={Text(binding.Binding)}: the program declares two "
                        + "bindings here, so one Metal argument would answer for both.")
                    {
                        Label = label,
                        Stage = refusalStage,
                        Set = binding.Set,
                        Binding = binding.Binding,
                    };
                }

                // A pipeline's layout element M is binding M on every backend, and a gap has no kind to declare.
                if (binding.Binding > elements.Count)
                {
                    throw new ShaderValidationException(ShaderValidationRefusal.MetalBindingIndexInvalid,
                        $"{label} set={Text(binding.Set)} binding={Text(binding.Binding)}: the program declares "
                        + $"only {Text(elements.Count)} bindings before it in that set, so no layout element "
                        + "position matches it.")
                    {
                        Label = label,
                        Stage = refusalStage,
                        Set = binding.Set,
                        Binding = binding.Binding,
                        ElementCount = elements.Count,
                    };
                }

                var entry = new MetalIndexTableEntry(MetalIndexSpaces.For(binding.Kind), binding.MetalIndex);
                if (entry.Space == MetalIndexSpace.Buffer && (uint)entry.Index > MaxBundledBufferIndex)
                {
                    throw new ShaderValidationException(ShaderValidationRefusal.MetalBundleBufferIndexOutOfRange,
                        $"{label}: Metal buffer index {Text(entry.Index)} for '{binding.Name}' must be in 0 to {MaxBundledBufferIndex}.")
                    {
                        Label = label,
                        Stage = refusalStage,
                        Set = binding.Set,
                        Binding = binding.Binding,
                        ArgumentIndex = entry.Index,
                    };
                }
                if (!occupied.Add(entry))
                {
                    throw new ShaderValidationException(ShaderValidationRefusal.MetalResourceUseDuplicate,
                        $"{label}: '{binding.Name}' shares Metal {entry.Space.Word()} index {Text(entry.Index)} with another binding.")
                    {
                        Label = label,
                        Stage = refusalStage,
                        Set = binding.Set,
                        Binding = binding.Binding,
                        Space = entry.Space.Word(),
                        ArgumentIndex = entry.Index,
                    };
                }

                elements.Add(new GpuResourceLayoutElement(binding.Name, binding.Kind, visibility));
                foreach (MetalShaderStage stage in stages)
                    entries.Add(new MetalIndexTableKey(binding.Set, binding.Binding, stage), entry);
            }

            var layouts = new GpuResourceLayoutDescription[sets.Count];
            for (int set = 0; set < sets.Count; set++) layouts[set] = new GpuResourceLayoutDescription([.. sets[set]]);
            return new MetalShaderIndexTable(entries, layouts);
        }

        /// <summary>
        /// Where <paramref name="stage"/> reads the element declared at <paramref name="set"/> /
        /// <paramref name="binding"/>, or false when that stage does not reference it and therefore must not be
        /// bound for it.
        /// </summary>
        internal bool TryGetIndex(int set, int binding, MetalShaderStage stage, out MetalIndexTableEntry entry)
            => _entries.TryGetValue(new MetalIndexTableKey(set, binding, stage), out entry);

        /// <summary>
        /// M-R9's PIPELINE-SWITCH COMPARISON, AND IT IS REFERENCE IDENTITY ON PURPOSE. Two pipelines whose
        /// programs map every element to the same index invalidate nothing on a switch, and Metal's argument
        /// tables are absolute and per encoder, so the bound resources are still there to keep.
        /// <para>
        /// A STRUCTURAL WALK WOULD BE THE SAME ANSWER AT A PER-SWITCH COST, and a per-switch cost is what this
        /// whole row exists to remove. What makes the cheap form correct is that every table handed out is
        /// canonical: <see cref="MetalIndexTableCache"/> deduplicates on <see cref="ContentKey"/> at shader-set
        /// creation, so equal content IS one instance. A table built outside that cache compares unequal to its
        /// own twin, which is the safe direction (invalidate too much rather than too little) and is still a bug
        /// in whoever built it.
        /// </para>
        /// <para>
        /// ROW 13 (https://github.com/APKiwiOrg/KhaozEngine/issues/579) IS THE CALLER. Written here so the
        /// comparison's reasoning lives with the object it compares rather than inside a recorder.
        /// </para>
        /// </summary>
        internal bool SameIndicesAs(MetalShaderIndexTable? other) => ReferenceEquals(this, other);

        /// <summary>Every entry, for the index-table test and for the content dedup's equivalence check. Ordered
        /// by key, so two tables with the same content enumerate identically and <see cref="ContentKey"/> is
        /// stable.</summary>
        internal IEnumerable<KeyValuePair<MetalIndexTableKey, MetalIndexTableEntry>> Entries()
        {
            var keys = new List<MetalIndexTableKey>(_entries.Keys);
            keys.Sort(static (a, b) =>
            {
                int c = a.Set.CompareTo(b.Set);
                if (c != 0) return c;
                c = a.Binding.CompareTo(b.Binding);
                return c != 0 ? c : ((int)a.Stage).CompareTo((int)b.Stage);
            });

            foreach (MetalIndexTableKey key in keys)
                yield return new KeyValuePair<MetalIndexTableKey, MetalIndexTableEntry>(key, _entries[key]);
        }

        /// <summary>
        /// A stable rendering of EVERYTHING THIS OBJECT ANSWERS FOR, for row 10's deduplication (M-R9): the
        /// layout shape first, then every entry. Two programs that produce the same string here are
        /// interchangeable through every member of this type, which is what lets row 10 hand both pipelines one
        /// shared instance and make the invalidation comparison a handle compare.
        /// <para>
        /// THE LAYOUT SHAPE IS IN THE KEY BECAUSE <see cref="RequireLayoutShape"/> IS AN AUTHORITY, and the
        /// entries alone are not a complete identity of this object. It compares a pipeline's declared array
        /// against <see cref="Layouts"/>, and two programs can agree on every entry while disagreeing in
        /// <see cref="Layouts"/>: an element no stage references contributes no entry at all, and that is the
        /// common case rather than the corner (95 of 254 stage/element slots over the shipped set). Dedup on the
        /// entries alone would hand pipeline B a table carrying program A's layouts, and pin 4 would then refuse
        /// B's own perfectly correct declared array. Loud and wrong, which is a better failure than the silent
        /// one and still not one row 10 should be able to reach. So set count, each set's element count and each
        /// element's kind are rendered here, which is exactly the triple that check compares.
        /// </para>
        /// <para>
        /// AN ELEMENT'S NAME AND STAGE VISIBILITY ARE DELIBERATELY NOT RENDERED, AND THAT IS ENFORCED RATHER
        /// THAN ASKED FOR. Nothing on this type reads either: the shape check compares kinds, and the join
        /// reaches an element only for its kind. <c>MetalIndexTableNameBlindnessTests</c> walks the IL of every
        /// member this type declares, its iterator's state machine included, and follows the calls those bodies
        /// make THROUGH this package, so a member added later is a red test whether it reads the name itself or
        /// reads it in a helper in another type here. What the walk does not follow is a call into another
        /// assembly, which is the scope that test states for itself: this rule is about what THIS package does.
        /// If
        /// a later row NEEDS to read a name off <see cref="Layouts"/>, the name becomes observable and belongs
        /// in here too, which is what makes that guard's failure the right place to have the conversation.
        /// <para>
        /// AND ROW 10 MEASURED WHAT THAT WOULD COST, so this is a constraint with a size rather than a caution.
        /// Measured over the shipped catalog at row 10, on 2026-08-10, 25 of 42 programs merged onto an earlier
        /// program's table and 16 of those 25 disagreed on at least one element NAME, so a member reading one off
        /// <see cref="Layouts"/> would be reading another program's name in the majority of merges. The catalog is
        /// a property of the shipped renderers rather than of this type, so read those numbers as the measurement
        /// they were and take them again before quoting them.
        /// <c>MetalIndexTableDedupTests.TwoTablesDifferingOnlyInElementNames_AreInterchangeable</c> pins the
        /// invariant behaviourally, which catches a change to this key or to
        /// <see cref="RequireLayoutShape"/> and NOT a new member that reads a name. The IL walk in
        /// <c>MetalIndexTableNameBlindnessTests</c> is the half that catches the new member
        /// (https://github.com/APKiwiOrg/KhaozEngine/issues/594).
        /// </para>
        /// </para>
        /// <para>
        /// CONSUMED BY <see cref="MetalIndexTableCache"/> AND BY NOTHING ELSE, which is what keeps it the one
        /// notion of table identity this backend has. It is read once per shader-set creation and never on a
        /// bind path.
        /// </para>
        /// </summary>
        internal string ContentKey
        {
            get
            {
                var text = new StringBuilder(_entries.Count * 16 + _layouts.Length * 16);
                text.Append(_layouts.Length.ToString(CultureInfo.InvariantCulture)).Append('|');
                foreach (GpuResourceLayoutDescription layout in _layouts)
                {
                    text.Append(layout.Elements.Length.ToString(CultureInfo.InvariantCulture)).Append(':');
                    foreach (GpuResourceLayoutElement element in layout.Elements)
                        text.Append(((int)element.Kind).ToString(CultureInfo.InvariantCulture)).Append(',');
                    text.Append('|');
                }

                foreach ((MetalIndexTableKey key, MetalIndexTableEntry entry) in Entries())
                {
                    text.Append(key.Set.ToString(CultureInfo.InvariantCulture)).Append(':')
                        .Append(key.Binding.ToString(CultureInfo.InvariantCulture)).Append(':')
                        .Append(((int)key.Stage).ToString(CultureInfo.InvariantCulture)).Append('=')
                        .Append(entry.Space.Word()).Append(':')
                        .Append(entry.Index.ToString(CultureInfo.InvariantCulture)).Append(';');
                }
                return text.ToString();
            }
        }

        /// <summary>
        /// THE SHAPE CHECK (2.2b, pin 4). The table is keyed on <c>(set, binding, stage)</c> and the binder
        /// resolves an ENGINE-declared element through it, so the declared layout array a pipeline is created with
        /// has to be the same shape as the reflection the table was built from: the same number of sets, the same
        /// number of elements in each, and the same kind at each position.
        /// <para>
        /// WHY IT IS NOT OPTIONAL. Without it, a pipeline created with a layout array that disagrees with its
        /// shader's reflection silently resolves every element through a key that means something else, which is
        /// the same wrong-pixel-no-error class this whole mechanism exists to close, arriving through the one door
        /// the id join leaves open.
        /// </para>
        /// <para>
        /// CALLED AT PIPELINE CREATION, which is row 11
        /// (https://github.com/APKiwiOrg/KhaozEngine/issues/577), because that is the first moment both arrays
        /// exist together. Row 9 writes the check and row 11 is its only caller.
        /// </para>
        /// </summary>
        /// <param name="declared">The layout array the pipeline was created with, in slot order.</param>
        /// <param name="label">A name for the pipeline or program, carried in <see cref="ShaderValidationException.Label"/>.</param>
        /// <exception cref="ShaderValidationException">The declared array is a different shape. Reason is
        /// MetalLayoutCountMismatch with Label, DeclaredLayoutCount and ReflectedLayoutCount,
        /// MetalLayoutElementCountMismatch with Label, Set, DeclaredElementCount and ReflectedElementCount,
        /// or MetalLayoutKindMismatch with Label, Set, Binding, DeclaredKind and ReflectedKind.</exception>
        internal void RequireLayoutShape(IReadOnlyList<GpuResourceLayoutDescription> declared, string label)
        {
            ArgumentNullException.ThrowIfNull(declared);

            // A DECLARED LAYOUT THAT BINDS NOTHING IS THE SAME SHAPE AS NO LAYOUT AT ALL (#599). The reflection
            // stops at the highest set a resource declares, so a resource-free shader reflects zero sets, while a
            // pipeline may still be created with one empty layout, which is what the incumbent accepted and what
            // the engine's own tests do. Trailing empty declared layouts are trimmed before the count is compared,
            // so both ResourceLayouts = [] and [empty] are legal against zero reflected sets. An empty declared
            // layout in the MIDDLE is not trimmed: it has to match a reflected gap set positionally.
            int declaredCount = declared.Count;
            while (declaredCount > _layouts.Length && (declared[declaredCount - 1].Elements?.Length ?? 0) == 0)
                declaredCount--;

            if (declaredCount != _layouts.Length)
            {
                throw new ShaderValidationException(ShaderValidationRefusal.MetalLayoutCountMismatch,
                    $"{label}: the pipeline declares {declared.Count.ToString(CultureInfo.InvariantCulture)} "
                    + "resource layouts and its shader set reflected "
                    + $"{_layouts.Length.ToString(CultureInfo.InvariantCulture)}. The Metal binding table is keyed "
                    + "on (set, binding, stage) read out of the shader's own decorations, so a layout array of a "
                    + "different shape resolves every element through a key that means something else.")
                {
                    Label = label,
                    DeclaredLayoutCount = declared.Count,
                    ReflectedLayoutCount = _layouts.Length,
                };
            }

            for (int set = 0; set < declaredCount; set++)
            {
                GpuResourceLayoutElement[] mine = _layouts[set].Elements;
                GpuResourceLayoutElement[] theirs = declared[set].Elements ?? [];

                if (theirs.Length != mine.Length)
                {
                    throw new ShaderValidationException(ShaderValidationRefusal.MetalLayoutElementCountMismatch,
                        $"{label}: resource layout {set.ToString(CultureInfo.InvariantCulture)} declares "
                        + $"{theirs.Length.ToString(CultureInfo.InvariantCulture)} elements and the shader "
                        + $"reflected {mine.Length.ToString(CultureInfo.InvariantCulture)}. Binding M is that "
                        + "layout's element M on this backend, so the two arrays have to agree element for "
                        + "element.")
                    {
                        Label = label,
                        Set = set,
                        DeclaredElementCount = theirs.Length,
                        ReflectedElementCount = mine.Length,
                    };
                }

                for (int i = 0; i < mine.Length; i++)
                {
                    if (theirs[i].Kind == mine[i].Kind) continue;
                    throw new ShaderValidationException(ShaderValidationRefusal.MetalLayoutKindMismatch,
                        $"{label}: resource layout {set.ToString(CultureInfo.InvariantCulture)} element "
                        + $"{i.ToString(CultureInfo.InvariantCulture)} is declared as {theirs[i].Kind} and the "
                        + $"shader reflected {mine[i].Kind} there. The kind decides which of Metal's three "
                        + "argument tables the element is bound in, so a disagreement binds it in the wrong "
                        + "space.")
                    {
                        Label = label,
                        Set = set,
                        Binding = i,
                        DeclaredKind = theirs[i].Kind,
                        ReflectedKind = mine[i].Kind,
                    };
                }
            }
        }

        static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    }
}
