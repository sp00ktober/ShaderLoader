// Our own test shader: a value (scaled, capped) used twice, and values computed from the same input that Again must refuse.
float4 _K;

float4 main(float a : TEXCOORD0, float b : TEXCOORD1) : SV_Target
{
    float m = min(abs(a * 5.0), 1.0);
    float n = saturate(a * _K.x);
    float s = sqrt(a);
    return float4(m * b, m * 3.0, n, s);
}
