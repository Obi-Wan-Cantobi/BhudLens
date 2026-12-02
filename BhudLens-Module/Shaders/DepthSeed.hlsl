cbuffer SeedConstants : register(b0) {
    float4 BlishRight;
    float4 BlishUp;
    float4 BlishFront;
    float4 BlishParams; // tanX, tanY, near, far

    float4 DepthRight;
    float4 DepthUp;
    float4 DepthFront;
    float4 DepthParams; // tanX, tanY, zFar, unused

    float4 DepthOffset; // depth camera position - Blish HUD camera position
    float4 Bias;        // relative, tolerance below a surface (m), minimum incidence, unused
    float4 DepthUv;     // scene size / depth texture size, for when the texture is larger than the scene
};

Texture2D<float> SceneDepth   : register(t0);
SamplerState     DepthSampler : register(s0);

struct VertexOut {
    float4 Position : SV_POSITION;
    float2 Ndc      : TEXCOORD0;
};

VertexOut VSMain(uint id : SV_VertexID) {
    float2 uv = float2((id << 1) & 2, id & 2);

    VertexOut output;
    output.Ndc      = uv * float2(2, -2) + float2(-1, 1);
    output.Position = float4(output.Ndc, 0, 1);
    return output;
}

// Finds where Blish HUD's view ray through this pixel meets the game's scene. The scene was captured from a slightly
// different camera, so the lookup is refined until the surface point found lies on the ray. Returns Blish HUD's view
// depth, or 0 when the ray meets nothing the game saw (sky, off screen), which leaves the pixel unoccluded.
float Reconstruct(float2 ndc) {
    float3 ray   = ndc.x * BlishParams.x * BlishRight.xyz + ndc.y * BlishParams.y * BlishUp.xyz + BlishFront.xyz;
    float  along = 0;

    [unroll]
    for (int i = 0; i < 4; i++) {
        float3 direction = i == 0 ? ray : ray * along - DepthOffset.xyz;

        float depthZ = dot(direction, DepthFront.xyz);
        if (depthZ <= 0) return 0;

        float2 depthNdc = float2(dot(direction, DepthRight.xyz) / (depthZ * DepthParams.x),
                                 dot(direction, DepthUp.xyz)    / (depthZ * DepthParams.y));
        if (any(abs(depthNdc) > 1)) return 0;

        float scene = SceneDepth.SampleLevel(DepthSampler, (depthNdc * float2(0.5, -0.5) + 0.5) * DepthUv.xy, 0);
        if (scene >= 1) return 0;

        float3 depthRay = depthNdc.x * DepthParams.x * DepthRight.xyz + depthNdc.y * DepthParams.y * DepthUp.xyz + DepthFront.xyz;
        float3 surface  = depthRay * (scene * DepthParams.z) + DepthOffset.xyz;

        along = dot(surface, BlishFront.xyz);
    }

    return along;
}

// The tolerance is measured along the surface's normal, so a trail sunk into the ground shows the same whether it is
// seen from above or at a low angle, while a wall still hides anything more than the tolerance behind it. Grazing
// angles are capped so a hill's crest can't let everything behind it through.
float PSMain(VertexOut input) : SV_DEPTH {
    float  z   = Reconstruct(input.Ndc);
    float3 ray = input.Ndc.x * BlishParams.x * BlishRight.xyz + input.Ndc.y * BlishParams.y * BlishUp.xyz + BlishFront.xyz;

    float3 surface   = ray * max(z, BlishParams.z);
    float3 normal    = cross(ddx(surface), ddy(surface));
    float  incidence = dot(normal, normal) > 0 ? abs(dot(normalize(normal), normalize(ray))) : 1;

    if (z <= BlishParams.z) discard;

    float alongRay = Bias.y / max(incidence, Bias.z);

    float nearPlane = BlishParams.z;
    float farPlane  = BlishParams.w;
    float biased    = z * (1 + Bias.x) + alongRay / length(ray);

    return saturate(farPlane * (biased - nearPlane) / (biased * (farPlane - nearPlane)));
}

// Debug view of the rebuilt scene: 5 m bands, blue near to orange far, premultiplied.
float4 PSDebug(VertexOut input) : SV_TARGET {
    float z = Reconstruct(input.Ndc);
    if (z <= BlishParams.z) discard;

    float3 color = lerp(float3(0.1, 0.45, 1.0), float3(1.0, 0.55, 0.1), saturate(z / 150));
    color *= frac(z / 5) < 0.5 ? 1.0 : 0.55;

    return float4(color, 1) * 0.35;
}
