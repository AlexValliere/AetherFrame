// The photo finish: what a camera and its film do to the light, in place of the game's own last step. See photo.cpp.
//   light    the game's picture as light, and how far each point is out of focus
//   widest   the largest blur in each tile of 16 x 16 points, and around it
//   lens     depth of field: every point spreads over its own disc
//   fewer, together    in a large picture, what is far out of focus gets its discs in one with fewer points
//   smaller, larger    the glow around bright things, from seven smaller and smaller pictures
//   held     without the lens: the game's own exposure, but no higher than a place wants it
//   finish   rain, exposure, the film's curve, colours, darker corners and grain
cbuffer Numbers : register(b0) {
    float2 Size, Small; float Focus, Band, Aperture, Most;      // Size: of the picture. Small: of what this step writes. Focus: metres to the character. Band: how far before and behind them all stays sharp. Aperture: the blur's radius far away, in points. Most: the largest
    float Exposure, Glow, Contrast, Saturation; float3 Tint; float Corners; float3 Lift; float Grain;
    float Spread, Frame, Own, Stage; float Taps, First, Rain, Time;                      // Own: the exposure is this one alone, without the game's. First: the row where this part of the picture begins
};
cbuffer Camera : register(b1) { row_major float3x4 View, InvView; row_major float4x4 ViewProj, InvViewProj, InvProj, Proj; }
cbuffer ToneMap : register(b2) { float4 Tone[2]; }                 // the game's, as its own shader has them here
cbuffer Common : register(b3) { float4 Stored; }                // what the game's pictures are multiplied by to read them: the second number
cbuffer Place : register(b4) { float4 Target, Viewport, Misc, Misc2; }                         // the game stores the square root of light, times the last one's first number
cbuffer Held : register(b5) { float Highest, Front; }            // how many times as bright the game may make the picture, and how much of that counts: 1 with the sun or moon behind the camera
Texture2D<float4> In : register(t0), More : register(t1);
Texture2D<float> Depth : register(t2);
Texture2D<float4> Curve : register(t3);                         // the game's own exposure
Texture2D<float> Tiles : register(t4);
SamplerState Smooth : register(s0);
RWTexture2D<float4> Out : register(u0);
RWTexture2D<float> OutTile : register(u1);

static const float PI = 3.14159265;
// Jorge Jimenez's interleaved gradient noise
float noise(float2 p) { return frac(52.9829189 * frac(dot(p, float2(.06711056, .00583715)))); }

float away(int2 p) {
    float4 v = mul(InvProj, float4((p + .5) / Size * float2(2, -2) + float2(-1, 1), Depth[p], 1));
    return max(-v.z / v.w, .01);
}

// Under 0 in front of what is sharp, over 0 behind it. In points of the picture.
float blur(float far) {
    float off = far - Focus; off = sign(off) * max(0, abs(off) - Band);
    return clamp(Aperture * off / far, -Most, Most);
}

float3 lightOf(int2 p) {
    float3 c = max(In[p].rgb, 0) * (Own ? 1 / Misc2.x : Stored.y); c *= c;
    if (!Own) {
        float bright = saturate(dot(c, float3(.29891, .58661, .11448)) * Tone[0].z);
        c *= Curve.SampleLevel(Smooth, float2(bright * (Tone[1].y - Tone[1].x) + Tone[1].x, .5), 0).rgb;
    }
    return min(c, 200);
}
int2 inside(int2 p) { return clamp(p, 0, int2(Size) - 1); }
// The sharpest of a point's neighbours. Under 0 or over 0 as in blur().
float beside(int2 p) {
    float least = 1000;
    for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++) { float next = blur(away(inside(p + int2(x, y)))); if (abs(next) < abs(least)) least = next; }
    return least;
}

[numthreads(8, 8, 1)] void light(uint2 p : SV_DispatchThreadID) {
    // A point on the character's outline may have some of its colour, and what is behind it as its distance. It must not spread, or there would be a bright
    // outline, and it must not stay as it is, or a thin line of the place around the character would be sharp. So it takes its colour from what is behind.
    float3 c = lightOf(p); float own = blur(away(p));
    if (own > .5) {
        float next = beside(p);
        if (abs(next) < .5 && own - abs(next) > 1) {
            float4 sum = 0;
            for (int y = -3; y <= 3; y++) for (int x = -3; x <= 3; x++) {
                int2 q = inside(int2(p) + int2(x, y)); float there = blur(away(q));
                if (there > .5 && there > own * .5 && abs(beside(q)) >= .5) sum += float4(lightOf(q), 1) / (x * x + y * y);
            }
            if (sum.a > 0) c = sum.rgb / sum.a; else own = next;
        } else if (abs(next) < .5) own = next;
    }
    Out[p] = float4(c, own);
}

[numthreads(8, 8, 1)] void widest(uint2 p : SV_DispatchThreadID) {
    float most = 0;
    if (Stage == 0) { for (uint y = 0; y < 16; y += 2) for (uint x = 0; x < 16; x += 2) most = max(most, abs(In.Load(int3(min(p * 16 + uint2(x, y), Size - 1), 0)).a)); }
    else for (int j = -2; j <= 2; j++) for (int i = -2; i <= 2; i++) most = max(most, Tiles[clamp((int2)p + int2(i, j), 0, (int2)Small - 1)]);      // a disc reaches two tiles at most
    OutTile[p] = most;
}

[numthreads(8, 8, 1)] void lens(uint2 p : SV_DispatchThreadID) {
    p.y += First;
    float4 here = In[p]; float reach = min(Tiles[p / 16], Most);
    if (reach < .6 || Stage > 1 && abs(here.a) > Most * .9) { Out[p] = float4(here.rgb, here.a); return; }
    float turn = noise(p + 5.588238 * fmod(Frame, 64)) * 2 * PI, own = max(abs(here.a), .5); float3 sum = here.rgb / (own * own); float total = 1 / (own * own);
    int side = ceil(reach) * 2 + 1, count = min(side * side, Taps); bool each = count < Taps;       // each point of the disc if that isn't too many: small lamps would look speckled
    for (int i = 0; i < count; i++) {
        float far = sqrt((i + .5) / count) * reach, a = turn + i * 2.39996323; int2 step = each ? int2(i % side, i / side) - side / 2 : floor(.5 + far * float2(cos(a), sin(a)));
        if (each) far = length(step);
        int2 at = (int2)p + step;
        if (all(step == 0) || far > reach + .75 || any(at < 0) || any(at >= Size)) continue;
        float4 there = In[at]; float wide = min(abs(there.a), Most);
        // What is further away does not spread over what is sharp in front of it. Over a leaf that is nearly as blurred it does, or the leaf would cut a lamp's disc.
        if (there.a > here.a) wide = min(wide, abs(here.a) * 2);
        float share = saturate(wide - far + .75) / max(wide * wide, .25);
        sum += there.rgb * share; total += share;
    }
    Out[p] = float4(sum / total, here.a);
}

// Of each block only the points count that are further away than the others, so that nothing of the character's outline gets among them.
[numthreads(8, 8, 1)] void fewer(uint2 p : SV_DispatchThreadID) {
    int k = Stage; float most = -1000; float4 sum = 0;
    for (int i = 0; i < k * k; i++) most = max(most, In[min(int2(p) * k + int2(i % k, i / k), int2(Size) - 1)].a);
    for (i = 0; i < k * k; i++) { float4 c = In[min(int2(p) * k + int2(i % k, i / k), int2(Size) - 1)]; if (c.a >= most - max(1, abs(most) / 2)) sum += float4(c.rgb, 1); }
    Out[p] = float4(sum.rgb / sum.a, most / k);
}

[numthreads(8, 8, 1)] void together(uint2 p : SV_DispatchThreadID) {
    float4 here = In[p]; float own = abs(here.a), share = smoothstep(Most * .5, Most * .85, own);
    if (share > 0) {
        float2 at = (p + .5) / Stage - .5, f = frac(at); int2 q = floor(at); float4 sum = 0;
        for (int i = 0; i < 4; i++) {
            int2 o = int2(i & 1, i >> 1); float4 c = More[clamp(q + o, 0, int2(Small) - 1)]; float2 w = o ? f : 1 - f;
            sum += float4(c.rgb, 1) * (w.x * w.y * saturate(abs(c.a) * Stage / own * 2 - .5) + 1e-5);
        }
        here.rgb = lerp(here.rgb, sum.rgb / sum.a, share);
    }
    Out[p] = here;
}

float3 tame(float3 c) { return c / (1 + max(c.r, max(c.g, c.b))); }
float3 wild(float3 c) { return c / max(1 - max(c.r, max(c.g, c.b)), .004); }

[numthreads(8, 8, 1)] void smaller(uint2 p : SV_DispatchThreadID) {
    float2 uv = (p + .5) / Small, d = 1 / Size; float3 sum = 0;                 // here Size is that of what it reads
    static const float3 AT[13] = { {0, 0, .125}, {-1, -1, .125}, {1, -1, .125}, {-1, 1, .125}, {1, 1, .125}, {-2, 0, .0625}, {2, 0, .0625}, {0, -2, .0625}, {0, 2, .0625}, {-2, -2, .03125}, {2, -2, .03125}, {-2, 2, .03125}, {2, 2, .03125} };
    for (int i = 0; i < 13; i++) {
        float3 c = In.SampleLevel(Smooth, uv + AT[i].xy * d, 0).rgb;
        if (Stage == 0) { c = min(c, 30); c = tame(max(c - 1, 0) + c * .15); }      // one glittering point must not light up everything around it
        sum += c * AT[i].z;
    }
    Out[p] = float4(Stage == 0 ? wild(sum) : sum, 1);
}

[numthreads(8, 8, 1)] void larger(uint2 p : SV_DispatchThreadID) {
    float2 uv = (p + .5) / Small, d = Spread / Size; float3 sum = 0;
    for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++) sum += In.SampleLevel(Smooth, uv + float2(x, y) * d, 0).rgb * (2 - abs(x)) * (2 - abs(y)) / 16;
    Out[p] = float4(sum * .85 + More[p].rgb, 1);
}

// The game makes a dark picture brighter, by what all of it shows. A camera with the sun or the moon behind it sees the dark side of a place, and all of that light on the character,
// who would be burnt out. In is the game's own exposure from dark to bright: how many times as bright each becomes.
[numthreads(64, 1, 1)] void held(uint2 p : SV_DispatchThreadID) { float4 c = In[p]; Out[p] = float4(c.rgb * pow(min(1, Highest / max(In[uint2(0, 0)].r, 1e-3)), Front), c.a); }

float4 whole(uint i : SV_VertexID) : SV_Position { return float4(i == 1 ? 3 : -1, i == 2 ? -3 : 1, 0, 1); }

// Krzysztof Narkowicz's fit of the film curve ACES
float3 curve(float3 v) { return saturate(v * (2.51 * v + .03) / (v * (2.43 * v + .59) + .14)); }

// Each colour on its own turns pale as it gets brighter, as on film. All three together keep their hue. This takes some of both.
float3 film(float3 c) {
    float most = max(max(c.r, max(c.g, c.b)), 1e-6);
    return .65 * curve(c * .6) + .35 * c / most * curve(most * .6);
}

// hash33 of "Hash without Sine" by David Hoskins (NOTICE.txt)
float3 dice(float3 p) { p = frac(p * float3(.1031, .1030, .0973)); p += dot(p, p.yxz + 33.33); return frac((p.xxy + p.yxx) * p.zyx); }

// Rain, on walls around the camera at some distances. A drop is a thin line of light, bright from the lamps around it. Out of focus it is as wide as its disc and that much darker.
// Drops very near the camera would be wide pale stripes across the clothes: those fade out.
float3 raining(int2 p, float3 lamps) {
    float3 v = mul(InvProj, float4((p + .5) / Size * float2(2, -2) + float2(-1, 1), .5, 1)).xyz, way = mul((float3x3)InvView, normalize(v)), from = InvView._m03_m13_m23, all = 0;
    float across = max(length(way.xz), .05), turn = atan2(way.x, way.z) / (2 * PI) + .5, gone = away(p) / max(-normalize(v).z, .05), point_ = 2 / (Proj._m11 * Size.y);       // of the picture, for each metre
    for (int i = 0; i < 9; i++) {
        float far = 1.6 * pow(1.34, i) / across; if (far > gone) break;
        float side = .11 + .035 * i, many = floor(2 * PI * far * across / side), high = from.y + way.y * far;
        float x = turn * many + high * .045 / side, column = floor(x); column -= many * floor(column / many); float3 own = dice(float3(column, i * 17 + 5, 3)); float tall = 1.1 + own.y, y = high / tall + (Time * (7 + own.x)) / tall + own.z * 57;
        float3 drop = dice(float3(column + i * 61, floor(y), 11 + i)); if (drop.z > .75) continue;
        float soft = blur(far), seen = saturate(2 + soft / (Size.y * .0015)), disc = max(abs(soft), .45) * point_ * far, thin = .00045, half_ = length(float2(disc, thin)), long = lerp(.028, .065, drop.y);
        float off = (frac(x) - lerp(.2, .8, drop.x)) * side, up = (frac(y) - .5) * tall, reach = long + disc;
        if (abs(off) > half_ * 1.5) continue;
        all += saturate(1.5 - abs(off) / half_) * thin / half_ * smoothstep(reach, max(reach - 2 * disc, long * .3), abs(up)) * lerp(.35, 1, drop.z / .75) * seen;
    }
    return all * lamps;
}

float4 finish(float4 at : SV_Position) : SV_Target {
    int2 p = at.xy; float2 uv = at.xy / Size, side = (uv - .5) * float2(2, 1.8);
    float3 around = More.SampleLevel(Smooth, uv, 0).rgb, c = In[p].rgb + Glow * .25 * around;
    if (Rain > 0) c += raining(p, Rain * (around + .05));
    c *= Exposure * Tint * (1 - Corners * pow(saturate(length(side) - .35), 1.6));
    c = film(c);
    float grey = dot(c, float3(.2126, .7152, .0722));
    c = saturate(lerp(grey, c, Saturation));
    c = saturate(.18 * pow(max(c, 1e-6) / .18, Contrast)) + Lift * pow(1 - c, 4);
    c = c < .0031308 ? c * 12.92 : 1.055 * pow(max(c, 1e-9), 1 / 2.4) - .055;
    float n = noise(at.xy + 5.588238 * fmod(Frame, 64)) + noise(at.yx * 1.37 + 17 + 3.1 * fmod(Frame, 64)) - 1;
    c += n * (Grain * (1 - c) + 1 / 255.);
    return float4(saturate(c), 1);
}
