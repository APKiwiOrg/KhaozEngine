#include "world.hpp"

#include "abi/abi_version.hpp"
#include "common/fp_scope.hpp"

#include <cmath>
#include <unordered_map>
#include <utility>

namespace khaoz::physics {
namespace {

constexpr uint32_t max_scratch_capacity = 256u * 1024u * 1024u;

struct Registry {
    std::mutex mutex;
    uint32_t next_identity = 1;
    std::unordered_map<uint32_t, std::shared_ptr<World>> worlds;
};

Registry& registry() {
    runtime();
    static Registry registry;
    return registry;
}

khaoz_status check_world_token(khaoz_token token) {
    const auto identity = Token::identity(token);
    const auto status = Token::check(token, HandleKind::world, identity);
    if (status != KHAOZ_OK)
        return status;
    return token == Token::make(identity, HandleKind::world, 1, 0) && identity != 0 ? KHAOZ_OK
                                                                                    : KHAOZ_ERROR_STALE_HANDLE;
}

} // namespace

bool finite(khaoz_vec3 value) noexcept {
    return std::isfinite(value.x) && std::isfinite(value.y) && std::isfinite(value.z);
}

World::World(uint32_t identity, const khaoz_world_desc& desc, StepArenaMemory arena)
    : runtime_(runtime()), scratch_(desc.scratch_capacity, std::move(arena)), bodies_(identity), constraints_(identity),
      identity_(identity), body_capacity_(desc.body_capacity), descriptor_(desc), body_order_(desc.body_capacity),
      contact_capacity_(desc.contact_capacity), worker_mode_(desc.worker_mode) {
    physics_.Init(desc.body_capacity, 0, desc.pair_capacity, desc.contact_capacity, layers_, layers_, layers_);
    auto settings = physics_.GetPhysicsSettings();
    settings.mNumVelocitySteps = 8;
    physics_.SetPhysicsSettings(settings);
    physics_.SetCombineFriction(
        [](const JPH::Body&, const JPH::SubShapeID&, const JPH::Body&, const JPH::SubShapeID&) { return 1.0f; });
    physics_.SetCombineRestitution(
        [](const JPH::Body&, const JPH::SubShapeID&, const JPH::Body&, const JPH::SubShapeID&) { return 0.0f; });
    physics_.SetGravity(to_vec(desc.gravity));
    physics_.SetContactListener(&contacts_);
}

khaoz_status World::create(const khaoz_world_desc& desc, khaoz_token& token) {
    token = 0;
    std::shared_ptr<World> world;
    if (const auto status = construct(desc, world); status != KHAOZ_OK)
        return status;
    register_world(std::move(world), token);
    return KHAOZ_OK;
}

khaoz_status World::construct(const khaoz_world_desc& desc, std::shared_ptr<World>& world,
                              uint32_t unavailable_identity) {
    if (desc.abi_version != current_abi_version())
        return KHAOZ_ERROR_UNSUPPORTED;
    const fp::FpScope fp;
    if (!finite(desc.gravity) || desc.body_capacity == 0 || desc.body_capacity > Token::slot_count ||
        desc.pair_capacity == 0 || desc.pair_capacity > Token::slot_count || desc.contact_capacity == 0 ||
        desc.contact_capacity > Token::slot_count || desc.scratch_capacity == 0 ||
        desc.scratch_capacity > max_scratch_capacity || desc.worker_mode > KHAOZ_WORKER_POOL)
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    auto arena = try_allocate_step_arena(desc.scratch_capacity);
    if (!arena)
        return KHAOZ_ERROR_OUT_OF_MEMORY;

    uint32_t identity;
    auto& owners = registry();
    {
        const std::lock_guard lock(owners.mutex);
        if (owners.next_identity == unavailable_identity)
            ++owners.next_identity;
        if (owners.next_identity > Token::max_identity)
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        identity = owners.next_identity++;
    }

    world = std::make_shared<World>(identity, desc, std::move(arena));
    return KHAOZ_OK;
}

void World::register_world(std::shared_ptr<World> world, khaoz_token& token) {
    auto& owners = registry();
    const auto identity = world->identity_;
    const std::lock_guard lock(owners.mutex);
    owners.worlds.emplace(identity, std::move(world));
    token = Token::make(identity, HandleKind::world, 1, 0);
}

khaoz_status World::acquire(khaoz_token token, std::shared_ptr<World>& world) {
    const auto status = check_world_token(token);
    if (status != KHAOZ_OK)
        return status;
    auto& owners = registry();
    const std::lock_guard lock(owners.mutex);
    const auto found = owners.worlds.find(Token::identity(token));
    if (found == owners.worlds.end())
        return KHAOZ_ERROR_STALE_HANDLE;
    world = found->second;
    return KHAOZ_OK;
}

khaoz_status World::destroy(khaoz_token token) {
    const fp::FpScope fp;
    std::shared_ptr<World> world;
    const auto status = acquire(token, world);
    if (status != KHAOZ_OK)
        return status;
    const std::lock_guard lock(world->mutex);
    if (world->destroyed)
        return KHAOZ_ERROR_STALE_HANDLE;
    world->destroyed = true;
    auto& owners = registry();
    const std::lock_guard registry_lock(owners.mutex);
    owners.worlds.erase(Token::identity(token));
    return KHAOZ_OK;
}

} // namespace khaoz::physics
