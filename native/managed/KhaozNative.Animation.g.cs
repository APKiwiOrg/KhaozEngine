using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal enum khaoz_animation_reason
{
    KHAOZ_ANIMATION_REASON_NONE = 0,
    KHAOZ_ANIMATION_REASON_DESCRIPTOR_SIZE = 1,
    KHAOZ_ANIMATION_REASON_DESCRIPTOR_VERSION = 2,
    KHAOZ_ANIMATION_REASON_ARGUMENT = 3,
    KHAOZ_ANIMATION_REASON_SLICE = 4,
    KHAOZ_ANIMATION_REASON_RANGE = 5,
    KHAOZ_ANIMATION_REASON_TOPOLOGY = 6,
    KHAOZ_ANIMATION_REASON_STALE_TOKEN = 7,
    KHAOZ_ANIMATION_REASON_WRONG_KIND = 8,
    KHAOZ_ANIMATION_REASON_STALE_REVISION = 9,
    KHAOZ_ANIMATION_REASON_BUSY = 10,
    KHAOZ_ANIMATION_REASON_DUPLICATE_ANIMATOR = 11,
    KHAOZ_ANIMATION_REASON_CAPACITY = 12,
    KHAOZ_ANIMATION_REASON_HOST_ALLOCATION = 13,
}

internal enum khaoz_animation_field
{
    KHAOZ_ANIMATION_FIELD_NONE = 0,
    KHAOZ_ANIMATION_FIELD_DESCRIPTOR = 1,
    KHAOZ_ANIMATION_FIELD_SKELETON = 2,
    KHAOZ_ANIMATION_FIELD_CLIP = 3,
    KHAOZ_ANIMATION_FIELD_MASK = 4,
    KHAOZ_ANIMATION_FIELD_ANIMATOR = 5,
    KHAOZ_ANIMATION_FIELD_NODES = 6,
    KHAOZ_ANIMATION_FIELD_JOINTS = 7,
    KHAOZ_ANIMATION_FIELD_TRACKS = 8,
    KHAOZ_ANIMATION_FIELD_TIMES = 9,
    KHAOZ_ANIMATION_FIELD_VECTORS = 10,
    KHAOZ_ANIMATION_FIELD_QUATERNIONS = 11,
    KHAOZ_ANIMATION_FIELD_WEIGHTS = 12,
    KHAOZ_ANIMATION_FIELD_STEPS = 13,
    KHAOZ_ANIMATION_FIELD_LAYERS = 14,
    KHAOZ_ANIMATION_FIELD_ORDER = 15,
    KHAOZ_ANIMATION_FIELD_ACTIONS = 16,
    KHAOZ_ANIMATION_FIELD_POSES = 17,
    KHAOZ_ANIMATION_FIELD_LOCALS = 18,
    KHAOZ_ANIMATION_FIELD_PALETTE = 19,
}

internal partial struct khaoz_animation_refusal
{
    [NativeTypeName("uint32_t")]
    public uint reason;

    [NativeTypeName("uint32_t")]
    public uint field;

    [NativeTypeName("uint32_t")]
    public uint step;

    [NativeTypeName("uint32_t")]
    public uint row;

    [NativeTypeName("uint32_t")]
    public uint element;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [NativeTypeName("khaoz_animation_token")]
    public ulong token;

    [NativeTypeName("uint64_t")]
    public ulong expected;

    [NativeTypeName("uint64_t")]
    public ulong actual;
}

internal partial struct khaoz_animation_pose
{
    [NativeTypeName("float[3]")]
    public _translation_e__FixedBuffer translation;

    [NativeTypeName("float[4]")]
    public _rotation_e__FixedBuffer rotation;

    [NativeTypeName("float[3]")]
    public _scale_e__FixedBuffer scale;

    [InlineArray(3)]
    public partial struct _translation_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _rotation_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(3)]
    public partial struct _scale_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_animation_node
{
    [NativeTypeName("int32_t")]
    public int parent;

    public khaoz_animation_pose rest;
}

internal unsafe partial struct khaoz_animation_skeleton_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("const khaoz_animation_node *")]
    public khaoz_animation_node* nodes;

    [NativeTypeName("const int32_t *")]
    public int* joints;

    [NativeTypeName("uint32_t")]
    public uint node_count;

    [NativeTypeName("uint32_t")]
    public uint node_stride;

    [NativeTypeName("uint32_t")]
    public uint joint_count;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal enum khaoz_animation_channel_bits
{
    KHAOZ_ANIMATION_CHANNEL_TRANSLATION = 1,
    KHAOZ_ANIMATION_CHANNEL_ROTATION = 2,
    KHAOZ_ANIMATION_CHANNEL_SCALE = 4,
}

internal partial struct khaoz_animation_channel
{
    [NativeTypeName("uint32_t")]
    public uint first_time;

    [NativeTypeName("uint32_t")]
    public uint first_value;

    [NativeTypeName("uint32_t")]
    public uint count;

    [NativeTypeName("uint32_t")]
    public uint step;
}

internal partial struct khaoz_animation_track
{
    [NativeTypeName("int32_t")]
    public int node;

    [NativeTypeName("uint32_t")]
    public uint channels;

    public khaoz_animation_channel translation;

    public khaoz_animation_channel rotation;

    public khaoz_animation_channel scale;
}

internal unsafe partial struct khaoz_animation_clip_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("const khaoz_animation_track *")]
    public khaoz_animation_track* tracks;

    [NativeTypeName("const float *")]
    public float* times;

    [NativeTypeName("const float *")]
    public float* vectors;

    [NativeTypeName("const float *")]
    public float* quaternions;

    [NativeTypeName("uint32_t")]
    public uint track_count;

    [NativeTypeName("uint32_t")]
    public uint track_stride;

    [NativeTypeName("uint32_t")]
    public uint time_count;

    [NativeTypeName("uint32_t")]
    public uint vector_count;

    [NativeTypeName("uint32_t")]
    public uint quaternion_count;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal unsafe partial struct khaoz_animation_mask_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("const float *")]
    public float* weights;

    [NativeTypeName("uint32_t")]
    public uint count;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_animation_animator_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("khaoz_animation_token")]
    public ulong skeleton;

    [NativeTypeName("uint32_t")]
    public uint fused;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal enum khaoz_animation_operation
{
    KHAOZ_ANIMATION_ADVANCE = 1,
    KHAOZ_ANIMATION_EVALUATE = 2,
}

internal enum khaoz_animation_output
{
    KHAOZ_ANIMATION_OUTPUT_LOCALS = 1,
    KHAOZ_ANIMATION_OUTPUT_PALETTE = 2,
}

internal enum khaoz_animation_source
{
    KHAOZ_ANIMATION_SOURCE_PLAYER = 1,
    KHAOZ_ANIMATION_SOURCE_STACK = 2,
}

internal enum khaoz_animation_player_flags
{
    KHAOZ_ANIMATION_PLAYER_LOOPS = 1,
    KHAOZ_ANIMATION_PLAYER_BLENDING = 2,
}

internal partial struct khaoz_animation_player
{
    [NativeTypeName("khaoz_animation_token")]
    public ulong to_clip;

    [NativeTypeName("khaoz_animation_token")]
    public ulong from_clip;

    public float to_duration;

    public float from_duration;

    public float to_time;

    public float from_time;

    public float blend;

    public float blend_duration;

    [NativeTypeName("uint32_t")]
    public uint flags;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal enum khaoz_animation_layer_mode
{
    KHAOZ_ANIMATION_LAYER_OVERRIDE = 0,
    KHAOZ_ANIMATION_LAYER_ADDITIVE = 1,
}

internal partial struct khaoz_animation_layer
{
    [NativeTypeName("khaoz_animation_token")]
    public ulong clip;

    [NativeTypeName("khaoz_animation_token")]
    public ulong mask;

    public float duration;

    public float time;

    public float speed;

    public float weight;

    [NativeTypeName("uint32_t")]
    public uint mode;

    [NativeTypeName("uint32_t")]
    public uint first_reference;
}

internal enum khaoz_animation_phase
{
    KHAOZ_ANIMATION_PHASE_IDLE = 0,
    KHAOZ_ANIMATION_PHASE_FADE_IN = 1,
    KHAOZ_ANIMATION_PHASE_SUSTAIN = 2,
    KHAOZ_ANIMATION_PHASE_FADE_OUT = 3,
}

internal enum khaoz_animation_action_flags
{
    KHAOZ_ANIMATION_ACTION_HOLD = 1,
    KHAOZ_ANIMATION_ACTION_CANCELLING = 2,
}

internal partial struct khaoz_animation_action
{
    [NativeTypeName("uint32_t")]
    public uint layer;

    [NativeTypeName("uint32_t")]
    public uint phase;

    [NativeTypeName("uint32_t")]
    public uint flags;

    [NativeTypeName("uint32_t")]
    public uint generation;

    public float elapsed;

    public float play_duration;

    public float fade_in;

    public float fade_out;

    public float fade_out_start;

    public float cancel_from_weight;

    public float cancel_elapsed;

    public float cancel_duration;

    public float weight;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_animation_step
{
    [NativeTypeName("khaoz_animation_token")]
    public ulong animator;

    [NativeTypeName("uint64_t")]
    public ulong revision;

    [NativeTypeName("uint32_t")]
    public uint operation;

    [NativeTypeName("uint32_t")]
    public uint outputs;

    [NativeTypeName("uint32_t")]
    public uint source;

    public float dt;

    public float speed_multiplier;

    [NativeTypeName("uint32_t")]
    public uint first_layer;

    [NativeTypeName("uint32_t")]
    public uint layer_count;

    [NativeTypeName("uint32_t")]
    public uint first_order;

    [NativeTypeName("uint32_t")]
    public uint order_count;

    [NativeTypeName("uint32_t")]
    public uint first_action;

    [NativeTypeName("uint32_t")]
    public uint action_count;

    [NativeTypeName("uint32_t")]
    public uint first_base;

    [NativeTypeName("uint32_t")]
    public uint first_local;

    [NativeTypeName("uint32_t")]
    public uint first_joint;

    public khaoz_animation_player player;
}

internal unsafe partial struct khaoz_animation_batch
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    public khaoz_animation_step* steps;

    public khaoz_animation_layer* layers;

    [NativeTypeName("const uint32_t *")]
    public uint* order;

    public khaoz_animation_action* actions;

    [NativeTypeName("const khaoz_animation_pose *")]
    public khaoz_animation_pose* poses;

    public khaoz_animation_pose* locals;

    public float* palette;

    [NativeTypeName("uint32_t")]
    public uint step_count;

    [NativeTypeName("uint32_t")]
    public uint step_stride;

    [NativeTypeName("uint32_t")]
    public uint layer_count;

    [NativeTypeName("uint32_t")]
    public uint layer_stride;

    [NativeTypeName("uint32_t")]
    public uint order_count;

    [NativeTypeName("uint32_t")]
    public uint action_count;

    [NativeTypeName("uint32_t")]
    public uint action_stride;

    [NativeTypeName("uint32_t")]
    public uint pose_count;

    [NativeTypeName("uint32_t")]
    public uint local_capacity;

    [NativeTypeName("uint32_t")]
    public uint joint_capacity;
}

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_animation_skeleton_create([NativeTypeName("const khaoz_animation_skeleton_desc *")] khaoz_animation_skeleton_desc* desc, [NativeTypeName("khaoz_animation_token *")] ulong* skeleton, khaoz_animation_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_animation_skeleton_replace([NativeTypeName("khaoz_animation_token")] ulong skeleton, [NativeTypeName("const khaoz_animation_skeleton_desc *")] khaoz_animation_skeleton_desc* desc, khaoz_animation_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_animation_clip_create([NativeTypeName("const khaoz_animation_clip_desc *")] khaoz_animation_clip_desc* desc, [NativeTypeName("khaoz_animation_token *")] ulong* clip, khaoz_animation_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_animation_clip_replace([NativeTypeName("khaoz_animation_token")] ulong clip, [NativeTypeName("const khaoz_animation_clip_desc *")] khaoz_animation_clip_desc* desc, khaoz_animation_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_animation_mask_create([NativeTypeName("const khaoz_animation_mask_desc *")] khaoz_animation_mask_desc* desc, [NativeTypeName("khaoz_animation_token *")] ulong* mask, khaoz_animation_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_animation_animator_create([NativeTypeName("const khaoz_animation_animator_desc *")] khaoz_animation_animator_desc* desc, [NativeTypeName("khaoz_animation_token *")] ulong* animator, khaoz_animation_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_animation_release([NativeTypeName("khaoz_animation_token")] ulong token, khaoz_animation_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_animation_sample([NativeTypeName("khaoz_animation_token")] ulong skeleton, [NativeTypeName("khaoz_animation_token")] ulong clip, float time, [NativeTypeName("uint32_t")] uint fused, khaoz_animation_pose* poses, [NativeTypeName("uint32_t")] uint capacity, khaoz_animation_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_animation_step_batch([NativeTypeName("const khaoz_animation_batch *")] khaoz_animation_batch* batch, khaoz_animation_refusal* refusal);

    [NativeTypeName("#define KHAOZ_ANIMATION_DESCRIPTOR_VERSION 1u")]
    public const uint KHAOZ_ANIMATION_DESCRIPTOR_VERSION = 1U;

    [NativeTypeName("#define KHAOZ_ANIMATION_NONE 0xffffffffu")]
    public const uint KHAOZ_ANIMATION_NONE = 0xffffffffU;
}
