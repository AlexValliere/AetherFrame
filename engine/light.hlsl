// How much of each light reaches the character past the character and the place, how much of the sun reaches the place past the character,
// and the light that the character's pieces throw on each other.
#include "rays.hlsl"

Texture2D<float4> Seen : register(t7);              // places as seen by the camera, and on the character how much sun the game lets through. Elsewhere -1, or -2 on the place when rays look for her shadow there
Texture2D<float4> Facing : register(t8);            // longer than 1 by the light the surface lets through, and how rough it is
RWTexture2D<float4> Kept : register(u1);            // the share of each colour of the light that arrives, and of its shine
RWTexture2D<float4> Thrown : register(u2);          // the light from other pieces, and how much of the sky is in view

static const uint SHADOWS = 4, BOUNCED = 6;        // rays. Blocks of 4 x 4 points share theirs: light.cpp joins them.
static const float2 SUN = float2(.02, .0047);      // how wide the sun is: for the character's own shadows, and for the place's. The place is far, so there it is as wide as the real sun: wider, it blurs away the light that comes between leaves.
// Narrow makes it narrower for the place's shadows, when they are wanted sharp from any distance, as the game draws them
static const float SHADOW = 60;                    // how long the character's shadow on the place can get

float3 ambient(float3 n) {
    float3 a;
    for (int k = 0; k < 3; k++) a[k] = saturate(dot(float4(n, 1), Ambient[k]));
    return a * AmbientColour;
}

float3x3 across(float3 n) {
    float3 t = normalize(cross(n, abs(n.y) < .9 ? float3(0, 1, 0) : float3(1, 0, 0)));
    return float3x3(t, cross(n, t), n);
}

// The k-th of a point's places on a disc.
float2 disc(uint2 p, uint k, uint count) {
    uint i = ((p.x & 3) * 5 + (p.y & 3) * 4 & 15) + 16 * k;
    float turn = 2 * PI * frac(i * .61803399);
    return sqrt((i + .5) / (16 * count)) * float2(cos(turn), sin(turn));
}

struct Start { float3 place, side; };               // where rays start, and which way is out

// The character's shapes are coarse, which makes round surfaces shade themselves in steps. Rays start from where a smooth surface would be.
Start start(float3 place, float3 n) {
    Start o = { place + n * .0025, n };
    float3 way = place - Eye; float far = length(way), nearest = .02; uint piece = 0, triangle_ = 0; float3 b = 0;
    RayDesc r = { Eye, far - nearest, way / far, far + nearest - .002 }; RayQuery<RAY_FLAG_FORCE_NON_OPAQUE> q;
    q.TraceRayInline(Body, 0, 0xFF, r);
    while (q.Proceed()) {                           // the one the game shows, or the outer one of layers that touch
        float off = q.CandidateTriangleRayT() - far; off = off < -.002 ? -off : off + .002;
        if (off < nearest) { nearest = off; piece = q.CandidateGeometryIndex(); triangle_ = q.CandidatePrimitiveIndex(); b.yz = q.CandidateTriangleBarycentrics(); }
    }
    if (nearest == .02) return o;
    b.x = 1 - b.y - b.z;
    uint i = (First[piece / 4][piece % 4] & 0x3FFFFFFF) + 3 * triangle_; Corner c[3] = { Corners[i], Corners[i + 1], Corners[i + 2] };
    float3 flat = b.x * c[0].place + b.y * c[1].place + b.z * c[2].place, smooth = 0; o.side = 0;
    for (uint k = 0; k < 3; k++) {
        float3 m = normalize(c[k].normal); m = dot(m, n) < 0 ? -m : m;
        smooth += b[k] * (flat - min(0, dot(flat - c[k].place, m)) * m); o.side += b[k] * m;
    }
    float3 side = normalize(cross(c[1].place - c[0].place, c[2].place - c[0].place));
    o.side = normalize(o.side); o.place = smooth + (dot(side, o.side) < 0 ? -side : side) * .0025;
    return o;
}

// How much of a light arrives past the place and the character, and how much the game lets arrive already.
// The game's own light has the character's shadow by as much as `shadow`, and the place's by as much as `scenery`: those are not taken away twice.
// far, reach: how far the character and the place can be in the way. wide: how wide the light is for the one and for the other. Thin parts let light through, as ears do: the game lights them from behind.
float2 arrives(uint2 p, Start s, float3 to, float far, float reach, float2 wide, float shadow, float scenery, bool lamp) {
    float3x3 round = across(to); float2 got = 0;
    for (uint k = 0; k < SHADOWS; k++) {
        float3 d = normalize(mul(float3(wide.x * disc(p, k, SHADOWS), 1), round));
        if (scenery < 1 && stopped(s.place, normalize(mul(float3(wide.y * disc(p, k, SHADOWS), 1), round)), reach, lamp)) { got.y += 1 - scenery; continue; }
        got.y++;
        if (shadow < 1) {
            RayDesc r = { s.place, .02 * smoothstep(.2, 0, dot(s.side, d)), d, far }; RayQuery<RAY_FLAG_NONE> q;
            got.x += hit(q, r, RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH, true) ? shadow : 1;
        } else got.x++;
    }
    return got / SHADOWS;
}

// Whether what the camera sees at a point of the place is solid all over, as ground and walls are. Leaves and grass are not: their models have holes.
bool onSolid(float3 at, float near) {
    float far = length(at); RayDesc r = { mul(ToWorld, float4(at * (1 - near / far), 1)), 0, mul((float3x3)ToWorld, at / far), 2 * near }; RayQuery<RAY_FLAG_NONE> q;
    q.TraceRayInline(Place, 0, 0xFF, r);
    while (q.Proceed()) if (solid(q.CandidateInstanceID(), q.CandidatePrimitiveIndex(), q.CandidateTriangleBarycentrics())) q.CommitNonOpaqueTriangleHit();
    return q.CommittedStatus() == COMMITTED_TRIANGLE_HIT && !Cuts[q.CommittedInstanceID()].stride;
}

// Towards the sun from a point of the place: towards another part of the sun in each frame. One ray a frame is enough then: light.cpp adds up what the frames find.
float3 sunward(uint2 p, float3 to) {
    float2 luck = frac(52.9829189 * frac(float2(dot(float2(p), float2(.06711056, .00583715)), dot(float2(p), float2(.00583715, .06711056)))) + (Tick & 1023) * float2(.7548776662, .5698402910));
    return normalize(mul(float3(SUN.y * Narrow * sqrt(luck.x) * float2(cos(2 * PI * luck.y), sin(2 * PI * luck.y)), 1), across(to)));
}

// The sun alone. The game shades with it: this finds the character's shadow on the character, and with the place also the place's shadow on them and their shadow on the place.
// Kept: what arrives past everything, and past the place alone. On the place: past the character, and past the place.
[numthreads(8, 8, 1)]
void sun(uint2 p : SV_DispatchThreadID) {
    float4 at = Seen[p]; float2 got = 1;
    if (at.w > 0) got = arrives(p, start(at.xyz, normalize(Facing[p].xyz)), Light_[0].direction, 4, FAR, float2(SUN.x, SUN.y * Narrow), 0, Placed ? 0 : 1, false);
    else if (at.w == -2) {
        float3 n = normalize(Facing[p].xyz); float lift = .004 + .002 * length(at.xyz); Start s = { at.xyz + n * lift, n };
        got.x = arrives(p, s, Light_[0].direction, SHADOW, 0, SUN, 0, 1, false).x;
        if (Placed & 2) {                           // the place's own shadow there
            Through = onSolid(at.xyz, lift) ? 0 : 2 * lift / max(abs(dot(n, Light_[0].direction)), .25);        // leaves shade the ground at their foot
            got.y = !stopped(s.place, sunward(p, Light_[0].direction), FAR, false);
        }
    }
    Kept[p] = got.xyxy;
}

// The other lights.
[numthreads(8, 8, 1)]
void light(uint2 p : SV_DispatchThreadID) {
    float4 at = Seen[p]; float sun = Kept[p].x;
    Kept[p] = 1; Thrown[p] = float4(0, 0, 0, 1);
    if (at.w < 0) return;
    float3 n = normalize(Facing[p].xyz), view = normalize(at.xyz - Eye), place = at.xyz; float rough = max(Facing[p].w, .1);
    float through = length(Facing[p].xyz) - 1; through *= through > .002;        // light.cpp makes the direction longer by it
    Start s = start(place, n);

    float3 all = 0, kept = 0; float2 shine = 0;
    for (uint i = 0; i < Lights; i++) {
        Light l = Light_[i];
        bool lamp = l.fade > 0; float3 to = lamp ? l.place - place : l.direction; float far = length(to); to /= far;
        if (!reaches(l, place)) continue;
        float front = saturate(dot(n, to)), facing = front + through * saturate(.3 - dot(n, to)), fade = 1;               // the game lets some light through hair and thin skin
        if (lamp) {
            fade = saturate((1 - smoothstep(.48, 1, far * far * l.fade)) / (far * far));
            if (l.inner > l.outer) fade *= saturate((-dot(to, l.direction) - l.outer) / (l.inner - l.outer));
        } else if (l.shadow > 0) fade = at.w * sun;                             // the sun's light already has the shadow traced for it
        facing *= fade;
        if (facing * max(l.colour.r, max(l.colour.g, l.colour.b)) < .002) continue;
        // The game's light already has the shadows the game gives a light: only the rest is traced. A light without shadows in the game is a soft one.
        float2 got = 1; float scenery = Placed ? l.scenery : 1;
        if (l.shadow < 1 || scenery < 1) got = arrives(p, s, to, lamp ? min(far, 4) : 4, lamp ? far - LAMP : FAR, lamp ? .06 / far : .35, l.shadow, scenery, lamp);
        float3 h = normalize(to - view); float a = rough * rough, c = saturate(dot(n, h)), spot = a / (c * c * (a * a - 1) + 1);
        float bright = dot(l.colour, 1) * front * fade * spot * spot;
        all += facing * l.colour * got.y; kept += facing * l.colour * got.x; shine += bright * got.yx;
    }
    Kept[p] = float4(select(all > 1e-4, kept / max(all, 1e-4), 1), shine.x > 1e-5 ? shine.y / shine.x : 1);

    float3 thrown = 0; float2 open = 0; float3x3 round = across(s.side);
    for (uint j = 0; j < BOUNCED; j++) {
        float2 u = disc(p, j, BOUNCED); float3 d = mul(float3(u, sqrt(1 - dot(u, u))), round);
        RayDesc r = { s.place, 0, d, 4 }; RayQuery<RAY_FLAG_NONE> q; float sky = dot(ambient(d), 1) + 1e-4;
        open.x += sky;
        if (!hit(q, r, 0, true)) { open.y += sky; continue; }
        uint piece = q.CommittedGeometryIndex();
        Corner c = corner(piece, q.CommittedPrimitiveIndex(), q.CommittedTriangleBarycentrics());
        float3 m = normalize(c.normal), colour = Colours.Load(texel(piece, c.uv)).rgb;
        thrown += lit(c.place, dot(m, d) > 0 ? -m : m, colour * colour);
    }
    Thrown[p] = float4(thrown / BOUNCED, open.y / open.x);
}

// How much of the light of a place still arrives on its floor, with the character there. The place's lights are sheets, discs and rings: fade says which. Their sides are direction and inside[0].
// The last one can be the sun (fade 3): direction is the way to it, and outer how far it reaches on each side. Its share is apart, in the last number, and goes as far as the shadow does.
// Seen: places on the floor, or on what the sun shines on. ground.cpp takes away the noise.
[numthreads(8, 8, 1)]
void ground(uint2 p : SV_DispatchThreadID) {
    float4 at = Seen[p]; Kept[p] = 1; Thrown[p] = 0;
    if (at.w < 0) return;
    float3 world = mul(ToWorld, float4(at.xyz, 1)); float behind = dot(Glass.xyz, world) - Glass.w;
    if (behind > 0) { world -= 2 * behind * Glass.xyz; at.xyz = mul(world - ToWorld._m03_m13_m23, (float3x3)ToWorld); }        // a wall mirror shows the point of the room there, with its shadow
    float3 up = mul(transpose((float3x3)ToWorld), float3(0, 1, 0)), place = at.xyz + up * .001; float3x3 round = across(up);
    static const uint AROUND = 10, EACH = 6;
    float sun = 1;
    if (Lights && Light_[Lights - 1].fade > 2.5) {
        Light l = Light_[Lights - 1]; float3x3 wide = across(l.direction); sun = 0;
        for (uint k = 0; k < EACH; k++) {
            RayDesc r = { place, 0, mul(transpose((float3x3)ToWorld), normalize(mul(float3(l.outer * disc(p, k, EACH), 1), wide))), SHADOW }; RayQuery<RAY_FLAG_NONE> q;
            if (!hit(q, r, RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH, true)) sun += 1. / EACH;
        }
        Kept[p] = float4(1, 1, 1, sun);
    }
    if (at.w < .75) return;
    float3 all = 0, kept = 0;
    for (uint j = 0; j < AROUND; j++) {
        float2 u = disc(p, j, AROUND);
        RayDesc r = { place, 0, mul(float3(u, sqrt(1 - dot(u, u))), round), 3 }; RayQuery<RAY_FLAG_NONE> q;
        all += AmbientColour / AROUND; if (!hit(q, r, RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH, true)) kept += AmbientColour / AROUND;
    }
    for (uint i = 0; i < Lights; i++) {
        Light l = Light_[i]; if (l.fade > 2.5) break;
        float3 other = l.inside[0].xyz, side = normalize(cross(l.direction, other));
        for (uint k = 0; k < EACH; k++) {
            float2 u = disc(p, k, EACH);
            if (l.fade < .5) { uint n = ((p.x & 3) * 5 + (p.y & 3) * 4 & 15) + 16 * k; u = float2((n + .5) / (16 * EACH), frac(n * .61803399)) * 2 - 1; }
            else if (l.fade > 1.5) { uint n = ((p.x & 3) * 5 + (p.y & 3) * 4 & 15) + 16 * k; float turn = 2 * PI * (n + .5) / (16 * EACH); u = float2(cos(turn), sin(turn)); }
            float3 to = l.place + l.direction * u.x + other * u.y - world; float far = length(to); to /= far;
            float3 light = l.colour * max(0, to.y) * (.15 + .85 * abs(dot(to, side))) / (far * far);
            if (to.y <= 0) continue;
            RayDesc r = { place, 0, mul(transpose((float3x3)ToWorld), to), min(far, 8) }; RayQuery<RAY_FLAG_NONE> q;
            all += light / EACH; if (!hit(q, r, RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH, true)) kept += light / EACH;
        }
    }
    Kept[p] = float4(kept / max(all, 1e-6), sun);
}
