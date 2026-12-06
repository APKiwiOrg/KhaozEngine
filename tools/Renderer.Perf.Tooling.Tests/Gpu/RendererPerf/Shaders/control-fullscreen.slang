import control_vertex;

[shader("vertex")]
float4 controlVertex(uint vertexId : SV_VertexID) : SV_Position
{
    uint i = controlVertexIndex(vertexId);
    float2 corners = float2(float((i << 1u) & 2u), float(i & 2u));
    return float4(corners * 2.0f - 1.0f, 0.0f, 1.0f);
}

struct ControlTargets
{
    float4 colour : SV_Target0;
    float4 normal : SV_Target1;
    float depth : SV_Target2;
    float2 motion : SV_Target3;
};

[shader("fragment")]
ControlTargets controlFragment()
{
    ControlTargets targets;
    targets.colour = float4(0.25f, 0.5f, 0.75f, 0.5f);
    targets.normal = float4(0.25f, 0.5f, 0.75f, 1.0f);
    targets.depth = 0.5f;
    targets.motion = float2(0.125f, 0.25f);
    return targets;
}
