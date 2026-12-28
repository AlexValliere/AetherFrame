// Poses, draws and lights separate hairs. Places are as seen by the camera.
struct Point { uint triangle_, where, off, more, look; };  // as in hair.h
struct Placed { float3 place; uint look, normal; };
struct Light { float3 place; float fade; float3 direction; float inner; float3 colour; float outer; float shadow; float3 unused; float4 inside[3]; };     // as in rays.h

static const uint POINTS = 24, SHADOWS = 4;

cbuffer Camera : register(b0) { row_major float3x4 View, InvView; row_major float4x4 ViewProj, InvViewProj, InvProj, Proj; }
cbuffer Frame : register(b1) {
    float4 Ambient[3]; float3 AmbientColour; uint Lights;
    Light Light_[64];
    float Width, Pixel; uint Hairs, Seen;                   // a hair's width, and a pixel's at one metre. Seen: by which light, or by the camera
    float Lamp, Gloss, Dry, Unused;                         // the game's, over the camera. How much stronger the shine is than natural hair's, or how much softer as when just washed: 0 to 1
    row_major float3x4 There; float3 Eye;                   // from places as seen by the camera to places as seen by a mirror's, and where that one is
};
cbuffer Customize : register(b2) { float4 Skin, SkinShine, Lips, Main, HairShine, Streaks; }
float3 there(float3 place) { return mul(There, float4(place, 1)); }

// The game lets a lamp light a box only, whatever its reach.
bool reaches(Light l, float3 place) {
    float4 p = float4(place, 1);
    return all(abs(float3(dot(l.inside[0], p), dot(l.inside[1], p), dot(l.inside[2], p))) <= 1);
}

// ---- posing -------------------------------------------------------------------------------

struct Vertex { float3 place : POSITION; float4 colour : COLOR0; float4 mark : COLOR1; };        // starts as the game's
float4 mark(Vertex v) : MARK { return v.mark; }             // fur has no alpha

StructuredBuffer<Point> Grown : register(t0);
Buffer<float4> Corners : register(t1);                      // two for each corner: place, normal, where on the pictures
RWStructuredBuffer<Placed> Out : register(u0);

float random(uint n) { n = (n << 13) ^ n; n = n * (n * n * 15731 + 789221) + 1376312589; return (n & 0x7FFFFFFF) / 2147483648.; }

[numthreads(64, 1, 1)]
void pose(uint hair : SV_DispatchThreadID) {
    if (hair >= Hairs) return;
    float3 places[POINTS], normals[POINTS]; uint looks[POINTS], j, stray = 0;
    for (j = 0; j < POINTS; j++) {
        Point p = Grown[hair * POINTS + j]; looks[j] = p.look; stray = p.more >> 16;
        float2 w = float2(p.where & 0xFFFF, p.where >> 16) / 65535; float3 share = float3(1 - w.x - w.y, w);
        float3 place[3], normal[3], flat_ = 0, n = 0, round_ = 0; uint i;
        for (i = 0; i < 3; i++) {
            uint at = 2 * (3 * p.triangle_ + i); float4 x = Corners[at], y = Corners[at + 1];
            place[i] = x.xyz; normal[i] = normalize(float3(x.w, y.xy));
            flat_ += share[i] * place[i]; n += share[i] * normal[i];
        }
        for (i = 0; i < 3; i++) round_ -= share[i] * dot(flat_ - place[i], normal[i]) * normal[i];       // rounds the triangles off
        float3 up = normalize(n), first = place[1] - place[0], off = float3((int)(p.off << 16) >> 16, (int)p.off >> 16, (int)(p.more << 16) >> 16) / 50000.;
        first = normalize(first - up * dot(first, up));
        normals[j] = up; places[j] = flat_ + round_ * min(.75, .0008 / (length(round_) + 1e-6)) + first * off.x + cross(up, first) * off.y + up * off.z;
    }
    for (j = 0; j < POINTS; j++) {
        uint before = max(j, 1) - 1, after = min(j + 1, POINTS - 1);
        Placed o; o.look = looks[j];
        o.place = (places[before] + 2 * places[j] + places[after]) / 4;
        if (j == 0 || j == POINTS - 1) o.place = places[j];
        uint3 n = (normals[j] * .5 + .5) * 1023 + .5; o.normal = n.x | n.y << 10 | n.z << 20 | stray << 30;
        Out[hair * POINTS + j] = o;
    }
}

RWBuffer<float4> Around : register(u1);                     // the middle of the hair and how far it reaches. Then the lights that cast shadows on it: where, and which.
StructuredBuffer<Placed> Posed : register(t2);

[numthreads(1, 1, 1)]
void bounds() {
    float3 low = 1e6, high = -1e6;
    for (uint i = 0; i < 1000; i++) { float3 p = Posed[(uint)(i * (Hairs / 1000.)) * POINTS + i % POINTS].place; low = min(low, p); high = max(high, p); }
    float3 middle = (low + high) / 2; float best[SHADOWS]; uint s;
    for (s = 0; s < SHADOWS; s++) { best[s] = 0; Around[1 + s] = float4(0, 1, 0, -1); }
    for (uint k = 0; k < Lights; k++) {                     // the brightest
        Light l = Light_[k]; float3 to = l.fade > 0 ? l.place - middle : l.direction; float far = length(to), bright = reaches(l, middle) ? dot(l.colour, 1) / (l.fade > 0 ? far * far : 1) : 0, dimmest = 1e6; uint at = 0;
        for (s = 0; s < SHADOWS; s++) if (best[s] < dimmest) { dimmest = best[s]; at = s; }
        if (bright > dimmest) { best[at] = bright; Around[1 + at] = float4(to / far, k); }
    }
    Around[0] = float4(middle, length(high - low) / 2 + .05);
}

// ---- drawing ------------------------------------------------------------------------------

StructuredBuffer<Placed> Hair : register(t0);
Texture2DArray<float> Shadow : register(t1);
Buffer<float4> Middle : register(t2);                       // as Around above
SamplerState Smooth : register(s0);

float4 seen(uint s, float3 place) {                         // by a light, from far away
    float3 z = Middle[1 + s].xyz, x = normalize(cross(z, abs(z.y) < .9 ? float3(0, 1, 0) : float3(1, 0, 0))), p = place - Middle[0].xyz;
    return float4(dot(p, x) / Middle[0].w, dot(p, cross(z, x)) / Middle[0].w, .5 - dot(p, z) / Middle[0].w / 4, 1);
}

struct Body {                                               // as the game's shaders leave it
    float4 at : SV_Position; float4 c0 : COLOR0; float4 t0 : TEXCOORD0; float3 t1 : TEXCOORD1; float3 t2 : TEXCOORD2; float3 t3 : TEXCOORD3;
    float4 t4 : TEXCOORD4; float4 t5 : TEXCOORD5; float4 t6 : TEXCOORD6; float4 t7 : TEXCOORD7; float4 c1 : COLOR1;
};
struct Dark { float4 at : SV_Position; uint s : SV_RenderTargetArrayIndex; };
[maxvertexcount(3 * SHADOWS)]
void body(triangle Body c[3], inout TriangleStream<Dark> o) {        // what the rest of the character hides from each light
    for (uint s = 0; s < SHADOWS; s++) {
        for (uint i = 0; i < 3; i++) { Dark d = { seen(s, c[i].t4.xyz), s }; o.Append(d); }
        o.RestartStrip();
    }
}

struct Kept { float3 place : PLACE; };
[maxvertexcount(3)]
void solid(triangle Body c[3], inout TriangleStream<Kept> o) {       // where the rest of the character is, for a new haircut
    for (uint i = 0; i < 3; i++) { Kept k = { c[i].t4.xyz }; o.Append(k); }
}

struct Thread { float4 at : SV_Position; float3 place : PLACE; float3 along : ALONG; float share : SHARE; float3 look : LOOK; float3 normal : NORMAL; nointerpolation float own : OWN; };

Thread thread(uint id : SV_VertexID) {
    uint hair = id / (2 * POINTS), k = id / 2 % POINTS, first = hair * POINTS;
    Placed p = Hair[first + k];
    Thread o;
    o.place = p.place; o.along = normalize(Hair[first + min(k + 1, POINTS - 1)].place - Hair[first + max(k, 1) - 1].place);
    bool light = Seen < SHADOWS;
    float3 to = light ? Middle[1 + Seen].xyz : normalize(Eye - p.place);
    float far = k / (POINTS - 1.), width = Width * (p.look >> 24) / 255 * (1 - .8 * pow(far, 3)) * smoothstep(-.03, .06, far), least = light ? Middle[0].w / 1024 : -.5 * there(p.place).z * Pixel, wide = max(width, least);
    o.share = width / wide;                                 // thinner than a pixel: covers part of it
    o.place += normalize(cross(o.along, to)) * wide * ((id & 1) - .5);
    o.at = light ? seen(Seen, o.place) : mul(Proj, float4(there(o.place), 1));
    o.own = random(hair * 7 + 5);
    o.normal = float3(p.normal & 1023, p.normal >> 10 & 1023, p.normal >> 20 & 1023) / 511.5 - 1;
    if (light && p.normal >> 30) o.at = float4(0, 0, 2, 1);                 // a hair alone casts no shadow to speak of
    o.look = float3(p.look & 0xFF, p.look >> 8 & 0xFF, p.look >> 16 & 0xFF) / 255;
    return o;
}

uint covered(Thread t) {
    float n = t.share * 8 + random((uint)t.at.x * 7 + (uint)t.at.y * 1031 + (uint)(t.own * 65536));
    uint mask = (1u << min((uint)n, 8)) - 1, turn = (uint)(t.own * 8) & 7;
    return ((mask << turn) | (mask >> (8 - turn))) & 255;
}

void shade(Thread t, out uint mask : SV_Coverage) { mask = covered(t); }

float lobe(float x, float width) { return exp(-.5 * x * x / (width * width)) / (2.5066 * width); }
float bounce(float c) { return .0465 + .9535 * pow(saturate(1 - c), 5); }

// A hair is a see-through cylinder: light bounces off it, goes through it, or bounces off its far side (Marschner 2003, d'Eon 2011, Karis 2016).
// What other hairs scatter comes last.
float3 reflected(float3 along, float3 normal, float3 to, float3 eye, float3 dye, float lit, float rough) {
    const float TILT = .035;
    float sl = dot(along, to), se = dot(along, eye), facing = dot(to, eye);
    float deep = cos(.5 * abs(asin(clamp(se, -1, 1)) - asin(clamp(sl, -1, 1))));
    float3 l = to - sl * along, e = eye - se * along;
    float turn = dot(l, e) / sqrt(dot(l, l) * dot(e, e) + 1e-4), half_ = sqrt(saturate(.5 + .5 * turn)), wide = rough * rough;

    float3 sum = lobe(sl + se + 2 * TILT * half_ * sqrt(saturate(1 - se * se)) * 2, wide * 1.4142 * max(half_, .1)) * lerp(.17, .25, Gloss) * (1 - .35 * Dry) * half_ * bounce(max(lerp(.5, .35, Gloss) + .1 * Dry, sqrt(saturate(.5 + .5 * facing))));       // a hair is too rough to mirror a light behind it as glass would
    float a = 1 / (1.19 / deep + .36 * deep), h = half_ * (1 + a * (.6 - .8 * turn)), f = bounce(deep * sqrt(saturate(1 - h * h)));
    sum += lobe(sl + se - TILT, wide) * exp(-3.65 * turn - 3.98) * (1 - f) * (1 - f) * pow(dye, .5 * sqrt(saturate(1 - h * a * h * a)) / deep) * lit;
    f = bounce(deep * .5);
    sum += lobe(sl + se - 4 * TILT, wide * 2) * exp(17 * turn - 16.78) * (1 - f) * (1 - f) * f * pow(dye, .8 / deep);

    float soft = lerp(.2, 1, saturate((dot(normal, to) + .3) / 1.3)), bright = max(dot(dye, float3(.3, .59, .11)), 1e-4);
    return 3.14159 * sum * lit + dye * soft * (1 + .25 * Dry) * lerp(1, 1 - abs(sl), .15) * pow(dye / bright, .5 - .5 * lit) * lit;       // clean hair is looser, so more light gets from hair to hair
}

float lit(uint s, float3 place) {                           // how much of the light gets there through the other hairs
    float4 at = seen(s, place); float2 uv = at.xy * float2(.5, -.5) + .5; float sum = 0;
    for (uint k = 0; k < 8; k++) {
        float2 off = float2(cos(k * 2.4), sin(k * 2.4)) * sqrt(k + .5) * .0002 / Middle[0].w;
        float deep = max(0, (at.z - Shadow.SampleLevel(Smooth, float3(uv + off, s), 0)) * 4 * Middle[0].w - .0003);     // in metres
        sum += .7 * exp(-deep * 500) + .2 * exp(-deep * 60) + .1 * exp(-deep * 8);      // some of it gets far, from hair to hair
    }
    return sum / 8;
}

float4 shown(float3 place, float3 along, float3 normal, float3 look, float own) {
    normal = normalize(normal - dot(normal, along) * along + 1e-6);
    float3 eye = normalize(Eye - place), sum = 0, dye = saturate(lerp(Main.rgb, Streaks.rgb, look.y)) * .35 * lerp(.5, 1.5, own) * lerp(.65 + .15 * Dry, 1.35 - .15 * Dry, frac(look.z * 157.6)) + 1e-4;       // clean hairs don't stick together, so a wisp stands out less
    for (uint i = 0; i < Lights; i++) {
        Light l = Light_[i]; float3 to = l.fade > 0 ? l.place - place : l.direction; float far = length(to), strength = 1, open = .3; to /= far;
        if (l.fade > 0) {                                   // close to how the game's lamps fade
            strength = saturate((1 - smoothstep(.48, 1, far * far * l.fade)) / (far * far));
            if (l.inner > l.outer) strength *= saturate((-dot(to, l.direction) - l.outer) / (l.inner - l.outer));
        }
        if (strength <= 0 || !reaches(l, place)) continue;
        for (uint s = 0; s < SHADOWS; s++) if ((int)Middle[1 + s].w == (int)i) open = lit(s, place);
        sum += reflected(along, normal, to, eye, dye, open, lerp(.26, .28, Gloss) + .14 * Dry) * strength * l.colour;
    }
    sum += reflected(along, normal, normalize(float3(0, .2, 0) - place), eye, dye, lerp(.5, 1, look.x), lerp(.6, .28, Gloss)) * Lamp;       // a wide, soft lamp: so is its shine
    float3 around; for (uint c = 0; c < 3; c++) around[c] = saturate(dot(float4(normal, 1), Ambient[c]));
    return float4(sum + dye * .6 * around * AmbientColour * lerp(.4, 1.6, look.x), 1);
}

float4 colour(Thread t, out uint mask : SV_Coverage) : SV_Target {
    mask = covered(t);
    float3 bent = float3(frac(t.own * 61), frac(t.own * 317), frac(t.own * 1471)) - .5;         // no two hairs shine alike
    float3 leaning = frac(t.look.z * float3(81.2, 32.4, 181.8)) - .5;      // nor two wisps
    return shown(t.place, normalize(t.along + lerp(.22, .3, Gloss) * bent + lerp(.22, .35, Gloss) * (1 - .6 * Dry) * leaning), t.normal, t.look, t.own);
}

// A dark layer of the game's own strips under the hairs, so that the skin doesn't show through.
Buffer<float4> Strips : register(t3);
Texture2D<float4> Normal : register(t4);
Buffer<float4> Room : register(t5);                         // for each triangle: how far under its corners her skin is
struct Under { float4 at : SV_Position; float3 place : PLACE; float3 normal : NORMAL; float2 uv : UV; float room : ROOM; };

Under under(uint id : SV_VertexID) {
    float4 x = Strips[2 * id], y = Strips[2 * id + 1]; Under o; bool light = Seen < SHADOWS;
    o.uv = y.zw; o.normal = float3(x.w, y.xy);
    float3 eye = normalize(Eye - x.xyz); o.room = dot(o.normal, eye) > 0 ? Room[id / 3][id % 3] : 1; float back = min(.007, o.room);       // behind the lock's hairs, yet not in the head
    o.place = x.xyz - (light ? .0022 * Middle[1 + Seen].xyz : back * eye);
    o.at = light ? seen(Seen, o.place) : mul(Proj, float4(there(o.place), 1));
    return o;
}

uint within(float2 uv, float close) {                       // well inside the lock's outline: its sides and its end are left to the hairs. All of the lock where she is close behind it, or her skin would show
    float inside = saturate((Normal.SampleLevel(Smooth, uv, 4).a - .8) / .1), all = saturate((Normal.SampleLevel(Smooth, uv, 2).a - .45) / .2);
    return (1u << (uint)(max(inside, all * close) * 8.99)) - 1;
}

void dark(Under u) { if (within(u.uv, saturate(1 - u.room / .004)) < 15) discard; }

Texture2D<float> Behind : register(t0);                     // how far the game has drawn

float4 below(Under u, out uint mask : SV_Coverage) : SV_Target {
    float4 far_ = mul(InvProj, float4(0, 0, Behind.Load(int3(u.at.xy, 0)), 1));
    mask = within(u.uv, saturate(2 - (there(u.place).z - far_.z / far_.w) / .03));         // within 3 cm, less so up to 6
    float3 px = ddx(u.place), py = ddy(u.place); float2 ux = ddx(u.uv), uy = ddy(u.uv);
    float3 along = normalize((py * ux.x - px * uy.x) * (ux.x * uy.y - uy.x * ux.y > 0 ? 1 : -1) + 1e-9);
    float4 deep = shown(u.place, along, u.normal, float3(.15, Normal.Sample(Smooth, u.uv).b, .5), .5);
    return float4(deep.rgb * lerp(.3, .42, Dry), 1);
}

// ---- into the game's picture --------------------------------------------------------------

float4 whole(uint i : SV_VertexID) : SV_Position { return float4(i == 1 ? 3 : -1, i == 2 ? -3 : 1, 0, 1); }

Texture2D<float4> Packed : register(t0);
float4 plain(float4 at : SV_Position) : SV_Target { return Packed.Load(int3(at.xy, 0)); }

Texture2D<float> Depth : register(t0);
float before(float4 at : SV_Position) : SV_Depth { return Depth.Load(int3(at.xy, 0)); }

Texture2DMS<float4, 8> Drawn : register(t0);
Texture2DMS<float, 8> Near : register(t1);
float4 blend(float4 at : SV_Position, out float depth : SV_Depth) : SV_Target {
    float4 sum = 0; depth = 0;
    for (uint i = 0; i < 8; i++) { float4 c = Drawn.Load(at.xy, i); sum += c; if (c.a > 0) depth = max(depth, Near.Load(at.xy, i)); }
    if (sum.a == 0) discard;
    if (sum.a < 4) depth = 0;                               // too thin to hide what is drawn later
    return float4(sqrt(sum.rgb / sum.a) * sum.a, sum.a) / 8;         // the game keeps square roots
}
float4 full(float4 at : SV_Position, out float depth : SV_Depth) : SV_Target { float4 c = blend(at, depth); if (c.a < 1) discard; return c; }
