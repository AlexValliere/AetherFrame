// Traces the character's shadows on the character, and the light that the character's pieces throw on each other.
// With the place around them (scenery.cpp), also the place's shadows on the character and the character's shadow on the place.
//
// The game has a picture of what the sun's light reaches. This puts the traced shadows in it.
// It then adds up all lights in two pictures, one for soft light and one for shine, before it colours the character. This changes both.
#include "card.h"
#include <d3dcompiler.h>
#include <cstring>
#include "../build/engine/light.hlsl.h"
#include "../build/engine/sun.hlsl.h"
#include "../build/engine/floor.hlsl.h"

namespace rays {

static constexpr u32 TURNS = 20;                // of the card that may be under way
static constexpr float NARROW = .1f;            // how much of its width the sun keeps for the place's shadows, when they are wanted sharp
static constexpr char SOURCE[] = R"(
    Texture2D<float> Depth : register(t0); Texture2D<uint2> Marks : register(t1); Texture2D<float4> Normal : register(t2), Surface : register(t3), Shadow : register(t4), Kernel : register(t5);
    cbuffer Camera : register(b0) {                                                             // the game's g_CameraParameter
        row_major float3x4 View, InvView; row_major float4x4 ViewProj, InvViewProj, InvProj, Proj, MainProj;
        row_major float3x4 ViewBefore, InvViewBefore; row_major float4x4 ViewProjBefore, InvViewProjBefore, ProjBefore, InvProjBefore, ProjToBefore; row_major float3x4 ViewToBefore;      // the frame before
    }
    struct Type { uint lighting, profile; float width, backScatter; float4 more[7]; };
    cbuffer Types : register(b1) { Type Types_[256]; }                                          // the game's g_ShaderTypeParameter
    cbuffer Back : register(b2) { row_major float3x4 ToGame; }                                  // for a mirror's camera
    RWTexture2D<float4> Seen : register(u0), Facing : register(u1);

    // How much light the game lets through a surface that faces away from it, as its light shaders work it out: hair does, most skin and clothes don't.
    float through(float4 normal, float4 s) {
        Type t = Types_[(uint)(normal.w * 255 + .5)];
        if (t.lighting == 2 || !(t.backScatter > 0 || t.more[2].x > 0) || s.z >= 1) return 0;
        uint w, h; Kernel.GetDimensions(w, h);
        float d = -16 * s.z * s.z; uint row = t.profile * h / 64;
        float3 colour = Kernel[uint2(.875 * w, row)].rgb * exp2(d * 40.074863) + Kernel[uint2(.90625 * w, row)].rgb * exp2(d * 10.304965) + Kernel[uint2(.9375 * w, row)].rgb * exp2(d * 1.585379);
        return t.backScatter * dot(colour, 1. / 3);
    }

    void gathered(uint2 p, bool place, bool back = false) {
        uint w, h; Seen.GetDimensions(w, h);
        float4 v = mul(InvProj, float4((p + .5) / float2(w, h) * float2(2, -2) + float2(-1, 1), max(Depth[p], 1e-6), 1)), s = Surface[p];
        float sun = Shadow[p].x; float3 at = v.xyz / v.w, n = normalize(Normal[p].xyz - .5);
        if (back) { at = mul(ToGame, float4(at, 1)); n = mul((float3x3)ToGame, n); }
        Seen[p] = float4(at, Marks[p].g & 8 ? sun * sun : place && Depth[p] > 0 ? -2 : -1);       // the game marks the character. -2: the place, where rays look for the character's shadow
        Facing[p] = float4(n * (1 + through(Normal[p], s)), lerp(s.y, .23, saturate((s.w - .2) * 1.25)));      // longer by the light let through
    }
    [numthreads(8, 8, 1)] void gather(uint2 p : SV_DispatchThreadID) { gathered(p, false); }
    [numthreads(8, 8, 1)] void gatherPlace(uint2 p : SV_DispatchThreadID) { gathered(p, true); }
    [numthreads(8, 8, 1)] void gatherBack(uint2 p : SV_DispatchThreadID) { gathered(p, false, true); }

    // Rays are few, so each point also takes those of its neighbours on the same surface.
    Texture2D<float4> Places : register(t0), Facings : register(t1), OneKept : register(t2), OneThrown : register(t3);
    RWTexture2D<float4> AllKept : register(u0), AllThrown : register(u1); RWTexture2D<float> Open : register(u2);
    [numthreads(8, 8, 1)] void join(uint2 p : SV_DispatchThreadID) {
        float4 at = Places[p], kept = 0, thrown = 0; float sum = 0;
        if (at.w < 0) return;
        float3 n = normalize(Facings[p].xyz);
        for (int y = -2; y <= 2; y++) for (int x = -2; x <= 2; x++) {
            uint2 q = p + int2(x, y); float4 by = Places[q];
            float w = (abs(x) == 2 ? .5 : 1) * (abs(y) == 2 ? .5 : 1);                          // each ray of a 4 x 4 block counts the same
            if (any(int2(x, y)) && (by.w < 0 || dot(normalize(Facings[q].xyz), n) < .7 || abs(dot(by.xyz - at.xyz, n)) > .003)) continue;
            kept += w * OneKept[q]; thrown += w * OneThrown[q]; sum += w;
        }
        AllKept[p] = kept / sum; AllThrown[p] = thrown / sum; Open[p] = thrown.w / sum;
    }
    // The sun's light alone, on the character and on the place. Far away a point of the picture is bigger, and so is what counts as the same surface.
    // everywhere: on the place, one ray in each frame looks for the place's own shadow, towards another part of the sun each time. What the frames find is added up here, for as long as a point stays as it was:
    // Before and After hold, for each point of the place, how much sun got past the place over many frames, how many frames (of 255), the same over the last few frames, and how far the point is.
    Texture2D<float4> Before : register(t4); RWTexture2D<unorm float4> After : register(u3);
    static const float LONGEST = 24, SUDDEN = .25;                // frames added up at most: more, and a shadow that moves leaves a trail
    static const int2 ROUND[9] = {int2(0, 0), int2(-1, 0), int2(1, 0), int2(0, -1), int2(0, 1), int2(-1, -1), int2(1, -1), int2(-1, 1), int2(1, 1)};
    void joined(uint2 p, bool everywhere) {
        float4 at = Places[p], kept = 0; float sum = 0;
        if (everywhere) After[p] = 0;
        if (at.w == -1) { AllKept[p] = 1; return; }
        float3 n = normalize(Facings[p].xyz); float flat = at.w < 0 ? .004 * max(1, length(at.xyz)) : .003;
        for (int y = -2; y <= 2; y++) for (int x = -2; x <= 2; x++) {
            uint2 q = p + int2(x, y); float4 by = Places[q];
            float w = (abs(x) == 2 ? .5 : 1) * (abs(y) == 2 ? .5 : 1);
            if (any(int2(x, y)) && (by.w == -1 || (by.w < 0) != (at.w < 0) || dot(normalize(Facings[q].xyz), n) < .7 || abs(dot(by.xyz - at.xyz, n)) > flat)) continue;
            kept += w * OneKept[q]; sum += w;
        }
        kept /= sum;
        if (at.w > 0 || !everywhere) { AllKept[p] = kept; return; }
        uint wide, high; Places.GetDimensions(wide, high);
        float3 was = mul(ViewToBefore, float4(at.xyz, 1)); float4 there = mul(ProjBefore, float4(was, 1));       // where the point was in the frame before
        int2 q = floor((there.xy / max(there.w, 1e-6) * float2(.5, -.5) + .5) * float2(wide, high));
        // The game draws see-through things, as the edges of grass, in some points of some frames only: what was found at a point may be of something else, and a neighbour has what belongs here.
        float4 b = 0; float2 near = 0; bool known = false;
        for (int k = 0; k < 9 && !known && there.w > 0; k++) {
            int2 o = q + ROUND[k]; float4 c = all(o >= 0) && all(o < int2(wide, high)) ? Before[o] : 0;
            if (c.g <= 0 || c.a >= 1) continue;
            near += float2(c.r, 1);
            if (abs(64 * c.a / (1 - c.a) - length(was)) < .01 + .02 * length(was)) { b = c; known = true; }
        }
        float frames = known ? min(round(b.g * 255) + 1, LONGEST) : 1, lately = known ? lerp(b.b, kept.y, 1. / 3) : kept.y, over = known ? lerp(b.r, kept.y, 1 / frames) : kept.y;
        if (!known && near.y > 0) { over = lately = lerp(near.x / near.y, kept.y, .5); frames = 2; }       // new in the picture: likely lit as what is around it
        if (abs(lately - over) > SUDDEN + .7 / sqrt(sum)) { over = lately; frames = 3; }        // a shadow came or went. A point with few neighbours finds less in a frame, and needs to be surer
        After[p] = float4(over, frames / 255, lately, length(at.xyz) / (length(at.xyz) + 64));
        AllKept[p] = float4(over * kept.x, over, over * kept.x, over);
    }
    [numthreads(8, 8, 1)] void joinPlace(uint2 p : SV_DispatchThreadID) { joined(p, false); }
    [numthreads(8, 8, 1)] void joinAll(uint2 p : SV_DispatchThreadID) { joined(p, true); }

    Texture2D<float4> Kept : register(t0), Thrown : register(t1);
    float4 corner(uint i : SV_VertexID) : SV_Position { return float4(i == 1 ? 3 : -1, i == 2 ? -3 : 1, 0, 1); }
    void soft(float4 p : SV_Position, out float4 add : SV_Target0, out float4 keep : SV_Target1) { add = float4(Thrown[p.xy].rgb, 0); keep = float4(Kept[p.xy].rgb, 1); }
    float4 shine(float4 p : SV_Position) : SV_Target { return Kept[p.xy].wwww; }
    Texture2D<float4> Scenery : register(t1);
    float4 sun(float4 p : SV_Position) : SV_Target { float4 kept = sqrt(Kept[p.xy]); return Scenery[p.xy] * float4(kept.xxy, 1); })";       // the game's third number has no shadow of the character on the character

struct Layer {                                  // as big as the game's picture
    u32 width = 0, height = 0;
    ComPtr<ID3D11Texture2D> all[7]; ComPtr<ID3D12Resource> all12[4];        // places, normals, light kept, light thrown, then those two joined, open sky
    ComPtr<ID3D11UnorderedAccessView> write[7]; ComPtr<ID3D11ShaderResourceView> read[7];
    ComPtr<ID3D11Texture2D> before[2]; ComPtr<ID3D11UnorderedAccessView> beforeWrite[2]; ComPtr<ID3D11ShaderResourceView> beforeRead[2]; u32 turn = 0;      // what earlier frames found of the place's shadows on the place: one is read while the other is written
};
static Layer g_layers[4]; static constexpr u32 SHOWN = 6, FLOOR = 2, MIRRORED = 3;      // solid pieces, see-through ones, a polished floor, and either kind of pieces in a wall mirror
static ComPtr<ID3D12CommandAllocator> g_allocators[TURNS]; static ComPtr<ID3D12GraphicsCommandList4> g_list; static ComPtr<ID3D12Resource> g_numbers[TURNS]; static u64 g_done[TURNS]; static u32 g_slot;
static ComPtr<ID3D12RootSignature> g_layout; static ComPtr<ID3D12PipelineState> g_program, g_sunProgram, g_floorProgram; static ComPtr<ID3D12DescriptorHeap> g_views;
static ComPtr<ID3D11DeviceContext> g_apart;     // keeps the game's own settings apart
static ComPtr<ID3D11ComputeShader> g_gather, g_gatherPlace, g_gatherBack, g_join, g_joinPlace, g_joinAll; static ComPtr<ID3D11VertexShader> g_corner; static ComPtr<ID3D11PixelShader> g_soft, g_shine, g_sunlit;
static ComPtr<ID3D11Buffer> g_back; static ComPtr<ID3D11BlendState> g_softBlend, g_shineBlend; static ComPtr<ID3D11DepthStencilState> g_character;
static float g_ambient[16];                     // of the last frame: the game tells it later

static bool start() {
    for (auto &a : g_allocators) TRY(g_12->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_COMPUTE, IID_PPV_ARGS(&a)));
    for (auto &n : g_numbers) n = buffer(sizeof(Frame), D3D12_HEAP_TYPE_UPLOAD, D3D12_RESOURCE_STATE_GENERIC_READ);
    TRY(g_12->CreateCommandList1(0, D3D12_COMMAND_LIST_TYPE_COMPUTE, D3D12_COMMAND_LIST_FLAG_NONE, IID_PPV_ARGS(&g_list)));
    D3D12_DESCRIPTOR_RANGE ranges[3] = {{D3D12_DESCRIPTOR_RANGE_TYPE_SRV, 2, 4, 0, 0}, {D3D12_DESCRIPTOR_RANGE_TYPE_SRV, 2, 7, 0, 2}, {D3D12_DESCRIPTOR_RANGE_TYPE_UAV, 2, 1, 0, 4}};
    D3D12_ROOT_PARAMETER p[7]{};
    p[0].ParameterType = p[1].ParameterType = D3D12_ROOT_PARAMETER_TYPE_SRV; p[1].Descriptor.ShaderRegister = 1;
    for (int i : {4, 5, 6}) { p[i].ParameterType = D3D12_ROOT_PARAMETER_TYPE_SRV; p[i].Descriptor.ShaderRegister = 5 + i; }       // the place
    p[2].ParameterType = D3D12_ROOT_PARAMETER_TYPE_CBV;
    p[3].ParameterType = D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE; p[3].DescriptorTable = {3, ranges};
    D3D12_ROOT_SIGNATURE_DESC s{7, p}; ComPtr<ID3DBlob> layout; TRY(D3D12SerializeRootSignature(&s, D3D_ROOT_SIGNATURE_VERSION_1, &layout, nullptr));
    TRY(g_12->CreateRootSignature(0, layout->GetBufferPointer(), layout->GetBufferSize(), IID_PPV_ARGS(&g_layout)));
    D3D12_COMPUTE_PIPELINE_STATE_DESC c{g_layout.Get(), {g_light, sizeof g_light}}; TRY(g_12->CreateComputePipelineState(&c, IID_PPV_ARGS(&g_program)));
    c.CS = {g_sun, sizeof g_sun}; TRY(g_12->CreateComputePipelineState(&c, IID_PPV_ARGS(&g_sunProgram)));
    c.CS = {g_floor, sizeof g_floor}; TRY(g_12->CreateComputePipelineState(&c, IID_PPV_ARGS(&g_floorProgram)));
    D3D12_DESCRIPTOR_HEAP_DESC h{D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV, SHOWN * static_cast<UINT>(std::size(g_layers)), D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE}; TRY(g_12->CreateDescriptorHeap(&h, IID_PPV_ARGS(&g_views)));

    TRY(g_11->CreateDeferredContext(0, &g_apart));
    auto code = compile(SOURCE, "cs_5_0", "gather"); TRY(g_11->CreateComputeShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &g_gather));
    code = compile(SOURCE, "cs_5_0", "join"); TRY(g_11->CreateComputeShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &g_join));
    code = compile(SOURCE, "cs_5_0", "gatherPlace"); TRY(g_11->CreateComputeShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &g_gatherPlace));
    code = compile(SOURCE, "cs_5_0", "gatherBack"); TRY(g_11->CreateComputeShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &g_gatherBack));
    D3D11_BUFFER_DESC back{48, D3D11_USAGE_DEFAULT, D3D11_BIND_CONSTANT_BUFFER}; TRY(g_11->CreateBuffer(&back, nullptr, &g_back));
    code = compile(SOURCE, "cs_5_0", "joinPlace"); TRY(g_11->CreateComputeShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &g_joinPlace));
    code = compile(SOURCE, "cs_5_0", "joinAll"); TRY(g_11->CreateComputeShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &g_joinAll));
    code = compile(SOURCE, "vs_5_0", "corner"); TRY(g_11->CreateVertexShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &g_corner));
    code = compile(SOURCE, "ps_5_0", "soft"); TRY(g_11->CreatePixelShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &g_soft));
    code = compile(SOURCE, "ps_5_0", "shine"); TRY(g_11->CreatePixelShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &g_shine));
    code = compile(SOURCE, "ps_5_0", "sun"); TRY(g_11->CreatePixelShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &g_sunlit));
    D3D11_BLEND_DESC b{}; auto &t = b.RenderTarget[0];
    t = {TRUE, D3D11_BLEND_ONE, D3D11_BLEND_SRC1_COLOR, D3D11_BLEND_OP_ADD, D3D11_BLEND_ZERO, D3D11_BLEND_ONE, D3D11_BLEND_OP_ADD, 7}; TRY(g_11->CreateBlendState(&b, &g_softBlend));
    t = {TRUE, D3D11_BLEND_ZERO, D3D11_BLEND_SRC_COLOR, D3D11_BLEND_OP_ADD, D3D11_BLEND_ZERO, D3D11_BLEND_SRC_ALPHA, D3D11_BLEND_OP_ADD, 15}; TRY(g_11->CreateBlendState(&b, &g_shineBlend));
    D3D11_DEPTH_STENCIL_DESC d{FALSE, D3D11_DEPTH_WRITE_MASK_ZERO, D3D11_COMPARISON_ALWAYS, TRUE, 8, 0};
    d.FrontFace = d.BackFace = {D3D11_STENCIL_OP_KEEP, D3D11_STENCIL_OP_KEEP, D3D11_STENCIL_OP_KEEP, D3D11_COMPARISON_EQUAL};
    TRY(g_11->CreateDepthStencilState(&d, &g_character));
    return true;
}

// before: with room for what earlier frames found, which is made when first wanted.
static bool resize(Layer &l, u32 width, u32 height, bool before) {
    if (l.width == width && l.height == height && before && !l.before[0]) for (int i : {0, 1}) {
        D3D11_TEXTURE2D_DESC d{width, height, 1, 1, DXGI_FORMAT_R16G16B16A16_UNORM, {1, 0}, D3D11_USAGE_DEFAULT, D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_UNORDERED_ACCESS};
        TRY(g_11->CreateTexture2D(&d, nullptr, &l.before[i])); float none[4]{};
        TRY(g_11->CreateUnorderedAccessView(l.before[i].Get(), nullptr, &l.beforeWrite[i])); TRY(g_11->CreateShaderResourceView(l.before[i].Get(), nullptr, &l.beforeRead[i]));
        g_11context->ClearUnorderedAccessViewFloat(l.beforeWrite[i].Get(), none);
    }
    if (l.width == width && l.height == height) return true;
    for (u64 done : g_done) g_fence12->SetEventOnCompletion(done, nullptr);       // waits until the card is done
    l = {width, height};
    for (int i = 0; i < (&l == &g_layers[FLOOR] ? 4 : 7); i++) {       // ground.cpp joins what is found on the floor
        l.all[i] = sharedPicture(width, height, i == 0 ? DXGI_FORMAT_R32G32B32A32_FLOAT : i == 6 ? DXGI_FORMAT_R16_FLOAT : DXGI_FORMAT_R16G16B16A16_FLOAT);
        if (i < 4) TRY(opened(l.all[i].Get(), l.all12[i]));
        TRY(g_11->CreateUnorderedAccessView(l.all[i].Get(), nullptr, &l.write[i]));
        TRY(g_11->CreateShaderResourceView(l.all[i].Get(), nullptr, &l.read[i]));
    }
    auto view = g_views->GetCPUDescriptorHandleForHeapStart(); UINT step = g_12->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
    view.ptr += (&l - g_layers) * SHOWN * step;
    for (auto *picture : {g_tiles12[1].Get(), g_tiles12[0].Get(), l.all12[0].Get(), l.all12[1].Get()}) { g_12->CreateShaderResourceView(picture, nullptr, view); view.ptr += step; }
    for (int i : {2, 3}) { g_12->CreateUnorderedAccessView(l.all12[i].Get(), nullptr, nullptr, view); view.ptr += step; }
    return true;
}

void newTiles() { for (auto &l : g_layers) if (l.width) showTiles(g_views.Get(), static_cast<u32>(&l - g_layers) * SHOWN); }

void sky(const float *ambient) { memcpy(g_ambient, ambient, sizeof g_ambient); }

static void run() {
    ComPtr<ID3D11CommandList> commands; g_apart->FinishCommandList(FALSE, &commands);
    g_11context->ExecuteCommandList(commands.Get(), TRUE);
}

// Draws over the character only, or over the whole picture when there are no marks.
static void paint(ID3D11RenderTargetView *to, ID3D11DepthStencilView *marks, ID3D11ShaderResourceView *const (&from)[2], ID3D11PixelShader *shader, ID3D11BlendState *blend) {
    ComPtr<ID3D11Resource> picture; to->GetResource(&picture); D3D11_TEXTURE2D_DESC d; static_cast<ID3D11Texture2D *>(picture.Get())->GetDesc(&d);
    D3D11_VIEWPORT port{0, 0, static_cast<float>(d.Width), static_cast<float>(d.Height), 0, 1};
    g_apart->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST); g_apart->VSSetShader(g_corner.Get(), nullptr, 0); g_apart->RSSetViewports(1, &port);
    g_apart->OMSetRenderTargets(1, &to, marks); g_apart->OMSetDepthStencilState(marks ? g_character.Get() : nullptr, 8); g_apart->OMSetBlendState(blend, nullptr, ~0u);
    g_apart->PSSetShaderResources(0, 2, from); g_apart->PSSetShader(shader, nullptr, 0); g_apart->Draw(3, 0);
}

// Runs the rays for a layer whose places and normals are there. ready: changes the numbers once it is known whether rays can hit the place.
template <class Ready> static bool cast(u32 number, ID3D12PipelineState *program, Frame &frame, Ready ready) {
    Layer &l = g_layers[number];
    u64 turn = ++g_turn; u32 slot = g_slot = (g_slot + 1) % TURNS;
    g_fence12->SetEventOnCompletion(g_done[slot], nullptr);
    auto *list = g_list.Get(); g_allocators[slot]->Reset(); list->Reset(g_allocators[slot].Get(), program);
    build(list);
    list->SetDescriptorHeaps(1, g_views.GetAddressOf()); list->SetComputeRootSignature(g_layout.Get());
    place(list, turn, frame, 4);
    ready();
    void *numbers; g_numbers[slot]->Map(0, nullptr, &numbers); memcpy(numbers, &frame, sizeof frame); g_numbers[slot]->Unmap(0, nullptr);
    auto shown = g_views->GetGPUDescriptorHandleForHeapStart(); shown.ptr += number * SHOWN * g_12->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
    list->SetComputeRootShaderResourceView(0, g_whole->GetGPUVirtualAddress()); list->SetComputeRootShaderResourceView(1, g_corners12->GetGPUVirtualAddress());
    list->SetComputeRootConstantBufferView(2, g_numbers[slot]->GetGPUVirtualAddress()); list->SetComputeRootDescriptorTable(3, shown);
    list->Dispatch((l.width + 7) / 8, (l.height + 7) / 8, 1);
    if (HRESULT r = list->Close(); FAILED(r)) return report("close", r);
    g_11context->Signal(g_fence11.Get(), 2 * turn - 1); g_11context->Flush();
    g_queue->Wait(g_fence12.Get(), 2 * turn - 1);
    ID3D12CommandList *lists[] = {list}; g_queue->ExecuteCommandLists(1, lists);
    g_queue->Signal(g_fence12.Get(), g_done[slot] = 2 * turn);
    if (HRESULT r = g_12->GetDeviceRemovedReason(); FAILED(r)) return report("device", r);
    g_11context->Wait(g_fence11.Get(), 2 * turn);
    return true;
}

// Runs rays for each point, and joins what they find. sun: for the sun alone.
static bool trace(u32 number, const Lit &lit, Frame frame, bool sun) {
    if (g_broken || !g_12 || number == FLOOR || number > MIRRORED || (!g_list && !start())) return false;
    Layer &l = g_layers[number];
    D3D11_TEXTURE2D_DESC d; lit.depth->GetDesc(&d);
    bool all = sun && lit.place && lit.all;
    if (!resize(l, d.Width, d.Height, false) || (all && !resize(l, d.Width, d.Height, true))) return false;
    auto each = [&](ID3D11ComputeShader *shader, std::initializer_list<ID3D11ShaderResourceView *> from, std::initializer_list<ID3D11UnorderedAccessView *> to) {
        g_apart->CSSetShader(shader, nullptr, 0); g_apart->CSSetShaderResources(0, static_cast<UINT>(from.size()), from.begin()); g_apart->CSSetUnorderedAccessViews(0, static_cast<UINT>(to.size()), to.begin(), nullptr);
        g_apart->Dispatch((d.Width + 7) / 8, (d.Height + 7) / 8, 1);
        run();
    };

    ComPtr<ID3D11ShaderResourceView> depth, marks; D3D11_SHADER_RESOURCE_VIEW_DESC v{DXGI_FORMAT_R24_UNORM_X8_TYPELESS, D3D11_SRV_DIMENSION_TEXTURE2D}; v.Texture2D.MipLevels = 1;
    g_11->CreateShaderResourceView(lit.depth.Get(), &v, &depth); v.Format = DXGI_FORMAT_X24_TYPELESS_G8_UINT; g_11->CreateShaderResourceView(lit.depth.Get(), &v, &marks);
    ID3D11Buffer *game[] = {lit.camera.Get(), lit.types.Get()}; g_apart->CSSetConstantBuffers(0, 2, game);
    if (lit.back) {
        g_apart->UpdateSubresource(g_back.Get(), 0, nullptr, lit.back, 0, 0); g_apart->CSSetConstantBuffers(2, 1, g_back.GetAddressOf());
        for (int i : {0, 1, 2}) frame.eye[i] = lit.back[4 * i + 3];
    }
    each((lit.back ? g_gatherBack : lit.place ? g_gatherPlace : g_gather).Get(), {depth.Get(), marks.Get(), lit.normal.Get(), lit.surface.Get(), lit.scenery.Get(), lit.kernel.Get()}, {l.write[0].Get(), l.write[1].Get()});

    bool cast_ = cast(number, (sun ? g_sunProgram : g_program).Get(), frame, [&] {
        if (sun && !lit.place) frame.place = 0;     // the game's own shadows of the place are in its picture then
        if (all && frame.place) frame.place |= 2;   // rays find the place's shadows on the place too
        frame.narrow = sun && lit.place && lit.sharp ? NARROW : 1;
    });
    if (!cast_) return false;

    if (all) {
        g_apart->CSSetConstantBuffers(0, 1, game); l.turn ^= 1;
        each(g_joinAll.Get(), {l.read[0].Get(), l.read[1].Get(), l.read[2].Get(), l.read[3].Get(), l.beforeRead[l.turn ^ 1].Get()}, {l.write[4].Get(), l.write[5].Get(), l.write[6].Get(), l.beforeWrite[l.turn].Get()});
    } else each((sun && lit.place ? g_joinPlace : g_join).Get(), {l.read[0].Get(), l.read[1].Get(), l.read[2].Get(), l.read[3].Get()}, {l.write[4].Get(), l.write[5].Get(), sun && lit.back ? nullptr : l.write[6].Get()});       // the solid pieces in a mirror still need theirs of the sky
    return true;
}

// Adds the character's shadow to what the sun reaches: on the character, and with the place also on the place.
void sun(u32 number, const Lit &lit, const float *light, ID3D11RenderTargetView *to, ID3D11DepthStencilView *marks) {
    if (lit.back) number = MIRRORED;
    Frame frame = g_frame; frame.lights = 1; memcpy(frame.light[0].direction, light + 4, sizeof frame.light[0].direction);
    if (!trace(number, lit, frame, true)) return;
    paint(to, lit.place ? nullptr : marks, {g_layers[number].read[4].Get(), lit.scenery.Get()}, g_sunlit.Get(), nullptr);
    run();
}

// Changes the light on the character. Returns how much of the sky each point sees.
ID3D11ShaderResourceView *shade(u32 number, const Lit &lit) {
    static Frame lights;                        // the reflections change them later
    if (lit.back) number = MIRRORED;
    if (!number) lights = g_frame;
    memcpy(lights.first, g_frame.first, sizeof lights.first);                   // see-through pieces come later
    memcpy(lights.ambient, g_ambient, 48); for (float &channel : lights.ambientColour) channel = g_ambient[15];
    if (!trace(number, lit, lights, false)) return nullptr;
    Layer &l = g_layers[number];
    for (int i : {0, 1}) paint(lit.light[i].Get(), lit.marks.Get(), {l.read[4].Get(), l.read[5].Get()}, (i ? g_shine : g_soft).Get(), (i ? g_shineBlend : g_softBlend).Get());
    run();
    return l.read[6].Get();
}

// How much of a place's own light still arrives at points of its floor, with the character there. See ground.cpp, which takes away the noise.
ID3D11ShaderResourceView *ground(ID3D11Texture2D *places, const Frame &lights, const float *camera) {
    if (!drawn() || g_broken || !g_12 || (!g_list && !start())) return nullptr;       // what was kept before belongs to another view
    Layer &l = g_layers[FLOOR]; D3D11_TEXTURE2D_DESC d; places->GetDesc(&d);
    if (!resize(l, d.Width, d.Height, false)) return nullptr;
    g_11context->CopyResource(l.all[0].Get(), places);
    Frame frame = lights; memcpy(frame.first, g_frame.first, sizeof frame.first);
    return cast(FLOOR, g_floorProgram.Get(), frame, [&] { frame.place = 0; memcpy(frame.toWorld, camera + 12, sizeof frame.toWorld); }) ? l.read[2].Get() : nullptr;
}

void leftGround() {
    if (!g_layers[FLOOR].width) return;
    for (u64 done : g_done) g_fence12->SetEventOnCompletion(done, nullptr);
    g_layers[FLOOR] = {};
}

void leftMirrorLight() {
    if (!g_layers[MIRRORED].width) return;
    for (u64 done : g_done) g_fence12->SetEventOnCompletion(done, nullptr);
    g_layers[MIRRORED] = {};
}

}
