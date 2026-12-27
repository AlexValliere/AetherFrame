// A polished floor. See ground.cpp.
#pragma once
#include <d3d11.h>
#include <wrl/client.h>
#include <istream>
#include <string>

namespace ground {

struct Under { ID3D11ShaderResourceView *picture; ID3D11Texture2D *depth; ID3D11Buffer *camera; ID3D11ShaderResourceView *floor, *place; ID3D11Buffer *common; };
    // the picture with everything upside down under the floor, its depth, the game's camera, the floor's own picture, the light of the scenery alone, and the numbers the game stores light with
struct Found { ID3D11ShaderResourceView *mirror = nullptr, *light = nullptr; };                 // what the floor reflects, as the game stores it but squared, and how much light arrives past the character
Found find(ID3D11Device *device, ID3D11DeviceContext *context, const Under &under, const float *camera);
ID3D11RenderTargetView *wide(ID3D11Device *device, ID3D11DeviceContext *context, UINT width, UINT height);        // a picture for scenery whose light is brighter than white, empty at the first use in a frame
ID3D11ShaderResourceView *lit();        // that picture
struct Look { ID3D11Texture2D *depth; ID3D11Buffer *camera; const float *numbers; };       // what the game's camera sees: the depth with all scenery in it, and the camera, also as numbers
void spread(ID3D11Device *device, ID3D11DeviceContext *context, ID3D11RenderTargetView *target, ID3D11Buffer *common, const Look &look);       // puts it into the game's picture of all light, before the character is coloured
extern bool careful;             // a picture is being made: more rays than while someone moves the camera
void frame();
void left();                     // the place is no longer there
void standing(float x, float y, float z);        // where the character stands
std::string command(std::istream &in);

}
