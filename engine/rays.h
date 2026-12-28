// Traced reflections. See rays.cpp.
#pragma once
#include <d3d11.h>
#include <wrl/client.h>
#include <cstdint>
#include <functional>
#include <string>
#include <vector>

namespace rays {

struct Frame {                                  // as in rays.hlsl
    float ambient[3][4]{}, ambientColour[3]{}; uint32_t lights = 0;
    struct Light { float place[3], fade, direction[3], inner, colour[3], outer, shadow, scenery, unused[2], inside[3][4]; } light[64]{};
    uint32_t first[256]{};
    float toWorld[3][4]{}; uint32_t place = 0, tick = 0; float narrow = 1; uint32_t unused = 0; float eye[3]{}, unused2 = 0, glass[4]{};      // from places as the camera sees them to places in the world, whether the rays can hit the place there (2: its shadows on the place are wanted too), the frame's number, and how much of its width the sun keeps for the place's shadows. eye: from where the character is seen, as the game's camera has it: elsewhere for a mirror's. glass: a wall mirror of the place, see ground.cpp
};
struct Seen { ID3D11Texture2D *depth, *normal, *surface; float camera[28]; };       // what a camera sees of the character: the last numbers are as in rays.hlsl
struct Around { ID3D11ShaderResourceView *surroundings; ID3D11Buffer *camera, *ambient; };
static constexpr GUID CODE{0xae7e4f4a, 3, 1, {}};        // a vertex shader's own code, kept with it

enum { SUN_MAP = 1, SEEN = 2, LAMP_MAP = 4 };   // what saw a model where it stands: one of the sun's shadow maps, the camera, one of the lamps' shadow maps
struct Drawn {                                  // a model of the place as the game draws it
    ID3D11Buffer *corners, *order; uint32_t cornersAt, stride, limit, orderAt; DXGI_FORMAT cornerFormat, orderFormat;      // limit: the bytes of corners there are at most
    uint32_t start, count; int base;
    // With holes cut by a picture: where each corner is on the picture (two halves, at uvsAt for the first corner the game has), the picture, and the game's numbers for the model's surface.
    bool cut = false; ID3D11Buffer *uvs = nullptr; uint32_t uvsAt = 0, uvStride = 0; ID3D11ShaderResourceView *holes = nullptr; ID3D11Buffer *material = nullptr;
    // With leaves that the wind bends: how much each corner bends (four bytes, at wavesAt for the first corner the game has), and the game's numbers for the wind (g_WavingParam).
    ID3D11Buffer *waves = nullptr; uint32_t wavesAt = 0, waveStride = 0; float wind[12]{};
};

void say(const char *text);
bool piece(ID3D11Device *device, ID3D11DeviceContext *context, ID3D11VertexShader *vertex, uint32_t count, bool garment, bool clear, const std::function<void()> &draw);
void light(const float *light, bool lamp, float shadow, float scenery);
void trace(const std::vector<Seen> &all, const Around &around, const float *ambient, float strength);
ID3D11ShaderResourceView *found(ID3D11Resource *normal);         // what was found for the camera with these normals
void leftMirror();                              // the place has no wall mirror any more
const Frame &seen();                            // the lights found so far
bool works();                                   // whether the card traces rays. False once it refused
void frame(bool place);                         // place: whether the place around the character is wanted too

// scenery.cpp
void model(ID3D11Device *device, ID3D11DeviceContext *context, const Drawn &drawn, const float *camera, const float *placed, uint32_t copies);
bool wanted(uint32_t count, uint32_t start, int base);  // whether to look at a model in this frame
void looking(const float *camera);
bool placed();                                  // whether rays can hit the place this frame
void elsewhere();                               // she goes to another place
void arriving();                                // called each frame while the place loads
std::string held();

// light.cpp
struct Lit {                                    // what the game lights
    Microsoft::WRL::ComPtr<ID3D11RenderTargetView> light[2]; Microsoft::WRL::ComPtr<ID3D11DepthStencilView> marks; Microsoft::WRL::ComPtr<ID3D11Texture2D> depth;
    Microsoft::WRL::ComPtr<ID3D11ShaderResourceView> normal, surface, scenery, kernel; Microsoft::WRL::ComPtr<ID3D11Buffer> camera, types;     // kernel, types: what the game lets through surfaces
    const float *back = nullptr;                        // for a mirror's camera: from places as that sees them to places as the game's does, three rows of four
    bool place = false, all = false, sharp = false;     // the sun's picture leaves the place's shadows on the character, and the character's on the place, to the rays. all: the place's on the place too. sharp: the place's shadows are as from a narrow sun
};
void sky(const float *ambient);
void sun(uint32_t number, const Lit &lit, const float *light, ID3D11RenderTargetView *to, ID3D11DepthStencilView *marks);
ID3D11ShaderResourceView *shade(uint32_t number, const Lit &lit);
ID3D11ShaderResourceView *ground(ID3D11Texture2D *places, const Frame &lights, const float *camera);
void leftGround();
void leftMirrorLight();

}
