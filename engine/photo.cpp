// The photo finish.
//
// The game adds up all light in a picture with half floats, whose numbers are the square root of the light. Near the end it maps that picture's
// range to the screen's (its shader has the pictures "sInput" and "sToneMap"), then smooths edges over several frames. This takes the place of the
// first of these two steps: a lens with depth of field, glow around bright things, and a film curve. The character always stays sharp.
#include "card.h"
#include "photo.h"
#include "ground.h"
#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstring>
#include <mutex>
#include "../build/engine/photo.hlsl.h"

namespace photo {

bool active, careful; std::atomic<float> bends;
static constexpr int GLOWS = 7;

struct Look {                                   // what the command sends, in this order
    float stop = 0, band = .55f;                // the lens's f-number (0 for no blur), and how many metres before and behind the character stay sharp
    float exposure = 0, glow = .05f, contrast = 1, saturation = 1.05f, tint[3]{1, 1, 1}, lift[3]{}, corners = .25f, grain = 0, own = 0, rain = 0;
};
static std::mutex g_lock; static Look g_look;
static std::atomic<float> g_focus = 3, g_lens = .7f, g_deep = .3f, g_front = -1, g_highest;

struct Numbers {                                // as in photo.hlsl
    float size[2], small_[2], focus, band, aperture, most, exposure, glow, contrast, saturation, tint[3], corners, lift[3], grain, spread, frame, own, stage, taps, first, rain, time;
};

struct Picture { ComPtr<ID3D11Texture2D> all; ComPtr<ID3D11ShaderResourceView> read; ComPtr<ID3D11UnorderedAccessView> write; u32 width = 0, height = 0; };
static Picture make(ID3D11Device *device, u32 width, u32 height, DXGI_FORMAT format) {
    Picture p{.width = width, .height = height};
    D3D11_TEXTURE2D_DESC d{width, height, 1, 1, format, {1, 0}, D3D11_USAGE_DEFAULT, D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_UNORDERED_ACCESS};
    if (FAILED(device->CreateTexture2D(&d, nullptr, &p.all))) return {};
    device->CreateShaderResourceView(p.all.Get(), nullptr, &p.read); device->CreateUnorderedAccessView(p.all.Get(), nullptr, &p.write);
    return p;
}

static ComPtr<ID3D11Buffer> g_camera, g_common; static ComPtr<ID3D11Texture2D> g_depth;      // of the camera that sees the character. The buffers are copies: the game writes others into its own

static struct { Picture full, blurred, tiles[2], part, partBlurred, partTiles[2], glows[GLOWS], grown[GLOWS]; } g_own;

// A lens as long as one that sees as much on a full-frame camera, whose film is 24 mm high. Far away a point becomes a disc of f² / (N (s - f)).
static Lens through(const Look &look, float points) {
    float length = .012f / tanf(g_lens / 2), sharp = std::max(g_focus.load(), length * 1.5f);
    return {sharp, std::max({look.band, sharp * .06f, g_deep.load()}), look.stop > 0 ? length * length / (look.stop * (sharp - length)) / .024f * points / 2 : 0};
}
Lens lens(float points) { if (!active) return {}; std::lock_guard l(g_lock); return through(g_look, points); }

void focus(float distance, float lens, float deep, float front) { g_focus = distance; g_lens = lens; g_deep = deep; g_front = front; }

// The pictures are large: they go when the finish has been off for a while.
void frame() {
    static int off; off = active ? 0 : std::min(off + 1, 61);
    if (off == 60) { g_own = {}; g_depth.Reset(); g_camera.Reset(); g_common.Reset(); }
}

void looking(ID3D11DeviceContext *context, ID3D11Buffer *camera, ID3D11Buffer *common, ID3D11DepthStencilView *depth) {
    if (!camera || !common || !depth) return;
    ComPtr<ID3D11Resource> all; depth->GetResource(&all); all.As(&g_depth);
    auto keep = [&](ID3D11Buffer *from, ComPtr<ID3D11Buffer> &to) {
        D3D11_BUFFER_DESC d, own{}; from->GetDesc(&d); if (to) to->GetDesc(&own);
        if (own.ByteWidth != d.ByteWidth) {
            ComPtr<ID3D11Device> device; context->GetDevice(&device); to.Reset();
            d.Usage = D3D11_USAGE_DEFAULT; d.CPUAccessFlags = 0; d.BindFlags = D3D11_BIND_CONSTANT_BUFFER; device->CreateBuffer(&d, nullptr, &to);
        }
        if (to) context->CopyResource(to.Get(), from);
    };
    keep(camera, g_camera); keep(common, g_common);
}

bool finish(ID3D11Device *device, ID3D11DeviceContext *context) {
    static ComPtr<ID3D11DeviceContext> apart; static ComPtr<ID3D11ComputeShader> light, widest, lens, fewer, together, smaller, larger; static ComPtr<ID3D11VertexShader> whole; static ComPtr<ID3D11PixelShader> last;
    static ComPtr<ID3D11SamplerState> smooth; static ComPtr<ID3D11Buffer> numbers;
    auto &[full, blurred, tiles, part, partBlurred, partTiles, glows, grown] = g_own; static u32 frame;
    ComPtr<ID3D11RenderTargetView> target; ComPtr<ID3D11ShaderResourceView> in[2]; ComPtr<ID3D11Buffer> scale, tone;
    context->OMGetRenderTargets(1, &target, nullptr); context->PSGetShaderResources(0, 2, in[0].GetAddressOf());
    context->PSGetConstantBuffers(0, 1, &scale); context->PSGetConstantBuffers(1, 1, &tone);
    if (!target || !in[0] || !in[1] || !scale || !tone || !g_camera || !g_common || !g_depth) return false;
    ComPtr<ID3D11Resource> to; target->GetResource(&to); ComPtr<ID3D11Texture2D> picture; to.As(&picture); D3D11_TEXTURE2D_DESC d; picture->GetDesc(&d);
    D3D11_TEXTURE2D_DESC z; g_depth->GetDesc(&z);
    if (z.Width != d.Width || z.Height != d.Height) return false;
    if (!apart) {
        device->CreateDeferredContext(0, &apart);
        auto compute = [&](const BYTE *code, size_t size, ComPtr<ID3D11ComputeShader> &out) { device->CreateComputeShader(code, size, nullptr, &out); };
        compute(photo_light, sizeof photo_light, light); compute(photo_widest, sizeof photo_widest, widest); compute(photo_lens, sizeof photo_lens, lens);
        compute(photo_fewer, sizeof photo_fewer, fewer); compute(photo_together, sizeof photo_together, together);
        compute(photo_smaller, sizeof photo_smaller, smaller); compute(photo_larger, sizeof photo_larger, larger);
        device->CreateVertexShader(photo_whole, sizeof photo_whole, nullptr, &whole); device->CreatePixelShader(photo_finish, sizeof photo_finish, nullptr, &last);
        D3D11_SAMPLER_DESC s{D3D11_FILTER_MIN_MAG_MIP_LINEAR, D3D11_TEXTURE_ADDRESS_CLAMP, D3D11_TEXTURE_ADDRESS_CLAMP, D3D11_TEXTURE_ADDRESS_CLAMP}; s.MaxLOD = 99; device->CreateSamplerState(&s, &smooth);
        D3D11_BUFFER_DESC b{sizeof(Numbers), D3D11_USAGE_DYNAMIC, D3D11_BIND_CONSTANT_BUFFER, D3D11_CPU_ACCESS_WRITE}; device->CreateBuffer(&b, nullptr, &numbers);
    }
    static constexpr DXGI_FORMAT LIGHT = DXGI_FORMAT_R16G16B16A16_FLOAT;
    if (full.width != d.Width || full.height != d.Height) {
        full = make(device, d.Width, d.Height, LIGHT); blurred = make(device, d.Width, d.Height, LIGHT);
        for (auto &t : tiles) t = make(device, (d.Width + 15) / 16, (d.Height + 15) / 16, DXGI_FORMAT_R32_FLOAT);
        part = partBlurred = partTiles[0] = partTiles[1] = {};
        for (int i = 0; i < GLOWS; i++) for (auto *set : {glows, grown}) set[i] = make(device, std::max(1u, d.Width >> (i + 1)), std::max(1u, d.Height >> (i + 1)), LIGHT);
    }
    if (!full.write || !blurred.write || !grown[GLOWS - 1].write) { full = {}; return false; }
    Look look; { std::lock_guard l(g_lock); look = g_look; }

    float points = static_cast<float>(d.Height); auto [sharp, band, disc] = through(look, points);
    Numbers n{{static_cast<float>(d.Width), points}, {}, sharp, band, disc, points * .025f};
    // widest looks two tiles around, so no disc is larger than that. A picture that needs larger ones has them drawn with fewer points.
    static constexpr float REACH = 32; const u32 fewerBy = static_cast<u32>(ceilf(n.most / REACH));
    n.exposure = exp2f(look.exposure); n.glow = look.glow; n.contrast = look.contrast; n.saturation = look.saturation; memcpy(n.tint, look.tint, 12); n.corners = look.corners; memcpy(n.lift, look.lift, 12);
    n.grain = look.grain; n.own = look.own; n.frame = static_cast<float>(++frame % 1024); n.rain = look.rain;
    n.time = ground::now();

    ID3D11Buffer *constants[5] = {numbers.Get(), g_camera.Get(), tone.Get(), scale.Get(), g_common.Get()};
    auto *c = apart.Get();
    auto begin = [&] { c->CSSetConstantBuffers(0, 5, constants); c->CSSetSamplers(0, 1, smooth.GetAddressOf()); };
    auto send = [&](float width, float height, float smallWidth, float smallHeight, float stage) {
        Numbers now = n; now.size[0] = width; now.size[1] = height; now.small_[0] = smallWidth; now.small_[1] = smallHeight; now.stage = stage; now.spread = 1;
        D3D11_MAPPED_SUBRESOURCE m; if (FAILED(c->Map(numbers.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &m))) return;
        memcpy(m.pData, &now, sizeof now); c->Unmap(numbers.Get(), 0);
    };
    auto run = [&](ID3D11ComputeShader *shader, std::initializer_list<ID3D11ShaderResourceView *> from, ID3D11UnorderedAccessView *out, ID3D11UnorderedAccessView *tile, u32 width, u32 height) {
        ID3D11ShaderResourceView *read[5]{}; std::copy(from.begin(), from.end(), read); ID3D11UnorderedAccessView *none[2]{}, *write[2] = {out, tile};
        c->CSSetUnorderedAccessViews(0, 2, none, nullptr); c->CSSetShaderResources(0, 5, read); c->CSSetUnorderedAccessViews(0, 2, write, nullptr);
        c->CSSetShader(shader, nullptr, 0); c->Dispatch((width + 7) / 8, (height + 7) / 8, 1);
    };
    begin();
    ComPtr<ID3D11ShaderResourceView> depth; D3D11_SHADER_RESOURCE_VIEW_DESC v{DXGI_FORMAT_R24_UNORM_X8_TYPELESS, D3D11_SRV_DIMENSION_TEXTURE2D}; v.Texture2D.MipLevels = 1;
    if (FAILED(device->CreateShaderResourceView(g_depth.Get(), &v, &depth))) return false;
    float w = static_cast<float>(d.Width), h = points;
    send(w, h, w, h, 0); run(light.Get(), {in[0].Get(), nullptr, depth.Get(), in[1].Get()}, full.write.Get(), nullptr, d.Width, d.Height);
    Picture *shown = &full;
    if (disc > .5f) {
        auto discs = [&](Picture &from, Picture (&wide)[2], Picture &out, float stage) {
            // In a picture that is kept, every point of the largest disc if there aren't too many.
            n.taps = !careful ? 128.f : u64(from.width) * from.height < 3'000'000 ? 4300.f : 1800.f;
            float fw = static_cast<float>(from.width), fh = static_cast<float>(from.height), tw = static_cast<float>(wide[0].width), th = static_cast<float>(wide[0].height);
            send(fw, fh, tw, th, 0); run(widest.Get(), {from.read.Get()}, nullptr, wide[0].write.Get(), wide[0].width, wide[0].height);
            send(fw, fh, tw, th, 1); run(widest.Get(), {nullptr, nullptr, nullptr, nullptr, wide[0].read.Get()}, nullptr, wide[1].write.Get(), wide[1].width, wide[1].height);
            // The graphics card has only two seconds for what it gets at once, so a large picture goes to it in strips.
            static constexpr double AT_ONCE = 4e9;
            u32 strip = std::max(64u, static_cast<u32>(std::min<double>(from.height, AT_ONCE / n.taps / from.width)) / 8 * 8);
            for (u32 first = 0; first < from.height; first += strip) {
                if (first) {
                    ComPtr<ID3D11CommandList> commands; if (SUCCEEDED(c->FinishCommandList(FALSE, &commands))) context->ExecuteCommandList(commands.Get(), TRUE);
                    context->Flush(); begin();
                }
                n.first = static_cast<float>(first);
                send(fw, fh, fw, fh, stage); run(lens.Get(), {from.read.Get(), nullptr, nullptr, nullptr, wide[1].read.Get()}, out.write.Get(), nullptr, from.width, std::min(strip, from.height - first));
            }
            n.first = 0;
        };
        n.most = std::min(n.most, REACH);
        if (fewerBy > 1) {
            if (!part.write) {
                u32 x = (d.Width + fewerBy - 1) / fewerBy, y = (d.Height + fewerBy - 1) / fewerBy;
                part = make(device, x, y, LIGHT); partBlurred = make(device, x, y, LIGHT);
                for (auto &t : partTiles) t = make(device, (x + 15) / 16, (y + 15) / 16, DXGI_FORMAT_R32_FLOAT);
            }
            if (!partBlurred.write || !partTiles[1].write) {        // what was recorded so far would grow with every frame
                ComPtr<ID3D11CommandList> dropped; c->FinishCommandList(FALSE, &dropped); full = {}; return false;
            }
            float by = static_cast<float>(fewerBy), x = static_cast<float>(part.width), y = static_cast<float>(part.height);
            send(w, h, x, y, by); run(fewer.Get(), {full.read.Get()}, part.write.Get(), nullptr, part.width, part.height);
            discs(part, partTiles, partBlurred, 0); discs(full, tiles, blurred, by);
            send(w, h, x, y, by); run(together.Get(), {blurred.read.Get(), partBlurred.read.Get()}, full.write.Get(), nullptr, d.Width, d.Height);
        } else { discs(full, tiles, blurred, 0); shown = &blurred; }
    }
    auto size = [](const Picture &p, float &width, float &height) { width = static_cast<float>(p.width); height = static_cast<float>(p.height); };
    float fw, fh, sw, sh;
    for (int i = 0; i < GLOWS; i++) {
        Picture &from = i ? glows[i - 1] : *shown; size(from, fw, fh); size(glows[i], sw, sh);
        send(fw, fh, sw, sh, static_cast<float>(i)); run(smaller.Get(), {from.read.Get()}, glows[i].write.Get(), nullptr, glows[i].width, glows[i].height);
    }
    for (int i = GLOWS - 2; i >= 0; i--) {
        Picture &from = i == GLOWS - 2 ? glows[i + 1] : grown[i + 1]; size(from, fw, fh); size(glows[i], sw, sh);
        send(fw, fh, sw, sh, 0); run(larger.Get(), {from.read.Get(), glows[i].read.Get()}, grown[i].write.Get(), nullptr, glows[i].width, glows[i].height);
    }
    ID3D11UnorderedAccessView *none[2]{}; c->CSSetUnorderedAccessViews(0, 2, none, nullptr);
    send(w, h, w, h, 0);
    c->OMSetRenderTargets(1, target.GetAddressOf(), nullptr); D3D11_VIEWPORT port{0, 0, w, h, 0, 1}; c->RSSetViewports(1, &port);
    c->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST); c->VSSetShader(whole.Get(), nullptr, 0); c->PSSetShader(last.Get(), nullptr, 0);
    ID3D11ShaderResourceView *from[3] = {shown->read.Get(), grown[0].read.Get(), depth.Get()}; c->PSSetShaderResources(0, 3, from); c->PSSetConstantBuffers(0, 2, constants); c->PSSetSamplers(0, 1, smooth.GetAddressOf());
    c->Draw(3, 0);
    ComPtr<ID3D11CommandList> commands; if (FAILED(c->FinishCommandList(FALSE, &commands))) return false;
    context->ExecuteCommandList(commands.Get(), TRUE);
    return true;
}

// The game's shader finds how many times as bright each brightness becomes in a picture of one row. This makes a lower one, see held in photo.hlsl. From the side the light still
// leaves much of the character dark, so there it begins, and it is all there when the light comes from behind the camera.
ID3D11ShaderResourceView *held(ID3D11Device *device, ID3D11DeviceContext *context) {
    static ComPtr<ID3D11DeviceContext> apart; static ComPtr<ID3D11ComputeShader> shader; static ComPtr<ID3D11Buffer> numbers; static Picture own;
    float highest = g_highest, share = std::clamp(g_front / .6f, 0.f, 1.f); share *= share * (3 - 2 * share);
    if (!highest || !share) return nullptr;
    ComPtr<ID3D11ShaderResourceView> in; context->PSGetShaderResources(1, 1, &in); if (!in) return nullptr;
    ComPtr<ID3D11Resource> all; in->GetResource(&all); ComPtr<ID3D11Texture2D> picture; if (FAILED(all.As(&picture))) return nullptr;
    D3D11_TEXTURE2D_DESC d; picture->GetDesc(&d);
    if (!apart) {
        device->CreateDeferredContext(0, &apart); device->CreateComputeShader(photo_held, sizeof photo_held, nullptr, &shader);
        D3D11_BUFFER_DESC b{16, D3D11_USAGE_DYNAMIC, D3D11_BIND_CONSTANT_BUFFER, D3D11_CPU_ACCESS_WRITE}; device->CreateBuffer(&b, nullptr, &numbers);
    }
    if (own.width != d.Width || own.height != d.Height) own = make(device, d.Width, d.Height, DXGI_FORMAT_R16G16B16A16_FLOAT);
    if (!apart || !shader || !numbers || !own.read || !own.write) { own = {}; return nullptr; }
    D3D11_MAPPED_SUBRESOURCE m; if (FAILED(apart->Map(numbers.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &m))) return nullptr;
    float sent[4]{highest, share}; memcpy(m.pData, sent, sizeof sent); apart->Unmap(numbers.Get(), 0);
    apart->CSSetShader(shader.Get(), nullptr, 0); apart->CSSetConstantBuffers(5, 1, numbers.GetAddressOf()); apart->CSSetShaderResources(0, 1, in.GetAddressOf());
    apart->CSSetUnorderedAccessViews(0, 1, own.write.GetAddressOf(), nullptr); apart->Dispatch((d.Width + 63) / 64, d.Height, 1);
    ComPtr<ID3D11CommandList> commands; if (FAILED(apart->FinishCommandList(FALSE, &commands))) return nullptr;
    context->ExecuteCommandList(commands.Get(), TRUE);
    return own.read.Get();
}

// photo off [<how bright a place's own light can be before it bends towards white, from 0.05 to 1, or 0 for no bend> [<how many times as bright the game may make the picture while the sun or the moon is behind the camera, from 0.1 to 10>]] | photo <f-number, 0 for no blur> <metres that stay sharp> <exposure in stops> <glow> <contrast> <saturation> <tint: r g b> <lift of the shadows: r g b> <darker corners> <grain> <1 to leave the game's own exposure out> [<rain>]
std::string command(std::istream &in) {
    std::string first; in >> first;
    if (first == "off") {
        float from = 0, highest = 0; if (in >> std::ws; !in.eof() && (!(in >> from) || from && !(from >= .05f && from <= 1))) return "error invalid photo";
        if (in >> std::ws; !in.eof() && (!(in >> highest) || !(highest >= .1f && highest <= 10))) return "error invalid photo";
        bends = from; g_highest = highest; active = false; return "ok";
    }
    Look look; char *end; look.stop = strtof(first.c_str(), &end);
    float *more[] = {&look.band, &look.exposure, &look.glow, &look.contrast, &look.saturation, look.tint, look.tint + 1, look.tint + 2, look.lift, look.lift + 1, look.lift + 2, &look.corners, &look.grain, &look.own};
    if (first.empty() || *end) return "error photo needs off or numbers";
    for (float *one : more) if (!(in >> *one)) return "error photo needs 15 numbers";
    if (in >> std::ws; !in.eof() && (!(in >> look.rain) || !(look.rain >= 0 && look.rain <= 100))) return "error invalid photo";
    for (float *one : more) if (!std::isfinite(*one)) return "error invalid photo";
    if (!(look.stop >= 0 && look.stop <= 64)) return "error invalid photo";
    { std::lock_guard l(g_lock); g_look = look; }
    active = true;
    return "ok";
}

}
