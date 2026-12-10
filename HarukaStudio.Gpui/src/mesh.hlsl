cbuffer Camera : register(b0) {
    float4 rotation;
    float4 scale_pan;
    float4 lighting;
};
struct Vertex { float3 position : POSITION; float3 normal : NORMAL; float3 color : COLOR; };
struct Pixel { float4 position : SV_POSITION; float3 pos : TEXCOORD0; float3 normal : NORMAL; float3 color : COLOR; };
float3 rotate(float3 p) {
    float3 v = float3(rotation.y*p.x + rotation.x*p.z, p.y, -rotation.x*p.x + rotation.y*p.z);
    return float3(v.x, rotation.w*v.y - rotation.z*v.z, rotation.z*v.y + rotation.w*v.z);
}
Pixel vertex_main(Vertex v) {
    Pixel o;
    o.pos = rotate(v.position);
    o.position = float4(o.pos.xy*scale_pan.xy + scale_pan.zw, 0.5 + o.pos.z*0.1, 1);
    o.normal = rotate(v.normal);
    o.color = v.color;
    return o;
}
float4 pixel_main(Pixel p) : SV_TARGET {
    if (lighting.z > 0.5) return float4(0.57,0.74,0.95,1);
    float3 n = dot(p.normal,p.normal) < 0.00001 || lighting.y > 0.5 ? cross(ddx(p.pos),ddy(p.pos)) : p.normal;
    float light = lighting.x > 0.5 ? 0.35 + 0.65*abs(dot(normalize(n),normalize(float3(-0.3,0.6,0.7)))) : 1;
    return float4(p.color*light,1);
}
