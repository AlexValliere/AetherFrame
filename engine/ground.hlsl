// What a polished floor needs from the engine, for a place whose floor asks for it. See ground.cpp.
//   floor     where each point of the picture meets the floor, which way the floor faces there, and how rough it is
//   mirror    what the floor reflects, from the picture with everything upside down under it
//   joined    the same without noise. darker: the same for the character's shadow, from light.hlsl
//   stored    the light of scenery that has its own. joining: water or a floor whose light bends as that of the place
//   sunny     where scenery with light of its own has some that comes from the sun. shaded: that scenery with the character's shadow
//   lake      what still water would show, and how far away that is. The lake's own shader bends it by its waves
cbuffer Numbers : register(b0) { float2 Size; float Height, Half; float4 Middle; float Taps, Lit, Open, Water; float4 Sun; float Focus, Band, Aperture, Most; float Deck, Bends; float2 Unused; float4 Glass; }      // Taps: how many directions a point looks in. Lit: whether the scenery has light of its own. Height: the floor's. Half: of the width of the floor's picture. Open: over 0 if that picture holds the whole floor: as far as this from the middle as it is, and coarser and coarser from there. Middle: where the character stands, and how far around the shadow is looked for. Sun: its red, green and blue, compared with those of all other light. Deck: over 0 if the character stands on scenery that is as high as this over the water. Glass: a mirror on a wall, all 0 without one. Bends: how bright light can be before it bends towards white, 0 if it doesn't
cbuffer Camera : register(b1) { row_major float3x4 View, InvView; row_major float4x4 ViewProj, InvViewProj, InvProj, Proj; }
Texture2D<float4> A : register(t0), B : register(t1), C : register(t2), Place : register(t5);         // Place: the light of the scenery alone, where it has its own. Not flipped
Texture2D<float> Depth : register(t3); Texture2D<uint2> Marks : register(t4);           // of the picture with the character upside down. It is flipped left to right
SamplerState Smooth : register(s0), Again : register(s1);
TextureCubeArray<float4> Cubes : register(t6); RWTexture2DArray<float4> Faces : register(u2);
RWTexture2D<float4> Out : register(u0), Out2 : register(u1);

cbuffer Common : register(b2) { float4 Target, Viewport, Misc, Misc2; }                 // the game stores the square root of light, times the last one's first number

static const float PI = 3.14159265;
static const uint STEPS = 18, BEYOND = 14;

float3 up() { return mul((float3x3)View, float3(0, 1, 0)); }
float level() { return Height - InvView[1].w; }                                         // the floor's height over the camera
float3 through(float2 uv) { float4 v = mul(InvProj, float4(uv * float2(2, -2) + float2(-1, 1), .5, 1)); return v.xyz / v.w; }
float far(float2 uv) { float4 v = mul(InvProj, float4(uv * float2(2, -2) + float2(-1, 1), max(Depth[int2((1 - uv.x) * Size.x, uv.y * Size.y)], 1e-6), 1)); return -v.z / v.w; }
float2 stands(float3 w) { float behind = dot(Glass.xyz, w) - Glass.w; return w.xz + 2 * min(-behind, 0) * Glass.xz; }        // where a point of the place really is: behind a wall mirror one sees points of the room
float2 seen(float3 p) { float4 c = mul(Proj, float4(p, 1)); return c.w > .01 ? c.xy / c.w * float2(.5, -.5) + .5 : -1; }

[numthreads(8, 8, 1)] void floor_(uint2 p : SV_DispatchThreadID) {
    float3 v = through((p + .5) / Size); float drop = dot(v, up()), t = level() / drop;
    Out[p] = float4(0, 0, 0, -1); Out2[p] = float4(up(), 1);
    if (!(t > 0) || t * length(v) > (Open > 0 ? 120 : 80)) return;
    float3 at = v * t, w = mul(InvView, float4(at, 1)), next = through((p + float2(1.5, .5)) / Size);
    float wide = length(at) * length(next / length(next) - v / length(v)) / max(.15, abs(drop) / length(v));                 // of the picture's point on the floor
    uint tw, th, levels; C.GetDimensions(0, tw, th, levels);
    float2 on = w.xz; bool behind_ = false;                                                 // as in tools/showcase/floor.hlsl
    if (Open < 0) { on = stands(w); behind_ = any(on != w.xz); }                            // a pattern without end, which goes on in the wall mirror the other way around
    else if (Open > 0) {
        float2 off = max(abs(on), Open), part = Open / off;
        if (abs(on.x) > Open) on.x = sign(on.x) * Open * (2 - part.x);
        if (abs(on.y) > Open) on.y = sign(on.y) * Open * (2 - part.y);
        wide *= max(part.x, part.y) * max(part.x, part.y);
    } else if (any(abs(on) > Half)) on.x += Half * 7 / 9;
    float2 uv = on / (2 * Half) + .5; float mip = max(0, log2(wide * tw / (2 * Half))); float4 s = C.SampleLevel(Again, uv, mip);
    float2 lean = Water > 0 ? (C.SampleLevel(Again, uv, mip + 2).xy * 2 - 1) / 64 : (s.xy * 2 - 1) / 16;      // a floor leans so little that the picture's steps would be too coarse. Water even less, and it has no fine grain
    if (behind_) lean -= 2 * dot(lean, Glass.xz) * Glass.xz;
    Out[p] = float4(at, distance(stands(w), Middle.xz) < Middle.w ? 1 : .5);
    Out2[p] = float4(mul((float3x3)View, normalize(float3(lean.x, 1, lean.y))), s.z);
}

float4 whole(uint i : SV_VertexID) : SV_Position { return float4(i == 1 ? 3 : -1, i == 2 ? -3 : 1, 0, 1); }

// With the lens off there is no film either: the game cuts off all that is brighter than white, and a sky with a low sun in it is a white sheet. A place can ask for more. From
// Bends on, its light then comes closer and closer to white, as on film. Each colour on its own turns pale, all three together keep their hue, and this takes some of both.
float3 bent(float3 c) {
    static const float WHITE = 1.3, PALE = .4;          // brighter than what the game shows as white, so that close to the sun it is white
    float most = max(c.r, max(c.g, c.b)), over = max(most - Bends, 0), rest = WHITE - Bends; float3 each = max(c - Bends, 0);
    return PALE * (min(c, Bends) + each / (1 + each / rest)) + (1 - PALE) * c * (min(most, Bends) + over / (1 + over / rest)) / max(most, 1e-6);
}

// The light of scenery that has its own, as the game stores it. The last number is how much it glows. The game's glow begins at about .42 at once: a soft sky that is just as bright
// would have a dark stain in it, so light that bends has none.
float4 stored(float4 p : SV_Position) : SV_Target {
    float4 c = max(A[p.xy], 0); if (c.a == 0) discard;
    return Bends ? float4(sqrt(bent(c.rgb)) * Misc2.x, 0) : float4(sqrt(c.rgb) * Misc2.x, .02);
}

// Water, or a polished floor, that was drawn beside the picture for this.
float4 joining(float4 p : SV_Position) : SV_Target {
    float3 c = A[p.xy].rgb; if (c.r < 0) discard;
    c /= Misc2.x; return float4(sqrt(bent(c * c)) * Misc2.x, 0);
}

// Scenery that the sun shines on says so with the last number: 1, and how much of its light comes from there compared with all other light. Under the floor is the same
// scenery upside down, which is what the floor reflects: the place over the floor counts there, too.
[numthreads(8, 8, 1)] void sunny(uint2 p : SV_DispatchThreadID) {
    Out[p] = float4(0, 0, 0, -1); if (A[p].a < (Deck > 0 ? .5 : 1.01)) return;
    float4 v = mul(InvProj, float4((p + .5) / Size * float2(2, -2) + float2(-1, 1), max(Depth[p], 1e-6), 1)); float3 at = v.xyz / v.w;
    at += 2 * max(0, Height - mul(InvView, float4(at, 1)).y) * up(); float3 w = mul(InvView, float4(at, 1));
    bool under = Deck > 0 && abs(w.y - Deck) < .025 && distance(stands(w), Middle.xz) < Middle.w;           // the character keeps other light from it, too
    if (under || A[p].a > 1.01) Out[p] = float4(at, under ? 1 : .5);
}

float4 shaded(float4 p : SV_Position) : SV_Target {
    float4 c = A[p.xy], left = B[p.xy]; if (c.a <= (Deck > 0 ? .5 : 1)) discard;
    float3 sun = (c.a - 1) * Sun.rgb; return float4(c.rgb * (left.rgb + sun * left.a) / (1 + sun), 1);
}

// How far out of focus, in points of the picture, as in photo.hlsl. Without a lens the last two numbers are 0.
float blurred(float away) { return min(Aperture * max(0, abs(away - Focus) - Band) / max(away, .01), Most); }

// The k-th of a point's places on a disc. Blocks of 4 x 4 points share theirs.
float2 disc(uint2 p, uint k, uint count) {
    uint i = ((p.x & 3) * 5 + (p.y & 3) * 4 & 15) + 16 * k;
    float turn = 2 * PI * frac(i * .61803399);
    return sqrt((i + .5) / (16 * count)) * float2(cos(turn), sin(turn));
}

float3 under_(float2 uv) { float3 c = A.SampleLevel(Smooth, float2(1 - uv.x, uv.y), 0).rgb; return min(c * c, 400); }
// The scenery there, stored in the same way. The last number: how much of it is known. Where the character stands before it, it was never drawn.
// wide: how many points of the picture to take together.
float4 behind(float2 uv, float wide = 1) {
    if (!Lit) return float4(under_(uv), 1);
    float4 c = Place.SampleLevel(Smooth, uv, clamp(log2(max(wide, 1)), 0, 7));
    return float4(min(c.rgb / max(c.a, .05), 200) * Misc2.x * Misc2.x, c.a > .05 ? saturate(c.a) : 0);
}
bool body_(float2 uv) { return Marks[int2((1 - uv.x) * Size.x, uv.y * Size.y)].g & 8; }

[numthreads(8, 8, 1)] void mirror(uint2 p : SV_DispatchThreadID) {
    float4 at = B[p], n = C[p]; Out[p] = 0;
    if (at.w < 0) return;
    float3 u = up(), view = normalize(at.xyz), t0 = normalize(cross(u, abs(u.z) < .9 ? float3(0, 0, 1) : float3(1, 0, 0))), t1 = cross(u, t0);
    float a = max(n.w * n.w, .0004), under = dot(at.xyz, u), dither = frac(52.9829189 * frac(dot(p, float2(.06711056, .00583715))));
    float own = max(length(at.xyz), .01), focal = Proj[1][1] * Size.y * .5; float3 sum = 0; float count = 0, spread = 0;
    float3 w = mul(InvView, float4(at.xyz, 1)); float2 image = Middle.xz + 2 * (Glass.w - dot(Glass.xyz, Middle.xyz)) * Glass.xz - w.xz;        // image: the way to the character in the wall mirror
    float most = max(3.2, length(float2(length(stands(w) - Middle.xz), 1.9)) + .3);        // the way to the character's head, or a little further
    uint taps = Taps;
    for (uint k = 0; k < taps; k++) {
        float2 d = disc(p, k, taps); float r2 = min(dot(d, d), .985);
        float3 h = normalize(n.xyz + a * (d.x * t0 + d.y * t1) / sqrt(1 - r2)), r = reflect(view, h);
        float rise = dot(r, u), share = saturate(dot(r, n.xyz)); if (rise < .004 || share <= 0) continue;       // into the floor: a rough surface hides that from the eye
        float3 m = r - 2 * rise * u;                // as it goes on under the floor
        // Along the way under the floor, until the character is there or nothing is.
        float reach = 0, out_ = 0, from = 0, to = 0; bool body = false; float2 uv = 0; uint steps = STEPS;
        if (any(Glass)) {                           // then once more, where it comes by the character in the wall mirror
            float2 along = mul((float3x3)InvView, m).xz; float wide = max(length(along), 1e-3), close = dot(image, along) / (wide * wide);
            from = max(most, close - 1.5 / wide); to = close + 1.5 / wide;
            if (to > from && length(image - along * close) < 1.5) steps += BEYOND;
        }
        for (uint j = 0; j < steps; j++) {
            float s = min((j + dither) / STEPS, 1), t = j < STEPS ? most * s * s + .004 : from + (to - from) * (j - STEPS + dither) / BEYOND; float3 q = at.xyz + m * t; uv = seen(q);
            if (any(uv < 0) || any(uv >= 1)) break;
            if (!body_(uv)) continue;
            float in_ = -q.z - far(uv);
            if (in_ > -.01 && in_ < .06 + 2.1875 * most * s / STEPS) { reach = t; body = true; break; }
        }
        if (!body) {
            float t = 30;
            for (uint i = 0; i < 2; i++) {          // how far the place is there
                float2 there = clamp(seen(at.xyz + m * t), .5 / Size, 1 - .5 / Size); if (body_(there)) break;
                float z = far(there);
                t = clamp((z + at.z) / max(-m.z, .05), .02, 60);
            }
            uv = seen(at.xyz + m * t); reach = t;
            uv = clamp(1 - abs(1 - abs(uv)), .5 / Size, 1 - .5 / Size);         // past the picture's border it goes on backwards: only what is right at the border would become stripes
            float3 v = through(uv); float level_ = under / min(dot(v, u), -1e-4) * -v.z;                    // what stands on the floor there hides what is under it
            if (!body_(uv) && far(uv) < level_ - .02) continue;
            // What is seen in the floor is as far away as the way there and on to it. The lens blurs the picture by how far the floor is, so the rest is done here.
            // With an offset of its own: that of the rough floor leans the other way up and down, and both together would leave lines sharp.
            if (Most > 0) { out_ = max(0, blurred(far(uv)) - blurred(-at.z)); uv = clamp(uv + disc(p.yx + 1, (k * 7 + 3) % taps, taps) * out_ / Size, .5 / Size, 1 - .5 / Size); }
        }
        // Each direction stands for all up to the next one. Without that, a small lamp is hit from one point of the floor and missed from the next, which looks like golden dust.
        float apart = 2 * a * sqrt(PI / taps * abs(dot(view, n.xyz))) / (1 - r2) * reach / (own + reach) * focal + 2 * out_ / sqrt(taps);
        float4 found = body ? float4(under_(uv), 1) : behind(uv, apart);
        share *= found.w; sum += found.rgb * share; count += share; spread += share * (a * reach / (own + reach) + out_ / focal);
    }
    Out[p] = count ? float4(sum / count, spread / count * focal) : float4(behind((p + .5) / Size).rgb, 0);
}

// The first three times the last: whether the water is what one sees there, and not something before it. The distance is 0 only where that isn't so. After it: 0 where the character keeps the sun away. Sun: the way to it.
[numthreads(8, 8, 1)] void lake(uint2 p : SV_DispatchThreadID) {
    float2 uv = (p + .5) / Size; float3 v = through(uv); float t = level() / dot(v, up()), z = far(uv), own = -v.z * t; Out[p] = 0; Out2[p] = float4(0, 1, 0, 0);
    if (!(t > 0) || z < own * .996 - .01) return;
    float4 c = body_(uv) ? float4(under_(uv), 1) : behind(uv);
    float3 at = v * t, to = float3(Sun.x, -Sun.y, Sun.z); float2 off = Middle.xz - mul(InvView, float4(at, 1)).xz; float wide = length(to.xz), ahead = dot(off, to.xz) / max(wide, .01), open = 1;
    if (Sun.y > 0 && wide > .05 && ahead > 0 && ahead < 2.5 * wide / Sun.y + 1 && abs(off.x * to.z - off.y * to.x) < wide)         // under the water, the way to the sun goes through the character upside down
        for (uint j = 0; j < 24 && open; j++) {
            float3 q = at + mul((float3x3)View, to) * max(ahead - 1 + (j + .5) / 12, .01) / wide; float2 there = seen(q);
            if (all(there >= 0) && all(there < 1) && body_(there)) { float in_ = -q.z - far(there); open = in_ < -.02 || in_ > .4; }
        }
    Out[p] = float4(c.rgb * c.a, c.a); Out2[p] = float4(max(max(z / own - 1, 0) * t * length(v), 1e-3), open, 0, 0);
}

// A blurred reflection takes those of its neighbours too. A sharp one stays as it is.
[numthreads(8, 8, 1)] void joined(uint2 p : SV_DispatchThreadID) {
    float4 own = A[p]; float3 sum = own.rgb; float all = 1, take = saturate(own.a / 5 - .15);
    if (take > 0) for (int y = -2; y <= 2; y++) for (int x = -2; x <= 2; x++) {
        int2 q = p + int2(x, y); if (!(x | y) || any(q < 0) || any(q >= int2(Size)) || B[q].w < 0) continue;
        float w = (abs(x) == 2 ? .5 : 1) * (abs(y) == 2 ? .5 : 1) * take;
        sum += A[q].rgb * w; all += w;
    }
    Out[p] = float4(sum / all, 1);
}

[numthreads(8, 8, 1)] void darker(uint2 p : SV_DispatchThreadID) {
    Out[p] = 1; if (B[p].w < 0) return;
    float4 sum = 0; float all = 0; float3 at = B[p].xyz;
    for (int y = -3; y <= 4; y++) for (int x = -3; x <= 4; x++) {                       // 8 x 8 points: each ray of a block of 4 x 4 counts the same
        int2 q = p + int2(x, y); if (any(q < 0) || any(q >= int2(Size)) || B[q].w < 0) continue;
        float w = 1 / (1 + 400 * dot(B[q].xyz - at, B[q].xyz - at)); sum += A[q] * w; all += w;
    }
    Out[p] = sum / max(all, 1e-4);
}

// What glossy clothes show of the place, turned around the upright axis: for a place whose light on the character goes with the camera. Size: of a side, and which level
[numthreads(8, 8, 6)] void around(uint3 p : SV_DispatchThreadID) {
    float2 a = (p.xy + .5) / Size.x * 2 - 1;
    float3 d = p.z == 0 ? float3(1, -a.y, -a.x) : p.z == 1 ? float3(-1, -a.y, a.x) : p.z == 2 ? float3(a.x, 1, a.y) : p.z == 3 ? float3(a.x, -1, -a.y) : p.z == 4 ? float3(a.x, -a.y, 1) : float3(-a.x, -a.y, -1);
    Faces[p] = Cubes.SampleLevel(Smooth, float4(d.x * Middle.x - d.z * Middle.y, d.y, d.z * Middle.x + d.x * Middle.y, Middle.z), Size.y);
}
