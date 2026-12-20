// Our own test shader: quotient and remainder of one division, whose operands the results may overwrite.
float4 main(float4 uv : TEXCOORD0) : SV_Target
{
    uint a = (uint)uv.x;
    uint b = (uint)uv.y + 1;
    uint q = a / b;
    uint r = a % b;
    return float4(q, r, a + b, 1);
}
