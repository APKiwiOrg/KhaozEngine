uint covNormalWork(uint w, uint triangle) { return covRow(w,42u)+triangle*46u; }
bool covMoved(uint w, uint vertex) {
    return covWorkWord(covRow(w,44u)+vertex) != 0u;
}
float3 covCombine(float3 a, float x, float3 b, float y, float3 c, float z) {
    float3 result = covNativeAdd(covNativeAdd(covNativeMul(a, x), covNativeMul(b, y)), covNativeMul(c, z)); return result;
}
