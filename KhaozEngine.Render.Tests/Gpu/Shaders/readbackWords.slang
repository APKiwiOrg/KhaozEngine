[[vk::binding(0, 0)]] RWByteAddressBuffer WordBuf;

#ifndef READBACK_WORD_BASE
#define READBACK_WORD_BASE 0u
#endif

[shader("compute")]
[numthreads(1, 1, 1)]
void computeMain()
{
    WordBuf.Store(0, READBACK_WORD_BASE + 7u);
    WordBuf.Store(4, READBACK_WORD_BASE + 11u);
    WordBuf.Store(8, READBACK_WORD_BASE + 13u);
    WordBuf.Store(12, READBACK_WORD_BASE + 17u);
}
