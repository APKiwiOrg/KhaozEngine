#include "cloth_metric.hpp"

#include "physics/world/fp_scope.hpp"
#include "physics/world/world.hpp"

#include <cmath>
#include <numbers>

namespace khaoz::physics {

bool ClothMetric::initialize(const khaoz_cloth_bind_desc& desc) {
    const FpScope fp;
    const auto stiffness = to_vec(desc.stiffness);
    if (!finite(desc.stiffness) || stiffness.ReduceMin() <= 0)
        return false;
    for (const auto& node : std::span(desc.nodes, desc.node_count)) {
        pinned_.push_back(node.max_distance == 0);
        if (node.inverse_mass > 0 && node.max_distance > 0) {
            dof_.push_back(static_cast<int>(mass_.size()));
            for (int axis = 0; axis < 3; ++axis) {
                first_.push_back(dof_.back());
                mass_.push_back(1.0 / node.inverse_mass);
            }
        } else
            dof_.push_back(-1);
    }
    for (const auto& f : std::span(desc.triangles, desc.triangle_count)) {
        const auto ab = to_vec(desc.nodes[f.b].rest) - to_vec(desc.nodes[f.a].rest);
        const auto ac = to_vec(desc.nodes[f.c].rest) - to_vec(desc.nodes[f.a].rest);
        const auto uv = to_vec(desc.material_coordinates[f.b]) - to_vec(desc.material_coordinates[f.a]);
        const auto vv = to_vec(desc.material_coordinates[f.c]) - to_vec(desc.material_coordinates[f.a]);
        const float determinant = uv.GetX() * vv.GetY() - uv.GetY() * vv.GetX();
        if (!(std::abs(determinant) >= 1e-10f))
            return false;
        const std::array basis{vv.GetY() / determinant, -uv.GetY() / determinant, -vv.GetX() / determinant,
                               uv.GetX() / determinant};
        const auto u = basis[0] * ab + basis[1] * ac;
        const auto v = basis[2] * ab + basis[3] * ac;
        const float area = .5f * ab.Cross(ac).Length();
        if (!(area >= 1e-10f && u.Length() >= 1e-7f && v.Length() >= 1e-7f))
            return false;
        const JPH::Vec3 metric(u.Length(), v.Length(), u.Normalized().Dot(v.Normalized()));
        const auto compliance = (area * stiffness).Reciprocal();
        if (!finite(from_vec(metric)) || !finite(from_vec(compliance)) || compliance.ReduceMin() <= 0)
            return false;
        faces_.push_back({{f.a, f.b, f.c, f.a}, basis, metric, compliance});
        include(faces_.back().nodes);
    }
    for (const auto& hinge : std::span(desc.bends, desc.bend_count)) {
        if (hinge.compliance <= 0)
            return false;
        hinges_.push_back(hinge);
        include({hinge.a, hinge.b, hinge.opposite_a, hinge.opposite_b});
    }
    int cells = 0;
    int64_t products = 0;
    for (int i = 0; i < static_cast<int>(first_.size()); ++i) {
        offset_.push_back(cells - first_[i]);
        cells += i - first_[i] + 1;
        for (int j = first_[i]; j <= i; ++j)
            products += j - std::max(first_[i], first_[j]);
        if (products > 4000000 || cells > 1000000)
            return false;
    }
    matrix_.resize(cells);
    rhs_.resize(mass_.size());
    rows_.resize(3 * faces_.size() + hinges_.size());
    predicted_.resize(desc.node_count);
    opening_.resize(desc.node_count);
    delta_.resize(desc.node_count);
    return true;
}

void ClothMetric::include(const NodeSet& nodes) {
    int first = static_cast<int>(mass_.size());
    for (const auto node : nodes)
        if (dof_[node] >= 0)
            first = std::min(first, dof_[node]);
    for (const auto node : nodes)
        if (dof_[node] >= 0)
            for (int axis = 0; axis < 3; ++axis)
                first_[dof_[node] + axis] = std::min(first_[dof_[node] + axis], first);
}

bool ClothMetric::predict(std::span<const JPH::SoftBodyVertex> vertices, std::span<JPH::Vec3> velocity,
                          std::span<const khaoz_vec3> closing, JPH::Mat44Arg inverse, float seconds, float damping) {
    const FpScope fp;
    for (size_t i = 0; i < vertices.size(); ++i) {
        opening_[i] = vertices[i].mPosition;
        predicted_[i] = pinned_[i] ? inverse * to_vec(closing[i]) : opening_[i] + seconds * velocity[i];
    }
    for (auto& row : rows_)
        row.lambda = 0;
    for (int iteration = 0; iteration < 4; ++iteration)
        if (!project(seconds, damping / seconds))
            return false;
    for (size_t i = 0; i < vertices.size(); ++i)
        if (dof_[i] >= 0)
            velocity[i] = (predicted_[i] - opening_[i]) / seconds;
    return true;
}

void ClothMetric::assemble(Row& row, const NodeSet& nodes, const Gradient& gradients, float alpha, float error,
                           float damping) {
    row.nodes = nodes;
    row.gradients = gradients;
    float travel = 0;
    std::array<int, 12> ids{};
    std::array<float, 12> values{};
    size_t count = 0;
    for (size_t i = 0; i < nodes.size(); ++i) {
        const auto node = nodes[i];
        travel += gradients[i].Dot(predicted_[node] - opening_[node]);
        if (dof_[node] < 0 || gradients[i] == JPH::Vec3::sZero())
            continue;
        for (uint32_t axis = 0; axis < 3; ++axis) {
            ids[count] = dof_[node] + static_cast<int>(axis);
            values[count++] = gradients[i][axis];
        }
    }
    row.rhs = -error - alpha * row.lambda - damping * travel;
    row.inverse_alpha = 1 / alpha;
    for (size_t i = 0; i < count; ++i) {
        const double scaled = double(values[i]) * row.inverse_alpha;
        rhs_[ids[i]] += scaled * row.rhs;
        for (size_t j = 0; j <= i; ++j) {
            const auto index = offset_[std::max(ids[i], ids[j])] + std::min(ids[i], ids[j]);
            matrix_[index] += scaled * (1.0 + damping) * values[j];
        }
    }
}

bool ClothMetric::project(float seconds, float damping) {
    std::fill(matrix_.begin(), matrix_.end(), 0);
    std::fill(rhs_.begin(), rhs_.end(), 0);
    for (size_t i = 0; i < mass_.size(); ++i)
        matrix_[offset_[i] + static_cast<int>(i)] = mass_[i];
    size_t r = 0;
    for (const auto& f : faces_) {
        const auto& n = f.nodes;
        const auto ab = predicted_[n[1]] - predicted_[n[0]], ac = predicted_[n[2]] - predicted_[n[0]];
        const auto& k = f.basis;
        const auto u = k[0] * ab + k[1] * ac, v = k[2] * ab + k[3] * ac;
        const float lu = u.Length(), lv = v.Length();
        if (!(lu >= 1e-7f && lv >= 1e-7f))
            return false;
        const auto a = u / lu, b = v / lv;
        const float cosine = a.Dot(b);
        if (a.Cross(b).LengthSq() <= 1e-12f)
            return false;
        const auto du = (b - cosine * a) / lu, dv = (a - cosine * b) / lv;
        const auto add = [&](JPH::Vec3Arg second, JPH::Vec3Arg third, uint32_t axis, float value) {
            assemble(rows_[r++], n, {-second - third, second, third, JPH::Vec3::sZero()},
                     f.compliance[axis] / (seconds * seconds), value - f.rest[axis], damping);
        };
        add(k[0] * a, k[1] * a, 0, lu);
        add(k[2] * b, k[3] * b, 1, lv);
        add(k[0] * du + k[2] * dv, k[1] * du + k[3] * dv, 2, cosine);
    }
    for (const auto& h : hinges_) {
        const auto edge = predicted_[h.b] - predicted_[h.a];
        const auto left = predicted_[h.opposite_a] - predicted_[h.a],
                   right = predicted_[h.opposite_b] - predicted_[h.a];
        const auto up = edge.Cross(left), down = right.Cross(edge);
        if (edge.LengthSq() < 1e-14f || std::min(up.LengthSq(), down.LengthSq()) < 1e-18f)
            return false;
        const float length = edge.Length();
        const auto gl = -length / up.LengthSq() * up, gr = -length / down.LengthSq() * down;
        const auto gb = -(edge.Dot(left) * gl + edge.Dot(right) * gr) / edge.LengthSq();
        const float angle = std::atan2((edge / length).Dot(up.Cross(down)), up.Dot(down));
        const float error = std::remainder(angle + h.rest_angle, 2 * std::numbers::pi_v<float>);
        assemble(rows_[r++], {h.a, h.b, h.opposite_a, h.opposite_b}, {-gl - gr - gb, gb, gl, gr},
                 h.compliance / (seconds * seconds), error, damping);
    }
    if (!solve())
        return false;
    for (size_t i = 0; i < predicted_.size(); ++i) {
        const int k = dof_[i];
        delta_[i] = k < 0 ? JPH::Vec3::sZero() : JPH::Vec3(float(rhs_[k]), float(rhs_[k + 1]), float(rhs_[k + 2]));
        predicted_[i] += delta_[i];
        if (!finite(from_vec(predicted_[i])))
            return false;
    }
    for (auto& row : rows_) {
        float change = 0;
        for (size_t i = 0; i < row.nodes.size(); ++i)
            change += row.gradients[i].Dot(delta_[row.nodes[i]]);
        row.lambda += row.inverse_alpha * (row.rhs - (1 + damping) * change);
    }
    return true;
}

bool ClothMetric::solve() {
    for (int i = 0; i < static_cast<int>(rhs_.size()); ++i) {
        const int row = offset_[i];
        for (int j = first_[i]; j <= i; ++j) {
            double value = matrix_[row + j];
            for (int k = std::max(first_[i], first_[j]); k < j; ++k)
                value -= matrix_[row + k] * matrix_[offset_[j] + k];
            if (i == j) {
                if (!(value > 0) || !std::isfinite(value))
                    return false;
                matrix_[row + i] = std::sqrt(value);
            } else {
                matrix_[row + j] = value / matrix_[offset_[j] + j];
                rhs_[i] -= matrix_[row + j] * rhs_[j];
            }
        }
        rhs_[i] /= matrix_[row + i];
    }
    for (int i = static_cast<int>(rhs_.size()) - 1; i >= 0; --i) {
        const double value = rhs_[i] /= matrix_[offset_[i] + i];
        for (int j = first_[i]; j < i; ++j)
            rhs_[j] -= matrix_[offset_[i] + j] * value;
    }
    return true;
}

} // namespace khaoz::physics
