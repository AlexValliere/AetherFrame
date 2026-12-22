// Lets the game's own shaders show traced reflections.
//
// They look up what a surface reflects in a picture of the surroundings. This adds, right after it, a look at picture 127,
// which holds what the rays found at that point of the screen. Where they found nothing, or while there is no such picture, nothing changes.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <d3dcommon.h>
#include <bit>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <string_view>
#include <vector>

using u8 = uint8_t; using u32 = uint32_t;

// The signature at the start of compiled shaders: MD5, but with the length in another place.
static void sign(std::vector<u8> &code) {
    static constexpr u8 TURNS[4][4] = {{7, 12, 17, 22}, {5, 9, 14, 20}, {4, 11, 16, 23}, {6, 10, 15, 21}};
    static const auto SINES = [] {
        std::vector<u32> s(64);
        for (int i = 0; i < 64; i++) s[i] = static_cast<u32>(static_cast<int64_t>(4294967296.0 * fabs(sin(i + 1.0))));
        return s;
    }();
    u32 sum[4] = {0x67452301, 0xefcdab89, 0x98badcfe, 0x10325476};
    auto add = [&](const u32 *block) {
        u32 a = sum[0], b = sum[1], c = sum[2], d = sum[3];
        for (int i = 0; i < 64; i++) {
            u32 f; int k;
            switch (i / 16) {
                case 0: f = (b & c) | (~b & d); k = i; break;
                case 1: f = (d & b) | (~d & c); k = (5 * i + 1) % 16; break;
                case 2: f = b ^ c ^ d; k = (3 * i + 5) % 16; break;
                default: f = c ^ (b | ~d); k = 7 * i % 16;
            }
            f += a + SINES[i] + block[k];
            a = d; d = c; c = b; b += std::rotl(f, TURNS[i / 16][i % 4]);
        }
        sum[0] += a; sum[1] += b; sum[2] += c; sum[3] += d;
    };
    const u8 *data = code.data() + 20; size_t size = code.size() - 20, rest = size % 64;
    for (size_t i = 0; i + 64 <= size; i += 64) add(reinterpret_cast<const u32 *>(data + i));
    u32 bits = static_cast<u32>(size * 8), last[16]{};
    if (rest >= 56) {
        memcpy(last, data + size - rest, rest); reinterpret_cast<u8 *>(last)[rest] = 0x80;
        add(last); memset(last, 0, sizeof last);
    } else { memcpy(last + 1, data + size - rest, rest); reinterpret_cast<u8 *>(last + 1)[rest] = 0x80; }
    last[0] = bits; last[15] = bits >> 2 | 1;
    add(last);
    memcpy(code.data() + 4, sum, 16);
}

// Returns the changed shader, or nothing if it doesn't look up reflections.
std::vector<u8> reflecting(const u8 *code, size_t size) {
    auto number = [](const u8 *p, int i = 0) { u32 n; memcpy(&n, p + 4 * i, 4); return n; };
    u32 surroundings = ~0u; const u8 *program = nullptr;
    for (u32 k = 0; k < number(code, 7); k++) {
        const u8 *part = code + number(code, 8 + k);
        if (!memcmp(part, "SHEX", 4)) program = part;
        if (memcmp(part, "RDEF", 4)) continue;
        part += 8;
        for (u32 i = 0; i < number(part, 2); i++) {
            const u8 *entry = part + number(part, 3) + 32 * i;
            if (number(entry, 1) == D3D_SIT_TEXTURE && std::string_view(reinterpret_cast<const char *>(part + number(entry))).starts_with("g_SamplerReflectionArray")) surroundings = number(entry, 5);
        }
    }
    if (surroundings == ~0u || !program) return {};

    enum { PICTURE = 127, NUMBERS = 0x68, LOOK_UP = 0x48, INPUT = 0x64, POSITION = 1 };
    std::vector<u32> in(reinterpret_cast<const u32 *>(program + 8), reinterpret_cast<const u32 *>(program + 8 + number(program, 1))), out(in.begin(), in.begin() + 2);
    u32 spare = 0, position = ~0u; int changed = 0;
    for (size_t at = 2; at < in.size();) {
        u32 kind = in[at] & 0x7FF, length = kind == 0x35 ? in[at + 1] : in[at] >> 24 & 0x7F;
        if (kind == INPUT && in[at + 3] == POSITION) position = in[at + 2];
        if (kind == NUMBERS) {
            out.insert(out.end(), {0x04001858, 0x00107000, PICTURE, 0x00005555});      // one more picture, and one more register
            spare = in[at + 1]++;
        }
        out.insert(out.end(), in.begin() + at, in.begin() + at + length);
        if (kind == LOOK_UP && position != ~0u) {
            size_t to = at; while (in[to++] >> 31);                                     // the register it fills
            bool ours = false;
            for (size_t i = to + 2; i + 1 < at + length; i++) ours |= (in[i] & 0xFF000) == 0x7000 && in[i + 1] == surroundings;
            if (ours) {
                u32 r = in[to + 1], s = spare;
                out.insert(out.end(), {
                    0x0500001B, 0x00100032, s, 0x00101046, position,                                                   // s.xy = whole number (position)
                    0x08000036, 0x001000C2, s, 0x00004002, 0, 0, 0, 0,                                          // s.zw = 0
                    0x0700002D, 0x001000F2, s, 0x00100E46, s, 0x00107E46, PICTURE,                              // s = picture at s
                    0x08000000, 0x00100072, s, 0x00100246, s, 0x80100246, 0x41, r,                              // s.xyz -= r
                    0x09000032, 0x00100072, r, 0x00100FF6, s, 0x00100246, s, 0x00100246, r,                     // r.xyz += s.w * s
                    0x08000000, 0x00100012, s, 0x8010003A, 0x41, r, 0x00004001, 0x3F800000,                     // s.x = 1 - r.w
                    0x09000032, 0x00100082, r, 0x0010003A, s, 0x0010000A, s, 0x0010003A, r});                   // r.w += s.w * s.x
                changed++;
            }
        }
        at += length;
    }
    if (!changed) return {};
    out[1] = static_cast<u32>(out.size());

    std::vector<u8> result(code, program + 4);
    auto put = [&](size_t at, u32 n) { memcpy(result.data() + at, &n, 4); };
    u32 bytes = static_cast<u32>(out.size() * 4), longer = bytes - number(program, 1);
    result.insert(result.end(), reinterpret_cast<u8 *>(&bytes), reinterpret_cast<u8 *>(&bytes + 1));
    result.insert(result.end(), reinterpret_cast<u8 *>(out.data()), reinterpret_cast<u8 *>(out.data() + out.size()));
    result.insert(result.end(), program + 8 + number(program, 1), code + size);
    put(24, static_cast<u32>(result.size()));
    for (u32 k = 0; k < number(code, 7); k++) if (code + number(code, 8 + k) > program) put(32 + 4 * k, number(code, 8 + k) + longer);
    sign(result);
    return result;
}
