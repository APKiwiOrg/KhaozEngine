#ifndef WORKGROUP_Y
#define WORKGROUP_Y 4
#endif
#ifndef WORKGROUP_Z
#define WORKGROUP_Z 2
#endif

#if defined(COMPUTE_UNIFORM)
struct Uniform
{
    float4 value;
};

[[vk::binding(0, 0)]] ConstantBuffer<Uniform> U;
#endif

[shader("compute")]
[numthreads(8, WORKGROUP_Y, WORKGROUP_Z)]
void computeMain()
{
}
