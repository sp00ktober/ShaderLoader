// Our own test shader: a texture sample, tinted and offset with a multiply-add.
Texture2D<float4> _MainTex;
SamplerState sampler_MainTex;
float4 _Tint;
float4 _Bias;

float4 main(float2 uv : TEXCOORD0) : SV_Target
{
    return _MainTex.Sample(sampler_MainTex, uv) * _Tint + _Bias;
}
