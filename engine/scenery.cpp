// Keeps the place around the character for the rays: its shapes, not its colours.
//
// The game draws only what its camera and its shadow maps see, so the place is gathered as it comes by, and kept:
// 1. While the game draws a model, its corners are copied from the game's own buffers, and where it stands in the world is worked out from the numbers the game sends (model).
// 2. Each model gets a structure of its own, built once (structures). The same model standing in many places costs no more.
// 3. All that stands goes into one structure for the place as a whole, in the world's own directions, built again only when something was added or taken away (place).
// Leaves and fences are flat shapes with holes cut by a picture: for those the picture's holes are kept too (cutOut).
// The wind bends leaves, each tree its own way: such a model gets a structure for each place it stands in, bent as the game bends it there (bend).
// A model is dropped when the game lets go of it, and all of them are when she goes elsewhere. What the sun's shadow maps no longer draw stops casting the sun's shadows (sceneryFrame).
#include "card.h"
#include <DirectXPackedVector.h>
#include <algorithm>
#include <atomic>
#include <bitset>
#include <cmath>
#include <cstring>
#include <deque>
#include <mutex>
#include <string>
#include <unordered_map>
#include <utility>

using u8 = uint8_t;

namespace rays {

// A shelf holds copies of the game's corners. Structures are built into blocks. Both are added as the place needs them.
static constexpr u32 SHELF = 16 << 20, BLOCK = 32 << 20, ROOM = 48 << 20, SHELVES = 64, BLOCKS = 32, STANDS = 1 << 15, MODELS = 1 << 14, RING = 4;
static constexpr u32 CUTS = 8 << 20, MOST_CUTS = 256 << 20, FINEST = 2048, LEAVES = ~0u;     // room for what models with holes need, at first and at most, and how many points across a picture's holes are kept at most
static constexpr u32 EVERY = 8, FRESH = 60;     // once the place is known, each model is looked at in one frame of EVERY only: nearly all of it stands still. While a place loads and for 4 x FRESH frames after, all are looked at in every frame
static constexpr u32 IDLE = 600;                // frames after which the room for building structures is given back
static constexpr u8 CASTS = SUN_MAP | LAMP_MAP; // what a stand has to be seen by for today's rays to meet it: they only look for shadows
static constexpr u32 AT_ONCE = 900000;          // corners built in one go, so that coming to a new place doesn't stall
static constexpr float MOVED = .5f;             // a model that shows up this near to where it no longer is has moved there
static constexpr u32 SETTLED = 3;               // looks at a model the wind bends in which the wind stayed the same, before the model is bent for the rays: while a place loads its time runs, then the studio holds it

struct Shelf { ComPtr<ID3D11Buffer> buffer; ComPtr<ID3D12Resource> buffer12; u32 used = 0; };
struct Stand { float world[12]; u8 by; u32 seen, sun; };    // where a model stands, what saw it (SUN_MAP, SEEN, LAMP_MAP), in which frame last, and in which a map of the sun did
struct Key {
    void *corners, *order; u32 cornersAt, orderAt, start, count; int base; u32 unused;
    bool operator==(const Key &o) const { return !memcmp(this, &o, sizeof o); }
};
// A stand of a model the wind bends: the wind's numbers there, when they were looked at last and in how many looks they stayed the same, and the model's corners and structure as bent there.
struct Bent { float by[9]{}; u32 seen = 0, same = 0, shelf = 0, at = 0; D3D12_GPU_VIRTUAL_ADDRESS structure = 0; u64 bytes = 0; bool room = false, ready = false; };
struct Model {
    Key key; ComPtr<ID3D11Buffer> corners, order;       // the game's own, held so that no other buffer takes their address
    D3D12_RAYTRACING_GEOMETRY_DESC shape{}; D3D12_GPU_VIRTUAL_ADDRESS structure = 0; bool cut = false, asked = false;      // asked: a structure was asked for
    std::vector<Stand> stands; std::vector<u32> spare;  // spare: stands that are no longer used. A stand that isn't seen by anything is one
    std::unordered_multimap<u64, u32> cells;            // of a model that stands in many places: which stands are in each cube of the world
    std::vector<float> rest; std::vector<u8> bends; std::vector<Bent> bent; bool still = false;     // of a model the wind bends: its corners as the game keeps them, how much each one bends, and what each stand has. still: the wind doesn't bend it
};
struct Hash { size_t operator()(const Key &k) const { u64 h = 1469598103934665603ull; for (u64 part : {reinterpret_cast<u64>(k.corners), reinterpret_cast<u64>(k.order), u64(k.cornersAt) << 32 | k.orderAt, u64(k.start) << 32 | k.count, u64(u32(k.base))}) h = (h ^ part) * 1099511628211ull; return h; } };
struct Cut { u32 order, uvs, stride, tile, numbers, wide, side; };  // as in rays.hlsl. order, uvs, tile and numbers say where in g_cuts. side: how many points across the picture's holes are kept
struct Tile { ComPtr<ID3D11Resource> held; u32 at, side; };
struct Copied { u32 at, bytes, shelf, where; };             // a part of one of the game's buffers, and where its copy is: on a shelf, or in g_cuts (LEAVES)
struct Held { u32 times = 0; std::vector<Copied> copied; }; // one of the game's buffers: how many models hold it, and what is copied of it

static std::vector<Shelf> g_shelves; static std::vector<ComPtr<ID3D12Resource>> g_blocks; static u64 g_blockUsed;
static std::deque<Model> g_models; static std::vector<u32> g_free; static std::unordered_map<Key, u32, Hash> g_known; static std::deque<u32> g_waiting;       // g_free: models dropped. g_waiting: for their structure
static std::deque<std::pair<u32, u32>> g_bending;       // stands of models that wait for their bent structure
static std::unordered_map<ID3D11Buffer *, Held> g_held;
static std::vector<std::pair<u32, u32>> g_new;  // stands first seen this frame
static ComPtr<ID3D12Resource> g_room, g_all, g_allRoom, g_instances[RING]; static u64 g_instancesUsed[RING]; static u32 g_ring, g_roomUsed;       // g_room: for building structures, there while some are built. g_roomUsed: the frame it last was
static u32 g_stands, g_standing, g_frameNumber = 8, g_checked, g_dropped, g_moved; static bool g_full, g_changed;
static std::bitset<4096> g_moving; static u32 g_fresh;       // models that move, by numberOf(): those are looked at in every frame. g_fresh: frames left in which all are
static u32 g_met[1 << 16];                      // by numberOf(): the frame in which a model with that number was first drawn
static double g_toWorld[12]; static float g_camera[104], g_looking[12] = {1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0}; static u8 g_pass, g_by;      // of the pass being drawn. g_by: what is looking
static std::atomic<bool> g_gone;                // she went elsewhere
static float g_maps[5][16]; static u32 g_sunMoved, g_swept, g_left;       // how each of the sun's maps looks at the place, the last frame in which one of them changed, and the change after which what they no longer draw was last cleared away. g_left: stands that stopped casting the sun's shadows
static bool g_place, g_using;                   // whether the place is wanted, and whether rays can hit it this frame
static std::string g_count; static std::mutex g_countLock;

// Models with holes: which corners make each triangle, where each corner is on the picture, how often the picture repeats, and where the picture is solid, all in one buffer that rays.hlsl reads.
static ComPtr<ID3D11Buffer> g_cuts, g_where; static ComPtr<ID3D12Resource> g_cuts12, g_notes; static Cut *g_note; static u32 g_cutsUsed, g_cutsRoom;
static ComPtr<ID3D11UnorderedAccessView> g_cutsWrite; static ComPtr<ID3D11ComputeShader> g_keepHoles, g_keepNumbers; static ComPtr<ID3D11SamplerState> g_smooth; static ComPtr<ID3D11DeviceContext> g_apart;
static std::unordered_map<ID3D11Resource *, Tile> g_tiles;         // each picture with holes, held, and where its holes are kept

static constexpr char HOLES[] = R"(
    Texture2D<float4> Picture : register(t0); SamplerState Smooth : register(s0); RWByteAddressBuffer Cuts : register(u0);
    cbuffer Where : register(b0) { uint At, Side; }
    cbuffer Material : register(b1) { float4 Numbers[10]; }        // the game's own, for the model's surface
    // Whether each of Side x Side points of the picture is solid, as the game's shader for shadow maps decides it: one bit each, 32 of a row at once.
    // As fine as the picture itself where that is possible. Leaves are drawn large: kept coarser, the small gaps the sun shines through would close.
    [numthreads(8, 8, 1)] void holes(uint2 p : SV_DispatchThreadID) {
        uint w, h; Picture.GetDimensions(w, h); float level = max(0, log2(max(w, h) / (float)Side)); uint word = 0;
        if (32 * p.x >= Side || p.y >= Side) return;
        for (uint k = 0; k < 32; k++) word |= (uint)(Picture.SampleLevel(Smooth, (float2(32 * p.x + k, p.y) + .5) / Side, level).a >= Numbers[9].w) << k;
        Cuts.Store(At + 4 * (p.y * (Side / 32) + p.x), word);
    }
    // How often the picture repeats over the model, as the game's shader works it out.
    [numthreads(1, 1, 1)] void numbers() { Cuts.Store2(At, asuint(Numbers[0].xy * Numbers[2].xy)); })";

static bool reserve(u32 bytes, u32 &shelf, u32 &at) {
    bytes = (bytes + 15) & ~15u;
    if (bytes > SHELF) return false;
    if (g_shelves.empty() || g_shelves.back().used + bytes > SHELF) {
        Shelf next; D3D11_BUFFER_DESC d{SHELF, D3D11_USAGE_DEFAULT, D3D11_BIND_VERTEX_BUFFER, 0, D3D11_RESOURCE_MISC_SHARED};
        if (g_shelves.size() == SHELVES || FAILED(g_11->CreateBuffer(&d, nullptr, &next.buffer)) || FAILED(g_12->OpenSharedHandle(shared(next.buffer.Get()), IID_PPV_ARGS(&next.buffer12)))) return false;
        g_shelves.push_back(next);
    }
    shelf = static_cast<u32>(g_shelves.size()) - 1; at = g_shelves[shelf].used; g_shelves[shelf].used += bytes;
    return true;
}

static void full(const char *what) { if (!std::exchange(g_full, true)) { char text[200]; wsprintfA(text, "the place is too big for the rays: no room for more %s", what); say(text); } }

// From places as the game's main camera sees them to places in the world, for the pass being drawn. The game places every model as its main camera sees it,
// also when it draws a shadow map, which has a camera of its own: it then sends the way from the main camera's places into the map.
static bool pass(const float *camera, ID3D11DeviceContext *context) {
    if (!memcmp(camera, g_camera, sizeof g_camera)) return g_pass != 0;
    memcpy(g_camera, camera, sizeof g_camera); g_by = SEEN;
    if (!memcmp(camera + 72, camera + 88, 64)) {            // the main camera: its picture is the pass's own
        for (int i = 0; i < 12; i++) g_toWorld[i] = camera[12 + i];
        g_pass = 1;
        return true;
    }
    double m[4][4]{};                                       // out of the map, then into the world
    for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) for (int k = 0; k < 4; k++) m[r][c] += double(camera[40 + 4 * r + k]) * camera[88 + 4 * k + c];
    g_pass = 0;
    for (int c = 0; c < 4; c++) if (fabs(m[3][c] - (c == 3)) > 1e-3) return false;
    for (int a = 0; a < 3; a++) for (int b = 0; b < 3; b++) if (fabs(m[0][a] * m[0][b] + m[1][a] * m[1][b] + m[2][a] * m[2][b] - (a == b)) > 1e-3) return false;      // a camera only turns and moves
    for (int i = 0; i < 12; i++) g_toWorld[i] = m[i / 4][i % 4] / m[3][3];
    ComPtr<ID3D11RenderTargetView> colour; ComPtr<ID3D11DepthStencilView> depth; context->OMGetRenderTargets(1, &colour, &depth);
    if (!colour && depth) g_by = camera[86] == 0 && camera[87] == 1 ? SUN_MAP : LAMP_MAP;        // only depths: a shadow map. The sun's are seen from infinitely far: nothing gets smaller with distance
    if (g_by == SUN_MAP) {                                  // the sun's maps are squares of one picture
        UINT one = 1; D3D11_VIEWPORT port{}; context->RSGetViewports(&one, &port);
        u32 map = std::min(4u, static_cast<u32>(std::max(port.TopLeftX, port.TopLeftY) / std::max(port.Width, 1.f)));
        if (memcmp(g_maps[map], camera + 88, sizeof g_maps[map])) { memcpy(g_maps[map], camera + 88, sizeof g_maps[map]); g_sunMoved = g_frameNumber; }
    }
    g_pass = 2;
    return true;
}

static u64 cube(int x, int y, int z) { return (u64(x) & 0x1FFFFF) | (u64(y) & 0x1FFFFF) << 21 | (u64(z) & 0x1FFFFF) << 42; }
static u64 cubeOf(const float *world) { return cube(static_cast<int>(floorf(world[3])), static_cast<int>(floorf(world[7])), static_cast<int>(floorf(world[11]))); }

static u32 numberOf(u32 count, u32 start, int base) { return static_cast<u32>(((u64(count) << 32 | start) * 0x9E3779B97F4A7C15ull + u32(base)) * 0xC2B2AE3D27D4EB4Full >> 40); }

// Whether to look, in this frame, at a model the game is drawing. The three numbers are those the game draws it with: they tell most models apart, and cost nothing to know.
bool wanted(uint32_t count, uint32_t start, int base) {
    if (!g_place || g_gone) return false;
    u32 n = numberOf(count, start, base); u32 &met = g_met[n & 65535];
    if (!met) met = g_frameNumber;                  // a model the game has not drawn before is looked at at once, in all that draws it in that frame
    return g_fresh || met == g_frameNumber || (n + g_frameNumber) % EVERY == 0 || g_moving[n & 4095];
}

static void hold(ID3D11Buffer *buffer, int by) { if (!(g_held[buffer].times += by)) g_held.erase(buffer); }

// The copy of a part of one of the game's buffers, if there is one. Several models are often parts of one buffer.
static const Copied *copied(ID3D11Buffer *buffer, u32 at, u32 bytes, bool leaves) {
    if (auto held = g_held.find(buffer); held != g_held.end()) for (auto &c : held->second.copied) if (c.at == at && c.bytes == bytes && (c.shelf == LEAVES) == leaves) return &c;
    return nullptr;
}

// What the rays need of the place besides its shapes. Made when the place is first wanted.
static bool start() {
    D3D12_BUILD_RAYTRACING_ACCELERATION_STRUCTURE_INPUTS in{D3D12_RAYTRACING_ACCELERATION_STRUCTURE_TYPE_TOP_LEVEL, D3D12_RAYTRACING_ACCELERATION_STRUCTURE_BUILD_FLAG_PREFER_FAST_TRACE, STANDS, D3D12_ELEMENTS_LAYOUT_ARRAY};
    D3D12_RAYTRACING_ACCELERATION_STRUCTURE_PREBUILD_INFO size; g_12->GetRaytracingAccelerationStructurePrebuildInfo(&in, &size);
    auto all = buffer(size.ResultDataMaxSizeInBytes, D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATE_RAYTRACING_ACCELERATION_STRUCTURE);
    g_allRoom = buffer(size.ScratchDataSizeInBytes, D3D12_HEAP_TYPE_DEFAULT);
    for (auto &i : g_instances) i = buffer(STANDS * sizeof(D3D12_RAYTRACING_INSTANCE_DESC), D3D12_HEAP_TYPE_UPLOAD, D3D12_RESOURCE_STATE_GENERIC_READ);
    g_notes = buffer(MODELS * sizeof(Cut), D3D12_HEAP_TYPE_UPLOAD, D3D12_RESOURCE_STATE_GENERIC_READ);
    if (!all || !g_allRoom || !g_instances[RING - 1] || !g_notes) return report("room for the place", E_OUTOFMEMORY);
    g_notes->Map(0, nullptr, reinterpret_cast<void **>(&g_note)); memset(g_note, 0, MODELS * sizeof(Cut));

    D3D11_BUFFER_DESC d{16, D3D11_USAGE_DEFAULT, D3D11_BIND_CONSTANT_BUFFER}; TRY(g_11->CreateBuffer(&d, nullptr, &g_where));
    auto code = compile(HOLES, "cs_5_0", "holes"); TRY(g_11->CreateComputeShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &g_keepHoles));
    code = compile(HOLES, "cs_5_0", "numbers"); TRY(g_11->CreateComputeShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &g_keepNumbers));
    D3D11_SAMPLER_DESC s{D3D11_FILTER_MIN_MAG_MIP_LINEAR, D3D11_TEXTURE_ADDRESS_WRAP, D3D11_TEXTURE_ADDRESS_WRAP, D3D11_TEXTURE_ADDRESS_WRAP}; s.MaxLOD = 99; TRY(g_11->CreateSamplerState(&s, &g_smooth));
    TRY(g_11->CreateDeferredContext(0, &g_apart));      // keeps the game's own settings apart
    g_all = all;
    return true;
}

// Makes room for what models with holes need: more as more is needed, with what is there kept where it is.
static bool leaves(ID3D11DeviceContext *context, u32 bytes) {
    if (g_cutsUsed + bytes <= g_cutsRoom) return true;
    u32 room = g_cutsRoom ? g_cutsRoom : CUTS;
    while (room < g_cutsUsed + bytes) { if (room >= MOST_CUTS) return false; room *= 2; }
    ComPtr<ID3D11Buffer> next; ComPtr<ID3D12Resource> next12; ComPtr<ID3D11UnorderedAccessView> write;
    D3D11_BUFFER_DESC d{room, D3D11_USAGE_DEFAULT, D3D11_BIND_VERTEX_BUFFER | D3D11_BIND_UNORDERED_ACCESS, 0, D3D11_RESOURCE_MISC_SHARED | D3D11_RESOURCE_MISC_BUFFER_ALLOW_RAW_VIEWS};
    D3D11_UNORDERED_ACCESS_VIEW_DESC u{DXGI_FORMAT_R32_TYPELESS, D3D11_UAV_DIMENSION_BUFFER}; u.Buffer = {0, room / 4, D3D11_BUFFER_UAV_FLAG_RAW};
    if (FAILED(g_11->CreateBuffer(&d, nullptr, &next)) || FAILED(g_12->OpenSharedHandle(shared(next.Get()), IID_PPV_ARGS(&next12))) || FAILED(g_11->CreateUnorderedAccessView(next.Get(), &u, &write))) return false;
    if (g_cutsUsed) { D3D11_BOX all{0, 0, 0, g_cutsUsed, 1, 1}; context->CopySubresourceRegion(next.Get(), 0, 0, 0, 0, g_cuts.Get(), 0, &all); }
    if (g_cuts12 && !g_broken) g_fence12->SetEventOnCompletion(2 * g_turn, nullptr);         // the card may still be reading the old one
    g_cuts = next; g_cuts12 = next12; g_cutsWrite = write; g_cutsRoom = room;
    return true;
}

// Keeps what the rays need to know where a model has holes. Without it, rays pass through the model everywhere.
static void cutOut(ID3D11DeviceContext *context, u32 index, const Drawn &d) {
    Model &m = g_models[index]; Cut c{}; bool wide = d.orderFormat == DXGI_FORMAT_R32_UINT;
    m.cut = g_changed = true; g_note[index] = c;
    if (!d.uvs || !d.holes || !d.material || d.uvStride % 4 || d.uvsAt % 4) return;
    D3D11_BUFFER_DESC b; d.uvs->GetDesc(&b);
    u32 first = d.uvsAt + d.base * d.uvStride, uvBytes = std::min(m.shape.Triangles.VertexCount * d.uvStride, b.ByteWidth > first ? b.ByteWidth - first : 0) & ~3u, orderBytes = (d.count * (wide ? 4 : 2) + 3) & ~3u;
    ComPtr<ID3D11Resource> picture; d.holes->GetResource(&picture);
    auto tile = g_tiles.find(picture.Get()); auto uvs = d.uvs == m.corners.Get() ? copied(d.uvs, first, uvBytes, true) : nullptr;
    u32 side = 256;                                 // as many points across as the picture has
    if (ComPtr<ID3D11Texture2D> flat; tile == g_tiles.end() && SUCCEEDED(picture.As(&flat))) { D3D11_TEXTURE2D_DESC p; flat->GetDesc(&p); while (side < std::max(p.Width, p.Height) && side < FINEST) side *= 2; }
    if (!uvBytes || !leaves(context, (uvs ? 0 : uvBytes) + orderBytes + 8 + (tile == g_tiles.end() ? side * side / 8 : 0))) return full("leaves");
    if (uvs) c.uvs = uvs->where;
    else {
        D3D11_BOX from{first, 0, 0, first + uvBytes, 1, 1}; context->CopySubresourceRegion(g_cuts.Get(), 0, g_cutsUsed, 0, 0, d.uvs, 0, &from);
        if (d.uvs == m.corners.Get()) g_held[d.uvs].copied.push_back({first, uvBytes, LEAVES, g_cutsUsed});
        c.uvs = g_cutsUsed; g_cutsUsed += uvBytes;
    }
    D3D11_BOX from{d.orderAt + d.start * (wide ? 4 : 2), 0, 0, 0, 1, 1}; from.right = from.left + d.count * (wide ? 4 : 2);
    context->CopySubresourceRegion(g_cuts.Get(), 0, g_cutsUsed, 0, 0, d.order, 0, &from); c.order = g_cutsUsed; g_cutsUsed += orderBytes;

    auto write = [&](ID3D11ComputeShader *with, u32 x, u32 y) {
        u32 where[4] = {g_cutsUsed, side}; g_apart->UpdateSubresource(g_where.Get(), 0, nullptr, where, 0, 0);
        g_apart->CSSetShader(with, nullptr, 0); g_apart->Dispatch(x, y, 1);
    };
    ID3D11Buffer *sent[2] = {g_where.Get(), d.material};
    g_apart->CSSetConstantBuffers(0, 2, sent); g_apart->CSSetUnorderedAccessViews(0, 1, g_cutsWrite.GetAddressOf(), nullptr);
    g_apart->CSSetShaderResources(0, 1, &d.holes); g_apart->CSSetSamplers(0, 1, g_smooth.GetAddressOf());
    write(g_keepNumbers.Get(), 1, 1); c.numbers = g_cutsUsed; g_cutsUsed += 8;
    if (tile == g_tiles.end()) {                    // the picture's holes. Models that share a picture nearly always share what counts as a hole
        write(g_keepHoles.Get(), side / 256, side / 8);
        tile = g_tiles.emplace(picture.Get(), Tile{picture, g_cutsUsed, side}).first; g_cutsUsed += side * side / 8;
    }
    ComPtr<ID3D11CommandList> commands; g_apart->FinishCommandList(FALSE, &commands); context->ExecuteCommandList(commands.Get(), TRUE);
    c.tile = tile->second.at; c.side = tile->second.side; c.stride = d.uvStride; c.wide = wide;
    g_note[index] = c;
}

// A part of one of the game's buffers, read back from the card. That makes the card catch up first, which is slow: only for the few models the wind bends, once each.
static std::vector<u8> readBack(ID3D11DeviceContext *context, ID3D11Buffer *buffer, u32 at, u32 bytes) {
    D3D11_BUFFER_DESC d; buffer->GetDesc(&d);
    if (at >= d.ByteWidth || !bytes) return {};
    bytes = std::min(bytes, d.ByteWidth - at);
    D3D11_BUFFER_DESC s{bytes, D3D11_USAGE_STAGING, 0, D3D11_CPU_ACCESS_READ}; ComPtr<ID3D11Buffer> copy; D3D11_MAPPED_SUBRESOURCE all;
    if (FAILED(g_11->CreateBuffer(&s, nullptr, &copy))) return {};
    D3D11_BOX from{at, 0, 0, at + bytes, 1, 1}; context->CopySubresourceRegion(copy.Get(), 0, 0, 0, 0, buffer, 0, &from);
    if (FAILED(context->Map(copy.Get(), 0, D3D11_MAP_READ, 0, &all))) return {};
    std::vector<u8> out(static_cast<u8 *>(all.pData), static_cast<u8 *>(all.pData) + bytes); context->Unmap(copy.Get(), 0);
    return out;
}

// Keeps what bending a model takes: its corners as the game keeps them, and how much the wind moves each.
static void waves(ID3D11DeviceContext *context, Model &m, const Drawn &d) {
    bool halves = d.cornerFormat == DXGI_FORMAT_R16G16B16A16_FLOAT, wide = d.orderFormat == DXGI_FORMAT_R32_UINT; u32 most = 0, each = halves ? 6 : 12, step = wide ? 4 : 2;
    m.still = true;                                 // unless all of it can be read
    auto order = readBack(context, d.order, d.orderAt + d.start * step, d.count * step);
    if (order.size() < size_t(d.count) * step) return;
    for (u32 k = 0; k < d.count; k++) most = std::max<u32>(most, wide ? reinterpret_cast<const u32 *>(order.data())[k] : reinterpret_cast<const uint16_t *>(order.data())[k]);
    if (most >= m.shape.Triangles.VertexCount || most >= 1u << 20) return;
    auto corners = readBack(context, d.corners, d.cornersAt + d.base * d.stride, most * d.stride + each), bends = readBack(context, d.waves, d.wavesAt + d.base * d.waveStride, most * d.waveStride + 4);
    if (corners.size() < most * d.stride + each || bends.size() < most * d.waveStride + 4) return;
    std::vector<float> rest(3 * (most + 1)); std::vector<u8> by(4 * (most + 1)); bool any = false;
    for (u32 k = 0; k <= most; k++) {
        const u8 *c = corners.data() + k * d.stride;
        for (int a = 0; a < 3; a++) rest[3 * k + a] = halves ? DirectX::PackedVector::XMConvertHalfToFloat(reinterpret_cast<const uint16_t *>(c)[a]) : reinterpret_cast<const float *>(c)[a];
        memcpy(&by[4 * k], bends.data() + k * d.waveStride, 4); any |= by[4 * k] || by[4 * k + 2];
    }
    if (!any) return;
    m.rest = std::move(rest); m.bends = std::move(by); m.still = false;
}

// Bends a model the wind bends as the game's shader does where it stands, for the rays, once the wind's numbers have stayed the same there for a few looks.
// own: the game's numbers for this stand (m_InstanceParam0): how much it bends, where in its swing it is, how much it rises.
static void bend(ID3D11DeviceContext *context, u32 index, u32 number, const Drawn &d, const float *own) {
    Model &m = g_models[index];
    if (m.rest.empty()) return;
    if (m.bent.size() < m.stands.size()) m.bent.resize(m.stands.size());
    Bent &b = m.bent[number]; float by[9] = {own[0], own[1], own[2]};
    if (b.seen == g_frameNumber) return;            // many cameras see the same in a frame
    b.seen = g_frameNumber;
    for (int r = 0; r < 3; r++) for (int c = 0; c < 3; c++) {       // the wind and what is up, as they are in the world
        by[3 + r] += static_cast<float>(g_toWorld[4 * r + c]) * d.wind[c] * d.wind[8]; by[6 + r] += static_cast<float>(g_toWorld[4 * r + c]) * d.wind[4 + c] * d.wind[9] * .05f;
    }
    bool same = true; for (int k = 0; k < 9; k++) same &= fabsf(by[k] - b.by[k]) < 1e-3f;
    if (!same) { memcpy(b.by, by, sizeof by); b.same = 0; return; }
    if (++b.same != SETTLED) return;
    const float *w = m.stands[number].world; u32 corners = static_cast<u32>(m.rest.size() / 3);
    double size = double(w[0]) * (w[5] * w[10] - w[6] * w[9]) - double(w[1]) * (w[4] * w[10] - w[6] * w[8]) + double(w[2]) * (w[4] * w[9] - w[5] * w[8]);
    if (fabs(size) < 1e-12) return;
    double back[9] = {(w[5] * w[10] - w[6] * w[9]) / size, (w[2] * w[9] - w[1] * w[10]) / size, (w[1] * w[6] - w[2] * w[5]) / size,       // from the world's directions to the model's own
                      (w[6] * w[8] - w[4] * w[10]) / size, (w[0] * w[10] - w[2] * w[8]) / size, (w[2] * w[4] - w[0] * w[6]) / size,
                      (w[4] * w[9] - w[5] * w[8]) / size, (w[1] * w[8] - w[0] * w[9]) / size, (w[0] * w[5] - w[1] * w[4]) / size};
    float wind[3], up[3];
    for (int a = 0; a < 3; a++) {
        wind[a] = static_cast<float>(back[3 * a] * by[3] + back[3 * a + 1] * by[4] + back[3 * a + 2] * by[5]); up[a] = static_cast<float>(back[3 * a] * by[6] + back[3 * a + 1] * by[7] + back[3 * a + 2] * by[8]);
    }
    std::vector<float> now(m.rest);
    for (u32 k = 0; k < corners; k++) {
        const u8 *c = &m.bends[4 * k]; float sway = c[0] / 255.f * own[0] * sinf(6.283184f * c[1] / 255.f + own[1]), rise = c[2] / 255.f * own[0] * own[2];
        for (int a = 0; a < 3; a++) now[3 * k + a] += wind[a] * sway + up[a] * rise;
    }
    if (!b.room && !reserve(12 * corners, b.shelf, b.at)) return full("shapes");
    b.room = true;
    D3D11_BOX to{b.at, 0, 0, b.at + 12 * corners, 1, 1}; context->UpdateSubresource(g_shelves[b.shelf].buffer.Get(), 0, &to, now.data(), 0, 0);
    g_bending.push_back({index, number});
}

// A model the game is drawing, standing in one place or in several. placed: for each, 24 numbers that start with where it stands as the main camera sees it.
void model(ID3D11Device *device, ID3D11DeviceContext *context, const Drawn &d, const float *camera, const float *placed, u32 copies) {
    if (!g_place || g_gone || !ready(device) || (!g_all && !start()) || !pass(camera, context)) return;
    Key key{d.corners, d.order, d.cornersAt, d.orderAt, d.start, d.count, d.base, 0};
    auto known = g_known.find(key);
    if (known == g_known.end()) {
        bool halves = d.cornerFormat == DXGI_FORMAT_R16G16B16A16_FLOAT, wide = d.orderFormat == DXGI_FORMAT_R32_UINT;
        if ((!halves && d.cornerFormat != DXGI_FORMAT_R32G32B32_FLOAT) || (!wide && d.orderFormat != DXGI_FORMAT_R16_UINT) || d.base < 0 || d.count < 3 || !d.stride) return;
        u32 most = wide ? d.limit : std::min(d.limit, (65536 + d.base) * d.stride), corners = most / d.stride, orderBytes = d.count * (wide ? 4 : 2);
        if (corners <= static_cast<u32>(d.base)) return;
        if (g_free.empty() && g_models.size() == MODELS) return full("models");
        auto copy = copied(d.corners, d.cornersAt, corners * d.stride, false); u32 shelf, at, orderShelf, orderAt; bool fresh = !copy;
        if (copy) { shelf = copy->shelf; at = copy->where; }
        else {
            if (!reserve(corners * d.stride, shelf, at)) return full("shapes");
            D3D11_BOX from{d.cornersAt, 0, 0, d.cornersAt + corners * d.stride, 1, 1}; context->CopySubresourceRegion(g_shelves[shelf].buffer.Get(), 0, at, 0, 0, d.corners, 0, &from);
        }
        if (!reserve(orderBytes, orderShelf, orderAt)) return full("shapes");
        D3D11_BOX from{d.orderAt + d.start * (wide ? 4 : 2), 0, 0, 0, 1, 1}; from.right = from.left + orderBytes;
        context->CopySubresourceRegion(g_shelves[orderShelf].buffer.Get(), 0, orderAt, 0, 0, d.order, 0, &from);

        Model m; m.key = key; m.corners = d.corners; m.order = d.order; hold(d.corners, 1); hold(d.order, 1);
        if (fresh) g_held[d.corners].copied.push_back({d.cornersAt, corners * d.stride, shelf, at});
        m.shape = {D3D12_RAYTRACING_GEOMETRY_TYPE_TRIANGLES};       // whether it is solid everywhere is said for each stand
        auto &t = m.shape.Triangles; t.IndexFormat = d.orderFormat; t.VertexFormat = d.cornerFormat; t.IndexCount = d.count; t.VertexCount = corners - d.base;
        t.IndexBuffer = g_shelves[orderShelf].buffer12->GetGPUVirtualAddress() + orderAt;
        t.VertexBuffer = {g_shelves[shelf].buffer12->GetGPUVirtualAddress() + at + d.base * d.stride, d.stride};
        u32 index = static_cast<u32>(g_models.size());
        if (g_free.empty()) g_models.push_back(std::move(m)); else { index = g_free.back(); g_free.pop_back(); g_models[index] = std::move(m); }
        known = g_known.emplace(key, index).first;
    }
    Model &m = g_models[known->second]; u8 by = g_by;
    if ((by & CASTS) && !m.asked) { m.asked = true; g_waiting.push_back(known->second); }       // a model that casts no shadow anywhere needs no structure
    if (by != SEEN && d.cut && !m.cut) cutOut(context, known->second, d);
    if (d.waves && (by & CASTS) && m.rest.empty() && !m.still) waves(context, m, d);
    for (u32 i = 0; i < copies; i++, placed += 24) {
        float world[12];
        for (int r = 0; r < 3; r++) for (int c = 0; c < 4; c++)
            world[4 * r + c] = static_cast<float>(g_toWorld[4 * r] * placed[c] + g_toWorld[4 * r + 1] * placed[4 + c] + g_toWorld[4 * r + 2] * placed[8 + c] + (c == 3 ? g_toWorld[4 * r + 3] : 0));
        // The same place comes by many times, worked out a little differently through each camera.
        float turned = 1e-4f * (1 + fabsf(world[0]) + fabsf(world[1]) + fabsf(world[2])), reach = .02f + 2e-5f * (fabsf(world[3]) + fabsf(world[7]) + fabsf(world[11]));
        auto same = [&](const Stand &s) {
            if (!s.by) return false;
            for (int k = 0; k < 12; k++) if (fabsf(s.world[k] - world[k]) > (k % 4 == 3 ? reach : turned)) return false;
            return true;
        };
        Stand *stand = nullptr;
        if (m.cells.empty()) { for (auto &s : m.stands) if (same(s)) { stand = &s; break; } }
        else {
            int from[3], to[3]; for (int a = 0; a < 3; a++) { from[a] = static_cast<int>(floorf(world[4 * a + 3] - reach)); to[a] = static_cast<int>(floorf(world[4 * a + 3] + reach)); }
            for (int x = from[0]; x <= to[0]; x++) for (int y = from[1]; y <= to[1]; y++) for (int z = from[2]; z <= to[2]; z++)
                for (auto [one, end] = m.cells.equal_range(cube(x, y, z)); one != end && !stand; ++one) if (same(m.stands[one->second])) stand = &m.stands[one->second];
        }
        if (stand) {
            if ((stand->by & by) != by) { stand->by |= by; g_changed |= (by & CASTS) != 0; }
            stand->seen = g_frameNumber; if (by & SUN_MAP) stand->sun = g_frameNumber;
            if (d.waves && (stand->by & CASTS)) bend(context, known->second, static_cast<u32>(stand - m.stands.data()), d, placed + 12);
            continue;
        }
        if (g_stands == STANDS) { full("places"); continue; }
        Stand s{{}, by, g_frameNumber, by & SUN_MAP ? g_frameNumber : 0}; memcpy(s.world, world, sizeof world);
        u32 number = static_cast<u32>(m.stands.size());
        if (m.spare.empty()) m.stands.push_back(s); else { number = m.spare.back(); m.spare.pop_back(); m.stands[number] = s; }
        g_stands++; g_changed |= (by & CASTS) != 0; g_new.push_back({known->second, number});
        if (!m.cells.empty()) m.cells.emplace(cubeOf(world), number);
        else if (m.stands.size() > 16) for (u32 k = 0; k < m.stands.size(); k++) if (m.stands[k].by) m.cells.emplace(cubeOf(m.stands[k].world), k);
        if (number < m.bent.size()) { Bent &b = m.bent[number]; b.same = b.seen = 0; b.ready = false; memset(b.by, 0, sizeof b.by); }       // what stood here before was bent another way
        if (d.waves && (by & CASTS)) bend(context, known->second, number, d, placed + 12);
    }
}

// From places as the camera sees them this frame to places in the world.
void looking(const float *camera) { memcpy(g_looking, camera + 12, sizeof g_looking); }

// Builds the structures of models that wait for one. Returns whether any were built.
static bool structures(ID3D12GraphicsCommandList4 *l) {
    u64 room = 0; u32 corners = 0; bool built = false;
    if (g_waiting.empty() && g_bending.empty()) return false;
    if (!g_room && !(g_room = buffer(ROOM, D3D12_HEAP_TYPE_DEFAULT))) { full("structures"); g_waiting.clear(); g_bending.clear(); return false; }
    g_roomUsed = g_frameNumber;
    // Builds one, where it was built before or else in new room. Returns 0 for a shape the card can't use, 2 when it has to wait for a later turn.
    auto build = [&](const D3D12_RAYTRACING_GEOMETRY_DESC &shape, D3D12_GPU_VIRTUAL_ADDRESS &structure, u64 &has) {
        D3D12_BUILD_RAYTRACING_ACCELERATION_STRUCTURE_INPUTS in{D3D12_RAYTRACING_ACCELERATION_STRUCTURE_TYPE_BOTTOM_LEVEL, D3D12_RAYTRACING_ACCELERATION_STRUCTURE_BUILD_FLAG_PREFER_FAST_TRACE, 1, D3D12_ELEMENTS_LAYOUT_ARRAY};
        in.pGeometryDescs = &shape;
        D3D12_RAYTRACING_ACCELERATION_STRUCTURE_PREBUILD_INFO size{}; g_12->GetRaytracingAccelerationStructurePrebuildInfo(&in, &size);
        u64 bytes = (size.ResultDataMaxSizeInBytes + 255) & ~255ull, scratch = (size.ScratchDataSizeInBytes + 255) & ~255ull;
        if (!bytes || bytes > BLOCK || scratch > ROOM || (structure && bytes > has)) return 0;
        if (room + scratch > ROOM) return 2;
        if (!structure) {
            if (g_blocks.empty() || g_blockUsed + bytes > BLOCK) {
                auto block = g_blocks.size() < BLOCKS ? buffer(BLOCK, D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATE_RAYTRACING_ACCELERATION_STRUCTURE) : nullptr;
                if (!block) { full("structures"); g_waiting.clear(); g_bending.clear(); return 2; }
                g_blocks.push_back(block); g_blockUsed = 0;
            }
            structure = g_blocks.back()->GetGPUVirtualAddress() + g_blockUsed; has = bytes; g_blockUsed += bytes;
        }
        D3D12_BUILD_RAYTRACING_ACCELERATION_STRUCTURE_DESC all{structure, in, 0, g_room->GetGPUVirtualAddress() + room};
        l->BuildRaytracingAccelerationStructure(&all, 0, nullptr);
        room += scratch; corners += shape.Triangles.IndexCount; built = true;
        return 1;
    };
    while (!g_waiting.empty() && corners < AT_ONCE) {
        Model &m = g_models[g_waiting.front()]; u64 has = 0;
        if (m.corners && !m.structure && build(m.shape, m.structure, has) == 2) break;      // or dropped since
        if (!g_waiting.empty()) g_waiting.pop_front();
    }
    while (!g_bending.empty() && corners < AT_ONCE) {
        auto [index, number] = g_bending.front(); Model &m = g_models[index];
        if (m.corners && number < m.bent.size() && m.bent[number].room) {       // or dropped since
            Bent &b = m.bent[number]; auto shape = m.shape; auto &t = shape.Triangles;
            t.VertexFormat = DXGI_FORMAT_R32G32B32_FLOAT; t.VertexCount = static_cast<u32>(m.rest.size() / 3); t.VertexBuffer = {g_shelves[b.shelf].buffer12->GetGPUVirtualAddress() + b.at, 12};
            int done = build(shape, b.structure, b.bytes);
            if (done == 2) break;
            b.ready = done == 1;
        }
        if (!g_bending.empty()) g_bending.pop_front();
    }
    if (built) { D3D12_RESOURCE_BARRIER ready{D3D12_RESOURCE_BARRIER_TYPE_UAV}; l->ResourceBarrier(1, &ready); }
    return built;
}

// Gives the rays of this turn of the card the place as a whole, and tells them where the world is. first: of the three things rays.hlsl reads about the place.
void place(ID3D12GraphicsCommandList4 *l, u64 turn, Frame &frame, u32 first) {
    frame.place = 0; frame.tick = g_frameNumber; memcpy(frame.toWorld, g_looking, sizeof g_looking);
    if (g_place && !g_gone && g_all) {
        if (structures(l)) g_changed = true;
        if (std::exchange(g_changed, false)) {
            g_ring = (g_ring + 1) % RING;
            g_fence12->SetEventOnCompletion(2 * g_instancesUsed[g_ring], nullptr);       // the card may still be reading it
            g_instancesUsed[g_ring] = turn;
            D3D12_RAYTRACING_INSTANCE_DESC *all; g_instances[g_ring]->Map(0, nullptr, reinterpret_cast<void **>(&all));
            u32 count = 0;
            for (u32 i = 0; i < g_models.size(); i++) if (auto &m = g_models[i]; m.structure) for (u32 k = 0; k < m.stands.size(); k++) if (auto &s = m.stands[k]; s.by & CASTS) {
                D3D12_RAYTRACING_INSTANCE_DESC one{}; memcpy(one.Transform, s.world, sizeof s.world);
                one.InstanceID = i; one.InstanceMask = s.by; one.AccelerationStructure = k < m.bent.size() && m.bent[k].ready ? m.bent[k].structure : m.structure;
                one.Flags = D3D12_RAYTRACING_INSTANCE_FLAG_TRIANGLE_CULL_DISABLE | (m.cut ? 0 : D3D12_RAYTRACING_INSTANCE_FLAG_FORCE_OPAQUE);
                all[count++] = one;                 // written whole: reading back what was written there is slow
            }
            g_instances[g_ring]->Unmap(0, nullptr);
            if (count) {
                D3D12_BUILD_RAYTRACING_ACCELERATION_STRUCTURE_DESC build{g_all->GetGPUVirtualAddress(), {D3D12_RAYTRACING_ACCELERATION_STRUCTURE_TYPE_TOP_LEVEL, D3D12_RAYTRACING_ACCELERATION_STRUCTURE_BUILD_FLAG_PREFER_FAST_TRACE, count, D3D12_ELEMENTS_LAYOUT_ARRAY},
                                                                         0, g_allRoom->GetGPUVirtualAddress()};
                build.Inputs.InstanceDescs = g_instances[g_ring]->GetGPUVirtualAddress();
                l->BuildRaytracingAccelerationStructure(&build, 0, nullptr);
                D3D12_RESOURCE_BARRIER ready{D3D12_RESOURCE_BARRIER_TYPE_UAV}; l->ResourceBarrier(1, &ready);
            }
            g_standing = count;
        }
        frame.place = g_using && g_standing;
    }
    // Rays that never look at the place still need something there.
    l->SetComputeRootShaderResourceView(first, frame.place ? g_all->GetGPUVirtualAddress() : g_whole->GetGPUVirtualAddress());
    l->SetComputeRootShaderResourceView(first + 1, (g_cuts12 ? g_cuts12 : g_corners12)->GetGPUVirtualAddress());
    l->SetComputeRootShaderResourceView(first + 2, (g_notes ? g_notes : g_corners12)->GetGPUVirtualAddress());
}

bool placed() { return g_using; }
void elsewhere() { g_gone = true; }
void arriving() { g_fresh = 4 * FRESH; }           // the game draws some shadow maps only once, while it loads a place

static void drop(u32 index) {
    Model &m = g_models[index];
    hold(m.corners.Get(), -1); hold(m.order.Get(), -1); g_known.erase(m.key);
    g_stands -= static_cast<u32>(std::ranges::count_if(m.stands, [](const Stand &s) { return s.by != 0; }));
    m = {}; g_note[index] = {}; g_free.push_back(index); g_changed = true; g_dropped++;
}

// How much of the place is held, in words.
static std::string count() {
    u32 models = 0, built = 0, stands[4]{}, bent = 0; u64 corners = 0, standing = 0, shelves = 0, blocks = g_blocks.empty() ? 0 : (g_blocks.size() - 1) * u64(BLOCK) + g_blockUsed;
    for (auto &m : g_models) if (m.corners) {
        models++; built += m.structure != 0; corners += m.shape.Triangles.IndexCount;
        for (u32 k = 0; k < m.bent.size(); k++) bent += m.bent[k].ready && m.stands[k].by;
        for (auto &s : m.stands) if (s.by) { stands[s.by & SUN_MAP ? 0 : s.by & LAMP_MAP ? 1 : 2]++; stands[3] += m.cut; standing += m.shape.Triangles.IndexCount; }
    }
    for (auto &s : g_shelves) shelves += s.used;
    char text[400]; wsprintfA(text, "models=%u built=%u corners=%u places=%u sun=%u lampOnly=%u seenOnly=%u cut=%u standing=%u cornersStanding=%u shapesKB=%u structuresKB=%u leavesKB=%u pictures=%u dropped=%u moved=%u bent=%u left=%u", models, built, static_cast<u32>(corners), g_stands, stands[0], stands[1], stands[2], stands[3],
                              g_standing, static_cast<u32>(std::min<u64>(standing, ~0u)), static_cast<u32>(shelves >> 10), static_cast<u32>(blocks >> 10), g_cutsUsed >> 10, static_cast<u32>(g_tiles.size()), g_dropped, g_moved, bent, g_left);
    return text;
}

std::string held() { std::lock_guard l(g_countLock); return g_count; }

// After each frame.
void sceneryFrame(bool wanted) {
    if (g_place != wanted) g_gone = true;
    g_place = wanted;
    if (!(g_frameNumber % 16)) { auto text = count(); std::lock_guard l(g_countLock); g_count = text; }
    if (g_gone) {                                   // nothing of the old place is kept
        if (!g_broken && g_fence12) g_fence12->SetEventOnCompletion(2 * g_turn, nullptr);       // the card may still be using it
        g_models.clear(); g_free.clear(); g_known.clear(); g_waiting.clear(); g_bending.clear(); g_held.clear(); g_new.clear(); g_shelves.clear(); g_blocks.clear(); g_tiles.clear();
        g_blockUsed = 0; g_stands = g_standing = g_checked = g_cutsUsed = g_dropped = g_moved = g_left = g_sunMoved = g_swept = 0; memset(g_maps, 0, sizeof g_maps); g_full = g_changed = g_using = false; memset(g_camera, 0, sizeof g_camera); g_pass = 0;
        g_moving.reset(); g_fresh = 4 * FRESH; memset(g_met, 0, sizeof g_met);
        if (!wanted) {                              // nothing is held while the place is not wanted
            g_all = g_allRoom = g_room = g_notes = g_cuts12 = nullptr; for (auto &i : g_instances) i = nullptr;
            g_cuts = nullptr; g_cutsWrite = nullptr; g_note = nullptr; g_cutsRoom = 0;
        }
        g_gone = false; g_frameNumber++;
        return;
    }
    g_using = g_place && g_standing; if (g_fresh) g_fresh--;
    if (g_room && g_frameNumber - g_roomUsed > IDLE) g_room = nullptr;         // long done on the card
    // What moves is drawn in a new place each frame: its last place goes.
    for (auto [model, number] : g_new) {
        Model &m = g_models[model]; if (number >= m.stands.size() || !m.stands[number].by) continue;
        Stand &now = m.stands[number];
        for (u32 k = 0; k < m.stands.size(); k++) if (Stand &was = m.stands[k]; was.by && was.seen < g_frameNumber && was.seen + 2 * EVERY >= g_frameNumber
            && fabsf(was.world[3] - now.world[3]) < MOVED && fabsf(was.world[7] - now.world[7]) < MOVED && fabsf(was.world[11] - now.world[11]) < MOVED) {
            for (auto [one, end] = m.cells.equal_range(cubeOf(was.world)); one != end; ++one) if (one->second == k) { m.cells.erase(one); break; }
            g_changed |= ((now.by | was.by) & CASTS) != 0; now.by |= was.by; now.sun = std::max(now.sun, was.sun); was.by = 0; m.spare.push_back(k); g_stands--; g_moved++; g_moving.set(numberOf(m.key.count, m.key.start, m.key.base) & 4095);
        }
    }
    g_new.clear(); g_frameNumber++;
    // What the game has let go of is no longer there. A few models are looked at each frame.
    for (u32 i = 0; i < 64 && g_checked < g_models.size(); i++, g_checked++) if (Model &m = g_models[g_checked]; m.corners) {
        auto alone = [](ID3D11Buffer *b) { b->AddRef(); return b->Release() <= g_held[b].times; };
        if (alone(m.corners.Get()) || alone(m.order.Get())) drop(g_checked);
    }
    if (g_checked >= g_models.size()) g_checked = 0;
    // The sun's maps are drawn in every frame: once they have looked at the place the same way for a few looks at each model, what they did not draw is gone, has moved far,
    // or has given way to a coarser or finer model of itself. It stops casting the sun's shadows, as in the game. A lamp's maps are drawn once only, so its shadows stay.
    if (g_fresh || g_swept == g_sunMoved || g_frameNumber <= g_sunMoved + 3 * EVERY + 2) return;
    g_swept = g_sunMoved;
    for (Model &m : g_models) if (m.corners) for (u32 k = 0; k < m.stands.size(); k++) if (Stand &s = m.stands[k]; (s.by & SUN_MAP) && s.sun < g_sunMoved) {
        s.by &= ~SUN_MAP; g_changed = true; g_left++;
        if (s.by) continue;
        for (auto [one, end] = m.cells.equal_range(cubeOf(s.world)); one != end; ++one) if (one->second == k) { m.cells.erase(one); break; }
        m.spare.push_back(k); g_stands--;
    }
}

}
