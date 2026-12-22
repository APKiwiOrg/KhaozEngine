[[vk::binding(0, 0)]] RWByteAddressBuffer Witness;

[shader("compute")]
[numthreads(1, 1, 1)]
void computeMain() {
    Witness.Store(0, 17u);
}
