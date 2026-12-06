#include "ToneMapper.h"
#include <d3dcompiler.h>
#include <cstring>
#include <cstdio>

#pragma comment(lib, "d3dcompiler.lib")

// The GPU program. It runs once per pixel.
static const char* kShader = R"(
Texture2D<float4> src : register(t0);
cbuffer Params : register(b0) { float scale; float3 pad; };

// One big triangle that covers the whole screen (no vertex buffer needed)
float4 VS(uint id : SV_VertexID) : SV_Position
{
    float2 uv = float2((id << 1) & 2, id & 2);
    return float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
}

// Keeps normal brightness as-is, and smoothly squeezes anything
// brighter than 80% of SDR white into the remaining 20%
float ToneMapScalar(float x)
{
    const float knee = 0.8;
    if (x <= knee) return x;
    float over = x - knee;
    return knee + (1.0 - knee) * over / (over + (1.0 - knee));
}

// Linear light -> sRGB gamma (what normal 8-bit images use)
float3 LinearToSrgb(float3 c)
{
    float3 lo = c * 12.92;
    float3 hi = 1.055 * pow(abs(c), 1.0 / 2.4) - 0.055;
    return lerp(hi, lo, step(c, 0.0031308));
}

float4 PS(float4 pos : SV_Position) : SV_Target
{
    // scRGB: 1.0 = 80 nits. 'scale' makes SDR white = 1.0
    float3 c = max(src.Load(int3(pos.xy, 0)).rgb * scale, 0);

    // tone map by the brightest channel, so colours keep their hue
    float m = max(c.r, max(c.g, c.b));
    if (m > 0) c *= ToneMapScalar(m) / m;

    return float4(LinearToSrgb(saturate(c)), 1);
}
)";

bool ToneMapper::Init(ID3D11Device* device)
{
    m_device = device;
    device->GetImmediateContext(&m_ctx);

    ComPtr<ID3DBlob> vsBlob, psBlob, errors;
    HRESULT hr = D3DCompile(kShader, strlen(kShader), "tonemap", nullptr, nullptr,
        "VS", "vs_5_0", 0, 0, &vsBlob, &errors);
    if (SUCCEEDED(hr))
        hr = D3DCompile(kShader, strlen(kShader), "tonemap", nullptr, nullptr,
            "PS", "ps_5_0", 0, 0, &psBlob, &errors);
    if (FAILED(hr))
    {
        printf("[tonemap] shader compile failed: %s\n",
            errors ? (const char*)errors->GetBufferPointer() : "unknown");
        return false;
    }

    m_device->CreateVertexShader(vsBlob->GetBufferPointer(), vsBlob->GetBufferSize(), nullptr, &m_vs);
    m_device->CreatePixelShader(psBlob->GetBufferPointer(), psBlob->GetBufferSize(), nullptr, &m_ps);

    D3D11_BUFFER_DESC bd = {};
    bd.ByteWidth = 16;                      // one float + padding
    bd.Usage = D3D11_USAGE_DEFAULT;
    bd.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
    hr = m_device->CreateBuffer(&bd, nullptr, &m_params);
    if (FAILED(hr)) return false;

    printf("[tonemap] ready\n");
    return true;
}

HRESULT ToneMapper::Process(ID3D11Texture2D* hdrIn, ID3D11Texture2D* sdrOut, float sdrWhiteNits)
{
    HRESULT hr;
    if (hdrIn != m_lastIn)
    {
        m_srv.Reset();
        hr = m_device->CreateShaderResourceView(hdrIn, nullptr, &m_srv);
        if (FAILED(hr)) return hr;
        m_lastIn = hdrIn;
    }
    if (sdrOut != m_lastOut)
    {
        m_rtv.Reset();
        hr = m_device->CreateRenderTargetView(sdrOut, nullptr, &m_rtv);
        if (FAILED(hr)) return hr;
        m_lastOut = sdrOut;
    }

    float params[4] = { 80.0f / (sdrWhiteNits > 0 ? sdrWhiteNits : 80.0f), 0, 0, 0 };
    m_ctx->UpdateSubresource(m_params.Get(), 0, nullptr, params, 0, 0);

    D3D11_TEXTURE2D_DESC d;
    sdrOut->GetDesc(&d);
    D3D11_VIEWPORT vp = { 0, 0, (float)d.Width, (float)d.Height, 0, 1 };

    m_ctx->OMSetRenderTargets(1, m_rtv.GetAddressOf(), nullptr);
    m_ctx->RSSetViewports(1, &vp);
    m_ctx->IASetInputLayout(nullptr);
    m_ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    m_ctx->VSSetShader(m_vs.Get(), nullptr, 0);
    m_ctx->PSSetShader(m_ps.Get(), nullptr, 0);
    m_ctx->PSSetShaderResources(0, 1, m_srv.GetAddressOf());
    m_ctx->PSSetConstantBuffers(0, 1, m_params.GetAddressOf());

    m_ctx->Draw(3, 0);

    // Unbind, so these textures can be used elsewhere
    ID3D11ShaderResourceView* nullSrv = nullptr;
    ID3D11RenderTargetView* nullRtv = nullptr;
    m_ctx->PSSetShaderResources(0, 1, &nullSrv);
    m_ctx->OMSetRenderTargets(1, &nullRtv, nullptr);
    return S_OK;
}