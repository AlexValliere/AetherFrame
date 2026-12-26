// One settled frame of the posed character, requested by the studio.
#pragma once
#include <d3d11.h>
#include <functional>
#include <string>

namespace inspection {
    enum Surface : unsigned { Other, Body, Face, Garment };
    enum class Bind { None, Body, All, Sides, Every };     // Every adds the Other draws' original positions to Sides
    void begin(Bind mode);
    bool recording();
    void keep(ID3D11DeviceContext *context, ID3D11VertexShader *shader, unsigned count,
              Surface surface, const std::function<void()> &draw);
    std::string finish();
    bool save(const std::string &path);
}
