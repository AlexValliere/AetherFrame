// What rays.cpp and light.cpp share on the graphics card.
#pragma once
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11_4.h>
#include <d3d12.h>
#include <wrl/client.h>
#include <vector>
#include "rays.h"

using Microsoft::WRL::ComPtr;
using u32 = uint32_t; using u64 = uint64_t;

#define TRY(call) if (HRESULT result = (call); FAILED(result)) return report(#call, result)

namespace rays {

extern ID3D11Device *g_11; extern ComPtr<ID3D11DeviceContext4> g_11context; extern bool g_broken;
extern ComPtr<ID3D12Device5> g_12; extern ComPtr<ID3D12CommandQueue> g_queue;
extern ComPtr<ID3D11Fence> g_fence11; extern ComPtr<ID3D12Fence> g_fence12; extern u64 g_turn;      // the two wait for each other
extern ComPtr<ID3D12Resource> g_corners12, g_tiles12[2], g_whole;
extern Frame g_frame;

bool report(const char *call, HRESULT result);
ComPtr<ID3DBlob> compile(const char *source, const char *kind, const char *entry = "main");
ComPtr<ID3D11Texture2D> sharedPicture(u32 width, u32 height, DXGI_FORMAT format);
HANDLE shared(ID3D11Resource *resource);
HRESULT opened(ID3D11Texture2D *picture, ComPtr<ID3D12Resource> &to);      // of sharedPicture, for Direct3D 12
ComPtr<ID3D12Resource> buffer(u64 size, D3D12_HEAP_TYPE heap, D3D12_RESOURCE_STATES state = D3D12_RESOURCE_STATE_COMMON);
void build(ID3D12GraphicsCommandList4 *list);       // what rays can hit: the character's pieces drawn so far
bool ready(ID3D11Device *device);
bool drawn();                                       // whether the character was, in this frame
void showTiles(ID3D12DescriptorHeap *views, u32 at);      // where the character's colours and surfaces are
void newTiles();                                    // light.cpp: when they are elsewhere

// scenery.cpp
void place(ID3D12GraphicsCommandList4 *list, u64 turn, Frame &frame, u32 first);        // first: of the three things rays.hlsl reads about the place
void sceneryFrame(bool wanted);

}
