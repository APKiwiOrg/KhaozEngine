import khaoz.coverageCarryArithmetic;
import khaoz.coverageCarryScalar;

[[vk::binding(0, 0)]] ByteAddressBuffer InputBuf;
[[vk::binding(1, 0)]] RWByteAddressBuffer ResultBuf;

[shader("compute")]
[numthreads(64, 1, 1)]
void computeMain(uint3 threadId : SV_DispatchThreadID) {
    if (threadId.x != 0u) return;
    ResultBuf.Store((0) * 4u, asuint(covRead(InputBuf.Load((0) * 4u))));
    ResultBuf.Store((1) * 4u, asuint(covRead(InputBuf.Load((1) * 4u))));
    ResultBuf.Store((2) * 4u, asuint(covRead(InputBuf.Load((2) * 4u))));
    ResultBuf.Store((3) * 4u, asuint(covMul(asfloat(InputBuf.Load((0) * 4u)),asfloat(InputBuf.Load((3) * 4u)))));
    ResultBuf.Store((4) * 4u, asuint(covMul(asfloat(InputBuf.Load((4) * 4u)),asfloat(InputBuf.Load((5) * 4u)))));
    ResultBuf.Store((5) * 4u, asuint(covSub(asfloat(InputBuf.Load((6) * 4u)),covMul(asfloat(InputBuf.Load((7) * 4u)),asfloat(InputBuf.Load((7) * 4u))))));
    uint iterations;
    ResultBuf.Store((6) * 4u, covRoundOperation(asfloat(InputBuf.Load((8) * 4u)),asfloat(InputBuf.Load((9) * 4u)),false,false,0u,iterations));
    ResultBuf.Store((7) * 4u, covRoundOperation(asfloat(InputBuf.Load((3) * 4u)),0.0,true,false,0u,iterations));
}
