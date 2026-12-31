using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using static KhaozEngine.Tests.WorldData.TileLayoutTests;

namespace KhaozEngine.Tests.WorldData;

/// <summary>The records and numbers with which C# asks a live collision map, bakes it and searches it.</summary>
public sealed class TileCollisionLayoutTests
{
    [NativeFact]
    public void Live_map_records_match_the_C_layout()
    {
        CheckLayout<khaoz_tiles_map_region_block>(16, 8,
            (nameof(khaoz_tiles_map_region_block.key), 0),
            (nameof(khaoz_tiles_map_region_block.block), 8));
        CheckLayout<khaoz_tiles_move_question>(20, 4,
            (nameof(khaoz_tiles_move_question.tile), 0),
            (nameof(khaoz_tiles_move_question.size), 12),
            (nameof(khaoz_tiles_move_question.kind), 16),
            (nameof(khaoz_tiles_move_question.direction), 17),
            (nameof(khaoz_tiles_move_question.reserved), 18));
        CheckLayout<khaoz_tiles_path_question>(40, 4,
            (nameof(khaoz_tiles_path_question.start), 0),
            (nameof(khaoz_tiles_path_question.plane), 12),
            (nameof(khaoz_tiles_path_question.first_goal), 16),
            (nameof(khaoz_tiles_path_question.goal_count), 20),
            (nameof(khaoz_tiles_path_question.agent_size), 24),
            (nameof(khaoz_tiles_path_question.radius), 28),
            (nameof(khaoz_tiles_path_question.mode), 32),
            (nameof(khaoz_tiles_path_question.reserved), 33));
        CheckLayout<khaoz_tiles_path_answer>(56, 8,
            (nameof(khaoz_tiles_path_answer.outcome), 0),
            (nameof(khaoz_tiles_path_answer.expanded_cells), 24),
            (nameof(khaoz_tiles_path_answer.first_step), 32),
            (nameof(khaoz_tiles_path_answer.step_count), 36),
            (nameof(khaoz_tiles_path_answer.goal_index), 40),
            (nameof(khaoz_tiles_path_answer.searches), 44),
            (nameof(khaoz_tiles_path_answer.reached), 48),
            (nameof(khaoz_tiles_path_answer.reserved), 49));
        CheckLayout<khaoz_tiles_path_scratch>(48, 8,
            (nameof(khaoz_tiles_path_scratch.distances), 0),
            (nameof(khaoz_tiles_path_scratch.parents), 8),
            (nameof(khaoz_tiles_path_scratch.queue), 16),
            (nameof(khaoz_tiles_path_scratch.goal_cells), 24),
            (nameof(khaoz_tiles_path_scratch.cell_capacity), 32),
            (nameof(khaoz_tiles_path_scratch.goal_capacity), 36),
            (nameof(khaoz_tiles_path_scratch.clean_cells), 40),
            (nameof(khaoz_tiles_path_scratch.reserved), 44));
        CheckLayout<khaoz_tiles_path_batch>(104, 8,
            (nameof(khaoz_tiles_path_batch.byte_size), 0),
            (nameof(khaoz_tiles_path_batch.abi_version), 4),
            (nameof(khaoz_tiles_path_batch.questions), 8),
            (nameof(khaoz_tiles_path_batch.goals), 16),
            (nameof(khaoz_tiles_path_batch.answers), 24),
            (nameof(khaoz_tiles_path_batch.steps), 32),
            (nameof(khaoz_tiles_path_batch.scratch), 40),
            (nameof(khaoz_tiles_path_batch.question_count), 88),
            (nameof(khaoz_tiles_path_batch.goal_count), 92),
            (nameof(khaoz_tiles_path_batch.step_capacity), 96),
            (nameof(khaoz_tiles_path_batch.reserved), 100));
        CheckLayout<khaoz_tiles_path_needs>(12, 4,
            (nameof(khaoz_tiles_path_needs.cells), 0),
            (nameof(khaoz_tiles_path_needs.goals), 4),
            (nameof(khaoz_tiles_path_needs.steps), 8));
        CheckLayout<khaoz_tiles_reach_question>(44, 4,
            (nameof(khaoz_tiles_reach_question.from), 0),
            (nameof(khaoz_tiles_reach_question.x), 12),
            (nameof(khaoz_tiles_reach_question.z), 16),
            (nameof(khaoz_tiles_reach_question.width), 20),
            (nameof(khaoz_tiles_reach_question.height), 24),
            (nameof(khaoz_tiles_reach_question.plane), 28),
            (nameof(khaoz_tiles_reach_question.agent_size), 32),
            (nameof(khaoz_tiles_reach_question.radius), 36),
            (nameof(khaoz_tiles_reach_question.kind), 40),
            (nameof(khaoz_tiles_reach_question.policy), 41),
            (nameof(khaoz_tiles_reach_question.reserved), 42));
        CheckLayout<khaoz_tiles_reach_call>(128, 8,
            (nameof(khaoz_tiles_reach_call.byte_size), 0),
            (nameof(khaoz_tiles_reach_call.abi_version), 4),
            (nameof(khaoz_tiles_reach_call.question), 8),
            (nameof(khaoz_tiles_reach_call.reserved), 52),
            (nameof(khaoz_tiles_reach_call.anchors), 56),
            (nameof(khaoz_tiles_reach_call.steps), 64),
            (nameof(khaoz_tiles_reach_call.scratch), 72),
            (nameof(khaoz_tiles_reach_call.anchor_capacity), 120),
            (nameof(khaoz_tiles_reach_call.step_capacity), 124));
        CheckLayout<khaoz_tiles_reach_answer>(64, 8,
            (nameof(khaoz_tiles_reach_answer.outcome), 0),
            (nameof(khaoz_tiles_reach_answer.expanded_cells), 24),
            (nameof(khaoz_tiles_reach_answer.anchor), 32),
            (nameof(khaoz_tiles_reach_answer.anchor_count), 44),
            (nameof(khaoz_tiles_reach_answer.step_count), 48),
            (nameof(khaoz_tiles_reach_answer.searches), 52),
            (nameof(khaoz_tiles_reach_answer.found), 56),
            (nameof(khaoz_tiles_reach_answer.far_edge), 57),
            (nameof(khaoz_tiles_reach_answer.reserved), 58));
        CheckLayout<khaoz_tiles_map_baked_region>(40, 8,
            (nameof(khaoz_tiles_map_baked_region.key), 0),
            (nameof(khaoz_tiles_map_baked_region.flags), 8));
        CheckLayout<khaoz_tiles_map_bake_counts>(8, 4,
            (nameof(khaoz_tiles_map_bake_counts.plane_count), 0),
            (nameof(khaoz_tiles_map_bake_counts.regions), 4));
        CheckLayout<khaoz_tiles_map_rebake_area>(20, 4,
            (nameof(khaoz_tiles_map_rebake_area.rect), 0),
            (nameof(khaoz_tiles_map_rebake_area.plane), 16));
        CheckLayout<khaoz_tiles_map_bake_edit>(32, 8,
            (nameof(khaoz_tiles_map_bake_edit.token), 0),
            (nameof(khaoz_tiles_map_bake_edit.regions), 8),
            (nameof(khaoz_tiles_map_bake_edit.changed), 16),
            (nameof(khaoz_tiles_map_bake_edit.region_count), 24),
            (nameof(khaoz_tiles_map_bake_edit.changed_count), 28));
        CheckVocabulary<khaoz_tiles_move_kind>(2, "3db44bb7ec7595dd73d29c61b1e87b988b3dd77f4dfbdd17f87c8c289ab08e43");
        CheckVocabulary<khaoz_tiles_reach_kind>(3, "e05613c1d21d88a48a9a22aae71d1fc7fb56446921847a1ef0fb59349cd22400");
    }
}
