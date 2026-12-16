// Our own test shader: a loop, which the graph does not take.
float4 _Count;
float4 _V;

float4 main(float4 uv : TEXCOORD0) : SV_Target
{
    float4 s = 0;
    [loop] for (int i = 0; i < asint(_Count.x); i++)
        s += uv * _V;
    return s;
}
