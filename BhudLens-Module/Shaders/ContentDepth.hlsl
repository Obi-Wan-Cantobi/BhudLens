cbuffer ContentDepthConstants : register(b0) {
    float NearPlane;
    float FarPlane;
    float2 Padding;
};

Texture2DMS<float> DepthMultisampled : register(t0);
Texture2D<float>   DepthSingle       : register(t1);

struct VertexOut {
    float4 Position : SV_POSITION;
};

VertexOut VSMain(uint id : SV_VertexID) {
    float2 uv = float2((id << 1) & 2, id & 2);

    VertexOut output;
    output.Position = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return output;
}

// Blish HUD's view depth, in metres, of the nearest thing in the world pass; 0 where nothing was drawn.
float ToViewDepth(float depth) {
    return depth >= 1 ? 0 : FarPlane * NearPlane / (FarPlane - depth * (FarPlane - NearPlane));
}

float PSConvertMultisampled(VertexOut input) : SV_TARGET {
    uint width, height, samples;
    DepthMultisampled.GetDimensions(width, height, samples);

    float nearest = 1;

    [loop]
    for (uint i = 0; i < samples; i++) {
        nearest = min(nearest, DepthMultisampled.Load(int2(input.Position.xy), i));
    }

    return ToViewDepth(nearest);
}

float PSConvertSingle(VertexOut input) : SV_TARGET {
    return ToViewDepth(DepthSingle.Load(int3(input.Position.xy, 0)));
}
