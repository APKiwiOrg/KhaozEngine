// A driver in front of the real one that writes down who creates and destroys what. It never changes a result, except
// for the one destroy that COUNT_PLANT names, which it drops before counting it.
#define _GNU_SOURCE
#define VK_NO_PROTOTYPES
#include <dlfcn.h>
#include <execinfo.h>
#include <fcntl.h>
#include <pthread.h>
#include <stdarg.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>
#include <vulkan/vulkan_core.h>

enum { MAX_FRAMES = 24, MAX_LINE = 1 << 20 };

typedef struct {
    int id, owner, pool, alive, depth;
    char kind[48], command[64], maker[16];
    uint64_t handle, physical;
    int submits, submits_since_idle, made, gone;
    void *frames[MAX_FRAMES];
} object;

static object *objects;
static int object_count, object_room, planted, problems;
static struct { uint64_t handle; int owner; } links[512];
static int link_count;
static pthread_mutex_t gate = PTHREAD_MUTEX_INITIALIZER;
static char line[MAX_LINE];

static void *driver(const char *name) {
    static void *library;
    if (library == NULL)
        library = dlopen(getenv("COUNT_REAL_DRIVER"), RTLD_NOW | RTLD_LOCAL);
    return library != NULL ? dlsym(library, name) : NULL;
}

static void put(size_t *used, const char *format, ...) {
    va_list values;
    va_start(values, format);
    const int added = vsnprintf(line + *used, MAX_LINE - *used, format, values);
    va_end(values);
    if (added > 0 && *used + (size_t)added < MAX_LINE)
        *used += (size_t)added;
}

static void flush(size_t used) {
    const char *path = getenv("COUNT_LOG");
    const int file = path != NULL ? open(path, O_WRONLY | O_CREAT | O_APPEND, 0644) : -1;
    if (file < 0)
        return;
    line[used++] = '\n';
    if (write(file, line, used) < 0)
        problems++;
    close(file);
}

static void put_frames(size_t *used, void *const *frames, int depth) {
    put(used, "[");
    for (int i = 0; i < depth; ++i) {
        Dl_info where = {0};
        const int known = dladdr(frames[i], &where) != 0 && where.dli_fname != NULL;
        const char *file = known ? strrchr(where.dli_fname, '/') : NULL;
        put(used, "%s\"%s+0x%lx\"", i != 0 ? "," : "", known ? (file != NULL ? file + 1 : where.dli_fname) : "?",
            known ? (unsigned long)((char *)frames[i] - (char *)where.dli_fbase) : 0ul);
    }
    put(used, "]");
}

static const char *caller(void *const *frames, int depth) {
    for (int i = 0; i < depth; ++i) {
        Dl_info where = {0};
        if (dladdr(frames[i], &where) != 0 && where.dli_fname != NULL && strstr(where.dli_fname, "libkhaoz_native.so"))
            return "cpp";
    }
    return "managed";
}

// All of the following run under the gate.
static object *find(const char *kind, uint64_t handle, int owner) {
    for (int i = object_count - 1; i >= 0; --i)
        if (objects[i].alive && objects[i].handle == handle && strcmp(objects[i].kind, kind) == 0 &&
            (owner == 0 || objects[i].owner == owner))
            return &objects[i];
    return NULL;
}

static object *by_id(int id) { return id > 0 && id <= object_count ? &objects[id - 1] : NULL; }

static object *add(const char *kind, const char *command, uint64_t handle, int owner, int pool) {
    if (object_count == object_room) {
        object_room = object_room != 0 ? object_room * 2 : 1024;
        objects = realloc(objects, (size_t)object_room * sizeof *objects);
    }
    object *made = &objects[object_count++];
    memset(made, 0, sizeof *made);
    made->id = object_count;
    made->owner = owner;
    made->pool = pool;
    made->alive = 1;
    made->handle = handle;
    snprintf(made->kind, sizeof made->kind, "%s", kind);
    snprintf(made->command, sizeof made->command, "%s", command);
    made->depth = backtrace(made->frames, MAX_FRAMES);
    snprintf(made->maker, sizeof made->maker, "%s", caller(made->frames, made->depth));
    if (by_id(owner) != NULL)
        by_id(owner)->made++;
    return made;
}

static void remove_object(object *old) {
    old->alive = 0;
    if (by_id(old->owner) != NULL)
        by_id(old->owner)->gone++;
}

static void put_alive(size_t *used, int owner) {
    int first = 1;
    put(used, "[");
    for (int i = 0; i < object_count; ++i) {
        const object *child = &objects[i];
        if (!child->alive || child->owner != owner)
            continue;
        put(used, "%s{\"id\":%d,\"kind\":\"%s\",\"handle\":\"0x%lx\",\"by\":\"%s\",\"maker\":\"%s\",\"pool\":%d,\"made\":%d,"
            "\"gone\":%d,\"frames\":", first ? "" : ",", child->id, child->kind, (unsigned long)child->handle,
            child->command, child->maker, child->pool, child->made, child->gone);
        put_frames(used, child->frames, child->depth);
        if (strcmp(child->kind, "Device") == 0 || strcmp(child->kind, "Instance") == 0) {
            put(used, ",\"alive\":");
            put_alive(used, child->id);
        }
        put(used, "}");
        first = 0;
    }
    put(used, "]");
}

static void report(const char *event, const object *what, const char *extra) {
    size_t used = 0;
    put(&used, "{\"event\":\"%s\",\"id\":%d,\"owner\":%d,\"handle\":\"0x%lx\",\"maker\":\"%s\"%s", event, what->id,
        what->owner, (unsigned long)what->handle, what->maker, extra);
    if (event[strlen(event) - 1] == '-') {
        put(&used, ",\"made\":%d,\"gone\":%d,\"submits\":%d,\"submits_since_idle\":%d,\"alive\":", what->made, what->gone,
            what->submits, what->submits_since_idle);
        put_alive(&used, what->id);
    } else {
        put(&used, ",\"frames\":");
        put_frames(&used, what->frames, what->depth);
    }
    put(&used, "}");
    flush(used);
}

static void problem(const char *what, const char *command, uint64_t handle) {
    size_t used = 0;
    problems++;
    put(&used, "{\"event\":\"problem\",\"what\":\"%s\",\"command\":\"%s\",\"handle\":\"0x%lx\"}", what, command,
        (unsigned long)handle);
    flush(used);
}

static int owner_of(const char *kind, uint64_t handle, const char *command) {
    const object *owner = find(kind, handle, 0);
    if (owner == NULL)
        problem("call on an owner that is not alive", command, handle);
    else if (owner->owner != 0 && !by_id(owner->owner)->alive)
        problem("call on a device whose instance is gone", command, handle);
    return owner != NULL ? owner->id : 0;
}

static void created(const char *owner_kind, uint64_t owner, const char *kind, const char *command, uint64_t handle,
                    const char *pool_kind, uint64_t pool) {
    if (handle == 0)
        return;
    pthread_mutex_lock(&gate);
    const int id = owner_of(owner_kind, owner, command);
    const object *from = pool_kind != NULL ? find(pool_kind, pool, id) : NULL;
    add(kind, command, handle, id, from != NULL ? from->id : 0);
    pthread_mutex_unlock(&gate);
}

// Says whether this is the destroy that the plant drops.
static int dropped(const char *owner_kind, uint64_t owner, const char *command) {
    const char *plant = getenv("COUNT_PLANT");
    if (plant == NULL || *plant == 0)
        return 0;
    pthread_mutex_lock(&gate);
    const object *from = find(owner_kind, owner, 0);
    char wanted[128];
    snprintf(wanted, sizeof wanted, "%s:%s", from != NULL ? from->maker : "", command);
    const int drop = !planted && strcmp(wanted, plant) == 0;
    planted |= drop;
    pthread_mutex_unlock(&gate);
    return drop;
}

static void empty_pool(int pool) {
    for (int i = 0; i < object_count; ++i)
        if (objects[i].alive && objects[i].pool == pool)
            remove_object(&objects[i]);
}

static void destroyed(const char *owner_kind, uint64_t owner, const char *kind, const char *command, uint64_t handle) {
    if (handle == 0)
        return;
    pthread_mutex_lock(&gate);
    object *old = find(kind, handle, owner_of(owner_kind, owner, command));
    if (old == NULL)
        problem("destroy of an object that is not alive", command, handle);
    else {
        empty_pool(old->id);
        remove_object(old);
    }
    pthread_mutex_unlock(&gate);
}

static void link_to(uint64_t handle, int owner) {
    for (int i = 0; i < link_count; ++i)
        if (links[i].handle == handle) {
            links[i].owner = owner;
            return;
        }
    if (link_count < (int)(sizeof links / sizeof links[0]))
        links[link_count++] = (__typeof__(links[0])){handle, owner};
}

static int linked(uint64_t handle) {
    for (int i = 0; i < link_count; ++i)
        if (links[i].handle == handle)
            return links[i].owner;
    return 0;
}

#define HANDLE(value) ((uint64_t)(uintptr_t)(value))

static PFN_vkGetInstanceProcAddr real_instance_proc;
static PFN_vkGetDeviceProcAddr real_device_proc;
static PFN_vkCreateInstance real_create_instance;
static PFN_vkDestroyInstance real_destroy_instance;
static PFN_vkEnumeratePhysicalDevices real_enumerate;
static PFN_vkEnumeratePhysicalDeviceGroups real_enumerate_groups;
static PFN_vkCreateDevice real_create_device;
static PFN_vkDestroyDevice real_destroy_device;
static PFN_vkGetDeviceQueue real_queue;
static PFN_vkGetDeviceQueue2 real_queue2;
static PFN_vkQueueSubmit real_submit;
static PFN_vkQueueSubmit2 real_submit2;
static PFN_vkDeviceWaitIdle real_idle;
static PFN_vkResetDescriptorPool real_reset_pool;

static VKAPI_ATTR VkResult VKAPI_CALL create_instance(const VkInstanceCreateInfo *info,
                                                      const VkAllocationCallbacks *allocator, VkInstance *instance) {
    const VkResult result = real_create_instance(info, allocator, instance);
    if (result != VK_SUCCESS)
        return result;
    const VkApplicationInfo *application = info->pApplicationInfo;
    const char *name = application != NULL && application->pApplicationName != NULL ? application->pApplicationName : "";
    const char *engine = application != NULL && application->pEngineName != NULL ? application->pEngineName : "";
    pthread_mutex_lock(&gate);
    object *made = add("Instance", "vkCreateInstance", HANDLE(*instance), 0, 0);
    // The managed backend names an engine, the C++ backend does not. The stack has to say the same.
    if (strcmp(made->maker, *engine != 0 ? "managed" : "cpp") != 0)
        problem("the stack and the engine name disagree on the maker", "vkCreateInstance", made->handle);
    char extra[256];
    snprintf(extra, sizeof extra, ",\"application\":\"%s\",\"engine\":\"%s\"", name, engine);
    report("instance+", made, extra);
    pthread_mutex_unlock(&gate);
    return result;
}

static VKAPI_ATTR void VKAPI_CALL destroy_instance(VkInstance instance, const VkAllocationCallbacks *allocator) {
    if (instance != VK_NULL_HANDLE && dropped("Instance", HANDLE(instance), "vkDestroyInstance"))
        return;
    pthread_mutex_lock(&gate);
    object *old = instance != VK_NULL_HANDLE ? find("Instance", HANDLE(instance), 0) : NULL;
    if (old != NULL) {
        report("instance-", old, "");
        old->alive = 0;
    } else if (instance != VK_NULL_HANDLE)
        problem("destroy of an object that is not alive", "vkDestroyInstance", HANDLE(instance));
    pthread_mutex_unlock(&gate);
    real_destroy_instance(instance, allocator);
}

static VKAPI_ATTR VkResult VKAPI_CALL enumerate(VkInstance instance, uint32_t *count, VkPhysicalDevice *found) {
    const VkResult result = real_enumerate(instance, count, found);
    pthread_mutex_lock(&gate);
    if (found != NULL && result >= 0)
        for (uint32_t i = 0; i < *count; ++i)
            link_to(HANDLE(found[i]), owner_of("Instance", HANDLE(instance), "vkEnumeratePhysicalDevices"));
    pthread_mutex_unlock(&gate);
    return result;
}

static VKAPI_ATTR VkResult VKAPI_CALL enumerate_groups(VkInstance instance, uint32_t *count,
                                                       VkPhysicalDeviceGroupProperties *found) {
    const VkResult result = real_enumerate_groups(instance, count, found);
    pthread_mutex_lock(&gate);
    if (found != NULL && result >= 0)
        for (uint32_t i = 0; i < *count; ++i)
            for (uint32_t j = 0; j < found[i].physicalDeviceCount; ++j)
                link_to(HANDLE(found[i].physicalDevices[j]),
                        owner_of("Instance", HANDLE(instance), "vkEnumeratePhysicalDeviceGroups"));
    pthread_mutex_unlock(&gate);
    return result;
}

static VKAPI_ATTR VkResult VKAPI_CALL create_device(VkPhysicalDevice physical, const VkDeviceCreateInfo *info,
                                                    const VkAllocationCallbacks *allocator, VkDevice *device) {
    const VkResult result = real_create_device(physical, info, allocator, device);
    if (result != VK_SUCCESS)
        return result;
    pthread_mutex_lock(&gate);
    const int instance = linked(HANDLE(physical));
    object *made = add("Device", "vkCreateDevice", HANDLE(*device), instance, 0);
    if (by_id(instance) == NULL || !by_id(instance)->alive || strcmp(by_id(instance)->maker, made->maker) != 0)
        problem("a device whose instance is unknown or has another maker", "vkCreateDevice", made->handle);
    report("device+", made, "");
    pthread_mutex_unlock(&gate);
    return result;
}

static VKAPI_ATTR void VKAPI_CALL destroy_device(VkDevice device, const VkAllocationCallbacks *allocator) {
    if (device != VK_NULL_HANDLE && dropped("Device", HANDLE(device), "vkDestroyDevice"))
        return;
    pthread_mutex_lock(&gate);
    object *old = device != VK_NULL_HANDLE ? find("Device", HANDLE(device), 0) : NULL;
    if (old != NULL) {
        report("device-", old, "");
        remove_object(old);
    } else if (device != VK_NULL_HANDLE)
        problem("destroy of an object that is not alive", "vkDestroyDevice", HANDLE(device));
    pthread_mutex_unlock(&gate);
    real_destroy_device(device, allocator);
}

static void link_queue(VkDevice device, const VkQueue *queue) {
    pthread_mutex_lock(&gate);
    link_to(HANDLE(*queue), owner_of("Device", HANDLE(device), "vkGetDeviceQueue"));
    pthread_mutex_unlock(&gate);
}

static VKAPI_ATTR void VKAPI_CALL queue(VkDevice device, uint32_t family, uint32_t index, VkQueue *found) {
    real_queue(device, family, index, found);
    link_queue(device, found);
}

static VKAPI_ATTR void VKAPI_CALL queue2(VkDevice device, const VkDeviceQueueInfo2 *info, VkQueue *found) {
    real_queue2(device, info, found);
    link_queue(device, found);
}

static void submitted(VkQueue from) {
    pthread_mutex_lock(&gate);
    object *owner = by_id(linked(HANDLE(from)));
    if (owner == NULL)
        problem("submit on an unknown queue", "vkQueueSubmit", HANDLE(from));
    else {
        owner->submits++;
        owner->submits_since_idle++;
    }
    pthread_mutex_unlock(&gate);
}

static VKAPI_ATTR VkResult VKAPI_CALL submit(VkQueue from, uint32_t count, const VkSubmitInfo *work, VkFence fence) {
    submitted(from);
    return real_submit(from, count, work, fence);
}

static VKAPI_ATTR VkResult VKAPI_CALL submit2(VkQueue from, uint32_t count, const VkSubmitInfo2 *work, VkFence fence) {
    submitted(from);
    return real_submit2(from, count, work, fence);
}

static VKAPI_ATTR VkResult VKAPI_CALL idle(VkDevice device) {
    const VkResult result = real_idle(device);
    pthread_mutex_lock(&gate);
    object *owner = find("Device", HANDLE(device), 0);
    if (owner != NULL && result == VK_SUCCESS)
        owner->submits_since_idle = 0;
    pthread_mutex_unlock(&gate);
    return result;
}

static VKAPI_ATTR VkResult VKAPI_CALL reset_pool(VkDevice device, VkDescriptorPool pool, VkDescriptorPoolResetFlags flags) {
    const VkResult result = real_reset_pool(device, pool, flags);
    pthread_mutex_lock(&gate);
    const object *old = find("DescriptorPool", HANDLE(pool), 0);
    if (old != NULL)
        empty_pool(old->id);
    pthread_mutex_unlock(&gate);
    return result;
}

#define REPLACE(command, real, replacement)                                                                            \
    if (strcmp(name, command) == 0) {                                                                                  \
        real = (__typeof__(real))found;                                                                                \
        return (PFN_vkVoidFunction)replacement;                                                                        \
    }

#include "counted-calls.inc"

static VKAPI_ATTR PFN_vkVoidFunction VKAPI_CALL device_proc(VkDevice device, const char *name);

static PFN_vkVoidFunction replace(PFN_vkVoidFunction found, const char *name) {
    if (found == NULL)
        return NULL;
    REPLACE("vkGetDeviceProcAddr", real_device_proc, device_proc)
    REPLACE("vkCreateInstance", real_create_instance, create_instance)
    REPLACE("vkDestroyInstance", real_destroy_instance, destroy_instance)
    REPLACE("vkEnumeratePhysicalDevices", real_enumerate, enumerate)
    REPLACE("vkEnumeratePhysicalDeviceGroups", real_enumerate_groups, enumerate_groups)
    REPLACE("vkEnumeratePhysicalDeviceGroupsKHR", real_enumerate_groups, enumerate_groups)
    REPLACE("vkCreateDevice", real_create_device, create_device)
    REPLACE("vkDestroyDevice", real_destroy_device, destroy_device)
    REPLACE("vkGetDeviceQueue", real_queue, queue)
    REPLACE("vkGetDeviceQueue2", real_queue2, queue2)
    REPLACE("vkQueueSubmit", real_submit, submit)
    REPLACE("vkQueueSubmit2", real_submit2, submit2)
    REPLACE("vkQueueSubmit2KHR", real_submit2, submit2)
    REPLACE("vkDeviceWaitIdle", real_idle, idle)
    REPLACE("vkResetDescriptorPool", real_reset_pool, reset_pool)
    return replace_counted(found, name);
}

static VKAPI_ATTR PFN_vkVoidFunction VKAPI_CALL device_proc(VkDevice device, const char *name) {
    return replace(real_device_proc(device, name), name);
}

VKAPI_ATTR PFN_vkVoidFunction VKAPI_CALL vk_icdGetInstanceProcAddr(VkInstance instance, const char *name) {
    if (real_instance_proc == NULL)
        real_instance_proc = (PFN_vkGetInstanceProcAddr)driver("vk_icdGetInstanceProcAddr");
    return real_instance_proc != NULL ? replace(real_instance_proc(instance, name), name) : NULL;
}

VKAPI_ATTR PFN_vkVoidFunction VKAPI_CALL vk_icdGetPhysicalDeviceProcAddr(VkInstance instance, const char *name) {
    PFN_vkVoidFunction (*real)(VkInstance, const char *) = (PFN_vkVoidFunction(*)(VkInstance, const char *))driver("vk_icdGetPhysicalDeviceProcAddr");
    return real != NULL ? replace(real(instance, name), name) : NULL;
}

VKAPI_ATTR VkResult VKAPI_CALL vk_icdNegotiateLoaderICDInterfaceVersion(uint32_t *version) {
    return ((VkResult(*)(uint32_t *))driver("vk_icdNegotiateLoaderICDInterfaceVersion"))(version);
}

// Runs when the loader unloads the driver or the process ends. What is alive now was never destroyed.
static __attribute__((destructor)) void leave(void) {
    size_t used = 0;
    pthread_mutex_lock(&gate);
    put(&used, "{\"event\":\"end\",\"pid\":%d,\"problems\":%d,\"planted\":%d,\"objects\":%d,\"alive\":", (int)getpid(), problems, planted, object_count);
    put_alive(&used, 0);
    put(&used, "}");
    flush(used);
    pthread_mutex_unlock(&gate);
}
