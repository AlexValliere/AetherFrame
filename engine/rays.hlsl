// What each point of the character reflects of the character. Runs on the card's ray tracing cores.
struct Corner { float3 place, normal; float2 uv; };
struct Light { float3 place; float fade; float3 direction; float inner; float3 colour; float outer; float shadow, scenery; float2 unused; float4 inside[3]; };     // the sun has no fade. shadow, scenery: how much of the character's shadow and of the place's the game's own light has

RaytracingAccelerationStructure Body : register(t0);
StructuredBuffer<Corner> Corners : register(t1);
Texture2D<float> Depths : register(t2);
Texture2D<float4> Normals : register(t3);           // and how rough the surface is
Texture2D<float4> Colours : register(t4);           // a tile for each piece of the character
Texture2D<float4> Surfaces : register(t5);          // the same
Texture2D<float4> Around : register(t6);            // the surroundings, as seen by the camera
RaytracingAccelerationStructure Place : register(t9);       // the place around the character, as it stands in the world
struct Cut { uint order, uvs, stride, tile, numbers, wide, side; };       // a model of the place with holes cut by a picture, as in scenery.cpp
ByteAddressBuffer CutData : register(t10);          // for such models: which corners make each triangle, where each corner is on the picture, and where the picture is solid
StructuredBuffer<Cut> Cuts : register(t11);         // by the model's number
RWTexture2D<float4> Found : register(u0);
SamplerState Smooth : register(s0);
cbuffer Frame : register(b0) {
    float4 Ambient[3]; float3 AmbientColour; uint Lights;
    Light Light_[64];
    uint4 First[64];                                // each piece's first corner, and whether it is a garment (top bit) or see-through (next)
    row_major float3x4 ToWorld; uint Placed, Tick; float Narrow, Unused_; float3 Eye; float Unused2; float4 Glass;       // from places as the camera sees them to places in the world, whether rays can hit the place there (2: its shadows on the place are wanted too), the frame's number, and how much of its width the sun keeps for the place's shadows. Eye: from where the character is seen, at 0 but for a mirror. Glass: a wall mirror of the place
}

cbuffer Camera : register(b1) {                     // the one under the water sees the character from elsewhere
    row_major float4x4 FromPicture; row_major float3x4 ToGame;      // ToGame: to places as the game's camera sees them
}

static const uint TILES = 8, TILE = 512, RAYS = 8, BOUNCES = 3;
static const float PI = 3.14159265, ROUGH = .6;     // rougher surfaces reflect nothing sharp enough to see
static const uint SUN_MAP = 1, SEEN = 2, LAMP_MAP = 4;      // what saw each part of the place, as in rays.h
static const float FAR = 10000, LAMP = .3;          // LAMP: a lamp's light starts this far from its middle, outside its own housing

Corner corner(uint piece, uint triangle_, float2 b) {
    uint i = (First[piece / 4][piece % 4] & 0x3FFFFFFF) + 3 * triangle_;
    Corner x = Corners[i], y = Corners[i + 1], z = Corners[i + 2], o;
    float a = 1 - b.x - b.y;
    o.place = x.place * a + y.place * b.x + z.place * b.y;
    o.normal = x.normal * a + y.normal * b.x + z.normal * b.y;
    o.uv = x.uv * a + y.uv * b.x + z.uv * b.y;
    o.uv -= floor((x.uv + y.uv + z.uv) / 3);
    return o;
}

int3 texel(uint piece, float2 uv) { return int3(clamp(uv * TILE, .5, TILE - .5) + TILE * float2(piece % TILES, piece / TILES), 0); }

// The surroundings as the game shows them in a surface: the rougher it is, the more blurred.
float3 around(float3 d, float rough) {
    float2 uv = float2(atan2(d.x, -d.z) / (2 * PI) + .5, clamp(acos(clamp(d.y, -1, 1)) / PI, .002, .998));
    float blur = 6 * (1 - (1 - rough) * (1 - rough)); int level = min((int)blur, 5);
    return lerp(Around.SampleLevel(Smooth, float2(uv.x, (uv.y + level) / 7), 0).rgb, Around.SampleLevel(Smooth, float2(uv.x, (uv.y + level + 1) / 7), 0).rgb, blur - level);
}

static float Luck;                                  // a see-through piece stops as many rays as it is opaque

bool hit(inout RayQuery<RAY_FLAG_NONE> q, RayDesc r, uint flags, bool light = false) {
    q.TraceRayInline(Body, flags, 0xFF, r);
    while (q.Proceed()) {                           // pieces have holes, as between hairs
        uint piece = q.CandidateGeometryIndex(), triangle_ = q.CandidatePrimitiveIndex();
        if (light && First[piece / 4][piece % 4] & 0x40000000) continue;       // the game draws hair twice, also solid
        float4 colour = Colours.Load(texel(piece, corner(piece, triangle_, q.CandidateTriangleBarycentrics()).uv));
        if (First[piece / 4][piece % 4] & 0x40000000 ? colour.a > frac(Luck + triangle_ * .61803399) : any(colour)) q.CommitNonOpaqueTriangleHit();
    }
    return q.CommittedStatus() == COMMITTED_TRIANGLE_HIT;
}

// Whether a model with holes, as leaves have, is solid where a ray meets it. As the game decides it for its shadow maps.
bool solid(uint model, uint triangle_, float2 b) {
    Cut c = Cuts[model];
    if (!c.stride) return false;                    // nothing is known of it
    float3 share = float3(1 - b.x - b.y, b); float2 uv = 0;
    for (uint k = 0; k < 3; k++) {
        uint at = c.order + (3 * triangle_ + k) * (c.wide ? 4 : 2), i = CutData.Load(at & ~3);
        if (!c.wide) i = (i >> (8 * (at & 2))) & 0xFFFF;
        uint v = CutData.Load(c.uvs + i * c.stride);
        uv += share[k] * f16tof32(uint2(v, v >> 16) & 0xFFFF);
    }
    float2 repeats = asfloat(CutData.Load2(c.numbers));        // how often the picture repeats over the model
    uint2 p = min((uint2)(frac(uv * repeats) * c.side), c.side - 1); uint point_ = p.y * c.side + p.x;     // one bit for each point of the picture
    return CutData.Load(c.tile + (point_ >> 5 << 2)) >> (point_ & 31) & 1;
}

static float Through = 0;                           // a ray that starts on a leaf passes what has holes this near: a leaf does not shade itself, as the game shows it lit from both sides

// Whether the place stops a ray towards a light. Only what the game lets cast shadows does: for the sun what its shadow maps saw, which is less than what the lamps' saw.
bool stopped(float3 from, float3 to, float far, bool lamp) {
    if (!Placed || far <= 0) return false;
    RayDesc r = { mul(ToWorld, float4(from, 1)), 0, mul((float3x3)ToWorld, to), far };
    RayQuery<RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH> q;
    q.TraceRayInline(Place, 0, lamp ? SUN_MAP | LAMP_MAP : SUN_MAP, r);
    while (q.Proceed()) if (q.CandidateTriangleRayT() > Through && solid(q.CandidateInstanceID(), q.CandidatePrimitiveIndex(), q.CandidateTriangleBarycentrics())) q.CommitNonOpaqueTriangleHit();
    return q.CommittedStatus() == COMMITTED_TRIANGLE_HIT;
}

// The game lets a lamp light a box only, whatever its reach.
bool reaches(Light l, float3 place) {
    float4 p = float4(place, 1);
    return all(abs(float3(dot(l.inside[0], p), dot(l.inside[1], p), dot(l.inside[2], p))) <= 1);
}

float3 lit(float3 place, float3 n, float3 albedo) {
    float3 ambient = 0, sum = 0;
    for (int k = 0; k < 3; k++) ambient[k] = saturate(dot(float4(n, 1), Ambient[k]));
    for (uint i = 0; i < Lights; i++) {
        Light l = Light_[i]; float3 to = l.fade > 0 ? l.place - place : l.direction; float far = length(to); to /= far;
        if (!reaches(l, place)) continue;
        float facing = saturate(dot(n, to));
        if (l.fade > 0) {                           // close to how the game's lamps fade
            facing *= saturate((1 - smoothstep(.48, 1, far * far * l.fade)) / (far * far));
            if (l.inner > l.outer) facing *= saturate((-dot(to, l.direction) - l.outer) / (l.inner - l.outer));
        }
        if (facing <= 0 || stopped(place + n * .004, to, l.fade > 0 ? far - LAMP : FAR, l.fade > 0)) continue;
        RayDesc r = { place + n * .004, 0, to, l.fade > 0 ? min(far, 4) : 4 }; RayQuery<RAY_FLAG_NONE> q;      // also for a light without shadows in the game: it would light what is under the clothes and inside a button
        if (hit(q, r, RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH, true)) continue;
        sum += facing * l.colour;
    }
    return albedo * (sum + .6 * ambient * AmbientColour);
}

// What comes along a ray that starts on the character. False if it leaves without meeting them again.
bool follow(RayDesc r, out float3 light) {
    float3 share = 1; float rough = 0; light = 0;
    for (uint i = 0; i < BOUNCES; i++) {
        RayQuery<RAY_FLAG_NONE> q;
        if (!hit(q, r, 0)) { light += share * around(r.Direction, rough); return i > 0; }
        uint piece = q.CommittedGeometryIndex();
        Corner c = corner(piece, q.CommittedPrimitiveIndex(), q.CommittedTriangleBarycentrics());
        float3 n = normalize(c.normal); n = dot(n, r.Direction) > 0 ? -n : n;
        float3 colour = Colours.Load(texel(piece, c.uv)).rgb; colour *= colour;
        float4 s = Surfaces.Load(texel(piece, c.uv)); float metal = First[piece / 4][piece % 4] >> 31 ? s.z : 0; rough = s.y;
        light += share * lit(c.place, n, colour * (1 - metal));
        float3 shine = lerp(.04, colour, metal);
        share *= shine + (max(1 - rough, shine) - shine) * pow(1 - saturate(-dot(n, r.Direction)), 5);
        r.Direction = reflect(r.Direction, n); r.Origin = c.place + n * .002; r.TMin = .004;
        if (rough > ROUGH) break;
    }
    light += share * around(r.Direction, rough);
    return true;
}

[numthreads(8, 8, 1)]
void main(uint2 p : SV_DispatchThreadID) {
    float4 facing = Normals[p], o = 0; float rough = facing.w;
    if (rough < ROUGH) {
        uint w, h; Depths.GetDimensions(w, h);
        float4 seen = mul(FromPicture, float4((p + .5) / float2(w, h) * float2(2, -2) + float2(-1, 1), Depths[p], 1));
        float3 at = mul(ToGame, float4(seen.xyz / seen.w, 1)), view = normalize(at - mul(ToGame, float4(0, 0, 0, 1))), n = normalize(mul((float3x3)ToGame, facing.xyz));
        float3 t = normalize(cross(n, abs(n.y) < .9 ? float3(0, 1, 0) : float3(1, 0, 0))), b = cross(n, t);
        float turn = frac(52.9829189 * frac(dot(float2(p), float2(.06711056, .00583715))));       // differs between neighbours
        for (uint i = 0; i < RAYS; i++) {
            float2 u = frac(float2((i + turn) / RAYS, turn + i * .61803399));
            float a = rough * rough, c = sqrt((1 - u.x) / (1 + (a * a - 1) * u.x)), s = sqrt(1 - c * c);       // a rough surface is many small mirrors
            float3 m = (t * cos(2 * PI * u.y) + b * sin(2 * PI * u.y)) * s + n * c, d = reflect(view, m);
            if (dot(d, n) <= 0) continue;
            RayDesc r = { at + n * .002, .004, d, 4 }; float3 light; Luck = turn + i * .75487767;
            if (follow(r, light)) o += float4(light, 1);
        }
        o.rgb = o.w > 0 ? sqrt(o.rgb / o.w) : 0;                                                // as the game stores its surroundings
        o.w *= smoothstep(ROUGH, ROUGH - .2, rough) / RAYS;
    }
    Found[p] = o;
}
