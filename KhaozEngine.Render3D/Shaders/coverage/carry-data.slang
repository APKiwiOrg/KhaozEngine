static uint carryInvocation;

uint covStaticWord(uint word) { return CovStaticBuf.Load(word * 4u); }
uint covFrameWord(uint word) { return CovFrameBuf.Load(word * 4u); }
uint covWorkWord(uint word) { return CovWorkBuf.Load(word * 4u); }
uint covResultWord(uint word) { return CovResultsBuf.Load(word * 4u); }
void covStoreWork(uint word, uint value) { CovWorkBuf.Store(word * 4u, value); }

uint carryStride() { return covFrameWord(CARRY_STRIDE_WORD); }
uint carryActor() { return carryInvocation/carryStride(); }
uint carryIndex() { return carryInvocation%carryStride(); }
uint covFrame() { return covFrameWord(5u+carryActor()); }
uint covTable(uint host, uint pair) { return host+covStaticWord(host+pair); }
uint covRow(uint work, uint pair) { return work+covWorkWord(work+pair); }
float3 covWork3(uint start) {
    return float3(covRead(covWorkWord(start)),covRead(covWorkWord(start+1u)),covRead(covWorkWord(start+2u)));
}
void covWrite3(uint start, float3 value) {
    covStoreWork(start, asuint(covF(value.x)));
    covStoreWork(start+1u, asuint(covF(value.y)));
    covStoreWork(start+2u, asuint(covF(value.z)));
}
bool covCompletedFailure() { return covResultWord(covFrameWord(covFrame()+4u)+6u) != 0u; }
uint covCommands(uint f) { return f+16u+covFrameWord(f+11u)*16u; }
uint covCommand(uint f, uint slot) { return covCommands(f)+slot*8u; }
int covRegionSlot(uint f, int region) {
    return region < 0 ? -1 : int(covFrameWord(covCommands(f)+32u+uint(region)));
}
uint covVertex(uint h, uint v) { return covTable(h,12u)+v*10u; }
float3 covStaticDirection3(uint start) {
    return float3(asfloat(covStaticWord(start)),asfloat(covStaticWord(start+1u)),asfloat(covStaticWord(start+2u)));
}
float3 covAuthoredDirection(uint h, uint vertex, bool tangent) {
    uint r = covVertex(h,vertex); int original = int(covStaticWord(r+1u));
    uint source = original >= 0 ? uint(original) : covStaticWord(covTable(h,16u)+covStaticWord(r)*8u+5u);
    return covStaticDirection3(covTable(h,8u)+source*20u+(tangent ? 12u : 3u));
}
float3 covRecess(uint command) {
    return float3(covRead(covFrameWord(command)),covRead(covFrameWord(command+1u)),covRead(covFrameWord(command+2u)));
}
float3 covMove(float3 before, float full, float3 recess) {
    return float3(covSub(before.x,covMul(full,recess.x)),covSub(before.y,covMul(full,recess.y)),covSub(before.z,covMul(full,recess.z)));
}
