// Copy the same draw that feeds the G-buffer, before rasterisation. No DXR required.
// Only the render thread uses D3D. The picture lock hands the result to the writer.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include "inspection.h"
#include "rays.h"
#include <fstream>
#include <utility>
#include <wrl/client.h>
#include "../build/engine/inspection.hlsl.h"

namespace inspection {
using Microsoft::WRL::ComPtr;
using u32 = uint32_t;
struct Vertex { float clip[4], place[3], normal[3]; };
struct Position { float xyz[3]; };
struct Piece { Surface kind; u32 count; };
static constexpr u32 MaxVertices = 3000000;
static bool active;
static Bind bindMode;
static std::string error;
static std::vector<Piece> pieces;
static std::vector<Vertex> vertices;
static std::vector<Position> positions;

struct Recording {
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<ID3D11Buffer> stream;
    ComPtr<ID3D11VertexShader> bindVertex;
    ComPtr<ID3D11GeometryShader> bindOutput;
    struct BindDraw { ComPtr<ID3D11Buffer> buffer; UINT bytes; };
    std::vector<BindDraw> binds;
    u32 total = 0, bindCount = 0;
};
static Recording frame;

void begin(Bind mode) {
    bindMode = mode;
    frame = {};
    error.clear();
    pieces.clear();
    active = true;
}

bool recording() { return active; }

// Only capture original positions on request. All draws are read back together in finish().
static bool prepareBind(ID3D11Device *device, u32 count) {
    if (!frame.bindVertex) {
        D3D11_SO_DECLARATION_ENTRY field{0, "BINDPOS", 0, 0, 3, 0};
        UINT stride = sizeof(Position);
        if (FAILED(device->CreateVertexShader(g_bindPosition, sizeof g_bindPosition, nullptr, &frame.bindVertex)) ||
            FAILED(device->CreateGeometryShaderWithStreamOutput(g_bindPosition, sizeof g_bindPosition, &field, 1,
                &stride, 1, D3D11_SO_NO_RASTERIZED_STREAM, nullptr, &frame.bindOutput))) return false;
    }
    UINT bytes = count * sizeof(Position);
    D3D11_BUFFER_DESC desc{bytes, D3D11_USAGE_DEFAULT, D3D11_BIND_STREAM_OUTPUT};
    ComPtr<ID3D11Buffer> buffer;
    if (FAILED(device->CreateBuffer(&desc, nullptr, &buffer))) return false;
    frame.binds.push_back({std::move(buffer), bytes});
    frame.bindCount += count;
    return true;
}

void keep(ID3D11DeviceContext *c, ID3D11VertexShader *shader, u32 count,
          Surface surface, const std::function<void()> &draw) {
    if (!active || !error.empty() || !count) return;
    D3D11_PRIMITIVE_TOPOLOGY topology;
    c->IAGetPrimitiveTopology(&topology);
    if (topology != D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST || count % 3) return;
    if (count > MaxVertices - frame.total) { error = "Too many triangles for one inspection."; return; }
    ComPtr<ID3D11Device> device;
    c->GetDevice(&device);
    if (!frame.stream) {
        D3D11_BUFFER_DESC desc{MaxVertices * sizeof(Vertex), D3D11_USAGE_DEFAULT, D3D11_BIND_STREAM_OUTPUT};
        if (FAILED(device->CreateBuffer(&desc, nullptr, &frame.stream))) {
            error = "Cannot allocate the inspection buffer."; return;
        }
        frame.context = c;
    }

    static constexpr GUID Capture{0xae7e4f4a, 11, 1, {}};
    ComPtr<ID3D11GeometryShader> keep;
    UINT size = sizeof(void *);
    if (FAILED(shader->GetPrivateData(Capture, &size, keep.GetAddressOf()))) {
        UINT length = 0;
        shader->GetPrivateData(rays::CODE, &length, nullptr);
        std::vector<uint8_t> code(length);
        shader->GetPrivateData(rays::CODE, &length, code.data());
        D3D11_SO_DECLARATION_ENTRY fields[] = {
            {0, "SV_Position", 0, 0, 4, 0},
            {0, "TEXCOORD", 4, 0, 3, 0},
            {0, "TEXCOORD", 1, 0, 3, 0}
        };
        UINT stride = sizeof(Vertex);
        if (!length || FAILED(device->CreateGeometryShaderWithStreamOutput(code.data(), length, fields, 3,
                    &stride, 1, D3D11_SO_NO_RASTERIZED_STREAM, nullptr, &keep))) {
            if (surface != Other) error = "The posed vertex format is unavailable for inspection.";
            return;
        }
        shader->SetPrivateDataInterface(Capture, keep.Get());
    }
    // D3D11 cannot report the previous write offsets. Never displace a live stream.
    ID3D11Buffer *targets[D3D11_SO_BUFFER_SLOT_COUNT]{};
    c->SOGetTargets(D3D11_SO_BUFFER_SLOT_COUNT, targets);
    for (auto *target : targets) if (target) {
        target->Release();
        error = "Another stream output is active during inspection.";
    }
    if (!error.empty()) return;
    const bool captureBind = bindMode == Bind::All ? surface != Other :
                             bindMode == Bind::Body && surface == Body;
    if (captureBind && !prepareBind(device.Get(), count)) {
        error = "Cannot capture original triangle positions."; return;
    }
    ComPtr<ID3D11GeometryShader> old;
    c->GSGetShader(&old, nullptr, nullptr);
    UINT offset = frame.total * sizeof(Vertex);
    c->GSSetShader(keep.Get(), nullptr, 0);
    c->SOSetTargets(1, frame.stream.GetAddressOf(), &offset);
    draw();
    if (captureBind) {
        // Repeat the exact indexed range without changing the layout, buffers or raster targets.
        offset = 0;
        c->VSSetShader(frame.bindVertex.Get(), nullptr, 0);
        c->GSSetShader(frame.bindOutput.Get(), nullptr, 0);
        c->SOSetTargets(1, frame.binds.back().buffer.GetAddressOf(), &offset);
        draw();
        c->VSSetShader(shader, nullptr, 0);
    }
    c->SOSetTargets(0, nullptr, nullptr);
    c->GSSetShader(old.Get(), nullptr, 0);
    pieces.push_back({surface, count});
    frame.total += count;
}

std::string finish() {
    active = false;
    auto captured = std::exchange(frame, Recording{}); // release all GPU resources even on error
    if (!error.empty()) return error;
    if (!captured.total) return "No character surfaces in this frame.";
    auto &context = captured.context;
    ComPtr<ID3D11Device> device;
    context->GetDevice(&device);
    UINT bytes = captured.total * sizeof(Vertex);
    D3D11_BUFFER_DESC desc{bytes, D3D11_USAGE_STAGING, 0, D3D11_CPU_ACCESS_READ};
    ComPtr<ID3D11Buffer> staging;
    if (FAILED(device->CreateBuffer(&desc, nullptr, &staging))) return "Cannot stage the inspection.";
    D3D11_BOX source{0, 0, 0, bytes, 1, 1};
    context->CopySubresourceRegion(staging.Get(), 0, 0, 0, 0, captured.stream.Get(), 0, &source);
    ComPtr<ID3D11Buffer> body;
    if (captured.bindCount) {
        desc.ByteWidth = captured.bindCount * sizeof(Position);
        if (FAILED(device->CreateBuffer(&desc, nullptr, &body))) return "Cannot stage original positions.";
        UINT at = 0;
        for (auto &draw : captured.binds) {
            context->CopySubresourceRegion(body.Get(), 0, at, 0, 0, draw.buffer.Get(), 0, nullptr);
            at += draw.bytes;
        }
    }
    auto read = [&](ID3D11Buffer *buffer, auto &out, u32 count) {
        out.resize(count);
        if (!count) return true;
        D3D11_MAPPED_SUBRESOURCE mapped;
        if (FAILED(context->Map(buffer, 0, D3D11_MAP_READ, 0, &mapped))) return false;
        memcpy(out.data(), mapped.pData, count * sizeof(out[0]));
        context->Unmap(buffer, 0);
        return true;
    };
    if (!read(staging.Get(), vertices, captured.total) || !read(body.Get(), positions, captured.bindCount))
        return "Cannot read the inspection.";
    return {};
}

bool save(const std::string &path) {
    std::ofstream out(path, std::ios::binary);
    u32 count = static_cast<u32>(pieces.size());
    // AFI2 appends one float3 in native metres per Body vertex, in the same draw and corner order.
    // AFI3 includes original positions for Body, Face and Garment in submission order.
    out.write(bindMode == Bind::All ? "AFI3" : bindMode == Bind::Body ? "AFI2" : "AFI1", 4).write(reinterpret_cast<const char *>(&count), 4);
    out.write(reinterpret_cast<const char *>(pieces.data()), count * sizeof(Piece));
    out.write(reinterpret_cast<const char *>(vertices.data()), vertices.size() * sizeof(Vertex));
    if (!positions.empty()) out.write(reinterpret_cast<const char *>(positions.data()), positions.size() * sizeof(Position));
    vertices.clear();
    positions.clear();
    return out.good();
}
}
