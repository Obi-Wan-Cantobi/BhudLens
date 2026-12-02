cbuffer CompositeConstants : register(b0) {
    float  Opacity;
    uint   Reproject;
    float  ZFar;
    uint   HasDepth;

    float4 CurrentRight;
    float4 CurrentUp;
    float4 CurrentFront;
    float4 CurrentTan;

    float4 SourceRight;
    float4 SourceUp;
    float4 SourceFront;
    float4 SourceTan;

    float4 SourceOffset; // current camera position - source camera position
    float4 DepthUv;      // scene size / depth texture size, for when the texture is larger than the scene
};

Texture2D        LayerTexture  : register(t0);
Texture2D<float> SceneDepth    : register(t1);
Texture2D<float> ContentDepth  : register(t2); // the layer's own view depth, in Blish HUD's camera; 0 where empty
SamplerState     PointSampler  : register(s0);
SamplerState     LinearSampler : register(s1);

struct VertexOut {
    float4 Position : SV_POSITION;
    float2 Uv       : TEXCOORD0;
};

VertexOut VSMain(uint id : SV_VertexID) {
    VertexOut output;
    output.Uv       = float2((id << 1) & 2, id & 2);
    output.Position = float4(output.Uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return output;
}

// The layer was drawn with Blish HUD's camera, which trails the game's. Without the layer's own depth, each pixel looks
// up where Blish HUD's camera saw the point at the nearest surface around it (see PSNearestBlock).
float4 SampleReprojected(float2 uv) {
    float2 ndc = uv * float2(2, -2) + float2(-1, 1);
    float3 ray = ndc.x * CurrentTan.x * CurrentRight.xyz + ndc.y * CurrentTan.y * CurrentUp.xyz + CurrentFront.xyz;

    float  distance = HasDepth != 0 ? SceneDepth.SampleLevel(LinearSampler, uv * DepthUv.xy, 0) * ZFar : ZFar;
    float3 position = ray * distance + SourceOffset.xyz;
    float  sourceZ  = dot(position, SourceFront.xyz);

    float2 sourceNdc = float2(dot(position, SourceRight.xyz) / (sourceZ * SourceTan.x),
                              dot(position, SourceUp.xyz)    / (sourceZ * SourceTan.y));

    float4 color = 0;

    if (sourceZ > 0 && all(abs(sourceNdc) <= 1)) {
        color = LayerTexture.SampleLevel(LinearSampler, sourceNdc * float2(0.5, -0.5) + 0.5, 0);
    }

    return color;
}

// With the layer's own depth, the layer is moved rather than looked up: a mesh with a vertex every WARP_CELL pixels is
// laid over it, each vertex placed where Blish HUD's camera saw the elements around it and drawn from the game's camera.
// Every element lands once, where it belongs, whatever lies behind it.
static const int WARP_CELL = 4;

struct WarpOut {
    float4 Position : SV_POSITION;
    float2 Uv       : TEXCOORD0;
};

WarpOut VSWarp(uint id : SV_VertexID) {
    uint width, height;
    ContentDepth.GetDimensions(width, height);

    uint  columns = (width + WARP_CELL - 1) / WARP_CELL + 1;
    int2  pixel   = min(int2(id % columns, id / columns) * WARP_CELL, int2(width, height));
    float nearest = 0;
    float scene   = 0;

    [unroll]
    for (int y = -WARP_CELL / 2; y < WARP_CELL / 2; y++) {
        [unroll]
        for (int x = -WARP_CELL / 2; x < WARP_CELL / 2; x++) {
            int3  texel = int3(clamp(pixel + int2(x, y), int2(0, 0), int2(width, height) - 1), 0);
            float depth = ContentDepth.Load(texel);

            if (depth > 0 && LayerTexture.Load(texel).a > 0.004) {
                nearest = nearest > 0 ? min(nearest, depth) : depth;
            } else {
                scene = max(scene, depth);
            }
        }
    }

    float  distance  = nearest > 0 ? nearest : (scene > 0 ? scene : ZFar);
    float2 uv        = pixel / float2(width, height);
    float2 sourceNdc = uv * float2(2, -2) + float2(-1, 1);
    float3 sourceRay = sourceNdc.x * SourceTan.x * SourceRight.xyz + sourceNdc.y * SourceTan.y * SourceUp.xyz + SourceFront.xyz;
    float3 position  = sourceRay * distance - SourceOffset.xyz;
    float  z         = dot(position, CurrentFront.xyz);

    WarpOut output;
    output.Position = float4(dot(position, CurrentRight.xyz) / CurrentTan.x, dot(position, CurrentUp.xyz) / CurrentTan.y, z * 0.5, z);
    output.Uv       = uv;
    return output;
}

float4 PSWarp(WarpOut input) : SV_TARGET {
    return LayerTexture.Sample(LinearSampler, input.Uv) * Opacity;
}

// Blish HUD's 3D elements carry no depth of their own. Visible ones sit in front of the scene, so the nearest surface
// around a pixel stands in for them: a trail off a cliff's edge moves with the cliff it leaves rather than the ground
// far below, and without the scene's sharp edges no two pixels look up the same element.
static const int NEAREST_BLOCK  = 8;
static const int NEAREST_RADIUS = 2;

float PSNearestBlock(VertexOut input) : SV_TARGET {
    uint width, height;
    SceneDepth.GetDimensions(width, height);

    int2 used   = max(int2(float2(width, height) * DepthUv.xy), 1);
    int2 origin = int2(input.Position.xy) * NEAREST_BLOCK;
    float nearest = 1;

    [unroll]
    for (int y = 0; y < NEAREST_BLOCK; y++) {
        [unroll]
        for (int x = 0; x < NEAREST_BLOCK; x++) {
            nearest = min(nearest, SceneDepth.Load(int3(min(origin + int2(x, y), used - 1), 0)));
        }
    }

    return nearest;
}

float PSNearestSpread(VertexOut input) : SV_TARGET {
    uint width, height;
    SceneDepth.GetDimensions(width, height);

    int2  center  = int2(input.Position.xy);
    float nearest = 1;

    [unroll]
    for (int y = -NEAREST_RADIUS; y <= NEAREST_RADIUS; y++) {
        [unroll]
        for (int x = -NEAREST_RADIUS; x <= NEAREST_RADIUS; x++) {
            nearest = min(nearest, SceneDepth.Load(int3(clamp(center + int2(x, y), int2(0, 0), int2(width, height) - 1), 0)));
        }
    }

    return nearest;
}

float4 PSMain(VertexOut input) : SV_TARGET {
    float4 color = Reproject != 0
        ? SampleReprojected(input.Uv)
        : LayerTexture.Sample(PointSampler, input.Uv);

    return color * Opacity;
}
