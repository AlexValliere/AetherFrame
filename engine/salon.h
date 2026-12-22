#pragma once
#include <atomic>
#include <string_view>

namespace salon {

// The Salon has bright panels.
constexpr bool room(std::string_view path) {
    return path == "ffxiv/zon_z1/chr/sal3/level/sal3";
}

inline std::atomic_bool active{}, wet{};

// Benchmark g_AmbientParam. Only reflectionScale changes, never the offset,
// ambient fill, direct lights or the reflection texture shared with clothing.
struct Ambient {
    float fill[20], reflectionScale, other[19];
};
static_assert(sizeof(Ambient) == 160);
// The benchmark allocates this constant buffer on a 256-byte boundary.
constexpr bool ambientSize(unsigned size) { return size == sizeof(Ambient) || size == 256; }

enum class Surface { Other, Skin, Hair };

struct Inputs {
    bool customize, tileOrb, table, sphere, diffuse, decal;
};

constexpr Surface surface(Inputs in) {
    if (in.table || in.sphere) return Surface::Other; // clothing and eyes
    // Opaque skin already has its customized colours in the G-buffer.
    if (in.tileOrb && (in.customize ? in.diffuse && in.decal : !in.diffuse && !in.decal)) return Surface::Skin;
    if (!in.tileOrb && in.customize && !in.diffuse) return Surface::Hair;
    return Surface::Other;
}

constexpr float gain(Surface surface) {
    return surface == Surface::Hair ? .13f : surface == Surface::Skin ? .28f : 1.f;
}

}
