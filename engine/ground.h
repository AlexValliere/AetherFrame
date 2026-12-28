// A polished floor. See ground.cpp.
#pragma once
#include <d3d11.h>
#include <wrl/client.h>
#include <array>
#include <istream>
#include <optional>
#include <string>

namespace ground {

struct Under { ID3D11ShaderResourceView *picture; ID3D11Texture2D *depth; ID3D11Buffer *camera; ID3D11ShaderResourceView *floor, *place; ID3D11Buffer *common; };
    // the picture with everything upside down under the floor, its depth, the game's camera, the floor's own picture, the light of the scenery alone, and the numbers the game stores light with
struct Found { ID3D11ShaderResourceView *mirror = nullptr, *light = nullptr, *reach = nullptr; };                 // what the floor reflects, as the game stores it but squared, how much light arrives past the character, and for a lake how much further away than the water it is
Found find(ID3D11Device *device, ID3D11DeviceContext *context, const Under &under, const float *camera);
Found lake(ID3D11Device *device, ID3D11DeviceContext *context, const Under &under);        // for water that moves: what it would show if it didn't. Without the light
ID3D11RenderTargetView *wide(ID3D11Device *device, ID3D11DeviceContext *context, UINT width, UINT height);        // a picture for scenery whose light is brighter than white, empty at the first use in a frame
ID3D11ShaderResourceView *lit();        // that picture
struct Look { ID3D11Texture2D *depth; ID3D11Buffer *camera; const float *numbers; };       // what the game's camera sees: the depth with all scenery in it, and the camera, also as numbers
ID3D11RenderTargetView *beside(ID3D11Device *device, ID3D11DeviceContext *context);        // where water and floors are drawn first if a place's light bends towards white. Null: straight into the game's picture
void join(ID3D11Device *device, ID3D11DeviceContext *context, ID3D11RenderTargetView *target, ID3D11Buffer *common);       // puts that into the game's picture
void spread(ID3D11Device *device, ID3D11DeviceContext *context, ID3D11RenderTargetView *target, ID3D11Buffer *common, const Look &look);       // puts it into the game's picture of all light, before the character is coloured
extern bool careful;             // a picture is being made: more rays than while someone moves the camera
extern float still;              // the time a picture is made at. The same view has the same one in every run, so that two versions of an outfit can be compared
void frame();
void left();                     // the place is no longer there
void standing(float x, float y, float z);        // where the character stands
float now();                     // the time for what moves in a place, in seconds. It stands still while a picture is made, as edges are smoothed over several frames
ID3D11Buffer *clock(ID3D11Device *device, ID3D11DeviceContext *context);      // the same for shaders. Then which of the place's times of day it is, 1 while a picture is made, and from the fifth number the lens as in photo.hlsl
float front(std::array<float, 3> camera);        // how much a place's sun or moon is behind a camera that stands this way from the character: 1 right behind it, -1 right before it, or none there
std::optional<float> lamps();    // the light on the character goes with the camera: it is as it should be when the camera is at this angle around the character, in radians
ID3D11ShaderResourceView *around(ID3D11Device *device, ID3D11DeviceContext *context, ID3D11ShaderResourceView *from, float which, float turn);       // what glossy clothes show of the place, turned by so much. Null: not possible
struct Glass { float plane[4], tint[3]; };       // the points n.p = d, with n away from the room, and how much of each colour comes back
std::optional<Glass> glass();    // the place has a mirror on its wall
std::array<float, 3> stands();   // where the character stands
std::string command(std::istream &in);
void arrives(bool another);      // the character comes to a place, or to another spot of the same one. What the last one's light did ends, unless this one's own command has come already

}
