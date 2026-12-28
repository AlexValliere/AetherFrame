// Draws the character's hair as separate hairs.
//
// The game draws a haircut as strips. The first time it does, hairs are grown along them (grow.cpp), clear of the rest of the character,
// which is kept for that in the next frame. Then, each frame:
// 1. While the game draws the haircut's solid parts, its posed triangles are kept and the hairs follow them.
// 2. The strips are left out of the picture. They still cast the game's shadows, and fur stays.
// 3. Where the game would add the strips' soft ends, the hairs are drawn and lit (hair.hlsl). A wall mirror then shows them once more, see mirror.cpp.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <wrl/client.h>
#include <algorithm>
#include <cmath>
#include <cstring>
#include <future>
#include <list>
#include <utility>
#include "hair.h"
#include "../build/engine/hair.hlsl.h"

using Microsoft::WRL::ComPtr;
using u32 = uint32_t; using u8 = uint8_t;

namespace hair {

static constexpr float WIDTH = .00018f;         // of a hair, in metres. There are fewer than on a real head, so they are thicker.
static constexpr u32 SHADOWS = 4, SHADE = 2048, SAMPLES = 8;

struct Cut {                                    // a haircut the game has drawn
    ComPtr<ID3D11Buffer> indices; u32 start, count; float fluff;
    std::function<void(std::vector<float>)> begin; u32 met = 0, kept = 0, seen = 0;         // grows it, once the rest of the character is kept. The frames it was first drawn in, kept in, last drawn in
    std::future<Grown> growing;
    u32 hairs = 0, strips = 0; ComPtr<ID3D11Buffer> stripCorners; std::vector<std::pair<u32, u32>> fur;        // corners to draw as they are: how many, and the first
    ComPtr<ID3D11GeometryShader> keeper;
    ComPtr<ID3D11Buffer> corners; ComPtr<ID3D11ShaderResourceView> cornersView, grownView, posedView, underView; ComPtr<ID3D11UnorderedAccessView> posed;
};
static std::list<Cut> g_cuts;
static Cut *g_worn; static bool g_drawn, g_dark, g_again;           // this frame. g_again: the last piece was drawn with its hairs
static u32 g_main, g_largest;           // corners of the largest grown piece of hair in the last frame, and so far in this one. A few haircuts have a second, small piece
static bool g_placed;                           // the lights that cast shadows on the hair are known
// A new haircut waits for a frame in which the rest of the character is kept, so that its hairs grow clear of her skin and of what she wears.
static constexpr u32 ROOM = 1000000, MOST = 12000000;           // corners there is room for, which is enough for most outfits, and at most when an outfit has more
static Cut *g_waiting; static u32 g_now = 1, g_keptIn; static ComPtr<ID3D11Buffer> g_solid; static bool g_some, g_own;       // g_own: the next piece is the haircut itself
static u32 g_rest, g_need, g_room; static bool g_lacks, g_poor;         // corners of the rest in this frame, the most in a frame since the haircut waits, and those there is room for. Whether some had none, and whether there is no memory for more

static ID3D11Device *g_device; static ID3D11DeviceContext *g_context;
static ComPtr<ID3D11DeviceContext> g_apart;     // keeps the game's own settings apart
static ComPtr<ID3D11ComputeShader> g_pose, g_bounds;
static ComPtr<ID3D11VertexShader> g_mark, g_thread, g_under, g_whole; static ComPtr<ID3D11GeometryShader> g_body; static ComPtr<ID3D11PixelShader> g_shade, g_colour, g_below, g_hide, g_plain, g_before, g_blend, g_full;
static ComPtr<ID3D11Buffer> g_indices, g_frame; static ComPtr<ID3D11SamplerState> g_smooth; static ComPtr<ID3D11RasterizerState> g_bothSides;
static ComPtr<ID3D11DepthStencilState> g_less, g_greater, g_equal, g_always, g_marked; static ComPtr<ID3D11BlendState> g_over, g_veil;
static ComPtr<ID3D11DepthStencilView> g_shadeTarget[SHADOWS], g_shadeAll; static ComPtr<ID3D11ShaderResourceView> g_shadeView, g_middleView; static ComPtr<ID3D11UnorderedAccessView> g_middle;

static constexpr u32 FRAME = offsetof(rays::Frame, first);
struct Sent { u8 frame[FRAME]; float width, pixel; u32 hairs, seen; float lamp, gloss, dry, unused, there[12], eye[4]; };         // as in hair.hlsl

static ComPtr<ID3D11Buffer> buffer(size_t size, u32 bind, const void *data = nullptr, u32 stride = 0) {
    D3D11_BUFFER_DESC d{static_cast<u32>(size), D3D11_USAGE_DEFAULT, bind, 0, stride ? D3D11_RESOURCE_MISC_BUFFER_STRUCTURED : 0u, stride};
    D3D11_SUBRESOURCE_DATA from{data}; ComPtr<ID3D11Buffer> b; g_device->CreateBuffer(&d, data ? &from : nullptr, &b);
    return b;
}
static ComPtr<ID3D11ShaderResourceView> view(ID3D11Resource *of, u32 fours = 0) {       // fours: how many sets of four numbers
    D3D11_SHADER_RESOURCE_VIEW_DESC d{DXGI_FORMAT_R32G32B32A32_FLOAT, D3D11_SRV_DIMENSION_BUFFER}; d.Buffer.NumElements = fours;
    ComPtr<ID3D11ShaderResourceView> v; g_device->CreateShaderResourceView(of, fours ? &d : nullptr, &v);
    return v;
}
static ComPtr<ID3D11Texture2D> picture(u32 width, u32 height, DXGI_FORMAT format, u32 bind, u32 samples = 1, u32 count = 1, D3D11_USAGE usage = D3D11_USAGE_DEFAULT) {
    D3D11_TEXTURE2D_DESC d{width, height, 1, count, format, {samples, 0}, usage, bind, usage == D3D11_USAGE_STAGING ? D3D11_CPU_ACCESS_READ : 0u};
    ComPtr<ID3D11Texture2D> t; g_device->CreateTexture2D(&d, nullptr, &t);
    return t;
}
static void finish() {
    ComPtr<ID3D11CommandList> commands; g_apart->FinishCommandList(FALSE, &commands);
    g_context->ExecuteCommandList(commands.Get(), TRUE);
}

static void start() {
    g_device->CreateDeferredContext(0, &g_apart);
    g_device->CreateComputeShader(hair_pose, sizeof hair_pose, nullptr, &g_pose); g_device->CreateComputeShader(hair_bounds, sizeof hair_bounds, nullptr, &g_bounds);
    g_device->CreateVertexShader(hair_mark, sizeof hair_mark, nullptr, &g_mark); g_device->CreateVertexShader(hair_thread, sizeof hair_thread, nullptr, &g_thread); g_device->CreateVertexShader(hair_whole, sizeof hair_whole, nullptr, &g_whole);
    g_device->CreateVertexShader(hair_under, sizeof hair_under, nullptr, &g_under); g_device->CreateGeometryShader(hair_body, sizeof hair_body, nullptr, &g_body); g_device->CreatePixelShader(hair_below, sizeof hair_below, nullptr, &g_below); g_device->CreatePixelShader(hair_dark, sizeof hair_dark, nullptr, &g_hide);
    g_device->CreatePixelShader(hair_shade, sizeof hair_shade, nullptr, &g_shade); g_device->CreatePixelShader(hair_colour, sizeof hair_colour, nullptr, &g_colour);
    g_device->CreatePixelShader(hair_plain, sizeof hair_plain, nullptr, &g_plain); g_device->CreatePixelShader(hair_before, sizeof hair_before, nullptr, &g_before);
    g_device->CreatePixelShader(hair_blend, sizeof hair_blend, nullptr, &g_blend); g_device->CreatePixelShader(hair_full, sizeof hair_full, nullptr, &g_full);

    std::vector<u32> corners; corners.reserve(HAIRS * (POINTS - 1) * 6);
    for (u32 h = 0; h < HAIRS; h++) for (u32 k = 0; k + 1 < POINTS; k++) for (u32 c : {0, 1, 2, 2, 1, 3}) corners.push_back(2 * (h * POINTS + k) + c);
    g_indices = buffer(corners.size() * 4, D3D11_BIND_INDEX_BUFFER, corners.data());
    g_frame = buffer(sizeof(Sent), D3D11_BIND_CONSTANT_BUFFER);
    auto middle = buffer(16 * (1 + SHADOWS), D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_UNORDERED_ACCESS);
    g_middleView = view(middle.Get(), 1 + SHADOWS);
    D3D11_UNORDERED_ACCESS_VIEW_DESC w{DXGI_FORMAT_R32G32B32A32_FLOAT, D3D11_UAV_DIMENSION_BUFFER}; w.Buffer.NumElements = 1 + SHADOWS; g_device->CreateUnorderedAccessView(middle.Get(), &w, &g_middle);

    D3D11_SAMPLER_DESC s{D3D11_FILTER_MIN_MAG_MIP_LINEAR, D3D11_TEXTURE_ADDRESS_CLAMP, D3D11_TEXTURE_ADDRESS_CLAMP, D3D11_TEXTURE_ADDRESS_CLAMP}; s.MaxLOD = 99; g_device->CreateSamplerState(&s, &g_smooth);
    D3D11_RASTERIZER_DESC r{D3D11_FILL_SOLID, D3D11_CULL_NONE}; r.DepthClipEnable = r.MultisampleEnable = TRUE; g_device->CreateRasterizerState(&r, &g_bothSides);
    auto order = [](D3D11_COMPARISON_FUNC than, bool write) {
        D3D11_DEPTH_STENCIL_DESC d{TRUE, write ? D3D11_DEPTH_WRITE_MASK_ALL : D3D11_DEPTH_WRITE_MASK_ZERO, than};
        ComPtr<ID3D11DepthStencilState> state; g_device->CreateDepthStencilState(&d, &state); return state;
    };
    g_less = order(D3D11_COMPARISON_LESS, true); g_greater = order(D3D11_COMPARISON_GREATER, true);         // in the game's picture, near is greater
    g_equal = order(D3D11_COMPARISON_EQUAL, false); g_always = order(D3D11_COMPARISON_ALWAYS, true);
    D3D11_BLEND_DESC b{}; b.RenderTarget[0] = {TRUE, D3D11_BLEND_ONE, D3D11_BLEND_INV_SRC_ALPHA, D3D11_BLEND_OP_ADD, D3D11_BLEND_ZERO, D3D11_BLEND_ONE, D3D11_BLEND_OP_ADD, 7}; g_device->CreateBlendState(&b, &g_over);
    b.RenderTarget[0].DestBlendAlpha = D3D11_BLEND_INV_SRC_ALPHA; b.RenderTarget[0].RenderTargetWriteMask = 15; g_device->CreateBlendState(&b, &g_veil);
    D3D11_DEPTH_STENCIL_DESC m{TRUE, D3D11_DEPTH_WRITE_MASK_ALL, D3D11_COMPARISON_GREATER, TRUE, 0, 8}; m.FrontFace = m.BackFace = {D3D11_STENCIL_OP_KEEP, D3D11_STENCIL_OP_KEEP, D3D11_STENCIL_OP_REPLACE, D3D11_COMPARISON_ALWAYS};
    g_device->CreateDepthStencilState(&m, &g_marked);           // as the game marks the character

    auto shade = picture(SHADE, SHADE, DXGI_FORMAT_R32_TYPELESS, D3D11_BIND_DEPTH_STENCIL | D3D11_BIND_SHADER_RESOURCE, 1, SHADOWS);
    D3D11_DEPTH_STENCIL_VIEW_DESC z{DXGI_FORMAT_D32_FLOAT, D3D11_DSV_DIMENSION_TEXTURE2DARRAY}; z.Texture2DArray = {0, 0, SHADOWS}; g_device->CreateDepthStencilView(shade.Get(), &z, &g_shadeAll);
    for (u32 i = 0; i < SHADOWS; i++) { z.Texture2DArray = {0, i, 1}; g_device->CreateDepthStencilView(shade.Get(), &z, &g_shadeTarget[i]); }
    D3D11_SHADER_RESOURCE_VIEW_DESC v{DXGI_FORMAT_R32_FLOAT, D3D11_SRV_DIMENSION_TEXTURE2DARRAY}; v.Texture2DArray = {0, 1, 0, SHADOWS}; g_device->CreateShaderResourceView(shade.Get(), &v, &g_shadeView);
}

// ---- a new haircut --------------------------------------------------------------------------

static Picture unpack(ID3D11ShaderResourceView *packed) {
    ComPtr<ID3D11Resource> r; packed->GetResource(&r); D3D11_TEXTURE2D_DESC d; static_cast<ID3D11Texture2D *>(r.Get())->GetDesc(&d);
    auto flat = picture(d.Width, d.Height, DXGI_FORMAT_R8G8B8A8_UNORM, D3D11_BIND_RENDER_TARGET), copy = picture(d.Width, d.Height, DXGI_FORMAT_R8G8B8A8_UNORM, 0, 1, 1, D3D11_USAGE_STAGING);
    ComPtr<ID3D11RenderTargetView> target; g_device->CreateRenderTargetView(flat.Get(), nullptr, &target);
    D3D11_VIEWPORT port{0, 0, static_cast<float>(d.Width), static_cast<float>(d.Height), 0, 1};
    g_apart->OMSetRenderTargets(1, target.GetAddressOf(), nullptr); g_apart->RSSetViewports(1, &port); g_apart->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    g_apart->VSSetShader(g_whole.Get(), nullptr, 0); g_apart->PSSetShader(g_plain.Get(), nullptr, 0); g_apart->PSSetShaderResources(0, 1, &packed);
    g_apart->Draw(3, 0); g_apart->CopyResource(copy.Get(), flat.Get());
    finish();
    Picture out{d.Width, d.Height, std::vector<u8>(d.Width * d.Height * 4)};
    if (D3D11_MAPPED_SUBRESOURCE m; SUCCEEDED(g_context->Map(copy.Get(), 0, D3D11_MAP_READ, 0, &m))) {
        for (u32 y = 0; y < d.Height; y++) memcpy(&out.pixels[y * d.Width * 4], static_cast<u8 *>(m.pData) + y * m.RowPitch, d.Width * 4);
        g_context->Unmap(copy.Get(), 0);
    }
    return out;
}

static ComPtr<ID3D11GeometryShader> keeper(const void *code, size_t length, std::initializer_list<D3D11_SO_DECLARATION_ENTRY> kept, UINT stride) {
    ComPtr<ID3D11GeometryShader> shader;
    if (!length || FAILED(g_device->CreateGeometryShaderWithStreamOutput(code, length, kept.begin(), static_cast<UINT>(kept.size()), &stride, 1, D3D11_SO_NO_RASTERIZED_STREAM, nullptr, &shader))) rays::say("hair: can't keep the haircut");
    return shader;
}

static void keep(ID3D11GeometryShader *keeper, ID3D11Buffer *in, const std::function<void()> &draw, UINT offset = 0) {
    g_context->GSSetShader(keeper, nullptr, 0); g_context->SOSetTargets(1, &in, &offset);
    draw();
    g_context->SOSetTargets(0, nullptr, nullptr); g_context->GSSetShader(nullptr, nullptr, 0);
}

template <class T> static std::vector<T> read(ID3D11Buffer *from) {
    D3D11_BUFFER_DESC d; from->GetDesc(&d); std::vector<T> out(d.ByteWidth / sizeof(T));
    d = {d.ByteWidth, D3D11_USAGE_STAGING, 0, D3D11_CPU_ACCESS_READ}; ComPtr<ID3D11Buffer> copy;
    if (FAILED(g_device->CreateBuffer(&d, nullptr, &copy))) { rays::say("hair: no memory to read what was kept"); return out; }
    g_context->CopyResource(copy.Get(), from);
    if (D3D11_MAPPED_SUBRESOURCE m; SUCCEEDED(g_context->Map(copy.Get(), 0, D3D11_MAP_READ, 0, &m))) { memcpy(out.data(), m.pData, d.ByteWidth); g_context->Unmap(copy.Get(), 0); }
    return out;
}

static Cut &meet(ID3D11Buffer *indices, u32 start, u32 count, ID3D11VertexShader *vertex, const Seen &seen, const std::function<void()> &draw) {
    if (g_cuts.size() > 8) { if (&g_cuts.front() == g_waiting) g_waiting = nullptr; if (&g_cuts.front() == g_worn) g_worn = nullptr; g_cuts.pop_front(); }
    Cut &cut = g_cuts.emplace_back(); cut.indices = indices; cut.start = start; cut.count = count; cut.fluff = seen.fluff;

    struct Mark { float colour[4]; }; auto marks = buffer(count * sizeof(Mark), D3D11_BIND_STREAM_OUTPUT);
    static auto marker = keeper(hair_mark, sizeof hair_mark, {{0, "MARK", 0, 0, 4, 0}}, sizeof(Mark));
    g_context->VSSetShader(g_mark.Get(), nullptr, 0); keep(marker.Get(), marks.Get(), draw); g_context->VSSetShader(vertex, nullptr, 0);
    std::vector<bool> fur; std::vector<u32> strips; u32 furry = 0; auto marked = read<Mark>(marks.Get());
    for (u32 t = 0; t < count; t += 3) {
        fur.push_back(marked[t].colour[3] < .5f);
        if (!fur.back()) { strips.insert(strips.end(), {t, t + 1, t + 2}); continue; }
        if (cut.fur.empty() || cut.fur.back().first + cut.fur.back().second != start + t) cut.fur.push_back({0, start + t});
        cut.fur.back().first += 3; furry += 3;
    }
    if (furry == count) return cut;
    cut.strips = static_cast<u32>(strips.size()); cut.stripCorners = buffer(cut.strips * 4, D3D11_BIND_INDEX_BUFFER, strips.data());

    UINT length = 0; vertex->GetPrivateData(rays::CODE, &length, nullptr); std::vector<u8> code(length); vertex->GetPrivateData(rays::CODE, &length, code.data());
    cut.keeper = keeper(code.data(), length, {{0, "TEXCOORD", 4, 0, 3, 0}, {0, "TEXCOORD", 1, 0, 3, 0}, {0, "TEXCOORD", 0, 0, 2, 0}}, sizeof(Corner));
    if (!cut.keeper) return cut;
    cut.corners = buffer(count * sizeof(Corner), D3D11_BIND_STREAM_OUTPUT | D3D11_BIND_SHADER_RESOURCE); cut.cornersView = view(cut.corners.Get(), count * sizeof(Corner) / 16);
    cut.begin = [&cut, fur, normal = unpack(seen.normal), mask = unpack(seen.mask), fluff = seen.fluff](std::vector<float> kept) {
        cut.growing = std::async(std::launch::async, [corners = read<Corner>(cut.corners.Get()), fur, normal, mask, kept = std::move(kept), fluff] { return grow(corners, fur, normal, mask, kept, fluff); });
    };
    return cut;
}

static bool keeping() {                         // whether the character is kept in this frame, for the haircut that waits
    if (!g_waiting || g_now <= g_waiting->met) return false;
    if (!g_keptIn) {
        auto room = [](u32 corners) { std::vector<float> none(corners * size_t(3), 1e30f); g_room = corners; g_solid = buffer(none.size() * 4, D3D11_BIND_STREAM_OUTPUT, none.data()); return g_solid != nullptr; };
        g_keptIn = g_now; g_some = false;
        if (!room(g_poor ? ROOM : std::clamp(g_need, ROOM, MOST))) { g_poor = true; room(ROOM); }
    }
    return g_keptIn == g_now;
}

static void wait(Cut &cut, bool solid, const std::function<void()> &whole) {
    if (!g_waiting) { g_waiting = &cut; cut.met = g_now; g_keptIn = g_need = 0; g_poor = false; }
    if (g_waiting != &cut) return;
    if (g_keptIn && g_now > g_keptIn) {
        if (cut.kept == g_keptIn && (!g_lacks || g_poor || g_room == MOST)) {
            if (g_lacks) { char text[200]; wsprintfA(text, "hair: not all of the character fits, so hairs may pass through some of it: %u corners, room for %u", g_need, g_room); rays::say(text); }
            auto kept = g_solid ? read<float>(g_solid.Get()) : std::vector<float>(); size_t some = 0;
            if (!g_solid) rays::say("hair: no memory to keep the character, so hairs may pass through it");
            while (some + 9 <= kept.size() && kept[some] < 1e29f) some += 9;
            kept.resize(some); cut.begin(std::move(kept)); cut.begin = nullptr; g_waiting = nullptr; g_solid.Reset();
            return;
        }
        g_keptIn = 0; cut.met = g_now;          // the haircut wasn't drawn in that frame, or there was too little room. The next frame is kept, from its first piece on
    }
    if (solid && cut.kept != g_now && keeping()) { keep(cut.keeper.Get(), cut.corners.Get(), whole); cut.kept = g_now; }
}

static bool grown(Cut &cut) {
    if (cut.growing.valid() && cut.growing.wait_for(std::chrono::seconds(0)) == std::future_status::ready) {
        auto [points, under] = cut.growing.get(); cut.hairs = static_cast<u32>(points.size() / POINTS);
        if (!cut.hairs) return false;
        cut.grownView = view(buffer(points.size() * sizeof(Point), D3D11_BIND_SHADER_RESOURCE, points.data(), sizeof(Point)).Get());
        auto posed = buffer(points.size() * 20, D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_UNORDERED_ACCESS, nullptr, 20);
        cut.posedView = view(posed.Get()); g_device->CreateUnorderedAccessView(posed.Get(), nullptr, &cut.posed);
        cut.underView = view(buffer(under.size() * 4, D3D11_BIND_SHADER_RESOURCE, under.data()).Get(), static_cast<u32>(under.size() / 4));
    }
    return cut.hairs;
}

// A haircut that the game no longer draws, as after a change of clothes, stays unfinished for ever. No picture may wait for it.
bool growing() { return g_waiting || std::ranges::any_of(g_cuts, [](Cut &c) { return c.growing.valid() && g_now <= c.seen + 60; }); }

// ---- each frame -------------------------------------------------------------------------------

static void send(Sent &numbers, u32 seen) { numbers.seen = seen; g_apart->UpdateSubresource(g_frame.Get(), 0, nullptr, &numbers, 0, 0); }

static void bounds(Cut &cut) {
    ID3D11UnorderedAccessView *to[] = {nullptr, g_middle.Get()};
    g_apart->CSSetShader(g_bounds.Get(), nullptr, 0); g_apart->CSSetUnorderedAccessViews(0, 2, to, nullptr); g_apart->CSSetShaderResources(2, 1, cut.posedView.GetAddressOf()); g_apart->CSSetConstantBuffers(1, 1, g_frame.GetAddressOf());
    g_apart->Dispatch(1, 1, 1);
    to[1] = nullptr; g_apart->CSSetUnorderedAccessViews(0, 2, to, nullptr);        // or the next draws can't read it
}

static void pose(Cut &cut) {
    Sent numbers{}; numbers.hairs = cut.hairs; send(numbers, 0);
    ID3D11ShaderResourceView *from[] = {cut.grownView.Get(), cut.cornersView.Get()}; ID3D11UnorderedAccessView *to[] = {cut.posed.Get()};
    g_apart->CSSetShader(g_pose.Get(), nullptr, 0); g_apart->CSSetShaderResources(0, 2, from); g_apart->CSSetUnorderedAccessViews(0, 1, to, nullptr); g_apart->CSSetConstantBuffers(1, 1, g_frame.GetAddressOf());
    g_apart->Dispatch((cut.hairs + 63) / 64, 1, 1);
    finish();
}

// What the rest of the character hides from the lights. It's drawn before the hair, so it uses the last frame's lights and place.
void shadow(u32 count, const std::function<void()> &draw) {
    if (std::exchange(g_own, false)) return;
    g_rest += count;
    if (keeping()) {
        static auto keeper_ = keeper(hair_solid, sizeof hair_solid, {{0, "PLACE", 0, 0, 3, 0}}, 12);
        keep(keeper_.Get(), g_solid.Get(), draw, std::exchange(g_some, true) ? ~0u : 0u);        // after the pieces before it
    }
    if (g_placed) {
        ID3D11RenderTargetView *targets[8]; ID3D11DepthStencilView *depth; g_context->OMGetRenderTargets(8, targets, &depth);
        ComPtr<ID3D11DepthStencilState> order; UINT ref, ports = 16; D3D11_VIEWPORT port[16], own{0, 0, SHADE, SHADE, 0, 1}; g_context->OMGetDepthStencilState(&order, &ref); g_context->RSGetViewports(&ports, port);
        ComPtr<ID3D11RasterizerState> sides; g_context->RSGetState(&sides); ComPtr<ID3D11PixelShader> pixel; g_context->PSGetShader(&pixel, nullptr, nullptr);
        ComPtr<ID3D11ShaderResourceView> middle; g_context->GSGetShaderResources(2, 1, &middle);
        if (!std::exchange(g_dark, true)) g_context->ClearDepthStencilView(g_shadeAll.Get(), D3D11_CLEAR_DEPTH, 1, 0);
        g_context->OMSetRenderTargets(0, nullptr, g_shadeAll.Get()); g_context->OMSetDepthStencilState(g_less.Get(), 0); g_context->RSSetViewports(1, &own); g_context->RSSetState(g_bothSides.Get());
        g_context->GSSetShader(g_body.Get(), nullptr, 0); g_context->GSSetShaderResources(2, 1, g_middleView.GetAddressOf()); g_context->PSSetShader(nullptr, nullptr, 0);
        draw();
        g_context->GSSetShader(nullptr, nullptr, 0); g_context->GSSetShaderResources(2, 1, middle.GetAddressOf()); g_context->PSSetShader(pixel.Get(), nullptr, 0);
        g_context->RSSetState(sides.Get()); g_context->RSSetViewports(ports, port); g_context->OMSetDepthStencilState(order.Get(), ref); g_context->OMSetRenderTargets(8, targets, depth);
        for (auto *t : targets) if (t) t->Release();
        if (depth) depth->Release();
    }
}

static void show(Cut &cut, const Seen &seen, ID3D11RenderTargetView *target, ID3D11DepthStencilView *depth, const Mirrored *mirrored = nullptr) {
    ComPtr<ID3D11Resource> r; depth->GetResource(&r); D3D11_TEXTURE2D_DESC size; static_cast<ID3D11Texture2D *>(r.Get())->GetDesc(&size);
    static u32 width, height; static ComPtr<ID3D11RenderTargetView> drawn; static ComPtr<ID3D11DepthStencilView> near_; static ComPtr<ID3D11ShaderResourceView> drawnView, nearView;
    if (width != size.Width || height != size.Height) {
        width = size.Width; height = size.Height;
        auto c = picture(width, height, DXGI_FORMAT_R16G16B16A16_FLOAT, D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE, SAMPLES), z = picture(width, height, DXGI_FORMAT_R32_TYPELESS, D3D11_BIND_DEPTH_STENCIL | D3D11_BIND_SHADER_RESOURCE, SAMPLES);
        g_device->CreateRenderTargetView(c.Get(), nullptr, drawn.ReleaseAndGetAddressOf()); drawnView = view(c.Get());
        D3D11_DEPTH_STENCIL_VIEW_DESC d{DXGI_FORMAT_D32_FLOAT, D3D11_DSV_DIMENSION_TEXTURE2DMS}; g_device->CreateDepthStencilView(z.Get(), &d, near_.ReleaseAndGetAddressOf());
        D3D11_SHADER_RESOURCE_VIEW_DESC v{DXGI_FORMAT_R32_FLOAT, D3D11_SRV_DIMENSION_TEXTURE2DMS}; g_device->CreateShaderResourceView(z.Get(), &v, nearView.ReleaseAndGetAddressOf());
    }
    D3D11_SHADER_RESOURCE_VIEW_DESC v{DXGI_FORMAT_R24_UNORM_X8_TYPELESS, D3D11_SRV_DIMENSION_TEXTURE2D}; v.Texture2D.MipLevels = 1;
    ComPtr<ID3D11ShaderResourceView> behind; g_device->CreateShaderResourceView(r.Get(), &v, &behind);

    Sent numbers{}; rays::Frame frame = rays::seen(); memcpy(frame.ambient, seen.ambient, 48); for (float &channel : frame.ambientColour) channel = seen.ambient[15];
    memcpy(numbers.frame, &frame, FRAME);
    numbers.width = WIDTH; numbers.pixel = 2 / seen.zoom / height; numbers.hairs = cut.hairs; numbers.lamp = seen.lamp; numbers.gloss = seen.gloss; numbers.dry = seen.dry;
    static constexpr float SAME[12]{1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0}; memcpy(numbers.there, mirrored ? mirrored->there : SAME, sizeof SAME); if (mirrored) memcpy(numbers.eye, mirrored->eye, sizeof mirrored->eye);
    auto *c = g_apart.Get();
    if (!std::exchange(g_placed, true)) { send(numbers, 0); bounds(cut); }
    auto threads = [&](u32 hairs) {
        ID3D11Buffer *b[] = {seen.camera, g_frame.Get(), seen.customize}; ID3D11ShaderResourceView *from[] = {cut.posedView.Get(), nullptr, g_middleView.Get()};
        c->VSSetConstantBuffers(0, 3, b); c->PSSetConstantBuffers(0, 3, b); c->VSSetShaderResources(0, 3, from); c->VSSetShader(g_thread.Get(), nullptr, 0);
        c->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST); c->IASetIndexBuffer(g_indices.Get(), DXGI_FORMAT_R32_UINT, 0); c->RSSetState(g_bothSides.Get());
        c->DrawIndexed(hairs * (POINTS - 1) * 6, 0, 0);
    };
    auto strips = [&](ID3D11PixelShader *pixel, ID3D11ShaderResourceView *shade) {
        ID3D11Buffer *b[] = {seen.camera, g_frame.Get(), seen.customize}; ID3D11ShaderResourceView *from[] = {shade ? behind.Get() : nullptr, shade, g_middleView.Get(), cut.cornersView.Get(), seen.normal, cut.underView.Get()};
        c->VSSetConstantBuffers(0, 3, b); c->PSSetConstantBuffers(0, 3, b); c->VSSetShaderResources(0, 6, from); c->PSSetShaderResources(0, 6, from); c->PSSetSamplers(0, 1, g_smooth.GetAddressOf());
        c->VSSetShader(g_under.Get(), nullptr, 0); c->PSSetShader(pixel, nullptr, 0); c->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST); c->RSSetState(g_bothSides.Get());
        c->IASetIndexBuffer(cut.stripCorners.Get(), DXGI_FORMAT_R32_UINT, 0); c->DrawIndexed(cut.strips, 0, 0); c->PSSetShader(nullptr, nullptr, 0);
    };

    D3D11_VIEWPORT port{0, 0, SHADE, SHADE, 0, 1}; c->RSSetViewports(1, &port); c->OMSetDepthStencilState(g_less.Get(), 0);
    for (u32 s = 0; !mirrored && s < std::min(SHADOWS, frame.lights); s++) {
        if (!g_dark) c->ClearDepthStencilView(g_shadeTarget[s].Get(), D3D11_CLEAR_DEPTH, 1, 0);
        send(numbers, s); c->OMSetRenderTargets(0, nullptr, g_shadeTarget[s].Get()); strips(g_hide.Get(), nullptr); threads(cut.hairs);
    }

    // what the game has drawn can hide hairs
    port = {0, 0, static_cast<float>(width), static_cast<float>(height), 0, 1}; c->RSSetViewports(1, &port);
    float none[4]{}; c->ClearRenderTargetView(drawn.Get(), none); c->OMSetRenderTargets(0, nullptr, near_.Get()); c->OMSetDepthStencilState(g_always.Get(), 0);
    c->VSSetShader(g_whole.Get(), nullptr, 0); c->PSSetShader(g_before.Get(), nullptr, 0); c->PSSetShaderResources(0, 1, behind.GetAddressOf()); c->Draw(3, 0);

    send(numbers, SHADOWS); c->OMSetRenderTargets(1, drawn.GetAddressOf(), near_.Get()); c->OMSetDepthStencilState(g_greater.Get(), 0); strips(g_below.Get(), g_shadeView.Get());
    c->OMSetRenderTargets(0, nullptr, near_.Get()); c->PSSetShader(g_shade.Get(), nullptr, 0); c->OMSetDepthStencilState(g_greater.Get(), 0); threads(cut.hairs);       // the nearest hairs first, so that only they are lit
    ID3D11ShaderResourceView *lighting[] = {nullptr, g_shadeView.Get(), g_middleView.Get()};
    c->OMSetRenderTargets(1, drawn.GetAddressOf(), near_.Get()); c->OMSetDepthStencilState(g_equal.Get(), 0);
    c->PSSetShader(g_colour.Get(), nullptr, 0); c->PSSetShaderResources(0, 3, lighting); c->PSSetSamplers(0, 1, g_smooth.GetAddressOf()); threads(cut.hairs);

    ID3D11ShaderResourceView *found[] = {drawnView.Get(), nearView.Get()};
    c->OMSetRenderTargets(1, &target, mirrored ? mirrored->nearest : depth); c->OMSetDepthStencilState(g_greater.Get(), 0); c->OMSetBlendState((mirrored ? g_veil : g_over).Get(), nullptr, ~0u);
    c->VSSetShader(g_whole.Get(), nullptr, 0); c->PSSetShader(g_blend.Get(), nullptr, 0); c->PSSetShaderResources(0, 2, found); c->Draw(3, 0);
    if (mirrored) { c->OMSetRenderTargets(1, &mirrored->solid, depth); c->OMSetDepthStencilState(g_marked.Get(), 8); c->OMSetBlendState(nullptr, nullptr, ~0u); c->PSSetShader(g_full.Get(), nullptr, 0); c->Draw(3, 0); }

    if (mirrored || !seen.twice) bounds(cut);   // for the next frame
    finish();
}

bool draw(ID3D11Device *device, ID3D11DeviceContext *context, ID3D11VertexShader *vertex, u32 count, u32 first, const Seen &seen, const std::function<void(u32, u32)> &part) {
    ComPtr<ID3D11RenderTargetView> targets[2]; ComPtr<ID3D11DepthStencilView> depth; context->OMGetRenderTargets(2, targets[0].GetAddressOf(), &depth);
    if (!targets[0]) return false;              // the game's shadows
    if (!g_device) { g_device = device; g_context = context; start(); }

    ComPtr<ID3D11Buffer> indices; DXGI_FORMAT format; UINT offset; context->IAGetIndexBuffer(&indices, &format, &offset);
    auto whole = [&] { part(count, first); };
    auto same = [&](Cut &c) { return c.indices == indices && c.start == first && c.count == count; };
    auto known = std::ranges::find_if(g_cuts, [&](Cut &c) { return same(c) && c.fluff == seen.fluff; });
    if (known == g_cuts.end() && !targets[1]) return false;
    Cut *asked = known == g_cuts.end() ? &meet(indices.Get(), first, count, vertex, seen, whole) : &*known;
    asked->seen = g_now; g_own = targets[1];
    if (asked->begin) wait(*asked, targets[1], whole);
    if (!grown(*asked)) {                       // until then, the same haircut as it was grown for another look
        auto other = std::ranges::find_if(g_cuts, [&](Cut &c) { return same(c) && c.hairs; });
        if (other == g_cuts.end()) return false;
        asked = &*other;
    }
    Cut &cut = *asked; g_own = false;

    if (targets[1]) g_largest = std::max(g_largest, count);
    if (targets[1] && !g_worn && count >= g_main) { g_worn = &cut; keep(cut.keeper.Get(), cut.corners.Get(), whole); pose(cut); }
    if (g_worn != &cut) { g_own = targets[1]; return false; }          // a second piece stays as the game draws it, in every pass
    ComPtr<ID3D11BlendState> blend; float factor[4]; UINT mask; D3D11_BLEND_DESC b{}; context->OMGetBlendState(&blend, factor, &mask); if (blend) blend->GetDesc(&b);
    if (g_again = !targets[1] && b.RenderTarget[0].BlendEnable && !g_drawn && seen.ambient) { g_drawn = true; show(cut, seen, targets[0].Get(), depth.Get()); }
    for (auto [some, from] : cut.fur) part(some, from);
    return true;
}

void again(const Seen &seen, const Mirrored &mirrored, const std::function<void(u32, u32)> &part) {
    ComPtr<ID3D11RenderTargetView> target; ComPtr<ID3D11DepthStencilView> depth; g_context->OMGetRenderTargets(1, &target, &depth);
    if (g_again && depth) show(*g_worn, seen, target.Get(), depth.Get(), &mirrored);
    for (auto [some, from] : g_worn->fur) part(some, from);
}

void frame() {
    if (g_keptIn == g_now) g_lacks = g_rest > g_room;
    g_need = std::max(g_need, g_rest); g_rest = 0;
    g_worn = nullptr; g_drawn = g_dark = g_own = false; g_now++;
    g_main = std::exchange(g_largest, 0);
    if (g_waiting && g_now > g_waiting->seen + 60) { g_waiting = nullptr; g_solid.Reset(); }      // it's gone
}

}
