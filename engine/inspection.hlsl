// Like mark in hair.hlsl, this pass reads the original input layout.
// The same draw visits the same corners, before the game moves them.
float3 bindPosition(float3 place : POSITION) : BINDPOS { return place; }
