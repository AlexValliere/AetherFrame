// Gives the character's skin what the game leaves out.
// The game draws it with its own shaders. Then skin_detail.hlsl draws over that.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <d3d11.h>
#include <wrl/client.h>
#include <atomic>
#include <cstdint>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <functional>
#include <iterator>
#include <vector>
#include "../build/engine/skin_keep.h"
#include "../build/engine/skin_detail0.h"
#include "../build/engine/skin_detail1.h"

using Microsoft::WRL::ComPtr;
using u8 = uint8_t; using u32 = uint32_t;

struct Look {
    float tile;                                 // metres covered by one tile of the small shapes
    float grain, pores;                         // how deep they are
    float rough, least;                         // how matte the skin is: times the game's own, and at least
    float eyes;                                 // how much smoother and drier it is under the eyes
    float lips, gloss, size, dark;              // how deep their creases are, how matte, how close together, and how dark
    float spread, red;                          // how far light goes through the skin, and how much shadows redden
};
static constexpr Look LOOKS[] = {               // in the order of Skin in Display.cs, after the game's own
    {.040f, .55f, .70f,  .95f, .38f, 0,    .8f, .36f, 1.7f, 0,  .25f, 1},
    {.040f, .45f, .70f, 1.35f, .50f, 0,     1,  .30f, 1.7f, 0,  .5f, 1},
    {.040f, .45f, .40f, 1.35f, .52f, .6f,  .6f, .42f, 1,    1,  .5f, 1},
    {.033f, .38f, .35f, 1.35f, .52f, 1,    .6f, .40f, 1.7f, 1,  .5f, 1},
};
static std::atomic<int> g_skin;                 // which of them, from 1. 0 is the game's own. Another thread may change it at any time: read it once for each draw
static constexpr int CHOICES = std::size(LOOKS);
void chooseSkin(int number) { g_skin = number > 0 && number <= CHOICES ? number : 0; }

static constexpr int DETAIL_KINDS = 4;          // body, face, body that can fade, face that can fade
static constexpr u32 SIGNATURES[][4] = {
    {0x7b4c15e5, 0x43c157a9, 0x07180e51, 0xc4f2480b}, {0xbd6ec981, 0xb02685a2, 0xf229d515, 0x464e1697},
    {0x1e833fd3, 0xcb3f85d7, 0x866514f8, 0x5e555ed2}, {0x5e9c9b40, 0x60c2c4e0, 0x26899729, 0xd79456af},
    // Hrothgar fur counts as body for inspection. Leave its surface detail to the game.
    {0xc9359178, 0x0b5fe152, 0x6f14dc64, 0x5fbe5c8c}
};

// Even kinds are body, odd kinds face. Everything else has no skin slot.
u8 skinKind(const u8 *code) {
    for (u8 kind = 0; kind < std::size(SIGNATURES); kind++)
        if (!memcmp(code + 4, SIGNATURES[kind], 16)) return kind;
    return UINT8_MAX;
}

static ComPtr<ID3D11ShaderResourceView> shapes(ID3D11Device *device) {
    wchar_t game[MAX_PATH]; GetModuleFileNameW(nullptr, game, MAX_PATH);
    std::ifstream file(std::filesystem::path(game).replace_filename("skin.bin"), std::ios::binary);     // from make_skin.py
    std::vector<char> data(std::istreambuf_iterator<char>(file), {}); size_t at = 0;
    D3D11_TEXTURE2D_DESC d{1024, 1024, 11, 4, DXGI_FORMAT_R16G16B16A16_FLOAT, {1, 0}, D3D11_USAGE_IMMUTABLE, D3D11_BIND_SHADER_RESOURCE};
    std::vector<D3D11_SUBRESOURCE_DATA> parts;
    for (u32 layer = 0; layer < d.ArraySize; layer++) for (u32 size = d.Width; size; size /= 2) { parts.push_back({data.data() + at, size * 8}); at += size * size * 8; }
    ComPtr<ID3D11Texture2D> texture; ComPtr<ID3D11ShaderResourceView> view;
    if (at == data.size() && SUCCEEDED(device->CreateTexture2D(&d, parts.data(), &texture))) device->CreateShaderResourceView(texture.Get(), nullptr, &view);
    return view;
}

// Sets the numbers and the small shapes of a look, in places the game doesn't use. Returns whether they are there.
static bool setLook(ID3D11DeviceContext *context, ID3D11Device *device, int now) {
    static ComPtr<ID3D11ShaderResourceView> detail; static ComPtr<ID3D11Buffer> chosen; static int look;
    if (!chosen) {
        D3D11_BUFFER_DESC d{sizeof(Look), D3D11_USAGE_DEFAULT, D3D11_BIND_CONSTANT_BUFFER}; device->CreateBuffer(&d, nullptr, &chosen);
        detail = shapes(device);
    }
    if (!detail) return false;
    if (look != now) { look = now; context->UpdateSubresource(chosen.Get(), 0, nullptr, &LOOKS[look - 1], 0, 0); }
    context->PSSetConstantBuffers(13, 1, chosen.GetAddressOf());
    context->PSSetShaderResources(126, 1, detail.GetAddressOf());
    return true;
}

// Call this right after the game drew skin, with all it set still there. bumps is where its shader has the picture of the bumps and what reads it. draw draws the same triangles again.
void detailSkin(ID3D11DeviceContext *context, u8 kind, UINT bumps, const std::function<void()> &draw) {
    static constexpr int TARGETS = D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT, CHANGED = 3;         // of the game's pictures: which way the surface faces, what it is like, and its colour
    static constexpr UINT FIRST = 122;          // where the shader reads them, and the bumps after them
    int number = g_skin;
    if (!number || kind >= DETAIL_KINDS || bumps >= D3D11_COMMONSHADER_SAMPLER_SLOT_COUNT) return;
    ComPtr<ID3D11RenderTargetView> targets[TARGETS]; ComPtr<ID3D11DepthStencilView> depth; context->OMGetRenderTargets(TARGETS, targets[0].GetAddressOf(), &depth);
    if (!targets[0] || !targets[1] || !targets[2] || !depth) return;
    ComPtr<ID3D11BlendState> blend; float factor[4]; UINT samples; context->OMGetBlendState(&blend, factor, &samples);
    if (D3D11_BLEND_DESC b; blend && (blend->GetDesc(&b), b.RenderTarget[0].BlendEnable || !b.RenderTarget[0].RenderTargetWriteMask)) return;     // it drew only the depth, or something over the skin
    ComPtr<ID3D11Device> device; context->GetDevice(&device);
    if (!setLook(context, device.Get(), number)) return;

    static ComPtr<ID3D11PixelShader> keep, shaders[2]; static ComPtr<ID3D11DepthStencilState> same; static ComPtr<ID3D11BlendState> parts; static ComPtr<ID3D11SamplerState> fine;
    if (!fine) {
        device->CreatePixelShader(g_skinKeep, sizeof g_skinKeep, nullptr, &keep);
        device->CreatePixelShader(g_skinDetail0, sizeof g_skinDetail0, nullptr, &shaders[0]); device->CreatePixelShader(g_skinDetail1, sizeof g_skinDetail1, nullptr, &shaders[1]);
        // Only where the game's draw is what the picture shows. Where it left a hole, or something is in front, the depth is another.
        D3D11_DEPTH_STENCIL_DESC d{TRUE, D3D11_DEPTH_WRITE_MASK_ZERO, D3D11_COMPARISON_EQUAL}; device->CreateDepthStencilState(&d, &same);
        D3D11_BLEND_DESC b{FALSE, TRUE}; for (auto &target : b.RenderTarget) target = {FALSE, D3D11_BLEND_ONE, D3D11_BLEND_ZERO, D3D11_BLEND_OP_ADD, D3D11_BLEND_ONE, D3D11_BLEND_ZERO, D3D11_BLEND_OP_ADD, 0};
        static constexpr u8 TWO = D3D11_COLOR_WRITE_ENABLE_RED | D3D11_COLOR_WRITE_ENABLE_GREEN, THREE = TWO | D3D11_COLOR_WRITE_ENABLE_BLUE;       // the rest stays as the game wrote it
        b.RenderTarget[0].RenderTargetWriteMask = b.RenderTarget[2].RenderTargetWriteMask = THREE; b.RenderTarget[1].RenderTargetWriteMask = TWO;
        device->CreateBlendState(&b, &parts);
        // As sharp as the game samples its own pictures of skin. Blurrier shapes would count as rougher skin, which shines less.
        D3D11_SAMPLER_DESC s{D3D11_FILTER_ANISOTROPIC, D3D11_TEXTURE_ADDRESS_WRAP, D3D11_TEXTURE_ADDRESS_WRAP, D3D11_TEXTURE_ADDRESS_WRAP, -1, 16, D3D11_COMPARISON_NEVER, {}, 0, D3D11_FLOAT32_MAX}; device->CreateSamplerState(&s, &fine);
    }

    static struct { D3D11_TEXTURE2D_DESC like; ComPtr<ID3D11RenderTargetView> write; ComPtr<ID3D11ShaderResourceView> read; } copies[CHANGED];
    ComPtr<ID3D11ShaderResourceView> game[CHANGED]; ID3D11RenderTargetView *write[CHANGED]; ID3D11ShaderResourceView *read[CHANGED];
    for (int i = 0; i < CHANGED; i++) {
        ComPtr<ID3D11Resource> from; targets[i]->GetResource(&from); ComPtr<ID3D11Texture2D> picture; from.As(&picture); if (!picture) return;
        D3D11_TEXTURE2D_DESC d; picture->GetDesc(&d); D3D11_RENDER_TARGET_VIEW_DESC seen; targets[i]->GetDesc(&seen);
        D3D11_SHADER_RESOURCE_VIEW_DESC v{seen.Format, D3D11_SRV_DIMENSION_TEXTURE2D}; v.Texture2D.MipLevels = 1;
        if (FAILED(device->CreateShaderResourceView(picture.Get(), &v, &game[i]))) return;
        auto &own = copies[i];
        if (!own.read || memcmp(&d, &own.like, sizeof d)) {
            own = {d}; d.MipLevels = 1; d.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE; d.MiscFlags = 0; ComPtr<ID3D11Texture2D> copy;
            if (FAILED(device->CreateTexture2D(&d, nullptr, &copy)) || FAILED(device->CreateRenderTargetView(copy.Get(), &seen, &own.write)) || FAILED(device->CreateShaderResourceView(copy.Get(), &v, &own.read))) { own = {}; return; }
        }
        write[i] = own.write.Get(); read[i] = own.read.Get();
    }

    ComPtr<ID3D11PixelShader> shader; context->PSGetShader(&shader, nullptr, nullptr);
    ComPtr<ID3D11DepthStencilState> order; UINT mark; context->OMGetDepthStencilState(&order, &mark);
    ComPtr<ID3D11SamplerState> samplers[2], own; context->PSGetSamplers(14, 2, samplers[0].GetAddressOf()); context->PSGetSamplers(bumps, 1, &own);
    ComPtr<ID3D11ShaderResourceView> bump; context->PSGetShaderResources(bumps, 1, &bump);
    context->OMSetDepthStencilState(same.Get(), 0);
    context->OMSetRenderTargets(CHANGED, write, depth.Get()); context->OMSetBlendState(nullptr, nullptr, ~0u);
    context->PSSetShader(keep.Get(), nullptr, 0); context->PSSetShaderResources(FIRST, CHANGED, game[0].GetAddressOf());
    draw();
    context->OMSetRenderTargets(0, nullptr, nullptr);           // so that what was written can be read, and the other way round
    context->PSSetShaderResources(FIRST, CHANGED, read); context->PSSetShaderResources(FIRST + CHANGED, 1, bump.GetAddressOf());
    ID3D11SamplerState *reading[2] = {own.Get(), fine.Get()}; context->PSSetSamplers(14, 2, reading);
    context->OMSetRenderTargets(TARGETS, targets[0].GetAddressOf(), depth.Get()); context->OMSetBlendState(parts.Get(), nullptr, ~0u);
    context->PSSetShader(shaders[kind % 2].Get(), nullptr, 0);
    draw();
    ID3D11ShaderResourceView *none[CHANGED + 1]{}; context->PSSetShaderResources(FIRST, CHANGED + 1, none);      // the next piece of skin writes to the copies again
    context->PSSetShader(shader.Get(), nullptr, 0); context->PSSetSamplers(14, 2, samplers[0].GetAddressOf());
    context->OMSetDepthStencilState(order.Get(), mark); context->OMSetBlendState(blend.Get(), factor, samples);
}

// The game lights each type of surface by numbers it keeps in one place. This puts a copy there, with other numbers for skin.
void lightSkin(ID3D11DeviceContext *context, UINT slot) {
    static ComPtr<ID3D11Buffer> game, ours; static int look;
    ComPtr<ID3D11Buffer> now; context->PSGetConstantBuffers(slot, 1, &now);
    if (now != ours) game = now;
    int number = g_skin;
    if (number && look != number) {
        look = number;
        ComPtr<ID3D11Device> device; context->GetDevice(&device);
        D3D11_BUFFER_DESC d; game->GetDesc(&d);
        D3D11_BUFFER_DESC read{d.ByteWidth, D3D11_USAGE_STAGING, 0, D3D11_CPU_ACCESS_READ}; ComPtr<ID3D11Buffer> copy; device->CreateBuffer(&read, nullptr, &copy);
        context->CopyResource(copy.Get(), game.Get());
        D3D11_MAPPED_SUBRESOURCE m; context->Map(copy.Get(), 0, D3D11_MAP_READ, 0, &m);
        std::vector<float> numbers(static_cast<float *>(m.pData), static_cast<float *>(m.pData) + d.ByteWidth / 4);
        context->Unmap(copy.Get(), 0);
        float *skin = &numbers[33 * 32]; skin[2] = LOOKS[look - 1].spread; skin[15] = LOOKS[look - 1].red;
        d = {d.ByteWidth, D3D11_USAGE_DEFAULT, D3D11_BIND_CONSTANT_BUFFER}; if (!ours) device->CreateBuffer(&d, nullptr, &ours);
        context->UpdateSubresource(ours.Get(), 0, nullptr, numbers.data(), 0, 0);
    }
    auto &wanted = number ? ours : game;
    if (now != wanted) context->PSSetConstantBuffers(slot, 1, wanted.GetAddressOf());
}
