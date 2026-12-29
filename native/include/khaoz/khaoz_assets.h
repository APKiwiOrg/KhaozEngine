#ifndef KHAOZ_ASSETS_H
#define KHAOZ_ASSETS_H

#include "khaoz_render.h"

#ifdef __cplusplus
extern "C" {
#endif

#define KHAOZ_ASSETS_DESCRIPTOR_VERSION 1u
#define KHAOZ_ASSETS_GRADE_ATLAS_WIDTH 256u
#define KHAOZ_ASSETS_GRADE_ATLAS_HEIGHT 128u
#define KHAOZ_ASSETS_GRADE_ATLAS_BYTES 262144u
#define KHAOZ_ASSETS_WATER_FIELD_MAX_SIDE 1024u
#define KHAOZ_ASSETS_WATER_SPECTRUM_MIN_SIDE 32u
#define KHAOZ_ASSETS_WATER_SPECTRUM_MAX_SIDE 256u
#define KHAOZ_ASSETS_WATER_SPECTRUM_MAX_CASCADES 3u
#define KHAOZ_ASSETS_WATER_DOMAIN_VERSION 1u
#define KHAOZ_ASSETS_WATER_DOMAIN_MAX_BYTES 16777216u
#define KHAOZ_ASSETS_INTERIOR_FIELD_MAX_SIDE 4096u
#define KHAOZ_ASSETS_GROUND_MAX_LAYERS 64u
#define KHAOZ_ASSETS_GROUND_TILE_PARAMS_BYTES 2080u
#define KHAOZ_ASSETS_GROUND_RELIEF_PARAMS_BYTES 4144u
#define KHAOZ_ASSETS_GROUND_SPLAT_LAYERS 5u
#define KHAOZ_ASSETS_GROUND_SPLAT_PARAMS_BYTES 112u
#define KHAOZ_ASSETS_FOLIAGE_INSTANCE_BYTES 96u

enum khaoz_assets_kind {
    KHAOZ_ASSETS_TEXTURE = 1,
    KHAOZ_ASSETS_MATERIAL = 2,
    KHAOZ_ASSETS_MESH = 3,
    KHAOZ_ASSETS_SAMPLING_RETIREMENT = 4,
    KHAOZ_ASSETS_GRADE_LOOK = 5,
    KHAOZ_ASSETS_SKINNED_MESH = 6,
    KHAOZ_ASSETS_WATER_OPTICS = 7,
    KHAOZ_ASSETS_WATER_BATHYMETRY = 8,
    KHAOZ_ASSETS_WATER_SPECTRUM = 9,
    KHAOZ_ASSETS_INTERIOR_FIELD = 10,
    KHAOZ_ASSETS_TEXTURE_ARRAY = 11,
    KHAOZ_ASSETS_GROUND_MATERIAL = 12,
    KHAOZ_ASSETS_FOLIAGE_BATCH = 13,
    KHAOZ_ASSETS_TRANSFER = 14 /* The smaller levels of staged textures on their way through the GPU. */
};

enum khaoz_assets_field {
    KHAOZ_ASSETS_WIDTH = 1,
    KHAOZ_ASSETS_HEIGHT = 2,
    KHAOZ_ASSETS_FORMAT = 3,
    KHAOZ_ASSETS_MIP_POLICY = 4,
    KHAOZ_ASSETS_PIXELS = 5,
    KHAOZ_ASSETS_PIXEL_BYTES = 6,
    KHAOZ_ASSETS_ALPHA_CUTOFF = 7,
    KHAOZ_ASSETS_VERTEX_STRIDE = 8,
    KHAOZ_ASSETS_VERTEX_COUNT = 9,
    KHAOZ_ASSETS_VERTICES = 10,
    KHAOZ_ASSETS_VERTEX_BYTES = 11,
    KHAOZ_ASSETS_OUTLINE_STRIDE = 12,
    KHAOZ_ASSETS_OUTLINE_NORMALS = 13,
    KHAOZ_ASSETS_OUTLINE_BYTES = 14,
    KHAOZ_ASSETS_INDEX_FORMAT = 15,
    KHAOZ_ASSETS_INDEX_COUNT = 16,
    KHAOZ_ASSETS_INDICES = 17,
    KHAOZ_ASSETS_INDEX_BYTES = 18,
    KHAOZ_ASSETS_CALLER_KEY = 19,
    KHAOZ_ASSETS_EMISSIVE_FACTOR = 20,
    KHAOZ_ASSETS_BONE_COUNT = 21,
    KHAOZ_ASSETS_SOURCE = 22,
    KHAOZ_ASSETS_BOUNDS = 23,
    KHAOZ_ASSETS_MODE = 24,
    KHAOZ_ASSETS_CASCADE_COUNT = 25,
    KHAOZ_ASSETS_LAYER_COUNT = 26,
    KHAOZ_ASSETS_LEVEL_COUNT = 27,
    KHAOZ_ASSETS_SUPPLIED_LEVELS = 28,
    KHAOZ_ASSETS_IMAGE_COUNT = 29,
    KHAOZ_ASSETS_PARAMS = 30,
    KHAOZ_ASSETS_PARAMS_BYTES = 31,
    KHAOZ_ASSETS_SAMPLER_FILTER = 32,
    KHAOZ_ASSETS_PROGRAM = 33,
    KHAOZ_ASSETS_INSTANCES = 34,
    KHAOZ_ASSETS_INSTANCE_COUNT = 35,
    KHAOZ_ASSETS_INSTANCE_BYTES = 36,
    KHAOZ_ASSETS_PATCHES = 37,
    KHAOZ_ASSETS_PATCH_COUNT = 38,
    KHAOZ_ASSETS_PATCH_BYTES = 39,
    KHAOZ_ASSETS_PATCH_MESH = 40,
    KHAOZ_ASSETS_PATCH_RANGE = 41,
    KHAOZ_ASSETS_PATCH_VALUE = 42,
    KHAOZ_ASSETS_PATCH_FLAGS = 43,
    KHAOZ_ASSETS_RESERVED = 44,
    KHAOZ_ASSETS_FAMILY = 45,
    KHAOZ_ASSETS_SURFACE = 46,
    KHAOZ_ASSETS_KIND = 47,
    KHAOZ_ASSETS_STREAM = 48,
    KHAOZ_ASSETS_OFFSET = 49,
    KHAOZ_ASSETS_BYTES = 50,
    KHAOZ_ASSETS_BYTE_COUNT = 51,
    KHAOZ_ASSETS_REFERENCE = 52,
    KHAOZ_ASSETS_WATER_DOMAIN_BYTES = 53, /* Of a staged mesh. The call that attaches a domain names VERTEX_BYTES. */
    KHAOZ_ASSETS_FLAGS = 54,
    KHAOZ_ASSETS_ANCHOR = 55
};

/* All asset reasons set renderer, device and block_kind (khaoz_assets_kind, or 0 when unknown). */
enum khaoz_assets_reason {
    /* A staged asset is not finished. block_index is a khaoz_assets_stream, expected its bytes and actual those */
    /* written. Both are equal when only the smaller levels of a texture are missing. */
    KHAOZ_ASSETS_REASON_INCOMPLETE = 57,
    /* actual is the token of a transfer that was submitted before. */
    KHAOZ_ASSETS_REASON_SUBMITTED = 58,
    /* expected and actual are the required and supplied bytes (0 for a null descriptor). */
    KHAOZ_ASSETS_REASON_DESCRIPTOR_SIZE = 64,
    /* expected and actual are the supported and supplied versions. */
    KHAOZ_ASSETS_REASON_DESCRIPTOR_VERSION = 65,
    /* block_index is a khaoz_assets_field. expected and actual are the required and supplied values. */
    KHAOZ_ASSETS_REASON_DESCRIPTOR_FIELD = 66,
    /* actual is the supplied token and expected is the required khaoz_assets_kind (0 for release). */
    KHAOZ_ASSETS_REASON_STALE = 67,
    /* actual is the supplied token and expected is the required khaoz_assets_kind (0 for release). */
    KHAOZ_ASSETS_REASON_KIND = 68,
    /* actual is the supplied token and expected is the number of outstanding references. */
    KHAOZ_ASSETS_REASON_IN_USE = 69,
    /* The default model.rigid graphics program has no registration, or model.skinned has none for a skinned mesh. */
    KHAOZ_ASSETS_REASON_PROGRAM_REQUIRED = 70,
    /* The default model.rigid registration cannot provide the P1 set 0, or model.skinned its material set 1. */
    KHAOZ_ASSETS_REASON_PROGRAM_LAYOUT = 71,
    /* descriptor_value is the nested khaoz_gpu_reason, or 0 if the drain did not complete. */
    KHAOZ_ASSETS_REASON_GPU_FAILURE = 72,
    KHAOZ_ASSETS_REASON_HOST_ALLOCATION = 73,
    /* actual is the caller key already bound to a live asset of the same kind, or of a mesh with a water domain. */
    KHAOZ_ASSETS_REASON_DUPLICATE_KEY = 74
};

/* Descriptor storage and upload bytes are caller-owned and borrowed only for the create call. */
typedef struct khaoz_assets_texture_desc {
    uint32_t size;        /* sizeof(khaoz_assets_texture_desc), in bytes. */
    uint32_t version;     /* KHAOZ_ASSETS_DESCRIPTOR_VERSION. */
    uint32_t width;       /* Nonzero width in texels. */
    uint32_t height;      /* Nonzero height in texels. */
    uint32_t format;      /* KHAOZ_GPU_FORMAT_RGBA8_UNORM. */
    uint32_t level_count; /* 1 to the full chain length, including level zero. */
    const void* pixels;   /* Tightly packed row-major RGBA8 bytes for level zero. */
    uint32_t pixel_bytes; /* Exactly width times height times four. */
    uint32_t caller_key;  /* Nonzero scene texture slot. */
} khaoz_assets_texture_desc;

/* One packed RGBA8 image. */
typedef struct khaoz_assets_image {
    const void* pixels;   /* Tightly packed row-major texels. */
    uint32_t pixel_bytes; /* Exactly the width times the height of the image times four. */
    uint32_t reserved;    /* Zero. */
} khaoz_assets_image;

/* An array of images of one size. Its smaller levels come from the caller or from level zero on the GPU. */
typedef struct khaoz_assets_texture_array_desc {
    uint32_t size;                    /* sizeof(khaoz_assets_texture_array_desc), in bytes. */
    uint32_t version;                 /* KHAOZ_ASSETS_DESCRIPTOR_VERSION. */
    uint32_t width;                   /* Nonzero width of level zero in texels. */
    uint32_t height;                  /* Nonzero height of level zero in texels. */
    uint32_t format;                  /* KHAOZ_GPU_FORMAT_RGBA8_UNORM. */
    uint32_t layer_count;             /* Nonzero number of layers. */
    uint32_t level_count;             /* From 1 to the full chain of the longer side. */
    uint32_t supplied_levels;         /* level_count, or 1 to generate the smaller levels. */
    const khaoz_assets_image* images; /* The layers in turn, each with its supplied levels from the base down. */
    uint32_t image_count;             /* Exactly layer_count times supplied_levels. */
} khaoz_assets_texture_array_desc;

typedef struct khaoz_assets_grade_look_desc {
    uint32_t size;        /* sizeof(khaoz_assets_grade_look_desc), in bytes. */
    uint32_t version;     /* KHAOZ_ASSETS_DESCRIPTOR_VERSION. */
    uint64_t caller_key;  /* Nonzero facade identity used by frame packets. */
    const void* pixels;   /* Packed 256 by 128 RGBA binary16 atlas, in little-endian row order. */
    uint32_t pixel_bytes; /* KHAOZ_ASSETS_GRADE_ATLAS_BYTES. */
} khaoz_assets_grade_look_desc;

/* How a plane reads the texels of its optics field. */
enum khaoz_assets_water_optics_mode {
    KHAOZ_ASSETS_WATER_OPTICS_BILINEAR = 1, /* Signed bed depths on a regular lattice. */
    KHAOZ_ASSETS_WATER_OPTICS_TRIANGLES = 2 /* The producer's packed triangle atlas. */
};

typedef struct khaoz_assets_water_optics_desc {
    uint32_t size;        /* sizeof(khaoz_assets_water_optics_desc), in bytes. */
    uint32_t version;     /* KHAOZ_ASSETS_DESCRIPTOR_VERSION. */
    uint64_t caller_key;  /* Nonzero facade identity used by frame packets. */
    const void* pixels;   /* Packed rows of one little-endian binary32 per texel. */
    uint32_t pixel_bytes; /* Exactly width times height times four. */
    uint32_t width;       /* Texels, from 2 to KHAOZ_ASSETS_WATER_FIELD_MAX_SIDE. */
    uint32_t height;      /* Texels, from 2 to KHAOZ_ASSETS_WATER_FIELD_MAX_SIDE. */
    uint32_t mode;        /* khaoz_assets_water_optics_mode. */
} khaoz_assets_water_optics_desc;

typedef struct khaoz_assets_water_bathymetry_desc {
    uint32_t size;        /* sizeof(khaoz_assets_water_bathymetry_desc), in bytes. */
    uint32_t version;     /* KHAOZ_ASSETS_DESCRIPTOR_VERSION. */
    uint64_t caller_key;  /* Nonzero facade identity of one revision of one bathymetry. */
    const void* pixels;   /* Packed rows of little-endian RGBA binary16 texels, with metres of depth in red. */
    uint32_t pixel_bytes; /* Exactly resolution times resolution times eight. */
    uint32_t resolution;  /* Texels per side, from 2 to KHAOZ_ASSETS_WATER_FIELD_MAX_SIDE. */
} khaoz_assets_water_bathymetry_desc;

/* The waves of an FFT ocean at time zero, with what the water shader reads about each cascade. A lane past the */
/* cascade count is zero. */
typedef struct khaoz_assets_water_spectrum_desc {
    uint32_t size;          /* sizeof(khaoz_assets_water_spectrum_desc), in bytes. */
    uint32_t version;       /* KHAOZ_ASSETS_DESCRIPTOR_VERSION. */
    uint64_t caller_key;    /* Nonzero facade identity of one baked sea. */
    const void* pixels;     /* Cascade by cascade, packed rows of four little-endian binary32 per wave number: the */
                            /* amplitude and the conjugate of the amplitude of the opposite wave. */
    uint32_t pixel_bytes;   /* Exactly resolution times resolution times cascade_count times sixteen. */
    uint32_t resolution;    /* Wave numbers per axis: 32, 64, 128 or 256. */
    uint32_t cascade_count; /* From 1 to KHAOZ_ASSETS_WATER_SPECTRUM_MAX_CASCADES. */
    float tile_metres[3];   /* The period of each cascade. Positive. */
    float slope_variance[3];
    float mean_wave_number[3]; /* Weighted by energy, in radians per metre. */
    float significant_height;  /* Metres, over every cascade. */
} khaoz_assets_water_spectrum_desc;

/* The spans that an interior cut takes out of opted-in rigid geometry, one per cell of a square window. */
typedef struct khaoz_assets_interior_field_desc {
    uint32_t size;        /* sizeof(khaoz_assets_interior_field_desc), in bytes. */
    uint32_t version;     /* KHAOZ_ASSETS_DESCRIPTOR_VERSION. */
    uint64_t caller_key;  /* Nonzero facade identity used by frame packets. */
    const void* pixels;   /* Packed rows along +Z of one RGBA8 texel per cell along +X: the floor code in R and G and */
                          /* the top code in B and A, high byte first. A top at or below its floor cuts nothing. */
    uint32_t pixel_bytes; /* Exactly cells times cells times four. */
    uint32_t cells;       /* Cells per side, from 1 to KHAOZ_ASSETS_INTERIOR_FIELD_MAX_SIDE. */
} khaoz_assets_interior_field_desc;

enum khaoz_assets_foliage_patch_flags {
    KHAOZ_ASSETS_FOLIAGE_CASTS_SHADOWS = 1u << 0u,
    KHAOZ_ASSETS_FOLIAGE_CUSTOM_MOTION = 1u << 1u /* An instance moves by another profile than the default blade. */
};

/* One run of instances of one mesh in one cell of ground, ordered by thinning rank so a prefix is a density. */
typedef struct khaoz_assets_foliage_patch {
    uint64_t mesh_key;       /* The nonzero caller key of a mesh. A mesh that is not live draws nothing. */
    uint32_t first_instance; /* Where the run starts in the batch's instances. */
    uint32_t instance_count; /* Nonzero. The run ends within the batch. */
    float bounds_min[3];     /* The corners around every instance at rest, in the space of the instances. */
    float bounds_max[3];
    float root_min[2]; /* X and Z around every root. */
    float root_max[2];
    float max_height;  /* The tallest instance, in metres. */
    float lean_height; /* The largest maximum lean, shiver and wind scale, each times its instance's height. */
    float shiver_height;
    float wind_scale_height;
    uint32_t flags; /* khaoz_assets_foliage_patch_flags. */
    uint32_t reserved;
} khaoz_assets_foliage_patch;

enum khaoz_assets_foliage_flags {
    KHAOZ_ASSETS_FOLIAGE_ANCHORED = 1u << 0u /* The plants and the bounds of the patches are relative to the anchor. */
};

/* Placed foliage with everything its draws and shadows read. Neither the instances nor the patches are reordered. */
/* The casting patches ascend and share no instance. */
typedef struct khaoz_assets_foliage_batch_desc {
    uint32_t size;                             /* sizeof(khaoz_assets_foliage_batch_desc), in bytes. */
    uint32_t version;                          /* KHAOZ_ASSETS_DESCRIPTOR_VERSION. */
    uint64_t caller_key;                       /* Nonzero facade identity used by frame packets. */
    const void* instances;                     /* Packed little-endian float32: the row-major transform[16], the */
                                               /* thinning rank, the mesh's lowest Y, its inverse height, its alpha */
                                               /* cutoff and motion[4] (bend, maximum lean, wind scale, shiver). */
    const khaoz_assets_foliage_patch* patches; /* Packed patches. */
    uint32_t instance_count;                   /* Nonzero. */
    uint32_t instance_bytes;                   /* instance_count times KHAOZ_ASSETS_FOLIAGE_INSTANCE_BYTES. */
    uint32_t patch_count;                      /* Nonzero. */
    uint32_t patch_bytes;                      /* patch_count times sizeof(khaoz_assets_foliage_patch). */
    uint32_t flags;                            /* khaoz_assets_foliage_flags. */
    uint32_t reserved;
    int64_t anchor[3]; /* Where an anchored batch stands, in whole metres. Zero for any other. */
} khaoz_assets_foliage_batch_desc;

typedef struct khaoz_assets_material_desc {
    uint32_t size;                         /* sizeof(khaoz_assets_material_desc), in bytes. */
    uint32_t version;                      /* KHAOZ_ASSETS_DESCRIPTOR_VERSION. */
    khaoz_render_resource_token albedo;    /* This renderer's texture token, or zero for white and linear sampling. */
    float alpha_cutoff;                    /* Finite and nonnegative. Above one discards every texel. */
    float emissive_factor[3];              /* Finite linear RGB. A zero factor uses the shared zero block. */
    khaoz_render_resource_token normal;    /* Texture token or zero for a flat tangent-space normal. */
    khaoz_render_resource_token roughness; /* Texture token or zero for zero roughness. */
    khaoz_render_resource_token emissive;  /* Texture token or zero for white. */
} khaoz_assets_material_desc;

/* What draws a mesh in the opaque pass. */
enum khaoz_assets_program {
    KHAOZ_ASSETS_PROGRAM_MODEL = 0, /* The rigid programs, with the four maps of a material. */
    KHAOZ_ASSETS_PROGRAM_GROUND_TILE = 1,
    KHAOZ_ASSETS_PROGRAM_GROUND_RELIEF = 2,
    KHAOZ_ASSETS_PROGRAM_GROUND_RELIEF_HEX = 3,
    KHAOZ_ASSETS_PROGRAM_GROUND_SPLAT = 4 /* Terrain, which casts shadows only when the scene lets it. */
};

/* Which ground programs a material serves. It decides the arrays, the size of the params and the binding sets. */
enum khaoz_assets_ground_family {
    KHAOZ_ASSETS_FAMILY_TILE = 1,   /* GROUND_TILE alone: albedo and GROUND_TILE_PARAMS_BYTES. */
    KHAOZ_ASSETS_FAMILY_RELIEF = 2, /* All three tile programs: albedo, surface and GROUND_RELIEF_PARAMS_BYTES. */
    KHAOZ_ASSETS_FAMILY_SPLAT = 3   /* GROUND_SPLAT alone: albedo, normals and GROUND_SPLAT_PARAMS_BYTES. */
};

/* What the ground programs read besides a mesh. A vertex names its layers by number, or carries splat weights. */
typedef struct khaoz_assets_ground_material_desc {
    uint32_t size;                       /* sizeof(khaoz_assets_ground_material_desc), in bytes. */
    uint32_t version;                    /* KHAOZ_ASSETS_DESCRIPTOR_VERSION. */
    uint64_t caller_key;                 /* Nonzero facade identity. */
    uint32_t family;                     /* khaoz_assets_ground_family. */
    uint32_t reserved;                   /* Zero. */
    khaoz_render_resource_token albedo;  /* Up to GROUND_MAX_LAYERS layers, or exactly GROUND_SPLAT_LAYERS. */
    khaoz_render_resource_token surface; /* The second texture array of a family that reads two, otherwise zero. */
    const void* params;                  /* The finished uniform block of the programs. Only its size is checked. */
    uint32_t params_bytes;               /* Exactly the size of the family. */
    uint32_t sampler_filter;             /* khaoz_gpu_sampler_filter. The addresses always wrap. */
    uint32_t max_anisotropy;             /* Read by the anisotropic filter. */
    int32_t mip_lod_bias;                /* Whole levels added to the computed one. Metal has no such bias. */
} khaoz_assets_ground_material_desc;

/* Each model vertex is float32 position[3], normal[3], color[4], UV[2] and tangent[4], in that order. */
/* Each outline vertex is a float32 normal[3]. Floats and indices are little-endian. */
typedef struct khaoz_assets_mesh_desc {
    uint32_t size;                        /* sizeof(khaoz_assets_mesh_desc), in bytes. */
    uint32_t version;                     /* KHAOZ_ASSETS_DESCRIPTOR_VERSION. */
    khaoz_render_resource_token material; /* A material, or a ground material or zero for a ground program. */
    uint64_t caller_key;                  /* A nonzero renderer-independent identity used by frame packets. */
    uint32_t vertex_count;                /* Nonzero element count in both vertex streams. */
    uint32_t vertex_stride;               /* 64 bytes per model vertex. */
    const void* vertices;                 /* The packed model vertex stream. */
    uint32_t vertex_bytes;                /* Exactly vertex_count times vertex_stride. */
    uint32_t outline_stride;              /* 12 bytes per outline normal. */
    const void* outline_normals;          /* One packed outline normal in the same order as each model vertex. */
    uint32_t outline_bytes;               /* Exactly vertex_count times outline_stride. */
    uint32_t index_count;                 /* Nonzero number of indices. */
    const void* indices;                  /* The packed unsigned index stream. */
    uint32_t index_bytes;                 /* Exactly index_count times the format's index width in bytes. */
    uint32_t index_format;                /* khaoz_gpu_index_format selects 2-byte or 4-byte indices. */
    uint32_t program;                     /* khaoz_assets_program. */
    uint32_t reserved;                    /* Zero. */
} khaoz_assets_mesh_desc;

/* Each rest vertex is float32 position[3], normal[3], color[4], UV[2], bone index[4], bone weight[4] and tangent[4], */
/* in that order. A view draws over the loaded mesh in source with its own material, indices and bounds. Without */
/* vertices it shares the source's. */
typedef struct khaoz_assets_skinned_mesh_desc {
    uint32_t size;                        /* sizeof(khaoz_assets_skinned_mesh_desc), in bytes. */
    uint32_t version;                     /* KHAOZ_ASSETS_DESCRIPTOR_VERSION. */
    khaoz_render_resource_token material; /* A live material token from this renderer. */
    khaoz_render_resource_token source;   /* Zero for a loaded mesh, or a live skinned mesh that is not a view. */
    uint64_t caller_key;                  /* A nonzero identity used by skinned packet rows, apart from rigid keys. */
    const void* vertices;                 /* The packed rest vertex stream. Null only for a view. */
    uint32_t vertex_count;                /* Nonzero, or zero without vertices. */
    uint32_t vertex_stride;               /* 96 bytes per rest vertex, or zero without vertices. */
    uint32_t vertex_bytes;                /* Exactly vertex_count times vertex_stride. */
    uint32_t bone_count;                  /* Matrices in one pose of the mesh. A view repeats its source's. */
    const void* indices;                  /* The packed unsigned index stream. */
    uint32_t index_count;                 /* Nonzero number of indices. */
    uint32_t index_bytes;                 /* Exactly index_count times the format's index width in bytes. */
    uint32_t index_format;                /* khaoz_gpu_index_format selects 2-byte or 4-byte indices. */
    float bounds[4];                      /* Rest-pose sphere as center and radius, without a pose margin. */
    uint32_t reserved;
} khaoz_assets_skinned_mesh_desc;

/* The bytes of an asset that is made over many frames. */
enum khaoz_assets_stream {
    KHAOZ_ASSETS_STREAM_VERTICES = 1,        /* A mesh: vertex_bytes. */
    KHAOZ_ASSETS_STREAM_OUTLINE_NORMALS = 2, /* A mesh: outline_bytes. */
    KHAOZ_ASSETS_STREAM_INDICES = 3,         /* A mesh: index_bytes. */
    KHAOZ_ASSETS_STREAM_WATER_DOMAIN = 4,    /* A mesh that was begun with water_domain_bytes. */
    /* A material that glows: emissive_factor and a zero, as float32. A ground material: params_bytes. */
    KHAOZ_ASSETS_STREAM_PARAMS = 5,
    /* A texture: pixel_bytes of level zero. A texture array: its layers in turn, each with every level from the base */
    /* down. */
    KHAOZ_ASSETS_STREAM_TEXELS = 6,
    KHAOZ_ASSETS_STREAM_INSTANCES = 7 /* A foliage batch: instance_bytes. */
};

/* An asset whose bytes come later. The descriptor of its kind is the one of its create call with null streams, and */
/* a zero caller_key and zero references, which come with the publication. A transfer has no descriptor. The caller */
/* supplies every level of a texture array. */
typedef struct khaoz_assets_staged_desc {
    uint32_t size;    /* sizeof(khaoz_assets_staged_desc), in bytes. */
    uint32_t version; /* KHAOZ_ASSETS_DESCRIPTOR_VERSION. */
    uint32_t kind;    /* TEXTURE, MATERIAL, MESH, TEXTURE_ARRAY, GROUND_MATERIAL, FOLIAGE_BATCH or TRANSFER. */
    uint32_t water_domain_bytes; /* The size of the water domain of a mesh, or zero. */
    const khaoz_assets_texture_desc* texture;
    const khaoz_assets_material_desc* material;
    const khaoz_assets_mesh_desc* mesh;
    const khaoz_assets_texture_array_desc* texture_array;
    const khaoz_assets_ground_material_desc* ground_material;
    const khaoz_assets_foliage_batch_desc* foliage_batch; /* Its patches are copied at once. */
} khaoz_assets_staged_desc;

/* The next bytes of one stream. They are borrowed only for the call. */
typedef struct khaoz_assets_write_desc {
    uint32_t size;       /* sizeof(khaoz_assets_write_desc), in bytes. */
    uint32_t version;    /* KHAOZ_ASSETS_DESCRIPTOR_VERSION. */
    uint32_t stream;     /* khaoz_assets_stream. */
    uint32_t byte_count; /* Nonzero, and a multiple of four unless it ends the stream. */
    uint64_t offset;     /* The bytes of the stream written before. */
    const void* bytes;
} khaoz_assets_write_desc;

/* What a finished asset is named by and what it refers to. */
typedef struct khaoz_assets_publish_desc {
    uint32_t size;                             /* sizeof(khaoz_assets_publish_desc), in bytes. */
    uint32_t version;                          /* KHAOZ_ASSETS_DESCRIPTOR_VERSION. */
    uint64_t caller_key;                       /* The nonzero identity of the asset, or zero for a material that */
                                               /* is no ground material. */
    khaoz_render_resource_token references[4]; /* The material of a mesh, the albedo, normal, roughness and */
                                               /* emissive textures of a material, or the albedo and surface of a */
                                               /* ground material. Zero past them. */
} khaoz_assets_publish_desc;

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_texture_create(khaoz_renderer_token renderer,
                                                              const khaoz_assets_texture_desc* desc,
                                                              khaoz_render_resource_token* texture,
                                                              khaoz_render_refusal* refusal);

/* Stops packet lookup immediately. Release the token separately once its users have retired. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_texture_unpublish(khaoz_renderer_token renderer,
                                                                 khaoz_render_resource_token texture,
                                                                 khaoz_render_refusal* refusal);

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_material_create(khaoz_renderer_token renderer,
                                                               const khaoz_assets_material_desc* desc,
                                                               khaoz_render_resource_token* material,
                                                               khaoz_render_refusal* refusal);

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_mesh_create(khaoz_renderer_token renderer,
                                                           const khaoz_assets_mesh_desc* desc,
                                                           khaoz_render_resource_token* mesh,
                                                           khaoz_render_refusal* refusal);

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_skinned_mesh_create(khaoz_renderer_token renderer,
                                                                   const khaoz_assets_skinned_mesh_desc* desc,
                                                                   khaoz_render_resource_token* mesh,
                                                                   khaoz_render_refusal* refusal);

/* Replace the rest-pose sphere the next prepare culls with. A caller that grows a source also updates its views. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_skinned_mesh_set_bounds(khaoz_renderer_token renderer,
                                                                       khaoz_render_resource_token mesh,
                                                                       const float bounds[4],
                                                                       khaoz_render_refusal* refusal);

/* Rebind textured materials to clamp(requested, 1, 16). Release retired after the last old reader completes. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_set_anisotropy(khaoz_renderer_token renderer, int32_t requested,
                                                              khaoz_render_resource_token* retired,
                                                              khaoz_render_refusal* refusal);

/* Remove the packet lookup of a rigid or skinned mesh immediately. It and its dependencies stay alive until release. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_mesh_unpublish(khaoz_renderer_token renderer,
                                                              khaoz_render_resource_token mesh,
                                                              khaoz_render_refusal* refusal);

/* Give a rigid mesh the area its bounded water covers. The mesh takes one and drops it with its release. */
/* The domain is a little-endian float32 vec4 (KHAOZ_ASSETS_WATER_DOMAIN_VERSION, the triangle count, 0, 0) and three */
/* vec4 (x, z, 0, 0) per triangle in mesh space. A refusal names VERTICES without bytes, VERTEX_BYTES for their size, */
/* FORMAT for the header and VERTEX_COUNT for the triangle count. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_mesh_attach_water_domain(khaoz_renderer_token renderer,
                                                                        khaoz_render_resource_token mesh,
                                                                        const void* domain, uint32_t domain_bytes,
                                                                        khaoz_render_refusal* refusal);

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_grade_look_create(khaoz_renderer_token renderer,
                                                                 const khaoz_assets_grade_look_desc* desc,
                                                                 khaoz_render_resource_token* look,
                                                                 khaoz_render_refusal* refusal);

/* Remove the packet lookup immediately and retain the GPU texture until release. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_grade_look_unpublish(khaoz_renderer_token renderer,
                                                                    khaoz_render_resource_token look,
                                                                    khaoz_render_refusal* refusal);

/* Synchronous readback of a live asset into exactly KHAOZ_ASSETS_GRADE_ATLAS_BYTES. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_grade_look_read_atlas(khaoz_renderer_token renderer,
                                                                     khaoz_render_resource_token look, void* pixels,
                                                                     uint32_t pixel_bytes,
                                                                     khaoz_render_refusal* refusal);

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_water_optics_create(khaoz_renderer_token renderer,
                                                                   const khaoz_assets_water_optics_desc* desc,
                                                                   khaoz_render_resource_token* field,
                                                                   khaoz_render_refusal* refusal);

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_water_bathymetry_create(khaoz_renderer_token renderer,
                                                                       const khaoz_assets_water_bathymetry_desc* desc,
                                                                       khaoz_render_resource_token* field,
                                                                       khaoz_render_refusal* refusal);

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_water_spectrum_create(khaoz_renderer_token renderer,
                                                                     const khaoz_assets_water_spectrum_desc* desc,
                                                                     khaoz_render_resource_token* field,
                                                                     khaoz_render_refusal* refusal);

/* Remove the packet lookup of an optics field, a bathymetry or a spectrum immediately and retain its texels until */
/* release. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_water_field_unpublish(khaoz_renderer_token renderer,
                                                                     khaoz_render_resource_token field,
                                                                     khaoz_render_refusal* refusal);

/* Synchronous readback of a live optics field, bathymetry or spectrum into exactly the bytes it was created from. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_water_field_read(khaoz_renderer_token renderer,
                                                                khaoz_render_resource_token field, void* pixels,
                                                                uint32_t pixel_bytes, khaoz_render_refusal* refusal);

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_interior_field_create(khaoz_renderer_token renderer,
                                                                     const khaoz_assets_interior_field_desc* desc,
                                                                     khaoz_render_resource_token* field,
                                                                     khaoz_render_refusal* refusal);

/* Remove the packet lookup immediately and retain the texels until release. Record a view without the field before */
/* its release: until the next successful record a new material or shadow layout is refused. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_interior_field_unpublish(khaoz_renderer_token renderer,
                                                                        khaoz_render_resource_token field,
                                                                        khaoz_render_refusal* refusal);

/* Synchronous readback of a live field into exactly the bytes it was created from. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_interior_field_read(khaoz_renderer_token renderer,
                                                                   khaoz_render_resource_token field, void* pixels,
                                                                   uint32_t pixel_bytes, khaoz_render_refusal* refusal);

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_texture_array_create(khaoz_renderer_token renderer,
                                                                    const khaoz_assets_texture_array_desc* desc,
                                                                    khaoz_render_resource_token* array,
                                                                    khaoz_render_refusal* refusal);

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_ground_material_create(khaoz_renderer_token renderer,
                                                                      const khaoz_assets_ground_material_desc* desc,
                                                                      khaoz_render_resource_token* material,
                                                                      khaoz_render_refusal* refusal);

/* Take the material from its meshes and keep it until release. They still cast shadows and draw nothing else. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_ground_material_unpublish(khaoz_renderer_token renderer,
                                                                         khaoz_render_resource_token material,
                                                                         khaoz_render_refusal* refusal);

/* Synchronous readback of a live texture array, layer by layer and each from its base level down, or of the params */
/* of a live ground material. The size has to be exact. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_ground_read(khaoz_renderer_token renderer,
                                                           khaoz_render_resource_token asset, void* bytes,
                                                           uint32_t byte_count, khaoz_render_refusal* refusal);

/* Synchronous readback of one level of one layer of a live texture array, as packed RGBA8 rows. A refusal names */
/* LEVEL_COUNT or LAYER_COUNT for a number past the end. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_texture_array_read_level(khaoz_renderer_token renderer,
                                                                        khaoz_render_resource_token array,
                                                                        uint32_t level, uint32_t layer, void* pixels,
                                                                        uint32_t pixel_bytes,
                                                                        khaoz_render_refusal* refusal);

/* Every float of an instance and a patch is finite. A refusal of one names INSTANCES or PATCH_VALUE and its bits. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_foliage_batch_create(khaoz_renderer_token renderer,
                                                                    const khaoz_assets_foliage_batch_desc* desc,
                                                                    khaoz_render_resource_token* batch,
                                                                    khaoz_render_refusal* refusal);

/* Remove the packet lookup immediately and retain the instances until release. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_foliage_batch_unpublish(khaoz_renderer_token renderer,
                                                                       khaoz_render_resource_token batch,
                                                                       khaoz_render_refusal* refusal);

/* Start an asset whose bytes come in later calls. Nothing draws it or refers to it before it is finished. A mesh, a */
/* material of either kind and a foliage batch finish with their publication. A texture array finishes with its last */
/* texel. So does a texture without smaller levels, and any other one with the submission of them. It is then an */
/* ordinary texture. khaoz_assets_release cancels an asset at any point. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_staged_begin(khaoz_renderer_token renderer,
                                                            const khaoz_assets_staged_desc* desc,
                                                            khaoz_render_resource_token* asset,
                                                            khaoz_render_refusal* refusal);

/* Write the next bytes of one stream. A refused call leaves the stream as it was. A finished asset is stale here. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_staged_write(khaoz_renderer_token renderer,
                                                            khaoz_render_resource_token asset,
                                                            const khaoz_assets_write_desc* range,
                                                            khaoz_render_refusal* refusal);

/* Generate the smaller levels of these written textures and signal the transfer. A transfer is submitted once. Each */
/* texture and the transfer stay until the GPU is done with them. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_staged_submit(khaoz_renderer_token renderer,
                                                             khaoz_render_resource_token transfer,
                                                             const khaoz_render_resource_token* textures,
                                                             uint32_t texture_count, khaoz_render_refusal* refusal);

/* Set ready to one once the GPU finished a submitted transfer. It never waits. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_staged_ready(khaoz_renderer_token renderer,
                                                            khaoz_render_resource_token transfer, uint32_t* ready,
                                                            khaoz_render_refusal* refusal);

/* Turn a written asset with a publication into an ordinary one under the same token. A refused one stays staged. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_staged_publish(khaoz_renderer_token renderer,
                                                              khaoz_render_resource_token asset,
                                                              const khaoz_assets_publish_desc* desc,
                                                              khaoz_render_refusal* refusal);

/* Synchronous readback of one stream of a live rigid mesh, of the INSTANCES of a published foliage batch, or of the */
/* TEXELS of a live texture from its base level down. The size has to be exact. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_stream_read(khaoz_renderer_token renderer,
                                                           khaoz_render_resource_token asset, uint32_t stream,
                                                           void* bytes, uint32_t byte_count,
                                                           khaoz_render_refusal* refusal);

/* The host proves GPU completion before release. */
/* Release views before their source, meshes before their materials and materials before their textures. A ground */
/* material may go before its meshes. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_release(khaoz_renderer_token renderer,
                                                       khaoz_render_resource_token resource,
                                                       khaoz_render_refusal* refusal);

typedef struct khaoz_assets_outline_part {
    const void* vertices; /* Position XYZ and normal XYZ as the first six floats of each vertex. */
    uint64_t vertex_bytes;
    uint32_t vertex_count;
    uint32_t vertex_stride;
    const uint32_t* indices;
    uint64_t index_bytes;
    uint32_t index_count;
    float* normals; /* Three floats per vertex, tightly packed. */
    uint64_t normal_bytes;
} khaoz_assets_outline_part;

typedef struct khaoz_assets_outline_desc {
    uint32_t size;
    uint32_t version;
    const khaoz_assets_outline_part* parts;
    uint32_t part_count;
} khaoz_assets_outline_desc;

/* Synchronous CPU operation. Parts share exact-position groups. Incomplete or out-of-range triangles are skipped. */
/* Byte lengths must match the streams. Output spans must be disjoint from each other and from the inputs. */
/* No output is written on refusal. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_assets_outline_normals(const khaoz_assets_outline_desc* desc);

#ifdef __cplusplus
}
#endif

#endif
