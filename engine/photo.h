// The photo finish. See photo.cpp.
#pragma once
#include <d3d11.h>
#include <atomic>
#include <istream>
#include <string>

namespace photo {

extern std::atomic<float> bends;         // without the lens: how bright a place's own light can be before it bends towards white, see bent() in ground.hlsl. 0: it doesn't, all over white is cut off
extern bool active, careful;     // careful: a picture is being made. More care than while someone moves the camera
void focus(float distance, float lens, float deep, float front);         // how far away the character is, the lens (the angle of view from top to bottom), how far before and behind that the character reaches, and how much the sun or the moon is behind the camera: 1 right behind it, -1 right before it. Each frame
void looking(ID3D11DeviceContext *context, ID3D11Buffer *camera, ID3D11Buffer *common, ID3D11DepthStencilView *depth);        // while the game colours the character
struct Lens { float focus, band, disc; };                    // as in photo.hlsl. disc 0: no blur
Lens lens(float points);         // for a picture as many points high
bool finish(ID3D11Device *device, ID3D11DeviceContext *context);        // in place of the game's tone mapping, with all it has set for that. False: not possible
ID3D11ShaderResourceView *held(ID3D11Device *device, ID3D11DeviceContext *context);        // without the lens: the exposure for the game's tone mapping, in place of its own, if the place wants it lower. Null: its own
void frame();
std::string command(std::istream &in);

}
