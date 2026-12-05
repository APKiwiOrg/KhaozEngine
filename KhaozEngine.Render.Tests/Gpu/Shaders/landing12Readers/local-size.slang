[shader("compute")]
#ifdef SIZE_X
[numthreads(SIZE_X, SIZE_Y, SIZE_Z)]
#endif
void computeMain() {}
