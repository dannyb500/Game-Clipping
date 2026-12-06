#pragma once
#include <d3d11.h>
#include <wrl/client.h>

using Microsoft::WRL::ComPtr;

// Converts an HDR (FP16, linear scRGB) frame into a normal SDR BGRA frame on the GPU
class ToneMapper
{
public:
    bool Init(ID3D11Device* device);

    // hdrIn:  FP16 texture with SHADER_RESOURCE binding
    // sdrOut: BGRA8 texture with RENDER_TARGET binding
    HRESULT Process(ID3D11Texture2D* hdrIn, ID3D11Texture2D* sdrOut, float sdrWhiteNits);

private:
    ComPtr<ID3D11Device>             m_device;
    ComPtr<ID3D11DeviceContext>      m_ctx;
    ComPtr<ID3D11VertexShader>       m_vs;
    ComPtr<ID3D11PixelShader>        m_ps;
    ComPtr<ID3D11Buffer>             m_params;
    ComPtr<ID3D11ShaderResourceView> m_srv;
    ComPtr<ID3D11RenderTargetView>   m_rtv;
    ID3D11Texture2D* m_lastIn = nullptr;   // views are cached per texture
    ID3D11Texture2D* m_lastOut = nullptr;
};