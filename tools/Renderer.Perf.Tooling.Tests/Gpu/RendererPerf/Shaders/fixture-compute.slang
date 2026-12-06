#ifdef HAS_UNIFORM
struct FixtureParams
{
    float4 value;
};
[[vk::binding(0, 0)]] ConstantBuffer<FixtureParams> Params;
#endif

[shader("compute")]
[numthreads(GROUP_X, GROUP_Y, GROUP_Z)]
void fixtureCompute()
{
}

#ifdef HAS_UNIFORM
#define FIXTURE_OPERATION(entry) [shader("compute")] [numthreads(GROUP_X, GROUP_Y, GROUP_Z)] void entry() {}
FIXTURE_OPERATION(fixtureComputeOperation0)
FIXTURE_OPERATION(fixtureComputeOperation1)
FIXTURE_OPERATION(fixtureComputeOperation2)
FIXTURE_OPERATION(fixtureComputeOperation3)
FIXTURE_OPERATION(fixtureComputeOperation4)
FIXTURE_OPERATION(fixtureComputeOperation5)
FIXTURE_OPERATION(fixtureComputeOperation6)
FIXTURE_OPERATION(fixtureComputeOperation7)
FIXTURE_OPERATION(fixtureComputeOperation8)
#endif
