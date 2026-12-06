#pragma once
#include <d3d11.h>
#include <wrl/client.h>

using Microsoft::WRL::ComPtr;

// Converts BGRA screen frames to NV12 on the GPU
class Converter
{
public:
    bool Init(ID3D11Device* device, int width, int height);
    HRESULT CreateNV12Texture(ComPtr<ID3D11Texture2D>& out);
    HRESULT Convert(ID3D11Texture2D* bgraIn, ID3D11Texture2D* nv12Out);

private:
    ComPtr<ID3D11Device>                   m_device;
    ComPtr<ID3D11VideoDevice>              m_videoDevice;
    ComPtr<ID3D11VideoContext>             m_videoContext;
    ComPtr<ID3D11VideoProcessorEnumerator> m_enum;
    ComPtr<ID3D11VideoProcessor>           m_processor;
    int m_width = 0, m_height = 0;
};