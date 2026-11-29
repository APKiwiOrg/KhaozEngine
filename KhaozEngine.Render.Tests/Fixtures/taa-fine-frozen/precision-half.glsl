#extension GL_EXT_control_flow_attributes : require
#extension GL_EXT_shader_explicit_arithmetic_types_float16 : require
#define afloat float16_t
#define avec3 f16vec3
#define avec4 f16vec4
#define toAfloat(v) float16_t(v)
#define toAvec3(v) f16vec3(v)
#define toAvec4(v) f16vec4(v)
#define toFloat(v) float(v)
#define toVec3(v) vec3(v)
// The largest finite half float, which every value the 3x3 gathers lies within.
#define TemporalRangeLimit 65504.0
