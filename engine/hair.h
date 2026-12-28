// Separate hairs. See hair.cpp.
#pragma once
#include <d3d11.h>
#include <cstdint>
#include <functional>
#include <vector>
#include "rays.h"

namespace hair {

struct Corner { float place[3], normal[3], uv[2]; };       // of the haircut's triangles
struct Picture { uint32_t width, height; std::vector<uint8_t> pixels; };
struct Point {                                  // of a hair, as in hair.hlsl
    uint32_t triangle; uint16_t b, c;           // where on the triangle
    int16_t off[3]; uint16_t stray;             // how far from there, in 1/50000 metre: along the triangle's first side, across it and out of it. Whether the hair has left its wisp
    uint8_t open, highlight, wisp, width;       // how much light comes in, whether it's the other colour, a number of its wisp's own, how thick
};
static constexpr uint32_t POINTS = 24, HAIRS = 60000;

struct Grown { std::vector<Point> hairs; std::vector<float> under; };       // under: four for each triangle. How far under its corners her skin is, and a spare
Grown grow(const std::vector<Corner> &corners, const std::vector<bool> &fur, const Picture &normal, const Picture &mask, const std::vector<float> &kept, float fluff);       // kept: the corners of the rest of the character's triangles. fluff: how loose the hairs of a wisp are, 0 to 1

struct Seen { ID3D11Buffer *camera, *customize; const float *ambient; float zoom; ID3D11ShaderResourceView *normal, *mask; float lamp, gloss, dry, fluff; bool twice = false; };       // gloss, dry: how much stronger or softer the shine is than natural hair's, 0 to 1. twice: again() follows
// Draws this piece of the character instead of the game. False if it isn't hair, or if that isn't ready yet. part draws some corners of it: how many, and the first.
bool draw(ID3D11Device *device, ID3D11DeviceContext *context, ID3D11VertexShader *vertex, uint32_t count, uint32_t first, const Seen &seen, const std::function<void(uint32_t, uint32_t)> &part);
// The same piece once more, right after draw, as a wall mirror's camera has it: into the target and depth that are set. there: from places seen by the game's camera to places seen by this one, three rows of four.
// eye: where that camera is, as the game's has it. solid, nearest: for the hairs that hide all behind them, and how far away the nearest see-through pieces are.
struct Mirrored { const float *there; float eye[3]; ID3D11RenderTargetView *solid; ID3D11DepthStencilView *nearest; };
void again(const Seen &seen, const Mirrored &mirrored, const std::function<void(uint32_t, uint32_t)> &part);
void shadow(uint32_t count, const std::function<void()> &draw);            // another solid piece of the character. count: its corners
bool growing();
void frame();

}
