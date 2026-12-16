// Our own test shader: an if/else on a uniform.
float _Mode;
float4 _Day;
float4 _Night;

float4 main(float4 uv : TEXCOORD0) : SV_Target
{
    float4 c;
    [branch] if (_Mode > 0.5)
        c = _Day * uv.x + uv.y;
    else
        c = _Night * uv.y;
    return c;
}
