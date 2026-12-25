#pragma once

// The runtime calls behind @autoreleasepool. NS::AutoreleasePool allocates an object and sends messages for each scope.
// https://clang.llvm.org/docs/AutomaticReferenceCounting.html#runtime-support
extern "C" void* objc_autoreleasePoolPush();
extern "C" void objc_autoreleasePoolPop(void* pool);

namespace khaoz::metal {

class autorelease_scope {
  public:
    autorelease_scope() : pool_(objc_autoreleasePoolPush()) {}
    ~autorelease_scope() { objc_autoreleasePoolPop(pool_); }
    autorelease_scope(const autorelease_scope&) = delete;
    autorelease_scope& operator=(const autorelease_scope&) = delete;

  private:
    void* pool_;
};

} // namespace khaoz::metal
