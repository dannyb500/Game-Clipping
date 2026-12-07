#pragma once
#include <Unknwn.h>
#include <d3d11.h>
#include <wrl/client.h>
#include <atomic>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Graphics.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>

using Microsoft::WRL::ComPtr;

// Captures ONE window (the game) with Windows Graphics Capture.
// Anything drawn on top of it (overlays, popups, other windows) is not recorded.
class WindowCapture
{
public:
    bool Init(ID3D11Device* device, HWND window, bool hdr);

    // S_OK = a new frame: 'texture' holds it, and the picture is its top-left width x height.
    // S_FALSE = nothing new yet.
    HRESULT TryGetFrame(ComPtr<ID3D11Texture2D>& texture, UINT& width, UINT& height);

    void Close();
    ~WindowCapture() { Close(); }

    int  Width()    const { return m_size.Width; }
    int  Height()   const { return m_size.Height; }
    bool IsClosed() const { return m_closed; }      // the window was closed

private:
    winrt::Windows::Graphics::DirectX::Direct3D11::IDirect3DDevice m_device{ nullptr };
    winrt::Windows::Graphics::Capture::GraphicsCaptureItem         m_item{ nullptr };
    winrt::Windows::Graphics::Capture::Direct3D11CaptureFramePool  m_pool{ nullptr };
    winrt::Windows::Graphics::Capture::GraphicsCaptureSession      m_session{ nullptr };
    winrt::Windows::Graphics::DirectX::DirectXPixelFormat          m_format{};
    winrt::Windows::Graphics::SizeInt32                            m_size{};
    winrt::event_token m_closedToken{};
    std::atomic<bool>  m_closed = false;
};
