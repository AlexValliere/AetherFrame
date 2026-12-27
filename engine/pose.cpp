// Poses the character and makes her wet, for the character editor.
//
// Posing: each frame the game samples her animation into her skeleton's poses, lets its own changes act on them (looking at
// the camera and the like), then runs the physics of her hair, ears, tail, breasts and skirts, then draws. The turns asked for
// are added just before the physics, so that what hangs and swings reacts to the pose as it would to the game's own.
// The physics places some bones itself and undoes most of a turn given to them: sleeves, hair, earrings, the tail's end. Theirs
// are added just after it, over the way they hang, and what hangs from them follows.
// A turn is about the character's own axes, whatever the bones above it do: x runs from her right to her left, y up, z forward.
//
// Wetness: the game keeps how wet a character is from rain and from water, and up to which height, and lets it dry each frame.
// Once the game has updated it, the asked-for values replace the game's.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <MinHook.h>
#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <format>
#include <istream>
#include <iterator>
#include <mutex>
#include <optional>
#include <string>
#include <unordered_map>
#include <unordered_set>
#include <utility>
#include <vector>
#include "pose.h"
#include "salon.h"

namespace pose {

using u8 = uint8_t; using u16 = uint16_t; using i16 = int16_t; using u64 = uint64_t;

static u64 slide() { static u64 s = reinterpret_cast<u64>(GetModuleHandleW(nullptr)) - 0x140000000; return s; }
template <class T> static T at(u64 address) { return reinterpret_cast<T>(address + slide()); }
template <class T> static T &field(void *p, size_t offset) { return *reinterpret_cast<T *>(static_cast<u8 *>(p) + offset); }

struct Quat { float x, y, z, w; };
static Quat operator*(Quat a, Quat b) {
    return {a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y, a.w * b.y - a.x * b.z + a.y * b.w + a.z * b.x,
            a.w * b.z + a.x * b.y - a.y * b.x + a.z * b.w, a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z};
}
struct Place { float x, y, z; };
static Place operator+(Place a, Place b) { return {a.x + b.x, a.y + b.y, a.z + b.z}; }
static Place operator-(Place a, Place b) { return {a.x - b.x, a.y - b.y, a.z - b.z}; }
static Quat inverse(Quat q) { return {-q.x, -q.y, -q.z, q.w}; }
static Quat unit(Quat q) {
    float n = sqrtf(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
    return n > 0 ? Quat{q.x / n, q.y / n, q.z / n, q.w / n} : Quat{0, 0, 0, 1};
}
static constexpr Quat NONE{0, 0, 0, 1};
static Place operator*(Quat q, Place p) { Quat r = q * Quat{p.x, p.y, p.z, 0} * inverse(q); return {r.x, r.y, r.z}; }
static Quat about(int axis, float degrees) {
    float half = degrees * 3.14159265f / 360, s = sinf(half);
    return {axis == 0 ? s : 0, axis == 1 ? s : 0, axis == 2 ? s : 0, cosf(half)};
}

void *g_actor;

// ---- posing ---------------------------------------------------------------------------

// The engine's own structures (benchmark v1.1).
// Skeleton: +0x40 how much larger she is than her bones say (x, y, z), +0x50 u16 partial skeletons, +0x68 their array, 0x250 bytes each. A partial: +0x140 its main pose.
// hkaPose: +0x00 hkaSkeleton, +0x08 local transforms, +0x18 transforms in the character's space.
// hkaSkeleton: +0x18 parent of each bone (i16), +0x28 names (16 bytes each, the first a pointer with a flag in bit 0), +0x30 count,
// +0x38 local transforms at rest, +0x40 their count.
// A transform: place at +0x00, turn at +0x10 (x, y, z, w), scale at +0x20; 0x30 bytes.
constexpr size_t PARTIAL = 0x250, TRANSFORM = 0x30;

static std::mutex g_lock;
static std::unordered_map<std::string, Quat> g_turns;       // by bone name
static bool g_changed;
static std::vector<std::vector<Quat>> g_written;            // the turns this wrote last frame, by partial and bone, to notice when the game hasn't sampled again
static std::unordered_set<std::string> g_hung;              // the bones seen to be placed by the physics, by name
static u8 *g_posed;                                         // the skeleton these two are about

static u8 *poseOf(u8 *skeleton, int partial) { return field<u8 *>(field<u8 *>(skeleton, 0x68) + partial * PARTIAL, 0x140); }
static int bonesOf(u8 *pose) { u8 *s = pose ? field<u8 *>(pose, 0) : nullptr; return s ? field<int>(s, 0x30) : 0; }
static const char *nameOf(u8 *pose, int bone) {
    u8 *names = field<u8 *>(field<u8 *>(pose, 0), 0x28);
    return names ? reinterpret_cast<const char *>(field<u64>(names, 16 * bone) & ~1ull) : nullptr;
}
static int parentOf(u8 *pose, int bone) { return field<i16 *>(field<u8 *>(pose, 0), 0x18)[bone]; }
static Quat &turnIn(u8 *transforms, int bone) { return *reinterpret_cast<Quat *>(transforms + bone * TRANSFORM + 0x10); }
static Place &placeIn(u8 *transforms, int bone) { return *reinterpret_cast<Place *>(transforms + bone * TRANSFORM); }

static u8 *skeleton() {
    u8 *draw = g_actor ? field<u8 *>(g_actor, 0x100) : nullptr;
    u8 *s = draw ? field<u8 *>(draw, 0xA0) : nullptr;
    return s && field<u16>(s, 0x50) && field<u8 *>(s, 0x68) ? s : nullptr;
}

// Turns the asked-for bones of one partial skeleton, whose transforms in the character's space are up to date.
// The face's and the hair's skeletons start with a copy of the head that the game sets from the body's, turn included
// (0x140421AB0): with follows, that first bone is left alone, or the face and the hair would turn twice as far as the head.
// Bones that the physics places wait for turnHung.
static bool turnBones(u8 *pose, const std::unordered_map<std::string, Quat> &turns, std::vector<Quat> &written, bool follows = false) {
    auto local = at<u8 *(*)(u8 *, int)>(0x141C60160);       // hkaPose::accessBoneLocalSpace: the children follow
    int count = bonesOf(pose);
    u8 *model = field<u8 *>(pose, 0x18);
    if (!count || !model) return false;
    std::vector<const Quat *> asked(count, nullptr);
    bool any = false;
    for (int b = 0; b < count; b++)
        if (const char *name = nameOf(pose, b); name && name[0] && !(follows && parentOf(pose, b) < 0))
            if (auto it = turns.find(name); it != turns.end() && !g_hung.contains(name)) { asked[b] = &it->second; any = true; }
    if (!any) { written.clear(); return false; }
    // Where the game hasn't sampled the animation again since the last frame, the bones are still turned.
    if (written.size() == static_cast<size_t>(count)) {
        bool same = true;
        for (int b = 0; b < count && same; b++) if (asked[b]) { Quat now = turnIn(local(pose, b), 0); same = !memcmp(&now, &written[b], sizeof now); }
        if (same) return true;
    }
    written.assign(count, {});          // no turn at all for the bones left alone, or one asked for later could pass for turned
    // How much each bone has been turned so far, from the bones above it. Parents come before their children.
    std::vector<Quat> turned(count, NONE);
    for (int b = 0; b < count; b++) {
        int parent = parentOf(pose, b);
        Quat above = parent >= 0 && parent < b ? turned[parent] : NONE;
        if (!asked[b]) { turned[b] = above; continue; }
        Quat parentNow = parent >= 0 && parent < b ? above * turnIn(model, parent) : NONE;       // the parent's turn in the character's space, as posed
        Quat &r = turnIn(local(pose, b), 0);
        r = unit(inverse(parentNow) * *asked[b] * parentNow * r);       // about the character's axes
        written[b] = r;
        turned[b] = *asked[b] * above;
    }
    return true;
}

// After the physics: turns the asked-for bones that it places, with all that hangs from them, over where it left them. A bone
// is known as one of these once its turn from before the physics (written) is seen to be gone.
// Only the transforms in the character's space change here, and the game makes those anew each frame.
static void turnHung(u8 *pose, const std::unordered_map<std::string, Quat> &turns, const std::vector<Quat> &written, bool follows) {
    int count = bonesOf(pose);
    u8 *model = field<u8 *>(pose, 0x18);
    if (!count || !model) return;
    std::vector<Quat> turned(count, NONE);
    std::vector<bool> moved(count, false);
    std::vector<Place> was(count);
    for (int b = 0; b < count; b++) {
        int parent = parentOf(pose, b);
        bool hangs = parent >= 0 && parent < b;
        Quat &r = turnIn(model, b);
        Place &place = placeIn(model, b);
        was[b] = place;
        if (hangs && moved[parent]) {
            turned[b] = turned[parent]; moved[b] = true;
            place = placeIn(model, parent) + turned[b] * (was[b] - was[parent]);
            r = unit(turned[b] * r);
        }
        const char *name = nameOf(pose, b);
        if (!name || !name[0] || (follows && parent < 0)) continue;
        auto it = turns.find(name);
        if (it == turns.end()) continue;
        if (g_hung.contains(name)) {
            turned[b] = it->second * turned[b]; moved[b] = true;
            r = unit(it->second * r);
        } else if (hangs && written.size() == static_cast<size_t>(count)) {
            Quat off = inverse(written[b]) * inverse(turnIn(model, parent)) * r;
            if (fabsf(off.x) + fabsf(off.y) + fabsf(off.z) > 0.001f) g_hung.insert(name);
        }
    }
}

static std::unordered_map<std::string, Quat> askedTurns() { std::lock_guard l(g_lock); return g_turns; }

static void apply(const std::unordered_map<std::string, Quat> &turns) {
    u8 *s = skeleton();
    if (s != g_posed) { g_posed = s; g_written.clear(); g_hung.clear(); }       // she has none for a while when her clothes change
    if (!s) return;
    if (turns.empty()) { g_written.clear(); return; }
    auto syncModel = at<void *(*)(u8 *)>(0x141C5FFA0);        // hkaPose::syncModelSpace
    auto syncAll = at<void (*)(u8 *)>(0x140423800);           // every partial's main pose
    auto reseat = at<void (*)(u8 *)>(0x140421AB0);            // face, hair and the rest follow the body
    int partials = field<u16>(s, 0x50);
    g_written.resize(partials);
    u8 *body = poseOf(s, 0);
    if (!body || !bonesOf(body)) return;
    syncModel(body);
    bool moved = turnBones(body, turns, g_written[0]);
    syncAll(s);
    if (moved) reseat(s);
    for (int p = 1; p < partials; p++)
        if (u8 *pose = poseOf(s, p); pose && bonesOf(pose)) {
            syncModel(pose);
            if (turnBones(pose, turns, g_written[p], true)) syncModel(pose);
        }
}

static void applyHung(const std::unordered_map<std::string, Quat> &turns) {
    u8 *s = turns.empty() ? nullptr : skeleton();
    if (!s) return;
    int partials = std::min<int>(field<u16>(s, 0x50), static_cast<int>(g_written.size()));
    for (int p = 0; p < partials; p++)
        if (u8 *pose = poseOf(s, p); pose && bonesOf(pose)) turnHung(pose, turns, g_written[p], p > 0);
}

// The game's step that moves hair, ears, tails, breasts and skirts.
using Task = void (*)(void *, void *);
static Task g_physics;
static void physics(void *framework, void *task) {
    if (!g_actor) return g_physics(framework, task);
    auto turns = askedTurns();
    apply(turns);
    g_physics(framework, task);
    applyHung(turns);
}

// ---- wetness -----------------------------------------------------------------------------

// On the character's draw object: +0x2E0 wet from rain, 0 to 1; +0x2E4 wet from water, 0 to 1; +0x2E8 up to which height,
// in metres from her feet; +0x2EC a height asked for by the game, used up each update.
static bool g_wet; static float g_rain, g_soak, g_depth;
using UpdateWetness = void (*)(u8 *);
static UpdateWetness g_updateWetness;
static void updateWetness(u8 *draw) {
    g_updateWetness(draw);
    if (!g_wet || !g_actor || draw != field<u8 *>(g_actor, 0x100)) return;
    field<float>(draw, 0x2E0) = g_rain;
    field<float>(draw, 0x2E4) = g_soak;
    field<float>(draw, 0x2E8) = g_depth;
    field<float>(draw, 0x2EC) = 0;
}

// ---- commands --------------------------------------------------------------------------

static bool hookAt(u64 address, void *replacement, void **original) {
    void *target = at<void *>(address);
    return MH_CreateHook(target, replacement, original) == MH_OK && MH_EnableHook(target) == MH_OK;
}

bool start() {
    return hookAt(0x1400A06D0, reinterpret_cast<void *>(physics), reinterpret_cast<void **>(&g_physics)) &&
           hookAt(0x14059C7C0, reinterpret_cast<void *>(updateWetness), reinterpret_cast<void **>(&g_updateWetness));
}

bool changed() { std::lock_guard l(g_lock); return std::exchange(g_changed, false); }

// pose clear | pose <bone> <x> <y> <z> [<bone> <x> <y> <z>...]     turns in degrees about her axes, applied x, then y, then z. All zero frees the bone.
std::string posing(std::istream &in) {
    std::string bone; float x, y, z;
    std::lock_guard l(g_lock);
    g_changed = true;
    while (in >> bone) {
        if (bone == "clear") { g_turns.clear(); continue; }
        if (!(in >> x >> y >> z)) return "error expected a bone and three angles";
        if (x == 0 && y == 0 && z == 0) g_turns.erase(bone);
        else g_turns[bone] = unit(about(2, z) * about(1, y) * about(0, x));
    }
    return "ok";
}

int find(const char *bone) {
    u8 *s = skeleton(), *pose = s ? poseOf(s, 0) : nullptr;
    for (int b = 0, n = bonesOf(pose); b < n; b++)
        if (const char *name = nameOf(pose, b); name && !strcmp(name, bone)) return b;
    return -1;
}

// Where a bone is at rest and now, both from her feet, and how much larger she is than her bones say.
struct Carried { Place rest, now; Quat turnedAtRest, turned; const float *size; };
static bool carried(const char *bone, Carried &c) {
    u8 *s = skeleton(), *pose = s ? poseOf(s, 0) : nullptr;
    int b = find(bone);
    if (b < 0) return false;
    u8 *bones = field<u8 *>(pose, 0), *model = field<u8 *>(pose, 0x18), *rest = field<u8 *>(bones, 0x38);
    if (!model || !rest || field<int>(bones, 0x40) != bonesOf(pose)) return false;
    c.rest = placeIn(rest, b);              // first from its parent, in the end from her feet
    c.turnedAtRest = turnIn(rest, b);
    for (int p = parentOf(pose, b); p >= 0; p = parentOf(pose, p)) {
        c.rest = placeIn(rest, p) + turnIn(rest, p) * c.rest;
        c.turnedAtRest = turnIn(rest, p) * c.turnedAtRest;
    }
    c.now = placeIn(model, b);
    c.turned = turnIn(model, b);
    c.size = &field<float>(s, 0x40);        // taller or smaller than the middle of the slider
    return true;
}

// Take only the twist about her vertical axis. Projecting the bone's forward axis would include her lean.
static std::optional<float> heading(Quat turned, Quat turnedAtRest) {
    Quat r = turned * inverse(turnedAtRest);
    if (!(r.y * r.y + r.w * r.w >= 0.0001f)) return {};
    return std::remainder(atan2f(r.y, r.w) * (360.f / 3.14159265f), 360.f);
}

std::string heading(const std::string &part) {
    const char *bone = part == "hips" ? "j_kosi" : part == "chest" ? "j_sebo_c" : nullptr;
    if (!bone) return "error Choose hips or chest for the heading.";
    Carried c;
    if (!carried(bone, c)) return std::format("error Cannot find {} on the character's skeleton to measure the turn of the {}.", bone, part);
    auto angle = heading(c.turned, c.turnedAtRest);
    if (!angle) return std::format("error Cannot measure the turn of the {} upside down.", part);
    return std::format("{}", *angle);
}

bool carry(const char *bone, float (&point)[3]) {
    Carried c;
    if (!carried(bone, c)) return false;
    Place now = c.now + c.turned * (inverse(c.turnedAtRest) * (Place{point[0], point[1], point[2]} - c.rest));
    point[0] = now.x * c.size[0]; point[1] = now.y * c.size[1]; point[2] = now.z * c.size[2];
    return true;
}

float tall() {
    u8 *s = skeleton();
    return s ? field<float>(s, 0x44) : 1;
}

bool carryBack(const char *bone, float (&way)[3]) {
    Carried c;
    if (!carried(bone, c) || !(c.size[0] > 0 && c.size[1] > 0 && c.size[2] > 0)) return false;
    Place back = c.turnedAtRest * (inverse(c.turned) * Place{way[0] / c.size[0], way[1] / c.size[1], way[2] / c.size[2]});
    way[0] = back.x; way[1] = back.y; way[2] = back.z;
    return true;
}

// Each bone as name:partial:parent:x,y,z (where it is, in centimetres from her feet), separated by spaces. Main thread.
std::string bones() {
    u8 *s = skeleton();
    if (!s) return "";
    std::string out;
    for (int p = 0; p < field<u16>(s, 0x50); p++)
        if (u8 *pose = poseOf(s, p))
            for (int b = 0, n = bonesOf(pose); b < n; b++)
                if (const char *name = nameOf(pose, b); name && *name) {
                    int parent = parentOf(pose, b);
                    const char *above = parent >= 0 ? nameOf(pose, parent) : nullptr;
                    const float *at = reinterpret_cast<const float *>(field<u8 *>(pose, 0x18) + b * TRANSFORM);
                    char place[64]; sprintf_s(place, ":%.0f,%.0f,%.0f ", at[0] * 100, at[1] * 100, at[2] * 100);
                    out += std::string(name) + ":" + std::to_string(p) + ":" + (above ? above : "") + place;
                }
    return out;
}

// One line for BoneSnapshot.Parse. The model transforms include physics and turnHung. Like carry(), keep
// the character's size separate. The default float format round-trips every component back to a float.
std::string snapshot(float seconds, float length, int motion) {
    u8 *s = skeleton();
    if (!s || !bonesOf(poseOf(s, 0))) return {};
    Place size = field<Place>(s, 0x40);
    std::string out = std::format("{} {} {}|{} {} {}", seconds, length, motion, size.x, size.y, size.z);
    for (int p = 0; p < field<u16>(s, 0x50); p++) {
        u8 *pose = poseOf(s, p);
        int count = bonesOf(pose);
        if (!count) continue;
        u8 *model = field<u8 *>(pose, 0x18);
        if (!model) return {};
        for (int b = 0; b < count; b++) {
            const char *name = nameOf(pose, b);
            // Keep unnamed joints and their indices so their children still point to the right parent.
            std::string fallback;
            if (!name || !name[strspn(name, " \t")]) {
                fallback = std::format("<unnamed-{}-{}>", p, b);
                name = fallback.c_str();
            }
            if (strpbrk(name, "|\r\n")) return {};
            Place at = placeIn(model, b), scale = placeIn(model + 0x20, b);
            Quat q = turnIn(model, b);
            std::format_to(std::back_inserter(out), "|{} {} {} {} {} {} {} {} {} {} {} {} {} {}", p, b, parentOf(pose, b),
                           at.x, at.y, at.z, q.x, q.y, q.z, q.w, scale.x, scale.y, scale.z, name);
        }
    }
    return out;
}

// wet off | wet <from rain 0-1> <from water 0-1> <up to, in metres>
std::string wetting(std::istream &in) {
    std::string first; in >> first;
    if (first == "off") { g_wet = false; salon::wet = false; return "ok"; }
    float rain = strtof(first.c_str(), nullptr), soak, depth;
    if (!(in >> soak >> depth)) return "error expected three numbers or off";
    g_rain = std::min(std::max(rain, 0.f), 1.f); g_soak = std::min(std::max(soak, 0.f), 1.f); g_depth = std::max(depth, 0.f);
    g_wet = true;
    salon::wet = g_rain > 0 || (g_soak > 0 && g_depth > 0);
    return "ok";
}

}
