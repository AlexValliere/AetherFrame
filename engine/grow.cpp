// Grows separate hairs in the locks of a haircut.
//
// The game draws a lock as a strip with hairs painted on it. Here the strip only says where the lock is and which way it runs.
// The lock itself is made of wisps: a few hairs that stay together, somewhere in the lock's thickness. A wisp follows the painted hairs
// from triangle to triangle, and later moves with those triangles.
#define NOMINMAX
#include <algorithm>
#include <array>
#include <cmath>
#include <execution>
#include <map>
#include <random>
#include <unordered_map>
#include "hair.h"

namespace hair {

struct V { float x = 0, y = 0, z = 0; float &operator[](int i) { return (&x)[i]; } };
static V operator+(V a, V b) { return {a.x + b.x, a.y + b.y, a.z + b.z}; }
static V operator-(V a, V b) { return {a.x - b.x, a.y - b.y, a.z - b.z}; }
static V operator*(V a, float s) { return {a.x * s, a.y * s, a.z * s}; }
static float dot(V a, V b) { return a.x * b.x + a.y * b.y + a.z * b.z; }
static float length(V a) { return sqrtf(dot(a, a)); }
static V cross(V a, V b) { return {a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x}; }

static constexpr float STEP = .001f, DEEP = .005f;              // in metres: how finely a hair is followed, and how thick a lock can be under its strip
static constexpr float REACH = .016f, CLEAR = .0006f;           // how far from a strip the rest of the character matters, and how far from it hairs stay
static constexpr float UNIT = 50000;            // of a point's distance from its triangle, in a metre
static constexpr float ROOT = .01f, SINK = .002f;
static constexpr float EDGE = 6;                // texels from the outline of a lock where its hairs turn to follow it
static constexpr size_t SEAM = 4;               // steps without paint, as between two pieces of a lock

// Where the painted hairs are and which way they run.
struct Painted {
    int width, height;
    const Picture &normal;
    std::vector<float> inside;                  // how far from the lock's edge
    std::vector<V> along;
    std::vector<uint8_t> shade;

    Painted(const Picture &normal, const Picture &mask) : width(normal.width), height(normal.height), normal(normal), inside(width * height), along(inside.size()), shade(inside.size()) {
        int size = width * height;
        for (int i = 0; i < size; i++) inside[i] = normal.pixels[4 * i + 3] > 50 ? 1e6f : 0;
        for (int sign : {1, -1}) for (int k = 0; k < size; k++) {
            int i = sign > 0 ? k : size - 1 - k;
            for (auto [dx, dy, d] : {std::tuple{-1, 0, 1.f}, {0, -1, 1.f}, {-1, -1, 1.414f}, {1, -1, 1.414f}}) {
                int x = i % width + sign * dx, y = i / width + sign * dy;
                inside[i] = std::min(inside[i], x < 0 || y < 0 || x >= width || y >= height ? d : inside[y * width + x] + d);
            }
        }
        std::vector<float> paint(size), in(size), turns[3]; for (auto &t : turns) t.resize(size);
        for (int i = 0; i < size; i++) {
            in[i] = inside[i] >= 3;             // the lock's outline is no hair
            paint[i] = in[i] * mask.pixels[4 * ((i / width * mask.height / height) * mask.width + i % width * mask.width / width)] / 255.f;
        }
        auto lighter = [&](int reach) {         // than around. Locks are painted darker at their ends, which says nothing about the hairs.
            auto around = paint, share = in; blur(around, reach, 2); blur(share, reach, 2);
            for (int i = 0; i < size; i++) around[i] = in[i] ? paint[i] - around[i] / share[i] : 0;
            return around;
        };
        auto streaks = lighter(6); for (int i = 0; i < size; i++) shade[i] = static_cast<uint8_t>(255 * std::clamp(.5f + streaks[i], 0.f, 1.f));
        paint = lighter(2);
        // Painted hairs are two dots wide, which simple differences see as leaning too far. These don't (Farid and Simoncelli, 2004).
        static constexpr float SOFT[] = {.037659f, .249153f, .426375f, .249153f, .037659f}, SLOPE[] = {-.109604f, -.276691f, 0, .276691f, .109604f};
        for (int i = 2 * width + 2; i < size - 2 * width - 2; i++) if (in[i]) {
            float gx = 0, gy = 0;
            for (int y = 0; y < 5; y++) for (int x = 0; x < 5; x++) { float p = paint[i + (y - 2) * width + x - 2]; gx += p * SLOPE[x] * SOFT[y]; gy += p * SOFT[x] * SLOPE[y]; }
            turns[0][i] = gx * gx; turns[1][i] = gx * gy; turns[2][i] = gy * gy;
        }
        for (auto &t : turns) blur(t, 2, 2);
        for (int i = 0; i < size; i++) {
            float across = .5f * atan2f(2 * turns[1][i], turns[0][i] + 1e-7f - turns[2][i]);        // straight down where nothing is painted
            V way{-sinf(across), cosf(across)};
            if (int x = i % width, y = i / width; inside[i] < EDGE && x && y && x < width - 1 && y < height - 1) {          // hairs don't leave a lock at its sides
                V out{inside[i - 1] - inside[i + 1], inside[i - width] - inside[i + width]}; float l = length(out), leaving = l > 0 ? dot(way, out) / l : 0;
                if (l > 0 && fabsf(out.y) < .7f * l && fabsf(leaving) < .9f) way = way - out * (leaving / l * (1 - inside[i] / EDGE));
                way = way * (1 / length(way));
            }
            along[i] = way;
        }
    }
    void blur(std::vector<float> &t, int reach, int times) const {
        for (int pass = 0; pass < 2 * times; pass++) {
            auto from = t; int step = pass % 2 ? width : 1;
            for (int i = 0; i < static_cast<int>(t.size()); i++) {
                float sum = 0;
                for (int k = -reach; k <= reach; k++) if (int j = i + k * step; j >= 0 && j < static_cast<int>(t.size())) sum += from[j];
                t[i] = sum / (2 * reach + 1);
            }
        }
    }
    int texel(V at) const { return std::clamp(static_cast<int>(at.y), 0, height - 1) * width + std::clamp(static_cast<int>(at.x), 0, width - 1); }
};

struct Spot { int triangle; V weights; float down, under = 0, over = 0; };     // under, over: how far the rest of the character is

struct Haircut {
    const Painted &painted;
    std::vector<V> place, uv, normal;
    std::vector<int> across;                    // the side on the other side of each side
    const std::vector<bool> &fur;               // triangles without hairs

    static uint64_t key(V p) { auto n = [](float f) { return static_cast<uint64_t>(llroundf(f * 20000) & 0x1FFFFF); }; return n(p.x) << 42 | n(p.y) << 21 | n(p.z); }

    Haircut(const std::vector<Corner> &corners, const std::vector<bool> &fur, const Painted &painted) : painted(painted), across(corners.size(), -1), fur(fur) {
        for (auto &c : corners) { place.push_back({c.place[0], c.place[1], c.place[2]}); uv.push_back({c.uv[0] * painted.width, c.uv[1] * painted.height}); normal.push_back({c.normal[0], c.normal[1], c.normal[2]}); }
        std::map<std::pair<uint64_t, uint64_t>, std::vector<int>> sides;
        for (int i = 0; i < static_cast<int>(corners.size()); i++) sides[std::minmax(key(place[i]), key(place[next(i)]))].push_back(i);
        for (auto &[k, s] : sides) for (;;) {        // several locks can meet there: the smoothest way on goes first
            float best = .3f; int a = -1, b = -1;
            for (int i : s) for (int j : s) if (i < j && across[i] < 0 && across[j] < 0)
                if (float smooth = -dot(inward(i), inward(j)); smooth > best) { best = smooth; a = i; b = j; }
            if (a < 0) break;
            across[a] = b; across[b] = a;
        }
    }
    static int next(int corner) { return corner / 3 * 3 + (corner + 1) % 3; }
    V inward(int side) const {                  // from a side, at a right angle
        V along = place[next(side)] - place[side], in = place[next(next(side))] - place[side];
        in = in - along * (dot(in, along) / std::max(dot(along, along), 1e-12f));
        return in * (1 / std::max(length(in), 1e-9f));
    }
    template <class T> static T weigh(const std::vector<T> &of, int t, V w) { return of[3 * t] * w.x + of[3 * t + 1] * w.y + of[3 * t + 2] * w.z; }
    float size(int t) const { return length(cross(place[3 * t + 1] - place[3 * t], place[3 * t + 2] - place[3 * t])); }
    float scale(int t) const { return sqrtf(size(t) / std::max(length(cross(uv[3 * t + 1] - uv[3 * t], uv[3 * t + 2] - uv[3 * t])), 1e-6f)); }      // metres per texel

    std::vector<Spot> follow(int t, V w, float sign) const {
        std::vector<Spot> path; V last; float left = STEP; size_t solid = 0; float down = 0;
        for (int guard = 0; guard < 4000; guard++) {
            int texel = painted.texel(weigh(uv, t, w));
            if (painted.inside[texel] >= 1) solid = path.size(); else if (path.size() > solid + SEAM) break;
            if (fur[t]) break;
            V way, first, move, heading, x = uv[3 * t + 1] - uv[3 * t], y = uv[3 * t + 2] - uv[3 * t];
            float area = x.x * y.y - x.y * y.x, speed = 0;
            if (fabsf(area) < 1e-6f) break;
            for (int pass = 0; pass < 2; pass++) {          // then again as halfway through the step, or curves would drift outwards
                way = painted.along[painted.texel(weigh(uv, t, w + move * (STEP / 2)))];
                float b = (way.x * y.y - way.y * y.x) / area, c = (x.x * way.y - x.y * way.x) / area;
                move = {-b - c, b, c}; heading = weigh(place, t, move); speed = length(heading);
                if (speed < 1e-7f) break;
                V before = pass ? first : last;
                float turn = length(before) == 0 ? sign : dot(heading, before) < 0 ? -1.f : 1.f;
                way = way * turn; move = move * (turn / speed); heading = heading * (turn / speed); first = heading;
            }
            if (speed < 1e-7f) break;
            if (length(last) > 0 && dot(heading, last) < .3f) break;        // a fold
            if (way.y * down < 0) break;             // two locks start or end there
            down = 0;
            last = heading;

            float reach = left; int side = -1;
            for (int k = 0; k < 3; k++) if (move[k] < 0 && w[k] / -move[k] < reach) { reach = w[k] / -move[k]; side = (k + 1) % 3; }      // the side opposite to that corner
            w = w + move * reach; left -= reach;
            if (left <= 1e-7f) { path.push_back({t, w, way.y}); left = STEP; }
            if (side < 0) continue;
            int from = 3 * t + side, other = across[from];
            if (other < 0) break;
            float share = w[from % 3] / std::max(w[from % 3] + w[next(from) % 3], 1e-9f);
            bool same = key(place[from]) == key(place[other]);
            if (!same) share = 1 - share;
            if (length(uv[from] - uv[same ? other : next(other)]) > 2) down = way.y;       // another lock
            t = other / 3; w = {1e-5f, 1e-5f, 1e-5f}; w[other % 3] = share; w[next(other) % 3] = 1 - share;
        }
        path.resize(solid);
        return path;
    }
};

// The rest of the character around the haircut: her skin under it and what she wears on it. Hairs grow between the two.
struct Solid {
    static constexpr float CELL = .004f;
    std::vector<V> place; std::unordered_map<uint64_t, std::vector<int>> around;
    static int cell(float f) { return static_cast<int>(floorf(f / CELL)); }
    static uint64_t key(int x, int y, int z) { auto n = [](int i) { return static_cast<uint64_t>(i & 0x1FFFFF); }; return n(x) << 42 | n(y) << 21 | n(z); }

    Solid(const std::vector<float> &kept, const Haircut &cut) {
        V low{1e6f, 1e6f, 1e6f}, high{-1e6f, -1e6f, -1e6f};
        for (V p : cut.place) for (int i = 0; i < 3; i++) { low[i] = std::min(low[i], p[i] - .02f); high[i] = std::max(high[i], p[i] + .02f); }
        for (size_t at = 0; at + 9 <= kept.size(); at += 9) {
            V c[3]; int from[3], to[3]; bool near_ = true;
            for (int i = 0; i < 9; i++) c[i / 3][i % 3] = kept[at + i];
            for (int i = 0; i < 3; i++) { auto [least, most] = std::minmax({c[0][i], c[1][i], c[2][i]}); near_ &= most >= low[i] && least <= high[i]; from[i] = cell(least - CELL / 2); to[i] = cell(most + CELL / 2); }
            if (!near_ || (to[0] - from[0] + 1) * (to[1] - from[1] + 1) * (to[2] - from[2] + 1) > 32768) continue;       // or too large to be told apart from what is around it
            for (int x = from[0]; x <= to[0]; x++) for (int y = from[1]; y <= to[1]; y++) for (int z = from[2]; z <= to[2]; z++) around[key(x, y, z)].push_back(static_cast<int>(place.size() / 3));
            place.insert(place.end(), {c[0], c[1], c[2]});
        }
    }
    float clear(V from, V way, float reach) const {     // how far the way is clear from a place
        float nearest = reach;
        for (float far_ = 0; far_ < nearest + CELL; far_ += CELL) {
            V there = from + way * std::min(far_, reach);
            auto found = around.find(key(cell(there.x), cell(there.y), cell(there.z))); if (found == around.end()) continue;
            for (int t : found->second) {
                V x = place[3 * t + 1] - place[3 * t], y = place[3 * t + 2] - place[3 * t], to = from - place[3 * t], a = cross(way, y), b = cross(to, x);
                float area = dot(x, a); if (fabsf(area) < 1e-12f) continue;
                float u = dot(to, a) / area, v = dot(way, b) / area, hit = dot(y, b) / area;
                if (u >= 0 && v >= 0 && u + v <= 1 && hit >= 0 && hit < nearest) nearest = hit;
            }
        }
        return nearest;
    }
};

// How much of the light around comes in through the other hairs.
static void open(std::vector<Point> &hairs, const Haircut &cut, const std::vector<V> &places, const std::vector<V> &normals) {
    static constexpr float CELL = .004f; static constexpr int REACH = 12;
    V low{1e6f, 1e6f, 1e6f}, high{-1e6f, -1e6f, -1e6f};
    for (V p : cut.place) for (int i = 0; i < 3; i++) { low[i] = std::min(low[i], p[i] - .01f); high[i] = std::max(high[i], p[i] + .01f); }
    int size[3]; for (int i = 0; i < 3; i++) size[i] = static_cast<int>((high[i] - low[i]) / CELL) + 1;
    std::vector<float> thick(static_cast<size_t>(size[0]) * size[1] * size[2]);
    auto at = [&](V p) -> float * {
        int c[3]; for (int i = 0; i < 3; i++) { c[i] = static_cast<int>((p[i] - low[i]) / CELL); if (p[i] < low[i] || c[i] >= size[i]) return nullptr; }
        return &thick[(static_cast<size_t>(c[2]) * size[1] + c[1]) * size[0] + c[0]];
    };
    for (size_t i = 0; i + 1 < places.size(); i++) if ((i + 1) % POINTS) {
        V step = places[i + 1] - places[i]; float reach = length(step); int pieces = static_cast<int>(reach / CELL) + 1;
        for (int k = 0; k < pieces; k++) if (float *in = at(places[i] + step * ((k + .5f) / pieces))) *in += reach / pieces;
    }
    const float block = .00014f / (CELL * CELL);        // the part of a cell's side that one metre of hair covers
    std::for_each(std::execution::par, hairs.begin(), hairs.end(), [&](Point &p) {
        size_t i = &p - hairs.data(); float sum = 0;
        for (int k = 0; k < 10; k++) {
            float y = 1 - 2 * (k + .5f) / 10, r = sqrtf(1 - y * y), a = k * 2.39996f + (i % 7); V way{r * cosf(a), y, r * sinf(a)};
            if (dot(way, normals[i]) < .1f) way = way - normals[i] * (2 * dot(way, normals[i]));
            float hidden = 0;
            for (int s = 1; s <= REACH && hidden < 4; s++) if (float *in = at(places[i] + way * (s * CELL))) hidden += *in * block; else break;
            sum += expf(-.5f * hidden) / 10;
        }
        p.open = static_cast<uint8_t>(255 * sum);
    });
}

// A hair just under another lock takes its colour, as it can show where that lock starts.
static void match(std::vector<Point> &hairs, const Haircut &cut, const std::vector<Corner> &corners, const Picture &normal) {
    static constexpr float CELL = .004f, OVER = .004f;
    std::unordered_map<uint64_t, std::vector<int>> around;
    auto at = [](float f) { return static_cast<int>(floorf(f / CELL)); };
    auto key = [](int x, int y, int z) { auto n = [](int i) { return static_cast<uint64_t>(i & 0x1FFFFF); }; return n(x) << 42 | n(y) << 21 | n(z); };
    for (int t = 0; t < static_cast<int>(cut.fur.size()); t++) if (!cut.fur[t]) {
        V c[3] = {cut.place[3 * t], cut.place[3 * t + 1], cut.place[3 * t + 2]}; int low[3], high[3];
        for (int i = 0; i < 3; i++) { auto [a, b] = std::minmax({c[0][i], c[1][i], c[2][i]}); low[i] = at(a - OVER); high[i] = at(b + OVER); }
        for (int x = low[0]; x <= high[0]; x++) for (int y = low[1]; y <= high[1]; y++) for (int z = low[2]; z <= high[2]; z++) around[key(x, y, z)].push_back(t);
    }
    std::for_each(std::execution::par, hairs.begin(), hairs.end(), [&](Point &p) {
        V w{1 - (p.b + p.c) / 65535.f, p.b / 65535.f, p.c / 65535.f}, place = cut.weigh(cut.place, p.triangle, w), up; float best = .0003f;
        for (int i = 0; i < 3; i++) { auto *n = corners[3 * p.triangle + i].normal; up = up + V{n[0], n[1], n[2]} * w[i]; }
        up = up * (1 / std::max(length(up), 1e-6f));
        auto found = around.find(key(at(place.x), at(place.y), at(place.z))); if (found == around.end()) return;
        for (int t : found->second) {
            V x = cut.place[3 * t + 1] - cut.place[3 * t], y = cut.place[3 * t + 2] - cut.place[3 * t], from = place - cut.place[3 * t], a = cross(up, y), b = cross(from, x);
            float area = dot(x, a); if (fabsf(area) < 1e-12f) continue;
            V hit{0, dot(from, a) / area, dot(up, b) / area}; hit.x = 1 - hit.y - hit.z; float above = dot(y, b) / area;
            if (above <= best || above > OVER || std::min({hit.x, hit.y, hit.z}) < 0) continue;
            int texel = cut.painted.texel(cut.weigh(cut.uv, t, hit));
            if (cut.painted.inside[texel] >= 1) { best = above; p.highlight = normal.pixels[4 * texel + 2]; }
        }
    });
}

// A slow drift sideways and outwards, as no hair is straight.
struct Drift {
    float size, turns[2][2], phase[2][2];
    template <class Any> Drift(Any &any, float size) : size(size) {
        for (auto &pair : turns) { pair[0] = 6.2832f / (.025f + .05f * any()); pair[1] = 2.3f * pair[0]; }
        for (auto &pair : phase) for (float &p : pair) p = 6.2832f * any();
    }
    float at(int way, float length) const { return size * (sinf(turns[way][0] * length + phase[way][0]) + .4f * sinf(turns[way][1] * length + phase[way][1])); }
};

Grown grow(const std::vector<Corner> &corners, const std::vector<bool> &fur, const Picture &normal, const Picture &mask, const std::vector<float> &kept, float fluff) {
    Painted painted(normal, mask); Haircut cut(corners, fur, painted); Solid solid(kept, cut);
    std::vector<float> sizes; float total = 0;
    for (size_t t = 0; t < cut.fur.size(); t++) sizes.push_back(total += cut.fur[t] ? 0 : cut.size(static_cast<int>(t)));
    Grown grown; auto &hairs = grown.hairs; if (total <= 0) return grown;
    std::vector<V> places, ups;                     // of the hairs' points: where, and which way is out of the lock

    std::mt19937 random(1); auto any = [&] { return random() / 4294967296.f; };
    auto unit = [](V v) { return v * (1 / std::max(length(v), 1e-9f)); };
    std::unordered_map<uint64_t, int> crowd;        // new wisps go where there are few hairs
    auto cell = [](V p) { auto n = [](float f) { return static_cast<uint64_t>(static_cast<int>(floorf(f / .003f)) & 0x1FFFFF); }; return n(p.x) << 42 | n(p.y) << 21 | n(p.z); };
    std::vector<std::vector<Spot>> paths(500);
    for (uint32_t tries = 0; hairs.size() < HAIRS * POINTS && tries < HAIRS; tries += static_cast<uint32_t>(paths.size())) {
        for (auto &path : paths) {
            path.clear(); int fewest = INT_MAX;
            for (int k = 0; k < 4; k++) {
                int t = static_cast<int>(std::lower_bound(sizes.begin(), sizes.end() - 1, any() * total) - sizes.begin());
                float b = any(), c = any(); if (b + c > 1) { b = 1 - b; c = 1 - c; }
                V w{1 - b - c, b, c};
                if (painted.inside[painted.texel(cut.weigh(cut.uv, t, w))] < 1) continue;
                auto found = crowd.find(cell(cut.weigh(cut.place, t, w))); int others = found == crowd.end() ? 0 : found->second;
                if (others < fewest) { path = {{t, w}}; fewest = others; }
            }
        }
        std::for_each(std::execution::par, paths.begin(), paths.end(), [&](std::vector<Spot> &path) {
            if (path.empty()) return;
            Spot seed = path[0]; path = cut.follow(seed.triangle, seed.weights, -1); auto rest = cut.follow(seed.triangle, seed.weights, 1);
            std::reverse(path.begin(), path.end());
            for (auto &s : path) s.down *= -1;
            path.insert(path.end(), rest.begin(), rest.end());
            float down = 0; for (auto &s : path) down += s.down;
            if (down < 0) std::reverse(path.begin(), path.end());
            for (size_t k = 0; k < path.size(); k++) {
                Spot &s = path[k]; if (k % 4) { s.under = path[k - 1].under; s.over = path[k - 1].over; continue; }
                V place = cut.weigh(cut.place, s.triangle, s.weights), out = unit(cut.weigh(cut.normal, s.triangle, s.weights));
                s.under = solid.clear(place, out * -1, REACH); s.over = solid.clear(place, out, REACH);
            }
        });
        for (auto &path : paths) if (path.size() >= 12 && hairs.size() < HAIRS * POINTS) {
            std::vector<V> at, out, up;
            for (auto &s : path) { at.push_back(cut.weigh(cut.place, s.triangle, s.weights)); out.push_back(unit(cut.weigh(cut.normal, s.triangle, s.weights))); }
            // No hair turns sharply. A path that does has gone on to another lock, as where the ends of two touch: its longest smooth part is kept.
            size_t from = 0, kept = 0, most = 0;
            for (size_t k = 6; k <= at.size(); k++) if (k == at.size() || dot(unit(at[k] - at[k - 1]), unit(at[k - 5] - at[k - 6])) < .4f) {
                size_t to = k == at.size() ? k : k - 3;
                if (to - from > most) { kept = from; most = to - from; }
                from = to;
            }
            if (most < 12) continue;
            path = {path.begin() + kept, path.begin() + kept + most}; at = {at.begin() + kept, at.begin() + kept + most}; out = {out.begin() + kept, out.begin() + kept + most};
            for (size_t k = 0; k < most; k++) { V sum; for (size_t j = k < 4 ? 0 : k - 4; j < std::min(k + 5, most); j++) sum = sum + out[j]; up.push_back(unit(sum)); }
            std::vector<float> under, over;         // smoothed, as a hair doesn't follow every step of what is around it
            for (size_t k = 0; k < most; k++) {
                size_t first = k < 8 ? 0 : k - 8, last = std::min(k + 9, most); float low = 0, high = 0;
                for (size_t j = first; j < last; j++) { low += path[j].under; high += path[j].over; }
                under.push_back(std::max(low / (last - first) - CLEAR, 0.f)); over.push_back(std::max(high / (last - first) - CLEAR, 0.f));
            }
            size_t count = std::min<size_t>(static_cast<size_t>(4 * powf(10, any())), HAIRS - hairs.size() / POINTS);
            float deep = any(), wide = .0003f * sqrtf(static_cast<float>(count)) * (1 + .3f * fluff); uint8_t wisp = static_cast<uint8_t>(random()); Drift together(any, .0005f);
            for (size_t h = 0; h < count; h++) {
                float angle = 6.2832f * any(), apart = sqrtf(any()), twist = 5 * (any() - .5f), end = (path.size() - 1) * (1 - .12f * any() * any());
                bool stray = any() < .03f + .05f * fluff; float lift = stray ? .002f + .008f * any() * any() : 0, lean = any() - .5f;
                Drift alone(any, stray ? .001f : .0002f + .0005f * fluff);
                for (uint32_t i = 0; i < POINTS; i++) {
                    size_t k = static_cast<size_t>(end * i / (POINTS - 1)); Spot &s = path[k]; int corner = 3 * s.triangle;
                    float t = i / (POINTS - 1.f), length = k * STEP;
                    V along = unit(at[std::min(k + 4, path.size() - 1)] - at[k < 4 ? 0 : k - 4]), side = unit(cross(along, up[k]));
                    int texel = painted.texel(cut.weigh(cut.uv, s.triangle, s.weights));
                    float thick = std::clamp((normal.pixels[4 * texel + 3] - 130) / 110.f, 0.f, 1.f);       // thin hair lies on the skin
                    float room = std::min(DEEP, .5f * cut.scale(s.triangle) * painted.inside[texel]), root = std::max(0.f, 1 - length / ROOT);
                    float r = wide * (1.5f - (1.2f - .8f * fluff) * t * t), a = angle + twist * t;         // the hairs of a wisp come together towards its end, less so when it is fluffy
                    float x = r * apart * cosf(a) + together.at(0, length) + alone.at(0, length) * (.4f + t) + lean * lift * t;
                    // The wisp keeps between her skin and what she wears: higher or flatter than it would be, if there is no room.
                    float half = .6f * r + 1.4f * together.size, squash = std::min(1.f, (under[k] + over[k]) / (2 * half));
                    float middle = std::max(std::min(-deep * room, over[k] - half * squash), half * squash - under[k]);
                    float y = middle + squash * (.6f * r * apart * sinf(a) + together.at(1, length) + alone.at(1, length) * (.4f + t)) - SINK * root * root;       // so that no lock starts in plain sight
                    V off = side * x + up[k] * std::min(thick * y + lift * t * sqrtf(t), over[k]);
                    V first = cut.place[corner + 1] - cut.place[corner]; first = unit(first - out[k] * dot(first, out[k])); V second = cross(out[k], first);
                    auto part = [](float f) { return static_cast<uint16_t>(std::clamp(f, 0.f, 1.f) * 65535); };
                    auto far16 = [](float f) { return static_cast<int16_t>(std::clamp(f * UNIT, -32767.f, 32767.f)); };
                    hairs.push_back({static_cast<uint32_t>(s.triangle), part(s.weights.y), part(s.weights.z), {far16(dot(off, first)), far16(dot(off, second)), far16(dot(off, out[k]))}, stray,
                                     255, normal.pixels[4 * texel + 2], wisp, static_cast<uint8_t>(std::min(255, normal.pixels[4 * texel + 3] * 5 / 4))});
                    places.push_back(at[k] + off); ups.push_back(out[k]);
                }
            }
            for (size_t i = 0; i < path.size(); i += 3) crowd[cell(at[i])] += static_cast<int>(count);
        }
    }
    open(hairs, cut, places, ups); match(hairs, cut, corners, normal);
    grown.under.resize(cut.fur.size() * 4);
    for (size_t c = 0; c < cut.place.size(); c++) if (!cut.fur[c / 3]) grown.under[c / 3 * 4 + c % 3] = std::max(solid.clear(cut.place[c], unit(cut.normal[c]) * -1, .007f) - CLEAR / 2, 0.f);
    return grown;
}

}
