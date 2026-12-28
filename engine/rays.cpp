// Traces what the character reflects of the character.
//
// The game runs on Direct3D 11, which can't trace rays, so this runs Direct3D 12 next to it on the same card:
// 1. While the game draws the character, each piece's posed triangles and colours are also kept (piece).
// 2. Before it adds reflections, rays find what each point sees of the character (trace).
// 3. The game's shaders show what was found (reflecting.cpp).
#include "card.h"
#include <d3dcompiler.h>
#include <dxgi1_4.h>
#include <cmath>
#include <cstdint>
#include <cstring>
#include "../build/engine/rays.hlsl.h"
#pragma comment(lib, "d3d12")
#pragma comment(lib, "d3dcompiler")
#pragma comment(lib, "dxguid")

namespace rays {

static constexpr u32 ROOM = 1500000, MOST = 12000000, FEW = 128, PIECES = 256, TILE = 512, TILES = 8, AGAIN = 64, FRAMES = 3;       // ROOM: corners there is room for at first, which is enough for most outfits. MOST: when an outfit has more. FEW, PIECES: the same for pieces, which are what the game draws one by one. AGAIN: frames until a tile is drawn anew, no more than the shortest picture takes
struct Corner { float place[3], normal[3], uv[2]; };
static_assert(sizeof Frame::first == PIECES * sizeof(u32));

ID3D11Device *g_11;
ComPtr<ID3D11DeviceContext4> g_11context;
bool g_broken;

// ---- Direct3D 11: keeping the character's pieces --------------------------------------------

static ComPtr<ID3D11Buffer> g_corners; static ComPtr<ID3D11GeometryShader> g_unwrap, g_touched; static ComPtr<ID3D11PixelShader> g_empty;
static ComPtr<ID3D11Texture2D> g_tiles[2]; static ComPtr<ID3D11RenderTargetView> g_tilesTarget[2];           // each piece's surface and colours, flat
static u64 g_drawn[PIECES]; static u32 g_next;          // what is in each tile, and the next to refresh
static ComPtr<ID3D11RasterizerState> g_bothSides;
static std::vector<u32> g_first;                // of each piece this frame
static u32 g_used; static size_t g_built = ~size_t(0);          // pieces the rays can hit, if they were asked in this frame
static u32 g_room, g_limit = MOST;              // corners there is room for, and can be at most
static u32 g_pieces, g_pieceLimit = PIECES;    // the same for pieces
static u32 g_met, g_metPieces; static bool g_left, g_told;          // corners and pieces the character has in this frame, whether one had no room, and whether the log says so

static constexpr char UNWRAP[] = R"(
    struct Corner {
        float4 at : SV_Position; float4 c0 : COLOR0; float4 t0 : TEXCOORD0; float3 t1 : TEXCOORD1; float3 t2 : TEXCOORD2; float3 t3 : TEXCOORD3;
        float4 t4 : TEXCOORD4; float4 t5 : TEXCOORD5; float4 t6 : TEXCOORD6; float4 t7 : TEXCOORD7; float4 c1 : COLOR1;
    };
    [maxvertexcount(3)] void main(triangle Corner c[3], inout TriangleStream<Corner> o) {
        float2 tile = floor((c[0].t0.xy + c[1].t0.xy + c[2].t0.xy) / 3);
        for (int i = 0; i < 3; i++) { c[i].at = float4((c[i].t0.xy - tile) * float2(2, -2) + float2(-1, 1), .5, 1); o.Append(c[i]); }
    }
    // Every point that a triangle only touches: around each side, what a point's square sweeps over from one end to the other. Such a point has the colours of the nearest place on the side.
    [maxvertexcount(18)] void touched(triangle Corner c[3], inout TriangleStream<Corner> o) {
        float2 tile = floor((c[0].t0.xy + c[1].t0.xy + c[2].t0.xy) / 3);
        for (int i = 0; i < 3; i++) c[i].at = float4((c[i].t0.xy - tile) * float2(2, -2) + float2(-1, 1), .5, 1);
        for (int k = 0; k < 3; k++) {
            Corner a = c[k], b = c[(k + 1) % 3]; float2 from = a.at.xy, to = b.at.xy, half_ = 1.02 / 512 * (to >= from ? 1 : -1);        // a little more than half a point
            a.at.xy = from - half_; o.Append(a); a.at.xy = from + half_ * float2(-1, 1); o.Append(a); a.at.xy = from + half_ * float2(1, -1); o.Append(a);
            b.at.xy = to + half_ * float2(-1, 1); o.Append(b); b.at.xy = to + half_ * float2(1, -1); o.Append(b); b.at.xy = to + half_; o.Append(b);
            o.RestartStrip();
        }
    }
    void empty(out float4 surface : SV_Target1, out float4 colour : SV_Target2) { surface = colour = 0; }
    )";

static constexpr char GATHER[] = R"(
    Texture2D<float> Depth : register(t0); Texture2D<uint2> Marks : register(t1); Texture2D<float4> Normal : register(t2), Surface : register(t3);
    cbuffer Camera : register(b0) { row_major float3x4 View, InvView; row_major float4x4 ViewProj, InvViewProj, InvProj, Proj; }
    TextureCubeArray<float4> Surroundings : register(t0); SamplerState Smooth : register(s0);
    cbuffer Ambient : register(b1) { float4 A[10]; }
    RWTexture2D<float> Depths : register(u0); RWTexture2D<float4> Facing : register(u1), Around : register(u0);
    [numthreads(8, 8, 1)] void main(uint2 p : SV_DispatchThreadID) {
        float4 s = Surface[p]; float rough = lerp(s.y, .23, saturate((s.w - .2) * 1.25));
        Depths[p] = Depth[p];
        Facing[p] = float4(normalize(Normal[p].xyz - .5), Marks[p].g & 8 ? rough : 1);      // the game marks the character
    }
    [numthreads(8, 8, 1)] void around(uint2 p : SV_DispatchThreadID) {
        uint w, h; Around.GetDimensions(w, h);
        h /= 7;                                      // seven, more and more blurred
        float2 a = (float2(p.x, p.y % h) + .5) / float2(w, h) * float2(6.2831853, 3.14159265); a.x -= 3.14159265;
        float4 c = Surroundings.SampleLevel(Smooth, float4(mul((float3x3)InvView, float3(sin(a.y) * sin(a.x), cos(a.y), -sin(a.y) * cos(a.x))), A[5].w + .1), p.y / h);
        Around[p] = float4(c.rgb * c.rgb / (c.a + 1e-4) * A[5].x + A[5].y, 1);
    })";

ComPtr<ID3DBlob> compile(const char *source, const char *kind, const char *entry) {
    ComPtr<ID3DBlob> code, errors;
    D3DCompile(source, strlen(source), nullptr, nullptr, nullptr, entry, kind, 0, 0, &code, &errors);
    if (!code && errors) say(static_cast<const char *>(errors->GetBufferPointer()));
    return code;
}

HANDLE shared(ID3D11Resource *resource) {
    HANDLE handle{}; ComPtr<IDXGIResource1> r; resource->QueryInterface(IID_PPV_ARGS(&r));
    if (FAILED(r->CreateSharedHandle(nullptr, DXGI_SHARED_RESOURCE_READ | DXGI_SHARED_RESOURCE_WRITE, nullptr, &handle))) r->GetSharedHandle(&handle);
    return handle;
}

// The handle keeps the picture in memory for as long as it is open, also when nobody uses the picture any more.
HRESULT opened(ID3D11Texture2D *picture, ComPtr<ID3D12Resource> &to) {
    if (!picture) return E_OUTOFMEMORY;
    HANDLE handle = shared(picture); HRESULT result = g_12->OpenSharedHandle(handle, IID_PPV_ARGS(&to)); CloseHandle(handle);
    return result;
}

ComPtr<ID3D11Texture2D> sharedPicture(u32 width, u32 height, DXGI_FORMAT format) {
    D3D11_TEXTURE2D_DESC d{width, height, 1, 1, format, {1, 0}, D3D11_USAGE_DEFAULT, D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_UNORDERED_ACCESS | D3D11_BIND_RENDER_TARGET, 0,
                           D3D11_RESOURCE_MISC_SHARED | D3D11_RESOURCE_MISC_SHARED_NTHANDLE};
    ComPtr<ID3D11Texture2D> picture; g_11->CreateTexture2D(&d, nullptr, &picture);
    return picture;
}

// ---- Direct3D 12 -------------------------------------------------------------------------------

ComPtr<ID3D12Device5> g_12; ComPtr<ID3D12CommandQueue> g_queue;
static ComPtr<ID3D12CommandAllocator> g_allocators[FRAMES]; static ComPtr<ID3D12GraphicsCommandList4> g_list;
static ComPtr<ID3D12RootSignature> g_layout; static ComPtr<ID3D12PipelineState> g_program;
ComPtr<ID3D12Resource> g_corners12, g_tiles12[2], g_whole; static ComPtr<ID3D12Resource> g_body, g_work, g_numbers[FRAMES], g_instance;         // g_work: for building structures
static ComPtr<ID3D12DescriptorHeap> g_views;
ComPtr<ID3D11Fence> g_fence11; ComPtr<ID3D12Fence> g_fence12; u64 g_turn; static u64 g_done[FRAMES];

struct View {                                   // as big as the game's picture
    ID3D11Resource *normal; u32 width, height;
    ComPtr<ID3D11Texture2D> all[3]; ComPtr<ID3D12Resource> all12[3];        // depths, normals, what was found
    ComPtr<ID3D11UnorderedAccessView> write[2]; ComPtr<ID3D11ShaderResourceView> found;
};
static View g_seen[6]; static constexpr u32 SHOWN = 6;          // solid and see-through pieces, in the picture and in two mirrors. SHOWN: pictures the rays use for each
static ComPtr<ID3D11Texture2D> g_around; static ComPtr<ID3D12Resource> g_around12; static ComPtr<ID3D11UnorderedAccessView> g_aroundWrite;

ComPtr<ID3D12Resource> buffer(u64 size, D3D12_HEAP_TYPE heap, D3D12_RESOURCE_STATES state) {
    D3D12_HEAP_PROPERTIES h{heap};
    D3D12_RESOURCE_DESC d{D3D12_RESOURCE_DIMENSION_BUFFER, 0, size, 1, 1, 1, DXGI_FORMAT_UNKNOWN, {1, 0}, D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
                          heap == D3D12_HEAP_TYPE_DEFAULT ? D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS : D3D12_RESOURCE_FLAG_NONE};
    ComPtr<ID3D12Resource> b; g_12->CreateCommittedResource(&h, D3D12_HEAP_FLAG_NONE, &d, state, nullptr, IID_PPV_ARGS(&b));
    return b;
}

static D3D12_BUILD_RAYTRACING_ACCELERATION_STRUCTURE_INPUTS inputs(const std::vector<D3D12_RAYTRACING_GEOMETRY_DESC> &pieces) {
    D3D12_BUILD_RAYTRACING_ACCELERATION_STRUCTURE_INPUTS in{D3D12_RAYTRACING_ACCELERATION_STRUCTURE_TYPE_BOTTOM_LEVEL, D3D12_RAYTRACING_ACCELERATION_STRUCTURE_BUILD_FLAG_PREFER_FAST_TRACE,
                                                            static_cast<UINT>(pieces.size()), D3D12_ELEMENTS_LAYOUT_ARRAY};
    in.pGeometryDescs = pieces.data();
    return in;
}

static D3D12_RAYTRACING_GEOMETRY_DESC describe(ID3D12Resource *corners, u32 first, u32 count) {
    D3D12_RAYTRACING_GEOMETRY_DESC g{D3D12_RAYTRACING_GEOMETRY_TYPE_TRIANGLES, D3D12_RAYTRACING_GEOMETRY_FLAG_NO_DUPLICATE_ANYHIT_INVOCATION};
    g.Triangles.VertexFormat = DXGI_FORMAT_R32G32B32_FLOAT; g.Triangles.VertexCount = count;
    g.Triangles.VertexBuffer = {corners->GetGPUVirtualAddress() + first * sizeof(Corner), sizeof(Corner)};
    return g;
}

static D3D12_BUILD_RAYTRACING_ACCELERATION_STRUCTURE_INPUTS wholeInputs() {
    D3D12_BUILD_RAYTRACING_ACCELERATION_STRUCTURE_INPUTS in{D3D12_RAYTRACING_ACCELERATION_STRUCTURE_TYPE_TOP_LEVEL, D3D12_RAYTRACING_ACCELERATION_STRUCTURE_BUILD_FLAG_PREFER_FAST_TRACE, 1, D3D12_ELEMENTS_LAYOUT_ARRAY};
    in.InstanceDescs = g_instance->GetGPUVirtualAddress();
    return in;
}

bool report(const char *call, HRESULT result) {
    char text[300]; wsprintfA(text, "ray tracing is off: %s %08X\n", call, result); OutputDebugStringA(text); say(text);
    g_broken = true;
    return false;
}

// Makes room for a character with this many corners. The card must be done with the old room, which stays if there is no memory for the new one.
static bool room(u32 corners) {
    ComPtr<ID3D11Buffer> kept; ComPtr<ID3D12Resource> kept12;
    D3D11_BUFFER_DESC b{corners * static_cast<u32>(sizeof(Corner)), D3D11_USAGE_DEFAULT, D3D11_BIND_STREAM_OUTPUT | D3D11_BIND_VERTEX_BUFFER, 0, D3D11_RESOURCE_MISC_SHARED};
    if (FAILED(g_11->CreateBuffer(&b, nullptr, &kept)) || FAILED(g_12->OpenSharedHandle(shared(kept.Get()), IID_PPV_ARGS(&kept12)))) return false;
    D3D12_RAYTRACING_ACCELERATION_STRUCTURE_PREBUILD_INFO size, wholeSize;
    std::vector<D3D12_RAYTRACING_GEOMETRY_DESC> most(PIECES, describe(kept12.Get(), 0, corners / PIECES / 3 * 3));
    auto in = inputs(most), whole = wholeInputs();
    g_12->GetRaytracingAccelerationStructurePrebuildInfo(&in, &size); g_12->GetRaytracingAccelerationStructurePrebuildInfo(&whole, &wholeSize);
    auto body = buffer(size.ResultDataMaxSizeInBytes * 5 / 4, D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATE_RAYTRACING_ACCELERATION_STRUCTURE);
    auto work = buffer(std::max(size.ScratchDataSizeInBytes * 5 / 4, wholeSize.ScratchDataSizeInBytes), D3D12_HEAP_TYPE_DEFAULT);
    if (!body || !work) return false;
    D3D12_RAYTRACING_INSTANCE_DESC *one; if (FAILED(g_instance->Map(0, nullptr, reinterpret_cast<void **>(&one)))) return false;
    *one = {{{1, 0, 0, 0}, {0, 1, 0, 0}, {0, 0, 1, 0}}}; one->InstanceMask = 0xFF; one->Flags = D3D12_RAYTRACING_INSTANCE_FLAG_TRIANGLE_CULL_DISABLE;
    one->AccelerationStructure = body->GetGPUVirtualAddress();
    g_instance->Unmap(0, nullptr);
    g_corners = kept; g_corners12 = kept12; g_body = body; g_work = work; g_room = corners;
    return true;
}

// Makes room for the flat drawings of this many pieces. The card must be done with the old ones, which stay if there is no memory for the new ones.
static bool tiles(u32 pieces) {
    ComPtr<ID3D11Texture2D> flat[2]; ComPtr<ID3D11RenderTargetView> target[2]; ComPtr<ID3D12Resource> flat12[2];
    for (int i : {0, 1}) {
        flat[i] = sharedPicture(TILE * TILES, pieces / TILES * TILE, DXGI_FORMAT_B8G8R8A8_UNORM);
        if (FAILED(opened(flat[i].Get(), flat12[i])) || FAILED(g_11->CreateRenderTargetView(flat[i].Get(), nullptr, &target[i]))) return false;
    }
    for (int i : {0, 1}) { g_tiles[i] = flat[i]; g_tilesTarget[i] = target[i]; g_tiles12[i] = flat12[i]; }
    memset(g_drawn, 0, sizeof g_drawn); g_pieces = pieces;
    return true;
}

static bool start() {
    ComPtr<ID3D11Device5> device; TRY(g_11->QueryInterface(IID_PPV_ARGS(&device)));
    ComPtr<ID3D11DeviceContext> context; g_11->GetImmediateContext(&context); TRY(context.As(&g_11context));
    ComPtr<IDXGIDevice> dxgi; ComPtr<IDXGIAdapter> adapter; TRY(device.As(&dxgi)); TRY(dxgi->GetAdapter(&adapter));
    TRY(D3D12CreateDevice(adapter.Get(), D3D_FEATURE_LEVEL_12_0, IID_PPV_ARGS(&g_12)));
    D3D12_FEATURE_DATA_D3D12_OPTIONS5 can{}; g_12->CheckFeatureSupport(D3D12_FEATURE_D3D12_OPTIONS5, &can, sizeof can);
    if (can.RaytracingTier < D3D12_RAYTRACING_TIER_1_1) return report("this card can't trace rays", 0);

    TRY(device->CreateFence(0, D3D11_FENCE_FLAG_SHARED, IID_PPV_ARGS(&g_fence11)));
    HANDLE handle; TRY(g_fence11->CreateSharedHandle(nullptr, GENERIC_ALL, nullptr, &handle));
    TRY(g_12->OpenSharedHandle(handle, IID_PPV_ARGS(&g_fence12))); CloseHandle(handle);

    if (!tiles(FEW)) return report("room for the character's colours", E_OUTOFMEMORY);
    g_around = sharedPicture(512, 256 * 7, DXGI_FORMAT_R16G16B16A16_FLOAT);
    TRY(g_11->CreateUnorderedAccessView(g_around.Get(), nullptr, &g_aroundWrite));
    TRY(g_12->OpenSharedHandle(shared(g_around.Get()), IID_PPV_ARGS(&g_around12)));
    auto unwrap = compile(UNWRAP, "gs_5_0");
    TRY(g_11->CreateGeometryShader(unwrap->GetBufferPointer(), unwrap->GetBufferSize(), nullptr, &g_unwrap));
    unwrap = compile(UNWRAP, "gs_5_0", "touched"); TRY(g_11->CreateGeometryShader(unwrap->GetBufferPointer(), unwrap->GetBufferSize(), nullptr, &g_touched));
    unwrap = compile(UNWRAP, "ps_5_0", "empty"); TRY(g_11->CreatePixelShader(unwrap->GetBufferPointer(), unwrap->GetBufferSize(), nullptr, &g_empty));
    D3D11_RASTERIZER_DESC r{D3D11_FILL_SOLID, D3D11_CULL_NONE}; r.DepthClipEnable = TRUE; TRY(g_11->CreateRasterizerState(&r, &g_bothSides));

    D3D12_COMMAND_QUEUE_DESC q{D3D12_COMMAND_LIST_TYPE_COMPUTE}; TRY(g_12->CreateCommandQueue(&q, IID_PPV_ARGS(&g_queue)));
    for (auto &a : g_allocators) TRY(g_12->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_COMPUTE, IID_PPV_ARGS(&a)));
    TRY(g_12->CreateCommandList1(0, D3D12_COMMAND_LIST_TYPE_COMPUTE, D3D12_COMMAND_LIST_FLAG_NONE, IID_PPV_ARGS(&g_list)));
    for (auto &n : g_numbers) n = buffer(sizeof(Frame), D3D12_HEAP_TYPE_UPLOAD, D3D12_RESOURCE_STATE_GENERIC_READ);

    D3D12_DESCRIPTOR_RANGE ranges[2] = {{D3D12_DESCRIPTOR_RANGE_TYPE_SRV, 5, 2, 0, 0}, {D3D12_DESCRIPTOR_RANGE_TYPE_UAV, 1, 0, 0, 5}};
    D3D12_ROOT_PARAMETER p[8]{};
    p[0].ParameterType = p[1].ParameterType = D3D12_ROOT_PARAMETER_TYPE_SRV; p[1].Descriptor.ShaderRegister = 1;
    for (int i : {5, 6, 7}) { p[i].ParameterType = D3D12_ROOT_PARAMETER_TYPE_SRV; p[i].Descriptor.ShaderRegister = 4 + i; }       // the place
    p[2].ParameterType = D3D12_ROOT_PARAMETER_TYPE_CBV;
    p[3].ParameterType = D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE; p[3].DescriptorTable = {2, ranges};
    p[4].ParameterType = D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS; p[4].Constants = {1, 0, static_cast<UINT>(std::size(Seen().camera))};
    D3D12_STATIC_SAMPLER_DESC smooth{D3D12_FILTER_MIN_MAG_LINEAR_MIP_POINT, D3D12_TEXTURE_ADDRESS_MODE_WRAP, D3D12_TEXTURE_ADDRESS_MODE_CLAMP, D3D12_TEXTURE_ADDRESS_MODE_CLAMP};
    D3D12_ROOT_SIGNATURE_DESC s{8, p, 1, &smooth}; ComPtr<ID3DBlob> layout; TRY(D3D12SerializeRootSignature(&s, D3D_ROOT_SIGNATURE_VERSION_1, &layout, nullptr));
    TRY(g_12->CreateRootSignature(0, layout->GetBufferPointer(), layout->GetBufferSize(), IID_PPV_ARGS(&g_layout)));
    D3D12_COMPUTE_PIPELINE_STATE_DESC c{g_layout.Get(), {g_rays, sizeof g_rays}}; TRY(g_12->CreateComputePipelineState(&c, IID_PPV_ARGS(&g_program)));
    D3D12_DESCRIPTOR_HEAP_DESC h{D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV, SHOWN * static_cast<UINT>(std::size(g_seen)), D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE}; TRY(g_12->CreateDescriptorHeap(&h, IID_PPV_ARGS(&g_views)));

    g_instance = buffer(sizeof(D3D12_RAYTRACING_INSTANCE_DESC), D3D12_HEAP_TYPE_UPLOAD, D3D12_RESOURCE_STATE_GENERIC_READ);
    if (!g_instance) return report("room for the character", E_OUTOFMEMORY);
    D3D12_RAYTRACING_ACCELERATION_STRUCTURE_PREBUILD_INFO size; auto whole = wholeInputs(); g_12->GetRaytracingAccelerationStructurePrebuildInfo(&whole, &size);
    g_whole = buffer(size.ResultDataMaxSizeInBytes, D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATE_RAYTRACING_ACCELERATION_STRUCTURE);
    if (!g_whole || !room(ROOM)) return report("room for the character", E_OUTOFMEMORY);
    return true;
}

void showTiles(ID3D12DescriptorHeap *views, u32 at) {
    auto view = views->GetCPUDescriptorHandleForHeapStart(); UINT step = g_12->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV); view.ptr += at * step;
    for (int i : {1, 0}) { g_12->CreateShaderResourceView(g_tiles12[i].Get(), nullptr, view); view.ptr += step; }
}

static bool resize(View &v, u32 width, u32 height) {
    if (v.width == width && v.height == height) return true;
    for (u64 done : g_done) g_fence12->SetEventOnCompletion(done, nullptr);       // waits until the card is done
    v = {nullptr, width, height};
    auto view = g_views->GetCPUDescriptorHandleForHeapStart(); UINT step = g_12->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
    view.ptr += (&v - g_seen) * SHOWN * step;
    for (int i : {0, 1, 2}) {
        v.all[i] = sharedPicture(width, height, i ? DXGI_FORMAT_R16G16B16A16_FLOAT : DXGI_FORMAT_R32_FLOAT);
        TRY(opened(v.all[i].Get(), v.all12[i]));
        if (i < 2) TRY(g_11->CreateUnorderedAccessView(v.all[i].Get(), nullptr, &v.write[i]));
    }
    TRY(g_11->CreateShaderResourceView(v.all[2].Get(), nullptr, &v.found));
    for (auto *picture : {v.all12[0].Get(), v.all12[1].Get(), g_tiles12[1].Get(), g_tiles12[0].Get(), g_around12.Get()}) { g_12->CreateShaderResourceView(picture, nullptr, view); view.ptr += step; }       // the tiles are where grow puts new ones
    g_12->CreateUnorderedAccessView(v.all12[2].Get(), nullptr, nullptr, view);
    return true;
}

void leftMirror() {
    if (g_seen[4].width || g_seen[5].width) {
        for (u64 done : g_done) g_fence12->SetEventOnCompletion(done, nullptr);
        g_seen[4] = g_seen[5] = {};
    }
    leftMirrorLight();
}

// ---- each frame ----------------------------------------------------------------------------------

Frame g_frame;
const Frame &seen() { return g_frame; }

bool ready(ID3D11Device *device) {
    if (!g_11 && !g_broken) { g_11 = device; start(); }
    return !g_broken;
}

bool works() { return !g_broken; }
bool drawn() { return !g_first.empty(); }

// Keeps the posed triangles of each piece, and now and then its colours, drawn flat in its own tile.
bool piece(ID3D11Device *device, ID3D11DeviceContext *c, ID3D11VertexShader *vertex, u32 count, bool garment, bool clear, const std::function<void()> &draw) {
    if (!ready(device)) return false;
    g_met += count; g_metPieces++;
    if (g_first.size() == g_pieces || g_used + count > g_room) { g_left = true; return false; }

    static constexpr GUID KEEP{0xae7e4f4a, 4, 1, {}};
    ComPtr<ID3D11GeometryShader> keep; UINT size = sizeof(void *);
    if (FAILED(vertex->GetPrivateData(KEEP, &size, keep.GetAddressOf()))) {
        UINT length = 0; vertex->GetPrivateData(CODE, &length, nullptr);
        std::vector<uint8_t> code(length); vertex->GetPrivateData(CODE, &length, code.data());
        D3D11_SO_DECLARATION_ENTRY kept[] = {{0, "TEXCOORD", 4, 0, 3, 0}, {0, "TEXCOORD", 1, 0, 3, 0}, {0, "TEXCOORD", 0, 0, 2, 0}}; UINT stride = sizeof(Corner);
        if (!length || FAILED(g_11->CreateGeometryShaderWithStreamOutput(code.data(), length, kept, 3, &stride, 1, D3D11_SO_NO_RASTERIZED_STREAM, nullptr, &keep))) return false;
        vertex->SetPrivateDataInterface(KEEP, keep.Get());
    }
    u32 tile = static_cast<u32>(g_first.size()); UINT offset = tile ? ~0u : 0;
    c->GSSetShader(keep.Get(), nullptr, 0); c->SOSetTargets(1, g_corners.GetAddressOf(), &offset);
    draw();
    c->SOSetTargets(0, nullptr, nullptr);

    ID3D11ShaderResourceView *pictures[8]; c->PSGetShaderResources(0, 8, pictures); u64 known = count * 2 + clear;
    for (auto *p : pictures) { known = known * 31 + reinterpret_cast<u64>(p); if (p) p->Release(); }
    if (g_drawn[tile] != known || g_next == tile % AGAIN) {
        ComPtr<ID3D11RenderTargetView> targets[8]; ComPtr<ID3D11DepthStencilView> depth; ComPtr<ID3D11RasterizerState> sides; ComPtr<ID3D11BlendState> blend;
        D3D11_VIEWPORT ports[16]; UINT portCount = 16, mask; float factor[4], none[4]{};
        c->OMGetRenderTargets(8, targets[0].GetAddressOf(), &depth); c->RSGetState(&sides); c->RSGetViewports(&portCount, ports); c->OMGetBlendState(&blend, factor, &mask);
        LONG x = tile % TILES * TILE, y = tile / TILES * TILE; D3D11_RECT area{x, y, x + static_cast<LONG>(TILE), y + static_cast<LONG>(TILE)};
        for (auto &t : g_tilesTarget) g_11context->ClearView(t.Get(), none, &area, 1);
        ID3D11RenderTargetView *tiles[3] = {nullptr, g_tilesTarget[0].Get(), g_tilesTarget[1].Get()};
        D3D11_VIEWPORT port{static_cast<float>(x), static_cast<float>(y), TILE, TILE, 0, 1};
        c->OMSetRenderTargets(3, tiles, nullptr); c->RSSetState(g_bothSides.Get()); c->RSSetViewports(1, &port); c->OMSetBlendState(nullptr, nullptr, ~0u);
        // A point left empty counts as a hole. Cords, buttons and trims can be so small on their picture that they lie between the middles of the points, and rays would pass through them.
        // So first every point is drawn that they touch, then those whose middle is on the cloth are emptied again, and only these get what the cloth has there: a colour, or a real hole.
        ComPtr<ID3D11PixelShader> own; c->PSGetShader(&own, nullptr, nullptr);
        c->GSSetShader(g_touched.Get(), nullptr, 0); draw();
        c->GSSetShader(g_unwrap.Get(), nullptr, 0); c->PSSetShader(g_empty.Get(), nullptr, 0); draw();
        c->PSSetShader(own.Get(), nullptr, 0); draw();
        c->OMSetRenderTargets(8, targets[0].GetAddressOf(), depth.Get()); c->RSSetState(sides.Get()); c->RSSetViewports(portCount, ports); c->OMSetBlendState(blend.Get(), factor, mask);
        g_drawn[tile] = known;
    }
    c->GSSetShader(nullptr, nullptr, 0);
    g_frame.first[tile] = g_used | garment << 31 | clear << 30;
    g_first.push_back(g_used); g_used += count;
    return true;
}

// The game draws each light more than once, and lamps too far to matter. shadow: how much of the game's own shadows the light has.
void light(const float *g, bool lamp, float shadow, float scenery) {
    Frame::Light l{{g[0], g[1], g[2]}, lamp ? g[18] : 0, {g[4], g[5], g[6]}, g[16], {g[8], g[9], g[10]}, g[17], shadow, scenery};
    if (lamp && sqrtf(g[0] * g[0] + g[1] * g[1] + g[2] * g[2]) > 1 / sqrtf(g[18]) + 12) return;
    if (lamp) for (int i = 0; i < 3; i++) {         // the game lets a lamp light a box only: its sides are at -1 and 1 here
        float middle = (g[20 + i] + g[24 + i]) / 2, half = (g[24 + i] - g[20 + i]) / 2;
        if (half > 0) for (int k = 0; k < 4; k++) l.inside[i][k] = (g[52 + 4 * i + k] - (k == 3 ? middle : 0)) / half;
    }
    for (u32 i = 0; i < g_frame.lights; i++) if (!memcmp(&l, &g_frame.light[i], sizeof l)) return;
    if (g_frame.lights < std::size(g_frame.light)) g_frame.light[g_frame.lights++] = l;
}

void build(ID3D12GraphicsCommandList4 *l) {
    if (g_first.size() == g_built) return;
    g_built = g_first.size();
    auto whole = wholeInputs(); whole.NumDescs = !g_first.empty();       // without a character, rays hit nothing: the last one's structure may be gone
    std::vector<D3D12_RAYTRACING_GEOMETRY_DESC> pieces;
    for (size_t i = 0; i < g_first.size(); i++) pieces.push_back(describe(g_corners12.Get(), g_first[i], (i + 1 < g_first.size() ? g_first[i + 1] : g_used) - g_first[i]));
    D3D12_RESOURCE_BARRIER ready{D3D12_RESOURCE_BARRIER_TYPE_UAV};
    D3D12_BUILD_RAYTRACING_ACCELERATION_STRUCTURE_DESC build{g_body->GetGPUVirtualAddress(), inputs(pieces), 0, g_work->GetGPUVirtualAddress()};
    if (!g_first.empty()) { l->BuildRaytracingAccelerationStructure(&build, 0, nullptr); l->ResourceBarrier(1, &ready); }
    build = {g_whole->GetGPUVirtualAddress(), whole, 0, g_work->GetGPUVirtualAddress()};
    l->BuildRaytracingAccelerationStructure(&build, 0, nullptr); l->ResourceBarrier(1, &ready);
}

void trace(const std::vector<Seen> &all, const Around &surroundings, const float *ambient, float strength) {
    for (auto &v : g_seen) v.normal = nullptr;
    if (g_broken || g_first.empty()) return;

    // what the cameras see
    static ComPtr<ID3D11DeviceContext> apart; static ComPtr<ID3D11ComputeShader> gather, around; static ComPtr<ID3D11SamplerState> smooth;        // keeps the game's own settings apart
    if (!apart) {
        g_11->CreateDeferredContext(0, &apart);
        auto code = compile(GATHER, "cs_5_0"); g_11->CreateComputeShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &gather);
        code = compile(GATHER, "cs_5_0", "around"); g_11->CreateComputeShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &around);
        D3D11_SAMPLER_DESC s{D3D11_FILTER_MIN_MAG_MIP_LINEAR, D3D11_TEXTURE_ADDRESS_CLAMP, D3D11_TEXTURE_ADDRESS_CLAMP, D3D11_TEXTURE_ADDRESS_CLAMP}; s.MaxLOD = 99; g_11->CreateSamplerState(&s, &smooth);
    }
    ID3D11Buffer *numbers11[2] = {surroundings.camera, surroundings.ambient}; ID3D11UnorderedAccessView *to[2] = {g_aroundWrite.Get()};
    apart->CSSetShader(around.Get(), nullptr, 0); apart->CSSetShaderResources(0, 1, &surroundings.surroundings); apart->CSSetConstantBuffers(0, 2, numbers11);
    apart->CSSetSamplers(0, 1, smooth.GetAddressOf()); apart->CSSetUnorderedAccessViews(0, 2, to, nullptr);
    apart->Dispatch(64, 32 * 7, 1);
    apart->CSSetShader(gather.Get(), nullptr, 0);
    u32 count = static_cast<u32>(std::min(all.size(), std::size(g_seen)));
    for (u32 i = 0; i < count; i++) {
        D3D11_TEXTURE2D_DESC d; all[i].depth->GetDesc(&d);
        if (!resize(g_seen[i], d.Width, d.Height)) return;
        ComPtr<ID3D11ShaderResourceView> from[4]; ID3D11ShaderResourceView *list[4]; D3D11_SHADER_RESOURCE_VIEW_DESC v{DXGI_FORMAT_R24_UNORM_X8_TYPELESS, D3D11_SRV_DIMENSION_TEXTURE2D}; v.Texture2D.MipLevels = 1;
        g_11->CreateShaderResourceView(all[i].depth, &v, &from[0]); v.Format = DXGI_FORMAT_X24_TYPELESS_G8_UINT; g_11->CreateShaderResourceView(all[i].depth, &v, &from[1]);
        g_11->CreateShaderResourceView(all[i].normal, nullptr, &from[2]); g_11->CreateShaderResourceView(all[i].surface, nullptr, &from[3]);
        for (int k : {0, 1, 2, 3}) list[k] = from[k].Get();
        for (int k : {0, 1}) to[k] = g_seen[i].write[k].Get();
        apart->CSSetUnorderedAccessViews(0, 2, to, nullptr); apart->CSSetShaderResources(0, 4, list);
        apart->Dispatch((d.Width + 7) / 8, (d.Height + 7) / 8, 1);
    }
    ComPtr<ID3D11CommandList> commands; apart->FinishCommandList(FALSE, &commands);
    g_11context->ExecuteCommandList(commands.Get(), TRUE);

    // the rays
    u64 turn = ++g_turn; u32 slot = turn % FRAMES;
    g_fence12->SetEventOnCompletion(g_done[slot], nullptr);
    Frame frame = g_frame; memcpy(frame.ambient, ambient, 48);
    for (float &channel : frame.ambientColour) channel = ambient[15] * strength;
    for (u32 i = 0; i < frame.lights; i++) for (float &channel : frame.light[i].colour) channel *= strength;
    auto *l = g_list.Get(); auto *a = g_allocators[slot].Get(); a->Reset(); l->Reset(a, g_program.Get());
    build(l);
    l->SetDescriptorHeaps(1, g_views.GetAddressOf()); l->SetComputeRootSignature(g_layout.Get());
    l->SetComputeRootShaderResourceView(0, g_whole->GetGPUVirtualAddress()); l->SetComputeRootShaderResourceView(1, g_corners12->GetGPUVirtualAddress());
    place(l, turn, frame, 5);
    void *numbers; g_numbers[slot]->Map(0, nullptr, &numbers); memcpy(numbers, &frame, sizeof frame); g_numbers[slot]->Unmap(0, nullptr);
    l->SetComputeRootConstantBufferView(2, g_numbers[slot]->GetGPUVirtualAddress());
    auto shown = g_views->GetGPUDescriptorHandleForHeapStart(); UINT step = g_12->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
    for (u32 i = 0; i < count; i++, shown.ptr += SHOWN * step) {
        l->SetComputeRootDescriptorTable(3, shown); l->SetComputeRoot32BitConstants(4, static_cast<UINT>(std::size(all[i].camera)), all[i].camera, 0);
        l->Dispatch((g_seen[i].width + 7) / 8, (g_seen[i].height + 7) / 8, 1);
    }
    if (HRESULT r = l->Close(); FAILED(r)) { report("close", r); return; }

    // the cards' two queues wait for each other
    g_11context->Signal(g_fence11.Get(), 2 * turn - 1); g_11context->Flush();
    g_queue->Wait(g_fence12.Get(), 2 * turn - 1);
    ID3D12CommandList *lists[] = {l}; g_queue->ExecuteCommandLists(1, lists);
    g_queue->Signal(g_fence12.Get(), g_done[slot] = 2 * turn);
    if (HRESULT r = g_12->GetDeviceRemovedReason(); FAILED(r)) { report("device", r); return; }
    g_11context->Wait(g_fence11.Get(), 2 * turn);
    for (u32 i = 0; i < count; i++) g_seen[i].normal = all[i].normal;
}

ID3D11ShaderResourceView *found(ID3D11Resource *normal) {
    for (auto &v : g_seen) if (normal && v.normal == normal) return v.found.Get();
    return nullptr;
}

// A piece had no room in this frame. From the next one on, all have it, unless they are too many.
static void grow() {
    u32 wanted = std::min(g_limit, g_met + g_met / 8);
    if (g_met > g_room && wanted > g_room) {
        g_fence12->SetEventOnCompletion(2 * g_turn, nullptr);       // waits until the card is done with the old room
        if (!room(wanted)) g_limit = g_room;
    }
    if (g_metPieces > g_pieces && g_pieces < g_pieceLimit) {
        g_fence12->SetEventOnCompletion(2 * g_turn, nullptr);
        if (tiles(PIECES)) { for (auto &v : g_seen) if (v.width) showTiles(g_views.Get(), static_cast<u32>(&v - g_seen) * SHOWN + 2); newTiles(); }
        else g_pieceLimit = g_pieces;
    }
    if ((g_met > g_room || g_metPieces > g_pieces) && !std::exchange(g_told, true)) {
        char text[200]; wsprintfA(text, "not all of the character fits in the rays, so some of its shadows and reflections are missing: %u corners in %u pieces, room for %u in %u", g_met, g_metPieces, g_room, g_pieces); say(text);
    }
}

void frame(bool place) {
    if (g_left && !g_broken) grow();
    if (!g_met) { g_limit = MOST; g_pieceLimit = PIECES; g_told = false; }                     // nobody is there between two outfits: the next may fit
    if (!g_first.empty()) g_next = (g_next + 1) % AGAIN;
    g_first.clear(); g_used = 0; g_built = ~size_t(0); g_met = g_metPieces = 0; g_left = false; g_frame = {};
    sceneryFrame(place);
}

}
