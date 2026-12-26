// A polished floor, for a place that has one.
//
// Everything in such a place is drawn a second time upside down under its floor, and mirror.cpp adds the character. The floor's own shader asks for
// two pictures by name: "Glossy", what the floor reflects, and "Ground", how much of the place's light still arrives with the character there.
// A rough floor reflects what touches it sharply and what is further away less so: every point looks in several directions, along the way under
// the floor. The shadow needs rays (light.hlsl): the place's lights are given by the command, as its own light is already in its colours.
#include "ground.h"
#include "card.h"
#include <algorithm>
#include <cmath>
#include <cstring>
#include <mutex>
#include <utility>
#include "../build/engine/ground.hlsl.h"

namespace ground {

static std::mutex g_lock; static float g_at[3]{}; static float g_half = 8, g_open = 0; static rays::Frame g_lights;
void standing(float x, float y, float z) { std::lock_guard l(g_lock); g_at[0] = x; g_at[1] = y; g_at[2] = z; }

struct Picture { ComPtr<ID3D11Texture2D> all; ComPtr<ID3D11ShaderResourceView> read; ComPtr<ID3D11UnorderedAccessView> write; };
static Picture make(ID3D11Device *device, u32 width, u32 height, DXGI_FORMAT format) {
    Picture p; D3D11_TEXTURE2D_DESC d{width, height, 1, 1, format, {1, 0}, D3D11_USAGE_DEFAULT, D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_UNORDERED_ACCESS};
    if (FAILED(device->CreateTexture2D(&d, nullptr, &p.all))) return {};
    device->CreateShaderResourceView(p.all.Get(), nullptr, &p.read); device->CreateUnorderedAccessView(p.all.Get(), nullptr, &p.write);
    return p;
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

void spread(ID3D11Device *device, ID3D11DeviceContext *context, ID3D11RenderTargetView *target, ID3D11Buffer *common) {
    static ComPtr<ID3D11DeviceContext> apart; static ComPtr<ID3D11VertexShader> whole; static ComPtr<ID3D11PixelShader> stored;
    if (!g_wide.used || !g_wide.read) return;
    if (!apart) {
        device->CreateDeferredContext(0, &apart);
        device->CreateVertexShader(ground_whole, sizeof ground_whole, nullptr, &whole); device->CreatePixelShader(ground_stored, sizeof ground_stored, nullptr, &stored);
    }
    auto *c = apart.Get(); D3D11_VIEWPORT port{0, 0, static_cast<float>(g_wide.width), static_cast<float>(g_wide.height), 0, 1};
    c->OMSetRenderTargets(1, &target, nullptr); c->RSSetViewports(1, &port); c->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    c->VSSetShader(whole.Get(), nullptr, 0); c->PSSetShader(stored.Get(), nullptr, 0); c->PSSetShaderResources(0, 1, g_wide.read.GetAddressOf()); c->PSSetConstantBuffers(2, 1, &common);
    c->Draw(3, 0);
    ComPtr<ID3D11CommandList> commands; if (SUCCEEDED(c->FinishCommandList(FALSE, &commands))) context->ExecuteCommandList(commands.Get(), TRUE);
}

ID3D11ShaderResourceView *lit() { return g_wide.used ? g_wide.read.Get() : nullptr; }
bool careful;
void frame() { g_wide.used = false; }

static struct { Picture places, facing, once, all, light; u32 width = 0, height = 0; } g_own;          // as big as the game's picture
void left() { g_wide = {}; g_own = {}; }

Found find(ID3D11Device *device, ID3D11DeviceContext *context, const Under &under, const float *camera) {
    static ComPtr<ID3D11DeviceContext> apart; static ComPtr<ID3D11ComputeShader> floor, mirror, joined, darker; static ComPtr<ID3D11SamplerState> smooth, again; static ComPtr<ID3D11Buffer> numbers;
    auto &[places, facing, once, all, light, width, height] = g_own;
    if (!under.picture || !under.depth || !under.camera || !under.floor) return {};
    if (!apart) {
        device->CreateDeferredContext(0, &apart);
        auto compute = [&](const BYTE *code, size_t size, ComPtr<ID3D11ComputeShader> &out) { device->CreateComputeShader(code, size, nullptr, &out); };
        compute(ground_floor_, sizeof ground_floor_, floor); compute(ground_mirror, sizeof ground_mirror, mirror); compute(ground_joined, sizeof ground_joined, joined); compute(ground_darker, sizeof ground_darker, darker);
        D3D11_SAMPLER_DESC s{D3D11_FILTER_MIN_MAG_MIP_LINEAR, D3D11_TEXTURE_ADDRESS_CLAMP, D3D11_TEXTURE_ADDRESS_CLAMP, D3D11_TEXTURE_ADDRESS_CLAMP}; s.MaxLOD = 99; device->CreateSamplerState(&s, &smooth);
        s.AddressU = s.AddressV = D3D11_TEXTURE_ADDRESS_WRAP; device->CreateSamplerState(&s, &again);
        D3D11_BUFFER_DESC b{48, D3D11_USAGE_DYNAMIC, D3D11_BIND_CONSTANT_BUFFER, D3D11_CPU_ACCESS_WRITE}; device->CreateBuffer(&b, nullptr, &numbers);
    }
    D3D11_TEXTURE2D_DESC d; under.depth->GetDesc(&d);
    if (d.Width != width || d.Height != height) {
        width = d.Width; height = d.Height;
        places = make(device, width, height, DXGI_FORMAT_R32G32B32A32_FLOAT);
        for (auto *p : {&facing, &once, &all, &light}) *p = make(device, width, height, DXGI_FORMAT_R16G16B16A16_FLOAT);
    }
    if (!places.write || !light.write) { width = 0; return {}; }
    float at[3], half, open; rays::Frame lights; { std::lock_guard l(g_lock); memcpy(at, g_at, sizeof at); half = g_half; open = g_open; lights = g_lights; }

    ComPtr<ID3D11ShaderResourceView> depth, marks; D3D11_SHADER_RESOURCE_VIEW_DESC v{DXGI_FORMAT_R24_UNORM_X8_TYPELESS, D3D11_SRV_DIMENSION_TEXTURE2D}; v.Texture2D.MipLevels = 1;
    device->CreateShaderResourceView(under.depth, &v, &depth); v.Format = DXGI_FORMAT_X24_TYPELESS_G8_UINT; device->CreateShaderResourceView(under.depth, &v, &marks);
    auto *c = apart.Get();
    auto run = [&](ID3D11ComputeShader *shader, ID3D11ShaderResourceView *a, ID3D11ShaderResourceView *b, ID3D11ShaderResourceView *third, ID3D11UnorderedAccessView *to, ID3D11UnorderedAccessView *to2 = nullptr) {
        ID3D11ShaderResourceView *from[6] = {a, b, third, depth.Get(), marks.Get(), under.place}, *nothing[6]{}; ID3D11UnorderedAccessView *none[2]{}, *write[2] = {to, to2};
        c->CSSetUnorderedAccessViews(0, 2, none, nullptr); c->CSSetShaderResources(0, 6, nothing); c->CSSetShaderResources(0, 6, from); c->CSSetUnorderedAccessViews(0, 2, write, nullptr);
        c->CSSetShader(shader, nullptr, 0); c->Dispatch((width + 7) / 8, (height + 7) / 8, 1);
    };
    auto begin = [&] {
        D3D11_MAPPED_SUBRESOURCE m; float now[12] = {static_cast<float>(width), static_cast<float>(height), at[1], half, at[0], at[1], at[2], 7, careful ? 64.f : 12.f, under.place && under.common ? 1.f : 0.f, open};
        if (SUCCEEDED(c->Map(numbers.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &m))) { memcpy(m.pData, now, sizeof now); c->Unmap(numbers.Get(), 0); }
        ID3D11Buffer *constants[3] = {numbers.Get(), under.camera, under.common}; c->CSSetConstantBuffers(0, 3, constants);
        ID3D11SamplerState *samplers[2] = {smooth.Get(), again.Get()}; c->CSSetSamplers(0, 2, samplers);
    };
    auto end = [&] { ComPtr<ID3D11CommandList> commands; if (SUCCEEDED(c->FinishCommandList(FALSE, &commands))) context->ExecuteCommandList(commands.Get(), TRUE); };

    begin();
    if (under.place) c->GenerateMips(under.place);
    run(floor.Get(), nullptr, nullptr, under.floor, places.write.Get(), facing.write.Get());
    run(mirror.Get(), under.picture, places.read.Get(), facing.read.Get(), once.write.Get());
    run(joined.Get(), once.read.Get(), places.read.Get(), nullptr, all.write.Get());
    end();
    Found found{all.read.Get(), light.read.Get()};
    if (lights.lights) if (auto *kept = rays::ground(places.all.Get(), lights, camera)) {
        begin(); run(darker.Get(), kept, places.read.Get(), nullptr, light.write.Get()); end();
        return found;
    }
    static constexpr float ALL[4] = {1, 1, 1, 1}; context->ClearUnorderedAccessViewFloat(light.write.Get(), ALL);       // no shadow
    return found;
}

// ground [open] <half the width of the floor's picture> <light from all around: r g b> then for each light: <0 a sheet, 1 a disc, 2 a ring> <middle: x y z> <one side: x y z> <the other: x y z> <r g b>
// open: the picture holds the whole floor, and this is how far from the middle it is as fine as can be.
std::string command(std::istream &in) {
    float half, open = 0; rays::Frame lights; std::string first; in >> first;
    if (first == "open") { in >> open; half = 2 * open; } else half = strtof(first.c_str(), nullptr);
    if (!(in >> lights.ambientColour[0] >> lights.ambientColour[1] >> lights.ambientColour[2]) || !(half > .1f && half < 1000)) return "error invalid ground";
    for (float kind; in >> kind;) {
        if (lights.lights == 8) return "error too many lights";
        auto &l = lights.light[lights.lights++]; l.fade = kind;
        for (float *three : {l.place, l.direction, l.inside[0], l.colour}) for (int i = 0; i < 3; i++) if (!(in >> three[i]) || !std::isfinite(three[i])) return "error invalid ground";
    }
    std::lock_guard l(g_lock); g_half = half; g_open = open; g_lights = lights;
    return "ok";
}

}
