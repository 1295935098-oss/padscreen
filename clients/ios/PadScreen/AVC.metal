#include <metal_stdlib>
using namespace metal;

struct VideoVertex {
    float4 position [[position]];
    float2 uv;
};

vertex VideoVertex padVideoVertex(uint index [[vertex_id]]) {
    // One full-screen triangle, top-left origin for the NV12 image.
    float2 p = float2((index << 1) & 2, index & 2);
    return { float4(p.x * 2 - 1, 1 - p.y * 2, 0, 1), p };
}

fragment half4 padVideoFragment(VideoVertex input [[stage_in]],
                               texture2d<float> luma [[texture(0)]],
                               texture2d<float> chroma [[texture(1)]]) {
    constexpr sampler sampleVideo(coord::normalized, address::clamp_to_edge, filter::linear);
    float y = (255.0 * luma.sample(sampleVideo, input.uv).r - 16.0) / 219.0;
    float2 uv = (255.0 * chroma.sample(sampleVideo, input.uv).rg - 128.0) / 224.0;
    // AMF is configured for BT.709, video range.
    float3 rgb = float3(y + 1.5748 * uv.y,
                        y - 0.187324 * uv.x - 0.468124 * uv.y,
                        y + 1.8556 * uv.x);
    return half4(half3(saturate(rgb)), 1.0h);
}

fragment half4 padPatchFragment(VideoVertex input [[stage_in]],
                               texture2d<half> patch [[texture(0)]]) {
    constexpr sampler pixel(coord::normalized, address::clamp_to_edge, filter::nearest);
    return half4(patch.sample(pixel, input.uv).rgb, 1.0h);
}
