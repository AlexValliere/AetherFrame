// Mirrors the character in still water and in a wall mirror, from every side.
//
// Each step the game takes to draw the character is repeated with pictures of its own and with the camera under the water.
// That camera sees the reflection flipped left to right, and the water's shader flips it back.
// This runs while there is water whose shader has a picture named "Mirror".
//
// A place can have a mirror on its wall, too (ground.cpp). Its scenery is there a second time behind that wall, and the character is added here: the same
// steps are repeated once more with the camera behind the wall, and what comes out is put into the game's picture as if it stood there, see settle().
// A polished floor in that mirror shows the character as well: for that the camera is behind the wall and under the floor.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <d3dcompiler.h>
#include <wrl/client.h>
#include <MinHook.h>
#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <functional>
#include <mutex>
#include <optional>
#include <string_view>
#include <unordered_map>
#include <vector>
#include "hair.h"
#include "rays.h"
#include "inspection.h"
#include "salon.h"
#include "photo.h"
#include "ground.h"
#pragma comment(lib, "d3dcompiler")

using Microsoft::WRL::ComPtr;
using u8 = uint8_t; using u32 = uint32_t;

static ID3D11Device *g_device;
static ID3D11DeviceContext *g_context;
static int g_water;                             // frames left to run since the water was last seen
static std::optional<ground::Glass> g_glass;    // the mirror on the place's wall
static int g_polished;                          // and since a place with a polished floor was. The character's shadow on that is always traced: it has no other
int g_rays;                                     // what to trace on the character
enum { REFLECTIONS = 1, LIGHTING = 2, PLACE = 4, EVERYWHERE = 8, SHARP = 16 };      // PLACE: rays also meet the place around the character. EVERYWHERE: they find the place's shadows on the place too, not only on her. SHARP: the place's shadows are as from a narrow sun
static bool g_lit;                              // the lights have been added, so what comes next is see-through
int g_hair;                                     // draw separate hairs: 1 natural, 2 glossy, 3 washed, 4 washed and shiny, 5 washed and matte
static float g_lamp;                            // how bright the game's lamp over the camera is, for characters

// ---- what a shader uses ------------------------------------------------------------

enum Use { CAMERA, JOINTS, LIGHT, SHADOW, CLOUDS, SPARKLES, OCCLUSION, MIRROR, AMBIENT, NORMAL, SURFACE, SKIN, SHADE, SURROUNDINGS, LAMP, TABLE, TYPES, LIT, LAMP_SHADE, CUSTOMIZE, DIFFUSE, DECAL, BUMPS, MASK, SPHERE, TILE_ORB, LAMP_PLACE, ONE, MANY, COLOUR, MATERIAL, WAVING, GLOSSY, GROUND, FLOOR, WIDE, REACH, COMMON, USES };
static constexpr std::string_view NAMES[USES] = {"g_CameraParameter", "g_JointMatrixArray", "g_LightParam", "g_DirectionalShadowParameter",
                                                 "g_CloudShadowMatrix", "g_FakeSpecularParam", "g_SamplerOcclusion", "Mirror",
                                                 "g_AmbientParam", "g_SamplerGBuffer.T", "g_SamplerGBuffer1", "g_SamplerSubsurfaceKernel", "g_SamplerShadow.", "g_SamplerReflectionArray", "g_SamplerAttenuation", "g_SamplerTable", "g_ShaderTypeParameter", "g_SamplerLightDiffuse", "g_SamplerOmniShadowDynamic",
                                                 "g_CustomizeParameter", "g_SamplerDiffuse", "g_SamplerDecal", "g_SamplerNormal", "g_SamplerMask", "g_SamplerSphereMap", "g_SamplerTileOrb",
                                                 "g_SamplerOmniShadowStatic", "g_InstanceData", "g_InstancingData", "g_SamplerColorMap0", "g_MaterialParameter", "g_WavingParam", "Glossy", "Ground", "Floor", "Wide", "Reach", "g_CommonParameter"};      // from g_InstanceData: a model of the place, standing once or many times, its colours, what its surface is like, and how the wind bends it. The next three: a polished floor, see ground.cpp. Wide: scenery with light of its own, brighter than white. Reach: how far away what a lake shows is
static constexpr GUID SLOTS{0xae7e4f4a, 1, 1, {}};
struct Slots { u8 of[USES]; u8 placed, skin, last; }; // placed: a vertex shader that puts scenery or characters in front of the camera. skin: as in skin.cpp. last: 3 for the shader that maps all light to the screen's range
static constexpr u8 NONE = 255;

static Slots read(const u8 *code) {
    Slots slots; memset(&slots, NONE, sizeof slots); slots.placed = slots.last = 0;
    auto number = [](const u8 *p, int i) { return reinterpret_cast<const u32 *>(p)[i]; };
    for (u32 k = 0; k < number(code, 7); k++) {
        const u8 *part = code + number(code, 8 + k);
        if (memcmp(part, "RDEF", 4)) continue;
        part += 8;
        for (u32 i = 0; i < number(part, 2); i++) {
            const u8 *entry = part + number(part, 3) + 32 * i;
            std::string_view name(reinterpret_cast<const char *>(part + number(entry, 0)));
            if (number(entry, 1) == D3D_SIT_SAMPLER) continue;
            if (name == "g_CameraParameter" || name == "Camera") slots.placed = 1;
            slots.last |= name == "sInput.T" ? 1 : name == "sToneMap.T" ? 2 : 0;
            for (int use = 0; use < USES; use++) if (name.starts_with(NAMES[use]) && !name.ends_with("Prev") && (use != MATERIAL || name == NAMES[use])) slots.of[use] = static_cast<u8>(number(entry, 5));
        }
    }
    return slots;
}

static Slots slotsOf(ID3D11DeviceChild *shader) {
    Slots slots; memset(&slots, NONE, sizeof slots); slots.placed = slots.last = 0;
    UINT size = sizeof slots;
    if (shader) shader->GetPrivateData(SLOTS, &size, &slots);
    return slots;
}

template <class T> using Create = HRESULT(STDMETHODCALLTYPE *)(ID3D11Device *, const void *, SIZE_T, ID3D11ClassLinkage *, T **);
using CopyWhole = void(STDMETHODCALLTYPE *)(ID3D11DeviceContext *, ID3D11Resource *, ID3D11Resource *);
static CopyWhole g_copyWhole;
static Create<ID3D11VertexShader> g_createVertex; static Create<ID3D11PixelShader> g_createPixel;
std::vector<u8> reflecting(const u8 *code, size_t size);         // reflecting.cpp
// skin.cpp
u8 skinKind(const u8 *code); void lightSkin(ID3D11DeviceContext *context, UINT slot);
void detailSkin(ID3D11DeviceContext *context, u8 kind, UINT bumps, const std::function<void()> &draw);
template <class T, Create<T> *create>
static HRESULT STDMETHODCALLTYPE createShader(ID3D11Device *device, const void *code, SIZE_T size, ID3D11ClassLinkage *linkage, T **out) {
    std::vector<u8> changed;
    if constexpr (std::is_same_v<T, ID3D11PixelShader>) changed = reflecting(static_cast<const u8 *>(code), size);
    HRESULT result = changed.empty() ? (*create)(device, code, size, linkage, out) : (*create)(device, changed.data(), changed.size(), linkage, out);
    if (SUCCEEDED(result) && out) { Slots slots = read(static_cast<const u8 *>(code)); slots.skin = skinKind(static_cast<const u8 *>(code)); (*out)->SetPrivateData(SLOTS, sizeof slots, &slots);
        if constexpr (std::is_same_v<T, ID3D11VertexShader>) if (slots.of[JOINTS] != NONE) (*out)->SetPrivateData(rays::CODE, static_cast<UINT>(size), code); }
    return result;
}

// ---- numbers sent to the card --------------------------------------------------------

// Constant buffers can't be read back, so the game writes into these copies first. It does so from two threads.
struct Copy { std::vector<u8> data; void *card; };
static std::unordered_map<ID3D11Resource *, Copy> g_copies;
static std::mutex g_copiesLock;

static std::optional<std::vector<u8>> sent(ID3D11Buffer *buffer) {
    std::lock_guard l(g_copiesLock);
    auto copy = g_copies.find(buffer);
    return copy == g_copies.end() ? std::nullopt : std::optional(copy->second.data);
}

// The start of what was sent, without a copy of the rest. Returns how many bytes there were.
static size_t sentStart(ID3D11Buffer *buffer, void *to, size_t most) {
    std::lock_guard l(g_copiesLock);
    auto copy = g_copies.find(buffer);
    if (copy == g_copies.end()) return 0;
    size_t size = std::min(most, copy->second.data.size()); memcpy(to, copy->second.data.data(), size);
    return size;
}

using Map = HRESULT(STDMETHODCALLTYPE *)(ID3D11DeviceContext *, ID3D11Resource *, UINT, D3D11_MAP, UINT, D3D11_MAPPED_SUBRESOURCE *);
static Map g_map;
static HRESULT STDMETHODCALLTYPE map(ID3D11DeviceContext *context, ID3D11Resource *resource, UINT part, D3D11_MAP kind, UINT flags, D3D11_MAPPED_SUBRESOURCE *out) {
    HRESULT result = g_map(context, resource, part, kind, flags, out);
    bool all = g_water || g_rays || g_hair || g_glass;
    if ((!all && !salon::active) || context != g_context || kind != D3D11_MAP_WRITE_DISCARD || FAILED(result)) return result;
    D3D11_RESOURCE_DIMENSION dimension; resource->GetType(&dimension);
    if (dimension != D3D11_RESOURCE_DIMENSION_BUFFER) return result;
    D3D11_BUFFER_DESC d; static_cast<ID3D11Buffer *>(resource)->GetDesc(&d);
    if (!(d.BindFlags & D3D11_BIND_CONSTANT_BUFFER)) return result;
    if (!all && !salon::ambientSize(d.ByteWidth)) return result;
    std::lock_guard l(g_copiesLock);
    Copy &copy = g_copies[resource];
    copy.data.resize(d.ByteWidth); copy.card = out->pData; out->pData = copy.data.data();
    return result;
}

using Unmap = void(STDMETHODCALLTYPE *)(ID3D11DeviceContext *, ID3D11Resource *, UINT);
static Unmap g_unmap;
static void STDMETHODCALLTYPE unmap(ID3D11DeviceContext *context, ID3D11Resource *resource, UINT part) {
    if (std::lock_guard l(g_copiesLock); context == g_context && !g_copies.empty())
        if (auto copy = g_copies.find(resource); copy != g_copies.end() && copy->second.card) {
            memcpy(copy->second.card, copy->second.data.data(), copy->second.data.size());
            copy->second.card = nullptr;
        }
    g_unmap(context, resource, part);
}

// ---- the cameras in the mirrors --------------------------------------------------------

struct Turn { float m[3][4]; };
static Turn operator*(const Turn &a, const Turn &b) {
    Turn out{};
    for (int r = 0; r < 3; r++) for (int c = 0; c < 4; c++) {
        for (int k = 0; k < 3; k++) out.m[r][c] += a.m[r][k] * b.m[k][c];
        if (c == 3) out.m[r][c] += a.m[r][3];
    }
    return out;
}

struct Mirror {
    GUID twin;                                  // under which each of the game's pictures keeps this mirror's own
    bool shown, veiled;                         // in this frame: the character is in it, and has see-through pieces there
    u8 camera[1024];                            // the game's camera, moved behind the mirror
    Turn there, back;                           // from places seen by the game's camera to places seen by this one, and back
    ComPtr<ID3D11Buffer> buffers[USES];
    ComPtr<ID3D11RenderTargetView> veil;        // a wall mirror's see-through pieces alone, and how much they let through
    std::vector<ComPtr<ID3D11DeviceChild>> kept;        // the game's pictures that have one of a wall mirror's
};
enum { UNDER, WALL, BOTH };                     // the water or floor, the mirror on the wall, and what the floor shows there
static Mirror g_mirrors[3]{{{0xae7e4f4a, 2, 1, {}}}, {{0xae7e4f4a, 6, 1, {}}}, {{0xae7e4f4a, 7, 1, {}}}};

// Mirrors a camera at the plane n.p = d, and its picture left to right: so shapes still turn the same way round.
static void moveCamera(Mirror &mirror, const u8 *camera, const float *plane, const std::vector<u8> &game) {
    memmove(mirror.camera, camera, sizeof mirror.camera);
    float *m = reinterpret_cast<float *>(mirror.camera), d = plane[3];
    auto into = [&](float *matrix, int rows) {  // places in the world go into this matrix
        for (float *r = matrix; r < matrix + 4 * rows; r += 4) { float k = 2 * (r[0] * plane[0] + r[1] * plane[1] + r[2] * plane[2]); for (int i : {0, 1, 2}) r[i] -= k * plane[i]; r[3] += k * d; }
    };
    auto from = [&](float *matrix, int rows) {  // and come out of this one
        for (int c = 0; c < 4; c++) { float *r = matrix + c, k = 2 * (r[0] * plane[0] + r[4] * plane[1] + r[8] * plane[2] - (rows == 4 ? r[12] : c == 3) * d); for (int i : {0, 1, 2}) r[4 * i] -= k * plane[i]; }
    };
    auto flip = [&](float *matrix, int rows, bool row, bool column) { for (int c = 0; row && c < 4; c++) matrix[c] *= -1; for (int r = 0; column && r < rows; r++) matrix[4 * r] *= -1; };
    into(m, 3); from(m + 12, 3); into(m + 24, 4); from(m + 40, 4);
    flip(m, 3, true, false); flip(m + 12, 3, false, true);          // to and from the camera
    flip(m + 24, 4, true, false); flip(m + 40, 4, false, true);     // to and from the picture
    for (int projection : {56, 72, 88}) flip(m + projection, 4, true, true);
    Turn view, back, newView, newBack; memcpy(&view, game.data(), sizeof view); memcpy(&back, game.data() + sizeof view, sizeof back);
    memcpy(&newView, m, sizeof newView); memcpy(&newBack, m + 12, sizeof newBack);
    mirror.there = newView * back; mirror.back = view * newBack;
}

// Whether a camera can see the character, who stands there.
static bool inView(const std::vector<u8> &camera, const float *at) {
    const float *toPicture = reinterpret_cast<const float *>(camera.data()) + 24; float to[4]; static constexpr float ROUND = 1.8f;       // as far as arms, wings and weapons reach
    for (float side : {-1.f, 1.f}) for (int axis : {0, 1, 3}) {
        for (int i : {0, 1, 2, 3}) to[i] = toPicture[12 + i] + (axis < 3 ? side * toPicture[4 * axis + i] : 0);
        if (to[0] * at[0] + to[1] * at[1] + to[2] * at[2] + to[3] < -ROUND * std::hypot(to[0], to[1], to[2])) return false;
    }
    return true;
}

static void convert(const Mirror &mirror, Use use, std::vector<u8> &data) {
    float *m = reinterpret_cast<float *>(data.data()); const Turn &there = mirror.there, &back = mirror.back;
    auto direction = [&](float *d) {
        float v[3] = {d[0], d[1], d[2]};
        for (int r = 0; r < 3; r++) d[r] = there.m[r][0] * v[0] + there.m[r][1] * v[1] + there.m[r][2] * v[2];
    };
    if (use == CAMERA) data.assign(mirror.camera, mirror.camera + sizeof mirror.camera);
    if (use == JOINTS) for (size_t i = 0; i + sizeof(Turn) <= data.size(); i += sizeof(Turn)) { Turn &joint = *reinterpret_cast<Turn *>(data.data() + i); joint = there * joint; }
    if (use == LIGHT) direction(m + 4);
    if (use == SHADOW || use == CLOUDS) for (int r = 0; r < 4; r++) {        // places seen by the camera go into this matrix
        float v[4]; memcpy(v, m + 4 * r, sizeof v);
        for (int c = 0; c < 4; c++) m[4 * r + c] = v[0] * back.m[0][c] + v[1] * back.m[1][c] + v[2] * back.m[2][c] + (c == 3 ? v[3] : 0);
    }
    if (use == SPARKLES) for (int i = 0; i < 3; i++) direction(m + 8 * i);
}

static ComPtr<ID3D11Buffer> converted(Mirror &mirror, Use use, ID3D11Buffer *buffer) {
    auto data = sent(buffer);
    if (!data) return {};
    convert(mirror, use, *data);
    auto &own = mirror.buffers[use];
    if (!own) {
        D3D11_BUFFER_DESC d{12288, D3D11_USAGE_DYNAMIC, D3D11_BIND_CONSTANT_BUFFER, D3D11_CPU_ACCESS_WRITE};
        g_device->CreateBuffer(&d, nullptr, &own);
    }
    D3D11_MAPPED_SUBRESOURCE m;
    g_map(g_context, own.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &m);
    memcpy(m.pData, data->data(), std::min<size_t>(data->size(), 12288));
    g_unmap(g_context, own.Get(), 0);
    return own;
}

// ---- pictures of its own ------------------------------------------------------------------

template <class T> static ComPtr<T> twinOf(const Mirror &mirror, ID3D11DeviceChild *original) {
    IUnknown *twin = nullptr; UINT size = sizeof twin;
    original->GetPrivateData(mirror.twin, &size, &twin);
    ComPtr<T> out; out.Attach(static_cast<T *>(twin));
    return out;
}

static void keepTwin(Mirror &mirror, ID3D11DeviceChild *original, IUnknown *twin) {
    if (!twin) return;                          // no memory left for it
    original->SetPrivateDataInterface(mirror.twin, twin);
    if (&mirror != &g_mirrors[UNDER]) mirror.kept.push_back(original);
}

// Few places have a wall mirror, and its pictures are large.
static void forgetTwins(Mirror &mirror) {
    for (auto &original : mirror.kept) original->SetPrivateDataInterface(mirror.twin, nullptr);
    mirror.kept.clear(); mirror.veil.Reset();
}

static ComPtr<ID3D11Texture2D> twinPicture(Mirror &mirror, ID3D11Resource *picture) {
    if (auto known = twinOf<ID3D11Texture2D>(mirror, picture)) return known;
    D3D11_TEXTURE2D_DESC d; static_cast<ID3D11Texture2D *>(picture)->GetDesc(&d);
    ComPtr<ID3D11Texture2D> twin; g_device->CreateTexture2D(&d, nullptr, &twin);
    keepTwin(mirror, picture, twin.Get());
    return twin;
}

template <class View, class Desc>
static ComPtr<View> twinView(Mirror &mirror, View *view, HRESULT (STDMETHODCALLTYPE ID3D11Device::*create)(ID3D11Resource *, const Desc *, View **)) {
    if (auto known = twinOf<View>(mirror, view)) return known;
    ComPtr<ID3D11Resource> picture; view->GetResource(&picture);
    Desc d; view->GetDesc(&d);
    ComPtr<View> twin; (g_device->*create)(twinPicture(mirror, picture.Get()).Get(), &d, &twin);
    keepTwin(mirror, view, twin.Get());
    return twin;
}
static ComPtr<ID3D11RenderTargetView> twinView(Mirror &mirror, ID3D11RenderTargetView *view) { return twinView(mirror, view, &ID3D11Device::CreateRenderTargetView); }
static ComPtr<ID3D11DepthStencilView> twinView(Mirror &mirror, ID3D11DepthStencilView *view) { return twinView(mirror, view, &ID3D11Device::CreateDepthStencilView); }
static ComPtr<ID3D11ShaderResourceView> twinView(Mirror &mirror, ID3D11ShaderResourceView *view) { return twinView(mirror, view, &ID3D11Device::CreateShaderResourceView); }

static SIZE g_size;                             // of the game's picture
static D3D11_TEXTURE2D_DESC describe(ID3D11View *view) {
    D3D11_TEXTURE2D_DESC d{}; ComPtr<ID3D11Resource> r; ComPtr<ID3D11Texture2D> t;
    view->GetResource(&r);
    if (SUCCEEDED(r.As(&t))) t->GetDesc(&d);
    return d;
}
static bool full(ID3D11View *view) { auto d = describe(view); return static_cast<LONG>(d.Width) == g_size.cx && static_cast<LONG>(d.Height) == g_size.cy; }
static bool drawnThisFrame(ID3D11View *view) {  // a picture of what the game's camera sees, at any size
    auto d = describe(view);
    if (!(d.BindFlags & (D3D11_BIND_RENDER_TARGET | D3D11_BIND_DEPTH_STENCIL | D3D11_BIND_UNORDERED_ACCESS))) return false;
    for (int part : {1, 2, 4}) if (static_cast<LONG>(d.Width) == g_size.cx / part && static_cast<LONG>(d.Height) == g_size.cy / part) return true;
    return false;
}

// Copies the scenery into the twin of a picture, flipped. Mirrored twice it's the right way round again.
static void copyScenery(Mirror &mirror, ID3D11Texture2D *picture) {
    if (&mirror == &g_mirrors[BOTH]) return g_copyWhole(g_context, twinPicture(mirror, picture).Get(), picture);
    static ComPtr<ID3D11VertexShader> vertex; static ComPtr<ID3D11PixelShader> colour, depth;
    static ComPtr<ID3D11DepthStencilState> always; static ComPtr<ID3D11DeviceContext> context;      // keeps the game's own settings apart
    if (!context) {
        static constexpr char SOURCE[] = R"(
            Texture2D<float4> T : register(t0);
            float4 vertex(uint i : SV_VertexID) : SV_Position { return float4(i == 1 ? 3 : -1, i == 2 ? -3 : 1, 0, 1); }
            float4 flipped(float4 p) { uint w, h; T.GetDimensions(w, h); return T.Load(int3(w - 1 - (int)p.x, p.y, 0)); }
            float4 colour(float4 p : SV_Position) : SV_Target { return flipped(p); }
            float depth(float4 p : SV_Position) : SV_Depth { return flipped(p).x; })";
        auto compile = [](const char *entry, const char *kind) {
            ComPtr<ID3DBlob> code; D3DCompile(SOURCE, sizeof SOURCE - 1, nullptr, nullptr, nullptr, entry, kind, 0, 0, &code, nullptr); return code;
        };
        auto v = compile("vertex", "vs_5_0"), c = compile("colour", "ps_5_0"), z = compile("depth", "ps_5_0");
        g_device->CreateVertexShader(v->GetBufferPointer(), v->GetBufferSize(), nullptr, &vertex);
        g_device->CreatePixelShader(c->GetBufferPointer(), c->GetBufferSize(), nullptr, &colour);
        g_device->CreatePixelShader(z->GetBufferPointer(), z->GetBufferSize(), nullptr, &depth);
        D3D11_DEPTH_STENCIL_DESC d{TRUE, D3D11_DEPTH_WRITE_MASK_ALL, D3D11_COMPARISON_ALWAYS};
        g_device->CreateDepthStencilState(&d, &always);
        g_device->CreateDeferredContext(0, &context);
    }
    D3D11_TEXTURE2D_DESC d; picture->GetDesc(&d);
    bool isDepth = d.BindFlags & D3D11_BIND_DEPTH_STENCIL;
    auto twin = twinPicture(mirror, picture);
    ComPtr<ID3D11ShaderResourceView> from; ComPtr<ID3D11RenderTargetView> to; ComPtr<ID3D11DepthStencilView> toDepth;
    D3D11_SHADER_RESOURCE_VIEW_DESC s{d.Format == DXGI_FORMAT_R24G8_TYPELESS ? DXGI_FORMAT_R24_UNORM_X8_TYPELESS : d.Format, D3D11_SRV_DIMENSION_TEXTURE2D}; s.Texture2D.MipLevels = 1;
    g_device->CreateShaderResourceView(picture, &s, &from);
    if (isDepth) {
        D3D11_DEPTH_STENCIL_VIEW_DESC z{DXGI_FORMAT_D24_UNORM_S8_UINT, D3D11_DSV_DIMENSION_TEXTURE2D};
        g_device->CreateDepthStencilView(twin.Get(), &z, &toDepth);
        context->ClearDepthStencilView(toDepth.Get(), D3D11_CLEAR_STENCIL, 0, 0);
        context->OMSetRenderTargets(0, nullptr, toDepth.Get());
    } else {
        g_device->CreateRenderTargetView(twin.Get(), nullptr, &to);
        context->OMSetRenderTargets(1, to.GetAddressOf(), nullptr);
    }
    D3D11_VIEWPORT v{0, 0, static_cast<float>(d.Width), static_cast<float>(d.Height), 0, 1}; context->RSSetViewports(1, &v);
    context->OMSetDepthStencilState(always.Get(), 0);
    context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    context->VSSetShader(vertex.Get(), nullptr, 0); context->PSSetShader(isDepth ? depth.Get() : colour.Get(), nullptr, 0);
    context->PSSetShaderResources(0, 1, from.GetAddressOf());
    context->Draw(3, 0);
    ComPtr<ID3D11CommandList> commands; context->FinishCommandList(FALSE, &commands);
    g_context->ExecuteCommandList(commands.Get(), TRUE);
}

// ---- the place, for the rays -------------------------------------------------------------------

// Where a model's corners are among what the game sends for each of them, where each corner is on the model's pictures, and how much the wind bends it. Kept with the layout.
struct Corners { u8 slot, format; uint16_t at; u8 uvSlot, uvFormat; uint16_t uvAt; u8 waveSlot; uint16_t waveAt; };
static constexpr GUID CORNERS{0xae7e4f4a, 5, 1, {}};
using CreateLayout = HRESULT(STDMETHODCALLTYPE *)(ID3D11Device *, const D3D11_INPUT_ELEMENT_DESC *, UINT, const void *, SIZE_T, ID3D11InputLayout **);
static CreateLayout g_createLayout;
static HRESULT STDMETHODCALLTYPE createLayout(ID3D11Device *device, const D3D11_INPUT_ELEMENT_DESC *parts, UINT count, const void *code, SIZE_T size, ID3D11InputLayout **out) {
    HRESULT result = g_createLayout(device, parts, count, code, size, out);
    if (FAILED(result) || !out || !*out) return result;
    Corners c{NONE, 0, 0, NONE, 0, 0, NONE};
    for (UINT i = 0; i < count; i++) if (parts[i].InputSlotClass == D3D11_INPUT_PER_VERTEX_DATA && parts[i].AlignedByteOffset < 65536) {
        bool first = !parts[i].SemanticIndex;
        if (first && !strcmp(parts[i].SemanticName, "POSITION")) { c.slot = static_cast<u8>(parts[i].InputSlot); c.format = static_cast<u8>(parts[i].Format); c.at = static_cast<uint16_t>(parts[i].AlignedByteOffset); }
        if (first && !strcmp(parts[i].SemanticName, "TEXCOORD")) { c.uvSlot = static_cast<u8>(parts[i].InputSlot); c.uvFormat = static_cast<u8>(parts[i].Format); c.uvAt = static_cast<uint16_t>(parts[i].AlignedByteOffset); }
        if (parts[i].SemanticIndex == 1 && !strcmp(parts[i].SemanticName, "COLOR") && parts[i].Format == DXGI_FORMAT_R8G8B8A8_UNORM) { c.waveSlot = static_cast<u8>(parts[i].InputSlot); c.waveAt = static_cast<uint16_t>(parts[i].AlignedByteOffset); }
    }
    if (c.slot != NONE) (*out)->SetPrivateData(CORNERS, sizeof c, &c);
    return result;
}

// Keeps a model of the place as the game draws it, in the camera's picture or in a shadow map. The game sends where it stands, once or for each of several copies.
struct Indexed { UINT count, start; INT base; UINT copies, first; };
static void keepModel(ID3D11DeviceContext *context, const Slots &vertex, const Slots &pixel, const Indexed &i) {
    bool one = vertex.of[ONE] != NONE; static constexpr UINT MOST = 33;         // copies the game sends at once
    if (!rays::wanted(i.count, i.start, i.base)) return;
    if ((!one && vertex.of[MANY] == NONE) || vertex.of[CAMERA] == NONE || (!one && i.first + i.copies > MOST)) return;
    D3D11_PRIMITIVE_TOPOLOGY kind; context->IAGetPrimitiveTopology(&kind);
    if (kind != D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST) return;
    ComPtr<ID3D11Buffer> order; UINT orderAt; DXGI_FORMAT orderFormat; context->IAGetIndexBuffer(&order, &orderFormat, &orderAt);
    if (!order) return;
    ComPtr<ID3D11Buffer> camera, stands; context->VSGetConstantBuffers(vertex.of[CAMERA], 1, &camera); context->VSGetConstantBuffers(vertex.of[one ? ONE : MANY], 1, &stands);
    float seen[104], placed[24 * MOST]; UINT copies = one ? 1 : i.copies;
    if (sentStart(camera.Get(), seen, sizeof seen) < sizeof seen || sentStart(stands.Get(), placed, sizeof placed) < 96 * (one ? 1 : i.first + copies)) return;
    ComPtr<ID3D11InputLayout> layout; context->IAGetInputLayout(&layout); Corners c; UINT size = sizeof c;
    if (!layout || FAILED(layout->GetPrivateData(CORNERS, &size, &c))) return;
    ComPtr<ID3D11Buffer> corners[2]; UINT strides[2], starts[2];
    context->IAGetVertexBuffers(c.slot, 2, corners[0].GetAddressOf(), strides, starts);
    if (!corners[0]) return;
    D3D11_BUFFER_DESC d; corners[0]->GetDesc(&d);
    UINT at = starts[0] + c.at, end = corners[1] == corners[0] && starts[1] > at ? starts[1] : d.ByteWidth;        // the game puts what else it sends for each corner right behind
    if (at >= end) return;
    rays::Drawn drawn{corners[0].Get(), order.Get(), at, strides[0], end - at, orderAt, static_cast<DXGI_FORMAT>(c.format), orderFormat, i.start, i.count, i.base};
    // In a shadow map the game looks at a model's picture only when the picture cuts holes into it.
    ComPtr<ID3D11Buffer> uvs, material; ComPtr<ID3D11ShaderResourceView> holes; UINT uvStride, uvStart;
    if (pixel.of[COLOUR] != NONE && pixel.of[MATERIAL] != NONE) {
        drawn.cut = true;
        bool halves = c.uvFormat == DXGI_FORMAT_R16G16_FLOAT || c.uvFormat == DXGI_FORMAT_R16G16B16A16_FLOAT;
        if (c.uvSlot != NONE && halves) context->IAGetVertexBuffers(c.uvSlot, 1, &uvs, &uvStride, &uvStart);
        context->PSGetShaderResources(pixel.of[COLOUR], 1, &holes); context->PSGetConstantBuffers(pixel.of[MATERIAL], 1, &material);
        if (uvs && holes && material) { drawn.uvs = uvs.Get(); drawn.uvsAt = uvStart + c.uvAt; drawn.uvStride = uvStride; drawn.holes = holes.Get(); drawn.material = material.Get(); }
    }
    // The wind bends leaves: the game's shader moves each corner by as much as the corner's second colour says.
    ComPtr<ID3D11Buffer> waves, waving; UINT waveStride, waveStart;
    if (vertex.of[WAVING] != NONE && c.waveSlot != NONE) {
        context->IAGetVertexBuffers(c.waveSlot, 1, &waves, &waveStride, &waveStart); context->VSGetConstantBuffers(vertex.of[WAVING], 1, &waving);
        if (waves && sentStart(waving.Get(), drawn.wind, sizeof drawn.wind) >= sizeof drawn.wind) { drawn.waves = waves.Get(); drawn.wavesAt = waveStart + c.waveAt; drawn.waveStride = waveStride; }
    }
    rays::model(g_device, context, drawn, seen, placed + (one ? 0 : 24 * i.first), copies);
}

// ---- drawing ---------------------------------------------------------------------------------

static constexpr int TARGETS = 8, PICTURES = 16, BUFFERS = 14;
static bool g_begun, g_coloured, g_done, g_looked;        // this frame
static ComPtr<ID3D11Resource> g_depth, g_nearest, g_picture;        // the game's: how far things are, the same with see-through pieces, and what it colours
static ComPtr<ID3D11ShaderResourceView> g_cast; // the shadow map that the traced light on the character needs, see castScenery
static ID3D11ShaderResourceView *useLight(const Slots &pixel, bool wall = false);

struct State {                                  // what the game has set
    ID3D11RenderTargetView *targets[TARGETS]{}; ID3D11DepthStencilView *depth{};
    ID3D11ShaderResourceView *pictures[PICTURES]{}; ID3D11Buffer *buffers[2][BUFFERS]{};
    State() {
        g_context->OMGetRenderTargets(TARGETS, targets, &depth);
        g_context->PSGetShaderResources(0, PICTURES, pictures);
        g_context->VSGetConstantBuffers(0, BUFFERS, buffers[0]); g_context->PSGetConstantBuffers(0, BUFFERS, buffers[1]);
    }
    void set() {
        g_context->OMSetRenderTargets(TARGETS, targets, depth);
        g_context->PSSetShaderResources(0, PICTURES, pictures);
        g_context->VSSetConstantBuffers(0, BUFFERS, buffers[0]); g_context->PSSetConstantBuffers(0, BUFFERS, buffers[1]);
    }
    template <class T> static void drop(T *&p) { if (p) p->Release(); p = nullptr; }
    ~State() { for (auto &t : targets) drop(t); drop(depth); for (auto &p : pictures) drop(p); for (auto &stage : buffers) for (auto &b : stage) drop(b); }
    template <class T> static void swap(T *&p, ComPtr<T> by) { drop(p); p = by.Detach(); }
};

static ComPtr<ID3D11ShaderResourceView> white() {
    static ComPtr<ID3D11ShaderResourceView> view;
    if (!view) {
        D3D11_TEXTURE2D_DESC d{1, 1, 1, 1, DXGI_FORMAT_R8G8B8A8_UNORM, {1, 0}, D3D11_USAGE_IMMUTABLE, D3D11_BIND_SHADER_RESOURCE};
        u32 pixel = ~0u; D3D11_SUBRESOURCE_DATA data{&pixel, 4};
        ComPtr<ID3D11Texture2D> texture; g_device->CreateTexture2D(&d, &data, &texture); g_device->CreateShaderResourceView(texture.Get(), nullptr, &view);
    }
    return view;
}

// The soft ends of hair are drawn over its solid part. The game keeps them apart by what is in front of the water, but the whole reflection is behind it.
struct InFront {
    ComPtr<ID3D11DepthStencilState> game; UINT mark;
    InFront() {
        g_context->OMGetDepthStencilState(&game, &mark);
        D3D11_DEPTH_STENCIL_DESC d; if (!game) return;
        game->GetDesc(&d);
        if (d.DepthFunc != D3D11_COMPARISON_GREATER_EQUAL) return;
        d.DepthFunc = D3D11_COMPARISON_GREATER;
        ComPtr<ID3D11DepthStencilState> strict; g_device->CreateDepthStencilState(&d, &strict);
        g_context->OMSetDepthStencilState(strict.Get(), mark);
    }
    ~InFront() { g_context->OMSetDepthStencilState(game.Get(), mark); }
};

// somebody: whether the character is there.
static bool begin(const State &game, const Slots &vertex, bool somebody) {
    auto camera = sent(game.buffers[0][vertex.of[CAMERA]]);
    if (!camera) return false;
    auto &[under, wall, both] = g_mirrors; auto d = describe(game.depth);
    if (g_size.cx != static_cast<LONG>(d.Width) || g_size.cy != static_cast<LONG>(d.Height)) for (auto *mirror : {&wall, &both}) forgetTwins(*mirror);
    g_size = {static_cast<LONG>(d.Width), static_cast<LONG>(d.Height)};
    static constexpr float LEVEL[4]{0, 1, 0, 0};
    if (under.shown = g_water || !somebody) moveCamera(under, camera->data(), LEVEL, *camera);
    if (somebody && g_glass) {
        const float *plane = g_glass->plane, *back = reinterpret_cast<const float *>(camera->data()) + 12; auto at = ground::stands(); at[1] += 1;
        auto before = [&](float x, float y, float z) { return plane[3] - plane[0] * x - plane[1] * y - plane[2] * z; };       // how far before the mirror
        float away = before(at[0], at[1], at[2]);
        if (away > 0 && before(back[3], back[7], back[11]) > 0) {                // from behind there is nothing to see
            for (int i : {0, 1, 2}) at[i] += 2 * away * plane[i];
            if (wall.shown = inView(*camera, at.data())) moveCamera(wall, camera->data(), plane, *camera);
            at[1] *= -1;
            if (both.shown = under.shown && inView(*camera, at.data())) moveCamera(both, under.camera, plane, *camera);
        }
    }
    g_depth.Reset(); game.depth->GetResource(&g_depth); g_nearest = g_depth;
    for (auto &mirror : g_mirrors) if (mirror.shown) copyScenery(mirror, static_cast<ID3D11Texture2D *>(g_depth.Get()));
    return g_begun = true;
}

static void colour(ID3D11RenderTargetView *target, ID3D11Buffer *common, ID3D11Buffer *camera) {
    g_picture.Reset(); target->GetResource(&g_picture);
    if (common) {
        std::optional<std::vector<u8>> numbers; if (camera) numbers = sent(camera);
        ground::spread(g_device, g_context, target, common, {static_cast<ID3D11Texture2D *>(g_depth.Get()), camera, numbers ? reinterpret_cast<const float *>(numbers->data()) : nullptr});
    }
    for (auto &mirror : g_mirrors) if (mirror.shown) copyScenery(mirror, static_cast<ID3D11Texture2D *>(g_picture.Get()));
    g_coloured = true;
}

// Lets a shader show what the rays found for the camera whose normals it reads.
static bool g_traced;
static void show(ID3D11ShaderResourceView *normal) {
    ComPtr<ID3D11Resource> picture; if (normal) normal->GetResource(&picture);
    auto *found = rays::found(picture.Get()); g_context->PSSetShaderResources(127, 1, &found);
}

static bool blended(D3D11_BLEND_DESC &d) {
    ComPtr<ID3D11BlendState> blend; float factor[4]; UINT mask; g_context->OMGetBlendState(&blend, factor, &mask);
    if (blend) blend->GetDesc(&d);
    return blend && d.RenderTarget[0].BlendEnable;
}

// See-through pieces in a wall mirror are drawn on nothing: what is behind them comes later, as a polished floor does. The last number of each colour gathers how much they let through.
static bool veilFor(Mirror &mirror) {
    if (mirror.veil) return true;
    D3D11_TEXTURE2D_DESC t{static_cast<UINT>(g_size.cx), static_cast<UINT>(g_size.cy), 1, 1, DXGI_FORMAT_R16G16B16A16_FLOAT, {1, 0}, D3D11_USAGE_DEFAULT, D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE};
    ComPtr<ID3D11Texture2D> picture;            // the card can be full
    return SUCCEEDED(g_device->CreateTexture2D(&t, nullptr, &picture)) && SUCCEEDED(g_device->CreateRenderTargetView(picture.Get(), nullptr, &mirror.veil));
}

struct Veiled {
    ComPtr<ID3D11BlendState> game; float factor[4]; UINT mask;
    Veiled(Mirror &mirror, State &own, D3D11_BLEND_DESC d) {
        g_context->OMGetBlendState(&game, factor, &mask);
        static constexpr float NOTHING[4]{0, 0, 0, 1};
        if (!std::exchange(mirror.veiled, true)) g_context->ClearRenderTargetView(mirror.veil.Get(), NOTHING);
        State::swap(own.targets[0], mirror.veil);
        auto &t = d.RenderTarget[0]; t.SrcBlendAlpha = D3D11_BLEND_ZERO; t.DestBlendAlpha = t.DestBlend; t.BlendOpAlpha = D3D11_BLEND_OP_ADD; t.RenderTargetWriteMask = D3D11_COLOR_WRITE_ENABLE_ALL;
        ComPtr<ID3D11BlendState> gathering; g_device->CreateBlendState(&d, &gathering); g_context->OMSetBlendState(gathering.Get(), factor, mask);
    }
    ~Veiled() { g_context->OMSetBlendState(game.Get(), factor, mask); }
};

static bool isHair(const Slots &vertex, const Slots &pixel) {
    return vertex.of[JOINTS] != NONE && pixel.of[CUSTOMIZE] != NONE && pixel.of[DIFFUSE] == NONE && pixel.of[DECAL] == NONE && pixel.of[CAMERA] != NONE && pixel.of[BUMPS] != NONE && pixel.of[MASK] != NONE;
}

// Repeats what is about to be drawn, if it's a step of drawing the character.
template <class Draw> static void repeat(Mirror &mirror, State &game, const Slots &vertex, const Slots &pixel, Draw draw) {
    bool character = vertex.of[JOINTS] != NONE, wall = &mirror == &g_mirrors[WALL];
    auto *open = wall && (g_rays & LIGHTING) && pixel.of[LIT] != NONE ? useLight(pixel, true) : nullptr;       // the floor's reflection is too coarse for the traced light
    State own;
    for (auto &target : own.targets) if (target) State::swap(target, twinView(mirror, target));
    if (own.depth) State::swap(own.depth, twinView(mirror, own.depth));
    if (!own.targets[0] && own.depth && own.pictures[0]) {          // the nearest water, which hair is drawn in front of or behind: the reflection is behind
        ComPtr<ID3D11Resource> from; game.pictures[0]->GetResource(&from);
        if (from != g_depth) { g_context->ClearDepthStencilView(own.depth, D3D11_CLEAR_DEPTH | D3D11_CLEAR_STENCIL, 1, 0); return; }
    }
    for (int i = 0; i < PICTURES; i++) if (auto &picture = own.pictures[i]) {
        ComPtr<ID3D11Resource> from; picture->GetResource(&from);
        if (twinOf<ID3D11Resource>(mirror, from.Get())) State::swap(picture, twinView(mirror, picture));
        else if (i == pixel.of[OCCLUSION]) State::swap(picture, open && character ? ComPtr<ID3D11ShaderResourceView>(open) : white());
        else if (drawnThisFrame(picture) && !character) return;     // an effect of the picture as a whole
    }
    for (int stage : {0, 1}) for (int use = CAMERA; use <= SPARKLES; use++) if (int slot = (stage ? pixel : vertex).of[use]; slot != NONE) {
        auto buffer = converted(mirror, static_cast<Use>(use), own.buffers[stage][slot]);
        if (!buffer) return;
        State::swap(own.buffers[stage][slot], buffer);
    }
    if (wall && g_cast && rays::works() && !character && pixel.of[SHADOW] != NONE && pixel.of[SKIN] == NONE && pixel.of[SHADE] != NONE) State::swap(own.pictures[pixel.of[SHADE]], g_cast);
    std::optional<Veiled> veiled; D3D11_BLEND_DESC blend{}; ComPtr<ID3D11RenderTargetView> solid = own.targets[0];
    if (character && !game.targets[1] && &mirror != &g_mirrors[UNDER] && blended(blend)) { if (!veilFor(mirror)) return; veiled.emplace(mirror, own, blend); }
    bool shows = g_traced && character && pixel.of[NORMAL] != NONE;
    own.set(); if (shows) show(own.pictures[pixel.of[NORMAL]]);
    auto step = [&] { if constexpr (std::is_invocable_v<Draw, ID3D11RenderTargetView *>) draw(solid.Get()); else draw(); };
    if (character && !game.targets[1]) { InFront order; step(); } else step();
    game.set(); if (shows) show(game.pictures[pixel.of[NORMAL]]);
}

template <class Draw> static void repeat(UINT count, const Slots &vertex, const Slots &pixel, Draw draw) {
    bool character = vertex.of[JOINTS] != NONE;
    if (!character && (!g_begun || vertex.placed || count > 6)) return;
    State game;
    if (character && (!game.targets[0] || !game.depth)) return;
    if (character && !g_begun && !begin(game, vertex, true)) return;
    if (game.depth ? !full(game.depth) : !game.targets[0] || !full(game.targets[0])) return;
    if (character && game.targets[1]) { g_nearest.Reset(); game.depth->GetResource(&g_nearest); }         // see-through pieces come last
    if (character && !game.targets[1] && !g_coloured) colour(game.targets[0], pixel.of[COMMON] == NONE ? nullptr : game.buffers[1][pixel.of[COMMON]], pixel.of[CAMERA] == NONE ? nullptr : game.buffers[1][pixel.of[CAMERA]]);
    for (auto &mirror : g_mirrors) if (mirror.shown && !(g_hair && &mirror == &g_mirrors[WALL] && isHair(vertex, pixel))) repeat(mirror, game, vertex, pixel, draw);      // separate hairs come later, see drawHair
}

// Puts what a wall mirror shows into the game's picture, or into that of the floor's reflection, as if the character stood there: where they are nearer than what is there.
// First the solid pieces, with how far away they are, and later the see-through ones over what is behind them by then.
static void put(Mirror &from, bool solid, ID3D11Texture2D *picture, ID3D11Texture2D *depth) {
    static ComPtr<ID3D11VertexShader> vertex; static ComPtr<ID3D11PixelShader> body, veil; static ComPtr<ID3D11Buffer> tint;
    static ComPtr<ID3D11DepthStencilState> nearer, only; static ComPtr<ID3D11BlendState> over; static ComPtr<ID3D11DeviceContext> context;      // keeps the game's own settings apart
    if (!context) {
        static constexpr char SOURCE[] = R"(
            Texture2D<float4> T : register(t0); Texture2D<float> Far : register(t1); Texture2D<uint2> Marks : register(t2);
            cbuffer Glass : register(b0) { float4 Tint; }
            float4 vertex(uint i : SV_VertexID) : SV_Position { return float4(i == 1 ? 3 : -1, i == 2 ? -3 : 1, 0, 1); }
            int3 flipped(float4 p) { uint w, h; T.GetDimensions(w, h); return int3(w - 1 - (int)p.x, p.y, 0); }
            float4 body(float4 p : SV_Position, out float far : SV_Depth) : SV_Target { int3 at = flipped(p); far = Far.Load(at); if (!(Marks.Load(at).g & 8)) discard; return T.Load(at) * Tint; }
            float4 veil(float4 p : SV_Position, out float far : SV_Depth) : SV_Target { int3 at = flipped(p); float4 c = T.Load(at) * Tint; far = Far.Load(at); if (c.a == 1 && !any(c.rgb)) discard; return c; })";
        auto compile = [](const char *entry, const char *kind) {
            ComPtr<ID3DBlob> code; D3DCompile(SOURCE, sizeof SOURCE - 1, nullptr, nullptr, nullptr, entry, kind, 0, 0, &code, nullptr); return code;
        };
        auto v = compile("vertex", "vs_5_0"), b = compile("body", "ps_5_0"), s = compile("veil", "ps_5_0");
        g_device->CreateVertexShader(v->GetBufferPointer(), v->GetBufferSize(), nullptr, &vertex);
        g_device->CreatePixelShader(b->GetBufferPointer(), b->GetBufferSize(), nullptr, &body);
        g_device->CreatePixelShader(s->GetBufferPointer(), s->GetBufferSize(), nullptr, &veil);
        D3D11_DEPTH_STENCIL_DESC d{TRUE, D3D11_DEPTH_WRITE_MASK_ALL, D3D11_COMPARISON_GREATER_EQUAL, TRUE, 0, 8};       // marked as the game marks the character
        d.FrontFace = d.BackFace = {D3D11_STENCIL_OP_KEEP, D3D11_STENCIL_OP_KEEP, D3D11_STENCIL_OP_REPLACE, D3D11_COMPARISON_ALWAYS};
        g_device->CreateDepthStencilState(&d, &nearer);
        d.DepthWriteMask = D3D11_DEPTH_WRITE_MASK_ZERO; d.StencilEnable = FALSE; g_device->CreateDepthStencilState(&d, &only);
        D3D11_BLEND_DESC o{}; o.RenderTarget[0] = {TRUE, D3D11_BLEND_ONE, D3D11_BLEND_SRC_ALPHA, D3D11_BLEND_OP_ADD, D3D11_BLEND_ZERO, D3D11_BLEND_ONE, D3D11_BLEND_OP_ADD, D3D11_COLOR_WRITE_ENABLE_ALL};
        g_device->CreateBlendState(&o, &over);
        D3D11_BUFFER_DESC n{16, D3D11_USAGE_DEFAULT, D3D11_BIND_CONSTANT_BUFFER}; g_device->CreateBuffer(&n, nullptr, &tint);
        g_device->CreateDeferredContext(0, &context);
    }
    ComPtr<ID3D11Resource> pieces; if (solid) pieces = twinPicture(from, g_picture.Get()); else from.veil->GetResource(&pieces);
    auto depths = twinPicture(from, solid ? g_depth.Get() : g_nearest.Get());
    ComPtr<ID3D11ShaderResourceView> pictures[3]; ComPtr<ID3D11RenderTargetView> to; ComPtr<ID3D11DepthStencilView> toDepth;
    D3D11_SHADER_RESOURCE_VIEW_DESC s{DXGI_FORMAT_R24_UNORM_X8_TYPELESS, D3D11_SRV_DIMENSION_TEXTURE2D}; s.Texture2D.MipLevels = 1;
    g_device->CreateShaderResourceView(pieces.Get(), nullptr, &pictures[0]); g_device->CreateShaderResourceView(depths.Get(), &s, &pictures[1]);
    s.Format = DXGI_FORMAT_X24_TYPELESS_G8_UINT; g_device->CreateShaderResourceView(depths.Get(), &s, &pictures[2]);
    D3D11_DEPTH_STENCIL_VIEW_DESC z{DXGI_FORMAT_D24_UNORM_S8_UINT, D3D11_DSV_DIMENSION_TEXTURE2D};
    g_device->CreateRenderTargetView(picture, nullptr, &to); g_device->CreateDepthStencilView(depth, &z, &toDepth);
    const float *light = g_glass->tint, stored[4]{std::sqrt(light[0]), std::sqrt(light[1]), std::sqrt(light[2]), 1};      // the game stores the square root of light
    context->UpdateSubresource(tint.Get(), 0, nullptr, stored, 0, 0); context->PSSetConstantBuffers(0, 1, tint.GetAddressOf());
    context->OMSetRenderTargets(1, to.GetAddressOf(), toDepth.Get()); context->OMSetDepthStencilState((solid ? nearer : only).Get(), 8);
    context->OMSetBlendState(solid ? nullptr : over.Get(), nullptr, ~0u);
    D3D11_VIEWPORT v{0, 0, static_cast<float>(g_size.cx), static_cast<float>(g_size.cy), 0, 1}; context->RSSetViewports(1, &v);
    context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    context->VSSetShader(vertex.Get(), nullptr, 0); context->PSSetShader((solid ? body : veil).Get(), nullptr, 0);
    context->PSSetShaderResources(0, 3, pictures[0].GetAddressOf());
    context->Draw(3, 0);
    ComPtr<ID3D11CommandList> commands; context->FinishCommandList(FALSE, &commands);
    g_context->ExecuteCommandList(commands.Get(), TRUE);
}

// When the character in the wall mirror goes into the picture.
// The solid pieces do so right before the polished floor is drawn, or the haze where there is none. By then the game has coloured them, in the mirrors too, and is done with all that takes the picture
// for the scenery's and the character's alone: light, soft skin, the scenery's own reflections. What comes next asks how far things are, and that is there from now on: the floor hides behind the
// character in the mirror, the haze is as thick as the way to them, and the lens blurs them by that.
// The see-through pieces follow when the game draws the character's own over the floor: before those, which are always nearer.
static void settle(const Slots &vertex, const Slots &pixel) {
    auto &[under, wall, both] = g_mirrors; auto *depth = static_cast<ID3D11Texture2D *>(g_depth.Get()), *picture = static_cast<ID3D11Texture2D *>(g_picture.Get()); D3D11_BLEND_DESC d{};
    bool floor = pixel.of[MIRROR] != NONE, over = vertex.of[JOINTS] != NONE && pixel.of[LIT] != NONE && pixel.of[SURFACE] != NONE && blended(d), haze = false;
    if (!g_done && !floor && !over && vertex.of[JOINTS] == NONE) {
        ComPtr<ID3D11ShaderResourceView> first; ComPtr<ID3D11RenderTargetView> target; ComPtr<ID3D11Resource> read, drawn;
        g_context->PSGetShaderResources(0, 1, &first); g_context->OMGetRenderTargets(1, &target, nullptr);
        if (first && target) { first->GetResource(&read); target->GetResource(&drawn); haze = read == g_depth && drawn == g_picture; }
    }
    if (!g_done && (floor || over || haze)) {
        if (floor && both.shown) for (bool solid : {true, false}) if (solid || both.veiled) put(both, solid, twinPicture(under, picture).Get(), twinPicture(under, depth).Get());
        if (wall.shown) put(wall, true, picture, depth);
        g_done = true; both.shown = false;
    }
    if (over) { if (wall.shown && wall.veiled) put(wall, false, picture, depth); wall.shown = false; }
}

// Traces what the character reflects of the character. Returns whether what is about to be drawn shows it.
struct Layer { ComPtr<ID3D11Texture2D> depth, normal, surface; };         // the game draws solid and see-through pieces apart
static std::vector<Layer> g_layers;

static void trace(const State &game, const Slots &pixel) {
    auto ambient = sent(game.buffers[1][pixel.of[AMBIENT]]), camera = sent(game.buffers[1][pixel.of[CAMERA]]);
    if (!ambient || !camera) return;
    rays::sky(reinterpret_cast<const float *>(ambient->data())); rays::looking(reinterpret_cast<const float *>(camera->data()));
    if (!(g_rays & REFLECTIONS)) return;
    std::vector<rays::Seen> all;
    static constexpr Turn SAME{{{1, 0, 0, 0}, {0, 1, 0, 0}, {0, 0, 1, 0}}};
    auto add = [&](const Layer &layer, const void *numbers, const Turn &back) {
        rays::Seen seen{layer.depth.Get(), layer.normal.Get(), layer.surface.Get()};
        memcpy(seen.camera, static_cast<const float *>(numbers) + 56, 64); memcpy(seen.camera + 16, &back, sizeof back);
        all.push_back(seen);
    };
    for (auto &layer : g_layers) add(layer, camera->data(), SAME);
    for (auto *mirror : {&g_mirrors[UNDER], &g_mirrors[WALL]}) if (g_begun && !g_done && mirror->shown)
        for (auto &layer : g_layers)
            if (Layer own{twinPicture(*mirror, layer.depth.Get()), twinPicture(*mirror, layer.normal.Get()), twinPicture(*mirror, layer.surface.Get())}; own.depth && own.normal && own.surface) add(own, mirror->camera, mirror->back);
    rays::trace(all, {game.pictures[pixel.of[SURROUNDINGS]], game.buffers[1][pixel.of[CAMERA]], game.buffers[1][pixel.of[AMBIENT]]},
                reinterpret_cast<const float *>(ambient->data()), g_water ? 1.5f : 1);       // the Lake's surroundings are stored 1.5 times as bright
    g_traced = true;
}

template <class Draw> static bool reflect(UINT count, ID3D11VertexShader *shader, const Slots &vertex, const Slots &pixel, Draw draw) {
    if (pixel.of[SKIN] != NONE && pixel.of[LIGHT] != NONE) {
        State game;
        if (auto light = sent(game.buffers[1][pixel.of[LIGHT]])) {
            // The game gives the sun and some lamps shadows of the character, of the place, or of both. A lamp's fade out far from the camera: m_LightFadeValue.
            const float *g = reinterpret_cast<const float *>(light->data());
            float sun = pixel.of[SHADE] != NONE, shaded = light->size() >= 388 ? 1 - std::clamp(g[96], 0.f, 1.f) : 0;
            rays::light(g, pixel.of[LAMP] != NONE, sun ? 1 : pixel.of[LAMP_SHADE] != NONE ? shaded : 0, sun ? 1 : pixel.of[LAMP_PLACE] != NONE ? shaded : 0);
        }
        g_lit = true;
        return false;
    }
    if (pixel.of[LIGHT] != NONE && pixel.of[NORMAL] != NONE && pixel.of[OCCLUSION] != NONE && count == 6) {
        State game;
        if (auto light = sent(game.buffers[1][pixel.of[LIGHT]])) g_lamp = reinterpret_cast<const float *>(light->data())[16];
        return false;
    }
    if ((!g_rays && !g_polished && !inspection::recording()) || vertex.of[JOINTS] == NONE) return false;
    State game;
    if (!game.targets[0] || !game.depth) return false;
    if (game.targets[1]) {
        D3D11_BLEND_DESC d{}; d.RenderTarget[0].RenderTargetWriteMask = D3D11_COLOR_WRITE_ENABLE_ALL;
        if (g_traced || blended(d) || !d.RenderTarget[0].RenderTargetWriteMask) return false;
        Layer layer; ID3D11View *from[] = {game.depth, game.targets[0], game.targets[1]}; ComPtr<ID3D11Texture2D> *to[] = {&layer.depth, &layer.normal, &layer.surface};
        for (int i : {0, 1, 2}) { ComPtr<ID3D11Resource> picture; from[i]->GetResource(&picture); picture.As(to[i]); }
        if (inspection::recording() && (g_layers.empty() || layer.normal == g_layers[0].normal)) {
            auto kind = pixel.skin != NONE ? (pixel.skin % 2 ? inspection::Face : inspection::Body)
                      : pixel.of[TABLE] != NONE ? inspection::Garment : inspection::Other;
            inspection::keep(g_context, shader, count, kind, draw);
        }
        if (g_rays || g_polished) rays::piece(g_device, g_context, shader, count, pixel.of[TABLE] != NONE, !g_layers.empty() && layer.normal != g_layers[0].normal, draw);
        for (auto &known : g_layers) if (known.normal == layer.normal) return false;
        g_layers.push_back(layer);
        return false;
    }
    if (!g_rays || pixel.of[NORMAL] == NONE || pixel.of[SURROUNDINGS] == NONE) return false;
    if (!g_traced && pixel.of[AMBIENT] != NONE && pixel.of[CAMERA] != NONE) trace(game, pixel);
    if (g_traced) show(game.pictures[pixel.of[NORMAL]]);
    return g_traced;
}

// What moves in a place needs one time for all of it: the game gives each model its own.
static constexpr UINT CLOCK = 13;
template <class Draw> static void drawTimed(Draw draw) {
    ComPtr<ID3D11Buffer> before, swaying; g_context->PSGetConstantBuffers(CLOCK, 1, &before); g_context->VSGetConstantBuffers(CLOCK, 1, &swaying);
    auto *clock = ground::clock(g_device, g_context); g_context->PSSetConstantBuffers(CLOCK, 1, &clock); g_context->VSSetConstantBuffers(CLOCK, 1, &clock);
    draw();
    g_context->PSSetConstantBuffers(CLOCK, 1, before.GetAddressOf()); g_context->VSSetConstantBuffers(CLOCK, 1, swaying.GetAddressOf());
}

// Scenery whose picture is named "Wide" has all its light in it. The game's own picture for that ends at white: this lends it a better one.
static ComPtr<ID3D11RenderTargetView> g_lent;           // the game's own. It never empties that, as its own scenery covers all of it. What earlier views left there would glow in the next
template <class Draw> static bool drawWide(const Slots &pixel, Draw draw) {
    if (pixel.of[WIDE] == NONE) return false;
    State game; if (!game.targets[4]) { drawTimed(draw); return true; }         // only its depth, which has to be that of the same moment
    auto d = describe(game.targets[4]); auto *wide = ground::wide(g_device, g_context, d.Width, d.Height); if (!wide) return false;
    State own; State::swap(own.targets[4], ComPtr<ID3D11RenderTargetView>(wide));
    own.set(); drawTimed(draw); game.set(); g_lent = game.targets[4];
    g_water = g_polished = 60;                  // its light is put back before the character is coloured, also when the floor is out of the picture
    return true;
}

// The sun's shadow on the character, without the character's own: rays add that one.
// The game draws what casts shadows five times, for places further and further away, with the character near the end of each.
static constexpr int MAPS = 5;
static struct { ComPtr<ID3D11Texture2D> picture; ComPtr<ID3D11ShaderResourceView> view; bool kept; } g_scenery[MAPS], g_open;       // g_open: a map that nothing casts a shadow in
struct Sun { ComPtr<ID3D11Resource> shadow; ComPtr<ID3D11Texture2D> own; ComPtr<ID3D11RenderTargetView> game, target; ComPtr<ID3D11DepthStencilView> marks; ComPtr<ID3D11ShaderResourceView> view; int step, idle; bool place, all; };        // idle: frames since the game last drew it. all: rays find every shadow of the sun, on the place too
static std::vector<Sun> g_suns;                 // solid and see-through pieces

static void keepScenery() {
    ComPtr<ID3D11DepthStencilView> depth; ComPtr<ID3D11RenderTargetView> target; g_context->OMGetRenderTargets(1, &target, &depth);
    if (target || !depth) return;
    auto d = describe(depth.Get()); D3D11_VIEWPORT port; UINT one = 1; g_context->RSGetViewports(&one, &port);
    if (d.Height != MAPS * d.Width || d.ArraySize != 1) return;
    if (!g_open.view && (g_rays & PLACE)) {
        ComPtr<ID3D11DepthStencilState> state; UINT mark; g_context->OMGetDepthStencilState(&state, &mark); D3D11_DEPTH_STENCIL_DESC order{}; if (state) state->GetDesc(&order);
        bool nearIsMore = order.DepthFunc == D3D11_COMPARISON_GREATER || order.DepthFunc == D3D11_COMPARISON_GREATER_EQUAL;
        D3D11_DEPTH_STENCIL_VIEW_DESC z; depth->GetDesc(&z); ComPtr<ID3D11DepthStencilView> all;
        g_device->CreateTexture2D(&d, nullptr, &g_open.picture); g_device->CreateDepthStencilView(g_open.picture.Get(), &z, &all);
        g_context->ClearDepthStencilView(all.Get(), D3D11_CLEAR_DEPTH, nearIsMore ? 0.f : 1.f, 0);
        D3D11_SHADER_RESOURCE_VIEW_DESC v{DXGI_FORMAT_R16_UNORM, D3D11_SRV_DIMENSION_TEXTURE2D}; v.Texture2D.MipLevels = 1;
        g_device->CreateShaderResourceView(g_open.picture.Get(), &v, &g_open.view);
    }
    auto &map = g_scenery[static_cast<int>(port.TopLeftY / d.Width)];
    if (std::exchange(map.kept, true)) return;
    if (!map.picture) {
        g_device->CreateTexture2D(&d, nullptr, &map.picture);
        D3D11_SHADER_RESOURCE_VIEW_DESC v{DXGI_FORMAT_R16_UNORM, D3D11_SRV_DIMENSION_TEXTURE2D}; v.Texture2D.MipLevels = 1;
        g_device->CreateShaderResourceView(map.picture.Get(), &v, &map.view);
    }
    ComPtr<ID3D11Resource> all; depth->GetResource(&all);
    g_copyWhole(g_context, map.picture.Get(), all.Get());
}

template <class Draw> static void castScenery(const Slots &pixel, Draw draw) {
    State game, own; ComPtr<ID3D11Resource> shadow;
    if (!game.targets[0] || !game.depth || game.targets[1]) return;
    game.targets[0]->GetResource(&shadow);
    auto sun = std::ranges::find(g_suns, shadow, &Sun::shadow);
    if (sun == g_suns.end()) {
        sun = g_suns.insert(sun, {shadow});
        auto d = describe(game.targets[0]); g_device->CreateTexture2D(&d, nullptr, &sun->own);
        g_device->CreateRenderTargetView(sun->own.Get(), nullptr, &sun->target); g_device->CreateShaderResourceView(sun->own.Get(), nullptr, &sun->view);
    }
    if (!sun->step) {
        g_copyWhole(g_context, sun->own.Get(), shadow.Get()); sun->game = game.targets[0]; sun->marks = game.depth;
        sun->place = (g_rays & PLACE) && g_open.view && rays::placed(); sun->all = sun->place && (g_rays & EVERYWHERE);
    }
    sun->idle = 0;
    bool map = pixel.of[SHADE] != NONE && sun->step < MAPS;
    g_cast = !map ? nullptr : sun->place ? g_open.view : g_scenery[sun->step].kept ? g_scenery[sun->step].view : nullptr;
    if (map && sun->all) State::swap(own.pictures[pixel.of[SHADE]], g_open.view);       // rays find every shadow: the picture gets the clouds' shadows alone
    else if (map && g_scenery[sun->step].kept) State::swap(own.pictures[pixel.of[SHADE]], g_scenery[sun->step].view);
    sun->step++;
    State::swap(own.targets[0], sun->target);
    ComPtr<ID3D11DepthStencilState> state, reading; UINT mark; g_context->OMGetDepthStencilState(&state, &mark);
    D3D11_DEPTH_STENCIL_DESC d; state->GetDesc(&d); d.StencilWriteMask = 0; d.DepthWriteMask = D3D11_DEPTH_WRITE_MASK_ZERO;
    // With the place, rays find its shadows on the character. There the picture gets the clouds' shadows alone, from a map that nothing casts a shadow in.
    bool apart = sun->place && !sun->all && map; UINT others = mark, character = mark;
    if (apart) {
        if (!d.StencilEnable || d.FrontFace.StencilFunc != D3D11_COMPARISON_EQUAL) {
            d.StencilEnable = TRUE; d.StencilReadMask = 0; d.FrontFace = d.BackFace = {D3D11_STENCIL_OP_KEEP, D3D11_STENCIL_OP_KEEP, D3D11_STENCIL_OP_KEEP, D3D11_COMPARISON_EQUAL};
        }
        d.StencilReadMask |= 8; others = mark & ~8u; character = mark | 8;      // the game marks the character
    }
    g_device->CreateDepthStencilState(&d, &reading);
    own.set(); g_context->OMSetDepthStencilState(reading.Get(), others);
    draw();
    if (apart) { g_context->PSSetShaderResources(pixel.of[SHADE], 1, g_open.view.GetAddressOf()); g_context->OMSetDepthStencilState(reading.Get(), character); draw(); }
    game.set(); g_context->OMSetDepthStencilState(state.Get(), mark);
}

// Traces the light on the character, after the game has added up all lights and before it uses them.
struct Lights { ComPtr<ID3D11Resource> picture; struct { rays::Lit lit; ComPtr<ID3D11ShaderResourceView> open; bool traced; } of[2]; };      // of the character, and of the one in the wall mirror
static std::vector<Lights> g_lights;            // the game lights solid and see-through pieces apart

static void light(const Slots &pixel) {
    State game;
    if (!game.targets[1] || !game.depth) return;
    ComPtr<ID3D11Resource> picture, depth; game.targets[0]->GetResource(&picture);
    auto known = std::ranges::find(g_lights, picture, &Lights::picture);
    if (known == g_lights.end()) known = g_lights.insert(known, {picture});
    auto &lit = known->of[0].lit, &behind = known->of[1].lit; auto &wall = g_mirrors[WALL]; u32 number = static_cast<u32>(known - g_lights.begin());
    if (!lit.depth) {
        game.depth->GetResource(&depth); depth.As(&lit.depth); lit.marks = game.depth;
        lit.light[0] = game.targets[0]; lit.light[1] = game.targets[1];
        lit.normal = game.pictures[pixel.of[NORMAL]]; lit.surface = game.pictures[pixel.of[SURFACE]]; lit.camera = game.buffers[1][pixel.of[CAMERA]];
        lit.kernel = game.pictures[pixel.of[SKIN]]; if (pixel.of[TYPES] != NONE) lit.types = game.buffers[1][pixel.of[TYPES]];
        if (auto camera = wall.shown && !g_done ? converted(wall, CAMERA, lit.camera.Get()) : nullptr) {
            behind = lit; behind.camera = camera; behind.back = wall.back.m[0];
            behind.depth = twinPicture(wall, lit.depth.Get()); behind.marks = twinView(wall, lit.marks.Get()); behind.normal = twinView(wall, lit.normal.Get()); behind.surface = twinView(wall, lit.surface.Get());
            for (auto &one : behind.light) one = twinView(wall, one.Get());
            if (!behind.light[0] || !behind.light[1]) behind = {};
        }
    }
    if (pixel.of[SHADE] == NONE) return;
    ComPtr<ID3D11Resource> shadow; game.pictures[pixel.of[SHADE]]->GetResource(&shadow);
    auto sun = std::ranges::find(g_suns, shadow, &Sun::shadow); auto light = sent(game.buffers[1][pixel.of[LIGHT]]);
    if (sun == g_suns.end() || !light || !std::exchange(sun->step, 0)) return;
    lit.scenery = sun->view; lit.place = sun->place; lit.all = sun->all; lit.sharp = sun->place && (g_rays & SHARP);
    if (auto camera = sent(game.buffers[1][pixel.of[CAMERA]])) rays::looking(reinterpret_cast<const float *>(camera->data()));
    rays::sun(number, lit, reinterpret_cast<const float *>(light->data()), sun->game.Get(), sun->marks.Get());
    if (!behind.depth) return;
    g_copyWhole(g_context, sun->own.Get(), twinPicture(wall, shadow.Get()).Get());        // drawn with the same maps, see repeat
    behind.scenery = lit.scenery; behind.place = lit.place; behind.sharp = lit.sharp;
    if (auto to = twinView(wall, sun->game.Get())) rays::sun(number, behind, reinterpret_cast<const float *>(light->data()), to.Get(), twinView(wall, sun->marks.Get()).Get());
}

// Returns how much of the sky each point of the character sees, for what is about to be drawn. wall: of the one in the wall mirror.
static ID3D11ShaderResourceView *useLight(const Slots &pixel, bool wall) {
    ComPtr<ID3D11ShaderResourceView> view; ComPtr<ID3D11Resource> picture;
    g_context->PSGetShaderResources(pixel.of[LIT], 1, &view); if (view) view->GetResource(&picture);
    auto known = std::ranges::find(g_lights, picture, &Lights::picture);
    if (known == g_lights.end() || !known->of[wall].lit.depth) return nullptr;
    auto &[lit, open, traced] = known->of[wall];
    if (!std::exchange(traced, true)) open = rays::shade(static_cast<u32>(known - g_lights.begin()), lit);
    return open.Get();
}

static bool drawHair(UINT count, UINT start, INT base, ID3D11VertexShader *shader, const Slots &vertex, const Slots &pixel);

// Use a private copy for the final skin and native hair passes, including the
// translucent ends. Leave the room at full brightness when tracing or drawing gear.
static ComPtr<ID3D11Buffer> salonLight(const Slots &vertex, const Slots &pixel) {
    if (vertex.of[JOINTS] == NONE || pixel.of[SURROUNDINGS] == NONE || pixel.of[AMBIENT] == NONE
        || pixel.of[LIT] == NONE || pixel.of[NORMAL] == NONE || pixel.of[BUMPS] == NONE || pixel.of[MASK] == NONE
        || !salon::active || salon::wet) return {};
    auto has = [&](Use use) { return pixel.of[use] != NONE; };
    auto surface = salon::surface({has(CUSTOMIZE), has(TILE_ORB), has(TABLE), has(SPHERE), has(DIFFUSE), has(DECAL)});
    if (surface == salon::Surface::Other) return {};

    UINT slot = pixel.of[AMBIENT];
    ComPtr<ID3D11Buffer> original;
    g_context->PSGetConstantBuffers(slot, 1, &original);
    salon::Ambient ambient;
    if (!original || sentStart(original.Get(), &ambient, sizeof ambient) != sizeof ambient) return {};
    ambient.reflectionScale *= salon::gain(surface);

    struct Light { ComPtr<ID3D11Buffer> buffer; salon::Ambient last{}; };
    static Light skin, hair;
    auto &light = surface == salon::Surface::Skin ? skin : hair;
    if (!light.buffer || memcmp(&light.last, &ambient, sizeof ambient)) {
        if (!light.buffer) {
            D3D11_BUFFER_DESC desc{sizeof ambient, D3D11_USAGE_DEFAULT, D3D11_BIND_CONSTANT_BUFFER};
            if (FAILED(g_device->CreateBuffer(&desc, nullptr, &light.buffer))) return {};
        }
        g_context->UpdateSubresource(light.buffer.Get(), 0, nullptr, &ambient, 0, 0);
        light.last = ambient;
    }
    g_context->PSSetConstantBuffers(slot, 1, light.buffer.GetAddressOf());
    return original;
}

// The light on the character can go with the camera, see ground.cpp. aetherframe.cpp turns the main light, before its shadows are drawn. This turns the rest
// for what is about to be drawn: the lamps, the soft light and what glossy clothes show of the place. At the angle the place is made for, all stays the game's.
struct Turned {
    ComPtr<ID3D11Buffer> light, soft; ComPtr<ID3D11ShaderResourceView> shown;             // the game's own
    void back(const Slots &pixel) const {
        if (light) g_context->PSSetConstantBuffers(pixel.of[LIGHT], 1, light.GetAddressOf());
        if (soft) g_context->PSSetConstantBuffers(pixel.of[AMBIENT], 1, soft.GetAddressOf());
        if (shown) g_context->PSSetShaderResources(pixel.of[SURROUNDINGS], 1, shown.GetAddressOf());
    }
};
static Turned followed(const Slots &vertex, const Slots &pixel) {
    bool lamp = pixel.of[SKIN] != NONE && pixel.of[LIGHT] != NONE && pixel.of[LAMP] == NONE && pixel.of[SHADE] == NONE;       // from far away and without shadows: the main light has some
    bool worn = vertex.of[JOINTS] != NONE && pixel.of[SURROUNDINGS] != NONE && pixel.of[AMBIENT] != NONE;
    if (!g_polished || !(lamp || worn) || pixel.of[CAMERA] == NONE) return {};
    auto front = ground::lamps(); if (!front) return {};
    ComPtr<ID3D11Buffer> looking; g_context->PSGetConstantBuffers(pixel.of[CAMERA], 1, &looking);
    auto camera = sent(looking.Get()); if (!camera || camera->size() < 96) return {};
    const float *view = reinterpret_cast<const float *>(camera->data()), *back = view + 12;
    // From above or below, the picture's upper side tells better where the camera is.
    float turn = std::atan2(back[2] - back[1] * back[6], back[10] - back[9] * back[6]) - *front, c = std::cos(turn), s = std::sin(turn);
    if (c > .9999995f) return {};
    // The game gives directions as the camera sees them.
    auto around = [&](float *way) {
        float world[3]; for (int i : {0, 1, 2}) world[i] = back[4 * i] * way[0] + back[4 * i + 1] * way[1] + back[4 * i + 2] * way[2];
        float x = world[0] * c + world[2] * s, z = world[2] * c - world[0] * s;
        for (int i : {0, 1, 2}) way[i] = view[4 * i] * x + view[4 * i + 1] * world[1] + view[4 * i + 2] * z;
    };
    struct Own { ComPtr<ID3D11Buffer> buffer; size_t size = 0; };
    // Draws with other numbers. Returns the game's.
    auto instead = [&](Own &own, UINT slot, size_t least, std::initializer_list<int> ways) -> ComPtr<ID3D11Buffer> {
        ComPtr<ID3D11Buffer> original; g_context->PSGetConstantBuffers(slot, 1, &original);
        auto numbers = sent(original.Get()); if (!numbers || numbers->size() < least) return {};
        if (!own.buffer || own.size != numbers->size()) {
            D3D11_BUFFER_DESC d{static_cast<UINT>(own.size = numbers->size()), D3D11_USAGE_DEFAULT, D3D11_BIND_CONSTANT_BUFFER}; own.buffer.Reset();
            if (FAILED(g_device->CreateBuffer(&d, nullptr, &own.buffer))) return {};
        }
        for (int at : ways) around(reinterpret_cast<float *>(numbers->data()) + at);
        g_context->UpdateSubresource(own.buffer.Get(), 0, nullptr, numbers->data(), 0, 0);
        { std::lock_guard l(g_copiesLock); g_copies[own.buffer.Get()] = {std::move(*numbers), nullptr}; }         // what comes next reads it as the game's
        g_context->PSSetConstantBuffers(slot, 1, own.buffer.GetAddressOf());
        return original;
    };
    static Own light, soft; Turned game;
    if (lamp) game.light = instead(light, pixel.of[LIGHT], 112, {4});
    if (worn) {
        g_context->PSGetShaderResources(pixel.of[SURROUNDINGS], 1, &game.shown); ComPtr<ID3D11Buffer> numbers; g_context->PSGetConstantBuffers(pixel.of[AMBIENT], 1, &numbers); float ambient[24];
        if (game.shown && sentStart(numbers.Get(), ambient, sizeof ambient) == sizeof ambient)
            if (auto *shown = ground::around(g_device, g_context, game.shown.Get(), ambient[23], turn)) g_context->PSSetShaderResources(pixel.of[SURROUNDINGS], 1, &shown);
        game.soft = instead(soft, pixel.of[AMBIENT], 96, {0, 4, 8});
    }
    return game;
}

template <class Draw> static void onDraw(ID3D11DeviceContext *context, UINT count, Draw draw, const Indexed *indexed = nullptr) {
    if (context != g_context) return draw();
    ComPtr<ID3D11VertexShader> v; ComPtr<ID3D11PixelShader> p;
    context->VSGetShader(&v, nullptr, nullptr); context->PSGetShader(&p, nullptr, nullptr);
    Slots vertex = slotsOf(v.Get()), pixel = slotsOf(p.Get());
    if (photo::active) {
        if (pixel.last == 3 && photo::finish(g_device, context)) return;
        if (!g_looked && vertex.of[JOINTS] != NONE && pixel.of[LIT] != NONE && pixel.of[CAMERA] != NONE && pixel.of[COMMON] != NONE) {
            ComPtr<ID3D11Buffer> camera, common; ComPtr<ID3D11DepthStencilView> depth;
            context->PSGetConstantBuffers(pixel.of[CAMERA], 1, &camera);
            context->PSGetConstantBuffers(pixel.of[COMMON], 1, &common);
            context->OMGetRenderTargets(0, nullptr, &depth);
            photo::looking(context, camera.Get(), common.Get(), depth.Get());
            g_looked = true;
        }
    } else if (pixel.last == 3) if (auto *lower = photo::held(g_device, context)) {
        ComPtr<ID3D11ShaderResourceView> own; context->PSGetShaderResources(1, 1, &own);
        context->PSSetShaderResources(1, 1, &lower); draw(); context->PSSetShaderResources(1, 1, own.GetAddressOf());
        return;
    }
    if ((g_rays & PLACE) && indexed) keepModel(context, vertex, pixel, *indexed);
    if (drawWide(pixel, draw)) return;
    if (g_coloured && (g_mirrors[WALL].shown || g_mirrors[BOTH].shown)) settle(vertex, pixel);
    if (UINT slot = pixel.of[MIRROR]; slot != NONE) {
        State game; ID3D11Buffer *common = pixel.of[COMMON] == NONE ? nullptr : game.buffers[1][pixel.of[COMMON]]; auto &under = g_mirrors[UNDER];
        // While clothes load nobody is there, and the place alone is in the floor.
        if (!g_begun && pixel.of[GLOSSY] != NONE && vertex.of[CAMERA] != NONE && game.depth) begin(game, vertex, false);
        if (!g_coloured) colour(game.targets[0], common, pixel.of[CAMERA] == NONE ? nullptr : game.buffers[1][pixel.of[CAMERA]]);
        ComPtr<ID3D11Resource> picture; game.targets[0]->GetResource(&picture);
        ComPtr<ID3D11ShaderResourceView> mirror; g_device->CreateShaderResourceView(twinPicture(under, picture.Get()).Get(), nullptr, &mirror);
        context->PSSetShaderResources(slot, 1, mirror.GetAddressOf());
        // A polished floor: its reflection is as blurred as the floor is rough, and the character keeps light from it.
        if (pixel.of[GLOSSY] != NONE && pixel.of[FLOOR] != NONE && pixel.of[CAMERA] != NONE && g_begun) if (auto camera = sent(game.buffers[1][pixel.of[CAMERA]])) {
            ground::Under seen{mirror.Get(), twinPicture(under, g_depth.Get()).Get(), game.buffers[1][pixel.of[CAMERA]], game.pictures[pixel.of[FLOOR]], ground::lit(), common};
            g_polished = 60;
            auto found = ground::find(g_device, context, seen, reinterpret_cast<const float *>(camera->data()));
            context->PSSetShaderResources(pixel.of[GLOSSY], 1, found.mirror ? &found.mirror : mirror.GetAddressOf());
            if (pixel.of[GROUND] != NONE) context->PSSetShaderResources(pixel.of[GROUND], 1, &found.light);
        }
        if (pixel.of[REACH] != NONE && pixel.of[GLOSSY] != NONE && pixel.of[CAMERA] != NONE && g_begun) {        // a lake
            g_polished = 60;
            auto found = ground::lake(g_device, context, {mirror.Get(), twinPicture(under, g_depth.Get()).Get(), game.buffers[1][pixel.of[CAMERA]], nullptr, ground::lit(), common});
            context->PSSetShaderResources(pixel.of[GLOSSY], 1, &found.mirror); context->PSSetShaderResources(pixel.of[REACH], 1, &found.reach);
        }
        auto *beside = common ? ground::beside(g_device, context) : nullptr;
        if (beside) context->OMSetRenderTargets(1, &beside, game.depth);
        drawTimed(draw);
        game.set();
        if (beside) ground::join(g_device, context, game.targets[0], common);
        g_done = true; g_water = 60;
        return;
    }
    if (pixel.of[TYPES] != NONE) lightSkin(context, pixel.of[TYPES]);
    auto turned = followed(vertex, pixel);
    ComPtr<ID3D11ShaderResourceView> occlusion;
    if (g_rays & LIGHTING) {
        if (vertex.of[JOINTS] != NONE) keepScenery();
        if (pixel.of[SHADOW] != NONE && pixel.of[SKIN] == NONE && vertex.of[JOINTS] == NONE) castScenery(pixel, draw);
        if (pixel.of[SKIN] != NONE && pixel.of[LIGHT] != NONE) light(pixel);
        auto *open = pixel.of[LIT] != NONE ? useLight(pixel) : nullptr;
        if (open && vertex.of[JOINTS] != NONE && pixel.of[OCCLUSION] != NONE) {
            context->PSGetShaderResources(pixel.of[OCCLUSION], 1, &occlusion); context->PSSetShaderResources(pixel.of[OCCLUSION], 1, &open);
        }
    }
    bool shows = (g_rays || g_polished || g_hair || inspection::recording()) && reflect(count, v.Get(), vertex, pixel, draw);
    auto whole = [&] { draw(); detailSkin(context, pixel.skin, pixel.of[BUMPS], draw); };
    if ((g_water || g_glass) && !g_done) repeat(count, vertex, pixel, whole);
    if (!g_hair || !drawHair(count, indexed ? indexed->start : 0, indexed ? indexed->base : 0, v.Get(), vertex, pixel)) {
        if (g_hair && vertex.of[JOINTS] != NONE && pixel.of[LIGHT] == NONE) { State game; if (game.targets[4] && game.depth && !g_lit) hair::shadow(count, draw); }
        auto ambient = salonLight(vertex, pixel);
        whole();
        if (ambient) context->PSSetConstantBuffers(pixel.of[AMBIENT], 1, ambient.GetAddressOf());
    }
    if (occlusion) context->PSSetShaderResources(pixel.of[OCCLUSION], 1, occlusion.GetAddressOf());
    if (shows) show(nullptr);
    turned.back(pixel);
}

using DrawIndexed = void(STDMETHODCALLTYPE *)(ID3D11DeviceContext *, UINT, UINT, INT);
static DrawIndexed g_drawIndexed;
static void STDMETHODCALLTYPE drawIndexed(ID3D11DeviceContext *context, UINT count, UINT start, INT base) {
    Indexed indexed{count, start, base, 1, 0};
    onDraw(context, count, [&] { g_drawIndexed(context, count, start, base); }, &indexed);
}

// Draws hair in place of the game, if this piece of the character is hair.
static bool drawHair(UINT count, UINT start, INT base, ID3D11VertexShader *shader, const Slots &vertex, const Slots &pixel) {
    if (!isHair(vertex, pixel)) return false;
    State game; auto &wall = g_mirrors[WALL]; bool twice = g_begun && !g_done && wall.shown && game.targets[0] && game.depth && full(game.depth); auto camera = sent(game.buffers[1][pixel.of[CAMERA]]); auto ambient = pixel.of[AMBIENT] == NONE ? std::nullopt : sent(game.buffers[1][pixel.of[AMBIENT]]);
    if (!camera) return false;
    hair::Seen seen{game.buffers[1][pixel.of[CAMERA]], game.buffers[1][pixel.of[CUSTOMIZE]], ambient ? reinterpret_cast<float *>(ambient->data()) : nullptr, reinterpret_cast<float *>(camera->data())[77],
                    game.pictures[pixel.of[BUMPS]], game.pictures[pixel.of[MASK]], g_lamp, g_hair == 2 ? 1.f : 0.f, g_hair == 3 ? .5f : g_hair == 5 ? 1.f : 0.f, g_hair >= 3 ? 1.f : 0.f, twice};
    auto part = [&](UINT some, UINT from) { g_drawIndexed(g_context, some, from, base); };
    bool drawn = hair::draw(g_device, g_context, shader, count, start, seen, part);
    if (!twice) return drawn;
    if (!drawn) { repeat(wall, game, vertex, pixel, [&] { part(count, start); }); return false; }
    auto looking = converted(wall, CAMERA, seen.camera); auto nearest = twinPicture(wall, g_nearest.Get()); ComPtr<ID3D11DepthStencilView> before;
    D3D11_DEPTH_STENCIL_VIEW_DESC z{DXGI_FORMAT_D24_UNORM_S8_UINT, D3D11_DSV_DIMENSION_TEXTURE2D}; g_device->CreateDepthStencilView(nearest.Get(), &z, &before);
    seen.camera = looking.Get();
    repeat(wall, game, vertex, pixel, [&](ID3D11RenderTargetView *solid) { hair::again(seen, {wall.there.m[0], {wall.back.m[0][3], wall.back.m[1][3], wall.back.m[2][3]}, solid, before.Get()}, part); });
    return true;
}

// Only the place's models are drawn many at once.
using DrawMany = void(STDMETHODCALLTYPE *)(ID3D11DeviceContext *, UINT, UINT, UINT, INT, UINT);
static DrawMany g_drawMany;
static void STDMETHODCALLTYPE drawMany(ID3D11DeviceContext *context, UINT count, UINT copies, UINT start, INT base, UINT first) {
    if ((g_rays & PLACE) && context == g_context && rays::wanted(count, start, base)) {
        ComPtr<ID3D11VertexShader> v; ComPtr<ID3D11PixelShader> p; context->VSGetShader(&v, nullptr, nullptr); context->PSGetShader(&p, nullptr, nullptr);
        keepModel(context, slotsOf(v.Get()), slotsOf(p.Get()), {count, start, base, copies, first});
    }
    if (context == g_context) {
        ComPtr<ID3D11PixelShader> p; context->PSGetShader(&p, nullptr, nullptr);
        if (drawWide(slotsOf(p.Get()), [&] { g_drawMany(context, count, copies, start, base, first); })) return;
    }
    g_drawMany(context, count, copies, start, base, first);
}

using DrawPlain = void(STDMETHODCALLTYPE *)(ID3D11DeviceContext *, UINT, UINT);
static DrawPlain g_draw;
static void STDMETHODCALLTYPE drawPlain(ID3D11DeviceContext *context, UINT count, UINT start) {
    onDraw(context, count, [&] { g_draw(context, count, start); });
}

using Clear = void(STDMETHODCALLTYPE *)(ID3D11DeviceContext *, ID3D11RenderTargetView *, const FLOAT *);
static Clear g_clear;
static void STDMETHODCALLTYPE clear(ID3D11DeviceContext *context, ID3D11RenderTargetView *target, const FLOAT *colour) {
    if (static constexpr float NOTHING[4]{}; context == g_context && g_lent && !ground::lit()) clear(context, std::exchange(g_lent, nullptr).Get(), NOTHING);        // a new frame begins
    if (context == g_context) for (auto &mirror : g_mirrors) if (&mirror == &g_mirrors[UNDER] ? g_water : g_glass.has_value()) if (auto twin = twinOf<ID3D11RenderTargetView>(mirror, target)) g_clear(context, twin.Get(), colour);
    g_clear(context, target, colour);
}

static void STDMETHODCALLTYPE copyWhole(ID3D11DeviceContext *context, ID3D11Resource *to, ID3D11Resource *from) {
    if (g_begun && !g_done && context == g_context && to && from) for (auto &mirror : g_mirrors) if (mirror.shown) if (auto twin = twinOf<ID3D11Resource>(mirror, from)) g_copyWhole(context, twinPicture(mirror, to).Get(), twin.Get());
    g_copyWhole(context, to, from);
}

using CopyPart = void(STDMETHODCALLTYPE *)(ID3D11DeviceContext *, ID3D11Resource *, UINT, UINT, UINT, UINT, ID3D11Resource *, UINT, const D3D11_BOX *);
static CopyPart g_copyPart;
static void STDMETHODCALLTYPE copyPart(ID3D11DeviceContext *context, ID3D11Resource *to, UINT toPart, UINT x, UINT y, UINT z, ID3D11Resource *from, UINT part, const D3D11_BOX *box) {
    if (g_begun && !g_done && context == g_context && to && from) for (auto &mirror : g_mirrors) if (mirror.shown) if (auto twin = twinOf<ID3D11Resource>(mirror, from)) g_copyPart(context, twinPicture(mirror, to).Get(), toPart, x, y, z, twin.Get(), part, box);
    g_copyPart(context, to, toPart, x, y, z, from, part, box);
}

// ---- start -------------------------------------------------------------------------------------

void mirrorFrame() {           // after each frame
    g_begun = g_coloured = g_done = g_looked = false; ground::frame(); photo::frame();
    rays::frame((g_rays & PLACE) && (g_rays & (LIGHTING | REFLECTIONS))); hair::frame(); g_layers.clear(); g_traced = g_lit = false;
    g_lights.clear(); g_cast.Reset(); g_depth.Reset(); g_nearest.Reset(); g_picture.Reset(); g_glass = ground::glass();
    if (!g_glass) rays::leftMirror();           // its pictures are large
    for (auto &mirror : g_mirrors) { mirror.shown = mirror.veiled = false; if (!g_glass && !mirror.kept.empty()) forgetTwins(mirror); }
    for (auto &map : g_scenery) map.kept = false;
    std::erase_if(g_suns, [](Sun &sun) { return ++sun.idle > 60; });        // the game makes new pictures for each size, and these are large
    if (g_water) g_water--;
    if (g_polished && !--g_polished) { ground::left(); rays::leftGround(); }      // their pictures are large
}

template <class T> static void hookMethod(void *object, int number, T replacement, T *original) {
    void *target = (*static_cast<void ***>(object))[number];
    MH_CreateHook(target, reinterpret_cast<void *>(replacement), reinterpret_cast<void **>(original));
    MH_EnableHook(target);
}

static decltype(&D3D11CreateDevice) g_createDevice;
static HRESULT WINAPI createDevice(IDXGIAdapter *adapter, D3D_DRIVER_TYPE type, HMODULE software, UINT flags, const D3D_FEATURE_LEVEL *levels, UINT count, UINT sdk,
                                   ID3D11Device **device, D3D_FEATURE_LEVEL *level, ID3D11DeviceContext **context) {
    HRESULT result = g_createDevice(adapter, type, software, flags, levels, count, sdk, device, level, context);
    if (SUCCEEDED(result) && device && context && !g_device) {      // the game's is the first
        g_device = *device; g_context = *context;
        hookMethod(g_device, 11, createLayout, &g_createLayout);
        hookMethod(g_device, 12, createShader<ID3D11VertexShader, &g_createVertex>, &g_createVertex);
        hookMethod(g_device, 15, createShader<ID3D11PixelShader, &g_createPixel>, &g_createPixel);
        hookMethod(g_context, 12, drawIndexed, &g_drawIndexed);
        hookMethod(g_context, 13, drawPlain, &g_draw);
        hookMethod(g_context, 14, map, &g_map);
        hookMethod(g_context, 15, unmap, &g_unmap);
        hookMethod(g_context, 20, drawMany, &g_drawMany);
        hookMethod(g_context, 46, copyPart, &g_copyPart);
        hookMethod(g_context, 47, copyWhole, &g_copyWhole);
        hookMethod(g_context, 50, clear, &g_clear);
    }
    return result;
}

void mirrorStart() {
    void *target = reinterpret_cast<void *>(GetProcAddress(LoadLibraryA("d3d11.dll"), "D3D11CreateDevice"));
    MH_CreateHook(target, reinterpret_cast<void *>(createDevice), reinterpret_cast<void **>(&g_createDevice));
    MH_EnableHook(target);
}
