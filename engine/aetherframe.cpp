// AetherFrame engine component. Loads inside the benchmark as dinput8.dll and
// takes one-line commands from the AetherFrame window over a named pipe.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <shellapi.h>
#include <d3d11.h>
#include <MinHook.h>
#include <algorithm>
#include <atomic>
#include <clocale>
#include <cmath>
#include <condition_variable>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <deque>
#include <fstream>
#include <functional>
#include <mutex>
#include <shared_mutex>
#include <span>
#include <sstream>
#include <string>
#include <string_view>
#include <thread>
#include <unordered_map>
#include <utility>
#include <vector>
#include "salon.h"
#include "ground.h"
#include "photo.h"
#include "pose.h"
#include "inspection.h"
#include "normal_targets.h"

using u8 = uint8_t; using u16 = uint16_t; using u32 = uint32_t; using u64 = uint64_t;

// Addresses in the benchmark executable (v1.1, image base 0x140000000).
static u64 g_slide;
template <class T> T at(u64 address) { return reinterpret_cast<T>(address + g_slide); }
template <class T> T &field(void *p, size_t offset) { return *reinterpret_cast<T *>(static_cast<u8 *>(p) + offset); }

static void log(const char *format, ...) {
    static std::mutex m; std::lock_guard l(m);
    static FILE *f = [] {       // engines that run at the same time each have their own: the program that starts one says which
        std::wstring name(32768, 0); name.resize(GetEnvironmentVariableW(L"AETHERFRAME_LOG", name.data(), 32768));
        if (name.empty()) name = L"aetherframe.log";
        else if (name.size() >= MAX_PATH && !name.starts_with(L"\\\\")) name.insert(0, L"\\\\?\\");      // the only way to a file that deep
        return _wfsopen(name.c_str(), L"w", _SH_DENYWR);
    }();
    if (!f) return;
    va_list a; va_start(a, format); vfprintf(f, format, a); va_end(a);
    fputc('\n', f); fflush(f);
}

template <class T> static bool hook(u64 address, void *replacement, T *original) {
    void *target = at<void *>(address);
    bool ok = MH_CreateHook(target, replacement, reinterpret_cast<void **>(original)) == MH_OK && MH_EnableHook(target) == MH_OK;
    if (!ok) log("hook failed at %llx", address);
    return ok;
}

// ---- loose outfit files -------------------------------------------------------

static std::shared_mutex g_filesLock;
static std::unordered_map<std::string, std::string> g_files;   // game path -> disk path
static std::unordered_map<std::string, std::string> g_startupFiles;   // the same, for tables read while starting

// The studio names files in UTF-8, and so does everything here (see setlocale in DllMain): folders can have any letters.
static std::string narrow(const wchar_t *wide) {
    char text[3 * MAX_PATH]{}; WideCharToMultiByte(CP_UTF8, 0, wide, -1, text, sizeof text, nullptr, nullptr);
    return text;
}

static void readStartupFiles() {
    char line[1024];
    wchar_t list[MAX_PATH]{}; GetEnvironmentVariableW(L"AETHERFRAME_FILES", list, MAX_PATH);
    FILE *f = _wfsopen(list, L"r", _SH_DENYNO);
    if (!f) { log("no list of files"); return; }
    while (fgets(line, sizeof line, f)) {
        std::string s(line); s.erase(s.find_last_not_of("\r\n") + 1);
        if (size_t bar = s.find('|'); bar != std::string::npos) g_startupFiles[s.substr(0, bar)] = s.substr(bar + 1);
    }
    fclose(f);
}

static u32 crcOf(const std::string &s) {
    u32 c = 0xFFFFFFFF;
    for (u8 b : s) { c ^= b; for (int i = 0; i < 8; i++) c = c >> 1 ^ (c & 1 ? 0xEDB88320 : 0); }
    return c;
}

static std::string g_blank;   // a transparent texture, used in place of the benchmark's logos

static void writeBlank() {
    u8 tex[80 + 64]{};
    u32 head[] = {0x00800000, 0x1450, 4 | 4 << 16, 1 | 1 << 16, 0, 0, 0, 80};
    memcpy(tex, head, sizeof head);
    wchar_t folder[MAX_PATH]{}; GetTempPathW(MAX_PATH, folder);
    g_blank = narrow(folder) + "aetherframe-blank.tex";
    // Written once, and under another name first: the game can't read it while another copy writes it, and then never finishes starting.
    auto whole = [&] { return std::ifstream(g_blank, std::ios::ate | std::ios::binary).tellg() == sizeof tex; };
    if (whole()) return;
    std::wstring blank = std::wstring(folder) + L"aetherframe-blank.tex", own = blank + std::to_wstring(GetCurrentProcessId());
    FILE *f = _wfsopen(own.c_str(), L"wb", _SH_DENYNO);
    if (!f) return;
    fwrite(tex, 1, sizeof tex, f); fclose(f);
    if (MoveFileExW(own.c_str(), blank.c_str(), MOVEFILE_REPLACE_EXISTING)) return;
    if (whole()) DeleteFileW(own.c_str());      // another copy was faster
    else g_blank = narrow(own.c_str());         // a virus scanner is reading it
}

static bool redirect(const char *path, std::string &out) {
    if (!path) return false;
    std::string key(path);
    for (char &c : key) if (c >= 'A' && c <= 'Z') c += 32;
    if (key.starts_with("common/bench/ingame/") && (key.ends_with("benlogo.tex") || key.ends_with("bencopyright.tex"))) {
        out = g_blank;
        return true;
    }
    std::shared_lock l(g_filesLock);
    auto it = g_files.find(key);
    if (it == g_files.end() && (it = g_startupFiles.find(key)) == g_startupFiles.end()) return false;
    out = it->second;
    return true;
}

using GetAsync = void *(*)(void *, u32 *, u32 *, u32 *, const char *, void *, u8);
using GetSync = void *(*)(void *, u32 *, u32 *, u32 *, const char *, void *);
static GetAsync g_getAsync; static GetSync g_getSync;

static void *getAsync(void *m, u32 *category, u32 *type, u32 *hash, const char *path, void *params, u8 x) {
    std::string disk;
    if (!redirect(path, disk)) return g_getAsync(m, category, type, hash, path, params, x);
    u32 h = crcOf(disk);
    return g_getAsync(m, category, type, &h, disk.c_str(), params, x);
}
static void *getSync(void *m, u32 *category, u32 *type, u32 *hash, const char *path, void *params) {
    std::string disk;
    if (!redirect(path, disk)) return g_getSync(m, category, type, hash, path, params);
    u32 h = crcOf(disk);
    return g_getSync(m, category, type, &h, disk.c_str(), params);
}

static const char *nameOf(void *resource) {
    return field<u64>(resource, 0x60) > 15 ? field<const char *>(resource, 0x48) : &field<char>(resource, 0x48);
}
static bool isDisk(const char *name) { return name && name[0] && name[1] == ':'; }

using ReadSqPack = u64 (*)(void *, u8 *, int, u8);
static ReadSqPack g_readSqPack;
// Clothes, hair and places arrive over many frames, and a picture can stand still without them. So a picture knows when something was read.
// Sound doesn't count: music is read all the time.
static std::atomic<u32> g_reads;
struct Reading {
    bool counts;
    explicit Reading(void *resource) : counts(!resource || !std::string_view(nameOf(resource)).ends_with(".scd")) { g_reads += counts; }
    ~Reading() { g_reads += counts; }
};
static u64 readSqPack(void *thread, u8 *d, int priority, u8 sync) {
    void *resource = field<void *>(d, 0x50);
    Reading reading(resource);
    if (*d == 0x0B && resource && isDisk(nameOf(resource))) {
        // an unpacked file: mode 0, an empty file object and the path in UTF-16
        std::vector<u8> file(0x400, 0);
        std::string name = nameOf(resource);
        for (char &c : name) if (c == '/') c = '\\';
        wchar_t wide[260]{};
        MultiByteToWideChar(CP_UTF8, 0, name.c_str(), -1, wide, 260);
        *d = 0;
        field<void *>(d, 0x30) = file.data();
        memcpy(d + 0x70, wide, (wcslen(wide) + 1) * 2);
        return at<u64 (*)(void *, u8 *, int, u8)>(0x140217b90)(thread, d, priority, sync);
    }
    return g_readSqPack(thread, d, priority, sync);
}

using OnLoad = u64 (*)(void *, u8 *, u8);
static OnLoad g_texLoad, g_mdlLoad;

static u64 texLoad(void *handle, u8 *d, u8 sync) {
    std::string name = nameOf(handle);
    if (*d != 0 || !isDisk(name.c_str())) return g_texLoad(handle, d, sync);
    std::vector<u8> raw;
    if (FILE *f = _fsopen(name.c_str(), "rb", _SH_DENYNO)) {
        fseek(f, 0, SEEK_END); raw.resize(ftell(f)); fseek(f, 0, SEEK_SET);
        size_t n = fread(raw.data(), 1, raw.size(), f); fclose(f); raw.resize(n);
    }
    if (raw.size() < 80) { log("texture not readable: %s", name.c_str()); return 0xF6; }
    memcpy(static_cast<u8 *>(handle) + 0xB0, raw.data(), 80);
    u64 ok = at<u64 (*)(void *, void *, u8 *, int)>(0x140223f90)(handle, static_cast<u8 *>(handle) + 0x120, raw.data(), 0);
    if (!(ok & 0xFF)) { log("texture rejected: %s", name.c_str()); return 0xF6; }
    u8 &flags = field<u8>(handle, 0x104);
    u16 category = field<u16>(handle, 8);
    if (category == 1 || category == 2) flags |= 2;
    size_t dot = name.rfind('.');
    char kind = dot ? name[dot - 1] : 0;
    flags |= kind == 'd' ? 4 : kind == 'n' ? 8 : kind == 's' ? 16 : 0;
    return 1;
}

static u64 mdlLoad(void *handle, u8 *d, u8 sync) {
    if (*d == 0 && isDisk(nameOf(handle))) return at<OnLoad>(0x140240ae0)(handle, d, sync);
    return g_mdlLoad(handle, d, sync);
}

// ---- gear tables ---------------------------------------------------------------

static std::shared_mutex g_gearLock;
static std::unordered_map<u32, u64> g_eqp;      // gear set -> entry
static std::unordered_map<u32, u16> g_eqdp;     // race code << 16 | gear set -> entry

using EqpEntry = void *(*)(void *, u32);
static EqpEntry g_eqpEntry;
static void *eqpEntry(void *table, u32 set) {
    thread_local u64 value[16]; thread_local int next;
    {
        std::shared_lock l(g_gearLock);
        auto it = g_eqp.find(set);
        if (it != g_eqp.end()) { u64 *p = &value[next++ & 15]; *p = it->second; return p; }
    }
    return g_eqpEntry(table, set);
}

using Eqdp = void (*)(void *, u16 *, u32, u32);
static Eqdp g_eqdpEquip, g_eqdpAccessory;
static void eqdpOverride(u16 *out, u32 key) {
    std::shared_lock l(g_gearLock);
    auto it = g_eqdp.find(key);
    if (it != g_eqdp.end()) *out = it->second;
}
static void eqdpEquip(void *utility, u16 *out, u32 set, u32 race) {
    g_eqdpEquip(utility, out, set, race);
    eqdpOverride(out, race << 16 | set);
}
static void eqdpAccessory(void *utility, u16 *out, u32 set, u32 race) {
    g_eqdpAccessory(utility, out, set, race);
    eqdpOverride(out, race << 16 | 0x8000 | set);     // accessories are numbered from 0x8000 here
}

// ---- picture ------------------------------------------------------------------------

// Eight bits draw steps in the reflections of smooth, shiny clothes, so give the normals sixteen.
using CreateTarget = void *(*)(void *, void *, int, u32, u32, int);
static CreateTarget g_createTarget;
static void *createTarget(void *device, void *size, int mips, u32 format, u32 flags, int kind) {
    static thread_local NormalTargets normals;
    if (normals.next(device, mips, format, flags, kind)) format = 0x2460;
    return g_createTarget(device, size, mips, format, flags, kind);
}

// ---- studio -------------------------------------------------------------------------

struct Vec { float x, y, z; };
static Vec operator+(Vec a, Vec b) { return {a.x + b.x, a.y + b.y, a.z + b.z}; }
static Vec operator-(Vec a, Vec b) { return {a.x - b.x, a.y - b.y, a.z - b.z}; }
static Vec operator*(Vec a, float s) { return {a.x * s, a.y * s, a.z * s}; }
static float dot(Vec a, Vec b) { return a.x * b.x + a.y * b.y + a.z * b.z; }

static void *g_actor;              // the female Miqo'te the character creator keeps loaded
static bool g_ready, g_loading, g_paused;
static std::string g_scene;
static Vec g_spot; static float g_facing, g_turn, g_lift;   // high heels raise the actor
static float g_sink;               // and feet without shoes let her down, see barefoot()
static float raised() { return g_lift - g_sink; }
static float g_hour = 12; static int g_weather = -1;

static constexpr float FOV = 0.7f;      // the angle of view from top to bottom, unless a view has another lens
struct View { float yaw, pitch, distance; Vec target; float lens = FOV; };
static View g_view{0, 0.08f, 3.2f, {0, 0.85f, 0}}, g_shown = g_view;   // target is relative to the actor's feet

static void viewAxes(const View &v, Vec &back, Vec &right, Vec &up) {
    float cp = cosf(v.pitch), sp = sinf(v.pitch), sy = sinf(v.yaw + g_facing), cy = cosf(v.yaw + g_facing);
    back = {sy * cp, sp, cy * cp}; right = {cy, 0, -sy}; up = {-sy * sp, cp, -cy * sp};
}

// From her own axes to those of the place, or back with the opposite angle.
static Vec turned(Vec v, float angle) { float s = sinf(angle), c = cosf(angle); return {v.x * c + v.z * s, v.y, v.z * c - v.x * s}; }

static constexpr int HIPS = 1, HEAD = 46;
static Vec bone(int index) {       // from the actor's feet
    u8 *o = static_cast<u8 *>(g_actor);
    for (int next : {0x100, 0xA0, 0x68, 0x140, 0x18}) if (!(o = field<u8 *>(o, next))) return {};
    return turned(field<Vec>(o, 0x30 * index), g_facing);
}

// What the camera goes along with. WITH_HIPS keeps the hips where they are when standing, and WITH_NECK the base of the neck: the hips
// say little about shoulders that lean forward. With a foot, the target is a point of the resting model instead, in the model's own axes, and the
// camera looks at it wherever the foot has taken it. The shoe then keeps its place in the picture, seated or in the air.
enum Along { NOTHING, WITH_HIPS, WITH_NECK, WITH_LEFT_FOOT, WITH_RIGHT_FOOT };
static Along g_along;
static const Vec NECK{0, 1.222f, -0.025f};         // where the base of her neck is when standing
static const Vec STANDING{0, 0.99f, 0};            // where the hips are then
static const char *foot() { return g_along == WITH_LEFT_FOOT ? "j_asi_d_l" : g_along == WITH_RIGHT_FOOT ? "j_asi_d_r" : nullptr; }
// She has no skeleton for a while when her clothes change. Until she is there again, the camera stays where she had it, or it would drop under the floor.
static Vec hips() {
    static Vec last = STANDING;
    Vec now = bone(HIPS);
    return now.y == 0 ? last : last = now;
}
static Vec aim(const View &v = g_shown) {
    if (g_along == NOTHING) return v.target;
    if (foot()) {
        static Vec way{};               // how far the foot took the point, in the model's axes
        Vec p = turned(v.target, -g_facing);
        float point[]{p.x, p.y, p.z};
        if (pose::carry(foot(), point)) way = Vec{point[0], point[1], point[2]} - p;
        return turned(p + way, g_facing) + Vec{0, raised(), 0};
    }
    int neck = g_along == WITH_NECK ? pose::find("j_sebo_c") : -1;
    return neck < 0 ? v.target + hips() - STANDING : v.target + bone(neck) - NECK;
}

// How the target has to move for the camera to move like this. With a foot these differ, because the foot has turned the point since it was at rest.
static Vec ofTarget(Vec move) {
    if (!foot()) return move;
    Vec m = turned(move, -g_facing);
    float way[]{m.x, m.y, m.z};
    return pose::carryBack(foot(), way) ? turned({way[0], way[1], way[2]}, g_facing) : move;
}

// The head's place and size in the picture.
static std::string headSpot(UINT width, UINT height) {
    Vec back, right, up; viewAxes(g_shown, back, right, up);
    Vec head = bone(HEAD) + Vec{0, 0.06f + raised(), 0} - aim();
    float scale = height / 2 / tanf(g_shown.lens / 2) / (g_shown.distance - dot(head, back));
    return std::to_string(width / 2 + dot(head, right) * scale) + " " + std::to_string(height / 2 - dot(head, up) * scale) + " " + std::to_string(0.22f * scale);
}

// The benchmark's own camera runs first; this then sets the final position.
using CameraUpdate = u64 (*)(u8 *, u64, u64, u64);
static CameraUpdate g_cameraUpdate;
static u64 cameraUpdate(u8 *lobby, u64 a, u64 b, u64 c) {
    u64 result = g_cameraUpdate(lobby, a, b, c);
    if (!g_ready) return result;
    u8 *camera = lobby + 0x10;
    Vec back, right, up; viewAxes(g_shown, back, right, up);
    Vec target = g_spot + aim();
    field<Vec>(camera, 0x50) = target + back * g_shown.distance;
    field<Vec>(camera, 0x80) = target;
    field<Vec>(camera, 0x90) = {0, 1, 0};
    ground::standing(g_spot.x, 0, g_spot.z);            // the floor stays down in a jump
    // The photo finish is sharp where the camera looks at the character, or else at the hips.
    Vec beside = aim() - Vec{0, raised(), 0}, middle = hips() - aim();
    float sharp = beside.x * beside.x + beside.z * beside.z < .36f ? g_shown.distance : std::max(.2f, g_shown.distance - dot(middle, back)), deep = 0;
    for (int one : {HEAD, HIPS, pose::find("j_asi_d_l"), pose::find("j_asi_d_r")}) if (one >= 0) if (Vec p = bone(one); p.y != 0)       // seen from above, the feet are further away than the head
        deep = std::max(deep, fabsf(g_shown.distance - dot(p + Vec{0, raised(), 0} - aim(), back) - sharp));
    photo::focus(sharp, g_shown.lens, deep + .3f, ground::front({back.x, back.y, back.z}));
    field<u64>(camera, 0x38) |= 2;
    camera[0xEC] |= 1;
    if (u8 *render = field<u8 *>(camera, 0xE0)) {
        field<float>(render, 0x1E8) = g_shown.lens;
        field<float>(render, 0x1F0) = std::clamp(g_shown.distance * 0.1f, 0.004f, 0.1f);
    }
    at<void (*)(u8 *)>(0x14057fa50)(camera);
    return result;
}

static void zoom(float steps, float nx, float ny, float aspect) {
    // keeps whatever is under the pointer under the pointer
    Vec back, right, up; viewAxes(g_view, back, right, up);
    float before = g_view.distance, after = std::clamp(before * powf(0.86f, steps), 0.03f, 40.f);
    float half = tanf(g_view.lens / 2) * (before - after);
    g_view.target = g_view.target + ofTarget(right * (nx * half * aspect) + up * (ny * half));
    g_view.distance = after;
}

// The keys that move her go by their place on the keyboard: W A S D with Q and E on an English one, Z Q S D with A and E on a French one.
enum Key { AHEAD_KEY = 0x11, ROUND_LEFT_KEY = 0x1E, BACK_KEY = 0x1F, ROUND_RIGHT_KEY = 0x20, LEFT_KEY = 0x10, RIGHT_KEY = 0x12 };
static u8 g_keys[512];              // what each place on the keyboard types, for as long as it is held down
static bool g_jump, g_walks;        // a jump asked for, and walking instead of running

static std::mutex g_droppedLock;
static std::string g_dropped;      // files dropped on the view, separated by |

static WNDPROC g_windowProc;
static LRESULT CALLBACK windowProc(HWND window, UINT message, WPARAM w, LPARAM l) {
    static POINT last; static int button;
    auto used = [&] { PostMessageW(GetParent(window), WM_APP + 1, 0, 0); };       // for the app: someone is at work in the picture
    if (g_ready) switch (message) {
    case WM_LBUTTONDOWN: case WM_RBUTTONDOWN: case WM_MBUTTONDOWN:
        button = message == WM_LBUTTONDOWN ? 1 : 2;
        last = {static_cast<short>(LOWORD(l)), static_cast<short>(HIWORD(l))};
        SetFocus(window); SetCapture(window); used();
        return 0;
    case WM_LBUTTONUP: case WM_RBUTTONUP: case WM_MBUTTONUP:
        button = 0; ReleaseCapture();
        return 0;
    case WM_MOUSEMOVE: {
        POINT p{static_cast<short>(LOWORD(l)), static_cast<short>(HIWORD(l))};
        float dx = static_cast<float>(p.x - last.x), dy = static_cast<float>(p.y - last.y); last = p;
        if (button == 1) {
            g_view.yaw -= dx * 0.006f;
            g_view.pitch = std::clamp(g_view.pitch + dy * 0.006f, -1.5f, 1.5f);
        } else if (button == 2) {
            RECT r; GetClientRect(window, &r);
            float scale = 2 * tanf(g_view.lens / 2) * g_view.distance / std::max(1L, r.bottom);
            Vec back, right, up; viewAxes(g_view, back, right, up);
            g_view.target = g_view.target + ofTarget(up * (dy * scale) - right * (dx * scale));
        }
        return 0;
    }
    case WM_MOUSEWHEEL: {
        POINT p{static_cast<short>(LOWORD(l)), static_cast<short>(HIWORD(l))}; ScreenToClient(window, &p);
        RECT r; GetClientRect(window, &r);
        float width = static_cast<float>(std::max(1L, r.right)), height = static_cast<float>(std::max(1L, r.bottom));
        zoom(static_cast<short>(HIWORD(w)) / 120.f, 2 * p.x / width - 1, 1 - 2 * p.y / height, width / height); used();
        return 0;
    }
    case WM_DROPFILES: {
        HDROP drop = reinterpret_cast<HDROP>(w); wchar_t wide[MAX_PATH]; char name[3 * MAX_PATH];
        std::lock_guard k(g_droppedLock);
        for (UINT i = 0, n = DragQueryFileW(drop, ~0u, nullptr, 0); i < n; i++)
            if (DragQueryFileW(drop, i, wide, MAX_PATH) && WideCharToMultiByte(CP_UTF8, 0, wide, -1, name, sizeof name, nullptr, nullptr)) g_dropped += std::string(name) + "|";
        DragFinish(drop);
        return 0;
    }
    case WM_GETMINMAXINFO: return 0;
    case WM_SETCURSOR: SetCursor(LoadCursor(nullptr, button ? IDC_SIZEALL : IDC_ARROW)); return TRUE;
    case WM_KEYDOWN:
        if (GetAsyncKeyState(VK_CONTROL) < 0 || w == 'L' || w == VK_ESCAPE || w == VK_F11) {        // the app's own keys
            if (!(l & 1 << 30)) PostMessageW(GetParent(window), message, w, l);
            return 0;
        }
        if (std::exchange(g_keys[l >> 16 & 511], static_cast<u8>(w))) return 0;     // a repeat
        if (w == VK_SPACE) g_jump = true;
        if (w == VK_DIVIDE) g_walks = !g_walks;
        used();
        return 0;
    case WM_KEYUP: case WM_CHAR: case WM_LBUTTONDBLCLK: case WM_RBUTTONDBLCLK: case WM_CONTEXTMENU: return 0;
    }
    return CallWindowProcW(g_windowProc, window, message, w, l);
}

static HWND gameWindow() { return *at<HWND *>(0x14258d488); }

template <class... A> static u64 virtualCall(void *o, int index, A... a) {
    return reinterpret_cast<u64 (*)(void *, A...)>((*static_cast<void ***>(o))[index])(o, a...);
}
static void *actorAt(int index) { return *at<void **>(0x14278ab40 + 0x10 + 16 * index); }

// The game works out where its main light comes from, from the time of day and the place. In a place whose lamps go with the camera it does, too.
// Here it is early enough for the shadows. The camera's angle is that of the picture before, which only shows while it moves.
using AirLight = void (*)(u8 *, float, void *);
static AirLight g_airLight;
static void airLight(u8 *light, float a, void *b) {
    g_airLight(light, a, b);
    if (auto front = ground::lamps()) field<Vec>(light, 0x10) = turned(field<Vec>(light, 0x10), g_shown.yaw + g_facing - *front);
}

static void hideMenus() {
    void *ui = at<void *(*)(void *)>(0x14009ef80)(*at<void **>(0x14258d518));
    if (!ui) return;
    void *module = reinterpret_cast<void *>(virtualCall(ui, 8));
    if (!(field<u8>(module, 0x1BB00) & 4)) at<void (*)(void *, u8)>(0x1400ed5e0)(module, 0);
}

static void place() {
    at<void (*)(void *, float, float, float)>(0x14088ea10)(g_actor, g_spot.x, g_spot.y + raised(), g_spot.z);
    at<void (*)(void *, float)>(0x14088eac0)(g_actor, g_facing);
}

// The game has no bare feet. Its own stand in sandals, and a body such as Bibo+ leaves the sandals out but the feet where they were, two
// centimetres over the ground. Bare soles, or soles in socks, come down here until the first of them touches the ground. When she sits or
// kneels on it, that is something else, which is there already.
struct Sole { std::string bone; Vec at; };          // a point of the resting model that goes along with a bone
static std::vector<Sole> g_soles;                   // empty with shoes
static float g_bare;                                // how high they are at rest
static bool g_sinking;                              // she came down or up in this frame
static void barefoot(float time) {                  // time: since the last frame, or INFINITY to be right at once
    static constexpr std::pair<const char *, float> BODY[]{      // and about how much of her is under these bones
        {"j_asi_c_l", .05f}, {"j_asi_c_r", .05f}, {"j_asi_a_l", .09f}, {"j_asi_a_r", .09f}, {"j_kosi", .1f}, {"j_te_l", .03f}, {"j_te_r", .03f}};
    float sink = 0, share = 1;
    g_sinking = false;
    if (!g_soles.empty()) {
        if (pose::find("j_asi_d_l") < 0) return;    // she has no skeleton for a while when her clothes change
        float most = sink = g_bare * pose::tall() * 1.1f;   // no further, or she would come down in the middle of a jump
        for (auto &[bone, at] : g_soles)            // some feet have toes with bones that only a modded skeleton has
            if (float point[]{at.x, at.y, at.z}; pose::carry(bone.c_str(), point)) sink = std::min(sink, point[1]);
        for (auto [name, under] : BODY) if (int b = pose::find(name); b >= 0) if (Vec p = ::bone(b); p.y != 0) sink = std::min(sink, p.y - under);
        // Each step bends the soles in another way. Following all of that would shake her while she moves, so she glides, and quicker up than down.
        if (time < INFINITY) share = sink == most ? 0 : 1 - expf(-time / (sink < g_sink ? .06f : .4f));
        sink = std::max(sink, 0.f);
    }
    g_sinking = fabsf(sink - g_sink) > .0005f;
    if (fabsf(sink - g_sink) > .00005f) { g_sink = share < 1 ? g_sink + (sink - g_sink) * share : sink; place(); }
}

// Turns the character and the camera together: the picture stays, the light and the reflections move.
static void turn(float by) {
    float c = cosf(by), s = sinf(by);
    g_facing += by;
    for (View *v : {&g_view, &g_shown}) v->target = {v->target.x * c + v->target.z * s, v->target.y, v->target.z * c - v->target.x * s};
    place();
}

// The benchmark swaps haircuts it doesn't know for its first one. The app supplies their files.
using Appearance = bool (*)(u8 *, u8 *);
static Appearance g_appearance;
static u8 *g_applying;             // the appearance being changed a byte at a time, which keeps the haircut asked for
static bool appearance(u8 *model, u8 *asked) {
    bool result = g_appearance(model, asked);
    if (!g_actor || model == g_applying) return result;
    u8 *look = static_cast<u8 *>(g_actor) + 0x8B8;
    if (!memcmp(asked, look, 6) && !memcmp(asked + 7, look + 7, 19)) model[6] = look[6];
    return result;
}

static void redraw() {
    virtualCall(g_actor, 13);
    field<u32>(g_actor, 0x118) = 0;
    virtualCall(g_actor, 12);
    place();
}

// The benchmark never follows its window's size by itself. Only the studio's view needs it to. A picture keeps the size it was
// asked for, though Windows also resizes hidden windows when a screen changes.
static void followWindow() {
    static int width, height, steady;
    if (!GetParent(gameWindow())) return;       // not inside the studio
    RECT r; GetClientRect(gameWindow(), &r);
    u8 *device = *at<u8 **>(0x14258d8f0);
    if (r.right < 64 || r.bottom < 64 || (field<int>(device, 0x8C) == r.right && field<int>(device, 0x90) == r.bottom)) return;
    if (r.right != width || r.bottom != height) { width = r.right; height = r.bottom; steady = 0; }
    if (++steady == 8) { field<int>(device, 0x830) = width; field<int>(device, 0x834) = height; device[0x7A] = 1; steady = -60; }
}

static void studioFrame(float time) {
    if (!g_ready) {
        void *actor = actorAt(15);
        if (!actor || !field<void *>(actor, 0x100) || field<u8>(actor, 0x8B8) != 4 || !gameWindow()) return;
        g_actor = actor;
        virtualCall(actorAt(0), 13);
        g_windowProc = reinterpret_cast<WNDPROC>(SetWindowLongPtrW(gameWindow(), GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(windowProc)));
        DragAcceptFiles(gameWindow(), TRUE);
        redraw();
        pose::g_actor = actor;
        g_ready = true;
        log("studio ready");
    }
    hideMenus();
    followWindow();
    if (void *draw = field<void *>(g_actor, 0x100)) field<u8>(draw, 0x88) |= 9;
    bool still = g_loading || g_paused;
    if (g_loading && (at<u64 (*)()>(0x140725500)() & 0xFF)) { g_loading = false; place(); }
    barefoot(still ? INFINITY : time);
    if (u8 *env = *at<u8 **>(0x14258f328)) {
        field<float>(env, 0x10) = g_hour * 3600;
        if (g_weather >= 0 && env[0x27] != g_weather) { env[0x27] = static_cast<u8>(g_weather); field<float>(env, 0x28) = 0; }
    }
    float ease = 0.35f;
    g_shown.yaw += (g_view.yaw - g_shown.yaw) * ease;
    g_shown.pitch += (g_view.pitch - g_shown.pitch) * ease;
    g_shown.distance += (g_view.distance - g_shown.distance) * ease;
    g_shown.target = g_shown.target + (g_view.target - g_shown.target) * ease;
    g_shown.lens += (g_view.lens - g_shown.lens) * ease;
}

// ---- time -----------------------------------------------------------------------------

constexpr float FRAME = 1 / 30.f;
static float g_speed = 1, g_moment;     // the moment shown while paused, in seconds
static float g_rate;                    // pictures a second that the game believes in, each with a pose of its own. 0: as they come
static int g_lead;                      // steps still to play up to that moment, so that hair and body hang as in motion
static int g_tries;                     // how often that may still be put right for an animation that ends, 0 once the moment is there
static bool g_once;                     // the animation last played ends, so she waits in its first frame and then plays it from there
static u16 g_timeline;                  // its number
constexpr int FADE = 14;                // frames in which one animation gives way to the next

// The animations playing on the body, newest last. There are several while one fades into another.
static std::span<u8 *> animations() {
    u8 *o = static_cast<u8 *>(g_actor);
    for (int next : {0x100, 0xA0, 0x68, 0x130}) if (!(o = field<u8 *>(o, next))) return {};
    return {field<u8 **>(o, 0x20), field<u32>(o, 0x28)};
}
static float &timeOf(u8 *animation) { return field<float>(animation, 0x10); }
static float weightOf(u8 *animation) { return field<float>(animation, 0x14); }      // how much of the pose is from it
static float &rateOf(u8 *animation) { return field<float>(animation, 0x5C); }       // the game slows parts of some, such as a long fall
static u8 *clipOf(u8 *animation) { return field<u8 *>(field<u8 *>(animation, 0x38), 0x18); }
static float lengthOf(u8 *animation) { return field<float>(clipOf(animation), 0x14); }

// The one she is seen in: where the newest has only begun again, the copy that is still fading out.
static u8 *shown(std::span<u8 *> playing) {
    u8 *most = playing.back();
    for (u8 *animation : playing) if (clipOf(animation) == clipOf(playing.back()) && weightOf(animation) > weightOf(most)) most = animation;
    return most;
}

static bool ending() { return g_once && field<u16>(g_actor, 0xAA0) == g_timeline; }        // and not walking since
static bool leading() { return g_paused && (g_lead || g_tries); }                           // on the way to the moment, so no time for a picture
// She gets to a moment in steps of one frame, or of one picture where a rate is given.
static float step() { return g_rate ? 1 / g_rate : FRAME; }
static int stepsTo(float moment) { return static_cast<int>(lroundf(moment / step())); }
static int stepsIn(int frames) { return g_rate ? static_cast<int>(lroundf(frames * g_rate * FRAME)) : frames; }

// The physics take as many steps a second as the game draws pictures, from 60 up. The game finds that rate from the last pictures: it takes
// the nearest of a table and goes there over some ten pictures. A picture without time, such as one she is held in, counts as the shortest there
// is, so the rate climbs to 240 while she is held. Bones with physics of their own then hang otherwise in the next moment. With a rate of our own
// these answer as the game does once it runs steadily, which is also why 144 counts as 140.
using PhysicsRate = float (*)(void *);
static PhysicsRate g_physicsStep, g_physicsRate;    // in seconds, and a second
static float steady() { return std::max(roundf(g_rate / 10) * 10, 60.f); }
static float physicsStep(void *physics) { return g_rate ? 1 / steady() : g_physicsStep(physics); }
static float physicsRate(void *physics) { return g_rate ? steady() : g_physicsRate(physics); }

static void play(u16 timeline) {
    u8 *container = static_cast<u8 *>(g_actor) + 0x9B0;
    at<void (*)(void *, int, int)>(0x1408a0c30)(g_actor, 8, 0);     // lets the base animation be chosen freely
    field<u16>(container, 0x2E0) = g_timeline = timeline;
    at<void (*)(void *, u16, void *)>(0x1405e0ea0)(container + 0x10, timeline, nullptr);
}

// Plays some frames up to the moment, so that what hangs settles. An animation that ends begins again for it, or the game would be through
// with it on the way: it has a clock of its own for those, and goes on to a later part or to the next animation when that runs out.
static void leadUp(int frames) {
    g_lead = std::max(g_lead, stepsIn(frames));
    g_tries = ending() ? 3 : 0;
    if (frames > FADE && ending()) play(g_timeline);
}

static void passTime(void *framework) {
    static std::vector<std::pair<u8 *, float>> held;    // animations that stood still for one frame, and how fast they went
    static bool again;                                  // she was loaded anew in the middle of an animation that ends
    auto playing = animations();
    for (auto [animation, rate] : held) if (std::ranges::find(playing, animation) != playing.end()) rateOf(animation) = rate;
    held.clear();
    bool loading = g_loading || playing.empty();        // needs time to pass, even while paused
    if (!g_paused) again = false;
    else if (loading) { g_lead = stepsIn(20); g_tries = ending() ? 3 : 0; again |= ending(); }
    field<int>(framework, 0x17C8) = g_paused && !loading;
    field<float>(framework, 0x16C4) = loading ? 1 : g_speed;
    if (!leading() || loading) return;
    float length = lengthOf(playing.back()), last = std::max(length - FRAME, 0.f);
    if (!g_lead) {
        // The game may have begun the animation again in the last frame, which is over in the next one. Or it holds it at the start of a later
        // part, and lets go only when all of it is played from the beginning. Copies without weight are at any moment, and don't show.
        float due = std::clamp(g_moment, 0.f, last);
        bool there = !ending() || std::ranges::all_of(playing, [&](u8 *animation) {
            return weightOf(animation) < .01f || clipOf(animation) != clipOf(playing.back()) || fabsf(timeOf(animation) - due) < step() / 2;
        });
        if (there) { g_tries = 0; return; }
        again = --g_tries == 1;
        g_lead = again ? std::clamp(stepsTo(g_moment), stepsIn(20), stepsIn(80)) : 1;
    }
    float from = g_moment - g_lead * step();
    if (ending()) {
        float next = std::clamp(from + step(), 0.f, last);
        for (u8 *animation : playing) {
            if (next < rateOf(animation) * step()) { held.emplace_back(animation, rateOf(animation)); rateOf(animation) = 0; }       // time can't begin before 0
            timeOf(animation) = next - rateOf(animation) * step();
        }
        // While she waits in the first frame, it begins again and again. That doesn't show: what fades out is at the same moment as what comes in.
        int waiting = g_lead - stepsTo(g_moment);
        again |= waiting >= 0 && waiting % stepsIn(FADE) == 0;
    } else for (u8 *animation : playing) timeOf(animation) = from - floorf(from / length) * length;
    if (std::exchange(again, false)) play(g_timeline);
    --g_lead;
    field<float>(framework, 0x17CC) = step() / g_speed; // lets one step pass
}

// ---- walking --------------------------------------------------------------------------

// The game's own numbers, in metres, radians and seconds.
constexpr float RUN = 6, WALK = 2.4f, RUN_START = 30, WALK_START = 12, TURN = 2.355f, JUMP = 10.4f, GRAVITY = 30, FASTEST_FALL = 25, CROUCH = 0.0664f;

// The numbers are the game's, for its choice of animation.
enum Stage { GROUND, CROUCHING, RISING = 3, FALLING, LANDING };
enum Way { STILL, AHEAD, AHEAD_SIDEWAYS = 4, LEFT, RIGHT, BACK };
static Stage g_stage; static Way g_way;
static int g_round;                     // 1 while turning left, -1 right
static bool g_slow;
static float g_since, g_pace, g_rise;   // time since the stage began, speed along the ground and upwards
static float g_ground;                  // her height when she was last on the ground
static Vec g_heading;

static bool inAir() { return g_stage == RISING || g_stage == FALLING; }
static void enter(Stage stage) { g_stage = stage; g_since = 0; }

// The game's way of moving a character: along walls, up steps and down slopes. Returns what she met, and whether a wall stopped her.
enum Met { WALL = 2, LANDED, LEDGE, STEEP = 6 };
static std::pair<int, bool> slide(Vec to) {
    static u8 stuck;                    // frames spent falling without getting lower, after which the game lets her land
    u8 how[0x14]{}, result[0x160]{};
    field<float>(how, 0) = 1.01f;
    how[4] = how[5] = inAir(); how[6] = g_stage == CROUCHING; how[10] = stuck;
    field<float>(how, 12) = g_ground;   // she cannot land much higher than this
    Vec &reached = field<Vec>(result, 0); int &met = field<int>(result, 0x10);
    if (g_scene.ends_with("/room")) {   // a flat floor without walls
        reached = {std::clamp(to.x, -150.f, 150.f), std::max(to.y, 0.f), std::clamp(to.z, -150.f, 150.f)};
        met = inAir() && to.y <= 0 ? LANDED : 0;
    } else at<void (*)(u8 *, u8 *, Vec *, Vec *)>(0x1416686f0)(how, result, &g_spot, &to);
    stuck = g_stage == FALLING && g_since > 0.3f && fabsf(g_spot.y - reached.y) <= 0.01f ? std::min(stuck + 1, 3) : 0;
    if (g_spot.y != reached.y) g_shown.target = g_shown.target + ofTarget({0, g_spot.y - reached.y, 0});       // the camera follows up and down more softly
    g_spot = reached;
    place();
    return {met, result[0x14] & 1};
}

static void walk(float time) {
    // The window only passes on presses, because a release can go to another program.
    for (u8 &key : g_keys) if (key && GetAsyncKeyState(key) >= 0) key = 0;
    auto keys = [](Key one, Key other) { return (g_keys[one] != 0) - (g_keys[other] != 0); };
    int ahead = keys(AHEAD_KEY, BACK_KEY), left = keys(LEFT_KEY, RIGHT_KEY);
    g_round = keys(ROUND_LEFT_KEY, ROUND_RIGHT_KEY);
    bool jump = std::exchange(g_jump, false);
    if (g_loading || g_paused) return;
    if (u16 &chosen = field<u16>(g_actor, 0x9B0 + 0x2E0); chosen && (ahead || left || g_round || jump)) {
        at<void (*)(void *, int, int)>(0x1408a0c30)(g_actor, 1, 0);
        chosen = 0;                     // the game chooses the animation again
    }
    if (g_round) turn(g_round * TURN * time);
    g_since += time;
    if (!inAir()) {
        g_ground = g_spot.y;
        float angle = atan2f(left, ahead), side = fabsf(angle);
        g_way = !ahead && !left ? STILL : !left && ahead > 0 ? AHEAD : side < 0.82f ? AHEAD_SIDEWAYS : side > 2.32f ? BACK : left > 0 ? LEFT : RIGHT;
        g_slow = g_walks || g_way == BACK;
        g_pace = g_way ? std::min(g_pace + (g_slow ? WALK_START : RUN_START) * time, g_slow ? WALK : RUN) : 0;
        g_heading = {sinf(g_facing + angle), 0, cosf(g_facing + angle)};
        if (g_stage == LANDING && g_since >= CROUCH) enter(GROUND);
        if (g_stage == CROUCHING && g_since >= CROUCH) { enter(RISING); g_rise = JUMP; }
        if (jump && g_stage != CROUCHING && !inAir()) enter(CROUCHING);
    }
    Vec to = g_spot + g_heading * (g_pace * time);
    if (inAir()) {
        to.y += (g_rise - GRAVITY * time / 2) * time;
        g_rise = std::max(g_rise - GRAVITY * time, -FASTEST_FALL);
        if (g_stage == RISING && g_rise <= 0) enter(FALLING);
        auto [met, wall] = slide(to);
        if (met == LANDED) enter(LANDING); else if (met == WALL || wall) g_pace = 0;
    } else if (g_pace > 0) {
        auto [met, wall] = slide(to);
        if (met == LEDGE || met == STEEP) { enter(FALLING); g_rise = -0.5f; g_pace *= 0.75f; }         // a ledge
    }
}

// The game chooses the animation from these.
using Animate = void (*)(u8 *);
static Animate g_animate;
static void animate(u8 *timelines) {
    u8 *move = static_cast<u8 *>(g_actor) + 0x210;
    if (!g_ready || timelines != static_cast<u8 *>(g_actor) + 0x9B0) return g_animate(timelines);
    field<int>(move, 0xD0) = g_stage;
    field<float>(move, 0x1D8) = g_pace;
    field<int>(move, 0x1F4) = g_way;
    field<int>(move, 0x1F8) = g_round > 0 ? LEFT : RIGHT;
    move[0x1FE] = g_slow;
    move[0x2F4] = g_way != STILL;
    move[0x2F5] = g_round != 0;
    g_animate(timelines);
    field<int>(move, 0xD0) = GROUND;    // or the game would make her jump by itself
}

// ---- pictures -------------------------------------------------------------------------

// In state 0 the game is waiting to start a random blink. Let a blink already
// in progress finish. The animation itself can still close her eyes.
using Blink = void (*)(u8 *, void *, void *, float);
static Blink g_blink;
static std::atomic<bool> g_eyesStill;
static void blink(u8 *state, void *owner, void *model, float frames) {
    if (g_eyesStill && state[9] == 0) {
        state[0x0B] = 0;
        return;
    }
    g_blink(state, owner, model, frames);
}

struct Picture { UINT width, height; std::vector<u32> pixels; std::string bones; };
static std::mutex g_pictureLock;
static std::condition_variable g_pictureDone;
static Picture g_picture;
static bool g_inspect, g_withBones;
static inspection::Bind g_bind;
static std::string g_inspectError;
static int g_wait;                      // frames left to wait at most
static int g_age;                       // frames since everything was loaded and played up to the moment
static double g_shift;                  // how far the picture moved between the last two comparisons
static bool g_settled;
static u32 g_readsSeen;
static bool g_fullWait;                 // always take all the frames
static bool g_noWait;                   // as soon as she is in the pose: a measurement needs her shape, not the light

static Picture frameOf(IDXGISwapChain *chain) {
    ID3D11Texture2D *frame, *copy; ID3D11Device *device; ID3D11DeviceContext *context;
    chain->GetBuffer(0, __uuidof(ID3D11Texture2D), reinterpret_cast<void **>(&frame));
    frame->GetDevice(&device); device->GetImmediateContext(&context);
    D3D11_TEXTURE2D_DESC d; frame->GetDesc(&d);
    d.Usage = D3D11_USAGE_STAGING; d.BindFlags = d.MiscFlags = 0; d.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    // Without a picture there is no way on. The last line of the log then says why, where a crash would say nothing.
    auto stop = [&](HRESULT why) {
        log("The picture of %u x %u couldn't be read back (%08lx, %08lx). It may be too large for the memory of this PC, or the graphics driver started again.", d.Width, d.Height, why, device->GetDeviceRemovedReason());
        TerminateProcess(GetCurrentProcess(), 1);
    };
    if (HRESULT made = device->CreateTexture2D(&d, nullptr, &copy); FAILED(made)) stop(made);
    context->CopyResource(copy, frame);
    Picture p{d.Width, d.Height, std::vector<u32>(d.Width * d.Height)};
    D3D11_MAPPED_SUBRESOURCE m; if (HRESULT read = context->Map(copy, 0, D3D11_MAP_READ, 0, &m); FAILED(read)) stop(read);
    for (UINT y = 0; y < d.Height; y++) memcpy(&p.pixels[y * d.Width], static_cast<u8 *>(m.pData) + y * m.RowPitch, d.Width * 4);
    context->Unmap(copy, 0);
    copy->Release(); context->Release(); device->Release(); frame->Release();
    return p;
}

// A finished picture never stands still. The edge smoothing moves the camera by less than a dot in each frame, so dots along hair,
// lashes and leaves flicker for ever, and how much depends on the place. So every 16 frames this measures how far the means of cells
// of 16 x 16 dots moved since the last time. While something still settles, that shrinks. Once it no longer does, only flicker is left.
static constexpr int STEP = 16, CELL = 16;
struct Shift { double cells, all; };    // of 255: the mean over the cells, and of the whole picture
static Shift shiftOf(const Picture &a, const Picture &b) {
    if (a.width != b.width || a.height != b.height) return {255, 255};
    double all[3]{}, cells = 0;
    int count = 0;
    for (UINT top = 0; top < a.height; top += CELL)
        for (UINT left = 0; left < a.width; left += CELL) {
            UINT bottom = std::min(top + CELL, a.height), right = std::min(left + CELL, a.width);
            int sum[3]{}, most = 0;
            for (UINT y = top; y < bottom; y++)
                for (UINT x = left; x < right; x++) {
                    u32 p = a.pixels[y * a.width + x], q = b.pixels[y * a.width + x];
                    for (int c = 0; c < 3; c++) sum[c] += static_cast<int>(p >> 8 * c & 255) - static_cast<int>(q >> 8 * c & 255);
                }
            for (int c = 0; c < 3; c++) { most = std::max(most, abs(sum[c])); all[c] += sum[c]; }
            cells += double(most) / ((bottom - top) * (right - left));
            count++;
        }
    double most = std::max({std::abs(all[0]), std::abs(all[1]), std::abs(all[2])});
    return {cells / count, most / (double(a.width) * a.height)};
}

void mirrorStart(), mirrorFrame();      // mirror.cpp
extern int g_rays, g_hair;
void chooseSkin(int number);      // skin.cpp
namespace rays { void elsewhere(); void arriving(); std::string held(); }       // scenery.cpp
namespace rays { void say(const char *text) { log(text); } }
namespace hair { bool growing(); }

// Runs just before a finished frame is shown.
using Present = void (*)(u8 *);
static Present g_present;
static void present(u8 *output) {
    if (std::lock_guard l(g_pictureLock); g_wait) {
        auto *chain = field<IDXGISwapChain *>(output, 0x68);
        if (inspection::recording()) {
            g_picture = frameOf(chain);
            g_inspectError = inspection::finish();
            g_wait = 0;
        } else {
            u32 reads = g_reads;
            bool read = reads != std::exchange(g_readsSeen, reads);
            if (g_loading || leading() || (g_paused && g_sinking) || hair::growing()) g_age = 0;
            else if (--g_wait, read && g_wait) g_age = 0;
            else if (++g_age % STEP == 0 || !g_wait) {
                Picture now = frameOf(chain);
                Shift shift = g_age > STEP ? shiftOf(now, g_picture) : Shift{255, 255};
                // much more than last time isn't flicker: something new has come
                g_settled = g_age >= 4 * STEP && std::max(g_shift, shift.cells) < 1 && shift.cells >= .85 * g_shift && shift.cells <= 1.5 * g_shift + .02 && shift.all < .1;
                g_shift = shift.cells;
                g_picture = std::move(now);
                if (g_settled && !g_fullWait) g_wait = 0;
            }
            // Start at a frame boundary. The next picture and triangles then have the same pose.
            if (!g_wait && g_inspect) { inspection::begin(g_bind); g_wait = 1; }
        }
        if (!g_wait) {
            // Still in the main tick, after physics. Inspections finish one frame after settling.
            if (g_withBones) {
                auto playing = animations();
                if (!playing.empty()) g_picture.bones = pose::snapshot(timeOf(shown(playing)), lengthOf(playing.back()), field<u16>(g_actor, 0xAA0));
            }
            log("capture width=%u height=%u frames=%d settled=%d", g_picture.width, g_picture.height, g_age, int(g_settled));
            g_pictureDone.notify_all();
        }
    }
    photo::careful = ground::careful = g_wait != 0;
    ground::still = fmodf(fabsf(g_view.yaw * 131 + g_view.pitch * 57 + g_view.distance * 83 + g_view.target.y * 71 + g_view.lens * 43), 997);
    g_present(output);
    if (g_loading) rays::arriving();
    mirrorFrame();
}

// The game sometimes replaces its DLSS upscaler, even while starting, and uses the graphics card from its main thread to do so.
// Its drawing thread may still be using the card then, which made NVIDIA's driver hang or crash, so this waits for that thread first.
using WaitForCard = void (*)(u8 *);
static WaitForCard g_waitForCard;
static void waitForCard(u8 *device) {
    if (device[0x78] && field<int>(device, 0x88) == 1) {        // a frame is being drawn
        HANDLE drawn = field<HANDLE>(field<u8 *>(device, 0x10), 0x30);
        WaitForSingleObject(drawn, INFINITE);
        SetEvent(drawn);                // the game waits for it too, before it shows the frame
    }
    g_waitForCard(device);
}

// ---- main thread ------------------------------------------------------------------

static std::mutex g_jobsLock;
static std::deque<std::function<void()>> g_jobs;

using Tick = u8 (*)(void *);
static Tick g_tick;
static u8 tick(void *framework) {
    for (;;) {
        std::function<void()> job;
        {
            std::lock_guard l(g_jobsLock);
            if (g_jobs.empty()) break;
            job = std::move(g_jobs.front()); g_jobs.pop_front();
        }
        job();
    }
    float time = std::min(field<float>(framework, 0x16B8), 0.083f);
    studioFrame(time);
    if (g_ready) { walk(time); passTime(framework); }
    return g_tick(framework);
}

static std::string onMainThread(std::function<std::string()> work) {
    std::mutex m; std::condition_variable cv; bool done = false; std::string result;
    {
        std::lock_guard l(g_jobsLock);
        g_jobs.push_back([&] { std::string r = work(); std::lock_guard k(m); result = std::move(r); done = true; cv.notify_one(); });
    }
    std::unique_lock l(m);
    cv.wait(l, [&] { return done; });
    return result;
}

// ---- commands -----------------------------------------------------------------------

static std::string command(const std::string &line) {
    std::istringstream in(line); std::string verb; in >> verb;
    if (verb == "file") {      // file <game path>|<disk path>
        std::string rest; std::getline(in >> std::ws, rest);
        size_t bar = rest.find('|');
        std::unique_lock l(g_filesLock);
        if (rest == "clear") g_files.clear();
        else if (bar != std::string::npos) g_files[rest.substr(0, bar)] = rest.substr(bar + 1);
        return "ok";
    }
    if (verb == "eqp") { u32 s; u64 v; in >> s >> std::hex >> v; std::unique_lock l(g_gearLock); g_eqp[s] = v; return "ok"; }
    if (verb == "eqdp") { u32 r, s, v; in >> r >> s >> std::hex >> v; std::unique_lock l(g_gearLock); g_eqdp[r << 16 | s] = static_cast<u16>(v); return "ok"; }
    if (verb == "status") {
        std::string out = std::string("ready=") + (g_ready ? "1" : "0") + " loading=" + (g_loading ? "1" : "0") + " window=" + std::to_string(reinterpret_cast<u64>(gameWindow())) + " weathers=";
        if (u8 *env = *at<u8 **>(0x14258f328)) if (u8 *scene = field<u8 *>(env, 8))
            for (int i = 0; i < 32; i++) if (scene[0x2C + i]) out += std::to_string(scene[0x2C + i]) + ",";
        return out;
    }
    if (!g_ready) return "error not ready";
    if (verb == "settle") {    // waits until everything is loaded and played up to the moment
        std::unique_lock l(g_pictureLock);
        g_inspect = g_withBones = false; g_wait = 1; g_age = 0;
        g_pictureDone.wait(l, [] { return !g_wait; });
        return "ok";
    }
    if (verb == "wait") {      // wait full | ready | none      whether a picture takes all 300 frames, until it has settled, or as soon as she is in the pose
        std::string how; in >> how;
        std::lock_guard l(g_pictureLock);
        g_fullWait = how == "full"; g_noWait = how == "none";
        return g_fullWait || g_noWait || how == "ready" ? "ok" : "error expected full, ready or none";
    }
    if (verb == "size") {      // of the pictures it makes now. After its window changed, this follows a few frames later
        u8 *device = *at<u8 **>(0x14258d8f0);
        return std::to_string(field<int>(device, 0x8C)) + " " + std::to_string(field<int>(device, 0x90));
    }
    if (verb == "frames") { std::lock_guard l(g_pictureLock); return std::to_string(g_age) + (g_settled ? " settled" : " moving"); }     // of the last picture
    if (verb == "eyes") {
        std::string how; in >> how;
        if (how != "still" && how != "blink") return "error expected still or blink";
        g_eyesStill = how == "still";
        return "ok";
    }
    if (verb == "rays") { in >> g_rays; return "ok"; }
    if (verb == "ground") return ground::command(in);    // see ground.cpp
    if (verb == "photo") return photo::command(in);      // see photo.cpp
    if (verb == "scenery") return rays::held();        // how much of the place the rays hold
    if (verb == "skin") { int number = 0; in >> number; chooseSkin(number); return "ok"; }
    if (verb == "hair") { in >> g_hair; return "ok"; }
    if (verb == "time") { in >> g_hour; return "ok"; }
    if (verb == "weather") { in >> g_weather; return "ok"; }
    // camera [<yaw> <pitch> <distance> <x> <y> <z> <follow> [<lens>]] in radians and metres, actor-local. follow is 0, 1 for the hips, and 2 or 3
    // for the left or the right foot. The answer has the lens only if it isn't the usual one.
    // camera now     answers what shows the same at this moment without a foot, going along with the hips. Measurements go on from there.
    if (verb == "camera") {
        View v{}; int follow = 0;
        in >> std::ws;
        bool now = in.peek() == 'n', set = !now && !in.eof();
        if (std::string word; now && (!(in >> word) || word != "now" || in >> word)) return "error unexpected camera values";
        if (set) {
            if (!(in >> v.yaw >> v.pitch >> v.distance >> v.target.x >> v.target.y >> v.target.z >> follow) ||
                !std::isfinite(v.yaw) || !(std::abs(v.pitch) <= 1.5f) ||
                !(v.distance >= 0.03f && v.distance <= 40.f) || !(std::abs(v.target.x) <= 1000.f) ||
                !(std::abs(v.target.y) <= 1000.f) || !(std::abs(v.target.z) <= 1000.f) || follow < 0 || follow > 3)
                return "error invalid camera";
            in >> std::ws;
            if (!in.eof() && (!(in >> v.lens) || !(v.lens >= 0.02f && v.lens <= 2.f))) return "error invalid lens";
            in >> std::ws;
            if (!in.eof()) return "error unexpected camera values";
        }
        return onMainThread([&] {
            if (set) {
                v.target = turned(v.target, g_facing);
                g_view = g_shown = v;
                g_along = follow == 3 ? WITH_RIGHT_FOOT : follow == 2 ? WITH_LEFT_FOOT : follow ? WITH_HIPS : NOTHING;
            }
            // Read the intended endpoint, independent of easing and animated hip offsets.
            bool plain = !now || g_along == NOTHING;
            Vec p = turned(plain ? g_view.target : aim(g_view) - hips() + STANDING, -g_facing);
            std::ostringstream out;
            out.precision(9);
            out << g_view.yaw << ' ' << g_view.pitch << ' ' << g_view.distance << ' '
                << p.x << ' ' << p.y << ' ' << p.z << ' ' << (!plain ? 1 : g_along == WITH_RIGHT_FOOT ? 3 : g_along == WITH_LEFT_FOOT ? 2 : g_along != NOTHING);
            if (g_view.lens != FOV) out << ' ' << g_view.lens;
            return out.str();
        });
    }
    if (verb == "view") {      // view <yaw> <pitch> <distance> <x> <y> <z> [follow [neck | left | right]] [lens <radians>]     left and right are the feet
        View v; Along along = NOTHING; std::string word;
        in >> v.yaw >> v.pitch >> v.distance >> v.target.x >> v.target.y >> v.target.z;
        while (in >> word) {
            if (word == "follow") along = WITH_HIPS;
            else if (word == "neck") along = WITH_NECK;
            else if (word == "left") along = WITH_LEFT_FOOT;
            else if (word == "right") along = WITH_RIGHT_FOOT;
            else if (word != "lens" || !(in >> v.lens) || !(v.lens >= 0.02f && v.lens <= 2.f)) return "error unexpected " + word;
        }
        v.target = turned(v.target, g_facing);
        g_view = v; g_along = along; return "ok";
    }
    if (verb == "lens") {      // lens [<radians>]     looks through another lens, from as far away as shows as much. The usual one without a number
        float lens = FOV;
        in >> std::ws;
        if (!in.eof() && (!(in >> lens) || !(lens >= 0.02f && lens <= 2.f))) return "error invalid lens";
        g_view.distance = std::clamp(g_view.distance * tanf(g_view.lens / 2) / tanf(lens / 2), 0.03f, 40.f);
        g_view.lens = lens;
        return "ok";
    }
    if (verb == "scene") {     // scene <x> <y> <z> <facing> <level path>
        Vec p; float facing; std::string path; in >> p.x >> p.y >> p.z >> facing >> path;
        return onMainThread([&] {
            // The camera's target turns with her, as in turn(). One beside her, such as a foot, would be on her other side in a place that turns her round.
            float by = facing + g_turn - g_facing;
            for (View *v : {&g_view, &g_shown}) v->target = turned(v->target, by);
            g_spot = p; g_facing = facing + g_turn; enter(GROUND);
            ground::arrives(path != g_scene);
            if (path != g_scene) {
                salon::active = salon::room(path);
                g_scene = path; g_loading = true; g_weather = -1; rays::elsewhere();
                at<void (*)(const char *, int, u64, u32, int *, int, u32)>(0x140725340)(g_scene.c_str(), 0, 0, 0, nullptr, -1, 0);
            }
            place();
            return std::string("ok");
        });
    }
    if (verb == "where") {     // where she stands, or jumped from, and faces, as scene takes it
        return onMainThread([&] {
            std::ostringstream out;
            out.precision(9);
            out << g_spot.x << ' ' << (inAir() ? g_ground : g_spot.y) << ' ' << g_spot.z << ' ' << g_facing - g_turn;
            return out.str();
        });
    }
    if (verb == "look") {      // look <26 appearance bytes in hex>
        std::string hex; in >> hex;
        if (hex.size() != 52) return "error expected 26 bytes";
        u8 b[26]; for (int i = 0; i < 26; i++) b[i] = static_cast<u8>(std::stoul(hex.substr(2 * i, 2), nullptr, 16));
        return onMainThread([&] {
            u8 *now = static_cast<u8 *>(g_actor) + 0x8B8;
            // With the same race, sex, body and clan, only what differs changes, as in the game's character creator, and she isn't drawn anew.
            if (u8 *draw = field<u8 *>(g_actor, 0x100); draw && !memcmp(now, b, 3) && now[4] == b[4]) {
                auto change = at<bool (*)(void *, u8, u8)>(0x14160dac0);
                bool changed = true;
                g_applying = draw + 0x9C0;
                for (u8 i = 0; i < 26 && changed; i++) if (now[i] != b[i]) changed = change(static_cast<u8 *>(g_actor) + 0x708, i, b[i]);
                g_applying = nullptr;
                if (changed) return std::string("ok");
            }
            memcpy(now, b, 26); redraw(); return std::string("ok");
        });
    }
    if (verb == "wear") {      // wear <10 gear values in hex>, head to rings
        u64 gear[10]{}; for (u64 &g : gear) in >> std::hex >> g;
        return onMainThread([&] { memcpy(static_cast<u8 *>(g_actor) + 0x868, gear, sizeof gear); redraw(); return std::string("ok"); });
    }
    if (verb == "lift") {      // lift <metres> [<how high bare soles are at rest> [<bone> <x> <y> <z>]...]
        float lift = 0, bare = 0; std::vector<Sole> soles;
        in >> lift >> bare;
        for (Sole s; in >> s.bone >> s.at.x >> s.at.y >> s.at.z;) soles.push_back(s);
        return onMainThread([&] { g_lift = lift; g_bare = bare; g_soles = std::move(soles); barefoot(INFINITY); place(); return std::string("ok"); });
    }
    if (verb == "turn") { float angle; in >> angle; return onMainThread([&] { turn(angle - std::exchange(g_turn, angle)); return std::string("ok"); }); }
    if (verb == "heading") {   // heading hips | chest     degrees about the vertical, relative to the character
        std::string part, extra;
        if (!(in >> part) || in >> extra) return "error Choose hips or chest for the heading.";
        return onMainThread([&] { return pose::heading(part); });
    }
    bool withBones = verb == "with-bones";
    if (withBones) in >> verb;
    if (verb == "picture" || verb == "inspect" || verb == "sections" || verb == "trace" || verb == "surfaces" || verb == "every") {
        std::string path; std::getline(in >> std::ws, path);
        std::unique_lock l(g_pictureLock);
        g_bind = verb == "every" ? inspection::Bind::Every : verb == "surfaces" ? inspection::Bind::Sides :
                 verb == "trace" ? inspection::Bind::All : verb == "sections" ? inspection::Bind::Body : inspection::Bind::None;
        g_inspect = verb != "picture";
        g_withBones = withBones;
        g_wait = g_noWait ? 1 : 300; g_age = 0; g_shown = g_view;
        g_pictureDone.wait(l, [] { return !g_wait; });
        if (withBones && g_picture.bones.empty()) return "error no active animation or complete skeleton for this picture";
        if (g_inspect) {
            if (!g_inspectError.empty()) return "error " + g_inspectError;
            if (!inspection::save(path + ".fit")) return "error cannot write inspection";
        }
        for (u32 &pixel : g_picture.pixels) pixel = _byteswap_ulong(pixel) >> 8;        // the game puts red first, the file blue
        BITMAPFILEHEADER file{0x4D42, 0, 0, 0, 54};
        BITMAPINFOHEADER info{40, static_cast<LONG>(g_picture.width), -static_cast<LONG>(g_picture.height), 1, 32};
        std::ofstream out(path, std::ios::binary);
        out.write(reinterpret_cast<char *>(&file), 14).write(reinterpret_cast<char *>(&info), 40).write(reinterpret_cast<char *>(g_picture.pixels.data()), g_picture.pixels.size() * 4);
        if (!out) return "error can't write " + path;
        std::string reply = headSpot(g_picture.width, g_picture.height);
        if (withBones) reply += "|" + g_picture.bones;
        return reply;
    }
    if (verb == "pose") {      // pose clear | pose <bone> <x> <y> <z>...   see pose.cpp
        std::string reply = pose::posing(in);
        return onMainThread([&] { if (g_paused) leadUp(30); return reply; });      // hair and skirts settle into it
    }
    if (verb == "bones") return onMainThread(pose::bones);
    if (verb == "wet") return pose::wetting(in);       // wet off | wet <from rain> <from water> <up to>
    if (verb == "dropped") { std::lock_guard l(g_droppedLock); return std::exchange(g_dropped, ""); }
    if (verb == "play") {      // play <number> [once]      once: the game doesn't repeat it
        u32 id; std::string how; in >> id >> how;
        return onMainThread([&] { g_paused = false; g_lead = g_tries = 0; g_once = how == "once"; play(static_cast<u16>(id)); return std::string("ok"); });
    }
    if (verb == "speed") { in >> g_speed; return "ok"; }
    if (verb == "rate") {      // rate <pictures a second> | rate off     how many steps a second lead up to a moment, and what the physics go by
        std::string word; float rate = 0;
        in >> word;
        if (word != "off" && (!(std::istringstream(word) >> rate) || !(rate >= 30 && rate <= 240))) return "error expected off, or 30 to 240";
        return onMainThread([&] { g_rate = rate; return std::string("ok"); });
    }
    if (verb == "pause") { bool on; in >> on; return onMainThread([&] {
        if (on && !g_paused && !animations().empty()) { g_moment = timeOf(shown(animations())); g_lead = g_tries = 0; }
        g_paused = on; return std::string("ok");
    }); }
    if (verb == "moment") {    // moment [<seconds> [<frames played up to it>]]     pauses there; returns the moment, the animation's length and number
        float moment; int lead = 1; bool go(in >> moment);
        if (!(in >> lead)) lead = 1;
        return onMainThread([&] {
            if (go) { g_moment = moment; leadUp(lead); g_paused = true; }
            auto playing = animations();
            if (playing.empty()) return std::string("0 0 0");
            float now = timeOf(shown(playing)), length = lengthOf(playing.back());
            if (leading()) now = ending() ? std::min(g_moment, length) : g_moment - floorf(g_moment / length) * length;     // where she is about to be, not how she gets there
            return std::to_string(now) + " " + std::to_string(length) + " " + std::to_string(field<u16>(g_actor, 0xAA0));
        });
    }
    return "error unknown command";
}

static void serve(HANDLE pipe) {
    std::string pending; char chunk[65536]; DWORD n;
    while (ReadFile(pipe, chunk, sizeof chunk, &n, nullptr) && n) {
        pending.append(chunk, n);
        for (size_t end; (end = pending.find('\n')) != std::string::npos;) {
            std::string line = pending.substr(0, end); pending.erase(0, end + 1);
            if (!line.empty() && line.back() == '\r') line.pop_back();
            std::string reply = command(line) + "\n";
            DWORD w;
            if (!WriteFile(pipe, reply.data(), static_cast<DWORD>(reply.size()), &w, nullptr)) break;
        }
    }
    CloseHandle(pipe);
}

static void run() {
    char parent[16]{};
    if (GetEnvironmentVariableA("AETHERFRAME", parent, sizeof parent))     // never outlives the program that started it
        if (HANDLE process = OpenProcess(SYNCHRONIZE, FALSE, atoi(parent)))
            std::thread([process] { WaitForSingleObject(process, INFINITE); TerminateProcess(GetCurrentProcess(), 0); }).detach();
    void *framework;
    while (!(framework = *at<void **>(0x14258d518))) Sleep(20);
    void *tickAddress = (*static_cast<void ***>(framework))[4];
    if (MH_CreateHook(tickAddress, tick, reinterpret_cast<void **>(&g_tick)) != MH_OK || MH_EnableHook(tickAddress) != MH_OK) log("tick hook failed");
    log("ready");
    for (;;) {
        HANDLE pipe = CreateNamedPipeA(("\\\\.\\pipe\\AetherFrame" + std::string(parent)).c_str(), PIPE_ACCESS_DUPLEX, PIPE_TYPE_BYTE | PIPE_REJECT_REMOTE_CLIENTS, 8, 1 << 16, 1 << 16, 0, nullptr);
        if (pipe == INVALID_HANDLE_VALUE) { Sleep(500); continue; }
        if (ConnectNamedPipe(pipe, nullptr) || GetLastError() == ERROR_PIPE_CONNECTED) std::thread(serve, pipe).detach();
        else CloseHandle(pipe);
    }
}

// The benchmark keeps its settings in Documents\My Games\FINAL FANTASY XIV - A Realm Reborn (Benchmark)\FFXIV.cfg, which
// other benchmarks write too: the one the Evercold benchmark leaves stops this one from ever loading anything. It gets
// a file of its own instead, in the benchmark folder. The settings that matter are given each time it starts anyway.
static wchar_t g_settings[MAX_PATH];
using CreateFileW_ = HANDLE (WINAPI *)(LPCWSTR, DWORD, DWORD, LPSECURITY_ATTRIBUTES, DWORD, DWORD, HANDLE);
static CreateFileW_ g_createFile;
static HANDLE WINAPI createFile(LPCWSTR name, DWORD access, DWORD share, LPSECURITY_ATTRIBUTES security, DWORD how, DWORD flags, HANDLE model) {
    if (size_t n = name ? wcslen(name) : 0; n > 10 && (name[n - 10] == L'\\' || name[n - 10] == L'/') && !_wcsicmp(name + n - 9, L"FFXIV.cfg")) name = g_settings;
    return g_createFile(name, access, share, security, how, flags, model);
}

static void ownSettings() {
    GetModuleFileNameW(nullptr, g_settings, MAX_PATH);         // ...\benchmark\game\ffxiv_dx11.exe
    for (int up = 0; up < 2; up++) if (wchar_t *cut = wcsrchr(g_settings, L'\\')) *cut = 0;
    wcscat_s(g_settings, L"\\FFXIV.cfg");
    void *open = reinterpret_cast<void *>(GetProcAddress(GetModuleHandleW(L"kernelbase.dll"), "CreateFileW"));
    if (!open || MH_CreateHook(open, reinterpret_cast<void *>(createFile), reinterpret_cast<void **>(&g_createFile)) != MH_OK || MH_EnableHook(open) != MH_OK) log("settings hook failed");
}

extern "C" HRESULT WINAPI DirectInput8Create(HINSTANCE instance, DWORD version, REFIID iid, void **out, void *outer) {
    static auto real = [] {
        wchar_t path[MAX_PATH]; GetSystemDirectoryW(path, MAX_PATH); wcscat_s(path, L"\\dinput8.dll");
        return reinterpret_cast<HRESULT(WINAPI *)(HINSTANCE, DWORD, REFIID, void **, void *)>(GetProcAddress(LoadLibraryW(path), "DirectInput8Create"));
    }();
    return real(instance, version, iid, out, outer);
}

BOOL WINAPI DllMain(HINSTANCE module, DWORD reason, void *) {
    if (reason != DLL_PROCESS_ATTACH) return TRUE;
    DisableThreadLibraryCalls(module);
    setlocale(LC_CTYPE, ".UTF8");       // for opening files. Only in here: this component has a C runtime of its own
    g_slide = reinterpret_cast<u64>(GetModuleHandleW(nullptr)) - 0x140000000;
    MH_Initialize();
    ownSettings();
    if (!pose::start()) log("pose hooks failed");
    mirrorStart();
    hook(0x140234a40, getAsync, &g_getAsync);
    hook(0x140234ce0, getSync, &g_getSync);
    hook(0x140217740, readSqPack, &g_readSqPack);
    hook(0x140221af0, texLoad, &g_texLoad);
    hook(0x14023dfb0, mdlLoad, &g_mdlLoad);
    hook(0x140402960, createTarget, &g_createTarget);
    hook(0x1405bfd30, eqpEntry, &g_eqpEntry);
    hook(0x14058b0c0, eqdpEquip, &g_eqdpEquip);
    hook(0x14058b1a0, eqdpAccessory, &g_eqdpAccessory);
    hook(0x141687d80, cameraUpdate, &g_cameraUpdate);
    hook(0x141604c70, appearance, &g_appearance);
    hook(0x1403f9b00, present, &g_present);
    hook(0x140404fb0, waitForCard, &g_waitForCard);
    hook(0x141615360, animate, &g_animate);
    hook(0x1405d3a10, blink, &g_blink);
    hook(0x1401f86a0, airLight, &g_airLight);
    hook(0x1416f7e10, physicsStep, &g_physicsStep);
    hook(0x1416f7e50, physicsRate, &g_physicsRate);
    // The benchmark allows one copy of itself, and it takes one of the two places the game has on a PC, the real one included.
    // With names of its own for both, any number of engines run, and all of the game's places stay free for the game.
    char *lock = at<char *>(0x141e696b8), *place = at<char *>(0x141e694c0); DWORD before;
    VirtualProtect(lock, 16, PAGE_READWRITE, &before);
    VirtualProtect(place, 64, PAGE_READWRITE, &before);
    sprintf_s(lock, 16, "b%lu", GetCurrentProcessId());
    sprintf_s(place, 64, "AetherFrame%lu_game%%02d", GetCurrentProcessId());        // the benchmark numbers its places itself
    writeBlank();
    readStartupFiles();
    std::thread(run).detach();
    return TRUE;
}
