[[vk::binding(0, 0)]] RWByteAddressBuffer WordBuf;

[shader("compute")]
[numthreads(1, 1, 1)]
void computeMain()
{
    WordBuf.Store(0, 7u);
    WordBuf.Store(4, 11u);
    WordBuf.Store(8, 13u);
    WordBuf.Store(12, 17u);
}
