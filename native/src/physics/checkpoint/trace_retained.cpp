#include "trace_fields.hpp"

#include <charconv>

#include <Jolt/Physics/Collision/Shape/CompoundShape.h>
#include <Jolt/Physics/Collision/Shape/DecoratedShape.h>
#include <Jolt/Physics/Collision/Shape/MeshShape.h>
#include <Jolt/Physics/Collision/Shape/SubShapeIDPair.h>

#include <tuple>

namespace khaoz::physics {
namespace {

using LiveBodies = std::unordered_map<uint32_t, const BodyEntry*>;

class LiveContactFilter final : public JPH::StateRecorderFilter {
  public:
    explicit LiveContactFilter(const LiveBodies& bodies) : bodies_(bodies) {}

    bool ShouldSaveContact(const JPH::BodyID& a, const JPH::BodyID& b) const override {
        return bodies_.contains(a.GetIndexAndSequenceNumber()) && bodies_.contains(b.GetIndexAndSequenceNumber());
    }

  private:
    const LiveBodies& bodies_;
};

} // namespace

void append_shape_address(std::string& address, const BodyEntry& body, uint32_t packed) {
    JPH::SubShapeID remainder;
    remainder.SetValue(packed);
    const JPH::Shape* shape = body.shape.solver.GetPtr();
    const auto start = address.size();
    const auto append = [&](std::string_view kind, uint32_t id) {
        char digits[10];
        const auto [end, error] = std::to_chars(digits, digits + sizeof digits, id);
        if (error != std::errc{})
            std::terminate();
        address.append(kind);
        address.push_back('[');
        address.append(digits, end);
        address.push_back(']');
    };
    bool authored_compound = body.shape.geometry->leaves.size() > 1;
    for (;;) {
        switch (shape->GetType()) {
        case JPH::EShapeType::Decorated:
            shape = static_cast<const JPH::DecoratedShape*>(shape)->GetInnerShape();
            continue;
        case JPH::EShapeType::Compound: {
            const auto& compound = static_cast<const JPH::CompoundShape&>(*shape);
            if (!compound.IsSubShapeIDValid(remainder))
                throw std::logic_error("Invalid compound address in the solver contact cache.");
            const auto index = compound.GetSubShapeIndexFromID(remainder, remainder);
            const auto& child = compound.GetSubShape(index);
            append(authored_compound ? "leaf" : "part", child.mUserData);
            authored_compound = false;
            shape = child.mShape.GetPtr();
            continue;
        }
        case JPH::EShapeType::Mesh:
            append("triangle", static_cast<const JPH::MeshShape&>(*shape).GetTriangleUserData(remainder));
            break;
        default:
            break;
        }
        if (address.size() == start)
            address.append("leaf[0]");
        return;
    }
}
std::string shape_address(const BodyEntry& body, uint32_t packed) {
    std::string address;
    append_shape_address(address, body, packed);
    return std::string(address.data(), address.size());
}

namespace {

struct ContactKey {
    uint32_t body_a;
    uint32_t shape_a;
    uint32_t body_b;
    uint32_t shape_b;
};

ContactKey read_key(CheckpointReader& in) {
    ContactKey key{};
    in(key.body_a, key.shape_a, key.body_b, key.shape_b);
    return key;
}

struct CachedPoint {
    khaoz_vec3 position_a;
    khaoz_vec3 position_b;
    float normal_lambda;
};

struct CachedManifold {
    uint64_t sort_key_digest;
    std::string shape_a;
    std::string shape_b;
    khaoz_vec3 normal;
    float friction_x;
    float friction_y;
    float angular_friction;
    std::vector<CachedPoint> points;
};

struct CachedPair {
    uint64_t body_a;
    uint64_t body_b;
    khaoz_vec3 delta_position;
    khaoz_vec3 delta_rotation;
    std::vector<CachedManifold> manifolds;
};

CachedManifold read_manifold(CheckpointReader& in, const LiveBodies& bodies) {
    const auto key = read_key(in);
    CachedManifold row{};
    JPH::SubShapeID sub_shape_a;
    sub_shape_a.SetValue(key.shape_a);
    JPH::SubShapeID sub_shape_b;
    sub_shape_b.SetValue(key.shape_b);
    const JPH::SubShapeIDPair sort_key{JPH::BodyID(key.body_a), sub_shape_a, JPH::BodyID(key.body_b), sub_shape_b};
    row.sort_key_digest = sort_key.GetHash();
    row.shape_a = shape_address(*bodies.at(key.body_a), key.shape_a);
    row.shape_b = shape_address(*bodies.at(key.body_b), key.shape_b);
    uint16_t count;
    in(count, row.normal, row.friction_x, row.friction_y, row.angular_friction);
    row.points.resize(count);
    for (auto& point : row.points)
        in(point.position_a, point.position_b, point.normal_lambda);
    return row;
}

std::string pair_name(const std::pair<uint64_t, uint64_t>& ids) {
    return "pair[" + std::to_string(ids.first) + ',' + std::to_string(ids.second) + ']';
}

void emit_pair(const TraceFields& trace, const CachedPair& pair) {
    const auto fields = trace.group(pair_name({pair.body_a, pair.body_b}));
    fields.vector("deltaPosition", pair.delta_position);
    fields.vector("deltaRotation", pair.delta_rotation);
    fields.bits("manifoldCount", pair.manifolds.size());
    for (size_t i = 0; i < pair.manifolds.size(); ++i) {
        const auto& manifold = pair.manifolds[i];
        const auto row = fields.group(indexed("manifold", i)).group(manifold.shape_a + ':' + manifold.shape_b);
        row.bits("sortKeyDigest", manifold.sort_key_digest);
        row.vector("normal", manifold.normal);
        row.real("frictionLambda.x", manifold.friction_x);
        row.real("frictionLambda.y", manifold.friction_y);
        row.real("angularFrictionLambda", manifold.angular_friction);
        row.bits("pointCount", manifold.points.size());
        for (size_t j = 0; j < manifold.points.size(); ++j) {
            const auto& point = manifold.points[j];
            const auto state = row.group(indexed("point", j));
            state.vector("positionA", point.position_a);
            state.vector("positionB", point.position_b);
            state.real("normalLambda", point.normal_lambda);
        }
    }
}

} // namespace

void trace_sleep(const TraceFields& trace, const JPH::MotionProperties& motion) {
    static_assert(sizeof(JPH::Float3) == 3 * sizeof(float));
    static_assert(sizeof(JPH::Sphere) == 4 * sizeof(float));
    static_assert(sizeof(bool) == 1);
    static_assert(sizeof(JPH::Real) == sizeof(float));
    CheckpointRecorder recorder;
    motion.SaveState(recorder);
    CheckpointReader in(recorder.bytes());
    // The single-precision motion recorder writes four vectors before the three sleep spheres.
    static_cast<void>(in.take(12 * sizeof(float)));
    for (uint32_t i = 0; i < 3; ++i) {
        khaoz_vec3 center;
        float radius;
        in(center, radius);
        const auto sphere = trace.group(indexed("sphere", i));
        sphere.vector("center", center);
        sphere.real("radius", radius);
    }
    float timer;
    uint8_t allow_sleeping;
    in(timer, allow_sleeping);
    if (!in.empty() || allow_sleeping != uint8_t(motion.GetAllowSleeping()))
        throw std::logic_error("Unknown motion state in the solver trace.");
    trace.real("timer", timer);
}

void trace_contact_cache(const TraceFields& trace, const JPH::PhysicsSystem& physics, const LiveBodies& live_bodies) {
    CheckpointRecorder recorder;
    const LiveContactFilter live(live_bodies);
    physics.SaveState(recorder, JPH::EStateRecorderState::Contacts, &live);
    CheckpointReader in(recorder.bytes());
    uint8_t section;
    in(section);
    if (section != uint8_t(JPH::EStateRecorderState::Contacts))
        throw std::logic_error("Unknown contact state in the solver trace.");

    // Jolt saves ordered body pairs, their manifolds, then the callback-only CCD keys.
    std::vector<CachedPair> pairs(in.count(36));
    for (auto& pair : pairs) {
        uint32_t a, b;
        in(a, b, pair.delta_position, pair.delta_rotation);
        pair.body_a = live_bodies.at(a)->logical_id;
        pair.body_b = live_bodies.at(b)->logical_id;
        const auto count = in.count(42);
        pair.manifolds.reserve(count);
        for (uint32_t i = 0; i < count; ++i)
            pair.manifolds.push_back(read_manifold(in, live_bodies));
        std::ranges::sort(pair.manifolds, {}, [](const auto& row) { return std::tie(row.shape_a, row.shape_b); });
    }
    std::ranges::sort(pairs, {}, [](const auto& row) { return std::tie(row.body_a, row.body_b); });
    trace.bits("pairCount", pairs.size());
    for (const auto& pair : pairs)
        emit_pair(trace, pair);

    const auto ccd_count = in.count(16);
    trace.bits("ccdCount", ccd_count);
    std::vector<std::string> ccd;
    ccd.reserve(ccd_count);
    for (uint32_t i = 0; i < ccd_count; ++i) {
        const auto key = read_key(in);
        const auto& a = *live_bodies.at(key.body_a);
        const auto& b = *live_bodies.at(key.body_b);
        ccd.push_back(pair_name({a.logical_id, b.logical_id}) + '.' + shape_address(a, key.shape_a) + ':' +
                      shape_address(b, key.shape_b));
    }
    std::ranges::sort(ccd);
    for (const auto& key : ccd)
        trace.group("ccd").bits(key, 1);
    if (!in.empty())
        throw std::logic_error("Unexpected data after the solver contact cache.");
}

} // namespace khaoz::physics
