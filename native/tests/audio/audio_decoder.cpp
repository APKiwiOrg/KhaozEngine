#define DOCTEST_CONFIG_IMPLEMENT_WITH_MAIN
#include <doctest/doctest.h>

#include "khaoz/khaoz_audio.h"

#include <algorithm>
#include <array>
#include <filesystem>
#include <fstream>
#include <limits>
#include <optional>
#include <vector>

namespace {

class TestFile {
    std::filesystem::path path_;

  public:
    explicit TestFile(const char8_t* filename) : path_(filename) { std::filesystem::remove(path_); }
    ~TestFile() {
        std::error_code error;
        std::filesystem::remove(path_, error);
    }

    struct WavHeader {
        uint16_t channels;
        uint32_t declared_bytes;
        uint16_t bits = 16;
        std::optional<uint32_t> trailing_chunk_bytes = std::nullopt;
    };

    void wav(WavHeader header, const std::array<int16_t, 6>& pcm) {
        const auto [channels, declared_bytes, bits, trailing_chunk_bytes] = header;
        std::ofstream stream(path_, std::ios::binary);
        const auto u16 = [&stream](uint16_t value) {
            stream.put(static_cast<char>(value & 255u));
            stream.put(static_cast<char>(static_cast<uint32_t>(value) >> 8u));
        };
        const auto u32 = [&u16](uint32_t value) {
            u16(static_cast<uint16_t>(value));
            u16(static_cast<uint16_t>(value >> 16u));
        };
        stream.write("RIFF", 4);
        u32(36 + declared_bytes + (trailing_chunk_bytes ? 12u : 0u));
        stream.write("WAVEfmt ", 8);
        u32(16);
        u16(1);
        u16(channels);
        u32(22050);
        u32(22050u * channels * 2);
        u16(static_cast<uint16_t>(channels * 2));
        u16(bits);
        stream.write("data", 4);
        u32(declared_bytes);
        for (const auto sample : pcm) {
            u16(static_cast<uint16_t>(sample));
        }
        if (trailing_chunk_bytes) {
            stream.write("JUNK", 4);
            u32(*trailing_chunk_bytes);
            stream.write("abc\0", 4);
        }
        REQUIRE(stream.good());
    }

    void directory() { REQUIRE(std::filesystem::create_directory(path_)); }

    void empty() {
        const std::ofstream stream(path_, std::ios::binary);
        REQUIRE(stream.good());
    }

    void append(const char* source) {
        std::ifstream input(source, std::ios::binary);
        std::ofstream output(path_, std::ios::binary | std::ios::app);
        REQUIRE(input.good());
        output << input.rdbuf();
        REQUIRE(output.good());
    }

    void remove_tail(uintmax_t bytes) {
        std::filesystem::resize_file(path_, std::filesystem::file_size(path_) - bytes);
    }
};

class OpenDecoder {
  public:
    khaoz_audio_decoder_info info{};
    khaoz_status status;

    explicit OpenDecoder(const char* path) {
        const khaoz_audio_decoder_desc desc{sizeof(khaoz_audio_decoder_desc), KHAOZ_AUDIO_DECODER_DESC_VERSION, path};
        status = khaoz_audio_decoder_open(&desc, &info);
    }

    ~OpenDecoder() {
        if (info.decoder != 0) {
            khaoz_audio_decoder_close(info.decoder);
        }
    }

    OpenDecoder(const OpenDecoder&) = delete;
    OpenDecoder& operator=(const OpenDecoder&) = delete;
};

constexpr std::array<int16_t, 6> pcm = {101, -203, 307, -409, 503, -601};

TEST_CASE("WAV reads in frames with bounded writes and a distinct end of stream") {
    uint16_t channels = 1;
    SUBCASE("mono") { channels = 1; }
    SUBCASE("stereo Unicode path") { channels = 2; }
    TestFile asset(u8"音録.wav");
    asset.wav({.channels = channels, .declared_bytes = sizeof(pcm)}, pcm);
    OpenDecoder decoder("音録.wav");
    REQUIRE(decoder.status == KHAOZ_OK);
    CHECK(decoder.info.channels == channels);
    CHECK(decoder.info.sample_rate == 22050);
    REQUIRE(decoder.info.decoder != 0);

    std::array<int16_t, 8> buffer{};
    khaoz_audio_decoder_read_result result{};
    REQUIRE(khaoz_audio_decoder_read(decoder.info.decoder, buffer.data(), 1, &result) == KHAOZ_OK);
    CHECK(result.frames_written == 1);
    CHECK(result.end_of_stream == 0);
    CHECK(std::equal(buffer.begin(), buffer.begin() + channels, pcm.begin()));
    CHECK(buffer[channels] == 0);

    REQUIRE(khaoz_audio_decoder_read(decoder.info.decoder, buffer.data() + channels, 3, &result) == KHAOZ_OK);
    CHECK(result.frames_written == std::min(3u, 6u / channels - 1));
    REQUIRE(khaoz_audio_decoder_read(decoder.info.decoder, buffer.data() + std::min(4u * channels, 6u), 1, &result) ==
            KHAOZ_OK);
    if (channels == 1) {
        REQUIRE(khaoz_audio_decoder_read(decoder.info.decoder, buffer.data() + 5, 2, &result) == KHAOZ_OK);
    }
    CHECK(std::equal(pcm.begin(), pcm.end(), buffer.begin()));
    CHECK(buffer[6] == 0);
    REQUIRE(khaoz_audio_decoder_read(decoder.info.decoder, buffer.data() + 6, 1, &result) == KHAOZ_OK);
    CHECK(result.frames_written == 0);
    CHECK(result.end_of_stream == 1);
    CHECK(result.reason == KHAOZ_AUDIO_DECODE_NONE);

    const auto handle = decoder.info.decoder;
    REQUIRE(khaoz_audio_decoder_close(handle) == KHAOZ_OK);
    decoder.info.decoder = 0;
    CHECK(khaoz_audio_decoder_read(handle, buffer.data(), 1, &result) == KHAOZ_ERROR_STALE_HANDLE);
    CHECK(khaoz_audio_decoder_close(handle) == KHAOZ_ERROR_STALE_HANDLE);
}

TEST_CASE("Bad sources report reasons without disturbing a valid decoder") {
    TestFile good(u8"companion.wav");
    good.wav({.channels = 2, .declared_bytes = sizeof(pcm)}, pcm);
    OpenDecoder valid("companion.wav");
    REQUIRE(valid.status == KHAOZ_OK);

    SUBCASE("missing file") {
        TestFile missing(u8"missing.wav");
        OpenDecoder invalid("missing.wav");
        CHECK(invalid.status == KHAOZ_ERROR_FAULTED);
        CHECK(invalid.info.reason == KHAOZ_AUDIO_DECODE_MISSING_FILE);
        CHECK(invalid.info.decoder == 0);
    }
    SUBCASE("I/O refusal") {
        TestFile directory(u8"directory.wav");
        directory.directory();
        OpenDecoder invalid("directory.wav");
        CHECK(invalid.status == KHAOZ_ERROR_FAULTED);
        CHECK(invalid.info.reason == KHAOZ_AUDIO_DECODE_IO_FAULT);
        CHECK(invalid.info.decoder == 0);
    }
    SUBCASE("invalid Vorbis source") {
        TestFile invalid_file(u8"invalid.ogg");
        auto reason = KHAOZ_AUDIO_DECODE_MALFORMED_DATA;
        SUBCASE("empty file") { invalid_file.empty(); }
        SUBCASE("unrecognized capture pattern") {
            invalid_file.wav({.channels = 2, .declared_bytes = sizeof(pcm)}, pcm);
        }
        SUBCASE("I/O refusal") {
            invalid_file.directory();
            reason = KHAOZ_AUDIO_DECODE_IO_FAULT;
        }
        OpenDecoder invalid("invalid.ogg");
        CHECK(invalid.status == KHAOZ_ERROR_FAULTED);
        CHECK(invalid.info.reason == reason);
        CHECK(invalid.info.decoder == 0);
    }
    SUBCASE("unsupported extension") {
        TestFile unsupported(u8"unsupported.aiff");
        unsupported.wav({.channels = 2, .declared_bytes = sizeof(pcm)}, pcm);
        OpenDecoder invalid("unsupported.aiff");
        CHECK(invalid.status == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(invalid.info.reason == KHAOZ_AUDIO_DECODE_UNSUPPORTED_FORMAT);
        CHECK(invalid.info.decoder == 0);
    }
    SUBCASE("unsupported bit depth") {
        TestFile converted(u8"converted.wav");
        converted.wav({.channels = 2, .declared_bytes = sizeof(pcm), .bits = 8}, pcm);
        OpenDecoder invalid("converted.wav");
        CHECK(invalid.status == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(invalid.info.reason == KHAOZ_AUDIO_DECODE_UNSUPPORTED_FORMAT);
        CHECK(invalid.info.decoder == 0);
    }
    SUBCASE("negative RIFF chunk length") {
        TestFile negative(u8"negative.wav");
        negative.wav({.channels = 2, .declared_bytes = std::numeric_limits<uint32_t>::max() - 3}, pcm);
        OpenDecoder invalid("negative.wav");
        CHECK(invalid.status == KHAOZ_ERROR_FAULTED);
        CHECK(invalid.info.reason == KHAOZ_AUDIO_DECODE_MALFORMED_DATA);
        CHECK(invalid.info.decoder == 0);
    }
    SUBCASE("RIFF chunk after PCM") {
        uint32_t declared = 3;
        SUBCASE("padded metadata") {}
        SUBCASE("negative size") { declared = std::numeric_limits<uint32_t>::max(); }
        SUBCASE("size beyond EOF") { declared = 5; }

        TestFile wav(u8"trailing.wav");
        wav.wav({.channels = 2, .declared_bytes = sizeof(pcm), .trailing_chunk_bytes = declared}, pcm);
        OpenDecoder decoder("trailing.wav");
        if (declared == 3) {
            REQUIRE(decoder.status == KHAOZ_OK);
            std::array<int16_t, 6> output{};
            khaoz_audio_decoder_read_result result{};
            CHECK(khaoz_audio_decoder_read(decoder.info.decoder, output.data(), 3, &result) == KHAOZ_OK);
            CHECK(result.frames_written == 3);
            CHECK(result.end_of_stream == 1);
            CHECK(output == pcm);
        } else {
            CHECK(decoder.status == KHAOZ_ERROR_FAULTED);
            CHECK(decoder.info.reason == KHAOZ_AUDIO_DECODE_MALFORMED_DATA);
            CHECK(decoder.info.decoder == 0);
        }
    }
    SUBCASE("truncated PCM") {
        TestFile truncated(u8"truncated.wav");
        truncated.wav({.channels = 2, .declared_bytes = sizeof(pcm) + 4}, pcm);
        OpenDecoder invalid("truncated.wav");
        REQUIRE(invalid.status == KHAOZ_OK);
        std::array<int16_t, 8> buffer{};
        khaoz_audio_decoder_read_result result{};
        REQUIRE(khaoz_audio_decoder_read(invalid.info.decoder, buffer.data(), 2, &result) == KHAOZ_OK);
        CHECK(result.frames_written == 2);
        CHECK(khaoz_audio_decoder_read(invalid.info.decoder, buffer.data(), 2, &result) == KHAOZ_ERROR_FAULTED);
        CHECK(result.frames_written == 1);
        CHECK(result.end_of_stream == 0);
        CHECK(result.reason == KHAOZ_AUDIO_DECODE_MALFORMED_DATA);
        CHECK(khaoz_audio_decoder_read(invalid.info.decoder, buffer.data(), 2, &result) == KHAOZ_ERROR_FAULTED);
        CHECK(result.frames_written == 0);
        CHECK(result.end_of_stream == 0);
    }
    SUBCASE("truncated Vorbis or MP3") {
        const char* fixture = nullptr;
        const char8_t* output = nullptr;
        const char* path = nullptr;
        SUBCASE("Vorbis") {
            fixture = "fixtures/stereo.ogg";
            output = u8"cut.ogg";
            path = "cut.ogg";
        }
        SUBCASE("MP3") {
            fixture = "fixtures/stereo.mp3";
            output = u8"cut.mp3";
            path = "cut.mp3";
        }
        TestFile truncated(output);
        truncated.append(fixture);
        truncated.remove_tail(30);
        OpenDecoder invalid(path);
        REQUIRE(invalid.status == KHAOZ_OK);
        CHECK(invalid.info.channels == 2);
        std::array<int16_t, 386> buffer{};
        khaoz_audio_decoder_read_result result{};
        khaoz_status status = KHAOZ_OK;
        for (int block = 0; block < 100 && status == KHAOZ_OK && result.end_of_stream == 0; ++block) {
            status = khaoz_audio_decoder_read(invalid.info.decoder, buffer.data(), 193, &result);
        }
        CHECK(status == KHAOZ_ERROR_FAULTED);
        CHECK(result.end_of_stream == 0);
        CHECK(result.reason == KHAOZ_AUDIO_DECODE_MALFORMED_DATA);
    }

    std::array<int16_t, 2> buffer{};
    khaoz_audio_decoder_read_result result{};
    REQUIRE(khaoz_audio_decoder_read(valid.info.decoder, buffer.data(), 1, &result) == KHAOZ_OK);
    CHECK(result.frames_written == 1);
    CHECK(buffer[0] == pcm[0]);
    CHECK(buffer[1] == pcm[1]);
}

TEST_CASE("MP3 framing preserves complete PCM before EOF or a short frame") {
    TestFile asset(u8"framing.mp3");
    std::ofstream file("framing.mp3", std::ios::binary);
    struct FrameRun {
        size_t count;
        size_t length;
        char bitrate_field = 0;
    };
    const auto silent_frames = [&file](FrameRun run) {
        std::vector<char> frame(run.length);
        frame[0] = '\xff';
        frame[1] = '\xfb';
        frame[2] = run.bitrate_field;
        frame[3] = '\xc0';
        for (size_t i = 0; i < run.count; ++i) {
            file.write(frame.data(), static_cast<std::streamsize>(run.length));
        }
    };
    uint32_t complete_frames = 0;
    bool truncated = false;
    SUBCASE("third free-format header establishes spacing before a short frame") {
        silent_frames({.count = 2, .length = 208});
        silent_frames({.count = 1, .length = 4});
        complete_frames = 2;
        truncated = true;
    }
    SUBCASE("free-format run after a gap has a different frame size") {
        silent_frames({.count = 5, .length = 208});
        file.put(0);
        silent_frames({.count = 4, .length = 313});
        complete_frames = 9;
    }
    SUBCASE("anchored free format follows the longest header chain") {
        complete_frames = 5;
        SUBCASE("equal chain lengths prefer the larger spacing") { complete_frames = 3; }
        SUBCASE("more physical frames than ancillary headers") {}
        silent_frames({.count = complete_frames, .length = 208});
        file.seekp(64);
        file.write("\xff\xfb\0\xc0", 4);
        file.seekp(128);
        file.write("\xff\xfb\0\0", 4);
    }
    SUBCASE("a confirmed free-format size takes precedence after a gap") {
        silent_frames({.count = 5, .length = 208});
        file.put(0);
        const auto suffix = file.tellp();
        silent_frames({.count = 5, .length = 208});
        for (const auto offset : {64, 128, 192, 256, 320, 384}) {
            file.seekp(suffix + static_cast<std::streamoff>(offset));
            file.write("\xff\xfb\0\xc0", 4);
        }
        complete_frames = 10;
    }
    SUBCASE("version-one VBRI clears the Xing count") {
        silent_frames({.count = 3, .length = 208, .bitrate_field = 0x50});
        file.seekp(21);
        file.write("Xing\0\0\0\1\0\0\0\2", 12);
        file.seekp(36);
        file.write("VBRI\0\1", 6);
        complete_frames = 3;
    }
    file.close();
    REQUIRE(file.good());
    OpenDecoder decoder("framing.mp3");
    REQUIRE(decoder.status == KHAOZ_OK);
    REQUIRE(decoder.info.channels == 1);
    std::array<int16_t, 1152> samples{};
    khaoz_audio_decoder_read_result result{};
    for (uint32_t i = 0; i < complete_frames; ++i) {
        REQUIRE(khaoz_audio_decoder_read(decoder.info.decoder, samples.data(), 1152, &result) == KHAOZ_OK);
        REQUIRE(result.frames_written == 1152);
    }
    const auto status = khaoz_audio_decoder_read(decoder.info.decoder, samples.data(), 1152, &result);
    CHECK(status == (truncated ? KHAOZ_ERROR_FAULTED : KHAOZ_OK));
    CHECK(result.reason == (truncated ? KHAOZ_AUDIO_DECODE_MALFORMED_DATA : KHAOZ_AUDIO_DECODE_NONE));
    CHECK(result.end_of_stream == (truncated ? 0u : 1u));
    CHECK(result.frames_written == 0);
}

TEST_CASE("Compressed mono and stereo decode incrementally") {
    const char* path = nullptr;
    uint32_t channels = 1;
    uint32_t frames = 12348;
    TestFile chained(u8"chained.ogg");
    SUBCASE("first logical Vorbis stream") {
        chained.append("fixtures/mono.ogg");
        chained.append("fixtures/stereo.ogg");
        path = "chained.ogg";
    }
    SUBCASE("mono Vorbis") { path = "fixtures/mono.ogg"; }
    SUBCASE("stereo Vorbis") {
        path = "fixtures/stereo.ogg";
        channels = 2;
    }
    SUBCASE("mono MP3") {
        path = "fixtures/mono.mp3";
        frames = 13824;
    }
    SUBCASE("stereo MP3") {
        path = "fixtures/stereo.mp3";
        channels = 2;
        frames = 13824;
    }
    OpenDecoder decoder(path);
    REQUIRE(decoder.status == KHAOZ_OK);
    REQUIRE(decoder.info.channels == channels);
    CHECK(decoder.info.sample_rate == 44100);
    constexpr uint32_t capacity = 193;
    std::array<int16_t, capacity * 2 + 1> buffer{};
    khaoz_audio_decoder_read_result result{};
    uint32_t total = 0;
    bool has_signal = false;
    for (int block = 0; block < 100 && !result.end_of_stream; ++block) {
        buffer.fill(-32768);
        REQUIRE(khaoz_audio_decoder_read(decoder.info.decoder, buffer.data(), capacity, &result) == KHAOZ_OK);
        REQUIRE(result.frames_written <= capacity);
        const auto end = buffer.begin() + static_cast<size_t>(result.frames_written) * channels;
        CHECK(*end == -32768);
        has_signal = has_signal || std::any_of(buffer.begin(), end, [](int16_t sample) { return sample != 0; });
        total += result.frames_written;
    }
    CHECK(result.end_of_stream == 1);
    CHECK(total == frames);
    CHECK(has_signal);
}

} // namespace
