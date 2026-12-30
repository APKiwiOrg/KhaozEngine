// Draws the one water frame that some machines get wrong and names the first wrong value in the fragment shader.
// khaoz_water_draw DATA_FOLDER OUTPUT_FOLDER [full]

#include "expected.hpp"
#include "files.hpp"
#include "vulkan_draw.hpp"

#include <algorithm>
#include <bit>
#include <chrono>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <exception>
#include <string>

namespace {

using namespace water;

constexpr uint32_t probe_column = 119;
constexpr uint32_t probe_row = 213;
constexpr std::size_t probe = std::size_t{probe_row} * side + probe_column;
constexpr std::chrono::seconds single_value_time{100};

struct distance {
    std::size_t pixels{};
    int most{};
};

int between(const color& a, const color& b) {
    int most = 0;
    for (std::size_t lane = 0; lane < 3; ++lane)
        most = std::max(most, std::abs(int{a[lane]} - int{b[lane]}));
    return most;
}

distance between(const picture& a, const picture& b) {
    distance result;
    for (std::size_t i = 0; i < pixel_count; ++i) {
        const int most = between(a[i], b[i]);
        result.pixels += most != 0 ? 1 : 0;
        result.most = std::max(result.most, most);
    }
    return result;
}

struct kept_pictures {
    picture right;
    picture wrong;
};

// One step per channel is what another blend unit may round differently.
constexpr int rounding = 1;

std::string judge(const picture& image, const kept_pictures& kept) {
    const auto right = between(image, kept.right);
    const auto wrong = between(image, kept.wrong);
    const std::string verdict = right.most <= rounding ? "right" : wrong.most <= rounding ? "wrong" : "neither";
    const auto& pixel = image[probe];
    std::printf("  %s picture. Off the kept right one: %zu pixels, at most %d. Off the kept wrong one: %zu pixels, at "
                "most %d. Pixel (%u,%u) is %d,%d,%d\n",
                verdict.c_str(), right.pixels, right.most, wrong.pixels, wrong.most, probe_column, probe_row, pixel[0],
                pixel[1], pixel[2]);
    if (verdict == "neither") {
        int shown = 0;
        for (std::size_t i = 0; i < pixel_count && shown < 12; ++i) {
            if (between(image[i], kept.right[i]) <= rounding)
                continue;
            ++shown;
            std::printf("    (%zu,%zu) is %d,%d,%d and was %d,%d,%d right and %d,%d,%d wrong\n", i % side, i / side,
                        image[i][0], image[i][1], image[i][2], kept.right[i][0], kept.right[i][1], kept.right[i][2],
                        kept.wrong[i][0], kept.wrong[i][1], kept.wrong[i][2]);
        }
    }
    return verdict;
}

bool is_float(uint32_t which) { return which != ordinal; }

void print(const comparison& item) {
    const auto [which, found, wanted] = item;
    std::printf("  %-18s found %08x", std::string{name_of(which)}.c_str(), found);
    if (is_float(which) && found != not_reached)
        std::printf(" %14.9g", static_cast<double>(std::bit_cast<float>(found)));
    else
        std::printf(" %14d", static_cast<int>(found));
    std::printf("   expected %08x", wanted);
    if (is_float(which) && wanted != not_reached)
        std::printf(" %14.9g", static_cast<double>(std::bit_cast<float>(wanted)));
    else
        std::printf(" %14d", static_cast<int>(wanted));
    std::printf("   %s\n", item.same() ? "same" : "DIFFERENT");
}

class program {
  public:
    program(std::filesystem::path data, std::filesystem::path out)
        : data_(std::move(data)), out_(std::move(out)), inputs_(read_inputs()),
          kept_{read_picture(data_ / "right.ppm"), read_picture(data_ / "wrong.ppm")}, field_(inputs_.field.size() / 4),
          vulkan_(inputs_) {
        std::memcpy(field_.data(), inputs_.field.data(), inputs_.field.size());
    }

    void run(bool full) {
        const auto measured = read_file(data_ / "draw.frag.spv");
        const auto today = read_file(data_ / "today.frag.spv");
        const auto trace = read_file(data_ / "trace.frag.spv");
        const auto single = read_file(data_ / "trace-one.frag.spv");
        const auto first = draw("measured", {measured}).verdict;
        const auto newer = draw("today", {today}).verdict;
        const auto traced = draw("trace", {trace, 3});
        auto answer = read_trace(traced);
        const auto again = draw("again", {measured}).verdict;
        const bool red = std::ranges::any_of(std::array{first, newer, traced.verdict, again},
                                             [](const auto& verdict) { return verdict != "right"; });
        if (red || full) {
            const auto alone = read_single_values(single);
            if (answer.empty())
                answer = alone;
        }
        if (answer.empty())
            answer = red ? "not found, no draw with an extra output kept the fault" : "none";
        std::printf("RESULT measured=%s today=%s trace=%s again=%s first=%s\n", first.c_str(), newer.c_str(),
                    traced.verdict.c_str(), again.c_str(), answer.c_str());
    }

  private:
    struct judged {
        std::string verdict;
        drawn result;
    };

    draw_inputs read_inputs() const {
        draw_inputs inputs;
        inputs.constants = read_file(data_ / "constants.bin", 1280);
        inputs.atmosphere = read_file(data_ / "atmosphere.bin");
        inputs.frame = read_file(data_ / "frame.bin");
        inputs.vertices = read_file(data_ / "vertices.bin", 48);
        inputs.field = read_file(data_ / "field.r32", 512);
        inputs.depth = read_file(data_ / "depth.r32", pixel_count * sizeof(float));
        inputs.scene_depth = read_file(data_ / "scene-depth.r32", pixel_count * sizeof(float));
        inputs.opaque = read_picture(data_ / "opaque.ppm");
        inputs.vertex_shader = read_file(data_ / "draw.vert.spv");
        return inputs;
    }

    judged draw(const std::string& name, const fragment& shader) {
        judged item{{}, vulkan_.draw(shader)};
        std::printf("draw %s, fragment %s, pipeline in %.0f ms\n", name.c_str(),
                    sha256(shader.code).substr(0, 12).c_str(), item.result.pipeline_milliseconds);
        item.verdict = judge(item.result.color, kept_);
        if (item.verdict != "right" || name == "measured")
            write_picture(out_ / (name + ".ppm"), item.result.color);
        std::fflush(stdout);
        return item;
    }

    [[nodiscard]] expected_values expected_at(std::size_t pixel, found_position found) const {
        auto wanted = expect(inputs_.constants, field_, found);
        const auto position = still_water(inputs_.constants, pixel);
        wanted.values[world_x] = std::bit_cast<uint32_t>(position[0]);
        wanted.values[world_z] = std::bit_cast<uint32_t>(position[1]);
        return wanted;
    }

    [[nodiscard]] bool shows_fault(const judged& item, std::size_t pixel) const {
        return between(item.result.color[pixel], kept_.right[pixel]) > rounding;
    }

    // Names the first wrong value of the pixels that this same draw gets wrong. Without such a pixel it names none.
    [[nodiscard]] std::string read_trace(const judged& item) const {
        const auto found_at = [&](std::size_t pixel) {
            std::array<uint32_t, value_count> found{};
            for (std::size_t i = 0; i < value_count; ++i)
                found[i] = item.result.traces[i / 4][pixel][i % 4];
            return found;
        };
        const auto first_wrong = [&](std::size_t pixel) {
            const auto found = found_at(pixel);
            const auto wanted = expected_at(pixel, {found[world_x], found[world_z]});
            uint32_t which = 0;
            while (which < value_count && comparison{which, found[which], wanted.values[which]}.same())
                ++which;
            return which;
        };
        const auto found = found_at(probe);
        const auto wanted = expected_at(probe, {found[world_x], found[world_z]});
        std::printf("  values at pixel (%u,%u)\n", probe_column, probe_row);
        for (uint32_t which = 0; which < value_count; ++which)
            print({which, found[which], wanted.values[which]});

        std::array<std::size_t, value_count + 1> right{};
        std::array<std::size_t, value_count + 1> wrong{};
        std::size_t lost = 0;
        for (std::size_t pixel = 0; pixel < pixel_count; ++pixel) {
            const bool fault = shows_fault(item, pixel);
            if (item.result.traces.front()[pixel][world_x] != not_reached)
                ++(fault ? wrong : right)[first_wrong(pixel)];
            else if (fault)
                ++lost;
        }
        if (lost != 0)
            std::printf("  %zu pixels with the wrong colour wrote no values\n", lost);
        for (uint32_t which = 0; which <= value_count; ++which) {
            const std::string name{which == value_count ? "none" : name_of(which)};
            if (right[which] != 0)
                std::printf("  %zu pixels with the right colour, first wrong value: %s\n", right[which], name.c_str());
            if (wrong[which] != 0)
                std::printf("  %zu pixels with the wrong colour, first wrong value: %s\n", wrong[which], name.c_str());
        }
        const auto most = std::ranges::max_element(wrong);
        if (*most == 0) {
            std::printf("  No pixel shows the fault with the extra output, so these values say nothing about it\n");
            return {};
        }
        std::printf("  The fault is still there with the extra output, so these values count\n");
        const auto first = shows_fault(item, probe) ? first_wrong(probe) : static_cast<uint32_t>(most - wrong.begin());
        return first == value_count ? "a step behind the final fade" : std::string{name_of(first)};
    }

    // One value for each pipeline changes the compiled code as little as possible.
    std::string read_single_values(std::span<const std::byte> code) {
        std::string answer;
        const auto start = std::chrono::steady_clock::now();
        for (uint32_t which = 0; which < first_step + step_count; ++which) {
            if (which == value_count)
                which = first_step;
            if (std::chrono::steady_clock::now() - start > single_value_time) {
                std::printf("The time for single values is over\n");
                break;
            }
            const auto item = draw("single-" + std::to_string(which), {code, 1, which});
            const auto& texel = item.result.traces.front()[probe];
            const auto wanted = expected_at(probe, {texel[0], texel[1]});
            const uint32_t right = which < first_step ? wanted.values[which] : wanted.steps[which - first_step];
            const comparison single{which, texel[2], right};
            print(single);
            std::printf("  the pixel %s the fault in this draw\n",
                        shows_fault(item, probe) ? "shows" : "does not show");
            if (answer.empty() && shows_fault(item, probe) && !single.same())
                answer = name_of(which);
        }
        return answer;
    }

    std::filesystem::path data_;
    std::filesystem::path out_;
    draw_inputs inputs_;
    kept_pictures kept_;
    std::vector<float> field_;
    vulkan_draw vulkan_;
};

} // namespace

int main(int count, char** words) {
    try {
        if (count < 3) {
            std::fprintf(stderr, "khaoz_water_draw DATA_FOLDER OUTPUT_FOLDER [full]\n");
            return 2;
        }
        const std::filesystem::path out{words[2]};
        std::filesystem::create_directories(out);
        program{words[1], out}.run(count > 3 && std::string_view{words[3]} == "full");
        return 0;
    } catch (const std::exception& error) {
        std::fprintf(stderr, "%s\n", error.what());
        return 2;
    }
}
