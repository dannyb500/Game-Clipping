#pragma once
#include <d3d11.h>
#include <wrl/client.h>

using Microsoft::WRL::ComPtr;

// Converts BGRA frames to NV12 on the GPU, scaling them to the video's size.
// A frame of a different shape (e.g. a resized game window) is fitted with black bars.
class Converter
{
public:
    bool Init(ID3D11Device* device, int outWidth, int outHeight);
    HRESULT CreateNV12Texture(ComPtr<ID3D11Texture2D>& out);
    HRESULT Convert(ID3D11Texture2D* bgraIn, ID3D11Texture2D* nv12Out);

private:
    HRESULT SetupProcessor(UINT inWidth, UINT inHeight);

    ComPtr<ID3D11Device>                   m_device;
    ComPtr<ID3D11VideoDevice>              m_videoDevice;
    ComPtr<ID3D11VideoContext>             m_videoContext;
    ComPtr<ID3D11VideoProcessorEnumerator> m_enum;
    ComPtr<ID3D11VideoProcessor>           m_processor;
    UINT m_outW = 0, m_outH = 0;   // video size
    UINT m_inW = 0,  m_inH = 0;    // size the processor is currently set up for
};
