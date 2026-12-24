using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Gpu.Metal.Internal
{
    internal sealed partial class MetalShaderIndexTable
    {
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
    }
}
