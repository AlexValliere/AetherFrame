// A polished floor, for a place that has one.
//
// Everything in such a place is drawn a second time upside down under its floor, and mirror.cpp adds the character. The floor's own shader asks for
// two pictures by name: "Glossy", what the floor reflects, and "Ground", how much of the place's light still arrives with the character there.
// A rough floor reflects what touches it sharply and what is further away less so: every point looks in several directions, along the way under
// the floor. The shadow needs rays (light.hlsl): the place's lights are given by the command, as its own light is already in its colours.
// A low sun throws a shadow that is longer than the floor. It falls on scenery, too, which says itself how much of its light the sun gives.
//
// A place can have a mirror on its wall. Its scenery is there a second time behind that plane, and mirror.cpp adds the character, and their reflection
// in the floor that is seen there. The shadow that lies on something behind the plane is the one at the point of the room that the mirror shows there.
#include "ground.h"
#include "card.h"
#include "photo.h"
#include <algorithm>
#include <chrono>
#include <cmath>
#include <cstring>
#include <mutex>
#include <utility>
#include <vector>
#include "../build/engine/ground.hlsl.h"

namespace ground {

static std::mutex g_lock; static float g_at[3]{}; static float g_half = 8, g_open = 0, g_water = 0, g_deck = 0, g_hour = 0, g_next = 0; static bool g_lens, g_told; static std::optional<float> g_lamps; static std::optional<Glass> g_glass; static rays::Frame g_lights;         // the sun is the last of them, if there is one
void standing(float x, float y, float z) { std::lock_guard l(g_lock); g_at[0] = x; g_at[1] = y; g_at[2] = z; }
std::array<float, 3> stands() { std::lock_guard l(g_lock); return {g_at[0], g_at[1], g_at[2]}; }
std::optional<float> lamps() { std::lock_guard l(g_lock); return g_lamps; }
std::optional<Glass> glass() { std::lock_guard l(g_lock); return g_glass; }
void arrives(bool another) { std::lock_guard l(g_lock); g_hour = g_next; if (!std::exchange(g_told, false) && another) { g_lamps.reset(); g_glass.reset(); } }

struct Picture { ComPtr<ID3D11Texture2D> all; ComPtr<ID3D11ShaderResourceView> read; ComPtr<ID3D11UnorderedAccessView> write; };
static Picture make(ID3D11Device *device, u32 width, u32 height, DXGI_FORMAT format, u32 sizes = 1) {
    Picture p; D3D11_TEXTURE2D_DESC d{width, height, sizes, 1, format, {1, 0}, D3D11_USAGE_DEFAULT, D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_UNORDERED_ACCESS};
    if (sizes > 1) { d.BindFlags |= D3D11_BIND_RENDER_TARGET; d.MiscFlags = D3D11_RESOURCE_MISC_GENERATE_MIPS; }
    if (FAILED(device->CreateTexture2D(&d, nullptr, &p.all))) return {};
    device->CreateShaderResourceView(p.all.Get(), nullptr, &p.read); device->CreateUnorderedAccessView(p.all.Get(), nullptr, &p.write);
    return p;
}

struct Numbers { float size[2], height, half, middle[3], shadow, taps, lit, open, water, sun[4], focus, band, disc, most, deck, bends, unused[2], glass[4]; };       // as in ground.hlsl
static constexpr float SUN = 3;                     // the kind of light that light.hlsl takes for the sun
float front(std::array<float, 3> camera) {
    std::lock_guard l(g_lock); if (!g_lights.lights || g_lights.light[g_lights.lights - 1].fade != SUN) return -1;
    auto &way = g_lights.light[g_lights.lights - 1].direction; return camera[0] * way[0] + camera[1] * way[1] + camera[2] * way[2];
}

// Scenery with light of its own.
static struct { ComPtr<ID3D11Texture2D> all; ComPtr<ID3D11RenderTargetView> target; ComPtr<ID3D11ShaderResourceView> read; UINT width = 0, height = 0; bool used = false; } g_wide;

ID3D11RenderTargetView *wide(ID3D11Device *device, ID3D11DeviceContext *context, UINT width, UINT height) {
    if (g_wide.width != width || g_wide.height != height) {
        g_wide = {.width = width, .height = height};
        D3D11_TEXTURE2D_DESC d{width, height, 8, 1, DXGI_FORMAT_R16G16B16A16_FLOAT, {1, 0}, D3D11_USAGE_DEFAULT, D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET, 0, D3D11_RESOURCE_MISC_GENERATE_MIPS};
        if (SUCCEEDED(device->CreateTexture2D(&d, nullptr, &g_wide.all))) { device->CreateRenderTargetView(g_wide.all.Get(), nullptr, &g_wide.target); device->CreateShaderResourceView(g_wide.all.Get(), nullptr, &g_wide.read); }
    }
    static constexpr float NOTHING[4]{};
    if (g_wide.target && !std::exchange(g_wide.used, true)) context->ClearRenderTargetView(g_wide.target.Get(), NOTHING);
    return g_wide.target.Get();
}

ID3D11ShaderResourceView *lit() { return g_wide.used ? g_wide.read.Get() : nullptr; }

// Water and floors are drawn by shaders of their own, straight into the game's picture. Where a place's light bends towards white they go here first, see bent() in ground.hlsl.
static struct { ComPtr<ID3D11Texture2D> all; ComPtr<ID3D11RenderTargetView> target; ComPtr<ID3D11ShaderResourceView> read; UINT width = 0, height = 0; } g_beside;
static float g_bends;                               // the same for a whole frame, whatever a command says meanwhile

ID3D11RenderTargetView *beside(ID3D11Device *device, ID3D11DeviceContext *context) {
    if (!g_bends || !g_wide.used) return nullptr;
    if (g_beside.width != g_wide.width || g_beside.height != g_wide.height) {
        g_beside = {.width = g_wide.width, .height = g_wide.height};
        D3D11_TEXTURE2D_DESC d{g_wide.width, g_wide.height, 1, 1, DXGI_FORMAT_R16G16B16A16_FLOAT, {1, 0}, D3D11_USAGE_DEFAULT, D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET};
        if (SUCCEEDED(device->CreateTexture2D(&d, nullptr, &g_beside.all))) { device->CreateRenderTargetView(g_beside.all.Get(), nullptr, &g_beside.target); device->CreateShaderResourceView(g_beside.all.Get(), nullptr, &g_beside.read); }
    }
    static constexpr float NOWHERE[4]{-1, -1, -1, 0};
    if (!g_beside.target || !g_beside.read) return nullptr;
    context->ClearRenderTargetView(g_beside.target.Get(), NOWHERE);
    return g_beside.target.Get();
}
bool careful; float still;
static float g_now;
float now() { return g_now; }
static struct { ComPtr<ID3D11ShaderResourceView> read; std::vector<ComPtr<ID3D11UnorderedAccessView>> write; u32 size = 0; bool made = false; } g_around;
void frame() {
    g_bends = photo::active ? 0 : photo::bends.load(); if (!g_bends) g_beside = {};
    g_wide.used = g_around.made = false;
    static const auto start = std::chrono::steady_clock::now();
    g_now = careful ? still : fmodf(std::chrono::duration<float>(std::chrono::steady_clock::now() - start).count(), 997);
}

ID3D11Buffer *clock(ID3D11Device *device, ID3D11DeviceContext *context) {
    static ComPtr<ID3D11Buffer> buffer; static float last[8]; float hour; { std::lock_guard l(g_lock); hour = g_hour; }
    auto lens = photo::lens(static_cast<float>(g_wide.height)); float next[8]{g_now, hour, careful ? 1.f : 0.f, 0, lens.focus, lens.band, lens.disc, lens.disc > 0 ? g_wide.height * .025f : 0.f};
    if (!buffer) {
        D3D11_SUBRESOURCE_DATA data{next}; D3D11_BUFFER_DESC d{sizeof next, D3D11_USAGE_DEFAULT, D3D11_BIND_CONSTANT_BUFFER};
        device->CreateBuffer(&d, &data, &buffer);
    } else if (memcmp(last, next, sizeof next)) context->UpdateSubresource(buffer.Get(), 0, nullptr, next, 0, 0);
    memcpy(last, next, sizeof next);
    return buffer.Get();
}

static struct { Picture places, facing, once, all, light; u32 width = 0, height = 0; } g_own;          // as big as the game's picture
static struct { Picture shown, reach; u32 width = 0, height = 0; } g_lake;
void left() { g_wide = {}; g_beside = {}; g_own = {}; g_around = {}; g_lake = {}; }

static ComPtr<ID3D11DeviceContext> g_apart; static ComPtr<ID3D11ComputeShader> g_flat, g_floor, g_mirror, g_joined, g_darker, g_sunny, g_turner; static ComPtr<ID3D11VertexShader> g_whole; static ComPtr<ID3D11PixelShader> g_stored, g_shaded, g_joining; static ComPtr<ID3D11BlendState> g_colours;
static ComPtr<ID3D11SamplerState> g_smooth, g_again; static ComPtr<ID3D11Buffer> g_numbers;

static void ready(ID3D11Device *device) {
    if (g_apart) return;
    device->CreateDeferredContext(0, &g_apart);
    auto compute = [&](const BYTE *code, size_t size, ComPtr<ID3D11ComputeShader> &out) { device->CreateComputeShader(code, size, nullptr, &out); };
    compute(ground_floor_, sizeof ground_floor_, g_floor); compute(ground_mirror, sizeof ground_mirror, g_mirror); compute(ground_joined, sizeof ground_joined, g_joined);
    compute(ground_darker, sizeof ground_darker, g_darker); compute(ground_sunny, sizeof ground_sunny, g_sunny); compute(ground_around, sizeof ground_around, g_turner); compute(ground_lake, sizeof ground_lake, g_flat);
    device->CreateVertexShader(ground_whole, sizeof ground_whole, nullptr, &g_whole);
    device->CreatePixelShader(ground_stored, sizeof ground_stored, nullptr, &g_stored); device->CreatePixelShader(ground_shaded, sizeof ground_shaded, nullptr, &g_shaded);
    device->CreatePixelShader(ground_joining, sizeof ground_joining, nullptr, &g_joining);
    D3D11_BLEND_DESC colours{}; colours.RenderTarget[0].RenderTargetWriteMask = 7; device->CreateBlendState(&colours, &g_colours);
    D3D11_SAMPLER_DESC s{D3D11_FILTER_MIN_MAG_MIP_LINEAR, D3D11_TEXTURE_ADDRESS_CLAMP, D3D11_TEXTURE_ADDRESS_CLAMP, D3D11_TEXTURE_ADDRESS_CLAMP}; s.MaxLOD = 99; device->CreateSamplerState(&s, &g_smooth);
    s.AddressU = s.AddressV = D3D11_TEXTURE_ADDRESS_WRAP; device->CreateSamplerState(&s, &g_again);
    D3D11_BUFFER_DESC b{sizeof(Numbers), D3D11_USAGE_DYNAMIC, D3D11_BIND_CONSTANT_BUFFER, D3D11_CPU_ACCESS_WRITE}; device->CreateBuffer(&b, nullptr, &g_numbers);
}

static bool sized(ID3D11Device *device, u32 width, u32 height) {
    if (width != g_own.width || height != g_own.height) {
        g_own.width = width; g_own.height = height;
        g_own.places = make(device, width, height, DXGI_FORMAT_R32G32B32A32_FLOAT);
        for (auto *p : {&g_own.facing, &g_own.once, &g_own.all, &g_own.light}) *p = make(device, width, height, DXGI_FORMAT_R16G16B16A16_FLOAT);
    }
    if (g_own.places.write && g_own.light.write) return true;
    g_own.width = 0; return false;
}

static void finish(ID3D11DeviceContext *context) { ComPtr<ID3D11CommandList> commands; if (SUCCEEDED(g_apart->FinishCommandList(FALSE, &commands))) context->ExecuteCommandList(commands.Get(), TRUE); }
static void number(const Numbers &now) { D3D11_MAPPED_SUBRESOURCE m; if (SUCCEEDED(g_apart->Map(g_numbers.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &m))) { memcpy(m.pData, &now, sizeof now); g_apart->Unmap(g_numbers.Get(), 0); } }
static constexpr float ALL[4] = {1, 1, 1, 1};      // no shadow

// Made again for each picture: the game puts a place's into a list that it keeps, some time after the place is there.
ID3D11ShaderResourceView *around(ID3D11Device *device, ID3D11DeviceContext *context, ID3D11ShaderResourceView *from, float which, float turn) {
    if (std::exchange(g_around.made, true)) return g_around.read.Get();
    D3D11_SHADER_RESOURCE_VIEW_DESC v; from->GetDesc(&v); if (v.ViewDimension != D3D11_SRV_DIMENSION_TEXTURECUBEARRAY) return nullptr;
    ComPtr<ID3D11Resource> picture; from->GetResource(&picture); ComPtr<ID3D11Texture2D> flat; picture.As(&flat); D3D11_TEXTURE2D_DESC d; flat->GetDesc(&d);
    u32 size = d.Width >> v.TextureCubeArray.MostDetailedMip, levels = std::min<u32>(v.TextureCubeArray.MipLevels, d.MipLevels - v.TextureCubeArray.MostDetailedMip);
    ready(device);
    if (g_around.size != size || g_around.write.size() != levels) {
        g_around.read.Reset(); g_around.write.assign(levels, {}); g_around.size = size;
        D3D11_TEXTURE2D_DESC own{size, size, levels, 6, DXGI_FORMAT_R16G16B16A16_FLOAT, {1, 0}, D3D11_USAGE_DEFAULT, D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_UNORDERED_ACCESS, 0, D3D11_RESOURCE_MISC_TEXTURECUBE};
        ComPtr<ID3D11Texture2D> texture; if (FAILED(device->CreateTexture2D(&own, nullptr, &texture))) return nullptr;
        for (u32 i = 0; i < levels; i++) {
            D3D11_UNORDERED_ACCESS_VIEW_DESC w{own.Format, D3D11_UAV_DIMENSION_TEXTURE2DARRAY}; w.Texture2DArray = {i, 0, 6}; device->CreateUnorderedAccessView(texture.Get(), &w, &g_around.write[i]);
        }
        D3D11_SHADER_RESOURCE_VIEW_DESC r{own.Format, D3D11_SRV_DIMENSION_TEXTURECUBEARRAY}; r.TextureCubeArray = {0, levels, 0, 1}; device->CreateShaderResourceView(texture.Get(), &r, &g_around.read);
    }
    auto *c = g_apart.Get(); c->CSSetShader(g_turner.Get(), nullptr, 0); c->CSSetShaderResources(6, 1, &from); c->CSSetSamplers(0, 1, g_smooth.GetAddressOf()); c->CSSetConstantBuffers(0, 1, g_numbers.GetAddressOf());
    for (u32 i = 0; i < levels; i++) {
        float side = static_cast<float>(std::max<u32>(size >> i, 1));
        number({{side, static_cast<float>(i)}, 0, 0, {std::cos(turn), std::sin(turn), which}}); c->CSSetUnorderedAccessViews(2, 1, g_around.write[i].GetAddressOf(), nullptr);
        u32 parts = (static_cast<u32>(side) + 7) / 8; c->Dispatch(parts, parts, 1);
    }
    finish(context);
    return g_around.read.Get();
}

static void paint(ID3D11RenderTargetView *target, ID3D11PixelShader *shader, ID3D11ShaderResourceView *a, ID3D11ShaderResourceView *b) {
    auto *c = g_apart.Get(); D3D11_VIEWPORT port{0, 0, static_cast<float>(g_wide.width), static_cast<float>(g_wide.height), 0, 1}; ID3D11ShaderResourceView *from[2] = {a, b};
    c->OMSetRenderTargets(1, &target, nullptr); c->RSSetViewports(1, &port); c->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    c->VSSetShader(g_whole.Get(), nullptr, 0); c->PSSetShader(shader, nullptr, 0); c->PSSetShaderResources(0, 2, from); c->Draw(3, 0);
}

// The character's shadow on scenery that the sun shines on. Also on what the floor reflects of it.
static void shade(ID3D11Device *device, ID3D11DeviceContext *context, const Look &look) {
    rays::Frame lights; float at[3], deck; { std::lock_guard l(g_lock); memcpy(at, g_at, sizeof at); deck = g_deck; lights = g_lights; }
    bool sunny = lights.lights && lights.light[lights.lights - 1].fade == SUN; if (!sunny && deck <= 0 || !sized(device, g_wide.width, g_wide.height)) return;
    if (deck <= 0) { lights.light[0] = lights.light[lights.lights - 1]; lights.lights = 1; }         // a polished floor has the other lights' shadows, see find()
    float colour[3]{}; if (sunny) memcpy(colour, lights.light[lights.lights - 1].colour, sizeof colour);
    auto *c = g_apart.Get(); ID3D11UnorderedAccessView *none = nullptr; ID3D11ShaderResourceView *nothing[4]{};
    auto begin = [&] {
        Numbers now{.size = {static_cast<float>(g_wide.width), static_cast<float>(g_wide.height)}, .height = at[1], .middle = {at[0], at[1], at[2]}, .shadow = 3, .sun = {colour[0], colour[1], colour[2]}, .deck = deck};
        memcpy(now.glass, lights.glass, sizeof now.glass); number(now);
        ID3D11Buffer *constants[2] = {g_numbers.Get(), look.camera}; c->CSSetConstantBuffers(0, 2, constants); c->PSSetConstantBuffers(0, 1, g_numbers.GetAddressOf());
    };
    auto run = [&](ID3D11ComputeShader *shader, std::initializer_list<ID3D11ShaderResourceView *> from, ID3D11UnorderedAccessView *to) {
        c->CSSetUnorderedAccessViews(0, 1, &none, nullptr); c->CSSetShaderResources(0, 4, nothing); c->CSSetShaderResources(0, static_cast<UINT>(from.size()), from.begin()); c->CSSetUnorderedAccessViews(0, 1, &to, nullptr);
        c->CSSetShader(shader, nullptr, 0); c->Dispatch((g_wide.width + 7) / 8, (g_wide.height + 7) / 8, 1);
    };
    ID3D11ShaderResourceView *kept = nullptr;
    if (look.depth && look.camera && look.numbers) {
        ComPtr<ID3D11ShaderResourceView> depth; D3D11_SHADER_RESOURCE_VIEW_DESC v{DXGI_FORMAT_R24_UNORM_X8_TYPELESS, D3D11_SRV_DIMENSION_TEXTURE2D}; v.Texture2D.MipLevels = 1;
        if (SUCCEEDED(device->CreateShaderResourceView(look.depth, &v, &depth))) {
            begin(); run(g_sunny.Get(), {g_wide.read.Get(), nullptr, nullptr, depth.Get()}, g_own.places.write.Get()); finish(context);
            kept = rays::ground(g_own.places.all.Get(), lights, look.numbers);
        }
    }
    if (!kept) context->ClearUnorderedAccessViewFloat(g_own.light.write.Get(), ALL);
    begin();
    if (kept) run(g_darker.Get(), {kept, g_own.places.read.Get()}, g_own.light.write.Get());
    c->CSSetUnorderedAccessViews(0, 1, &none, nullptr);
    c->CopySubresourceRegion(g_own.once.all.Get(), 0, 0, 0, 0, g_wide.all.Get(), 0, nullptr);
    paint(g_wide.target.Get(), g_shaded.Get(), g_own.once.read.Get(), g_own.light.read.Get());
    finish(context);
}

void spread(ID3D11Device *device, ID3D11DeviceContext *context, ID3D11RenderTargetView *target, ID3D11Buffer *common, const Look &look) {
    if (!g_wide.used || !g_wide.read) return;
    ready(device);
    shade(device, context, look);
    number({.bends = g_bends}); g_apart->PSSetConstantBuffers(0, 1, g_numbers.GetAddressOf());
    g_apart->PSSetConstantBuffers(2, 1, &common);
    paint(target, g_stored.Get(), g_wide.read.Get(), nullptr);
    finish(context);
}

void join(ID3D11Device *device, ID3D11DeviceContext *context, ID3D11RenderTargetView *target, ID3D11Buffer *common) {
    ready(device);
    number({.bends = g_bends}); g_apart->PSSetConstantBuffers(0, 1, g_numbers.GetAddressOf());
    g_apart->PSSetConstantBuffers(2, 1, &common); g_apart->OMSetBlendState(g_colours.Get(), nullptr, ~0u);        // as the game's water: the picture's last number stays
    paint(target, g_joining.Get(), g_beside.read.Get(), nullptr);
    finish(context);
}

Found find(ID3D11Device *device, ID3D11DeviceContext *context, const Under &under, const float *camera) {
    if (g_lake.width) g_lake = {};              // a place has a floor or a lake
    auto &[places, facing, once, all, light, width, height] = g_own;
    if (!under.picture || !under.depth || !under.camera || !under.floor) return {};
    ready(device);
    D3D11_TEXTURE2D_DESC d; under.depth->GetDesc(&d);
    if (!sized(device, d.Width, d.Height)) return {};
    float at[3], half, open, water; bool through; rays::Frame lights; { std::lock_guard l(g_lock); memcpy(at, g_at, sizeof at); half = g_half; open = g_open; water = g_water; through = g_lens; lights = g_lights; }
    auto lens = through ? photo::lens(static_cast<float>(height)) : photo::Lens{};

    ComPtr<ID3D11ShaderResourceView> depth, marks; D3D11_SHADER_RESOURCE_VIEW_DESC v{DXGI_FORMAT_R24_UNORM_X8_TYPELESS, D3D11_SRV_DIMENSION_TEXTURE2D}; v.Texture2D.MipLevels = 1;
    device->CreateShaderResourceView(under.depth, &v, &depth); v.Format = DXGI_FORMAT_X24_TYPELESS_G8_UINT; device->CreateShaderResourceView(under.depth, &v, &marks);
    auto *c = g_apart.Get();
    auto run = [&](ID3D11ComputeShader *shader, ID3D11ShaderResourceView *a, ID3D11ShaderResourceView *b, ID3D11ShaderResourceView *third, ID3D11UnorderedAccessView *to, ID3D11UnorderedAccessView *to2 = nullptr) {
        ID3D11ShaderResourceView *from[6] = {a, b, third, depth.Get(), marks.Get(), under.place}, *nothing[6]{}; ID3D11UnorderedAccessView *none[2]{}, *write[2] = {to, to2};
        c->CSSetUnorderedAccessViews(0, 2, none, nullptr); c->CSSetShaderResources(0, 6, nothing); c->CSSetShaderResources(0, 6, from); c->CSSetUnorderedAccessViews(0, 2, write, nullptr);
        c->CSSetShader(shader, nullptr, 0); c->Dispatch((width + 7) / 8, (height + 7) / 8, 1);
    };
    auto begin = [&] {
        Numbers now{{static_cast<float>(width), static_cast<float>(height)}, at[1], half, {at[0], at[1], at[2]}, 7, careful ? lens.disc > 0 ? 128.f : 64.f : lens.disc > 0 ? 20.f : 12.f, under.place && under.common ? 1.f : 0.f, open, water,
                    {}, lens.focus, lens.band, lens.disc, lens.disc > 0 ? height * .025f : 0.f};
        memcpy(now.glass, lights.glass, sizeof now.glass); number(now);
        ID3D11Buffer *constants[3] = {g_numbers.Get(), under.camera, under.common}; c->CSSetConstantBuffers(0, 3, constants);
        ID3D11SamplerState *samplers[2] = {g_smooth.Get(), g_again.Get()}; c->CSSetSamplers(0, 2, samplers);
    };

    begin();
    if (under.place) c->GenerateMips(under.place);
    run(g_floor.Get(), nullptr, nullptr, under.floor, places.write.Get(), facing.write.Get());
    run(g_mirror.Get(), under.picture, places.read.Get(), facing.read.Get(), once.write.Get());
    run(g_joined.Get(), once.read.Get(), places.read.Get(), nullptr, all.write.Get());
    finish(context);
    Found found{all.read.Get(), light.read.Get()};
    if (lights.lights) if (auto *kept = rays::ground(places.all.Get(), lights, camera)) {
        begin(); run(g_darker.Get(), kept, places.read.Get(), nullptr, light.write.Get()); finish(context);
        return found;
    }
    context->ClearUnorderedAccessViewFloat(light.write.Get(), ALL);
    return found;
}

Found lake(ID3D11Device *device, ID3D11DeviceContext *context, const Under &under) {
    if (!under.picture || !under.depth || !under.camera || !under.place || !under.common) return {};
    ready(device);
    D3D11_TEXTURE2D_DESC d; under.depth->GetDesc(&d); auto &[shown, reach, width, height] = g_lake;
    if (width != d.Width || height != d.Height) {
        width = d.Width; height = d.Height;
        shown = make(device, width, height, DXGI_FORMAT_R16G16B16A16_FLOAT, 8); reach = make(device, width, height, DXGI_FORMAT_R16G16_FLOAT);
    }
    if (!shown.write || !reach.write) { width = 0; return {}; }
    ComPtr<ID3D11ShaderResourceView> depth, marks; D3D11_SHADER_RESOURCE_VIEW_DESC v{DXGI_FORMAT_R24_UNORM_X8_TYPELESS, D3D11_SRV_DIMENSION_TEXTURE2D}; v.Texture2D.MipLevels = 1;
    device->CreateShaderResourceView(under.depth, &v, &depth); v.Format = DXGI_FORMAT_X24_TYPELESS_G8_UINT; device->CreateShaderResourceView(under.depth, &v, &marks);
    Numbers n{.size = {static_cast<float>(width), static_cast<float>(height)}, .lit = 1};                               // the water is at 0, however high the character stands over it
    { std::lock_guard l(g_lock); memcpy(n.middle, g_at, sizeof n.middle); if (g_lights.lights && g_lights.light[g_lights.lights - 1].fade == SUN) memcpy(n.sun, g_lights.light[g_lights.lights - 1].direction, 12); }
    auto *c = g_apart.Get(); number(n);
    ID3D11Buffer *constants[3] = {g_numbers.Get(), under.camera, under.common}; ID3D11ShaderResourceView *from[6] = {under.picture, nullptr, nullptr, depth.Get(), marks.Get(), under.place}; ID3D11UnorderedAccessView *write[2] = {shown.write.Get(), reach.write.Get()};
    c->CSSetConstantBuffers(0, 3, constants); c->CSSetSamplers(0, 1, g_smooth.GetAddressOf()); c->CSSetShaderResources(0, 6, from); c->CSSetUnorderedAccessViews(0, 2, write, nullptr);
    c->CSSetShader(g_flat.Get(), nullptr, 0); c->Dispatch((width + 7) / 8, (height + 7) / 8, 1);
    ID3D11UnorderedAccessView *none[2]{}; c->CSSetUnorderedAccessViews(0, 2, none, nullptr); c->GenerateMips(shown.read.Get());
    finish(context);
    return {.mirror = shown.read.Get(), .reach = reach.read.Get()};
}

// ground pool <how high the character stands over the water> <which time of day it is there, from 0>, or: ground [open, water or tiled] <half the width of the floor's picture> <light from all around: r g b> then for each light: <0 a sheet, 1 a disc, 2 a ring> <middle: x y z> <one side: x y z> <the other: x y z> <r g b>
//   [lens] [lamps <degrees>] [time <which time of day it is there, from 0>] [glass <n: x y z> <d> <r g b>] [sun <the way to it: x y z> <how far it reaches on each side, as a part of the way> <r g b, compared with all other light where it shines, by what the place's shader measures that with: its green, or for a pool .2 .7 .1 of red, green and blue>]
// lens: what the floor reflects is out of focus as well, by how far away it is on the way over the floor.
// lamps: all light on the character goes with the camera, as a photographer's lamps do. In the place they stand as they should for a camera at this angle.
// time: as for a pool, for a place with a polished floor. The time changes with the place itself, see arrives().
// glass: a mirror on a wall, in the plane n.p = d of the world, with n away from the room. r g b: how much of each colour comes back.
// tiled: the picture is repeated as it is. Without any of these words it is shifted outside of the middle, as the first places' floors are.
// open: the picture holds the whole floor, and this is how far from the middle it is as fine as can be.
// water: the same, and as water leans much less than polished stone, the picture has four times the lean.
// pool: moving water around a deck of planks, which is that high over the water, at this one of the place's times of day. The light from all around and the lights are those on the deck there, for the character's shadow.
std::string command(std::istream &in) {
    float half, open = 0, water = 0, deck = 0, hour = -1; bool lens = false; std::optional<float> lamps; std::optional<Glass> glass; rays::Frame lights; std::string first; in >> first;
    if (first == "pool") { if (!(in >> deck >> hour) || !(deck > 0 && deck < 10)) return "error invalid ground"; half = 8; }
    else if (first == "tiled") { in >> half; open = -1; }
    else if (first == "open" || first == "water") { in >> open; half = 2 * open; water = first == "water"; } else half = strtof(first.c_str(), nullptr);
    if (!(in >> lights.ambientColour[0] >> lights.ambientColour[1] >> lights.ambientColour[2]) || !(half > .1f && half < 1000)) return "error invalid ground";
    for (std::string kind; in >> kind;) {
        if (kind == "lens") { lens = true; continue; }
        if (kind == "lamps") {
            float front; if (!(in >> front) || !std::isfinite(front)) return "error invalid ground";
            lamps = front * 3.14159265f / 180; continue;
        }
        if (kind == "time") { if (!(in >> hour) || !(hour >= 0 && hour < 24)) return "error invalid ground"; continue; }
        if (kind == "glass") {
            glass.emplace(); auto &[plane, tint] = *glass;
            for (float &one : plane) if (!(in >> one) || !(std::fabs(one) < 1000)) return "error invalid ground";
            for (float &one : tint) if (!(in >> one) || !(one > 0 && one <= 1)) return "error invalid ground";
            float size = std::hypot(plane[0], plane[1], plane[2]); if (!(size > .1f)) return "error invalid ground";
            for (float &one : plane) one /= size;
            memcpy(lights.glass, plane, sizeof plane); continue;
        }
        if (lights.lights == 9) return "error too many lights";
        auto &l = lights.light[lights.lights++];
        if (kind == "sun") {                        // the last one
            l.fade = SUN;
            if (!(in >> l.direction[0] >> l.direction[1] >> l.direction[2] >> l.outer >> l.colour[0] >> l.colour[1] >> l.colour[2])) return "error invalid ground";
            float size = std::hypot(l.direction[0], l.direction[1], l.direction[2]); if (!(size > .1f && size < 10 && l.outer > 0 && l.outer < 1)) return "error invalid ground";
            for (float &way : l.direction) way /= size;
            break;
        }
        l.fade = strtof(kind.c_str(), nullptr); if (!(l.fade >= 0 && l.fade < SUN)) return "error invalid ground";
        for (float *three : {l.place, l.direction, l.inside[0], l.colour}) for (int i = 0; i < 3; i++) if (!(in >> three[i]) || !std::isfinite(three[i])) return "error invalid ground";
    }
    std::lock_guard l(g_lock); g_half = half; g_open = open; g_water = water; g_deck = deck; if (hour >= 0) g_next = hour; g_lens = lens; g_lamps = lamps; g_glass = glass; g_lights = lights; g_told = true;
    return "ok";
}

}
