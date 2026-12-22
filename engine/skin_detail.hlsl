// What skin has up close and the game leaves out: fine creases, pores, and lips that crease and shine.
// The game draws the skin with its own shader. This then draws the same triangles twice more: first to copy what the game wrote there, then to change it.
// FACE is 1 for the face.

cbuffer Look : register(b13) { float Tile, Grain, Pores, Rough, Least, Eyes, Lips, Gloss, Size, Dark; }             // explained in skin.cpp

// What the game wrote: which way the surface faces, then how much light reaches it and how rough it is, then the square root of its colour.
Texture2D<float4> Facing : register(t122), Surface : register(t123), Colour : register(t124);
Texture2D<float4> Bumps : register(t125);                   // the model's own picture of its bumps. Its blue tells skin from the rest, and on a face its alpha tells the lips
Texture2DArray<float4> Detail : register(t126);             // creases, pores, lips and colour, from make_skin.py
SamplerState Fine : register(s15), Own : register(s14);     // Own is the one the game reads the bumps with, because a face can run past the edge of its picture

// What the game's vertex shaders pass on, as far as the place of the point on the model.
struct In { float4 screen : SV_POSITION; float4 tint : COLOR0; float4 uv : TEXCOORD0; float3 out_ : TEXCOORD1, along : TEXCOORD2, across : TEXCOORD3; float4 at : TEXCOORD4; };
struct Out { float4 facing : SV_Target0, surface : SV_Target1, colour : SV_Target2; };      // skin.cpp keeps the rest as the game wrote it

// Where a point is on the tiles. They keep their true size whatever the stretch of the model's own map:
// along each side of it, the two nearest of the sizes that fit the map a whole number of times are mixed.
struct Place { float2 at, dx, dy, real, size, share; };
Place place(float2 uv, float3 p) {
    Place o; o.at = uv; o.dx = ddx(uv); o.dy = ddy(uv);
    float3 x = ddx(p), y = ddy(p); float whole = o.dx.x * o.dy.y - o.dx.y * o.dy.x; whole = abs(whole) < 1e-14 ? 1e-14 : whole;
    o.real = clamp(float2(length(x * o.dy.y - y * o.dx.y), length(y * o.dx.x - x * o.dy.x)) / abs(whole), .02, 20);     // metres along u and v
    float2 k = log2(o.real / Tile); o.size = exp2(floor(k)); o.share = smoothstep(0, 1, frac(k)); return o;
}
float4 look(Place p, float layer, float2 k) { return Detail.SampleGrad(Fine, float3(p.at * k + layer * .31, layer), p.dx * k, p.dy * k); }

struct Relief { float2 rise; float spread, height; };       // how the surface rises across the screen, what is too small to see, and the height in mm
Relief relief(Place p, float layer, float strength) {
    Relief r = (Relief)0; float total = 0;
    for (int i = 0; i < 4; i++) {
        float2 pick = float2(i & 1, i >> 1), s = lerp(1 - p.share, p.share, pick); float w = s.x * s.y; total += w * w; w *= strength;
        float4 d = look(p, layer, p.size * (1 + pick));
        r.rise += float2(dot(d.xy * p.real, p.dx), dot(d.xy * p.real, p.dy)) * w;
        r.spread += max(d.z - dot(d.xy, d.xy), 0) * w * w; r.height += d.w * w;
    }
    r.rise /= sqrt(total); r.spread /= total; r.height /= sqrt(total); return r;                                     // mixing would flatten it
}
float near(float2 at, float2 centre, float2 size) { float2 d = (at - centre) / size; return exp(-dot(d, d)); }

// A shader can't read a picture while it changes it. This first copies what the game wrote, only where there is skin.
Out keep(float4 screen : SV_POSITION) {
    int3 here = int3(screen.xy, 0); Out o; o.facing = Facing.Load(here); o.surface = Surface.Load(here); o.colour = Colour.Load(here); return o;
}

Out main(In v) {
    int3 here = int3(v.screen.xy, 0);
    float4 facing = Facing.Load(here), surface = Surface.Load(here), colour = Colour.Load(here);
    float2 kind = Bumps.Sample(Own, v.uv.xy).ba;
    float skin = kind.x, lip = 0, oily = .3, porous = .35, red = 0, eyes = 0;

    Place at = place(v.uv.xy, v.at.xyz), mouth = at;
#if FACE
    lip = kind.y;
    float2 f = v.uv.zw; f.x = abs(f.x - .5);                // where on the face, seen from the front: 0 is the middle
    float nose = near(f, float2(0, .63), float2(.10, .08)), cheek = near(f, float2(.22, .66), float2(.13, .12)), chin = near(f, float2(0, .93), float2(.13, .07));
    eyes = near(f, float2(.17, .53), float2(.15, .09)) * Eyes;
    oily = saturate(.1 + nose + .4 * chin + .35 * near(f, float2(0, .2), float2(.28, .14)));
    porous = saturate(.25 + nose + .7 * cheek + .4 * chin) * (1 - .7 * near(f, float2(.2, .47), float2(.13, .07)));
    red = saturate(.9 * nose + .7 * cheek + .5 * chin);
    mouth = place(v.uv.zw, v.at.xyz); mouth.size *= Size;                  // the creases run on past the middle of the lips
    if (v.uv.z > .5) at.at += .5;                                               // the halves of the face aren't twins
#endif
    float own = skin * (1 - lip);
    Relief creases = relief(at, 0, Grain * own * (1 - .65 * eyes)), pores = relief(at, 1, Pores * own * porous), lips = relief(mouth, 2, Lips * lip);
    float4 tone = lerp(lerp(look(at, 3, at.size * .5), look(at, 3, at.size * float2(1, .5)), at.share.x), lerp(look(at, 3, at.size * float2(.5, 1)), look(at, 3, at.size), at.share.x), at.share.y);

    float3 change = 1 + own * (tone.y * float3(-.003, -.015, -.013) + tone.z * .01 - tone.x * float3(.06, .10, .11));  // blood under the skin, and small spots
    change *= lerp(1, float3(1.01, .93, .92), own * red * .5);
    change *= saturate(1 + (creases.height * .8 + pores.height * 2) * float3(.5, 1, 1));    // creases hold less light, and it is redder
    change *= 1 + (lips.height + .114 * Lips * lip) * float3(.7, 1.1, 1.05) * Dark;

    float rough = surface.y * surface.y;                    // the numbers of the looks were chosen by eye for this scale
    rough = lerp(rough, max(rough * Rough * lerp(1.1, .84, oily) * (1 + .05 * tone.w), lerp(Least, min(Least, .4), oily) + .26 * eyes), skin);
    rough = lerp(rough, Gloss * (1 + .06 * tone.w), lip);
    rough = pow(abs(pow(max(rough, .05), 4) + (creases.spread + pores.spread + lips.spread) * .5), .25);         // shapes too small to see still scatter the light

    // Tilts the surface by how it rises towards the right and the bottom of the screen.
    float3 N = normalize(v.out_), across = ddx(v.at.xyz), down = ddy(v.at.xyz), r1 = cross(down, N), r2 = cross(N, across); float area = dot(across, r1);
    float2 rise = creases.rise + pores.rise + lips.rise;
    float3 tilted = normalize(normalize(facing.xyz - .5) - sign(area) * (rise.x * r1 + rise.y * r2) / max(abs(area), 1e-12));

    Out o;
    o.facing = float4(tilted * .5 + .5, 0);
    o.surface = float4(surface.x * saturate(1 + creases.height * 2.5 + pores.height * 5 + lips.height * (1.2 + 1.3 * Dark)), rough, 0, 0);
    o.colour = float4(colour.rgb * sqrt(max(change, 0)), 0);
    return o;
}
