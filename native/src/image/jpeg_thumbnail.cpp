#include "jpeg_thumbnail.hpp"

#include "abi/last_error.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <exception>
#include <vector>

namespace khaoz::image {
namespace {

constexpr size_t max_source_edge = 16384;
constexpr size_t block_edge = 8;
constexpr size_t max_sample_edge = max_source_edge / block_edge;
constexpr size_t rgba_channels = 4;

struct JpegRefusal final : std::exception {
    JpegRefusal(khaoz_status status, khaoz_image_reason reason, const char* detail) noexcept
        : status(status), reason(reason), detail_(detail) {}

    const char* what() const noexcept override { return detail_; }

    khaoz_status status;
    khaoz_image_reason reason;

  private:
    const char* detail_;
};

[[noreturn]] void invalid(const char* detail) {
    throw JpegRefusal{KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_IMAGE_REASON_MALFORMED, detail};
}

[[noreturn]] void unsupported(const char* detail) {
    throw JpegRefusal{KHAOZ_ERROR_UNSUPPORTED, KHAOZ_IMAGE_REASON_UNSUPPORTED, detail};
}

size_t divide_up(size_t value, size_t divisor) noexcept { return (value + divisor - 1) / divisor; }

size_t sample_count(size_t columns, size_t rows) {
    if (columns == 0 || columns > max_sample_edge || rows == 0 || rows > max_sample_edge) {
        invalid("JPEG sample grid is out of range.");
    }
    static_assert(max_sample_edge * max_sample_edge <= SIZE_MAX / rgba_channels);
    return columns * rows;
}

unsigned read_u16(std::span<const uint8_t> bytes, size_t offset) noexcept {
    return (static_cast<unsigned>(bytes[offset]) << 8U) | static_cast<unsigned>(bytes[offset + 1]);
}

uint8_t channel(double value) noexcept {
    const double bounded = std::clamp(value, 0.0, 255.0);
    const auto lower = static_cast<unsigned>(std::floor(bounded));
    const double fraction = bounded - lower;
    return static_cast<uint8_t>(lower + (fraction > 0.5 || (fraction == 0.5 && (lower & 1U) != 0)));
}

class JpegReader {
  public:
    explicit JpegReader(std::span<const uint8_t> bytes) : remaining_(bytes) {}

    unsigned take() {
        if (remaining_.empty()) {
            invalid("Incomplete JPEG data.");
        }
        const unsigned value = remaining_.front();
        remaining_ = remaining_.subspan(1);
        return value;
    }

    unsigned marker() {
        if (take() != 0xFF) {
            invalid("Missing JPEG marker prefix.");
        }
        unsigned value = take();
        while (value == 0xFF) {
            value = take();
        }
        if (value == 0) {
            invalid("Unexpected stuffed JPEG byte.");
        }
        return value;
    }

    std::span<const uint8_t> segment() {
        const unsigned high = take();
        const unsigned length = (high << 8U) | take();
        if (length < 2 || length - 2 > remaining_.size()) {
            invalid("Invalid or incomplete JPEG segment.");
        }
        const auto segment = remaining_.first(length - 2);
        remaining_ = remaining_.subspan(length - 2);
        return segment;
    }

  private:
    std::span<const uint8_t> remaining_;
};

class EntropyReader {
  public:
    explicit EntropyReader(JpegReader& reader) : reader_(reader) {}

    unsigned read_bits(unsigned count) {
        unsigned value = 0;
        for (unsigned i = 0; i < count; ++i) {
            if (remaining_ == 0) {
                bits_ = reader_.take();
                if (bits_ == 0xFF && reader_.take() != 0) {
                    invalid("Unexpected marker in JPEG scan.");
                }
                remaining_ = 8;
            }
            value = (value << 1U) | ((bits_ >> --remaining_) & 1U);
        }
        return value;
    }

    void align() {
        const unsigned mask = (1U << remaining_) - 1U;
        if ((bits_ & mask) != mask) {
            invalid("Invalid JPEG entropy padding.");
        }
        remaining_ = 0;
    }

    void restart(unsigned expected) {
        align();
        if (reader_.marker() != 0xD0U + expected) {
            invalid("Invalid JPEG restart sequence.");
        }
    }

  private:
    JpegReader& reader_;
    unsigned bits_{};
    unsigned remaining_{};
};

struct HuffmanTable {
    void assign(std::span<const uint8_t> table) {
        const auto counts = table.first(first.size());
        const auto values = table.subspan(counts.size());
        unsigned code = 0;
        size_t offset = 0;
        for (size_t i = 0; i < counts.size(); ++i) {
            const unsigned count = counts[i];
            // JPEG reserves the all-ones code for entropy padding.
            if (code + count >= (1U << (i + 1))) {
                invalid("Invalid JPEG Huffman code lengths.");
            }
            first[i] = code;
            lengths[i] = count;
            offsets[i] = offset;
            offset += counts[i];
            code = (code + count) << 1U;
        }
        std::copy(values.begin(), values.end(), symbols.begin());
        defined = true;
    }

    unsigned read(EntropyReader& reader) const {
        unsigned code = 0;
        for (size_t i = 0; i < first.size(); ++i) {
            code = (code << 1U) | reader.read_bits(1);
            if (code >= first[i] && code - first[i] < lengths[i]) {
                return symbols[offsets[i] + (code - first[i])];
            }
        }
        invalid("Invalid JPEG Huffman code.");
    }

    std::array<unsigned, 16> first{};
    std::array<unsigned, 16> lengths{};
    std::array<size_t, 16> offsets{};
    std::array<uint8_t, 256> symbols{};
    bool defined{};
};

struct Component {
    uint8_t id{};
    size_t h{};
    size_t v{};
    size_t quantization{};
    size_t columns{};
    size_t rows{};
    size_t stride{};
    size_t dc_table{};
    size_t ac_table{};
    int64_t prediction{};
    std::vector<uint8_t> samples;
    bool decoded{};
};

class JpegThumbnailDecoder {
  public:
    explicit JpegThumbnailDecoder(std::span<const uint8_t> encoded) : reader_(encoded) {}

    void read_header(khaoz_image_info& info) {
        if (reader_.take() != 0xFF || reader_.take() != 0xD8) {
            invalid("Missing JPEG start marker.");
        }
        while (walk_marker(reader_.marker()) && component_count_ == 0) {
        }
        const size_t width = divide_up(width_, block_edge);
        const size_t height = divide_up(height_, block_edge);
        info.rgba_bytes = sample_count(width, height) * rgba_channels;
        info.width = static_cast<uint32_t>(width);
        info.height = static_cast<uint32_t>(height);
    }

    void read_scans() {
        while (walk_marker(reader_.marker())) {
        }
    }

    void write_rgba(std::span<uint8_t> rgba, const khaoz_image_info& info) const noexcept {
        const size_t width = info.width;
        const size_t height = info.height;
        const auto components = frame_components();
        const bool grayscale = components.size() == 1;
        for (size_t y = 0; y < height; ++y) {
            for (size_t x = 0; x < width; ++x) {
                const size_t pixel = (y * width + x) * rgba_channels;
                const double luma = sample(components[0], x, y);
                const double cb = grayscale ? 0.0 : sample(components[1], x, y) - 128.0;
                const double cr = grayscale ? 0.0 : sample(components[2], x, y) - 128.0;
                rgba[pixel] = channel(luma + 1.402 * cr);
                rgba[pixel + 1] = channel(luma - 0.344136 * cb - 0.714136 * cr);
                rgba[pixel + 2] = channel(luma + 1.772 * cb);
                rgba[pixel + 3] = 255;
            }
        }
    }

  private:
    std::span<Component> frame_components() noexcept { return std::span{components_}.first(component_count_); }

    std::span<const Component> frame_components() const noexcept {
        return std::span{components_}.first(component_count_);
    }

    bool walk_marker(unsigned marker) {
        switch (marker) {
        case 0xC0:
        case 0xC1:
            read_frame(reader_.segment());
            break;
        case 0xDB:
            read_quantization(reader_.segment());
            break;
        case 0xC4:
            read_huffman(reader_.segment());
            break;
        case 0xDD: {
            const auto interval = reader_.segment();
            if (interval.size() != 2) {
                invalid("Invalid JPEG restart interval.");
            }
            restart_interval_ = read_u16(interval, 0);
            break;
        }
        case 0xDA:
            read_scan(reader_.segment());
            break;
        case 0xD9:
            if (component_count_ == 0 || std::ranges::any_of(frame_components(), [](const Component& component) {
                    return !component.decoded;
                })) {
                invalid("Missing JPEG frame or component scan.");
            }
            return false;
        default:
            if (marker >= 0xC2 && marker <= 0xCF) {
                unsupported("Only sequential Huffman JPEG is supported.");
            }
            if ((marker >= 0xE0 && marker <= 0xEF) || marker == 0xFE) {
                reader_.segment();
                break;
            }
            invalid("Unexpected JPEG marker.");
        }
        return true;
    }

    void read_frame(std::span<const uint8_t> frame) {
        if (component_count_ != 0 || frame.size() < 6) {
            invalid("Invalid JPEG frame header.");
        }
        if (frame[0] != 8) {
            unsupported("Only 8-bit JPEG samples are supported.");
        }
        height_ = read_u16(frame, 1);
        width_ = read_u16(frame, 3);
        if (width_ == 0 || width_ > max_source_edge || height_ == 0 || height_ > max_source_edge) {
            invalid("JPEG edge is out of range.");
        }
        component_count_ = frame[5];
        if (component_count_ != 1 && component_count_ != 3) {
            unsupported("Only grayscale and YCbCr JPEG are supported.");
        }
        if (frame.size() != 6 + component_count_ * 3) {
            invalid("Invalid JPEG frame components.");
        }
        size_t blocks = 0;
        auto components = frame_components();
        for (size_t i = 0; i < components.size(); ++i) {
            const size_t p = 6 + i * 3;
            auto& component = components[i];
            component.id = frame[p];
            const unsigned sampling = frame[p + 1];
            component.h = sampling >> 4U;
            component.v = sampling & 15U;
            component.quantization = frame[p + 2];
            if (component.h < 1 || component.h > 2 || component.v < 1 || component.v > 2 ||
                component.quantization >= quantization_dc_.size()) {
                invalid("Invalid JPEG component sampling or table.");
            }
            if (std::ranges::any_of(components.first(i),
                                    [&](const Component& previous) { return previous.id == component.id; })) {
                invalid("Duplicate JPEG frame component.");
            }
            max_h_ = std::max(max_h_, component.h);
            max_v_ = std::max(max_v_, component.v);
            blocks += component.h * component.v;
        }
        if (blocks > 10) {
            invalid("Too many JPEG blocks per MCU.");
        }
        mcu_columns_ = divide_up(width_, block_edge * max_h_);
        mcu_rows_ = divide_up(height_, block_edge * max_v_);
        for (auto& component : components) {
            component.columns = divide_up(width_ * component.h, block_edge * max_h_);
            component.rows = divide_up(height_ * component.v, block_edge * max_v_);
            component.stride = mcu_columns_ * component.h;
        }
    }

    void read_quantization(std::span<const uint8_t> tables) {
        if (tables.empty()) {
            invalid("Empty JPEG quantization segment.");
        }
        while (!tables.empty()) {
            const unsigned selector = tables[0];
            const size_t id = selector & 15U;
            const size_t precision = selector >> 4U;
            if (id >= quantization_dc_.size() || precision > 1) {
                invalid("Invalid JPEG quantization table selector.");
            }
            const size_t length = 1 + 64 * (precision + 1);
            if (tables.size() < length) {
                invalid("Incomplete JPEG quantization table.");
            }
            for (size_t i = 0; i < 64; ++i) {
                const unsigned value = precision == 0 ? tables[i + 1] : read_u16(tables, 1 + i * 2);
                if (value == 0) {
                    invalid("Invalid zero JPEG quantization value.");
                }
                if (i == 0) {
                    quantization_dc_[id] = value;
                }
            }
            tables = tables.subspan(length);
        }
    }

    void read_huffman(std::span<const uint8_t> tables) {
        if (tables.empty()) {
            invalid("Empty JPEG Huffman segment.");
        }
        while (!tables.empty()) {
            constexpr size_t header_bytes = 17;
            if (tables.size() < header_bytes) {
                invalid("Incomplete JPEG Huffman table.");
            }
            const unsigned selector = tables[0];
            const size_t id = selector & 15U;
            const size_t kind = selector >> 4U;
            if (id > 3 || kind > 1) {
                invalid("Invalid JPEG Huffman table selector.");
            }
            const auto counts = tables.subspan(1, 16);
            size_t count = 0;
            for (const uint8_t length_count : counts) {
                count += length_count;
            }
            if (count == 0 || count > 256 || count > tables.size() - header_bytes) {
                invalid("Invalid JPEG Huffman symbol count.");
            }
            const auto symbols = tables.subspan(header_bytes, count);
            for (const unsigned symbol : symbols) {
                const unsigned size = symbol & 15U;
                if (kind == 0 ? symbol > 11 : size > 10 || (size == 0 && symbol != 0 && symbol != 0xF0)) {
                    invalid("Invalid sequential JPEG Huffman symbol.");
                }
            }
            huffman_[kind * 4 + id].assign(tables.subspan(1, counts.size() + symbols.size()));
            tables = tables.subspan(header_bytes + count);
        }
    }

    void read_scan(std::span<const uint8_t> scan) {
        if (component_count_ == 0 || scan.size() < 4) {
            invalid("Missing JPEG frame or scan header.");
        }
        const size_t count = scan[0];
        if (count == 0 || count > component_count_ || scan.size() != 4 + count * 2) {
            invalid("Invalid JPEG scan components.");
        }
        const auto parameters = scan.last(3);
        if (parameters[0] != 0 || parameters[1] != 63 || parameters[2] != 0) {
            invalid("Invalid sequential JPEG scan parameters.");
        }

        std::array<Component*, 3> selected{};
        const auto scan_components = std::span{selected}.first(count);
        const auto components = frame_components();
        for (size_t i = 0; i < count; ++i) {
            const uint8_t id = scan[1 + i * 2];
            const auto found = std::ranges::find(components, id, &Component::id);
            if (found == components.end()) {
                invalid("Unknown JPEG scan component.");
            }
            auto& component = *found;
            if (std::ranges::find(scan_components.first(i), &component) != scan_components.first(i).end()) {
                invalid("Duplicate JPEG scan component.");
            }
            scan_components[i] = &component;
            const unsigned selector = scan[2 + i * 2];
            component.dc_table = selector >> 4U;
            component.ac_table = selector & 15U;
            if (component.decoded || component.dc_table > 3 || component.ac_table > 3 ||
                quantization_dc_[component.quantization] == 0 || !huffman_[component.dc_table].defined ||
                !huffman_[4 + component.ac_table].defined) {
                invalid("Missing JPEG table or repeated component scan.");
            }
        }
        for (auto* component : scan_components) {
            component->prediction = 0;
            component->samples.resize(sample_count(component->stride, mcu_rows_ * component->v));
        }
        read_scan_blocks(scan_components);
        for (auto* component : scan_components) {
            component->decoded = true;
        }
    }

    void read_scan_blocks(std::span<Component*> scan) {
        const bool interleaved = scan.size() > 1;
        const size_t columns = interleaved ? mcu_columns_ : scan.front()->columns;
        const size_t rows = interleaved ? mcu_rows_ : scan.front()->rows;
        EntropyReader entropy(reader_);
        size_t mcu = 0;
        unsigned restart = 0;
        for (size_t y = 0; y < rows; ++y) {
            for (size_t x = 0; x < columns; ++x, ++mcu) {
                if (restart_interval_ != 0 && mcu != 0 && mcu % restart_interval_ == 0) {
                    entropy.restart(restart);
                    restart = (restart + 1U) & 7U;
                    for (auto* component : scan) {
                        component->prediction = 0;
                    }
                }
                for (auto* component : scan) {
                    const size_t h = interleaved ? component->h : 1;
                    const size_t v = interleaved ? component->v : 1;
                    for (size_t by = 0; by < v; ++by) {
                        for (size_t bx = 0; bx < h; ++bx) {
                            const size_t index = (y * v + by) * component->stride + x * h + bx;
                            component->samples[index] = read_block(*component, entropy);
                        }
                    }
                }
            }
        }
        entropy.align();
    }

    uint8_t read_block(Component& component, EntropyReader& entropy) const {
        const unsigned size = huffman_[component.dc_table].read(entropy);
        const unsigned value = entropy.read_bits(size);
        int delta = static_cast<int>(value);
        if (size != 0 && value < (1U << (size - 1))) {
            delta -= static_cast<int>((1U << size) - 1U);
        }
        component.prediction += delta;
        unsigned coefficient = 1;
        while (coefficient < 64) {
            const unsigned symbol = huffman_[4 + component.ac_table].read(entropy);
            if (symbol == 0) {
                break;
            }
            const unsigned ac_size = symbol & 15U;
            coefficient += ac_size == 0 ? 16U : (symbol >> 4U) + 1U;
            if (coefficient > 64) {
                invalid("JPEG AC run exceeds its block.");
            }
            entropy.read_bits(ac_size);
        }
        const int64_t dc = component.prediction * quantization_dc_[component.quantization];
        return channel(static_cast<double>(dc) / 8.0 + 128.0);
    }

    uint8_t sample(const Component& component, size_t x, size_t y) const noexcept {
        return component.samples[y * component.v / max_v_ * component.stride + x * component.h / max_h_];
    }

    JpegReader reader_;
    size_t width_{};
    size_t height_{};
    size_t component_count_{};
    size_t max_h_{};
    size_t max_v_{};
    size_t mcu_columns_{};
    size_t mcu_rows_{};
    size_t restart_interval_{};
    std::array<Component, 3> components_{};
    std::array<unsigned, 4> quantization_dc_{};
    std::array<HuffmanTable, 8> huffman_{};
};

template <typename Operation> khaoz_status read_jpeg(khaoz_image_info& info, Operation operation) {
    try {
        return operation();
    } catch (const JpegRefusal& refusal) {
        info.reason = refusal.reason;
        abi::set_last_error(refusal.what());
        return refusal.status;
    }
}

} // namespace

khaoz_status probe_jpeg_thumbnail(std::span<const uint8_t> encoded, khaoz_image_info& info) {
    return read_jpeg(info, [&] {
        JpegThumbnailDecoder decoder(encoded);
        decoder.read_header(info);
        return KHAOZ_OK;
    });
}

khaoz_status decode_jpeg_thumbnail(std::span<const uint8_t> encoded, uint8_t* rgba, uint64_t capacity,
                                   khaoz_image_info& info) {
    return read_jpeg(info, [&] {
        JpegThumbnailDecoder decoder(encoded);
        decoder.read_header(info);
        if (capacity < info.rgba_bytes) {
            throw JpegRefusal{KHAOZ_ERROR_INSUFFICIENT_CAPACITY, KHAOZ_IMAGE_REASON_CAPACITY,
                              "JPEG thumbnail exceeds the RGBA capacity."};
        }
        decoder.read_scans();
        decoder.write_rgba({rgba, static_cast<size_t>(info.rgba_bytes)}, info);
        return KHAOZ_OK;
    });
}

} // namespace khaoz::image
